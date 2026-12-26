using HomeCamera.Core;

namespace HomeCamera.Tests;

public class CameraMatcherTests
{
    private static readonly Camera Gate = new(Guid.NewGuid(), "Portão", "10.0.0.17", DeviceId: "mac:a");
    private static readonly Camera Yard = new(Guid.NewGuid(), "Quintal", "10.0.0.66", DeviceId: "mac:b");

    [Fact]
    public void FindMoved_ReturnsOnlyTheCameraInAnotherAddress() =>
        Assert.Equal([(Gate, "10.0.0.18")],
            CameraMatcher.FindMoved([Gate, Yard], [At("10.0.0.18", "mac:a"), At("10.0.0.66", "mac:b")]));

    [Fact]
    public void FindMoved_WhenCamerasSwapAddresses_FixesBoth() =>
        Assert.Equal([(Gate, "10.0.0.66"), (Yard, "10.0.0.17")],
            CameraMatcher.FindMoved([Gate, Yard], [At("10.0.0.66", "mac:a"), At("10.0.0.17", "mac:b")]));

    [Fact]
    public void FindMoved_WithoutCertainty_ChangesNothing()
    {
        // Sem identificação, mesma identificação em dois aparelhos achados e em duas câmeras salvas.
        Assert.Empty(CameraMatcher.FindMoved([Gate with { DeviceId = null }], [At("10.0.0.18", null)]));
        Assert.Empty(CameraMatcher.FindMoved([Gate], [At("10.0.0.18", "mac:a"), At("10.0.0.19", "mac:a")]));
        Assert.Empty(CameraMatcher.FindMoved([Gate, Yard with { DeviceId = "mac:a" }], [At("10.0.0.18", "mac:a")]));
    }

    [Fact]
    public void FindSaved_MatchesByAddressOrDevice()
    {
        Assert.Equal(Gate, CameraMatcher.FindSaved([Gate, Yard], At("10.0.0.17", null)));
        Assert.Equal(Yard, CameraMatcher.FindSaved([Gate, Yard], At("10.0.0.99", "mac:b")));
        Assert.Null(CameraMatcher.FindSaved([Gate with { DeviceId = null }], At("10.0.0.99", null)));
    }

    [Fact]
    public void WithAddress_KeepsTheRestOfTheRtspUrl()
    {
        var camera = Gate with { Host = "", RtspUrl = "rtsp://10.0.0.17:554/live?ch=1" };

        Assert.Equal("rtsp://10.0.0.18:554/live?ch=1", camera.WithAddress("10.0.0.18").RtspUrl);
        Assert.Equal("10.0.0.18", Gate.WithAddress("10.0.0.18").Host);
    }

    private static FoundCamera At(string host, string? deviceId) => new(host, 8899, deviceId);
}
