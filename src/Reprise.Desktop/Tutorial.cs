using System.ComponentModel;
using Reprise.Core;

namespace Reprise.Desktop;

public enum TutorialTopic
{
    Setup, Tools, Titles, Categories, Pairs, Save, Apply, Bank, Replace, Loop, Listen, Fades, Export, Reconcile
}

public sealed record Lesson(TutorialTopic Topic, string Title, string Instructions, string Action)
{
    public bool UsesConfigEditor => Topic is TutorialTopic.Titles or TutorialTopic.Categories
        or TutorialTopic.Pairs or TutorialTopic.Save;
}

public sealed class Tutorial : INotifyPropertyChanged
{
    private readonly Workspace workspace;
    private int index;
    private string? savedProfile;
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LessonChanged;

    public IReadOnlyList<Lesson> Lessons { get; } = Array.AsReadOnly<Lesson>([
        new(TutorialTopic.Setup, "Add your game",
            "Choose Add game, enter a name and browse to extracted audio (.bnk banks and numbered .wem files). Choose a matching profile or leave Generic selected to start with IDs. Keep output separate from the originals, then Save and scan.",
            "Add game"),
        new(TutorialTopic.Tools, "Check audio tools",
            "In Game settings, choose Find installed tools and check the paths. vgmstream-cli plays Vorbis WEMs. FFmpeg handles compressed imports and conversion. A WEM encoder is only needed for supported exports. Save and scan to keep changes.",
            "Game settings"),
        new(TutorialTopic.Titles, "Name audio files",
            "In Config Editor, match Game name to your game. Under Track titles, use Add missing library tracks or + Add title. For 123.wem, enter 123 as the WEM ID and a title like Main Menu. The JSON labels files. Import replacement audio later.",
            "Show titles"),
        new(TutorialTopic.Categories, "Add categories",
            "In a title row, replace No Category with a name like Music. Press Enter and type Menu on a second line to put the sound in both groups. Reuse the same spelling on other rows. Leave the field blank for No Category.",
            "Show categories"),
        new(TutorialTopic.Pairs, "Pair an intro and theme",
            "Optional. For a known two-part playlist, use Read from bank on the original .bnk, then + Add pair. Enter the intro and repeating theme WEM IDs in order. Use each ID once. Reprise checks the bank and playlist on scan.",
            "Show pairs"),
        new(TutorialTopic.Save, "Check and save JSON",
            "Choose Validate and correct any errors below the list. Save a copy with a new filename to keep the original intact. Share only the profile JSON after checking titles and credits for private details. Keep Reprise.local.json private.",
            "Show validation"),
        new(TutorialTopic.Apply, "Apply your profile",
            "Open Game settings with the gear. Select your saved JSON under Title and loop profile, then Save and scan. If you started in Config Editor without a game, use Add game and choose the JSON and extracted audio folder together.",
            "Game settings"),
        new(TutorialTopic.Bank, "Find a bank sound",
            "In Sound Library, search by title or WEM ID. Select any category (OR) or require all selected categories (AND). Check the WEM ID and SoundBank (.bnk) above the waveform, then play Original. Loose media has no linked bank.",
            "Find a sound"),
        new(TutorialTopic.Replace, "Replace the sound",
            "With the target selected, drop a WAV, MP3 or Ogg Vorbis file or use Import audio. For a verified pair, open Set editor first and import the whole song. Compare Original and Replacement. Import replaces the current draft audio and its custom loops.",
            "Import audio"),
        new(TutorialTopic.Loop, "Set loop points",
            "Choose + Add loop or drag A and B. Scroll on the waveform to zoom, hold Shift and drag to pan, or choose Fit. Try 0:01.000 and 0:03.000 on a longer clip, then choose Continuous. The first region restores the preset.",
            "Show loop editor"),
        new(TutorialTopic.Listen, "Hear the repeat",
            "Choose Audition loop to hear the return at B. In Loop Assistant, try Snap A, Snap B or Improve loop. Add a short crossfade if needed. Choose Hear suggestion, then Accept or Revert. Stop audition restores the playhead.",
            "Show playback"),
        new(TutorialTopic.Fades, "Shape the transition",
            "Try a short Fade in (ms). Fade out ends at B on every continuous pass, so start at zero for a seamless repeat. On a replacement, Match original volume compares the full songs and adjusts preview and export. Remove match undoes the adjustment.",
            "Show fades"),
        new(TutorialTopic.Export, "Review and export",
            "Save your project with Ctrl+S. Export mod lists edits and flags unsupported sounds. Check IDs, loop times and volume changes, select songs and confirm a new mod name. Test it in game. Keep the .reprise project private since it includes source audio.",
            "Review edits"),
        new(TutorialTopic.Reconcile, "Mod Reconciler",
            "Scan a supported original bank, then open Mod Reconciler. Select 2–64 compatible audio Paks together. Preview each version before choosing which to keep. Keep linked parts from the same Pak. Export a new combined mod and use it on its own.",
            "Open reconciler")
    ]);

    public Tutorial(Workspace workspace)
    {
        this.workspace = workspace;
        workspace.PropertyChanged += (_, e) =>
        {
            if (Active && e.PropertyName is null or nameof(Workspace.Filtered) or nameof(Workspace.RegionIndex)
                or nameof(Workspace.FadeInMs) or nameof(Workspace.CanExport))
            {
                Changed(nameof(Feedback));
                Changed(nameof(ActionText));
                Changed(nameof(CanAct));
            }
        };
    }

    public bool Active { get; private set; }
    public Lesson Current => Lessons[index];
    public int Index
    {
        get => index;
        set
        {
            if (!Active || index == value || value < 0 || value >= Lessons.Count) return;
            index = value;
            Refresh();
        }
    }

    public bool CanGoBack => index > 0;
    public string Progress => $"{index + 1} / {Lessons.Count}";
    public string NextText => index == Lessons.Count - 1 ? "Finish" : "Next";
    public bool CanAct => !workspace.IsWorking && Current.Topic switch
    {
        TutorialTopic.Export => workspace.CanExport,
        TutorialTopic.Reconcile => workspace.SupportedBank != null,
        _ => true
    };
    public TutorialTopic Target => Current.Topic switch
    {
        TutorialTopic.Tools or TutorialTopic.Apply when workspace.Game == null => TutorialTopic.Setup,
        TutorialTopic.Loop or TutorialTopic.Listen or TutorialTopic.Fades when !workspace.HasAudio => TutorialTopic.Replace,
        _ => Current.Topic
    };
    public string ActionText => Target == Current.Topic ? Current.Action :
        Target == TutorialTopic.Setup ? "Add game" : "Import audio";

    public string Feedback => Current.Topic switch
    {
        TutorialTopic.Setup or TutorialTopic.Tools => workspace.Game?.Name ?? "You can skip any step.",
        TutorialTopic.Apply when savedProfile != null &&
            !savedProfile.Equals(workspace.Game?.Profile, StringComparison.OrdinalIgnoreCase) =>
                $"Choose {Path.GetFileName(savedProfile)}",
        TutorialTopic.Apply => Path.GetFileName(workspace.Game?.Profile) is { Length: > 0 } file ? file : "No JSON selected",
        TutorialTopic.Bank => $"{workspace.Count} results",
        TutorialTopic.Replace when !workspace.HasTrack => "Local preview only",
        TutorialTopic.Replace when workspace.HasReplacement && workspace.Replacement && workspace.HasAudio => "Replacement loaded",
        TutorialTopic.Replace => $"Target WEM {workspace.Selected!.Id}",
        TutorialTopic.Loop or TutorialTopic.Listen or TutorialTopic.Fades when !workspace.HasAudio => "Load a clip to try this step.",
        TutorialTopic.Loop or TutorialTopic.Listen => $"{workspace.StartTime} – {workspace.EndTime}  ·  " +
            (workspace.Region.Mode == RepeatMode.RepeatOnce ? "Repeat once" : workspace.Region.Mode.ToString()),
        TutorialTopic.Fades => $"In {workspace.FadeInMs} ms  ·  Out {workspace.FadeOutMs} ms",
        TutorialTopic.Export when !workspace.LibraryTracks.Any(track => track.CanPackage) => "Preview only · No supported bank",
        TutorialTopic.Export => workspace.CanExport ? "Review before confirming." : "No edits to review",
        TutorialTopic.Reconcile => workspace.SupportedBank == null ? "Requires one supported original bank" : "Original bank available",
        _ => "Config Editor"
    };

    public void Start(TutorialTopic topic = TutorialTopic.Setup)
    {
        index = Lessons.Index().First(entry => entry.Item.Topic == topic).Index;
        savedProfile = null;
        Active = true;
        Refresh();
    }

    public void ProfileSaved(string path)
    {
        if (!Active || !Current.UsesConfigEditor) return;
        savedProfile = path;
        Index = Lessons.Index().First(entry => entry.Item.Topic == TutorialTopic.Apply).Index;
    }

    public void Back() => Index--;
    public void Next()
    {
        if (index == Lessons.Count - 1) End();
        else Index++;
    }

    public void End()
    {
        Active = false;
        Changed(nameof(Active));
        LessonChanged?.Invoke();
    }

    private void Refresh()
    {
        Changed(null);
        LessonChanged?.Invoke();
    }

    private void Changed(string? property) => PropertyChanged?.Invoke(this, new(property));
}
