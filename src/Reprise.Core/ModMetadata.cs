using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace Reprise.Core;

/// <summary>Optional public details. Image pixels are fixed-size, so opening a mod never
/// requires decoding an untrusted compressed image or following a remote URL.</summary>
public sealed record ModMetadata(string Name = "", string Author = "", string DownloadSource = "",
    string? ImageRgba = null, int Version = 1,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? ModVersion = null)
{
    public const int MaxVersionLength = 64;
    public const int ImageSize = 256;
    private const int PixelBytes = ImageSize * ImageSize * 4;
    internal const int MaxBytes = 384 * 1024;

    public void Validate()
    {
        if (Version != 1) throw new InvalidDataException("Unsupported mod details version.");
        if (ModVersion != null && (ModVersion.Length > MaxVersionLength || string.IsNullOrWhiteSpace(ModVersion) ||
            ModVersion.Any(char.IsControl) || ModVersion.Trim() != ModVersion))
            throw new InvalidDataException($"Use a single line of up to {MaxVersionLength} characters for the mod version.");
        if (!ValidLabel(Name) || !ValidLabel(Author))
            throw new InvalidDataException("Use a single line of up to 120 characters for each name.");
        if (DownloadSource == null || DownloadSource.Length > 2048 ||
            DownloadSource != "" && (DownloadSource.Any(char.IsWhiteSpace) || DownloadSource.Any(char.IsControl) ||
                DownloadSource.Contains('\\') || !Uri.TryCreate(DownloadSource, UriKind.Absolute, out var url) ||
                url.Scheme != Uri.UriSchemeHttps || url.UserInfo != "" || url.Host == ""))
            throw new InvalidDataException("Use an HTTPS download page without credentials, or leave it blank.");
        if (ImageRgba != null && (ImageRgba.Length != Base64Url.GetEncodedLength(PixelBytes) ||
            !Base64Url.IsValid(ImageRgba, out int length) || length != PixelBytes))
            throw new InvalidDataException("Invalid mod image.");

        static bool ValidLabel(string text) => text is { Length: <= 120 } && !text.Any(char.IsControl);
    }

    internal static string EntryName(ReadOnlySpan<byte> bytes) =>
        $"Reprise/{Convert.ToHexString(SHA256.HashData(bytes).AsSpan(0, 16))}.json";

    internal static ModMetadata Parse(string name, ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes || name != EntryName(data))
            throw new InvalidDataException("Invalid mod details size or content identifier.");
        try
        {
            var details = JsonSerializer.Deserialize<ModMetadata>(data, new JsonSerializerOptions
                { MaxDepth = 4, AllowDuplicateProperties = false, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow })
                ?? throw new InvalidDataException("Missing mod details.");
            details.Validate();
            return details;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid mod details JSON.", ex); }
    }
}
