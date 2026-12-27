using System.Collections.ObjectModel;
using System.Globalization;
using Reprise.Core;

namespace Reprise.Desktop;

// Keep incomplete rows editable until validation. Never bind to live game settings.
public sealed class ProfileDraft
{
    public string Game { get; set; } = "";
    public string Source { get; set; } = "";
    public string BankHash { get; set; } = "";
    public ObservableCollection<TitleRow> Titles { get; } = [];
    public ObservableCollection<PairRow> Pairs { get; } = [];

    public static ProfileDraft From(GameProfile profile)
    {
        var draft = new ProfileDraft
        {
            Game = profile.Game, Source = profile.Source ?? "", BankHash = profile.BankSha256 ?? ""
        };
        var categories = profile.CategoryIndex();
        foreach (var (id, title) in profile.Titles)
            draft.Titles.Add(new() { Id = id.ToString(), Title = title, Category = categories.GetValueOrDefault(id, GameProfile.Uncategorized) });
        foreach (var pair in profile.Pairs ?? [])
            draft.Pairs.Add(new() { Intro = pair.IntroId.ToString(), Theme = pair.ThemeId.ToString(), Name = pair.Name ?? "" });
        return draft;
    }

    public int AddMissing(IEnumerable<LibraryTrack> tracks)
    {
        var known = Titles.Select(row => uint.TryParse(row.Id, out var id) ? id : 0).ToHashSet();
        int before = Titles.Count;
        foreach (var track in tracks)
            if (track.Id != 0 && known.Add(track.Id))
                Titles.Add(new() { Id = track.Id.ToString(), Title = track.Title });
        return Titles.Count - before;
    }

    public GameProfile Build()
    {
        static uint Id(string text, string label) =>
            uint.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
                ? id : throw new InvalidDataException($"{label} needs a decimal WEM ID from 1 to 4294967295.");
        static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        Dictionary<uint, string> titles = [], categories = [];
        foreach (var row in Titles)
        {
            uint id = Id(row.Id, $"Title row {titles.Count + 1}");
            if (Optional(row.Title) is not { Length: <= 180 } title)
                throw new InvalidDataException($"Enter a title of 1–180 characters for WEM {id}.");
            categories[id] = Optional(row.Category) ?? GameProfile.Uncategorized;
            if (!titles.TryAdd(id, title))
                throw new InvalidDataException($"WEM {id} appears twice in Titles.");
        }
        var pairs = Pairs.Select((row, i) => new IntroPair(Id(row.Intro, $"Pair {i + 1} intro"),
            Id(row.Theme, $"Pair {i + 1} theme"), Optional(row.Name))).ToArray();
        return new(1, Game?.Trim() ?? "", titles, Optional(BankHash), pairs.Length == 0 ? null : pairs, Optional(Source), SoundCategory.Group(categories));
    }
}

public sealed class TitleRow
{
    public string Id { get; set; } = "";
    public string Category { get; set; } = GameProfile.Uncategorized;
    public string Title { get; set; } = "";
}

public sealed class PairRow
{
    public string Intro { get; set; } = "";
    public string Theme { get; set; } = "";
    public string Name { get; set; } = "";
}
