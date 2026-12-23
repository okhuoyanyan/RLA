using System.Text.Json.Serialization;

namespace EarLab.Dsp;

public sealed class CurvePoint
{
    public double Frequency { get; set; }
    public double ValueDb { get; set; }

    public CurvePoint() { }
    public CurvePoint(double frequency, double valueDb)
    {
        Frequency = frequency;
        ValueDb = valueDb;
    }
}

public enum EqBandType
{
    Peak,
    LowShelf,
    HighShelf,
    LowPass,
    HighPass,
    BandPass,
    Notch
}

public sealed class EqBand
{
    public EqBandType Type { get; set; } = EqBandType.Peak;
    public bool Enabled { get; set; } = true;
    public bool Locked { get; set; }
    public double Frequency { get; set; } = 1000;
    public double GainDb { get; set; }
    public double Q { get; set; } = 1.0;
    public double? Slope { get; set; }

    public EqBand Clone() => (EqBand)MemberwiseClone();

    public static string TypeLabel(EqBandType type) => type switch
    {
        EqBandType.Peak => "PK 峰值",
        EqBandType.LowShelf => "LSC 低架",
        EqBandType.HighShelf => "HSC 高架",
        EqBandType.LowPass => "低通",
        EqBandType.HighPass => "高通",
        EqBandType.BandPass => "带通",
        EqBandType.Notch => "陷波",
        _ => type.ToString()
    };
}

public sealed class TargetCurve
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string License { get; set; } = "";
    [JsonIgnore] public bool VerifiedSource { get; init; }
    public string Rig { get; set; } = "测量体系待核实";
    public string Note { get; set; } = "";
    /// <summary>面向普通用户的定位、听感预期和适用提醒；旧数据缺失时为空，由 UI 提供后备文案。</summary>
    [JsonIgnore] public string Group { get; set; } = "参考";
    [JsonIgnore] public string Summary { get; set; } = "";
    [JsonIgnore] public string FitFor { get; set; } = "";
    [JsonIgnore] public string Caution { get; set; } = "";
    public List<CurvePoint> Points { get; set; } = new();

    [JsonIgnore]
    public string DisplayName => Name;
    public override string ToString() => Name;
}

public sealed class EqFitOptions
{
    public int MaxBands { get; set; } = 10;
    public int SampleRate { get; set; } = 48000;
    public double ExtraBandMinImprovementDb { get; set; } = 0.15;
    public List<EqBand> LockedBands { get; set; } = new();
    public bool AllowShelves { get; set; } = true;
    public double FMin { get; set; } = 30;
    public double FMax { get; set; } = 10000;
    /// <summary>单频点累计正增益上限（dB），避免耳机低频物理滚降导致栈叠出 +30~40 dB 极端增益与过低前级。</summary>
    public double MaxTotalBoostDb { get; set; } = 12.0;
    /// <summary>单频点累计负衰减下限（dB）。</summary>
    public double MaxTotalCutDb { get; set; } = 15.0;
    /// <summary>True 时按请求段数尽量填满（用于 20 段默认/RLP 20 槽兼容），不因额外段改善阈值而剪枝。</summary>
    public bool FillBands { get; set; }
}

public sealed class EqFitResult
{
    public List<EqBand> Bands { get; set; } = new();
    public double BeforeWeightedRmsDb { get; set; }
    public double AfterWeightedRmsDb { get; set; }
    public double PreampDb { get; set; }
    public int MaxRequestedBands { get; set; }
    public List<CurvePoint> FittedCurve { get; set; } = new();
}
