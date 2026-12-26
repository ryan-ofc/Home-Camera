using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace HomeCamera.Core;

/// <summary>O som que a câmera oferece, como descrito por ela.</summary>
/// <param name="Codec">Nome em maiúsculas, como PCMA.</param>
/// <param name="Control">Endereço da faixa de som, completo ou relativo.</param>
/// <param name="Parameters">Detalhes do formato, que o AAC exige.</param>
public sealed record AudioTrack(
    int PayloadType, string Codec, int SampleRate, int Channels, string Control, string Parameters = "")
{
    /// <summary>Lê a descrição SDP. Retorna null se a câmera não tem som.</summary>
    public static AudioTrack? Parse(string sdp)
    {
        var lines = sdp.Split('\n', StringSplitOptions.TrimEntries).AsEnumerable();
        lines = lines.SkipWhile(l => !l.StartsWith("m=audio ")).ToList();
        if (lines.FirstOrDefault()?.Split(' ') is not { Length: >= 4 } media || !int.TryParse(media[3], out var type))
            return null;

        lines = lines.Skip(1).TakeWhile(l => !l.StartsWith("m=")).ToList();
        var control = Find(lines, "a=control:") ?? "";

        // Os tipos 0 e 8 são fixos, então algumas câmeras não os descrevem.
        var format = Find(lines, $"a=rtpmap:{type} ") ?? type switch { 0 => "PCMU/8000", 8 => "PCMA/8000", _ => "" };
        var parts = format.Split('/');
        if (parts.Length < 2 || !int.TryParse(parts[1], out var rate) || rate <= 0)
            return null;

        var channels = parts.Length > 2 && int.TryParse(parts[2], out var count) && count > 0 ? count : 1;
        return new AudioTrack(type, parts[0].ToUpperInvariant(), rate, channels, control,
            Find(lines, $"a=fmtp:{type} ") ?? "");
    }

    private static string? Find(IEnumerable<string> lines, string prefix) =>
        lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
}

/// <summary>Recebe só o som de um vídeo RTSP, em uma conexão própria.</summary>
public sealed class RtspAudioClient : IDisposable
{
    private const int DefaultPort = 554;
    private const int MaxBody = 256 * 1024;
    private const int RtpHeaderSize = 12;
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(20);

    private readonly Uri _uri;
    private readonly CameraCredentials _credentials;
    private readonly TcpClient _tcp = new() { NoDelay = true };
    private BufferedStream _stream = null!;
    private string? _realm;
    private string? _nonce;
    private string? _session;
    private bool _useBasic;
    private int _sequence;
    private int _channel;

    private RtspAudioClient(Uri uri, CameraCredentials credentials)
    {
        // A senha vai no cabeçalho, nunca no endereço.
        _uri = new UriBuilder(uri) { UserName = "", Password = "" }.Uri;
        _credentials = credentials;
    }

    public AudioTrack Track { get; private set; } = null!;

    /// <summary>Conecta e pede o som. Retorna null se a câmera não tem.</summary>
    /// <exception cref="IOException">A câmera recusou ou não respondeu como esperado.</exception>
    /// <exception cref="SocketException">Sem conexão.</exception>
    /// <exception cref="CameraAuthException">Usuário ou senha recusados.</exception>
    public static async Task<RtspAudioClient?> OpenAsync(Uri uri, CameraCredentials credentials, CancellationToken ct)
    {
        var client = new RtspAudioClient(uri, credentials);

        try
        {
            if (await client.PlayAsync(ct))
                return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }

        client.Dispose();
        return null;
    }

    private async Task<bool> PlayAsync(CancellationToken ct)
    {
        await _tcp.ConnectAsync(_uri.Host, _uri.Port > 0 ? _uri.Port : DefaultPort, ct);
        _stream = new BufferedStream(_tcp.GetStream(), 16 * 1024);

        var target = _uri.AbsoluteUri;
        var description = await RequestAsync("DESCRIBE", target, "Accept: application/sdp\r\n", ct);
        if (AudioTrack.Parse(description.Body) is not { } track)
            return false;

        Track = track;
        var baseUri = description.Headers.GetValueOrDefault("content-base", target);
        var setup = await RequestAsync("SETUP", Combine(baseUri, track.Control),
            "Transport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n", ct);
        _session = setup.Headers.GetValueOrDefault("session", "").Split(';')[0];

        _channel = ReadChannel(setup.Headers.GetValueOrDefault("transport", ""));

        await RequestAsync("PLAY", target, "Range: npt=0.000-\r\n", ct);
        return true;
    }

    /// <summary>O canal em que o som vai chegar. Há câmeras que ignoram o pedido e escolhem outro.</summary>
    public static int ReadChannel(string transport)
    {
        var value = transport.Split(';', StringSplitOptions.TrimEntries)
            .FirstOrDefault(p => p.StartsWith("interleaved=", StringComparison.OrdinalIgnoreCase))?["interleaved=".Length..];
        return int.TryParse(value?.Split('-')[0], out var channel) ? channel : 0;
    }

    private static string Combine(string baseUri, string control) =>
        control.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase) ? control
        : control is "" or "*" ? baseUri
        : baseUri.TrimEnd('/') + "/" + control;

    /// <summary>Entrega cada pacote de som até a conexão cair ou ser cancelada.</summary>
    public async Task ReadAsync(Action<ReadOnlyMemory<byte>> received, CancellationToken ct)
    {
        var header = new byte[4];
        var packet = new byte[ushort.MaxValue];
        var nextKeepAlive = DateTime.UtcNow + KeepAliveInterval;

        while (true)
        {
            await _stream.ReadExactlyAsync(header.AsMemory(0, 1), ct);

            // Entre os pacotes vêm também as respostas aos pedidos de manter a conexão.
            if (header[0] != '$')
            {
                await ReadResponseAsync((char)header[0], ct);
                continue;
            }

            await _stream.ReadExactlyAsync(header.AsMemory(1, 3), ct);
            var length = header[2] << 8 | header[3];
            await _stream.ReadExactlyAsync(packet.AsMemory(0, length), ct);

            var payload = header[1] == _channel ? FindPayload(packet.AsSpan(0, length), Track.PayloadType) : default;
            if (!payload.Equals(default(Range)))
                received(packet.AsMemory(payload));

            if (DateTime.UtcNow > nextKeepAlive)
            {
                nextKeepAlive = DateTime.UtcNow + KeepAliveInterval;
                await SendAsync("OPTIONS", _uri.AbsoluteUri, "", ct);
            }
        }
    }

    /// <summary>Onde estão os dados dentro de um pacote RTP, ou vazio se ele não serve.</summary>
    public static Range FindPayload(ReadOnlySpan<byte> packet, int payloadType)
    {
        if (packet.Length < RtpHeaderSize || packet[0] >> 6 != 2 || (packet[1] & 0x7F) != payloadType)
            return default;

        var start = RtpHeaderSize + (packet[0] & 0x0F) * 4;
        if ((packet[0] & 0x10) != 0)
        {
            if (packet.Length < start + 4)
                return default;

            start += 4 + (packet[start + 2] << 8 | packet[start + 3]) * 4;
        }

        var end = packet.Length - ((packet[0] & 0x20) != 0 ? packet[^1] : 0);
        return start < end ? start..end : default;
    }

    private async Task<Response> RequestAsync(string method, string target, string headers, CancellationToken ct)
    {
        await SendAsync(method, target, headers, ct);
        var response = await ReadResponseAsync(null, ct);

        // A primeira recusa traz os dados para calcular a resposta com a senha.
        if (response.Status == 401 && response.Challenge is { } challenge)
        {
            _useBasic = challenge.StartsWith("Basic", StringComparison.OrdinalIgnoreCase);
            _realm = ReadField(challenge, "realm");
            _nonce = ReadField(challenge, "nonce");
            await SendAsync(method, target, headers, ct);
            response = await ReadResponseAsync(null, ct);
        }

        if (response.Status == 401)
            throw new CameraAuthException();

        return response.Status == 200
            ? response
            : throw new IOException($"A câmera recusou o som ({method}, código {response.Status}).");
    }

    private async Task SendAsync(string method, string target, string headers, CancellationToken ct)
    {
        var text = new StringBuilder($"{method} {target} RTSP/1.0\r\nCSeq: {++_sequence}\r\nUser-Agent: HomeCamera\r\n");
        text.Append(headers);

        if (_session is not null)
            text.Append($"Session: {_session}\r\n");

        if (_useBasic)
        {
            var login = Encoding.UTF8.GetBytes($"{_credentials.Username}:{_credentials.Password}");
            text.Append($"Authorization: Basic {Convert.ToBase64String(login)}\r\n");
        }
        else if (_nonce is not null)
        {
            var answer = Digest(_credentials, _realm ?? "", _nonce, method, target);
            text.Append($"Authorization: Digest username=\"{_credentials.Username}\", realm=\"{_realm}\", "
                + $"nonce=\"{_nonce}\", uri=\"{target}\", response=\"{answer}\"\r\n");
        }

        await _stream.WriteAsync(Encoding.UTF8.GetBytes(text.Append("\r\n").ToString()), ct);
        await _stream.FlushAsync(ct);
    }

    /// <summary>A resposta Digest do RTSP (RFC 2069), que prova a senha sem enviá-la.</summary>
    public static string Digest(CameraCredentials credentials, string realm, string nonce, string method, string target)
    {
        var user = Md5($"{credentials.Username}:{realm}:{credentials.Password}");
        return Md5($"{user}:{nonce}:{Md5($"{method}:{target}")}");
    }

    private static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    private static string? ReadField(string challenge, string name)
    {
        var start = challenge.IndexOf(name + "=\"", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return null;

        start += name.Length + 2;
        var end = challenge.IndexOf('"', start);
        return end < 0 ? null : challenge[start..end];
    }

    private async Task<Response> ReadResponseAsync(char? first, CancellationToken ct)
    {
        var statusLine = first + await ReadLineAsync(ct);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? challenge = null;

        while (await ReadLineAsync(ct) is { Length: > 0 } line)
        {
            var colon = line.IndexOf(':');
            if (colon < 0)
                continue;

            var (name, value) = (line[..colon].Trim(), line[(colon + 1)..].Trim());
            headers[name] = value;

            // Quando a câmera aceita os dois modos, o Digest é o que não expõe a senha.
            if (name.Equals("WWW-Authenticate", StringComparison.OrdinalIgnoreCase)
                && (challenge is null || value.StartsWith("Digest", StringComparison.OrdinalIgnoreCase)))
                challenge = value;
        }

        var length = int.TryParse(headers.GetValueOrDefault("Content-Length"), out var size) ? size : 0;
        if (length is < 0 or > MaxBody)
            throw new IOException("A câmera enviou uma resposta inválida.");

        var body = new byte[length];
        await _stream.ReadExactlyAsync(body, ct);

        var status = statusLine.Split(' ') is { Length: >= 2 } parts && int.TryParse(parts[1], out var code) ? code : 0;
        return new Response(status, headers, challenge, Encoding.UTF8.GetString(body));
    }

    private async Task<string> ReadLineAsync(CancellationToken ct)
    {
        var line = new StringBuilder();
        var one = new byte[1];

        while (line.Length < 4096)
        {
            await _stream.ReadExactlyAsync(one, ct);
            if (one[0] == '\n')
                return line.ToString().TrimEnd('\r');

            line.Append((char)one[0]);
        }

        throw new IOException("A câmera enviou uma resposta inválida.");
    }

    public void Dispose() => _tcp.Dispose();

    private sealed record Response(int Status, Dictionary<string, string> Headers, string? Challenge, string Body);
}
