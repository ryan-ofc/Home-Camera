using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HomeCamera.Core;

/// <summary>
/// Leva voz até o alto-falante de câmeras XiongMai, as dos aplicativos iCSee e XMEye. Elas não oferecem isso por
/// ONVIF, só pelo protocolo próprio, o DVRIP.
/// </summary>
/// <remarks>Formato das mensagens conferido no go2rtc (MIT): https://github.com/AlexxIT/go2rtc/tree/master/pkg/dvrip</remarks>
public sealed class TalkClient : IDisposable
{
    public const int DefaultPort = 34567;
    public const int SampleRate = 8000;

    /// <summary>Quantas amostras vão em cada mensagem: 40 ms.</summary>
    public const int BlockSize = 320;

    private const int HeaderSize = 20;
    private const int MaxBody = 256 * 1024;
    private const ushort Login = 1000;
    private const ushort KeepAlive = 1006;
    private const ushort TalkStart = 1430;
    private const ushort TalkData = 1432;
    private const ushort TalkClaim = 1434;

    // Começo de cada bloco de som: marca de áudio, 14 = G.711 A-law, 2 = 8000 Hz e o tamanho.
    private static readonly byte[] SoundPrefix = [0, 0, 1, 0xFA, 14, 2, BlockSize & 0xFF, BlockSize >> 8];

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(20);

    private readonly TcpClient _tcp = new() { NoDelay = true };
    private NetworkStream _stream = null!;
    private uint _session;
    private uint _sequence;
    private DateTime _nextKeepAlive = DateTime.UtcNow + KeepAliveInterval;

    private TalkClient()
    {
    }

    /// <summary>Entra na câmera e pede para falar.</summary>
    /// <exception cref="CameraAuthException">Usuário ou senha recusados.</exception>
    /// <exception cref="CameraException">A câmera não aceita voz, ou outro app já está falando.</exception>
    public static async Task<TalkClient> OpenAsync(
        string host, CameraCredentials credentials, CancellationToken ct, int port = DefaultPort)
    {
        var client = new TalkClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConnectTimeout);

        try
        {
            await client.StartAsync(host, port, credentials, timeout.Token);
            return client;
        }
        catch (Exception ex)
        {
            client.Dispose();

            if (ex is SocketException || ex is OperationCanceledException && !ct.IsCancellationRequested)
                throw new CameraException(
                    "Esta câmera não aceitou a conexão de voz. Por enquanto, só dá para falar pelas câmeras do iCSee e do XMEye.", ex);

            if (ex is IOException or JsonException)
                throw new CameraException("A câmera interrompeu a conexão de voz.", ex);

            throw;
        }
    }

    private async Task StartAsync(string host, int port, CameraCredentials credentials, CancellationToken ct)
    {
        await _tcp.ConnectAsync(host, port, ct);
        _stream = _tcp.GetStream();

        await SendAsync(Login, new JsonObject
        {
            ["EncryptType"] = "MD5",
            ["LoginType"] = "DVRIP-Web",
            ["PassWord"] = HashPassword(credentials.Password),
            ["UserName"] = credentials.Username
        }, ct);
        CheckAnswer(await ReadAnswerAsync(Login, ct));

        await SendAsync(TalkClaim, BuildTalk("Claim"), ct);
        CheckAnswer(await ReadAnswerAsync(TalkClaim, ct));
        await SendAsync(TalkStart, BuildTalk("Start"), ct);
    }

    /// <summary>O resumo de senha do DVRIP. É fraco, mas é o único que essas câmeras aceitam.</summary>
    public static string HashPassword(string password)
    {
        const string alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(password));
        return string.Concat(hash.Chunk(2).Select(pair => alphabet[(pair[0] + pair[1]) % alphabet.Length]));
    }

    private JsonObject BuildTalk(string action) => new()
    {
        ["Name"] = "OPTalk",
        ["SessionID"] = SessionText,
        ["OPTalk"] = new JsonObject
        {
            ["Action"] = action,
            ["AudioFormat"] = new JsonObject { ["EncodeType"] = "G711_ALAW" }
        }
    };

    private string SessionText => $"0x{_session:X8}";

    private static void CheckAnswer(int code)
    {
        switch (code)
        {
            case 100 or 515:
                return;
            case 106 or 203 or 204 or 214:
                throw new CameraAuthException();
            case 205 or 206 or 207:
                throw new CameraException(
                    "A câmera bloqueou novos logins, talvez por tentativas com a senha errada. Espere alguns minutos.");
            case 503:
                throw new CameraException("Outro aplicativo já está falando por esta câmera.");
            default:
                throw new CameraException($"A câmera não permitiu falar por ela (código {code}).");
        }
    }

    /// <summary>Envia um bloco de voz de <see cref="BlockSize"/> amostras, a <see cref="SampleRate"/>.</summary>
    /// <exception cref="IOException">A conexão caiu.</exception>
    public async Task SendVoiceAsync(short[] samples, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(samples.Length, BlockSize);
        await SendAsync(TalkData, [.. SoundPrefix, .. AudioSamples.EncodeALaw(samples)], ct);

        if (DateTime.UtcNow < _nextKeepAlive)
            return;

        _nextKeepAlive = DateTime.UtcNow + KeepAliveInterval;
        await SendAsync(KeepAlive, new JsonObject { ["Name"] = "KeepAlive", ["SessionID"] = SessionText }, ct);
    }

    /// <summary>Lê o que a câmera responde enquanto se fala. Só termina com erro, quando a conversa acaba.</summary>
    /// <exception cref="IOException">A conexão caiu.</exception>
    /// <exception cref="CameraException">A câmera recusou a voz.</exception>
    public async Task WatchAsync(CancellationToken ct)
    {
        CheckAnswer(await ReadAnswerAsync(TalkStart, ct));

        while (true)
            await ReadAsync(ct);
    }

    private Task SendAsync(ushort message, JsonObject body, CancellationToken ct) =>
        SendAsync(message, Encoding.UTF8.GetBytes(body.ToJsonString() + "\n\0"), ct);

    private async Task SendAsync(ushort message, byte[] body, CancellationToken ct)
    {
        var packet = new byte[HeaderSize + body.Length];
        packet[0] = 0xFF;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), _session);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), _sequence++);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(14), message);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(16), body.Length);
        body.CopyTo(packet, HeaderSize);
        await _stream.WriteAsync(packet, ct);
    }

    // A resposta tem o número do pedido mais um. Avisos no meio são ignorados.
    private async Task<int> ReadAnswerAsync(ushort request, CancellationToken ct)
    {
        while (true)
        {
            var (message, body) = await ReadAsync(ct);
            if (message == request + 1)
                return ReadCode(body);
        }
    }

    private static int ReadCode(byte[] body)
    {
        try
        {
            var text = Encoding.UTF8.GetString(body).TrimEnd('\0', '\n');
            return JsonNode.Parse(text)?["Ret"]?.GetValue<int>() ?? 0;
        }
        catch (InvalidOperationException ex)
        {
            throw new JsonException(null, ex);
        }
    }

    private async Task<(ushort Message, byte[] Body)> ReadAsync(CancellationToken ct)
    {
        var header = new byte[HeaderSize];
        await _stream.ReadExactlyAsync(header, ct);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16));

        if (header[0] != 0xFF || length is < 0 or > MaxBody)
            throw new IOException("A câmera enviou uma resposta inválida.");

        _session = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        var body = new byte[length];
        await _stream.ReadExactlyAsync(body, ct);
        return (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(14)), body);
    }

    public void Dispose() => _tcp.Dispose();
}
