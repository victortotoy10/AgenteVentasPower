using System.Globalization;
using System.Text.Json;

namespace AgentePower.Services;

/// <summary>
/// Flujo completo de proformas PDF: creación directa, borradores pendientes, aprobación con descuento y rechazo.
/// </summary>
public sealed class QuotationApprovalService(
    ICatalogStore catalogStore,
    IConversationStore conversationStore,
    IAdvisorStore advisorStore,
    IQuotationStore quotationStore,
    IProformaPdfService proformaService,
    IWhatsAppClient whatsAppClient,
    AgentOptions options)
{
    public async Task<string?> TryCreatePendingDraftAsync(ConversationState state, string rawSpec, bool allowCrossSessionContinuation = false)
    {
        try
        {
            var (itemsSpec, parsedName, parsedRuc, parsedCity, hasExplicitName, hasExplicitRuc, hasExplicitCity) =
                ParseProformaDraftSpec(rawSpec, state.Name);

            var parsedItems = new List<ProformaItemInput>();
            foreach (var rawEntry in itemsSpec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var entry = rawEntry.Trim();
                if (string.IsNullOrWhiteSpace(entry)) continue;

                var qty = 1.0;
                var leftPart = entry;
                var lastEqIdx = entry.LastIndexOf('=');
                if (lastEqIdx > 0)
                {
                    var candidateRight = entry[(lastEqIdx + 1)..].Trim();
                    if (double.TryParse(candidateRight.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedQty) && parsedQty > 0)
                    {
                        qty = Math.Min(parsedQty, 10000);
                        leftPart = entry[..lastEqIdx].Trim();
                    }
                }

                if (string.IsNullOrWhiteSpace(leftPart)) continue;

                var segs = leftPart.Split('~', 3, StringSplitOptions.TrimEntries);
                var part0 = segs.Length > 0 ? segs[0].Trim() : string.Empty;
                var part1 = segs.Length > 1 ? segs[1].Trim() : string.Empty;
                var part2 = segs.Length > 2 ? segs[2].Trim() : string.Empty;

                ProductRecord? prod = null;
                if (!string.IsNullOrWhiteSpace(part0) && !IsCodePlaceholder(part0) && !part0.Contains(' '))
                {
                    prod = await catalogStore.GetProductByCodeAsync(part0);
                    if (prod != null && (prod.Status.Contains("descontinuad", StringComparison.OrdinalIgnoreCase) ||
                                         prod.Status.Contains("obsolet", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!string.IsNullOrWhiteSpace(prod.SubstituteCode))
                        {
                            prod = await catalogStore.GetProductByCodeAsync(prod.SubstituteCode) ?? prod;
                        }
                    }
                }

                if (prod != null)
                {
                    var prodUnit = AgentOptions.ResolveCommercialUnit(prod);
                    parsedItems.Add(new ProformaItemInput(
                        Code: prod.Code,
                        Name: prod.Name,
                        Quantity: qty,
                        UnitPrice: Math.Max(0.0, prod.Price),
                        Unit: prodUnit == "metro" ? "Mts." : prodUnit,
                        Brand: prod.Brand
                    ));
                    continue;
                }

                var customName = !string.IsNullOrWhiteSpace(part1) ? part1 : part0;
                if (string.IsNullOrWhiteSpace(customName) || IsCodePlaceholder(customName)) continue;

                var customCode = IsLikelyModelCode(part0) ? part0.ToUpperInvariant() : "S/C";
                if (IsLikelyModelCode(customName))
                {
                    customName = EnrichBareCodeDescription(customCode != "S/C" ? customCode : customName.ToUpperInvariant());
                }
                var customUnit = NormalizeCustomUnit(part2, customName);
                var customBrand = InferCustomBrand(customName, customCode);

                parsedItems.Add(new ProformaItemInput(
                    Code: customCode,
                    Name: customName,
                    Quantity: qty,
                    UnitPrice: 0.0,
                    Unit: customUnit,
                    Brand: customBrand
                ));
            }

            // Verificar si existe un borrador abierto perteneciente a la sesión activa (o continuidad explícita)
            var pendingList = await quotationStore.GetPendingApprovalQuotationsAsync(state.CustomerNumber, limit: 5);
            QuotationRecord? recentOpenDraft = null;
            if (!string.IsNullOrWhiteSpace(state.ActiveSessionId))
            {
                recentOpenDraft = pendingList.FirstOrDefault(q =>
                    string.Equals(q.Origin, "sistema", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(q.SessionId, state.ActiveSessionId, StringComparison.OrdinalIgnoreCase));
            }
            if (recentOpenDraft == null && allowCrossSessionContinuation)
            {
                recentOpenDraft = pendingList.FirstOrDefault(q =>
                    string.Equals(q.Origin, "sistema", StringComparison.OrdinalIgnoreCase));
            }
            if (recentOpenDraft == null && !state.ContextResetAt.HasValue)
            {
                recentOpenDraft = pendingList.FirstOrDefault(q =>
                    string.Equals(q.Origin, "sistema", StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(q.SessionId) &&
                    IsWithinHours(q.CreatedAt, 3));
            }

            if (parsedItems.Count == 0 && recentOpenDraft != null)
            {
                parsedItems = DeserializeItemsFromJson(recentOpenDraft.ItemsJson);
            }
            else if (parsedItems.Count > 0 && recentOpenDraft != null)
            {
                var previousItems = DeserializeItemsFromJson(recentOpenDraft.ItemsJson);
                parsedItems = ReplaceDraftItems(previousItems, parsedItems);
            }

            if (parsedItems.Count == 0) return null;

            var effectiveName = hasExplicitName
                ? parsedName
                : (recentOpenDraft != null && !IsPlaceholderValue(recentOpenDraft.CustomerName)
                    ? recentOpenDraft.CustomerName
                    : parsedName);
            var effectiveRuc = hasExplicitRuc
                ? parsedRuc
                : (recentOpenDraft != null &&
                   !IsPlaceholderValue(recentOpenDraft.ClientRuc) &&
                   CustomerDataValidator.ValidateEcuadorId(recentOpenDraft.ClientRuc).IsValid
                    ? recentOpenDraft.ClientRuc
                    : "N/A");
            var effectiveCity = hasExplicitCity
                ? parsedCity
                : (recentOpenDraft != null && !IsPlaceholderValue(recentOpenDraft.ClientCity)
                    ? recentOpenDraft.ClientCity
                    : "GUAYAQUIL");

            var unpricedCount = parsedItems.Count(i => i.UnitPrice <= 0.0);
            var hasUnpricedItems = unpricedCount > 0;
            var deliveryNote = hasUnpricedItems
                ? "PROFORMA PENDIENTE - COMPLETAR PRECIOS, VALIDAR STOCK Y DESCUENTO EN CRM"
                : "PROFORMA PENDIENTE DE APROBACIÓN - VALIDAR STOCK Y DESCUENTO";
            var itemsLogSummary = string.Join(", ", parsedItems.Select(i => $"{i.Code}x{i.Quantity:0.##}"));

            if (recentOpenDraft != null)
            {
                var draftIvaRate = Math.Clamp(Convert.ToDecimal(recentOpenDraft.IvaRate), 0m, 100m);
                var updatedItemsJson = SerializeItemsJson(parsedItems);

                var nameChanged = !string.Equals((recentOpenDraft.CustomerName ?? "").Trim(), effectiveName.Trim(), StringComparison.Ordinal);
                var rucChanged = !string.Equals((recentOpenDraft.ClientRuc ?? "").Trim(), effectiveRuc.Trim(), StringComparison.OrdinalIgnoreCase);
                var cityChanged = !string.Equals((recentOpenDraft.ClientCity ?? "").Trim(), effectiveCity.Trim(), StringComparison.OrdinalIgnoreCase);
                var itemsChanged = !string.Equals((recentOpenDraft.ItemsJson ?? "").Trim(), updatedItemsJson.Trim(), StringComparison.Ordinal);

                // Sincronizar datos reales hacia Contacts aunque no hayan cambiado otros campos del borrador
                await conversationStore.EnrichContactProfileNonDestructiveAsync(
                    state.CustomerNumber,
                    hasExplicitName ? effectiveName : null,
                    hasExplicitRuc ? effectiveRuc : null,
                    hasExplicitCity ? effectiveCity : null);

                if (!nameChanged && !rucChanged && !cityChanged && !itemsChanged)
                {
                    Console.WriteLine($"[PROFORMA PENDIENTE SIN CAMBIOS] #{recentOpenDraft.QuoteNumber} para {state.CustomerNumber} (se omite re-notificación).");
                    return recentOpenDraft.QuoteNumber;
                }

                var updatedReq = new ProformaRequest(
                    CustomerNumber: state.CustomerNumber,
                    CustomerName: effectiveName,
                    Items: parsedItems,
                    ClientRuc: effectiveRuc,
                    ClientAddress: recentOpenDraft.ClientAddress,
                    ClientCity: effectiveCity,
                    DeliveryNote: deliveryNote,
                    Warranty: "12 MESES",
                    PaymentTerms: string.IsNullOrWhiteSpace(recentOpenDraft.PaymentTerms) ? "CONTADO / POR DEFINIR" : recentOpenDraft.PaymentTerms,
                    AdvisorName: recentOpenDraft.AdvisorName,
                    Status: "pendiente",
                    ValidityDays: recentOpenDraft.ValidityDays > 0 ? recentOpenDraft.ValidityDays : options.ProformaValidityDays,
                    Version: recentOpenDraft.Version,
                    Origin: "sistema",
                    IncludeIva: draftIvaRate > 0m,
                    IvaRate: draftIvaRate,
                    ActorType: "ia",
                    SessionId: string.IsNullOrWhiteSpace(recentOpenDraft.SessionId) ? state.ActiveSessionId : recentOpenDraft.SessionId
                );
                var updatedTotals = proformaService.CalculateTotals(parsedItems, 0.0, 0.0, includeIva: draftIvaRate > 0m, ivaRate: draftIvaRate);

                var updatedOk = await quotationStore.UpdatePendingDraftAsync(
                    recentOpenDraft.Id,
                    effectiveName,
                    effectiveRuc,
                    effectiveCity,
                    updatedItemsJson,
                    updatedTotals.GrossSubtotal,
                    updatedTotals.Discount,
                    updatedTotals.IvaAmount,
                    updatedTotals.Total,
                    deliveryNote,
                    ivaRate: (double)updatedTotals.IvaRate);

                if (updatedOk)
                {
                    var (pdfBytes, _, fileName) = proformaService.GeneratePdf(updatedReq, recentOpenDraft.QuoteNumber, updatedTotals);
                    await quotationStore.RecalculateOpenDealValueAsync(state.CustomerNumber);
                    var upStage = await ResolveActivePipelineStageAsync(state.CustomerNumber, "quote_requested");
                    var recentlyNotified = state.LastNotifiedAt.HasValue &&
                                           (DateTime.UtcNow - state.LastNotifiedAt.Value).TotalSeconds < 120;
                    var sendWhatsAppAlert = itemsChanged || !recentlyNotified;
                    await conversationStore.SetConversationStateAsync(
                        state.CustomerNumber,
                        priority: "high",
                        stage: upStage,
                        handoffReason: $"Proforma pendiente #{recentOpenDraft.QuoteNumber} actualizada desde conversación",
                        markNotified: sendWhatsAppAlert);

                    await NotifyAdvisorDraftAsync(state, recentOpenDraft.QuoteNumber, effectiveName, effectiveRuc, effectiveCity, parsedItems, updatedTotals, pdfBytes, fileName, hasUnpricedItems, unpricedCount, isUpdate: true, sendWhatsAppAlert: sendWhatsAppAlert);
                    Console.WriteLine($"[PROFORMA PENDIENTE ACTUALIZADA] #{recentOpenDraft.QuoteNumber} para {state.CustomerNumber} ({effectiveName}) (items={parsedItems.Count}: {itemsLogSummary}, waAlert={sendWhatsAppAlert}).");
                    return recentOpenDraft.QuoteNumber;
                }
            }

            var req = new ProformaRequest(
                CustomerNumber: state.CustomerNumber,
                CustomerName: effectiveName,
                Items: parsedItems,
                ClientRuc: effectiveRuc,
                ClientCity: effectiveCity,
                DeliveryNote: deliveryNote,
                Warranty: "12 MESES",
                PaymentTerms: "CONTADO / POR DEFINIR",
                AdvisorName: null,
                Status: "pendiente",
                ValidityDays: options.ProformaValidityDays,
                Origin: "sistema",
                ActorType: "ia",
                SessionId: state.ActiveSessionId
            );

            var result = await CreateAndRenderAsync(req);
            await conversationStore.EnrichContactProfileNonDestructiveAsync(
                state.CustomerNumber,
                hasExplicitName ? effectiveName : null,
                hasExplicitRuc ? effectiveRuc : null,
                hasExplicitCity ? effectiveCity : null);
            await quotationStore.RecalculateOpenDealValueAsync(state.CustomerNumber);
            var targetStage = await ResolveActivePipelineStageAsync(state.CustomerNumber, "quote_requested");
            await conversationStore.SetConversationStateAsync(
                state.CustomerNumber,
                priority: "high",
                stage: targetStage,
                handoffReason: hasUnpricedItems
                    ? $"Proforma pendiente #{result.QuoteNumber} con ítems por cotizar en CRM"
                    : $"Proforma pendiente #{result.QuoteNumber} por aprobar",
                markNotified: true);

            await NotifyAdvisorDraftAsync(state, result.QuoteNumber, effectiveName, effectiveRuc, effectiveCity, parsedItems, result.Totals, result.PdfBytes, result.FileName, hasUnpricedItems, unpricedCount, isUpdate: false, sendWhatsAppAlert: true);

            Console.WriteLine($"[PROFORMA PENDIENTE] #{result.QuoteNumber} creada para {state.CustomerNumber} ({effectiveName}) (items={parsedItems.Count}, unpriced={unpricedCount}: {itemsLogSummary}).");
            return result.QuoteNumber;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO PROFORMA PENDIENTE] No se pudo generar proforma pendiente: {ex.Message}");
            return null;
        }
    }

    private async Task NotifyAdvisorDraftAsync(
        ConversationState state,
        string quoteNumber,
        string clientName,
        string clientRuc,
        string clientCity,
        List<ProformaItemInput> parsedItems,
        ProformaTotals totals,
        byte[] pdfBytes,
        string fileName,
        bool hasUnpricedItems,
        int unpricedCount,
        bool isUpdate,
        bool sendWhatsAppAlert = true)
    {
        var shortItems = string.Join(", ", parsedItems.Take(3).Select(i => $"{i.Name} x {i.Quantity:0.##}"));
        var headerTag = isUpdate ? "Actualizada" : "Nueva";
        var ivaLabel = totals.IvaRate > 0m
            ? $"incl. IVA {ProformaPdfService.FormatIvaRate(totals.IvaRate)}%"
            : "sin IVA (0%)";
        var ivaSummaryText = totals.IvaRate > 0m
            ? $"Con IVA ({ProformaPdfService.FormatIvaRate(totals.IvaRate)}%)"
            : "Sin IVA (0%)";
        var tplSummary = hasUnpricedItems
            ? $"Proforma pendiente {headerTag.ToLowerInvariant()} #{quoteNumber} ({ivaSummaryText}, {unpricedCount} item(s) sin precio): {shortItems}. Completa precios y aprueba en CRM."
            : $"Proforma pendiente {headerTag.ToLowerInvariant()} #{quoteNumber} (Total ${totals.Total:0.00} USD, {ivaLabel}): {shortItems}. Aprueba en CRM o responde /aprobar {quoteNumber} 15% (o 0%)";

        await advisorStore.CreateInAppNotificationAsync(
            recipientUserId: state.AssignedAdvisorId,
            recipientRole: state.AssignedAdvisorId.HasValue ? null : "sales_manager",
            type: "pending_quotation",
            customerNumber: state.CustomerNumber,
            title: $"Proforma pendiente #{quoteNumber}",
            body: $"{clientName} — {tplSummary}");

        if (!sendWhatsAppAlert) return;

        var recipients = await advisorStore.ResolveAlertRecipientsAsync(state.AssignedAdvisor);
        if (recipients.Count == 0) return;

        var totalLabel = hasUnpricedItems
            ? $"Subtotal ref. ({ivaLabel}): *${totals.Total:0.00} USD* _({unpricedCount} ítem(s) por cotizar)_"
            : $"Total PVP ref. ({ivaLabel}): *${totals.Total:0.00} USD*";

        var itemsSummary = string.Join("\n", parsedItems.Take(5).Select(i =>
            $"• `{i.Code}` {i.Name} x {i.Quantity:0.##} ({i.Unit}){(i.UnitPrice <= 0 ? " _(precio pendiente)_" : "")}"));
        var proformasLink = $"{options.CrmBaseUrl}/proformas";
        var chatLink = $"{options.CrmBaseUrl}/?chat={Uri.EscapeDataString(state.CustomerNumber)}";

        string advisorPrompt;
        if (hasUnpricedItems)
        {
            advisorPrompt = $"""
                📝 *Proforma Sistema {headerTag} #{quoteNumber}*
                • *Cliente:* {clientName} (`{state.CustomerNumber}`) | *CI/RUC:* {clientRuc} | *Ciudad:* {clientCity}
                • *IVA configurado:* {ivaSummaryText}
                • ⚠️ *Incluye {unpricedCount} ítem(s) fuera de catálogo o con precio por definir ($0.00).*
                {itemsSummary}

                Completa los precios en el CRM antes de aprobar y enviar al cliente:
                Proformas CRM: {proformasLink}
                Chat: {chatLink}
                """;
        }
        else
        {
            advisorPrompt = $"""
                📝 *Aprobar Proforma {headerTag} #{quoteNumber}*
                • *Cliente:* {clientName} (`{state.CustomerNumber}`) | *CI/RUC:* {clientRuc} | *Ciudad:* {clientCity}
                • *Total PVP:* ${totals.Total:0.00} USD ({ivaLabel})
                {itemsSummary}

                *Responde para enviar al cliente o revisa en el CRM:*
                `/aprobar {quoteNumber} 15%` (con IVA)
                `/aprobar {quoteNumber} 0%` (sin IVA)
                `/aprobar {quoteNumber} 15% desc 10`
                `/rechazar {quoteNumber} <motivo>`
                Proformas CRM: {proformasLink}
                """;
        }

        var caption = $"📋 *Proforma Pendiente No. {quoteNumber}* ({clientName})\n{totalLabel}\n⚠️ _NO enviada al cliente todavía._";
        foreach (var recipient in recipients)
        {
            if (!isUpdate)
            {
                await whatsAppClient.SendDocumentAsync(recipient, pdfBytes, fileName, caption);
            }

            var okTpl = false;
            if (!string.IsNullOrWhiteSpace(options.AdvisorTemplateName))
            {
                okTpl = await whatsAppClient.SendTemplateAsync(
                    recipient,
                    options.AdvisorTemplateName,
                    options.AdvisorTemplateLang,
                    clientName,
                    state.CustomerNumber,
                    tplSummary,
                    chatLink);
            }

            if (!okTpl)
            {
                await whatsAppClient.SendTextAsync(recipient, advisorPrompt);
            }
        }
    }

    public async Task<QuotationActionResult> ApproveAndSendAsync(
        string quoteNumber,
        double discountPercent,
        string? customDeliveryNote = null,
        double maxDiscountPercent = 50.0,
        string? approverName = null,
        decimal? ivaRate = null,
        string actorType = "advisor")
    {
        if (discountPercent < 0 || discountPercent > maxDiscountPercent)
        {
            return new QuotationActionResult(
                false,
                $"🚫 Descuento *{discountPercent:0.##}%* supera tu tope autorizado (*{maxDiscountPercent:0.##}%* máx.). Ajusta el porcentaje o solicita autorización de supervisión / CRM.",
                StatusCode: 400);
        }

        await quotationStore.ExpireOverdueQuotationsAsync();
        var q = await quotationStore.GetQuotationByNumberAsync(quoteNumber);
        if (q == null)
        {
            return new QuotationActionResult(false, $"❌ No encontré la proforma `{quoteNumber}`.", StatusCode: 404);
        }
        if (string.Equals(q.Status, "anulado", StringComparison.OrdinalIgnoreCase))
        {
            var latestHist = await quotationStore.GetLatestStatusHistoryMapAsync([q.Id]);
            var reasonCode = latestHist.TryGetValue(q.Id, out var h) ? h.ReasonCode : null;
            var msg = string.Equals(reasonCode, "expired", StringComparison.OrdinalIgnoreCase)
                ? $"⏰ La proforma *#{q.QuoteNumber}* fue anulada por vencimiento. Emite una nueva versión actualizada desde el CRM."
                : $"ℹ️ La proforma *#{q.QuoteNumber}* está en estado `anulado` y no puede aprobarse.";
            return new QuotationActionResult(false, msg, q.TotalAmount, StatusCode: 409);
        }
        if (!string.Equals(q.Status, "pendiente", StringComparison.OrdinalIgnoreCase))
        {
            return new QuotationActionResult(false, $"ℹ️ La proforma *#{q.QuoteNumber}* ya está en estado `{q.Status}` y no requiere aprobación.", q.TotalAmount, StatusCode: 409);
        }

        var jsonOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var parsedItems = JsonSerializer.Deserialize<List<ProformaApiItem>>(q.ItemsJson, jsonOpts) ?? [];
        var items = parsedItems.Select(i => new ProformaItemInput(
            Code: (i.Code ?? "").Trim(),
            Name: (i.Name ?? i.Code ?? "Producto eléctrico").Trim(),
            Quantity: i.Quantity > 0 ? i.Quantity : 1,
            UnitPrice: i.UnitPrice >= 0 ? i.UnitPrice : 0,
            Unit: string.IsNullOrWhiteSpace(i.Unit) ? "Unid." : i.Unit.Trim(),
            Brand: (i.Brand ?? "").Trim()
        )).ToList();

        if (items.Count == 0)
        {
            return new QuotationActionResult(false, $"❌ La proforma *#{q.QuoteNumber}* no contiene ítems válidos.", StatusCode: 400);
        }

        var unpricedCount = items.Count(i => i.UnitPrice <= 0.0);
        if (unpricedCount > 0)
        {
            return new QuotationActionResult(
                false,
                $"⚠️ La proforma *#{q.QuoteNumber}* tiene *{unpricedCount} ítem(s) sin precio ($0.00)* (productos fuera de catálogo o por cotizar). Completa los precios en el CRM ({options.CrmBaseUrl}/proformas) antes de aprobar y enviar al cliente.",
                q.TotalAmount,
                StatusCode: 400);
        }

        var pct = Math.Clamp(discountPercent, 0.0, maxDiscountPercent);
        var effectiveAdvisor = string.IsNullOrWhiteSpace(approverName) ? "Kely Pacalla" : approverName.Trim();
        var effectiveActorType = DatabaseService.NormalizeActorType(actorType);
        var deliveryNote = string.IsNullOrWhiteSpace(customDeliveryNote) ? "TIEMPO DE ENTREGA INMEDIATO" : customDeliveryNote.Trim();
        var validityDays = q.ValidityDays > 0 ? Math.Clamp(q.ValidityDays, 1, 90) : options.ProformaValidityDays;
        var validUntilDisplay = EcuadorTime.NowEcuador.AddDays(validityDays).ToString("dd/MM/yyyy");
        var effectiveIvaRate = Math.Clamp(ivaRate ?? Convert.ToDecimal(q.IvaRate), 0m, 100m);
        var includeIva = effectiveIvaRate > 0m;
        var totals = proformaService.CalculateTotals(items, pct, 0.0, includeIva: includeIva, ivaRate: effectiveIvaRate);

        var req = new ProformaRequest(
            CustomerNumber: q.CustomerNumber,
            CustomerName: q.CustomerName,
            Items: items,
            ClientRuc: q.ClientRuc,
            ClientAddress: q.ClientAddress,
            ClientCity: q.ClientCity,
            DiscountPercent: pct,
            DiscountFixed: 0.0,
            IncludeIva: includeIva,
            DeliveryNote: deliveryNote,
            Warranty: "12 MESES",
            PaymentTerms: q.PaymentTerms,
            AdvisorName: effectiveAdvisor,
            Status: "aprobado",
            ValidityDays: validityDays,
            Version: q.Version,
            IvaRate: effectiveIvaRate,
            ActorType: effectiveActorType
        );

        var (pdfBytes, _, fileName) = proformaService.GeneratePdf(req, q.QuoteNumber, totals);

        var transitioned = await quotationStore.TryTransitionQuotationStatusAsync(
            quoteNumber: q.QuoteNumber,
            expectedStatus: "pendiente",
            newStatus: "aprobado",
            subtotal: totals.GrossSubtotal,
            discount: totals.Discount,
            ivaAmount: totals.IvaAmount,
            totalAmount: totals.Total,
            advisorName: effectiveAdvisor,
            deliveryNote: deliveryNote,
            validityDays: validityDays,
            ivaRate: (double)effectiveIvaRate,
            actorType: effectiveActorType,
            actorName: effectiveAdvisor);

        if (!transitioned)
        {
            return new QuotationActionResult(false, $"ℹ️ La proforma *#{q.QuoteNumber}* ya fue procesada simultáneamente.", totals.Total, StatusCode: 409);
        }

        var ivaLabel = includeIva ? $"incl. IVA {ProformaPdfService.FormatIvaRate(effectiveIvaRate)}%" : "sin IVA (0%)";
        var caption = $"📄 *Cotización Power ElectriMK No. {q.QuoteNumber}*\nTotal ({ivaLabel}): *${totals.Total:0.00} USD*\nVigencia: _{validityDays} días (hasta {validUntilDisplay})_.";
        var sent = await whatsAppClient.SendDocumentAsync(q.CustomerNumber, pdfBytes, fileName, caption);

        var histMsg = $"[Proforma PDF #{q.QuoteNumber} aprobada y enviada - Total: ${totals.Total:0.00} USD ({ivaLabel}){(pct > 0 ? $", Desc. {pct:0.##}%" : "")}]";
        await conversationStore.SaveMessageAsync(
            q.CustomerNumber,
            "agent",
            histMsg,
            mediaUrl: $"/api/proforma/{q.QuoteNumber}",
            mediaType: "application/pdf");
        await conversationStore.SetConversationStateAsync(q.CustomerNumber, botActive: false, priority: "high", stage: "negotiation");
        await conversationStore.UpdateContactLastMessageAsync(q.CustomerNumber, histMsg, resetUnread: true);
        await quotationStore.RecalculateOpenDealValueAsync(q.CustomerNumber);

        var advisorResult = sent
            ? $"✅ Proforma *#{q.QuoteNumber}* aprobada{(pct > 0 ? $" con *{pct:0.##}%* desc." : "")} (Total: *${totals.Total:0.00} USD*, {ivaLabel}, válida hasta {validUntilDisplay}) y enviada a `{q.CustomerNumber}`."
            : $"⚠️ Proforma *#{q.QuoteNumber}* aprobada en sistema (Total: *${totals.Total:0.00} USD*, {ivaLabel}), pero Meta API no confirmó entrega a `{q.CustomerNumber}`.";
        return new QuotationActionResult(true, advisorResult, totals.Total, sent ? "sent_to_whatsapp" : "stored_locally");
    }

    public async Task<QuotationActionResult> CancelAsync(
        string quoteNumber,
        string? reasonCode,
        string? reasonNote = null,
        string? advisorName = null,
        string actorType = "advisor")
    {
        var normalizedReasonCode = (reasonCode ?? string.Empty).Trim().ToLowerInvariant();
        if (!DatabaseService.IsValidCancelReasonCode(normalizedReasonCode))
        {
            return new QuotationActionResult(
                false,
                "❌ Debes indicar un reasonCode válido: client_not_interested, client_new_quote, pending_abandoned o advisor_cancelled.",
                StatusCode: 400);
        }

        var effectiveActor = string.IsNullOrWhiteSpace(advisorName) ? "Kely Pacalla" : advisorName.Trim();
        var effectiveActorType = DatabaseService.NormalizeActorType(actorType);
        var cleanNote = string.IsNullOrWhiteSpace(reasonNote) ? null : reasonNote.Trim();

        var storeRes = await quotationStore.CancelQuotationAsync(
            quoteNumber: quoteNumber,
            reasonCode: normalizedReasonCode,
            reasonNote: cleanNote,
            actorType: effectiveActorType,
            actorName: effectiveActor);

        if (!storeRes.Success)
        {
            return new QuotationActionResult(false, storeRes.Message, StatusCode: storeRes.StatusCode);
        }

        if (!string.IsNullOrWhiteSpace(storeRes.CustomerNumber))
        {
            await quotationStore.RecalculateOpenDealValueAsync(storeRes.CustomerNumber);
            var targetStage = await ResolveActivePipelineStageAsync(storeRes.CustomerNumber, "lead");
            if (string.Equals(targetStage, "lead", StringComparison.OrdinalIgnoreCase))
            {
                await conversationStore.UpdateContactOutcomeAsync(storeRes.CustomerNumber, "lead", dealValue: 0, lostReason: null);
                await conversationStore.SetConversationStateAsync(storeRes.CustomerNumber, priority: "normal", stage: "lead");
                await conversationStore.StartNewSessionAsync(storeRes.CustomerNumber, reason: "quote_cancelled");
            }
            else
            {
                await conversationStore.SetConversationStateAsync(storeRes.CustomerNumber, priority: "high", stage: targetStage);
            }
        }

        var reasonTxt = string.IsNullOrWhiteSpace(cleanNote) ? $" ({normalizedReasonCode})" : $" ({normalizedReasonCode}: _{cleanNote}_)";
        return new QuotationActionResult(true, $"🗑️ Proforma *#{quoteNumber}* anulada{reasonTxt}.", StatusCode: 200);
    }

    public Task<QuotationActionResult> RejectAsync(
        string quoteNumber,
        string? reason = null,
        string? advisorName = null,
        string actorType = "advisor") =>
        CancelAsync(quoteNumber, "advisor_cancelled", reason, advisorName, actorType);

    private async Task<string> ResolveActivePipelineStageAsync(string customerNumber, string fallbackStage)
    {
        var recent = await quotationStore.GetRecentQuotationsForCustomerAsync(customerNumber, limit: 8);
        if (recent.Any(q =>
                string.Equals(q.Status, "aprobado", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(q.SaleOutcome)))
        {
            return "negotiation";
        }
        if (recent.Any(q => string.Equals(q.Status, "pendiente", StringComparison.OrdinalIgnoreCase)))
        {
            return "quote_requested";
        }
        return fallbackStage;
    }

    public async Task<ProformaResult> CreateAndRenderAsync(ProformaRequest req)
    {
        var validityDays = req.ValidityDays > 0 ? Math.Clamp(req.ValidityDays, 1, 90) : options.ProformaValidityDays;
        int? parentQuoteId = null;
        var version = Math.Max(1, req.Version);

        if (!string.IsNullOrWhiteSpace(req.ParentQuoteNumber))
        {
            var parent = await quotationStore.GetQuotationByNumberAsync(req.ParentQuoteNumber);
            if (parent == null)
            {
                throw new InvalidOperationException($"No existe la proforma padre '{req.ParentQuoteNumber}'.");
            }
            if (!string.Equals(parent.Status, "aprobado", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Solo se pueden generar nuevas versiones desde una proforma en estado 'aprobado'. La proforma #{parent.QuoteNumber} está en estado '{parent.Status}'.");
            }
            parentQuoteId = parent.Id;
            version = Math.Max(version, parent.Version + 1);
        }

        var effectiveStatus = string.Equals(req.Status, "aprobado", StringComparison.OrdinalIgnoreCase)
            ? "aprobado"
            : (string.Equals(req.Status, "anulado", StringComparison.OrdinalIgnoreCase) ? "anulado" : "pendiente");
        var isSystemPending = string.Equals(req.Origin, "sistema", StringComparison.OrdinalIgnoreCase) &&
                              effectiveStatus == "pendiente";
        var effectiveAdvisor = isSystemPending
            ? null
            : (string.IsNullOrWhiteSpace(req.AdvisorName) ? null : req.AdvisorName.Trim());
        var effectiveActorType = isSystemPending ? "ia" : DatabaseService.NormalizeActorType(req.ActorType);
        var effectiveActorName = isSystemPending
            ? "AgentePower IA"
            : (!string.IsNullOrWhiteSpace(effectiveAdvisor) ? effectiveAdvisor : "Asesor comercial");

        var effectiveReq = req with
        {
            Status = effectiveStatus,
            AdvisorName = effectiveAdvisor,
            ActorType = effectiveActorType,
            ValidityDays = validityDays,
            Version = version
        };

        var totals = proformaService.CalculateTotals(effectiveReq.Items, effectiveReq.DiscountPercent, effectiveReq.DiscountFixed, effectiveReq.IncludeIva, effectiveReq.IvaRate);
        var itemsJson = SerializeItemsJson(effectiveReq.Items);

        var (qid, quoteNumber) = await quotationStore.CreateQuotationRecordAsync(
            customerNumber: effectiveReq.CustomerNumber,
            customerName: effectiveReq.CustomerName,
            status: effectiveStatus,
            itemsJson: itemsJson,
            subtotal: totals.GrossSubtotal,
            discount: totals.Discount,
            ivaAmount: totals.IvaAmount,
            totalAmount: totals.Total,
            paymentTerms: effectiveReq.PaymentTerms,
            deliveryNote: effectiveReq.DeliveryNote,
            advisorName: effectiveAdvisor,
            clientRuc: effectiveReq.ClientRuc,
            clientCity: effectiveReq.ClientCity,
            clientAddress: effectiveReq.ClientAddress,
            validityDays: validityDays,
            parentQuoteId: parentQuoteId,
            version: version,
            origin: effectiveReq.Origin,
            ivaRate: (double)totals.IvaRate,
            actorType: effectiveActorType,
            actorName: effectiveActorName,
            sessionId: effectiveReq.SessionId
        );

        var (pdfBytes, filePath, fileName) = proformaService.GeneratePdf(effectiveReq, quoteNumber, totals);
        return new ProformaResult(qid, quoteNumber, totals, pdfBytes, filePath, fileName);
    }

    private static string SerializeItemsJson(List<ProformaItemInput> items) =>
        JsonSerializer.Serialize(items.Select(i => new
        {
            code = i.Code,
            name = i.Name,
            brand = i.Brand,
            unit = i.Unit,
            unitPrice = i.UnitPrice,
            quantity = i.Quantity,
            subtotal = Math.Round(Math.Max(0, i.Quantity) * Math.Max(0, i.UnitPrice), 2)
        }));

    private static bool IsPlaceholderValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var v = value.Trim();
        return v.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
               v.Equals("POR DEFINIR", StringComparison.OrdinalIgnoreCase) ||
               v.Equals("-", StringComparison.OrdinalIgnoreCase) ||
               v.Equals("Cliente WhatsApp Directo", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCodePlaceholder(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var v = value.Trim().ToUpperInvariant();
        return v is "S/C" or "SC" or "MANUAL" or "N/A" or "SIN-CODIGO" or "SINCODIGO" or "POR DEFINIR" or "-";
    }

    private static bool IsLikelyModelCode(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || IsCodePlaceholder(value)) return false;
        var v = value.Trim();
        if (v.StartsWith("PEMK-", StringComparison.OrdinalIgnoreCase)) return false;
        if (v.Contains(' ') || v.Length < 3 || v.Length > 24) return false;
        return v.Any(char.IsDigit) && v.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '/' or '.');
    }

    private static string NormalizeCustomUnit(string? rawUnit, string itemName)
    {
        var u = (rawUnit ?? string.Empty).Trim().ToLowerInvariant();
        if (u is "m" or "mt" or "mts" or "mts." or "metro" or "metros") return "Mts.";
        if (u is "rollo" or "rollos") return "Rollo";
        if (u is "caja" or "cajas") return "Caja";
        if (u is "par" or "pares") return "Par";
        if (u is "kit" or "kits" or "juego" or "set") return "Kit";
        if (u is "unid" or "unid." or "unidad" or "unidades" or "pza" or "pzas" or "pieza" or "piezas") return "Unid.";
        if (!string.IsNullOrWhiteSpace(rawUnit)) return rawUnit.Trim();

        var upper = (itemName ?? string.Empty).ToUpperInvariant();
        if (upper.Contains("CABLE ") || upper.Contains("FUNDA ") || upper.Contains("MANGUERA") || upper.Contains("CONDUCTOR"))
        {
            return "Mts.";
        }
        return "Unid.";
    }

    private static readonly string[] KnownElectricalBrands = new[]
    {
        "Schneider Electric", "Schneider", "Square D", "Merlin Gerin", "Telemecanique",
        "ABB", "Siemens", "Sylvania", "Chint", "Eaton", "Danfoss",
        "Philips", "Legrand", "Leviton", "WEG", "Omron", "Bticino", "3M",
        "Panduit", "General Electric", "Dexson", "Veto", "Eagle", "Cembre",
        "Klemsan", "Cabur", "Weidmuller", "Weidmüller", "Phoenix Contact",
        "Allen-Bradley", "Fluke", "APC", "Hubbell", "Belden", "Brady", "DeWalt",
        "Camsco", "Hager"
    };

    private static string InferCustomBrand(string itemName, string customCode = "")
    {
        var combined = $"{itemName} {customCode}".Trim();
        if (combined.Contains("Square D", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Merlin Gerin", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Telemecanique", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("EasyPact", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("TeSys", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Acti9", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Schneider", StringComparison.OrdinalIgnoreCase))
        {
            return "Schneider Electric";
        }

        foreach (var b in KnownElectricalBrands)
        {
            if (combined.Contains(b, StringComparison.OrdinalIgnoreCase))
            {
                return string.Equals(b, "Weidmuller", StringComparison.OrdinalIgnoreCase) ? "Weidmüller" : b;
            }
        }

        var codeUp = (customCode ?? string.Empty).Trim().ToUpperInvariant();
        if (codeUp.StartsWith("LC1D") || codeUp.StartsWith("LC1E") || codeUp.StartsWith("QO") ||
            codeUp.StartsWith("QOL") || codeUp.StartsWith("EZC") || codeUp.StartsWith("A9") ||
            codeUp.StartsWith("NSX") || codeUp.StartsWith("XB2") || codeUp.StartsWith("XB4") ||
            codeUp.StartsWith("XB5") || codeUp.StartsWith("XA2") || codeUp.StartsWith("LRD"))
        {
            return "Schneider Electric";
        }
        if (codeUp.StartsWith("CBC.")) return "Cabur";

        return "Por definir";
    }

    private static string EnrichBareCodeDescription(string codeUpper)
    {
        if (codeUpper.StartsWith("LC1D") || codeUpper.StartsWith("LC1E"))
            return $"Contactor Schneider Electric TeSys {codeUpper}";
        if (codeUpper.StartsWith("QOL"))
            return $"Centro de carga Schneider Electric Square D {codeUpper}";
        if (codeUpper.StartsWith("QO"))
            return $"Breaker enchufable Schneider Electric Square D {codeUpper}";
        if (codeUpper.StartsWith("EZC"))
            return $"Breaker caja moldeada Schneider Electric EasyPact {codeUpper}";
        if (codeUpper.StartsWith("LRD"))
            return $"Relé térmico Schneider Electric TeSys {codeUpper}";
        if (codeUpper.StartsWith("XB") || codeUpper.StartsWith("XA2"))
            return $"Pulsador / Selector industrial Schneider Electric {codeUpper}";
        if (codeUpper.StartsWith("CBC."))
            return $"Bornera de paso riel DIN {codeUpper}";
        return codeUpper;
    }

    private static bool IsWithinHours(string? createdAtRaw, int hours)
    {
        if (string.IsNullOrWhiteSpace(createdAtRaw)) return true;
        if (DateTime.TryParse(createdAtRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return (DateTime.UtcNow - parsed).TotalHours <= hours;
        }
        return true;
    }

    internal static List<ProformaItemInput> ReplaceDraftItems(List<ProformaItemInput> existingItems, List<ProformaItemInput> incomingItems)
    {
        static string NormalizeName(string? name) =>
            string.Join(" ", (name ?? string.Empty).Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

        static bool HasRealCode(ProformaItemInput item) =>
            !string.IsNullOrWhiteSpace(item.Code) && !item.Code.Equals("S/C", StringComparison.OrdinalIgnoreCase);

        var replaced = new List<ProformaItemInput>();
        foreach (var incoming in incomingItems)
        {
            var hasCode = HasRealCode(incoming);
            var normIncomingName = NormalizeName(incoming.Name);

            var effectiveItem = incoming;
            if (effectiveItem.UnitPrice <= 0.0)
            {
                var existingMatch = existingItems.FirstOrDefault(existing =>
                    existing.UnitPrice > 0.0 &&
                    ((hasCode && HasRealCode(existing) &&
                      string.Equals(existing.Code.Trim(), incoming.Code.Trim(), StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrEmpty(normIncomingName) && NormalizeName(existing.Name) == normIncomingName)));
                if (existingMatch != null)
                {
                    effectiveItem = effectiveItem with { UnitPrice = existingMatch.UnitPrice };
                }
            }

            var dupIdx = replaced.FindIndex(item =>
                (hasCode && HasRealCode(item) &&
                 string.Equals(item.Code.Trim(), effectiveItem.Code.Trim(), StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(normIncomingName) && NormalizeName(item.Name) == normIncomingName));

            if (dupIdx >= 0)
            {
                replaced[dupIdx] = effectiveItem;
            }
            else
            {
                replaced.Add(effectiveItem);
            }
        }
        return replaced;
    }

    internal static List<ProformaItemInput> MergeDraftItems(List<ProformaItemInput> existingItems, List<ProformaItemInput> incomingItems)
    {
        static string NormalizeName(string? name) =>
            string.Join(" ", (name ?? string.Empty).Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

        var merged = new List<ProformaItemInput>(existingItems);
        foreach (var incoming in incomingItems)
        {
            var hasCode = !string.IsNullOrWhiteSpace(incoming.Code) && !incoming.Code.Equals("S/C", StringComparison.OrdinalIgnoreCase);
            var normIncomingName = NormalizeName(incoming.Name);

            var idx = merged.FindIndex(existing =>
                (hasCode && !string.IsNullOrWhiteSpace(existing.Code) && !existing.Code.Equals("S/C", StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(existing.Code.Trim(), incoming.Code.Trim(), StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(normIncomingName) && NormalizeName(existing.Name) == normIncomingName));

            if (idx >= 0)
            {
                merged[idx] = incoming;
            }
            else
            {
                merged.Add(incoming);
            }
        }
        return merged;
    }

    private static List<ProformaItemInput> DeserializeItemsFromJson(string? itemsJson)
    {
        if (string.IsNullOrWhiteSpace(itemsJson)) return [];
        try
        {
            var jsonOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var raw = JsonSerializer.Deserialize<List<ProformaApiItem>>(itemsJson, jsonOpts) ?? [];
            return raw
                .Where(i => !string.IsNullOrWhiteSpace(i.Name) || !string.IsNullOrWhiteSpace(i.Code))
                .Select(i => new ProformaItemInput(
                    Code: string.IsNullOrWhiteSpace(i.Code) ? "S/C" : i.Code.Trim(),
                    Name: string.IsNullOrWhiteSpace(i.Name) ? (i.Code ?? "Producto eléctrico").Trim() : i.Name.Trim(),
                    Quantity: i.Quantity > 0 ? i.Quantity : 1.0,
                    UnitPrice: Math.Max(0.0, i.UnitPrice),
                    Unit: string.IsNullOrWhiteSpace(i.Unit) ? "Unid." : i.Unit.Trim(),
                    Brand: string.IsNullOrWhiteSpace(i.Brand) ? "Por definir" : i.Brand.Trim()))
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static (string ItemsSpec, string ClientName, string ClientRuc, string ClientCity, bool HasExplicitName, bool HasExplicitRuc, bool HasExplicitCity)
        ParseProformaDraftSpec(string rawSpec, string defaultClientName)
    {
        var itemsSpec = string.Empty;
        var clientName = string.IsNullOrWhiteSpace(defaultClientName) ? "Por definir" : defaultClientName;
        var clientRuc = "N/A";
        var clientCity = "GUAYAQUIL";
        var hasExplicitName = false;
        var hasExplicitRuc = false;
        var hasExplicitCity = false;

        if (rawSpec.Contains("ITEMS=", StringComparison.OrdinalIgnoreCase) || rawSpec.Contains('|'))
        {
            var orphanItemParts = new List<string>();
            foreach (var part in rawSpec.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
                var key = kv.Length == 2 ? kv[0].Trim().ToUpperInvariant() : string.Empty;
                var val = kv.Length == 2 ? kv[1].Trim() : part.Trim();

                if (key == "ITEMS")
                {
                    if (!IsPlaceholderValue(val) && !val.Equals("MANTENER", StringComparison.OrdinalIgnoreCase))
                    {
                        itemsSpec = val;
                    }
                    continue;
                }
                if (key == "CLIENTE")
                {
                    if (!IsPlaceholderValue(val))
                    {
                        clientName = val;
                        hasExplicitName = true;
                    }
                    continue;
                }
                if (key == "RUC")
                {
                    if (!IsPlaceholderValue(val))
                    {
                        var idCheck = CustomerDataValidator.ValidateEcuadorId(val);
                        if (idCheck.IsValid && !string.IsNullOrWhiteSpace(idCheck.NormalizedValue))
                        {
                            clientRuc = idCheck.NormalizedValue;
                            hasExplicitRuc = true;
                        }
                        else
                        {
                            Console.WriteLine($"[VALIDACION RUC] Identificación inválida descartada en borrador ('{val}'): {idCheck.ErrorReason}");
                            clientRuc = "N/A";
                            hasExplicitRuc = false;
                        }
                    }
                    continue;
                }
                if (key == "CIUDAD")
                {
                    if (!IsPlaceholderValue(val))
                    {
                        clientCity = val.ToUpperInvariant();
                        hasExplicitCity = true;
                    }
                    continue;
                }

                // Segmento de ítem directo sin prefijo "ITEMS=" (ej. "LC1D09BL~...~Unid.=10")
                if (!string.IsNullOrWhiteSpace(part) && !IsPlaceholderValue(part))
                {
                    orphanItemParts.Add(part.Trim());
                }
            }

            if (string.IsNullOrWhiteSpace(itemsSpec) && orphanItemParts.Count > 0)
            {
                itemsSpec = string.Join(";", orphanItemParts);
            }
        }
        else
        {
            itemsSpec = rawSpec.Trim();
        }

        return (itemsSpec, clientName, clientRuc, clientCity, hasExplicitName, hasExplicitRuc, hasExplicitCity);
    }
}
