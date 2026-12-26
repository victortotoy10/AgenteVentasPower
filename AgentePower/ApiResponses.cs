using Microsoft.Net.Http.Headers;

namespace AgentePower;

public static class ApiResponses
{
    public static IResult Problem(HttpRequest req, int statusCode, string detail, string? title = null)
    {
        var (defaultTitle, typeUri) = statusCode switch
        {
            StatusCodes.Status400BadRequest => ("Bad Request", "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.1"),
            StatusCodes.Status401Unauthorized => ("Unauthorized", "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.2"),
            StatusCodes.Status403Forbidden => ("Forbidden", "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.4"),
            StatusCodes.Status404NotFound => ("Not Found", "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.5"),
            StatusCodes.Status409Conflict => ("Conflict", "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.10"),
            StatusCodes.Status413PayloadTooLarge => ("Payload Too Large", "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.14"),
            StatusCodes.Status415UnsupportedMediaType => ("Unsupported Media Type", "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.16"),
            StatusCodes.Status429TooManyRequests => ("Too Many Requests", "https://datatracker.ietf.org/doc/html/rfc9110#section-15.5.29"),
            _ => ("Internal Server Error", "https://datatracker.ietf.org/doc/html/rfc9110#section-15.6.1")
        };

        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? defaultTitle : title;

        return Results.Problem(
            detail: detail,
            instance: req.Path.Value,
            statusCode: statusCode,
            title: resolvedTitle,
            type: typeUri,
            extensions: new Dictionary<string, object?>
            {
                ["success"] = false,
                ["error"] = detail
            });
    }

    public static IResult CreatedFile(byte[] bytes, string contentType, string fileName, string location)
        => new CreatedFileResult(bytes, contentType, fileName, location);

    private sealed class CreatedFileResult(byte[] bytes, string contentType, string fileName, string location) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var response = httpContext.Response;
            response.StatusCode = StatusCodes.Status201Created;
            response.Headers.Location = location;
            response.ContentType = contentType;

            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(fileName);
            response.Headers.ContentDisposition = disposition.ToString();
            response.ContentLength = bytes.Length;

            await response.Body.WriteAsync(bytes, httpContext.RequestAborted);
        }
    }
}
