using EarLab.App.Audio;
using EarLab.App.Services;

namespace EarLab.App.Tests;

public sealed class ReportTimingTests
{
    private static MeasurementResult Ear(ChannelSide side)
    {
        var ir = new double[5760];
        ir[1440] = 1;
        return new()
        {
            Side = side, Quality = "Good", ModeCode = "M1", HasSignal = true, SnrDb = 60,
            OutputSampleRate = 48000, ImpulsePeakIndex = 1440, ImpulseResponse = ir.ToList(),
            PhaseDegrees = [new(500,0), new(2000,0)], GroupDelayMs = [new(1000,999)]
        };
    }

    [Fact]
    public void FlatLeftAndAllPassRightHaveSeparateReadings()
    {
        var left = Ear(ChannelSide.Left);
        var right = Ear(ChannelSide.Right);
        const double a = .96;
        right.ImpulseResponse[1440] = -a;
        for (int i=1; i<=1500; i++)
            right.ImpulseResponse[1440+i] = (1-a*a)*Math.Pow(a,i-1);
        var timing = ReportTiming.Create(left,right)!;
        Assert.Equal(2, timing.Traces.Length);
        Assert.Contains("左耳各频点偏离均小于", timing.Summary);
        Assert.Contains("右耳约 100 Hz（+", timing.Summary);
        Assert.InRange(timing.Traces[1].Deviation,.80,.92);
        Assert.DoesNotContain("999", timing.Summary);
        Assert.Contains("500–2000 Hz", timing.Detail);
        Assert.Contains("不能据此判断音质或混响", timing.Detail);
    }

    [Fact]
    public void NoSegmentSpansTheFourKhzNull()
    {
        var m = Ear(ChannelSide.Right);
        m.ImpulseResponse[1446] = 1;
        var trace = Assert.Single(ReportTiming.Create(null,m)!.Traces);
        Assert.Contains(trace.Runs, run => run[^1].Hz < 4000);
        Assert.Contains(trace.Runs, run => run[0].Hz > 4000);
        Assert.All(trace.Runs, run => Assert.True(run[^1].Hz < 4000 || run[0].Hz > 4000));
    }

    [Fact]
    public void RejectInvalidEvidenceWithoutSuppressingOtherEar()
    {
        Assert.Null(ReportTiming.Create(null,null));
        var left = Ear(ChannelSide.Left);
        var right = Ear(ChannelSide.Right);
        right.ModeCode = "M2";
        var flat = ReportTiming.Create(left,right)!;
        Assert.Single(flat.Traces);
        Assert.DoesNotContain("最大偏离",flat.Summary);
        Assert.Null(ReportTiming.Create(null,left));
        left.SnrDb = 19;
        Assert.Null(ReportTiming.Create(left,right));
        left.SnrDb = 60;
        left.ImpulseResponse[0] = double.NaN;
        Assert.Null(ReportTiming.Create(left,null));
        left.ImpulseResponse[0] = 0;
        left.PhaseDegrees.Clear();
        Assert.Null(ReportTiming.Create(left,null));
    }
}
