using System.Collections.Concurrent;
using HomeCamera.Core;

namespace HomeCamera.Tests;

public class CameraMoverTests
{
    private static readonly Camera Camera = new(Guid.NewGuid(), "Sala", "192.168.0.10", 8899, "admin");

    private readonly ConcurrentQueue<string> _failures = [];

    private static FakeCamera CreateCamera(string? dropsOn = null, int drops = int.MaxValue) => new()
    {
        DropsOn = dropsOn,
        Drops = drops,
        ["GetCapabilities"] = "<d:GetCapabilitiesResponse><t:PTZ><t:XAddr>http://10.9.9.9/onvif/ptz</t:XAddr></t:PTZ></d:GetCapabilitiesResponse>",
        ["ContinuousMove"] = "<d:ContinuousMoveResponse />",
        ["Stop"] = "<d:StopResponse />"
    };

    private CameraMover CreateMover(FakeCamera camera, bool invertPan = false, bool invertTilt = false) =>
        new(Camera with { InvertPan = invertPan, InvertTilt = invertTilt }, new("admin", "segredo"), "main", _failures.Enqueue, camera);

    private static string[] Moves(FakeCamera camera) =>
        [.. camera.Operations.Where(o => o is "ContinuousMove" or "Stop")];

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
            await Task.Delay(20);

        Assert.True(condition());
    }

    [Fact]
    public async Task QuickTap_MovesAndStops()
    {
        var camera = CreateCamera();
        await using var mover = CreateMover(camera);

        mover.Move(0.5, 0);
        mover.Stop();
        await WaitForAsync(() => camera.Operations.Contains("Stop"));

        Assert.Equal(["ContinuousMove", "Stop"], Moves(camera));

        var (uri, body) = camera.Requests["ContinuousMove"];
        Assert.Equal("http://192.168.0.10:8899/onvif/ptz", uri.AbsoluteUri);
        Assert.Equal("main", body.Descendants().Single(e => e.Name.LocalName == "ProfileToken").Value);
        var speed = body.Descendants().Single(e => e.Name.LocalName == "PanTilt");
        Assert.Equal(("0.5", "0"), (speed.Attribute("x")!.Value, speed.Attribute("y")!.Value));
        Assert.Empty(_failures);
    }

    [Theory]
    [InlineData(0.5, 0, "0.5", "0")]
    [InlineData(0, 0.5, "0", "-0.5")]
    public async Task InvertTilt_SwapsOnlyUpAndDown(double pan, double tilt, string sentPan, string sentTilt)
    {
        var camera = CreateCamera();
        await using var mover = CreateMover(camera, invertTilt: true);

        mover.Move(pan, tilt);
        mover.Stop();
        await WaitForAsync(() => camera.Operations.Contains("Stop"));

        var speed = camera.Requests["ContinuousMove"].Body.Descendants().Single(e => e.Name.LocalName == "PanTilt");
        Assert.Equal((sentPan, sentTilt), (speed.Attribute("x")!.Value, speed.Attribute("y")!.Value));
    }

    [Theory]
    [InlineData(0.5, 0, "-0.5", "0")]
    [InlineData(-0.5, 0, "0.5", "0")]
    [InlineData(0, 0.5, "0", "0.5")]
    public async Task InvertPan_SwapsOnlyLeftAndRight(double pan, double tilt, string sentPan, string sentTilt)
    {
        var camera = CreateCamera();
        await using var mover = CreateMover(camera, invertPan: true);

        mover.Move(pan, tilt);
        mover.Stop();
        await WaitForAsync(() => camera.Operations.Contains("Stop"));

        var speed = camera.Requests["ContinuousMove"].Body.Descendants().Single(e => e.Name.LocalName == "PanTilt");
        Assert.Equal((sentPan, sentTilt), (speed.Attribute("x")!.Value, speed.Attribute("y")!.Value));
    }

    [Theory]
    [InlineData("XM533_X3-WQ-B_8M", false, "-0.5")]
    [InlineData("XM533_X3-WQ-B_8M", true, "0.5")]
    [InlineData("IPC-HFW1230", false, "0.5")]
    public async Task ModelThatPansBackwards_IsCorrected(string model, bool invertPan, string sentPan)
    {
        var camera = CreateCamera();
        camera["GetDeviceInformation"] = $"<d:GetDeviceInformationResponse><d:Model>{model}</d:Model></d:GetDeviceInformationResponse>";
        await using var mover = CreateMover(camera, invertPan);

        mover.Move(0.5, 0);
        mover.Stop();
        await WaitForAsync(() => camera.Operations.Contains("Stop"));

        var speed = camera.Requests["ContinuousMove"].Body.Descendants().Single(e => e.Name.LocalName == "PanTilt");
        Assert.Equal((sentPan, "0"), (speed.Attribute("x")!.Value, speed.Attribute("y")!.Value));
    }

    [Fact]
    public async Task Inversion_CanChangeWithoutReconnecting()
    {
        var camera = CreateCamera();
        await using var mover = CreateMover(camera);
        mover.InvertPan = true;
        mover.InvertTilt = true;

        mover.Move(0.1, 0.1);
        mover.Stop();
        await WaitForAsync(() => camera.Operations.Contains("Stop"));

        var speed = camera.Requests["ContinuousMove"].Body.Descendants().Single(e => e.Name.LocalName == "PanTilt");
        Assert.Equal(("-0.1", "-0.1"), (speed.Attribute("x")!.Value, speed.Attribute("y")!.Value));
    }

    [Fact]
    public async Task Holding_RenewsUntilReleased()
    {
        var camera = CreateCamera();
        await using var mover = CreateMover(camera);

        mover.Move(0, 0.5);
        await WaitForAsync(() => Moves(camera).Length == 2);
        Assert.DoesNotContain("Stop", camera.Operations);

        mover.Stop();
        await WaitForAsync(() => camera.Operations.Contains("Stop"));
        Assert.Equal(["ContinuousMove", "ContinuousMove", "Stop"], Moves(camera));
    }

    [Fact]
    public async Task Stop_WhenConnectionDrops_TriesAgain()
    {
        var camera = CreateCamera("Stop", drops: 2);
        await using var mover = CreateMover(camera);

        mover.Move(0.5, 0);
        mover.Stop();
        await WaitForAsync(() => Moves(camera).Count(o => o == "Stop") == 3);

        Assert.Empty(_failures);
    }

    [Fact]
    public async Task Dispose_StopsTheCamera()
    {
        var camera = CreateCamera();
        var mover = CreateMover(camera);
        mover.Move(0.5, 0);

        await mover.DisposeAsync();

        Assert.Equal(["ContinuousMove", "Stop"], Moves(camera));
    }

    [Fact]
    public async Task Move_WhenRefused_ExplainsItAndCanTryAgain()
    {
        // Sem resposta definida, a câmera falsa recusa a operação.
        var camera = new FakeCamera();
        await using var mover = CreateMover(camera);

        mover.Move(0.5, 0);
        await WaitForAsync(() => _failures.Count == 1);
        Assert.Contains("motorizada", _failures.Single());

        mover.Move(0.5, 0);
        await WaitForAsync(() => _failures.Count == 2);
    }
}
