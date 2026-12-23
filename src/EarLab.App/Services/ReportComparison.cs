using EarLab.Dsp;

namespace EarLab.App.Services;

// 仅描述形状距离。Olive 等 AES E-Library 19275、19237 的偏好模型有各自的
// 测量与试听条件，不能直接套用。本处的网格、并列容差与敏感性检查均为工程选择。
internal static class ReportComparison
{
    internal const double TieDb = .2;
    internal static bool IsClose(double error,double best) => error <= best + TieDb + 1e-9;
    private static readonly double[] Grid = FrequencyCurve.CreateLogGrid(385,100,8000);
    internal sealed record Candidate(TargetCurve Target, List<CurvePoint> Curve, double Error,
        double ShortError, double AnchorError, double LeftError, double RightError);

    // 只取随程序核对过类别的原始参考，排除跨测量台转换、未知来源和扩散场变体。
    private static bool Accepted(TargetCurve t, bool overEar) => overEar
        ? t.Id is "harman-oe-2013" or "harman-oe-2013-nobass" or "harman-oe-2015" or "harman-oe-2015-nobass"
            or "harman-oe-2018" or "harman-oe-2018-nobass" or "oratory1990-optimum-oe"
        : t.Id is "harman-ie-2019" or "harman-ie-2019-nobass" or "harman-ie-2017-1" or "harman-ie-2017-1-nobass"
            or "harman-ie-2017-2" or "harman-ie-2017-2-nobass" or "harman-ie-2016" or "harman-ie-2016-nobass"
            or "oratory1990-ie" or "oratory1990-ie-nobass";

    // 对等对数采样的 dB 差减去均值，即消去使平方误差最小的常量电平。
    public static void Center(List<CurvePoint> points)
    {
        double mean = Grid.Average(f=>FrequencyCurve.InterpolateLog(points,f));
        foreach (var p in points) p.ValueDb -= mean;
    }

    public static double Rms(List<CurvePoint> a, List<CurvePoint> b, double upper = 8000, bool anchor = false)
    {
        double Diff(double f) => FrequencyCurve.InterpolateLog(a,f)-FrequencyCurve.InterpolateLog(b,f);
        var delta = Grid.Where(f=>f<=upper+.0001).Select(Diff).ToArray();
        double offset = anchor ? Diff(1000) : delta.Average();
        return Math.Sqrt(delta.Average(d=>(d-offset)*(d-offset)));
    }

    public static List<Candidate> Rank(IEnumerable<TargetCurve> library, bool overEar, List<CurvePoint> avg,
        List<CurvePoint>? left, List<CurvePoint>? right)
    {
        var results = new List<Candidate>();
        foreach (var t in library.Where(t=>t.Group==(overEar ? "头戴参考" : "入耳参考") && Accepted(t,overEar))
            .DistinctBy(t=>t.Id))
        {
            if (!ReportMeasurement.Continuous(t.Points) || t.Points[0].Frequency > 100.0001 ||
                t.Points[^1].Frequency < 7999.9999 || string.IsNullOrWhiteSpace(t.Name)) continue;
            var curve = ReportMeasurement.Prepare(t.Points,100,8000);
            Center(curve);
            results.Add(new(t,curve,Rms(avg,curve),Rms(avg,curve,6000),Rms(avg,curve,anchor:true),
                Rms(left??avg,curve),Rms(right??avg,curve)));
        }
        return results.OrderBy(x=>x.Error).ThenBy(x=>x.Target.Id,StringComparer.Ordinal).ToList();
    }

    internal static string Sensitivity(List<Candidate> ranked)
    {
        if (ranked.Count == 1) return "仅有一条可比参考，无法判断排序";
        var a = ranked[0];
        var b = ranked[1];
        bool changed = ranked.Skip(1).Any(c=>c.ShortError < a.ShortError-1e-6 ||
            c.AnchorError < a.AnchorError-1e-6 || c.LeftError < a.LeftError-1e-6 || c.RightError < a.RightError-1e-6);
        string result = IsClose(b.Error,a.Error) ? $"近似并列（经验差值 ≤ {TieDb:0.0} dB）" :
            changed ? "排序不稳" : "本次误差最小";
        if (changed && IsClose(b.Error,a.Error)) result += " · 排序不稳";
        return $"{result}  /  对照 {b.Target.Name}  {b.Error:0.00} dB";
    }
}
