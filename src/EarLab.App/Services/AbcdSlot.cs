using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>ABCD 槽中的完整调音方案快照：自动即时保存目标、听感拉条、PEQ、左右独立修正与校验元数据。</summary>
public sealed class AbcdSlot
{
    public bool IsSaved { get; set; }
    public string Name { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string TargetName { get; set; } = "";
    public List<EqBand> Bands { get; set; } = new();
    public List<EqBand> LeftBands { get; set; } = new();
    public List<EqBand> RightBands { get; set; } = new();
    public bool StereoMatchEnabled { get; set; }
    public double ChannelBalanceDb { get; set; }
    public double PreampDb { get; set; }
    public string Source { get; set; } = "";
    public Dictionary<string, double> ToneSliderGains { get; set; } = new();
    public AutoTuneVerification? Verification { get; set; }
    public MeasurementResult? Left { get; set; }
    public MeasurementResult? Right { get; set; }
    public string RecipeId { get; set; } = "";
    public string RecipeName { get; set; } = "";
    public double RecipeStrength { get; set; }
    public string CalibrationName { get; set; } = "";
    public string CalibrationSha256 { get; set; } = "";
    public string OutputDeviceName { get; set; } = "";
    public string InputDeviceName { get; set; } = "";
    public DateTimeOffset SavedAt { get; set; }
}
