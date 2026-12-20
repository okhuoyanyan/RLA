using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public class ResponseAnalysisTests
{
    private static double[] FilterSignal(double[] input, IEnumerable<EqBand> bands, int fs)
    {
        var procs = bands.Select(b => Biquad.Create(b, fs)).ToArray();
        var output = new double[input.Length];
        for (int i = 0; i < input.Length; i++)
        {
            double x = input[i];
            foreach (var p in procs) x = p.Process(x);
            output[i] = x;
        }
        return output;
    }

    [Fact]
    public void SweepSignal_HasExpectedLengthAndPeak()
    {
        var sweep = SweepSignal.GenerateLogSweep(48000, 2.0, 0.22);
        Assert.Equal(96000, sweep.Length);
        Assert.InRange(sweep.Max(Math.Abs), 0.15, 0.23);
        var pink = SweepSignal.GeneratePinkNoise(48000, 2.0, 42, 0.08);
        Assert.Equal(96000, pink.Length);
        Assert.InRange(ResponseAnalysis.RmsDb(pink), -23.0, -21.0);
    }

    [Fact]
    public void AnalyzeSweep_RecoversKnownBiquadChain()
    {
        const int fs = 48000;
        var bands = new List<EqBand>
        {
            new() { Type = EqBandType.LowShelf, Frequency = 120, GainDb = 4.0, Q = 0.7 },
            new() { Type = EqBandType.Peak, Frequency = 1500, GainDb = -3.0, Q = 1.5 },
            new() { Type = EqBandType.HighShelf, Frequency = 6000, GainDb = 2.0, Q = 0.7 },
        };
        var sweep = SweepSignal.GenerateLogSweep(fs, 3.0, 0.22);
        var filtered = FilterSignal(sweep, bands, fs);
        // prepend ~180 ms latency (capture starts before playback) and append a little tail
        var captured = new double[filtered.Length + 9000 + 12000];
        Array.Copy(filtered, 0, captured, 9000, filtered.Length);
        var measured = ResponseAnalysis.AnalyzeSweep(captured, sweep, fs, windowMs: 120);
        var grid = FrequencyCurve.CreateLogGrid();
        var expected = EqMath.EvaluateDb(bands, grid, fs);
        var expectedCurve = grid.Select((f, i) => new CurvePoint(f, expected[i])).ToList();
        expectedCurve = FrequencyCurve.NormalizeAt(expectedCurve);
        var errs = new List<double>();
        for (int i = 0; i < grid.Length; i++)
        {
            if (grid[i] < 100 || grid[i] > 8000) continue;
            errs.Add(Math.Abs(measured[i].ValueDb - expectedCurve[i].ValueDb));
        }
        double rms = Math.Sqrt(errs.Average(e => e * e));
        double max = errs.Max();
        Assert.True(rms < 0.5, $"sweep deconvolution RMS error {rms:0.00} dB too high (max {max:0.00})");
    }

    [Fact]
    public void AnalyzeWelchNoise_RecoversKnownBiquadChainAcrossClockDrift()
    {
        const int fs = 48000;
        var bands = new List<EqBand>
        {
            new() { Type = EqBandType.LowShelf, Frequency = 120, GainDb = 4.0, Q = 0.7 },
            new() { Type = EqBandType.Peak, Frequency = 1800, GainDb = -4.0, Q = 1.4 },
            new() { Type = EqBandType.HighShelf, Frequency = 6000, GainDb = 2.0, Q = 0.7 },
        };
        var noise = SweepSignal.GeneratePinkNoise(fs, 6.0, 20261216, 0.08);
        var filtered = FilterSignal(noise, bands, fs);
        // simulate slightly different capture clock (+70 ppm) with linear resampling and additive noise
        double ratio = 1.00007;
        int outLen = (int)(filtered.Length * ratio) + 9000;
        var captured = new double[outLen];
        var rng = new Random(7);
        for (int i = 0; i < outLen; i++)
        {
            double src = (i - 4500) / ratio;
            int i0 = (int)Math.Floor(src);
            double frac = src - i0;
            double v = 0;
            if (i0 >= 0 && i0 + 1 < filtered.Length) v = filtered[i0] * (1 - frac) + filtered[i0 + 1] * frac;
            captured[i] = v + (rng.NextDouble() * 2 - 1) * 0.0015;
        }
        var raw = ResponseAnalysis.AnalyzeWelchNoise(captured, fs, noise, fs);
        var measured = FrequencyCurve.SmoothFractionalOctave(raw, 12);
        var grid = FrequencyCurve.CreateLogGrid();
        var expected = EqMath.EvaluateDb(bands, grid, fs);
        var expectedCurve = FrequencyCurve.NormalizeAt(grid.Select((f, i) => new CurvePoint(f, expected[i])).ToList());
        var errs = new List<double>();
        for (int i = 0; i < grid.Length; i++)
        {
            if (grid[i] < 100 || grid[i] > 10000) continue;
            errs.Add(Math.Abs(measured[i].ValueDb - expectedCurve[i].ValueDb));
        }
        double rms = Math.Sqrt(errs.Average(e => e * e));
        Assert.True(rms < 0.6, $"Welch noise error {rms:0.00} dB (max {errs.Max():0.00})");
    }

    [Fact]
    public void ComputeCumulativeSpectralDecay_CapturesDampedResonanceDecay()
    {
        const int fs = 48000;
        int peakIdx = 120;
        int len = peakIdx + (int)(fs * 0.045);
        var ir = new double[len];
        ir[peakIdx] = 1.0;
        // Inject a 3 kHz damped resonance (tau ≈ 1.8 ms)
        for (int i = 0; i < len - peakIdx; i++)
        {
            double t = i / (double)fs;
            ir[peakIdx + i] += 0.28 * Math.Exp(-t / 0.0018) * Math.Sin(2 * Math.PI * 3000 * t);
        }

        var csd = ResponseTimeAnalysis.ComputeCumulativeSpectralDecay(ir, peakIdx, fs, timeSpanMs: 5.0, dynamicRangeDb: 40.0, timeSlices: 40, freqPoints: 120);
        Assert.Equal(120, csd.FrequenciesHz.Count);
        Assert.Equal(40, csd.TimesMs.Count);
        Assert.Equal(40.0, csd.DynamicRangeDb);

        // Locate 3 kHz frequency index and verify its level decays monotonically from t=0 toward t=5ms
        int fIdx = Enumerable.Range(0, csd.FrequenciesHz.Count)
            .OrderBy(i => Math.Abs(csd.FrequenciesHz[i] - 3000.0)).First();
        double at0 = csd.LevelsDb[fIdx][0];
        double atEnd = csd.LevelsDb[fIdx][^1];
        Assert.True(at0 > atEnd + 8.0, $"Expected 3 kHz resonance decay > 8 dB, got {at0:0.0} -> {atEnd:0.0}");
        Assert.All(csd.LevelsDb[fIdx], v => Assert.InRange(v, -40.0, 0.0));
    }

    [Fact]
    public void AverageAlignedImpulseResponses_AlignsShiftsAndReducesNoise()
    {
        const int fs = 48000;
        const int len = 2048;
        var rng = new Random(123);
        var clean = new double[len];
        const int basePeak = 512;
        clean[basePeak] = 1.0;
        for (int i = 0; i < 600; i++)
        {
            double t = i / (double)fs;
            clean[basePeak + i] += 0.35 * Math.Exp(-t / 0.002) * Math.Sin(2 * Math.PI * 2500 * t);
        }

        var captures = new List<(IReadOnlyList<double> Ir, int PeakIndex)>();
        var shifts = new[] { 0, 7, -5 };
        foreach (int sh in shifts)
        {
            var noisy = new double[len];
            for (int i = 0; i < len; i++)
            {
                int src = i - sh;
                double s = (src >= 0 && src < len) ? clean[src] : 0.0;
                noisy[i] = s + (rng.NextDouble() * 2 - 1) * 0.03;
            }
            captures.Add((noisy, basePeak + sh));
        }

        static double TailRms(IReadOnlyList<double> ir, int start, int count)
        {
            double sum = 0;
            for (int i = start; i < start + count; i++) sum += ir[i] * ir[i];
            return Math.Sqrt(sum / count);
        }

        double singleTail = TailRms(captures[0].Ir, 1400, 400);
        var avg = ResponseTimeAnalysis.AverageAlignedImpulseResponses(captures, fs);
        Assert.Equal(3, avg.Count);
        Assert.Equal(len, avg.ImpulseResponse.Count);
        Assert.InRange(avg.ImpulsePeakIndex, basePeak - 1, basePeak + 1);
        double avgTail = TailRms(avg.ImpulseResponse, 1400, 400);
        Assert.True(avgTail < singleTail * 0.78, $"Expected noise reduction after 3x averaging: single={singleTail:0.0000}, avg={avgTail:0.0000}");
    }
}
