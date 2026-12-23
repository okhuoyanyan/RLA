using System.Numerics;
using EarLab.Dsp;
using MathNet.Numerics.IntegralTransforms;

namespace EarLab.App.Audio;

internal static class CaptureDiagnostics
{
    // 调用方须确认播放前预留静音。只识别首点达到原削波线且随后 100 ms 全部低于 -30 dBFS 的情况。
    internal static bool IsIsolatedFirstSample(double[] captured, int sampleRate)
    {
        if (sampleRate is < 8000 or > 192000 || captured.Length <= sampleRate / 10) return false;
        double first = Math.Abs(captured[0]);
        if (!(first >= Math.Pow(10, -.05 / 20) && first <= 1)) return false;
        double quiet = Math.Pow(10, -30.0 / 20);
        for (int i = 1; i <= sampleRate / 10; i++)
            if (!(Math.Abs(captured[i]) < quiet)) return false;
        return true;
    }

    internal static double? BandRmsDb(ReadOnlySpan<double> samples, int sampleRate)
    {
        if (sampleRate is <= 40000 or > 192000 || samples.Length < 2) return null;
        double mean = 0;
        foreach (double sample in samples) mean += sample;
        mean /= samples.Length;
        if (!double.IsFinite(mean)) return null;

        // 减均值后加 Hann 窗，按窗功率修正；单边频谱中正负频率合计两份能量。
        int n = SweepSignal.NextPowerOfTwo(samples.Length);
        var spectrum = new Complex[n];
        double windowPower = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double w = .5 - .5 * Math.Cos(2 * Math.PI * i / samples.Length);
            spectrum[i] = (samples[i] - mean) * w;
            windowPower += w * w;
        }
        Fourier.Forward(spectrum, FourierOptions.Matlab);
        double power = 0;
        for (int k = (int)Math.Ceiling(20.0 * n / sampleRate); k <= 20000.0 * n / sampleRate; k++)
        {
            var z = spectrum[k];
            power += z.Real * z.Real + z.Imaginary * z.Imaginary;
        }
        return double.IsFinite(power) ? 10 * Math.Log10(Math.Max(1e-24, 2 * power / (n * windowPower))) : null;
    }
}
