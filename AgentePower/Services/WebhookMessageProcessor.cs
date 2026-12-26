using System.Text.RegularExpressions;

namespace AgentePower.Services;

/// <summary>
/// Orquesta el procesamiento de cada mensaje entrante (texto, imagen, audio, documento) con control de modo humano, IA y handoff.
/// </summary>
public sealed class WebhookMessageProcessor(
    IConversationStore conversationStore,
    IAdvisorStore advisorStore,
    ISecurityService securityService,
    IWhatsAppClient whatsAppClient,
    IMediaStorageService mediaStorage,
    IAiAgentService aiAgent,
    QuotationApprovalService quotationService,
    AdvisorCommandService advisorCommands,
    HandoffService handoffService,
    AgentOptions options)
{
    public async Task ProcessAsync(WebhookWorkItem item)
    {
        var message = item.Message;
        var numeroCliente = message.From;
        if (string.IsNullOrWhiteSpace(numeroCliente)) return;

        var advisor = await advisorStore.GetAuthorizedAdvisorAsync(numeroCliente);
        var esAsesora = advisor != null;

        // 1. Comandos rápidos desde WhatsApp autorizado de asesores / supervisión (cola compartida)
        if (advisor != null && message.Type == "text" && message.Text != null)
        {
            var cmdText = (message.Text.Body ?? string.Empty).Trim();
            if (cmdText.StartsWith('/'))
            {
                await advisorCommands.ExecuteAsync(advisor, cmdText);
                return;
            }
        }

        var state = await conversationStore.GetConversationStateAsync(numeroCliente);

        // Auto-reactivar IA tras inactividad prolongada en modo humano (evita chats bloqueados días después)
        if (!state.BotActive &&
            !esAsesora &&
            options.HumanModeAutoResumeHours > 0 &&
            !securityService.IsCustomerBlocked(numeroCliente))
        {
            DateTime? lastActivityUtc = (state.LastMessageAt, state.SettingsUpdatedAt) switch
            {
                (DateTime m, DateTime s) => m > s ? m : s,
                (DateTime m, null) => m,
                (null, DateTime s) => s,
                _ => null
            };
            if (lastActivityUtc.HasValue)
            {
                var idleHours = (DateTime.UtcNow - lastActivityUtc.Value).TotalHours;
                if (idleHours >= options.HumanModeAutoResumeHours)
                {
                    await conversationStore.SetConversationStateAsync(
                        numeroCliente,
                        botActive: true,
                        priority: "normal",
                        handoffReason: null);
                    state = state with { BotActive = true, Priority = "normal" };
                    Console.WriteLine($"[AUTO-RESUME IA] Bot reactivado para {numeroCliente} tras {idleHours:0.1}h sin actividad humana.");
                }
            }
        }

        // 2. Preparar contenido según tipo de mensaje (text, image, document, audio)
        string userPreview;
        string textoConsulta = string.Empty;
        string textoParaHandoff = string.Empty;
        byte[]? mediaBytes = null;
        string? mediaMimeType = null;
        string? savedMediaUrl = null;
        string? savedMediaType = null;
        string? documentContext = null;
        bool isProjectDocument = false;
        string? errorReply = null;

        if (message.Type == "text" && message.Text != null)
        {
            textoConsulta = message.Text.Body ?? string.Empty;
            textoParaHandoff = textoConsulta;
            userPreview = textoConsulta;
            Console.WriteLine($"[NUEVO MENSAJE TEXTO] De: {numeroCliente} - Texto: {textoConsulta}");
        }
        else if (message.Type == "image" && message.Image != null && !string.IsNullOrWhiteSpace(message.Image.Id))
        {
            var caption = message.Image.Caption ?? string.Empty;
            Console.WriteLine($"[NUEVA IMAGEN RECIBIDA] De: {numeroCliente} - MediaId: {message.Image.Id} - Caption: {caption}");
            userPreview = string.IsNullOrWhiteSpace(caption) ? "[Fotografía técnica adjunta]" : $"[Fotografía técnica adjunta] {caption}";
            textoParaHandoff = caption;

            var (dlBytes, dlMime) = await whatsAppClient.DownloadMediaAsync(message.Image.Id);
            if (dlBytes == null || dlBytes.Length == 0)
            {
                if (state.BotActive)
                {
                    errorReply = "Hemos recibido su imagen, pero ocurrió un inconveniente técnico al descargarla desde WhatsApp. Por favor, reenvíela o indíquenos la referencia del equipo para asistirle.";
                }
            }
            else
            {
                var (diskUrl, cleanMime) = await mediaStorage.SaveMediaToDiskAsync(dlBytes, dlMime ?? message.Image.MimeType ?? "image/jpeg", message.Id ?? message.Image.Id);
                savedMediaUrl = diskUrl;
                savedMediaType = cleanMime;

                if (state.BotActive)
                {
                    mediaBytes = dlBytes;
                    mediaMimeType = cleanMime ?? "image/jpeg";
                    textoConsulta = string.IsNullOrWhiteSpace(caption)
                        ? "Por favor analiza la fotografía enviada. Identifica el material, equipo o placa técnica eléctrica, sus parámetros y recomienda el modelo o equivalente adecuado de nuestro catálogo."
                        : caption;
                }
            }
        }
        else if (message.Type == "audio" && message.Audio != null && !string.IsNullOrWhiteSpace(message.Audio.Id))
        {
            Console.WriteLine($"[NUEVO AUDIO RECIBIDO] De: {numeroCliente} - MediaId: {message.Audio.Id}");
            userPreview = "[Nota de voz del cliente]";
            textoParaHandoff = "[Nota de voz enviada por el cliente]";

            var (dlBytes, dlMime) = await whatsAppClient.DownloadMediaAsync(message.Audio.Id);
            if (dlBytes == null || dlBytes.Length == 0)
            {
                if (state.BotActive)
                {
                    errorReply = "Hemos recibido su nota de voz, pero ocurrió un inconveniente técnico al descargar el audio. Por favor, reenvíela o indíquenos brevemente el material requerido.";
                }
            }
            else
            {
                var effectiveMime = mediaStorage.NormalizeMimeType(dlMime ?? message.Audio.MimeType);
                if (string.IsNullOrWhiteSpace(effectiveMime)) effectiveMime = "audio/ogg";
                var (diskUrl, cleanMime) = await mediaStorage.SaveMediaToDiskAsync(dlBytes, effectiveMime, message.Id ?? message.Audio.Id);
                savedMediaUrl = diskUrl;
                savedMediaType = cleanMime ?? effectiveMime;

                if (state.BotActive)
                {
                    mediaBytes = dlBytes;
                    mediaMimeType = cleanMime ?? effectiveMime;
                    textoConsulta = "El cliente envió una nota de voz de WhatsApp. Escuche atentamente su requerimiento eléctrico, identifique referencias, capacidades o marcas solicitadas y responda con tono ejecutivo, respetuoso y conciso (tratamiento de usted, sin emojis).";
                }
            }
        }
        else if (message.Type == "document" && message.Document != null && !string.IsNullOrWhiteSpace(message.Document.Id))
        {
            var filename = message.Document.Filename ?? "documento_requerimiento";
            var caption = message.Document.Caption ?? string.Empty;
            var ext = Path.GetExtension(filename).ToLowerInvariant();
            Console.WriteLine($"[NUEVO DOCUMENTO RECIBIDO] De: {numeroCliente} - Archivo: {filename} - Ext: {ext}");
            userPreview = $"[Documento adjunto: {filename}]" + (string.IsNullOrWhiteSpace(caption) ? "" : $" {caption}");
            textoParaHandoff = $"Documento {filename} {caption}".Trim();
            isProjectDocument = true;

            var (fileBytes, dlMime) = await whatsAppClient.DownloadMediaAsync(message.Document.Id);
            if (fileBytes == null || fileBytes.Length == 0)
            {
                if (state.BotActive)
                {
                    errorReply = "Hemos recibido su documento, pero ocurrió un inconveniente técnico al descargarlo desde WhatsApp. Por favor, reenvíelo o compártanos el listado en texto.";
                }
            }
            else if (ext == ".pdf" || mediaStorage.NormalizeMimeType(dlMime) == "application/pdf")
            {
                var pdfSecurity = securityService.ValidatePdfDocument(filename, fileBytes);
                if (!pdfSecurity.IsSafe)
                {
                    Console.WriteLine($"[PDF RECHAZADO POR SEGURIDAD] De: {numeroCliente} - Motivo: {pdfSecurity.Reason}");
                    if (state.BotActive)
                    {
                        errorReply = $"No fue posible procesar el archivo PDF: {pdfSecurity.Reason}\n\nPor favor, verifique que sea un documento PDF válido y sin contraseña, o compártanos el listado directamente por este medio.";
                    }
                }
                else
                {
                    var (diskUrl, cleanMime) = await mediaStorage.SaveMediaToDiskAsync(fileBytes, "application/pdf", message.Id ?? message.Document.Id, filename);
                    savedMediaUrl = diskUrl;
                    savedMediaType = cleanMime ?? "application/pdf";

                    if (state.BotActive)
                    {
                        mediaBytes = fileBytes;
                        mediaMimeType = "application/pdf";
                        textoConsulta = string.IsNullOrWhiteSpace(caption)
                            ? "Por favor revisa el documento PDF adjunto con los requerimientos técnicos del proyecto. Identifica las referencias, equipos o materiales eléctricos, su compatibilidad con nuestro catálogo y deriva el requerimiento a cotización formal."
                            : caption;
                    }
                }
            }
            else
            {
                var docSecurity = securityService.ValidateAndExtractSpreadsheet(filename, fileBytes, dlMime);
                if (!docSecurity.IsSafe)
                {
                    Console.WriteLine($"[DOCUMENTO RECHAZADO POR SEGURIDAD] De: {numeroCliente} - Motivo: {docSecurity.Reason}");
                    if (state.BotActive)
                    {
                        errorReply = $"No fue posible procesar el archivo adjunto: {docSecurity.Reason}\n\nPor favor, envíelo en formato Excel estándar (.xlsx), PDF (.pdf) o compártanos el listado directamente por este medio.";
                    }
                }
                else
                {
                    var (diskUrl, cleanMime) = await mediaStorage.SaveMediaToDiskAsync(fileBytes, dlMime ?? message.Document.MimeType, message.Id ?? message.Document.Id, filename);
                    savedMediaUrl = diskUrl;
                    savedMediaType = cleanMime;

                    if (state.BotActive)
                    {
                        documentContext = docSecurity.ExtractedTextContent;
                        textoConsulta = string.IsNullOrWhiteSpace(caption)
                            ? $"Adjunto lista de requerimientos del proyecto en hoja de cálculo ({docSecurity.ExtractedRowCount} ítems leídos). Por favor revisa los materiales, confirma referencias de catálogo y deriva a cotización formal."
                            : caption;
                    }
                }
            }
        }
        else
        {
            Console.WriteLine($"[TIPO MENSAJE NO SOPORTADO] De: {numeroCliente} - Tipo: {message.Type}");
            return;
        }

        // 2b. Gestión de sesión conversacional (reinicio tras 24h sin actividad salvo continuidad intencional)
        var isIntentionalContinuation = !string.IsNullOrWhiteSpace(textoConsulta) &&
            (options.ContinuePreviousIntentRegex.IsMatch(textoConsulta) ||
             options.ClosingSignalRegex.IsMatch(textoConsulta));
        if (state.BotActive && !esAsesora)
        {
            var idleHoursForReset = state.LastMessageAt.HasValue
                ? (DateTime.UtcNow - state.LastMessageAt.Value).TotalHours
                : 0.0;
            if (options.SessionIdleResetHours > 0 &&
                !isIntentionalContinuation &&
                state.LastMessageAt.HasValue &&
                idleHoursForReset >= options.SessionIdleResetHours)
            {
                state = await conversationStore.StartNewSessionAsync(numeroCliente, reason: "idle_24h");
            }
            else if (string.IsNullOrWhiteSpace(state.ActiveSessionId))
            {
                state = await conversationStore.EnsureActiveSessionIdAsync(numeroCliente);
            }
        }

        // Sincronizar ficha CRM del contacto en SQLite (reinicia flag de inactividad)
        await conversationStore.UpsertContactOnIncomingMessageAsync(numeroCliente, item.ProfileName, userPreview, incrementUnread: true);

        // Si un cliente previamente ganado o perdido vuelve con un requerimiento nuevo bajo Bot activo, abrir nueva oportunidad sin borrar proformas previas
        if (state.BotActive &&
            !esAsesora &&
            (string.Equals(state.Stage, "won", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(state.Stage, "lost", StringComparison.OrdinalIgnoreCase)) &&
            !(message.Type == "text" && options.CloseChatRegex.IsMatch(textoConsulta)))
        {
            await conversationStore.UpdateContactOutcomeAsync(numeroCliente, "lead", dealValue: 0, lostReason: null);
            state = state with { Stage = "lead", DealValue = 0, LostReason = null };
        }

        // 3. MODO HUMANO ACTIVO (BotActive == false): guardar silencio para no interrumpir a la asesora
        if (!state.BotActive)
        {
            await conversationStore.SaveMessageAsync(numeroCliente, "user", userPreview, savedMediaUrl, savedMediaType);
            Console.WriteLine($"[MODO HUMANO ACTIVO] Mensaje guardado sin respuesta IA para {numeroCliente}.");
            if (!esAsesora)
            {
                await handoffService.NotifyHumanModeMessageAsync(state, userPreview);
            }
            return;
        }

        // 4. Respuesta ante fallo de descarga o validación documental
        if (errorReply != null)
        {
            await conversationStore.SaveMessageAsync(numeroCliente, "user", userPreview, savedMediaUrl, savedMediaType);
            await conversationStore.SaveMessageAsync(numeroCliente, "model", errorReply);
            await whatsAppClient.SendTextAsync(numeroCliente, errorReply);
            await conversationStore.UpdateContactLastMessageAsync(numeroCliente, errorReply, resetUnread: false);
            return;
        }

        // 4b. Cierre instantáneo estilo Kywi ("gracias cierra", "cierra", "eso es todo") -> 0 tokens Gemini
        if (message.Type == "text" && options.CloseChatRegex.IsMatch(textoConsulta))
        {
            const string cierreMsg = "Muchas gracias por comunicarse con *Power ElectriMK*. Quedamos a su disposición. Que tenga un excelente día.";
            await conversationStore.SaveMessageAsync(numeroCliente, "user", textoConsulta);
            await conversationStore.SaveMessageAsync(numeroCliente, "model", cierreMsg);
            await conversationStore.MarkInactivityNudgeSentAsync(numeroCliente);
            await whatsAppClient.SendTextAsync(numeroCliente, cierreMsg);
            await conversationStore.UpdateContactLastMessageAsync(numeroCliente, cierreMsg, resetUnread: false);
            await conversationStore.StartNewSessionAsync(numeroCliente, reason: "client_farewell");
            Console.WriteLine($"[CIERRE RÁPIDO] Para: {numeroCliente} (0 tokens)");
            return;
        }

        // 4c. Solicitud directa de asesor humano -> avisar transferencia ANTES de pausar IA (0 tokens)
        if (!esAsesora && message.Type == "text" && options.DirectHumanRequestRegex.IsMatch(textoConsulta))
        {
            await conversationStore.SaveMessageAsync(numeroCliente, "user", textoConsulta);
            await handoffService.PauseForDirectHumanRequestAsync(state, textoParaHandoff);
            Console.WriteLine($"[TRASPASO DIRECTO ASESOR] Para: {numeroCliente} (0 tokens)");
            return;
        }

        // 5. Invocar Gemini RAG + Seguridad, limpiar marcador interno y responder al cliente
        var respuestaBrutaIa = await aiAgent.AskGeminiAsync(
            numeroCliente,
            textoConsulta,
            mediaBytes,
            mediaMimeType,
            documentContext,
            savedMediaUrl,
            savedMediaType);

        var hasSessionClosedTag = Regex.IsMatch(respuestaBrutaIa, @"\[\[SESION_CERRADA\]\]", RegexOptions.IgnoreCase);
        var refMatch = Regex.Match(respuestaBrutaIa, @"\[\[(?:PROFORMA_BORRADOR|PROFORMA_REF):\s*([^\]]+)\]\]", RegexOptions.IgnoreCase);
        var respuestaCliente = Regex.Replace(respuestaBrutaIa, @"\[\[(?:PROFORMA_BORRADOR|PROFORMA_REF):[^\]]*\]\]|\[\[SESION_CERRADA\]\]", string.Empty, RegexOptions.IgnoreCase).Trim();
        if (string.IsNullOrWhiteSpace(respuestaCliente))
        {
            respuestaCliente = hasSessionClosedTag && !refMatch.Success
                ? "Muchas gracias por comunicarse con *Power ElectriMK*. Quedamos a su disposición. Que tenga un excelente día."
                : "Listo, registramos su proforma. Un asesor comercial revisará existencias y le enviará el documento con precios por este mismo chat en breve. ¿Desea agregar algún otro material mientras tanto?";
        }

        // 5b. Si el modelo incluyó marcador [[PROFORMA_BORRADOR:...]], generar PDF ANTES de responder (garantía anti-mentira)
        string? createdDraftQuoteNo = null;
        if (refMatch.Success && !esAsesora)
        {
            createdDraftQuoteNo = await quotationService.TryCreatePendingDraftAsync(
                state,
                refMatch.Groups[1].Value,
                allowCrossSessionContinuation: isIntentionalContinuation);
            if (string.IsNullOrWhiteSpace(createdDraftQuoteNo))
            {
                respuestaCliente = "Listo, registramos sus datos y requerimiento. Un asesor comercial revisará existencias y le enviará la proforma formal con precios por este mismo chat en breve.";
            }
            else
            {
                await conversationStore.MarkInactivityNudgeSentAsync(numeroCliente);
            }
            await conversationStore.SaveMessageAsync(numeroCliente, "model", respuestaCliente);
        }
        else if (refMatch.Success)
        {
            await conversationStore.SaveMessageAsync(numeroCliente, "model", respuestaCliente);
        }

        Console.WriteLine($"[RESPUESTA GEMINI] Para: {numeroCliente} - Respuesta: {respuestaCliente}");
        await whatsAppClient.SendTextAsync(numeroCliente, respuestaCliente);
        await conversationStore.UpdateContactLastMessageAsync(numeroCliente, respuestaCliente, resetUnread: false);

        if (hasSessionClosedTag && !refMatch.Success && !esAsesora)
        {
            await conversationStore.MarkInactivityNudgeSentAsync(numeroCliente);
            await conversationStore.StartNewSessionAsync(numeroCliente, reason: "ai_farewell");
            return;
        }

        // 6. Evaluar traspaso a la Ing. Kely (evitar alerta duplicada si ya se envió borrador PDF al asesor)
        if (!esAsesora && string.IsNullOrWhiteSpace(createdDraftQuoteNo))
        {
            await handoffService.EvaluateAndNotifyAsync(
                state,
                textoParaHandoff,
                isProjectDocument,
                securityService.IsCustomerBlocked(numeroCliente));
        }
    }
}
