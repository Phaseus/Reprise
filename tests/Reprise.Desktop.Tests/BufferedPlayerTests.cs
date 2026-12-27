using System.Runtime.InteropServices;
using Reprise.Core;

namespace Reprise.Desktop.Tests;

public sealed class BufferedPlayerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private sealed class Output(Action? write = null) : IPcmOutput
    {
        public List<short> Samples { get; } = [];
        public bool Drained { get; private set; }
        public bool Disposed { get; private set; }

        public void Write(byte[] buffer, int count)
        {
            Samples.AddRange(MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, count)));
            write?.Invoke();
        }

        public void Drain() => Drained = true;
        public void Dispose() => Disposed = true;
    }

    private static PreviewAudio Audio(int channels, params short[] samples) =>
        new(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray(), 8000, channels, [], null);

    [Fact]
    public async Task StereoRepeatAndReplayUseOnlyValidFramesAndPreserveSource()
    {
        var audio = Audio(2, 20, -20, 40, -40, 60, -60);
        byte[] original = [.. audio.Pcm];
        var outputs = new Queue<Output>([new(), new()]);
        var (first, second) = (outputs.First(), outputs.Last());
        using var player = new BufferedPlayer(audio, outputs.Dequeue);
        player.Cursor.SetRegion(new("Loop", 1, 2, RepeatMode.RepeatOnce));
        player.Play(50);
        await player.Completion.WaitAsync(Timeout);
        Assert.False(player.Playing);
        Assert.True(first.Drained && first.Disposed);
        Assert.Equal<short>([10, -10, 20, -20, 20, -20, 30, -30], first.Samples);
        player.Play(100);
        await player.Completion.WaitAsync(Timeout);
        Assert.Equal<short>([20, -20, 40, -40, 40, -40, 60, -60], second.Samples);
        Assert.Equal(original, audio.Pcm);
    }

    [Fact]
    public async Task PauseSeekAndResumeSerializeStreamsEvenDuringBlockedWrite()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var first = new Output(() => { entered.TrySetResult(); release.Wait(Timeout); });
        var second = new Output();
        int opened = 0;
        using var player = new BufferedPlayer(Audio(1, Enumerable.Range(0, 200).Select(i => (short)i).ToArray()),
            () => ++opened == 1 ? first : second);
        player.Play(100);
        await entered.Task.WaitAsync(Timeout);
        player.Pause();
        Assert.False(player.Playing);
        Assert.Equal(80, player.Cursor.Position);
        player.Cursor.Seek(198);
        player.Play(100);
        Assert.Equal(1, opened);
        release.Set();
        await player.Completion.WaitAsync(Timeout);
        Assert.True(first.Drained && first.Disposed);
        Assert.Equal<short>([198, 199], second.Samples);
    }

    [Fact]
    public async Task FailedDeviceCanBeRetriedWithoutLosingTheCursor()
    {
        var output = new Output();
        int attempts = 0;
        using var player = new BufferedPlayer(Audio(1, 12, 34),
            () => ++attempts == 1 ? throw new IOException("No server") : output);
        List<string?> notices = [];
        player.Stopped += notices.Add;
        player.Play(100);
        await player.Completion.WaitAsync(Timeout);
        Assert.False(player.Playing);
        Assert.Equal(0, player.Cursor.Position);
        player.Play(100);
        await player.Completion.WaitAsync(Timeout);
        Assert.Equal<string?>(["No server", null], notices);
        Assert.Equal<short>([12, 34], output.Samples);
    }

    [Fact]
    public async Task DisposeStopsAnInfiniteLoopWithoutDrainingOrPostingStaleErrors()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var output = new Output(() =>
        {
            entered.TrySetResult();
            release.Wait(Timeout);
            throw new IOException("Old stream");
        });
        using var player = new BufferedPlayer(Audio(1, 12, 34), () => output);
        player.Cursor.SetRegion(new("Loop", 0, 2, RepeatMode.Continuous));
        bool notified = false;
        player.Stopped += _ => notified = true;
        player.Play(100);
        await entered.Task.WaitAsync(Timeout);
        player.Dispose();
        release.Set();
        await player.Completion.WaitAsync(Timeout);
        Assert.False(player.Playing || output.Drained || notified);
        Assert.True(output.Disposed);
        Assert.Throws<ObjectDisposedException>(() => player.Play(100));
    }
}
