using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public class MeasurementMethodsTests
{
    // 一条直达路径加一条有符号的反射。解析幅度有明显峰谷，不能仅用单位直通自证。
    [Theory]
    [InlineData(44100, .35)]
    [InlineData(48000, -.35)]
    [InlineData(48000, 0)]
    [InlineData(96000, .35)]
    [InlineData(96000, -.35)]
    public void DelayedReflectionMatchesAnalyticMagnitude(int fs, double gain)
    {
        var x = SweepSignal.GenerateLogSweep(fs, 2.8);
        var y = new double[x.Length + fs];
        int start = fs / 3;
        for (int j = 0; j < x.Length; j++)
        {
            y[start+j] += x[j];
            y[start+j+fs/50] += x[j]*gain;
        }
        var time = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(y,x,fs);
        var room = ResponseAnalysis.AnalyzeSweepWithImpulse(y,x,fs);
        Assert.Equal(start, room.CapturePeakIndex);
        Assert.Equal((int)(fs*.55),room.ValidTailSamples);
        foreach (var curve in new[]{time.MagnitudeDb,room.MagnitudeCurve})
        {
            Assert.Contains(curve,p => p.Frequency == 1000 && Math.Abs(p.ValueDb) < 1e-9);
            double Expected(double f) => 10*Math.Log10((1+gain*gain+2*gain*Math.Cos(2*Math.PI*f*.02))/Math.Pow(1+gain,2));
            double[] errors = curve.Where(p => p.Frequency is >= 100 and <= 8000)
                .Select(p => p.ValueDb - Expected(p.Frequency)).ToArray();
            Assert.True(errors.Length > 250);
            Assert.InRange(Math.Sqrt(errors.Average(e => e*e)),0,.05);
            if (gain == 0) Assert.All(curve, p => Assert.InRange(Math.Abs(p.ValueDb),0,.02));
        }
    }

    [Fact]
    public void RealRecordLengthLimitsTailAndSilentCaptureHasNoTiming()
    {
        var sweep = SweepSignal.GenerateLogSweep(48000,1);
        var y = new double[sweep.Length+2500];
        Array.Copy(sweep,0,y,2000,sweep.Length);
        var result = ResponseAnalysis.AnalyzeSweepWithImpulse(y,sweep,48000);
        Assert.Equal(501,result.ValidTailSamples);
        var empty = ResponseAnalysis.AnalyzeSweepWithImpulse(new double[y.Length],sweep,48000);
        Assert.Equal(-1,empty.CapturePeakIndex);
        Assert.Equal(0,empty.ValidTailSamples);
        Assert.Empty(empty.MagnitudeCurve);
        Assert.Empty(ResponseTimeAnalysis.AnalyzeFromCapturedSweep(new double[y.Length],sweep,48000).MagnitudeDb);
        Assert.Equal(501,ResponseTimeAnalysis.AnalyzeFromCapturedSweep(y,sweep,48000).ValidTailSamples);
        y[100] = double.NaN;
        Assert.Throws<ArgumentException>(()=>ResponseTimeAnalysis.AnalyzeFromCapturedSweep(y,sweep,48000));
    }

    [Fact]
    public void ResamplingSuppressesAliasingAndPreservesTime()
    {
        double[] Sine(int hz) => Enumerable.Range(0,9600).Select(i => Math.Sin(2*Math.PI*i*hz/96000)).ToArray();
        var lo = ResponseAnalysis.ResampleReference(Sine(1000),96000,44100);
        var hi = ResponseAnalysis.ResampleReference(Sine(30000),96000,44100);
        foreach (int i in Enumerable.Range(120,lo.Length-240))
        {
            Assert.InRange(Math.Abs(lo[i]-Math.Sin(2*Math.PI*i*1000/44100)),0,.0001);
            Assert.InRange(Math.Abs(hi[i]),0,.0001);
        }
    }

    [Fact]
    public void PhaseSpreadHonorsCircularWrappingDelayAndReversedPolarity()
    {
        static (IReadOnlyList<double>,int) Impulse(int peak,double value)
        {
            var h = new double[5760];
            h[peak]=value;
            return (h,peak);
        }
        Assert.Null(ResponseAnalysis.RepeatPhaseSpreadP95([Impulse(30,1)],48000));
        Assert.Null(ResponseAnalysis.RepeatPhaseSpreadP95([Impulse(30,1),Impulse(60,0)],48000));
        Assert.InRange(ResponseAnalysis.RepeatPhaseSpreadP95([Impulse(30,1),Impulse(36,2)],48000)!.Value,0,.001);
        Assert.True(ResponseAnalysis.RepeatPhaseSpreadP95([Impulse(30,1),Impulse(36,-1)],48000)>90);
    }
}
