using System.Text;
using System.Text.Json;
using AgentePower;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentePower.Tests;

public class ApiResponsesTests
{
    [Theory(DisplayName = "REST Nivel 2: Problem devuelve RFC 9457 application/problem+json con extensiones compatibles CRM")]
    [InlineData(400, "Bad Request", "#section-15.5.1")]
    [InlineData(401, "Unauthorized", "#section-15.5.2")]
    [InlineData(403, "Forbidden", "#section-15.5.4")]
    [InlineData(404, "Not Found", "#section-15.5.5")]
    [InlineData(409, "Conflict", "#section-15.5.10")]
    [InlineData(413, "Payload Too Large", "#section-15.5.14")]
    [InlineData(415, "Unsupported Media Type", "#section-15.5.16")]
    [InlineData(429, "Too Many Requests", "#section-15.5.29")]
    public async Task Problem_ReturnsRfc9457JsonWithCrmCompatibleExtensions(int statusCode, string expectedTitle, string expectedTypeSuffix)
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddProblemDetails()
            .BuildServiceProvider();

        var ctx = new DefaultHttpContext { RequestServices = services };
        ctx.Request.Path = "/api/proforma/PF20260001";
        using var ms = new MemoryStream();
        ctx.Response.Body = ms;

        const string detail = "Detalle de prueba";
        var result = ApiResponses.Problem(ctx.Request, statusCode, detail);
        await result.ExecuteAsync(ctx);

        Assert.Equal(statusCode, ctx.Response.StatusCode);
        Assert.NotNull(ctx.Response.ContentType);
        Assert.Contains("application/problem+json", ctx.Response.ContentType, StringComparison.OrdinalIgnoreCase);

        ms.Position = 0;
        using var doc = await JsonDocument.ParseAsync(ms);
        var root = doc.RootElement;

        Assert.EndsWith(expectedTypeSuffix, root.GetProperty("type").GetString());
        Assert.Equal(expectedTitle, root.GetProperty("title").GetString());
        Assert.Equal(statusCode, root.GetProperty("status").GetInt32());
        Assert.Equal(detail, root.GetProperty("detail").GetString());
        Assert.Equal("/api/proforma/PF20260001", root.GetProperty("instance").GetString());
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.Equal(detail, root.GetProperty("error").GetString());
    }

    [Fact(DisplayName = "REST Nivel 2: CreatedFile devuelve 201 Created, Location, Content-Disposition y bytes exactos")]
    public async Task CreatedFile_Returns201WithLocationAndPdfPayload()
    {
        var ctx = new DefaultHttpContext();
        using var ms = new MemoryStream();
        ctx.Response.Body = ms;

        var payload = Encoding.UTF8.GetBytes("%PDF-1.4 mock content");
        var result = ApiResponses.CreatedFile(payload, "application/pdf", "Cotizacion_PF20260001.pdf", "/api/proforma/PF20260001");
        await result.ExecuteAsync(ctx);

        Assert.Equal(StatusCodes.Status201Created, ctx.Response.StatusCode);
        Assert.Equal("/api/proforma/PF20260001", ctx.Response.Headers.Location.ToString());
        Assert.Equal("application/pdf", ctx.Response.ContentType);
        Assert.Contains("attachment", ctx.Response.Headers.ContentDisposition.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Cotizacion_PF20260001.pdf", ctx.Response.Headers.ContentDisposition.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(payload.Length, ctx.Response.ContentLength);
        Assert.Equal(payload, ms.ToArray());
    }
}
