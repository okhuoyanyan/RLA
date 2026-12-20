using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public class AutoTuneAndToneTests
{
    private static CurvePoint[] Target()
    {
        var grid = FrequencyCurve.CreateLogGrid(480);
        return FrequencyCurve.NormalizeAt(grid.Select(f =>
        {
            double db = 4.0 / (1 + Math.Pow(120 / f, 1.8)) + 2.0 * Math.Exp(-Math.Pow(Math.Log2(f / 3000) / 0.8, 2)) - 2.5 * Math.Exp(-Math.Pow(Math.Log2(f / 4500) / 0.6, 2));
            return new CurvePoint(f, db);
        }).ToList()).ToArray();
    }

    private static CurvePoint[] Measured(CurvePoint[] target)
    {
        var eq = new List<EqBand>
        {
            new() { Type = EqBandType.LowShelf, Frequency = 110, GainDb = -3.0, Q = 0.7 },
            new() { Type = EqBandType.Peak, Frequency = 1300, GainDb = 3.0, Q = 1.1 },
            new() { Type = EqBandType.Peak, Frequency = 4000, GainDb = -2.0, Q = 1.0 },
            new() { Type = EqBandType.HighShelf, Frequency = 7000, GainDb = 1.5, Q = 0.7 }
        };
        var grid = target.Select(p => p.Frequency).ToArray();
        var corr = EqMath.EvaluateDb(eq, grid, 48000);
        return FrequencyCurve.NormalizeAt(target.Select((p, i) => new CurvePoint(p.Frequency, p.ValueDb - corr[i])).ToList()).ToArray();
    }

    [Fact]
    public void FillBands_UsesAllTwentyWithNonWorseFit()
    {
        var target = Target(); var measured = Measured(target);
        var baseline = EqOptimizer.Fit(measured, target, new EqFitOptions { MaxBands = 20, SampleRate = 48000 });
        var filled = EqOptimizer.Fit(measured, target, new EqFitOptions { MaxBands = 20, SampleRate = 48000, FillBands = true });
        Assert.Equal(20, filled.Bands.Count);
        Assert.True(baseline.Bands.Count <= 20);
        Assert.True(filled.AfterWeightedRmsDb < baseline.AfterWeightedRmsDb + 0.05, $"filled {filled.AfterWeightedRmsDb:0.000} baseline {baseline.AfterWeightedRmsDb:0.000}");
        Assert.True(filled.AfterWeightedRmsDb < filled.BeforeWeightedRmsDb * 0.25);
        Assert.True(filled.PreampDb <= 0);
    }

    [Fact]
    public void WeightedMetric_IsZeroForIdenticalCurves_AndGrowsWithError()
    {
        var target = Target();
        Assert.InRange(EqOptimizer.WeightedRmsDb(target, target), 0, 1e-9);
        var shifted = target.Select(p => new CurvePoint(p.Frequency, p.ValueDb + 1.5)).ToList();
        // flat vertical shift cancels at 1 kHz normalization
        Assert.InRange(EqOptimizer.WeightedRmsDb(shifted, target), 0, 1e-6);
        var tilted = target.Select(p => new CurvePoint(p.Frequency, p.ValueDb + Math.Log2(p.Frequency / 1000.0) * 2.0)).ToList();
        Assert.True(EqOptimizer.WeightedRmsDb(tilted, target) > 1.0);
    }

    [Fact]
    public void ToneSliders_AreIndependentBoundedAndZeroIsIdentity()
    {
        var target = FrequencyCurve.CreateLogGrid(480).Select(f => new CurvePoint(f, 0)).ToList();
        Assert.True(ToneSliderLibrary.All.Count >= 40);
        Assert.Equal(ToneSliderLibrary.All.Count, ToneSliderLibrary.All.Select(s => s.Id).Distinct().Count());
        foreach (var group in new[] { "人声", "鼓组与打击", "吉他与贝斯", "键盘与弦乐", "管乐" })
            Assert.Contains(ToneSliderLibrary.All, s => s.Group == group);
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "男声" && s.Name == "男中音");
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "女声" && s.Name == "女高音");
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "人声四维听感" && s.Name == "肥厚感");
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "人声四维听感" && s.Name == "力量感");
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "人声四维听感" && s.Name == "清晰度");
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "人声四维听感" && s.Name == "齿音" && s.GroupLinkWeight == 0.0);
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "小提琴");
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "中提琴");
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "大提琴");
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "底鼓" && s.Name.Contains("重量感"));
        Assert.Contains(ToneSliderLibrary.All, s => s.Instrument == "钢琴" && s.Name.Contains("光泽"));
        Assert.Equal(5, ToneSliderLibrary.Groups.Count);

        var zero = ToneSliderLibrary.Apply(target, new Dictionary<string, double>());
        for (int i = 0; i < target.Count; i++) Assert.Equal(target[i].ValueDb, zero[i].ValueDb, 9);

        var one = ToneSliderLibrary.Apply(target, new Dictionary<string, double> { ["kick_thump"] = 3.0 });
        Assert.True(FrequencyCurve.InterpolateLog(one, 70) > 2.5);
        Assert.True(FrequencyCurve.InterpolateLog(one, 5000) < 0.2);

        // 旧版单滑杆 ID 映射兼容
        var legacy = ToneSliderLibrary.Apply(target, new Dictionary<string, double> { ["kick"] = 3.0 });
        Assert.True(FrequencyCurve.InterpolateLog(legacy, 70) > 2.5);

        var clamped = ToneSliderLibrary.Apply(target, new Dictionary<string, double> { ["vocal_presence"] = 99.0 });
        Assert.All(clamped, p => Assert.InRange(p.ValueDb, -12.001, 12.001));
        Assert.Contains("底鼓", ToneSliderLibrary.Describe(new Dictionary<string, double> { ["kick_thump"] = 2.0, ["vocal_presence"] = -1.0 }));

        var directBands = ToneSliderLibrary.ToDirectEqBands(new Dictionary<string, double> { ["vocal_sibilance"] = -3.0, ["kick_thump"] = 2.5 });
        Assert.Equal(2, directBands.Count);
        var (lo, hi) = ToneSliderLibrary.GetHighlightBand(ToneSliderLibrary.Find("vocal_sibilance")!);
        Assert.True(lo > 4000 && hi > lo);
    }

    [Fact]
    public void StereoPairFit_ComputesIndependentChannelEqAndBalance()
    {
        var target = Target();
        var left = Measured(target);
        // 模拟右耳总体比左耳轻 2 dB，且 3 kHz 处多出 2.5 dB 峰
        var right = left.Select(p =>
        {
            double peak = 2.5 * Math.Exp(-0.5 * Math.Pow(Math.Log2(p.Frequency / 3000.0) / 0.4, 2));
            return new CurvePoint(p.Frequency, p.ValueDb - 2.0 + peak);
        }).ToArray();

        var (lf, rf, bal, preamp) = EqOptimizer.FitStereoPair(left, right, target, new EqFitOptions { MaxBands = 10, SampleRate = 48000 });
        Assert.True(lf.Bands.Count > 0 && rf.Bands.Count > 0);
        Assert.True(bal > 0.5, $"expected positive balance recommendation when left is louder, got {bal}");
        Assert.True(preamp <= 0);
        string stereoApo = ApoExporter.BuildStereoParametric(lf.Bands, rf.Bands, preamp, "stereo test");
        Assert.Contains("Channel: L", stereoApo);
        Assert.Contains("Channel: R", stereoApo);
    }

    [Fact]
    public void ResponseTimeAnalysis_FindsPhaseDelayAndDecayGrid_OnFilteredSweep()
    {
        const int fs = 48000;
        var bands = new List<EqBand>
        {
            new() { Type = EqBandType.Peak, Frequency = 3000, GainDb = 3.0, Q = 1.2 },
            new() { Type = EqBandType.HighShelf, Frequency = 8000, GainDb = -2.0, Q = 0.7 }
        };
        var sweep = SweepSignal.GenerateLogSweep(fs, 2.5, 0.2);
        var filtered = EqTimeDomain.Apply(sweep, bands, fs);
        var captured = new double[filtered.Length + 9000 + 10000];
        Array.Copy(filtered, 0, captured, 9000, filtered.Length);
        var a = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(captured, sweep, fs, 120);
        Assert.Equal(480, a.MagnitudeDb.Count);
        Assert.True(a.PhaseDegrees.Count > 100);
        Assert.True(a.GroupDelayMs.Count > 100);
        Assert.All(a.GroupDelayMs, p => Assert.InRange(p.ValueDb, -51, 51));
        Assert.NotNull(a.Decay);
        Assert.True(a.ImpulseResponse.Count >= 1024);
        Assert.All(a.ImpulseResponse, v => Assert.True(double.IsFinite(v)));
        Assert.InRange(a.ImpulsePeakIndex, 0, a.ImpulseResponse.Count - 1);
        Assert.True(a.Decay.FrequenciesHz.Count >= 30);
        Assert.True(a.Decay.TimesMs.Count >= 2);
        Assert.Equal(a.Decay.FrequenciesHz.Count, a.Decay.LevelsDb.Count);
        foreach (var row in a.Decay.LevelsDb)
        {
            Assert.Equal(a.Decay.TimesMs.Count, row.Count);
            Assert.All(row, v => Assert.InRange(v, -60.01, 0.01));
            Assert.Contains(row, v => v > -0.5);
        }
    }

    [Fact]
    public void EqTimeDomain_FilteredSweep_MatchesPredictedTransfer()
    {
        const int fs = 48000;
        var bands = new List<EqBand>
        {
            new() { Type = EqBandType.LowShelf, Frequency = 120, GainDb = 3.0, Q = 0.7 },
            new() { Type = EqBandType.Peak, Frequency = 1600, GainDb = -3.0, Q = 1.4 },
            new() { Type = EqBandType.HighShelf, Frequency = 7000, GainDb = 2.0, Q = 0.7 }
        };
        var sweep = SweepSignal.GenerateLogSweep(fs, 2.5, 0.2);
        var filtered = EqTimeDomain.Apply(sweep, bands, fs);
        Assert.Equal(sweep.Length, filtered.Length);
        var captured = new double[filtered.Length + 9000 + 10000];
        Array.Copy(filtered, 0, captured, 9000, filtered.Length);
        var measured = ResponseAnalysis.AnalyzeSweep(captured, sweep, fs, 120);
        var grid = FrequencyCurve.CreateLogGrid();
        var expected = EqMath.EvaluateDb(bands, grid, fs);
        var expectedCurve = FrequencyCurve.NormalizeAt(grid.Select((f, i) => new CurvePoint(f, expected[i])).ToList());
        var measuredNorm = FrequencyCurve.NormalizeAt(measured);
        var errs = new List<double>();
        for (int i = 0; i < grid.Length; i++)
        {
            if (grid[i] < 100 || grid[i] > 8000) continue;
            errs.Add(Math.Abs(FrequencyCurve.InterpolateLog(measuredNorm, grid[i]) - expectedCurve[i].ValueDb));
        }
        Assert.True(Math.Sqrt(errs.Average(e => e * e)) < 0.5);
    }
}