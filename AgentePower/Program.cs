using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi.Models;
using AgentePower;
using AgentePower.Services;

var startedAtUtc = DateTime.UtcNow;
var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);
});

// =========================================================================
// Inyección de Dependencias (DIP / ISP)
// =========================================================================
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "AgentePower API",
        Version = "v1",
        Description = "API HTTP/REST Nivel 2 (Richardson) — Agente Comercial WhatsApp, Proformas y Telemetría Power ElectriMK"
    });
});
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = ctx =>
    {
        if (!ctx.ProblemDetails.Extensions.ContainsKey("success"))
        {
            ctx.ProblemDetails.Extensions["success"] = false;
        }
        if (!ctx.ProblemDetails.Extensions.ContainsKey("error"))
        {
            ctx.ProblemDetails.Extensions["error"] = ctx.ProblemDetails.Detail ?? ctx.ProblemDetails.Title;
        }
    };
});
builder.Services.AddHttpClient();

builder.Services.AddSingleton<AgentOptions>();
builder.Services.AddSingleton<DatabaseService>();
builder.Services.AddSingleton<ICatalogStore>(sp => sp.GetRequiredService<DatabaseService>());
builder.Services.AddSingleton<IConversationStore>(sp => sp.GetRequiredService<DatabaseService>());
builder.Services.AddSingleton<IQuotationStore>(sp => sp.GetRequiredService<DatabaseService>());
builder.Services.AddSingleton<IAdvisorStore>(sp => sp.GetRequiredService<DatabaseService>());

builder.Services.AddSingleton<ISecurityService, SecurityService>();
builder.Services.AddSingleton<IProformaPdfService, ProformaPdfService>();
builder.Services.AddSingleton<IMediaStorageService, LocalMediaStorageService>();
builder.Services.AddSingleton<IWhatsAppClient, WhatsAppCloudClient>();
builder.Services.AddSingleton<IAiAgentService, GeminiAiAgentService>();

builder.Services.AddSingleton<QuotationApprovalService>();
builder.Services.AddSingleton<HandoffService>();
builder.Services.AddSingleton<BotResumeService>();
builder.Services.AddSingleton<AdvisorCommandService>();
builder.Services.AddSingleton<WebhookMessageProcessor>();
builder.Services.AddSingleton<WebhookProcessingQueue>();

builder.Services.AddHostedService<WebhookQueueWorker>();
builder.Services.AddHostedService<InactivityNudgeWorker>();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, _) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = "60";
        var result = ApiResponses.Problem(
            context.HttpContext.Request,
            StatusCodes.Status429TooManyRequests,
            "Límite de peticiones excedido. Intenta nuevamente en 60 segundos.");
        await result.ExecuteAsync(context.HttpContext);
    };
    options.AddPolicy("webhookPolicy", httpContext =>
    {
        var partitionKey = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 60,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 5,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
    });
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRateLimiter();

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["X-XSS-Protection"] = "1; mode=block";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";
    await next();
});

// =========================================================================
// Endpoints HTTP: Salud, WhatsApp Webhook, Analítica, Proformas y Media CRM
// =========================================================================

app.MapGet("/health", async (HttpRequest req, ICatalogStore catalog, AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
    {
        return Results.Ok(new
        {
            status = "ok",
            service = "AgentePower"
        });
    }

    var (totalSkus, pricedSkus) = await catalog.GetCatalogStatsAsync();
    var ramMb = Math.Round(Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0), 1);
    return Results.Ok(new
    {
        status = "ok",
        service = "AgentePower",
        uptimeSeconds = Math.Round((DateTime.UtcNow - startedAtUtc).TotalSeconds, 1),
        skusCount = totalSkus,
        pricedSkusCount = pricedSkus,
        ramMb
    });
})
.WithTags("Health")
.WithName("HealthCheck")
.WithSummary("Verifica disponibilidad de SQLite, conteo del catálogo y uso de memoria RAM")
.Produces(StatusCodes.Status200OK);

app.MapGet("/api/whatsapp/webhook", (
    HttpRequest req,
    [FromQuery(Name = "hub.mode")] string? mode,
    [FromQuery(Name = "hub.verify_token")] string? token,
    [FromQuery(Name = "hub.challenge")] string? challenge,
    AgentOptions opts,
    ILogger<Program> logger) =>
{
    if (mode == "subscribe" && opts.IsValidVerifyToken(token))
    {
        logger.LogInformation("Verificación de webhook de WhatsApp completada con éxito.");
        return Results.Text(challenge);
    }

    logger.LogWarning("Intento de verificación de webhook fallido. Mode: {Mode}", mode);
    return ApiResponses.Problem(req, StatusCodes.Status403Forbidden, "Verificación de webhook rechazada.");
})
.WithTags("WhatsApp")
.WithName("VerifyWhatsAppWebhook")
.WithSummary("Valida el webhook frente a Meta WhatsApp Cloud API")
.Produces<string>(StatusCodes.Status200OK, "text/plain")
.ProducesProblem(StatusCodes.Status403Forbidden);

app.MapPost("/api/whatsapp/webhook", async (
    HttpRequest request,
    IConversationStore conversationStore,
    WebhookProcessingQueue queue,
    AgentOptions opts,
    ILogger<Program> logger) =>
{
    try
    {
        request.EnableBuffering();
        using var reader = new StreamReader(request.Body, Encoding.UTF8, leaveOpen: true);
        var rawBody = await reader.ReadToEndAsync();
        request.Body.Position = 0;

        var signatureHeader = request.Headers["X-Hub-Signature-256"].FirstOrDefault();
        var rawBytes = Encoding.UTF8.GetBytes(rawBody);
        if (!SecurityService.ValidateMetaSignature(
            rawBytes,
            signatureHeader,
            opts.MetaAppSecret,
            allowUnsignedInDevelopment: app.Environment.IsDevelopment()))
        {
            logger.LogWarning("Firma criptográfica inválida en webhook de WhatsApp. Petición rechazada con 401 Unauthorized.");
            return ApiResponses.Problem(request, StatusCodes.Status401Unauthorized, "Firma criptográfica inválida en webhook de WhatsApp.");
        }

        if (string.IsNullOrWhiteSpace(rawBody)) return Results.Ok();

        WhatsAppWebhookPayload? payload = null;
        try { payload = JsonSerializer.Deserialize<WhatsAppWebhookPayload>(rawBody); }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error al deserializar JSON entrante de WhatsApp.");
            return Results.Ok();
        }

        var changes = payload?.Entry?
            .Where(e => e.Changes != null)
            .SelectMany(e => e.Changes!)
            .ToList();

        if (changes != null && changes.Count > 0)
        {
            foreach (var change in changes)
            {
                var statuses = change.Value?.Statuses;
                if (statuses != null && statuses.Count > 0)
                {
                    foreach (var st in statuses)
                    {
                        if (string.Equals(st.Status, "failed", StringComparison.OrdinalIgnoreCase))
                        {
                            var errSummary = st.Errors != null && st.Errors.Count > 0
                                ? string.Join("; ", st.Errors.Select(e => $"[{e.Code}] {e.Title} {e.Message}".Trim()))
                                : "sin detalle";
                            Console.WriteLine($"[WHATSAPP DELIVERY FAILED] Para: {st.RecipientId} | Wamid: {st.Id} | Errores: {errSummary}");
                        }
                    }
                }

                var messages = change.Value?.Messages;
                if (messages == null || messages.Count == 0) continue;

                var contacts = change.Value?.Contacts;
                foreach (var message in messages)
                {
                    var numeroCliente = message.From;
                    if (string.IsNullOrWhiteSpace(numeroCliente)) continue;

                    if (!string.IsNullOrWhiteSpace(message.Id) &&
                        !await conversationStore.TryMarkMessageProcessedAsync(message.Id, numeroCliente))
                    {
                        logger.LogInformation("Mensaje duplicado ignorado (wamid: {MessageId}, de: {From}).", message.Id, numeroCliente);
                        continue;
                    }

                    var profileName = contacts?
                        .FirstOrDefault(c => string.Equals(c.WaId, numeroCliente, StringComparison.OrdinalIgnoreCase))?.Profile?.Name
                        ?? contacts?.FirstOrDefault()?.Profile?.Name;

                    await queue.EnqueueAsync(new WebhookWorkItem(message, profileName));
                }
            }
        }
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Error al procesar el webhook entrante de WhatsApp.");
    }

    return Results.Ok();
})
.RequireRateLimiting("webhookPolicy")
.WithTags("WhatsApp")
.WithName("ReceiveWhatsAppEvent")
.WithSummary("Recibe, deduplica por wamid y encola eventos asíncronamente")
.Produces(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status401Unauthorized)
.ProducesProblem(StatusCodes.Status429TooManyRequests);

app.MapGet("/api/analytics/demanda", async (HttpRequest req, ICatalogStore catalog, AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");

    var topProducts = await catalog.GetTopDemandedProductsAsync(20);
    var brands = await catalog.GetBrandDemandSummaryAsync();
    var families = await catalog.GetFamilyDemandSummaryAsync();
    return Results.Ok(new
    {
        Generado = DateTime.UtcNow,
        Descripcion = "Telemetría de Demanda Real en WhatsApp para Inteligencia de Inventario y Compras - Power ElectriMK",
        TopProductos = topProducts,
        DemandaPorMarca = brands,
        DemandaPorFamilia = families
    });
})
.WithTags("Analytics")
.WithName("GetDemandAnalytics")
.WithSummary("Consulta métricas de demanda y rotación comercial registradas por el agente")
.Produces(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status401Unauthorized);

app.MapPost("/api/proforma/render", (
    HttpRequest req,
    [FromBody] ProformaApiPayload body,
    IProformaPdfService proformaPdf,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    if (body.Items == null || body.Items.Count == 0)
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "Se requiere al menos un ítem.");

    var safeQuoteNo = new string((body.QuoteNumber ?? "").Where(char.IsLetterOrDigit).ToArray());
    var renderNo = string.IsNullOrWhiteSpace(safeQuoteNo) ? "PENDIENTE" : safeQuoteNo;
    var proformaReq = body.ToProformaRequest("pendiente");
    var totals = proformaPdf.CalculateTotals(proformaReq.Items, proformaReq.DiscountPercent, proformaReq.DiscountFixed, proformaReq.IncludeIva, proformaReq.IvaRate);
    var (pdfBytes, _, fileName) = proformaPdf.GeneratePdf(proformaReq, renderNo, totals);

    req.HttpContext.Response.Headers["X-Quote-Number"] = renderNo;
    return Results.File(pdfBytes, "application/pdf", fileName);
})
.WithTags("Proformas")
.WithName("RenderProformaPdfOnly")
.WithSummary("Renderiza el PDF de proforma sin insertar registros duplicados en SQLite")
.Produces(StatusCodes.Status200OK, contentType: "application/pdf")
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status401Unauthorized);

app.MapPost("/api/proforma/pdf", async (
    HttpRequest req,
    [FromBody] ProformaApiPayload body,
    QuotationApprovalService quotationService,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    if (body.Items == null || body.Items.Count == 0)
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "Se requiere al menos un ítem.");

    try
    {
        var result = await quotationService.CreateAndRenderAsync(body.ToProformaRequest("pendiente"));
        req.HttpContext.Response.Headers["X-Quote-Number"] = result.QuoteNumber;
        req.HttpContext.Response.Headers["X-Quotation-Id"] = result.QuotationId.ToString();
        return ApiResponses.CreatedFile(result.PdfBytes, "application/pdf", result.FileName, $"/api/proforma/{result.QuoteNumber}");
    }
    catch (InvalidOperationException ex)
    {
        return ApiResponses.Problem(req, StatusCodes.Status409Conflict, ex.Message);
    }
})
.WithTags("Proformas")
.WithName("GenerateProformaPdf")
.WithSummary("Genera el PDF oficial de Proforma Power ElectriMK con cálculo determinista")
.Produces(StatusCodes.Status201Created, contentType: "application/pdf")
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status401Unauthorized)
.ProducesProblem(StatusCodes.Status409Conflict);

static async Task<(bool WindowOpen, double? HoursSinceLastMsg, string? Warning)> EvaluateMeta24hWindowAsync(
    IConversationStore conversationStore,
    string customerNumber,
    bool sentOk)
{
    var lastUserMsg = await conversationStore.GetLastCustomerMessageAtAsync(customerNumber);
    double? hoursSinceLastMsg = lastUserMsg.HasValue
        ? Math.Round(Math.Max(0.0, (DateTime.UtcNow - lastUserMsg.Value).TotalHours), 1)
        : null;
    var windowOpen = hoursSinceLastMsg.HasValue && hoursSinceLastMsg.Value < 24.0;
    var warning = !windowOpen
        ? $"La ventana de 24h de WhatsApp con {customerNumber} está cerrada ({(hoursSinceLastMsg.HasValue ? $"último mensaje hace {hoursSinceLastMsg:0.#}h" : "sin mensajes entrantes")}). Meta bloquea documentos libres fuera de 24h; pide al cliente que escriba primero o descarga el PDF para reenviarlo manualmente."
        : (!sentOk ? "Meta API no confirmó la entrega del documento." : null);
    return (windowOpen, hoursSinceLastMsg, warning);
}

app.MapPost("/api/proforma/enviar", async (
    HttpRequest req,
    [FromBody] ProformaApiPayload body,
    QuotationApprovalService quotationService,
    IConversationStore conversationStore,
    IQuotationStore quotationStore,
    IWhatsAppClient whatsAppClient,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    if (string.IsNullOrWhiteSpace(body.CustomerNumber))
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "CustomerNumber requerido.");
    if (body.Items == null || body.Items.Count == 0)
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "Se requiere al menos un ítem.");

    var proformaReq = body.ToProformaRequest("aprobado");
    var unpricedCount = proformaReq.Items.Count(i => i.UnitPrice <= 0.0);
    if (unpricedCount > 0)
    {
        return ApiResponses.Problem(
            req,
            StatusCodes.Status400BadRequest,
            $"La proforma tiene {unpricedCount} ítem(s) con precio $0.00 (por definir). Completa los precios antes de enviar por WhatsApp.");
    }

    ProformaResult result;
    try
    {
        result = await quotationService.CreateAndRenderAsync(proformaReq);
    }
    catch (InvalidOperationException ex)
    {
        return ApiResponses.Problem(req, StatusCodes.Status409Conflict, ex.Message);
    }

    var effectiveIvaRate = proformaReq.IncludeIva ? proformaReq.IvaRate : 0m;
    var ivaText = effectiveIvaRate > 0m ? $"incl. IVA {ProformaPdfService.FormatIvaRate(effectiveIvaRate)}%" : "sin IVA";
    var caption = $"📄 *Cotización Power ElectriMK No. {result.QuoteNumber}*\nTotal: *${result.Totals.Total:0.00} USD* ({ivaText}).\nVigencia: _{proformaReq.ValidityDays} días_.";
    var sent = await whatsAppClient.SendDocumentAsync(proformaReq.CustomerNumber, result.PdfBytes, result.FileName, caption);

    var histMsg = $"[Proforma PDF #{result.QuoteNumber} enviada - Total: ${result.Totals.Total:0.00} USD]";
    await conversationStore.SaveMessageAsync(proformaReq.CustomerNumber, "agent", histMsg, mediaUrl: $"/api/proforma/{result.QuoteNumber}", mediaType: "application/pdf");
    await conversationStore.SetConversationStateAsync(proformaReq.CustomerNumber, botActive: false, priority: "high", stage: "negotiation");
    await conversationStore.UpdateContactLastMessageAsync(proformaReq.CustomerNumber, histMsg, resetUnread: true);
    await quotationStore.RecalculateOpenDealValueAsync(proformaReq.CustomerNumber);

    var (windowOpen, hoursSinceLastMessage, warning) = await EvaluateMeta24hWindowAsync(conversationStore, proformaReq.CustomerNumber, sent);

    return Results.Created($"/api/proforma/{result.QuoteNumber}", new
    {
        success = true,
        quotationId = result.QuotationId,
        quoteNumber = result.QuoteNumber,
        totalAmount = result.Totals.Total,
        discount = result.Totals.Discount,
        ivaRate = result.Totals.IvaRate,
        ivaAmount = result.Totals.IvaAmount,
        iva15 = result.Totals.Iva15,
        mediaUrl = $"/api/proforma/{result.QuoteNumber}",
        mediaType = "application/pdf",
        dispatchStatus = sent ? "sent_to_whatsapp" : "stored_locally",
        windowOpen,
        hoursSinceLastMessage,
        warning
    });
})
.WithTags("Proformas")
.WithName("SendProformaPdfWhatsApp")
.WithSummary("Genera Proforma PDF oficial y la envía por WhatsApp al cliente")
.Produces(StatusCodes.Status201Created)
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status401Unauthorized)
.ProducesProblem(StatusCodes.Status409Conflict);

app.MapGet("/api/proforma/pendientes", async (
    HttpRequest req,
    [FromQuery] string? customerNumber,
    IQuotationStore quotationStore,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    var list = await quotationStore.GetPendingApprovalQuotationsAsync(customerNumber, limit: 25);
    return Results.Ok(new { success = true, data = list });
})
.WithTags("Proformas")
.WithName("GetPendingApprovalProformas")
.WithSummary("Lista las proformas pendientes de aprobación del asesor")
.Produces(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status401Unauthorized);

app.MapPost("/api/proforma/{quoteNumber}/aprobar", async (
    HttpRequest req,
    string quoteNumber,
    [FromBody] QuotationApprovalApiPayload? body,
    QuotationApprovalService quotationService,
    IQuotationStore quotationStore,
    IConversationStore conversationStore,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    var safeNo = new string((quoteNumber ?? "").Where(char.IsLetterOrDigit).ToArray());
    if (string.IsNullOrWhiteSpace(safeNo))
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "Número de proforma inválido.");

    var existingQuote = await quotationStore.GetQuotationByNumberAsync(safeNo);
    var res = await quotationService.ApproveAndSendAsync(
        safeNo,
        body?.DiscountPercent ?? 0.0,
        body?.DeliveryNote,
        approverName: body?.AdvisorName,
        ivaRate: body?.IvaRate,
        actorType: body?.ActorType ?? "advisor");
    if (!res.Success)
    {
        return res.StatusCode switch
        {
            404 => ApiResponses.Problem(req, StatusCodes.Status404NotFound, res.Message),
            409 => ApiResponses.Problem(req, StatusCodes.Status409Conflict, res.Message),
            _ => ApiResponses.Problem(req, StatusCodes.Status400BadRequest, res.Message)
        };
    }

    var sentOk = string.Equals(res.DispatchStatus, "sent_to_whatsapp", StringComparison.OrdinalIgnoreCase);
    var (windowOpen, hoursSinceLastMessage, warning) = existingQuote != null
        ? await EvaluateMeta24hWindowAsync(conversationStore, existingQuote.CustomerNumber, sentOk)
        : (true, (double?)null, (string?)null);

    return Results.Ok(new
    {
        success = true,
        message = res.Message,
        totalAmount = res.TotalAmount,
        dispatchStatus = res.DispatchStatus,
        windowOpen,
        hoursSinceLastMessage,
        warning
    });
})
.WithTags("Proformas")
.WithName("ApproveProformaAndSend")
.WithSummary("Aprueba una proforma pendiente (con descuento opcional) y la envía al cliente por WhatsApp")
.Produces(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status401Unauthorized)
.ProducesProblem(StatusCodes.Status404NotFound)
.ProducesProblem(StatusCodes.Status409Conflict);

app.MapPost("/api/proforma/{quoteNumber}/anular", async (
    HttpRequest req,
    string quoteNumber,
    [FromBody] QuotationCancelApiPayload? body,
    QuotationApprovalService quotationService,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    var safeNo = new string((quoteNumber ?? "").Where(char.IsLetterOrDigit).ToArray());
    if (string.IsNullOrWhiteSpace(safeNo))
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "Número de proforma inválido.");

    var res = await quotationService.CancelAsync(
        quoteNumber: safeNo,
        reasonCode: body?.ReasonCode,
        reasonNote: body?.ReasonNote,
        advisorName: body?.AdvisorName,
        actorType: body?.ActorType ?? "advisor");

    if (!res.Success)
    {
        return res.StatusCode switch
        {
            404 => ApiResponses.Problem(req, StatusCodes.Status404NotFound, res.Message),
            409 => ApiResponses.Problem(req, StatusCodes.Status409Conflict, res.Message),
            _ => ApiResponses.Problem(req, StatusCodes.Status400BadRequest, res.Message)
        };
    }

    return Results.Ok(new { success = true, message = res.Message });
})
.WithTags("Proformas")
.WithName("CancelProforma")
.WithSummary("Anula una proforma pendiente o aprobada registrando el motivo en QuotationStatusHistory")
.Produces(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status401Unauthorized)
.ProducesProblem(StatusCodes.Status404NotFound)
.ProducesProblem(StatusCodes.Status409Conflict);

app.MapGet("/api/proforma/{quoteNumber}/historial", async (
    HttpRequest req,
    string quoteNumber,
    IQuotationStore quotationStore,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    var safeNo = new string((quoteNumber ?? "").Where(char.IsLetterOrDigit).ToArray());
    if (string.IsNullOrWhiteSpace(safeNo))
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "Número de proforma inválido.");

    var q = await quotationStore.GetQuotationByNumberAsync(safeNo);
    if (q == null)
        return ApiResponses.Problem(req, StatusCodes.Status404NotFound, $"Proforma #{safeNo} no encontrada.");

    var history = await quotationStore.GetQuotationStatusHistoryByNumberAsync(safeNo);
    return Results.Ok(new
    {
        success = true,
        quoteNumber = safeNo,
        status = q.Status,
        data = history
    });
})
.WithTags("Proformas")
.WithName("GetProformaStatusHistory")
.WithSummary("Consulta el historial inmutable de cambios de estado de una proforma")
.Produces(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status401Unauthorized)
.ProducesProblem(StatusCodes.Status404NotFound);

app.MapGet("/api/proforma/{quoteNumber}", (HttpRequest req, string quoteNumber, AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    var safeNo = new string((quoteNumber ?? "").Where(char.IsLetterOrDigit).ToArray());
    if (string.IsNullOrWhiteSpace(safeNo))
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "Número de proforma inválido.");
    var filePath = Path.Combine(AppContext.BaseDirectory, "proformas", $"Cotizacion_{safeNo}.pdf");
    if (!File.Exists(filePath))
        return ApiResponses.Problem(req, StatusCodes.Status404NotFound, $"Proforma PDF #{safeNo} no encontrada.");
    return Results.File(filePath, "application/pdf", $"Cotizacion_{safeNo}.pdf", enableRangeProcessing: true);
})
.WithTags("Proformas")
.WithName("DownloadProformaPdf")
.WithSummary("Descarga una Proforma PDF previamente generada")
.Produces(StatusCodes.Status200OK, contentType: "application/pdf")
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status401Unauthorized)
.ProducesProblem(StatusCodes.Status404NotFound);

app.MapGet("/api/media/{folder}/{filename}", (
    HttpRequest req,
    string folder,
    string filename,
    IMediaStorageService mediaStorage,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    if (!mediaStorage.TryResolveSafeMediaPath(folder, filename, out var fullPath, out var contentType))
    {
        return ApiResponses.Problem(req, StatusCodes.Status404NotFound, "Archivo multimedia no encontrado.");
    }
    return Results.File(fullPath, contentType, enableRangeProcessing: true);
})
.WithTags("Media")
.WithName("GetStoredMedia")
.WithSummary("Sirve archivos multimedia almacenados de chats WhatsApp")
.Produces(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status401Unauthorized)
.ProducesProblem(StatusCodes.Status404NotFound);

app.MapPost("/api/whatsapp/enviar-media", async (
    HttpRequest req,
    IConversationStore conversationStore,
    IWhatsAppClient whatsAppClient,
    IMediaStorageService mediaStorage,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    if (!req.HasFormContentType)
        return ApiResponses.Problem(req, StatusCodes.Status415UnsupportedMediaType, "Se requiere multipart/form-data.");

    var form = await req.ReadFormAsync();
    var file = form.Files.GetFile("file");
    var customerNumber = form["customerNumber"].ToString().Trim();
    var caption = form["caption"].ToString().Trim();

    if (string.IsNullOrWhiteSpace(customerNumber))
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "customerNumber es obligatorio.");
    if (file == null || file.Length == 0)
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "Archivo adjunto requerido.");
    if (file.Length > 10 * 1024 * 1024)
        return ApiResponses.Problem(req, StatusCodes.Status413PayloadTooLarge, "El archivo excede el límite de 10 MB.");

    HashSet<string> allowedMimes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg", "image/jpg", "image/png", "image/webp",
        "application/pdf",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.ms-excel",
        "text/csv", "application/csv"
    };
    var cleanMime = mediaStorage.NormalizeMimeType(file.ContentType);
    var safeExt = mediaStorage.ResolveSafeExtension(file.FileName, cleanMime);
    if (safeExt == ".bin")
    {
        return ApiResponses.Problem(req, StatusCodes.Status415UnsupportedMediaType, "Tipo de archivo no permitido. Usa JPG, PNG, WEBP, PDF, XLSX o CSV.");
    }
    if (string.IsNullOrWhiteSpace(cleanMime) || !allowedMimes.Contains(cleanMime))
    {
        cleanMime = mediaStorage.GetContentTypeFromExtension(safeExt);
    }

    using var ms = new MemoryStream();
    await file.CopyToAsync(ms);
    var bytes = ms.ToArray();

    var originalName = string.IsNullOrWhiteSpace(file.FileName) ? $"adjunto{safeExt}" : Path.GetFileName(file.FileName);
    var (savedUrl, savedMime) = await mediaStorage.SaveMediaToDiskAsync(bytes, cleanMime, "crm", originalName);
    var effectiveMime = savedMime ?? cleanMime;

    bool sent = effectiveMime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
        ? await whatsAppClient.SendImageAsync(customerNumber, bytes, originalName, effectiveMime, string.IsNullOrWhiteSpace(caption) ? null : caption)
        : await whatsAppClient.SendDocumentAsync(customerNumber, bytes, originalName, caption, effectiveMime);

    var preview = effectiveMime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
        ? (string.IsNullOrWhiteSpace(caption) ? $"[Imagen enviada: {originalName}]" : $"[Imagen enviada: {originalName}] {caption}")
        : (string.IsNullOrWhiteSpace(caption) ? $"[Archivo enviado: {originalName}]" : $"[Archivo enviado: {originalName}] {caption}");

    await conversationStore.SaveMessageAsync(customerNumber, "agent", preview, savedUrl, effectiveMime);
    await conversationStore.SetConversationStateAsync(customerNumber, botActive: false, priority: "high", stage: "negotiation");
    await conversationStore.UpdateContactLastMessageAsync(customerNumber, preview, resetUnread: true);

    return Results.Created(savedUrl, new
    {
        success = true,
        mediaUrl = savedUrl,
        mediaType = effectiveMime,
        dispatchStatus = sent ? "sent_to_whatsapp" : "stored_locally"
    });
})
.WithTags("WhatsApp")
.WithName("SendAdvisorMediaWhatsApp")
.WithSummary("Envía una imagen o documento desde el CRM al WhatsApp del cliente")
.Produces(StatusCodes.Status201Created)
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status401Unauthorized)
.ProducesProblem(StatusCodes.Status413PayloadTooLarge)
.ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

app.MapPost("/api/conversations/{customerNumber}/resume-bot", async (
    HttpRequest req,
    string customerNumber,
    [FromBody] ResumeBotApiPayload? body,
    BotResumeService botResumeService,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");
    var target = Uri.UnescapeDataString(customerNumber ?? string.Empty).Trim();
    if (string.IsNullOrWhiteSpace(target))
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "customerNumber inválido.");

    var (replied, action, replyText) = await botResumeService.ResumeAsync(target, body?.ForceFollowup ?? false);
    return Results.Ok(new
    {
        success = true,
        replied,
        action,
        replyText
    });
})
.WithTags("Conversations")
.WithName("ResumeBotConversation")
.WithSummary("Reactiva el Bot Gemini con lectura de contexto reciente y respuesta opcional de seguimiento o cierre")
.Produces(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status401Unauthorized);

app.MapPost("/api/notifications/assignment", async (
    HttpRequest req,
    [FromBody] AssignmentNotificationApiPayload body,
    IWhatsAppClient whatsAppClient,
    AgentOptions opts) =>
{
    if (!opts.IsAuthorizedInternalRequest(req))
        return ApiResponses.Problem(req, StatusCodes.Status401Unauthorized, "No autorizado. Se requiere cabecera X-Api-Key válida.");

    var normPhone = AgentOptions.NormalizeEcuadorPhone(body.AdvisorPhone ?? string.Empty);
    var clientName = (body.ClientName ?? string.Empty).Trim();
    var customerNumber = (body.CustomerNumber ?? string.Empty).Trim();
    if (string.IsNullOrWhiteSpace(normPhone))
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "advisorPhone válido es obligatorio.");
    if (string.IsNullOrWhiteSpace(clientName) || string.IsNullOrWhiteSpace(customerNumber))
        return ApiResponses.Problem(req, StatusCodes.Status400BadRequest, "clientName y customerNumber son obligatorios.");

    var summary = string.IsNullOrWhiteSpace(body.Summary)
        ? "Nuevo cliente asignado bajo tu responsabilidad. Revisa el historial completo en el CRM."
        : body.Summary.Trim();
    var crmLink = string.IsNullOrWhiteSpace(body.CrmLink)
        ? $"{opts.CrmBaseUrl}/?chat={Uri.EscapeDataString(customerNumber)}"
        : body.CrmLink.Trim();

    var sent = false;
    var method = "none";
    if (!string.IsNullOrWhiteSpace(opts.AdvisorTemplateName))
    {
        sent = await whatsAppClient.SendTemplateAsync(
            normPhone,
            opts.AdvisorTemplateName,
            opts.AdvisorTemplateLang,
            clientName,
            customerNumber,
            summary,
            crmLink);
        if (sent) method = "template";
    }

    if (!sent)
    {
        var advisorGreeting = string.IsNullOrWhiteSpace(body.AdvisorName)
            ? ""
            : $"Hola {body.AdvisorName.Trim()}, ";
        var fallbackText =
            $"👤 *Nuevo cliente asignado — Power ElectriMK*\n" +
            $"{advisorGreeting}tienes un nuevo cliente bajo tu responsabilidad:\n" +
            $"• *Cliente:* {clientName} (`{customerNumber}`)\n" +
            $"• *Detalle:* {summary}\n" +
            $"• *Abrir en CRM:* {crmLink}";
        sent = await whatsAppClient.SendTextAsync(normPhone, fallbackText);
        if (sent) method = "text_fallback";
    }

    return Results.Ok(new
    {
        success = true,
        recipient = normPhone,
        dispatchStatus = sent ? $"sent_via_{method}" : "failed"
    });
})
.WithTags("Notifications")
.WithName("SendAssignmentNotification")
.WithSummary("Envía notificación WhatsApp (reutilizando plantilla aprobada) al asesor cuando la gerente le asigna un cliente")
.Produces(StatusCodes.Status200OK)
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status401Unauthorized);

if (!app.Environment.IsDevelopment())
{
    var startupOpts = app.Services.GetRequiredService<AgentOptions>();
    var startupLogger = app.Services.GetRequiredService<ILogger<Program>>();
    if (string.IsNullOrWhiteSpace(startupOpts.InternalApiKey))
    {
        startupLogger.LogWarning("[SEGURIDAD FAIL-CLOSED] INTERNAL_API_KEY no configurada en producción. Todos los endpoints internos devolverán 401 hasta configurarla.");
    }
    if (string.IsNullOrWhiteSpace(startupOpts.MetaAppSecret))
    {
        startupLogger.LogWarning("[SEGURIDAD FAIL-CLOSED] META_APP_SECRET no configurado en producción. POST /api/whatsapp/webhook devolverá 401 hasta configurarlo.");
    }
    if (string.IsNullOrWhiteSpace(startupOpts.VerifyToken))
    {
        startupLogger.LogWarning("[SEGURIDAD FAIL-CLOSED] VERIFY_TOKEN no configurado en producción. GET /api/whatsapp/webhook devolverá 403 hasta configurarlo.");
    }
}

app.Run();
