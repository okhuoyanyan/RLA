using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class ExcessDelayCurveTests
{
    [Fact]
    public void GapsAndIsolatedSamplesDoNotSetTheScaleOrBand()
    {
        var curve = ExcessDelayCurve.Create([
            new(99, 50), new(100, 2), new(120, null),
            new(160, .2), new(170, .3), new(180, double.NaN),
            new(200, -.8), new(210, 0), new(10001, 100)])!;
        Assert.Equal(2, curve.Runs.Count);
        Assert.Equal("160–210 Hz（2 段）", curve.Band);
        Assert.True(curve.AtEdge);
        Assert.Equal(-.8, curve.Peak.Milliseconds);
        Assert.Equal(3, ExcessDelayCurve.Extent(curve.Deviation));
        Assert.Equal(.8, ExcessDelayCurve.Extent(curve.Deviation, automatic: true));
    }

    [Fact]
    public void EdgeFlagUsesPhysicalResolutionWithoutDiscardingNearEdgePeaks()
    {
        DelaySample[] points = [new(334,.04),new(338,.051),new(343,.03),new(348,.01),new(353,0)];
        var shortWindow = ExcessDelayCurve.Create(points,48000d/5760)!;
        var longWindow = ExcessDelayCurve.Create(points,48000d/24000)!;
        Assert.True(shortWindow.AtEdge);
        Assert.False(longWindow.AtEdge);
        Assert.Equal(longWindow.Peak,shortWindow.Peak);
        Assert.Equal(338,shortWindow.Peak.Hz);
    }

    [Fact]
    public void OneLargeReadingIsRetainedWithoutInflatingP95()
    {
        var curve = ExcessDelayCurve.Create(Enumerable.Range(1,20)
            .Select(i => new DelaySample(i * 100, i == 10 ? -3.01 : .02)).ToArray())!;
        Assert.Equal(.02, curve.AbsoluteP95);
        Assert.False(curve.AtEdge);
        Assert.Equal(-3.01, curve.Peak.Milliseconds);
        Assert.Equal(4, ExcessDelayCurve.Extent(curve.Deviation));
        Assert.Equal(3, ExcessDelayCurve.Extent(3));
        Assert.Equal(.02, ExcessDelayCurve.Extent(0, automatic: true));
    }

    private static MeasurementResult Ear(ChannelSide side, int rate = 48000) => new()
    {
        Side = side, ModeCode = "M1", Quality = "Good", HasSignal = true, SnrDb = 65,
        OutputSampleRate = rate, ImpulsePeakIndex = rate * 3 / 100,
        ImpulseResponse = new double[rate * 12 / 100].ToList(),
        PhaseDegrees = [new(500, 0), new(2000, 0)]
    };

    [Fact]
    public void MinimumPhaseAndAllPassShareStandardScaleWithEdgeNotice()
    {
        var left = Ear(ChannelSide.Left);
        var right = Ear(ChannelSide.Right);
        const double a = .96;
        right.ImpulseResponse[1440] = -a;
        for (int i = 0; i < 1500; i++)
        {
            left.ImpulseResponse[1440+i] = Math.Pow(.95,i);
            right.ImpulseResponse[1441+i] = (1-a*a)*Math.Pow(a,i);
        }
        var timing = ReportTiming.Create(left,right)!;
        Assert.Equal(3, timing.Extent);
        Assert.True(timing.Traces[0].Deviation < 1e-6);
        Assert.InRange(timing.Traces[1].Deviation,.8,.92);
        Assert.Contains("段端", timing.Summary);
        Assert.Contains("±3 ms", timing.ScaleLabel);
    }

    [Fact]
    public void StrongDelayedComponentExpandsBothEarsWithoutChangingSamples()
    {
        var left = Ear(ChannelSide.Left);
        var right = Ear(ChannelSide.Right);
        left.ImpulseResponse[1440] = right.ImpulseResponse[1440] = 1;
        right.ImpulseResponse[960] = .75;
        var timing = ReportTiming.Create(left,right)!;
        Assert.True(timing.Traces[1].Deviation > 3);
        Assert.True(timing.Extent >= timing.Traces[1].Deviation);
        Assert.Contains("已扩展", timing.ScaleLabel);
        Assert.Equal(.75, right.ImpulseResponse[960]);
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(16000)]
    public void LowCutAndSampleRateLimitTheBand(int rate)
    {
        var left = Ear(ChannelSide.Left, rate);
        left.ImpulseResponse[left.ImpulsePeakIndex] = 1;
        left.ImpulseResponse[left.ImpulsePeakIndex+1] = -1;
        var trace = Assert.Single(ReportTiming.Create(left,null)!.Traces);
        Assert.InRange(trace.Runs[0][0].Hz, 40 / .12, 335);
        double upper = Math.Min(10000, rate * .35);
        Assert.InRange(trace.Runs[^1][^1].Hz, upper - 6, upper);
    }
}
