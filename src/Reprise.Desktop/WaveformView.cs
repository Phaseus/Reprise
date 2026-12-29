using System.Runtime.InteropServices;
using Reprise.Core;

namespace Reprise.Desktop;

/// <summary>Visible interval of the waveform, in absolute sample frames. End is exclusive.</summary>
internal readonly record struct WaveformView(int Total, int Start, int Length)
{
    public int End => Start + Length;
    public bool Zoomed => Length > 0 && Length < Total;
    public bool Contains(int frame) => frame >= Start && frame <= End;
    public double Fraction(int frame) => (frame - Start) / (double)Length;
    public int Frame(double fraction) => Start + (int)Math.Round(Math.Clamp(fraction, 0, 1) * Length);
    public WaveformView At(int start) => this with { Start = Math.Clamp(start, 0, Total - Length) };

    public WaveformView Zoom(double steps, double anchor, int sampleRate)
    {
        if (Total == 0 || !double.IsFinite(steps) || !double.IsFinite(anchor)) return this;
        anchor = Math.Clamp(anchor, 0, 1);
        int minimum = Math.Min(Total, Math.Max(1, sampleRate / 50)); // 20 ms
        int length = (int)Math.Clamp(Math.Round(Length * Math.Pow(2, -steps)), minimum, Total);
        int start = Start + (int)Math.Round((Length - length) * anchor);
        return new WaveformView(Total, Math.Clamp(start, 0, Total - length), length);
    }

    public WaveformView Reveal(int frame) => Contains(frame) ? this : At(frame - Length / 2);

    // At high zoom the overview bins are too coarse. Read only the visible PCM,
    // bounded to at most two overview windows per column. Include both channels.
    public float[] Bars(PreviewAudio audio, int columns)
    {
        columns = Math.Min(columns, Length);
        var bars = new float[columns];
        ReadOnlySpan<short> samples = MemoryMarshal.Cast<byte, short>(audio.Pcm);
        var overview = audio.Envelope;
        bool detail = (long)Length * overview.Length <= 2L * columns * Total;
        for (int i = 0; i < columns; i++)
        {
            int first = Start + (int)((long)i * Length / columns);
            int last = Start + (int)((long)(i + 1) * Length / columns);
            if (detail)
            {
                long energy = 0;
                var block = samples.Slice(first * audio.Channels, (last - first) * audio.Channels);
                foreach (int sample in block) energy += sample * sample;
                bars[i] = (float)Math.Sqrt((double)energy / block.Length) / 32768f;
            }
            else
            {
                int from = (int)((long)first * overview.Length / Total);
                int to = (int)((long)last * overview.Length / Total);
                float peak = 0;
                for (int j = from; j < to; j++) peak = Math.Max(peak, overview[j]);
                bars[i] = (peak + overview[(from + to) / 2]) * .5f;
            }
        }
        return bars;
    }
}
