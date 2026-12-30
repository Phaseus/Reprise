using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Reprise.Core;

namespace Reprise.Desktop;

internal sealed class TracklistDialog : Window
{
    public TracklistDialog(IEnumerable<ExportItem> items)
    {
        var entries = items.Select(item => item.Entry).ToArray();
        Title = "Tracklist";
        Width = 660;
        Height = 480;
        MinWidth = 490;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var format = new ComboBox { ItemsSource = new[] { "Plain text", "Markdown", "Discord" }, SelectedIndex = 0, Width = 145 };
        var ids = new CheckBox { Content = "Include WEM IDs" };
        var preview = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(12), VerticalContentAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(format, "Tracklist format");
        AutomationProperties.SetName(preview, "Tracklist preview");
        ScrollViewer.SetVerticalScrollBarVisibility(preview, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        var status = new TextBlock { Classes = { "hint" }, TextWrapping = TextWrapping.Wrap };
        var copy = new Button { Content = "Copy", Classes = { "primary" } };
        var save = new Button { Content = "Save as…" };
        var close = new Button { Content = "Close", IsCancel = true };
        var layout = new Grid { Margin = new Thickness(22), RowDefinitions = new("Auto,Auto,*,Auto,Auto"), RowSpacing = 12 };
        void Row(Control control, int index)
        {
            Grid.SetRow(control, index);
            layout.Children.Add(control);
        }
        Row(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children =
            { new TextBlock { Text = $"Tracklist  ·  {entries.Length}", FontSize = 19, FontWeight = FontWeight.SemiBold }, format, ids } }, 0);
        Row(new TextBlock { Text = "Review titles before sharing. Edit each replacement’s tracklist title in the Sound Library.",
            Classes = { "hint" }, TextWrapping = TextWrapping.Wrap }, 1);
        Row(preview, 2);
        Row(status, 3);
        Row(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Children = { close, save, copy } }, 4);
        Content = layout;
        void Refresh()
        {
            if (format.SelectedIndex < 0) return;
            preview.Text = Tracklist.Format(entries, (TracklistFormat)format.SelectedIndex, ids.IsChecked == true);
            status.Text = $"{preview.Text.Length:N0} characters";
        }
        format.SelectionChanged += (_, _) => Refresh();
        ids.IsCheckedChanged += (_, _) => Refresh();
        close.Click += (_, _) => Close();
        copy.Click += async (_, _) =>
        {
            try
            {
                var clipboard = Clipboard ?? throw new IOException("Clipboard unavailable. Use Save as instead.");
                await clipboard.SetTextAsync(preview.Text!);
                status.Text = "Tracklist copied.";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        save.Click += async (_, _) =>
        {
            try
            {
                string ext = format.SelectedIndex == (int)TracklistFormat.Markdown ? "md" : "txt";
                var file = await StorageProvider.SaveFilePickerAsync(new()
                {
                    Title = "Save tracklist as a new file", SuggestedFileName = $"Tracklist.{ext}", DefaultExtension = ext,
                    FileTypeChoices = [new("Tracklist") { Patterns = [$"*.{ext}"] }]
                });
                if (file?.TryGetLocalPath() is not string path) return;
                string text = preview.Text!;
                await Task.Run(() => Tracklist.SaveAsync(path, text));
                status.Text = $"Saved {path}";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        Refresh();
    }
}
