using System.Globalization;

namespace EarLab.Dsp;

public static class EqMath
{
    public static double[] EvaluateDb(IReadOnlyList<EqBand> bands, IReadOnlyList<double> frequencies, double sampleRate, bool enabledOnly = true)
    {
        var values = new double[frequencies.Count];
        foreach (var band in bands)
        {
            if (band == null || (enabledOnly && !band.Enabled) || band.Type is EqBandType.LowPass or EqBandType.HighPass or EqBandType.BandPass or EqBandType.Notch) continue;
            var bq = Biquad.Create(band, sampleRate);
            for (int i = 0; i < frequencies.Count; i++)
                values[i] += 20.0 * Math.Log10(Math.Max(1e-12, bq.Magnitude(frequencies[i], sampleRate)));
        }
        return values;
    }

    public static double[] EvaluateDbFull(IReadOnlyList<EqBand> bands, IReadOnlyList<double> frequencies, double sampleRate, bool enabledOnly = true)
    {
        var values = new double[frequencies.Count];
        foreach (var band in bands)
        {
            if (band == null || (enabledOnly && !band.Enabled)) continue;
            var bq = Biquad.Create(band, sampleRate);
            for (int i = 0; i < frequencies.Count; i++)
                values[i] += 20.0 * Math.Log10(Math.Max(1e-12, bq.Magnitude(frequencies[i], sampleRate)));
        }
        return values;
    }

    public static double[] EvaluateDb(EqBand band, IReadOnlyList<double> frequencies, double sampleRate)
    {
        var bq = Biquad.Create(band, sampleRate);
        var values = new double[frequencies.Count];
        for (int i = 0; i < frequencies.Count; i++)
            values[i] = 20.0 * Math.Log10(Math.Max(1e-12, bq.Magnitude(frequencies[i], sampleRate)));
        return values;
    }

    public static List<CurvePoint> EffectCurve(IReadOnlyList<EqBand> bands, double sampleRate = 48000, int count = FrequencyCurve.DefaultGridCount)
    {
        var grid = FrequencyCurve.CreateLogGrid(count);
        var db = EvaluateDbFull(bands, grid, sampleRate);
        var result = new List<CurvePoint>(count);
        for (int i = 0; i < count; i++) result.Add(new CurvePoint(grid[i], db[i]));
        return result;
    }

    public static double ComputeSafePreampDb(IReadOnlyList<EqBand> bands, double sampleRate = 48000, double marginDb = 0.5)
    {
        bool any = bands.Any(b => b.Enabled && b != null);
        if (!any) return 0.0;
        var grid = FrequencyCurve.CreateLogGrid(480, 20, 20000);
        var db = EvaluateDb(bands, grid, sampleRate);
        double max = db.Length == 0 ? 0 : db.Max();
        return Math.Min(0.0, -max - marginDb);
    }

    public static List<CurvePoint> PredictedCurve(IReadOnlyList<CurvePoint> measured, IReadOnlyList<EqBand> bands, double sampleRate = 48000)
    {
        var m = FrequencyCurve.EnsureSorted(measured);
        var effect = EffectCurve(bands, sampleRate, 480);
        double e1k = FrequencyCurve.InterpolateLog(effect, 1000);
        var mNorm = FrequencyCurve.NormalizeAt(m);
        var result = new List<CurvePoint>(mNorm.Count);
        foreach (var p in mNorm)
            result.Add(new CurvePoint(p.Frequency, p.ValueDb + FrequencyCurve.InterpolateLog(effect, p.Frequency) - e1k));
        return result;
    }

    public static string FormatDb(double value) => value.ToString("0.0", CultureInfo.InvariantCulture) + " dB";
}

public static class ApoExporter
{
    public static string BuildParametric(IReadOnlyList<EqBand> bands, double preampDb, string? header = null)
    {
        var sb = new System.Text.StringBuilder();
        AppendHeader(sb, header);
        sb.Append("Preamp: ").Append(preampDb.ToString("0.##", CultureInfo.InvariantCulture)).AppendLine(" dB");
        AppendFilterList(sb, bands);
        return sb.ToString();
    }

    public static string BuildStereoParametric(IReadOnlyList<EqBand> leftBands, IReadOnlyList<EqBand> rightBands, double preampDb, string? header = null)
    {
        var sb = new System.Text.StringBuilder();
        AppendHeader(sb, header);
        sb.Append("Preamp: ").Append(preampDb.ToString("0.##", CultureInfo.InvariantCulture)).AppendLine(" dB");
        sb.AppendLine("Channel: L");
        AppendFilterList(sb, leftBands);
        sb.AppendLine("Channel: R");
        AppendFilterList(sb, rightBands);
        return sb.ToString();
    }

    private static void AppendHeader(System.Text.StringBuilder sb, string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return;
        foreach (var line in header.Replace("\r", "").Split('\n'))
            if (line.Trim().Length > 0) sb.Append("# ").AppendLine(line.Trim());
    }

    private static void AppendFilterList(System.Text.StringBuilder sb, IReadOnlyList<EqBand> bands)
    {
        int n = 0;
        foreach (var b in bands)
        {
            if (b == null || !b.Enabled) continue;
            n++;
            string type = b.Type switch
            {
                EqBandType.Peak => "PK",
                EqBandType.LowShelf => "LSC",
                EqBandType.HighShelf => "HSC",
                EqBandType.LowPass => "LPQ",
                EqBandType.HighPass => "HPQ",
                EqBandType.BandPass => "BP",
                EqBandType.Notch => "NOTCH",
                _ => "PK"
            };
            sb.Append("Filter ").Append(n).Append(": ON ").Append(type)
              .Append(" Fc ").Append(b.Frequency.ToString("0.##", CultureInfo.InvariantCulture)).Append(" Hz")
              .Append(" Gain ").Append(b.GainDb.ToString("0.##", CultureInfo.InvariantCulture)).Append(" dB")
              .Append(" Q ").Append(b.Q.ToString("0.###", CultureInfo.InvariantCulture)).AppendLine();
        }
    }

    public static string BuildGraphicEq(IReadOnlyList<CurvePoint> curve, string? header = null)
    {
        var sb = new System.Text.StringBuilder();
        if (!string.IsNullOrWhiteSpace(header))
            foreach (var line in header.Replace("\r", "").Split('\n'))
                if (line.Trim().Length > 0) sb.Append("# ").AppendLine(line.Trim());
        sb.Append("GraphicEQ: ");
        sb.AppendLine(string.Join("; ", curve.Select(p => $"{p.Frequency.ToString("0.##", CultureInfo.InvariantCulture)} {p.ValueDb.ToString("0.##", CultureInfo.InvariantCulture)}")));
        return sb.ToString();
    }
}
