using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;

namespace AgentePower;

/// <summary>
/// Configuración centralizada del servicio (variables de entorno, regex compartidos y utilidades de autenticación interna).
/// </summary>
public sealed class AgentOptions
{
    public bool IsDevelopment { get; }
    public string VerifyToken { get; }

    public AgentOptions(IHostEnvironment? env = null)
    {
        IsDevelopment = env?.IsDevelopment()
            ?? string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase);
        VerifyToken = Environment.GetEnvironmentVariable("VERIFY_TOKEN")
            ?? (IsDevelopment ? "PowerElectriMK_Token_2026" : "");
    }
    public string MetaAccessToken { get; } = Environment.GetEnvironmentVariable("META_TOKEN") ?? "";
    public string MetaAppSecret { get; } = Environment.GetEnvironmentVariable("META_APP_SECRET") ?? "";
    public string PhoneNumberId { get; } = Environment.GetEnvironmentVariable("PHONE_NUMBER_ID") ?? "1366071403267166";
    public string WhatsAppApiUrl => $"https://graph.facebook.com/v20.0/{PhoneNumberId}/messages";

    public string GeminiApiKey { get; } = Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? "";
    public string GeminiModelId { get; } = Environment.GetEnvironmentVariable("GEMINI_MODEL") ?? "gemini-2.5-flash";
    public string GeminiFallbackModelId { get; } = (Environment.GetEnvironmentVariable("GEMINI_FALLBACK_MODEL") ?? "gemini-flash-lite-latest").Trim();

    public int InactivityNudgeMinutes { get; } = int.TryParse(
        Environment.GetEnvironmentVariable("INACTIVITY_NUDGE_MINUTES"),
        out var parsedInactivityMin)
        ? parsedInactivityMin
        : 10;

    public int HumanModeAutoResumeHours { get; } = int.TryParse(
        Environment.GetEnvironmentVariable("HUMAN_MODE_AUTO_RESUME_HOURS"),
        out var parsedAutoResumeHours)
        ? Math.Clamp(parsedAutoResumeHours, 0, 168)
        : 4;

    public int SessionIdleResetHours { get; } = int.TryParse(
        Environment.GetEnvironmentVariable("SESSION_IDLE_RESET_HOURS"),
        out var parsedSessionIdleHours)
        ? Math.Clamp(parsedSessionIdleHours, 0, 720)
        : 24;

    public int ProformaValidityDays { get; } = int.TryParse(
        Environment.GetEnvironmentVariable("PROFORMA_VALIDITY_DAYS"),
        out var parsedValidityDays) && parsedValidityDays > 0
        ? Math.Clamp(parsedValidityDays, 1, 90)
        : 7;

    public string AdvisorWhatsAppNumber { get; } = NormalizeEcuadorPhone(
        Environment.GetEnvironmentVariable("ADVISOR_WHATSAPP_NUMBER") ?? "");
    public double AdvisorMaxDiscountPercent { get; } = double.TryParse(
        Environment.GetEnvironmentVariable("ADVISOR_MAX_DISCOUNT_PCT"),
        System.Globalization.NumberStyles.Any,
        System.Globalization.CultureInfo.InvariantCulture,
        out var parsedAdvDisc) && parsedAdvDisc >= 0
        ? Math.Clamp(parsedAdvDisc, 0, 50)
        : 20.0;
    public double SupervisorMaxDiscountPercent { get; } = double.TryParse(
        Environment.GetEnvironmentVariable("SUPERVISOR_MAX_DISCOUNT_PCT"),
        System.Globalization.NumberStyles.Any,
        System.Globalization.CultureInfo.InvariantCulture,
        out var parsedSupDisc) && parsedSupDisc >= 0
        ? Math.Clamp(parsedSupDisc, 0, 80)
        : 50.0;
    public HashSet<string> SupervisorWhatsAppNumbers { get; } = ParsePhoneSet(
        Environment.GetEnvironmentVariable("SUPERVISOR_WHATSAPP_NUMBERS"));
    public HashSet<string> AdditionalAdvisorNumbers { get; } = ParsePhoneSet(
        Environment.GetEnvironmentVariable("ADDITIONAL_ADVISOR_NUMBERS"));
    public string AdvisorTemplateName { get; } = (Environment.GetEnvironmentVariable("ADVISOR_TEMPLATE_NAME") ?? "").Trim();

    public static HashSet<string> ParsePhoneSet(string? rawCsv)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(rawCsv)) return set;
        foreach (var token in rawCsv.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var norm = NormalizeEcuadorPhone(token);
            if (!string.IsNullOrWhiteSpace(norm)) set.Add(norm);
        }
        return set;
    }
    public string AdvisorTemplateLang { get; } = (Environment.GetEnvironmentVariable("ADVISOR_TEMPLATE_LANG") ?? "es").Trim();
    // Mantener vacío por defecto hasta contar con aprobación oficial de Meta (ej. pemk_proforma_lista_v1).
    public string ClientProformaTemplateName { get; } = (Environment.GetEnvironmentVariable("CLIENT_PROFORMA_TEMPLATE_NAME") ?? "").Trim();
    public string ClientProformaTemplateLang { get; } = (Environment.GetEnvironmentVariable("CLIENT_PROFORMA_TEMPLATE_LANG") ?? "es").Trim();
    public string CrmBaseUrl { get; } = (Environment.GetEnvironmentVariable("CRM_BASE_URL") ?? "https://crm.powerelectrimk.com").TrimEnd('/');
    public string InternalApiKey { get; } = Environment.GetEnvironmentVariable("INTERNAL_API_KEY") ?? "";

    public Regex DirectHumanRequestRegex { get; } = new(
        @"\b(hablar\s+con\s+(?:un[ao]?\s+)?(?:asesor[a]?|human[oa]|persona|ejecutiv[oa]|vendedor[a]?|alguien|kely|kelly|ingenier[ao])|atenci[oó]n\s+personalizada|p[aá]s[ae]me\s+(?:directo\s+)?con|comun[ií]c[ae]me\s+con|transfi[eé]r(?:eme|ame)\s+con|der[ií]vame\s+con|quiero\s+(?:un[ao]?\s+)?(?:asesor[a]?|human[oa]))\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public Regex PauseHandoffRegex { get; } = new(
        @"\b(hablar\s+con\s+(?:un[ao]?\s+)?(?:asesor[a]?|human[oa]|persona|ejecutiv[oa]|vendedor[a]?|alguien|kely|kelly|ingenier[ao])|atenci[oó]n\s+personalizada|p[aá]s[ae]me\s+(?:directo\s+)?con|comun[ií]c[ae]me|necesito\s+(?:cr[eé]dito|plazo)|d[ií]as\s+de\s+plazo|cr[eé]dito\s+(?:comercial|directo)|descuento\s+(?:por\s+)?volumen|reclamo|queja|garant[ií]a|no\s+me\s+sirve)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public Regex QuoteIntentRegex { get; } = new(
        @"\b(cotiz(?:ar|aci[oó]n|aciones|enme|ame)|proforma(?:s|me|r)?|precio(?:s)?|cu[aá]nto\s+(?:cuesta|vale|sale)|valor\s+(?:unitario|total)|presupuesto|orden\s+de\s+compra|factur(?:a|aci[oó]n)|unidades|cantidad(?:es)?|stock|disponibilidad|tiempo\s+de\s+entrega)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public Regex FollowupDataRegex { get; } = new(
        @"(\b\d+\s*(?:unidad(?:es)?|piezas?|pzas?|mts?|metros?|rollos?|cajas?|equipos?|tablero(?:s)?)\b|\b(?:necesito\s+\d+|son\s+\d+|quiero\s+\d+|para\s+(?:la\s+)?empresa|a\s+nombre\s+de|mi\s+nombre|c[eé]dula|c\.i\.|mi\s+correo)\b|\b\d{10,13}\b|@[\w.-]+\.\w+|\b(?:guayaquil|quito|cuenca|manta|ambato|machala|santo\s+domingo|daule|samborond[oó]n|dur[aá]n|portoviejo|loja|riobamba|ibarra|ecuador|empresa|constructora|s\.a\.|c[ií]a|ltda|ruc)\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public Regex ContinuePreviousIntentRegex { get; } = new(
        @"(\b20\d{10}\b|#\d{6,}|\b(proforma\s+anterior|cotizaci[oó]n\s+anterior|pedido\s+anterior|consulta\s+anterior|lo\s+de\s+ayer|lo\s+que\s+cotizamos|retomar|continuar\s+(?:con\s+)?(?:la|mi|esa|aquella)\s+(?:proforma|cotizaci[oó]n|consulta|pedido)|sigue\s+vigente|sobre\s+la\s+proforma|misma\s+proforma|agreg(?:a|ar|ame|ale)\s+.*(?:proforma|cotizaci[oó]n)\s+(?:anterior|de\s+ayer))\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public Regex CloseChatRegex { get; } = new(
        @"^\s*(?:(?:ok|okay|listo|perfecto|bueno|bien|vale|entendido)[,\s!.]*)?(?:(?:muchas\s+|mil\s+)?gracias(?:\s+por\s+(?:todo|la\s+ayuda|la\s+atenci[oó]n|su\s+ayuda|su\s+atenci[oó]n))?[,\s!.]*)?(?:(?:todo\s+listo|listo)[,\s]+)?(?:eso\s+(?:es|ser[ií]a)\s+todo|nada\s+m[aá]s|no\s+gracias|no\s+quiero\s+nada(?:\s+m[aá]s)?|ya\s+no\s+(?:quiero|necesito)\s+nada(?:\s+m[aá]s)?|cierra(?:\s+ya)?|cerrar(?:\s+ya)?(?:\s+(?:el\s+)?chat|\s+(?:la\s+)?conversaci[oó]n)?|chao|chau|adi[oó]s|hasta\s+(?:luego|pronto|ma[nñ]ana)|nos\s+vemos|que\s+teng(?:a|an|as)\s+(?:un[a]?\s+)?(?:buen|excelente|lindo|feliz)\s+(?:d[ií]a|tarde|noche)|muchas\s+gracias\s+por\s+todo)(?:[,\s!.]+(?:(?:muchas\s+)?gracias(?:\s+por\s+(?:todo|su\s+atenci[oó]n|la\s+ayuda))?|chao|chau|adi[oó]s|hasta\s+(?:luego|pronto|ma[nñ]ana)|nos\s+vemos|no\s+quiero\s+nada(?:\s+m[aá]s)?|ya\s+no\s+(?:quiero|necesito)\s+nada(?:\s+m[aá]s)?|cierra(?:\s+ya)?|cerrar(?:\s+ya)?(?:\s+(?:el\s+)?chat|\s+(?:la\s+)?conversaci[oó]n)?|que\s+teng(?:a|an|as)\s+(?:un[a]?\s+)?(?:buen|excelente|lindo|feliz)\s+(?:d[ií]a|tarde|noche)))*[\s!?.,👍😊]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public Regex TrivialSkipRagRegex { get; } = new(
        @"^\s*(?:(?:hola(?:\s+a\s+todos)?|buenas)[,\s]+)?(?:hola(?:\s+a\s+todos)?|ola(?:\s+ola)?(?:\s+pasa(?:\s+pasa)?)?|al[oó]|buenas|buen(?:os|as)\s+(?:d[ií]as|tardes|noches)|saludos)(?:[,\s¿]+(?:c[oó]mo\s+est[aá]n?|qu[eé]\s+tal))?[\s!?.,😊👍]*$|^\s*[¿]?(?:c[oó]mo\s+est[aá]n?|qu[eé]\s+tal|sigue\s+ah[ií]|est[aá]n\s+ah[ií]|gracias|muchas\s+gracias|ok|okay|listo|perfecto|entendido|vale|bien|de\s+acuerdo|s[ií]|no|genial|excelente)[\s!?.,😊👍]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public Regex ComplexThinkingRegex { get; } = new(
        @"\b(equivalente|sustituto|reemplazo|compatible|compatibilidad|comparar|diferencia|vs\.?|versus|trif[aá]sic[oa]|monof[aá]sic[oa]|arranque|estrella|tri[aá]ngulo|tablero|diagrama|esquema|calcular|dimensionar|recomiend\w*|amperaje|panel(?:es)?\s+solar(?:es)?|inversor|fotovoltaic[oa]|corriente\s+(?:continua|alterna)|dc|kw|hp|kva|440v|480v|media\s+tensi[oó]n|variador|plc|profinet|modbus|lista|listado|varios\s+productos|proforma\s+de\s+los)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public Regex ClosingSignalRegex { get; } = new(
        @"\b(ya\s+(?:transfer[ií]|pagu[eé]|deposit[eé]|hice\s+el\s+pago|hice\s+la\s+transferencia)|comprobante(?:\s+de\s+pago)?|orden\s+de\s+compra|apruebo\s+la\s+(?:proforma|cotizaci[oó]n)|proforma\s+aprobada|fact[uú]r(?:ame|enme|ar)|procede\s+con\s+(?:la\s+compra|el\s+pedido|la\s+factura)|paso\s+a\s+retirar|confirmo\s+(?:el\s+pedido|la\s+compra))\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string NormalizeEcuadorPhone(string? raw)
    {
        var digits = new string((raw ?? "").Where(char.IsDigit).ToArray());
        if (digits.StartsWith("0") && digits.Length == 10) return "593" + digits[1..];
        if (digits.Length == 9 && digits.StartsWith("9")) return "593" + digits;
        return digits;
    }

    public bool IsAuthorizedInternalRequest(HttpRequest req)
    {
        if (string.IsNullOrWhiteSpace(InternalApiKey))
        {
            if (!IsDevelopment) return false;
            var remoteIp = req.HttpContext.Connection.RemoteIpAddress;
            return remoteIp == null || IPAddress.IsLoopback(remoteIp);
        }

        var providedKey = req.Headers["X-Api-Key"].FirstOrDefault();
        if (string.IsNullOrEmpty(providedKey)) return false;

        var expectedBytes = Encoding.UTF8.GetBytes(InternalApiKey);
        var providedBytes = Encoding.UTF8.GetBytes(providedKey);
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    public bool IsValidVerifyToken(string? providedToken)
    {
        if (string.IsNullOrWhiteSpace(VerifyToken) || string.IsNullOrWhiteSpace(providedToken))
        {
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(VerifyToken);
        var providedBytes = Encoding.UTF8.GetBytes(providedToken);
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    public static string ResolveCommercialUnit(ProductRecord p)
    {
        var u = string.IsNullOrWhiteSpace(p.Unit) ? "Unid." : p.Unit.Trim();
        if (!u.Equals("Unid.", StringComparison.OrdinalIgnoreCase) &&
            !u.Equals("Unidad", StringComparison.OrdinalIgnoreCase))
        {
            return u;
        }

        var nameUp = (p.Name ?? string.Empty).ToUpperInvariant();
        var codeUp = (p.Code ?? string.Empty).ToUpperInvariant();
        if (nameUp.Contains("ROLLO") || nameUp.Contains("CAJA") || nameUp.Contains("CORTADORA") ||
            nameUp.Contains("CONECTOR") || nameUp.Contains("ABRAZADERA") || nameUp.Contains("TERMINAL") ||
            nameUp.Contains("GRAPA") || nameUp.Contains("ADAPTADOR") || nameUp.Contains("ACOPLE") ||
            nameUp.Contains("KIT"))
        {
            return u;
        }

        if (codeUp.StartsWith("CBL-") || codeUp.StartsWith("FDA-") ||
            nameUp.StartsWith("CABLE ") || nameUp.StartsWith("FUNDA SELLADA ") ||
            nameUp.StartsWith("FUNDA BX ") || nameUp.StartsWith("FUNDA P.V.C") || nameUp.StartsWith("FUNDA FLEX"))
        {
            return "metro";
        }

        return u;
    }

    public bool ShouldUseThinkingMode(string text, bool hasMedia, bool hasDoc)
    {
        if (hasMedia || hasDoc) return true;
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length >= 140) return true;
        if (trimmed.Count(c => c == '\n') >= 2) return true;
        return ComplexThinkingRegex.IsMatch(trimmed);
    }
}
