using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public sealed class WelchAlignmentTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static double[] Pad(double[] signal, int rate)
    {
        int start = (int)(.45 * rate) + 173;
        var y = new double[start + signal.Length + (int)(.3 * rate)];
        signal.CopyTo(y, start);
        y[rate/5] = -.98;
        y[start+rate/20] = .9;
        y[^100] = .8;
        return y;
    }

    [Theory]
    [InlineData(48000,48000)]
    [InlineData(44100,48000)]
    [InlineData(48000,44100)]
    public void PaddedLoopbackIgnoresStartupAndTail(int sourceRate, int captureRate)
    {
        var x = SweepSignal.GeneratePinkNoise(sourceRate, 6);
        var received = ResponseAnalysis.ResampleReference(x, sourceRate, captureRate);
        var y = Pad(received.Select(v => -.31*v + .01).ToArray(), captureRate);
        var original = y.ToArray();
        var measured = ResponseAnalysis.AnalyzeWelchNoise(y, captureRate, x, sourceRate);
        Assert.NotEmpty(measured);
        Assert.Equal(original, y);
        double rms = Math.Sqrt(measured.Where(p => p.Frequency is >= 100 and <= 8000).Average(p => p.ValueDb*p.ValueDb));
        output.WriteLine($"直通未平滑 RMS {rms:G5} dB");
        Assert.True(rms < .001, $"直通未平滑 RMS {rms:F6} dB");
    }

    [Fact]
    public void DifferentRateKnownEqWithClockError()
    {
        const int sourceRate = 44100, rate = 48000;
        EqBand[] bands = [
            new() { Type = EqBandType.LowShelf, Frequency = 150, Q = .7, GainDb = 6 },
            new() { Type = EqBandType.Peak, Frequency = 2500, Q = 2, GainDb = -5 },
            new() { Type = EqBandType.HighShelf, Frequency = 6000, Q = .7, GainDb = 3 }];
        var x = SweepSignal.GeneratePinkNoise(sourceRate, 4);
        var signal = EqTimeDomain.Apply(x, bands, sourceRate);
        // 实际每秒多采 5 点，但设备仍报告 48 kHz，约 +104 ppm。
        var y = Pad(ResponseAnalysis.ResampleReference(signal, sourceRate, rate + 5), rate);
        var actual = ResponseAnalysis.AnalyzeWelchNoise(y, rate, x, sourceRate);
        Assert.NotEmpty(actual);
        var grid = actual.Select(p => p.Frequency).ToArray();
        var eq = EqMath.EvaluateDb(bands, grid, sourceRate);
        var expected = FrequencyCurve.NormalizeAt(grid.Select((f,i) => new CurvePoint(f,eq[i])).ToList());
        double rms = Math.Sqrt(actual.Zip(expected).Where(p => p.First.Frequency is >= 100 and <= 8000)
            .Average(p => Math.Pow(p.First.ValueDb - p.Second.ValueDb,2)));
        output.WriteLine($"已知 EQ 未平滑 RMS {rms:G5} dB");
        Assert.True(rms < .15, $"已知 EQ 未平滑 RMS {rms:F4} dB");
    }

    [Theory]
    [InlineData(48024, 15, -12)]
    [InlineData(47976, -16, 12)]
    public void StrongColourationAndDriftStillMatch(int physicalRate, double bass, double treble)
    {
        const int rate = 48000;
        EqBand[] bands = [
            new() { Type = EqBandType.LowShelf, Frequency = 160, Q = .7, GainDb = bass },
            new() { Type = EqBandType.Peak, Frequency = 2900, Q = 2, GainDb = 15 },
            new() { Type = EqBandType.HighShelf, Frequency = 6000, Q = .7, GainDb = treble }];
        var x = SweepSignal.GeneratePinkNoise(rate, 4, rms:.01);
        var y = Pad(ResponseAnalysis.ResampleReference(EqTimeDomain.Apply(x,bands,rate),rate,physicalRate), rate);
        var actual = ResponseAnalysis.AnalyzeWelchNoise(y,rate,x,rate);
        Assert.NotEmpty(actual);
        var grid = actual.Select(p => p.Frequency).ToArray();
        var eq = EqMath.EvaluateDb(bands,grid,rate);
        var expected = FrequencyCurve.NormalizeAt(grid.Select((f,i) => new CurvePoint(f,eq[i])).ToList());
        double rms = Math.Sqrt(actual.Zip(expected).Where(p => p.First.Frequency is >= 100 and <= 8000)
            .Average(p => Math.Pow(p.First.ValueDb - p.Second.ValueDb,2)));
        output.WriteLine($"强偏色未平滑 RMS {rms:G5} dB");
        Assert.True(rms < .35, $"强偏色未平滑 RMS {rms:F4} dB");
    }

    [Fact]
    public void InvalidOrMissingSignalDoesNotReturnAFlatResponse()
    {
        const int rate = 48000;
        var x = SweepSignal.GeneratePinkNoise(rate, 4);
        Assert.Empty(ResponseAnalysis.AnalyzeWelchNoise(new double[x.Length], rate, x, rate));
        Assert.Empty(ResponseAnalysis.AnalyzeWelchNoise(SweepSignal.GeneratePinkNoise(rate,4,1234), rate, x, rate));
        Assert.Empty(ResponseAnalysis.AnalyzeWelchNoise(Pad(x[..^24000],rate), rate, x, rate));
        var y = Pad(x,rate);
        Array.Clear(y, 2*rate, rate/4);
        Assert.Empty(ResponseAnalysis.AnalyzeWelchNoise(y, rate, x, rate));
        y[0] = double.NaN;
        Assert.Throws<ArgumentException>(() => ResponseAnalysis.AnalyzeWelchNoise(y, rate, x, rate));
    }
}
