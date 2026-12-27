using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Reprise.Core;

namespace Reprise.Desktop;

public sealed class GameDialog : Window
{
    private readonly StackPanel fields = new() { Spacing = 8 };
    private readonly TextBlock error = new() { Foreground = Brush.Parse("#FFA8AC"), TextWrapping = TextWrapping.Wrap };

    public GameDialog(GameSettings? game, GameSettings[]? saved = null)
    {
        Title = game == null ? "Add game" : "Game settings";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 610;
        Height = 710;
        MinWidth = 480;
        MinHeight = 500;
        var page = new Grid { RowDefinitions = new("Auto,*,Auto"), Margin = new(26, 20) };
        page.Children.Add(new TextBlock { Text = Title, FontWeight = FontWeight.Bold, FontSize = 23, Margin = new(0, 0, 0, 12) });
        var scroller = new ScrollViewer { Content = fields };
        Grid.SetRow(scroller, 1);
        page.Children.Add(scroller);
        var picker = new ComboBox { PlaceholderText = "Choose a game profile", HorizontalAlignment = HorizontalAlignment.Stretch };
        fields.Children.Add(picker);
        var name = Field("Game name", game?.Name, "Enter the name of your game");
        var assets = Field("Extracted game audio", game?.Assets, "Folder containing banks and media", "folder",
            () => AppFolders.Extracted(Value(name)));
        var profile = Field("Title and loop profile   ·   Optional", game?.Profile, "JSON profile, or leave blank for WEM IDs", "json",
            () => Directory.CreateDirectory(AppFolders.Config).FullName);
        var editProfile = new Button { Content = "Config Editor", Classes = { "active" } };
        fields.Children.Add(editProfile);
        var output = Field("Mod output root   ·   Clear to restore the default",
            string.IsNullOrWhiteSpace(game?.Output) ? AppFolders.Output : game.Output, AppFolders.Output, "folder",
            () => Directory.CreateDirectory(AppFolders.Output).FullName);
        var discover = new Button { Content = "Find installed tools" };
        var installFf = new Button { Content = "Install FFmpeg" };
        var installVg = new Button { Content = "Install vgmstream" };
        var installWem = new Button { Content = "Install wav2wem" };
        var launcher = new Button { Content = "Get Wwise" };
        var buttons = new WrapPanel();
        foreach (var button in new[] { discover, installFf, installVg, installWem, launcher })
        {
            button.Margin = new Thickness(0, 5, 5, 0);
            button.Padding = new Thickness(9, 7);
            buttons.Children.Add(button);
        }
        fields.Children.Add(buttons);
        var note = new TextBlock { Classes = { "hint" }, TextWrapping = TextWrapping.Wrap };
        fields.Children.Add(note);
        string decoderKind = OperatingSystem.IsLinux() ? "executable" : "exe";
        var ffmpeg = Field("FFmpeg", game?.Ffmpeg, "For replacement preview and conversion", decoderKind,
            () => AppFolders.FirstFolder(Path.Combine(AppFolders.Root, "Tools", "FFmpeg", "bin"), Path.Combine(AppFolders.Root, "Tools")));
        var vgm = Field("vgmstream-cli", game?.Vgmstream, "For original Vorbis WEM playback", decoderKind,
            () => AppFolders.FirstFolder(Path.Combine(AppFolders.Root, "Tools", "vgmstream"), Path.Combine(AppFolders.Root, "Tools")));
        if (OperatingSystem.IsLinux())
            fields.Children.Add(new TextBlock
            {
                Classes = { "hint" }, TextWrapping = TextWrapping.Wrap,
                Text = "Native WEM export (experimental) uses FFmpeg with libvorbis. " +
                    "Supports mono or stereo at 44.1 or 48 kHz. In-game playback is unverified."
            });
        int firstEncoderField = fields.Children.Count;
        fields.Children.Add(new TextBlock { Text = "WEM encoder", FontSize = 13 });
        var encoder = new ComboBox
        {
            ItemsSource = new[] { "Automatic", "wav2wem (experimental)", "Wwise Authoring (advanced)" },
            SelectedIndex = game?.Encoder switch { WemEncoder.Wav2Wem => 1, WemEncoder.WwiseConsole => 2, _ => 0 },
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        fields.Children.Add(encoder);
        var encoderHint = new TextBlock { Classes = { "hint" }, TextWrapping = TextWrapping.Wrap,
            IsVisible = OperatingSystem.IsWindows() };
        fields.Children.Add(encoderHint);
        var wav2wem = Field("wav2wem", game?.Wav2Wem, "Browse to wav2wem.exe", "exe",
            () => AppFolders.FirstFolder(Path.Combine(AppFolders.Root, "Tools", "wav2wem"), Path.Combine(AppFolders.Root, "Tools")));
        var console = Field("WwiseConsole (advanced)", game?.Console, "Optional Wwise Authoring installation", "exe",
            () => AppFolders.FirstFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Audiokinetic")));
        if (!OperatingSystem.IsWindows())
            foreach (var field in fields.Children.Skip(firstEncoderField)) field.IsVisible = false;
        WemEncoder? Choice() => encoder.SelectedIndex switch { 1 => WemEncoder.Wav2Wem, 2 => WemEncoder.WwiseConsole, _ => null };
        void RefreshEncoder()
        {
            var selected = Choice() ?? SetupDiscovery.DefaultEncoder(Value(wav2wem), Value(console));
            bool authoring = selected == WemEncoder.WwiseConsole;
            installWem.IsVisible = OperatingSystem.IsWindows() && !File.Exists(Value(wav2wem));
            launcher.IsVisible = OperatingSystem.IsWindows() && authoring && !File.Exists(Value(console));
            encoderHint.Text = authoring ? "Export uses WwiseConsole from Wwise Authoring."
                : File.Exists(Value(wav2wem)) ? "Export uses wav2wem. In-game compatibility is experimental."
                : "Choose Install wav2wem, browse to wav2wem.exe or select Wwise Authoring.";
        }
        encoder.SelectionChanged += (_, _) => RefreshEncoder();
        wav2wem.TextChanged += (_, _) => RefreshEncoder();
        console.TextChanged += (_, _) => RefreshEncoder();
        RefreshEncoder();
        var save = new Button { Content = "Save and scan", Classes = { "primary" } };
        var cancel = new Button { Content = "Cancel" };
        CancellationTokenSource? download = null;
        cancel.Click += (_, _) =>
        {
            if (download != null) download.Cancel();
            else Close(null);
        };
        Closing += (_, e) =>
        {
            if (download == null) return;
            e.Cancel = true;
            download.Cancel();
        };
        var footer = new StackPanel { Spacing = 8, Margin = new(0, 8, 0, 0) };
        footer.Children.Add(error);
        footer.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } });
        Grid.SetRow(footer, 2);
        page.Children.Add(footer);
        Content = page;
        var options = new List<ProfileOption>();
        bool updating = false;
        picker.SelectionChanged += (_, _) =>
        {
            if (updating || picker.SelectedIndex < 0) return;
            if (picker.SelectedIndex == 0) { profile.Text = ""; return; }
            var choice = options[picker.SelectedIndex - 1];
            name.Text = choice.Game;
            profile.Text = choice.Path;
        };
        profile.TextChanged += (_, _) =>
        {
            updating = true;
            int index = options.FindIndex(p => p.Path.Equals(Value(profile), StringComparison.OrdinalIgnoreCase));
            picker.SelectedIndex = Value(profile) == "" ? 0 : index < 0 ? -1 : index + 1;
            updating = false;
        };
        async Task Detect()
        {
            var found = await Task.Run(DependencySetup.Discover);
            void Fill(TextBox box, string? path, Func<GameSettings, string> previous)
            {
                if (Value(box).Length == 0)
                    box.Text = (saved ?? []).Select(previous).FirstOrDefault(DependencySetup.IsDecoderExecutable) ?? path;
            }
            Fill(ffmpeg, found.Ffmpeg, g => g.Ffmpeg);
            Fill(vgm, found.Vgmstream, g => g.Vgmstream);
            installFf.IsVisible = !DependencySetup.IsDecoderExecutable(Value(ffmpeg));
            installVg.IsVisible = !DependencySetup.IsDecoderExecutable(Value(vgm));
            if (OperatingSystem.IsLinux())
            {
                note.Text = "Install missing tools or browse to trusted Linux executables.";
                return;
            }
            if (!File.Exists(Value(wav2wem)))
                wav2wem.Text = (saved ?? []).Select(g => g.Wav2Wem).FirstOrDefault(File.Exists) ?? found.Wav2Wem;
            if (!File.Exists(Value(console)))
                console.Text = (saved ?? []).Select(g => g.Console).FirstOrDefault(SetupDiscovery.IsAuthoringInstall)
                    ?? (SetupDiscovery.IsAuthoringInstall(found.Console) ? found.Console : "");
            RefreshEncoder();
            note.Text = "Review detected paths before saving. Browse to override them.";
        }
        async Task RunSetup(Func<Task> action)
        {
            editProfile.IsEnabled = buttons.IsEnabled = save.IsEnabled = cancel.IsEnabled = false;
            error.Text = "";
            try { await action(); }
            catch (Exception ex) { error.Text = ex.Message; note.Text = "Check paths or choose Browse to configure manually."; }
            finally { editProfile.IsEnabled = buttons.IsEnabled = save.IsEnabled = cancel.IsEnabled = true; }
        }
        async Task RefreshProfiles()
        {
            var catalog = await Task.Run(() => SetupDiscovery.Presets(AppFolders.Root));
            options = catalog.Profiles;
            updating = true;
            picker.ItemsSource = new[] { "Generic • No profile" }.Concat(options.Select(p =>
                $"{p.Game}   ·   {Path.GetFileName(p.Path)}")).ToArray();
            int index = options.FindIndex(p => p.Path.Equals(Value(profile), StringComparison.OrdinalIgnoreCase));
            picker.SelectedIndex = Value(profile) == "" ? 0 : index < 0 ? -1 : index + 1;
            updating = false;
            if (catalog.Errors.Count > 0) error.Text = $"Skipped {catalog.Errors.Count} invalid profile(s). {catalog.Errors[0]}";
        }
        editProfile.Click += async (_, _) => await RunSetup(async () =>
        {
            var editor = new ProfileEditor(Value(name), Value(profile));
            if (await editor.ShowDialogAsync(this) is not { } savedProfile) return;
            name.Text = savedProfile.Game;
            profile.Text = savedProfile.Path;
            await RefreshProfiles();
            note.Text = "Profile saved. Choose Save and scan to apply it.";
        });
        Opened += async (_, _) => await RunSetup(async () =>
        {
            await RefreshProfiles();
            await Detect();
        });
        discover.Click += async (_, _) => await RunSetup(Detect);
        async Task<bool> ConfirmInstall(string message)
        {
            var confirm = new Window { Title = "Install dependency", Width = 448, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
            var yes = new Button { Content = "Install", Classes = { "primary" } };
            var no = new Button { Content = "Cancel" };
            yes.Click += (_, _) => confirm.Close(true);
            no.Click += (_, _) => confirm.Close(false);
            confirm.Content = new StackPanel { Margin = new Thickness(24), Spacing = 20, Children = {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { no, yes } } } };
            return await confirm.ShowDialog<bool>(this);
        }
        async Task Download(TextBox box, string label, Func<IProgress<int>, CancellationToken, Task<string>> install)
        {
            using var source = new CancellationTokenSource();
            download = source;
            cancel.Content = "Cancel download";
            cancel.IsEnabled = true;
            fields.IsEnabled = false;
            note.Text = $"Downloading and verifying {label}…";
            var progress = new Progress<int>(percent =>
            {
                if (download == source)
                    note.Text = percent == 100 ? $"Verifying and extracting {label}…" : $"Downloading {label}… {percent}%";
            });
            try
            {
                box.Text = await Task.Run(() => install(progress, source.Token));
                download = null;
                if (OperatingSystem.IsWindows()) RefreshEncoder();
                else await Detect();
                note.Text = $"{label} installed and verified. Choose Save and scan to keep the path.";
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                note.Text = "Download cancelled. No tool was installed.";
            }
            finally
            {
                download = null;
                fields.IsEnabled = true;
                cancel.Content = "Cancel";
            }
        }
        async Task Install(bool isFfmpeg)
        {
            if (OperatingSystem.IsLinux())
            {
                var tool = isFfmpeg ? LinuxDecoderInstaller.Ffmpeg : LinuxDecoderInstaller.Vgmstream;
                if (!await ConfirmInstall($"Download {tool.Name} {tool.Version} ({tool.DownloadBytes / 1048576d:F1} MiB) " +
                    $"from github.com/{tool.Repository}? Reprise checks SHA-256 before saving {tool.RelativePath} " +
                    "beside the app. Existing files are preserved.")) return;
                await Download(isFfmpeg ? ffmpeg : vgm, tool.Name,
                    (progress, token) => tool.InstallAsync(AppFolders.Root, progress, token));
                return;
            }
            string id = isFfmpeg ? "Gyan.FFmpeg" : "vgmstream.vgmstream";
            if (!await ConfirmInstall($"Install {id} for this user through Windows Package Manager? Existing installations will not be upgraded.")) return;
            note.Text = $"Installing {id} through WinGet…";
            await DependencySetup.InstallAsync(isFfmpeg);
            await Detect();
            if (!File.Exists(Value(isFfmpeg ? ffmpeg : vgm)))
                note.Text = "Installed. Rescan after restarting Reprise or browse to the executable.";
        }
        installFf.Click += async (_, _) => await RunSetup(() => Install(true));
        installVg.Click += async (_, _) => await RunSetup(() => Install(false));
        installWem.Click += async (_, _) => await RunSetup(async () =>
        {
            if (!await ConfirmInstall($"Download wav2wem {Wav2WemInstaller.Version} (4.8 MiB, GPLv2) from github.com/pas2k/wav2wem? " +
                "Reprise checks the SHA-256 before saving Tools/wav2wem/wav2wem.exe. Existing files are preserved.")) return;
            await Download(wav2wem, "wav2wem", (_, token) => Wav2WemInstaller.InstallAsync(AppFolders.Root, token));
        });
        launcher.Click += async (_, _) => await RunSetup(() =>
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.audiokinetic.com/en/download/") { UseShellExecute = true });
            return Task.CompletedTask;
        });
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            try
            {
                string outputPath = Value(output);
                if (outputPath.Equals(AppFolders.Output, StringComparison.OrdinalIgnoreCase)) outputPath = "";
                var result = new GameSettings(Value(name), Value(assets), Value(profile), outputPath,
                    Value(ffmpeg), Value(vgm), Value(console), Value(wav2wem), Choice());
                await Task.Run(() =>
                {
                    if (result.Name.Length == 0 || !Directory.Exists(result.Assets))
                        throw new InvalidDataException("Enter a game name and an existing extracted audio folder.");
                    GameFolders.Output(AppFolders.Root, result.Output, result.Name);
                    if (result.Output.Length > 0 && !Directory.Exists(result.Output))
                        throw new InvalidDataException("Choose an existing output folder.");
                    foreach (string tool in new[] { result.Ffmpeg, result.Vgmstream })
                        if (tool.Length != 0 && !DependencySetup.IsDecoderExecutable(tool))
                            throw new InvalidDataException("Choose executable FFmpeg and vgmstream files or leave them blank.");
                    string encoderPath = result.PathFor(result.SelectedEncoder);
                    if (OperatingSystem.IsWindows() && encoderPath.Length != 0 &&
                        (!File.Exists(encoderPath) || !encoderPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("Choose an existing encoder executable or leave it blank.");
                    result.ReadProfile();
                });
                Close(result);
            }
            catch (Exception ex) { error.Text = ex.Message; }
            finally { save.IsEnabled = true; }
        };
    }

    private static string Value(TextBox box) => box.Text?.Trim().Trim('"') ?? "";

    private TextBox Field(string label, string? value, string hint, string? kind = null, Func<string>? defaultFolder = null)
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
                    string current = Value(box);
                    string BrowseFolder()
                    {
                        if (kind != "json")
                        {
                            if (Directory.Exists(current)) return current;
                            if (File.Exists(current)) return Path.GetDirectoryName(Path.GetFullPath(current))!;
                        }
                        return defaultFolder?.Invoke() ?? AppFolders.Root;
                    }
                    var start = await StorageProvider.TryGetFolderFromPathAsync(BrowseFolder());
                    IStorageItem? selected = kind == "folder"
                        ? (await StorageProvider.OpenFolderPickerAsync(new() { Title = label, SuggestedStartLocation = start })).FirstOrDefault()
                        : (await StorageProvider.OpenFilePickerAsync(new() { Title = label, SuggestedStartLocation = start,
                            FileTypeFilter = kind == "executable" ? null : [new(kind) { Patterns = ["*." + kind] }] })).FirstOrDefault();
                    if (selected?.TryGetLocalPath() is string path) box.Text = path;
                }
                catch (Exception ex) { error.Text = ex.Message; }
            };
        }
        fields.Children.Add(line);
        return box;
    }
}
