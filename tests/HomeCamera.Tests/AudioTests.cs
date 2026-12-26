using HomeCamera.Core;

namespace HomeCamera.Tests;

public class AudioTests
{
    private const string Sdp = """
        v=0
        m=video 0 RTP/AVP 98
        a=rtpmap:98 H265/90000
        a=control:trackID=0
        m=audio 0 RTP/AVP 8
        a=rtpmap:8 PCMA/8000/1
        a=control:trackID=1
        """;

    [Fact]
    public void Track_IsReadFromTheAudioSection() =>
        Assert.Equal(new AudioTrack(8, "PCMA", 8000, 1, "trackID=1"), AudioTrack.Parse(Sdp));

    [Fact]
    public void Track_WithFixedType_NeedsNoDescription() =>
        Assert.Equal(new AudioTrack(0, "PCMU", 8000, 1, ""), AudioTrack.Parse("m=audio 0 RTP/AVP 0\r\n"));

    [Fact]
    public void Track_WithoutAudio_IsNull() => Assert.Null(AudioTrack.Parse(Sdp[..Sdp.IndexOf("m=audio")]));

    [Theory]
    [InlineData("RTP/AVP/TCP;unicast;interleaved=2-3;mode=PLAY", 2)]
    [InlineData("RTP/AVP/TCP;unicast;interleaved=0-1", 0)]
    [InlineData("", 0)]
    public void Channel_IsTheOneTheCameraChose(string transport, int expected) =>
        Assert.Equal(expected, RtspAudioClient.ReadChannel(transport));

    [Fact]
    public void Payload_SkipsHeaderExtensionAndPadding()
    {
        byte[] plain = [0x80, 0x88, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3];
        byte[] full = [0xB0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 9, 9, 0, 1, 9, 9, 9, 9, 1, 2, 3, 0, 2];

        Assert.Equal(12..15, RtspAudioClient.FindPayload(plain, 8));
        Assert.Equal(20..23, RtspAudioClient.FindPayload(full, 8));
        Assert.Equal(default, RtspAudioClient.FindPayload(plain, 0));
        Assert.Equal(default, RtspAudioClient.FindPayload(plain.AsSpan(0, 5), 8));
    }

    [Fact]
    public void Digest_MatchesTheKnownExample() =>
        Assert.Equal("1949323746fe6a43ef61f9606e7febea", RtspAudioClient.Digest(new("Mufasa", "CircleOfLife"),
            "testrealm@host.com", "dcd98b7102dd2f0e8b11d0f600bfb0c093", "GET", "/dir/index.html"));

    [Theory]
    [InlineData("PCMA", 0xD5, 8)]
    [InlineData("PCMA", 0x55, -8)]
    [InlineData("PCMA", 0xAA, 32256)]
    [InlineData("PCMU", 0xFF, 0)]
    [InlineData("PCMU", 0x80, 32124)]
    [InlineData("PCMU", 0x00, -32124)]
    public void Decode_FollowsG711(string codec, byte value, short expected) =>
        Assert.Equal([expected], AudioSamples.Decode([value], codec, 1));

    private static AacUnpacker? CreateUnpacker(string parameters) =>
        AacUnpacker.TryCreate(AudioTrack.Parse(
            $"m=audio 0 RTP/AVP 97\r\na=rtpmap:97 mpeg4-generic/16000/1\r\na=fmtp:97 {parameters}\r\n")!);

    private const string AacParameters =
        "streamtype=5; profile-level-id=1; mode=AAC-hbr; SizeLength=13; IndexLength=3; IndexDeltaLength=3; config=1408";

    [Theory]
    [InlineData("mode=AAC-hbr; sizelength=13; indexlength=3; indexdeltalength=3")]
    [InlineData("sizelength=13; config=XYZ1")]
    [InlineData("config=1408")]
    public void Aac_WithoutWhatIsNeeded_IsRefused(string parameters) => Assert.Null(CreateUnpacker(parameters));

    [Fact]
    public void Aac_SeveralBlocksInOnePacket_AreSeparated()
    {
        var unpacker = CreateUnpacker(AacParameters)!;
        Assert.Equal([0x14, 0x08], unpacker.Config);

        // 32 bits de cabeçalho: um bloco de 3 bytes e outro de 2.
        Assert.Equal([[1, 2, 3], [4, 5]], unpacker.Unpack([0, 32, 0, 3 << 3, 0, 2 << 3, 1, 2, 3, 4, 5]));
    }

    [Fact]
    public void Aac_BlockInSeveralPackets_IsJoined()
    {
        var unpacker = CreateUnpacker(AacParameters)!;

        Assert.Empty(unpacker.Unpack([0, 16, 0, 5 << 3, 1, 2, 3]));
        Assert.Equal([[1, 2, 3, 4, 5]], unpacker.Unpack([0, 16, 0, 5 << 3, 4, 5]));
        Assert.Equal([[9]], unpacker.Unpack([0, 16, 0, 1 << 3, 9]));
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0, 16, 1 })]
    [InlineData(new byte[] { 255, 255, 0, 0 })]
    public void Aac_BrokenPacket_IsIgnored(byte[] packet) => Assert.Empty(CreateUnpacker(AacParameters)!.Unpack(packet));

    [Fact]
    public void Resampler_KeepsLengthAndHasNoStepsBetweenBlocks()
    {
        var resampler = new AudioResampler(8000, 48000);
        var output = new List<short>();

        for (var block = 0; block < 10; block++)
            output.AddRange(resampler.Convert([.. Enumerable.Range(block * 320, 320).Select(i => (short)(i * 6))]));

        Assert.Equal(3200 * 6, output.Count);
        Assert.All(output.Skip(1).Zip(output), pair => Assert.InRange(pair.First - pair.Second, 0, 2));
    }

    [Fact]
    public void Pacer_IgnoresJitterButFillsAndCutsBigDifferences()
    {
        var pacer = new AudioPacer(1000);

        Assert.Equal((50, 0), pacer.Place(TimeSpan.FromMilliseconds(50), 100));
        Assert.Equal((0, 0), pacer.Place(TimeSpan.FromMilliseconds(300), 100));
        Assert.Equal((750, 0), pacer.Place(TimeSpan.FromMilliseconds(1000), 100));
        Assert.Equal((0, 100), pacer.Place(TimeSpan.FromMilliseconds(100), 100));
        Assert.Equal(1100, pacer.Written);
        Assert.Equal(400, pacer.FillTo(TimeSpan.FromMilliseconds(1500)));
        Assert.Equal(0, pacer.FillTo(TimeSpan.FromMilliseconds(1500)));
    }
}
