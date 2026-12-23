using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public class SweepBoundaryTests
{
    [Fact]
    public void ReportEdgesReadTheSpectrumAndKeepBothNeighbors()
    {
        const int fs = 48000;
        var sweep = SweepSignal.GenerateLogSweep(fs, 2);
        var captured = new double[sweep.Length + fs];
        // 5 ms 反射使 100 Hz 为谷、8 kHz 和 1 kHz 为峰。8 kHz 附近旧点明显偏低。
        for (int i = 0; i < sweep.Length; i++)
        {
            captured[i] += sweep[i];
            captured[i + fs / 200] += .5 * sweep[i];
        }
        var time = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(captured, sweep, fs);
        var room = ResponseAnalysis.AnalyzeSweepWithImpulse(captured, sweep, fs);
        foreach (var curve in new[] { time.MagnitudeDb, room.MagnitudeCurve })
        {
            Assert.Equal(480, curve.Count);
            Assert.True(curve.Zip(curve.Skip(1)).All(pair => pair.First.Frequency < pair.Second.Frequency));
            Assert.Equal(0, curve.Single(p => p.Frequency == 1000).ValueDb, 8);
            Assert.Equal(20 * Math.Log10(1.0 / 3), curve.Single(p => p.Frequency == 100).ValueDb, .05);
            Assert.Equal(0, curve.Single(p => p.Frequency == 8000).ValueDb, .05);
            var original = FrequencyCurve.CreateLogGrid(fMin: curve[0].Frequency, fMax: curve[^1].Frequency);
            foreach (double hz in new[] { 100, 8000 })
            {
                Assert.Equal(original.Last(f => f < hz), curve.Last(p => p.Frequency < hz).Frequency, 6);
                Assert.Equal(original.First(f => f > hz), curve.First(p => p.Frequency > hz).Frequency, 6);
            }
        }
    }

    [Theory]
    [InlineData(20, 300, true, false)]
    [InlineData(500, 4000, false, false)]
    [InlineData(500, 16000, false, true)]
    public void LimitedSweepIncludesOnlySupportedEdges(double start, double end, bool low, bool high)
    {
        const int fs = 48000;
        var sweep = SweepSignal.GenerateLogSweep(fs, 2, f1: start, f2: end);
        var curve = ResponseAnalysis.AnalyzeSweepWithImpulse(sweep, sweep, fs).MagnitudeCurve;
        Assert.NotEmpty(curve);
        Assert.Equal(low, curve.Any(p => p.Frequency == 100));
        Assert.Equal(high, curve.Any(p => p.Frequency == 8000));
    }
}
