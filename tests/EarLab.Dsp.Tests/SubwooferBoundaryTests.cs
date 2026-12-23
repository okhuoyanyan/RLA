using System.Numerics;

namespace EarLab.Dsp.Tests;

public sealed class SubwooferBoundaryTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(48000, false)]
    [InlineData(44100, true)]
    [InlineData(48000, true)]
    [InlineData(44100, false)]
    public void LowFrequencySweepTracksKnownBandpassAndRelativeDelay(int rate, bool shared)
    {
        var sub = SpeakerLayoutLibrary.Find("2.1").Channels.Single(c => c.IsSubwoofer);
        int channels = shared ? 2 : 6;
        var mode = shared ? SpeakerWiringMode.StereoDacPhysical21 : SpeakerWiringMode.StandardDirect;
        var (audio, sweep, chirp, end) = SpeakerSweep.Build(rate, channels, sub, mode, .1, true);
        Assert.Equal(shared ? 180d : 220d, end);
        double a = Math.Exp(-Math.Tau * 35 / rate), b = Math.Exp(-Math.Tau * 110 / rate);

        // 定位音只走左前箱。共享输出时两路相减提取定位音，右路提供低频信号。
        (double Delay, SweepImpulseResult Impulse) Measure(int delay, bool filter)
        {
            int startup = rate / 3 + 137;
            var mono = new double[audio.Length / channels + startup + delay];
            double low = 0, band = 0;
            for (int i = 0; i < audio.Length / channels; i++)
            {
                int j = i * channels;
                double x = audio[j + (shared ? 1 : 3)];
                mono[startup + i] += audio[j] - (shared ? x : 0);
                low = a * low + (1 - a) * x;
                band = b * band + (1 - b) * (x - low);
                mono[startup + delay + i] += filter ? band : x;
            }
            var result = SpeakerSweep.AnalyzeCapture(mono, rate, sweep, chirp, rate);
            Assert.NotNull(result.DelayMs);
            return (result.DelayMs.Value, result.Impulse);
        }

        // 先验证直通，再比较相同滤波器有无额外延时，避免把滤波相移当成传播延时。
        var direct = Measure(rate / 100, false);
        var baseline = Measure(0, true);
        var delayed = Measure(rate / 100, true);
        output.WriteLine($"直通 {direct.Delay:F5} ms，滤波 {baseline.Delay:F5} ms，滤波并延迟 {delayed.Delay:F5} ms");
        Assert.InRange(Math.Abs(direct.Delay - 10), 0, 1000d / rate);
        Assert.InRange(Math.Abs(delayed.Delay - baseline.Delay - 10), 0, 1000d / rate);

        var (raw, smooth) = SpeakerSweep.PrepareResponse(delayed.Impulse, end, true, null);
        // 串联一阶高通和低通，按递推式的解析传递函数独立计算理论值。
        double Gain(double f)
        {
            var z = Complex.FromPolarCoordinates(1, -Math.Tau * f / rate);
            return 20 * Math.Log10((a * (1 - z) / (1 - a * z) * (1 - b) / (1 - b * z)).Magnitude);
        }
        foreach (var curve in new[] { raw, smooth })
        {
            var errors = curve.Select(p => Math.Abs(p.ValueDb - (Gain(p.Frequency) - Gain(80)))).ToArray();
            double rms = Math.Sqrt(errors.Average(v => v * v));
            output.WriteLine($"{curve.Count} 点 {curve[0].Frequency:F4}–{curve[^1].Frequency:F4} Hz，RMS {rms:F5} dB，最大 {errors.Max():F5} dB");
            Assert.Equal(delayed.Impulse.MagnitudeCurve.Where(p => p.Frequency <= end).Select(p => p.Frequency),
                curve.Select(p => p.Frequency));
            Assert.InRange(curve[0].Frequency, 19.999, 25);
            Assert.InRange(curve[^1].Frequency, end - 4, end);
            Assert.Equal(0, curve.Single(p => p.Frequency == 80).ValueDb, 8);
            Assert.True(rms < .1 && errors.Max() < .5);
        }
    }
}
