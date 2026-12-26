namespace AgentePower.Services;

/// <summary>
/// Ejecuta el relevo inteligente cuando la conversación pasa de Asesor Humano a Bot Gemini Activo.
/// </summary>
public sealed class BotResumeService(
    IConversationStore conversationStore,
    IAiAgentService aiAgent,
    IWhatsAppClient whatsAppClient)
{
    public async Task<(bool Replied, string Action, string? ReplyText)> ResumeAsync(
        string customerNumber,
        bool forceFollowup = false)
    {
        await conversationStore.SetConversationStateAsync(customerNumber, botActive: true, priority: "normal", handoffReason: null);

        var (action, replyText) = await aiAgent.GenerateResumeReplyAsync(customerNumber, forceFollowup);
        if (string.IsNullOrWhiteSpace(replyText))
        {
            return (false, action, null);
        }

        var sent = await whatsAppClient.SendTextAsync(customerNumber, replyText);
        if (sent)
        {
            await conversationStore.SaveMessageAsync(customerNumber, "model", replyText);
            await conversationStore.UpdateContactLastMessageAsync(customerNumber, replyText, resetUnread: false);
            if (action == "closed")
            {
                await conversationStore.MarkInactivityNudgeSentAsync(customerNumber);
                await conversationStore.StartNewSessionAsync(customerNumber, reason: "resume_closed");
            }
            return (true, action, replyText);
        }

        return (false, "whatsapp_send_failed", replyText);
    }
}
