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
        var isSupervisor = string.Equals(advisor.Role, "supervisor", StringComparison.OrdinalIgnoreCase);

        if (cmd is "/ayuda" or "/menu" or "/help")
        {
            var roleLabel = isSupervisor
                ? "Supervisor / Gerencia"
                : "Asesor Comercial";
            var scopeLabel = isSupervisor
                ? "Global (todo el equipo)"
                : "Solo clientes y proformas asignados por Gerencia";
            var rejectHelp = isSupervisor
                ? "Anular proforma pendiente o aprobada"
                : "Descartar proforma pendiente asignada";
            var supervisionSection = isSupervisor
                ? """

                *Supervisión*
                • */pausar <num>* — Silenciar la IA manualmente.
                • */bot <num> [retomar]* — Devolver control a la IA.
                """
                : string.Empty;

            var ayuda = $"""
                *Comandos Power ElectriMK* ({advisor.Name} · _{roleLabel}_)
                _Tope de descuento:_ *{advisor.MaxDiscountPercent:0.##}%* | _Alcance:_ {scopeLabel}

                *Consulta*
                • */pendientes* — Clientes en espera/pausa (con ventana 24h).
                • */proformas* — Proformas pendientes por aprobar + aprobadas vigentes.
                • */ver <num_proforma>* — Detalle de ítems, IVA, totales y vigencia.
                • */historial <número>* — Últimos 10 mensajes y notas internas.

                *Proformas*
                • */aprobar <num> <0%|15%> [desc %]* — Aprobar y enviar PDF sin IVA (0%) o con IVA (15%), máx. {advisor.MaxDiscountPercent:0.##}% desc.
                • */rechazar <num> <motivo>* — {rejectHelp} (*motivo obligatorio*).

                *Control de Chat*
                • */r <num> <mensaje>* — Responder en chat oficial y pausar IA.
                • */nota <num> <texto>* — Guardar nota interna para CRM e IA.{supervisionSection}
                """;
            await ReplyAndAuditAsync(ayuda, success: true);
            return;
        }

        if (cmd == "/pendientes")
        {
            var rawLeads = await conversationStore.GetPendingHandoffLeadsAsync(isSupervisor ? 10 : 30);
            var leads = isSupervisor
                ? rawLeads
                : rawLeads.Where(l => CanManageContact(advisor, isSupervisor, l.AssignedAdvisor)).Take(10).ToList();
            if (leads.Count == 0)
            {
                var emptyMsg = isSupervisor
                    ? "No hay conversaciones pendientes de asesor humano en este momento."
                    : "No tienes clientes asignados pendientes en este momento.";
                await ReplyAndAuditAsync(emptyMsg);
                return;
            }

            var sb = new StringBuilder("*Clientes en gestión / cotización:*\n");
            foreach (var l in leads)
            {
                var estado = l.BotActive ? "IA recopilando" : "HUMANO ACTIVO";
                var window = await FormatWindowBadgeAsync(l.CustomerNumber);
                var advisorTag = isSupervisor && !string.IsNullOrWhiteSpace(l.AssignedAdvisor)
                    ? $" | {l.AssignedAdvisor}"
                    : string.Empty;
                var preview = l.LastMessage.Length > 55 ? l.LastMessage[..52] + "..." : l.LastMessage;
                sb.AppendLine($"• *{l.Name}* (`{l.CustomerNumber}`) [{estado} | {window}{advisorTag}]");
                sb.AppendLine($"  _{preview}_");
            }
            await ReplyAndAuditAsync(sb.ToString().TrimEnd());
            return;
        }

        if (cmd == "/proformas")
        {
            await quotationStore.ExpireOverdueQuotationsAsync();
            var rawPending = await quotationStore.GetPendingApprovalQuotationsAsync(limit: 25);
            var rawActive = await quotationStore.GetActiveSentQuotationsAsync(limit: 25);

            var pending = new List<QuotationRecord>();
            foreach (var q in rawPending)
            {
                if (await CanAccessQuotationAsync(advisor, isSupervisor, q))
                {
                    pending.Add(q);
                    if (pending.Count >= 10) break;
                }
            }

            var activeSent = new List<QuotationRecord>();
            foreach (var q in rawActive)
            {
                if (await CanAccessQuotationAsync(advisor, isSupervisor, q))
                {
                    activeSent.Add(q);
                    if (activeSent.Count >= 10) break;
                }
            }

            if (pending.Count == 0 && activeSent.Count == 0)
            {
                await ReplyAndAuditAsync("No hay proformas pendientes ni proformas aprobadas vigentes en tu alcance en este momento.");
                return;
            }

            var sb = new StringBuilder();
            if (pending.Count > 0)
            {
                sb.AppendLine("*1) Proformas pendientes por aprobar:*");
                foreach (var q in pending)
                {
                    var window = await FormatWindowBadgeAsync(q.CustomerNumber);
                    var ivaTag = FormatIvaShortTag(q.IvaRate);
                    sb.AppendLine($"• *#{q.QuoteNumber}* — {q.CustomerName} (`{q.CustomerNumber}`) — *${q.TotalAmount:0.00} USD* [{ivaTag} | {window}]");
                    sb.AppendLine($"  `/ver {q.QuoteNumber}` | `/aprobar {q.QuoteNumber} 15%` | `/aprobar {q.QuoteNumber} 0%` | `/rechazar {q.QuoteNumber} <motivo>`");
                }
            }
            if (activeSent.Count > 0)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine("*2) Proformas aprobadas vigentes:*");
                foreach (var q in activeSent)
                {
                    var validTxt = FormatEcuadorDate(q.ValidUntil);
                    var ivaTag = FormatIvaShortTag(q.IvaRate);
                    sb.AppendLine($"• *#{q.QuoteNumber}* — {q.CustomerName} (`{q.CustomerNumber}`) — *${q.TotalAmount:0.00} USD* [{ivaTag}] (vence {validTxt})");
                    sb.AppendLine($"  `/ver {q.QuoteNumber}`");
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
            if (!await CanAccessQuotationAsync(advisor, isSupervisor, q))
            {
                var ownerName = string.IsNullOrWhiteSpace(q.AdvisorName) ? "Gerencia Comercial" : q.AdvisorName;
                await ReplyAndAuditAsync($"🚫 La proforma *#{q.QuoteNumber}* está fuera de tu asignación ({ownerName}). Solicita asignación a Gerencia Comercial.", success: false, target: q.CustomerNumber, quote: q.QuoteNumber);
                return;
            }

            var window = await FormatWindowBadgeAsync(q.CustomerNumber);
            var sb = new StringBuilder();
            sb.AppendLine($"📄 *Proforma #{q.QuoteNumber}* — *{q.Status.ToUpperInvariant()}*");
            sb.AppendLine($"• *Cliente:* {q.CustomerName} (`{q.CustomerNumber}`) [{window}]");
            sb.AppendLine($"• *RUC/CI:* {q.ClientRuc} | *Ciudad:* {q.ClientCity}");
            if (!string.IsNullOrWhiteSpace(q.ValidUntil))
            {
                sb.AppendLine($"• *Vigencia:* {FormatEcuadorDate(q.ValidUntil)} ({q.ValidityDays} días)");
            }
            sb.AppendLine("*Ítems:*");
            foreach (var itemLine in ParseItemsSummary(q.ItemsJson))
            {
                sb.AppendLine(itemLine);
            }
            var ivaLabel = ProformaPdfService.FormatIvaRate(Convert.ToDecimal(q.IvaRate));
            var ivaLine = q.IvaRate > 0
                ? $"Con IVA ({ivaLabel}%): ${q.IvaAmount:0.00}"
                : "Sin IVA (0%)";
            sb.AppendLine($"• *Subtotal:* ${q.Subtotal:0.00} | *Desc:* ${q.Discount:0.00}");
            sb.AppendLine($"• *IVA:* {ivaLine}");
            sb.AppendLine($"• *TOTAL:* *${q.TotalAmount:0.00} USD*");

            if (string.Equals(q.Status, "pendiente", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"\n`/aprobar {q.QuoteNumber} 15%` | `/aprobar {q.QuoteNumber} 0%` | `/aprobar {q.QuoteNumber} 15% desc 10` | `/rechazar {q.QuoteNumber} <motivo>`");
            }
            else if (string.Equals(q.Status, "aprobado", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine("\n✅ _Enviada vigente._ Para emitir una nueva versión o anularla, gestiona desde el CRM.");
            }
            else if (string.Equals(q.Status, "anulado", StringComparison.OrdinalIgnoreCase))
            {
                var histMap = await quotationStore.GetLatestStatusHistoryMapAsync([q.Id]);
                var reasonCode = histMap.TryGetValue(q.Id, out var hist) ? hist.ReasonCode : null;
                if (string.Equals(reasonCode, "expired", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("\n⏰ _Vencida._ Reemite una nueva versión desde el CRM si el cliente desea continuar.");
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
                await ReplyAndAuditAsync("Uso: */aprobar <num_proforma> <0%|15%> [desc %]*\nEjemplos:\n• `/aprobar 202612000010 15%`\n• `/aprobar 202612000010 0%`\n• `/aprobar 202612000010 15% desc 10`", success: false);
                return;
            }

            var quoteNo = new string(tokens[1].Where(char.IsLetterOrDigit).ToArray());
            decimal? parsedIvaRate = null;
            var discountPct = 0.0;
            string? parseError = null;

            for (int i = 2; i < tokens.Length; i++)
            {
                var tok = tokens[i].Trim();
                if (tok.Equals("desc", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= tokens.Length ||
                        !double.TryParse(tokens[i + 1].TrimEnd('%').Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out discountPct))
                    {
                        parseError = $"Descuento inválido. Usa un porcentaje numérico (máx. *{advisor.MaxDiscountPercent:0.##}%*). Ejemplo: `/aprobar {quoteNo} 15% desc 10`";
                        break;
                    }
                    i++;
                    continue;
                }

                var normalizedIvaTok = tok.TrimEnd('%').Replace(',', '.');
                if (normalizedIvaTok is "0" or "0.0" or "0.00")
                {
                    parsedIvaRate = 0m;
                    continue;
                }
                if (normalizedIvaTok is "15" or "15.0" or "15.00")
                {
                    parsedIvaRate = 15m;
                    continue;
                }

                parseError = $"Parámetro no válido: `{tok}`.\nDebes indicar *15%* (con IVA) o *0%* (sin IVA), y si aplicas descuento usa `desc <porcentaje>`.\nEjemplo: `/aprobar {quoteNo} 15% desc 10`";
                break;
            }

            if (parseError != null)
            {
                await ReplyAndAuditAsync(parseError, success: false, quote: quoteNo);
                return;
            }

            if (!parsedIvaRate.HasValue)
            {
                await ReplyAndAuditAsync(
                    $"Debes indicar el IVA al aprobar (*15%* con IVA o *0%* sin IVA):\n• `/aprobar {quoteNo} 15%`\n• `/aprobar {quoteNo} 0%`\n• Con descuento: `/aprobar {quoteNo} 15% desc 10`",
                    success: false,
                    quote: quoteNo);
                return;
            }

            var existingQuote = await quotationStore.GetQuotationByNumberAsync(quoteNo);
            if (existingQuote != null)
            {
                var contactState = await conversationStore.GetConversationStateAsync(existingQuote.CustomerNumber);
                if (!isSupervisor &&
                    !CanManageContact(advisor, isSupervisor, contactState.AssignedAdvisor) &&
                    NormalizeAdvisorKey(existingQuote.AdvisorName) != NormalizeAdvisorKey(advisor.Name))
                {
                    var ownerLabel = string.IsNullOrWhiteSpace(contactState.AssignedAdvisor)
                        ? (string.IsNullOrWhiteSpace(existingQuote.AdvisorName) ? "Gerencia Comercial" : existingQuote.AdvisorName)
                        : contactState.AssignedAdvisor;
                    await ReplyAndAuditAsync(
                        $"🚫 Solo lectura: el cliente de la proforma *#{existingQuote.QuoteNumber}* está asignado a *{ownerLabel}*. Solicita asignación a Gerencia Comercial para aprobarla.",
                        success: false,
                        target: existingQuote.CustomerNumber,
                        quote: existingQuote.QuoteNumber);
                    return;
                }
            }

            var actorType = isSupervisor ? "sales_manager" : "advisor";
            var res = await quotationService.ApproveAndSendAsync(
                quoteNo,
                discountPct,
                maxDiscountPercent: advisor.MaxDiscountPercent,
                approverName: advisor.Name,
                ivaRate: parsedIvaRate.Value,
                actorType: actorType);
            await ReplyAndAuditAsync(res.Message, success: res.Success, target: existingQuote?.CustomerNumber, quote: quoteNo);
            return;
        }

        if (cmd == "/rechazar")
        {
            if (tokens.Length < 2)
            {
                await ReplyAndAuditAsync("Uso: */rechazar <num_proforma> <motivo>*", success: false);
                return;
            }

            var quoteNo = new string(tokens[1].Where(char.IsLetterOrDigit).ToArray());
            var reason = tokens.Length >= 3 ? string.Join(' ', tokens.Skip(2)).Trim() : string.Empty;
            if (reason.Length < 3)
            {
                await ReplyAndAuditAsync(
                    $"⚠️ En */rechazar* debes indicar un *motivo obligatorio*.\nEjemplo: `/rechazar {quoteNo} Cliente desistió`",
                    success: false,
                    quote: quoteNo);
                return;
            }

            var existingQuote = await quotationStore.GetQuotationByNumberAsync(quoteNo);
            if (existingQuote != null)
            {
                var contactState = await conversationStore.GetConversationStateAsync(existingQuote.CustomerNumber);
                if (!isSupervisor &&
                    !CanManageContact(advisor, isSupervisor, contactState.AssignedAdvisor) &&
                    NormalizeAdvisorKey(existingQuote.AdvisorName) != NormalizeAdvisorKey(advisor.Name))
                {
                    var ownerLabel = string.IsNullOrWhiteSpace(contactState.AssignedAdvisor)
                        ? (string.IsNullOrWhiteSpace(existingQuote.AdvisorName) ? "Gerencia Comercial" : existingQuote.AdvisorName)
                        : contactState.AssignedAdvisor;
                    await ReplyAndAuditAsync(
                        $"🚫 Solo lectura: el cliente de la proforma *#{existingQuote.QuoteNumber}* está asignado a *{ownerLabel}*. Solicita asignación a Gerencia Comercial.",
                        success: false,
                        target: existingQuote.CustomerNumber,
                        quote: existingQuote.QuoteNumber);
                    return;
                }

                if (!isSupervisor && !string.Equals(existingQuote.Status, "pendiente", StringComparison.OrdinalIgnoreCase))
                {
                    await ReplyAndAuditAsync(
                        $"🚫 Como Asesor Comercial solo puedes usar */rechazar* en proformas *pendientes*. Para anular una proforma *{existingQuote.Status}*, solicita a Gerencia Comercial o hazlo desde el CRM.",
                        success: false,
                        target: existingQuote.CustomerNumber,
                        quote: existingQuote.QuoteNumber);
                    return;
                }
            }

            var actorType = isSupervisor ? "sales_manager" : "advisor";
            var res = await quotationService.RejectAsync(quoteNo, reason, advisor.Name, actorType);
            await ReplyAndAuditAsync(res.Message, success: res.Success, target: existingQuote?.CustomerNumber, quote: quoteNo);
            return;
        }

        if (cmd is not ("/nota" or "/historial" or "/responder" or "/r" or "/pausar" or "/bot" or "/activar"))
        {
            await ReplyAndAuditAsync($"Comando `{cmd}` no reconocido. Envía */ayuda* para ver los comandos disponibles.", success: false);
            return;
        }

        if (cmd is "/pausar" or "/bot" or "/activar" && !isSupervisor)
        {
            await ReplyAndAuditAsync($"🚫 Solo Gerencia Comercial (supervisor) puede usar *{cmd}*. Para atender al cliente usa */r <num> <mensaje>* (pausa la IA automáticamente).", success: false);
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

        if (cmd is "/nota" or "/responder" or "/r" or "/pausar" or "/bot" or "/activar" &&
            !await conversationStore.ContactExistsAsync(targetNumber))
        {
            await ReplyAndAuditAsync($"❌ No encontré ningún contacto registrado con el número `{parts[1]}`.", success: false, target: parts[1]);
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
            if (!CanManageContact(advisor, isSupervisor, state.AssignedAdvisor))
            {
                var ownerLabel = string.IsNullOrWhiteSpace(state.AssignedAdvisor) ? "Gerencia Comercial" : state.AssignedAdvisor;
                await ReplyAndAuditAsync($"🚫 Solo lectura: *{state.Name}* está asignado a *{ownerLabel}*. Solicita asignación a Gerencia Comercial para guardar notas.", success: false, target: targetNumber);
                return;
            }
            var ecTime = DateTime.UtcNow.AddHours(-5).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
            var stamp = $"[{ecTime} {advisor.Name}]: {noteBody}";
            var combined = string.IsNullOrWhiteSpace(state.InternalNotes)
                ? stamp
                : $"{state.InternalNotes.Trim()}\n{stamp}";
            var truncated = combined.Length > 1200;
            if (truncated)
            {
                combined = combined[^1200..];
            }

            await conversationStore.SetConversationStateAsync(targetNumber, internalNotes: combined);
            var truncNote = truncated
                ? "\n_(Aviso: se recortaron las notas más antiguas por superar el límite de 1,200 caracteres)._"
                : string.Empty;
            await ReplyAndAuditAsync($"📝 Nota guardada en el CRM para `{targetNumber}` (visible para el equipo y la IA al reactivar).{truncNote}", success: true, target: targetNumber);
            return;
        }

        if (cmd == "/historial")
        {
            var state = await conversationStore.GetConversationStateAsync(targetNumber);
            if (!CanManageContact(advisor, isSupervisor, state.AssignedAdvisor))
            {
                await ReplyAndAuditAsync("🚫 Acceso denegado: este cliente no está asignado a tu usuario. Solicita asignación a Gerencia Comercial.", success: false, target: targetNumber);
                return;
            }
            var hist = await conversationStore.GetRecentHistoryAsync(targetNumber, limit: 10);
            if (hist.Count == 0)
            {
                await ReplyAndAuditAsync($"No hay historial registrado para `{targetNumber}`.", success: false, target: targetNumber);
                return;
            }

            var window = await FormatWindowBadgeAsync(targetNumber);
            var ownerTxt = string.IsNullOrWhiteSpace(state.AssignedAdvisor) ? "Gerencia Comercial" : state.AssignedAdvisor;
            var accessTxt = CanManageContact(advisor, isSupervisor, state.AssignedAdvisor) ? "Gestión habilitada" : "Solo lectura";
            var sb = new StringBuilder();
            sb.AppendLine($"*Historial con {state.Name}* (`{targetNumber}`) [{window}]");
            sb.AppendLine($"Estado: {(state.BotActive ? "IA Activa" : "Humano Activo")} | Etapa: {state.Stage}");
            sb.AppendLine($"Asesor asignado: *{ownerTxt}* ({accessTxt})");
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

            var state = await conversationStore.GetConversationStateAsync(targetNumber);
            if (!CanManageContact(advisor, isSupervisor, state.AssignedAdvisor))
            {
                var ownerLabel = string.IsNullOrWhiteSpace(state.AssignedAdvisor) ? "Gerencia Comercial" : state.AssignedAdvisor;
                await ReplyAndAuditAsync($"🚫 Solo lectura: *{state.Name}* (`{targetNumber}`) está asignado a *{ownerLabel}*. Solicita asignación a Gerencia Comercial para responderle.", success: false, target: targetNumber);
                return;
            }

            var mensajeParaCliente = parts[2].Trim();
            var enviado = await whatsAppClient.SendTextAsync(targetNumber, mensajeParaCliente);
            if (enviado)
            {
                await conversationStore.SaveMessageAsync(targetNumber, "agent", mensajeParaCliente);
                await conversationStore.SetConversationStateAsync(targetNumber, botActive: false, priority: "high");
                await conversationStore.AdvanceStageIfEarlierAsync(targetNumber, "technical_advice");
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

    private static string NormalizeAdvisorKey(string? name)
    {
        var raw = (name ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        raw = System.Text.RegularExpressions.Regex.Replace(raw, @"\s+", " ");
        raw = System.Text.RegularExpressions.Regex.Replace(raw, @"^(ing\.?|lcdo\.?|lcda\.?|sr\.?|sra\.?)\s+", "");
        return raw.Trim();
    }

    private static bool CanManageContact(AdvisorProfile advisor, bool isSupervisor, string? assignedAdvisor)
    {
        if (isSupervisor) return true;
        if (string.IsNullOrWhiteSpace(assignedAdvisor)) return false;
        return NormalizeAdvisorKey(assignedAdvisor) == NormalizeAdvisorKey(advisor.Name);
    }

    private async Task<bool> CanAccessQuotationAsync(AdvisorProfile advisor, bool isSupervisor, QuotationRecord q)
    {
        if (isSupervisor) return true;
        if (!string.IsNullOrWhiteSpace(q.AdvisorName) &&
            NormalizeAdvisorKey(q.AdvisorName) == NormalizeAdvisorKey(advisor.Name))
        {
            return true;
        }
        var contactState = await conversationStore.GetConversationStateAsync(q.CustomerNumber);
        return CanManageContact(advisor, isSupervisor, contactState.AssignedAdvisor);
    }

    private static string FormatIvaShortTag(double ivaRate)
    {
        var dec = Convert.ToDecimal(ivaRate);
        return dec > 0m ? $"IVA {ProformaPdfService.FormatIvaRate(dec)}%" : "Sin IVA";
    }

    private static string FormatEcuadorDate(string? rawDate)
    {
        if (string.IsNullOrWhiteSpace(rawDate)) return "—";
        var trimmed = rawDate.Trim();
        if (trimmed.Length == 10 &&
            DateTime.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exactDate))
        {
            return exactDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }
        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utcDt))
        {
            return utcDt.AddHours(-5).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }
        return trimmed[..Math.Min(10, trimmed.Length)];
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
