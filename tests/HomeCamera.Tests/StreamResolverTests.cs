using HomeCamera.Core;

namespace HomeCamera.Tests;

public class StreamResolverTests
{
    private static CameraStream Stream(string name, int width, int height) =>
        new(new Uri("rtsp://camera/" + name), width, height);

    [Theory]
    [InlineData(StreamQuality.Best, "/grande")]
    [InlineData(StreamQuality.Light, "/pequeno")]
    public void Choose_UsesResolution(StreamQuality quality, string expected) =>
        Assert.Equal(expected, StreamResolver.Choose(
            [Stream("pequeno", 640, 360), Stream("grande", 1920, 1080), Stream("medio", 1280, 720)], quality).Uri.AbsolutePath);

    [Theory]
    [InlineData(StreamQuality.Best, "/primeiro")]
    [InlineData(StreamQuality.Light, "/ultimo")]
    public void Choose_WithoutResolution_UsesOrder(StreamQuality quality, string expected) =>
        Assert.Equal(expected, StreamResolver.Choose(
            [Stream("primeiro", 0, 0), Stream("ultimo", 0, 0)], quality).Uri.AbsolutePath);

    [Fact]
    public void HasQualities_NeedsTwoDifferentVideos()
    {
        Assert.True(StreamResolver.HasQualities([Stream("grande", 1920, 1080), Stream("pequeno", 640, 360)]));
        Assert.True(StreamResolver.HasQualities([Stream("primeiro", 0, 0), Stream("ultimo", 0, 0)]));
        Assert.False(StreamResolver.HasQualities([Stream("unico", 1920, 1080)]));
        Assert.False(StreamResolver.HasQualities([Stream("mesmo", 1920, 1080), Stream("mesmo", 640, 360)]));
    }

    [Fact]
    public async Task Resolve_WithFixedUrl_HasNoOtherQuality()
    {
        var camera = new Camera(Guid.NewGuid(), "Portão", "", RtspUrl: "rtsp://camera/live");

        Assert.Equal(new ResolvedStream(new Uri("rtsp://camera/live"), HasOtherQuality: false),
            await StreamResolver.ResolveAsync(camera, new("", ""), StreamQuality.Best));
    }

    [Fact]
    public void Choose_WithoutStreams_Throws() =>
        Assert.Throws<CameraException>(() => StreamResolver.Choose([], StreamQuality.Best));

    [Fact]
    public void WithCredentials_EscapesSpecialCharacters() =>
        Assert.Equal("rtsp://admin:p%40ss%3A%2F@camera:554/live",
            StreamResolver.WithCredentials(new Uri("rtsp://camera:554/live"), new("admin", "p@ss:/")).AbsoluteUri);

    [Fact]
    public void WithCredentials_WithoutUser_KeepsUrl() =>
        Assert.Equal("rtsp://camera/live",
            StreamResolver.WithCredentials(new Uri("rtsp://camera/live"), new("", "")).AbsoluteUri);
}
