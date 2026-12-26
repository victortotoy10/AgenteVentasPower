using AgentePower;
using AgentePower.Services;
using Xunit;

namespace AgentePower.Tests;

public class AgentOptionsAndMediaTests
{
    private readonly AgentOptions _opts = new();

    [Fact(DisplayName = "CU-005-EE-1-PP-2: CloseChatRegex detecta despedidas compuestas (regresion BUG-006)")]
    public void CloseChatRegex_MatchesCompoundFarewells()
    {
        Assert.Matches(_opts.CloseChatRegex, "Muchas gracias, eso es todo cierra");
        Assert.Matches(_opts.CloseChatRegex, "Gracias por todo, hasta luego");
        Assert.Matches(_opts.CloseChatRegex, "Listo, nada más gracias");
        Assert.DoesNotMatch(_opts.CloseChatRegex, "Gracias, ahora cotízame 5 breakers");
    }

    [Fact(DisplayName = "CU-005-EE-1-PP-1: DirectHumanRequestRegex detecta solicitudes de asesor humano")]
    public void DirectHumanRequestRegex_DetectsHumanEscalation()
    {
        Assert.Matches(_opts.DirectHumanRequestRegex, "Quiero hablar con un asesor humano");
        Assert.Matches(_opts.DirectHumanRequestRegex, "Pásame con un vendedor por favor");
        Assert.DoesNotMatch(_opts.DirectHumanRequestRegex, "Tiene breakers de 32A?");
    }

    [Fact(DisplayName = "CU-001-EE-1-PP-3: Normaliza telefonos de Ecuador y resuelve unidad comercial (metro vs Unid.)")]
    public void NormalizePhoneAndResolveUnit_WorkCorrectly()
    {
        Assert.Equal("593999000100", AgentOptions.NormalizeEcuadorPhone("0999000100"));
        Assert.Equal("593999000100", AgentOptions.NormalizeEcuadorPhone("999000100"));
        Assert.Equal("593999000100", AgentOptions.NormalizeEcuadorPhone("+593 99 900 0100"));

        var cable = new ProductRecord("Centelsa", "Cables", "THHN", "", "CBL-001", "CABLE THHN #12", "", "{}", "", Unit: "Unid.");
        var breaker = new ProductRecord("Schneider Electric", "Distribución", "Breakers", "Acti9", "A9F74116", "Breaker 1P 16A", "", "{}", "", Unit: "Unid.");
        Assert.Equal("metro", AgentOptions.ResolveCommercialUnit(cable));
        Assert.Equal("Unid.", AgentOptions.ResolveCommercialUnit(breaker));
    }

    [Fact(DisplayName = "CU-002-EE-2-PP-3: LocalMediaStorageService bloquea path traversal y extensiones peligrosas")]
    public void LocalMediaStorageService_BlocksTraversalAndUnsafeExtensions()
    {
        var storage = new LocalMediaStorageService();

        Assert.Equal(".bin", storage.ResolveSafeExtension("malware.exe", "application/octet-stream"));
        Assert.Equal(".pdf", storage.ResolveSafeExtension("lista.pdf", "application/pdf"));
        Assert.False(storage.TryResolveSafeMediaPath("202612", "../../appsettings.json", out _, out _));
        Assert.False(storage.TryResolveSafeMediaPath("../etc", "passwd", out _, out _));
    }

    [Fact(DisplayName = "CU-001-EE-1-PP-4: ShouldUseThinkingMode activa thinking en casos complejos y multimedia")]
    public void ShouldUseThinkingMode_MatchesComplexityRules()
    {
        Assert.False(_opts.ShouldUseThinkingMode("Hola buenas tardes", hasMedia: false, hasDoc: false));
        Assert.True(_opts.ShouldUseThinkingMode("Arranque estrella-triángulo motor 15 HP", hasMedia: false, hasDoc: false));
        Assert.True(_opts.ShouldUseThinkingMode("Ver foto", hasMedia: true, hasDoc: false));
        Assert.True(_opts.ShouldUseThinkingMode("Revisar Excel", hasMedia: false, hasDoc: true));
    }
}
