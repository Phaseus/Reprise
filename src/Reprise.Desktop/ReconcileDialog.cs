using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Reprise.Core;

namespace Reprise.Desktop;

internal sealed class ReconcileDialog : Window
{
    private readonly StackPanel rows = new() { Spacing = 14 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button open = new() { Content = "Choose Pak files" };
    private readonly Button save = new() { Content = "Export combined mod", Classes = { "primary" }, IsEnabled = false };
    private readonly Button cancel = new() { Content = "Close" };
    private readonly TextBlock guide = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#B5EBE3") };
    private readonly Dictionary<uint, string> choices = [];
    private readonly string bank;
    private readonly string directory;
    private readonly Func<uint, string> title;
    private MusicReconciler? session;
    private CancellationTokenSource? operation;

    public ReconcileDialog(string bank, string directory, Func<uint, string> title, bool showTutorial = false)
    {
        (this.bank, this.directory, this.title) = (bank, directory, title);
        Title = "Mod Reconciler";
        Width = 720;
        Height = 580;
        MinWidth = 540;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var layout = new Grid { Margin = new Thickness(22), RowDefinitions = new("Auto,Auto,*,Auto,Auto"), RowSpacing = 16 };
        void Add(Control control, int row)
        {
            Grid.SetRow(control, row);
            layout.Children.Add(control);
        }
        Add(new TextBlock { Text = "Mod Reconciler", FontSize = 22, FontWeight = FontWeight.SemiBold }, 0);
        var toggle = new Button { HorizontalAlignment = HorizontalAlignment.Right };
        void ShowGuide(bool visible)
        {
            toggle.Content = visible ? "Hide tutorial" : "Show tutorial";
            guide.IsVisible = visible;
            UpdateGuide();
        }
        toggle.Click += (_, _) => ShowGuide(!guide.IsVisible);
        ShowGuide(showTutorial);
        var actions = new Grid { ColumnDefinitions = new("*,Auto") };
        Grid.SetColumn(toggle, 1);
        actions.Children.Add(open);
        actions.Children.Add(toggle);
        Add(new StackPanel { Spacing = 8, Children = { actions, guide } }, 1);
        Add(new ScrollViewer { Content = rows }, 2);
        status.Text = "Select two or more Omega Strikers audio mods together. Only uncompressed Pak v3 audio packages are supported.";
        Add(status, 3);
        Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Children = { cancel, save } }, 4);
        Content = layout;
        open.Click += async (_, _) => await RunAsync(LoadModsAsync);
        save.Click += async (_, _) => await RunAsync(ExportAsync);
        cancel.Click += (_, _) => Close();
        Closing += (_, e) =>
        {
            if (operation == null) return;
            e.Cancel = true;
            operation.Cancel();
        };
        Closed += (_, _) => session?.Dispose();
    }

    private void UpdateGuide()
    {
        if (guide.IsVisible)
            guide.Text = ReconcilerGuide.Describe(session?.Options, choices);
    }

    private async Task RunAsync(Func<CancellationToken, Task<string?>> action)
    {
        using var op = new CancellationTokenSource();
        operation = op;
        open.IsEnabled = save.IsEnabled = rows.IsEnabled = false;
        cancel.Content = "Cancel";
        string? result = null;
        try { result = await action(op.Token); }
        catch (OperationCanceledException) { status.Text = "Cancelled."; }
        catch (Exception ex) { status.Text = ex.Message; }
        finally
        {
            operation = null;
            cancel.Content = "Close";
            open.IsEnabled = rows.IsEnabled = true;
            save.IsEnabled = session != null;
            UpdateGuide();
        }
        if (result != null) Close(result);
    }

    private async Task<string?> LoadModsAsync(CancellationToken token)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Select two or more audio mods", AllowMultiple = true,
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(
                AppFolders.FirstFolder(directory, AppFolders.Output)),
            FileTypeFilter = [new("Audio mods") { Patterns = ["*.pak"] }]
        });
        if (files.Count == 0) return null;
        var paths = files.Select(f => f.TryGetLocalPath() ?? throw new IOException("Select local files.")).ToArray();
        session?.Dispose();
        session = null;
        choices.Clear();
        UpdateGuide();
        rows.Children.Clear();
        status.Text = "Checking packages, banks and audio…";
        session = await Task.Run(() => MusicReconciler.OpenAsync(bank, paths, token), token);
        if (session.PackagesWithoutBank.Count > 0)
        {
            var names = session.PackagesWithoutBank.Select(path => Path.GetFileName(path));
            rows.Children.Add(new TextBlock
            {
                Text = "No mus.bnk detected in the following mods. Their audio uses the game's timing and may cut off or repeat early. You can still choose these versions in conflicts.\n" +
                    string.Join("\n", names),
                Foreground = Brush.Parse("#FFD399"), TextWrapping = TextWrapping.Wrap
            });
        }
        int conflicts = 0;
        foreach (var group in session.Options.GroupBy(o => o.Id))
        {
            var options = group.ToArray();
            bool conflict = options.Length > 1 && (options.Any(o => o.LinkedId != null) ||
                options.Select(o => (o.Sha256, o.UsesBankEdits, o.ReturnFrame)).Distinct().Count() > 1);
            var panel = new StackPanel { Spacing = 5 };
            panel.Children.Add(new TextBlock { Text = $"{title(group.Key)}   ·   {group.Key}.wem",
                FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            string Label(MusicOption o) => $"{Path.GetFileName(o.Package)}   ·   {o.DurationMs / 1000:0.###} s" +
                (o.ReturnFrame is long frame ? $"   ·   Return frame {frame}" : o.UsesBankEdits ? "   ·   Mod timing" : "   ·   Game timing") +
                (o.LinkedId is uint partner ? $"   ·   linked to {partner}.wem" : "");
            if (conflict)
            {
                conflicts++;
                var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch,
                    PlaceholderText = "Conflict — choose which version to keep",
                    ItemsSource = options.Select(o => $"{Label(o)}   ·   {Path.GetDirectoryName(o.Package)}").ToArray() };
                picker.SelectionChanged += (_, _) =>
                {
                    if (picker.SelectedIndex >= 0) choices[group.Key] = options[picker.SelectedIndex].Package;
                    else choices.Remove(group.Key);
                    UpdateGuide();
                };
                panel.Children.Add(picker);
            }
            else
            {
                choices[group.Key] = options[0].Package;
                panel.Children.Add(new TextBlock { Text = string.Join("\n", options.Select(Label)), TextWrapping = TextWrapping.Wrap });
            }
            rows.Children.Add(panel);
        }
        status.Text = $"{session.Options.Select(o => o.Id).Distinct().Count()} audio files   ·   {conflicts} conflicts. Keep linked full-song parts together.";
        return null;
    }

    private async Task<string?> ExportAsync(CancellationToken token)
    {
        if (session == null) return null;
        if (session.Options.Any(o => !choices.ContainsKey(o.Id))) throw new InvalidDataException("Choose a version for every conflict.");
        var dialog = new ExportDialog(directory, $"Combined_{DateTime.Now:yyyyMMdd_HHmmss}", combined: true);
        if (await dialog.ShowDialog<string?>(this) is not { } name) return null;
        status.Text = "Building and checking the combined package…";
        return await Task.Run(async () =>
        {
            Directory.CreateDirectory(directory);
            string output = OmegaStrikersPackage.ModPaths(directory, name).Package;
            await session.WriteAsync(output, choices, token);
            return output;
        }, token);
    }
}
