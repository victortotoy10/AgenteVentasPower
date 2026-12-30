using AgentePower.Services;
using Xunit;

namespace AgentePower.Tests;

public class CommunicationPolicyTests
{
    [Fact(DisplayName = "CU-006-EE-1-COM-1: SystemInstruction incluye las 4 reglas estrictas sin contradicciones")]
    public void BuildSystemInstruction_IncludesStrictCommunicationRules_AndHasNoContradictions()
    {
        var prompt = GeminiAiAgentService.BuildSystemInstruction(
            esConversacionEnCurso: true,
            esImagenVisual: false,
            hasDoc: false,
            mediaMimeType: null,
            canaryToken: "CANARY_TEST123");

        Assert.Contains("CERO SUPOSICIONES DE CONTEXTO", prompt);
        Assert.Contains("ALCANCE DE DOCUMENTOS", prompt);
        Assert.Contains("STOCK Y MARCAS", prompt);
        Assert.Contains("ANTI-ECO", prompt);
        Assert.Contains("para emitir la proforma formal", prompt);
        Assert.DoesNotContain("datos de facturación", prompt);
        Assert.DoesNotContain("`su proyecto`", prompt);
    }

    [Fact(DisplayName = "CU-006-EE-1-COM-2: Guardrail elimina 'para su proyecto' solo si el cliente no lo menciono")]
    public void ApplyCommunicationGuardrails_RemovesProjectAssumption_OnlyWhenCustomerDidNotMentionProject()
    {
        var historyWithoutProject = new List<ChatRecord>
        {
            new("user", "necesito terminales de compresión"),
            new("model", "Anotado. ¿Qué calibre y cantidad necesita?")
        };

        var sanitized = GeminiAiAgentService.ApplyCommunicationGuardrails(
            "¿Qué calibre y cantidad exacta de terminales requiere para su proyecto industrial?",
            "Burndy",
            historyWithoutProject);

        Assert.DoesNotContain("proyecto", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("¿Qué calibre y cantidad exacta de terminales requiere?", sanitized);

        var historyWithProject = new List<ChatRecord>
        {
            new("user", "es para mi proyecto de planta eléctrica"),
            new("model", "Entendido.")
        };

        var preserved = GeminiAiAgentService.ApplyCommunicationGuardrails(
            "¿Qué calibre necesita para su proyecto?",
            "Burndy",
            historyWithProject);

        Assert.Contains("para su proyecto", preserved, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "CU-006-EE-1-COM-3: Guardrail reemplaza 'para la facturacion' por 'para emitir la proforma formal'")]
    public void ApplyCommunicationGuardrails_ReplacesBillingTermsWithProformaTerms()
    {
        var history = new List<ChatRecord>
        {
            new("user", "24 terminales 250 MCM")
        };

        var result = GeminiAiAgentService.ApplyCommunicationGuardrails(
            "¿A qué ciudad se realizaría el despacho y cuál es su número de cédula o RUC para la facturación?",
            "Quito",
            history);

        Assert.DoesNotContain("facturación", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("para emitir la proforma formal", result);
    }

    [Fact(DisplayName = "CU-006-EE-1-COM-4: Guardrail evita eco de cierre y preserva intacto el marcador PROFORMA_BORRADOR")]
    public void ApplyCommunicationGuardrails_PreventsClosingEcho_AndPreservesProformaTag()
    {
        var history = new List<ChatRecord>
        {
            new("user", "confírmeme la disponibilidad"),
            new("model", "Entendido. Un asesor comercial validará la disponibilidad exacta y le enviará la proforma formal con los precios por este chat en breve.\n\n¿Desea agregar algún otro material a su cotización mientras tanto?")
        };

        const string tag = "[[PROFORMA_BORRADOR: ITEMS=S/C~Terminal~Unid.=24 | CLIENTE=Demo | RUC=POR DEFINIR | CIUDAD=Quito]]";
        var rawOutput =
            "Entendido.\n\nUn asesor comercial validará la disponibilidad exacta y le enviará la proforma formal con los precios por este chat en breve.\n" + tag;

        var result = GeminiAiAgentService.ApplyCommunicationGuardrails(rawOutput, "no", history);

        Assert.Contains("Perfecto, quedamos atentos. En breve el asesor se comunica con usted por este medio.", result);
        Assert.Contains(tag, result);
        Assert.DoesNotContain("validará la disponibilidad exacta", result);
    }

    [Fact(DisplayName = "CU-006-EE-1-COM-5: Saludo inicial usa apertura cordial '¿En qué le podemos ayudar hoy?'")]
    public void BuildSystemInstruction_FirstContact_UsesWarmGreeting()
    {
        var prompt = GeminiAiAgentService.BuildSystemInstruction(
            esConversacionEnCurso: false,
            esImagenVisual: false,
            hasDoc: false,
            mediaMimeType: null,
            canaryToken: "CANARY_TEST456");

        Assert.Contains("bienvenido a *Power ElectriMK*. ¿En qué le podemos ayudar hoy?", prompt);
    }

    [Fact(DisplayName = "CU-006-EE-1-COM-6: Anti-eco ante negacion con urgencia responde breve priorizando requerimiento")]
    public void ApplyCommunicationGuardrails_PreventsClosingEcho_OnNegationWithUrgency()
    {
        var history = new List<ChatRecord>
        {
            new("user", "ciudad: Guayaquil"),
            new("model", "Listo.\n• 2 unidades demo\n\nUn asesor comercial revisará existencias y le enviará el documento con precios por este mismo chat en breve. ¿Desea agregar algún otro material mientras tanto?")
        };

        var rawOutput =
            "Entendido, procesamos su solicitud de inmediato. Un asesor comercial revisará su requerimiento y le enviará la proforma formal con precios a su nombre por este medio en el menor tiempo posible.";

        var result = GeminiAiAgentService.ApplyCommunicationGuardrails(rawOutput, "NO, AYUDEME PRONTO", history);

        Assert.Equal("Perfecto, ya priorizamos su requerimiento. En breve el asesor se comunica con usted por este medio.", result);
    }
}
