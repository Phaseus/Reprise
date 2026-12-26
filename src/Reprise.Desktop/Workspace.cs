using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Reprise.Core;

namespace Reprise.Desktop;

public sealed class Workspace : INotifyPropertyChanged, IDisposable
{
    private sealed class Song
    {
        public string? Replacement;
        public bool Full;
        public List<LoopRegion> OriginalLoops { get; } = [];
        public List<LoopRegion> SetLoops { get; } = [];
        public List<LoopRegion> ReplacementLoops { get; } = [];
    }

    private readonly Dictionary<(string Game, LibraryTrack Track), Song> songs = [];
    private readonly Song standalone = new();
    private Song Current => track == null ? standalone : songs[(Game!.Name, track)];
    private List<LoopRegion> Custom => Replacement ? Current.ReplacementLoops :
        InSet ? Current.SetLoops : Current.OriginalLoops;
    private IReadOnlyList<LibraryTrack> tracks = [];
    private LibraryTrack? track;
    private Player? player;
    private CancellationTokenSource? loading;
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
    public string Count => Filtered.Count.ToString();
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
    public string Status { get => status; set { status = value; Changed(nameof(Status)); } }
    public bool HasTrack => track != null;
    public bool ShowEditor => HasTrack || Replacement;
    public bool HasReplacement => Current.Replacement != null;
    public bool Replacement { get; private set; }
    public bool HasAudio => Audio != null;
    public PreviewAudio? Audio { get; private set; }
    public bool IsWorking => loading != null || export != null;
    public bool Exporting => export != null;
    public bool Playing => player?.Playing == true;
    public bool HasPair => track?.IntroId != null;
    public bool Full => Current.Full;
    public bool InSet { get; private set; }
    private LibraryTrack? Theme => HasPair ? track : track == null ? null :
        tracks.FirstOrDefault(t => t.BankPath == track.BankPath && t.IntroId == track.Id);
    public bool CanOpenSet => Theme != null && !InSet;
    private int GameSplit => !InSet || Audio == null ? 0 :
        (int)Math.Round(track!.IntroMs!.Value * Audio.Rate / 1000, MidpointRounding.AwayFromZero);
    private bool CustomPair => InSet && Replacement && IsCustom && LoopIssue == null;
    public int Split => CustomPair ? (Region.Start == 0 ? Region.End / 2 : Region.Start) : GameSplit;
    public bool ShowPair => InSet && HasAudio && (CustomPair || !TooShort);
    public bool InIntro => ShowPair && Frame < Split;
    public string IntroCaption => $"01   Intro   {Clock(Split, true)}";
    public string ThemeCaption => $"02   Theme   {Clock(Math.Max(0, (CustomPair ? Region.End : Audio?.Frames ?? 0) - Split), true)}";
    public int Frame => player?.Cursor.Position ?? 0;
    public string Elapsed => Clock(Frame);
    public string Duration => Clock(Audio?.Frames ?? 0);
    public double Volume { get => volume; set { volume = value; player?.SetVolume(value); Changed(nameof(Volume)); } }
    public decimal? WheelStep { get; set; } = 10;
    public int RegionIndex => selectedRegion;
    public bool IsCustom => selectedRegion > 0;
    public string[] RegionNames => [Default.Name, .. Custom.Select((_, i) => $"Loop {i + 1}")];
    public LoopRegion Region => IsCustom ? Custom[selectedRegion - 1] : Default;
    public string StartTime => Clock(Region.Start, true);
    public string EndTime => Clock(Region.End, true);
    public int Repeat => (int)Region.Mode;
    private string? LoopIssue => !HasPair ? "Custom export needs a supported intro/theme set." :
        Region.Mode != RepeatMode.Continuous ? "Choose Continuous for custom loop export." :
        Region.End < 2 ? "Choose a longer loop for export." : null;
    public string RegionInfo => IsCustom ? (!Replacement || track?.CanPackage != true ? "Preview loop" :
        LoopIssue ?? "Export plays to B, then repeats A–B. Audio after B is excluded.") :
        ShowPair ? "Playlist timing   ·   Drag a handle to try a custom loop." :
        "Drag a handle or enter a time to create a preview loop.";
    private bool TooShort => InSet && Audio != null && Audio.Frames <= GameSplit;
    public bool CanExport => !IsWorking && HasAudio && Replacement && track?.CanPackage == true &&
        (IsCustom ? LoopIssue == null : !TooShort);
    public string ExportHint => CanExport ? "Create a new mod package" :
        IsCustom && LoopIssue != null ? LoopIssue :
        "Select a replacement on a supported Omega Strikers music bank.";
    private LoopRegion Default { get; set; } = new("Full track", 0, 0, RepeatMode.Off);

    public void Initialize()
    {
        try
        {
            var saved = Preferences.Read();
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
        ClearAudio();
        Game = game;
        tracks = [];
        track = null;
        InSet = false;
        Replacement = false;
        Query = "";
        var op = Begin("Scanning game audio…");
        try
        {
            var library = await Task.Run(() =>
            {
                Directory.CreateDirectory(GameFolders.Config(AppFolders.Root, game.Name));
                return GameLibrary.ScanAsync(game.Assets, game.ReadProfile(), op.Token);
            }, op.Token);
            if (op != loading)
                return;
            tracks = library.Tracks;
            foreach (var item in tracks)
                songs.TryAdd((game.Name, item), new());
            Filter();
            var first = tracks.FirstOrDefault(t => t.IntroId != null && t.AudioPath != null)
                        ?? tracks.FirstOrDefault(t => t.AudioPath != null) ?? tracks.FirstOrDefault();
            if (first == null)
                Status = "No music found. Choose an extracted bank or media folder in Game settings.";
            else
                await SelectTrackAsync(first);
            if (library.Warnings.Count > 0 && Game == game)
                Status = library.Warnings[0];
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested) { }
        catch (Exception ex) { if (op == loading) Status = ex.Message; }
        finally { Finish(op); }
    }

    private void Filter()
    {
        string term = query.Trim();
        Filtered = term.Length == 0 ? tracks : tracks.Where(t =>
            t.Title.Contains(term, StringComparison.OrdinalIgnoreCase) || t.Id.ToString().Contains(term)).ToList();
        Changed(nameof(Query), nameof(Filtered), nameof(Count));
    }

    public Task SelectTrackAsync(LibraryTrack item)
    {
        if (Exporting || Game == null || !songs.ContainsKey((Game.Name, item)))
            return Task.CompletedTask;
        track = item;
        InSet = HasPair && HasReplacement;
        return LoadAsync(Current.Replacement != null);
    }

    public Task OpenSetAsync()
    {
        if (Theme is not { } theme || Exporting) return Task.CompletedTask;
        track = theme;
        InSet = true;
        return LoadAsync(HasReplacement);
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
        Current.Replacement = path;
        Current.ReplacementLoops.Clear();
        return LoadAsync(true);
    }

    public async Task LoadAsync(bool replacement)
    {
        if (Exporting || replacement && !HasReplacement)
            return;
        if (replacement && HasPair) InSet = true;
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
            var opening = InSet && !replacement ?
                tracks.FirstOrDefault(t => t.BankPath == track!.BankPath && t.Id == track.IntroId)?.AudioPath : null;
            bool join = InSet && !replacement;
            double? duration = track?.IntroMs;
            var clip = await Task.Run(async () =>
            {
                Task<PreviewAudio> Decode(string file) => PreviewAudio.LoadAsync(file,
                    settings?.Ffmpeg ?? "", settings?.Vgmstream ?? "", op.Token);
                if (join && opening == null)
                    throw new InvalidDataException("Missing original intro. Import a full song to preview this set.");
                var audio = await Decode(path);
                if (!join) return audio;
                return PreviewAudio.Join(await Decode(opening!), audio, duration!.Value, op.Token);
            }, op.Token);
            if (op != loading)
                return;
            Audio = clip;
            player = new Player(clip);
            Custom.RemoveAll(r => r.End > clip.Frames);
            UpdatePreset();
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
        else if (clip.FileLoop is { } loop)
        {
            start = (int)loop.StartSample;
            end = (int)loop.EndSampleExclusive;
            name = "File loop";
            repeat = RepeatMode.Continuous;
        }
        Default = new(name, start, end, repeat);
        SelectRegion(0);
    }

    public void SetFull(bool full)
    {
        Current.Full = full;
        UpdatePreset();
    }

    public void SelectRegion(int index)
    {
        if (index < 0 || index > Custom.Count || Audio == null)
            return;
        selectedRegion = index;
        player!.Cursor.SetRegion(Region);
        NotifyRegion();
    }

    public void AddRegion()
    {
        if (Audio == null) return;
        int length = Math.Max(1, Audio.Frames / 4);
        int start = Math.Min(Frame, Audio.Frames - length);
        Custom.Add(new("Custom", start, start + length, RepeatMode.Continuous));
        SelectRegion(Custom.Count);
    }

    public void DeleteRegion()
    {
        if (!IsCustom) return;
        Custom.RemoveAt(selectedRegion - 1);
        SelectRegion(0);
    }

    public void EditRegion(int start, int end, int mode)
    {
        if (Audio == null || mode < 0) return;
        var edited = new LoopRegion("Custom", start, end, (RepeatMode)mode);
        edited.Validate(Audio.Frames);
        if (!IsCustom)
        {
            Custom.Add(edited);
            selectedRegion = Custom.Count;
        }
        else
            Custom[selectedRegion - 1] = edited;
        player!.Cursor.SetRegion(edited);
        NotifyRegion();
    }

    private void NotifyRegion()
    {
        Changed(nameof(Full), nameof(RegionIndex), nameof(RegionNames), nameof(StartTime), nameof(EndTime),
            nameof(ShowPair), nameof(InIntro), nameof(IntroCaption), nameof(ThemeCaption),
            nameof(Repeat), nameof(IsCustom), nameof(RegionInfo), nameof(CanExport), nameof(ExportHint));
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
        Tick();
    }

    public void TogglePlay()
    {
        if (player == null) return;
        try
        {
            if (Playing) player.Pause();
            else player.Play(volume);
        }
        catch (Exception ex) { Status = $"Audio device unavailable. {ex.Message}"; }
        Tick();
    }

    public void Tick()
    {
        Changed(nameof(Elapsed), nameof(Playing), nameof(InIntro));
        TimelineChanged?.Invoke();
    }

    private string Clock(int frame, bool precise = false)
    {
        long ms = (long)Math.Round(frame * 1000d / (Audio?.Rate ?? 1));
        return $"{ms / 60000}:{ms / 1000 % 60:00}" + (precise ? $".{ms % 1000:000}" : "");
    }

    public string SuggestedModName => $"Reprise_{track?.Id}_{DateTime.Now:yyyyMMdd_HHmmss}";
    public string ExportDirectory => Game is { } game
        ? GameFolders.Output(AppFolders.Root, game.Output, game.Name)
        : throw new InvalidOperationException("Select a game before exporting.");

    public async Task ExportAsync(string modName)
    {
        if (!CanExport || Game is not { } game || track?.BankPath is not { } bank) return;
        if (!File.Exists(game.Console) || !File.Exists(game.Ffmpeg))
        {
            Status = "Choose FFmpeg and WwiseConsole in Game settings.";
            return;
        }
        if (Playing) TogglePlay();
        using var op = new CancellationTokenSource();
        export = op;
        Status = "Converting audio and verifying the bank…";
        Changed();
        try
        {
            string directory = ExportDirectory;
            var (folder, output) = await Task.Run(() =>
            {
                Directory.CreateDirectory(directory);
                return OmegaStrikersPackage.ModPaths(directory, modName);
            }, op.Token);
            var request = new ConversionRequest(bank, track.Id, Current.Replacement!, folder, game.Ffmpeg,
                game.Console, track.IntroId, IsCustom ? Region.Start == 0 : Full, game.Assets, IsCustom ? Region : null);
            var conversion = await Task.Run(() => ReplacementConverter.ConvertAsync(request, op.Token), op.Token);
            Status = "Checking package contents…";
            await Task.Run(() => OmegaStrikersPackage.CreateAsync(folder, bank, output, op.Token, conversion), op.Token);
            Status = $"Verified package   ·   {output}";
        }
        catch (OperationCanceledException) { Status = "Export cancelled. No mod installed."; }
        catch (Exception ex) { Status = ex.Message; }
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
            Changed();
        }
        op.Dispose();
    }

    private void ClearAudio()
    {
        player?.Dispose();
        player = null;
        Audio = null;
        selectedRegion = 0;
        Default = new("Full track", 0, 0, RepeatMode.Off);
        TimelineChanged?.Invoke();
    }

    private void Changed(params string[] names)
    {
        if (names.Length == 0) PropertyChanged?.Invoke(this, new(null));
        foreach (string name in names) PropertyChanged?.Invoke(this, new(name));
    }

    public void Cancel()
    {
        loading?.Cancel();
        export?.Cancel();
        Status = "Operation cancelled.";
    }

    public void Dispose()
    {
        loading?.Cancel();
        export?.Cancel();
        player?.Dispose();
    }
}
