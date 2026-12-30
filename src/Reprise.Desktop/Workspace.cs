using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Reprise.Core;

namespace Reprise.Desktop;

public sealed partial class Workspace : INotifyPropertyChanged, IDisposable
{
    private sealed class LoopList : List<LoopRegion>
    {
        public int Selection;
        public int Rate;
        public int Frames;
    }

    private sealed class Song
    {
        public SavedSong? Saved;
        public List<HistoryStep> Undo { get; } = [];
        public List<HistoryStep> Redo { get; } = [];
        public string? Group;
        public long LastChange;
        public string? Replacement;
        public string? TrackTitle;
        public bool Full;
        public bool ThemeOnly;
        public AudioFades Fades;
        public VolumeMatch? VolumeMatch;
        public LoopList OriginalLoops { get; } = [];
        public LoopList SetLoops { get; } = [];
        public LoopList ReplacementLoops { get; } = [];
        public bool Modified => Replacement != null || Full || Fades != default ||
            OriginalLoops.Count != 0 || SetLoops.Count != 0;
        public bool Unsaved => Saved is { } saved ? !saved.Matches(this) : Modified;
    }

    private readonly Dictionary<(string Game, LibraryTrack Track), Song> songs = [];
    private readonly Song standalone = new();
    private Song Current => track == null ? standalone : songs[(Game!.Name, track)];
    private LoopList Custom => Replacement ? Current.ReplacementLoops :
        InSet ? Current.SetLoops : Current.OriginalLoops;
    private IReadOnlyList<LibraryTrack> tracks = [];
    internal IReadOnlyList<LibraryTrack> LibraryTracks { get; private set; } = [];
    private LibraryTrack? track;
    private Player? player;
    private CancellationTokenSource? loading;
    private TaskCompletionSource? loadingStopped;
    private CancellationTokenSource? export;
    private string status = "Add a game to browse its soundtrack.";
    private string query = "";
    private int selectedRegion;
    private double volume = 70;
    private double wheelRemainder;
    private bool lastWheelStart;
    private LoopRegion? lastWheelRegion;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? TimelineChanged;
    public ObservableCollection<GameSettings> Games { get; } = [];
    public GameSettings? Game { get; private set; }
    public LibraryTrack? Selected => track;
    public IReadOnlyList<LibraryTrack> Filtered { get; private set; } = [];
    public sealed class CategoryOption(string name, Action refresh) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Name => name;
        private bool selected;
        public bool Selected
        {
            get => selected;
            set
            {
                if (selected == value) return;
                selected = value;
                PropertyChanged?.Invoke(this, new(nameof(Selected)));
                refresh();
            }
        }
    }

    public IReadOnlyList<CategoryOption> Categories { get; private set; } = [];
    private bool MatchAllCategories => CategoryMode == 1;
    private int categoryMode;
    public int CategoryMode
    {
        get => categoryMode;
        set
        {
            if (value is not (0 or 1) || categoryMode == value) return;
            categoryMode = value;
            Changed(nameof(CategoryMode));
            Filter();
        }
    }

    public string CategoryCaption { get; private set; } = "All categories";

    private void SetCategories(IEnumerable<string> names)
    {
        Categories = names.Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase)
            .Select(name => new CategoryOption(name, Filter)).ToArray();
        Changed(nameof(Categories));
    }

    public void ClearCategories()
    {
        SetCategories(Categories.Select(c => c.Name));
        Filter();
    }

    public string Count => Filtered.Count.ToString();
    private bool modifiedOnly;
    public bool ModifiedOnly
    {
        get => modifiedOnly;
        set
        {
            if (modifiedOnly == value) return;
            modifiedOnly = value;
            Changed(nameof(ModifiedOnly));
            Filter();
        }
    }
    public string Query
    {
        get => query;
        set { query = value; Filter(); }
    }
    public string Title => InSet && track?.SetName != null ? track.SetName :
        track?.Title ?? (Replacement ? Path.GetFileNameWithoutExtension(Current.Replacement)! : "Your sound, on repeat");
    public string Detail => InSet ? $"SET EDITOR    /    {track!.IntroId}  +  {track.Id}" :
        track == null ? "Local audio" : $"{track.Label}    /    {Path.GetFileName(track.BankPath) ?? "Loose media"}";
    public string FileLabel => Audio == null ? "No audio loaded" :
        $"{(InSet && !Replacement ? "Original intro + theme" : Path.GetFileName(ActivePath))}   ·   {Audio.Rate / 1000d:0.###} kHz   ·   {(Audio.Channels == 2 ? "Stereo" : "Mono")}";
    public string? ActivePath => Replacement ? Current.Replacement : track?.AudioPath;
    public string Status { get => status; set { status = value; Changed(nameof(Status), nameof(AudioMessage)); } }
    public string OriginalBank => RequireBank(tracks);
    internal string? SupportedBank => FindBank(tracks);
    private static string RequireBank(IReadOnlyList<LibraryTrack> library) => FindBank(library) ??
        throw new InvalidOperationException("Select a game folder with one supported original Omega Strikers mus.bnk.");
    private static string? FindBank(IReadOnlyList<LibraryTrack> library)
    {
        var banks = library.Where(t => t.CanPackage && t.BankPath != null).Select(t => t.BankPath!)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return banks.Length == 1 ? banks[0] : null;
    }

    public string MusicTitle(uint id) => tracks.FirstOrDefault(t => t.Id == id)?.Title ?? $"Track {id}";
    public string AudioMessage => !Replacement && track != null ?
        track.Issue ?? (InSet ? tracks.FirstOrDefault(t => t.BankPath == track.BankPath && t.Id == track.IntroId)?.Issue : null)
        ?? Status : Status;
    public bool HasTrack => track != null;
    public bool ShowEditor => HasTrack || Replacement;
    public bool HasReplacement => Current.Replacement != null;
    public string TrackTitle
    {
        get => Current.TrackTitle ?? "";
        set
        {
            if (string.IsNullOrWhiteSpace(value)) value = "";
            if (!Replacement || IsWorking || !HasReplacement || value == TrackTitle) return;
            if (!Tracklist.IsTitle(value))
            {
                Status = "Use a song title without a file path or line breaks.";
                Changed(nameof(TrackTitle));
                return;
            }
            Remember("tracklist title", "title");
            Current.TrackTitle = value.Length == 0 ? null : value;
            MarkEdited();
        }
    }
    public bool Replacement { get; private set; }
    public bool HasAudio => Audio != null;
    public PreviewAudio? Audio { get; private set; }
    public bool IsWorking => loading != null || export != null;
    public bool Exporting => export != null;
    public bool Playing => player?.Playing == true;
    public bool CanAudition => HasAudio && AuditionRegion.Mode != RepeatMode.Off;
    public bool Auditioning => player?.Cursor.Auditioning == true;
    public string AuditionLabel => Auditioning ? "Stop audition" : HasSuggestion ? "Hear suggestion" : "Audition loop";
    public bool HasPair => track?.IntroId != null;
    public bool Full => IsCustom ? Region.RepeatFromStart : Current.Full;
    public bool CanCreateIntro => Replacement && HasAudio && track?.CanCreateIntro == true;
    public bool ShowRepeatChoice => ShowPair || CanCreateIntro && IsCustom;
    public string RepeatCaption => IsCustom ? "After B" : $"After the {Title}";
    public bool InSet { get; private set; }
    private LibraryTrack? Theme => HasPair ? (Current.ThemeOnly ? null : track) : track == null ? null :
        tracks.FirstOrDefault(t => t.BankPath == track.BankPath && t.IntroId == track.Id);
    public bool CanOpenSet => Theme != null && !InSet;
    private int GameSplit => !InSet || Audio == null ? 0 :
        (int)Math.Round(track!.IntroMs!.Value * Audio.Rate / 1000, MidpointRounding.AwayFromZero);
    private bool CustomPair => Replacement && IsCustom && LoopIssue == null && (InSet || CanCreateIntro && Region.Start > 0);
    public int Split => CustomPair ? (Region.Start == 0 ? Region.End / 2 : Region.Start) : GameSplit;
    public bool ShowPair => HasAudio && (CustomPair || InSet && !TooShort);
    public bool InIntro => ShowPair && Frame < Split;
    public string IntroCaption => $"01   Intro   {Clock(Split, true)}";
    public string ThemeCaption => $"02   Theme   {Clock(Math.Max(0, (CustomPair ? Region.End : Audio?.Frames ?? 0) - Split), true)}";
    public int Frame => player?.Cursor.Position ?? 0;
    internal WaveformView View { get; private set; }
    public bool IsZoomed => View.Zoomed;
    public string ZoomLabel => View.Length == 0 ? "1×" : $"{(double)View.Total / View.Length:0.#}×";
    public double PanPosition
    {
        get => IsZoomed ? (double)View.Start / (View.Total - View.Length) : 0;
        set
        {
            if (IsZoomed && double.IsFinite(value))
                PanTo((int)Math.Round(Math.Clamp(value, 0, 1) * (View.Total - View.Length)));
        }
    }

    private void ShowView(WaveformView view)
    {
        if (View == view) return;
        View = view;
        Changed(nameof(IsZoomed), nameof(ZoomLabel), nameof(PanPosition));
        TimelineChanged?.Invoke();
    }

    internal void Zoom(double steps, double? anchor = null)
    {
        if (Audio == null) return;
        ShowView(View.Zoom(steps, anchor ?? (View.Contains(Frame) ? View.Fraction(Frame) : 0.5), Audio.Rate));
    }

    internal void PanTo(int first) => ShowView(View.At(first));
    internal void FitWaveform() => ShowView(new(View.Total, 0, View.Total));
    public string Elapsed => Clock(Frame);
    public string Duration => Clock(Audio?.Frames ?? 0);
    public double Volume { get => volume; set { volume = value; player?.SetVolume(value); Changed(nameof(Volume)); } }
    public decimal? FadeInMs
    {
        get => Current.Fades.InMs;
        set => SetFades(Current.Fades with { InMs = value ?? 0 });
    }

    public decimal? FadeOutMs
    {
        get => Current.Fades.OutMs;
        set => SetFades(Current.Fades with { OutMs = value ?? 0 });
    }

    private void SetFades(AudioFades fades)
    {
        if (Current.Fades == fades || fades.InMs is < 0 or > 60000 || fades.OutMs is < 0 or > 60000) return;
        Remember("fade", Current.Fades.InMs != fades.InMs ? "fade in" : "fade out");
        Current.Fades = fades;
        MarkEdited();
        player?.Cursor.SetFades(fades);
        Changed(nameof(FadeInMs), nameof(FadeOutMs), nameof(CanExport), nameof(ExportHint),
            nameof(RiskLabel), nameof(LowRisk), nameof(HighRisk));
    }

    public bool ReplacesAutomation => CanCreateIntro && track?.HasAutomation == true;
    public decimal? WheelStep { get; set; } = 10;
    public int RegionIndex => selectedRegion;
    public bool IsCustom => selectedRegion > 0;
    public string[] RegionNames => [Default.Name, .. Custom.Select((_, i) => $"Loop {i + 1}")];
    public LoopRegion Region => IsCustom ? Custom[selectedRegion - 1] : Default;
    public string StartTime => Clock(Region.Start, true);
    public string EndTime => Clock(Region.End, true);
    public int Repeat => (int)Region.Mode;
    private string? LoopIssue => (!HasPair || Current.ThemeOnly) && track?.CanCreateIntro != true ? "This track has no supported repeating playlist." :
        Region.Mode != RepeatMode.Continuous ? "Choose Continuous for custom loop export." :
        Region.End < 2 ? "Choose a longer loop for export." : null;
    public string RegionInfo => IsCustom ? (track?.CanPackage != true || !Replacement && (HasReplacement || HasPair && !InSet) ? "Preview loop" :
        LoopIssue ?? (CanCreateIntro ? "Experimental single WEM   ·   Test the first pass and repeat in game. Audio after B is excluded." :
            Full ? "Repeat from the beginning through B. Audio after B is excluded." :
            "Export plays to B, then repeats A–B. Audio after B is excluded.")) :
        CanCreateIntro ? "Pause at the end of the intro and choose Create intro, or move A to set the loop start." :
        ShowPair ? "Playlist timing   ·   Drag a handle to try a custom loop." :
        "Drag a handle or enter a time to create a preview loop.";
    private bool TooShort => InSet && Audio != null && Audio.Frames <= GameSplit;
    public bool CanExport => !IsWorking && Game != null && tracks.Any(t => songs[(Game.Name, t)].Modified);
    public string ExportHint => CanExport ? "Review modified songs and choose which to export" :
        "Import a replacement or edit a song in the game library.";
    private LoopRegion Default { get; set; } = new("Full track", 0, 0, RepeatMode.Off);

    public bool IsFirstLaunch { get; private set; }

    public void Initialize()
    {
        try
        {
            var saved = Preferences.Read();
            IsFirstLaunch = saved == null;
            if (saved == null) return;
            foreach (var game in saved.Games)
                Games.Add(game);
            if ((Games.FirstOrDefault(g => g.Name == saved.LastGame) ?? Games.FirstOrDefault()) is { } initial)
                _ = SelectGameAsync(initial);
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    public async Task SaveGameAsync(GameSettings settings, GameSettings? previous)
    {
        if (Games.Any(g => g != previous && g.Name.Equals(settings.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("A game with that name already exists.");
        var list = Games.ToList();
        if (previous == null)
            list.Add(settings);
        else
            list[list.IndexOf(previous)] = settings;
        Directory.CreateDirectory(GameFolders.Config(AppFolders.Root, settings.Name));
        new Preferences(settings.Name, list.ToArray()).Save();
        if (previous == null)
            Games.Add(settings);
        else
            Games[Games.IndexOf(previous)] = settings;
        await SelectGameAsync(settings);
    }

    public async Task SelectGameAsync(GameSettings game)
    {
        if (Exporting)
            return;
        var previous = game == Game ? track : null;
        ClearAudio();
        Game = game;
        tracks = [];
        openLibraries[game.Name] = (game, tracks);
        LibraryTracks = [];
        SetCategories([]);
        track = null;
        InSet = false;
        Replacement = false;
        Query = "";
        var op = Begin("Scanning game audio…");
        try
        {
            var (library, categories) = await Task.Run(async () =>
            {
                Directory.CreateDirectory(GameFolders.Config(AppFolders.Root, game.Name));
                var profile = game.ReadProfile();
                var result = await GameLibrary.ScanAsync(game.Assets, profile, op.Token);
                return (result, profile?.Categories?.Select(c => c.Name).ToArray() ?? Array.Empty<string>());
            }, op.Token);
            if (op != loading)
                return;
            SetLibrary(game, library.Tracks, categories);
            var first = Filtered.FirstOrDefault(t => previous != null && t.Id == previous.Id && t.BankPath == previous.BankPath)
                        ?? tracks.FirstOrDefault(t => t.IntroId != null && t.AudioPath != null)
                        ?? tracks.FirstOrDefault(t => t.AudioPath != null) ?? Filtered.FirstOrDefault();
            if (first == null)
                Status = "No sounds found. Choose an extracted bank or media folder in Game settings.";
            else
                await SelectTrackAsync(first);
            if (library.Warnings.Count > 0 && Game == game)
                Status = library.Warnings[0];
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { }
        catch (Exception ex) { if (op == loading) Status = ex.Message; }
        finally { Finish(op); }
    }

    internal void SetLibrary(GameSettings game, IReadOnlyList<LibraryTrack> items, IEnumerable<string> categories)
    {
        Game = game;
        var priorTracks = songs.Keys.Where(k => k.Game == game.Name).Select(k => k.Track)
            .ToLookup(t => (t.Id, t.BankPath, t.IntroId));
        tracks = items;
        openLibraries[game.Name] = (game, items);
        LibraryTracks = tracks.Where(t => !t.CatalogOnly).ToArray();
        SetCategories(categories.Concat(tracks.SelectMany(t => SoundCategory.Split(t.Category))));
        foreach (var item in tracks)
        {
            var old = priorTracks[(item.Id, item.BankPath, item.IntroId)].FirstOrDefault();
            if (old != null && old != item && songs.Remove((game.Name, old), out var edits))
                songs[(game.Name, item)] = edits;
            else
                songs.TryAdd((game.Name, item), new());
        }
        Filter();
    }

    private void Filter()
    {
        var selected = Categories.Where(c => c.Selected).Select(c => c.Name).ToArray();
        CategoryCaption = selected.Length switch
        {
            0 => "All categories",
            1 => selected[0],
            _ => $"{(MatchAllCategories ? "All" : "Any")} of {selected.Length} categories"
        };
        var matches = GameLibrary.Filter(tracks, selected, query, MatchAllCategories);
        Filtered = ModifiedOnly && Game is { } game
            ? matches.Where(t => songs[(game.Name, t)].Modified).ToArray()
            : matches;
        Changed(nameof(Query), nameof(Filtered), nameof(Count), nameof(CategoryCaption));
    }

    public Task SelectTrackAsync(LibraryTrack item)
    {
        if (Exporting || Game == null || !songs.ContainsKey((Game.Name, item)))
            return Task.CompletedTask;
        track = item;
        InSet = HasPair && !Current.ThemeOnly && (HasReplacement || Current.SetLoops.Count > 0 || Current.Full);
        return LoadAsync(Current.Replacement != null);
    }

    public bool CanRevert => !IsWorking && track != null && Current.Modified;
    public string RevertLabel => HasPair && !Current.ThemeOnly ? "Revert set…" : "Revert track…";

    internal Task RevertAsync()
    {
        if (!CanRevert || Game == null || track == null) return Task.CompletedTask;
        Remember("revert");
        selectedRegion = 0;
        new SavedSong(new Song()).Restore(Current);
        MarkEdited();
        return LoadAsync(false);
    }

    public Task OpenSetAsync()
    {
        if (Theme is not { } theme || Exporting) return Task.CompletedTask;
        track = theme;
        InSet = true;
        return LoadAsync(HasReplacement && !Current.ThemeOnly);
    }

    public Task CloseSetAsync()
    {
        InSet = false;
        return LoadAsync(false);
    }

    public Task MoveAsync(int step)
    {
        if (Filtered.Count == 0 || track == null)
            return Task.CompletedTask;
        int index = Filtered.ToList().IndexOf(track);
        return SelectTrackAsync(Filtered[(index + step + Filtered.Count) % Filtered.Count]);
    }

    public Task ImportAsync(string path)
    {
        if (Exporting)
            return Task.CompletedTask;
        if (HasTrack || HasReplacement) Remember("replace audio");
        Current.ThemeOnly = false;
        Current.VolumeMatch = null;
        Current.Replacement = path;
        string title = Path.GetFileNameWithoutExtension(path);
        Current.TrackTitle = Tracklist.IsTitle(title) && !string.IsNullOrWhiteSpace(title) ? title : null;
        selectedRegion = 0;
        Current.ReplacementLoops.Clear();
        Current.ReplacementLoops.Selection = Current.ReplacementLoops.Frames = 0;
        MarkEdited();
        return LoadAsync(true);
    }

    public async Task LoadAsync(bool replacement)
    {
        if (Exporting || replacement && !HasReplacement)
            return;
        if (replacement && HasPair) InSet = !Current.ThemeOnly;
        Replacement = replacement;
        ClearAudio();
        var op = Begin("Decoding audio…");
        try
        {
            if (ActivePath is not { } path)
            {
                Status = track?.Issue ?? "Import an audio file to begin.";
                return;
            }
            var settings = Game;
            var theme = InSet && !replacement ? track : null;
            var intro = IntroFor(theme);
            var clip = await Task.Run(() => DecodeAsync(path, settings, theme, intro, op.Token), op.Token);
            if (op != loading)
                return;
            SetAudio(clip);
            Status = TooShort ? "Too short for the game intro. Set custom points or choose a longer song." :
                InSet ? "Set editor   ·   Game loop uses the original intro. Drag A to change the return point." :
                CanOpenSet ? "Open the set editor to hear the intro and map theme together." :
                replacement && !HasTrack ? "Local preview. Add a game and choose a track to make a mod." :
                "Ready   ·   Click the waveform to seek. Drag a boundary to preview a loop.";
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { }
        catch (Exception ex) { if (op == loading) Status = ex.Message; }
        finally { Finish(op); }
    }

    private LibraryTrack? IntroFor(LibraryTrack? theme) => theme?.IntroId is uint id
        ? tracks.FirstOrDefault(t => t.BankPath == theme.BankPath && t.Id == id) : null;

    private static async Task<PreviewAudio> DecodeAsync(string path, GameSettings? settings, LibraryTrack? theme,
        LibraryTrack? intro, CancellationToken token)
    {
        string ffmpeg = settings?.Ffmpeg ?? "";
        if (settings == null && OperatingSystem.IsLinux() && Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".ogg")
            ffmpeg = await LinuxDecoderInstaller.Ffmpeg.VerifiedPathAsync(AppFolders.Root, token) ?? "";
        Task<PreviewAudio> Decode(string file) => PreviewAudio.LoadAsync(file, ffmpeg, settings?.Vgmstream ?? "", token);
        if (theme != null && intro?.AudioPath == null)
            throw new InvalidDataException(intro?.Issue ?? $"Missing original intro: {theme.IntroId}.wem. Add it under {settings?.Assets} and rescan game audio.");
        var audio = await Decode(path);
        if (theme == null) return audio;
        return PreviewAudio.Join(await Decode(intro!.AudioPath!), audio, theme.IntroMs!.Value, token);
    }

    private void SetAudio(PreviewAudio clip)
    {
        Audio = clip;
        View = new(clip.Frames, 0, clip.Frames);
        player = new Player(clip);
#if LINUX_DESKTOP
        player.Stopped += error =>
        {
            if (error != null) Status = $"Audio device unavailable. {error}";
            Tick();
        };
#endif
        player.Cursor.SetFades(Current.Fades);
        if (Replacement) player.Cursor.SetVolumeMatch(Current.VolumeMatch);
        Custom.Rate = clip.Rate;
        Custom.Frames = clip.Frames;
        if (Custom.RemoveAll(r => r.End > clip.Frames) > 0)
        {
            Custom.Selection = 0;
            MarkEdited();
        }
        UpdatePreset();
    }

    private void UpdatePreset()
    {
        if (Audio is not { } clip)
            return;
        int start = 0, end = clip.Frames;
        string name = "Full track";
        var repeat = RepeatMode.Off;
        if (HasPair && !TooShort)
        {
            if (InSet && !Full)
                start = GameSplit;
            if (start >= end)
                start = 0;
            name = "Game loop";
            repeat = RepeatMode.Continuous;
        }
        else if (ReplacesAutomation)
            repeat = RepeatMode.Continuous;
        else if (clip.FileLoop is { } loop)
        {
            start = (int)loop.StartSample;
            end = (int)loop.EndSampleExclusive;
            name = "File loop";
            repeat = RepeatMode.Continuous;
        }
        Default = new(name, start, end, repeat) { RepeatFromStart = InSet && Current.Full && start == 0 };
        ActivateRegion(Custom.Selection);
    }

    public void SetFull(bool full)
    {
        if (Full == full) return;
        Remember("repeat choice");
        if (IsCustom)
        {
            Custom[selectedRegion - 1] = Region with { RepeatFromStart = full };
            MarkEdited();
            ActivateRegion(selectedRegion);
            return;
        }
        Current.Full = full;
        MarkEdited();
        UpdatePreset();
    }

    public void SelectRegion(int index)
    {
        if (index < 0 || index > Custom.Count || Audio == null || index == selectedRegion) return;
        Remember("select loop");
        ActivateRegion(index);
    }

    private void ActivateRegion(int index)
    {
        selectedRegion = index;
        NotifyRegion();
    }

    public void CreateIntro()
    {
        if (!CanCreateIntro || Audio == null) return;
        int split = Frame;
        if (Playing || split <= 0 || split >= Audio.Frames)
        {
            Status = "Pause inside the song where the intro should end, then choose Create intro.";
            return;
        }
        Remember("create intro");
        Custom.Add(new("Custom", split, Audio.Frames, RepeatMode.Continuous));
        ActivateRegion(Custom.Count);
        Status = "Intro ends at A. Set B to the loop end and choose what plays next.";
    }

    public void AddRegion()
    {
        if (Audio == null) return;
        int length = Math.Max(1, Audio.Frames / 4);
        int start = Math.Min(Frame, Audio.Frames - length);
        Remember("add loop");
        Custom.Add(new("Custom", start, start + length, RepeatMode.Continuous));
        ActivateRegion(Custom.Count);
    }

    public void DeleteRegion()
    {
        if (!IsCustom) return;
        Remember("delete loop");
        Custom.RemoveAt(selectedRegion - 1);
        ActivateRegion(0);
    }

    public void EditRegion(int start, int end, int mode)
    {
        if (Audio == null || mode < 0) return;
        ApplyLoop(new("Custom", start, end, (RepeatMode)mode) { RepeatFromStart = Region.RepeatFromStart,
            CrossfadeMs = Region.CrossfadeMs });
    }

    private void ApplyLoop(LoopRegion edited)
    {
        edited.Validate(Audio!.Frames);
        if (IsCustom && edited == Region) return;
        Remember("loop edit", draggingHandle ? "drag" : null);
        if (!IsCustom)
        {
            Custom.Add(edited);
            selectedRegion = Custom.Count;
        }
        else
            Custom[selectedRegion - 1] = edited;
        NotifyRegion();
    }

    private void NotifyRegion()
    {
        suggestion = null;
        if (Auditioning && !CanAudition) player!.Pause();
        player?.Cursor.SetRegion(Region);
        Custom.Selection = selectedRegion;
        MarkEdited();
        Changed(nameof(Full), nameof(RegionIndex), nameof(RegionNames), nameof(StartTime), nameof(EndTime),
            nameof(ShowPair), nameof(ShowRepeatChoice), nameof(RepeatCaption), nameof(InIntro), nameof(IntroCaption), nameof(ThemeCaption),
            nameof(Repeat), nameof(IsCustom), nameof(RegionInfo), nameof(CanExport), nameof(ExportHint),
            nameof(Auditioning), nameof(Playing));
        NotifyAssistant();
        TimelineChanged?.Invoke();
    }

    public void ScrollPoint(bool start, double steps)
    {
        if (Audio == null || !double.IsFinite(steps)) return;
        if (WheelStep is not (>= 1 and <= 1000))
        {
            Status = "Enter a wheel step from 1 to 1000 ms.";
            return;
        }
        if (lastWheelStart != start || !ReferenceEquals(lastWheelRegion, Region)) wheelRemainder = 0;
        // Carry fractional frames between detents, e.g. 44.1 frames per ms at 44.1 kHz.
        double frames = wheelRemainder + steps * (double)WheelStep.Value * Audio.Rate / 1000;
        int delta = (int)Math.Clamp(Math.Round(frames), -Audio.Frames, Audio.Frames);
        int target = (start ? Region.Start : Region.End) + delta;
        MovePoint(start, target);
        wheelRemainder = target == (start ? Region.Start : Region.End) ? frames - delta : 0;
        lastWheelRegion = Region;
        lastWheelStart = start;
    }

    public void PlacePoint(bool start)
    {
        if (Audio == null) return;
        if (Playing)
        {
            Status = "Pause playback before placing a loop point.";
            return;
        }
        int frame = Frame;
        if (start ? frame >= Region.End : frame <= Region.Start)
        {
            Status = "A must be before B. Move the playhead or the other point first.";
            return;
        }
        MovePoint(start, frame);
        Status = start ? $"Placed A at {StartTime}" : $"Placed B at {EndTime}";
    }

    public void MovePoint(bool start, int frame)
    {
        if (Audio == null) return;
        var moved = Region.MovePoint(start, frame, Audio.Frames);
        if (moved != Region)
            EditRegion(moved.Start, moved.End, IsCustom ? Repeat : 1);
    }

    public void EditTimes(string start, string end)
    {
        if (Audio == null) return;
        try
        {
            int Parse(string value, string old, int exact)
            {
                if (value == old) return exact;
                if (!TimeSpan.TryParseExact(value, [@"m\:ss\.fff", @"mm\:ss\.fff", @"m\:ss", @"mm\:ss"],
                    CultureInfo.InvariantCulture, out var time))
                    throw new FormatException("Use minutes:seconds.milliseconds, for example 0:12.500.");
                return (int)Math.Round(time.TotalSeconds * Audio.Rate, MidpointRounding.AwayFromZero);
            }
            int a = Parse(start, StartTime, Region.Start);
            int b = Parse(end, EndTime, Region.End);
            if (a != Region.Start || b != Region.End)
                EditRegion(a, b, IsCustom ? Repeat : 1);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            Status = ex.Message;
            NotifyRegion();
        }
    }

    public void Seek(int frame)
    {
        player?.Cursor.Seek(frame);
        if (IsZoomed) ShowView(View.Reveal(Frame));
        Tick();
    }

    public void TogglePlay()
    {
        if (player == null) return;
        try
        {
            if (Playing)
            {
                player.Pause();
                player.Cursor.SetAudition(false);
            }
            else player.Play(volume);
        }
        catch (Exception ex) { Status = $"Audio device unavailable. {ex.Message}"; }
        Tick();
    }

    public void ToggleAudition()
    {
        if (player == null || !CanAudition) return;
        if (Auditioning) { TogglePlay(); return; }
        player.Cursor.SetAudition(true, suggestion);
        if (!Playing) TogglePlay();
        else Tick();
    }

    public void Tick()
    {
        if (!Playing && Auditioning) player!.Cursor.SetAudition(false);
        Changed(nameof(Elapsed), nameof(Playing), nameof(InIntro), nameof(Auditioning), nameof(AuditionLabel));
        TimelineChanged?.Invoke();
    }

    private string Clock(int frame, bool precise = false)
    {
        long ms = (long)Math.Round(frame * 1000d / (Audio?.Rate ?? 1));
        return $"{ms / 60000}:{ms / 1000 % 60:00}" + (precise ? $".{ms % 1000:000}" : "");
    }

    public string SuggestedModName => $"Reprise_{DateTime.Now:yyyyMMdd_HHmmss}";
    public string ExportDirectory => Game is { } game
        ? GameFolders.Output(AppFolders.Root, game.Output, game.Name)
        : throw new InvalidOperationException("Select a game before exporting.");

    public async Task<(string Package, string Project)?> ExportAsync(string modName, IReadOnlyList<SongEdit> selected,
        PakOverwrite? overwrite = null, bool includePakMetadata = true)
    {
        if (!CanExport || Game is not { } game) return null;
        if (!File.Exists(game.Ffmpeg))
            throw new InvalidOperationException("Choose FFmpeg in Game settings.");
        var settings = ModSettingsFor(game) with { IncludePakMetadata = includePakMetadata };
        if (settings.Encoder != WemEncoder.NativeVorbis && !File.Exists(settings.EncoderPath))
            throw new InvalidOperationException(settings.Encoder == WemEncoder.Wav2Wem
                ? "Choose Install wav2wem in Game settings, browse to wav2wem.exe or select an installed Wwise Authoring encoder."
                : "Choose WwiseConsole.exe in Game settings or switch to wav2wem.");
        if (Playing) TogglePlay();
        using var op = new CancellationTokenSource();
        export = op;
        Status = "Converting audio and verifying the bank…";
        Changed();
        try
        {
            string directory = ExportDirectory;
            var (_, output) = await Task.Run(() =>
            {
                GameFolders.CreateOutputDirectory(directory);
                return OmegaStrikersPackage.ModPaths(directory, modName, allowExistingPackage: overwrite != null);
            }, op.Token);
            var progress = new Progress<string>(message => { if (export == op) Status = message; });
            string project = await Task.Run(() => ModBatch.ExportAsync(settings, selected, output, progress, op.Token, overwrite), op.Token);
            var modified = tracks.Where(t => songs[(game.Name, t)].Modified).ToArray();
            // Exporting a copy must not redirect the next Save away from the open project.
            if (SaveTarget == null && selected.Count == modified.Length && !HasUnavailableEdits(game.Name, tracks) &&
                modified.All(t => !HasExtraLoops(t, songs[(game.Name, t)])))
                MarkSaved(game.Name, project);
            Status = $"Verified {selected.Count} song(s) and saved project   ·   {output}";
            return (output, project);
        }
        catch (OperationCanceledException) { Status = "Export cancelled. No mod installed."; return null; }
        finally { export = null; Changed(); }
    }

    private CancellationTokenSource Begin(string message)
    {
        loading?.Cancel();
        loading = new();
        Status = message;
        Changed();
        return loading;
    }

    private void Finish(CancellationTokenSource op)
    {
        if (op == loading)
        {
            loading = null;
            loadingStopped?.TrySetResult();
            loadingStopped = null;
            Changed();
        }
        op.Dispose();
    }

    // Let decoders and loudness analysis clean up before reviewing edits or disposing their input files.
    internal Task StopLoadingAsync()
    {
        if (loading == null) return Task.CompletedTask;
        var done = loadingStopped ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        loading.Cancel();
        return done.Task;
    }

    private void ClearAudio()
    {
        draggingHandle = false;
        suggestion = null;
        player?.Dispose();
        player = null;
        Audio = null;
        View = default;
        selectedRegion = 0;
        Default = new("Full track", 0, 0, RepeatMode.Off);
        TimelineChanged?.Invoke();
    }

    private void Changed(params string[] names)
    {
        if (names.Length == 0) PropertyChanged?.Invoke(this, new(null));
        foreach (string name in names) PropertyChanged?.Invoke(this, new(name));
        if (names.Contains(nameof(CanExport))) PropertyChanged?.Invoke(this, new(nameof(CanRevert)));
    }

    public void Cancel()
    {
        loading?.Cancel();
        export?.Cancel();
        Status = "Operation cancelled.";
    }

    public void Dispose()
    {
        updateLifetime.Cancel();
        updateLifetime.Dispose();
        loading?.Cancel();
        export?.Cancel();
        player?.Dispose();
        foreach (var entry in imports) entry.Mod.Dispose();
    }
}
