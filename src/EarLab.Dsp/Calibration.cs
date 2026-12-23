using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace EarLab.Dsp;

public sealed class CalibrationProfile
{
    public string Name { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public DateTimeOffset ImportedAt { get; set; } = DateTimeOffset.Now;
    /// <summary>When true the second column is subtracted instead of added.</summary>
    public bool Invert { get; set; }
    public double MinFrequency { get; set; }
    public double MaxFrequency { get; set; }
    public List<CurvePoint> Points { get; set; } = new();
    public string Notes { get; set; } = "";

    public string RangeLabel => Points.Count == 0 ? "空" : $"{MinFrequency:0.#}–{MaxFrequency:0.#} Hz · {Points.Count} 点";
    public string DirectionLabel => Invert ? "− 反向（扣除第二列）" : "+ 正向（加上第二列）";
}

public sealed class CalibrationParseResult
{
    public CalibrationProfile? Profile { get; init; }
    public List<string> Warnings { get; init; } = new();
    public bool Success => Profile != null;
}

public static class CalibrationParser
{
    private static readonly Regex Splitter = new(@"[\s,;]+", RegexOptions.Compiled);

    public static CalibrationParseResult ParseFile(string path, bool invert = false)
    {
        if (!File.Exists(path)) return new CalibrationParseResult { Warnings = { $"文件不存在：{path}" } };
        byte[] bytes = File.ReadAllBytes(path);
        string text = Encoding.UTF8.GetString(bytes);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        var result = Parse(text, Path.GetFileName(path), path, invert);
        if (result.Profile != null)
        {
            result.Profile.SourcePath = path;
            result.Profile.Sha256 = hash;
        }
        return result;
    }

    public static CalibrationParseResult Parse(string text, string name = "", string sourcePath = "", bool invert = false)
    {
        var warnings = new List<string>();
        var pts = ParseTwoColumns(text, warnings, "校准");
        if (pts.Count < 4)
        {
            warnings.Add("有效频点不足 4 个，无法作为校准曲线。");
            return new CalibrationParseResult { Warnings = warnings };
        }
        var profile = new CalibrationProfile
        {
            Name = string.IsNullOrWhiteSpace(name) ? "未命名校准" : name,
            SourcePath = sourcePath,
            Invert = invert,
            ImportedAt = DateTimeOffset.Now,
            MinFrequency = pts[0].Frequency,
            MaxFrequency = pts[^1].Frequency,
            Points = pts
        };
        if (!string.IsNullOrEmpty(sourcePath) && string.IsNullOrEmpty(profile.Sha256) == false)
            profile.Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        else
            profile.Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        double span = profile.MaxFrequency - profile.MinFrequency;
        if (span < 1000) warnings.Add("校准有效频段不足 1 kHz，结果只在该范围可信。");
        if (pts.Any(p => Math.Abs(p.ValueDb) > 80)) warnings.Add("补偿值超过 ±80 dB，请确认文件单位是 dB 而不是线性灵敏度。");
        profile.Notes = invert ? "按 − 方向应用：测量值 − 校准值。" : "按 + 方向应用：测量值 + 校准值。";
        return new CalibrationParseResult { Profile = profile, Warnings = warnings };
    }

    public static List<CurvePoint> ParseTwoColumns(string text, List<string>? warnings = null, string label = "曲线")
    {
        var raw = new List<CurvePoint>();
        int lineNo = 0, bad = 0;
        foreach (var rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            lineNo++;
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//") || line.StartsWith('*') || line.StartsWith(";")) continue;
            var parts = Splitter.Split(line);
            if (parts.Length < 2) { bad++; continue; }
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double f) ||
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            { bad++; continue; }
            if (!double.IsFinite(f) || !double.IsFinite(v) || f <= 0) { bad++; continue; }
            raw.Add(new CurvePoint(f, v));
        }
        var sorted = raw.OrderBy(p => p.Frequency).ToList();
        var dedup = new List<CurvePoint>();
        foreach (var p in sorted)
        {
            if (dedup.Count > 0 && Math.Abs(dedup[^1].Frequency - p.Frequency) < 1e-7)
                dedup[^1] = new CurvePoint(dedup[^1].Frequency, (dedup[^1].ValueDb + p.ValueDb) / 2);
            else dedup.Add(p);
        }
        if (bad > 0 && warnings != null) warnings.Add($"{label}：跳过了 {bad} 行无法解析的内容。");
        if (warnings != null && dedup.Count > 0 && (dedup[0].Frequency > 40 || dedup[^1].Frequency < 16000))
            warnings.Add($"{label}：有效范围为 {dedup[0].Frequency:0.#}–{dedup[^1].Frequency:0.#} Hz，未覆盖完整的 20 Hz–20 kHz。");
        return dedup;
    }
}

public static class CalibrationCurve
{
    public static List<CurvePoint> Apply(IReadOnlyList<CurvePoint> measured, CalibrationProfile? profile)
    {
        if (profile == null || profile.Points.Count == 0) return measured.Select(p => new CurvePoint(p.Frequency, p.ValueDb)).ToList();
        var result = new List<CurvePoint>(measured.Count);
        double sign = profile.Invert ? -1.0 : 1.0;
        foreach (var p in measured)
        {
            // 不把文件端点的校准值外推至未校准区域。容许对数采样生成的浮点误差。
            double correction = p.Frequency < profile.Points[0].Frequency * (1 - 1e-12) ||
                                p.Frequency > profile.Points[^1].Frequency * (1 + 1e-12)
                ? 0 : FrequencyCurve.InterpolateLog(profile.Points, p.Frequency) * sign;
            result.Add(new CurvePoint(p.Frequency, p.ValueDb + correction));
        }
        return result;
    }

    public static List<CurvePoint> CorrectionCurve(CalibrationProfile profile, int count = FrequencyCurve.DefaultGridCount)
    {
        double sign = profile.Invert ? -1.0 : 1.0;
        if (profile.Points.Count < 2) return new();
        var grid = FrequencyCurve.CreateLogGrid(count, profile.Points[0].Frequency, profile.Points[^1].Frequency);
        return grid.Select(f => new CurvePoint(f, FrequencyCurve.InterpolateLog(profile.Points, f) * sign)).ToList();
    }
}
