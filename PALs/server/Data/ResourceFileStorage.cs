using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace Palsys.Server.Data;

public sealed record ResourceFileDescriptor(string Extension, string ContentType, string OriginalFileName);

public static partial class ResourceMetadataRules
{
    public static bool IsValidTitle(string? title) =>
        !string.IsNullOrWhiteSpace(title)
        && title.Trim().Length <= 180
        && ResourceTitlePattern().IsMatch(title.Trim());

    public static string NormalizeVisibility(string? visibility) =>
        visibility switch
        {
            "public" or "community" => "community",
            "private" => "private",
            _ => "",
        };

    public static bool IsAllowedResourceType(string resourceType) =>
        resourceType.Trim().ToLowerInvariant() is "link" or "pdf" or "media" or "document";

    public static bool IsSafeResourceUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https"
        && string.IsNullOrEmpty(uri.UserInfo);

    public static string NormalizeResourceType(string? resourceType, string? fileName, string? resourceUrl)
    {
        var type = resourceType?.Trim().ToLowerInvariant();
        if (type is not (null or "" or "auto"))
            return type;
        var extension = Path.GetExtension(fileName ?? "");
        if (extension.Length == 0 && Uri.TryCreate(resourceUrl, UriKind.Absolute, out var url))
            extension = Path.GetExtension(url.AbsolutePath);
        return extension.ToLowerInvariant() switch
        {
            ".pdf" => "pdf",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" => "media",
            ".docx" or ".txt" => "document",
            _ => "link",
        };
    }

    [GeneratedRegex(@"^[\p{L}\p{N} #_-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ResourceTitlePattern();
}

public sealed class ResourceFileStorage
{
    public const long MaximumFileBytes = 50_000_000;
    private readonly string storageDirectory;
    private static readonly Regex StorageKeyPattern = new(
        @"^[a-f0-9]{32}\.(pdf|png|jpg|jpeg|gif|webp|docx|txt)$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly IReadOnlyDictionary<string, (string ContentType, string Kind)> AllowedFiles =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            [".pdf"] = ("application/pdf", "pdf"),
            [".png"] = ("image/png", "png"),
            [".jpg"] = ("image/jpeg", "jpeg"),
            [".jpeg"] = ("image/jpeg", "jpeg"),
            [".gif"] = ("image/gif", "gif"),
            [".webp"] = ("image/webp", "webp"),
            [".docx"] = ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "zip"),
            [".txt"] = ("text/plain; charset=utf-8", "text"),
        };

    public ResourceFileStorage(IConfiguration configuration)
    {
        storageDirectory = Path.GetFullPath(
            configuration["RESOURCE_STORAGE_PATH"] ?? Path.Combine("storage", "resources"));
        Directory.CreateDirectory(storageDirectory);
    }

    public static bool TryDescribe(
        IFormFile? file,
        out ResourceFileDescriptor? descriptor,
        out string error)
    {
        descriptor = null;
        if (file is null || file.Length is <= 0 or > MaximumFileBytes)
        {
            error = "Choose a file up to 50 MB.";
            return false;
        }

        var extension = Path.GetExtension(file.FileName);
        if (!AllowedFiles.TryGetValue(extension, out var fileType))
        {
            error = "This file type is not supported. Use PDF, DOCX, TXT, PNG, JPG, GIF, or WEBP.";
            return false;
        }

        using var stream = file.OpenReadStream();
        Span<byte> header = stackalloc byte[12];
        var bytesRead = stream.Read(header);
        var valid = fileType.Kind switch
        {
            "pdf" => bytesRead >= 5 && header[..5].SequenceEqual("%PDF-"u8),
            "png" => bytesRead >= 8
                && header[0] == 137 && header[1] == 80 && header[2] == 78 && header[3] == 71
                && header[4] == 13 && header[5] == 10 && header[6] == 26 && header[7] == 10,
            "jpeg" => bytesRead >= 3 && header[0] == 255 && header[1] == 216 && header[2] == 255,
            "gif" => bytesRead >= 6 && (header[..6].SequenceEqual("GIF87a"u8) || header[..6].SequenceEqual("GIF89a"u8)),
            "webp" => bytesRead >= 12 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8),
            "zip" => bytesRead >= 4 && header[..2].SequenceEqual("PK"u8) && header[2] is 3 or 5 or 7 && header[3] is 4 or 6 or 8,
            "text" => bytesRead > 0 && !header[..bytesRead].Contains((byte)0),
            _ => false,
        };
        if (!valid)
        {
            error = "The file content does not match its file type.";
            return false;
        }

        descriptor = new ResourceFileDescriptor(
            extension.ToLowerInvariant(),
            fileType.ContentType,
            SanitizeFileName(file.FileName));
        error = "";
        return true;
    }

    public async Task<string> SaveAsync(
        IFormFile file,
        ResourceFileDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        var storageKey = $"{Guid.NewGuid():N}{descriptor.Extension}";
        var path = ResolveStoragePath(storageKey);
        var completed = false;
        try
        {
            await using var target = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await file.CopyToAsync(target, cancellationToken);
            completed = true;
            return storageKey;
        }
        finally
        {
            if (!completed && File.Exists(path)) File.Delete(path);
        }
    }

    public FileStream OpenRead(string storageKey) =>
        new(
            ResolveStoragePath(storageKey),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    public bool Delete(string storageKey)
    {
        var path = ResolveStoragePath(storageKey);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public static bool IsValidStorageKey(string? storageKey) =>
        storageKey is not null && StorageKeyPattern.IsMatch(storageKey);

    private string ResolveStoragePath(string storageKey)
    {
        if (!IsValidStorageKey(storageKey))
            throw new InvalidOperationException("The resource storage key is invalid.");
        return Path.Combine(storageDirectory, storageKey);
    }

    private static string SanitizeFileName(string fileName)
    {
        var baseName = Path.GetFileName(fileName.Replace('\\', '/'));
        var safeName = new string(baseName.Where(character => !char.IsControl(character) && character is not ('/' or '\\')).ToArray());
        return string.IsNullOrWhiteSpace(safeName) ? "resource" : safeName[..Math.Min(safeName.Length, 255)];
    }
}
