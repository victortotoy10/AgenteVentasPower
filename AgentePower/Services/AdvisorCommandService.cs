using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AgentePower.Services;

/// <summary>
/// Gobernanza completa de comandos rápidos por WhatsApp para asesores y supervisión (cola compartida, límites de descuento, ventana 24h y auditoría).
/// </summary>
public sealed class AdvisorCommandService(
    IConversationStore conversationStore,
    IQuotationStore quotationStore,
    IAdvisorStore advisorStore,
    QuotationApprovalService quotationService,
    BotResumeService botResumeService,
    IWhatsAppClient whatsAppClient)
{
    private static readonly ConcurrentDictionary<string, DateTime> RecentCommandDedupe = new(StringComparer.OrdinalIgnoreCase);

    public async Task ExecuteAsync(AdvisorProfile advisor, string rawCommand)
    {
        var cleanRaw = (rawCommand ?? string.Empty).Trim();
        var tokens = cleanRaw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return;

        var cmd = tokens[0].ToLowerInvariant();
        var dedupeKey = $"{advisor.PhoneNumber}|{cleanRaw}";
        var nowUtc = DateTime.UtcNow;

        if (cmd is not ("/ayuda" or "/menu" or "/help" or "/pendientes" or "/proformas") &&
            RecentCommandDedupe.TryGetValue(dedupeKey, out var lastRun) &&
            (nowUtc - lastRun).TotalSeconds < 8)
        {
            await whatsAppClient.SendTextAsync(advisor.PhoneNumber, $"⏳ Comando `{cmd}` ya procesado hace un momento (anti-duplicado 8s).");
            return;
        }
        RecentCommandDedupe[dedupeKey] = nowUtc;
        if (RecentCommandDedupe.Count > 200)
        {
            foreach (var oldKey in RecentCommandDedupe.Where(kv => (nowUtc - kv.Value).TotalMinutes > 5).Select(kv => kv.Key).ToList())
            {
                RecentCommandDedupe.TryRemove(oldKey, out _);
            }
        }

        string? auditTarget = null;
        string? auditQuote = null;
        bool auditSuccess = true;
        string auditSummary = "OK";

        async Task ReplyAndAuditAsync(string replyText, bool success = true, string? target = null, string? quote = null)
        {
            auditSuccess = success;
            if (!string.IsNullOrWhiteSpace(target)) auditTarget = target;
            if (!string.IsNullOrWhiteSpace(quote)) auditQuote = quote;
            auditSummary = replyText.Length > 280 ? replyText[..277] + "..." : replyText;
            await whatsAppClient.SendTextAsync(advisor.PhoneNumber, replyText);
            await advisorStore.RecordCommandAuditAsync(
                advisor.PhoneNumber,
                advisor.Name,
                advisor.Role,
                cmd,
                cleanRaw,
                auditTarget,
                auditQuote,
                auditSuccess,
                auditSummary);
        }

        var parts = cleanRaw.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);

        if (cmd is "/ayuda" or "/menu" or "/help")
        {
            var roleLabel = string.Equals(advisor.Role, "supervisor", StringComparison.OrdinalIgnoreCase)
                ? "Supervisor / Gerencia"
                : "Asesor Comercial";
            var ayuda = $"""
                *Comandos Power ElectriMK* ({advisor.Name} · _{roleLabel}_)
                _Tope de descuento:_ *{advisor.MaxDiscountPercent:0.##}%* | _Cola:_ Compartida

                *Consulta*
                • */pendientes* — Clientes en espera/pausa (con ventana 24h).
                • */proformas* — Borradores por aprobar + enviadas vigentes.
                • */ver <num_proforma>* — Detalle de ítems, totales y vigencia.
                • */historial <número>* — Últimos 10 mensajes y notas internas.

                *Proformas y Cierre*
                • */aprobar <num> [desc %]* — Aprobar y enviar PDF (máx. {advisor.MaxDiscountPercent:0.##}%).
                • */rechazar <num> [motivo]* — Descartar borrador.
                • */ganada <num> [monto] [confirmar]* — Cerrar venta (pide `confirmar` si venció).
                • */perdida <num> <motivo>* — Cerrar perdida (*motivo obligatorio*).

                *Control de Chat*
                • */r <num> <mensaje>* — Responder en chat oficial y pausar IA.
                • */nota <num> <texto>* — Guardar nota interna para CRM e IA.
                • */pausar <num>* — Silenciar la IA.
                • */bot <num> [retomar]* — Devolver control a la IA.
                """;
            await ReplyAndAuditAsync(ayuda, success: true);
            return;
        }

        if (cmd == "/pendientes")
        {
            var leads = await conversationStore.GetPendingHandoffLeadsAsync(10);
            if (leads.Count == 0)
            {
                await ReplyAndAuditAsync("No hay conversaciones pendientes de asesor humano en este momento.");
                return;
            }

            var sb = new StringBuilder("*Clientes en gestión / cotización:*\n");
            foreach (var l in leads)
            {
                var estado = l.BotActive ? "IA recopilando" : "HUMANO ACTIVO";
                var window = await FormatWindowBadgeAsync(l.CustomerNumber);
                var preview = l.LastMessage.Length > 55 ? l.LastMessage[..52] + "..." : l.LastMessage;
                sb.AppendLine($"• *{l.Name}* (`{l.CustomerNumber}`) [{estado} | {window}]");
                sb.AppendLine($"  _{preview}_");
            }
            await ReplyAndAuditAsync(sb.ToString().TrimEnd());
            return;
        }

        if (cmd == "/proformas")
        {
            await quotationStore.ExpireOverdueQuotationsAsync();
            var pending = await quotationStore.GetPendingApprovalQuotationsAsync(limit: 10);
            var activeSent = await quotationStore.GetActiveSentQuotationsAsync(limit: 10);

            if (pending.Count == 0 && activeSent.Count == 0)
            {
                await ReplyAndAuditAsync("No hay borradores pendientes ni proformas enviadas vigentes en este momento.");
                return;
            }

            var sb = new StringBuilder();
            if (pending.Count > 0)
            {
                sb.AppendLine("*1) Borradores por aprobar:*");
                foreach (var q in pending)
                {
                    var window = await FormatWindowBadgeAsync(q.CustomerNumber);
                    sb.AppendLine($"• *#{q.QuoteNumber}* — {q.CustomerName} (`{q.CustomerNumber}`) — *${q.TotalAmount:0.00} USD* [{window}]");
                    sb.AppendLine($"  `/ver {q.QuoteNumber}` | `/aprobar {q.QuoteNumber}` | `/rechazar {q.QuoteNumber}`");
                }
            }
            if (activeSent.Count > 0)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine("*2) Enviadas vigentes en negociación:*");
                foreach (var q in activeSent)
                {
                    var validTxt = string.IsNullOrWhiteSpace(q.ValidUntil) ? "7d" : q.ValidUntil[..Math.Min(10, q.ValidUntil.Length)];
                    sb.AppendLine($"• *#{q.QuoteNumber}* — {q.CustomerName} (`{q.CustomerNumber}`) — *${q.TotalAmount:0.00} USD* (vence {validTxt})");
                    sb.AppendLine($"  `/ver {q.QuoteNumber}` | `/ganada {q.QuoteNumber}` | `/perdida {q.QuoteNumber} <motivo>`");
                }
            }
            await ReplyAndAuditAsync(sb.ToString().TrimEnd());
            return;
        }

        if (cmd == "/ver")
        {
            if (tokens.Length < 2)
            {
                await ReplyAndAuditAsync("Uso: */ver <num_proforma>*", success: false);
                return;
            }

            await quotationStore.ExpireOverdueQuotationsAsync();
            var quoteNo = new string(tokens[1].Where(char.IsLetterOrDigit).ToArray());
            var q = await quotationStore.GetQuotationByNumberAsync(quoteNo);
            if (q == null)
            {
                await ReplyAndAuditAsync($"❌ No encontré la proforma `{tokens[1]}`.", success: false, quote: quoteNo);
                return;
            }

            var window = await FormatWindowBadgeAsync(q.CustomerNumber);
            var sb = new StringBuilder();
            sb.AppendLine($"📄 *Proforma #{q.QuoteNumber}* (v{q.Version}) — *{q.Status.ToUpperInvariant()}*");
            sb.AppendLine($"• *Cliente:* {q.CustomerName} (`{q.CustomerNumber}`) [{window}]");
            sb.AppendLine($"• *RUC/CI:* {q.ClientRuc} | *Ciudad:* {q.ClientCity}");
            if (!string.IsNullOrWhiteSpace(q.ValidUntil))
            {
                sb.AppendLine($"• *Vigencia:* {q.ValidUntil} ({q.ValidityDays} días)");
            }
            sb.AppendLine("*Ítems:*");
            foreach (var itemLine in ParseItemsSummary(q.ItemsJson))
            {
                sb.AppendLine(itemLine);
            }
            var ivaLabel = ProformaPdfService.FormatIvaRate(Convert.ToDecimal(q.IvaRate));
            sb.AppendLine($"• *Subtotal:* ${q.Subtotal:0.00} | *Desc:* ${q.Discount:0.00} | *IVA ({ivaLabel}%):* ${q.IvaAmount:0.00}");
            sb.AppendLine($"• *TOTAL:* *${q.TotalAmount:0.00} USD*");

            if (string.Equals(q.Status, "pendiente", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"\n`/aprobar {q.QuoteNumber}` | `/aprobar {q.QuoteNumber} desc 10` | `/rechazar {q.QuoteNumber} <motivo>`");
            }
            else if (string.Equals(q.Status, "aprobado", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"\n`/ganada {q.QuoteNumber}` | `/perdida {q.QuoteNumber} <motivo>`");
            }
            else if (string.Equals(q.Status, "anulado", StringComparison.OrdinalIgnoreCase))
            {
                var histMap = await quotationStore.GetLatestStatusHistoryMapAsync([q.Id]);
                var reasonCode = histMap.TryGetValue(q.Id, out var hist) ? hist.ReasonCode : null;
                if (string.Equals(reasonCode, "expired", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"\n⏰ _Vencida._ Si ya pagó: `/ganada {q.QuoteNumber} confirmar` (o reemite desde CRM).");
                }
                else
                {
                    sb.AppendLine($"\n🗑️ _Anulada_ ({reasonCode ?? "sin motivo"}).");
                }
            }

            await ReplyAndAuditAsync(sb.ToString().TrimEnd(), success: true, target: q.CustomerNumber, quote: q.QuoteNumber);
            return;
        }

        if (cmd == "/aprobar")
        {
            if (tokens.Length < 2)
            {
                await ReplyAndAuditAsync("Uso: */aprobar <num_proforma>* o */aprobar <num_proforma> desc 10*", success: false);
                return;
            }

            var quoteNo = new string(tokens[1].Where(char.IsLetterOrDigit).ToArray());
            var discountPct = 0.0;
            if (tokens.Length >= 4 && tokens[2].Equals("desc", StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(tokens[3].Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out discountPct))
                {
                    await ReplyAndAuditAsync($"Descuento inválido. Usa un porcentaje numérico (máx. *{advisor.MaxDiscountPercent:0.##}%*). Ejemplo: `/aprobar {quoteNo} desc 10`", success: false, quote: quoteNo);
                    return;
                }
            }
            else if (tokens.Length >= 3)
            {
                if (!double.TryParse(tokens[2].TrimEnd('%').Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out discountPct))
                {
                    await ReplyAndAuditAsync($"Descuento inválido. Usa un porcentaje numérico (máx. *{advisor.MaxDiscountPercent:0.##}%*). Ejemplo: `/aprobar {quoteNo} desc 10`", success: false, quote: quoteNo);
                    return;
                }
            }

            var actorType = string.Equals(advisor.Role, "supervisor", StringComparison.OrdinalIgnoreCase)
                ? "sales_manager"
                : "advisor";
            var res = await quotationService.ApproveAndSendAsync(
                quoteNo,
                discountPct,
                maxDiscountPercent: advisor.MaxDiscountPercent,
                approverName: advisor.Name,
                actorType: actorType);
            await ReplyAndAuditAsync(res.Message, success: res.Success, quote: quoteNo);
            return;
        }

        if (cmd == "/rechazar")
        {
            if (tokens.Length < 2)
            {
                await ReplyAndAuditAsync("Uso: */rechazar <num_proforma> [motivo]*", success: false);
                return;
            }

            var quoteNo = new string(tokens[1].Where(char.IsLetterOrDigit).ToArray());
            var reason = tokens.Length >= 3 ? string.Join(' ', tokens.Skip(2)).Trim() : null;
            var actorType = string.Equals(advisor.Role, "supervisor", StringComparison.OrdinalIgnoreCase)
                ? "sales_manager"
                : "advisor";
            var res = await quotationService.RejectAsync(quoteNo, reason, advisor.Name, actorType);
            await ReplyAndAuditAsync(res.Message, success: res.Success, quote: quoteNo);
            return;
        }

        if (cmd is "/ganada" or "/won")
        {
            if (tokens.Length < 2)
            {
                await ReplyAndAuditAsync("Uso: */ganada <num_cliente_o_proforma> [monto] [confirmar]*", success: false);
                return;
            }

            double? customAmount = null;
            bool confirmExpired = false;
            foreach (var tok in tokens.Skip(2))
            {
                if (tok.Equals("confirmar", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("confirm", StringComparison.OrdinalIgnoreCase) ||
                    tok.Equals("forzar", StringComparison.OrdinalIgnoreCase))
                {
                    confirmExpired = true;
                }
                else if (double.TryParse(tok.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedVal) &&
                         parsedVal >= 0)
                {
                    customAmount = parsedVal;
                }
            }

            var res = await quotationService.CloseDealAsync(tokens[1], isWon: true, finalAmount: customAmount, confirmExpired: confirmExpired);
            await ReplyAndAuditAsync(res.Message, success: res.Success, quote: tokens[1]);
            return;
        }

        if (cmd is "/perdida" or "/lost")
        {
            if (tokens.Length < 2)
            {
                await ReplyAndAuditAsync("Uso: */perdida <num_cliente_o_proforma> <motivo>*", success: false);
                return;
            }

            var reason = tokens.Length >= 3 ? string.Join(' ', tokens.Skip(2)).Trim() : string.Empty;
            if (reason.Length < 3)
            {
                await ReplyAndAuditAsync(
                    $"⚠️ En */perdida* debes especificar un *motivo obligatorio*.\nEjemplo: `/perdida {tokens[1]} Precio fuera de presupuesto` o `/perdida {tokens[1]} Sin respuesta`",
                    success: false,
                    quote: tokens[1]);
                return;
            }

            var res = await quotationService.CloseDealAsync(tokens[1], isWon: false, lostReason: reason);
            await ReplyAndAuditAsync(res.Message, success: res.Success, quote: tokens[1]);
            return;
        }

        if (parts.Length < 2)
        {
            await ReplyAndAuditAsync("Falta el número del cliente. Envía */ayuda* para ver ejemplos de uso.", success: false);
            return;
        }

        var targetNumber = await conversationStore.ResolveCustomerNumberAsync(parts[1]);
        if (string.IsNullOrWhiteSpace(targetNumber))
        {
            await ReplyAndAuditAsync($"No pude identificar el número '{parts[1]}'. Ejemplo: `/historial 0991234567`", success: false, target: parts[1]);
            return;
        }

        if (cmd == "/nota")
        {
            if (parts.Length < 3 || string.IsNullOrWhiteSpace(parts[2]))
            {
                await ReplyAndAuditAsync($"Uso correcto: */nota {targetNumber} tu nota interna*", success: false, target: targetNumber);
                return;
            }

            var noteBody = parts[2].Trim();
            var state = await conversationStore.GetConversationStateAsync(targetNumber);
            var ecTime = DateTime.UtcNow.AddHours(-5).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
            var stamp = $"[{ecTime} {advisor.Name}]: {noteBody}";
            var combined = string.IsNullOrWhiteSpace(state.InternalNotes)
                ? stamp
                : $"{state.InternalNotes.Trim()}\n{stamp}";
            if (combined.Length > 1200)
            {
                combined = combined[^1200..];
            }

            await conversationStore.SetConversationStateAsync(targetNumber, internalNotes: combined);
            await ReplyAndAuditAsync($"📝 Nota guardada en el CRM para `{targetNumber}` (visible para el equipo y la IA al reactivar).", success: true, target: targetNumber);
            return;
        }

        if (cmd == "/historial")
        {
            var hist = await conversationStore.GetRecentHistoryAsync(targetNumber, limit: 10);
            var state = await conversationStore.GetConversationStateAsync(targetNumber);
            if (hist.Count == 0)
            {
                await ReplyAndAuditAsync($"No hay historial registrado para `{targetNumber}`.", success: false, target: targetNumber);
                return;
            }

            var window = await FormatWindowBadgeAsync(targetNumber);
            var sb = new StringBuilder();
            sb.AppendLine($"*Historial con {state.Name}* (`{targetNumber}`) [{window}]");
            sb.AppendLine($"Estado: {(state.BotActive ? "IA Activa" : "Humano Activo")} | Etapa: {state.Stage}");
            if (!string.IsNullOrWhiteSpace(state.InternalNotes))
            {
                var notesPreview = state.InternalNotes.Length > 180 ? state.InternalNotes[^180..] : state.InternalNotes;
                sb.AppendLine($"📝 _Notas:_ {notesPreview}");
            }
            sb.AppendLine();
            foreach (var h in hist)
            {
                var tag = h.Role == "user" ? "Cliente" : (h.Role == "agent" ? "Asesor" : "IA");
                var msg = h.Message.Length > 260 ? h.Message[..257] + "..." : h.Message;
                sb.AppendLine($"*{tag}:* {msg}");
            }
            await ReplyAndAuditAsync(sb.ToString().TrimEnd(), success: true, target: targetNumber);
            return;
        }

        if (cmd is "/responder" or "/r")
        {
            if (parts.Length < 3 || string.IsNullOrWhiteSpace(parts[2]))
            {
                await ReplyAndAuditAsync($"Uso correcto: */r {targetNumber} tu mensaje para el cliente*", success: false, target: targetNumber);
                return;
            }

            var mensajeParaCliente = parts[2].Trim();
            var enviado = await whatsAppClient.SendTextAsync(targetNumber, mensajeParaCliente);
            if (enviado)
            {
                await conversationStore.SaveMessageAsync(targetNumber, "agent", mensajeParaCliente);
                await conversationStore.SetConversationStateAsync(targetNumber, botActive: false, priority: "high", stage: "negotiation");
                await conversationStore.UpdateContactLastMessageAsync(targetNumber, mensajeParaCliente, resetUnread: true);
                await ReplyAndAuditAsync($"✅ Enviado a `{targetNumber}` en el mismo chat oficial. IA pausada para ese cliente.", success: true, target: targetNumber);
            }
            else
            {
                await ReplyAndAuditAsync($"⚠️ No se pudo entregar el mensaje a `{targetNumber}` (posible ventana de 24 h cerrada o error de Meta API).", success: false, target: targetNumber);
            }
            return;
        }

        if (cmd == "/pausar")
        {
            await conversationStore.SetConversationStateAsync(targetNumber, botActive: false, handoffReason: $"Pausado manualmente por {advisor.Name}");
            await ReplyAndAuditAsync($"⏸️ IA pausada para `{targetNumber}`. Todos sus nuevos mensajes llegarán sin intervención del bot.", success: true, target: targetNumber);
            return;
        }

        if (cmd is "/bot" or "/activar")
        {
            var forceFollowup = parts.Length >= 3 &&
                                (parts[2].Contains("retomar", StringComparison.OrdinalIgnoreCase) ||
                                 parts[2].Contains("continuar", StringComparison.OrdinalIgnoreCase) ||
                                 parts[2].Contains("seguimiento", StringComparison.OrdinalIgnoreCase));

            var (replied, action, _) = await botResumeService.ResumeAsync(targetNumber, forceFollowup);
            var statusNote = replied
                ? (action == "closed"
                    ? " La IA leyó el historial y envió un cierre cordial al cliente."
                    : " La IA leyó los últimos mensajes y respondió para continuar la venta.")
                : " La IA quedó en espera con los últimos 12 mensajes y contexto CRM cargados.";
            await ReplyAndAuditAsync($"🤖 IA reactivada para `{targetNumber}`.{statusNote}", success: true, target: targetNumber);
            return;
        }

        await ReplyAndAuditAsync($"Comando `{cmd}` no reconocido. Envía */ayuda* para ver los comandos disponibles.", success: false, target: targetNumber);
    }

    private async Task<string> FormatWindowBadgeAsync(string customerNumber)
    {
        var lastUserAt = await conversationStore.GetLastCustomerMessageAtAsync(customerNumber);
        if (!lastUserAt.HasValue) return "⚠️ >24h";
        var hours = (DateTime.UtcNow - lastUserAt.Value).TotalHours;
        return hours < 24.0 ? "🟢 <24h" : "⚠️ >24h";
    }

    private static List<string> ParseItemsSummary(string itemsJson)
    {
        var lines = new List<string>();
        try
        {
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var items = JsonSerializer.Deserialize<List<ProformaApiItem>>(itemsJson, opts) ?? [];
            foreach (var it in items.Take(12))
            {
                var qty = it.Quantity > 0 ? it.Quantity : 1;
                var unit = string.IsNullOrWhiteSpace(it.Unit) ? "Unid." : it.Unit.Trim();
                var code = string.IsNullOrWhiteSpace(it.Code) ? "S/C" : it.Code.Trim();
                var name = string.IsNullOrWhiteSpace(it.Name) ? code : it.Name.Trim();
                if (name.Length > 42) name = name[..39] + "...";
                lines.Add($"• `{code}` x {qty:0.##} ({unit}) — {name} (${it.UnitPrice:0.00})");
            }
            if (items.Count > 12)
            {
                lines.Add($"• _...y {items.Count - 12} ítem(s) más_");
            }
        }
        catch { }
        if (lines.Count == 0) lines.Add("• _(Sin detalle de ítems)_");
        return lines;
    }
}
