namespace EarLab.Dsp;

/// <summary>Log-frequency curve helpers. Curves are kept sorted by frequency.</summary>
public static class FrequencyCurve
{
    public const double MinFrequency = 20.0;
    public const double MaxFrequency = 20000.0;
    public const double ReferenceFrequency = 1000.0;
    public const int DefaultGridCount = 480;

    public static double[] CreateLogGrid(int count = DefaultGridCount, double fMin = MinFrequency, double fMax = MaxFrequency)
    {
        if (count < 2) throw new ArgumentOutOfRangeException(nameof(count));
        if (fMin <= 0 || fMax <= fMin) throw new ArgumentOutOfRangeException(nameof(fMin));
        var grid = new double[count];
        double a = Math.Log10(fMin);
        double b = Math.Log10(fMax);
        for (int i = 0; i < count; i++)
            grid[i] = Math.Pow(10.0, a + (b - a) * i / (count - 1));
        return grid;
    }

    public static List<CurvePoint> CreateLogCurve(IEnumerable<CurvePoint> points, int count = DefaultGridCount, double fMin = MinFrequency, double fMax = MaxFrequency)
    {
        var sorted = EnsureSorted(points);
        var grid = CreateLogGrid(count, fMin, fMax);
        var values = ResampleLog(sorted, grid);
        var result = new List<CurvePoint>(count);
        for (int i = 0; i < count; i++) result.Add(new CurvePoint(grid[i], values[i]));
        return result;
    }

    public static List<CurvePoint> EnsureSorted(IEnumerable<CurvePoint> points)
    {
        var list = points
            .Where(p => double.IsFinite(p.Frequency) && p.Frequency > 0 && double.IsFinite(p.ValueDb))
            .OrderBy(p => p.Frequency)
            .Select(p => new CurvePoint(p.Frequency, p.ValueDb))
            .ToList();
        if (list.Count < 2) return list;
        var dedup = new List<CurvePoint>(list.Count) { list[0] };
        for (int i = 1; i < list.Count; i++)
        {
            if (Math.Abs(list[i].Frequency - dedup[^1].Frequency) < 1e-9)
                dedup[^1] = new CurvePoint(dedup[^1].Frequency, (dedup[^1].ValueDb + list[i].ValueDb) / 2);
            else dedup.Add(list[i]);
        }
        return dedup;
    }

    public static double InterpolateLog(IReadOnlyList<CurvePoint> sortedPoints, double frequency)
    {
        int n = sortedPoints.Count;
        if (n == 0) return 0;
        if (n == 1 || frequency <= sortedPoints[0].Frequency) return sortedPoints[0].ValueDb;
        if (frequency >= sortedPoints[n - 1].Frequency) return sortedPoints[n - 1].ValueDb;
        int lo = 0, hi = n - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (sortedPoints[mid].Frequency <= frequency) lo = mid; else hi = mid;
        }
        double f0 = sortedPoints[lo].Frequency, f1 = sortedPoints[hi].Frequency;
        if (f1 <= f0) return sortedPoints[lo].ValueDb;
        double t = Math.Log(frequency / f0) / Math.Log(f1 / f0);
        return sortedPoints[lo].ValueDb + (sortedPoints[hi].ValueDb - sortedPoints[lo].ValueDb) * t;
    }

    public static double[] ResampleLog(IReadOnlyList<CurvePoint> sortedPoints, IReadOnlyList<double> targetFrequencies)
    {
        var result = new double[targetFrequencies.Count];
        for (int i = 0; i < result.Length; i++) result[i] = InterpolateLog(sortedPoints, targetFrequencies[i]);
        return result;
    }

    public static double[] ToFrequencies(IReadOnlyList<CurvePoint> points)
    {
        var result = new double[points.Count];
        for (int i = 0; i < points.Count; i++) result[i] = points[i].Frequency;
        return result;
    }

    public static double[] ToValues(IReadOnlyList<CurvePoint> points)
    {
        var result = new double[points.Count];
        for (int i = 0; i < points.Count; i++) result[i] = points[i].ValueDb;
        return result;
    }

    public static List<CurvePoint> NormalizeAt(IReadOnlyList<CurvePoint> points, double referenceHz = ReferenceFrequency)
    {
        var sorted = EnsureSorted(points);
        double refValue = InterpolateLog(sorted, referenceHz);
        for (int i = 0; i < sorted.Count; i++) sorted[i].ValueDb -= refValue;
        return sorted;
    }

    public static List<CurvePoint> AddDb(IReadOnlyList<CurvePoint> points, IReadOnlyList<CurvePoint> delta)
    {
        var sortedDelta = EnsureSorted(delta);
        var result = new List<CurvePoint>(points.Count);
        foreach (var p in points) result.Add(new CurvePoint(p.Frequency, p.ValueDb + InterpolateLog(sortedDelta, p.Frequency)));
        return result;
    }

    public static List<CurvePoint> Subtract(IReadOnlyList<CurvePoint> a, IReadOnlyList<CurvePoint> b)
    {
        var sortedB = EnsureSorted(b);
        var result = new List<CurvePoint>(a.Count);
        foreach (var p in a) result.Add(new CurvePoint(p.Frequency, p.ValueDb - InterpolateLog(sortedB, p.Frequency)));
        return result;
    }

    public static List<CurvePoint> Scale(IReadOnlyList<CurvePoint> points, double factor)
    {
        return points.Select(p => new CurvePoint(p.Frequency, p.ValueDb * factor)).ToList();
    }

    public static double RmsDifference(IReadOnlyList<CurvePoint> a, IReadOnlyList<CurvePoint> b, double fMin = 100, double fMax = 8000)
    {
        var sortedB = EnsureSorted(b);
        double sum = 0; int count = 0;
        foreach (var p in a)
        {
            if (p.Frequency < fMin || p.Frequency > fMax) continue;
            double d = p.ValueDb - InterpolateLog(sortedB, p.Frequency);
            sum += d * d; count++;
        }
        return count == 0 ? 0 : Math.Sqrt(sum / count);
    }

    /// <summary>Fractional-octave smoothing by averaging dB over a log-frequency window centred on each point.</summary>
    public static List<CurvePoint> SmoothFractionalOctave(IReadOnlyList<CurvePoint> points, double fraction, int count = DefaultGridCount, double fMin = MinFrequency, double fMax = MaxFrequency)
    {
        if (fraction <= 0 || double.IsNaN(fraction)) throw new ArgumentOutOfRangeException(nameof(fraction));
        var sorted = EnsureSorted(points);
        var result = new List<CurvePoint>(count);
        double halfOctave = 1.0 / (2.0 * fraction);
        double factor = Math.Pow(2.0, halfOctave);
        const int taps = 17;
        for (int i = 0; i < count; i++)
        {
            double f = i == 0 ? fMin : Math.Pow(10.0, Math.Log10(fMin) + (Math.Log10(fMax) - Math.Log10(fMin)) * i / (count - 1));
            double lo = Math.Log(f / factor), hi = Math.Log(f * factor);
            double sum = 0;
            for (int k = 0; k < taps; k++)
            {
                double lf = lo + (hi - lo) * (k + 0.5) / taps;
                sum += InterpolateLog(sorted, Math.Exp(lf));
            }
            result.Add(new CurvePoint(f, sum / taps));
        }
        return result;
    }

    public static List<CurvePoint> SmoothFractionalOctaveOnGrid(IReadOnlyList<CurvePoint> logGridPoints, double fraction)
    {
        if (fraction <= 0 || double.IsNaN(fraction)) throw new ArgumentOutOfRangeException(nameof(fraction));
        var sorted = EnsureSorted(logGridPoints);
        var result = new List<CurvePoint>(sorted.Count);
        double factor = Math.Pow(2.0, 1.0 / (2.0 * fraction));
        const int taps = 15;
        foreach (var p in sorted)
        {
            double lo = Math.Log(p.Frequency / factor), hi = Math.Log(p.Frequency * factor);
            double sum = 0;
            for (int k = 0; k < taps; k++) sum += InterpolateLog(sorted, Math.Exp(lo + (hi - lo) * (k + 0.5) / taps));
            result.Add(new CurvePoint(p.Frequency, sum / taps));
        }
        return result;
    }
}
