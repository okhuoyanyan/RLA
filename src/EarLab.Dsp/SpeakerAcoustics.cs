using System.Globalization;
using System.Numerics;
using System.Text;
using MathNet.Numerics.IntegralTransforms;

namespace EarLab.Dsp;

public enum SpeakerWiringMode
{
    StandardDirect = 0,          // 声卡输出声道与物理音箱一致
    StereoDacPhysical21 = 1,     // 2.0 立体声声卡接物理 2.1 低音炮
    VirtualPhantomCenter = 2,    // 5.1/7.1 声卡缺失中置（如 4.1）：中置等功率混入 FL+FR
    VirtualNoCenterNoSub = 3     // 5.1/7.1 声卡既无中置也无低音炮（如 4.0）：虚拟中置 + 低音重定向到 FL+FR
}

public sealed record SpeakerChannelSpec(
    string Id,
    string Name,
    string ShortTag,
    int WaveChannelIndex,
    double AzimuthDeg,
    double ElevationDeg,
    bool IsSubwoofer,
    double DefaultDistanceM)
{
    public bool IsHeight => ElevationDeg > 5;
}

public sealed record SpeakerLayoutSpec(
    string Id,
    string Label,
    string Category,
    int PhysicalSpeakers,
    int PhysicalSubs,
    int RecommendedSoundcardChannels,
    string Description,
    IReadOnlyList<SpeakerChannelSpec> Channels)
{
    public int TotalCount => Channels.Count;
}

public enum BassPortLocation
{
    Rear = 0,    // 后置倒相孔
    Front = 1,   // 前置倒相孔
    Bottom = 2,  // 底置倒相孔
    Sealed = 3   // 密闭箱（无倒相孔）
}

public enum TreatmentKind
{
    Absorption = 0,  // 吸音
    Diffusion = 1    // 扩散
}

public enum AdviceSeverity
{
    Good = 0,
    Warning = 1,
    Critical = 2
}

public sealed class RoomVertex
{
    public double X { get; set; }
    public double Y { get; set; }
    public RoomVertex() { }
    public RoomVertex(double x, double y) { X = x; Y = y; }
}

public sealed record ReflectionPointInfo(
    string SourceChannelId,
    string WallLabel,
    int WallIndex,
    double HitX,
    double HitY,
    double HitHeightM,
    double DistanceFromWallStartM,
    TreatmentKind Treatment,
    string Reason);

public sealed record PlacementAdvisory(
    AdviceSeverity Severity,
    string Category,
    string Title,
    string Detail);

public enum SpeakerFormFactor
{
    BookshelfStand = 0, // 脚架书架箱
    Floorstanding = 1,  // 落地箱
    Desktop = 2         // 桌面近场音箱
}

public enum ObstacleKind
{
    CoffeeTable = 0,    // 茶几
    EquipmentRack = 1,  // 器材架/功放柜
    Desk = 2,           // 电脑桌/书桌
    SideCabinet = 3,    // 边柜/书柜
    Bookshelf = 4,      // 书架（满书天然宽频扩散+吸音）
    Chair = 5           // 座椅/扶手椅
}

public sealed class RoomObstacle
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..6];
    public string Name { get; set; } = "茶几";
    public ObstacleKind Kind { get; set; } = ObstacleKind.CoffeeTable;
    public double CenterX { get; set; } = 1.8;
    public double CenterY { get; set; } = 1.65;
    public double WidthM { get; set; } = 1.1;
    public double DepthM { get; set; } = 0.65;
    public double HeightM { get; set; } = 0.44;
    public double BaseElevationM { get; set; } = 0.0;
}

public sealed record ObstacleAlert(
    string ObstacleId,
    string ObstacleName,
    AdviceSeverity Severity,
    bool DirectPathBlocked,
    bool TopReflectionRisk,
    double? BounceCombHz,
    string Summary,
    List<string>? BlockedChannels = null);

public sealed record PlacementSimulationReport(
    int OverallScore,
    int TriangleScore,
    int BoundaryScore,
    int ModeScore,
    int VerticalScore,
    int ObstacleScore,
    double RecommendedEarHeightM,
    double RecommendedStandHeightCm,
    double FloorOrDeskBounceHz,
    double EffectiveTweeterHeightM,
    List<CurvePoint> PredictedLowMidCurve,
    List<ObstacleAlert> ObstacleAlerts,
    List<PlacementAdvisory> Advisories);

public enum SpeakerToeInMode
{
    StraightForward = 0,          // 正向平行摆位（0° 垂直前墙，声场更宽）
    GentleIn15 = 1,               // 轻微内拗（15° 平衡宽广与结像）
    EquilateralPointToListener = 2, // 等边三角直指皇帝位（结像最准、高频最直达）
    Custom = 3                    // 自定义内拗角度
}

public sealed class RoomConfig
{
    public string LayoutId { get; set; } = "2.1";
    public SpeakerWiringMode WiringMode { get; set; } = SpeakerWiringMode.StereoDacPhysical21;
    public int SoundcardChannels { get; set; } = 2;
    public string RoomShapeId { get; set; } = "rect";
    public double RoomLengthM { get; set; } = 4.8;
    public double RoomWidthM { get; set; } = 3.6;
    public double RoomHeightM { get; set; } = 2.7;
    public double ListenerFromFrontM { get; set; } = 2.95;
    public double ListenerOffsetX { get; set; } = 0.0; // 正为偏右，0 为居中
    public double ListenerEarHeightM { get; set; } = 1.02;
    public double CrossoverHz { get; set; } = 80.0;
    public bool InvertSubPolarity { get; set; }
    // 是否在前墙正中显示电视/幕布参考示意（纯 Hi-Fi / 桌面场景默认关闭，避免莫名横条）
    public bool ShowScreenReference { get; set; }
    // 左右主箱对称联调（拖动 FL 自动镜像对齐 FR）
    public bool LinkStereoSymmetry { get; set; } = true;
    // 音箱摆位朝向 / 内拗方式
    public SpeakerToeInMode ToeInMode { get; set; } = SpeakerToeInMode.EquilateralPointToListener;
    public double ToeInDeg { get; set; } = 30.0;
    // 箱体外形、主低音单元口径、低音炮口径与倒相孔
    public SpeakerFormFactor FormFactor { get; set; } = SpeakerFormFactor.BookshelfStand;
    public double WooferSizeInches { get; set; } = 6.5;
    public double SubwooferSizeInches { get; set; } = 10.0;
    public double SpeakerWidthCm { get; set; } = 21.0;
    public double SpeakerHeightCm { get; set; } = 36.0;
    public double SpeakerDepthCm { get; set; } = 29.0;
    public double StandOrDeskHeightCm { get; set; } = 68.0; // 脚架高度 或 桌面高度 (cm)
    public BassPortLocation PortLocation { get; set; } = BassPortLocation.Rear;
    public double PortDiameterCm { get; set; } = 6.5;
    public double TweeterHeightM { get; set; } = 1.02;
    public List<RoomVertex> Polygon { get; set; } = new();
    public List<RoomObstacle> Obstacles { get; set; } = new();
    public Dictionary<string, RoomVertex> SpeakerPositions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, double> ChannelDistancesM { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>返回指定音箱的水平朝向角（相对正后方 +Y 方向，单位：度；正值向右转，负值向左转）。</summary>
    public double EffectiveFacingAngleDeg(string channelId, RoomVertex spk, RoomVertex listener)
    {
        double directDeg = Math.Atan2(listener.X - spk.X, listener.Y - spk.Y) * 180.0 / Math.PI;
        if (channelId is "FL" or "FR")
        {
            double sign = channelId == "FL" ? 1.0 : -1.0; // FL 内拗向右(+)，FR 内拗向左(-)
            return ToeInMode switch
            {
                SpeakerToeInMode.StraightForward => 0.0,
                SpeakerToeInMode.GentleIn15 => sign * 15.0,
                SpeakerToeInMode.Custom => sign * Math.Clamp(ToeInDeg, 0, 55),
                _ => directDeg
            };
        }
        return directDeg;
    }

    public string DescribeToeIn() => ToeInMode switch
    {
        SpeakerToeInMode.StraightForward => "正向平行 0°",
        SpeakerToeInMode.GentleIn15 => "轻微内拗 15°",
        SpeakerToeInMode.Custom => $"自定义内拗 {ToeInDeg:0}°",
        _ => "三角直指皇帝位"
    };

    public double EffectiveBaseHeightM() => FormFactor == SpeakerFormFactor.Floorstanding
        ? 0.0
        : Math.Clamp(StandOrDeskHeightCm, 10, 140) / 100.0;

    public double EffectiveTweeterHeightM()
    {
        double cabH = Math.Clamp(SpeakerHeightCm, 15, 160) / 100.0;
        double computed = EffectiveBaseHeightM() + cabH * (FormFactor == SpeakerFormFactor.Desktop ? 0.80 : 0.82);
        return Math.Round(Math.Clamp(computed, 0.35, Math.Max(1.0, RoomHeightM - 0.25)), 2);
    }

    public double EffectiveWooferHeightM()
    {
        double cabH = Math.Clamp(SpeakerHeightCm, 15, 160) / 100.0;
        return Math.Round(EffectiveBaseHeightM() + cabH * 0.42, 2);
    }
}

public sealed record RoomModeInfo(
    string Axis,
    int Order,
    double FrequencyHz,
    string RiskLevel,
    string Advice);

public sealed record ChannelTimingSuggestion(
    string ChannelId,
    string Name,
    double DistanceM,
    double DelayMs,
    double MeasuredDelayMs,
    string Tip);

public sealed record SubAlignmentAnalysis(
    double BestDelayMs,
    bool RecommendInvertPolarity,
    double SubGainOffsetDb,
    double CrossoverDipBeforeDb,
    double CrossoverDipAfterDb,
    double CrossoverDipHz,
    string KnobCoachSummary,
    List<string> ActionSteps);

public sealed class SpeakerChannelMeasurement
{
    public string ChannelId { get; set; } = "";
    public string ChannelName { get; set; } = "";
    public double SnrDb { get; set; }
    public double PeakDb { get; set; }
    public double RelativeSplDb { get; set; }
    public double AcousticDelayMs { get; set; }
    public bool IsUsable { get; set; }
    public string Quality { get; set; } = "Good";
    public List<CurvePoint> RawCalibrated { get; set; } = new();
    public List<CurvePoint> SmoothCalibrated { get; set; } = new();
    public List<CurvePoint> PhaseDegrees { get; set; } = new();
    public RoomTimeDomainReport? TimeDomain { get; set; }
}

public sealed record SpeakerTargetCurve(string Id, string Name, string Group, string Summary, IReadOnlyList<CurvePoint> Points);

public static class SpeakerLayoutLibrary
{
    private static readonly SpeakerChannelSpec Fl = new("FL", "左前主箱", "FL", 0, -30, 0, false, 2.4);
    private static readonly SpeakerChannelSpec Fr = new("FR", "右前主箱", "FR", 1, 30, 0, false, 2.4);
    private static readonly SpeakerChannelSpec Fc = new("FC", "中置对白", "C", 2, 0, 0, false, 2.3);
    private static readonly SpeakerChannelSpec Lfe = new("LFE", "低音炮", "SUB", 3, -35, 0, true, 2.5);
    // Windows 5.1/7.1 standard channel mask order: FL(0), FR(1), FC(2), LFE(3), RL/BL(4), RR/BR(5), SL(6), SR(7)
    // In 5.1 Windows maps surrounds to channels 4 & 5; in 7.1 surrounds are 6 & 7 and rears are 4 & 5.
    private static readonly SpeakerChannelSpec Sl51 = new("SL", "左环绕", "SL", 4, -105, 0, false, 2.1);
    private static readonly SpeakerChannelSpec Sr51 = new("SR", "右环绕", "SR", 5, 105, 0, false, 2.1);
    private static readonly SpeakerChannelSpec Sbl71 = new("SBL", "左后环绕", "SBL", 4, -140, 0, false, 2.2);
    private static readonly SpeakerChannelSpec Sbr71 = new("SBR", "右后环绕", "SBR", 5, 140, 0, false, 2.2);
    private static readonly SpeakerChannelSpec Sl71 = new("SL", "左侧环绕", "SL", 6, -100, 0, false, 2.0);
    private static readonly SpeakerChannelSpec Sr71 = new("SR", "右侧环绕", "SR", 7, 100, 0, false, 2.0);
    private static readonly SpeakerChannelSpec Tfl = new("TFL", "顶前左 (Atmos)", "TFL", 8, -32, 45, false, 2.5);
    private static readonly SpeakerChannelSpec Tfr = new("TFR", "顶前右 (Atmos)", "TFR", 9, 32, 45, false, 2.5);
    private static readonly SpeakerChannelSpec Trl = new("TRL", "顶后左 (Atmos)", "TRL", 10, -130, 45, false, 2.5);
    private static readonly SpeakerChannelSpec Trr = new("TRR", "顶后右 (Atmos)", "TRR", 11, 130, 45, false, 2.5);

    public static IReadOnlyList<SpeakerLayoutSpec> All { get; } = new List<SpeakerLayoutSpec>
    {
        new("2.0", "2.0 立体声", "桌面 / Hi-Fi", 2, 0, 2,
            "经典左右两只音箱，适合近场桌面或两声道音乐系统。",
            new[] { Fl, Fr }),
        new("2.1", "2.1 立体声 + 低音炮", "桌面 / Hi-Fi", 2, 1, 2,
            "支持真 2.1（多声道声卡）或更常见的「2.0 声卡接物理低音炮」模式。",
            new[] { Fl, Fr, Lfe }),
        new("4.0", "4.0 四声道（无中置/无炮）", "虚拟映射环绕", 4, 0, 6,
            "适合 5.1 声卡只接了前后四只音箱：自动启用虚拟中置 + 低音重定向。",
            new[] { Fl, Fr, Sl51, Sr51 }),
        new("4.1", "4.1 环绕（无物理中置）", "虚拟映射环绕", 4, 1, 6,
            "适合 5.1 声卡无实体中置音箱：中置对白自动等功率混合到左右主箱。",
            new[] { Fl, Fr, Lfe, Sl51, Sr51 }),
        new("5.1", "5.1 经典家庭影院", "客厅影院", 5, 1, 6,
            "标准左前、中置、右前、低音炮与左右环绕六声道系统。",
            new[] { Fl, Fr, Fc, Lfe, Sl51, Sr51 }),
        new("7.1", "7.1 进阶环绕影院", "客厅影院", 7, 1, 8,
            "在 5.1 基础上增加一对后环绕，侧面与后方声场无缝衔接。",
            new[] { Fl, Fr, Fc, Lfe, Sbl71, Sbr71, Sl71, Sr71 }),
        new("5.1.2", "5.1.2 杜比全景声", "全景声影院", 7, 1, 8,
            "5.1 地面层加一对前上方天空音箱（支持 ≥8ch 路由或功放分层测量/导出）。",
            new[] { Fl, Fr, Fc, Lfe, Sl51, Sr51, Tfl with { WaveChannelIndex = 6 }, Tfr with { WaveChannelIndex = 7 } }),
        new("7.1.2", "7.1.2 杜比全景声", "全景声影院", 9, 1, 10,
            "7.1 地面层加一对顶部天空音箱，适合较长客厅全景声影院。",
            new[] { Fl, Fr, Fc, Lfe, Sbl71, Sbr71, Sl71, Sr71, Tfl, Tfr }),
        new("5.1.4", "5.1.4 四顶全景声", "全景声影院", 9, 1, 10,
            "5.1 地面层搭配前后四只天空音箱，头顶声像移动极其连贯。",
            new[] { Fl, Fr, Fc, Lfe, Sl51, Sr51, Tfl with { WaveChannelIndex = 6 }, Tfr with { WaveChannelIndex = 7 }, Trl with { WaveChannelIndex = 8 }, Trr with { WaveChannelIndex = 9 } }),
        new("7.1.4", "7.1.4 旗舰全景声", "全景声影院", 11, 1, 12,
            "7.1 地面全覆盖加前后四顶天空声道，完整影院参考布局。",
            new[] { Fl, Fr, Fc, Lfe, Sbl71, Sbr71, Sl71, Sr71, Tfl, Tfr, Trl, Trr })
    };

    public static SpeakerLayoutSpec Find(string? id) =>
        All.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[1];

    public static SpeakerWiringMode DefaultWiringFor(string layoutId, int soundcardChannels)
    {
        if (layoutId == "2.1" && soundcardChannels <= 2) return SpeakerWiringMode.StereoDacPhysical21;
        if (layoutId == "4.1" && soundcardChannels >= 4) return SpeakerWiringMode.VirtualPhantomCenter;
        if (layoutId == "4.0" && soundcardChannels >= 4) return SpeakerWiringMode.VirtualNoCenterNoSub;
        return SpeakerWiringMode.StandardDirect;
    }
}

public static class RoomAcoustics
{
    public const double SpeedOfSoundMps = 343.0;

    /// <summary>计算长方体房间的低频轴向驻波模态（一阶～三阶，20–220 Hz）。</summary>
    public static List<RoomModeInfo> ComputeAxialModes(RoomConfig room)
    {
        var modes = new List<RoomModeInfo>();
        void AddAxis(string name, double dim)
        {
            double d = Math.Clamp(dim, 1.5, 20.0);
            for (int n = 1; n <= 3; n++)
            {
                double f = n * SpeedOfSoundMps / (2.0 * d);
                if (f < 20 || f > 220) continue;
                string risk = n == 1 ? "强驻波" : n == 2 ? "中驻波" : "次级波";
                string advice = n == 1
                    ? $"{name}一阶驻波 ({f:0} Hz)：客厅中心最易低频抵消、靠墙轰鸣，建议主箱/低音炮适度离墙。"
                    : $"{name}{n} 阶驻波 ({f:0} Hz)：若实测此处有尖峰，自动调音将重点平滑削减。";
                modes.Add(new RoomModeInfo(name, n, Math.Round(f, 1), risk, advice));
            }
        }
        AddAxis("长度方向", room.RoomLengthM);
        AddAxis("宽度方向", room.RoomWidthM);
        AddAxis("层高方向", room.RoomHeightM);
        modes.Sort((a, b) => a.FrequencyHz.CompareTo(b.FrequencyHz));
        return modes;
    }

    /// <summary>估算客厅 Schroeder 频率（该频率以下房间驻波主导，需精准修峰；以上以音箱直达声与宽平滑为准）。</summary>
    public static double EstimateSchroederHz(RoomConfig room)
    {
        double volume = Math.Clamp(room.RoomLengthM, 1.8, 20) * Math.Clamp(room.RoomWidthM, 1.8, 16) * Math.Clamp(room.RoomHeightM, 2.0, 6);
        // 典型居家客厅 RT60 ≈ 0.35–0.55 s，按体积折算给出稳妥的 220–360 Hz 区间
        double rt60 = Math.Clamp(0.32 + volume * 0.0025, 0.30, 0.65);
        double fs = 2000.0 * Math.Sqrt(rt60 / volume);
        return Math.Round(Math.Clamp(fs, 200, 380), 0);
    }

    /// <summary>根据填写的音箱到皇帝位距离，计算各声道对齐最大距离所需的延迟 (ms)。</summary>
    public static List<ChannelTimingSuggestion> ComputeDelays(SpeakerLayoutSpec layout, RoomConfig room)
    {
        var list = new List<(SpeakerChannelSpec Ch, double Dist)>();
        double maxDist = 0;
        foreach (var ch in layout.Channels)
        {
            double d = room.ChannelDistancesM.TryGetValue(ch.Id, out double v) && v > 0.2 ? Math.Clamp(v, 0.3, 15.0) : ch.DefaultDistanceM;
            maxDist = Math.Max(maxDist, d);
            list.Add((ch, d));
        }

        return list.Select(x =>
        {
            double delayMs = Math.Max(0, (maxDist - x.Dist) / SpeedOfSoundMps * 1000.0);
            string tip = delayMs < 0.08
                ? "最远声道基准（0 ms 延时）"
                : $"比最远箱近 {maxDist - x.Dist:0.00} m → 建议加 {delayMs:0.00} ms 延时对齐";
            return new ChannelTimingSuggestion(x.Ch.Id, x.Ch.Name, x.Dist, Math.Round(delayMs, 2), 0, tip);
        }).ToList();
    }

    /// <summary>生成高频声学时间基准哨音（4.5–12 kHz 对数短扫频 150 ms），锁定独立时钟相对到达时间。</summary>
    public static double[] GenerateAcousticTimingChirp(int sampleRate, double amplitude = 0.24)
    {
        return SweepSignal.GenerateLogSweep(sampleRate, 0.15, amplitude, 4500, Math.Min(12000, sampleRate * 0.44), fadeMs: 8);
    }

    /// <summary>用互相关从采集波形中精确找出高频声学基准哨音的峰值样点偏移。</summary>
    public static int LocateTimingChirpSample(double[] captured, double[] chirp)
    {
        if (captured.Length < chirp.Length || chirp.Length < 64) return -1;
        // 限制搜索范围到前半段，避免被后面主扫频的高频部分误触发
        int searchLen = Math.Min(captured.Length, chirp.Length + (int)(captured.Length * 0.42));
        int nfft = SweepSignal.NextPowerOfTwo(searchLen + chirp.Length);
        var a = new Complex[nfft];
        var b = new Complex[nfft];
        for (int i = 0; i < searchLen; i++) a[i] = new Complex(captured[i], 0);
        for (int i = 0; i < chirp.Length; i++) b[i] = new Complex(chirp[i], 0);
        Fourier.Forward(a, FourierOptions.Matlab);
        Fourier.Forward(b, FourierOptions.Matlab);
        for (int i = 0; i < nfft; i++) a[i] = a[i] * Complex.Conjugate(b[i]);
        Fourier.Inverse(a, FourierOptions.Matlab);
        int bestIdx = -1;
        double bestMag = 0;
        for (int i = 0; i < searchLen - chirp.Length / 2; i++)
        {
            double mag = Math.Abs(a[i].Real);
            if (mag > bestMag) { bestMag = mag; bestIdx = i; }
        }
        return bestIdx;
    }
}

public static class SubwooferAlignment
{
    /// <summary>
    /// 分频相位对齐工具：分析主箱与低音炮在 45–130 Hz 分频交界区的相位抵消深度，
    /// 搜索最佳延时（0–24 ms）和是否反相（180°），并输出物理旋钮调整建议。
    /// </summary>
    public static SubAlignmentAnalysis Analyze(
        IReadOnlyList<CurvePoint> mainsAvg,
        IReadOnlyList<CurvePoint> subOrCombined,
        double crossoverHz = 80.0,
        bool is20SplitterMode = false)
    {
        var mNorm = FrequencyCurve.NormalizeAt(FrequencyCurve.EnsureSorted(mainsAvg));
        var sNorm = FrequencyCurve.EnsureSorted(subOrCombined);

        // 1. 检查 45–130 Hz 交界区是否存在明显抵消深谷（以 55–110 Hz 内相对周边均值下凹程度评估）
        double lo = Math.Max(40, crossoverHz * 0.6);
        double hi = Math.Min(140, crossoverHz * 1.65);
        var grid = FrequencyCurve.CreateLogGrid(60, lo, hi);
        double worstDipDb = 0, worstHz = crossoverHz;
        double boundaryAvg = 0.5 * (FrequencyCurve.InterpolateLog(sNorm, lo) + FrequencyCurve.InterpolateLog(sNorm, hi));
        foreach (double f in grid)
        {
            double v = FrequencyCurve.InterpolateLog(sNorm, f);
            double dip = boundaryAvg - v;
            if (dip > worstDipDb) { worstDipDb = dip; worstHz = f; }
        }

        // 2. 估算低音相对 200–1kHz 主箱基准的能量差（Sub 增益偏高还是偏低）
        var subGrid = FrequencyCurve.CreateLogGrid(30, 35, 75);
        var midGrid = FrequencyCurve.CreateLogGrid(30, 200, 1000);
        double subLevel = subGrid.Average(f => FrequencyCurve.InterpolateLog(sNorm, f));
        double midLevel = midGrid.Average(f => FrequencyCurve.InterpolateLog(mNorm, f));
        double gainOffset = subLevel - midLevel; // 目标通常 +2 到 +4 dB（Harman 房间微暖），超过偏离再提醒

        // 3. 当提供独立主箱和独立低音炮曲线时，模拟波形矢量相加找最优延时与正反相
        double bestDelay = 0;
        bool bestInvert = false;
        double afterDip = worstDipDb;
        if (!is20SplitterMode && mainsAvg.Count > 20 && subOrCombined.Count > 20)
        {
            double bestScore = double.MaxValue;
            foreach (bool inv in new[] { false, true })
            {
                for (double dMs = 0; dMs <= 22.0; dMs += 0.5)
                {
                    double phasePenalty = 0;
                    double minSum = double.MaxValue, maxSum = double.MinValue;
                    foreach (double f in grid)
                    {
                        double aMag = Math.Pow(10, FrequencyCurve.InterpolateLog(mainsAvg, f) / 20.0);
                        double bMag = Math.Pow(10, FrequencyCurve.InterpolateLog(subOrCombined, f) / 20.0);
                        double phi = 2.0 * Math.PI * f * (dMs / 1000.0) + (inv ? Math.PI : 0.0);
                        double re = aMag + bMag * Math.Cos(phi);
                        double im = bMag * Math.Sin(phi);
                        double sumDb = 20.0 * Math.Log10(Math.Max(1e-6, Math.Sqrt(re * re + im * im)));
                        minSum = Math.Min(minSum, sumDb);
                        maxSum = Math.Max(maxSum, sumDb);
                    }
                    phasePenalty = maxSum - minSum;
                    if (phasePenalty < bestScore)
                    {
                        bestScore = phasePenalty;
                        bestDelay = dMs;
                        bestInvert = inv;
                    }
                }
            }
            afterDip = Math.Min(worstDipDb, bestScore * 0.45);
        }
        else if (worstDipDb >= 4.5)
        {
            bestInvert = true;
            afterDip = worstDipDb * 0.4;
        }

        var steps = new List<string>();
        if (worstDipDb >= 4.5)
        {
            steps.Add(is20SplitterMode
                ? $"在 {worstHz:0} Hz 发现约 {worstDipDb:0.0} dB 分频抵消凹陷：请将低音炮背面「相位开关」拨到 180°（或微调旋钮），然后点「5秒复测验证」。"
                : $"在 {worstHz:0} Hz 存在分频抵消：建议对低音炮使用 {(bestInvert ? "反相 180° + " : "")}延时 {bestDelay:0.0} ms（相当于调近约 {bestDelay * 0.343:0.00} m）。");
        }
        else
        {
            steps.Add($"主箱与低音炮在 {crossoverHz:0} Hz 附近衔接平顺（波动 {worstDipDb:0.0} dB），相位无需大动。");
        }

        if (gainOffset > 5.5)
            steps.Add($"低音炮偏响约 +{gainOffset - 3.0:0.0} dB：建议先把低音炮背面「Volume / Gain 旋钮」逆时针调小约 1–2 格。");
        else if (gainOffset < -1.5)
            steps.Add($"低音炮偏轻约 {-gainOffset + 2.0:0.0} dB：建议先把低音炮「Volume / Gain 旋钮」顺时针调大一格，或把炮背分频旋钮拧到 {crossoverHz:0}–100 Hz。");
        else
            steps.Add($"低音炮与主箱声压比例（相对中频 {gainOffset:+0.0;-0.0} dB）已在理想甜蜜区间。");

        string summary = worstDipDb >= 4.5
            ? $"检测到 {worstHz:0} Hz 交界抵消谷 ({worstDipDb:0.0} dB)，建议{(bestInvert ? "先切换 180° 反相" : $"调整延时 {bestDelay:0.0} ms")}再联合拟合。"
            : "主箱与低音炮交界相位与声压基本对齐，可直接执行自动房间均衡。";

        return new SubAlignmentAnalysis(
            Math.Round(bestDelay, 2), bestInvert, Math.Round(gainOffset, 1),
            Math.Round(worstDipDb, 1), Math.Round(afterDip, 1), Math.Round(worstHz, 0),
            summary, steps);
    }
}

public static class RoomTargetLibrary
{
    private static List<CurvePoint> MakeSlope(double bassBoostDb, double tiltDbPerOct, double trebleRollDb)
    {
        var grid = FrequencyCurve.CreateLogGrid(240, 20, 20000);
        var pts = new List<CurvePoint>(grid.Length);
        foreach (double f in grid)
        {
            double octFrom1k = Math.Log2(f / 1000.0);
            double v = octFrom1k * tiltDbPerOct;
            if (f < 220)
            {
                double t = Math.Clamp((Math.Log2(220.0 / f)) / Math.Log2(220.0 / 35.0), 0, 1);
                v += bassBoostDb * (0.5 - 0.5 * Math.Cos(Math.PI * t));
            }
            if (f > 10000)
            {
                double t = Math.Clamp(Math.Log2(f / 10000.0), 0, 1);
                v -= trebleRollDb * t;
            }
            pts.Add(new CurvePoint(f, v));
        }
        return FrequencyCurve.NormalizeAt(pts);
    }

    public static IReadOnlyList<SpeakerTargetCurve> All { get; } = new List<SpeakerTargetCurve>
    {
        new("harman_room", "Harman 客厅均衡微暖（推荐）", "流行 / 影院通用",
            "声学界公认最佳房间听感斜率：低频自然微暖 +3 dB，中高频随频率温和下降 -0.75 dB/倍频程，久听不累。",
            MakeSlope(2.8, -0.75, 1.5)),
        new("toole_cinema", "Toole / 影院沉浸曲线", "电影 / 多声道",
            "更强冲击力的客厅低频下潜（+4.5 dB）与轻微柔和的高频滚降，适合 5.1/7.1.4 电影与游戏。",
            MakeSlope(4.2, -0.85, 2.5)),
        new("studio_nearfield", "近场桌面平直监听", "桌面 2.0 / 2.1",
            "极克制的温和倾角（-0.4 dB/倍频程），保留近场桌面箱原有解析与准确声底。",
            MakeSlope(1.0, -0.4, 0.5)),
        new("night_clarity", "夜间清晰护耳", "低音量 / 对白",
            "收敛超低频防扰民与轰壁，强化中频人声与对白质感。",
            MakeSlope(-1.5, -0.5, 2.0))
    };

    public static SpeakerTargetCurve Find(string? id) =>
        All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}

public static class RoomEqOptimizer
{
    /// <summary>
    /// Schroeder 分区房间均衡策略拟合单个物理声道：
    /// 1. 在 Schroeder 截止频率以下重点削平驻波峰，深谷（&lt;-6 dB）限制抬升防止功放过载；
    /// 2. Schroeder 以上先做 1/3 倍频程平滑，只使用宽 Q 温和修饰整体音色倾斜，不硬拉高频毛刺。
    /// </summary>
    public static EqFitResult FitRoomChannel(
        IReadOnlyList<CurvePoint> measured,
        IReadOnlyList<CurvePoint> target,
        double schroederHz = 300,
        int maxBands = 16,
        double sampleRate = 48000,
        double fMin = 25,
        double fMax = 14000)
    {
        var mNorm = FrequencyCurve.NormalizeAt(FrequencyCurve.EnsureSorted(measured));
        var tNorm = FrequencyCurve.NormalizeAt(FrequencyCurve.EnsureSorted(target));
        // 混合平滑：低频保留 1/12 oct 细节打驻波峰，高频使用 1/3 oct 平滑避开梳状滤波误判
        var mLow = FrequencyCurve.SmoothFractionalOctave(mNorm, 12);
        var mHigh = FrequencyCurve.SmoothFractionalOctave(mNorm, 3);
        var grid = FrequencyCurve.CreateLogGrid(360, 20, 20000);
        var blended = new List<CurvePoint>(grid.Length);
        foreach (double f in grid)
        {
            double loVal = FrequencyCurve.InterpolateLog(mLow, f);
            double hiVal = FrequencyCurve.InterpolateLog(mHigh, f);
            double alpha = Math.Clamp((Math.Log2(f) - Math.Log2(schroederHz * 0.8)) / Math.Log2(2.0), 0, 1);
            double mv = loVal * (1 - alpha) + hiVal * alpha;
            double tv = FrequencyCurve.InterpolateLog(tNorm, f);
            // 安全护栏：房间深谷（测量低于目标 5.5 dB 以上）不做大倍增推，以免拟合出危险正增益
            double diff = tv - mv;
            double guardedTarget = diff > 4.5 ? mv + 4.5 + (diff - 4.5) * 0.25 : tv;
            blended.Add(new CurvePoint(f, guardedTarget));
        }

        // 低频切峰深达 -15 dB，深谷提升上限 +4.5 dB（避免过载失真）
        int fsInt = (int)Math.Clamp(sampleRate, 8000, 192000);
        var opt = EqOptimizer.Fit(mLow, blended, new EqFitOptions
        {
            MaxBands = Math.Clamp(maxBands, 4, 20),
            SampleRate = fsInt,
            FMin = fMin,
            FMax = fMax,
            MaxTotalBoostDb = 4.5,
            MaxTotalCutDb = 15.0,
            FillBands = false,
            ExtraBandMinImprovementDb = 0.08
        });

        // Schroeder 以上高频 Q 值柔和化（<= 2.0），防止刺耳细窄峰
        var safeBands = opt.Bands.Select(b =>
        {
            if (b.Frequency > schroederHz && b.Q > 2.0)
                return new EqBand { Enabled = b.Enabled, Type = b.Type, Frequency = b.Frequency, GainDb = Math.Clamp(b.GainDb, -6, 4.5), Q = Math.Min(b.Q, 1.8) };
            return b;
        }).ToList();

        double safePreamp = EqMath.ComputeSafePreampDb(safeBands, fsInt);
        var effect = EqMath.EffectCurve(safeBands, fsInt, grid.Length);
        var pred = mNorm.Select(p => new CurvePoint(p.Frequency, p.ValueDb + FrequencyCurve.InterpolateLog(effect, p.Frequency))).ToList();
        double afterRms = EqOptimizer.WeightedRmsDb(pred, tNorm);
        return new EqFitResult
        {
            Bands = safeBands,
            PreampDb = safePreamp,
            BeforeWeightedRmsDb = opt.BeforeWeightedRmsDb,
            AfterWeightedRmsDb = afterRms,
            MaxRequestedBands = maxBands,
            FittedCurve = pred
        };
    }
}

public static class MultiChannelApoExporter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string BuildConfig(
        RoomConfig room,
        SpeakerLayoutSpec layout,
        IReadOnlyDictionary<string, IReadOnlyList<EqBand>> channelEqs,
        IReadOnlyDictionary<string, ChannelTimingSuggestion> delays,
        string projectName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# RLA Speaker Workbench Equalizer APO Config | {projectName}");
        sb.AppendLine($"# Layout: {layout.Label} ({layout.Id}) | Wiring: {room.WiringMode} | Crossover: {room.CrossoverHz:0} Hz");
        sb.AppendLine($"# Room: {room.RoomLengthM:0.0}m x {room.RoomWidthM:0.0}m x {room.RoomHeightM:0.0}m | Generated: {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine();

        // 计算全局最大负前置保护，确保多声道混合也不削波
        double minPreamp = 0;
        foreach (var eq in channelEqs.Values)
            minPreamp = Math.Min(minPreamp, EqMath.ComputeSafePreampDb(eq, 48000));
        if (room.WiringMode == SpeakerWiringMode.VirtualPhantomCenter) minPreamp -= 2.5;
        if (room.WiringMode == SpeakerWiringMode.VirtualNoCenterNoSub) minPreamp -= 4.5;
        sb.AppendLine($"Preamp: {Math.Clamp(minPreamp, -24, 0).ToString("0.0", Inv)} dB");
        sb.AppendLine();

        // 虚拟混音矩阵（5.1/7.1 声卡只接 4.1 / 4.0 物理音箱）
        if (room.WiringMode == SpeakerWiringMode.VirtualPhantomCenter)
        {
            sb.AppendLine("# 虚拟中置（Phantom Center）：将缺失的中置对白以等功率 -3.0 dB 混合至 FL 与 FR");
            sb.AppendLine("Copy: L=L+0.707*C R=R+0.707*C C=0");
            sb.AppendLine();
        }
        else if (room.WiringMode == SpeakerWiringMode.VirtualNoCenterNoSub)
        {
            sb.AppendLine("# 4.0 无中置无低音炮：虚拟中置 (-3 dB) + LFE 低音重定向 (-6 dB) 至物理 FL 与 FR");
            sb.AppendLine("Copy: L=L+0.707*C+0.5*LFE R=R+0.707*C+0.5*LFE C=0 LFE=0");
            sb.AppendLine("Channel: L R");
            sb.AppendLine($"Filter: ON HPQ Fc 38.0 Hz Q 0.707");
            sb.AppendLine("# 注：38 Hz 次声高通保护无独立低音炮的左右主箱免受大片超低频过载拍边");
            sb.AppendLine();
        }

        static string ApoChannelName(string id) => id switch
        {
            "FL" => "L",
            "FR" => "R",
            "FC" => "C",
            "LFE" => "LFE",
            "SL" => "SL",
            "SR" => "SR",
            "SBL" => "RL",
            "SBR" => "RR",
            _ => id
        };

        foreach (var ch in layout.Channels)
        {
            string apoCh = ApoChannelName(ch.Id);
            sb.AppendLine($"# --- {ch.Name} ({ch.Id}) ---");
            sb.AppendLine($"Channel: {apoCh}");
            if (delays.TryGetValue(ch.Id, out var d) && d.DelayMs >= 0.05)
                sb.AppendLine($"Delay: {d.DelayMs.ToString("0.00", Inv)} ms");
            if (channelEqs.TryGetValue(ch.Id, out var bands) && bands.Count > 0)
            {
                int idx = 1;
                foreach (var b in bands.Where(x => x.Enabled))
                {
                    string type = b.Type switch
                    {
                        EqBandType.LowShelf => "LSC",
                        EqBandType.HighShelf => "HSC",
                        EqBandType.HighPass => "HPQ",
                        EqBandType.LowPass => "LPQ",
                        _ => "PK"
                    };
                    if (b.Type is EqBandType.HighPass or EqBandType.LowPass)
                        sb.AppendLine($"Filter {idx++}: ON {type} Fc {b.Frequency.ToString("0.##", Inv)} Hz Q {b.Q.ToString("0.###", Inv)}");
                    else
                        sb.AppendLine($"Filter {idx++}: ON {type} Fc {b.Frequency.ToString("0.##", Inv)} Hz Gain {b.GainDb.ToString("0.##", Inv)} dB Q {b.Q.ToString("0.###", Inv)}");
                }
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}

public static class RoomGeometryEngine
{
    public static readonly (string Id, string Label)[] PresetShapes =
    {
        ("rect", "标准矩形"),
        ("l_tl", "L型（左上）"),
        ("l_tr", "L型（右上）"),
        ("l_bl", "L型（左下）"),
        ("l_br", "L型（右下）")
    };

    public static List<RoomVertex> BuildPresetPolygon(string shapeId, double widthM, double lengthM)
    {
        double w = Math.Clamp(widthM, 2.0, 18.0);
        double l = Math.Clamp(lengthM, 2.0, 18.0);
        return shapeId switch
        {
            "l_tl" => new List<RoomVertex>
            {
                new(w * 0.30, 0), new(w, 0), new(w, l),
                new(0, l), new(0, l * 0.42), new(w * 0.30, l * 0.42)
            },
            "l_tr" => new List<RoomVertex>
            {
                new(0, 0), new(w * 0.70, 0), new(w * 0.70, l * 0.42),
                new(w, l * 0.42), new(w, l), new(0, l)
            },
            "l_bl" => new List<RoomVertex>
            {
                new(0, 0), new(w, 0), new(w, l),
                new(w * 0.30, l), new(w * 0.30, l * 0.58), new(0, l * 0.58)
            },
            "l_br" => new List<RoomVertex>
            {
                new(0, 0), new(w, 0), new(w, l * 0.58),
                new(w * 0.70, l * 0.58), new(w * 0.70, l), new(0, l)
            },
            _ => new List<RoomVertex> { new(0, 0), new(w, 0), new(w, l), new(0, l) }
        };
    }

    /// <summary>根据用户手填的主低音单元口径 (英寸，支持 3 / 3.5 / 5.25 / 6.5 / 8 / 15 等任意尺寸) 连续推算箱体宽/高/深与倒相孔直径。</summary>
    public static void ApplyWooferPreset(RoomConfig room, double inches)
    {
        inches = Math.Clamp(inches, 2.0, 21.0);
        room.WooferSizeInches = Math.Round(inches, 2);
        bool floor = room.FormFactor == SpeakerFormFactor.Floorstanding;
        double w = Math.Clamp(2.2 * inches + 6.7, 10, 65);
        double d = Math.Clamp(2.8 * inches + 10.6, 12, 65);
        double h = Math.Clamp(3.9 * inches + 10.6, 16, 110);
        double port = Math.Clamp(0.85 * inches + 1.2, 2.5, 16.0);
        room.SpeakerWidthCm = Math.Round(w, 0);
        room.SpeakerHeightCm = Math.Round(floor ? Math.Max(94, h + 58) : h, 0);
        room.SpeakerDepthCm = Math.Round(floor ? d + 6 : d, 0);
        room.PortDiameterCm = Math.Round(port, 1);
    }

    public static void EnsureInitialized(RoomConfig room, SpeakerLayoutSpec layout)
    {
        if (room.Polygon == null || room.Polygon.Count < 3)
            room.Polygon = BuildPresetPolygon(room.RoomShapeId, room.RoomWidthM, room.RoomLengthM);

        SyncBoundingBoxFromPolygon(room);
        var listener = GetListenerPosition(room);

        foreach (var ch in layout.Channels)
        {
            if (!room.SpeakerPositions.TryGetValue(ch.Id, out var pos))
            {
                double dist = room.ChannelDistancesM.TryGetValue(ch.Id, out var dv) && dv > 0.2 ? dv : ch.DefaultDistanceM;
                double rad = ch.AzimuthDeg * Math.PI / 180.0;
                double px = listener.X + dist * Math.Sin(rad);
                double py = listener.Y - dist * Math.Cos(rad);
                if (ch.IsSubwoofer && layout.Channels.Any(x => x.Id == "FL"))
                {
                    px = Math.Clamp(room.RoomWidthM * 0.16, 0.35, room.RoomWidthM - 0.35);
                    py = 0.45;
                }
                pos = ClampInside(new RoomVertex(px, py), room.Polygon, 0.22);
                room.SpeakerPositions[ch.Id] = pos;
            }
            // 计算真实 3D 直线距离（含天空声道/低音炮/高音单元的垂直高差，修复 Atmos 延时偏短！）
            double hRoom = Math.Clamp(room.RoomHeightM, 2.0, 6.0);
            double earZ = Math.Clamp(room.ListenerEarHeightM, 0.55, hRoom - 0.25);
            double spkZ = ch.IsHeight ? (hRoom - 0.14)
                : ch.IsSubwoofer ? Math.Clamp((room.SubwooferSizeInches * 3.0 + 10.0) / 200.0, 0.13, 0.34)
                : room.EffectiveTweeterHeightM();
            double dXy = Dist(pos, listener);
            double dZ = spkZ - earZ;
            room.ChannelDistancesM[ch.Id] = Math.Round(Math.Sqrt(dXy * dXy + dZ * dZ), 2);
        }
    }

    public static void SyncBoundingBoxFromPolygon(RoomConfig room)
    {
        if (room.Polygon == null || room.Polygon.Count < 3) return;
        double oldW = room.RoomWidthM;
        double oldListenerX = oldW * 0.5 + room.ListenerOffsetX;
        double minX = room.Polygon.Min(v => v.X), maxX = room.Polygon.Max(v => v.X);
        double minY = room.Polygon.Min(v => v.Y), maxY = room.Polygon.Max(v => v.Y);
        if (Math.Abs(minX) > 1e-6 || Math.Abs(minY) > 1e-6)
        {
            foreach (var v in room.Polygon) { v.X -= minX; v.Y -= minY; }
            foreach (var sp in room.SpeakerPositions.Values) { sp.X -= minX; sp.Y -= minY; }
            foreach (var ob in room.Obstacles) { ob.CenterX -= minX; ob.CenterY -= minY; }
            room.ListenerFromFrontM -= minY;
            oldListenerX -= minX;
            maxX -= minX; maxY -= minY;
        }
        room.RoomWidthM = Math.Round(Math.Clamp(maxX, 2.0, 18.0), 2);
        room.RoomLengthM = Math.Round(Math.Clamp(maxY, 2.0, 18.0), 2);
        room.ListenerOffsetX = Math.Round(oldListenerX - room.RoomWidthM * 0.5, 3);
        room.ListenerFromFrontM = Math.Clamp(room.ListenerFromFrontM, 0.6, room.RoomLengthM - 0.35);
    }

    public static RoomVertex GetListenerPosition(RoomConfig room)
    {
        double lx = room.RoomWidthM * 0.5 + room.ListenerOffsetX;
        double ly = Math.Clamp(room.ListenerFromFrontM, 0.6, room.RoomLengthM - 0.35);
        return ClampInside(new RoomVertex(lx, ly), room.Polygon, 0.25);
    }

    public static bool IsInsidePolygon(RoomVertex pt, IReadOnlyList<RoomVertex> poly)
    {
        if (poly.Count < 3) return true;
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            if (((poly[i].Y > pt.Y) != (poly[j].Y > pt.Y)) &&
                (pt.X < (poly[j].X - poly[i].X) * (pt.Y - poly[i].Y) / (poly[j].Y - poly[i].Y + 1e-12) + poly[i].X))
                inside = !inside;
        }
        return inside;
    }

    public static RoomVertex ClampInside(RoomVertex pt, IReadOnlyList<RoomVertex> poly, double marginM = 0.15)
    {
        if (poly.Count < 3) return pt;
        double minX = poly.Min(v => v.X) + marginM, maxX = poly.Max(v => v.X) - marginM;
        double minY = poly.Min(v => v.Y) + marginM, maxY = poly.Max(v => v.Y) - marginM;
        var p = new RoomVertex(Math.Clamp(pt.X, Math.Min(minX, maxX), Math.Max(minX, maxX)),
                               Math.Clamp(pt.Y, Math.Min(minY, maxY), Math.Max(minY, maxY)));
        if (IsInsidePolygon(p, poly)) return p;
        // 若落在 L 型等凹角外，拉向质心方向直至回到多边形内部
        double cx = poly.Average(v => v.X), cy = poly.Average(v => v.Y);
        for (int k = 1; k <= 20; k++)
        {
            double t = k / 20.0;
            var cand = new RoomVertex(p.X + (cx - p.X) * t, p.Y + (cy - p.Y) * t);
            if (IsInsidePolygon(cand, poly)) return cand;
        }
        return new RoomVertex(cx, cy);
    }

    /// <summary>严格把家具/书架/柜子整体限制在房间边界内（禁止越墙），并在靠近墙壁 ≤8cm 时自动贴墙吸附。</summary>
    public static void ClampObstacleInside(RoomObstacle obs, RoomConfig room, double snapWallM = 0.08)
    {
        double rw = Math.Max(1.0, room.RoomWidthM);
        double rl = Math.Max(1.0, room.RoomLengthM);
        obs.WidthM = Math.Round(Math.Clamp(obs.WidthM, 0.20, Math.Max(0.25, rw - 0.02)), 2);
        obs.DepthM = Math.Round(Math.Clamp(obs.DepthM, 0.16, Math.Max(0.20, rl - 0.02)), 2);
        obs.HeightM = Math.Round(Math.Clamp(obs.HeightM, 0.15, Math.Max(0.50, room.RoomHeightM - 0.05)), 2);

        double halfW = obs.WidthM * 0.5;
        double halfD = obs.DepthM * 0.5;
        double cx = Math.Clamp(obs.CenterX, halfW, Math.Max(halfW, rw - halfW));
        double cy = Math.Clamp(obs.CenterY, halfD, Math.Max(halfD, rl - halfD));

        // 贴边磁吸（距离四面墙 <= 8cm 自动严丝合缝贴墙！）
        if (cx - halfW <= snapWallM) cx = halfW;
        else if ((rw - (cx + halfW)) <= snapWallM) cx = rw - halfW;
        if (cy - halfD <= snapWallM) cy = halfD;
        else if ((rl - (cy + halfD)) <= snapWallM) cy = rl - halfD;

        // L 型 / 自定义凹多边形保护：确保家具四角均位于多边形内部（避免拖入缺角外！）
        if (room.Polygon != null && room.Polygon.Count >= 3 && !AreObstacleCornersInside(cx, cy, halfW, halfD, room.Polygon))
        {
            var safeCenter = ClampInside(new RoomVertex(cx, cy), room.Polygon, Math.Max(0.10, Math.Min(halfW, halfD) * 0.6));
            double scx = safeCenter.X, scy = safeCenter.Y;
            double polyCx = room.Polygon.Average(v => v.X), polyCy = room.Polygon.Average(v => v.Y);
            if (!AreObstacleCornersInside(scx, scy, halfW, halfD, room.Polygon))
            {
                for (int k = 1; k <= 24; k++)
                {
                    double t = k / 24.0;
                    double tx = cx + (polyCx - cx) * t;
                    double ty = cy + (polyCy - cy) * t;
                    if (AreObstacleCornersInside(tx, ty, halfW, halfD, room.Polygon)) { scx = tx; scy = ty; break; }
                }
            }
            cx = Math.Clamp(scx, halfW, Math.Max(halfW, rw - halfW));
            cy = Math.Clamp(scy, halfD, Math.Max(halfD, rl - halfD));
        }

        obs.CenterX = Math.Round(cx, 2);
        obs.CenterY = Math.Round(cy, 2);
    }

    public static bool AreObstacleCornersInside(double cx, double cy, double halfW, double halfD, IReadOnlyList<RoomVertex> poly)
    {
        const double eps = 1e-3;
        return IsInsidePolygon(new RoomVertex(cx - halfW + eps, cy - halfD + eps), poly)
            && IsInsidePolygon(new RoomVertex(cx + halfW - eps, cy - halfD + eps), poly)
            && IsInsidePolygon(new RoomVertex(cx + halfW - eps, cy + halfD - eps), poly)
            && IsInsidePolygon(new RoomVertex(cx - halfW + eps, cy + halfD - eps), poly)
            && IsInsidePolygon(new RoomVertex(cx, cy), poly);
    }

    private static bool IsSegmentInsidePolygon(RoomVertex a, RoomVertex b, IReadOnlyList<RoomVertex> poly)
    {
        // 多点采样确保声线不会擦穿 L 型/异形房间的内凹墙角
        for (int k = 1; k <= 5; k++)
        {
            double t = k / 6.0;
            if (!IsInsidePolygon(new RoomVertex(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t), poly))
                return false;
        }
        return true;
    }

    private static bool TryIntersectRayWithBox2D(RoomVertex p0, RoomVertex p1, RoomObstacle obs, out double tHit, out RoomVertex hit)
    {
        tHit = 1.0; hit = p1;
        double minX = obs.CenterX - obs.WidthM * 0.5, maxX = obs.CenterX + obs.WidthM * 0.5;
        double minY = obs.CenterY - obs.DepthM * 0.5, maxY = obs.CenterY + obs.DepthM * 0.5;
        double dx = p1.X - p0.X, dy = p1.Y - p0.Y;
        double tMin = 0.0, tMax = 1.0;
        if (Math.Abs(dx) < 1e-9) { if (p0.X < minX || p0.X > maxX) return false; }
        else
        {
            double t1 = (minX - p0.X) / dx, t2 = (maxX - p0.X) / dx;
            if (t1 > t2) (t1, t2) = (t2, t1);
            tMin = Math.Max(tMin, t1); tMax = Math.Min(tMax, t2);
            if (tMin > tMax) return false;
        }
        if (Math.Abs(dy) < 1e-9) { if (p0.Y < minY || p0.Y > maxY) return false; }
        else
        {
            double t1 = (minY - p0.Y) / dy, t2 = (maxY - p0.Y) / dy;
            if (t1 > t2) (t1, t2) = (t2, t1);
            tMin = Math.Max(tMin, t1); tMax = Math.Min(tMax, t2);
            if (tMin > tMax) return false;
        }
        if (tMin <= 0.02 || tMin >= 0.99) return false;
        tHit = tMin;
        hit = new RoomVertex(p0.X + dx * tMin, p0.Y + dy * tMin);
        return true;
    }

    /// <summary>在第 wallIndex 条墙上插入一个新顶点，便于把矩形拖拽改造成任意异形/L型房间。</summary>
    public static void InsertWallVertex(RoomConfig room, int wallIndex, RoomVertex newPoint)
    {
        if (room.Polygon == null || room.Polygon.Count < 3) return;
        int idx = ((wallIndex % room.Polygon.Count) + room.Polygon.Count) % room.Polygon.Count;
        room.Polygon.Insert(idx + 1, new RoomVertex(Math.Round(newPoint.X, 2), Math.Round(newPoint.Y, 2)));
        room.RoomShapeId = "custom";
        SyncBoundingBoxFromPolygon(room);
    }

    /// <summary>删除指定墙角顶点（至少保留三角形 3 个顶点）。</summary>
    public static bool RemoveWallVertex(RoomConfig room, int vertexIndex)
    {
        if (room.Polygon == null || room.Polygon.Count <= 3) return false;
        if (vertexIndex < 0 || vertexIndex >= room.Polygon.Count) return false;
        room.Polygon.RemoveAt(vertexIndex);
        room.RoomShapeId = "custom";
        SyncBoundingBoxFromPolygon(room);
        return true;
    }

    /// <summary>精确修改第 wallIndex 条墙的长度（沿原墙方向延伸/收缩终点，并自动按矩形同步对边）。</summary>
    public static void SetWallLength(RoomConfig room, int wallIndex, double targetLengthM)
    {
        if (room.Polygon == null || room.Polygon.Count < 3) return;
        targetLengthM = Math.Clamp(targetLengthM, 1.0, 18.0);
        int n = room.Polygon.Count;
        int i = ((wallIndex % n) + n) % n;
        int j = (i + 1) % n;
        var a = room.Polygon[i];
        var b = room.Polygon[j];
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double curLen = Math.Sqrt(dx * dx + dy * dy);
        if (curLen < 0.05) return;

        // 对标准矩形（4 顶点且轴对齐），同步整体缩放宽或长以保持矩形规整
        bool isRect = n == 4 && room.RoomShapeId == "rect";
        if (isRect)
        {
            bool horiz = Math.Abs(dx) >= Math.Abs(dy);
            if (horiz)
            {
                double sx = targetLengthM / Math.Max(0.2, room.RoomWidthM);
                foreach (var v in room.Polygon) v.X *= sx;
                foreach (var sp in room.SpeakerPositions.Values) sp.X *= sx;
                foreach (var ob in room.Obstacles) ob.CenterX *= sx;
                room.ListenerOffsetX *= sx;
            }
            else
            {
                double sy = targetLengthM / Math.Max(0.2, room.RoomLengthM);
                foreach (var v in room.Polygon) v.Y *= sy;
                foreach (var sp in room.SpeakerPositions.Values) sp.Y *= sy;
                foreach (var ob in room.Obstacles) ob.CenterY *= sy;
                room.ListenerFromFrontM *= sy;
            }
            SyncBoundingBoxFromPolygon(room);
            return;
        }

        double ux = dx / curLen, uy = dy / curLen;
        room.Polygon[j] = new RoomVertex(Math.Round(a.X + ux * targetLengthM, 2), Math.Round(a.Y + uy * targetLengthM, 2));
        room.RoomShapeId = "custom";
        SyncBoundingBoxFromPolygon(room);
    }

    /// <summary>计算第 vertexIndex 个墙角顶点的内夹角（度，0–180°）。</summary>
    public static double ComputeCornerAngleDeg(IReadOnlyList<RoomVertex> poly, int vertexIndex)
    {
        int n = poly.Count;
        if (n < 3) return 90.0;
        int i = ((vertexIndex % n) + n) % n;
        var prev = poly[(i - 1 + n) % n];
        var cur = poly[i];
        var next = poly[(i + 1) % n];
        double v1x = prev.X - cur.X, v1y = prev.Y - cur.Y;
        double v2x = next.X - cur.X, v2y = next.Y - cur.Y;
        double l1 = Math.Sqrt(v1x * v1x + v1y * v1y);
        double l2 = Math.Sqrt(v2x * v2x + v2y * v2y);
        if (l1 < 1e-4 || l2 < 1e-4) return 90.0;
        double cos = Math.Clamp((v1x * v2x + v1y * v2y) / (l1 * l2), -1.0, 1.0);
        return Math.Round(Math.Acos(cos) * 180.0 / Math.PI, 1);
    }

    /// <summary>精确调整指定墙角的夹角（绕该顶点旋转出射墙段并保持其长度不变）。</summary>
    public static void SetCornerAngle(RoomConfig room, int vertexIndex, double targetAngleDeg)
    {
        var poly = room.Polygon;
        int n = poly.Count;
        if (n < 3) return;
        targetAngleDeg = Math.Clamp(targetAngleDeg, 15.0, 175.0);
        int i = ((vertexIndex % n) + n) % n;
        var prev = poly[(i - 1 + n) % n];
        var cur = poly[i];
        var next = poly[(i + 1) % n];
        double v1x = prev.X - cur.X, v1y = prev.Y - cur.Y;
        double v2x = next.X - cur.X, v2y = next.Y - cur.Y;
        double l2 = Math.Sqrt(v2x * v2x + v2y * v2y);
        if (l2 < 0.05 || (v1x * v1x + v1y * v1y) < 1e-4) return;

        // 保持原出射边的旋向（叉积符号）
        double cross = v1x * v2y - v1y * v2x;
        double sign = cross >= 0 ? 1.0 : -1.0;
        double baseAng = Math.Atan2(v1y, v1x);
        double newAng = baseAng + sign * (targetAngleDeg * Math.PI / 180.0);
        poly[(i + 1) % n] = new RoomVertex(
            Math.Round(cur.X + Math.Cos(newAng) * l2, 2),
            Math.Round(cur.Y + Math.Sin(newAng) * l2, 2));
        room.RoomShapeId = "custom";
        SyncBoundingBoxFromPolygon(room);
    }

    /// <summary>一键正交化：把所有近似水平/垂直的墙壁全部校正为精确 90° 直角，避免改一个角带动其他角歪掉。</summary>
    public static void OrthogonalizePolygon(RoomConfig room)
    {
        var poly = room.Polygon;
        int n = poly.Count;
        if (n < 4) return;
        // 迭代拉齐每条近似水平或垂直的边（保证闭合且无累积偏差）
        for (int pass = 0; pass < 4; pass++)
        {
            for (int i = 0; i < n; i++)
            {
                var a = poly[i];
                var b = poly[(i + 1) % n];
                if (Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y))
                {
                    double avgY = Math.Round(0.5 * (a.Y + b.Y), 2);
                    a.Y = avgY;
                    b.Y = avgY;
                }
                else
                {
                    double avgX = Math.Round(0.5 * (a.X + b.X), 2);
                    a.X = avgX;
                    b.X = avgX;
                }
            }
        }
        SyncBoundingBoxFromPolygon(room);
    }

    private static readonly (string Left, string Right)[] SymmetricPairs =
    {
        ("FL", "FR"),
        ("SL", "SR"),
        ("SBL", "SBR"),
        ("TFL", "TFR"),
        ("TRL", "TRR")
    };

    public static string? GetPeerChannelId(string channelId)
    {
        foreach (var (l, r) in SymmetricPairs)
        {
            if (string.Equals(channelId, l, StringComparison.OrdinalIgnoreCase)) return r;
            if (string.Equals(channelId, r, StringComparison.OrdinalIgnoreCase)) return l;
        }
        return null;
    }

    /// <summary>以听音位中轴线为对称轴，镜像对齐任意一组左右对称声道（支持 FL/FR、SL/SR、SBL/SBR、天空顶箱）。</summary>
    public static void MirrorSpeakerPair(RoomConfig room, string movedChannelId)
    {
        string? peerId = GetPeerChannelId(movedChannelId);
        if (peerId == null) return;
        if (!room.SpeakerPositions.TryGetValue(movedChannelId, out var src)) return;
        double axisX = room.RoomWidthM * 0.5 + room.ListenerOffsetX;
        double mirroredX = axisX * 2.0 - src.X;
        var target = new RoomVertex(mirroredX, src.Y);
        room.SpeakerPositions[peerId] = ClampInside(target, room.Polygon, 0.20);
    }

    /// <summary>以左侧音箱为基准，一键把所有左右成对音箱全部镜像对称对齐。</summary>
    public static void AlignAllSymmetricPairs(RoomConfig room)
    {
        foreach (var (l, _) in SymmetricPairs)
        {
            if (room.SpeakerPositions.ContainsKey(l))
                MirrorSpeakerPair(room, l);
        }
    }

    public static (double DistanceM, int WallIndex, RoomVertex ClosestPoint, string WallLabel) NearestWall(RoomVertex pt, IReadOnlyList<RoomVertex> poly)
    {
        double best = double.MaxValue;
        int bestIdx = 0;
        var bestPt = pt;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            var cp = ClosestPointOnSegment(pt, a, b);
            double d = Dist(pt, cp);
            if (d < best) { best = d; bestIdx = i; bestPt = cp; }
        }
        string label = ClassifyWallLabel(poly, bestIdx);
        return (best, bestIdx, bestPt, label);
    }

    public static IReadOnlyList<(int WallIndex, RoomVertex ClosestPoint, double DistanceM, string WallLabel)> AllWallClearances(RoomVertex pt, IReadOnlyList<RoomVertex> poly)
    {
        var list = new List<(int, RoomVertex, double, string)>(poly.Count);
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            var cp = ClosestPointOnSegment(pt, a, b);
            list.Add((i, cp, Dist(pt, cp), ClassifyWallLabel(poly, i)));
        }
        return list;
    }

    /// <summary>镜像声源法精确计算全部多边形墙面与天花板上的第一反射点，并依声学规则判定吸音或扩散。</summary>
    public static List<ReflectionPointInfo> ComputeFirstReflections(RoomConfig room, SpeakerLayoutSpec layout)
    {
        var list = new List<ReflectionPointInfo>();
        if (room.Polygon.Count < 3) return list;
        var listener = GetListenerPosition(room);
        double rearWallY = room.Polygon.Max(v => v.Y);

        // 覆盖全部全频落地/书架声道（FL/FR/FC/SL/SR/SBL/SBR）；低音炮全向长波不靠墙棉吸音，天空顶箱单独计地面反射。
        var activeWallChannels = layout.Channels
            .Where(c => !c.IsSubwoofer && !c.IsHeight)
            .Select(c => c.Id)
            .ToList();

        foreach (string cid in activeWallChannels)
        {
            if (!room.SpeakerPositions.TryGetValue(cid, out var src)) continue;
            bool isMain = cid is "FL" or "FR";

            // 1. 各竖直墙面（多边形每条边）的一阶镜像反射点
            for (int i = 0; i < room.Polygon.Count; i++)
            {
                var a = room.Polygon[i];
                var b = room.Polygon[(i + 1) % room.Polygon.Count];
                var img = ReflectAcrossLine(src, a, b);
                if (!SegmentIntersect(img, listener, a, b, out double tEdge, out var hit)) continue;
                if (tEdge < 0.03 || tEdge > 0.97) continue;

                // 确保声线未穿过凹角墙体（多点采样，修复 L 型内凹角穿墙误判）
                if (!IsSegmentInsidePolygon(src, hit, room.Polygon) || !IsSegmentInsidePolygon(hit, listener, room.Polygon)) continue;

                // 若环绕/中置的反射点与已有主箱反射点相距极近（< 0.25m），直接合并避免图上标签重叠
                if (!isMain && list.Any(ex => ex.WallIndex == i && Dist(new RoomVertex(ex.HitX, ex.HitY), hit) < 0.25))
                    continue;

                // 按实际水平光程比加权计算第一反射点真实高度 hitH（而非简单取平均！）
                double zsRay = room.EffectiveTweeterHeightM();
                double zlRay = Math.Clamp(room.ListenerEarHeightM, 0.55, Math.Clamp(room.RoomHeightM, 2.0, 6.0) - 0.25);
                double d1 = Dist(src, hit), d2 = Dist(hit, listener);
                double hitH = zsRay + (zlRay - zsRay) * (d1 / Math.Max(0.05, d1 + d2));

                // 判断反射路径是否实际先撞到了高家具（书架/柜子），按真实世界距离与该点光线高度判定！
                RoomVertex finalHit = hit;
                RoomObstacle? hitFurniture = null;
                double bestDist = double.MaxValue;
                foreach (var ob in room.Obstacles)
                {
                    if (ob.Kind is not (ObstacleKind.Bookshelf or ObstacleKind.SideCabinet or ObstacleKind.EquipmentRack)) continue;
                    // 检查入射段 src -> hit
                    if (TryIntersectRayWithBox2D(src, hit, ob, out double tOb, out var obPt))
                    {
                        double zAtHit = zsRay + (hitH - zsRay) * tOb;
                        double dHit = Dist(src, obPt);
                        if (zAtHit >= ob.BaseElevationM && zAtHit <= ob.HeightM + 0.05 && dHit < bestDist)
                        {
                            bestDist = dHit;
                            finalHit = obPt;
                            hitH = zAtHit;
                            hitFurniture = ob;
                        }
                    }
                    // 独立检查反射回程段 listener -> hit（不再用 else if，避免漏掉更近的回程遮挡）
                    if (TryIntersectRayWithBox2D(listener, hit, ob, out double tOb2, out var obPt2))
                    {
                        double zAtHit2 = zlRay + (hitH - zlRay) * tOb2;
                        double dHit2 = Dist(listener, obPt2);
                        if (zAtHit2 >= ob.BaseElevationM && zAtHit2 <= ob.HeightM + 0.05 && dHit2 < bestDist)
                        {
                            bestDist = dHit2;
                            finalHit = obPt2;
                            hitH = zAtHit2;
                            hitFurniture = ob;
                        }
                    }
                }

                string wallLbl = ClassifyWallLabel(room.Polygon, i);
                double wallLen = Dist(a, b);
                double distFromStart = wallLen * tEdge;
                double dListenerToHit = Dist(listener, finalHit);

                TreatmentKind treatment;
                string reason;
                if (hitFurniture != null)
                {
                    if (hitFurniture.Kind == ObstacleKind.Bookshelf)
                    {
                        wallLbl = "书架正面";
                        treatment = TreatmentKind.Diffusion;
                        reason = $"{cid} 反射实际落在「{hitFurniture.Name}」正面：参差书脊已起到天然散射/轻微吸音作用，无需再往背后白墙贴吸音棉！";
                    }
                    else
                    {
                        wallLbl = $"{hitFurniture.Name}表面";
                        treatment = TreatmentKind.Absorption;
                        reason = $"{cid} 反射实际落在「{hitFurniture.Name}」硬质表面而非背后墙面；建议表面贴吸音/防共振材料。";
                    }
                }
                else
                {
                    // 判断吸音 vs 扩散：侧墙/前墙/近后墙用吸音，距离人耳 >= 1.8m 的后墙推荐扩散
                    bool isRearWall = hit.Y > listener.Y + 0.35 && Math.Abs(hit.Y - rearWallY) < Math.Abs(a.X - b.X) * 0.35 + 0.8 && Math.Abs(a.Y - b.Y) < 0.6;
                    treatment = isRearWall && dListenerToHit >= 1.8 ? TreatmentKind.Diffusion : TreatmentKind.Absorption;
                    reason = treatment == TreatmentKind.Diffusion
                        ? $"{cid} 引发后墙反射（距人耳 {dListenerToHit:0.00} m ≥1.8 m），放置扩散体打散回波"
                        : wallLbl.Contains("后")
                            ? $"{cid} 引发近后墙反射（{dListenerToHit:0.00} m < 1.8 m），需厚吸音板消除背后拍击回声"
                            : $"{cid} → {wallLbl} 第一反射点（距墙端 {distFromStart:0.00} m），贴宽频吸音板避免声像模糊";
                }

                list.Add(new ReflectionPointInfo(cid, wallLbl, hitFurniture != null ? -2 : i, finalHit.X, finalHit.Y, hitH, distFromStart, treatment, reason));
            }

            // 2. 天花板与地面/桌面第一反射点（仅对主声道 FL/FR/FC 绘制，避免 7.1.4 满屏堆叠）
            if (isMain || cid == "FC")
            {
                double H = Math.Clamp(room.RoomHeightM, 2.1, 6.0);
                double zs = room.EffectiveTweeterHeightM();
                double zl = Math.Clamp(room.ListenerEarHeightM, 0.65, H - 0.25);
                double zImg = 2 * H - zs;
                double frac = (H - zs) / Math.Max(0.2, zImg - zl);
                double cx = src.X + (listener.X - src.X) * frac;
                double cy = src.Y + (listener.Y - src.Y) * frac;
                if (IsInsidePolygon(new RoomVertex(cx, cy), room.Polygon))
                {
                    list.Add(new ReflectionPointInfo(cid, "天花板", -1, cx, cy, H, 0, TreatmentKind.Absorption,
                        $"{cid} 天花板第一反射点（距音箱 {Dist(src, new RoomVertex(cx, cy)):0.00} m）：适合悬挂 5–10 cm 吸音云吸收垂直早期反射，不推荐贴硬扩散板。"));
                }

                // 3. 地面 / 桌面第一反射点（回答烧友“地上要不要铺羊毛地毯”的常见疑问）
                double zPlane = 0.0;
                bool isDeskBounce = false;
                if (room.FormFactor == SpeakerFormFactor.Desktop)
                {
                    double deskH = room.EffectiveBaseHeightM();
                    double fTmp = Math.Max(0.05, zs - deskH) / Math.Max(0.2, Math.Max(0.05, zs - deskH) + Math.Max(0.05, zl - deskH));
                    double tx = src.X + (listener.X - src.X) * fTmp;
                    double ty = src.Y + (listener.Y - src.Y) * fTmp;
                    bool onDesk = room.Obstacles.Any(o => o.Kind == ObstacleKind.Desk &&
                        Math.Abs(tx - o.CenterX) <= o.WidthM * 0.5 && Math.Abs(ty - o.CenterY) <= o.DepthM * 0.5);
                    if (onDesk && zs > deskH + 0.04 && zl > deskH + 0.04)
                    {
                        zPlane = deskH;
                        isDeskBounce = true;
                    }
                }

                double dzSrc = Math.Max(0.08, zs - zPlane);
                double dzEar = Math.Max(0.08, zl - zPlane);
                double gFrac = dzSrc / (dzSrc + dzEar);
                double gx = src.X + (listener.X - src.X) * gFrac;
                double gy = src.Y + (listener.Y - src.Y) * gFrac;
                if (IsInsidePolygon(new RoomVertex(gx, gy), room.Polygon))
                {
                    string gLabel = isDeskBounce ? "桌面" : "地面";
                    string gReason = isDeskBounce
                        ? $"{cid} 桌面弹跳点：建议音箱前方桌面铺 2–3 cm 吸音垫/厚毡，或改用仰角隔振架，削弱 200–600 Hz 梳状滤波。"
                        : $"{cid} 地面第一反射点（距音箱 {Dist(src, new RoomVertex(gx, gy)):0.00} m）：建议在音箱与皇帝位之间铺设厚羊毛地毯/高密地毯（≥1.5 cm，下面加防滑毛毡）吸收中高频反射；薄化纤毯基本无效，地面也不适合放扩散体。";
                    list.Add(new ReflectionPointInfo(cid, gLabel, -3, gx, gy, zPlane, 0, TreatmentKind.Absorption, gReason));
                }
            }
        }
        return list;
    }

    /// <summary>
    /// 完整 3D 房间摆位声学仿真：综合层高轴向驻波、高音-人耳垂直耦合、落地/桌面/脚架差异、
    /// 地面/桌面弹跳凹陷、茶几/器材架 3D 遮挡射线、SBIR 边界干涉与 20–500 Hz 预估频响曲线。
    /// </summary>
    public static PlacementSimulationReport SimulatePlacement(RoomConfig room, SpeakerLayoutSpec layout)
    {
        EnsureInitialized(room, layout);
        var list = new List<PlacementAdvisory>();
        var obstacleAlerts = new List<ObstacleAlert>();
        var listener = GetListenerPosition(room);

        double H = Math.Clamp(room.RoomHeightM, 2.0, 6.0);
        double W = Math.Clamp(room.RoomWidthM, 2.0, 18.0);
        double L = Math.Clamp(room.RoomLengthM, 2.0, 18.0);
        double depthM = Math.Clamp(room.SpeakerDepthCm, 8, 90) / 100.0;
        double twZ = room.EffectiveTweeterHeightM();
        double wfZ = room.EffectiveWooferHeightM();
        double earZ = Math.Clamp(room.ListenerEarHeightM, 0.55, H - 0.25);

        int triScore = 20, boundaryScore = 20, modeScore = 20, vertScore = 20, obsScore = 20;

        // 1. 房间三边比与层高模态耦合评估（避免正方形/整数倍重叠加重驻波）
        double lRatio = L / Math.Max(1.0, H);
        double wRatio = W / Math.Max(1.0, H);
        if (Math.Abs(L - W) < 0.25 || Math.Abs(W - H) < 0.25 || Math.Abs(lRatio - 2.0) < 0.12)
        {
            modeScore -= 7;
            list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "层高与长宽比",
                $"房间长宽或与层高接近整倍数（{L:0.0}m × {W:0.0}m × {H:0.0}m）",
                "多个方向的驻波会在同一频率叠加共振；更需要摆在错开正中心与 1/4 点的位置，并借助后续测量 EQ 削峰。"));
        }

        // 2. 音箱类型（落地 / 脚架书架 / 桌面）+ 垂直高音-人耳对齐 & 地面/桌面弹跳凹陷
        double recEarH = twZ;
        double cabH = Math.Clamp(room.SpeakerHeightCm, 15, 160) / 100.0;
        double recStandCm = Math.Clamp(Math.Round((earZ - cabH * 0.82) * 100.0), 15, 120);
        double zPlane = room.FormFactor == SpeakerFormFactor.Desktop ? room.EffectiveBaseHeightM() : 0.0;

        double mainXyDist = 2.4;
        var fl = room.SpeakerPositions.GetValueOrDefault("FL");
        var fr = room.SpeakerPositions.GetValueOrDefault("FR");
        if (fl != null && fr != null)
            mainXyDist = 0.5 * (Dist(fl, listener) + Dist(fr, listener));

        double direct3d = Math.Sqrt(mainXyDist * mainXyDist + (wfZ - earZ) * (wfZ - earZ));
        double bouncePath = Math.Sqrt(mainXyDist * mainXyDist + Math.Pow(Math.Max(0.1, (wfZ - zPlane) + (earZ - zPlane)), 2));
        double dlt = Math.Max(0.05, bouncePath - direct3d);
        double bounceNullHz = RoomAcoustics.SpeedOfSoundMps / (2.0 * dlt);

        double vertDiff = Math.Abs(twZ - earZ);
        if (vertDiff > 0.16)
        {
            vertScore -= 9;
            string act = room.FormFactor == SpeakerFormFactor.Floorstanding
                ? $"当前落地箱高音 {twZ * 100:0} cm 与坐姿人耳 {earZ * 100:0} cm 相差 {vertDiff * 100:0} cm，建议把座椅调至约 {twZ * 100:0} cm 或用脚钉仰角对齐人耳。"
                : $"高音单元高度 ({twZ * 100:0} cm) 与人耳 ({earZ * 100:0} cm) 落差 {vertDiff * 100:0} cm，高频易偏暗；建议改用约 {recStandCm:0} cm {(room.FormFactor == SpeakerFormFactor.Desktop ? "桌面垫高倾角架" : "专用脚架")}。";
            list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "垂直听音高度",
                $"高音高度 {twZ * 100:0} cm 与人耳 {earZ * 100:0} cm 错开 {vertDiff * 100:0} cm", act));
        }
        else
        {
            list.Add(new PlacementAdvisory(AdviceSeverity.Good, "垂直高音耦合",
                $"高音高度 ({twZ * 100:0} cm) 与人耳 ({earZ * 100:0} cm) 精准水平对齐",
                $"竖直离轴衰减小；推荐聆听人耳高度保持 {earZ * 100:0} cm 左右。"));
        }

        if (room.FormFactor == SpeakerFormFactor.Desktop)
        {
            if (bounceNullHz is >= 130 and <= 650)
            {
                vertScore -= 5;
                list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "桌面反射干扰",
                    $"桌面音箱会在约 {bounceNullHz:0} Hz 形成典型桌面弹跳梳状滤波谷",
                    "强烈建议使用带仰角的桌面增高隔振架抬高箱体，或在音箱正前方桌面铺设 2–3 cm 厚吸音垫/鼠标厚毡。"));
            }
        }
        else if (bounceNullHz is >= 95 and <= 320)
        {
            list.Add(new PlacementAdvisory(AdviceSeverity.Good, "地面弹跳参考",
                $"预测地面一次反射凹陷在约 {bounceNullHz:0} Hz（高音 {twZ * 100:0} cm / 低音中心 {wfZ * 100:0} cm）",
                "主箱前方地面铺设厚地毯可明显减轻中高频毛刺（低频可通过后续测量轻微修平）。"));
        }

        // 3. 三角声场、左右对称、后置倒相孔与 SBIR
        if (fl != null && fr != null)
        {
            double distFl = Dist(fl, listener), distFr = Dist(fr, listener);
            double asym = Math.Abs(distFl - distFr);
            if (asym > 0.12)
            {
                triScore -= Math.Min(10, (int)Math.Round(asym * 25));
                list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "声像对称",
                    $"左右主箱距皇帝位不对称（差 {asym * 100:0} cm）",
                    "人声结像会偏往更近的一侧；请将较远一侧略前移，或在后续靠延时/电平补偿。"));
            }

            double lrDist = Dist(fl, fr);
            double cosA = Math.Clamp((distFl * distFl + distFr * distFr - lrDist * lrDist) / Math.Max(0.01, 2 * distFl * distFr), -1, 1);
            double angleDeg = Math.Acos(cosA) * 180.0 / Math.PI;
            if (angleDeg < 44)
            {
                triScore -= 8;
                list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "声场宽度",
                    $"立体声夹角偏窄（{angleDeg:0}° < 45°）",
                    "建议将左右主箱再往外拉开一些，使夹角靠近 55°–62° 等边三角形。"));
            }
            else if (angleDeg > 74)
            {
                triScore -= 8;
                list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "声场聚焦",
                    $"立体声夹角过宽（{angleDeg:0}° > 74°）",
                    "中间人声容易发空、有脱节感；请适当把音箱向内靠拢并做轻微内拗 (Toe-in)。"));
            }
            else
            {
                list.Add(new PlacementAdvisory(AdviceSeverity.Good, "立体声三角",
                    $"立体声夹角理想（{angleDeg:0}°）",
                    "主音箱与皇帝位组成标准声学黄金等边夹角（建议 55°–65°）。"));
            }

            foreach (var (cid, pos) in new[] { ("左主箱 FL", fl), ("右主箱 FR", fr) })
            {
                var wallInfo = NearestWall(pos, room.Polygon);
                // 正确区分前后墙 vs 左右侧墙（避免侧墙 ClosestPoint.Y ≈ pos.Y 被误判为前墙并误扣箱深！）
                bool isFrontOrBackWall = wallInfo.WallLabel.Contains("前") || wallInfo.WallLabel.Contains("后");
                double halfClear = isFrontOrBackWall ? depthM * 0.5 : room.SpeakerWidthCm / 200.0;
                double gapToWallM = Math.Max(0, wallInfo.DistanceM - halfClear);

                if (room.PortLocation == BassPortLocation.Rear && isFrontOrBackWall)
                {
                    double minNeedM = Math.Max(0.22, room.PortDiameterCm / 100.0 * 3.0);
                    if (gapToWallM < 0.14)
                    {
                        boundaryScore -= 10;
                        list.Add(new PlacementAdvisory(AdviceSeverity.Critical, "后置倒相孔",
                            $"{cid} 背面仅距{wallInfo.WallLabel} {gapToWallM * 100:0} cm（过近！）",
                            $"后置倒相孔呼吸被墙堵住会引发闷响与低频压缩失真；请向外挪出至 ≥ {minNeedM * 100:0} cm。"));
                    }
                    else if (gapToWallM < minNeedM)
                    {
                        boundaryScore -= 4;
                        list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "后置倒相孔",
                            $"{cid} 距{wallInfo.WallLabel}约 {gapToWallM * 100:0} cm（偏紧）",
                            $"建议拉开至 {minNeedM * 100:0} cm 以上让后倒相孔自由呼吸，或使用倒相孔海绵塞。"));
                    }
                }
                else if (gapToWallM < 0.08)
                {
                    boundaryScore -= 3;
                    list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "箱体避让",
                        $"{cid} 几乎紧贴{wallInfo.WallLabel} ({gapToWallM * 100:0} cm)",
                        "即使前置/密闭箱可贴墙摆位，仍建议留出 8–12 cm 空隙并用面板减振。"));
                }

                // SBIR 前面板边界干涉仅对前墙扣减/叠加半箱深，侧墙以箱体中心距侧墙为准
                double sbirRefM = isFrontOrBackWall ? wallInfo.DistanceM + depthM * 0.5 : wallInfo.DistanceM;
                if (sbirRefM > 0.32 && sbirRefM < 1.55)
                {
                    double fSbir = RoomAcoustics.SpeedOfSoundMps / (4.0 * sbirRefM);
                    if (fSbir >= 55 && fSbir <= 210)
                    {
                        boundaryScore -= 2;
                        string refName = isFrontOrBackWall ? "前面板(发声面)" : "音箱中心";
                        string detail = isFrontOrBackWall
                            ? $"音箱中心 {wallInfo.DistanceM:0.00} m + 半箱深 {depthM * 0.5:0.00} m"
                            : $"距{wallInfo.WallLabel}中心距离 {wallInfo.DistanceM:0.00} m";
                        list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "边界干涉 SBIR",
                            $"{cid} {refName}距{wallInfo.WallLabel} {sbirRefM:0.00} m → 约 {fSbir:0} Hz 凹陷",
                            $"（{detail}）。该距离易在 {fSbir:0} Hz 产生 1/4 波长下凹，可在对应墙面贴吸音板或靠低音炮分频绕开。"));
                    }
                }
            }
        }

        // 4. 皇帝位防 50% 驻波坑（结合房间纵深与层高）
        double depthRatio = listener.Y / Math.Max(1.0, L);
        if (depthRatio is >= 0.45 and <= 0.55)
        {
            modeScore -= 8;
            list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "听音位建议",
                $"皇帝位正处房间中点 ({depthRatio:P0})，低频易被驻波正中心抵消",
                $"建议尝试前挪至 {L * 0.38:0.00} m（38% 黄金位置）或后移至 {L * 0.62:0.00} m。"));
        }
        else if (L - listener.Y < 0.75)
        {
            modeScore -= 6;
            list.Add(new PlacementAdvisory(AdviceSeverity.Warning, "听音位建议",
                $"皇帝位紧贴后墙（仅 {(L - listener.Y) * 100:0} cm）",
                "紧贴后墙低频会多出 +6 dB 轰壁反射，建议前移 40–60 cm 并在脑袋后贴吸音板。"));
        }
        else
        {
            list.Add(new PlacementAdvisory(AdviceSeverity.Good, "听音位比例",
                $"皇帝位位于纵深 {depthRatio:P0} 处，避开 50% 驻波中心黑洞",
                "前后比例合理；配合侧墙/顶面第一反射点处理后声场更立体。"));
        }

        // 4b. 若布局含低音炮 (LFE)，将 30–90 Hz 低音炮驻波耦合平滑度纳入 modeScore（让一键寻优真正优化炮位！）
        if (layout.Channels.Any(c => c.IsSubwoofer) && room.SpeakerPositions.TryGetValue("LFE", out var subPos))
        {
            double subZ = Math.Clamp((room.SubwooferSizeInches * 3.0 + 10.0) / 200.0, 0.13, 0.34);
            double subPenalty = ComputeSubModalPenalty(subPos, subZ, listener, earZ, W, L, H);
            modeScore -= Math.Clamp((int)Math.Round(subPenalty), 0, 6);
        }

        // 5. 3D 家具与器材架遮挡及茶几反射检测
        foreach (var obs in room.Obstacles)
        {
            bool blocked = false;
            var blockedChannels = new List<string>();
            bool bounceRisk = false;
            double? combHz = null;

            // 若为桌面近场音箱且书桌位于音箱正下方（桌高 <= 音箱底座高度+8cm），它属于支撑桌面而非遮挡物！
            bool isSupportingDesk = room.FormFactor == SpeakerFormFactor.Desktop &&
                                    obs.Kind == ObstacleKind.Desk &&
                                    obs.HeightM <= room.EffectiveBaseHeightM() + 0.08;

            foreach (string cid in new[] { "FL", "FR", "FC" })
            {
                if (!room.SpeakerPositions.TryGetValue(cid, out var spk)) continue;
                bool onThisDesk = isSupportingDesk &&
                                  Math.Abs(spk.X - obs.CenterX) <= obs.WidthM * 0.5 + 0.15 &&
                                  Math.Abs(spk.Y - obs.CenterY) <= obs.DepthM * 0.5 + 0.15;
                if (onThisDesk)
                {
                    bounceRisk = true;
                    continue;
                }

                double srcZ = cid == "FC"
                    ? (room.FormFactor == SpeakerFormFactor.Desktop ? twZ : Math.Min(twZ, 0.58))
                    : twZ;
                if (SegmentIntersectsBox3D(spk.X, spk.Y, srcZ, listener.X, listener.Y, earZ, obs) ||
                    SegmentIntersectsBox3D(spk.X, spk.Y, wfZ, listener.X, listener.Y, earZ, obs))
                {
                    blocked = true;
                    blockedChannels.Add(cid);
                }
                else if (srcZ > obs.HeightM && earZ > obs.HeightM && obs.HeightM > obs.BaseElevationM + 0.08)
                {
                    // 检查顶面镜面反射是否落在桌面/茶几面积内
                    double zImg = 2 * obs.HeightM - srcZ;
                    double t = (obs.HeightM - srcZ) / Math.Min(-0.05, zImg - earZ - (obs.HeightM - srcZ) * 2 + 1e-6);
                    // 用精确镜像交点：src' = (spk.X, spk.Y, 2*h - srcZ) -> listener(X,Y,earZ)
                    double denom = (earZ - (2 * obs.HeightM - srcZ));
                    if (Math.Abs(denom) > 0.05)
                    {
                        double u = (obs.HeightM - (2 * obs.HeightM - srcZ)) / denom;
                        if (u is > 0.05 and < 0.95)
                        {
                            double hx = spk.X + (listener.X - spk.X) * u;
                            double hy = spk.Y + (listener.Y - spk.Y) * u;
                            if (Math.Abs(hx - obs.CenterX) <= obs.WidthM * 0.5 && Math.Abs(hy - obs.CenterY) <= obs.DepthM * 0.5)
                            {
                                bounceRisk = true;
                                double dDirect = Math.Sqrt(Math.Pow(listener.X - spk.X, 2) + Math.Pow(listener.Y - spk.Y, 2) + Math.Pow(earZ - srcZ, 2));
                                double dRef = Math.Sqrt(Math.Pow(hx - spk.X, 2) + Math.Pow(hy - spk.Y, 2) + Math.Pow(obs.HeightM - srcZ, 2))
                                            + Math.Sqrt(Math.Pow(listener.X - hx, 2) + Math.Pow(listener.Y - hy, 2) + Math.Pow(earZ - obs.HeightM, 2));
                                if (dRef > dDirect + 0.03) combHz = RoomAcoustics.SpeedOfSoundMps / (2.0 * (dRef - dDirect));
                            }
                        }
                    }
                }
            }

            if (blocked)
            {
                obsScore -= 12;
                double safeH = Math.Max(25, Math.Round((Math.Min(wfZ, earZ) - 0.12) * 100));
                string msg = $"{obs.Name} (高 {obs.HeightM * 100:0} cm) 挡住 {string.Join("/", blockedChannels)} 直射声线，严重衰减中高频并引起边缘衍射 → 建议移往侧墙或降至 ≤{safeH:0} cm。";
                obstacleAlerts.Add(new ObstacleAlert(obs.Id, obs.Name, AdviceSeverity.Critical, true, false, null, msg, blockedChannels));
                list.Add(new PlacementAdvisory(AdviceSeverity.Critical, "障碍物遮挡", $"{obs.Name} 阻挡直达声路径！", msg));
            }
            else if (bounceRisk)
            {
                obsScore -= isSupportingDesk ? 2 : 4;
                string fTxt = combHz.HasValue ? $"（约 {combHz.Value:0} Hz 处产生梳状滤波）" : "";
                string msg = isSupportingDesk
                    ? $"{obs.Name} 为桌面箱支撑面（属正常摆放，不视为遮挡）。建议加装避震倾角脚垫或厚桌垫以减轻桌面反射音染。"
                    : $"{obs.Name} 顶面在声学镜面反射区{fTxt}，易使人声发干发硬 → 建议表面铺厚织物桌垫或向旁边挪移。";
                string title = isSupportingDesk ? $"{obs.Name} 为支撑桌面（建议垫减振）" : $"{obs.Name} 产生桌面/茶几反射";
                obstacleAlerts.Add(new ObstacleAlert(obs.Id, obs.Name, isSupportingDesk ? AdviceSeverity.Good : AdviceSeverity.Warning, false, true, combHz, msg));
                list.Add(new PlacementAdvisory(isSupportingDesk ? AdviceSeverity.Good : AdviceSeverity.Warning, "家具早反射", title, msg));
            }
            else
            {
                obstacleAlerts.Add(new ObstacleAlert(obs.Id, obs.Name, AdviceSeverity.Good, false, false, null, $"{obs.Name} 未阻挡直射路径与主镜面反射。"));
            }
        }

        // 6. 汇总第一反射点建议
        var refs = ComputeFirstReflections(room, layout);
        if (refs.Count > 0)
        {
            list.Add(new PlacementAdvisory(AdviceSeverity.Good, "第一反射点",
                $"已标定 {refs.Count(r => r.Treatment == TreatmentKind.Absorption)} 处吸音 + {refs.Count(r => r.Treatment == TreatmentKind.Diffusion)} 处扩散点",
                "绿圆标（侧墙/天花板/近后墙）贴吸音板，金方块（远后墙）放扩散体。"));
        }

        int totalScore = Math.Clamp(triScore, 0, 20) + Math.Clamp(boundaryScore, 0, 20) + Math.Clamp(modeScore, 0, 20)
                       + Math.Clamp(vertScore, 0, 20) + Math.Clamp(obsScore, 0, 20);
        var predCurve = SimulateLowMidRoomCurve(room, fl ?? new RoomVertex(W * 0.25, 0.8), listener, twZ, wfZ, earZ, zPlane, L, W, H, depthM);

        return new PlacementSimulationReport(
            totalScore, Math.Clamp(triScore, 0, 20), Math.Clamp(boundaryScore, 0, 20),
            Math.Clamp(modeScore, 0, 20), Math.Clamp(vertScore, 0, 20), Math.Clamp(obsScore, 0, 20),
            Math.Round(recEarH, 2), recStandCm, Math.Round(bounceNullHz, 0), twZ,
            predCurve, obstacleAlerts, list);
    }

    private static List<CurvePoint> SimulateLowMidRoomCurve(
        RoomConfig room, RoomVertex fl, RoomVertex listener,
        double twZ, double wfZ, double earZ, double zPlane,
        double L, double W, double H, double depthM)
    {
        // 解析模拟：3D 模态共振峰/谷 + 前墙 SBIR + 地面/桌面弹跳，用于摆位拖动时 20–500 Hz 实时预判曲线
        var grid = FrequencyCurve.CreateLogGrid(160, 20, 500);
        var modes = new List<(double Freq, double Coupling)>();
        for (int p = 0; p <= 3; p++)
            for (int q = 0; q <= 3; q++)
                for (int r = 0; r <= 2; r++)
                {
                    if (p == 0 && q == 0 && r == 0) continue;
                    double f = (RoomAcoustics.SpeedOfSoundMps / 2.0) * Math.Sqrt(Math.Pow(p / L, 2) + Math.Pow(q / W, 2) + Math.Pow(r / H, 2));
                    if (f < 20 || f > 420) continue;
                    double cEar = Math.Cos(p * Math.PI * listener.Y / L) * Math.Cos(q * Math.PI * listener.X / W) * Math.Cos(r * Math.PI * earZ / H);
                    double cSpk = Math.Cos(p * Math.PI * fl.Y / L) * Math.Cos(q * Math.PI * fl.X / W) * Math.Cos(r * Math.PI * wfZ / H);
                    int activeAxes = (p > 0 ? 1 : 0) + (q > 0 ? 1 : 0) + (r > 0 ? 1 : 0);
                    double weight = activeAxes == 1 ? 1.0 : activeAxes == 2 ? 0.55 : 0.30;
                    modes.Add((f, cEar * cSpk * weight));
                }

        double frontDist = Math.Max(0.25, fl.Y + depthM * 0.5);
        double sideDist = Math.Max(0.25, Math.Min(fl.X, W - fl.X));
        double dDirect = Math.Sqrt(Math.Pow(listener.X - fl.X, 2) + Math.Pow(listener.Y - fl.Y, 2) + Math.Pow(wfZ - earZ, 2));
        double dBounce = Math.Sqrt(Math.Pow(listener.X - fl.X, 2) + Math.Pow(listener.Y - fl.Y, 2) + Math.Pow(Math.Max(0.1, (wfZ - zPlane) + (earZ - zPlane)), 2));
        double deltaBounce = Math.Max(0.05, dBounce - dDirect);

        var pts = new List<CurvePoint>(grid.Length);
        foreach (double f in grid)
        {
            double db = 0;
            // 3D 房间驻波累加
            foreach (var m in modes)
            {
                double qFactor = 11.0;
                double u = f / m.Freq - m.Freq / f;
                double res = 1.0 / (1.0 + qFactor * qFactor * u * u);
                // 保留真实驻波模态相位符号：同相强耦合产生波峰，反相抵消产生波谷（修复旧版全取绝对值导致无驻波谷！）
                db += 7.5 * res * m.Coupling;
            }
            // 前墙 + 侧墙 SBIR 边界干涉（1/4 波长下凹）
            double phiFront = 2 * Math.PI * f * (2 * frontDist / RoomAcoustics.SpeedOfSoundMps);
            double phiSide = 2 * Math.PI * f * (2 * sideDist / RoomAcoustics.SpeedOfSoundMps);
            db += 10.0 * Math.Log10(Math.Max(0.12, 1.0 + 0.52 * Math.Cos(phiFront + Math.PI * 0.92)));
            db += 6.0 * Math.Log10(Math.Max(0.22, 1.0 + 0.32 * Math.Cos(phiSide + Math.PI * 0.9)));
            // 地面/桌面弹跳凹陷
            double phiFloor = 2 * Math.PI * f * (deltaBounce / RoomAcoustics.SpeedOfSoundMps);
            double bounceDepth = room.FormFactor == SpeakerFormFactor.Desktop ? 0.55 : 0.38;
            db += 8.0 * Math.Log10(Math.Max(0.18, 1.0 + bounceDepth * Math.Cos(phiFloor)));

            pts.Add(new CurvePoint(f, Math.Clamp(db, -18, 16)));
        }
        return pts;
    }

    /// <summary>评估低音炮在当前房间尺寸与皇帝位下 30–90 Hz 低频轴向/切向模态激发的起伏惩罚分（越平滑分越低）。</summary>
    public static double ComputeSubModalPenalty(RoomVertex sub, double subZ, RoomVertex listener, double earZ, double W, double L, double H)
    {
        double nullSum = 0, peakSum = 0;
        int count = 0;
        for (int p = 0; p <= 2; p++)
            for (int q = 0; q <= 2; q++)
                for (int r = 0; r <= 1; r++)
                {
                    if (p == 0 && q == 0 && r == 0) continue;
                    double f = 0.5 * RoomAcoustics.SpeedOfSoundMps * Math.Sqrt(Math.Pow(p / W, 2) + Math.Pow(q / L, 2) + Math.Pow(r / H, 2));
                    if (f < 28 || f > 95) continue;
                    double cEar = Math.Cos(p * Math.PI * listener.X / W) * Math.Cos(q * Math.PI * listener.Y / L) * Math.Cos(r * Math.PI * earZ / H);
                    double cSub = Math.Cos(p * Math.PI * sub.X / W) * Math.Cos(q * Math.PI * sub.Y / L) * Math.Cos(r * Math.PI * subZ / H);
                    double mag = Math.Abs(cEar * cSub);
                    if (mag < 0.18) nullSum += (0.18 - mag) * 4.5;
                    else if (mag > 0.72) peakSum += (mag - 0.72) * 3.0;
                    count++;
                }
        return count > 0 ? (nullSum + peakSum) / Math.Max(1.0, count * 0.45) : 0.0;
    }

    private static bool SegmentIntersectsBox3D(double x0, double y0, double z0, double x1, double y1, double z1, RoomObstacle b)
    {
        double minX = b.CenterX - b.WidthM * 0.5, maxX = b.CenterX + b.WidthM * 0.5;
        double minY = b.CenterY - b.DepthM * 0.5, maxY = b.CenterY + b.DepthM * 0.5;
        double minZ = b.BaseElevationM, maxZ = b.HeightM;
        double t0 = 0, t1 = 1;

        bool Clip(double p, double q)
        {
            if (Math.Abs(p) < 1e-9) return q >= 0;
            double r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }
        return Clip(-(x1 - x0), x0 - minX) && Clip(x1 - x0, maxX - x0) &&
               Clip(-(y1 - y0), y0 - minY) && Clip(y1 - y0, maxY - y0) &&
               Clip(-(z1 - z0), z0 - minZ) && Clip(z1 - z0, maxZ - z0) &&
               t0 <= t1 && t1 > 0.02 && t0 < 0.98;
    }

    public static List<PlacementAdvisory> EvaluateDiagnostics(RoomConfig room, SpeakerLayoutSpec layout) =>
        SimulatePlacement(room, layout).Advisories;

    private static string ClassifyWallLabel(IReadOnlyList<RoomVertex> poly, int idx)
    {
        var a = poly[idx];
        var b = poly[(idx + 1) % poly.Count];
        double cx = poly.Average(v => v.X), cy = poly.Average(v => v.Y);
        double mx = 0.5 * (a.X + b.X), my = 0.5 * (a.Y + b.Y);
        double dx = Math.Abs(a.X - b.X), dy = Math.Abs(a.Y - b.Y);
        if (dy > dx * 1.5) return mx < cx ? "左侧墙" : "右侧墙";
        if (dx > dy * 1.5) return my < cy ? "前墙" : "后墙";
        return mx < cx ? "左斜墙/角" : "右斜墙/角";
    }

    private static double Dist(RoomVertex a, RoomVertex b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static RoomVertex ClosestPointOnSegment(RoomVertex p, RoomVertex a, RoomVertex b)
    {
        double vx = b.X - a.X, vy = b.Y - a.Y;
        double len2 = vx * vx + vy * vy;
        if (len2 < 1e-9) return a;
        double t = Math.Clamp(((p.X - a.X) * vx + (p.Y - a.Y) * vy) / len2, 0, 1);
        return new RoomVertex(a.X + t * vx, a.Y + t * vy);
    }

    private static RoomVertex ReflectAcrossLine(RoomVertex p, RoomVertex a, RoomVertex b)
    {
        double vx = b.X - a.X, vy = b.Y - a.Y;
        double len2 = vx * vx + vy * vy;
        if (len2 < 1e-9) return p;
        double t = ((p.X - a.X) * vx + (p.Y - a.Y) * vy) / len2;
        double px = a.X + t * vx, py = a.Y + t * vy;
        return new RoomVertex(2 * px - p.X, 2 * py - p.Y);
    }

    private static bool SegmentIntersect(RoomVertex p1, RoomVertex p2, RoomVertex p3, RoomVertex p4, out double tEdge, out RoomVertex hit)
    {
        tEdge = 0; hit = p3;
        double dx1 = p2.X - p1.X, dy1 = p2.Y - p1.Y;
        double dx2 = p4.X - p3.X, dy2 = p4.Y - p3.Y;
        double denom = dx1 * dy2 - dy1 * dx2;
        if (Math.Abs(denom) < 1e-9) return false;
        double t1 = ((p3.X - p1.X) * dy2 - (p3.Y - p1.Y) * dx2) / denom;
        double t2 = ((p3.X - p1.X) * dy1 - (p3.Y - p1.Y) * dx1) / denom;
        if (t1 < 0 || t1 > 1 || t2 < 0 || t2 > 1) return false;
        tEdge = t2;
        hit = new RoomVertex(p3.X + t2 * dx2, p3.Y + t2 * dy2);
        return true;
    }
}

