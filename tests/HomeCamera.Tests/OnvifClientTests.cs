using System.Security.Cryptography;
using System.Text;
using HomeCamera.Core;

namespace HomeCamera.Tests;

public class OnvifClientTests
{
    private const string AuthFault =
        "<s:Fault><s:Code><s:Subcode><s:Value>ter:NotAuthorized</s:Value></s:Subcode></s:Code></s:Fault>";

    [Fact]
    public async Task GetStreams_ReturnsUriAndResolutionOfEachProfile()
    {
        var camera = new FakeCamera();

        var streams = await GetStreamsAsync(camera);

        Assert.Equal(
            [new(new Uri("rtsp://camera/main"), 1920, 1080), new(new Uri("rtsp://camera/sub"), 0, 0)],
            streams);
    }

    [Fact]
    public async Task GetStreams_TellsWhichProfilesMove()
    {
        var camera = new FakeCamera
        {
            ["GetProfiles"] =
                """
                <m:GetProfilesResponse>
                  <m:Profiles token="main" /><m:Profiles token="sub"><t:PTZConfiguration token="ptz" /></m:Profiles>
                </m:GetProfilesResponse>
                """
        };

        Assert.Equal([null, "sub"], (await GetStreamsAsync(camera)).Select(s => s.MoveProfile));
    }

    [Fact]
    public async Task GetStreams_UsesMediaPathButNeverAnotherHost()
    {
        var camera = new FakeCamera
        {
            ["GetCapabilities"] = "<d:GetCapabilitiesResponse><t:Media><t:XAddr>http://10.9.9.9:81/onvif/media</t:XAddr></t:Media></d:GetCapabilitiesResponse>"
        };

        await GetStreamsAsync(camera);

        Assert.Equal("http://192.168.0.10:8899/onvif/media", camera.Requests["GetProfiles"].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task GetStreams_SignsWithTheCameraClock()
    {
        var camera = new FakeCamera
        {
            ["GetSystemDateAndTime"] =
                """
                <d:GetSystemDateAndTimeResponse><t:UTCDateTime>
                  <t:Time><t:Hour>10</t:Hour><t:Minute>30</t:Minute><t:Second>0</t:Second></t:Time>
                  <t:Date><t:Year>2001</t:Year><t:Month>2</t:Month><t:Day>3</t:Day></t:Date>
                </t:UTCDateTime></d:GetSystemDateAndTimeResponse>
                """
        };

        await GetStreamsAsync(camera);

        var body = camera.Requests["GetProfiles"].Body;
        string Value(string name) => body.Descendants().Single(e => e.Name.LocalName == name).Value;
        var expected = SHA1.HashData(
            [.. Convert.FromBase64String(Value("Nonce")), .. Encoding.UTF8.GetBytes(Value("Created") + "segredo")]);

        Assert.StartsWith("2001-02-03T10:30", Value("Created"));
        Assert.Equal(Convert.ToBase64String(expected), Value("Password"));
    }

    [Fact]
    public async Task GetStreams_WithWrongPassword_ThrowsAuthError() =>
        await Assert.ThrowsAsync<CameraAuthException>(
            () => GetStreamsAsync(new FakeCamera { ["GetProfiles"] = AuthFault }));

    [Fact]
    public async Task GetStreams_WhenAnswerIsNotOnvif_ExplainsIt()
    {
        var error = await Assert.ThrowsAsync<CameraException>(
            () => GetStreamsAsync(new FakeCamera { ["GetProfiles"] = "<br>" }));

        Assert.Contains("porta", error.Message);
    }

    [Fact]
    public async Task GetStreams_WhenCameraIsOffline_FailsOnFirstRequest()
    {
        var camera = new FakeCamera { Offline = true };

        var error = await Assert.ThrowsAsync<CameraException>(() => GetStreamsAsync(camera));

        Assert.Contains("192.168.0.10:8899", error.Message);
        Assert.Single(camera.Requests);
    }

    [Fact]
    public async Task Reboot_SendsSignedCommandToTheDevice()
    {
        var camera = new FakeCamera { ["SystemReboot"] = "<d:SystemRebootResponse />" };

        await RebootAsync(camera);

        var (uri, body) = camera.Requests["SystemReboot"];
        Assert.Equal("http://192.168.0.10:8899/onvif/device_service", uri.AbsoluteUri);
        Assert.Contains(body.Descendants(), e => e.Name.LocalName == "UsernameToken");
    }

    [Fact]
    public async Task Reboot_WhenCameraDropsTheConnection_CountsAsAccepted() =>
        await RebootAsync(new FakeCamera { DropsOn = "SystemReboot" });

    [Theory]
    [InlineData(AuthFault)]
    [InlineData(null)]
    public async Task Reboot_WhenRefused_ExplainsIt(string? response)
    {
        var camera = new FakeCamera();
        if (response is not null)
            camera["SystemReboot"] = response;

        var error = await Assert.ThrowsAsync<CameraException>(() => RebootAsync(camera));

        Assert.Contains("permissão", error.Message);
    }

    [Fact]
    public async Task Reboot_WhenCameraIsOffline_Fails() =>
        await Assert.ThrowsAsync<CameraException>(() => RebootAsync(new FakeCamera { Offline = true }));

    private static async Task RebootAsync(FakeCamera camera)
    {
        using var client = new OnvifClient("192.168.0.10", 8899, new("admin", "segredo"), camera);
        await client.RebootAsync();
    }

    private static async Task<IReadOnlyList<CameraStream>> GetStreamsAsync(FakeCamera camera)
    {
        using var client = new OnvifClient("192.168.0.10", 8899, new("admin", "segredo"), camera);
        return await client.GetStreamsAsync();
    }
}
