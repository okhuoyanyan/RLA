using System.Text;
using EarLab.Dsp;

namespace EarLab.App.Services;

public sealed record ReferenceResult(string Name, double ErrorDb, double ShortDb, double AnchorDb,
    double? LeftDb, double? RightDb);
public sealed record ReferenceBand(string Range, double RelativeTo1k, IReadOnlyList<double> Differences,
    string? Label=null, string? SliderId=null)
{
    // 弱偏差只报告接近，避免把很小的差别硬翻译成音色。
    internal string Reading(int i)
    {
        double d=Differences[i];
        if (Math.Abs(d)<1) return "接近参考";
        if (Math.Abs(d)>=1.5 && SliderId is { } id) return TonalSlider.Describe(id,d>0).Heading;
        return d>0 ? "略高" : "略低";
    }
}

// 每一列使用同一段实测、同样的频率范围。保留原机相对 1 kHz 的读数，方便识别换参考带来的变化。
public sealed record ReportEvidence(IReadOnlyList<ReferenceResult> Ranking, int CloseCount,
    IReadOnlyList<ReferenceBand> Bands, IReadOnlyList<ReferenceBand> Contrasts, IReadOnlyList<ReferenceBand> Shared)
{
    internal static ReportEvidence Build(List<CurvePoint> avg, List<CurvePoint>? left, List<CurvePoint>? right,
        List<ReportComparison.Candidate> ranked,IReadOnlyList<ListeningInsight> highlights)
    {
        var scores = ranked.Select(c => new ReferenceResult(c.Target.Name, c.Error, c.ShortError, c.AnchorError,
            left == null ? null : c.LeftError, right == null ? null : c.RightError)).ToArray();
        int close = ranked.Count(c => ReportComparison.IsClose(c.Error, ranked[0].Error));
        ReferenceBand Read(string label, double lo, double hi)
        {
            var grid = FrequencyCurve.CreateLogGrid(80, lo, hi);
            double Mean(List<CurvePoint> curve) => grid.Average(f => FrequencyCurve.InterpolateLog(curve, f));
            double db = Mean(avg);
            return new(label, db - FrequencyCurve.InterpolateLog(avg, 1000),
                ranked.Select(t => db - Mean(t.Curve)).ToArray());
        }
        ReferenceBand[] bands =
        [
            Read("100–200 Hz", 100, 200), Read("200–500 Hz", 200, 500), Read("500 Hz–2 kHz", 500, 2000),
            Read("2–5 kHz", 2000, 5000), Read("5–8 kHz", 5000, 8000)
        ];
        IEnumerable<ReferenceBand> Local(IEnumerable<ListeningInsight> items) =>
            items.Where(t => t.LowHz.HasValue && t.HighHz > t.LowHz)
                .Select(t => Read(t.Evidence, t.LowHz!.Value, t.HighHz!.Value) with {Label=t.Label, SliderId=t.SliderId});
        var shared=Local(highlights).ToArray();
        ReferenceBand[] contrasts = [];
        if (close > 1)
        {
            // 主图只展示前两名。选出方向相反或一条明显、另一条接近的频段，不把分歧写成听感共识。
            var original = TonalHighlights.Analyze(avg, ranked[0].Curve, left, right);
            var local = Local(original.Items).Where(c => !shared.Any(b=>b.Range==c.Range));
            static double Spread(ReferenceBand b) => Math.Abs(b.Differences[0] - b.Differences[1]);
            static bool Differs(ReferenceBand b)
            {
                double a = b.Differences[0], c = b.Differences[1];
                return Spread(b) >= 1.0 && (a * c <= 0 || Math.Min(Math.Abs(a), Math.Abs(c)) < 1);
            }
            contrasts = local.Where(Differs).OrderByDescending(Spread).Take(2).ToArray();
            if (contrasts.Length==0 && bands.Where(Differs).MaxBy(Spread) is { } broad) contrasts=[broad];
        }
        return new(scores, close, bands, contrasts, shared);
    }

    internal static string Signed(double db) => db.ToString("+0.0;-0.0;0.0") + " dB";

    internal string Explain()
    {
        var text = new StringBuilder();
        if (CloseCount > 1)
            text.AppendLine($"相近参考共 {CloseCount} 条。听感取向优先采用共同特征，图中虚线与偏差读数采用第一条。");
        foreach (var c in Contrasts)
            text.AppendLine($"{c.Label} {c.Range} · {Ranking[0].Name}  {Signed(c.Differences[0])}  /  {Ranking[1].Name}  {Signed(c.Differences[1])}");
        foreach (var score in Ranking)
            text.AppendLine($"{score.Name}    {score.ErrorDb:0.00} dB");
        return text.ToString().TrimEnd();
    }
}
