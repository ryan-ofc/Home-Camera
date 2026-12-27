using HomeCamera.Core;

namespace HomeCamera.Tests;

public class RtspRelayTests
{
    private const string Sdp = "v=0\r\nm=video 0 RTP/AVP 98\r\na=rtpmap:98 H265/90000\r\na=control:trackID=3\r\n";

    // A descrição do vídeo, uma imagem que abre sozinha e o começo da seguinte.
    private static readonly byte[][] Video =
        [[0x40, 1, 9], [0x42, 1, 8], [0x44, 1, 7], [0x26, 1, 0x80, 5], [0x02, 1, 0x80, 6]];

    [Fact]
    public async Task PassesEverythingAndShowsTheImages()
    {
        using var camera = new FakeRtspCamera(Sdp, 98, Video);
        var frame = new TaskCompletionSource<RelayedFrame>();
        using var relay = new RtspRelay(camera.Uri, f => frame.TrySetResult(f));
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        using var player = await RtspClient.OpenAsync(relay.Address, new("teste", "teste"), VideoTrack.Parse, ct.Token);
        var received = new List<byte[]>();
        var reading = player!.ReadAsync(p =>
        {
            received.Add(p.Payload.ToArray());
            if (received.Count == Video.Length)
                ct.Cancel();
        }, ct.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);

        Assert.Equal(Video, received);
        var seen = await frame.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(seen is { IsH265: true, Frame.IsKey: true, Sets.Count: 3 });
        Assert.Equal([0, 0, 0, 1, 0x26, 1, 0x80, 5], seen.Frame.Data);
        Assert.Equal(1, camera.Connections);
    }

    [Fact]
    public async Task ClosingIt_ClosesTheCamera()
    {
        using var camera = new FakeRtspCamera(Sdp, 98, Video);
        using var relay = new RtspRelay(camera.Uri, _ => { });
        using var player = await RtspClient.OpenAsync(
            relay.Address, new("teste", "teste"), VideoTrack.Parse, CancellationToken.None);

        relay.Dispose();
        await camera.Disconnected.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CameraOffline_ClosesThePlayer()
    {
        Uri address;
        using (var camera = new FakeRtspCamera())
            address = camera.Uri;

        using var relay = new RtspRelay(address, _ => { });
        await Assert.ThrowsAnyAsync<IOException>(() => RtspClient.OpenAsync(
            relay.Address, new("teste", "teste"), VideoTrack.Parse, CancellationToken.None));
    }
}
