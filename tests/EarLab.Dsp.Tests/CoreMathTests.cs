using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public class CoreMathTests
{
    [Fact]
    public void CalibrationParser_ParsesSyntheticMicFile_With481Points()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 481; i++)
        {
            double f = 20.0 * Math.Pow(1000.0, i / 480.0);
            double db = 1.0 * Math.Cos(i / 40.0) - 0.25 * Math.Sin(i / 25.0);
            sb.AppendLine($"{f:0.######} {db:0.###}");
        }
        string tmp = Path.Combine(Path.GetTempPath(), $"rla_cal_{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(tmp, sb.ToString());
            var result = CalibrationParser.ParseFile(tmp);
            Assert.True(result.Success, string.Join("\n", result.Warnings));
            var p = result.Profile!;
            Assert.Equal(481, p.Points.Count);
            Assert.Equal(20, p.MinFrequency, 3);
            Assert.Equal(20000, p.MaxFrequency, 3);
            Assert.True(p.Points[0].ValueDb > 0.6);
            Assert.True(p.Points.Min(x => x.ValueDb) < -0.8);
            Assert.Equal(64, p.Sha256.Length);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void Calibration_Apply_AddsAndSubtractsCorrection()
    {
        var parsed = CalibrationParser.Parse("100 1.0\n1000 2.0\n10000 -1.0\n20000 0.0\n", "unit");
        Assert.True(parsed.Success);
        var curve = new List<CurvePoint> { new(100, 10), new(1000, 10) };
        var add = CalibrationCurve.Apply(curve, parsed.Profile);
        Assert.Equal(11.0, add[0].ValueDb, 6);
        Assert.Equal(12.0, add[1].ValueDb, 6);
        parsed.Profile!.Invert = true;
        var sub = CalibrationCurve.Apply(curve, parsed.Profile);
        Assert.Equal(9.0, sub[0].ValueDb, 6);
        Assert.Equal(8.0, sub[1].ValueDb, 6);
    }

    [Fact]
    public void FrequencyCurve_NormalizeAndInterpolateInLogSpace()
    {
        var pts = new List<CurvePoint> { new(20, 6), new(200, 3), new(2000, 0), new(20000, -3) };
        var norm = FrequencyCurve.NormalizeAt(pts, 1000);
        Assert.Equal(0.0, FrequencyCurve.InterpolateLog(norm, 1000), 6);
        // geometric mean of 100 and 1000 is sqrt(100000) ~= 316.23 Hz
        var lin = new List<CurvePoint> { new(100, 0), new(1000, 10) };
        Assert.Equal(5.0, FrequencyCurve.InterpolateLog(lin, Math.Sqrt(100000)), 6);
    }

    [Fact]
    public void FrequencyCurve_Smoothing_TamesNarrowSpikeAndKeepsBroadTilt()
    {
        var grid = FrequencyCurve.CreateLogGrid(480);
        var pts = grid.Select(f => new CurvePoint(f, -0.5 * Math.Log2(f / 1000.0) + (Math.Abs(Math.Log2(f / 3000)) < 0.01 ? 12.0 : 0))).ToList();
        var smooth = FrequencyCurve.SmoothFractionalOctave(pts, 6);
        Assert.Equal(480, smooth.Count);
        var norm = FrequencyCurve.NormalizeAt(pts, 1000);
        double spike = FrequencyCurve.InterpolateLog(smooth, 3000);
        double baseline = -0.5 * Math.Log2(3000.0 / 1000.0);
        double normAt3k = FrequencyCurve.InterpolateLog(FrequencyCurve.NormalizeAt(smooth, 1000), 3000);
        Assert.True(spike - normAt3k < 3.0, $"narrow spike should be smoothed, got {spike - normAt3k:0.00} dB");
        Assert.InRange(normAt3k, baseline - 2.0, baseline + 2.0);
    }

    [Fact]
    public void Biquad_PeakAndShelves_HaveExpectedMagnitudeAndStability()
    {
        var peak = new EqBand { Type = EqBandType.Peak, Frequency = 1000, GainDb = 6, Q = 2.0 };
        var bq = Biquad.Create(peak, 48000);
        Assert.Equal(6.0, 20 * Math.Log10(bq.Magnitude(1000, 48000)), 4);
        Assert.Equal(0.0, 20 * Math.Log10(bq.Magnitude(20, 48000)), 0.2);
        var low = new EqBand { Type = EqBandType.LowShelf, Frequency = 120, GainDb = 5, Q = 0.7 };
        var bql = Biquad.Create(low, 48000);
        Assert.Equal(5.0, 20 * Math.Log10(bql.Magnitude(20, 48000)), 0.6);
        Assert.Equal(0.0, 20 * Math.Log10(bql.Magnitude(10000, 48000)), 0.4);
        var high = new EqBand { Type = EqBandType.HighShelf, Frequency = 5000, GainDb = -4, Q = 0.7 };
        var bqh = Biquad.Create(high, 48000);
        Assert.Equal(-4.0, 20 * Math.Log10(bqh.Magnitude(20000, 48000)), 0.8);
        Assert.Equal(0.0, 20 * Math.Log10(bqh.Magnitude(50, 48000)), 0.4);
        // direct-form processing matches magnitude for a sine after settling
        var test = new EqBand { Type = EqBandType.Peak, Frequency = 1000, GainDb = 6, Q = 1.5 };
        var proc = Biquad.Create(test, 48000);
        var sine = Enumerable.Range(0, 48000).Select(i => Math.Sin(2 * Math.PI * 1000 * i / 48000.0)).ToArray();
        var y = sine.Select(x => proc.Process(x)).ToArray();
        double rmsIn = Math.Sqrt(sine.Skip(12000).Average(x => x * x));
        double rmsOut = Math.Sqrt(y.Skip(12000).Average(x => x * x));
        Assert.Equal(20 * Math.Log10(rmsOut / rmsIn), 20 * Math.Log10(proc.Magnitude(1000, 48000)), 2);
    }

    [Fact]
    public void EqMath_SafePreamp_PreventsClippingAndApoExportMatchesEnabledBands()
    {
        var bands = new List<EqBand>
        {
            new() { Type = EqBandType.LowShelf, Frequency = 105, GainDb = 5.5, Q = 0.71 },
            new() { Type = EqBandType.Peak, Frequency = 1200, GainDb = 4, Q = 1.2 },
            new() { Type = EqBandType.Peak, Frequency = 3000, GainDb = -2, Q = 1.0, Enabled = false },
        };
        double pre = EqMath.ComputeSafePreampDb(bands, 48000);
        Assert.True(pre < 0);
        var grid = FrequencyCurve.CreateLogGrid(480);
        var peakBoost = EqMath.EvaluateDb(bands, grid, 48000).Max();
        Assert.True(peakBoost + pre <= 0.0001, $"preamp {pre} does not cover peak {peakBoost}");
        string text = ApoExporter.BuildParametric(bands, pre, "test");
        Assert.Contains("# test", text);
        Assert.Contains("Preamp: ", text);
        Assert.Contains("LSC Fc 105 Hz Gain 5.5 dB Q 0.71", text);
        Assert.Contains("PK Fc 1200 Hz Gain 4 dB Q 1.2", text);
        Assert.DoesNotContain("Fc 3000", text);
    }
}
