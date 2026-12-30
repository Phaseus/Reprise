using System.Security.Cryptography;

namespace Reprise.Core;

public sealed record ModSettings(string Bank, string Assets, string Ffmpeg, string EncoderPath, string Vgmstream,
    WemEncoder Encoder = WemEncoder.Wav2Wem)
{
    public ModMetadata? Metadata { get; init; }
    public bool IncludePakMetadata { get; init; } = true;
}

public static class ModBatch
{
    /// <summary>Returns the path to the newly saved private project.</summary>
    public static Task<string> ExportAsync(ModSettings settings, IReadOnlyList<SongEdit> songs, string package,
        IProgress<string>? progress, CancellationToken token, PakOverwrite? overwrite = null) =>
        ExportAsync(settings, songs, package, progress, token, OmegaStrikersPackage.OriginalSha256,
            new AudioConversionTools(settings.Ffmpeg, settings.EncoderPath, settings.Encoder), overwrite);

    internal static async Task<string> ExportAsync(ModSettings settings, IReadOnlyList<SongEdit> songs, string package,
        IProgress<string>? progress, CancellationToken token, string referenceHash, IAudioConversionTools tools,
        PakOverwrite? overwrite = null)
    {
        ModProject.ValidateSet(songs);
        settings.Metadata?.Validate();
        var details = settings.IncludePakMetadata ? settings.Metadata : null;
        string output = Path.GetFullPath(package);
        OmegaStrikersPackage.CheckDestination(output, "", overwrite);
        string project = ProjectDestination(output, overwrite != null, token);
        await using var original = File.OpenRead(settings.Bank);
        if (Convert.ToHexString(await SHA256.HashDataAsync(original, token)) != referenceHash)
            throw new InvalidDataException("The selected game needs the supported original mus.bnk.");
        var bank = SoundBankInspector.InspectFile(original.Name, token, true);
        if (bank.HasErrors || bank.Music == null) throw new InvalidDataException("Invalid original music bank.");

        var work = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(output)!, $".reprise-{Guid.NewGuid():N}.tmp"));
        try
        {
            var snapshots = new List<SongEdit>();
            var packages = new List<string>();
            foreach (var song in songs)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"Converting {packages.Count + 1} of {songs.Count}   ·   WEM {song.Id}");
                try
                {
                    string stem = Path.Combine(work.FullName, song.Id.ToString());
                    var snapshot = await SnapshotAsync(settings, song, stem, token);
                    string source = snapshot.AudioPath;
                    var info = ReplacementAudioInspector.InspectFile(source, token).Metadata ??
                        throw new InvalidDataException("Invalid replacement audio.");
                    foreach (var loop in song.Loops) loop.Validate(checked((int)info.SampleCount));
                    var selected = song.Selected;
                    if (selected == null && song.IntroId == null && IntroPlaylist.Supports(bank, song.Id))
                    {
                        var route = bank.Music.Routes.Single(r => r.SourceId == song.Id);
                        if (bank.Music.Tracks.Single(t => t.Id == route.TrackId).Automations.Count > 0)
                            selected = new("Full track", 0, checked((int)info.SampleCount), RepeatMode.Continuous);
                    }
                    bool full = song.IntroId != null && (selected == null ? song.RepeatFull : selected.ReturnFrame == 0);
                    var request = new ConversionRequest(settings.Bank, song.Id, source, stem, settings.Ffmpeg,
                        settings.EncoderPath, song.IntroId, full, settings.Assets, selected, song.Fades, settings.Encoder,
                        song.VolumeMatch);
                    var converted = await ReplacementConverter.ConvertAsync(request, tools, token);
                    string part = stem + ".pak";
                    await OmegaStrikersPackage.CreateAsync(stem, settings.Bank, part, referenceHash, token, converted,
                        songs.Count == 1 ? details : null);
                    packages.Add(part);
                    snapshots.Add(snapshot);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new InvalidDataException($"WEM {song.Id} — {ex.Message}", ex);
                }
            }
            progress?.Report("Verifying combined bank and project…");
            string staged = packages[0];
            if (packages.Count > 1)
            {
                staged = Path.Combine(work.FullName, "combined.pak");
                using var session = await MusicReconciler.OpenAsync(settings.Bank, packages, referenceHash, token);
                // Full-song repeat links the intro and theme. Select both from the same package.
                var choices = session.Options.ToDictionary(option => option.Id, option => option.Package);
                await session.WriteAsync(staged, choices, token, metadata: details);
            }
            string hash = await ModProject.HashAsync(staged, token);
            string saved = Path.Combine(work.FullName, "edit.reprise");
            await ModProject.WriteAsync(saved, referenceHash, hash, snapshots, token, settings.Metadata);
            await ModProject.ReadAsync(saved, referenceHash, hash, null, token);
            token.ThrowIfCancellationRequested();
            // An overwrite applies only to the Pak. Preserve all earlier editable sources.
            overwrite?.Check(output);
            GameFolders.CreateOutputDirectory(Path.GetDirectoryName(project)!);
            SoundBankWriter.CheckNewDestination(project);
            File.Move(saved, project, false);
            try { OmegaStrikersPackage.Publish(staged, output, overwrite); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Project saved at {project}. Could not publish the Pak. {ex.Message}", ex);
            }
            return project;
        }
        finally { work.Delete(true); }
    }

    private static string ProjectDestination(string package, bool replacing, CancellationToken token)
    {
        string original = ModProject.CompanionPath(package);
        string path = original;
        int number = 2;
        while (Path.Exists(path) || Path.Exists(Path.Combine(Path.GetDirectoryName(package)!, Path.GetFileName(path))))
        {
            token.ThrowIfCancellationRequested();
            if (!replacing) throw new IOException("A project with this name exists. Choose another name.");
            path = Path.Combine(Path.GetDirectoryName(original)!, $"{Path.GetFileNameWithoutExtension(original)} ({number++}).reprise");
        }
        return path;
    }

    internal static async Task<SongEdit> SnapshotAsync(ModSettings settings, SongEdit song, string stem,
        CancellationToken token)
    {
        string source;
        if (song.OriginalIntroPath != null || song.AudioPath.EndsWith(".wem", StringComparison.OrdinalIgnoreCase))
        {
            source = stem + ".wav";
            await DecodeAsync(settings, song.AudioPath, song.OriginalIntroPath, source, token);
        }
        else
        {
            source = stem + Path.GetExtension(song.AudioPath);
            await using var input = File.OpenRead(song.AudioPath);
            await using var snapshot = new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(snapshot, token);
        }
        return song with { AudioPath = source, OriginalIntroPath = null };
    }

    internal static async Task<(int Split, int End)> DecodeAsync(ModSettings settings, string main,
        string? intro, string output, CancellationToken token)
    {
        Task<PreviewAudio> Load(string path) => PreviewAudio.LoadAsync(path, settings.Ffmpeg, settings.Vgmstream, token);
        var audio = await Load(main);
        var opening = intro == null ? null : await Load(intro);
        if (opening != null && (opening.Rate != audio.Rate || opening.Channels != audio.Channels))
            throw new InvalidDataException("The intro and theme have different audio formats.");
        int size = checked(audio.Pcm.Length + (opening?.Pcm.Length ?? 0));
        if (size > 192 * 1024 * 1024) throw new InvalidDataException("This song exceeds the preview size limit.");
        await using var wave = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        ConversionPcm.WriteHeader(wave, audio.Channels, audio.Rate, (uint)size);
        if (opening != null) await wave.WriteAsync(opening.Pcm, token);
        await wave.WriteAsync(audio.Pcm, token);
        return (opening?.Frames ?? 0, size / audio.FrameBytes);
    }
}
