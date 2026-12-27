using System.Runtime.InteropServices;
using Reprise.Core;

namespace Reprise.Desktop;

/// <summary>Linux system PulseAudio client. The default server and sink follow desktop settings.</summary>
internal sealed class PulseAudioOutput : IPcmOutput
{
    private nint stream;

    public PulseAudioOutput(PreviewAudio audio)
    {
        // pulse/sample.h and pulse/def.h: PA_SAMPLE_S16LE and PA_STREAM_PLAYBACK.
        const int signed16LittleEndian = 3;
        const int playback = 1;
        var format = new SampleSpec(signed16LittleEndian, checked((uint)audio.Rate), checked((byte)audio.Channels));
        // pa_buffer_attr uses bytes, with UINT32_MAX selecting the server default.
        // Request 50 ms of audio rather than the default multi-second playback queue.
        uint targetBytes = checked((uint)(audio.Rate / 20 * audio.FrameBytes));
        var buffer = new BufferAttributes(uint.MaxValue, targetBytes, uint.MaxValue, uint.MaxValue, uint.MaxValue);
        try
        {
            stream = pa_simple_new(0, "Reprise", playback, 0, "Audio preview", in format, 0, in buffer, out int error);
            if (stream == 0) throw Failure("connect to the audio server", error);
        }
        catch (DllNotFoundException ex)
        {
            throw new InvalidOperationException(
                "Install the PulseAudio client libraries (libpulse0 on Ubuntu), including libpulse-simple.so.0.", ex);
        }
    }

    public void Write(byte[] buffer, int count)
    {
        if (pa_simple_write(stream, buffer, (nuint)count, out int error) < 0)
            throw Failure("play audio", error);
    }

    public void Drain()
    {
        if (pa_simple_drain(stream, out int error) < 0)
            throw Failure("finish playback", error);
    }

    public void Dispose()
    {
        if (stream == 0) return;
        pa_simple_free(stream);
        stream = 0;
    }

    private static IOException Failure(string operation, int error) =>
        new($"Could not {operation} ({Marshal.PtrToStringUTF8(pa_strerror(error))}). Check PulseAudio or PipeWire's PulseAudio service.");

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SampleSpec(int Format, uint Rate, byte Channels);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct BufferAttributes(uint MaxLength, uint TargetLength, uint PreBuffer,
        uint MinimumRequest, uint FragmentSize);

    private const string Library = "libpulse-simple.so.0";

    [DllImport(Library)]
    private static extern nint pa_simple_new(nint server, string name, int direction, nint device,
        string streamName, in SampleSpec format, nint channelMap, in BufferAttributes buffer, out int error);

    [DllImport(Library)]
    private static extern int pa_simple_write(nint stream, [In] byte[] data, nuint bytes, out int error);

    [DllImport(Library)]
    private static extern int pa_simple_drain(nint stream, out int error);

    [DllImport(Library)]
    private static extern void pa_simple_free(nint stream);

    [DllImport("libpulse.so.0")]
    private static extern nint pa_strerror(int error);
}
