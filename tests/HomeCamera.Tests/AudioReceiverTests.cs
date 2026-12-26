using System.Net;
using System.Net.Sockets;
using System.Text;
using HomeCamera.Core;

namespace HomeCamera.Tests;

public class AudioReceiverTests
{
    [Fact]
    public async Task DeliversTheSound()
    {
        using var camera = new FakeCamera();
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
        using var camera = new FakeCamera();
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
        using var camera = new FakeCamera();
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
        using var camera = new FakeCamera();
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
        using var camera = new FakeCamera("v=0\r\nm=video 0 RTP/AVP 98\r\n");
        var sound = new CameraSound(() => camera.Uri, () => new("teste", "teste"));
        var unavailable = new TaskCompletionSource();

        using (sound.Listen((_, _) => { }, () => unavailable.TrySetResult()))
            await unavailable.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task StoppingIsNotReportedAsMissingSound()
    {
        using var camera = new FakeCamera();
        var sound = new CameraSound(() => camera.Uri, () => new("teste", "teste"));
        var received = new TaskCompletionSource();
        var reported = false;

        using (sound.Listen((_, _) => received.TrySetResult(), () => reported = true))
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await camera.Disconnected.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        Assert.False(reported);
    }

    /// <summary>Responde o mínimo de RTSP e manda o som no canal 2, diferente do pedido.</summary>
    private sealed class FakeCamera : IDisposable
    {
        private const string SdpWithSound = "v=0\r\nm=audio 0 RTP/AVP 8\r\na=control:trackID=1\r\n";

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource _disconnected = new();
        private readonly string _sdp;
        private int _connections;

        public FakeCamera(string sdp = SdpWithSound)
        {
            _sdp = sdp;
            _listener.Start();
            _ = ServeAsync();
        }

        public Uri Uri => new($"rtsp://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/x");

        public int Connections => _connections;

        public Task Disconnected => _disconnected.Task;

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    _connections++;
                    _ = AnswerAsync(client);
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // O teste acabou.
            }
        }

        private async Task AnswerAsync(TcpClient client)
        {
            try
            {
                using var _ = client;
                using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);

                while (await reader.ReadLineAsync() is { } request)
                {
                    var sequence = "";
                    while (await reader.ReadLineAsync() is { Length: > 0 } header)
                        if (header.StartsWith("CSeq", StringComparison.OrdinalIgnoreCase))
                            sequence = header;

                    var answer = $"RTSP/1.0 200 OK\r\n{sequence}\r\nSession: 1\r\n";
                    if (request.StartsWith("DESCRIBE"))
                        answer += $"Content-Length: {_sdp.Length}\r\n\r\n{_sdp}";
                    else
                        answer += "Transport: RTP/AVP/TCP;unicast;interleaved=2-3\r\n\r\n";

                    await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(answer));

                    if (request.StartsWith("PLAY"))
                        await client.GetStream().WriteAsync(
                            new byte[] { (byte)'$', 2, 0, 15, 0x80, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xD5, 0xD5, 0xD5 });
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // O app desligou.
            }
            finally
            {
                _disconnected.TrySetResult();
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}
