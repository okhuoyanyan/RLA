using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

public sealed class AppSettings
{
    public string InputDeviceId { get; set; } = "";
    public string OutputDeviceId { get; set; } = "";
    public string ModeOverride { get; set; } = "auto";
    public double OutputAmplitude { get; set; } = 0.18;
    public string? CalibrationPath { get; set; }
    public int FitBands { get; set; } = 20;
    /// <summary>ARTA/REW 标准：第二列是麦克风/人工耳的实际响应，用测量值减它。界面不再提供方向开关。</summary>
    public bool CalibrationInvert { get; set; } = true;
    /// <summary>最近一次拓扑识别对应的输出|输入设备对。换设备后自动失效，需重新识别。</summary>
    public string MeasurementSystemKey { get; set; } = "";
    /// <summary>mono = 单声道人工耳；stereo = 真正左右双通道人工耳。空 = 未识别。</summary>
    public string MeasurementSystem { get; set; } = "";
    /// <summary>全局桥接（试验）上次选择的虚拟回环源和目标 DAC；独立于测量/工程输出。</summary>
    public string BridgeSourceId { get; set; } = "";
    public string BridgeOutputId { get; set; } = "";
    /// <summary>RLA 虚拟声卡路由页最近一次选的物理耳机输出；不从旧实验桥接继承。</summary>
    public string RlaAudioOutputId { get; set; } = "";
    /// <summary>接管 Windows 默认输出前记录的原物理输出设备 ID，停止/退出时自动还原。</summary>
    public string PreviousDefaultRenderId { get; set; } = "";
    public bool AutoTakeoverWindowsDefault { get; set; } = true;
    /// <summary>虚拟声卡路线："usb" = USB/IP 纯播放虚拟声卡；"kernel" = 旧自签内核虚拟声卡（用户可选，需测试模式）。</summary>
    public string VirtualSoundCardRoute { get; set; } = "usb";
    public bool BridgePreferExclusive { get; set; } = false;
    /// <summary>输出驱动模式偏好迁移版本。虚拟声卡默认使用稳定共享输出；用户显式改独占后不再强制。</summary>
    public int AudioOutputPolicyVersion { get; set; } = 0;
    public int BridgeLatencyMs { get; set; } = 50;
    public bool BridgeLimiterEnabled { get; set; } = true;
    public double BridgeMasterGainDb { get; set; }
    public double BridgeBalanceDb { get; set; }
    public bool MinimizeToTray { get; set; }
    public bool AutoRouteOnDacPlugIn { get; set; }
    public bool LoudnessMatchAbcd { get; set; } = true;
}

public sealed class SavedEqVersion
{
    public string Name { get; set; } = "";
    public List<EqBand> Bands { get; set; } = new();
    public double PreampDb { get; set; }
    public string Source { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class ProjectFile
{
    public int SchemaVersion { get; set; } = 2;
    public string ProjectName { get; set; } = "未命名项目";
    public string HeadphoneName { get; set; } = "我的耳机";
    public string TargetId { get; set; } = "";
    public List<EqBand> CurrentBands { get; set; } = new();
    public List<EqBand> LeftBands { get; set; } = new();
    public List<EqBand> RightBands { get; set; } = new();
    public bool StereoMatchEnabled { get; set; }
    public double ChannelBalanceDb { get; set; }
    public double CurrentPreampDb { get; set; }
    public string CurrentEqSource { get; set; } = "未调音";
    public Dictionary<string, double> ToneSliderGains { get; set; } = new();
    public SavedEqVersion? SavedVersion { get; set; }
    public MeasurementResult? Left { get; set; }
    public MeasurementResult? Right { get; set; }
    public bool CalibrationInvert { get; set; }
    public AutoTuneVerification? Verification { get; set; }
    public List<AbcdSlot> AbcdSlots { get; set; } = new();
    public int ActiveAbcdSlot { get; set; } = -1;
    public List<MeasurementResult> LeftHistory { get; set; } = new();
    public List<MeasurementResult> RightHistory { get; set; } = new();
}

public sealed class EarLabSession : IDisposable
{
    public AudioService Audio { get; } = new();
    public EqPlaybackService Player { get; } = new();
    public GlobalBridgeService Bridge { get; } = new();
    public string DataRoot { get; }
    public string LocalRoot { get; }
    public List<AudioDeviceInfo> RenderDevices { get; private set; } = new();
    public List<AudioDeviceInfo> CaptureDevices { get; private set; } = new();
    public List<TargetCurve> Targets { get; private set; } = new();
    public List<EqBand> CurrentBands { get; private set; } = new();
    public List<EqBand> LeftBands { get; private set; } = new();
    public List<EqBand> RightBands { get; private set; } = new();
    public bool StereoMatchEnabled { get; private set; }
    public double ChannelBalanceDb { get; private set; }
    public double CurrentPreampDb { get; private set; }
    public string CurrentEqSource { get; private set; } = "未调音";
    public SpeakerSessionData Speaker { get; private set; } = new();
    public Dictionary<string, double> ToneSliderGains { get; private set; } = new();
    public SavedEqVersion? SavedVersion { get; private set; }
    /// <summary>最近一次自动调音的实测校验结果；任何手动改动 EQ/目标都会清空，避免拿旧校验当当前方案。</summary>
    public AutoTuneVerification? Verification { get; set; }
    /// <summary>ABCD 四个完整方案快照；总是保留 4 个槽（空槽 IsSaved=false），当前激活槽实时自动保存。</summary>
    public List<AbcdSlot> AbcdSlots { get; private set; } = new();
    public int ActiveAbcdSlot { get; private set; } = 0;
    public event Action? AbcdChanged;
    public event Action? UndoRedoChanged;
    public event Action<string>? WatcherNotice;
    private readonly AudioDeviceWatcher _deviceWatcher;
    private CancellationTokenSource? _watcherDebounce;
    private bool _weSwitchedWindowsDefault;
    private bool _suppressAutoSync;
    private readonly List<EditSnapshot> _undoStack = new();
    private readonly List<EditSnapshot> _redoStack = new();
    private const int MaxUndoSteps = 30;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    private sealed record EditSnapshot(
        string TargetId,
        List<EqBand> Bands,
        List<EqBand> LeftBands,
        List<EqBand> RightBands,
        bool StereoMatchEnabled,
        double ChannelBalanceDb,
        double PreampDb,
        string EqSource,
        Dictionary<string, double> ToneSliderGains);
    /// <summary>最近一次自动测量成功时的安全测试幅度，供加 EQ 校验复测估计电平；不写入工程。</summary>
    public double SuggestedMeasureAmplitude { get; set; } = 0.12;
    public MeasurementResult? Left { get; private set; }
    public MeasurementResult? Right { get; private set; }
    /// <summary>最近 8 次成功测量（用于重插/重复性离散度，不替代当前方案）。</summary>
    public List<MeasurementResult> LeftHistory { get; private set; } = new();
    public List<MeasurementResult> RightHistory { get; private set; } = new();
    public CalibrationProfile? Calibration { get; private set; }
    public List<string> CalibrationWarnings { get; private set; } = new();
    public OpraDatabase? Opra { get; private set; }
    public string ProjectName { get; set; } = "未命名项目";
    public string HeadphoneName { get; set; } = "我的耳机";
    public string TargetId { get; set; } = "";
    public string StatusMessage { get; set; } = "";
    /// <summary>当前正由虚拟声卡实时加载的音响工作台预设槽 (0..3)；-1 表示当前使用的是耳机工作台方案。</summary>
    public int ActiveSpeakerBridgeSlot { get; set; } = -1;
    public AppSettings Settings { get; private set; } = new();

    public string OutputDeviceId => Settings.OutputDeviceId;
    public string InputDeviceId => Settings.InputDeviceId;
    public string ModeOverride => Settings.ModeOverride;
    public double OutputAmplitude => Settings.OutputAmplitude;
    public TargetCurve? ActiveTarget => Targets.FirstOrDefault(t => t.Id == TargetId) ?? Targets.FirstOrDefault();
    public string CalibrationStatus => Calibration == null ? "未校准" : $"已校准 · {Calibration.Name} · {Calibration.RangeLabel}";
    public bool HasMeasurement => Left != null || Right != null;
    public string MeasurementSystemKey => $"{OutputDeviceId}\u001f{InputDeviceId}";
    /// <summary>仅当仍是同一对设备时返回已识别的系统类型；换了输入/输出就回到 Unknown。</summary>
    public CaptureSystemKind MeasurementSystem
    {
        get
        {
            if (!string.Equals(Settings.MeasurementSystemKey, MeasurementSystemKey, StringComparison.Ordinal)) return CaptureSystemKind.Unknown;
            return Settings.MeasurementSystem switch { "stereo" => CaptureSystemKind.Stereo, "mono" => CaptureSystemKind.Mono, _ => CaptureSystemKind.Unknown };
        }
    }
    public void SetMeasurementSystem(CaptureSystemKind kind)
    {
        Settings.MeasurementSystemKey = MeasurementSystemKey;
        Settings.MeasurementSystem = kind switch { CaptureSystemKind.Stereo => "stereo", CaptureSystemKind.Mono => "mono", _ => "" };
        SaveSettings(); MeasurementSystemChanged?.Invoke();
    }

    public event Action? MeasurementsChanged;
    public event Action? MeasurementSystemChanged;
    public event Action? CalibrationChanged;
    public event Action? EqChanged;
    public event Action? SavedVersionChanged;
    public event Action? DevicesChanged;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true
    };

    public EarLabSession()
    {
        DataRoot = FindDataRoot();
        // RLA 正式版：本地数据目录为 %LOCALAPPDATA%\RLA（干净首发，不自动迁入旧测试预设）
        string localBase = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        LocalRoot = Path.Combine(localBase, "RLA");
        Directory.CreateDirectory(LocalRoot);
        Directory.CreateDirectory(Path.Combine(LocalRoot, "captures"));
        LoadSettings();
        // 旧版曾把方向设为 +；ARTA/REW 校准文件按官方规范是从测量值中扣除，固定为标准方向。
        Settings.CalibrationInvert = true;
        RefreshDevicesInternal();
        LoadTargets();
        LoadCalibration(Settings.CalibrationPath);
        LoadLastProject();
        LoadSpeakerSession();
        EnsureAbcdSlots();
        if (string.IsNullOrEmpty(Settings.OutputDeviceId) || RenderDevices.All(d => d.Id != Settings.OutputDeviceId))
            Settings.OutputDeviceId = PickDefault(RenderDevices, new[] { "USB Audio Device", "DC-Elite", "CX31993" });
        if (string.IsNullOrEmpty(Settings.InputDeviceId) || CaptureDevices.All(d => d.Id != Settings.InputDeviceId))
            Settings.InputDeviceId = PickDefault(CaptureDevices, new[] { "USB Audio Device", "麦克风" });
        Player.SetOutputDevice(Settings.OutputDeviceId);
        SyncAudioEnginesEq();
        Player.SetEqEnabled(true);
        Bridge.PreferExclusive = Settings.BridgePreferExclusive;
        Bridge.LatencyMs = Settings.BridgeLatencyMs;
        Bridge.UpdateDspControls(Settings.BridgeMasterGainDb, Settings.BridgeBalanceDb + ChannelBalanceDb, Settings.BridgeLimiterEnabled);
        EqChanged += OnBridgeEqChanged;
        _deviceWatcher = new AudioDeviceWatcher();
        _deviceWatcher.DeviceAdded += _ => ScheduleDeviceRefresh();
        _deviceWatcher.DeviceRemoved += id => ScheduleDeviceRefresh(id);
        _deviceWatcher.DeviceStateChanged += (id, _) => ScheduleDeviceRefresh(id);
    }

    private static string FindDataRoot()
    {
        string b = Path.Combine(AppContext.BaseDirectory, "data");
        if (File.Exists(Path.Combine(b, "opra_database.jsonl"))) return b;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string cand = Path.Combine(dir.FullName, "data");
            if (File.Exists(Path.Combine(cand, "opra_database.jsonl"))) return cand;
            dir = dir.Parent;
        }
        return b;
    }

    private static string PickDefault(List<AudioDeviceInfo> devices, string[] keys)
    {
        foreach (var k in keys)
        {
            var hit = devices.FirstOrDefault(d => d.Name.Contains(k, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit.Id;
        }
        return devices.FirstOrDefault()?.Id ?? "";
    }

    public void RefreshDevices()
    {
        RefreshDevicesInternal();
        if (RenderDevices.All(d => d.Id != Settings.OutputDeviceId)) Settings.OutputDeviceId = PickDefault(RenderDevices, new[] { "USB Audio Device", "DC-Elite" });
        if (CaptureDevices.All(d => d.Id != Settings.InputDeviceId)) Settings.InputDeviceId = PickDefault(CaptureDevices, new[] { "USB Audio Device", "麦克风" });
        Player.SetOutputDevice(Settings.OutputDeviceId);
        SaveSettings();
        DevicesChanged?.Invoke();
    }

    private void RefreshDevicesInternal()
    {
        try { RenderDevices = Audio.GetRenderDevices(); CaptureDevices = Audio.GetCaptureDevices(); }
        catch { RenderDevices = new(); CaptureDevices = new(); }
    }

    public void SelectOutputDevice(string? id)
    {
        if (string.IsNullOrEmpty(id) || id == Settings.OutputDeviceId) return;
        Settings.OutputDeviceId = id; Player.SetOutputDevice(id); SaveSettings(); OnOutputChanged();
    }

    public void SelectInputDevice(string? id)
    {
        if (string.IsNullOrEmpty(id) || id == Settings.InputDeviceId) return;
        Settings.InputDeviceId = id; SaveSettings(); OnOutputChanged();
    }

    public void SetModeOverride(string mode) { Settings.ModeOverride = mode; SaveSettings(); OnOutputChanged(); }
    public void SetOutputAmplitude(double amp) { Settings.OutputAmplitude = Math.Clamp(amp, 0.03, 0.45); SaveSettings(); }
    public void SetFitBands(int bands) { Settings.FitBands = bands; SaveSettings(); }
    public event Action? OutputSelectionChanged;
    private void OnOutputChanged() => OutputSelectionChanged?.Invoke();

    public MeasurementModeInfo CurrentMode() => Audio.DescribeMode(OutputDeviceId, InputDeviceId, ModeOverride);

    public void LoadTargets()
    {
        Targets = new List<TargetCurve>();
        string dir = Path.Combine(DataRoot, "targets");
        var details = new Dictionary<string, (string Group, string Summary, string FitFor, string Caution, string Rig)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string detailPath = Path.Combine(dir, "target_details.json");
            if (File.Exists(detailPath))
            {
                using var ddoc = JsonDocument.Parse(File.ReadAllText(detailPath));
                foreach (var p in ddoc.RootElement.EnumerateObject())
                {
                    string g = p.Value.TryGetProperty("group", out var ge) ? ge.GetString() ?? "参考" : "参考";
                    string s = p.Value.TryGetProperty("summary", out var se) ? se.GetString() ?? "" : "";
                    string f = p.Value.TryGetProperty("fitFor", out var fe) ? fe.GetString() ?? "" : "";
                    string c = p.Value.TryGetProperty("caution", out var ce) ? ce.GetString() ?? "" : "";
                    string rig = p.Value.TryGetProperty("rig", out var re) ? re.GetString() ?? "" : "";
                    details[p.Name] = (g, s, f, c, rig);
                }
            }
        }
        catch { /* 详情缺失不阻塞目标曲线加载 */ }
        void Add(string file, string id, string name, string url, string note)
        {
            string path = Path.Combine(dir, file);
            if (!File.Exists(path)) return;
            var warns = new List<string>();
            var pts = CalibrationParser.ParseTwoColumns(File.ReadAllText(path), warns, name);
            if (pts.Count < 10) return;
            details.TryGetValue(id, out var info);
            Targets.Add(new TargetCurve
            {
                Id = id, Name = name, Points = pts, Source = "AutoEq targets", SourceUrl = url, License = "MIT (AutoEq)",
                Rig = string.IsNullOrWhiteSpace(info.Rig) ? "IEC 60318-4 / 711 类" : info.Rig,
                Note = note, Group = string.IsNullOrWhiteSpace(info.Group) ? "参考" : info.Group,
                Summary = string.IsNullOrWhiteSpace(info.Summary) ? note : info.Summary,
                FitFor = string.IsNullOrWhiteSpace(info.FitFor) ? "想尝试这条参考取向、并愿意用实测确认是否适合自己的用户。" : info.FitFor,
                Caution = string.IsNullOrWhiteSpace(info.Caution) ? "参考曲线不是绝对真理；佩戴、人工耳耦合与个体偏好都会改变听感。" : info.Caution
            });
        }
        const string baseUrl = "https://github.com/jaakkopasanen/AutoEq/blob/master/targets/";
        Add("harman_in_ear_2019.csv", "harman-ie-2019", "Harman In-Ear 2019", baseUrl + "Harman%20in-ear%202019.csv", "711 类入耳目标参考；来源文件归一由软件在 1 kHz 重新校准。");
        Add("harman_in_ear_2019_no_bass.csv", "harman-ie-2019-nobass", "Harman In-Ear 2019（无低频增益）", baseUrl + "Harman%20in-ear%202019%20without%20bass.csv", "不含额外低频增益的变体。");
        Add("oratory1990_in_ear.csv", "oratory1990-ie", "oratory1990 In-Ear", baseUrl + "oratory1990%20in-ear.csv", "oratory1990 入耳目标参考。");
        Add("diffuse_field_gras_kemar.csv", "df-gras-kemar", "Diffuse Field · GRAS KEMAR", baseUrl + "Diffuse%20field%20GRAS%20KEMAR.csv", "711 族扩散场参考；是否作为正式默认目标仍待核对。");
        // 扩展离线参考库：AutoEq targets 官方快照（不同测量台/扩散场/头戴/入耳目标）；详情来自 target_details.json。
        try
        {
            string catalog = Path.Combine(dir, "autoeq_index.json");
            if (File.Exists(catalog))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(catalog));
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    string file = e.GetProperty("file").GetString() ?? "";
                    string id = e.GetProperty("id").GetString() ?? "";
                    string name = e.GetProperty("name").GetString() ?? "";
                    string url = e.TryGetProperty("sourceUrl", out var u) ? u.GetString() ?? "" : "";
                    string note = e.TryGetProperty("note", out var n) ? n.GetString() ?? "" : "";
                    if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name) || Targets.Any(t => t.Id == id)) continue;
                    Add(file, id, name, url, "AutoEq：" + note);
                }
            }
        }
        catch { /* 附加目标清单异常不应阻塞内置 4 条核心目标 */ }
        if (Targets.Count > 0 && string.IsNullOrEmpty(TargetId)) TargetId = Targets[0].Id;
    }
    public void LoadCalibration(string? path = null, bool? invert = null)
    {
        string? use = path;
        if (string.IsNullOrWhiteSpace(use)) use = Settings.CalibrationPath;
        if (string.IsNullOrWhiteSpace(use) || !File.Exists(use))
        {
            string fallback = Path.Combine(DataRoot, "calibration", "26121302.txt");
            if (File.Exists(fallback)) use = fallback;
        }
        if (string.IsNullOrWhiteSpace(use) || !File.Exists(use)) { Calibration = null; CalibrationWarnings = new() { "未找到校准文件。" }; Settings.CalibrationPath = null; CalibrationChanged?.Invoke(); return; }
        // 校准文件是 ARTA/REW 兼容的麦克风/人工耳实际响应，导入后由软件扣除；不再需要用户选择方向。
        bool inv = true;
        var res = CalibrationParser.ParseFile(use, inv);
        if (!res.Success || res.Profile == null) { CalibrationWarnings = res.Warnings; CalibrationChanged?.Invoke(); return; }
        Calibration = res.Profile; CalibrationWarnings = res.Warnings; Settings.CalibrationPath = use; Settings.CalibrationInvert = inv; SaveSettings();
        RecomputeMeasuredCalibration();
        CalibrationChanged?.Invoke();
    }

    public void ClearCalibration()
    {
        Calibration = null;
        CalibrationWarnings = new();
        Settings.CalibrationPath = null;
        SaveSettings();
        RecomputeMeasuredCalibration();
        CalibrationChanged?.Invoke();
    }

    /// <summary>兼容旧调用；校准方向现固定采用 ARTA/REW 标准（测量值 − 校准文件第二列）。</summary>
    public void SetCalibrationInvert(bool _ = true)
    {
        Settings.CalibrationInvert = true;
        if (Calibration != null) { Calibration.Invert = true; Calibration.Notes = "标准扣除法：测量值 − 校准文件第二列。"; }
        SaveSettings(); RecomputeMeasuredCalibration(); CalibrationChanged?.Invoke(); AutoSave();
    }

    public void RecomputeMeasuredCalibration()
    {
        foreach (var m in new[] { Left, Right })
        {
            if (m == null) continue;
            m.RawCalibrated = CalibrationCurve.Apply(m.RawUncalibrated, Calibration);
            m.SmoothCalibrated = FrequencyCurve.SmoothFractionalOctave(m.RawCalibrated, 24);
            m.CalibrationName = Calibration?.Name ?? "未校准";
            m.Warnings.RemoveAll(w => w.StartsWith("质量：未加载人工耳校准", StringComparison.Ordinal));
            if (Calibration == null) m.Warnings.Add("质量：未加载人工耳校准，仅可作探索曲线。");
        }
        MeasurementsChanged?.Invoke();
    }

    public void SetMeasurement(MeasurementResult result)
    {
        if (string.Equals(result.CalibrationName, Calibration?.Name ?? "未校准") == false || Calibration != null) RecomputeFor(result);
        if (result.Side == ChannelSide.Left) { Left = result; LeftHistory.Add(result); if (LeftHistory.Count > 8) LeftHistory.RemoveRange(0, LeftHistory.Count - 8); }
        else { Right = result; RightHistory.Add(result); if (RightHistory.Count > 8) RightHistory.RemoveRange(0, RightHistory.Count - 8); }
        MeasurementsChanged?.Invoke(); AutoSave();
    }

    private void RecomputeFor(MeasurementResult m)
    {
        m.RawCalibrated = CalibrationCurve.Apply(m.RawUncalibrated, Calibration);
        m.SmoothCalibrated = FrequencyCurve.SmoothFractionalOctave(m.RawCalibrated, 24);
        m.CalibrationName = Calibration?.Name ?? "未校准";
    }

    public List<CurvePoint>? GetAveragedCurve()
    {
        var curves = new List<List<CurvePoint>>();
        if (Left?.SmoothCalibrated.Count > 0) curves.Add(FrequencyCurve.SmoothFractionalOctave(Left.SmoothCalibrated, 24));
        if (Right?.SmoothCalibrated.Count > 0) curves.Add(FrequencyCurve.SmoothFractionalOctave(Right.SmoothCalibrated, 24));
        if (curves.Count == 0) return null;
        var grid = FrequencyCurve.CreateLogGrid();
        var res = new List<CurvePoint>(grid.Length);
        for (int i = 0; i < grid.Length; i++)
        {
            double v = 0; foreach (var c in curves) v += FrequencyCurve.InterpolateLog(c, grid[i]);
            res.Add(new CurvePoint(grid[i], v / curves.Count));
        }
        return res;
    }

    public void SetActiveTarget(string? id)
    {
        if (string.IsNullOrEmpty(id) || Targets.All(t => t.Id != id)) return;
        if (TargetId == id) return;
        PushUndoSnapshot();
        TargetId = id; Verification = null;
        AutoSyncActiveSlot();
        AutoSave();
    }

    public void SetToneSliderGains(IReadOnlyDictionary<string, double>? gains, bool pushUndo = false, bool autoSave = true)
    {
        if (pushUndo) PushUndoSnapshot();
        ToneSliderGains = ToneSliderLibrary.NormalizeValues(gains);
        if (autoSave)
        {
            AutoSyncActiveSlot();
            AutoSave();
        }
    }

    public void SetEq(IReadOnlyList<EqBand> bands, double preampDb, string source, bool autoPreamp = false, bool autoSave = true, bool pushUndo = true)
    {
        if (pushUndo) PushUndoSnapshot();
        CurrentBands = bands.Take(20).Select(b => b.Clone()).ToList();
        LeftBands = new List<EqBand>();
        RightBands = new List<EqBand>();
        StereoMatchEnabled = false;
        CurrentPreampDb = autoPreamp ? EqMath.ComputeSafePreampDb(CurrentBands.Where(b => b.Enabled).ToList(), 48000) : preampDb;
        CurrentEqSource = source;
        Verification = null;
        SyncAudioEnginesEq();
        EqChanged?.Invoke();
        if (autoSave)
        {
            AutoSyncActiveSlot();
            AutoSave();
        }
    }

    /// <summary>设置左右独立通道修正 EQ（P1 双耳一致性匹配）。</summary>
    public void SetStereoMatchedEq(
        IReadOnlyList<EqBand> sharedBands,
        IReadOnlyList<EqBand> leftBands,
        IReadOnlyList<EqBand> rightBands,
        double preampDb,
        double recommendedBalanceDb,
        string source,
        bool autoSave = true)
    {
        PushUndoSnapshot();
        CurrentBands = sharedBands.Take(20).Select(b => b.Clone()).ToList();
        LeftBands = leftBands.Take(20).Select(b => b.Clone()).ToList();
        RightBands = rightBands.Take(20).Select(b => b.Clone()).ToList();
        StereoMatchEnabled = LeftBands.Count > 0 && RightBands.Count > 0;
        ChannelBalanceDb = Math.Clamp(recommendedBalanceDb, -4, 4);
        CurrentPreampDb = preampDb;
        CurrentEqSource = source;
        Verification = null;
        SyncAudioEnginesEq();
        EqChanged?.Invoke();
        if (autoSave)
        {
            AutoSyncActiveSlot();
            AutoSave();
        }
    }

    public void ClearStereoMatch()
    {
        if (!StereoMatchEnabled && Math.Abs(ChannelBalanceDb) < 1e-6) return;
        PushUndoSnapshot();
        StereoMatchEnabled = false;
        LeftBands = new List<EqBand>();
        RightBands = new List<EqBand>();
        ChannelBalanceDb = 0;
        SyncAudioEnginesEq();
        EqChanged?.Invoke();
        AutoSyncActiveSlot();
        AutoSave();
    }

    public void ClearEq()
    {
        PushUndoSnapshot();
        ToneSliderGains.Clear();
        SetEq(new List<EqBand>(), 0, "未调音", false, true, pushUndo: false);
    }

    public double ComputeActiveLoudnessMatchTrimDb()
    {
        if (!Settings.LoudnessMatchAbcd) return 0;
        var saved = AbcdSlots.Where(s => s.IsSaved).ToList();
        if (saved.Count < 2) return 0;
        var grid = FrequencyCurve.CreateLogGrid(120, 100, 8000);
        static double SlotMidLevelDb(IReadOnlyList<EqBand> bands, double preamp, double[] g)
        {
            var en = bands.Where(b => b.Enabled).ToList();
            double avg = en.Count == 0 ? 0 : EqMath.EvaluateDbFull(en, g, 48000).Average();
            var full = FrequencyCurve.CreateLogGrid(160, 20, 20000);
            double peak = preamp + (en.Count == 0 ? 0 : EqMath.EvaluateDbFull(en, full, 48000).Max());
            double trim = Math.Min(0.0, -0.5 - Math.Max(peak, preamp + avg));
            return preamp + avg + trim;
        }
        double minMid = saved.Min(s => SlotMidLevelDb(s.Bands, s.PreampDb, grid));
        double curMid = SlotMidLevelDb(CurrentBands, CurrentPreampDb, grid);
        return Math.Clamp(minMid - curMid, -15, 0);
    }

    public void SyncAudioEnginesEq()
    {
        var lb = StereoMatchEnabled && LeftBands.Count > 0 ? LeftBands : null;
        var rb = StereoMatchEnabled && RightBands.Count > 0 ? RightBands : null;
        double totalBal = Math.Clamp(Settings.BridgeBalanceDb + ChannelBalanceDb, -6, 6);
        double matchDb = ComputeActiveLoudnessMatchTrimDb();
        Player.UpdateEq(CurrentBands, CurrentPreampDb, SavedVersion?.Bands, SavedVersion?.PreampDb ?? 0, lb, rb, totalBal, matchDb);
        Bridge.UpdateEq(CurrentBands, CurrentPreampDb, lb, rb);
        Bridge.UpdateDspControls(Settings.BridgeMasterGainDb, totalBal, Settings.BridgeLimiterEnabled, matchDb);
    }

    public void PushUndoSnapshot()
    {
        if (_suppressAutoSync) return;
        var snap = CaptureEditSnapshot();
        if (_undoStack.Count > 0 && SnapshotsEqual(_undoStack[^1], snap)) return;
        _undoStack.Add(snap);
        if (_undoStack.Count > MaxUndoSteps) _undoStack.RemoveAt(0);
        _redoStack.Clear();
        UndoRedoChanged?.Invoke();
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;
        var cur = CaptureEditSnapshot();
        var prev = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _redoStack.Add(cur);
        RestoreEditSnapshot(prev);
        UndoRedoChanged?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;
        var cur = CaptureEditSnapshot();
        var next = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        _undoStack.Add(cur);
        RestoreEditSnapshot(next);
        UndoRedoChanged?.Invoke();
        return true;
    }

    private EditSnapshot CaptureEditSnapshot() => new(
        TargetId,
        CurrentBands.Select(b => b.Clone()).ToList(),
        LeftBands.Select(b => b.Clone()).ToList(),
        RightBands.Select(b => b.Clone()).ToList(),
        StereoMatchEnabled,
        ChannelBalanceDb,
        CurrentPreampDb,
        CurrentEqSource,
        new Dictionary<string, double>(ToneSliderGains, StringComparer.OrdinalIgnoreCase));

    private void RestoreEditSnapshot(EditSnapshot s)
    {
        _suppressAutoSync = true;
        try
        {
            if (Targets.Any(t => t.Id == s.TargetId)) TargetId = s.TargetId;
            CurrentBands = s.Bands.Select(b => b.Clone()).ToList();
            LeftBands = s.LeftBands.Select(b => b.Clone()).ToList();
            RightBands = s.RightBands.Select(b => b.Clone()).ToList();
            StereoMatchEnabled = s.StereoMatchEnabled;
            ChannelBalanceDb = s.ChannelBalanceDb;
            CurrentPreampDb = s.PreampDb;
            CurrentEqSource = s.EqSource;
            ToneSliderGains = new Dictionary<string, double>(s.ToneSliderGains, StringComparer.OrdinalIgnoreCase);
            Verification = null;
            SyncAudioEnginesEq();
        }
        finally { _suppressAutoSync = false; }
        AutoSyncActiveSlot();
        EqChanged?.Invoke();
        AutoSave();
    }

    private static bool SnapshotsEqual(EditSnapshot a, EditSnapshot b)
    {
        if (a.TargetId != b.TargetId || a.StereoMatchEnabled != b.StereoMatchEnabled || Math.Abs(a.ChannelBalanceDb - b.ChannelBalanceDb) > 1e-6) return false;
        if (Math.Abs(a.PreampDb - b.PreampDb) > 1e-6 || a.EqSource != b.EqSource) return false;
        if (a.Bands.Count != b.Bands.Count || a.ToneSliderGains.Count != b.ToneSliderGains.Count) return false;
        for (int i = 0; i < a.Bands.Count; i++)
            if (a.Bands[i].Type != b.Bands[i].Type || Math.Abs(a.Bands[i].Frequency - b.Bands[i].Frequency) > 1e-6 ||
                Math.Abs(a.Bands[i].GainDb - b.Bands[i].GainDb) > 1e-6 || Math.Abs(a.Bands[i].Q - b.Bands[i].Q) > 1e-6 || a.Bands[i].Enabled != b.Bands[i].Enabled) return false;
        foreach (var kv in a.ToneSliderGains)
            if (!b.ToneSliderGains.TryGetValue(kv.Key, out var v) || Math.Abs(v - kv.Value) > 1e-6) return false;
        return true;
    }

    public SavedEqVersion SaveVersion(string? name = null)
    {
        int n = SavedVersion == null ? 1 : (SavedVersion.Name.StartsWith("v") ? 1 : 1);
        var ver = new SavedEqVersion
        {
            Name = string.IsNullOrWhiteSpace(name) ? $"基准 v{++savedCounter}" : name!.Trim(),
            Bands = CurrentBands.Select(b => b.Clone()).ToList(), PreampDb = CurrentPreampDb, Source = CurrentEqSource, CreatedAt = DateTimeOffset.Now
        };
        SavedVersion = ver; savedCounter = Math.Max(savedCounter, 1);
        Player.UpdateEq(CurrentBands, CurrentPreampDb, SavedVersion.Bands, SavedVersion.PreampDb);
        SavedVersionChanged?.Invoke(); EqChanged?.Invoke(); AutoSave();
        return ver;
    }
    private static int savedCounter = 0;

    public void SetEqEnabled(bool enabled) => Player.SetEqEnabled(enabled);
    public void UseReference(bool useRef) => Player.SetUsingReference(useRef);

    public async Task<OpraDatabase> EnsureOpraAsync()
    {
        if (Opra != null) return Opra;
        string path = Path.Combine(DataRoot, "opra_database.jsonl");
        var db = await Task.Run(() => OpraDatabase.LoadJsonl(path));
        Opra = db; return db;
    }

    private void LoadSettings()
    {
        try
        {
            string path = Path.Combine(LocalRoot, "settings.json");
            if (File.Exists(path)) Settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOpts) ?? new AppSettings();
            // 旧默认 10 段迁移为 20 段（用户显式选的 5 段保留）；与 RLP 20 槽对齐。
            if (Settings.FitBands is not (5 or 20)) Settings.FitBands = 20;
            // 虚拟声卡默认改为稳定共享输出；旧版默认/保存的独占偏好一次性迁移。
            if (Settings.AudioOutputPolicyVersion < 2)
            {
                Settings.BridgePreferExclusive = false;
                Settings.AudioOutputPolicyVersion = 2;
                SaveSettings();
            }
        }
        catch { Settings = new AppSettings(); }
    }

    public void SaveSettings()
    {
        try { File.WriteAllText(Path.Combine(LocalRoot, "settings.json"), JsonSerializer.Serialize(Settings, JsonOpts)); } catch { }
    }

    public ProjectFile BuildProject() => new()
    {
        SchemaVersion = 2,
        ProjectName = ProjectName, HeadphoneName = HeadphoneName, TargetId = TargetId,
        CurrentBands = CurrentBands.Select(b => b.Clone()).ToList(),
        LeftBands = LeftBands.Select(b => b.Clone()).ToList(),
        RightBands = RightBands.Select(b => b.Clone()).ToList(),
        StereoMatchEnabled = StereoMatchEnabled,
        ChannelBalanceDb = ChannelBalanceDb,
        CurrentPreampDb = CurrentPreampDb, CurrentEqSource = CurrentEqSource,
        ToneSliderGains = new Dictionary<string, double>(ToneSliderGains, StringComparer.OrdinalIgnoreCase),
        SavedVersion = SavedVersion, Left = Left, Right = Right, CalibrationInvert = true, Verification = Verification,
        AbcdSlots = AbcdSlots, ActiveAbcdSlot = ActiveAbcdSlot,
        LeftHistory = LeftHistory, RightHistory = RightHistory
    };

    public void AutoSave()
    {
        try
        {
            string path = Path.Combine(LocalRoot, "last_project.json");
            File.WriteAllText(path, JsonSerializer.Serialize(BuildProject(), JsonOpts));
        }
        catch { }
    }

    private void LoadLastProject()
    {
        string path = Path.Combine(LocalRoot, "last_project.json");
        if (File.Exists(path)) { try { ApplyProject(JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), JsonOpts)); } catch { } }
    }

    public void SaveSpeakerSession()
    {
        try
        {
            string path = Path.Combine(LocalRoot, "speaker_last_project.json");
            File.WriteAllText(path, JsonSerializer.Serialize(Speaker, JsonOpts));
        }
        catch { }
    }

    private void LoadSpeakerSession()
    {
        try
        {
            string path = Path.Combine(LocalRoot, "speaker_last_project.json");
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<SpeakerSessionData>(File.ReadAllText(path), JsonOpts);
                if (loaded != null) Speaker = loaded;
            }
        }
        catch { }
    }

    public void SaveProjectTo(string path)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(BuildProject(), JsonOpts));
        StatusMessage = "项目已保存：" + path;
    }

    public void LoadProjectFrom(string path)
    {
        var pf = JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), JsonOpts);
        if (pf == null) throw new InvalidDataException("项目文件为空或格式错误。");
        ApplyProject(pf);
        StatusMessage = "项目已载入：" + Path.GetFileName(path);
    }

    private void ApplyProject(ProjectFile? pf)
    {
        if (pf == null) return;
        ProjectName = pf.ProjectName ?? "未命名项目"; HeadphoneName = pf.HeadphoneName ?? "我的耳机";
        TargetId = Targets.Any(t => t.Id == pf.TargetId) ? pf.TargetId : TargetId;
        // v1 工程的 EQ 基于旧版“+ 叠加”拟合；现在改用 ARTA/REW 标准扣除，旧 EQ/基准不再沿用，测量曲线会按标准重算。
        bool legacy = pf.SchemaVersion < 2;
        CurrentBands = legacy ? new() : (pf.CurrentBands?.Take(20).Select(b => b.Clone()).ToList() ?? new());
        LeftBands = legacy ? new() : (pf.LeftBands?.Take(20).Select(b => b.Clone()).ToList() ?? new());
        RightBands = legacy ? new() : (pf.RightBands?.Take(20).Select(b => b.Clone()).ToList() ?? new());
        StereoMatchEnabled = !legacy && pf.StereoMatchEnabled && LeftBands.Count > 0 && RightBands.Count > 0;
        ChannelBalanceDb = legacy ? 0 : pf.ChannelBalanceDb;
        CurrentPreampDb = legacy ? 0 : pf.CurrentPreampDb; CurrentEqSource = legacy ? "待重新自动调音" : (pf.CurrentEqSource ?? "未调音");
        ToneSliderGains = legacy ? new() : ToneSliderLibrary.NormalizeValues(pf.ToneSliderGains ?? pf.Verification?.ToneSliderGains);
        SavedVersion = legacy ? null : pf.SavedVersion;
        Verification = legacy ? null : pf.Verification;
        AbcdSlots = legacy || pf.AbcdSlots == null ? new List<AbcdSlot>() : pf.AbcdSlots.Take(4).ToList();
        LeftHistory = pf.LeftHistory ?? new List<MeasurementResult>(); RightHistory = pf.RightHistory ?? new List<MeasurementResult>();
        ActiveAbcdSlot = legacy ? 0 : Math.Clamp(pf.ActiveAbcdSlot < 0 ? 0 : pf.ActiveAbcdSlot, 0, 3);
        EnsureAbcdSlots();
        Left = pf.Left; Right = pf.Right;
        if (Left != null) Left.Side = ChannelSide.Left; if (Right != null) Right.Side = ChannelSide.Right;
        Settings.CalibrationInvert = true;
        if (Calibration == null || !Calibration.Invert) LoadCalibration(Settings.CalibrationPath, true); else RecomputeMeasuredCalibration();
        SyncAudioEnginesEq();
        MeasurementsChanged?.Invoke(); SavedVersionChanged?.Invoke(); EqChanged?.Invoke();
    }

    /// <summary>清空一次向导流程的左右耳、EQ 与基准，准备重新开始（保留项目名/耳机名）。</summary>
    /// <summary>把一次未成功启动前保存的工程快照恢复回来（含测量、当前 EQ、对比版本与目标），并持久化。</summary>
    public void RestoreProjectSnapshot(ProjectFile snapshot)
    {
        ApplyProject(snapshot);
        AutoSave();
    }

    public void ResetGuidedRun()
    {
        Left = null; Right = null; LeftHistory.Clear(); RightHistory.Clear(); SavedVersion = null; Verification = null;
        CurrentBands = new(); LeftBands = new(); RightBands = new(); StereoMatchEnabled = false; ChannelBalanceDb = 0;
        CurrentPreampDb = 0; CurrentEqSource = "未调音"; ToneSliderGains.Clear();
        SyncAudioEnginesEq();
        MeasurementsChanged?.Invoke(); SavedVersionChanged?.Invoke(); EqChanged?.Invoke(); AutoSave();
    }

    /// <summary>新建项目：保留当前目标，清空测量、EQ、校验、历史和 ABCD 槽，并采用用户输入的项目名。</summary>
    public void NewProject(string? name = null)
    {
        ProjectName = string.IsNullOrWhiteSpace(name) ? "未命名项目" : name!.Trim();
        HeadphoneName = "我的耳机";
        _undoStack.Clear(); _redoStack.Clear();
        ResetGuidedRun();
        AbcdSlots = new List<AbcdSlot>(); EnsureAbcdSlots(); ActiveAbcdSlot = 0;
        AbcdChanged?.Invoke(); UndoRedoChanged?.Invoke(); AutoSave();
    }

    private void EnsureAbcdSlots()
    {
        if (AbcdSlots.Count > 4) AbcdSlots = AbcdSlots.Take(4).ToList();
        while (AbcdSlots.Count < 4)
            AbcdSlots.Add(new AbcdSlot { Name = ((char)('A' + AbcdSlots.Count)).ToString() });
        for (int i = 0; i < 4; i++)
            if (string.IsNullOrWhiteSpace(AbcdSlots[i].Name)) AbcdSlots[i].Name = ((char)('A' + i)).ToString();
    }

    public static string SlotLetter(int index) => ((char)('A' + Math.Clamp(index, 0, 3))).ToString();

    public string CalibrationFingerprint()
    {
        try
        {
            string? p = Settings.CalibrationPath;
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)));
        }
        catch { }
        return Calibration?.Name ?? "";
    }

    /// <summary>即时自动保存当前工作区修改到正在使用的 ABCD 槽（有有效 EQ / 听感调整 / 实测时自动写回）。</summary>
    public void AutoSyncActiveSlot()
    {
        if (_suppressAutoSync) return;
        EnsureAbcdSlots();
        if (ActiveAbcdSlot < 0 || ActiveAbcdSlot > 3) ActiveAbcdSlot = 0;
        bool hasContent = CurrentBands.Count > 0 || ToneSliderGains.Count > 0 || Left != null || Right != null;
        if (!hasContent && !AbcdSlots[ActiveAbcdSlot].IsSaved) return;
        WriteSlotCore(ActiveAbcdSlot, preserveCustomName: true);
        AbcdChanged?.Invoke();
    }

    private void WriteSlotCore(int index, string? name = null, bool preserveCustomName = false)
    {
        var slot = AbcdSlots[index];
        bool hadCustomName = preserveCustomName && slot.IsSaved && !string.IsNullOrWhiteSpace(slot.Name) && slot.Name != SlotLetter(index) && slot.Name != slot.TargetName;
        slot.IsSaved = true;
        if (!string.IsNullOrWhiteSpace(name)) slot.Name = name!.Trim();
        else if (!hadCustomName) slot.Name = ActiveTarget?.Name ?? $"{SlotLetter(index)} 方案";
        slot.TargetId = TargetId; slot.TargetName = ActiveTarget?.Name ?? "";
        slot.Bands = CurrentBands.Where(b => b.Enabled).Take(20).Select(b => b.Clone()).ToList();
        slot.LeftBands = LeftBands.Where(b => b.Enabled).Take(20).Select(b => b.Clone()).ToList();
        slot.RightBands = RightBands.Where(b => b.Enabled).Take(20).Select(b => b.Clone()).ToList();
        slot.StereoMatchEnabled = StereoMatchEnabled;
        slot.ChannelBalanceDb = ChannelBalanceDb;
        slot.PreampDb = CurrentPreampDb; slot.Source = CurrentEqSource; slot.Verification = Verification;
        slot.ToneSliderGains = new Dictionary<string, double>(ToneSliderGains, StringComparer.OrdinalIgnoreCase);
        slot.Left = Left; slot.Right = Right;
        slot.CalibrationName = Calibration?.Name ?? "未校准"; slot.CalibrationSha256 = CalibrationFingerprint();
        slot.OutputDeviceName = RenderDevices.FirstOrDefault(d => d.Id == OutputDeviceId)?.Name ?? "";
        slot.InputDeviceName = CaptureDevices.FirstOrDefault(d => d.Id == InputDeviceId)?.Name ?? "";
        slot.SavedAt = DateTimeOffset.Now;
    }

    public bool SaveAbcdSlot(int index, string? name = null)
    {
        if (index < 0 || index > 3) return false;
        EnsureAbcdSlots();
        WriteSlotCore(index, name, preserveCustomName: name == null);
        ActiveAbcdSlot = index;
        AbcdChanged?.Invoke(); AutoSave();
        return true;
    }

    public bool CopyCurrentToSlot(int targetIndex)
    {
        if (targetIndex < 0 || targetIndex > 3) return false;
        EnsureAbcdSlots();
        WriteSlotCore(targetIndex, preserveCustomName: false);
        ActiveAbcdSlot = targetIndex;
        AbcdChanged?.Invoke(); AutoSave();
        return true;
    }

    public bool RenameAbcdSlot(int index, string newName)
    {
        if (index < 0 || index > 3 || string.IsNullOrWhiteSpace(newName)) return false;
        EnsureAbcdSlots();
        AbcdSlots[index].Name = newName.Trim();
        AbcdChanged?.Invoke(); AutoSave();
        return true;
    }

    public bool LoadAbcdSlot(int index)
    {
        if (index < 0 || index > 3) return false;
        EnsureAbcdSlots();
        var slot = AbcdSlots[index];
        if (!slot.IsSaved) return false;
        _suppressAutoSync = true;
        try
        {
            if (Targets.Any(t => t.Id == slot.TargetId)) TargetId = slot.TargetId;
            CurrentBands = slot.Bands.Take(20).Select(b => b.Clone()).ToList();
            LeftBands = slot.LeftBands?.Take(20).Select(b => b.Clone()).ToList() ?? new List<EqBand>();
            RightBands = slot.RightBands?.Take(20).Select(b => b.Clone()).ToList() ?? new List<EqBand>();
            StereoMatchEnabled = slot.StereoMatchEnabled && LeftBands.Count > 0 && RightBands.Count > 0;
            ChannelBalanceDb = slot.ChannelBalanceDb;
            CurrentPreampDb = slot.PreampDb; CurrentEqSource = slot.Source; Verification = slot.Verification;
            ToneSliderGains = ToneSliderLibrary.NormalizeValues(slot.ToneSliderGains ?? slot.Verification?.ToneSliderGains);
            Left = slot.Left; Right = slot.Right;
            ActiveAbcdSlot = index;
            ActiveSpeakerBridgeSlot = -1;
            // 等响度 ABCD 切换：在开启等响匹配时计算该方案在 100–8kHz 的响度偏移并抵消到试听增益中
            SyncAudioEnginesEq();
        }
        finally { _suppressAutoSync = false; }
        EqChanged?.Invoke(); MeasurementsChanged?.Invoke(); AbcdChanged?.Invoke(); AutoSave();
        return true;
    }

    /// <summary>将音响工作台的指定 A/B/C/D 预设直接热切至虚拟声卡实时生效（不覆盖任何耳机预设槽）。</summary>
    public bool LoadSpeakerAbcdSlotToBridge(int index)
    {
        if (index < 0 || index >= Speaker.AbcdSlots.Count) return false;
        var slot = Speaker.AbcdSlots[index];
        if (!slot.HasData || (slot.ChannelEqs.Count == 0 && slot.ToneSliderGains.Count == 0)) return false;

        List<EqBand> flBands, frBands;
        if (slot.ChannelEqs.TryGetValue("FL", out var eqFl) && eqFl.Count > 0)
        {
            flBands = eqFl.Select(b => b.Clone()).ToList();
            frBands = slot.ChannelEqs.TryGetValue("FR", out var eqFr) && eqFr.Count > 0
                ? eqFr.Select(b => b.Clone()).ToList()
                : eqFl.Select(b => b.Clone()).ToList();
            var toneBands = ToneSliderLibrary.ToDirectEqBands(slot.ToneSliderGains, 12);
            flBands.AddRange(toneBands);
            frBands.AddRange(toneBands);
        }
        else
        {
            var toneBands = ToneSliderLibrary.ToDirectEqBands(slot.ToneSliderGains, 16);
            flBands = toneBands;
            frBands = toneBands.Select(b => b.Clone()).ToList();
        }
        if (flBands.Count == 0) return false;

        double pre = Math.Min(EqMath.ComputeSafePreampDb(flBands, 48000), EqMath.ComputeSafePreampDb(frBands, 48000));
        string layoutId = Speaker.Room.LayoutId;
        Speaker.ActiveAbcdIndex = index;
        ActiveSpeakerBridgeSlot = index;
        SetStereoMatchedEq(flBands, flBands, frBands, pre, 0, $"音响 · {layoutId} · {slot.Name}", autoSave: false);
        SaveSpeakerSession();
        return true;
    }

    public void ClearAbcdSlot(int index)
    {
        if (index < 0 || index > 3) return;
        EnsureAbcdSlots();
        AbcdSlots[index] = new AbcdSlot { Name = SlotLetter(index) };
        if (ActiveAbcdSlot == index)
        {
            int nextSaved = Enumerable.Range(0, 4).FirstOrDefault(i => AbcdSlots[i].IsSaved, 0);
            ActiveAbcdSlot = nextSaved;
        }
        AbcdChanged?.Invoke(); AutoSave();
    }

    public bool IsActiveSlotDirty() => false;

    private void OnBridgeEqChanged() => SyncAudioEnginesEq();

    // ---------------- P0.3 & P2：RLA 虚拟声卡接管与热插拔监听 ----------------

    public enum VirtualSoundCardRoute { UsbIp, KernelDriver }

    public static bool IsRlaUsbAudio(AudioDeviceInfo? d) =>
        d != null && (d.Name.Contains("RLA AUDIO USB", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("RLE AUDIO USB", StringComparison.OrdinalIgnoreCase));

    public static bool IsVirtualSoundCard(AudioDeviceInfo? d) =>
        d != null && (d.Name.Contains("RLA 虚拟声卡", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("RLA AUDIO", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("RLE 虚拟声卡", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("RLE AUDIO", StringComparison.OrdinalIgnoreCase));

    public static bool IsLegacyKernelVirtualAudio(AudioDeviceInfo? d) =>
        d != null && !IsRlaUsbAudio(d) && IsVirtualSoundCard(d);

    public static VirtualSoundCardRoute ParseVirtualRoute(string? value) =>
        string.Equals(value, "kernel", StringComparison.OrdinalIgnoreCase) ? VirtualSoundCardRoute.KernelDriver : VirtualSoundCardRoute.UsbIp;

    public VirtualSoundCardRoute SelectedVirtualRoute => ParseVirtualRoute(Settings.VirtualSoundCardRoute);

    // Explicit user choice: USB/IP exposes only a playback endpoint (captured by RLA loopback);
    // the legacy self-signed kernel route uses its paired capture endpoint.
    public AudioDeviceInfo? FindVirtualCaptureDevice(VirtualSoundCardRoute? route = null)
    {
        var selected = route ?? SelectedVirtualRoute;
        return selected == VirtualSoundCardRoute.KernelDriver ? CaptureDevices.FirstOrDefault(IsLegacyKernelVirtualAudio) : null;
    }

    public AudioDeviceInfo? FindVirtualRenderDevice(VirtualSoundCardRoute? route = null)
    {
        var selected = route ?? SelectedVirtualRoute;
        return selected == VirtualSoundCardRoute.KernelDriver
            ? RenderDevices.FirstOrDefault(IsLegacyKernelVirtualAudio)
            : RenderDevices.FirstOrDefault(IsRlaUsbAudio);
    }

    public bool HasVirtualSoundCardEndpoints(VirtualSoundCardRoute? route = null)
    {
        var selected = route ?? SelectedVirtualRoute;
        return FindVirtualRenderDevice(selected) != null && (selected == VirtualSoundCardRoute.UsbIp || FindVirtualCaptureDevice(selected) != null);
    }

    public async Task<(bool Ok, string? Warning)> StartVirtualSoundCardAsync(string? targetOutputId = null, CancellationToken ct = default)
    {
        RefreshDevicesInternal();
        var route = SelectedVirtualRoute;
        var cap = FindVirtualCaptureDevice(route);
        var ren = FindVirtualRenderDevice(route);
        if (ren == null)
            throw new InvalidOperationException(route == VirtualSoundCardRoute.UsbIp
                ? "未检测到 RLA AUDIO USB 播放端点，请先点击「启动并接管 Windows 声音」自动挂载。"
                : "未检测到内核虚拟声卡播放端点，请确认旧内核驱动已安装并开启测试签名。");
        if (route == VirtualSoundCardRoute.KernelDriver && cap == null)
            throw new InvalidOperationException("未检测到内核虚拟声卡采集端点，请确认旧内核驱动工作正常。");
        string outId = targetOutputId ?? Settings.RlaAudioOutputId;
        if (string.IsNullOrEmpty(outId) || RenderDevices.All(d => d.Id == outId && IsVirtualSoundCard(d)) || RenderDevices.All(d => d.Id != outId))
            outId = RenderDevices.FirstOrDefault(d => !IsVirtualSoundCard(d) && d.Id == OutputDeviceId)?.Id
                    ?? RenderDevices.FirstOrDefault(d => !IsVirtualSoundCard(d))?.Id ?? "";
        if (string.IsNullOrEmpty(outId)) throw new InvalidOperationException("没有可用的真实耳机输出设备。");
        Settings.RlaAudioOutputId = outId;
        SaveSettings();

        Bridge.PreferExclusive = Settings.BridgePreferExclusive;
        Bridge.LatencyMs = Settings.BridgeLatencyMs;
        SyncAudioEnginesEq();
        Player.Stop();

        string? warning = null;
        if (Settings.AutoTakeoverWindowsDefault && ren != null)
        {
            string? curDef = WindowsAudioPolicy.GetDefaultRenderDeviceId();
            var curDev = RenderDevices.FirstOrDefault(d => d.Id == curDef);
            if (!string.IsNullOrEmpty(curDef) && !IsVirtualSoundCard(curDev))
            {
                Settings.PreviousDefaultRenderId = curDef;
                SaveSettings();
            }
            if (!string.Equals(curDef, ren.Id, StringComparison.OrdinalIgnoreCase))
            {
                if (WindowsAudioPolicy.TrySetDefaultRenderDevice(ren.Id, out string? err))
                    _weSwitchedWindowsDefault = true;
                else
                    warning = err;
            }
        }
        if (route == VirtualSoundCardRoute.UsbIp)
        {
            // USB/IP playback-only cable: capture the normal Windows playback endpoint.
            await Bridge.StartAsync(ren!.Id, outId, ct, captureFromInputEndpoint: false);
        }
        else
        {
            // Legacy test-signed paired kernel cable: capture its paired recording endpoint.
            await Bridge.StartAsync(cap!.Id, outId, ct, captureFromInputEndpoint: true);
        }
        return (true, warning);
    }

    public string? StopVirtualSoundCard(bool restoreDefault = true)
    {
        Bridge.Stop();
        string? restoreWarning = null;
        if (restoreDefault)
        {
            RefreshDevicesInternal();
            string curDef = WindowsAudioPolicy.GetDefaultRenderDeviceId() ?? "";
            var curDev = RenderDevices.FirstOrDefault(d => d.Id == curDef);
            // A newly attached USB audio device may become the Windows default before
            // Start runs. Stop must still return the user to a physical DAC in that case.
            if (_weSwitchedWindowsDefault || !string.IsNullOrEmpty(Settings.PreviousDefaultRenderId) || IsVirtualSoundCard(curDev))
            {
                string prevId = Settings.PreviousDefaultRenderId;
                var target = !string.IsNullOrEmpty(prevId) ? RenderDevices.FirstOrDefault(d => d.Id == prevId && !IsVirtualSoundCard(d)) : null;
                target ??= RenderDevices.FirstOrDefault(d => !IsVirtualSoundCard(d) && (d.Id == Settings.RlaAudioOutputId || d.Id == OutputDeviceId));
                target ??= RenderDevices.FirstOrDefault(d => !IsVirtualSoundCard(d));
                bool restored = true;
                if (target != null && !string.Equals(target.Id, curDef, StringComparison.OrdinalIgnoreCase))
                    restored = WindowsAudioPolicy.TrySetDefaultRenderDevice(target.Id, out restoreWarning);
                _weSwitchedWindowsDefault = false;
                if (restored)
                {
                    Settings.PreviousDefaultRenderId = "";
                    SaveSettings();
                }
            }
        }
        return restoreWarning;
    }

    private void ScheduleDeviceRefresh(string? removedId = null)
    {
        _watcherDebounce?.Cancel();
        _watcherDebounce?.Dispose();
        var cts = new CancellationTokenSource();
        _watcherDebounce = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(380, cts.Token);
                var prevRenders = RenderDevices.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                RefreshDevices();
                var st = Bridge.GetStatus();
                if (st.IsRunning && !string.IsNullOrEmpty(removedId) && string.Equals(removedId, Settings.RlaAudioOutputId, StringComparison.OrdinalIgnoreCase))
                {
                    StopVirtualSoundCard(restoreDefault: true);
                    WatcherNotice?.Invoke("当前耳机输出已拔出，已安全停止虚拟声卡并还原系统默认设备。");
                }
                else if (Settings.AutoRouteOnDacPlugIn && !st.IsRunning)
                {
                    var newlyAdded = RenderDevices.FirstOrDefault(d => !IsVirtualSoundCard(d) && !prevRenders.Contains(d.Id) &&
                        (d.Id == Settings.RlaAudioOutputId || d.Name.Contains("USB", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("DC-Elite", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("CX31993", StringComparison.OrdinalIgnoreCase)));
                    if (newlyAdded != null && HasVirtualSoundCardEndpoints())
                    {
                        await StartVirtualSoundCardAsync(newlyAdded.Id);
                        WatcherNotice?.Invoke($"检测到耳机 DAC「{newlyAdded.Name}」接入，已自动开启 RLA 虚拟声卡接管。");
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { WatcherNotice?.Invoke("设备热插拔自动切换失败：" + ex.Message); }
        });
    }

    public void Dispose()
    {
        _watcherDebounce?.Cancel();
        _watcherDebounce?.Dispose();
        _deviceWatcher.Dispose();
        StopVirtualSoundCard(restoreDefault: true);
        Bridge.Dispose();
        Player.Dispose();
    }
}
