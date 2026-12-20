using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public class EqOptimizerTests
{
    private static CurvePoint[] MakeBaseTarget()
    {
        var grid = FrequencyCurve.CreateLogGrid(480);
        var pts = grid.Select(f =>
        {
            double db = 4.0 / (1 + Math.Pow(120 / f, 1.8))        // bass shelf
                        + 2.0 * Math.Exp(-Math.Pow(Math.Log2(f / 3000) / 0.8, 2)) // ear gain bump
                        - 2.5 * Math.Exp(-Math.Pow(Math.Log2(f / 4500) / 0.6, 2)); // dip
            return new CurvePoint(f, db);
        }).ToList();
        return FrequencyCurve.NormalizeAt(pts).ToArray();
    }

    private static CurvePoint[] MakeMeasured(CurvePoint[] target)
    {
        // measured = target minus an EQ-able coloration (opposite sign of what fit should apply)
        var source = new List<EqBand>
        {
            new() { Type = EqBandType.LowShelf, Frequency = 110, GainDb = -3.0, Q = 0.7 },
            new() { Type = EqBandType.Peak, Frequency = 1300, GainDb = 3.0, Q = 1.1 },
            new() { Type = EqBandType.Peak, Frequency = 4000, GainDb = -2.0, Q = 1.0 },
            new() { Type = EqBandType.HighShelf, Frequency = 7000, GainDb = 1.5, Q = 0.7 },
        };
        var grid = target.Select(p => p.Frequency).ToArray();
        var correction = EqMath.EvaluateDb(source, grid, 48000);
        var m = grid.Select((f, i) => new CurvePoint(f, target[i].ValueDb - correction[i])).ToList();
        return FrequencyCurve.NormalizeAt(m).ToArray();
    }

    [Theory]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    public void Fit_RespectsBandLimitAndImprovesResidual(int maxBands)
    {
        var target = MakeBaseTarget();
        var measured = MakeMeasured(target);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = EqOptimizer.Fit(measured, target, new EqFitOptions { MaxBands = maxBands, SampleRate = 48000 });
        sw.Stop();
        Assert.True(result.Bands.Count <= maxBands);
        Assert.True(result.Bands.Count >= Math.Min(3, maxBands));
        Assert.True(result.AfterWeightedRmsDb < result.BeforeWeightedRmsDb - 0.8, $"{maxBands} bands: before {result.BeforeWeightedRmsDb:0.00}, after {result.AfterWeightedRmsDb:0.00}");
        Assert.True(result.AfterWeightedRmsDb < 1.2, $"{maxBands} bands residual {result.AfterWeightedRmsDb:0.00} dB");
        foreach (var b in result.Bands)
        {
            if (b.Type == EqBandType.Peak)
            {
                Assert.InRange(b.Frequency, 30, 10000);
                Assert.InRange(b.Q, 0.4, b.Frequency > 6000 ? 2.5 : 4.0);
                Assert.InRange(b.GainDb, -10, 10);
            }
            else if (b.Type == EqBandType.LowShelf) { Assert.InRange(b.Frequency, 30, 300); Assert.InRange(b.GainDb, -10, 10); }
            else if (b.Type == EqBandType.HighShelf) { Assert.InRange(b.Frequency, 2000, 10000); Assert.InRange(b.GainDb, -8, 8); }
        }
        Assert.True(result.PreampDb <= 0);
        Assert.True(sw.Elapsed.TotalSeconds < 20, $"fit took {sw.Elapsed.TotalSeconds:0.0}s");
        Assert.True(result.BeforeWeightedRmsDb > 1.2, $"test setup too easy: before={result.BeforeWeightedRmsDb:0.00}");
    }

    [Fact]
    public void Fit_IsDeterministic_AndHonoursLockedBands()
    {
        var target = MakeBaseTarget(); var measured = MakeMeasured(target);
        var locked = new EqBand { Type = EqBandType.Peak, Frequency = 2500, GainDb = 1.0, Q = 1.0, Locked = true };
        var opt = new EqFitOptions { MaxBands = 10, LockedBands = new() { locked } };
        var a = EqOptimizer.Fit(measured, target, opt);
        var b = EqOptimizer.Fit(measured, target, opt);
        Assert.Equal(a.Bands.Count, b.Bands.Count);
        var la = a.Bands.Single(x => x.Locked);
        Assert.Equal(1.0, la.GainDb, 9);
        Assert.Equal(2500, la.Frequency, 9);
        for (int i = 0; i < a.Bands.Count; i++)
        {
            Assert.Equal(a.Bands[i].Type, b.Bands[i].Type);
            Assert.Equal(a.Bands[i].Frequency, b.Bands[i].Frequency, 9);
            Assert.Equal(a.Bands[i].GainDb, b.Bands[i].GainDb, 9);
            Assert.Equal(a.Bands[i].Q, b.Bands[i].Q, 9);
        }
    }
}
