namespace EarLab.Dsp;

/// <summary>Deterministic, constrained parametric-EQ fitter. Extra bands must earn their place.</summary>
public static class EqOptimizer
{
    private const int FitPointCount = 220;

    public static EqFitResult Fit(IReadOnlyList<CurvePoint> measured, IReadOnlyList<CurvePoint> target, EqFitOptions? options = null, double referenceHz = FrequencyCurve.ReferenceFrequency)
    {
        options ??= new EqFitOptions();
        if (options.MaxBands < 1 || options.MaxBands > 20) throw new ArgumentOutOfRangeException(nameof(options.MaxBands), "1–20 段。");
        var (m, t, fmin, fmax) = CommonBand(measured, target, options.FMin, options.FMax, referenceHz);
        // 不修改调用者的设置。优化中的滤波器中心也必须处于共同频带。
        options = new EqFitOptions
        {
            FMin = fmin, FMax = fmax, AllowShelves = options.AllowShelves, LockedBands = options.LockedBands,
            MaxBands = options.MaxBands, SampleRate = options.SampleRate, FillBands = options.FillBands,
            MaxTotalBoostDb = options.MaxTotalBoostDb, MaxTotalCutDb = options.MaxTotalCutDb,
            ExtraBandMinImprovementDb = options.ExtraBandMinImprovementDb
        };
        var grid = FrequencyCurve.CreateLogGrid(FitPointCount, fmin, fmax);
        var M = FrequencyCurve.ResampleLog(m, grid);
        var T = FrequencyCurve.ResampleLog(t, grid);
        var D = new double[grid.Length];
        for (int i = 0; i < grid.Length; i++) D[i] = T[i] - M[i];
        var curveD = new List<CurvePoint>(grid.Length);
        for (int i = 0; i < grid.Length; i++) curveD.Add(new CurvePoint(grid[i], D[i]));
        var smoothedD = FrequencyCurve.SmoothFractionalOctaveOnGrid(curveD, 12.0);
        D = FrequencyCurve.ToValues(smoothedD);
        var weights = new double[grid.Length];
        for (int i = 0; i < grid.Length; i++)
        {
            double f = grid[i];
            if (f < 30 || f > 10000) weights[i] = 0;
            else if (f <= 8000) weights[i] = 1.0;
            else weights[i] = 1.0 - 0.7 * (f - 8000) / 2000.0; // 8–10 kHz taper to 0.3
        }
        double sumW = weights.Sum();
        if (sumW <= 0) throw new ArgumentException("拟合权重为空。");

        var bands = new List<EqBand>();
        foreach (var l in options.LockedBands)
            if (l != null) { var c = l.Clone(); c.Locked = true; bands.Add(c); }
        if (bands.Count > options.MaxBands) throw new ArgumentException("锁定频段数超过了最大拟合段数。");
        int limit = options.MaxBands;
        double fs = options.SampleRate;
        var total = new double[grid.Length];
        foreach (var b in bands) AddTo(total, EvaluateBandDb(b, grid, fs));
        double before = WeightedRms(D, total, weights, sumW);
        double current = before;

        int guard = 0;
        while (bands.Count < limit && guard++ < 24)
        {
            var residual = new double[grid.Length];
            for (int i = 0; i < grid.Length; i++) residual[i] = D[i] - total[i];
            var candidates = BuildCandidates(bands, residual, grid, weights, options);
            EqBand? best = null; double bestRms = current; double[]? bestCurve = null;
            EqBand? fallback = null; double fallbackRms = double.MaxValue; double[]? fallbackCurve = null;
            foreach (var cand in candidates)
            {
                var curve = EvaluateBandDb(cand, grid, fs);
                var trial = new double[grid.Length];
                for (int i = 0; i < grid.Length; i++) trial[i] = total[i] + curve[i];
                if (!RespectsTotalBounds(trial, total, options)) continue;
                double rms = WeightedRms(D, trial, weights, sumW);
                if (rms < fallbackRms) { fallbackRms = rms; fallback = cand; fallbackCurve = curve; }
                if (rms < bestRms - 1e-7) { bestRms = rms; best = cand; bestCurve = curve; }
            }
            double required = options.FillBands ? 1e-7 : bands.Count >= 10 ? Math.Max(0.01, options.ExtraBandMinImprovementDb) : 0.02;
            if (options.FillBands && (best == null || bestCurve == null) && fallback != null) { best = fallback; bestCurve = fallbackCurve; bestRms = fallbackRms; }
            if (best == null || bestCurve == null || (!options.FillBands && current - bestRms < required)) break;
            bands.Add(best);
            AddTo(total, bestCurve);
            OptimizeBands(bands, D, grid, weights, fs, sumW, rounds: 9, options);
            total = EvaluateAll(bands, grid, fs);
            double afterStep = WeightedRms(D, total, weights, sumW);
            double stepTolerance = options.FillBands ? 0.06 : 1e-5;
            if (afterStep > current + stepTolerance || (!options.FillBands && afterStep >= current - 1e-5))
            {
                bands.RemoveAt(bands.Count - 1);
                total = EvaluateAll(bands, grid, fs);
                break;
            }
            current = options.FillBands ? afterStep : Math.Min(current, afterStep);
        }
        if (options.FillBands && bands.Count < limit)
        {
            // 满段模式：优化器找不到有意义的额外候选时，用残差引导的温和窄峰补足到请求段数（不剪枝，不靠停用/0 dB 占位）。
            total = EvaluateAll(bands, grid, fs);
            int fallbackIndex = 0;
            while (bands.Count < limit)
            {
                double bestScore = -1, bestF = 1000, bestErr = 0;
                for (int i = 0; i < grid.Length; i++)
                {
                    double f = grid[i];
                    if (f < 30 || f > 10000 || weights[i] <= 0) continue;
                    if (bands.Any(b => Math.Abs(Math.Log2(b.Frequency / f)) < 0.06)) continue;
                    double err = D[i] - total[i];
                    if (err > 0 && total[i] >= options.MaxTotalBoostDb - 0.1) continue;
                    if (err < 0 && total[i] <= -options.MaxTotalCutDb + 0.1) continue;
                    double score = Math.Abs(err) * weights[i];
                    if (score > bestScore) { bestScore = score; bestF = f; bestErr = err; }
                }
                if (bestScore < 0)
                {
                    bestF = 40 * Math.Pow(14000.0 / 40.0, (bands.Count + 0.5) / limit);
                    bestErr = D[NearestGridIndex(grid, bestF)] - total[NearestGridIndex(grid, bestF)];
                }
                int idx = NearestGridIndex(grid, bestF);
                double maxAdd = Math.Max(0, options.MaxTotalBoostDb - total[idx]);
                double maxSub = Math.Max(0, options.MaxTotalCutDb + total[idx]);
                double gain = Math.Clamp(bestErr * 0.5, -Math.Min(1.5, maxSub), Math.Min(1.5, maxAdd));
                if (Math.Abs(gain) < 0.02) gain = 0.0;
                var extra = new EqBand { Type = EqBandType.Peak, Frequency = Math.Round(bestF, 2), GainDb = Math.Round(gain, 2), Q = 2.0, Enabled = true };
                ClampBand(extra, options);
                bands.Add(extra);
                AddTo(total, EvaluateBandDb(extra, grid, fs));
                fallbackIndex++;
            }
        }
        OptimizeBands(bands, D, grid, weights, fs, sumW, rounds: 8, options);
        total = EvaluateAll(bands, grid, fs);
        double after = WeightedRms(D, total, weights, sumW);
        // drop trailing non-earning extra bands (only above 10；FillBands 表示明确要满段)
        while (!options.FillBands && bands.Count > 10 && !bands[^1].Locked)
        {
            var without = bands.Take(bands.Count - 1).ToList();
            var e = EvaluateAll(without, grid, fs);
            double rms = WeightedRms(D, e, weights, sumW);
            if (rms - after > options.ExtraBandMinImprovementDb) break;
            bands = without; after = rms; total = e;
        }
        var fitted = new List<CurvePoint>(grid.Length);
        for (int i = 0; i < grid.Length; i++) fitted.Add(new CurvePoint(grid[i], total[i]));
        return new EqFitResult
        {
            Bands = bands,
            BeforeWeightedRmsDb = before,
            AfterWeightedRmsDb = after,
            PreampDb = EqMath.ComputeSafePreampDb(bands, fs),
            MaxRequestedBands = options.MaxBands,
            FittedCurve = fitted
        };
    }

    /// <summary>左右耳独立拟合：分别对左/右实测与目标拟合 PEQ，并计算两耳 200 Hz–4 kHz 绝对灵敏度差（推荐 L/R 平衡补偿 dB）。</summary>
    public static (EqFitResult LeftFit, EqFitResult RightFit, double RecommendedBalanceDb, double PreampDb) FitStereoPair(
        IReadOnlyList<CurvePoint> left,
        IReadOnlyList<CurvePoint> right,
        IReadOnlyList<CurvePoint> target,
        EqFitOptions? options = null)
    {
        options ??= new EqFitOptions();
        var lFit = Fit(left, target, options);
        var rFit = Fit(right, target, options);
        double fs = options.SampleRate;
        double safePreamp = Math.Min(lFit.PreampDb, rFit.PreampDb);
        double recBal = ComputeRecommendedBalanceDb(left, right);
        return (lFit, rFit, recBal, safePreamp);
    }

    /// <summary>根据未归一的左右耳实测曲线在 200 Hz–4 kHz 的平均电平差，返回建议向右声道偏移的平衡补偿 dB（限制在 ±4 dB）。</summary>
    public static double ComputeRecommendedBalanceDb(IReadOnlyList<CurvePoint> left, IReadOnlyList<CurvePoint> right)
    {
        if (left.Count < 10 || right.Count < 10) return 0;
        var ls = FrequencyCurve.EnsureSorted(left);
        var rs = FrequencyCurve.EnsureSorted(right);
        var grid = FrequencyCurve.CreateLogGrid(80, 200, 4000);
        double sum = 0;
        foreach (double f in grid) sum += FrequencyCurve.InterpolateLog(ls, f) - FrequencyCurve.InterpolateLog(rs, f);
        double diff = sum / grid.Length; // >0 表示左耳更响，应正值向右耳倾斜或负值衰减左耳
        if (!double.IsFinite(diff) || Math.Abs(diff) < 0.15) return 0;
        return Math.Round(Math.Clamp(diff, -4.0, 4.0), 2);
    }

    /// <summary>与拟合内部同口径的加权残余 RMS（dB，1 kHz 对齐，30–10 kHz；8–10 kHz 权重渐降；12 段/倍频程平滑）。</summary>
    public static double WeightedRmsDb(IReadOnlyList<CurvePoint> measured, IReadOnlyList<CurvePoint> target, double fMin = 30, double fMax = 10000, double referenceHz = FrequencyCurve.ReferenceFrequency)
    {
        var (m, t, fmin, fmax) = CommonBand(measured, target, fMin, fMax, referenceHz);
        var grid = FrequencyCurve.CreateLogGrid(FitPointCount, fmin, fmax);
        var M = FrequencyCurve.ResampleLog(m, grid); var T = FrequencyCurve.ResampleLog(t, grid);
        var curveD = new List<CurvePoint>(grid.Length);
        for (int i = 0; i < grid.Length; i++) curveD.Add(new CurvePoint(grid[i], T[i] - M[i]));
        var D = FrequencyCurve.ToValues(FrequencyCurve.SmoothFractionalOctaveOnGrid(curveD, 12.0));
        var weights = new double[grid.Length];
        for (int i = 0; i < grid.Length; i++) { double f = grid[i]; weights[i] = (f < 30 || f > 10000) ? 0 : f <= 8000 ? 1.0 : 1.0 - 0.7 * (f - 8000) / 2000.0; }
        double sumW = weights.Sum(); if (sumW <= 0) return 0;
        return WeightedRms(D, new double[grid.Length], weights, sumW);
    }

    private static (List<CurvePoint>, List<CurvePoint>, double, double) CommonBand(
        IReadOnlyList<CurvePoint> measured, IReadOnlyList<CurvePoint> target, double min, double max, double reference)
    {
        var m = FrequencyCurve.EnsureSorted(measured);
        var t = FrequencyCurve.EnsureSorted(target);
        double lo = Math.Max(m[0].Frequency, t[0].Frequency);
        double hi = Math.Min(m[^1].Frequency, t[^1].Frequency);
        double fmin = Math.Max(lo, Math.Max(20, min)), fmax = Math.Min(hi, Math.Min(18000, max));
        if (!(fmin < fmax) || !double.IsFinite(reference)) throw new ArgumentException("实测和目标缺少共同拟合频段或参考频率无效。");
        double anchor = Math.Clamp(reference, lo, hi);
        return (FrequencyCurve.NormalizeAt(m, anchor), FrequencyCurve.NormalizeAt(t, anchor), fmin, fmax);
    }

    private static List<EqBand> BuildCandidates(List<EqBand> existing, double[] residual, double[] grid, double[] weights, EqFitOptions opt)
    {
        var list = new List<EqBand>();
        double fs = opt.SampleRate;
        bool hasLow = existing.Any(b => b.Enabled && b.Type == EqBandType.LowShelf);
        bool hasHigh = existing.Any(b => b.Enabled && b.Type == EqBandType.HighShelf);
        if (opt.AllowShelves && !hasLow && opt.FMin <= 300)
        {
            double sum = 0, wsum = 0;
            for (int i = 0; i < grid.Length; i++) if (grid[i] <= 280) { sum += residual[i] * weights[i]; wsum += weights[i]; }
            double gain = wsum > 0 ? Math.Clamp(sum / wsum, -10, 10) : 0;
            foreach (double fc in new[] { 70.0, 90, 110, 140, 180, 230 })
            {
                var b = new EqBand { Type = EqBandType.LowShelf, Frequency = fc, GainDb = gain, Q = 0.70, Enabled = true };
                ClampBand(b, opt); list.Add(b);
            }
        }
        if (opt.AllowShelves && !hasHigh)
        {
            double sum = 0, wsum = 0;
            for (int i = 0; i < grid.Length; i++) if (grid[i] >= 3000 && weights[i] > 0) { sum += residual[i] * weights[i]; wsum += weights[i]; }
            double gain = wsum > 0 ? Math.Clamp(sum / wsum, -8, 8) : 0;
            if (Math.Abs(gain) > 0.25)
                foreach (double fc in new[] { 3000.0, 4000, 5000, 6500, 8000, 10000 })
                {
                    var b = new EqBand { Type = EqBandType.HighShelf, Frequency = fc, GainDb = gain, Q = 0.70, Enabled = true };
                    ClampBand(b, opt); list.Add(b);
                }
        }
        var order = Enumerable.Range(0, grid.Length).Where(i => weights[i] > 0)
            .OrderByDescending(i => Math.Abs(residual[i]) * weights[i]).ToArray();
        foreach (int sign in new[] { 1, -1 })
        {
            var selected = new List<double>();
            foreach (int i in order)
            {
                if (selected.Count >= 3) break;
                if (Math.Sign(residual[i]) != sign || Math.Abs(residual[i]) < 0.25) continue;
                double f = grid[i];
                if (selected.Any(s => Math.Abs(Math.Log2(f / s)) < 0.28)) continue;
                selected.Add(f);
                foreach (double q in new[] { 0.7, 1.0, 1.5, 2.2, 3.2 })
                {
                    if (f > 6000 && q > 2.5) continue;
                    var b = new EqBand { Type = EqBandType.Peak, Frequency = f, GainDb = Math.Clamp(residual[i], -10, 10), Q = q, Enabled = true };
                    ClampBand(b, opt); list.Add(b);
                }
            }
        }
        // de-duplicate identical type/frequency/gain/q
        return list.GroupBy(b => $"{b.Type}|{b.Frequency:0.###}|{b.GainDb:0.###}|{b.Q:0.###}").Select(g => g.First()).ToList();
    }

    private static bool RespectsTotalBounds(double[] trial, double[] previous, EqFitOptions? opt)
    {
        double maxBoost = opt?.MaxTotalBoostDb ?? 12.0;
        double maxCut = opt?.MaxTotalCutDb ?? 15.0;
        for (int i = 0; i < trial.Length; i++)
        {
            if (trial[i] > maxBoost && trial[i] > previous[i] + 1e-6) return false;
            if (trial[i] < -maxCut && trial[i] < previous[i] - 1e-6) return false;
        }
        return true;
    }

    private static void OptimizeBands(List<EqBand> bands, double[] D, double[] grid, double[] weights, double fs, double sumW, int rounds, EqFitOptions? opt = null)
    {
        int n = bands.Count;
        if (n == 0) return;
        var curves = bands.Select(b => EvaluateBandDb(b, grid, fs)).ToArray();
        var total = new double[grid.Length];
        foreach (var c in curves) AddTo(total, c);
        double current = WeightedRms(D, total, weights, sumW);
        double stepF = 0.18, stepG = 1.6, stepQ = 0.28;
        for (int r = 0; r < rounds; r++)
        {
            for (int bi = 0; bi < n; bi++)
            {
                var b = bands[bi];
                if (b.Locked) continue;
                for (int pass = 0; pass < 2; pass++)
                {
                    // frequency
                    foreach (double dir in new[] { 1.0, -1.0 })
                    {
                        var trial = b.Clone(); trial.Frequency *= Math.Pow(2.0, dir * stepF); ClampBand(trial, opt);
                        TryAccept(b, trial, bi, D, grid, weights, fs, sumW, curves, total, ref current, opt);
                    }
                    // gain
                    foreach (double dir in new[] { 1.0, -1.0 })
                    {
                        var trial = b.Clone(); trial.GainDb += dir * stepG; ClampBand(trial, opt);
                        TryAccept(b, trial, bi, D, grid, weights, fs, sumW, curves, total, ref current, opt);
                    }
                    // Q
                    if (b.Type == EqBandType.Peak || b.Type == EqBandType.LowShelf || b.Type == EqBandType.HighShelf)
                    foreach (double dir in new[] { 1.0, -1.0 })
                    {
                        var trial = b.Clone(); trial.Q *= Math.Pow(2.0, dir * stepQ); ClampBand(trial, opt);
                        TryAccept(b, trial, bi, D, grid, weights, fs, sumW, curves, total, ref current, opt);
                    }
                }
            }
            stepF *= 0.60; stepG *= 0.60; stepQ *= 0.60;
        }
    }

    private static void TryAccept(EqBand original, EqBand trial, int bi, double[] D, double[] grid, double[] weights, double fs, double sumW, double[][] curves, double[] total, ref double current, EqFitOptions? opt)
    {
        if (Math.Abs(trial.Frequency - original.Frequency) < 1e-9 && Math.Abs(trial.GainDb - original.GainDb) < 1e-9 && Math.Abs(trial.Q - original.Q) < 1e-9) return;
        var newCurve = EvaluateBandDb(trial, grid, fs);
        var trialTotal = new double[total.Length];
        for (int i = 0; i < total.Length; i++) trialTotal[i] = total[i] - curves[bi][i] + newCurve[i];
        if (!RespectsTotalBounds(trialTotal, total, opt)) return;
        double rms = WeightedRms(D, trialTotal, weights, sumW);
        if (rms < current - 1e-8)
        {
            original.Frequency = trial.Frequency; original.GainDb = trial.GainDb; original.Q = trial.Q;
            original.Type = trial.Type; original.Slope = trial.Slope; original.Enabled = trial.Enabled; original.Locked = false;
            curves[bi] = newCurve; Array.Copy(trialTotal, total, total.Length); current = rms;
        }
    }

    private static void ClampBand(EqBand b, EqFitOptions? opt)
    {
        double fmin = opt?.FMin ?? 30, fmax = opt?.FMax ?? 10000;
        if (b.Type == EqBandType.Peak)
        {
            b.Frequency = Math.Clamp(b.Frequency, Math.Max(30, fmin), Math.Min(10000, fmax));
            double maxQ = b.Frequency > 6000 ? 2.5 : 4.0;
            b.Q = Math.Clamp(b.Q, 0.4, maxQ);
            b.GainDb = Math.Clamp(b.GainDb, -10, 10);
        }
        else if (b.Type == EqBandType.LowShelf)
        {
            b.Frequency = Math.Clamp(b.Frequency, Math.Max(30, fmin), Math.Min(300, fmax));
            b.Q = Math.Clamp(b.Q, 0.5, 1.2);
            b.GainDb = Math.Clamp(b.GainDb, -10, 10);
        }
        else if (b.Type == EqBandType.HighShelf)
        {
            b.Frequency = Math.Clamp(b.Frequency, Math.Max(2000, fmin), Math.Min(10000, fmax));
            b.Q = Math.Clamp(b.Q, 0.5, 1.0);
            b.GainDb = Math.Clamp(b.GainDb, -8, 8);
        }
    }

    private static double[] EvaluateBandDb(EqBand b, double[] grid, double fs)
    {
        if (b == null || !b.Enabled) return new double[grid.Length];
        var bq = Biquad.Create(b, fs);
        var db = new double[grid.Length];
        for (int i = 0; i < grid.Length; i++) db[i] = 20.0 * Math.Log10(Math.Max(1e-12, bq.Magnitude(grid[i], fs)));
        return db;
    }

    private static double[] EvaluateAll(List<EqBand> bands, double[] grid, double fs)
    {
        var total = new double[grid.Length];
        foreach (var b in bands) if (b.Enabled) AddTo(total, EvaluateBandDb(b, grid, fs));
        return total;
    }

    private static void AddTo(double[] total, double[] add) { for (int i = 0; i < total.Length; i++) total[i] += add[i]; }

    private static int NearestGridIndex(double[] grid, double f)
    {
        int best = 0; double d = double.MaxValue;
        for (int i = 0; i < grid.Length; i++) { double x = Math.Abs(Math.Log(grid[i] / f)); if (x < d) { d = x; best = i; } }
        return best;
    }

    private static double WeightedRms(double[] D, double[] E, double[] w, double sumW)
    {
        double sum = 0;
        for (int i = 0; i < D.Length; i++)
        {
            if (w[i] <= 0) continue;
            double e = D[i] - E[i];
            sum += w[i] * e * e;
        }
        return Math.Sqrt(sum / sumW);
    }
}
