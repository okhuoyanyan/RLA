using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public class SealRetakeTests
{
    private static MeasurementResult Sweep(double drop = -15)
    {
        var points = FrequencyCurve.CreateLogGrid()
            .Select(f => new CurvePoint(f, f < 100 ? drop : 0)).ToList();
        return new MeasurementResult
        {
            ModeCode = "M1", HasSignal = true, PeakDb = -12, SnrDb = 18, Quality = "NeedsRetake",
            CaptureSampleRate = 48000, OutputSampleRate = 48000, ImpulseResponse = [0, 1, 0],
            RawUncalibrated = points, RawCalibrated = [.. points], SmoothCalibrated = [.. points],
            CalibrationMinHz = 20, CalibrationMaxHz = 20000
        };
    }

    [Theory]
    [InlineData(-16, 18, "NeedsRetake", true)]
    [InlineData(-14, 19.99, "Usable", true)]
    [InlineData(-9.01, 33, "NeedsRetake", true)]
    [InlineData(-9, 18, "NeedsRetake", false)]
    [InlineData(8, 18, "NeedsRetake", false)]
    [InlineData(10, 35, "Good", false)]
    [InlineData(-16, 20, "Usable", false)]
    [InlineData(-16, 35, "Good", false)]
    public void RequiresBothBassLossAndPoorQuality(double drop, double snr, string quality, bool stop)
    {
        var m = Sweep(drop);
        m.SnrDb = snr;
        m.Quality = quality;
        if (!stop) m.Warnings.Add("提示：40 Hz 相对 500 Hz 低 15 dB，入耳耳机请确认人工耳塞套已密封压紧。");
        string? message = GuidedAutoRunner.SealRetakeMessage(m, "右耳");
        if (!stop) { Assert.Null(message); return; }
        Assert.NotNull(message);
        Assert.StartsWith("右耳", message);
        Assert.Contains("可能漏气", message);
        Assert.Contains("检查密封", message);
        Assert.Contains("保持环境安静", message);
        Assert.Equal(snr < 20, message.Contains("信噪比偏低"));
    }

    [Fact]
    public void RequiresValidSingleSweepAndActualCoverage()
    {
        void Skip(Action<MeasurementResult> change)
        {
            var m = Sweep();
            change(m);
            Assert.Null(GuidedAutoRunner.SealRetakeMessage(m, "左耳"));
        }
        Skip(m => m.ModeCode = "M2");
        Skip(m => m.IsStereoCapture = true);
        Skip(m => m.HasSignal = false);
        Skip(m => m.Clipping = true);
        Skip(m => m.PeakDb = -1.4);
        Skip(m => m.SnrDb = double.NaN);
        Skip(m => m.ImpulseResponse.Clear());
        Skip(m => m.CaptureSampleRate = 800);
        Skip(m => m.RawCalibrated.RemoveAll(p => p.Frequency < 41));
        Skip(m => m.RawUncalibrated.RemoveAll(p => p.Frequency > 490));
        Skip(m => m.RawCalibrated.RemoveAll(p => p.Frequency is > 32 and < 60));
        Skip(m => m.RawCalibrated[45] = new CurvePoint(38, double.NaN));
        Skip(m => m.CalibrationMinHz = 50);
        Skip(m => m.CalibrationMaxHz = 450);
    }
}
