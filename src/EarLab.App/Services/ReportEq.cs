using System.Globalization;
using System.IO;
using System.Net;
using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

internal static class ReportEq
{
    // 和报告一起固定原始测量与目标。仅导出 HTML 时才运行优化器，复制与保存共用结果。
    internal static Lazy<string> Capture(EarLabSession session, HeadphoneInspectionSummary summary)
    {
        var left = ReportMeasurement.Read(session.Left, ChannelSide.Left, session.Calibration);
        var right = ReportMeasurement.Read(session.Right, ChannelSide.Right, session.Calibration);
        var rig = summary.MeasuredRigKind;
        bool overEar = summary.TargetGroup == "头戴参考";
        string[] ids = (rig, overEar) switch
        {
            (RigKind.Iec711 or RigKind.GrasRa0045, false) => ["harman-ie-2019", "harman-ie-2019-nobass", "df-kemar-ra0045"],
            (RigKind.Iec711 or RigKind.GrasRa0045, true) => ["harman-oe-2018", "harman-oe-2018-nobass", "df-kemar-ra0045"],
            (RigKind.Bk5128, false) => ["jm-1-harman", "jm-1-harman-treble", "df-5128"],
            (RigKind.Bk5128, true) => ["lmg-5128-06", "lmg-5128-06-nobass", "df-5128"],
            _ => []
        };
        if (ids.Length == 0 || !summary.HasBoth || summary.TargetGroup is not ("入耳参考" or "头戴参考")
            || rig != session.MeasuredRigKind || left is not { Calibrated:true, RangeKnown:true, Low:<=100, High:>=8000 }
            || right is not { Calibrated:true, RangeKnown:true, Low:<=100, High:>=8000 } || !left.Compatible(right))
            return new(() => Section("需使用同一人工耳的双耳原始实测，且实测与校准均须覆盖 100 Hz–8 kHz。"));

        var targets = new List<(string Name, CurvePoint[] Points, bool Field)>();
        foreach (string id in ids)
        {
            var target = session.Targets.FirstOrDefault(t => t.Id == id);
            bool field = id == ids[2];
            if (target == null || string.IsNullOrWhiteSpace(target.Name) || !target.VerifiedSource ||
                !(field ? RigCompatibility.CanAuditionField(rig, target) : RigCompatibility.CanRank(rig, target, overEar)) ||
                !ReportMeasurement.Continuous(target.Points) || target.Points[0].Frequency > 100 || target.Points[^1].Frequency < 8000)
                continue;
            targets.Add((id == "df-5128" ? "Diffuse Field · B&K 5128" : target.Name, InBand(target.Points), field));
        }

        // 仅在两耳均有带内采样支持的位置取平均，避免带外尖峰经边界插值进入拟合。
        var l = InBand(left.Points);
        var r = InBand(right.Points);
        var average = l.Concat(r).Select(p => p.Frequency).Distinct().Order()
            .Where(f => f >= l[0].Frequency && f >= r[0].Frequency && f <= l[^1].Frequency && f <= r[^1].Frequency)
            .Select(f => new CurvePoint(f, (FrequencyCurve.InterpolateLog(l, f) + FrequencyCurve.InterpolateLog(r, f)) / 2))
            .ToArray();
        return new(() => Render(summary.Model, average, targets));
    }

    private static CurvePoint[] InBand(IEnumerable<CurvePoint> points) => points
        .Where(p => p.Frequency is >= 100 and <= 8000).Select(p => new CurvePoint(p.Frequency, p.ValueDb)).ToArray();

    private static string Render(string model, CurvePoint[] average, List<(string Name, CurvePoint[] Points, bool Field)> targets)
    {
        // 播放器拒绝名称中的隐藏格式符。保留中文和成对的 UTF-16 字符。
        model = new string(model.Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray());
        var buttons = new List<string>();
        foreach (var (name, points, field) in targets)
        {
            var fit = EqOptimizer.Fit(average, points, new EqFitOptions { FMin = 100, FMax = 8000 }, referenceHz: 1000);
            var (peq, _) = RlpBridgeService.BuildPeq(fit.Bands, fit.PreampDb);
            if (peq == null) continue;
            string link;
            try { link = RlpProtocol.BuildLink(RlpExport.DefaultName(model, name, ""), peq); }
            catch (InvalidDataException) { continue; }
            catch (System.Text.EncoderFallbackException) { continue; }
            var color = field ? "#ffe0a2" : buttons.Count == 0 ? "#62f6dc" : "#a9d5ff";
            var title = name;
            var subtitle = "原版低频增益";
            if (field)
            {
                title = "Diffuse Field";
                subtitle = name.Split('·').Last().Trim() + " · 试听参考";
            }
            else if (name.EndsWith("（无低频增益）", StringComparison.Ordinal))
            {
                title = name[..name.LastIndexOf('（')];
                subtitle = "无低频增益";
            }
            else if (name.StartsWith("JM-1 · ", StringComparison.Ordinal))
            {
                title = "JM-1";
                subtitle = name["JM-1 · ".Length..];
            }
            var hint = $"{fit.Bands.Count(b => b.Enabled)} 段 · 前置增益 {fit.PreampDb:0.0} dB";
            buttons.Add($"""
                <a href="{WebUtility.HtmlEncode(link)}" aria-label="导入 {WebUtility.HtmlEncode(name)} 到 RLPlayer" style="min-width:0;flex:1 1 222px;display:flex;flex-direction:column;background:{color};color:#071827;padding:16px;border-radius:12px;text-decoration:none;overflow-wrap:anywhere">
                <strong style="font-size:17px">{WebUtility.HtmlEncode(title)}</strong><span style="font-size:14px">{WebUtility.HtmlEncode(subtitle)}</span>
                <small style="padding:12px 0;margin-top:auto;color:#25445b">{hint}</small>
                <b style="display:flex;justify-content:space-between;border-top:1px solid #10284233;padding-top:8px">导入 RLPlayer<span aria-hidden="true">↗</span></b></a>
                """);
        }
        var unavailable = buttons.Count < 3 ? "仅显示目标已核实且通过导入检查的拟合方案。" : "";
        if (buttons.Count == 0) return Section(unavailable);
        return Section($"""
            <div>基于双耳原始实测平均值，分别拟合 100 Hz–8 kHz，不含当前调音。</div>
            <div style="display:flex;flex-wrap:wrap;gap:12px;margin:16px 0">{string.Join("\n", buttons)}</div>
            <div>在 RLPlayer 的 16 个槽位中选一个保存。导入后需手动启用。</div>
            <div style="font-size:14px;color:#adc2da">首次使用请先运行 RLPlayer 3.6.25 或更新版本。若无法跳转，请用浏览器打开原始 HTML 并允许唤起播放器。{unavailable}</div>
            """);
    }

    private static string Section(string content) => $"""
        <section style="box-sizing:border-box;max-width:900px;margin:auto;padding:24px min(5%,45px);background:#101c2d;border-top:1px solid #26384c;color:#dce7f4;font:16px/1.65 'Microsoft YaHei',sans-serif">
        <h2 style="font-size:20px;color:#62f6dc;margin:0 0 6px">导入拟合 EQ</h2>{content}</section>
        """;
}
