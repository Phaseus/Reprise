using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Reprise.Desktop;

public sealed class GameDialog : Window
{
    private readonly StackPanel fields = new() { Spacing = 8 };
    private readonly TextBlock error = new() { Foreground = Brush.Parse("#FFA8AC"), TextWrapping = TextWrapping.Wrap };

    public GameDialog(GameSettings? game)
    {
        Title = game == null ? "Add game" : "Game settings";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 610;
        Height = 722;
        MinWidth = 480;
        MinHeight = 500;
        var page = new Grid { RowDefinitions = new("Auto,*,Auto"), Margin = new(26, 20) };
        page.Children.Add(new TextBlock { Text = Title, FontWeight = FontWeight.Bold, FontSize = 23, Margin = new(0, 0, 0, 12) });
        var scroller = new ScrollViewer { Content = fields };
        Grid.SetRow(scroller, 1);
        page.Children.Add(scroller);
        var name = Field("Game name", game?.Name, "Omega Strikers");
        var assets = Field("Extracted game audio", game?.Assets, "Folder containing banks and media", "folder");
        var profile = Field("Title and loop profile   ·   Optional", game?.Profile, "JSON profile, or leave blank for WEM IDs", "json");
        var output = Field("Mod output", game?.Output, "Choose a folder outside the game", "folder");
        var ffmpeg = Field("FFmpeg", game?.Ffmpeg, "For replacement preview and conversion", "exe");
        var vgm = Field("vgmstream-cli", game?.Vgmstream, "For original Vorbis WEM playback", "exe");
        var console = Field("WwiseConsole", game?.Console, "For mod export", "exe");
        var save = new Button { Content = "Save and scan", Classes = { "primary" } };
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => Close(null);
        var footer = new StackPanel { Spacing = 8, Margin = new(0, 8, 0, 0) };
        footer.Children.Add(error);
        footer.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } });
        Grid.SetRow(footer, 2);
        page.Children.Add(footer);
        Content = page;
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            try
            {
                var result = new GameSettings(Value(name), Value(assets), Value(profile), Value(output),
                    Value(ffmpeg), Value(vgm), Value(console));
                await Task.Run(() =>
                {
                    if (result.Name.Length == 0 || !Directory.Exists(result.Assets))
                        throw new InvalidDataException("Enter a game name and an existing extracted audio folder.");
                    if (result.Output.Length > 0 && !Directory.Exists(result.Output))
                        throw new InvalidDataException("Choose an existing output folder.");
                    foreach (string tool in new[] { result.Ffmpeg, result.Vgmstream, result.Console })
                        if (tool.Length != 0 && (!File.Exists(tool) || !tool.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidDataException("Choose existing executables or leave optional tools blank.");
                    result.ReadProfile();
                });
                Close(result);
            }
            catch (Exception ex) { error.Text = ex.Message; }
            finally { save.IsEnabled = true; }
        };
    }

    private static string Value(TextBox box) => box.Text?.Trim().Trim('"') ?? "";

    private TextBox Field(string label, string? value, string hint, string? kind = null)
    {
        fields.Children.Add(new TextBlock { Text = label, FontSize = 13, Margin = new(0, 4, 0, 0) });
        var line = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        var box = new TextBox { Watermark = hint, Text = value, Height = 37 };
        line.Children.Add(box);
        if (kind != null)
        {
            var browse = new Button { Content = "Browse" };
            Grid.SetColumn(browse, 1);
            line.Children.Add(browse);
            browse.Click += async (_, _) =>
            {
                try
                {
                    IStorageItem? selected = kind == "folder"
                        ? (await StorageProvider.OpenFolderPickerAsync(new() { Title = label })).FirstOrDefault()
                        : (await StorageProvider.OpenFilePickerAsync(new() { Title = label,
                            FileTypeFilter = [new(kind) { Patterns = ["*." + kind] }] })).FirstOrDefault();
                    if (selected?.TryGetLocalPath() is string path) box.Text = path;
                }
                catch (Exception ex) { error.Text = ex.Message; }
            };
        }
        fields.Children.Add(line);
        return box;
    }
}
