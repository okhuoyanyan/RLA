namespace EarLab.App.Audio;

internal static class SingleEarPilot
{
    public static LevelCheckResult Analyze(double[] data, int rate, ChannelSide side)
    {
        string ear = side == ChannelSide.Left ? "左耳（L）" : "右耳（R）";
        var result = new LevelCheckResult
        {
            CaptureSampleRate = rate, PlaybackSucceeded = true,
            PeakDb = -120, RmsDb = -120, NoiseFloorDb = -120,
            Message = $"试音录音不完整或异常，请确认装入的是{ear}，并检查人工耳输入。"
        };
        // 预录 220 ms + 试音 1.1 s + 尾部 300 ms，允许采集启动延迟。
        if (rate < 8000 || data.Length < 1.4 * rate || data.Any(x => !double.IsFinite(x)))
            return result;

        static double PowerDb(double power) => 10 * Math.Log10(Math.Max(1e-12, power));
        int first = CaptureDiagnostics.IsIsolatedFirstSample(data, rate) ? 1 : 0;
        double peak = data.Skip(first).Max(x => Math.Abs(x));
        result.PeakDb = PowerDb(peak * peak);
        if (result.PeakDb >= -.05)
        {
            result.Message = $"{ear}试音输入过强，可能已削波。请调低音量后重试。";
            return result;
        }

        // 前 150 ms 是播放前的背景，取三段功率的中位数，降低启动瞬态的影响。
        int n = rate / 20;
        double[] background = new double[3];
        for (int i = first; i < 3 * n; i++) background[i / n] += data[i] * data[i] / n;
        Array.Sort(background);
        result.NoiseFloorDb = PowerDb(background[1]);

        // 每 50 ms 投影到 1 kHz 的正弦和余弦上，允许录放设备时钟有轻微差异。
        // 连续 600 ms 内，试音峰值须超过 -55 dBFS、功率占比过半且比背景高 6 dB。
        int run = 0;
        double step = 2 * Math.PI * 1000 / rate;
        for (int start = 4 * n; start + n <= data.Length - 3 * n; start += n)
        {
            double a = 0, b = 0, energy = 0;
            for (int i = 0; i < n; i++)
            {
                var (sin, cos) = Math.SinCos(step * i);
                double x = data[start + i];
                a += x * sin;
                b += x * cos;
                energy += x * x;
            }
            double tonePower = 2 * (a * a + b * b) / n / n;
            result.RmsDb = Math.Max(result.RmsDb, PowerDb(energy / n));
            bool clear = PowerDb(2 * tonePower) > -55 && tonePower > .5 * energy / n
                && tonePower >= 4 * background[1];
            run = clear ? run + 1 : 0;
            if (run >= 12) result.HasSignal = true;
        }
        result.Message = result.HasSignal
            ? $"{ear}试音通过，峰值 {result.PeakDb:0.0} dBFS，短时最大均方根 {result.RmsDb:0.0} dBFS。"
            : $"未检测到清晰、持续的 1 kHz 试音。请确认装入人工耳的是所选的{ear}，检查耳塞密封及输入连接后重试。";
        return result;
    }
}
