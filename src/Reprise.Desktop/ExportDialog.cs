using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Reprise.Core;

namespace Reprise.Desktop;

internal sealed class ExportDialog : Window
{
    internal static Task ShowResultAsync(Window owner, string? output, string message, IEnumerable<ExportItem> songs,
        bool projectOnly = false)
    {
        var heading = projectOnly ? "Could not save project" : output == null ? "Export failed" : "Export complete";
        var close = new Button { Content = "Close", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        if (output != null)
            body.Children.Add(new SelectableTextBlock { Text = output, TextWrapping = TextWrapping.Wrap });
        var exported = songs.ToArray();
        foreach (var song in exported)
        {
            body.Children.Add(new TextBlock { Text = song.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = song.Detail, Classes = { "hint" }, TextWrapping = TextWrapping.Wrap });
        }
        var dialog = new Window
        {
            Title = heading, Width = 600, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(24), Spacing = 16,
                Children =
                {
                    new TextBlock { Text = heading, FontSize = 20, FontWeight = FontWeight.SemiBold },
                    new ScrollViewer { Content = body, MaxHeight = 380 },
                    close
                }
            }
        };
        close.Click += (_, _) => dialog.Close();
        if (output != null && exported.Length > 0)
        {
            var tracklist = new Button { Content = "Tracklist" };
            tracklist.Click += async (_, _) => await new TracklistDialog(exported).ShowDialog(dialog);
            body.Children.Insert(0, tracklist);
        }
        return dialog.ShowDialog(owner);
    }

    public SongEdit[] SelectedSongs { get; private set; } = [];
    public PakOverwrite? Overwrite { get; private set; }

    internal static Task<bool> ConfirmEditsAsync(Window owner, string action, string message, string titles, string cancelText)
    {
        var cancel = new Button { Content = cancelText, IsCancel = true };
        var replace = new Button { Content = action };
        var dialog = new Window
        {
            Title = action + "?", Width = 440, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Spacing = 14,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    new ScrollViewer { MaxHeight = 250, Content = new TextBlock { Text = titles, TextWrapping = TextWrapping.Wrap } },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { cancel, replace } }
                }
            }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        replace.Click += (_, _) => dialog.Close(true);
        return dialog.ShowDialog<bool>(owner);
    }

    internal ModMetadata? Metadata { get; private set; }
    internal bool IncludeDetails { get; private set; }

    public ExportDialog(string directory, string suggestion, bool combined = false, IReadOnlyList<ExportItem>? items = null,
        bool projectOnly = false, IReadOnlySet<string>? inputPackages = null, ModMetadata? metadata = null)
    {
        Title = projectOnly ? "Save project as" : items == null ? "Export mod" : "Confirm export";
        Width = items == null ? 510 : 650;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var name = new TextBox { Text = suggestion, MaxLength = 100 };
        Metadata = metadata;
        var details = new Button { Content = "Mod details…" };
        var include = new CheckBox { Content = "Include details in Pak", IsChecked = true, IsVisible = Metadata != null };
        details.Click += async (_, _) =>
        {
            var editor = new MetadataDialog(Metadata);
            if (!await editor.ShowDialog<bool>(this)) return;
            Metadata = editor.Result;
            include.IsVisible = Metadata != null;
        };
        var error = new TextBlock { Foreground = Brush.Parse("#FFA8AC"), TextWrapping = TextWrapping.Wrap };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var export = new Button { Content = projectOnly ? "Save project" : Title, Classes = { "primary" }, IsDefault = true };
        var review = new StackPanel { Spacing = 8, IsVisible = items != null };
        if (items != null)
        {
            var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
            var all = new Button { Content = "Select all" };
            var none = new Button { Content = "Clear" };
            var tracklist = new Button { Content = "Tracklist" };
            tracklist.Click += async (_, _) =>
                await new TracklistDialog(items.Where(item => SelectedSongs.Contains(item.Edit))).ShowDialog(this);
            var rows = new StackPanel { Spacing = 6 };
            var choices = new Dictionary<CheckBox, SongEdit>();
            void Update()
            {
                SelectedSongs = choices.Where(p => p.Key.IsChecked == true).Select(p => p.Value).ToArray();
                count.Text = $"Modified songs   ·   {SelectedSongs.Length} of {items.Count} selected";
                tracklist.IsEnabled = export.IsEnabled = SelectedSongs.Length > 0;
                error.Text = "";
            }
            foreach (var item in items)
            {
                var label = new StackPanel { Spacing = 3, MaxWidth = 530 };
                label.Children.Add(new TextBlock { Text = item.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                label.Children.Add(new TextBlock { Text = item.Detail, Classes = { "hint" }, TextWrapping = TextWrapping.Wrap });
                var box = new CheckBox { Content = label, IsEnabled = item.Issue == null, IsChecked = item.Issue == null };
                choices.Add(box, item.Edit);
                box.IsCheckedChanged += (_, _) => Update();
                rows.Children.Add(box);
                if (item.Issue != null)
                    rows.Children.Add(new TextBlock { Text = item.Issue, Foreground = Brush.Parse("#FFA8AC"), TextWrapping = TextWrapping.Wrap });
            }
            all.Click += (_, _) => { foreach (var box in choices.Keys) box.IsChecked = box.IsEnabled; };
            none.Click += (_, _) => { foreach (var box in choices.Keys) box.IsChecked = false; };
            review.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { count, all, none, tracklist } });
            review.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 300 });
            Update();
        }
        Content = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 10,
            Children =
            {
                review,
                new TextBlock { Text = projectOnly ? "Project name" : "Mod file name", FontSize = 18, FontWeight = FontWeight.SemiBold },
                name,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, IsVisible = !projectOnly,
                    Children = { details, include } },
                new TextBlock { Text = combined ? $"Save one combined Pak in {directory}" :
                    projectOnly ? $"Save all edited songs and full source audio in a new private .reprise file in {GameFolders.Projects(directory)}. No Pak will be created." :
                    $"Save one Pak in {directory} and a private .reprise file in {GameFolders.Projects(directory)}. Projects include full source audio. Share only the Pak.",
                    Classes = { "hint" }, TextWrapping = TextWrapping.Wrap },
                error,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { cancel, export } }
            }
        };
        Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        cancel.Click += (_, _) => Close(null);
        export.Click += async (_, _) =>
        {
            try
            {
                string value = name.Text?.Trim() ?? "";
                IncludeDetails = include.IsChecked == true;
                if (projectOnly)
                {
                    if (ModProject.ExistingProject(directory, value) == null)
                        ModProject.NewPath(directory, value);
                    Close(value);
                    return;
                }
                var paths = OmegaStrikersPackage.ModPaths(directory, value, allowExistingPackage: true);
                if (inputPackages?.Contains(Path.GetFullPath(paths.Package)) == true)
                    throw new IOException("Choose a different name. The output cannot replace an input Pak.");
                if (items != null) ModProject.ValidateSet(SelectedSongs);
                if (File.Exists(paths.Package))
                {
                    var existing = new PakOverwrite(paths.Package);
                    string message = "This Pak already exists. Choose a different name to keep both, or overwrite it after the new Pak passes verification.";
                    if (!combined) message += " Existing projects stay intact. The new project gets a numbered name if needed.";
                    if (!await ConfirmEditsAsync(this, "Overwrite Pak", message, paths.Package, "Change name"))
                    {
                        name.Focus();
                        name.SelectAll();
                        return;
                    }
                    Overwrite = existing;
                }
                else if (items != null && (Path.Exists(ModProject.CompanionPath(paths.Package)) ||
                    Path.Exists(Path.ChangeExtension(paths.Package, ".reprise"))))
                    throw new IOException("A project with this name exists. Choose another name.");
                Close(value);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
                error.Text = ex.Message;
                name.Focus();
                name.SelectAll();
            }
        };
    }
}
