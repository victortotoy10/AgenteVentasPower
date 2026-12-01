using System.Text.RegularExpressions;

namespace AgentePower.Services;

/// <summary>
/// Gestión segura de almacenamiento local de archivos multimedia (validación MIME/extensión y traversal guard).
/// </summary>
public sealed class LocalMediaStorageService : IMediaStorageService
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".pdf", ".ogg", ".mp3", ".m4a", ".amr", ".aac", ".xlsx", ".xls", ".csv"
    };

    public string NormalizeMimeType(string? rawMime) =>
        (rawMime ?? string.Empty).Split(';', 2)[0].Trim().ToLowerInvariant();

    public string ResolveSafeExtension(string? originalFilename, string cleanMime)
    {
        if (!string.IsNullOrWhiteSpace(originalFilename))
        {
            var ext = Path.GetExtension(originalFilename.Trim()).ToLowerInvariant();
            if (AllowedExtensions.Contains(ext)) return ext;
        }

        return cleanMime switch
        {
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "application/pdf" => ".pdf",
            "audio/ogg" or "audio/opus" => ".ogg",
            "audio/mpeg" or "audio/mp3" => ".mp3",
            "audio/mp4" or "audio/m4a" => ".m4a",
            "audio/amr" => ".amr",
            "audio/aac" => ".aac",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx",
            "application/vnd.ms-excel" => ".xls",
            "text/csv" or "application/csv" => ".csv",
            _ => ".bin"
        };
    }

    public string GetContentTypeFromExtension(string ext) => ext.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        ".ogg" => "audio/ogg",
        ".mp3" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".amr" => "audio/amr",
        ".aac" => "audio/aac",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".xls" => "application/vnd.ms-excel",
        ".csv" => "text/csv",
        _ => "application/octet-stream"
    };

    public async Task<(string? Url, string? CleanMime)> SaveMediaToDiskAsync(
        byte[] bytes,
        string? mimeType,
        string? preferredId,
        string? originalFilename = null)
    {
        try
        {
            if (bytes.Length == 0) return (null, null);
            var cleanMime = NormalizeMimeType(mimeType);
            var ext = ResolveSafeExtension(originalFilename, cleanMime);
            if (ext == ".bin") return (null, string.IsNullOrWhiteSpace(cleanMime) ? null : cleanMime);
            if (string.IsNullOrWhiteSpace(cleanMime))
            {
                cleanMime = GetContentTypeFromExtension(ext);
            }

            var folder = DateTime.UtcNow.AddHours(-5).ToString("yyyyMM");
            var mediaDir = Path.Combine(AppContext.BaseDirectory, "media", folder);
            Directory.CreateDirectory(mediaDir);

            var rawId = new string((preferredId ?? "").Where(char.IsLetterOrDigit).ToArray());
            var safePrefix = rawId.Length >= 8
                ? rawId[..Math.Min(24, rawId.Length)]
                : Guid.NewGuid().ToString("N")[..12];
            var fileName = $"{safePrefix}_{DateTime.UtcNow:ddHHmmss}{ext}";
            var fullPath = Path.Combine(mediaDir, fileName);

            await File.WriteAllBytesAsync(fullPath, bytes);
            return ($"/api/media/{folder}/{fileName}", cleanMime);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO MEDIA DISK] No se pudo guardar archivo multimedia: {ex.Message}");
            return (null, null);
        }
    }

    public bool TryResolveSafeMediaPath(string folder, string filename, out string fullPath, out string contentType)
    {
        fullPath = string.Empty;
        contentType = "application/octet-stream";

        if (!Regex.IsMatch(folder ?? "", @"^\d{6}$") || !Regex.IsMatch(filename ?? "", @"^[A-Za-z0-9._-]+$"))
        {
            return false;
        }

        var mediaRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "media"));
        var candidatePath = Path.GetFullPath(Path.Combine(mediaRoot, folder!, filename!));
        if (!candidatePath.StartsWith(mediaRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(candidatePath))
        {
            return false;
        }

        fullPath = candidatePath;
        contentType = GetContentTypeFromExtension(Path.GetExtension(candidatePath));
        return true;
    }
}
