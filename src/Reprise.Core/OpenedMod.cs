namespace Reprise.Core;

/// <summary>Owns temporary audio sources for editing until the workspace closes.</summary>
public sealed class OpenedMod : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("Reprise-Edit-");
    public IReadOnlyList<SongEdit> Songs { get; private set; } = [];
    private readonly Dictionary<uint, (int Rate, int Frames)> formats = [];
    public IReadOnlyDictionary<uint, (int Rate, int Frames)> Formats => formats;
    public bool Recovered { get; private set; }

    private OpenedMod() { }

    public static Task<OpenedMod> OpenAsync(ModSettings settings, string path, IReadOnlyList<LibraryTrack> tracks,
        CancellationToken token) => OpenAsync(settings, path, tracks, token, OmegaStrikersPackage.OriginalSha256);

    internal static async Task<OpenedMod> OpenAsync(ModSettings settings, string path, IReadOnlyList<LibraryTrack> tracks,
        CancellationToken token, string referenceHash)
    {
        var mod = new OpenedMod();
        try
        {
            var library = tracks.Where(t => t.CanPackage && t.BankPath == settings.Bank).ToDictionary(t => t.Id);
            bool pak = path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase);
            string project = pak ? Path.ChangeExtension(path, ".reprise") : path;
            if (pak && !File.Exists(project))
            {
                mod.Recovered = true;
                using var session = await MusicReconciler.OpenAsync(settings.Bank, [path], referenceHash, token, importing: true);
                var remaining = session.Options.ToDictionary(o => o.Id);
                var recovered = new List<SongEdit>();
                foreach (var track in library.Values.OrderByDescending(t => t.IntroId.HasValue))
                {
                    if (!remaining.Remove(track.Id, out var option)) continue;
                    string? intro = null;
                    if (track.IntroId is uint id && remaining.Remove(id))
                        intro = session.MediaPath(id);
                    if (option.LinkedId != null && (intro == null || option.LinkedId != track.IntroId))
                        throw new InvalidDataException($"Choose the matching intro profile for {track.Title}.");
                    string output = Path.Combine(mod.directory.FullName, $"{track.Id}.wav");
                    var (split, end) = await ModBatch.DecodeAsync(settings, session.MediaPath(track.Id), intro, output, token);
                    LoopRegion[] loops = intro != null || option.ReturnFrame != null
                        ? [new LoopRegion("Recovered", intro != null ? split : checked((int)option.ReturnFrame!.Value),
                            end, RepeatMode.Continuous) { RepeatFromStart = option.LinkedId != null }]
                        : [];
                    recovered.Add(new(track.Id, intro == null ? null : track.IntroId, output, loops.Length, loops, option.LinkedId != null, default));
                }
                if (remaining.Count > 0) throw new InvalidDataException($"Unknown music ID {remaining.Keys.First()} in this game.");
                ModProject.ValidateSet(recovered);
                mod.Songs = recovered;
            }
            else
            {
                if (await ModProject.HashAsync(settings.Bank, token) != referenceHash)
                    throw new InvalidDataException("Choose the supported original mus.bnk.");
                string? hash = pak ? await ModProject.HashAsync(path, token) : null;
                mod.Songs = await ModProject.ReadAsync(project, referenceHash, hash, mod.directory.FullName, token);
            }
            foreach (var edit in mod.Songs)
            {
                if (!library.TryGetValue(edit.Id, out var track) || edit.IntroId != null && track.IntroId != edit.IntroId)
                    throw new InvalidDataException($"Select the matching game profile for WEM {edit.Id}.");
                var clip = await PreviewAudio.LoadAsync(edit.AudioPath, settings.Ffmpeg, settings.Vgmstream, token);
                mod.formats.Add(edit.Id, (clip.Rate, clip.Frames));
                foreach (var loop in edit.Loops) loop.Validate(clip.Frames);
            }
            return mod;
        }
        catch
        {
            mod.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (directory.Exists) directory.Delete(true);
    }
}
