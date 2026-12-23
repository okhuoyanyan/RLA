using System.Text.Json;
using EarLab.App.Audio;

namespace EarLab.App.Tests;

public class CaptureDiagnosticsTests
{
    private static MeasurementResult Analyze(double[] data, bool reserved = true, int rate = 48000)
    {
        var result = new MeasurementResult { CaptureSampleRate = rate };
        new AudioService().ApplyCalibrationAndQuality(result, null, data, reserved);
        return result;
    }

    [Theory]
    [InlineData(.99996948)]
    [InlineData(-.99728394)]
    public void OnlyIsolatedFirstSampleIsExcluded(double first)
    {
        var data = new double[96000];
        data[0] = first;
        data[1000] = .029;
        data[50000] = -.42;
        var before = (double[])data.Clone();
        var result = Analyze(data);
        Assert.Equal(before, data);
        Assert.False(result.Clipping);
        Assert.Equal(20 * Math.Log10(.42), result.PeakDb, 8);
        Assert.Equal(20 * Math.Log10(Math.Abs(first)), result.ExcludedFirstSampleDb!.Value, 8);
        Assert.Contains(result.Warnings, w => w.Contains("孤立尖峰"));
        var unreserved = Analyze(data, false);
        Assert.True(unreserved.Clipping);
        Assert.Null(unreserved.NoiseRms20HzTo20KHzDb);
        Assert.Null(unreserved.ExcludedFirstSampleDb);
        Assert.Equal(unreserved.SnrDb, result.SnrDb);
        Assert.True(Analyze(data[..24000]).Clipping);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4800, .04)]
    [InlineData(4801, -.999)]
    [InlineData(50000, .997)]
    [InlineData(95999, 1)]
    public void OtherPeaksStillTriggerClipping(int index, double value)
    {
        var data = new double[96000];
        data[0] = -1;
        data[index] = value;
        var result = Analyze(data);
        Assert.True(result.Clipping);
        Assert.Equal(index > 4800, result.ExcludedFirstSampleDb.HasValue);
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(96000)]
    [InlineData(192000)]
    public void BandValueOmitsDcAndUltrasoundWithoutChangingFullBandMetrics(int rate)
    {
        var data = new double[rate * 2];
        for (int i = (int)(rate * .22); i < (int)(rate * .42); i++)
            data[i] = .01 + .001 * Math.Sin(2 * Math.PI * 1000 * i / rate) + .01 * Math.Sin(2 * Math.PI * 22000 * i / rate);
        Array.Fill(data, .2, rate, rate / 2);
        var result = Analyze(data, true, rate);
        var reference = Analyze(data, false, rate);
        Assert.Equal(-63.0103, result.NoiseRms20HzTo20KHzDb!.Value, 3);
        Assert.Equal(reference.NoiseFloorDb, result.NoiseFloorDb);
        Assert.Equal(reference.SnrDb, result.SnrDb);
        Assert.Equal(reference.Quality, result.Quality);
        new AudioService().ApplyCalibrationAndQuality(result, null);
        Assert.Equal(-63.0103, result.NoiseRms20HzTo20KHzDb!.Value, 3);
    }

    [Fact]
    public void NoInventedDataForLegacyOrLimitedBandwidth()
    {
        var old = JsonSerializer.Deserialize<MeasurementResult>("{}")!;
        Assert.Null(old.ExcludedFirstSampleDb);
        Assert.Null(old.NoiseRms20HzTo20KHzDb);
        var data = new double[64000];
        data[0] = .99;
        var limited = Analyze(data, true, 32000);
        Assert.Null(limited.NoiseRms20HzTo20KHzDb);
        Assert.Null(limited.ExcludedFirstSampleDb);
        Assert.Equal(20 * Math.Log10(.99), limited.PeakDb, 8);
    }
}
