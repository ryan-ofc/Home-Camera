using HomeCamera.Core;

namespace HomeCamera.Tests;

public class FramePacerTests
{
    [Fact]
    public void RegularFrames_AreWrittenOnce()
    {
        var pacer = new FramePacer(20);

        Assert.All(Enumerable.Range(0, 100), i => Assert.Equal(1, pacer.CountFor(TimeSpan.FromMilliseconds(i * 50))));
        Assert.Equal(5, pacer.Duration.TotalSeconds, 3);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(25)]
    [InlineData(60)]
    public void OtherRates_KeepTheRealDuration(int cameraRate)
    {
        var pacer = new FramePacer(20);

        for (var i = 0; i <= cameraRate * 10; i++)
            pacer.CountFor(TimeSpan.FromSeconds((double)i / cameraRate));

        Assert.Equal(10, pacer.Duration.TotalSeconds, 0.1);
    }

    [Fact]
    public void Jitter_DoesNotRepeatOrSkip()
    {
        var pacer = new FramePacer(20);

        Assert.All(Enumerable.Range(0, 100),
            i => Assert.Equal(1, pacer.CountFor(TimeSpan.FromMilliseconds(i * 50 + (i % 2 == 0 ? 0 : 20)))));
    }

    [Fact]
    public void LongGap_IsLeftOut()
    {
        var pacer = new FramePacer(20);
        pacer.CountFor(TimeSpan.Zero);

        Assert.Equal(1, pacer.CountFor(TimeSpan.FromMinutes(3)));
        Assert.Equal(0.1, pacer.Duration.TotalSeconds, 3);
    }
}
