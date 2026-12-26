using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using HomeCamera.Core;

namespace HomeCamera.Tests;

public class TalkClientTests
{
    private static readonly CameraCredentials Login = new("teste", "teste");

    [Theory]
    [InlineData("", "tlJwpbo6")]
    [InlineData("admin", "6QNMIQGe")]
    public void Password_IsHashedLikeTheCameraExpects(string password, string expected) =>
        Assert.Equal(expected, TalkClient.HashPassword(password));

    [Fact]
    public void ALaw_ReturnsNearlyTheSameSamples()
    {
        for (var sample = (int)short.MinValue; sample <= short.MaxValue; sample++)
        {
            var decoded = AudioSamples.Decode(AudioSamples.EncodeALaw([(short)sample]), "PCMA", 1)[0];
            Assert.InRange(Math.Abs(decoded - sample), 0, Math.Max(16, Math.Abs(sample) / 31));
        }
    }

    [Fact]
    public async Task Talk_LogsInClaimsAndSendsTheVoice()
    {
        using var camera = new FakeCamera();
        using var client = await TalkClient.OpenAsync("127.0.0.1", Login, default, camera.Port);
        var voice = new short[TalkClient.BlockSize];
        voice[0] = 1000;
        await client.SendVoiceAsync(voice, default);

        var login = await camera.NextAsync();
        Assert.Equal(1000, login.Message);
        Assert.Contains($"\"PassWord\":\"{TalkClient.HashPassword("teste")}\"", Encoding.UTF8.GetString(login.Body));

        var claim = await camera.NextAsync();
        Assert.Equal((1434, 0x1Fu, 1u), (claim.Message, claim.Session, claim.Sequence));
        Assert.Contains("\"SessionID\":\"0x0000001F\",\"OPTalk\":{\"Action\":\"Claim\"", Encoding.UTF8.GetString(claim.Body));
        Assert.Equal(1430, (await camera.NextAsync()).Message);

        var data = await camera.NextAsync();
        Assert.Equal(1432, data.Message);
        Assert.Equal([0, 0, 1, 0xFA, 14, 2, 0x40, 1], data.Body[..8]);
        Assert.Equal(AudioSamples.EncodeALaw(voice), data.Body[8..]);
    }

    [Theory]
    [InlineData(203, 100)]
    [InlineData(100, 106)]
    public async Task WrongPassword_IsReportedAsSuch(int login, int claim)
    {
        using var camera = new FakeCamera(login, claim);
        await Assert.ThrowsAsync<CameraAuthException>(() => TalkClient.OpenAsync("127.0.0.1", Login, default, camera.Port));
    }

    [Fact]
    public async Task BusyCamera_IsReported()
    {
        using var camera = new FakeCamera(claim: 503);
        var ex = await Assert.ThrowsAsync<CameraException>(
            () => TalkClient.OpenAsync("127.0.0.1", Login, default, camera.Port));
        Assert.Contains("Outro aplicativo", ex.Message);
    }

    [Fact]
    public async Task OtherCameras_AreReportedAsUnsupported()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var ex = await Assert.ThrowsAsync<CameraException>(() => TalkClient.OpenAsync("127.0.0.1", Login, default, port));
        Assert.Contains("iCSee", ex.Message);
    }

    [Fact]
    public async Task Watch_EndsWhenTheCameraDrops()
    {
        using var camera = new FakeCamera();
        using var client = await TalkClient.OpenAsync("127.0.0.1", Login, default, camera.Port);
        var watching = client.WatchAsync(default);
        camera.Drop();
        await Assert.ThrowsAnyAsync<IOException>(() => watching.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private sealed record Packet(int Message, uint Session, uint Sequence, byte[] Body);

    private sealed class FakeCamera : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly System.Threading.Channels.Channel<Packet> _packets =
            System.Threading.Channels.Channel.CreateUnbounded<Packet>();
        private TcpClient? _client;

        public FakeCamera(int login = 100, int claim = 100)
        {
            _listener.Start();
            _ = ServeAsync(login, claim);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public Task<Packet> NextAsync() => _packets.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public void Drop() => _client?.Dispose();

        private async Task ServeAsync(int login, int claim)
        {
            try
            {
                _client = await _listener.AcceptTcpClientAsync();
                var stream = _client.GetStream();
                var header = new byte[20];

                while (true)
                {
                    await stream.ReadExactlyAsync(header);
                    var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16))];
                    await stream.ReadExactlyAsync(body);
                    var message = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(14));
                    _packets.Writer.TryWrite(new Packet(message, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)),
                        BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)), body));

                    if (message == 1432)
                        continue;

                    var code = message switch { 1000 => login, 1434 => claim, _ => 100 };
                    var answer = Encoding.UTF8.GetBytes($"{{ \"Ret\" : {code}, \"SessionID\" : \"0x0000001f\" }}\n\0");
                    header[4] = 0x1F;
                    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (ushort)(message + 1));
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), answer.Length);
                    await stream.WriteAsync((byte[])[.. header, .. answer]);
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // O teste acabou.
            }
        }

        public void Dispose()
        {
            _listener.Dispose();
            _client?.Dispose();
        }
    }
}
