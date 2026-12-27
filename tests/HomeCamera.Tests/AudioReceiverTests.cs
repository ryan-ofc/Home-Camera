using HomeCamera.Core;

namespace HomeCamera.Tests;

public class AudioReceiverTests
{
    [Fact]
    public async Task DeliversTheSound()
    {
        using var camera = new FakeRtspCamera();
        var received = new TaskCompletionSource<(short[] Samples, int Rate)>();

        await using var receiver = new AudioReceiver(() => camera.Uri, new("teste", "teste"),
            (samples, rate) => received.TrySetResult((samples, rate)));
        receiver.Start();

        var (samples, rate) = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(8000, rate);
        Assert.Equal([8, 8, 8], samples);
    }

    [Fact]
    public async Task UnexpectedError_DoesNotReachWhoIsRecording()
    {
        using var camera = new FakeRtspCamera();
        var called = new TaskCompletionSource();

        var receiver = new AudioReceiver(() => camera.Uri, new("teste", "teste"), (_, _) =>
        {
            called.TrySetResult();
            throw new InvalidOperationException();
        });
        receiver.Start();

        await called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await receiver.DisposeAsync();
    }

    [Fact]
    public async Task ListenersShareOneConnection()
    {
        using var camera = new FakeRtspCamera();
        var sound = new CameraSound(() => camera.Uri, () => new("teste", "teste"));
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();

        using (sound.Listen((_, _) => first.TrySetResult()))
        using (sound.Listen((_, _) => second.TrySetResult()))
            await Task.WhenAll(first.Task, second.Task).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, camera.Connections);
        await camera.Disconnected.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ListeningAgain_ConnectsAgain()
    {
        using var camera = new FakeRtspCamera();
        var sound = new CameraSound(() => camera.Uri, () => new("teste", "teste"));

        for (var i = 1; i <= 2; i++)
        {
            var received = new TaskCompletionSource();
            using (sound.Listen((_, _) => received.TrySetResult()))
                await received.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(i, camera.Connections);
        }
    }

    [Fact]
    public async Task CameraWithoutSound_IsReported()
    {
        using var camera = new FakeRtspCamera("v=0\r\nm=video 0 RTP/AVP 98\r\n");
        var sound = new CameraSound(() => camera.Uri, () => new("teste", "teste"));
        var unavailable = new TaskCompletionSource();

        using (sound.Listen((_, _) => { }, () => unavailable.TrySetResult()))
            await unavailable.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task StoppingIsNotReportedAsMissingSound()
    {
        using var camera = new FakeRtspCamera();
        var sound = new CameraSound(() => camera.Uri, () => new("teste", "teste"));
        var received = new TaskCompletionSource();
        var reported = false;

        using (sound.Listen((_, _) => received.TrySetResult(), () => reported = true))
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await camera.Disconnected.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        Assert.False(reported);
    }
}
