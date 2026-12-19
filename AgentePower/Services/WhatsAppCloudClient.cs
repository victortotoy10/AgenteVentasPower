using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentePower.Services;

/// <summary>
/// Cliente HTTP dedicado para Meta WhatsApp Cloud API (mensajes, plantillas, media download/upload y documentos).
/// </summary>
public sealed class WhatsAppCloudClient(
    IHttpClientFactory httpClientFactory,
    AgentOptions options,
    IMediaStorageService mediaStorage) : IWhatsAppClient
{
    public async Task<(byte[]? Bytes, string? MimeType)> DownloadMediaAsync(string mediaId)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(options.MetaAccessToken) || string.IsNullOrWhiteSpace(mediaId))
            {
                return (null, null);
            }

            var httpClient = httpClientFactory.CreateClient();

            var mediaUrlEndpoint = $"https://graph.facebook.com/v20.0/{mediaId}";
            using var requestMedia = new HttpRequestMessage(HttpMethod.Get, mediaUrlEndpoint);
            requestMedia.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.MetaAccessToken);

            var mediaResponse = await httpClient.SendAsync(requestMedia);
            if (!mediaResponse.IsSuccessStatusCode)
            {
                Console.WriteLine($"[ERROR META MEDIA] No se pudo obtener metadata del media {mediaId}: {mediaResponse.StatusCode}");
                return (null, null);
            }

            var mediaJson = await mediaResponse.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(mediaJson);
            if (!doc.RootElement.TryGetProperty("url", out var urlProp))
            {
                return (null, null);
            }

            var downloadUrl = urlProp.GetString();
            var mimeType = doc.RootElement.TryGetProperty("mime_type", out var mimeProp) ? mimeProp.GetString() : "image/jpeg";

            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                return (null, null);
            }

            using var requestBinary = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            requestBinary.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.MetaAccessToken);
            requestBinary.Headers.UserAgent.ParseAdd("AgentePowerElectriMK/1.0");

            var binaryResponse = await httpClient.SendAsync(requestBinary);
            if (!binaryResponse.IsSuccessStatusCode)
            {
                Console.WriteLine($"[ERROR META MEDIA DOWNLOAD] No se pudieron descargar bytes desde {downloadUrl}: {binaryResponse.StatusCode}");
                return (null, null);
            }

            var bytes = await binaryResponse.Content.ReadAsByteArrayAsync();
            if (bytes.Length > 10 * 1024 * 1024)
            {
                Console.WriteLine($"[SEGURIDAD MULTIMEDIA] Imagen excede los 10MB ({bytes.Length} bytes). Rechazada por seguridad.");
                return (null, null);
            }

            return (bytes, mimeType);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[EXCEPCIÓN DESCARGA IMAGEN] Error al obtener multimedia: {ex.Message}");
            return (null, null);
        }
    }

    public async Task<bool> SendTextAsync(string recipientPhone, string text)
    {
        var payload = new
        {
            messaging_product = "whatsapp",
            to = recipientPhone,
            type = "text",
            text = new { body = text }
        };
        return await SendPayloadAsync(payload, $"MENSAJE A {recipientPhone}");
    }

    public async Task<bool> SendTemplateAsync(
        string recipientPhone,
        string templateName,
        string languageCode,
        string clientName,
        string customerNumber,
        string summary,
        string crmLink)
    {
        return await SendTemplateAsync(
            recipientPhone,
            templateName,
            languageCode,
            new[] { clientName, customerNumber, summary, crmLink });
    }

    public async Task<bool> SendTemplateAsync(
        string recipientPhone,
        string templateName,
        string languageCode,
        IReadOnlyList<string> bodyParams)
    {
        var parameters = bodyParams
            .Select(p =>
            {
                var singleLine = Regex.Replace((p ?? "-").Replace("\r", " ").Replace("\n", " ").Replace("\t", " "), @"\s{2,}", " ").Trim();
                if (string.IsNullOrEmpty(singleLine)) singleLine = "-";
                if (singleLine.Length > 320) singleLine = singleLine[..317] + "...";
                return new { type = "text", text = singleLine };
            })
            .ToArray();

        var components = parameters.Length > 0
            ? new object[] { new { type = "body", parameters } }
            : Array.Empty<object>();

        var payload = new
        {
            messaging_product = "whatsapp",
            to = recipientPhone,
            type = "template",
            template = new
            {
                name = templateName,
                language = new { code = languageCode },
                components
            }
        };
        return await SendPayloadAsync(payload, $"PLANTILLA '{templateName}' A {recipientPhone}");
    }

    public async Task<string?> UploadMediaAsync(byte[] fileBytes, string fileName, string mimeType)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(options.MetaAccessToken) || fileBytes.Length == 0) return null;

            var httpClient = httpClientFactory.CreateClient();
            var mediaEndpoint = $"https://graph.facebook.com/v20.0/{options.PhoneNumberId}/media";
            var cleanMime = mediaStorage.NormalizeMimeType(mimeType);
            if (string.IsNullOrWhiteSpace(cleanMime)) cleanMime = "application/octet-stream";

            using var form = new MultipartFormDataContent();
            form.Add(new StringContent("whatsapp"), "messaging_product");
            var fileContent = new ByteArrayContent(fileBytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(cleanMime);
            form.Add(fileContent, "file", fileName);

            using var request = new HttpRequestMessage(HttpMethod.Post, mediaEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.MetaAccessToken);
            request.Content = form;

            var response = await httpClient.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"[ERROR UPLOAD MEDIA] {response.StatusCode} - {body}");
                return null;
            }

            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[EXCEPCIÓN UPLOAD MEDIA] {ex.Message}");
            return null;
        }
    }

    public async Task<bool> SendDocumentAsync(
        string recipientPhone,
        byte[] documentBytes,
        string fileName,
        string? caption = null,
        string mimeType = "application/pdf")
    {
        var mediaId = await UploadMediaAsync(documentBytes, fileName, mimeType);
        if (string.IsNullOrWhiteSpace(mediaId))
        {
            Console.WriteLine($"[FALLO ENVÍO DOCUMENTO] No se obtuvo mediaId para {recipientPhone}");
            return false;
        }

        object docObj = string.IsNullOrWhiteSpace(caption)
            ? new { id = mediaId, filename = fileName }
            : new { id = mediaId, filename = fileName, caption };

        var payload = new
        {
            messaging_product = "whatsapp",
            to = recipientPhone.TrimStart('+'),
            type = "document",
            document = docObj
        };
        return await SendPayloadAsync(payload, $"DOCUMENTO '{fileName}' A {recipientPhone}");
    }

    public async Task<bool> SendImageAsync(
        string recipientPhone,
        byte[] imageBytes,
        string fileName,
        string mimeType,
        string? caption = null)
    {
        var mediaId = await UploadMediaAsync(imageBytes, fileName, mimeType);
        if (string.IsNullOrWhiteSpace(mediaId))
        {
            Console.WriteLine($"[FALLO ENVÍO IMAGEN] No se obtuvo mediaId para {recipientPhone}");
            return false;
        }

        object imageObj = string.IsNullOrWhiteSpace(caption)
            ? new { id = mediaId }
            : new { id = mediaId, caption };

        var payload = new
        {
            messaging_product = "whatsapp",
            to = recipientPhone.TrimStart('+'),
            type = "image",
            image = imageObj
        };
        return await SendPayloadAsync(payload, $"IMAGEN '{fileName}' A {recipientPhone}");
    }

    private async Task<bool> SendPayloadAsync(object payload, string logLabel)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(options.MetaAccessToken))
            {
                Console.WriteLine("[ERROR CRÍTICO] La variable 'META_TOKEN' no está configurada o está vacía. No se enviará el mensaje.");
                return false;
            }

            var httpClient = httpClientFactory.CreateClient();
            var jsonPayload = JsonSerializer.Serialize(payload);
            using var request = new HttpRequestMessage(HttpMethod.Post, options.WhatsAppApiUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.MetaAccessToken);
            request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

            var response = await httpClient.SendAsync(request);
            var responseContent = await response.Content.ReadAsStringAsync();

            if (response.IsSuccessStatusCode)
            {
                Console.WriteLine($"[{logLabel} OK]");
                return true;
            }

            Console.WriteLine($"[ERROR {logLabel}] Status: {response.StatusCode} - {responseContent}");
            return false;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[EXCEPCIÓN HTTP {logLabel}] Error: {ex.Message}");
            return false;
        }
    }
}
