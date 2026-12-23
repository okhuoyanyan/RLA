using System.IO;
using System.Security.Cryptography;
using System.Text;
using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>试听用的扩散场基线及其派生曲线，独立于报告的原版目标排名。</summary>
internal static class AuditionTargets
{
    private const string KemarDigest = "37c911a4343ab61c208482f0474aae2d622c94b3f2b92bc2afc0f30ec9759576";
    private const string KemarUrl = "https://docs.google.com/spreadsheets/d/1xYMoNmf1PuD0smciJeKP6JbsuoXdZTzkvSrhQMowJ-U/edit?usp=sharing";
    private const string FieldCaution = "扩散场包含头部、耳廓与耳模拟器的共同影响。裸耦合器没有相同的耳廓，只作同类平台试听参考，不能用来校准设备或判断音质。";

    internal static void AddTo(List<TargetCurve> targets, string dir)
    {
        try
        {
            var csv = File.ReadAllText(Path.Combine(dir, "kemar_ra0045_df_1_24.csv")).Replace("\r\n", "\n");
            if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(csv))).Equals(KemarDigest, StringComparison.OrdinalIgnoreCase))
            {
                var points = CalibrationParser.ParseTwoColumns(csv, new List<string>(), "KEMAR RA0045");
                if (points.Count == 241 && ReportMeasurement.Continuous(points))
                    targets.Add(new TargetCurve
                    {
                        Id = "df-kemar-ra0045", Name = "Diffuse Field · GRAS RA0045",
                        Group = "扩散场参考", Rig = "711 类 · KEMAR KB500x / RA0045",
                        Source = "Headphones.com · KEMAR KB500x DF HRTF (RA0045)",
                        SourceUrl = KemarUrl, License = "公开测量数据，来源见原表",
                        VerifiedSource = true, Points = points,
                        Note = "原表按对数频率插值至 1/24 倍频程，在 1 kHz 对齐。",
                        Summary = "GRAS KEMAR 人工头配 KB500x 耳廓和 RA0045 耳模拟器的扩散场响应。没有另加低频搁架或整体倾斜。",
                        FitFor = "与 Harman 对比低频量感和人声存在感，或作为自调起点。",
                        Caution = FieldCaution
                    });
            }
        }
        catch (IOException) { /* 外部数据文件缺失只移除依赖它的试听目标。 */ }
        catch (UnauthorizedAccessException) { }

        TargetCurve? Source(string id) => targets.FirstOrDefault(t => t.Id == id && t.VerifiedSource && t.Points.Count > 1);
        void Tilt(string source, string id, string name, double slope)
        {
            var t = Source(source);
            if (t == null) return;
            targets.Add(new TargetCurve
            {
                Id = id, Name = name, Rig = t.Rig, Group = "扩散场参考",
                Source = "RLA · 基于 " + t.Name, SourceUrl = t.SourceUrl, License = t.License,
                VerifiedSource = true, Note = "RLA 试听变体，1 kHz 固定，按频率比的对数倾斜。",
                Summary = FormattableString.Invariant($"以 {t.Name} 为基线，频率每翻倍，相对原曲线降低 {slope:0.#} dB。"),
                FitFor = "喜欢扩散场的中频轮廓，但希望低音更足、高音更柔和。", Caution = FieldCaution,
                Points = t.Points.Select(p => new CurvePoint(p.Frequency, p.ValueDb - slope * Math.Log2(p.Frequency / 1000))).ToList()
            });
        }

        void Half(string source, string id, string name)
        {
            var original = Source(source);
            var light = Source(source + "-nobass");
            if (original == null || light == null) return;
            double at1k = (FrequencyCurve.InterpolateLog(original.Points, 1000) + FrequencyCurve.InterpolateLog(light.Points, 1000)) / 2;
            var points = original.Points.Where(p => p.Frequency >= light.Points[0].Frequency && p.Frequency <= light.Points[^1].Frequency)
                .Select(p => new CurvePoint(p.Frequency,
                    (p.ValueDb + FrequencyCurve.InterpolateLog(light.Points, p.Frequency)) / 2 - at1k)).ToList();
            if (!ReportMeasurement.Continuous(points)) return;
            targets.Add(new TargetCurve
            {
                Id = id, Name = name, Rig = original.Rig, Group = "RLA 试听变体",
                Source = "RLA · " + original.Name + " 与无低频增益版", SourceUrl = original.SourceUrl,
                License = original.License, VerifiedSource = true, Points = points,
                Note = "原版与无低频增益版分别在 1 kHz 对齐，每个频点取 dB 均值。",
                Summary = $"在 {original.Name} 和无低频增益版之间取折中，保留两版共同的频响轮廓。",
                FitFor = "原版低频偏多、去掉增益又显得偏薄时，可先试听这条。",
                Caution = "这是 RLA 生成的中间版本，不代表原作者发布的新目标，不参与报告排名。"
            });
        }

        Tilt("df-kemar-ra0045", "rla-df-ra0045-1db", "RLA · GRAS RA0045 扩散场（−1 dB/oct）", 1);
        Tilt("df-5128", "rla-df-5128-half", "RLA · B&K 5128 扩散场（−0.5 dB/oct）", .5);
        Half("harman-ie-2019", "rla-ie-half", "RLA · Harman IE 2019（半低频增益）");
        Half("harman-oe-2018", "rla-oe-half", "RLA · Harman OE 2018（半低频增益）");
        Half("lmg-5128-06", "rla-lmg-half", "RLA · LMG 5128 0.6（半低频增益）");
    }
}
