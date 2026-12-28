using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Reprise.Core;

namespace Reprise.Desktop;

public partial class MainWindow : Window
{
    public Workspace Model { get; } = new();
    private bool updating;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private bool playing;
    private GameSettings? profileGame;
    private IReadOnlyList<LibraryTrack>? profileLibrary;

    public MainWindow()
    {
        InitializeComponent();
        tutorial = new Tutorial(Model);
        GuideBar.DataContext = tutorial;
        tutorial.LessonChanged += ShowLesson;
        DataContext = Model;
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Height < 748;
            Editor.RowSpacing = compact ? 10 : 18;
            Editor.Margin = compact ? new(24, 10, 24, 8) : new(30, 20, 30, 16);
            Art.Width = Art.Height = compact ? 76 : 102;
        };
        Model.TimelineChanged += Timeline.InvalidateVisual;
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is null or nameof(Model.RegionIndex) or nameof(Model.Filtered))
                Synchronize();
            if (e.PropertyName == null && tutorial.Active && !Model.IsWorking)
                ShowLesson();
        };
        GamePicker.SelectionChanged += async (_, _) =>
        {
            if (!updating && GamePicker.SelectedItem is GameSettings game && game != Model.Game)
            {
                await Model.SelectGameAsync(game);
                if (ProjectsPage.IsVisible) await Model.RefreshProjectsAsync();
            }
        };
        Library.SelectionChanged += async (_, _) =>
        {
            if (!updating && Library.SelectedItem is LibraryTrack item && item != Model.Selected)
                await Model.SelectTrackAsync(item);
        };
        Regions.SelectionChanged += (_, _) =>
        {
            if (!updating && Regions.SelectedIndex >= 0)
                Model.SelectRegion(Regions.SelectedIndex);
        };
        Modes.SelectionChanged += (_, _) =>
        {
            if (!updating && Model.HasAudio && Modes.SelectedIndex != Model.Repeat)
                Model.EditRegion(Model.Region.Start, Model.Region.End, Modes.SelectedIndex);
        };
        PairChoice.SelectionChanged += (_, _) =>
        {
            if (!updating && PairChoice.SelectedIndex >= 0) Model.SetFull(PairChoice.SelectedIndex == 1);
        };
        Sections.SelectionChanged += (_, _) => SelectSection();
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects =
            LibraryPage.IsVisible && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (LibraryPage.IsVisible && e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is string path)
                await LoadImport(path);
        });
        timer.Tick += (_, _) =>
        {
            if (playing || Model.Playing) Model.Tick();
            playing = Model.Playing;
        };
        Opened += async (_, _) =>
        {
            timer.Start();
            Model.Initialize();
            _ = Model.CheckForUpdatesAsync();
            if (Model.IsFirstLaunch) await OfferTutorialAsync();
        };
        Closing += async (_, e) =>
        {
            if (Model.Exporting) { Model.Cancel(); e.Cancel = true; return; }
            if (ConfigPage.Content is ProfileEditor editor && (editor.Busy || editor.HasChanges))
            {
                e.Cancel = true;
                Sections.SelectedIndex = 1;
                await editor.RequestCloseAsync();
                if (ConfigPage.Content == null) Close();
            }
        };
        Closed += (_, _) => { timer.Stop(); Model.Dispose(); };
    }

    private void Synchronize()
    {
        if (updating) return;
        updating = true;
        try
        {
            GamePicker.SelectedItem = Model.Game;
            if (Model.Selected != null && Model.Filtered.Contains(Model.Selected))
            {
                Library.SelectedItem = Model.Selected;
                if (Model.Query.Length == 0) Library.ScrollIntoView(Model.Selected);
            }
            Regions.ItemsSource = Model.RegionNames;
            Regions.SelectedIndex = Model.RegionIndex;
            Modes.SelectedIndex = Model.Repeat;
            PairChoice.SelectedIndex = Model.Full ? 1 : 0;
            Start.Text = Model.StartTime;
            End.Text = Model.EndTime;
        }
        finally { updating = false; }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!LibraryPage.IsVisible || e.Handled || e.Source is TextBox or ComboBox || Model.Exporting) return;
        if (Model.HasAudio && e.Key is Key.Add or Key.OemPlus)
        {
            Place.IsChecked = true;
            e.Handled = true;
        }
        if (Place.IsChecked == true && e.Key is Key.A or Key.B or Key.Escape)
        {
            if (e.Key != Key.Escape) Model.PlacePoint(e.Key == Key.A);
            Place.IsChecked = false;
            e.Handled = true;
        }
        if (e.Key == Key.Space) { Model.TogglePlay(); e.Handled = true; }
        if (Timeline.IsFocused && e.Key is Key.Left or Key.Right && Model.Audio is { } clip)
        {
            Model.Seek(Model.Frame + (e.Key == Key.Left ? -1 : 1) * clip.Rate);
            e.Handled = true;
        }
    }

    private async void Import(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "Import replacement audio", AllowMultiple = false,
                SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(AppFolders.ReplacementAudio),
                FileTypeFilter = [new("Audio") { Patterns = ["*.mp3", "*.ogg", "*.wav"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is string path)
                await LoadImport(path);
        }
        catch (Exception ex) { Model.Status = ex.Message; }
    }

    private async void OpenMod(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "Open a Reprise project or audio Pak",
                SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(
                    AppFolders.FirstFolder(Model.ExportDirectory, AppFolders.Output)),
                FileTypeFilter = [new("Audio mods") { Patterns = ["*.reprise", "*.pak"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is string path)
            {
                if (ProjectsPage.IsVisible) await OpenProjectAsync(path);
                else await LoadImport(path);
            }
        }
        catch (Exception ex) { Model.Status = ex.Message; }
    }

    private async void Revert(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!Model.CanRevert || Model.Selected is not { } item) return;
        string action = Model.RevertLabel.TrimEnd('…');
        string scope = item.IntroId == null ? item.Title : $"{item.Title} (including any set edits stored with this theme)";
        if (await ConfirmEdits(action, "This removes the replacement, loops and fades for the selection below. Other library entries and saved files stay unchanged.", scope)
            && Model.Selected == item)
            await Model.RevertAsync();
    }

    private Task<bool> ConfirmImport(string titles, bool switching = false) =>
        ConfirmEdits(switching ? "Discard changes" : "Replace edits", switching
            ? "This will discard unsaved changes for the current game. Choose Keep current edits to save a copy first."
            : "Opening this mod replaces current edits for these songs.", titles);

    private Task<bool> ConfirmEdits(string action, string message, string titles, string cancelText = "Keep current edits")
    {
        var cancel = new Button { Content = cancelText, IsCancel = true };
        var replace = new Button { Content = action };
        var dialog = new Window
        {
            Title = action + "?", Width = 440, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20), Spacing = 14,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new ScrollViewer { MaxHeight = 250, Content = new TextBlock { Text = titles, TextWrapping = Avalonia.Media.TextWrapping.Wrap } },
                    new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, Children = { cancel, replace } }
                }
            }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        replace.Click += (_, _) => dialog.Close(true);
        return dialog.ShowDialog<bool>(this);
    }

    private Task LoadImport(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".ogg" or ".wav")
            return Model.ImportAsync(path);
        if (Path.GetExtension(path).ToLowerInvariant() is ".pak" or ".reprise")
            return Model.ImportModAsync(path, titles => ConfirmImport(titles));
        Model.Status = "Drop a WAV, MP3, Ogg Vorbis, Pak or Reprise project file.";
        return Task.CompletedTask;
    }

    private async void RefreshProjects(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await Model.RefreshProjectsAsync();

    private async void ShowProjectFiles(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProjectFile project }) return;
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var summary = new TextBlock { Text = "Reading file list…", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var files = new ListBox();
        var close = new Button { Content = "Close", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        Grid.SetRow(files, 1);
        Grid.SetRow(close, 2);
        var dialog = new Window
        {
            Title = Path.GetFileName(project.FilePath), Width = 560, Height = 440,
            MinWidth = 340, MinHeight = 240, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Grid
            {
                Margin = new(20), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 14,
                Children = { summary, files, close }
            }
        };
        close.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, key) => { if (key.Key == Key.Escape) dialog.Close(); };
        dialog.Opened += async (_, _) =>
        {
            try
            {
                var rows = await Model.ProjectFilesAsync(project, token);
                if (token.IsCancellationRequested) return;
                summary.Text = project.IsArchive
                    ? $"Files in Pak ({rows.Length})" : $"Audio files targeted by saved edits ({rows.Length})";
                files.ItemsSource = rows;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { summary.Text = $"Could not list files. {ex.Message}"; }
        };
        await dialog.ShowDialog(this);
        cancellation.Cancel();
    }

    private async void SwitchProject(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ProjectFile project }) await OpenProjectAsync(project.FilePath);
    }

    private async Task OpenProjectAsync(string path)
    {
        if (await Model.ImportModAsync(path, titles => ConfirmImport(titles, switching: true), switchProject: true))
            Sections.SelectedIndex = 0;
    }

    private async void NewProject(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (await Model.NewProjectAsync(() => ConfirmImport("", switching: true)))
            Sections.SelectedIndex = 0;
    }

    private async void SaveProject(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await SaveProjectAsync(Model.SaveTarget);

    private async void SaveProjectAs(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await SaveProjectAsync(null);

    private async Task SaveProjectAsync(string? target)
    {
        if (!Model.CanExport) return;
        try
        {
            string name = Model.ProjectTitle;
            if (target == null)
            {
                var dialog = new ExportDialog(Model.ExportDirectory,
                    Model.SaveTarget == null ? Model.SuggestedModName : name, projectOnly: true);
                if (await dialog.ShowDialog<string?>(this) is not { } chosen) return;
                name = chosen;
                target = ModProject.ExistingProject(Model.ExportDirectory, name);
                if (target != null && !await ConfirmEdits("Overwrite project",
                    "Replace the saved project below with your current edits? The previous version will be lost. Any exported Pak stays unchanged.",
                    target, "Cancel")) return;
            }
            if (!await Model.SaveProjectAsync(name, target)) return;
            string saved = Model.Status;
            await Model.RefreshProjectsAsync();
            if (Model.ProjectMessage == "") Model.Status = saved;
        }
        catch (Exception ex)
        {
            Model.Status = ex.Message;
            await ExportDialog.ShowResultAsync(this, null, $"{ex.Message}\n\nYour edits are still open.", [], projectOnly: true);
        }
    }

    private async void SelectSection()
    {
        bool editing = Sections.SelectedIndex == 1;
        LibraryPage.IsVisible = Sections.SelectedIndex == 0;
        ConfigPage.IsVisible = editing;
        ProjectsPage.IsVisible = Sections.SelectedIndex == 2;
        if (LibraryPage.IsVisible) return;
        if (Model.Playing) Model.TogglePlay();
        if (ProjectsPage.IsVisible)
        {
            await Model.RefreshProjectsAsync();
            return;
        }
        if (!editing) return;
        if (ConfigPage.Content is ProfileEditor existing &&
            (existing.Busy || (profileGame == Model.Game && profileLibrary == Model.LibraryTracks) || existing.HasChanges))
            return;
        var game = Model.Game;
        profileGame = game;
        profileLibrary = Model.LibraryTracks;
        var editor = new ProfileEditor(game?.Name ?? "", game?.Profile ?? "", profileLibrary);
        editor.Finished += saved =>
        {
            if (saved != null)
                Model.Status = $"Saved {saved.Path}. Select it in Add game or Game settings to apply it.";
            ConfigPage.Content = null;
            profileLibrary = null;
            profileGame = null;
            Sections.SelectedIndex = 0;
            if (saved != null) tutorial.ProfileSaved(saved.Path);
        };
        ConfigPage.Content = editor;
    }

    private async void Settings(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Configure(Model.Game);
    private async void AddGame(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Configure(null);
    private async Task Configure(GameSettings? previous)
    {
        if (Model.Playing) Model.TogglePlay();
        var dialog = new GameDialog(previous, Model.Games.ToArray());
        if (await dialog.ShowDialog<GameSettings?>(this) is { } game)
        {
            try
            {
                await Model.SaveGameAsync(game, previous);
                if (ProjectsPage.IsVisible) await Model.RefreshProjectsAsync();
            }
            catch (Exception ex) { Model.Status = ex.Message; }
        }
    }

    private async void Refresh(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Model.Game != null) await Model.SelectGameAsync(Model.Game);
        else await Configure(null);
    }

    private void CommitTime(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Model.EditTimes(Start.Text ?? "", End.Text ?? "");
    private void TimeKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CommitTime(sender, e); Timeline.Focus(); e.Handled = true; }
    }

    private async void Original(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.LoadAsync(false);
    private async void ReplacementSource(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.LoadAsync(true);
    private async void Previous(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.MoveAsync(-1);
    private async void OpenSet(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.OpenSetAsync();
    private async void CloseSet(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.CloseSetAsync();
    private void PartIntro(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Model.Seek(0);
    private void PartTheme(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Model.Seek(Model.Split);
    private void Transition(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Model.Audio == null) return;
        Model.Seek(Model.Split - 3 * Model.Audio.Rate);
        if (!Model.Playing) Model.TogglePlay();
    }
    private void HearRepeat(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Model.Audio == null) return;
        Model.Seek(Math.Max(Model.Region.Start, Model.Region.End - 3 * Model.Audio.Rate));
        if (!Model.Playing) Model.TogglePlay();
    }
    private async void Next(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.MoveAsync(1);
    private void PlayPause(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { Model.TogglePlay(); Timeline.Focus(); }
    private void PlaceStart(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Model.PlacePoint(true);
        Place.IsChecked = false;
    }

    private void PlaceEnd(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Model.PlacePoint(false);
        Place.IsChecked = false;
    }

    private void CreateIntro(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Model.CreateIntro();
    private void NewRegion(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Model.AddRegion();
    private void DeleteRegion(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Model.DeleteRegion();
    private void Audition(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Model.Seek(Model.Region.Start);
        if (!Model.Playing) Model.TogglePlay();
    }
    private void Cancel(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Model.Cancel();
    private async void Reconcile(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (Model.Playing) Model.TogglePlay();
            var dialog = new ReconcileDialog(Model.OriginalBank, Model.ExportDirectory, Model.MusicTitle,
                tutorial.Active && tutorial.Current.Topic == TutorialTopic.Reconcile);
            if (await dialog.ShowDialog<string?>(this) is { } output)
                Model.Status = $"Verified combined package   ·   {output}";
        }
        catch (Exception ex) { Model.Status = ex.Message; }
    }

    private async void Export(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!Model.CanExport) return;
        try
        {
            if (Model.Playing) Model.TogglePlay();
            var items = Model.ExportItems();
            var dialog = new ExportDialog(Model.ExportDirectory, Model.SuggestedModName, items: items);
            if (await dialog.ShowDialog<string?>(this) is not { } name) return;
            var selected = items.Where(item => dialog.SelectedSongs.Contains(item.Edit)).ToArray();
            if (await Model.ExportAsync(name, dialog.SelectedSongs) is { } output)
                await ExportDialog.ShowResultAsync(this, output,
                    $"Private project saved at {ModProject.CompanionPath(output)}\n\nPak with {selected.Length} song(s)", selected);
        }
        catch (Exception ex)
        {
            Model.Status = ex.Message;
            await ExportDialog.ShowResultAsync(this, null, $"{ex.Message}\n\nYour edits are still open. Review the selection and try again.", []);
        }
    }
}
