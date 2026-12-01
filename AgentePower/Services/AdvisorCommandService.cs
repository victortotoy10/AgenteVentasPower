using System.Globalization;
using System.Text;

namespace AgentePower.Services;

/// <summary>
/// Carril rápido de comandos de la asesora desde WhatsApp (/pendientes, /proformas, /aprobar, /rechazar, /r, /pausar, /bot, /historial).
/// </summary>
public sealed class AdvisorCommandService(
    IConversationStore conversationStore,
    IQuotationStore quotationStore,
    QuotationApprovalService quotationService,
    BotResumeService botResumeService,
    IWhatsAppClient whatsAppClient)
{
    public async Task ExecuteAsync(string advisorNumber, string rawCommand)
    {
        var tokens = rawCommand.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return;

        var cmd = tokens[0].ToLowerInvariant();
        var parts = rawCommand.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);

        if (cmd is "/ayuda" or "/menu" or "/help")
        {
            var ayuda = """
                *Comandos de Asesoría Power ElectriMK*
                • */pendientes* — Ver clientes en espera o pausados.
                • */proformas* — Ver proformas borrador pendientes de aprobación.
                • */aprobar <num>* — Aprobar proforma y enviarla al cliente.
                • */aprobar <num> desc 10* — Aplicar % de descuento y enviar al cliente.
                • */rechazar <num>* — Descartar borrador sin enviar al cliente.
                • */ganada <num_o_proforma> [monto]* — Marcar venta ganada (cierra embudo).
                • */perdida <num_o_proforma> [motivo]* — Marcar oportunidad perdida.
                • */historial <número>* — Ver últimos 10 mensajes del cliente.
                • */r <número> <mensaje>* — Responder al cliente desde el chat oficial (pausa la IA).
                • */pausar <número>* — Silenciar la IA para atender manualmente.
                • */bot <número> [retomar]* — Devolver la conversación a la IA (con seguimiento opcional).
                """;
            await whatsAppClient.SendTextAsync(advisorNumber, ayuda);
            return;
        }

        if (cmd == "/pendientes")
        {
            var leads = await conversationStore.GetPendingHandoffLeadsAsync(10);
            if (leads.Count == 0)
            {
                await whatsAppClient.SendTextAsync(advisorNumber, "No hay conversaciones pendientes de asesor humano en este momento.");
                return;
            }

            var sb = new StringBuilder("*Clientes en gestión / cotización:*\n");
            foreach (var l in leads)
            {
                var estado = l.BotActive ? "IA recopilando" : "HUMANO ACTIVO";
                var preview = l.LastMessage.Length > 60 ? l.LastMessage[..57] + "..." : l.LastMessage;
                sb.AppendLine($"• *{l.Name}* (`{l.CustomerNumber}`) [{estado}]");
                sb.AppendLine($"  _{preview}_");
            }
            await whatsAppClient.SendTextAsync(advisorNumber, sb.ToString().TrimEnd());
            return;
        }

        if (cmd == "/proformas")
        {
            var pending = await quotationStore.GetPendingApprovalQuotationsAsync(limit: 10);
            if (pending.Count == 0)
            {
                await whatsAppClient.SendTextAsync(advisorNumber, "No hay proformas pendientes de aprobación en este momento.");
                return;
            }

            var sb = new StringBuilder("*Proformas borrador por aprobar:*\n");
            foreach (var q in pending)
            {
                sb.AppendLine($"• *#{q.QuoteNumber}* — {q.CustomerName} (`{q.CustomerNumber}`) — *${q.TotalAmount:0.00} USD*");
                sb.AppendLine($"  `/aprobar {q.QuoteNumber}`  |  `/rechazar {q.QuoteNumber}`");
            }
            await whatsAppClient.SendTextAsync(advisorNumber, sb.ToString().TrimEnd());
            return;
        }

        if (cmd == "/aprobar")
        {
            if (tokens.Length < 2)
            {
                await whatsAppClient.SendTextAsync(advisorNumber, "Uso: */aprobar <num_proforma>* o */aprobar <num_proforma> desc 10*");
                return;
            }

            var quoteNo = new string(tokens[1].Where(char.IsLetterOrDigit).ToArray());
            var discountPct = 0.0;
            if (tokens.Length >= 4 && tokens[2].Equals("desc", StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(tokens[3].Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out discountPct) ||
                    discountPct < 0 || discountPct > 60)
                {
                    await whatsAppClient.SendTextAsync(advisorNumber, "Descuento inválido. Usa un porcentaje entre 0 y 60. Ejemplo: `/aprobar 202612000004 desc 10`");
                    return;
                }
            }
            else if (tokens.Length >= 3 && double.TryParse(tokens[2].TrimEnd('%').Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var rawPct) && rawPct >= 0 && rawPct <= 60)
            {
                discountPct = rawPct;
            }

            var res = await quotationService.ApproveAndSendAsync(quoteNo, discountPct);
            await whatsAppClient.SendTextAsync(advisorNumber, res.Message);
            return;
        }

        if (cmd == "/rechazar")
        {
            if (tokens.Length < 2)
            {
                await whatsAppClient.SendTextAsync(advisorNumber, "Uso: */rechazar <num_proforma>*");
                return;
            }

            var quoteNo = new string(tokens[1].Where(char.IsLetterOrDigit).ToArray());
            var res = await quotationService.RejectAsync(quoteNo);
            await whatsAppClient.SendTextAsync(advisorNumber, res.Message);
            return;
        }

        if (cmd is "/ganada" or "/won")
        {
            if (tokens.Length < 2)
            {
                await whatsAppClient.SendTextAsync(advisorNumber, "Uso: */ganada <num_cliente_o_proforma> [monto]*");
                return;
            }

            double? customAmount = null;
            if (tokens.Length >= 3 &&
                double.TryParse(tokens[2].Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedVal) &&
                parsedVal >= 0)
            {
                customAmount = parsedVal;
            }

            var res = await quotationService.CloseDealAsync(tokens[1], isWon: true, finalAmount: customAmount);
            await whatsAppClient.SendTextAsync(advisorNumber, res.Message);
            return;
        }

        if (cmd is "/perdida" or "/lost")
        {
            if (tokens.Length < 2)
            {
                await whatsAppClient.SendTextAsync(advisorNumber, "Uso: */perdida <num_cliente_o_proforma> [motivo]*");
                return;
            }

            var reason = parts.Length >= 3 ? parts[2].Trim() : null;
            var res = await quotationService.CloseDealAsync(tokens[1], isWon: false, lostReason: reason);
            await whatsAppClient.SendTextAsync(advisorNumber, res.Message);
            return;
        }

        if (parts.Length < 2)
        {
            await whatsAppClient.SendTextAsync(advisorNumber, "Falta el número del cliente. Envía */ayuda* para ver ejemplos de uso.");
            return;
        }

        var targetNumber = await conversationStore.ResolveCustomerNumberAsync(parts[1]);
        if (string.IsNullOrWhiteSpace(targetNumber))
        {
            await whatsAppClient.SendTextAsync(advisorNumber, $"No pude identificar el número '{parts[1]}'. Ejemplo: `/historial 0991234567`");
            return;
        }

        if (cmd == "/historial")
        {
            var hist = await conversationStore.GetRecentHistoryAsync(targetNumber, limit: 10);
            var state = await conversationStore.GetConversationStateAsync(targetNumber);
            if (hist.Count == 0)
            {
                await whatsAppClient.SendTextAsync(advisorNumber, $"No hay historial registrado para `{targetNumber}`.");
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine($"*Historial con {state.Name}* (`{targetNumber}`)");
            sb.AppendLine($"Estado: {(state.BotActive ? "IA Activa" : "Humano Activo")} | Etapa: {state.Stage}");
            sb.AppendLine();
            foreach (var h in hist)
            {
                var tag = h.Role == "user" ? "Cliente" : (h.Role == "agent" ? "Asesora" : "IA");
                var msg = h.Message.Length > 260 ? h.Message[..257] + "..." : h.Message;
                sb.AppendLine($"*{tag}:* {msg}");
            }
            await whatsAppClient.SendTextAsync(advisorNumber, sb.ToString().TrimEnd());
            return;
        }

        if (cmd is "/responder" or "/r")
        {
            if (parts.Length < 3 || string.IsNullOrWhiteSpace(parts[2]))
            {
                await whatsAppClient.SendTextAsync(advisorNumber, $"Uso correcto: */r {targetNumber} tu mensaje para el cliente*");
                return;
            }

            var mensajeParaCliente = parts[2].Trim();
            var enviado = await whatsAppClient.SendTextAsync(targetNumber, mensajeParaCliente);
            if (enviado)
            {
                await conversationStore.SaveMessageAsync(targetNumber, "agent", mensajeParaCliente);
                await conversationStore.SetConversationStateAsync(targetNumber, botActive: false, priority: "high", stage: "negotiation");
                await conversationStore.UpdateContactLastMessageAsync(targetNumber, mensajeParaCliente, resetUnread: true);
                await whatsAppClient.SendTextAsync(advisorNumber, $"✅ Enviado a `{targetNumber}` en el mismo chat oficial. IA pausada para ese cliente.");
            }
            else
            {
                await whatsAppClient.SendTextAsync(advisorNumber, $"⚠️ No se pudo entregar el mensaje a `{targetNumber}` (posible ventana de 24 h cerrada o error de Meta API).");
            }
            return;
        }

        if (cmd == "/pausar")
        {
            await conversationStore.SetConversationStateAsync(targetNumber, botActive: false, handoffReason: "Pausado manualmente por asesora");
            await whatsAppClient.SendTextAsync(advisorNumber, $"⏸️ IA pausada para `{targetNumber}`. Todos sus nuevos mensajes te llegarán sin intervención del bot.");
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
            await whatsAppClient.SendTextAsync(advisorNumber, $"🤖 IA reactivada para `{targetNumber}`.{statusNote}");
            return;
        }

        await whatsAppClient.SendTextAsync(advisorNumber, $"Comando `{cmd}` no reconocido. Envía */ayuda* para ver los comandos disponibles.");
    }
}
