using System.Net;
using System.Net.Sockets;
using System.Text;
using HomeCamera.Core;

namespace HomeCamera.Tests;

/// <summary>Usa aparelhos falsos em 127.0.0.x, com portas livres escolhidas pelo Windows.</summary>
public class CameraFinderTests
{
    private static readonly NetworkRange Loopback = NetworkRange.Parse("127.0.0.8/29")!;
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task Ask_FindsCameraByItsMac()
    {
        using var camera = new FakeDevice("127.0.0.9", Answer(
            "http://10.9.9.9:81/onvif/device_service http://127.0.0.9:8899/onvif/device_service",
            "onvif://www.onvif.org/name/NVT onvif://www.onvif.org/X/mac/00:13:00:AC:27:41"));

        var found = await FinderFor(camera).AskAsync([Loopback], askLocalNetwork: false);

        Assert.Equal([new FoundCamera("127.0.0.9", 8899, "mac:001300ac2741")], found);
        Assert.DoesNotContain("Password", camera.LastQuestion);
    }

    [Fact]
    public async Task Ask_NeverTrustsAnotherHostInTheAnswer()
    {
        using var camera = new FakeDevice("127.0.0.9", Answer("http://10.9.9.9:81/onvif/device_service", ""));

        var found = await FinderFor(camera).AskAsync([Loopback], askLocalNetwork: false);

        Assert.Equal([new FoundCamera("127.0.0.9", 81, "urn:uuid:abc")], found);
    }

    [Theory]
    [InlineData("isto não é xml")]
    [InlineData("<!DOCTYPE a [<!ENTITY b \"c\">]><a>&b;</a>")]
    [InlineData("<a/>")]
    public async Task Identify_WithStrangeAnswer_ReturnsNull(string answer)
    {
        using var device = new FakeDevice("127.0.0.9", answer);

        Assert.Null(await FinderFor(device).IdentifyAsync("127.0.0.9"));
    }

    [Fact]
    public async Task Identify_ReturnsAsSoonAsTheCameraAnswers()
    {
        using var camera = new FakeDevice("127.0.0.9", Answer("http://127.0.0.9/onvif/device_service", ""));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal("urn:uuid:abc", await FinderFor(camera).IdentifyAsync("127.0.0.9"));
        Assert.True(clock.Elapsed < AnswerTimeout);
    }

    [Fact]
    public async Task Ask_WhenCanceled_Throws()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new CameraFinder(1).AskAsync([Loopback], askLocalNetwork: false, cancel.Token));
    }

    [Fact]
    public async Task Sweep_FindsRtspOnlyDevicesAndSkipsKnownOnes()
    {
        using var first = new TcpListener(IPAddress.Parse("127.0.0.9"), 0);
        first.Start();
        var port = ((IPEndPoint)first.LocalEndpoint).Port;
        using var second = new TcpListener(IPAddress.Parse("127.0.0.10"), port);
        second.Start();

        var found = await new CameraFinder(onvifPorts: [], rtspPort: port).SweepAsync(Loopback, ["127.0.0.10"]);

        Assert.Equal([new FoundCamera("127.0.0.9", null, null)], found);
    }

    private static CameraFinder FinderFor(FakeDevice device) => new(device.Port, answerTimeout: AnswerTimeout);

    private static string Answer(string addresses, string scopes) =>
        $"""
        <s:Envelope xmlns:s="s" xmlns:a="a" xmlns:d="d"><s:Body><d:ProbeMatches><d:ProbeMatch>
          <a:EndpointReference><a:Address>urn:uuid:ABC</a:Address></a:EndpointReference>
          <d:Scopes>{scopes}</d:Scopes><d:XAddrs>{addresses}</d:XAddrs>
        </d:ProbeMatch></d:ProbeMatches></s:Body></s:Envelope>
        """;

    private sealed class FakeDevice : IDisposable
    {
        private readonly UdpClient _socket;

        public FakeDevice(string address, string answer)
        {
            _socket = new UdpClient(new IPEndPoint(IPAddress.Parse(address), 0));
            _ = AnswerAsync(Encoding.UTF8.GetBytes(answer));
        }

        public int Port => ((IPEndPoint)_socket.Client.LocalEndPoint!).Port;

        public string LastQuestion { get; private set; } = "";

        private async Task AnswerAsync(byte[] answer)
        {
            try
            {
                while (true)
                {
                    var question = await _socket.ReceiveAsync();
                    LastQuestion = Encoding.UTF8.GetString(question.Buffer);
                    await _socket.SendAsync(answer, question.RemoteEndPoint);
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
            {
                // Fim do teste.
            }
        }

        public void Dispose() => _socket.Dispose();
    }
}
