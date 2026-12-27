using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Reprise.Core;

namespace Reprise.Desktop;

public partial class ProfileEditor : UserControl
{
    private static readonly FilePickerFileType JsonFile = new("Game profile") { Patterns = ["*.json"] };
    private readonly IReadOnlyList<LibraryTrack> library;
    private readonly string gameName;
    private CancellationTokenSource? operation;
    private ProfileDraft Draft => (ProfileDraft)DataContext!;
    private string baseline = "";
    private string originalJson = "";
    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;
    private IStorageProvider StorageProvider => Owner.StorageProvider;
    internal event Action<ProfileOption?>? Finished;
    internal bool HasChanges => JsonSerializer.Serialize(Draft) != baseline || Raw.IsVisible && Raw.Text != originalJson;
    internal bool Busy => !Page.IsEnabled;

    internal void ShowTutorialTab(TutorialTopic topic)
    {
        if (Form.IsVisible && topic != TutorialTopic.Save)
            ProfileTabs.SelectedIndex = topic == TutorialTopic.Pairs ? 1 : 0;
    }

    internal Control TutorialTarget(TutorialTopic topic)
    {
        if (topic == TutorialTopic.Save) return ValidateButton;
        if (Raw.IsVisible) return SwitchMode;
        if (topic == TutorialTopic.Pairs) return ReadBank;
        if (topic == TutorialTopic.Categories)
        {
            var field = TitleList.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(box => box.Classes.Contains("category") && box.DataContext is TitleRow);
            if (field != null) return field;
        }
        return ImportTracks.IsVisible && topic == TutorialTopic.Titles ? ImportTracks : AddTitleButton;
    }

    public ProfileEditor() : this("", "") { }

    public ProfileEditor(string gameName, string path, IReadOnlyList<LibraryTrack>? library = null)
    {
        InitializeComponent();
        this.gameName = gameName;
        this.library = library ?? [];
        ImportTracks.IsVisible = this.library.Count > 0;
        Reset(new() { Game = gameName }, null);
        if (path.Length > 0)
            Loaded += LoadInitial;

        async void LoadInitial(object? sender, RoutedEventArgs e)
        {
            Loaded -= LoadInitial;
            await Run(() => LoadFile(path));
        }
    }

    internal Task<ProfileOption?> ShowDialogAsync(Window owner)
    {
        var window = new Window { Title = "Config Editor", Width = 850, Height = 690, MinWidth = 710, MinHeight = 540,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = this };
        bool closing = false;
        Finished += result => { closing = true; window.Close(result); };
        window.Closing += async (_, e) =>
        {
            if (closing) return;
            e.Cancel = true;
            await RequestCloseAsync();
        };
        return window.ShowDialog<ProfileOption?>(owner);
    }

    internal async Task RequestCloseAsync()
    {
        if (Busy) { operation?.Cancel(); return; }
        Page.IsEnabled = false;
        await Task.Yield();
        if (await CanDiscard()) Finished?.Invoke(null);
        else Page.IsEnabled = true;
    }

    private void Message(string text, bool error = false)
    {
        Notice.Foreground = Brush.Parse(error ? "#FFA8AC" : "#C6C6D5");
        Notice.Text = text;
    }

    private void Reset(ProfileDraft draft, string? path)
    {
        DataContext = draft;
        baseline = JsonSerializer.Serialize(draft);
        FileLabel.Text = path == null ? "New game profile" : Path.GetFileName(path);
        ShowForm();
        Message("Save a new JSON file to share. Keep personal details out of titles and credits.");
    }

    private void ShowForm()
    {
        ClearSearch();
        Raw.IsVisible = false;
        Form.IsVisible = true;
        SwitchMode.Content = "Edit JSON";
    }

    private async Task<bool> CanDiscard()
    {
        if (!HasChanges)
            return true;
        var dialog = new Window { Title = "Unsaved profile", Width = 390, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
        var keep = new Button { Content = "Keep editing", IsDefault = true };
        var discard = new Button { Content = "Discard changes" };
        keep.Click += (_, _) => dialog.Close(false);
        discard.Click += (_, _) => dialog.Close(true);
        dialog.Content = new StackPanel { Margin = new(22), Spacing = 16, Children =
        {
            new TextBlock { Text = "Discard your unsaved profile changes?" },
            new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { keep, discard } }
        }};
        return await dialog.ShowDialog<bool>(Owner);
    }

    private async Task Run(Func<Task> action)
    {
        Page.IsEnabled = false;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        try { await action(); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Message("Operation cancelled."); }
        catch (JsonException ex) { Message($"Invalid profile JSON. {ex.Message}", true); }
        catch (Exception ex) { Message(ex.Message, true); }
        finally
        {
            operation = null;
            Page.IsEnabled = true;
        }
    }

    private GameProfile Current() => Raw.IsVisible ? GameProfile.ParseJson(Raw.Text ?? "") : Draft.Build();

    private async Task LoadFile(string path)
    {
        var draft = await Task.Run(() => ProfileDraft.From(GameProfile.OpenForEditing(path)));
        Reset(draft, path);
    }

    private async void NewProfile(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (await CanDiscard()) Reset(new() { Game = gameName }, null);
    });

    private async void OpenProfile(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Open game profile", FileTypeFilter = [JsonFile],
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(AppFolders.Config)
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is string path && await CanDiscard())
            await LoadFile(path);
    });

    private async void ToggleMode(object? sender, RoutedEventArgs e) => await Run(() =>
    {
        if (Raw.IsVisible)
        {
            DataContext = ProfileDraft.From(Current());
            ShowForm();
        }
        else
        {
            originalJson = string.IsNullOrWhiteSpace(Draft.Game) && Draft.Titles.Count == 0 &&
                Draft.Pairs.Count == 0 && string.IsNullOrWhiteSpace(Draft.Source) && string.IsNullOrWhiteSpace(Draft.BankHash)
                ? "{\n  \"schemaVersion\": 1,\n  \"game\": \"\",\n  \"titles\": {}\n}"
                : Current().ToJson();
            Raw.Text = originalJson;
            Form.IsVisible = false;
            Raw.IsVisible = true;
            SwitchMode.Content = "Apply JSON";
        }
        Message("Only profile fields are shared. Use Validate to check your changes.");
        return Task.CompletedTask;
    });

    private async void ValidateProfile(object? sender, RoutedEventArgs e) => await Run(() =>
    {
        var profile = Current();
        profile.ToJson();
        Message($"Valid profile for {profile.Game} · {profile.Titles.Count} titles · {profile.Pairs?.Length ?? 0} pairs. Bank compatibility is checked on scan.");
        return Task.CompletedTask;
    });

    private async void CopyJson(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        var clipboard = Owner.Clipboard ?? throw new IOException("Clipboard unavailable. Save a copy instead.");
        await clipboard.SetTextAsync(Current().ToJson());
        Message("Profile JSON copied to the clipboard.");
    });

    private async void HashBank(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Choose the original SoundBank", FileTypeFilter = [new("SoundBank") { Patterns = ["*.bnk"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not string path) return;
        Message("Reading the bank. Close the window to cancel.");
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        HashBox.Text = Convert.ToHexString(await SHA256.HashDataAsync(file, operation!.Token));
        Message("Bank SHA-256 calculated. The bank path stays private.");
    });

    private async void SaveCopy(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        var profile = Current();
        profile.ToJson();
        string folder = GameFolders.Config(AppFolders.Root, profile.Game);
        var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Save profile with a new filename", DefaultExtension = "json",
            SuggestedFileName = $"{profile.Game}.Custom.json", FileTypeChoices = [JsonFile],
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(Directory.CreateDirectory(folder).FullName)
        });
        if (file?.TryGetLocalPath() is not string path) return;
        await Task.Run(() => profile.SaveCopyAsync(path, operation!.Token));
        Finished?.Invoke(new(profile.Game, path));
    });

    private void AddLibrary(object? sender, RoutedEventArgs e)
    {
        if (!gameName.Equals(Draft.Game?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            Message($"These library tracks belong to {gameName}. Check the game name first.", true);
            return;
        }
        ClearSearch();
        int count = Draft.AddMissing(library);
        Message($"Added {count} titles. Existing titles are unchanged.");
    }

    private void ClearSearch()
    {
        TitleSearch.Text = "";
        TitleList.ItemsSource = Draft.Titles;
    }

    private void FilterTitles(object? sender, TextChangedEventArgs e) => RefreshTitles();

    private void RefreshTitles()
    {
        if (DataContext is not ProfileDraft draft) return;
        string search = TitleSearch.Text?.Trim() ?? "";
        TitleList.ItemsSource = search.Length == 0 ? draft.Titles : draft.Titles.Where(row =>
            row.Id?.Contains(search, StringComparison.Ordinal) == true ||
            row.Category?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
            row.Title?.Contains(search, StringComparison.OrdinalIgnoreCase) == true).ToArray();
    }

    private void AddTitle(object? sender, RoutedEventArgs e)
    {
        ClearSearch();
        Draft.Titles.Add(new());
        TitleList.ScrollIntoView(Draft.Titles.Count - 1);
    }

    private void AddPair(object? sender, RoutedEventArgs e)
    {
        Draft.Pairs.Add(new());
        PairList.ScrollIntoView(Draft.Pairs.Count - 1);
    }

    private void RemoveRow(object? sender, RoutedEventArgs e)
    {
        switch ((sender as Button)?.DataContext)
        {
            case TitleRow title:
                Draft.Titles.Remove(title);
                if (!string.IsNullOrWhiteSpace(TitleSearch.Text)) RefreshTitles();
                break;
            case PairRow pair: Draft.Pairs.Remove(pair); break;
        }
    }

    private async void CloseEditor(object? sender, RoutedEventArgs e) => await RequestCloseAsync();
}
