using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

// IEC 60318-4:2010 §1 的模拟频段下界为 100 Hz。8 kHz 是本软件的保守上限，
// 不是标准规定的听觉分界。原始记录才可证明覆盖，平滑显示曲线可能已有边界延伸。
internal sealed record ReportMeasurement(MeasurementResult Source, List<CurvePoint> Points,
    double Low, double High, bool Calibrated, bool RangeKnown)
{
    public static ReportMeasurement? Read(MeasurementResult? m, ChannelSide side, CalibrationProfile? profile)
    {
        if (m is not { HasSignal:true, Clipping:false, Quality:"Good" or "Usable", ModeCode:"M1" or "M2" }
            || m.Side != side || !Continuous(m.RawCalibrated)) return null;
        var points = m.RawCalibrated;
        double low = Math.Max(20, points[0].Frequency), high = Math.Min(20000, points[^1].Frequency);
        if (m.RawUncalibrated is { Count: > 0 } raw)
        {
            if (!Continuous(raw)) return null;
            low = Math.Max(low,raw[0].Frequency);
            high = Math.Min(high,raw[^1].Frequency);
        }
        foreach (int rate in new[]{m.CaptureSampleRate,m.OutputSampleRate})
            if (rate > 0) high = Math.Min(high,rate * .5);
        bool calibrated = !string.IsNullOrWhiteSpace(m.CalibrationName) && m.CalibrationName.Trim() != "未校准";
        double min = m.CalibrationMinHz, max = m.CalibrationMaxHz;
        if (min == 0 && max == 0 && profile != null && m.CalibrationName == profile.Name &&
            !string.IsNullOrWhiteSpace(profile.Sha256) &&
            string.Equals(profile.Sha256,m.CalibrationSha256,StringComparison.OrdinalIgnoreCase))
            (min,max) = (profile.MinFrequency,profile.MaxFrequency);
        bool known = calibrated && (min != 0 || max != 0);
        if (known)
        {
            if (!(min > 0 && max > min && double.IsFinite(max))) return null;
            low = Math.Max(low,min);
            high = Math.Min(high,max);
        }
        return low <= 1000 && high >= 1000 && high > low
            ? new(m,points,low,high,calibrated,known) : null;
    }

    // 最宽允许相邻点相隔 1/6 倍频程是工程筛选条件，防止把稀疏端点补成满带。
    internal static bool Continuous(IReadOnlyList<CurvePoint>? points)
    {
        if (points is not { Count: >= 2 }) return false;
        double last = 0;
        foreach (var p in points)
        {
            if (p == null || !double.IsFinite(p.Frequency) || p.Frequency <= last ||
                !double.IsFinite(p.ValueDb) || Math.Abs(p.ValueDb) >= 200) return false;
            if (last > 0 && last < 8000 && p.Frequency > 100 && Math.Log2(p.Frequency/last) > 1d/6 + 1e-6)
                return false;
            last = p.Frequency;
        }
        return true;
    }

    public bool Compatible(ReportMeasurement other) => SameSetup(Source,other.Source);

    internal static bool SameSetup(MeasurementResult a, MeasurementResult b)
    {
        return a.ModeCode == b.ModeCode && a.AnalysisMethod == b.AnalysisMethod && a.IsStereoCapture == b.IsStereoCapture &&
            StringComparer.OrdinalIgnoreCase.Equals(a.InputDeviceId,b.InputDeviceId) && a.OutputDeviceId == b.OutputDeviceId &&
            (a.MeasurementRig ?? new RigProfile()) == (b.MeasurementRig ?? new RigProfile()) &&
            a.CaptureSampleRate == b.CaptureSampleRate && a.OutputSampleRate == b.OutputSampleRate &&
            (a.IsStereoCapture || a.CalibrationName == b.CalibrationName &&
                string.Equals(a.CalibrationSha256,b.CalibrationSha256,StringComparison.OrdinalIgnoreCase));
    }

    // 限制平滑窗在评分频带内。两侧的展示数据不会渗入匹配值。
    internal static List<CurvePoint> Prepare(IReadOnlyList<CurvePoint> source, double low, double high)
    {
        double a = Math.Max(100,low), b = Math.Min(8000,high);
        var grid = FrequencyCurve.CreateLogGrid(385,a,b);
        grid[0] = a;
        grid[^1] = b;
        double At(double f) => FrequencyCurve.InterpolateLog(source,f);
        // 边界插值也只用带内样本，避免 8 kHz 外的尖峰进入最后一个平均窗。
        var inside = source.Where(p=>p.Frequency>=a-1e-6 && p.Frequency<=b+1e-6).ToArray();
        IReadOnlyList<CurvePoint> supported = inside.Length>=2 ? inside : source;
        double Smooth(double f)
        {
            double x = Math.Max(Math.Log2(a),Math.Log2(f)-1d/48);
            double y = Math.Min(Math.Log2(b),Math.Log2(f)+1d/48);
            double sum = 0;
            for (int i=0;i<17;i++) sum += FrequencyCurve.InterpolateLog(supported,Math.Pow(2,x+(y-x)*(i+.5)/17));
            return sum/17;
        }
        double anchor = Smooth(1000);
        var result = grid.Append(1000d).Distinct().Order()
            .Select(f=>new CurvePoint(f,Smooth(f)-anchor)).ToList();
        if (low < a) result.InsertRange(0,FrequencyCurve.CreateLogGrid(100,low,a).SkipLast(1)
            .Select(f=>new CurvePoint(f,At(f)-anchor)));
        if (high > b) result.AddRange(FrequencyCurve.CreateLogGrid(80,b,high).Skip(1)
            .Select(f=>new CurvePoint(f,At(f)-anchor)));
        return result;
    }
}
