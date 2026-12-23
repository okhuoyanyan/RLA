using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class TimePhaseInputTests
{
    private static MeasurementResult Ear(ChannelSide side)
    {
        double[] samples = new double[5760];
        samples[1440] = 1;
        if (side == ChannelSide.Right) samples[2880] = .4;
        return new MeasurementResult
        {
            Side = side, HasSignal = true, ModeCode = "M1", SnrDb = 60, CaptureSampleRate = 48000,
            ImpulseWindow = CsdInput.HannWindow, ImpulseResponse = samples.ToList(), ImpulsePeakIndex = 1440,
            PhaseDegrees = [new(500, 0), new(1000, 0), new(2000, 0)]
        };
    }

    [Fact]
    public void SideSpecificCopiesCorrectHannWithoutTouchingTheArchive()
    {
        var left = Ear(ChannelSide.Left);
        var right = Ear(ChannelSide.Right);
        var a = CsdInput.Diagnose(left, CsdInput.For(left))!;
        var b = CsdInput.Diagnose(right, CsdInput.For(right))!;
        Assert.Equal(0, a.Measured[2880]);
        Assert.Equal(.20, b.Measured[2880] / b.Measured[1440], 3);
        Assert.Equal(.4, right.ImpulseResponse[2880]);
        right.ImpulseWindow = null;
        right.ModeLabel = "M1 扫频";
        right.WavPath = "offline.wav";
        Assert.Equal(b.Measured, CsdInput.For(right));
        var grids = new[] { b.Measured, b.Minimum, b.Excess }
            .Select(ir => ResponseTimeAnalysis.ComputeCumulativeSpectralDecay(ir, b.Origin, b.Rate,
                40, 40, 41, 81, 60, 300, true, 38)).ToArray();
        Assert.All(grids, grid =>
        {
            Assert.NotEmpty(grid.LevelsDb);
            Assert.Equal(grids[0].TimesMs, grid.TimesMs);
            Assert.Equal(grids[0].FrequenciesHz, grid.FrequenciesHz);
            Assert.Equal(grids[0].Method, grid.Method);
        });
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    [InlineData(192000)]
    public void DelayedSweepWithoutDeviceDoesNotAcquireExcess(int rate)
    {
        var m = Ear(ChannelSide.Left);
        m.CaptureSampleRate = rate;
        var sweep = SweepSignal.GenerateLogSweep(rate, 1.5);
        var captured = new double[4800+sweep.Length];
        sweep.CopyTo(captured, 2400);
        var result = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(captured, sweep, rate, 120);
        m.ImpulseResponse = result.ImpulseResponse;
        m.ImpulsePeakIndex = result.ImpulsePeakIndex;
        m.PhaseDegrees = result.PhaseDegrees;
        var estimate = CsdInput.Diagnose(m, CsdInput.For(m))!;
        double peak = estimate.Delay.Max(d => Math.Abs(d.Milliseconds!.Value));
        Assert.True(estimate.Delay.First().Hz < 500 && estimate.Delay.Last().Hz > 9900);
        Assert.True(peak < .02, $"最大偏差 {peak} ms");
    }

    [Theory]
    [InlineData(16384)]
    [InlineData(23040)]
    public void OldAndFullLength192kHannCapturesShareThePeakReference(int length)
    {
        var m = Ear(ChannelSide.Left);
        m.CaptureSampleRate = 192000;
        m.ImpulsePeakIndex = length / 4;
        m.ImpulseResponse = new double[length].ToList();
        m.ImpulseResponse[m.ImpulsePeakIndex] = -1;
        var input = CsdInput.For(m);
        Assert.NotSame(m.ImpulseResponse,input);
        Assert.InRange(input[m.ImpulsePeakIndex],-2,-1.99);
        Assert.Equal(-1,m.ImpulseResponse[m.ImpulsePeakIndex]);
        var estimate = CsdInput.Diagnose(m,input)!;
        Assert.Equal(length,estimate.Measured.Length);
        Assert.All(estimate.ExcessAngles,p=>Assert.Equal(180,p.Degrees!.Value,6));
        Assert.All(estimate.Delay,p=>Assert.Equal(0,p.Milliseconds!.Value,6));
    }

    [Fact]
    public void SparseStoredDelayNeverBridgesMaskedRegions()
    {
        DelaySample[] mask = [new(100,0),new(200,.1),new(300,null),new(400,.2),new(500,.3)];
        CurvePoint[] raw = [new(50,0),new(100,1),new(150,2),new(450,3),new(500,double.NaN),new(550,4)];
        var points = CsdInput.MaskStoredDelay(raw,mask).ToArray();
        Assert.Equal(new double?[] {1,2,null,3,null},points.Select(p=>p.Milliseconds));
        Assert.Equal(300,points[2].Hz);
    }

    [Fact]
    public void PhaseChartBreaksAcrossWraps()
    {
        Assert.False(Views.TimeDiagnosticPlot.ConnectAngle(-179,179));
        Assert.False(Views.TimeDiagnosticPlot.ConnectAngle(176,-175));
        Assert.True(Views.TimeDiagnosticPlot.ConnectAngle(-5,4));
    }

    [Fact]
    public void NoAnalysisForMissingPhaseWeakSignalOrM2()
    {
        var m = Ear(ChannelSide.Left);
        var ir = CsdInput.For(m);
        m.HasSignal = false;
        Assert.Null(CsdInput.Diagnose(m, ir));
        m.HasSignal = true;
        m.Clipping = true;
        Assert.Null(CsdInput.Diagnose(m, ir));
        m.Clipping = false;
        m.ModeCode = "M2";
        Assert.Null(CsdInput.Diagnose(m, ir));
        m.ModeCode = "M1";
        m.PhaseDegrees.Clear();
        Assert.Null(CsdInput.Diagnose(m, ir));
    }
}
