using System.Collections.Concurrent;
using System.Threading.Channels;

namespace AgentePower.Services;

/// <summary>
/// Cola FIFO en memoria con aislamiento de concurrencia por número de cliente (semáforos compartidos).
/// </summary>
public sealed class WebhookProcessingQueue
{
    private readonly Channel<WebhookWorkItem> _channel = Channel.CreateUnbounded<WebhookWorkItem>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

    public ConcurrentDictionary<string, SemaphoreSlim> CustomerLocks { get; } = new(StringComparer.Ordinal);

    public ValueTask EnqueueAsync(WebhookWorkItem item, CancellationToken ct = default) =>
        _channel.Writer.WriteAsync(item, ct);

    public IAsyncEnumerable<WebhookWorkItem> ReadAllAsync(CancellationToken ct) =>
        _channel.Reader.ReadAllAsync(ct);
}

/// <summary>
/// Worker nativo ASP.NET Core que consume la cola de webhooks con aislamiento por cliente y carril rápido de asesora.
/// </summary>
public sealed class WebhookQueueWorker(
    WebhookProcessingQueue queue,
    WebhookMessageProcessor processor,
    AgentOptions options,
    ILogger<WebhookQueueWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("WebhookQueueWorker iniciado.");
        try
        {
            await foreach (var item in queue.ReadAllAsync(stoppingToken))
            {
                var rawFrom = item.Message.From ?? "";
                var isAdvisorCmd = !string.IsNullOrWhiteSpace(options.AdvisorWhatsAppNumber) &&
                                   AgentOptions.NormalizeEcuadorPhone(rawFrom) == options.AdvisorWhatsAppNumber &&
                                   item.Message.Type == "text" &&
                                   (item.Message.Text?.Body ?? "").TrimStart().StartsWith('/');
                var lockKey = isAdvisorCmd ? "__ADVISOR_CMD__" : (string.IsNullOrWhiteSpace(rawFrom) ? "__ANON__" : rawFrom);
                var sem = queue.CustomerLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));

                _ = Task.Run(async () =>
                {
                    await sem.WaitAsync(stoppingToken);
                    try
                    {
                        await processor.ProcessAsync(item);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Error procesando mensaje encolado de {From}.", rawFrom);
                    }
                    finally
                    {
                        sem.Release();
                    }
                }, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Apagado controlado del servicio
        }
    }
}

/// <summary>
/// Worker nativo ASP.NET Core para seguimiento preventivo de inactividad (nudge tras N minutos).
/// </summary>
public sealed class InactivityNudgeWorker(
    IConversationStore conversationStore,
    IQuotationStore quotationStore,
    IWhatsAppClient whatsAppClient,
    WebhookProcessingQueue queue,
    AgentOptions options,
    ILogger<InactivityNudgeWorker> logger) : BackgroundService
{
    private const string NudgeMessage =
        "Seguimos atentos a su consulta en *Power ElectriMK*. Cuando guste retomar su cotización, puede escribirnos por este mismo chat.";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.InactivityNudgeMinutes <= 0) return;

        logger.LogInformation("InactivityNudgeWorker iniciado ({Minutes} min).", options.InactivityNudgeMinutes);
        var cycle = 0;
        try
        {
            await quotationStore.ExpireOverdueQuotationsAsync();
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
                cycle++;
                if (cycle % 30 == 0)
                {
                    await quotationStore.ExpireOverdueQuotationsAsync();
                }
                var inactiveNumbers = await conversationStore.GetInactiveBotSessionsAsync(options.InactivityNudgeMinutes, options.AdvisorWhatsAppNumber);
                foreach (var num in inactiveNumbers)
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    var sem = queue.CustomerLocks.GetOrAdd(num, _ => new SemaphoreSlim(1, 1));
                    await sem.WaitAsync(stoppingToken);
                    try
                    {
                        var state = await conversationStore.GetConversationStateAsync(num);
                        if (!state.BotActive) continue;

                        var isClosedOrPendingStage =
                            string.Equals(state.Stage, "won", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(state.Stage, "lost", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(state.Stage, "negotiation", StringComparison.OrdinalIgnoreCase) ||
                            (state.HandoffReason?.StartsWith("Proforma pendiente", StringComparison.OrdinalIgnoreCase) ?? false);
                        if (isClosedOrPendingStage)
                        {
                            await conversationStore.MarkInactivityNudgeSentAsync(num);
                            continue;
                        }

                        var pendingQuotes = await quotationStore.GetPendingApprovalQuotationsAsync(num, limit: 1);
                        if (pendingQuotes.Count > 0)
                        {
                            await conversationStore.MarkInactivityNudgeSentAsync(num);
                            continue;
                        }

                        var sent = await whatsAppClient.SendTextAsync(num, NudgeMessage);
                        if (sent)
                        {
                            await conversationStore.SaveMessageAsync(num, "model", NudgeMessage);
                            await conversationStore.UpdateContactLastMessageAsync(num, NudgeMessage, resetUnread: false);
                            await conversationStore.MarkInactivityNudgeSentAsync(num);
                            Console.WriteLine($"[INACTIVIDAD NUDGE OK] Enviado a {num} tras {options.InactivityNudgeMinutes}m.");
                        }
                        else
                        {
                            await conversationStore.MarkInactivityNudgeSentAsync(num);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[AVISO INACTIVIDAD LOOP] Error con {num}: {ex.Message}");
                    }
                    finally
                    {
                        sem.Release();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Apagado controlado
        }
    }
}
