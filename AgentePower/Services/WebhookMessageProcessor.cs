using System.Text.RegularExpressions;

namespace AgentePower.Services;

/// <summary>
/// Orquesta el procesamiento de cada mensaje entrante (texto, imagen, audio, documento) con control de modo humano, IA y handoff.
/// </summary>
public sealed class WebhookMessageProcessor(
    IConversationStore conversationStore,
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

        var esAsesora = !string.IsNullOrWhiteSpace(options.AdvisorWhatsAppNumber) &&
                        AgentOptions.NormalizeEcuadorPhone(numeroCliente) == options.AdvisorWhatsAppNumber;

        // 1. Comandos rápidos de la Ing. Kely desde su WhatsApp autorizado
        if (esAsesora && message.Type == "text" && message.Text != null)
        {
            var cmdText = (message.Text.Body ?? string.Empty).Trim();
            if (cmdText.StartsWith('/'))
            {
                await advisorCommands.ExecuteAsync(numeroCliente, cmdText);
                return;
            }
        }

        var state = await conversationStore.GetConversationStateAsync(numeroCliente);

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
                    errorReply = "¡Hola! Recibimos tu imagen, pero tuvimos un inconveniente técnico al descargarla desde WhatsApp. ¿Podrías reenviarla o indicarnos el código para ayudarte?";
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
                    errorReply = "¡Hola! Recibimos tu nota de voz, pero tuvimos un inconveniente al descargar el audio. ¿Podrías reenviarlo o escribirnos brevemente qué producto necesitas?";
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
                    textoConsulta = "El cliente envió una nota de voz de WhatsApp. Escucha atentamente su requerimiento eléctrico, identifica referencias, capacidades o marcas solicitadas y respóndele de forma clara, cálida y breve.";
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
                    errorReply = "¡Hola! Recibimos tu documento, pero ocurrió un inconveniente al descargarlo desde WhatsApp. ¿Podrías reenviarlo o compartirnos el listado en texto?";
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
                        errorReply = $"⚠️ No pudimos procesar el archivo PDF: {pdfSecurity.Reason}\n\nPor favor asegúrate de enviar un PDF válido y sin contraseñas, o compártenos el listado directamente en el chat.";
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
                        errorReply = $"⚠️ No pudimos procesar el archivo adjunto: {docSecurity.Reason}\n\nEnvíanoslo en Excel estándar (.xlsx), PDF (.pdf) o compártenos el listado directamente en este chat.";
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
            const string cierreMsg = "¡Gracias a ti! Que tengas un excelente día. 😊";
            await conversationStore.SaveMessageAsync(numeroCliente, "user", textoConsulta);
            await conversationStore.SaveMessageAsync(numeroCliente, "model", cierreMsg);
            await conversationStore.MarkInactivityNudgeSentAsync(numeroCliente);
            await whatsAppClient.SendTextAsync(numeroCliente, cierreMsg);
            await conversationStore.UpdateContactLastMessageAsync(numeroCliente, cierreMsg, resetUnread: false);
            Console.WriteLine($"[CIERRE RÁPIDO] Para: {numeroCliente} (0 tokens)");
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

        var refMatch = Regex.Match(respuestaBrutaIa, @"\[\[(?:PROFORMA_BORRADOR|PROFORMA_REF):\s*([^\]]+)\]\]", RegexOptions.IgnoreCase);
        var respuestaCliente = Regex.Replace(respuestaBrutaIa, @"\[\[(?:PROFORMA_BORRADOR|PROFORMA_REF):[^\]]*\]\]", string.Empty, RegexOptions.IgnoreCase).Trim();
        if (string.IsNullOrWhiteSpace(respuestaCliente))
        {
            respuestaCliente = "Con gusto generé el borrador de tu proforma. Nuestra asesora comercial valida disponibilidad y descuentos para enviártela enseguida.";
        }

        // 5b. Si el modelo incluyó marcador [[PROFORMA_BORRADOR:...]], generar PDF ANTES de responder (garantía anti-mentira)
        string? createdDraftQuoteNo = null;
        if (refMatch.Success && !esAsesora)
        {
            createdDraftQuoteNo = await quotationService.TryCreatePendingDraftAsync(state, refMatch.Groups[1].Value);
            if (string.IsNullOrWhiteSpace(createdDraftQuoteNo))
            {
                respuestaCliente = "Perfecto, ya registré tus datos y requerimiento. Nuestra asesora comercial valida la referencia y te envía la proforma formal enseguida.";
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
