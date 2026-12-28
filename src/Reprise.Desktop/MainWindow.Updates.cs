using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Reprise.Desktop;

public partial class MainWindow
{
    private void CheckForUpdates(object? sender, RoutedEventArgs e) => OpenUpdates(true);
    private void ShowUpdate(object? sender, RoutedEventArgs e) => OpenUpdates(false);

    private async void OpenUpdates(bool refresh)
    {
        var message = new TextBlock { Text = "Checking GitHub for updates…", TextWrapping = TextWrapping.Wrap };
        var download = new Button { Content = "Download update", IsVisible = false };
        var releases = new Button { Content = "View releases" };
        var close = new Button { Content = "Close", IsCancel = true };
        var notes = new StackPanel { Spacing = 16, Margin = new Avalonia.Thickness(0, 0, 16, 0) };
        var history = new ScrollViewer
        {
            Content = notes, IsVisible = false, MaxHeight = 340,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        using var lifetime = new CancellationTokenSource();
        var dialog = new Window
        {
            Title = "Reprise updates", Width = 610, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(22), Spacing = 20,
                Children =
                {
                    message,
                    history,
                    new WrapPanel { ItemSpacing = 8, Children = { download, releases, close } }
                }
            }
        };
        async Task OpenAsync(string address)
        {
            try
            {
                if (await Launcher.LaunchUriAsync(new Uri(address))) return;
                message.Text = $"Could not open your browser. Visit {ReleaseChecker.Releases}";
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or NotSupportedException)
            {
                message.Text = $"{ex.Message}\nVisit {ReleaseChecker.Releases}";
            }
        }
        close.Click += (_, _) => dialog.Close();
        dialog.Closed += (_, _) => lifetime.Cancel();
        releases.Click += async (_, _) => await OpenAsync(ReleaseChecker.Releases);
        var closed = dialog.ShowDialog(this);
        if (refresh) await Model.CheckForUpdatesAsync();
        if (!closed.IsCompleted && Model.Update is { } result)
        {
            message.Text = result.Message;
            if (result.Download is { } link)
            {
                download.IsVisible = true;
                download.Click += async (_, _) => await OpenAsync(link);
            }
            if (result.Latest is { } latest)
            {
                history.IsVisible = true;
                var loading = new TextBlock { Text = "Loading earlier release notes…" };
                notes.Children.Add(NoteBlock(latest));
                notes.Children.Add(loading);
                try
                {
                    var changes = await ReleaseChecker.HistoryAsync(latest, lifetime.Token);
                    if (closed.IsCompleted) return;
                    notes.Children.Remove(loading);
                    foreach (var note in changes.Notes.Skip(1)) notes.Children.Add(NoteBlock(note));
                    if (!changes.Complete)
                        notes.Children.Add(new TextBlock
                        {
                            Text = "Some notes could not be loaded. Select View releases for the full history.",
                            TextWrapping = TextWrapping.Wrap
                        });
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
            }
        }
        await closed;
    }

    private static StackPanel NoteBlock(ReleaseNote note) => new()
    {
        Spacing = 6,
        Children =
        {
            new TextBlock { Text = $"Reprise {note.Version}", FontSize = 17, FontWeight = FontWeight.SemiBold },
            new SelectableTextBlock { Text = note.Text, TextWrapping = TextWrapping.Wrap }
        }
    };
}
