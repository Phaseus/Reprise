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
    private bool reviewingClose;
    private bool closeApproved;
    private GameSettings? profileGame;
    private IReadOnlyList<LibraryTrack>? profileLibrary;

    public MainWindow()
    {
        InitializeComponent();
        tutorial = new Tutorial(Model);
        GuideBar.DataContext = tutorial;
        tutorial.LessonChanged += ShowLesson;
        DataContext = Model;
        EditorScroll.SizeChanged += (_, _) => SizeEditor();
        Model.TimelineChanged += Timeline.InvalidateVisual;
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is null or nameof(Model.RegionIndex) or nameof(Model.Filtered))
                Synchronize();
            if (e.PropertyName is null or nameof(Model.ShowPair)) SizeEditor();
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
        Closing += ReviewClose;
        Closed += (_, _) => { timer.Stop(); Model.Dispose(); };
    }

    private void SizeEditor()
    {
        // Leave room for the extra rows when editing a paired replacement.
        bool compact = EditorScroll.Bounds.Height < (Model.ShowPair || Model.ShowVolumeMatch ? 790 : 650);
        Editor.RowSpacing = compact ? 10 : 18;
        Editor.Margin = compact ? new(24, 10, 24, 8) : new(30, 20, 30, 16);
        Art.Width = Art.Height = compact ? 76 : 102;
        WavePanel.Padding = compact ? new(17, 9) : new(17, 15, 17, 14);
        LoopPanel.Padding = compact ? new(20, 8) : new(20, 14);
        LoopControls.Spacing = compact ? 6 : 11;
    }

    private async void ReviewClose(object? sender, WindowClosingEventArgs e)
    {
        if (closeApproved) return;
        if (Model.Exporting) { Model.Cancel(); e.Cancel = true; return; }
        if (reviewingClose) { e.Cancel = true; return; }
        if (LibraryPage.IsVisible && Editor.IsKeyboardFocusWithin) Timeline.Focus();
        var editor = ConfigPage.Content as ProfileEditor;
        if (!Model.IsWorking && !Model.HasPendingProjects && editor is not { Busy: true } && editor is not { HasChanges: true }) return;
        e.Cancel = true;
        reviewingClose = true;
        try
        {
            await Task.Yield();
            await Model.StopLoadingAsync();
            if (Model.IsWorking) return;
            if (Model.Playing) Model.TogglePlay();
            if (!await Model.ReviewProjectsAsync(AskAboutProjectAsync,
                project => SaveProjectAsync(project.Target, project))) return;
            if (editor != null && (editor.Busy || editor.HasChanges))
            {
                Sections.SelectedIndex = 1;
                await editor.RequestCloseAsync();
                if (ConfigPage.Content != null) return;
            }
            closeApproved = true;
            Close();
        }
        catch (Exception ex) { closeApproved = false; Model.Status = ex.Message; }
        finally { reviewingClose = false; }
    }

    private Task<CloseChoice> AskAboutProjectAsync(PendingProject project)
    {
        string count = project.ChangedTracks.Length == 1 ? "1 changed item" : $"{project.ChangedTracks.Length} changed items";
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var discard = new Button { Content = "Discard" };
        var save = new Button { Content = project.Target == null ? "Save as…" : "Save",
            IsDefault = true, IsEnabled = project.SaveIssue == null, Classes = { "primary" } };
        var dialog = new Window
        {
            Title = "Unsaved changes", Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new(22), Spacing = 14,
                Children =
                {
                    new TextBlock { Text = $"Save changes to {project.Title} before closing?", FontSize = 18,
                        FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new TextBlock { Text = $"{project.Game.Name}   ·   {count}",
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new ScrollViewer { MaxHeight = 180, Content = new TextBlock {
                        Text = string.Join(Environment.NewLine, project.ChangedTracks), TextWrapping = Avalonia.Media.TextWrapping.Wrap } },
                    new TextBlock { Text = project.SaveIssue ?? project.Target ?? "Choose a name for this private project.",
                        Classes = { "hint" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { cancel, discard, save } }
                }
            }
        };
        cancel.Click += (_, _) => dialog.Close(CloseChoice.Cancel);
        discard.Click += (_, _) => dialog.Close(CloseChoice.Discard);
        save.Click += (_, _) => dialog.Close(CloseChoice.Save);
        return dialog.ShowDialog<CloseChoice>(this);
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

    private async void UndoEdit(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.UndoAsync();
    private async void RedoEdit(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.RedoAsync();

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control &&
            (LibraryPage.IsVisible || ProjectsPage.IsVisible) && !reviewingClose)
        {
            e.Handled = true;
            if (LibraryPage.IsVisible && Editor.IsKeyboardFocusWithin) Timeline.Focus();
            SaveProject(this, e);
            return;
        }
        if (!LibraryPage.IsVisible || e.Handled || e.Source is TextBox or ComboBox || Model.Exporting) return;
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.Z or Key.Y ||
            e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.Z)
        {
            e.Handled = true;
            if (e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) await Model.RedoAsync();
            else await Model.UndoAsync();
            return;
        }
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

    private Task<bool> ConfirmEdits(string action, string message, string titles, string cancelText = "Keep current edits") =>
        ExportDialog.ConfirmEditsAsync(this, action, message, titles, cancelText);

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
        var details = new Button { Content = "Mod details…", IsVisible = false };
        Grid.SetRow(details, 2);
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
                Children = { summary, files, details, close }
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
                var metadata = await Task.Run(async () => project.IsArchive
                    ? OmegaStrikersPackage.ReadMetadata(project.FilePath)
                    : await ModProject.ReadMetadataAsync(project.FilePath, token), token);
                if (token.IsCancellationRequested || metadata == null) return;
                details.IsVisible = true;
                details.Click += async (_, _) => await new MetadataDialog(metadata, readOnly: true).ShowDialog(dialog);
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

    private async Task<bool> SaveProjectAsync(string? target, PendingProject? closing = null)
    {
        var game = closing?.Game ?? Model.Game;
        if (game == null || Model.IsWorking || closing == null && !Model.CanExport) return false;
        try
        {
            string name = closing?.Title ?? Model.ProjectTitle;
            if (target == null)
            {
                string directory = GameFolders.Output(AppFolders.Root, game.Output, game.Name);
                var dialog = new ExportDialog(directory,
                    closing != null || Model.SaveTarget == null ? Model.SuggestedModName : name, projectOnly: true);
                if (await dialog.ShowDialog<string?>(this) is not { } chosen) return false;
                name = chosen;
                target = ModProject.ExistingProject(directory, name);
                if (target != null && !await ConfirmEdits("Overwrite project",
                    "Replace the saved project below with your current edits? The previous version will be lost. Any exported Pak stays unchanged.",
                    target, "Cancel")) return false;
            }
            if (!await Model.SaveProjectAsync(game, name, target)) return false;
            if (game != Model.Game || !ProjectsPage.IsVisible) return true;
            string saved = Model.Status;
            await Model.RefreshProjectsAsync();
            if (Model.ProjectMessage == "") Model.Status = saved;
            return true;
        }
        catch (Exception ex)
        {
            Model.Status = ex.Message;
            await ExportDialog.ShowResultAsync(this, null, $"{ex.Message}\n\nYour edits are still open.", [], projectOnly: true);
            return false;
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
    private void ZoomIn(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { Model.Zoom(1); Timeline.Focus(); }
    private void ZoomOut(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { Model.Zoom(-1); Timeline.Focus(); }
    private void FitTrack(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { Model.FitWaveform(); Timeline.Focus(); }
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
    private void ToggleAudition(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { Model.ToggleAudition(); Timeline.Focus(); }
    private async void MatchVolume(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.ToggleVolumeMatchAsync();
    private async void SnapStart(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.SuggestLoopAsync(LoopAction.SnapStart);
    private async void SnapEnd(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.SuggestLoopAsync(LoopAction.SnapEnd);
    private async void ImproveLoop(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Model.SuggestLoopAsync(LoopAction.Improve);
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
                Model.Game!.Vgmstream, Model.Volume, tutorial.Active && tutorial.Current.Topic == TutorialTopic.Reconcile);
            if (await dialog.ShowDialog<string?>(this) is { } output)
                Model.Status = $"Verified combined package   ·   {output}";
        }
        catch (Exception ex) { Model.Status = ex.Message; }
    }

    private async void EditDetails(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var dialog = new MetadataDialog(Model.Metadata);
        if (await dialog.ShowDialog<bool>(this)) Model.SetMetadata(dialog.Result);
    }

    private async void ShowTracklist(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await new TracklistDialog(Model.ExportItems()).ShowDialog(this);

    private async void Export(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!Model.CanExport) return;
        try
        {
            if (Model.Playing) Model.TogglePlay();
            var items = Model.ExportItems();
            var dialog = new ExportDialog(Model.ExportDirectory, Model.SuggestedModName, items: items, metadata: Model.Metadata);
            if (await dialog.ShowDialog<string?>(this) is not { } name) return;
            Model.SetMetadata(dialog.Metadata);
            var selected = items.Where(item => dialog.SelectedSongs.Contains(item.Edit)).ToArray();
            if (await Model.ExportAsync(name, dialog.SelectedSongs, dialog.Overwrite, dialog.IncludeDetails) is { } result)
                await ExportDialog.ShowResultAsync(this, result.Package,
                    $"Private project saved at {result.Project}\n\nPak with {selected.Length} song(s)", selected);
        }
        catch (Exception ex)
        {
            Model.Status = ex.Message;
            await ExportDialog.ShowResultAsync(this, null, $"{ex.Message}\n\nYour edits are still open. Review the selection and try again.", []);
        }
    }
}
