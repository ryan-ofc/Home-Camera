using HomeCamera.Core;

namespace HomeCamera.Tests;

public class VideoTests
{
    private readonly List<VideoFrame> _frames = [];
    private ushort _sequence = 65534;

    [Fact]
    public void Track_IsReadFromTheDescription()
    {
        const string sdp = "v=0\r\nm=video 0 RTP/AVP 98\r\na=rtpmap:98 H265/90000 \r\na=control:trackID=3\r\n"
            + "m=audio 0 RTP/AVP 8\r\na=control:trackID=4\r\n";

        Assert.Equal(new VideoTrack(98, IsH265: true, "trackID=3"), VideoTrack.Parse(sdp));
        Assert.Null(VideoTrack.Parse(sdp.Replace("H265", "JPEG")));
        Assert.Null(VideoTrack.Parse("m=audio 0 RTP/AVP 8\r\n"));
    }

    [Fact]
    public void H265_FragmentsBecomeOneFrame()
    {
        var video = new VideoUnpacker(isH265: true, _frames.Add);
        Send(video, [0x40, 1, 9]);
        Send(video, [0x42, 1, 8]);
        Assert.Null(video.ParameterSets);
        Send(video, [0x44, 1, 7]);

        // Tipo 19, uma imagem que abre sozinha, em três pedaços. O fim da contagem não é uma falha.
        Send(video, [0x62, 1, 0x80 | 19, 0x80, 1]);
        Send(video, [0x62, 1, 19, 2, 3]);
        Send(video, [0x62, 1, 0x40 | 19, 4, 5]);
        Assert.Empty(_frames);

        Send(video, [0x02, 1, 0x80, 6]);
        Assert.Equal([[0, 0, 0, 1, 0x40, 1, 9], [0, 0, 0, 1, 0x42, 1, 8], [0, 0, 0, 1, 0x44, 1, 7]], video.ParameterSets!);
        var frame = Assert.Single(_frames);
        Assert.True(frame.IsKey);
        Assert.Equal([0, 0, 0, 1, 0x26, 1, 0x80, 1, 2, 3, 4, 5], frame.Data);
    }

    [Fact]
    public void H264_SlicesOfTheSameImageStayTogether()
    {
        var video = new VideoUnpacker(isH265: false, _frames.Add);

        // SPS e PPS no mesmo pacote.
        Send(video, [24, 0, 3, 0x67, 1, 2, 0, 3, 0x68, 3, 4]);
        Send(video, [0x65, 0x80, 1]);
        Send(video, [0x65, 0x40, 2]);
        Send(video, [0x41, 0x80, 3]);
        Send(video, [0x41, 0x80, 4]);

        Assert.Equal(2, video.ParameterSets!.Count);
        Assert.Equal([0, 0, 0, 1, 0x65, 0x80, 1, 0, 0, 0, 1, 0x65, 0x40, 2], _frames[0].Data);
        Assert.Equal([true, false], _frames.Select(f => f.IsKey));
    }

    [Fact]
    public void MissingPacket_WaitsForACompleteImage()
    {
        var video = new VideoUnpacker(isH265: false, _frames.Add);
        Send(video, [0x41, 0x80, 1]);
        Send(video, [0x65, 0x80, 2]);
        Send(video, [0x41, 0x80, 3]);
        Assert.Single(_frames);

        _sequence++;
        Send(video, [0x41, 0x80, 4]);
        Send(video, [0x65, 0x80, 5]);
        Send(video, [0x41, 0x80, 6]);
        Assert.Equal([2, 5], _frames.Select(f => (int)f.Data[^1]));
    }

    [Fact]
    public void Timeline_SmoothsButKeepsRealTime()
    {
        var timeline = new FrameTimeline();
        var random = new Random(1);
        var positions = Enumerable.Range(0, 1200)
            .Select(i => timeline.Place(TimeSpan.FromMilliseconds(i * 83.3 + random.Next(60)))).ToList();
        var steps = positions.Zip(positions.Skip(1), (a, b) => (b - a).TotalMilliseconds).Skip(100).ToList();

        Assert.InRange(positions[^1].TotalSeconds, 99.6, 100.1);
        Assert.InRange(steps.Min(), 60, 83);
        Assert.InRange(steps.Max(), 84, 107);
    }

    [Fact]
    public void Timeline_LeavesOutTheTimeWithoutImage()
    {
        var timeline = new FrameTimeline();
        for (var i = 0; i < 10; i++)
            timeline.Place(TimeSpan.FromMilliseconds(i * 100));

        Assert.InRange(timeline.Place(TimeSpan.FromMinutes(1)).TotalSeconds, 0.95, 1.05);
    }

    [Fact]
    public void SoundClock_IgnoresBurstsAndFollowsTheDelay()
    {
        var clock = new SoundClock();
        var length = TimeSpan.FromMilliseconds(100);
        var errors = new List<double>();

        for (var i = 0; i < 1200; i++)
        {
            var sent = i * length;

            // A rede segura 800 ms de som e entrega tudo junto, ou entrega uma parte adiantada. A folga do player começa
            // errada e aumenta na metade.
            var arrival = (i % 40 < 8 ? i / 40 * 40 + 8 : i + 1) * length;
            if (i % 100 is >= 60 and < 66)
                arrival = (i / 100 * 100 + 50) * length;

            var delay = TimeSpan.FromMilliseconds(i switch { < 10 => 2000, < 600 => 580, _ => 900 });
            errors.Add((clock.Place(sent + delay, arrival, length) - sent).TotalMilliseconds);
        }

        Assert.All(errors.Skip(60).Take(540), e => Assert.InRange(e, -1, 1));
        Assert.All(errors.Skip(660), e => Assert.InRange(e, -1, 1));
    }

    private void Send(VideoUnpacker video, byte[] payload) => video.Add(new RtpPacket(payload, _sequence++));
}
