using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Reprise.Core;

namespace Reprise.Desktop;

internal sealed class ExportDialog : Window
{
    public ExportDialog(string directory, string suggestion, bool combined = false)
    {
        Title = "Export mod";
        Width = 510;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var name = new TextBox { Text = suggestion, MaxLength = 100 };
        var error = new TextBlock { Foreground = Brush.Parse("#FFA8AC"), TextWrapping = TextWrapping.Wrap };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var export = new Button { Content = "Export mod", Classes = { "primary" }, IsDefault = true };
        Content = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Mod name", FontSize = 18, FontWeight = FontWeight.SemiBold },
                name,
                new TextBlock { Text = combined ? $"Save one combined Pak in {directory}" : $"Save the package and conversion folder in {directory}",
                    Classes = { "hint" }, TextWrapping = TextWrapping.Wrap },
                error,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { cancel, export } }
            }
        };
        Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        cancel.Click += (_, _) => Close(null);
        export.Click += (_, _) =>
        {
            try
            {
                string value = name.Text?.Trim() ?? "";
                OmegaStrikersPackage.ModPaths(directory, value);
                Close(value);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
            {
                error.Text = ex.Message;
                name.Focus();
                name.SelectAll();
            }
        };
    }
}
