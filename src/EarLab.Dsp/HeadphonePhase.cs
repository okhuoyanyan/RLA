using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace EarLab.Dsp;

public readonly record struct PhaseAngleSample(double Hz, double? Degrees);
public readonly record struct DelaySample(double Hz, double? Milliseconds);

/// <summary>三个数组共用同一时间原点和长度。空值代表不应跨越的频率缺口。</summary>
public sealed record HeadphonePhase(double[] Measured, double[] Minimum, double[] Excess,
    int Origin, int Rate, DelaySample[] Delay, double OffsetMs, double ThresholdDb)
{
    /// <summary>峰对齐后的实测相位减最小相位，未扣除 EGD 基准。空值与 Delay 共用相同的有效性判断。</summary>
    public required PhaseAngleSample[] ExcessAngles { get; init; }

    // MIT 6.341, Lecture 3: H = Hmin Hap，纯延时也属于全通。
    // https://ocw.mit.edu/courses/6-341-discrete-time-signal-processing-fall-2005/resources/lec03/
    // https://www.roomeqwizard.com/help/help_en-GB/html/minimumphase.html
    // 以下带宽、掩蔽和基准均为本工具对有限 M1 存档的保守约定，不是听觉阈值。
    public static HeadphonePhase? Estimate(IReadOnlyList<double>? impulse, int origin, int rate, double snrDb)
    {
        // 新档保留完整 120 ms（384 kHz 为 46080 点），旧档可能只保存了前 16384 点。
        if (impulse is not { Count: >= 256 and <= 46080 } || rate is < 8000 or > 384000 ||
            origin < 0 || impulse.Count - origin < .012 * rate || impulse.Count < .025 * rate ||
            !double.IsFinite(snrDb) || snrDb < 20 || impulse.Any(x => !double.IsFinite(x))) return null;
        double scale = impulse.Max(x => Math.Abs(x));
        if (scale is < 1e-9 or > 1e6 || Math.Abs(impulse[origin]) < .1 * scale) return null;

        int n = SweepSignal.NextPowerOfTwo(impulse.Count * 8);
        int half = n / 2;
        double step = (double)rate / n;
        var h = new Complex[n];
        // 先平移到峰值，保留负时刻样本，避免纯延时造成相位绕回。
        for (int i = 0; i < impulse.Count; i++) h[(i - origin + n) % n] = impulse[i] / scale;
        Fourier.Forward(h, FourierOptions.Matlab);
        var mag = h.Select(x => x.Magnitude).ToArray();
        double peak = mag.Max();
        double threshold = -Math.Clamp(snrDb - 10, 10, 40);
        double weak = peak * Math.Pow(10, threshold / 20);

        // Smith, Spectral Audio Signal Processing, Minimum-Phase Filter Design.
        // https://www.dsprelated.com/freebooks/sasp/Minimum_Phase_Filter_Design.html
        // 对数幅度实倒谱：正时刻翻倍，DC 和 N/2 保持原值，负时刻清零。
        // 若扫频端点相对邻近带内已衰减 20 dB，带外以边界值延拓。
        // 不能把反卷积掩膜的低频截止当成耳机本身的高通，否则直通也会出现 EGD。
        int lo = (int)Math.Ceiling(35 / step);
        int hi = (int)Math.Floor(Math.Min(18000, rate * .43) / step);
        bool lowCut = mag[0] < .1 * mag[lo];
        var minimum = new Complex[n];
        for (int k = 0; k < n; k++)
        {
            int bin = Math.Min(k, n - k);
            double amplitude = mag[bin];
            if (bin < lo && lowCut) amplitude = mag[lo];
            if (bin > hi && mag[half] < .1 * mag[hi]) amplitude = mag[hi];
            minimum[k] = Math.Log(Math.Max(peak * 1e-5, amplitude));
        }
        Fourier.Inverse(minimum, FourierOptions.Matlab);
        for (int i = 1; i < half; i++) minimum[i] = 2 * minimum[i].Real;
        Array.Clear(minimum, half + 1, half - 1);
        Fourier.Forward(minimum, FourierOptions.Matlab);
        var excess = new Complex[n];
        for (int k = 0; k < n; k++)
        {
            minimum[k] = Complex.Exp(minimum[k]);
            // 只取相位差，不直接除以深谷处接近零的复数。
            excess[k] = Complex.FromPolarCoordinates(1, h[k].Phase - minimum[k].Phase);
        }

        // https://www.roomeqwizard.com/help/help_en-GB/html/graph_groupdelay.html
        // 对相邻复数的相位差求负斜率，约一个原始频格内平均。补零不增加分辨率。
        int radius = (int)Math.Ceiling(.5 * n / impulse.Count);
        // 截止附近的对称振铃被非对称 M1 存档窗截断，延拓不能恢复已丢失的前沿。
        // 此时保守要求窗内至少 40 个周期，且离截止至少三倍频程。
        double lower = lowCut ? Math.Max(280, 40d * rate / impulse.Count) : Math.Max(100, 3d * rate / impulse.Count);
        int first = (int)Math.Ceiling(lower / step);
        int last = (int)Math.Floor(Math.Min(10000, rate * .35) / step);
        var delay = new List<DelaySample>();
        var angles = new List<PhaseAngleSample>();
        for (int k = first; k <= last; k += radius)
        {
            double angle = 0;
            bool valid = mag[k-radius] >= weak;
            for (int j = k-radius+1; valid && j <= k+radius; j++)
            {
                double delta = (excess[j] * Complex.Conjugate(excess[j-1])).Phase;
                valid = mag[j] >= weak && Math.Abs(delta) < Math.PI / 2;
                angle += delta;
            }
            // 仅包裹显示角度。群延迟使用上面逐频格的相位增量，绝不对显示值直接做差。
            // 将浮点舍入造成的 −180° 归到等价的 +180°，避免纯反相图形频繁断开。
            double degrees = excess[k].Phase * 180 / Math.PI;
            if (Math.Abs(degrees + 180) < 1e-9) degrees = 180;
            angles.Add(new(k * step, valid ? degrees : null));
            delay.Add(new(k * step, valid ? -1000 * angle / (2 * radius * step * 2 * Math.PI) : null));
        }
        var mid = delay.Where(p => p.Hz is >= 500 and <= 2000).ToArray();
        var values = mid.Where(p => p.Milliseconds.HasValue).Select(p => p.Milliseconds!.Value).Order().ToArray();
        if (values.Length < 8 || values.Length * 2 < 1500 / (step * radius)) return null;
        double offset = (values[(values.Length-1)/2] + values[values.Length/2]) / 2;
        var relative = delay.Select(p => new DelaySample(p.Hz, p.Milliseconds - offset)).ToArray();

        // 瀑布副本在可信频带内为单位幅度。弱点余弦渐隐，避免把噪声放大到满幅。
        // 中频基准仅用于 EGD 数值，脉冲共用峰对齐原点，避免平移切掉全通的早期分量。
        for (int k = 0; k < n; k++)
        {
            double weight = mag[k] / weak;
            excess[k] *= .5 - .5 * Math.Cos(Math.PI * Math.Min(1, weight));
        }
        double[] Render(Complex[] spectrum, double gain)
        {
            Fourier.Inverse(spectrum, FourierOptions.Matlab);
            var result = new double[impulse.Count];
            for (int i = 0; i < result.Length; i++) result[i] = spectrum[(i-origin+n)%n].Real * gain;
            return result;
        }
        return new(impulse.ToArray(), Render(minimum, scale), Render(excess, 1), origin, rate,
            relative, offset, threshold) { ExcessAngles = angles.ToArray() };
    }
}
