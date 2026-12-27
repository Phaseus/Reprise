using System.Runtime.InteropServices;
using Reprise.Core;

namespace Reprise.Desktop;

internal interface IPcmOutput : IDisposable
{
    void Write(byte[] buffer, int count);
    void Drain();
}

/// <summary>Runs blocking PCM output on a worker. Only that worker owns the device.</summary>
internal class BufferedPlayer(PreviewAudio audio, Func<IPcmOutput> open) : IDisposable
{
    private readonly Lock gate = new();
    private int generation;
    private bool disposed;
    private volatile float gain;
    private volatile bool playing;

    public PreviewCursor Cursor { get; } = new(audio);
    public bool Playing => playing;
    public event Action<string?>? Stopped;
    internal Task Completion { get; private set; } = Task.CompletedTask;

    public void SetVolume(double volume) => gain = (float)Math.Clamp(volume / 100, 0, 1);

    public void Play(double volume)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            SetVolume(volume);
            if (playing) return;
            if (Cursor.Position == audio.Frames) Cursor.Seek(0);
            playing = true;
            Completion = PlayAsync(++generation, Completion);
        }
    }

    public void Pause()
    {
        lock (gate)
        {
            playing = false;
            generation++;
        }
    }

    private async Task PlayAsync(int session, Task previous)
    {
        // Rapid pause/resume must not open overlapping streams. Resume on the UI
        // context to notify the workspace even if opening the device failed immediately.
        await previous;
        string? error = null;
        try
        {
            await Task.Run(() => Pump(session));
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        lock (gate)
        {
            if (session != generation) return;
            playing = false;
        }
        Stopped?.Invoke(error);
    }

    private void Pump(int session)
    {
        lock (gate)
            if (session != generation) return;

        using var output = open();
        // Ten milliseconds of complete interleaved PCM16 frames per write.
        var buffer = new byte[audio.Rate / 100 * audio.FrameBytes];
        while (true)
        {
            int count;
            lock (gate)
            {
                if (disposed) return;
                if (session != generation) break;
                count = Cursor.Read(buffer);
            }
            if (count == 0) break;
            float scale = gain;
            var samples = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, count));
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (short)(samples[i] * scale);
            output.Write(buffer, count);
        }
        // Finish queued frames on pause or EOF so resuming doesn't skip samples.
        output.Drain();
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            playing = false;
            generation++;
        }
    }
}
