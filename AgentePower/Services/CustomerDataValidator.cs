using System.Text.RegularExpressions;

namespace AgentePower.Services;

public sealed record FieldValidationResult(
    bool IsValid,
    string? NormalizedValue,
    string? ErrorReason = null,
    string? Warning = null,
    string? DocumentKind = null);

public sealed record MessageValidationFindings(
    List<string> InvalidIdNotes,
    List<string> InvalidEmailNotes)
{
    public bool HasIssues => InvalidIdNotes.Count > 0 || InvalidEmailNotes.Count > 0;
}

/// <summary>
/// Validador determinista homologado con CRM/src/lib/validation.ts para Cédula/RUC de Ecuador y correo electrónico.
/// </summary>
public static class CustomerDataValidator
{
    private const int MaxEmailLength = 120;

    private static readonly Regex EmailRegex = new(
        @"^[a-zA-Z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)+$",
        RegexOptions.Compiled);

    private static readonly Regex ExplicitIdRegex = new(
        @"\b(?:c[eé]dula|c\.?\s*i\.?|ruc|identificaci[oó]n)\b[\s:#=-]*(?:(?:es|son|el|la|n[uú]m(?:ero)?|nro\.?|no\.?)\s+)*[:#=-]*\s*([0-9][0-9\s-]{5,17}[0-9])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex StandaloneNumberRegex = new(
        @"(?<![A-Za-z0-9+])(\d[\d-]{5,15}\d)(?![A-Za-z0-9])",
        RegexOptions.Compiled);

    private static readonly Regex PhoneKeywordPrefixRegex = new(
        @"\b(?:tel[eé]?f?(?:ono)?|tlf|cel(?:ular)?|whatsapp|wsp|llam\w*|contacto|m[oó]vil)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TechnicalUnitSuffixRegex = new(
        @"^\s*(?:a|amp(?:erios?)?|v|volt(?:ios?)?|w|watt(?:s)?|kw|kva|ka|hz|mm2?|cm|m|mts?\.?|metros?|pulg(?:adas?)?|unid(?:ades?)?\.?|pzas?|piezas?|ohm\w*|vac|vdc)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> PlaceholderTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "",
        "N/A",
        "S/N",
        "PENDIENTE",
        "POR DEFINIR",
        "-",
        "SIN RUC",
        "NO TENGO"
    };

    public static bool IsPlaceholder(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return true;
        return PlaceholderTokens.Contains(raw.Trim());
    }

    public static FieldValidationResult ValidateEcuadorId(string? raw)
    {
        if (IsPlaceholder(raw))
        {
            return new FieldValidationResult(false, null, "Sin identificación registrada.");
        }

        var compact = Regex.Replace(raw!.Trim(), @"[\s-]+", string.Empty);
        if (!Regex.IsMatch(compact, @"^\d+$"))
        {
            return new FieldValidationResult(
                false,
                null,
                $"La identificación '{raw.Trim()}' debe contener únicamente dígitos numéricos.");
        }

        if (compact.Length != 10 && compact.Length != 13)
        {
            return new FieldValidationResult(
                false,
                null,
                $"La identificación '{compact}' tiene {compact.Length} dígitos; debe tener 10 dígitos (cédula) o 13 dígitos (RUC).");
        }

        var province = int.Parse(compact[..2]);
        var validProvince = province is >= 1 and <= 24 or 30;
        if (!validProvince)
        {
            return new FieldValidationResult(
                false,
                null,
                $"El código de provincia '{compact[..2]}' en '{compact}' no es válido (debe estar entre 01-24 o 30).");
        }

        var thirdDigit = compact[2] - '0';
        if (compact.Length == 10)
        {
            if (thirdDigit is < 0 or > 5)
            {
                return new FieldValidationResult(
                    false,
                    null,
                    $"El tercer dígito de la cédula '{compact}' debe estar entre 0 y 5.");
            }
            if (!CheckMod10Ecuador(compact))
            {
                return new FieldValidationResult(
                    false,
                    null,
                    $"El dígito verificador de la cédula '{compact}' no es válido (posible error de digitación).");
            }
            return new FieldValidationResult(true, compact, DocumentKind: "cédula");
        }

        // RUC de 13 dígitos
        if (compact.Substring(10, 3) == "000")
        {
            return new FieldValidationResult(
                false,
                null,
                $"El establecimiento del RUC '{compact}' (últimos 3 dígitos) no puede ser 000.");
        }

        if (thirdDigit is >= 0 and <= 5)
        {
            if (!CheckMod10Ecuador(compact[..10]))
            {
                return new FieldValidationResult(
                    false,
                    null,
                    $"El dígito verificador del RUC de persona natural '{compact}' no es válido (posible error de digitación).");
            }
            return new FieldValidationResult(true, compact, DocumentKind: "RUC persona natural");
        }

        if (thirdDigit == 6)
        {
            if (compact.Substring(9, 4) == "0000")
            {
                return new FieldValidationResult(
                    false,
                    null,
                    $"El establecimiento del RUC público '{compact}' no puede ser 0000.");
            }
            var okMod11 = CheckMod11Ecuador(compact, [3, 2, 7, 6, 5, 4, 3, 2], 8);
            return okMod11
                ? new FieldValidationResult(true, compact, DocumentKind: "RUC público")
                : new FieldValidationResult(
                    true,
                    compact,
                    Warning: "Verifica este RUC público con el SRI (el dígito verificador módulo 11 no coincide; puede ser un RUC emitido recientemente).",
                    DocumentKind: "RUC público");
        }

        if (thirdDigit == 9)
        {
            var okMod11 = CheckMod11Ecuador(compact, [4, 3, 2, 7, 6, 5, 4, 3, 2], 9);
            return okMod11
                ? new FieldValidationResult(true, compact, DocumentKind: "RUC societario")
                : new FieldValidationResult(
                    true,
                    compact,
                    Warning: "Verifica este RUC societario con el SRI (el dígito verificador módulo 11 no coincide; puede ser un RUC emitido recientemente).",
                    DocumentKind: "RUC societario");
        }

        return new FieldValidationResult(
            false,
            null,
            $"El tercer dígito del RUC '{compact}' no es válido (debe ser 0-6 o 9).");
    }

    public static FieldValidationResult ValidateEmail(string? raw)
    {
        if (IsPlaceholder(raw))
        {
            return new FieldValidationResult(false, null, "Sin correo registrado.");
        }

        var trimmed = raw!.Trim();
        if (trimmed.Length > MaxEmailLength)
        {
            return new FieldValidationResult(
                false,
                null,
                $"El correo '{trimmed}' supera el límite de {MaxEmailLength} caracteres.");
        }

        if (trimmed.Contains("..", StringComparison.Ordinal) || !EmailRegex.IsMatch(trimmed))
        {
            return new FieldValidationResult(
                false,
                null,
                $"El correo electrónico '{trimmed}' no tiene un formato válido (ej. compras@empresa.ec).");
        }

        return new FieldValidationResult(true, trimmed.ToLowerInvariant(), DocumentKind: "correo electrónico");
    }

    public static MessageValidationFindings InspectCustomerMessage(string? message, bool aiAskedForId = false)
    {
        var invalidIds = new List<string>();
        var invalidEmails = new List<string>();
        if (string.IsNullOrWhiteSpace(message))
        {
            return new MessageValidationFindings(invalidIds, invalidEmails);
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Correos mal formados
        foreach (var rawToken in message.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!rawToken.Contains('@')) continue;
            var cleaned = rawToken.Trim('"', '\'', '<', '>', '(', ')', '[', ']', ',', ';', ':', '!', '?', '.');
            if (string.IsNullOrWhiteSpace(cleaned) || cleaned == "@") continue;
            var emailCheck = ValidateEmail(cleaned);
            if (!emailCheck.IsValid && !string.IsNullOrWhiteSpace(emailCheck.ErrorReason) && seenEmails.Add(cleaned))
            {
                invalidEmails.Add(emailCheck.ErrorReason);
            }
        }

        // 2. Caso A: identificación explícita precedida por palabra clave
        foreach (Match match in ExplicitIdRegex.Matches(message))
        {
            var rawCandidate = match.Groups[1].Value.Trim();
            var compact = Regex.Replace(rawCandidate, @"[\s-]+", string.Empty);
            if (compact.Length < 7) continue;

            var idCheck = ValidateEcuadorId(rawCandidate);
            if (!idCheck.IsValid && !string.IsNullOrWhiteSpace(idCheck.ErrorReason) && seenIds.Add(compact))
            {
                invalidIds.Add(idCheck.ErrorReason);
            }
        }

        // 3. Caso B: secuencia numérica aislada sin etiqueta
        foreach (Match match in StandaloneNumberRegex.Matches(message))
        {
            var rawCandidate = match.Groups[1].Value.Trim();
            var compact = Regex.Replace(rawCandidate, @"[\s-]+", string.Empty);
            if (compact.Length is < 7 or > 15) continue;
            if (seenIds.Contains(compact)) continue;

            // Descartar si ya fue evaluada como prefijo de código con guión + letras (ej. 3VA1116-3ED36)
            var afterStart = match.Index + match.Length;
            var trailing = afterStart < message.Length ? message[afterStart..] : string.Empty;
            if (TechnicalUnitSuffixRegex.IsMatch(trailing)) continue;

            // Descartar si el prefijo inmediato indica teléfono/celular
            var prefixStart = Math.Max(0, match.Index - 28);
            var prefixWindow = message[prefixStart..match.Index];
            if (compact.StartsWith("5939", StringComparison.Ordinal)) continue;
            if (compact.StartsWith("09", StringComparison.Ordinal) && PhoneKeywordPrefixRegex.IsMatch(prefixWindow)) continue;

            if (!aiAskedForId)
            {
                if (compact.Length != 10 && compact.Length != 13) continue;
                // Sin contexto de solicitud de cédula, 09XXXXXXXX puede ser un celular ecuatoriano
                if (compact.Length == 10 && compact.StartsWith("09", StringComparison.Ordinal)) continue;
            }

            var idCheck = ValidateEcuadorId(rawCandidate);
            if (!idCheck.IsValid && !string.IsNullOrWhiteSpace(idCheck.ErrorReason) && seenIds.Add(compact))
            {
                invalidIds.Add(idCheck.ErrorReason);
            }
        }

        return new MessageValidationFindings(invalidIds, invalidEmails);
    }

    private static bool CheckMod10Ecuador(string digits10)
    {
        int[] coefs = [2, 1, 2, 1, 2, 1, 2, 1, 2];
        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            var prod = (digits10[i] - '0') * coefs[i];
            if (prod >= 10) prod -= 9;
            sum += prod;
        }
        var verifier = (10 - (sum % 10)) % 10;
        return verifier == (digits10[9] - '0');
    }

    private static bool CheckMod11Ecuador(string digits, int[] coefs, int verifierIndex)
    {
        var sum = 0;
        for (var i = 0; i < coefs.Length; i++)
        {
            sum += (digits[i] - '0') * coefs[i];
        }
        var rem = sum % 11;
        var verifier = rem == 0 ? 0 : 11 - rem;
        return verifier == (digits[verifierIndex] - '0');
    }
}
