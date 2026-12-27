using Reprise.Core;
#if !LINUX_DESKTOP
using NAudio.Wave;
#endif

namespace Reprise.Desktop;

#if LINUX_DESKTOP
internal sealed class Player(PreviewAudio audio) : BufferedPlayer(audio, () => new PulseAudioOutput(audio));
#else
internal sealed class Player(PreviewAudio audio) : IWaveProvider, IDisposable
{
    private WaveOutEvent? device;
    public PreviewCursor Cursor { get; } = new(audio);
    public WaveFormat WaveFormat { get; } = new(audio.Rate, 16, audio.Channels);
    public bool Playing => device?.PlaybackState == PlaybackState.Playing;
    private volatile float gain = 0.7f;
    public int Read(byte[] buffer, int offset, int count)
    {
        int read = Cursor.Read(buffer.AsSpan(offset, count));
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(buffer.AsSpan(offset, read));
        float scale = gain;
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)(samples[i] * scale);
        return read;
    }

    public void Play(double volume)
    {
        if (device == null)
        {
            var output = new WaveOutEvent { DesiredLatency = 85, NumberOfBuffers = 3 };
            try
            {
                output.Init(this);
                device = output;
            }
            catch
            {
                output.Dispose();
                throw;
            }
        }
        if (Cursor.Position == audio.Frames)
            Cursor.Seek(0);
        SetVolume(volume);
        device.Play();
    }

    public void SetVolume(double volume)
    {
        gain = (float)Math.Clamp(volume / 100, 0, 1);
    }

    public void Pause() => device?.Pause();
    public void Dispose() => device?.Dispose();
}
#endif
