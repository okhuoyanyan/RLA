using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace EarLab.Dsp.Tests;

public sealed class WelchIndependentClockTests(Xunit.Abstractions.ITestOutputHelper output)
{
    // 在两种时钟上分别合成同一个连续信号，避免用被测重采样器生成答案。
    // 频率间隔为 1/3 Hz，幅度正比于 1/√f，随机相位由同一固定种子生成。
    private static double[] Synthesize(int rate, int cutoff)
    {
        const int seconds = 3;
        var bins = new Complex[seconds * rate];
        var random = new Random(197702);
        for (int k = 10 * seconds; k <= 20500 * seconds; k++)
        {
            double f = (double)k / seconds;
            var sample = Complex.FromPolarCoordinates(.01 * bins.Length / Math.Sqrt(k), Math.Tau * random.NextDouble());
            if (cutoff > 0) sample /= new Complex(1, f / cutoff);
            bins[k] = sample;
            bins[^k] = Complex.Conjugate(sample);
        }
        Fourier.Inverse(bins, FourierOptions.Matlab);
        return Array.ConvertAll(bins, v => v.Real);
    }

    [Theory]
    [InlineData(44100, 48000, 0, 0)]
    [InlineData(48000, 44100, 0, 0)]
    [InlineData(44100, 48000, 5, 0)]
    [InlineData(48000, 44100, -5, 0)]
    [InlineData(44100, 48000, -5, 1800)]
    [InlineData(48000, 44100, 5, 1800)]
    public void IndependentClocksRecoverRelativeMagnitude(int sourceRate, int reportedRate, int delta, int cutoff)
    {
        var source = Synthesize(sourceRate, 0);
        var received = Synthesize(reportedRate + delta, cutoff);
        var capture = new double[received.Length + reportedRate / 2];
        received.CopyTo(capture, reportedRate / 4 + 31);
        var curve = ResponseAnalysis.AnalyzeWelchNoise(capture, reportedRate, source, sourceRate);
        Assert.NotEmpty(curve);
        Assert.True(curve[0].Frequency <= 30 && curve[^1].Frequency >= 16000);
        Assert.All(curve, p => Assert.True(double.IsFinite(p.ValueDb)));

        // 一阶低通 |H(f)|² = 1/(1+(f/fc)²)，按 1 kHz 归一化。
        double Expected(double f) => cutoff == 0 ? 0 :
            10 * Math.Log10((cutoff * cutoff + 1_000_000d) / (cutoff * cutoff + f * f));
        var errors = curve.Where(p => p.Frequency is >= 30 and <= 16000)
            .Select(p => Math.Abs(p.ValueDb - Expected(p.Frequency))).ToArray();
        double rms = Math.Sqrt(errors.Average(e => e * e));
        output.WriteLine($"30–16000 Hz 未平滑，{delta * 1e6 / reportedRate:F1} ppm，RMS {rms:F6} dB，最大 {errors.Max():F6} dB");
        Assert.True(rms < .02 && errors.Max() < .08,
            $"未平滑 RMS {rms:F6} dB，最大误差 {errors.Max():F6} dB");
    }

    [Fact]
    public void RejectsSilenceAndUndersizedInputsAcrossRates()
    {
        var source = Synthesize(44100, 0);
        var silence = new double[3 * 48000];
        Assert.Empty(ResponseAnalysis.AnalyzeWelchNoise(silence, 48000, source, 44100));
        Assert.Throws<ArgumentException>(() => ResponseAnalysis.AnalyzeWelchNoise(silence, 48000, new double[source.Length], 44100));
        Assert.Throws<ArgumentException>(() => ResponseAnalysis.AnalyzeWelchNoise(silence[..2047], 48000, source, 44100));
        Assert.Throws<ArgumentException>(() => ResponseAnalysis.AnalyzeWelchNoise(silence, 48000, source[..2047], 44100));
        Assert.Empty(ResponseAnalysis.AnalyzeWelchNoise(Synthesize(48000, 0)[..12000], 48000, source[..11025], 44100));
    }
}
