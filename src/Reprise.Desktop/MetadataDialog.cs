using System.Buffers.Text;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Reprise.Core;
using SkiaSharp;

namespace Reprise.Desktop;

internal sealed class MetadataDialog : Window
{
    internal ModMetadata? Result { get; private set; }

    internal MetadataDialog(ModMetadata? initial, bool readOnly = false)
    {
        Title = "Mod details";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var name = Field("Mod name", initial?.Name, 120);
        var version = Field("Mod version", initial?.ModVersion, ModMetadata.MaxVersionLength);
        version.Watermark = readOnly ? "Unspecified" : "e.g. 1.2.0";
        var identity = new Grid { ColumnDefinitions = new("3*,2*"), ColumnSpacing = 12 };
        var versionField = new StackPanel { Spacing = 9, Children = { new TextBlock { Text = "Mod version" }, version } };
        Grid.SetColumn(versionField, 1);
        identity.Children.Add(new StackPanel { Spacing = 9, Children = { new TextBlock { Text = "Mod name" }, name } });
        identity.Children.Add(versionField);
        var author = Field("Author", initial?.Author, 120);
        var source = Field("Download page", initial?.DownloadSource, 2048);
        source.Watermark = "https://…";
        var image = new Image { Width = 112, Height = 112 };
        string? pixels = initial?.ImageRgba;
        var choose = new Button { Content = "Choose image…" };
        var remove = new Button { Content = "Remove" };
        var visit = new Button { Content = "Open page" };
        var check = new Button();
        var latest = new Button { Content = "View latest", IsVisible = false };
        var releaseInfo = Hint("");
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var apply = new Button { Content = "Apply", Classes = { "primary" }, IsDefault = true };
        if (readOnly)
        {
            name.IsReadOnly = version.IsReadOnly = author.IsReadOnly = source.IsReadOnly = true;
            choose.IsVisible = remove.IsVisible = apply.IsVisible = false;
            cancel.Content = "Close";
            source.Watermark = "No download page";
        }
        var status = new TextBlock { Classes = { "hint" }, TextWrapping = TextWrapping.Wrap };
        var fields = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 9, Children =
            {
                new TextBlock { Text = "Mod details", FontSize = 21, FontWeight = FontWeight.SemiBold },
                Hint(readOnly ? "These details come from the file. Check the address before opening a link." :
                    "All fields are optional. Anyone with a copy of your mod can read shared details."),
                Row(new Border { Child = image, CornerRadius = new(8), Background = Brush.Parse("#181821") },
                    new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 8, Children =
                    {
                        new TextBlock { Text = pixels == null && readOnly ? "No mod image" : "Mod image" },
                        Row(choose, remove), Hint(readOnly ? "" : "PNG or JPEG  ·  256 × 256 preview")
                    }}),
                identity,
                new TextBlock { Text = "Author" }, author,
                new TextBlock { Text = "Download page" }, source,
                Row(visit, check, latest),
                releaseInfo,
                status,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { cancel, apply } }
            }
        };
        Content = new ScrollViewer { Content = fields, MaxHeight = 640 };
        void ShowImage()
        {
            var old = image.Source as IDisposable;
            image.Source = pixels == null ? null : Preview(pixels);
            old?.Dispose();
            remove.IsEnabled = pixels != null;
        }
        ShowImage();
        Closed += (_, _) => (image.Source as IDisposable)?.Dispose();
        remove.Click += (_, _) => { pixels = null; ShowImage(); status.Text = ""; };
        choose.Click += async (_, _) =>
        {
            choose.IsEnabled = apply.IsEnabled = remove.IsEnabled = false;
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new()
                {
                    Title = "Choose a mod image",
                    FileTypeFilter = [new("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg"] }]
                });
                if (files.FirstOrDefault()?.TryGetLocalPath() is not string path) return;
                var result = await Task.Run(() => ReadImage(path));
                if (!IsVisible) return;
                pixels = result;
                ShowImage();
                status.Text = "";
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { choose.IsEnabled = apply.IsEnabled = true; remove.IsEnabled = pixels != null; }
        };
        CancellationTokenSource? pending = null;
        void RefreshSource()
        {
            pending?.Cancel();
            pending = null;
            visit.IsEnabled = !string.IsNullOrWhiteSpace(source.Text);
            var checker = ModReleaseChecker.ForPage(source.Text?.Trim());
            check.IsVisible = checker != null;
            check.Content = $"Check {checker?.Provider}";
            check.IsEnabled = true;
            latest.IsVisible = false;
            releaseInfo.Text = checker != null ? $"Check the published version on {checker.Provider}." :
                visit.IsEnabled ? "Open the page to check the version manually." : "";
        }
        RefreshSource();
        source.TextChanged += (_, _) => RefreshSource();
        version.TextChanged += (_, _) => RefreshSource();
        Closed += (_, _) => pending?.Cancel();
        check.Click += async (_, _) =>
        {
            if (ModReleaseChecker.ForPage(source.Text?.Trim()) is not { } checker) return;
            using var request = new CancellationTokenSource();
            pending = request;
            check.IsEnabled = latest.IsVisible = false;
            releaseInfo.Text = $"Checking {checker.Provider}…";
            try
            {
                string result = await checker.CheckAsync(version.Text?.Trim(), request.Token);
                if (request.IsCancellationRequested) return;
                releaseInfo.Text = result;
                latest.IsVisible = checker.HasLatestPage;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally
            {
                if (pending == request)
                {
                    pending = null;
                    check.IsEnabled = true;
                }
            }
        };
        latest.Click += async (_, _) =>
        {
            if (ModReleaseChecker.ForPage(source.Text?.Trim()) is not { } checker) return;
            try
            {
                if (!await Launcher.LaunchUriAsync(checker.LatestPage)) status.Text = "Could not open the browser.";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        visit.Click += async (_, _) =>
        {
            try
            {
                var url = source.Text?.Trim() ?? "";
                new ModMetadata(DownloadSource: url).Validate();
                if (!await Launcher.LaunchUriAsync(new Uri(url))) status.Text = "Could not open the browser.";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        cancel.Click += (_, _) => Close(false);
        apply.Click += (_, _) =>
        {
            var value = new ModMetadata(name.Text?.Trim() ?? "", author.Text?.Trim() ?? "", source.Text?.Trim() ?? "", pixels,
                ModVersion: string.IsNullOrWhiteSpace(version.Text) ? null : version.Text.Trim());
            try { value.Validate(); }
            catch (InvalidDataException ex) { status.Text = ex.Message; return; }
            Result = value == new ModMetadata() ? null : value;
            Close(true);
        };
    }

    private static TextBox Field(string label, string? value, int limit)
    {
        var field = new TextBox { Text = value, MaxLength = limit };
        AutomationProperties.SetName(field, label);
        return field;
    }

    private static TextBlock Hint(string text) => new() { Text = text, Classes = { "hint" },
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    internal static string ReadImage(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > 16 * 1024 * 1024) throw new InvalidDataException("Choose an image up to 16 MiB.");
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg) ||
            codec.Info.Width is <= 0 or > 8192 || codec.Info.Height is <= 0 or > 8192 ||
            (long)codec.Info.Width * codec.Info.Height > 16777216)
            throw new InvalidDataException("Choose a PNG or JPEG up to 16 megapixels and 8192 pixels per side.");
        using var original = new SKBitmap(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (codec.GetPixels(original.Info, original.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Could not read the complete image.");
        const int size = ModMetadata.ImageSize;
        using var thumb = new SKBitmap(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(thumb);
        canvas.Clear(SKColors.Transparent);
        float scale = (float)size / Math.Max(original.Width, original.Height);
        float width = original.Width * scale, height = original.Height * scale;
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        canvas.DrawBitmap(original, SKRect.Create((size - width) / 2, (size - height) / 2, width, height), paint);
        return Base64Url.EncodeToString(thumb.Bytes);
    }

    private static Bitmap Preview(string encoded)
    {
        const int size = ModMetadata.ImageSize;
        var image = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
        using var buffer = image.Lock();
        var bytes = Base64Url.DecodeFromChars(encoded);
        for (int y = 0; y < size; y++)
            Marshal.Copy(bytes, y * size * 4, buffer.Address + y * buffer.RowBytes, size * 4);
        return image;
    }
}
