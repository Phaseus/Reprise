using Reprise.Core;

namespace Reprise.Desktop;

/// <summary>One isolated preview at a time. Listening never selects a merge source.</summary>
internal sealed class ReconcilerPlayback(double initialVolume) : IDisposable
{
    private Player? player;
    private int rate;
    private double volume = initialVolume;

    public MusicOption? Source { get; private set; }
    public bool Playing => player?.Playing == true;
    public int Frames { get; private set; }
    public int Position => player?.Cursor.Position ?? 0;
    public double Volume
    {
        get => volume;
        set { volume = Math.Clamp(value, 0, 100); player?.SetVolume(volume); }
    }
    public string Time => $"{Clock(Position)} / {Clock(Frames)}";
    private string Clock(int frame)
    {
        int seconds = rate > 0 ? frame / rate : 0;
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    public void Load(MusicOption source, PreviewAudio audio, Action<string> reportError)
    {
        Stop();
        player = new Player(audio);
#if LINUX_DESKTOP
        player.Stopped += error =>
        {
            if (error != null) reportError($"Audio device unavailable. {error}");
        };
#endif
        Source = source;
        rate = audio.Rate;
        Frames = audio.Frames;
    }

    public void TogglePlay()
    {
        if (Playing) player!.Pause();
        else player?.Play(volume);
    }

    public void Seek(int frame) => player?.Cursor.Seek(frame);

    public void Stop()
    {
        player?.Dispose();
        player = null;
        Source = null;
        Frames = 0;
    }

    public void Dispose() => Stop();
}
