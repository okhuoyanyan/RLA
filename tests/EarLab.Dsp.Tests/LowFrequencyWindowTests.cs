using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public class LowFrequencyWindowTests
{
    const int Fs = 48000, Half = 7200;

    [Fact]
    public void TwoPoleHighPassTracksAnalyticBassAndPreservesOriginalUpperBandAndTimeData()
    {
        var sweep = SweepSignal.GenerateLogSweep(Fs, 2);
        var captured = new double[sweep.Length + 2 * Half];
        sweep.CopyTo(captured, Half);
        double a = Math.Exp(-2 * Math.PI * 40 / Fs);
        for (int stage = 0; stage < 2; stage++)
        {
            double low = 0;
            for (int i = 0; i < captured.Length; i++)
            {
                low += (1 - a) * (captured[i] - low);
                captured[i] -= low;
            }
        }
        double Gain(double hz)
        {
            double s = 2 * Math.Sin(Math.PI * hz / Fs);
            return 20 * Math.Log10(a * a * s * s / ((1 - a) * (1 - a) + a * s * s));
        }
        var time = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(captured, sweep, Fs);
        // 非默认参数，折算为采样点后仍恰好是原来的 5760 点。
        var original = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(captured, sweep, Fs, 120.001);
        Assert.True(time.ExtendedBassWindow);
        Assert.False(original.ExtendedBassWindow);
        Assert.Equal(original.MagnitudeDb.Select(p => p.Frequency), time.MagnitudeDb.Select(p => p.Frequency));
        AssertSame(original.MagnitudeDb.Where(p => p.Frequency >= 100), time.MagnitudeDb.Where(p => p.Frequency >= 100));
        Assert.Equal(original.ImpulseResponse, time.ImpulseResponse);
        AssertSame(original.PhaseDegrees, time.PhaseDegrees);
        AssertSame(original.GroupDelayMs, time.GroupDelayMs);
        Assert.Equal(original.Decay.LevelsDb, time.Decay.LevelsDb);
        double Error(SweepTimeAnalysis result) => result.MagnitudeDb.Where(p => p.Frequency <= 60)
            .Max(p => Math.Abs(p.ValueDb - (Gain(p.Frequency) - Gain(1000))));
        Assert.InRange(Error(time), 0, .3);
        Assert.True(Error(time) < Error(original));
    }

    [Theory]
    [InlineData(Half - 1, Half, false)]
    [InlineData(Half, Half - 1, false)]
    [InlineData(Half, Half, true)]
    public void LateReflectionNeedsRealMarginsAndDoesNotChangeSpeaker(int before, int after, bool extend)
    {
        var sweep = SweepSignal.GenerateLogSweep(Fs, 1);
        var captured = new double[before + sweep.Length + after];
        for (int i = 0; i < sweep.Length; i++)
        {
            captured[before + i] += sweep[i];
            captured[before + i + Fs / 10] += .3 * sweep[i];
        }
        var time = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(captured, sweep, Fs);
        var speaker = ResponseAnalysis.AnalyzeSweepWithImpulse(captured, sweep, Fs);
        var original = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(captured, sweep, Fs, 120.001);
        Assert.Equal(extend, time.ExtendedBassWindow);
        AssertSame(original.MagnitudeDb, speaker.MagnitudeCurve);
        if (!extend) AssertSame(original.MagnitudeDb, time.MagnitudeDb);
        else
        {
            double Difference(double hz) => time.MagnitudeDb.MinBy(p => Math.Abs(p.Frequency - hz))!.ValueDb
                - original.MagnitudeDb.MinBy(p => Math.Abs(p.Frequency - hz))!.ValueDb;
            Assert.InRange(Difference(50), 1.8, 2.5);
            Assert.InRange(Difference(80), .8, 1.5);
            Assert.Equal(0, Difference(100));
        }
    }

    [Fact]
    public void LimitedSweepWithoutOneKhzAnchorKeepsOriginalCurve()
    {
        var sweep = SweepSignal.GenerateLogSweep(Fs, 1, f2: 300);
        var captured = new double[sweep.Length + 2 * Half];
        sweep.CopyTo(captured, Half);
        var time = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(captured, sweep, Fs);
        Assert.False(time.ExtendedBassWindow);
        AssertSame(ResponseAnalysis.AnalyzeSweepWithImpulse(captured, sweep, Fs).MagnitudeCurve, time.MagnitudeDb);
    }

    static void AssertSame(IEnumerable<CurvePoint> expected, IEnumerable<CurvePoint> actual) =>
        Assert.Equal(expected.Select(p => (p.Frequency, p.ValueDb)), actual.Select(p => (p.Frequency, p.ValueDb)));
}
