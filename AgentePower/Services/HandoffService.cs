using System.Text.RegularExpressions;

namespace AgentePower.Services;

/// <summary>
/// Evalúa disparadores de traspaso a asesor humano y envía alertas dinámicas (con cooldown de 30 minutos).
/// </summary>
public sealed class HandoffService(
    IConversationStore conversationStore,
    IAdvisorStore advisorStore,
    IWhatsAppClient whatsAppClient,
    AgentOptions options)
{
    public async Task PauseForDirectHumanRequestAsync(ConversationState previousState, string customerMessage)
    {
        var numero = previousState.CustomerNumber;
        const string transferMessage =
            "Entendido. Le transferimos de inmediato con un asesor comercial de *Power ElectriMK*, quien le atenderá por este mismo chat en breve.";
        var targetStage = string.Equals(previousState.Stage, "negotiation", StringComparison.OrdinalIgnoreCase)
            ? "negotiation"
            : "quote_requested";

        await whatsAppClient.SendTextAsync(numero, transferMessage);
        await conversationStore.SaveMessageAsync(numero, "model", transferMessage);
        await conversationStore.UpdateContactLastMessageAsync(numero, transferMessage, resetUnread: false);
        await conversationStore.MarkInactivityNudgeSentAsync(numero);

        await conversationStore.SetConversationStateAsync(
            numero,
            botActive: false,
            priority: "high",
            stage: targetStage,
            handoffReason: "Solicitud directa de asesor humano",
            markNotified: true);

        var hist = await conversationStore.GetRecentHistoryAsync(numero, limit: 10);
        var resumen = BuildDeterministicSummary(hist, customerMessage);
        var updated = await conversationStore.GetConversationStateAsync(numero);
        await NotifyAdvisorAsync(updated, "Solicitud directa de asesor humano", resumen, isPaused: true, isClosingSignal: false);
    }

    public async Task EvaluateAndNotifyAsync(
        ConversationState previousState,
        string customerMessage,
        bool isProjectDocument,
        bool triggerCircuitBreaker)
    {
        var numero = previousState.CustomerNumber;
        var pauseReason = "";
        var isImmediatePause = false;
        var isSoftQuote = false;
        var isClosingSignal = false;

        if (triggerCircuitBreaker)
        {
            isImmediatePause = true;
            pauseReason = "Bloqueo de seguridad / Circuit Breaker activado";
        }
        else if (!string.IsNullOrWhiteSpace(customerMessage) && options.ClosingSignalRegex.IsMatch(customerMessage))
        {
            isImmediatePause = true;
            isClosingSignal = true;
            pauseReason = "Señal de cierre / pago u orden de compra";
        }
        else if (isProjectDocument)
        {
            isImmediatePause = true;
            pauseReason = "Cliente envió listado/plano de proyecto (PDF o Excel)";
        }
        else if (!string.IsNullOrWhiteSpace(customerMessage) && options.PauseHandoffRegex.IsMatch(customerMessage))
        {
            isImmediatePause = true;
            pauseReason = "Solicitud directa de asesor humano, crédito, volumen o reclamo";
        }
        else if (previousState.Stage == "quote_requested" &&
                 !string.IsNullOrWhiteSpace(customerMessage) &&
                 options.FollowupDataRegex.IsMatch(customerMessage))
        {
            isSoftQuote = true;
            pauseReason = "Cliente aportó datos de proforma (IA continúa generando borrador)";
        }
        else if (!string.IsNullOrWhiteSpace(customerMessage) && options.QuoteIntentRegex.IsMatch(customerMessage))
        {
            isSoftQuote = true;
            pauseReason = "Intención de cotización / proforma";
        }

        if (!isImmediatePause && !isSoftQuote)
        {
            return;
        }

        var cooledDown = !previousState.LastNotifiedAt.HasValue ||
                         (DateTime.UtcNow - previousState.LastNotifiedAt.Value).TotalMinutes >= 30;
        var upgradingToPause = isImmediatePause && previousState.BotActive;
        var targetStage = isClosingSignal || string.Equals(previousState.Stage, "negotiation", StringComparison.OrdinalIgnoreCase)
            ? "negotiation"
            : "quote_requested";

        if (isImmediatePause)
        {
            if (upgradingToPause && !triggerCircuitBreaker)
            {
                var transferMessage = isClosingSignal
                    ? "Hemos transferido su confirmación a un asesor comercial de *Power ElectriMK*, quien continuará atendiéndole por este mismo chat en breve."
                    : isProjectDocument
                        ? "Hemos transferido su documento a un asesor comercial de *Power ElectriMK*, quien revisará el listado y le atenderá por este mismo chat en breve."
                        : "Hemos transferido su consulta a un asesor comercial de *Power ElectriMK*, quien le atenderá por este mismo chat en breve.";

                await whatsAppClient.SendTextAsync(numero, transferMessage);
                await conversationStore.SaveMessageAsync(numero, "model", transferMessage);
                await conversationStore.UpdateContactLastMessageAsync(numero, transferMessage, resetUnread: false);
                await conversationStore.MarkInactivityNudgeSentAsync(numero);
            }

            await conversationStore.SetConversationStateAsync(
                numero,
                botActive: false,
                priority: "high",
                stage: targetStage,
                handoffReason: pauseReason,
                markNotified: upgradingToPause || cooledDown);
        }
        else
        {
            await conversationStore.SetConversationStateAsync(
                numero,
                priority: "high",
                stage: targetStage,
                handoffReason: pauseReason,
                markNotified: cooledDown);
        }

        if (!upgradingToPause && !cooledDown)
        {
            return;
        }

        var hist = await conversationStore.GetRecentHistoryAsync(numero, limit: 10);
        var resumen = BuildDeterministicSummary(hist, customerMessage);
        var updated = await conversationStore.GetConversationStateAsync(numero);
        await NotifyAdvisorAsync(updated, pauseReason, resumen, isPaused: !updated.BotActive, isClosingSignal);
    }

    public async Task NotifyHumanModeMessageAsync(ConversationState state, string customerMessage)
    {
        var cooledDown = !state.LastNotifiedAt.HasValue ||
                         (DateTime.UtcNow - state.LastNotifiedAt.Value).TotalMinutes >= 30;
        var preview = customerMessage.Length > 200 ? customerMessage[..197] + "..." : customerMessage;
        await advisorStore.CreateInAppNotificationAsync(
            recipientUserId: state.AssignedAdvisorId,
            recipientRole: state.AssignedAdvisorId.HasValue ? null : "sales_manager",
            type: "human_mode_message",
            customerNumber: state.CustomerNumber,
            title: "Mensaje de cliente (IA pausada)",
            body: $"{state.Name}: {preview}");

        var recipients = await advisorStore.ResolveAlertRecipientsAsync(state.AssignedAdvisor);
        if (recipients.Count == 0)
        {
            if (cooledDown)
            {
                await conversationStore.SetConversationStateAsync(state.CustomerNumber, markNotified: true);
            }
            return;
        }
        var link = $"{options.CrmBaseUrl}/?chat={Uri.EscapeDataString(state.CustomerNumber)}";
        var texto = $"📩 *Mensaje de cliente (IA pausada)*\n" +
                    $"Cliente: *{state.Name}* (`{state.CustomerNumber}`)\n" +
                    $"Dice: _{(customerMessage.Length > 300 ? customerMessage[..297] + "..." : customerMessage)}_\n" +
                    $"CRM: {link}\n" +
                    $"Responder rápido: `/r {state.CustomerNumber} Tu respuesta aquí`";

        foreach (var recipient in recipients)
        {
            var sentTpl = false;
            if (cooledDown && !string.IsNullOrWhiteSpace(options.AdvisorTemplateName))
            {
                sentTpl = await whatsAppClient.SendTemplateAsync(
                    recipient,
                    options.AdvisorTemplateName,
                    options.AdvisorTemplateLang,
                    state.Name,
                    state.CustomerNumber,
                    $"Nuevo mensaje en modo humano: {customerMessage}",
                    link);
            }

            if (!sentTpl)
            {
                await whatsAppClient.SendTextAsync(recipient, texto);
            }
        }

        if (cooledDown)
        {
            await conversationStore.SetConversationStateAsync(state.CustomerNumber, markNotified: true);
        }
    }

    private async Task NotifyAdvisorAsync(ConversationState state, string reason, string summary, bool isPaused, bool isClosingSignal = false)
    {
        var link = $"{options.CrmBaseUrl}/?chat={Uri.EscapeDataString(state.CustomerNumber)}";
        var resumenTpl = $"{reason}. {summary}";
        await advisorStore.CreateInAppNotificationAsync(
            recipientUserId: state.AssignedAdvisorId,
            recipientRole: state.AssignedAdvisorId.HasValue ? null : "sales_manager",
            type: isClosingSignal ? "closing_signal" : "handoff_request",
            customerNumber: state.CustomerNumber,
            title: isClosingSignal ? "Posible cierre de venta" : "Traspaso a asesoría",
            body: $"{state.Name}: {resumenTpl}");

        var recipients = await advisorStore.ResolveAlertRecipientsAsync(state.AssignedAdvisor);
        if (recipients.Count == 0) return;
        var estadoTxt = isPaused ? "IA PAUSADA (esperando asesor)" : "IA recopilando datos finales";
        var headerIcon = isClosingSignal ? "💰 *Posible Cierre de Venta — Power ElectriMK*" : "🔔 *Traspaso a Asesoría — Power ElectriMK*";
        var textoAlerta = $"""
            {headerIcon}
            • *Cliente:* {state.Name} (`{state.CustomerNumber}`)
            • *Estado:* {estadoTxt}
            • *Motivo:* {reason}
            • *Resumen:* {summary}
            • *Ver historial en CRM:* {link}

            Comandos rápidos desde aquí:
            `/historial {state.CustomerNumber}`
            `/r {state.CustomerNumber} Hola, le saluda un asesor de Power ElectriMK...`
            """;

        foreach (var recipient in recipients)
        {
            var okTpl = false;
            if (!string.IsNullOrWhiteSpace(options.AdvisorTemplateName))
            {
                okTpl = await whatsAppClient.SendTemplateAsync(
                    recipient,
                    options.AdvisorTemplateName,
                    options.AdvisorTemplateLang,
                    state.Name,
                    state.CustomerNumber,
                    resumenTpl,
                    link);
            }

            if (!okTpl)
            {
                await whatsAppClient.SendTextAsync(recipient, textoAlerta);
            }
        }
    }

    private static string BuildDeterministicSummary(List<ChatRecord> historial, string lastMessage)
    {
        var fallbackItems = historial
            .Where(h => h.Role == "user")
            .TakeLast(3)
            .Select(h => Regex.Replace(h.Message.Replace("\r", " ").Replace("\n", " "), @"\s{2,}", " ").Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s));
        var summary = string.Join(" | ", fallbackItems);
        if (string.IsNullOrWhiteSpace(summary))
        {
            summary = Regex.Replace((lastMessage ?? "").Replace("\r", " ").Replace("\n", " "), @"\s{2,}", " ").Trim();
        }
        return summary.Length > 260 ? summary[..257] + "..." : summary;
    }
}
