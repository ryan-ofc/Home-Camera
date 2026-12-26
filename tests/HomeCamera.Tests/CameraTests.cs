using HomeCamera.Core;

namespace HomeCamera.Tests;

public class CameraTests
{
    private static readonly Camera Valid = new(Guid.NewGuid(), "Garagem", "192.168.0.10");

    [Fact]
    public void Validate_AcceptsOnvifCamera() => Assert.Null(Valid.Validate());

    [Fact]
    public void Validate_WithRtspUrl_IgnoresHostAndPort() =>
        Assert.Null((Valid with { Host = "", OnvifPort = 0, RtspUrl = "rtsp://192.168.0.10:554/live" }).Validate());

    [Theory]
    [InlineData("", true)]
    [InlineData("  portao ", true)]
    [InlineData("0.10", true)]
    [InlineData("quintal", false)]
    [InlineData("10.0", false)]
    public void Matches_SearchesNameAndAddress(string search, bool expected)
    {
        var camera = Valid with { Name = "Portão da frente" };

        Assert.Equal(expected, camera.Matches(search));
        Assert.Equal(expected, (camera with { Host = "", RtspUrl = "rtsp://192.168.0.10/live" }).Matches(search));
    }

    [Theory]
    [InlineData(" ", "192.168.0.10", 80, null)]
    [InlineData("Garagem", "", 80, null)]
    [InlineData("Garagem", "192.168.0.10/x", 80, null)]
    [InlineData("Garagem", "192.168.0.10", 0, null)]
    [InlineData("Garagem", "192.168.0.10", 65536, null)]
    [InlineData("Garagem", "192.168.0.10", 80, "http://192.168.0.10/live")]
    [InlineData("Garagem", "192.168.0.10", 80, "rtsp://admin:segredo@192.168.0.10/live")]
    public void Validate_RejectsBadData(string name, string host, int port, string? rtspUrl) =>
        Assert.NotNull(new Camera(Guid.NewGuid(), name, host, port, "admin", rtspUrl).Validate());
}
