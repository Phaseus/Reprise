using System.Text.Json;

namespace Reprise.Core;

public sealed record GameProfile(int SchemaVersion, string Game, Dictionary<uint, string> Titles,
    string? BankSha256 = null, IntroPair[]? Pairs = null, string? Source = null)
{
    private const int MaximumBytes = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions ReadOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, MaxDepth = 8
    };
    private static readonly JsonSerializerOptions EditorOptions = new(ReadOptions)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public static GameProfile Load(string path, string? game) => Read(path, game, ReadOptions);

    // Refuse fields the editor cannot preserve, including private local settings.
    public static GameProfile OpenForEditing(string path) => Read(path, null, EditorOptions);

    private static GameProfile Read(string path, string? game, JsonSerializerOptions options)
    {
        using var file = File.OpenRead(path);
        CheckSize(file.Length);
        return Validate(JsonSerializer.Deserialize<GameProfile>(file, options), game);
    }

    private static void CheckSize(long bytes)
    {
        if (bytes > MaximumBytes)
            throw new InvalidDataException("Profiles cannot exceed 4 MiB.");
    }

    public static GameProfile ParseJson(string json)
    {
        CheckSize(System.Text.Encoding.UTF8.GetByteCount(json));
        return Validate(JsonSerializer.Deserialize<GameProfile>(json, EditorOptions), null);
    }

    public string ToJson()
    {
        Validate(this, null);
        string json = JsonSerializer.Serialize(this, EditorOptions);
        CheckSize(System.Text.Encoding.UTF8.GetByteCount(json));
        return json;
    }

    public async Task SaveCopyAsync(string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(destination);
        if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Contains(':') || Path.GetFileName(path).Equals("Reprise.local.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a new .json filename other than Reprise.local.json.");
        SoundBankWriter.CheckNewDestination(path);
        string json = ToJson();
        string staging = Path.Combine(Path.GetDirectoryName(path)!, $".profile-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            await using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous))
            {
                created = true;
                await file.WriteAsync(System.Text.Encoding.UTF8.GetBytes(json), token);
            }
            if (OpenForEditing(staging).ToJson() != json)
                throw new InvalidDataException("The saved profile did not match the editor.");
            token.ThrowIfCancellationRequested();
            File.Move(staging, path);
            created = false;
        }
        finally
        {
            if (created) File.Delete(staging);
        }
    }

    private static GameProfile Validate(GameProfile? result, string? game)
    {
        if (result is not { SchemaVersion: 1, Titles: not null } ||
            string.IsNullOrWhiteSpace(result.Game) || result.Game.Length > 100 ||
            result.Game != result.Game.Trim() ||
            game != null && !string.Equals(result.Game, game, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(game == null
                ? "Use schemaVersion 1, a game name of 1–100 characters and a titles object."
                : $"Select a version 1 profile for {game}.");
        if (result.Titles.Any(p => p.Key == 0 || string.IsNullOrWhiteSpace(p.Value) || p.Value.Length > 180))
            throw new InvalidDataException("Every profile title needs a nonzero WEM ID and a short name.");
        if ((result.BankSha256 != null || result.Pairs is { Length: > 0 }) &&
            (result.BankSha256 is not { Length: 64 } || !result.BankSha256.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("Choose the original bank or enter its 64-character SHA-256 for the pairs.");
        if (result.Pairs is { Length: > 0 } pairs &&
            (pairs.Any(p => p == null || p.IntroId == 0 || p.ThemeId == 0 || p.IntroId == p.ThemeId ||
                 p.Name is { Length: > 180 } || p.Name != null && string.IsNullOrWhiteSpace(p.Name)) ||
             pairs.SelectMany(p => new[] { p.IntroId, p.ThemeId }).Distinct().Count() != pairs.Length * 2))
            throw new InvalidDataException("Use each nonzero WEM ID only once across all pairs. Optional names must be 1–180 characters.");
        return result;
    }
}

public sealed record IntroPair(uint IntroId, uint ThemeId, string? Name = null);
