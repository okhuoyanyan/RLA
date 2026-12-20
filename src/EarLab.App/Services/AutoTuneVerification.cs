using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>自动调音第二轮实测校验：真的把拟合出的 PEQ 加到扫频/粉噪刺激上，再测量耳机得到验证曲线。</summary>
public sealed class AutoTuneVerification
{
    public string TargetId { get; set; } = "";
    public string TargetName { get; set; } = "";
    public int RequestedBands { get; set; }
    public int UsedBands { get; set; }
    public int Rounds { get; set; }
    public double ToleranceDb { get; set; } = 1.0;
    public double BeforeRmsDb { get; set; }
    public double PredictedRmsDb { get; set; }
    public double VerifiedRmsDb { get; set; }
    public bool Converged { get; set; }
    public double VerifiedPeakDb { get; set; }
    public double VerifiedSnrDb { get; set; }
    public bool IsStereoSystem { get; set; }
    /// <summary>配方/用户听感偏移后的有效目标；为空时报告使用当前 ActiveTarget。</summary>
    public List<CurvePoint> EvaluationTarget { get; set; } = new();
    public string RecipeId { get; set; } = "";
    public string RecipeName { get; set; } = "";
    public double RecipeStrength { get; set; }
    /// <summary>独立的人声/器乐拉条输入值（dB）；无拉条时为空。</summary>
    public Dictionary<string, double> ToneSliderGains { get; set; } = new();
    public string Note { get; set; } = "";
    public List<CurvePoint> VerifiedLeft { get; set; } = new();
    public List<CurvePoint> VerifiedRight { get; set; } = new();
    public List<CurvePoint> VerifiedAverage { get; set; } = new();
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
}