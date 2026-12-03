using System.Globalization;
using System.Text.Json;

namespace AgentePower.Services;

/// <summary>
/// Flujo completo de proformas PDF: creación directa, borradores pendientes, aprobación con descuento y rechazo.
/// </summary>
public sealed class QuotationApprovalService(
    ICatalogStore catalogStore,
    IConversationStore conversationStore,
    IQuotationStore quotationStore,
    IProformaPdfService proformaService,
    IWhatsAppClient whatsAppClient,
    AgentOptions options)
{
    public async Task<string?> TryCreatePendingDraftAsync(ConversationState state, string rawSpec)
    {
        try
        {
            var (itemsSpec, clientName, clientRuc, clientCity) = ParseProformaDraftSpec(rawSpec, state.Name);

            var parsedItems = new List<ProformaItemInput>();
            foreach (var entry in itemsSpec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var kv = entry.Split('=', 2, StringSplitOptions.TrimEntries);
                if (kv.Length == 0 || string.IsNullOrWhiteSpace(kv[0])) continue;

                var qty = 1.0;
                if (kv.Length == 2 && double.TryParse(kv[1].Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedQty) && parsedQty > 0)
                {
                    qty = Math.Min(parsedQty, 10000);
                }

                var prod = await catalogStore.GetProductByCodeAsync(kv[0]);
                if (prod != null && (prod.Status.Contains("descontinuad", StringComparison.OrdinalIgnoreCase) ||
                                     prod.Status.Contains("obsolet", StringComparison.OrdinalIgnoreCase)))
                {
                    prod = !string.IsNullOrWhiteSpace(prod.SubstituteCode)
                        ? await catalogStore.GetProductByCodeAsync(prod.SubstituteCode)
                        : null;
                }
                if (prod == null || prod.Price <= 0.0) continue;

                var prodUnit = AgentOptions.ResolveCommercialUnit(prod);
                parsedItems.Add(new ProformaItemInput(
                    Code: prod.Code,
                    Name: prod.Name,
                    Quantity: qty,
                    UnitPrice: prod.Price,
                    Unit: prodUnit == "metro" ? "Mts." : prodUnit,
                    Brand: prod.Brand
                ));
            }

            if (parsedItems.Count == 0) return null;

            var req = new ProformaRequest(
                CustomerNumber: state.CustomerNumber,
                CustomerName: clientName,
                Items: parsedItems,
                ClientRuc: clientRuc,
                ClientCity: clientCity,
                DeliveryNote: "BORRADOR PENDIENTE DE APROBACIÓN - VALIDAR STOCK Y DESCUENTO",
                Warranty: "12 MESES",
                PaymentTerms: "CONTADO / POR DEFINIR",
                AdvisorName: "Ing. Kely Pacalla (Borrador IA)",
                Status: "pending_approval",
                ValidityDays: options.ProformaValidityDays,
                Origin: "sistema"
            );

            var result = await CreateAndRenderAsync(req);
            await quotationStore.RecalculateOpenDealValueAsync(state.CustomerNumber);
            var targetStage = await ResolveActivePipelineStageAsync(state.CustomerNumber, "quote_requested");
            await conversationStore.SetConversationStateAsync(
                state.CustomerNumber,
                priority: "high",
                stage: targetStage,
                handoffReason: $"Proforma borrador #{result.QuoteNumber} pendiente de aprobación",
                markNotified: true);

            if (!string.IsNullOrWhiteSpace(options.AdvisorWhatsAppNumber))
            {
                var caption = $"📋 *Proforma Borrador No. {result.QuoteNumber}* ({clientName})\nTotal PVP ref. (incl. IVA 15%): *${result.Totals.Total:0.00} USD*\n⚠️ _NO enviada al cliente todavía._";
                await whatsAppClient.SendDocumentAsync(options.AdvisorWhatsAppNumber, result.PdfBytes, result.FileName, caption);

                var itemsSummary = string.Join("\n", parsedItems.Take(5).Select(i => $"• `{i.Code}` x {i.Quantity:0.##} ({i.Unit})"));
                var link = $"{options.CrmBaseUrl}/?chat={Uri.EscapeDataString(state.CustomerNumber)}";
                var advisorPrompt = $"""
                    📝 *Aprobar Proforma #{result.QuoteNumber}*
                    • *Cliente:* {clientName} (`{state.CustomerNumber}`) | *RUC/CI:* {clientRuc} | *Ciudad:* {clientCity}
                    • *Total PVP:* ${result.Totals.Total:0.00} USD (incl. IVA 15%)
                    {itemsSummary}

                    *Responde para enviar al cliente o revisa en el CRM:*
                    `/aprobar {result.QuoteNumber}`
                    `/aprobar {result.QuoteNumber} desc 10`
                    `/rechazar {result.QuoteNumber}`
                    CRM: {link}
                    """;
                await whatsAppClient.SendTextAsync(options.AdvisorWhatsAppNumber, advisorPrompt);
            }

            Console.WriteLine($"[PROFORMA BORRADOR] #{result.QuoteNumber} creada para {state.CustomerNumber} ({clientName}) y enviada a revisión del asesor.");
            return result.QuoteNumber;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO PROFORMA BORRADOR] No se pudo generar borrador: {ex.Message}");
            return null;
        }
    }

    public async Task<QuotationActionResult> ApproveAndSendAsync(
        string quoteNumber,
        double discountPercent,
        string? customDeliveryNote = null,
        double maxDiscountPercent = 50.0,
        string? approverName = null)
    {
        if (discountPercent < 0 || discountPercent > maxDiscountPercent)
        {
            return new QuotationActionResult(
                false,
                $"🚫 Descuento *{discountPercent:0.##}%* supera tu tope autorizado (*{maxDiscountPercent:0.##}%* máx.). Ajusta el porcentaje o solicita autorización de supervisión / CRM.");
        }

        await quotationStore.ExpireOverdueQuotationsAsync();
        var q = await quotationStore.GetQuotationByNumberAsync(quoteNumber);
        if (q == null)
        {
            return new QuotationActionResult(false, $"❌ No encontré la proforma `{quoteNumber}`.");
        }
        if (string.Equals(q.Status, "expired", StringComparison.OrdinalIgnoreCase))
        {
            return new QuotationActionResult(false, $"⏰ La proforma *#{q.QuoteNumber}* ya expiró (perdió vigencia). Emite una nueva versión actualizada desde el Catálogo CRM.", q.TotalAmount);
        }
        if (!string.Equals(q.Status, "pending_approval", StringComparison.OrdinalIgnoreCase))
        {
            return new QuotationActionResult(false, $"ℹ️ La proforma *#{q.QuoteNumber}* ya está en estado `{q.Status}` y no requiere aprobación.", q.TotalAmount);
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
            return new QuotationActionResult(false, $"❌ La proforma *#{q.QuoteNumber}* no contiene ítems válidos.");
        }

        var pct = Math.Clamp(discountPercent, 0.0, maxDiscountPercent);
        var effectiveAdvisor = string.IsNullOrWhiteSpace(approverName) ? "Ing. Kely Pacalla" : approverName.Trim();
        var deliveryNote = string.IsNullOrWhiteSpace(customDeliveryNote) ? "TIEMPO DE ENTREGA INMEDIATO" : customDeliveryNote.Trim();
        var validityDays = q.ValidityDays > 0 ? Math.Clamp(q.ValidityDays, 1, 90) : options.ProformaValidityDays;
        var validUntilDisplay = DateTime.UtcNow.AddHours(-5).AddDays(validityDays).ToString("dd/MM/yyyy");
        var totals = proformaService.CalculateTotals(items, pct, 0.0, includeIva: true);

        var req = new ProformaRequest(
            CustomerNumber: q.CustomerNumber,
            CustomerName: q.CustomerName,
            Items: items,
            ClientRuc: q.ClientRuc,
            ClientAddress: q.ClientAddress,
            ClientCity: q.ClientCity,
            DiscountPercent: pct,
            DiscountFixed: 0.0,
            IncludeIva: true,
            DeliveryNote: deliveryNote,
            Warranty: "12 MESES",
            PaymentTerms: q.PaymentTerms,
            AdvisorName: effectiveAdvisor,
            Status: "sent",
            ValidityDays: validityDays,
            Version: q.Version
        );

        var (pdfBytes, _, fileName) = proformaService.GeneratePdf(req, q.QuoteNumber, totals);

        var transitioned = await quotationStore.TryTransitionQuotationStatusAsync(
            quoteNumber: q.QuoteNumber,
            expectedStatus: "pending_approval",
            newStatus: "sent",
            subtotal: totals.GrossSubtotal,
            discount: totals.Discount,
            ivaAmount: totals.Iva15,
            totalAmount: totals.Total,
            advisorName: effectiveAdvisor,
            deliveryNote: deliveryNote,
            validityDays: validityDays);

        if (!transitioned)
        {
            return new QuotationActionResult(false, $"ℹ️ La proforma *#{q.QuoteNumber}* ya fue procesada simultáneamente.", totals.Total);
        }

        var caption = $"📄 *Cotización Power ElectriMK No. {q.QuoteNumber}*\nTotal (incl. IVA 15%): *${totals.Total:0.00} USD*\nVigencia: _{validityDays} días (hasta {validUntilDisplay})_.";
        var sent = await whatsAppClient.SendDocumentAsync(q.CustomerNumber, pdfBytes, fileName, caption);

        var histMsg = $"[Proforma PDF #{q.QuoteNumber} aprobada y enviada - Total: ${totals.Total:0.00} USD{(pct > 0 ? $" (Desc. {pct:0.##}%)" : "")}]";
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
            ? $"✅ Proforma *#{q.QuoteNumber}* aprobada{(pct > 0 ? $" con *{pct:0.##}%* desc." : "")} (Total: *${totals.Total:0.00} USD*, válida hasta {validUntilDisplay}) y enviada a `{q.CustomerNumber}`."
            : $"⚠️ Proforma *#{q.QuoteNumber}* aprobada en sistema (Total: *${totals.Total:0.00} USD*), pero Meta API no confirmó entrega a `{q.CustomerNumber}`.";
        return new QuotationActionResult(true, advisorResult, totals.Total, sent ? "sent_to_whatsapp" : "stored_locally");
    }

    public async Task<QuotationActionResult> RejectAsync(string quoteNumber, string? reason = null)
    {
        var q = await quotationStore.GetQuotationByNumberAsync(quoteNumber);
        if (q == null)
        {
            return new QuotationActionResult(false, $"❌ No encontré la proforma `{quoteNumber}`.");
        }
        if (!string.Equals(q.Status, "pending_approval", StringComparison.OrdinalIgnoreCase))
        {
            return new QuotationActionResult(false, $"ℹ️ La proforma *#{q.QuoteNumber}* ya está en estado `{q.Status}`.");
        }

        var cleanReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        var transitioned = await quotationStore.TryTransitionQuotationStatusAsync(
            quoteNumber: q.QuoteNumber,
            expectedStatus: "pending_approval",
            newStatus: "rejected",
            lostReason: cleanReason);

        if (!transitioned)
        {
            return new QuotationActionResult(false, $"ℹ️ La proforma *#{q.QuoteNumber}* ya fue procesada simultáneamente.");
        }

        await quotationStore.RecalculateOpenDealValueAsync(q.CustomerNumber);
        var targetStage = await ResolveActivePipelineStageAsync(q.CustomerNumber, "quote_requested");
        await conversationStore.SetConversationStateAsync(q.CustomerNumber, botActive: false, priority: "high", stage: targetStage);
        var reasonTxt = string.IsNullOrWhiteSpace(cleanReason) ? "" : $" (Motivo: _{cleanReason}_)";
        return new QuotationActionResult(true, $"🗑️ Borrador *#{q.QuoteNumber}* descartado{reasonTxt} (no enviado al cliente). Puedes responder o emitir una nueva desde el CRM para `{q.CustomerNumber}`.");
    }

    private async Task<string> ResolveActivePipelineStageAsync(string customerNumber, string fallbackStage)
    {
        var recent = await quotationStore.GetRecentQuotationsForCustomerAsync(customerNumber, limit: 8);
        return recent.Any(q => string.Equals(q.Status, "sent", StringComparison.OrdinalIgnoreCase))
            ? "negotiation"
            : fallbackStage;
    }

    public async Task<QuotationActionResult> CloseDealAsync(
        string customerOrQuote,
        bool isWon,
        double? finalAmount = null,
        string? lostReason = null,
        bool confirmExpired = false)
    {
        var raw = (customerOrQuote ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new QuotationActionResult(false, "❌ Indica el número del cliente o número de proforma.");
        }

        await quotationStore.ExpireOverdueQuotationsAsync();

        var digitsOrCode = new string(raw.Where(char.IsLetterOrDigit).ToArray());
        var explicitQuote = !string.IsNullOrWhiteSpace(digitsOrCode)
            ? await quotationStore.GetQuotationByNumberAsync(digitsOrCode)
            : null;

        string? targetNumber = explicitQuote?.CustomerNumber
            ?? await conversationStore.ResolveCustomerNumberAsync(raw);

        if (string.IsNullOrWhiteSpace(targetNumber))
        {
            return new QuotationActionResult(false, $"❌ No encontré el cliente o proforma `{raw}`.");
        }

        var state = await conversationStore.GetConversationStateAsync(targetNumber);
        var recentQuotes = await quotationStore.GetRecentQuotationsForCustomerAsync(targetNumber, limit: 8);
        var activeOpenQuotes = recentQuotes
            .Where(q => string.Equals(q.Status, "sent", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(q.Status, "pending_approval", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (explicitQuote == null && activeOpenQuotes.Count >= 2)
        {
            var listTxt = string.Join(" | ", activeOpenQuotes.Select(q => $"`#{q.QuoteNumber}` (${q.TotalAmount:0.00})"));
            var cmdExample = isWon ? $"/ganada {activeOpenQuotes[0].QuoteNumber}" : $"/perdida {activeOpenQuotes[0].QuoteNumber}";
            return new QuotationActionResult(
                false,
                $"ℹ️ *{state.Name}* tiene *{activeOpenQuotes.Count} proformas activas*: {listTxt}. Indica el número exacto de proforma (ej. `{cmdExample}`).");
        }

        var targetQuote = explicitQuote ?? activeOpenQuotes.FirstOrDefault() ?? recentQuotes.FirstOrDefault();

        var isExpiredQuote = targetQuote != null &&
            string.Equals(targetQuote.Status, "expired", StringComparison.OrdinalIgnoreCase);
        if (isWon && isExpiredQuote && !confirmExpired)
        {
            var validUntilTxt = string.IsNullOrWhiteSpace(targetQuote!.ValidUntil) ? "su fecha límite" : targetQuote.ValidUntil;
            return new QuotationActionResult(
                false,
                $"⏰ La proforma *#{targetQuote.QuoteNumber}* venció el *{validUntilTxt}*.\nSi el cliente pagó con autorización previa, confirma explícitamente con:\n`/ganada {targetQuote.QuoteNumber} confirmar`",
                targetQuote.TotalAmount,
                "expired_requires_confirmation");
        }

        var effectiveAmount = finalAmount.HasValue && finalAmount.Value >= 0
            ? finalAmount.Value
            : (targetQuote != null && targetQuote.TotalAmount > 0 ? targetQuote.TotalAmount : state.DealValue);

        var outcomeStatus = isWon ? "won" : "lost";
        if (targetQuote != null &&
            (explicitQuote != null ||
             string.Equals(targetQuote.Status, "pending_approval", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(targetQuote.Status, "sent", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(targetQuote.Status, "expired", StringComparison.OrdinalIgnoreCase)))
        {
            await quotationStore.UpdateQuotationOutcomeAsync(
                targetQuote.Id,
                outcomeStatus,
                effectiveAmount > 0 ? effectiveAmount : null,
                isWon ? null : lostReason);
        }

        var remainingOpenQuotes = activeOpenQuotes
            .Where(q => targetQuote == null || q.Id != targetQuote.Id)
            .ToList();

        if (remainingOpenQuotes.Count > 0)
        {
            await quotationStore.RecalculateOpenDealValueAsync(targetNumber);
            await conversationStore.SetConversationStateAsync(targetNumber, botActive: false, priority: "high", stage: "negotiation");
        }
        else
        {
            await conversationStore.UpdateContactOutcomeAsync(
                targetNumber,
                outcomeStatus,
                effectiveAmount > 0 ? effectiveAmount : null,
                isWon ? null : lostReason);
            await conversationStore.SetConversationStateAsync(targetNumber, botActive: false, priority: "normal");
        }

        var quoteLabel = targetQuote != null && !string.IsNullOrWhiteSpace(targetQuote.QuoteNumber)
            ? $" (Proforma #{targetQuote.QuoteNumber})"
            : string.Empty;

        var remainingNote = remainingOpenQuotes.Count > 0
            ? $" Quedan *{remainingOpenQuotes.Count}* proforma(s) abierta(s) en negociación."
            : string.Empty;

        var expiredNote = isWon && isExpiredQuote && confirmExpired
            ? " _(proforma vencida confirmada)_"
            : string.Empty;

        var message = isWon
            ? $"🏆 *Venta Ganada* registrada para *{state.Name}* (`{targetNumber}`){quoteLabel} por *${effectiveAmount:0.00} USD*{expiredNote}.{remainingNote}"
            : $"📌 Oportunidad marcada como *Perdida* para *{state.Name}* (`{targetNumber}`){quoteLabel}{(string.IsNullOrWhiteSpace(lostReason) ? "" : $" — Motivo: _{lostReason.Trim()}_")}.{remainingNote}";

        return new QuotationActionResult(true, message, effectiveAmount, outcomeStatus);
    }

    public async Task<ProformaResult> CreateAndRenderAsync(ProformaRequest req)
    {
        var validityDays = req.ValidityDays > 0 ? Math.Clamp(req.ValidityDays, 1, 90) : options.ProformaValidityDays;
        int? parentQuoteId = null;
        var version = Math.Max(1, req.Version);

        if (!string.IsNullOrWhiteSpace(req.ParentQuoteNumber))
        {
            var parent = await quotationStore.GetQuotationByNumberAsync(req.ParentQuoteNumber);
            if (parent != null)
            {
                parentQuoteId = parent.Id;
                version = Math.Max(version, parent.Version + 1);
            }
        }

        var effectiveReq = req with
        {
            ValidityDays = validityDays,
            Version = version
        };

        var totals = proformaService.CalculateTotals(effectiveReq.Items, effectiveReq.DiscountPercent, effectiveReq.DiscountFixed, effectiveReq.IncludeIva);
        var itemsJson = JsonSerializer.Serialize(effectiveReq.Items.Select(i => new
        {
            code = i.Code,
            name = i.Name,
            brand = i.Brand,
            unit = i.Unit,
            unitPrice = i.UnitPrice,
            quantity = i.Quantity,
            subtotal = Math.Round(Math.Max(0, i.Quantity) * Math.Max(0, i.UnitPrice), 2)
        }));

        var (qid, quoteNumber) = await quotationStore.CreateQuotationRecordAsync(
            customerNumber: effectiveReq.CustomerNumber,
            customerName: effectiveReq.CustomerName,
            status: effectiveReq.Status,
            itemsJson: itemsJson,
            subtotal: totals.GrossSubtotal,
            discount: totals.Discount,
            ivaAmount: totals.Iva15,
            totalAmount: totals.Total,
            paymentTerms: effectiveReq.PaymentTerms,
            deliveryNote: effectiveReq.DeliveryNote,
            advisorName: effectiveReq.AdvisorName,
            clientRuc: effectiveReq.ClientRuc,
            clientCity: effectiveReq.ClientCity,
            clientAddress: effectiveReq.ClientAddress,
            validityDays: validityDays,
            parentQuoteId: parentQuoteId,
            version: version,
            origin: effectiveReq.Origin
        );

        var (pdfBytes, filePath, fileName) = proformaService.GeneratePdf(effectiveReq, quoteNumber, totals);
        return new ProformaResult(qid, quoteNumber, totals, pdfBytes, filePath, fileName);
    }

    private static (string ItemsSpec, string ClientName, string ClientRuc, string ClientCity) ParseProformaDraftSpec(string rawSpec, string defaultClientName)
    {
        var itemsSpec = rawSpec.Trim();
        var clientName = defaultClientName;
        var clientRuc = "N/A";
        var clientCity = "GUAYAQUIL";

        if (rawSpec.Contains("ITEMS=", StringComparison.OrdinalIgnoreCase) || rawSpec.Contains('|'))
        {
            foreach (var part in rawSpec.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
                if (kv.Length != 2) continue;
                var key = kv[0].Trim().ToUpperInvariant();
                var val = kv[1].Trim();
                if (string.IsNullOrWhiteSpace(val) ||
                    val.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
                    val.Equals("POR DEFINIR", StringComparison.OrdinalIgnoreCase) ||
                    val == "-")
                {
                    continue;
                }

                if (key == "ITEMS") itemsSpec = val;
                else if (key == "CLIENTE") clientName = val;
                else if (key == "RUC") clientRuc = val;
                else if (key == "CIUDAD") clientCity = val.ToUpperInvariant();
            }
        }

        return (itemsSpec, clientName, clientRuc, clientCity);
    }
}
