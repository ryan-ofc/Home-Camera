using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HomeCamera.Core;

/// <summary>Uma imagem que passou pelo <see cref="RtspRelay"/>.</summary>
/// <param name="Sets">A descrição do vídeo, como em <see cref="VideoUnpacker.ParameterSets"/>.</param>
public sealed record RelayedFrame(VideoFrame Frame, bool IsH265, IReadOnlyList<byte[]> Sets);

/// <summary>
/// Fica entre a câmera e o player: repassa tudo sem mudar nada e mostra as imagens que passam. Assim dá para gravar o
/// que está na tela com uma conexão só. Câmeras baratas travam com dois vídeos em qualidade máxima.
/// </summary>
/// <remarks>Só atende o próprio aparelho, e o login continua sendo conferido pela câmera.</remarks>
public sealed class RtspRelay : IDisposable
{
    private const int DefaultPort = 554;
    private const int MaxText = 256 * 1024;

    private readonly Uri _camera;
    private readonly Action<RelayedFrame> _received;
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    /// <param name="received">Recebe cada imagem, em outra thread. Não pode demorar, porque atrasa o vídeo.</param>
    public RtspRelay(Uri camera, Action<RelayedFrame> received)
    {
        _camera = camera;
        _received = received;
        _listener.Start();
        Address = new UriBuilder(camera)
        {
            Host = IPAddress.Loopback.ToString(),
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port
        }.Uri;
        _ = AcceptAsync();
    }

    /// <summary>O endereço que o player deve abrir.</summary>
    public Uri Address { get; }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
                _ = ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // O vídeo foi fechado.
        }
    }

    private async Task ServeAsync(TcpClient player)
    {
        using var _ = player;
        using var camera = new TcpClient { NoDelay = true };
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        player.NoDelay = true;

        try
        {
            await camera.ConnectAsync(_camera.Host, _camera.Port > 0 ? _camera.Port : DefaultPort, ended.Token)
                .ConfigureAwait(false);

            var watcher = new Watcher(_received);
            await await Task.WhenAny(
                CopyAsync(player.GetStream(), camera.GetStream(), watcher.OnRequest, null, ended.Token),
                CopyAsync(camera.GetStream(), player.GetStream(), watcher.OnAnswer, watcher.OnPacket, ended.Token))
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
        {
            // Um dos lados caiu. O outro é fechado também, e o player percebe.
        }
        finally
        {
            ended.Cancel();
        }
    }

    private static async Task CopyAsync(
        Stream from, Stream to, Action<string> text, Action<int, ReadOnlyMemory<byte>>? packet, CancellationToken ct)
    {
        var source = new BufferedStream(from, 16 * 1024);
        var buffer = new byte[4 + ushort.MaxValue];

        while (true)
        {
            await source.ReadExactlyAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (buffer[0] != '$')
            {
                var message = await ReadTextAsync(source, buffer[0], ct).ConfigureAwait(false);
                text(Encoding.UTF8.GetString(message));
                await to.WriteAsync(message, ct).ConfigureAwait(false);
                continue;
            }

            await source.ReadExactlyAsync(buffer.AsMemory(1, 3), ct).ConfigureAwait(false);
            var length = buffer[2] << 8 | buffer[3];
            await source.ReadExactlyAsync(buffer.AsMemory(4, length), ct).ConfigureAwait(false);
            await to.WriteAsync(buffer.AsMemory(0, 4 + length), ct).ConfigureAwait(false);
            packet?.Invoke(buffer[1], buffer.AsMemory(4, length));
        }
    }

    // Um pedido ou uma resposta inteira, com o conteúdo.
    private static async Task<byte[]> ReadTextAsync(Stream source, byte first, CancellationToken ct)
    {
        var message = new List<byte> { first };
        var one = new byte[1];

        while (message is not [.., (byte)'\r', (byte)'\n', (byte)'\r', (byte)'\n'])
        {
            if (message.Count > MaxText)
                throw new IOException("Mensagem grande demais.");

            await source.ReadExactlyAsync(one, ct).ConfigureAwait(false);
            message.Add(one[0]);
        }

        var size = FindHeader(Encoding.UTF8.GetString([.. message]), "Content-Length");
        if (!int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length == 0)
            return [.. message];

        if (length > MaxText)
            throw new IOException("Mensagem grande demais.");

        var body = new byte[length];
        await source.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return [.. message, .. body];
    }

    private static string? FindHeader(string message, string name) =>
        message.Split("\r\n").FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))
            ?[(name.Length + 1)..].Trim();

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
    }

    /// <summary>Acompanha uma conversa para saber em que canal o vídeo vem.</summary>
    private sealed class Watcher(Action<RelayedFrame> received)
    {
        private volatile VideoTrack? _track;
        private volatile string? _setup;
        private volatile VideoUnpacker? _video;
        private int _channel;

        public void OnRequest(string text)
        {
            if (_track is { } track && text.Split(' ', 3) is ["SETUP", var target, _] && target.EndsWith(track.Control))
                _setup = FindHeader(text, "CSeq");
        }

        public void OnAnswer(string text)
        {
            if (_track is null)
                _track = VideoTrack.Parse(text);
            else if (_setup is { } setup && setup == FindHeader(text, "CSeq") && FindHeader(text, "Transport") is { } transport)
                Open(_track, RtspClient.ReadChannel(transport));
        }

        public void OnPacket(int channel, ReadOnlyMemory<byte> packet)
        {
            if (_video is not { } video || channel != _channel)
                return;

            var payload = RtspClient.FindPayload(packet.Span, _track!.PayloadType);
            if (!payload.Equals(default(Range)))
                video.Add(new RtpPacket(packet[payload], (ushort)(packet.Span[2] << 8 | packet.Span[3])));
        }

        private void Open(VideoTrack track, int channel)
        {
            _setup = null;
            _channel = channel;
            _video = new VideoUnpacker(track.IsH265, frame =>
            {
                if (_video?.ParameterSets is { } sets)
                    received(new RelayedFrame(frame, track.IsH265, sets));
            });
        }
    }
}
