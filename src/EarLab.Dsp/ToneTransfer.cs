namespace EarLab.Dsp;

public sealed class ToneTransferResult
{
    public OpraProduct ProductA { get; init; } = null!;
    public OpraProduct ProductB { get; init; } = null!;
    public OpraPreset PresetA { get; init; } = null!;
    public OpraPreset PresetB { get; init; } = null!;
    public string GroupKey { get; init; } = "";
    public string GroupLabel { get; init; } = "";
    public List<CurvePoint> EstimatedDifferenceCurve { get; init; } = new();
    public EqFitResult Fit { get; init; } = null!;
    public string Summary { get; init; } = "";
}

/// <summary>
/// OPRA-only tone transfer: for presets in the same reference group, M_A + E_A ≈ T and M_B + E_B ≈ T,
/// so M_B − M_A ≈ E_A − E_B (up to a constant). Target T cancels; no raw measurements are needed.
/// </summary>
public static class ToneTransfer
{
    public static ToneTransferResult CreateTransfer(OpraPreset presetA, OpraProduct productA, OpraPreset presetB, OpraProduct productB, int maxBands = 10, int sampleRate = 48000)
    {
        if (productA.Subtype != "in_ear" || productB.Subtype != "in_ear")
            throw new InvalidOperationException("首版 OPRA 音色迁移只对入耳式耳机开放。");
        if (string.IsNullOrEmpty(presetA.ReferenceGroupKey) || !string.Equals(presetA.ReferenceGroupKey, presetB.ReferenceGroupKey, StringComparison.Ordinal))
            throw new InvalidOperationException("两条预置不在同一个参考组，无法用差分法迁移。");
        var grid = FrequencyCurve.CreateLogGrid(480);
        var eqA = EqMath.EffectCurve(presetA.Bands, sampleRate, 480);
        var eqB = EqMath.EffectCurve(presetB.Bands, sampleRate, 480);
        var diff = new List<CurvePoint>(480);
        for (int i = 0; i < 480; i++) diff.Add(new CurvePoint(grid[i], eqA[i].ValueDb - eqB[i].ValueDb));
        diff = FrequencyCurve.NormalizeAt(diff);
        var zero = grid.Select(f => new CurvePoint(f, 0.0)).ToList();
        var opt = new EqFitOptions { MaxBands = maxBands, SampleRate = sampleRate, FMin = 30, FMax = 10000, ExtraBandMinImprovementDb = 0.15 };
        var fit = EqOptimizer.Fit(zero, diff, opt);
        var info = ReferenceGrouping.Classify(presetB, productB);
        string summary = $"OPRA 音色迁移（近似）：{productA.DisplayName} → {productB.DisplayName}；参考组 {info.Label}；差分拟合 {fit.Bands.Count} 段，加权 RMS {fit.BeforeWeightedRmsDb:0.00} → {fit.AfterWeightedRmsDb:0.00} dB；由预置反推，非实测原始频响。";
        return new ToneTransferResult
        {
            ProductA = productA, ProductB = productB, PresetA = presetA, PresetB = presetB,
            GroupKey = presetB.ReferenceGroupKey, GroupLabel = info.Label,
            EstimatedDifferenceCurve = diff, Fit = fit, Summary = summary
        };
    }
}
