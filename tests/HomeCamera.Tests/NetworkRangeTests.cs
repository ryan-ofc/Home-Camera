using System.Net;
using HomeCamera.Core;

namespace HomeCamera.Tests;

public class NetworkRangeTests
{
    [Theory]
    [InlineData("10.0.0.x", "10.0.0.x", 254)]
    [InlineData(" 192.168.1.X ", "192.168.1.x", 254)]
    [InlineData("192.168.1.77/24", "192.168.1.x", 254)]
    [InlineData("172.16.4.0/23", "172.16.4.0/23", 510)]
    [InlineData("10.0.0.9/32", "10.0.0.9/32", 1)]
    public void Parse_AcceptsHomeNetworks(string text, string expected, int hosts)
    {
        var range = NetworkRange.Parse(text)!;

        Assert.Equal(expected, range.ToString());
        Assert.Equal(hosts, range.Hosts.Count());
        Assert.Equal(range, NetworkRange.Parse(range.ToString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("10.0.0.5")]
    [InlineData("10.0.x")]
    [InlineData("10.0.0.0/8")]
    [InlineData("10.0.0.0/33")]
    [InlineData("8.8.8.x")]
    [InlineData("26.239.42.0/24")]
    [InlineData("172.32.0.x")]
    public void Parse_RefusesInternetAndHugeNetworks(string text) => Assert.Null(NetworkRange.Parse(text));

    [Fact]
    public void Hosts_SkipsNetworkAndBroadcast()
    {
        var hosts = NetworkRange.Around("10.0.0.66")!.Hosts.ToList();

        Assert.Equal(IPAddress.Parse("10.0.0.1"), hosts[0]);
        Assert.Equal(IPAddress.Parse("10.0.0.254"), hosts[^1]);
    }

    [Fact]
    public void Contains_ChecksTheWholeNetwork()
    {
        var range = NetworkRange.Parse("10.0.0.x")!;

        Assert.True(range.Contains(IPAddress.Parse("10.0.0.200")));
        Assert.False(range.Contains(IPAddress.Parse("10.0.1.200")));
    }

    [Theory]
    [InlineData("camera.local")]
    [InlineData("8.8.8.8")]
    public void Around_WithoutLocalIp_IsNull(string host) => Assert.Null(NetworkRange.Around(host));
}
