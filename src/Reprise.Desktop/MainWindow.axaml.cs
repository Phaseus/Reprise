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

    public MainWindow()
    {
        InitializeComponent();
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
        };
        GamePicker.SelectionChanged += async (_, _) =>
        {
            if (!updating && GamePicker.SelectedItem is GameSettings game && game != Model.Game)
                await Model.SelectGameAsync(game);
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
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects =
            e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is string path)
                await LoadImport(path);
        });
        timer.Tick += (_, _) =>
        {
            if (playing || Model.Playing) Model.Tick();
            playing = Model.Playing;
        };
        Opened += (_, _) => { timer.Start(); Model.Initialize(); };
        Closing += (_, e) =>
        {
            if (Model.Exporting) { Model.Cancel(); e.Cancel = true; }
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
        if (e.Handled || e.Source is TextBox or ComboBox || Model.Exporting) return;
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

    private Task LoadImport(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".ogg" or ".wav")
            return Model.ImportAsync(path);
        Model.Status = "Drop a WAV, MP3 or Ogg Vorbis file.";
        return Task.CompletedTask;
    }

    private async void Settings(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Configure(Model.Game);
    private async void AddGame(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await Configure(null);
    private async Task Configure(GameSettings? previous)
    {
        if (Model.Playing) Model.TogglePlay();
        var dialog = new GameDialog(previous, Model.Games.ToArray());
        if (await dialog.ShowDialog<GameSettings?>(this) is { } game)
        {
            try { await Model.SaveGameAsync(game, previous); }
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
            var dialog = new ReconcileDialog(Model.OriginalBank, Model.ExportDirectory, Model.MusicTitle);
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
            var dialog = new ExportDialog(Model.ExportDirectory, Model.SuggestedModName);
            if (await dialog.ShowDialog<string?>(this) is { } name)
                await Model.ExportAsync(name);
        }
        catch (Exception ex) { Model.Status = ex.Message; }
    }
}
