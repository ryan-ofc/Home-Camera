using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HomeCamera.Tests;

/// <summary>Responde o mínimo de RTSP e manda os pacotes no canal 2, diferente do pedido.</summary>
internal sealed class FakeRtspCamera : IDisposable
{
    private const string SdpWithSound = "v=0\r\nm=audio 0 RTP/AVP 8\r\na=control:trackID=1\r\n";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly TaskCompletionSource _disconnected = new();
    private readonly string _sdp;
    private readonly byte _payloadType;
    private readonly byte[][] _payloads;
    private int _connections;

    public FakeRtspCamera(string sdp = SdpWithSound) : this(sdp, 8, [[0xD5, 0xD5, 0xD5]])
    {
    }

    public FakeRtspCamera(string sdp, byte payloadType, byte[][] payloads)
    {
        _sdp = sdp;
        _payloadType = payloadType;
        _payloads = payloads;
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
                {
                    for (var i = 0; i < _payloads.Length; i++)
                        await client.GetStream().WriteAsync((byte[])[(byte)'$', 2, 0, (byte)(12 + _payloads[i].Length),
                            0x80, _payloadType, 0, (byte)i, 0, 0, 0, 0, 0, 0, 0, 0, .. _payloads[i]]);
                }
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
