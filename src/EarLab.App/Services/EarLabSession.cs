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
    public Dictionary<string, StereoCalibrationFiles> StereoCalibrations { get; set; } = new();
    private Dictionary<string, RigProfile> _measurementRigs = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RigProfile> MeasurementRigs
    {
        get => _measurementRigs;
        set
        {
            // JSON 反序列化会丢失键比较器。旧文件若有大小写重复的端点，保留最后一项。
            _measurementRigs = new(StringComparer.OrdinalIgnoreCase);
            if (value == null) return;
            foreach (var (id, profile) in value)
                if (!string.IsNullOrWhiteSpace(id) && profile != null) _measurementRigs[id] = profile;
        }
    }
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
    public bool AutoOpenReport { get; set; } = true;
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
    public List<ProjectFile> PreviousGroups { get; set; } = new();
    public bool SingleSideComplete { get; set; }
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
    public string? FittedTargetName { get; set; }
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

public sealed partial class EarLabSession : IDisposable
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
    // 选中另一条参考时，声音可能仍来自上一次拟合。随 EQ 记录当时的曲线名。
    internal string FittedTargetName { get; private set; } = "";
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
    private readonly AudioDeviceWatcher? _deviceWatcher;
    private CancellationTokenSource? _watcherDebounce;
    // 接管凭据只属于当前进程，不能用上次保存的设备 ID 推断本次拥有恢复权限。
    private sealed record DefaultRoute(string Endpoint, string PhysicalOutput, bool SwitchedHere, bool RanWithTakeover);
    private DefaultRoute? _defaultRoute;
    private readonly object _routeGate = new();
    private int _routeGeneration;
    private bool _suppressAutoSync;
    private List<EditSnapshot> _undoStack => _undo[ActiveAbcdSlot];
    private List<EditSnapshot> _redoStack => _redo[ActiveAbcdSlot];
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
        string FittedTargetName,
        Dictionary<string, double> ToneSliderGains,
        List<EqBand> ManualBands,
        AutoTuneVerification? Verification,
        string Name);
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
    public TargetCurve? ActiveTarget => Targets.FirstOrDefault(t => t.Id == TargetId);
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

    public EarLabSession() : this(null) { }

    // 离线验收使用独立的工程目录，不枚举或监听声卡，也不恢复 Windows 默认输出。
    internal EarLabSession(string? isolatedRoot)
    {
        DataRoot = FindDataRoot();
        LocalRoot = isolatedRoot ?? AppStorage.Root;
        Directory.CreateDirectory(LocalRoot);
        Directory.CreateDirectory(Path.Combine(LocalRoot, "captures"));
        LoadSettings();
        Audio.RigForInput = GetRigForInput;
        // 旧版曾把方向设为 +；ARTA/REW 校准文件按官方规范是从测量值中扣除，固定为标准方向。
        Settings.CalibrationInvert = true;
        if (isolatedRoot is null) RefreshDevicesInternal();
        LoadTargets();
        LoadCalibration(Settings.CalibrationPath);
        LoadLastProject();
        LoadSpeakerSession();
        EnsureAbcdSlots();
        if (string.IsNullOrEmpty(Settings.OutputDeviceId) || RenderDevices.All(d => d.Id != Settings.OutputDeviceId))
            Settings.OutputDeviceId = PickDefault(RenderDevices, new[] { "USB Audio Device", "DAC", "Headphones", "耳机" });
        if (string.IsNullOrEmpty(Settings.InputDeviceId) || CaptureDevices.All(d => !StringComparer.OrdinalIgnoreCase.Equals(d.Id, Settings.InputDeviceId)))
            Settings.InputDeviceId = PickDefault(CaptureDevices, new[] { "USB Audio Device", "麦克风", "Microphone" });
        Player.SetOutputDevice(Settings.OutputDeviceId);
        SyncAudioEnginesEq();
        Player.SetEqEnabled(true);
        Bridge.PreferExclusive = Settings.BridgePreferExclusive;
        Bridge.LatencyMs = Settings.BridgeLatencyMs;
        Bridge.UpdateDspControls(Settings.BridgeMasterGainDb, Settings.BridgeBalanceDb + ChannelBalanceDb, Settings.BridgeLimiterEnabled);

        if (isolatedRoot is not null) return;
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
        if (RenderDevices.All(d => d.Id != Settings.OutputDeviceId)) Settings.OutputDeviceId = PickDefault(RenderDevices, new[] { "USB Audio Device", "DAC", "Headphones", "耳机" });
        if (CaptureDevices.All(d => !StringComparer.OrdinalIgnoreCase.Equals(d.Id, Settings.InputDeviceId))) Settings.InputDeviceId = PickDefault(CaptureDevices, new[] { "USB Audio Device", "麦克风", "Microphone" });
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
        var details = new Dictionary<string, (string Group, string Summary, string FitFor, string Caution, string Rig, string Digest)>(StringComparer.OrdinalIgnoreCase);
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
                    string digest = p.Value.TryGetProperty("sha256", out var de) ? de.GetString() ?? "" : "";
                    details[p.Name] = (g, s, f, c, rig, digest);
                }
            }
        }
        catch { /* 详情缺失不阻塞目标曲线加载 */ }
        void Add(string file, string id, string name, string url, string note)
        {
            string path = Path.Combine(dir, file);
            if (!File.Exists(path)) return;
            var warns = new List<string>();
            string csv = File.ReadAllText(path).Replace("\r\n", "\n");
            var pts = CalibrationParser.ParseTwoColumns(csv, warns, name);
            if (pts.Count < 10) return;
            details.TryGetValue(id, out var info);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(csv)));
            bool verified = string.Equals(hash, info.Digest, StringComparison.OrdinalIgnoreCase);
            Targets.Add(new TargetCurve
            {
                Id = id, Name = name, Points = pts, VerifiedSource = verified,
                Source = verified ? "AutoEq targets" : "本地文件未核实", SourceUrl = verified ? url : "", License = "MIT (AutoEq)",
                Rig = string.IsNullOrWhiteSpace(info.Rig) ? "测量体系待核实" : info.Rig,
                Note = note, Group = string.IsNullOrWhiteSpace(info.Group) ? "参考" : info.Group,
                Summary = string.IsNullOrWhiteSpace(info.Summary) ? note : info.Summary,
                FitFor = string.IsNullOrWhiteSpace(info.FitFor) ? "想尝试这条参考取向、并愿意用实测确认是否适合自己的用户。" : info.FitFor,
                Caution = string.IsNullOrWhiteSpace(info.Caution) ? "参考曲线不是绝对真理；佩戴、人工耳耦合与个体偏好都会改变听感。" : info.Caution
            });
        }
        const string baseUrl = "https://github.com/jaakkopasanen/AutoEq/blob/7ae0f56d53074872b028649617a22bbb4232feb7/targets/";
        Add("harman_in_ear_2019.csv", "harman-ie-2019", "Harman In-Ear 2019", baseUrl + "Harman%20in-ear%202019.csv", "711 类入耳目标参考；来源文件归一由软件在 1 kHz 重新校准。");
        Add("harman_in_ear_2019_no_bass.csv", "harman-ie-2019-nobass", "Harman In-Ear 2019（无低频增益）", baseUrl + "Harman%20in-ear%202019%20without%20bass.csv", "不含额外低频增益的变体。");
        Add("oratory1990_in_ear.csv", "oratory1990-ie", "oratory1990 In-Ear", baseUrl + "oratory1990%20in-ear.csv", "oratory1990 入耳目标参考。");
        Add("diffuse_field_gras_kemar.csv", "df-gras-kemar", "Diffuse Field · GRAS KEMAR", baseUrl + "Diffuse%20field%20GRAS%20KEMAR.csv", "GRAS KEMAR 扩散场参考。");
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
        AuditionTargets.AddTo(Targets, dir);

    }
    public void LoadCalibration(string? path = null, bool? invert = null)
    {
        string? use = path;
        if (string.IsNullOrWhiteSpace(use)) use = Settings.CalibrationPath;
        if (string.IsNullOrWhiteSpace(use) || !File.Exists(use)) { Calibration = null; CalibrationWarnings = new() { "未加载校准文件，可在「硬件设置」中导入自己的麦克风/人工耳校准文件。" }; Settings.CalibrationPath = null; CalibrationChanged?.Invoke(); return; }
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
            if (m == null || m.IsStereoCapture) continue;
            Audio.ApplyCalibrationAndQuality(m, Calibration);
            m.Warnings.RemoveAll(w => w.StartsWith("质量：未加载人工耳校准", StringComparison.Ordinal));
            if (Calibration == null) m.Warnings.Add("质量：未加载人工耳校准，仅可作探索曲线。");
        }
        MeasurementsChanged?.Invoke();
    }

    public void SetMeasurement(MeasurementResult result)
    {
        if (!result.IsStereoCapture && (!string.Equals(result.CalibrationName, Calibration?.Name ?? "未校准") || Calibration != null)) RecomputeFor(result);
        if (result.Side == ChannelSide.Left) { Left = result; LeftHistory.Add(result); if (LeftHistory.Count > 8) LeftHistory.RemoveRange(0, LeftHistory.Count - 8); }
        else { Right = result; RightHistory.Add(result); if (RightHistory.Count > 8) RightHistory.RemoveRange(0, RightHistory.Count - 8); }
        MeasurementsChanged?.Invoke(); AutoSave();
    }

    private void RecomputeFor(MeasurementResult m)
    {
        Audio.ApplyCalibrationAndQuality(m, Calibration);
    }

    public List<CurvePoint>? GetAveragedCurve()
    {
        var curves = new List<List<CurvePoint>>();
        if (Left?.SmoothCalibrated.Count > 0) curves.Add(Left.SmoothCalibrated);
        if (Right?.SmoothCalibrated.Count > 0) curves.Add(Right.SmoothCalibrated);
        if (curves.Count == 0) return null;
        double lo = curves.Max(c => c[0].Frequency), hi = curves.Min(c => c[^1].Frequency);
        if (lo >= hi) return null;
        var grid = FrequencyCurve.CreateLogGrid(fMin: lo, fMax: hi);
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
        id ??= "";
        if (id.Length > 0 && Targets.All(t => t.Id != id)) return;
        if (TargetId == id) return;
        PushUndoSnapshot();
        TargetId = id; Verification = null;
        if (id.Length == 0) { ApplyManualTone(); return; }
        AutoSyncActiveSlot();
        ScheduleSave();
    }

    public void SetToneSliderGains(IReadOnlyDictionary<string, double>? gains, bool pushUndo = false, bool autoSave = true)
    {
        if (pushUndo) PushUndoSnapshot();
        ToneSliderGains = ToneSliderLibrary.NormalizeValues(gains);
        if (autoSave && TargetId.Length == 0) { ApplyManualTone(); return; }
        if (autoSave)
        {
            AutoSyncActiveSlot();
            ScheduleSave();
        }
    }

    public void SetEq(IReadOnlyList<EqBand> bands, double preampDb, string source, bool autoPreamp = false, bool autoSave = true, bool pushUndo = true, bool manualEdit = false, string fittedTargetName = "")
    {
        if (pushUndo) PushUndoSnapshot();
        if (manualEdit)
        {
            if (bands.Count > 0) fittedTargetName = FittedTargetName;
            // 编辑器中已有的拟合段与滑杆段不应成为新的手调段。
            var generated = CurrentBands.Where(b => !ManualBands.Any(m => SameBand(b, m))).ToList();
            AbcdSlots[ActiveAbcdSlot].ManualBands = bands.Where(b => !generated.Any(g => SameBand(b, g))).Select(b => b.Clone()).ToList();
        }
        ChannelBalanceDb = 0;
        CurrentBands = bands.Take(20).Select(b => b.Clone()).ToList();
        LeftBands = new List<EqBand>();
        RightBands = new List<EqBand>();
        StereoMatchEnabled = false;
        CurrentPreampDb = autoPreamp && CurrentBands.Count > 0 ? EqMath.ComputeSafePreampDb(CurrentBands.Where(b => b.Enabled).ToList(), 48000) : preampDb;
        CurrentEqSource = source;
        FittedTargetName = fittedTargetName;
        Verification = null;
        SyncAudioEnginesEq();
        EqChanged?.Invoke();
        if (autoSave)
        {
            AutoSyncActiveSlot();
            ScheduleSave();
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
        bool autoSave = true, bool pushUndo = true, string fittedTargetName = "")
    {
        if (pushUndo) PushUndoSnapshot();
        CurrentBands = sharedBands.Take(20).Select(b => b.Clone()).ToList();
        LeftBands = leftBands.Take(20).Select(b => b.Clone()).ToList();
        RightBands = rightBands.Take(20).Select(b => b.Clone()).ToList();
        StereoMatchEnabled = LeftBands.Count > 0 && RightBands.Count > 0;
        ChannelBalanceDb = Math.Clamp(recommendedBalanceDb, -4, 4);
        CurrentPreampDb = preampDb;
        CurrentEqSource = source;
        FittedTargetName = fittedTargetName;
        Verification = null;
        SyncAudioEnginesEq();
        EqChanged?.Invoke();
        if (autoSave)
        {
            AutoSyncActiveSlot();
            ScheduleSave();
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
        if (!Settings.LoudnessMatchAbcd || ActiveSpeakerBridgeSlot >= 0) return 0;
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
        if (ActiveSpeakerBridgeSlot >= 0) { SyncSpeakerAudio(); return; }
        var lb = StereoMatchEnabled && LeftBands.Count > 0 ? LeftBands : null;
        var rb = StereoMatchEnabled && RightBands.Count > 0 ? RightBands : null;
        double totalBal = Math.Clamp(Settings.BridgeBalanceDb + ChannelBalanceDb, -6, 6);
        double matchDb = PlaybackTrimDb = ComputeActiveLoudnessMatchTrimDb();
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
        FittedTargetName,
        new Dictionary<string, double>(ToneSliderGains, StringComparer.OrdinalIgnoreCase),
        ManualBands.Select(b => b.Clone()).ToList(), Verification, AbcdSlots[ActiveAbcdSlot].Name);

    private void RestoreEditSnapshot(EditSnapshot s)
    {
        _suppressAutoSync = true;
        try
        {
            TargetId = s.TargetId;
            CurrentBands = s.Bands.Select(b => b.Clone()).ToList();
            LeftBands = s.LeftBands.Select(b => b.Clone()).ToList();
            RightBands = s.RightBands.Select(b => b.Clone()).ToList();
            StereoMatchEnabled = s.StereoMatchEnabled;
            ChannelBalanceDb = s.ChannelBalanceDb;
            CurrentPreampDb = s.PreampDb;
            CurrentEqSource = s.EqSource;
            FittedTargetName = s.FittedTargetName;
            ToneSliderGains = new Dictionary<string, double>(s.ToneSliderGains, StringComparer.OrdinalIgnoreCase);
            Verification = s.Verification;
            AbcdSlots[ActiveAbcdSlot].ManualBands = s.ManualBands;
            AbcdSlots[ActiveAbcdSlot].Name = s.Name;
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
        if (Math.Abs(a.PreampDb - b.PreampDb) > 1e-6 || a.EqSource != b.EqSource || a.FittedTargetName != b.FittedTargetName) return false;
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
        SyncAudioEnginesEq(); SavedVersionChanged?.Invoke(); EqChanged?.Invoke(); AutoSave();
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
        SchemaVersion = 3, PreviousGroups = PreviousGroups.ToList(), SingleSideComplete = SingleSideComplete,
        ProjectName = ProjectName, HeadphoneName = HeadphoneName, TargetId = TargetId,
        CurrentBands = CurrentBands.Select(b => b.Clone()).ToList(),
        LeftBands = LeftBands.Select(b => b.Clone()).ToList(),
        RightBands = RightBands.Select(b => b.Clone()).ToList(),
        StereoMatchEnabled = StereoMatchEnabled,
        ChannelBalanceDb = ChannelBalanceDb,
        CurrentPreampDb = CurrentPreampDb, CurrentEqSource = CurrentEqSource, FittedTargetName = FittedTargetName,
        ToneSliderGains = new Dictionary<string, double>(ToneSliderGains, StringComparer.OrdinalIgnoreCase),
        SavedVersion = SavedVersion, Left = Left, Right = Right, CalibrationInvert = true, Verification = Verification,
        AbcdSlots = AbcdSlots, ActiveAbcdSlot = ActiveAbcdSlot,
        LeftHistory = LeftHistory.Where(m => m != Left).ToList(), RightHistory = RightHistory.Where(m => m != Right).ToList()
    };

    public void AutoSave()
    {
        _deferred[0]?.Stop();
        Persist(_headphoneFile, "last_project.json", BuildProject());
    }

    private void LoadLastProject()
    {
        string path = Path.Combine(LocalRoot, "last_project.json");
        if (File.Exists(path)) { try { ApplyProject(JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), JsonOpts)); } catch { } }
    }

    public void SaveSpeakerSession()
    {
        _deferred[1]?.Stop();
        Persist(_speakerFile, "speaker_last_project.json", Speaker);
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
        FlushEdits();
        var project = BuildProject();
        _headphoneFile = WriteProject(path, project);
        Persist(_headphoneFile, "last_project.json", project, localOnly: true);
        StatusMessage = "项目已保存：" + path;
    }

    public void LoadProjectFrom(string path)
    {
        FlushEdits();
        var pf = JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), JsonOpts);
        if (pf == null) throw new InvalidDataException("项目文件为空或格式错误。");
        _headphoneFile = pf.SchemaVersion >= 3 ? new(path) : new();
        ApplyProject(pf);
        Persist(_headphoneFile, "last_project.json", BuildProject(), localOnly: true);
        StatusMessage = "项目已载入：" + Path.GetFileName(path);
    }

    private void ApplyProject(ProjectFile? pf)
    {
        if (pf == null) return;
        ProjectName = pf.ProjectName ?? "未命名项目"; HeadphoneName = pf.HeadphoneName ?? "我的耳机";
        TargetId = pf.TargetId ?? "";
        PreviousGroups = pf.PreviousGroups.ToList();
        SingleSideComplete = pf.SingleSideComplete;
        ResetUndo();
        ActiveSpeakerBridgeSlot = -1;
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
        LeftHistory = pf.LeftHistory?.ToList() ?? new(); RightHistory = pf.RightHistory?.ToList() ?? new();
        ActiveAbcdSlot = legacy ? 0 : Math.Clamp(pf.ActiveAbcdSlot < 0 ? 0 : pf.ActiveAbcdSlot, 0, 3);
        EnsureAbcdSlots();
        foreach (var slot in AbcdSlots)
            slot.FittedTargetName ??= LegacyFittedName(slot.TargetId,slot.TargetName,slot.Source,slot.Verification);
        var active = AbcdSlots[ActiveAbcdSlot];
        FittedTargetName = pf.FittedTargetName ?? LegacyFittedName(TargetId,
            active.TargetId == TargetId ? active.TargetName : "", CurrentEqSource, Verification);
        Left = pf.Left; Right = pf.Right;
        if (Left != null && LeftHistory.All(m => m.Timestamp != Left.Timestamp)) LeftHistory.Add(Left);
        if (Right != null && RightHistory.All(m => m.Timestamp != Right.Timestamp)) RightHistory.Add(Right);
        if (Left != null) Left.Side = ChannelSide.Left; if (Right != null) Right.Side = ChannelSide.Right;
        Settings.CalibrationInvert = true;
        foreach (var slot in AbcdSlots)
        {
            // 老工程可能在某一字母中保存了另一轮实测，单独收进历史，切换只取声音。
            if (pf.SchemaVersion < 3 && slot.IsSaved && (slot.Left != null || slot.Right != null) &&
                (slot.Left?.Timestamp != Left?.Timestamp || slot.Right?.Timestamp != Right?.Timestamp ||
                 slot.Left?.CalibrationName != Left?.CalibrationName || slot.Right?.CalibrationName != Right?.CalibrationName))
            {
                var copy = JsonSerializer.Deserialize<AbcdSlot>(JsonSerializer.Serialize(slot, JsonOpts), JsonOpts)!;
                PreviousGroups.Add(new ProjectFile
                {
                    SchemaVersion = 3, ProjectName = ProjectName, HeadphoneName = HeadphoneName,
                    Left = slot.Left, Right = slot.Right, ActiveAbcdSlot = 0, AbcdSlots = new() { copy },
                    TargetId = slot.TargetId, CurrentBands = slot.Bands, LeftBands = slot.LeftBands,
                    RightBands = slot.RightBands, CurrentPreampDb = slot.PreampDb, ChannelBalanceDb = slot.ChannelBalanceDb,
                    StereoMatchEnabled = slot.StereoMatchEnabled, CurrentEqSource = slot.Source, FittedTargetName = slot.FittedTargetName,
                    Verification = slot.Verification, ToneSliderGains = slot.ToneSliderGains
                });
            }
            slot.Left = Left;
            slot.Right = Right;
        }
        if (pf.SchemaVersion < 3) WriteSlotCore(ActiveAbcdSlot, preserveCustomName: true);
        SyncAudioEnginesEq();
        MeasurementsChanged?.Invoke(); SavedVersionChanged?.Invoke(); EqChanged?.Invoke();
    }

    /// <summary>把一次未成功启动前保存的工程快照恢复回来（含测量、当前 EQ、对比版本与目标），并持久化。</summary>
    public void RestoreProjectSnapshot(ProjectFile snapshot)
    {
        ApplyProject(snapshot);
        AutoSave();
    }

    public void ResetGuidedRun()
    {
        FlushEdits();
        if (HasMeasurement)
        {
            var group = BuildProject();
            group.PreviousGroups.Clear();
            PreviousGroups.Add(group);
        }
        Left = Right = null;
        LeftHistory = new(); RightHistory = new();
        ResetPresets();
    }

    public void NewProject(string? name = null)
    {
        FlushEdits();
        _headphoneFile = new();
        PreviousGroups = new();
        Left = Right = null;
        ProjectName = string.IsNullOrWhiteSpace(name) ? "未命名项目" : name.Trim();
        HeadphoneName = "我的耳机";
        ResetGuidedRun();
        AutoSave();
    }

    private void EnsureAbcdSlots()
    {
        if (AbcdSlots.Count > 4) AbcdSlots = AbcdSlots.Take(4).ToList();
        while (AbcdSlots.Count < 4)
            AbcdSlots.Add(new AbcdSlot { Name = ((char)('A' + AbcdSlots.Count)).ToString() });
        foreach (var slot in AbcdSlots)
        {
            if (!slot.IsSaved) { slot.Name = "原声"; slot.Source = "原声"; slot.IsSaved = true; }
        }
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
        bool hadCustomName = preserveCustomName && slot.IsSaved && !string.IsNullOrWhiteSpace(slot.Name) && slot.Name != SlotLetter(index) && slot.Name != slot.TargetName && slot.Name is not ("原声" or "手动调音" or "曲线不可用");
        slot.IsSaved = true;
        if (!string.IsNullOrWhiteSpace(name)) slot.Name = name!.Trim();
        else if (!hadCustomName) slot.Name = ActiveTarget?.Name ?? (TargetId.Length > 0 ? "曲线不可用" : CurrentBands.Count > 0 || CurrentPreampDb != 0 ? "手动调音" : "原声");
        slot.TargetId = TargetId; slot.TargetName = ActiveTarget?.Name ?? "";
        slot.FittedTargetName = FittedTargetName;
        slot.Bands = CurrentBands.Take(20).Select(b => b.Clone()).ToList();
        slot.LeftBands = LeftBands.Take(20).Select(b => b.Clone()).ToList();
        slot.RightBands = RightBands.Take(20).Select(b => b.Clone()).ToList();
        slot.StereoMatchEnabled = StereoMatchEnabled;
        slot.ChannelBalanceDb = ChannelBalanceDb;
        slot.PreampDb = CurrentPreampDb; slot.Source = CurrentEqSource; slot.Verification = Verification;
        slot.ToneSliderGains = new Dictionary<string, double>(ToneSliderGains, StringComparer.OrdinalIgnoreCase);
        slot.Left = Left; slot.Right = Right;
        if (Left?.IsStereoCapture == true || Right?.IsStereoCapture == true)
        {
            slot.CalibrationName = $"左 {Left?.CalibrationName ?? "未测"} / 右 {Right?.CalibrationName ?? "未测"}";
            var pairKey = $"{Left?.CalibrationSha256}|{Right?.CalibrationSha256}";
            slot.CalibrationSha256 = pairKey == "|" ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(pairKey)));
        }
        else
        {
            slot.CalibrationName = Calibration?.Name ?? "未校准";
            slot.CalibrationSha256 = CalibrationFingerprint();
        }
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
        _undo[targetIndex].Clear(); _redo[targetIndex].Clear();
        AbcdSlots[targetIndex].ManualBands = ManualBands.Select(b => b.Clone()).ToList();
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
            TargetId = slot.TargetId;
            FittedTargetName = slot.FittedTargetName ?? "";
            CurrentBands = slot.Bands.Take(20).Select(b => b.Clone()).ToList();
            LeftBands = slot.LeftBands?.Take(20).Select(b => b.Clone()).ToList() ?? new List<EqBand>();
            RightBands = slot.RightBands?.Take(20).Select(b => b.Clone()).ToList() ?? new List<EqBand>();
            StereoMatchEnabled = slot.StereoMatchEnabled && LeftBands.Count > 0 && RightBands.Count > 0;
            ChannelBalanceDb = slot.ChannelBalanceDb;
            CurrentPreampDb = slot.PreampDb; CurrentEqSource = slot.Source; Verification = slot.Verification;
            ToneSliderGains = ToneSliderLibrary.NormalizeValues(slot.ToneSliderGains ?? slot.Verification?.ToneSliderGains);
            slot.Left = Left; slot.Right = Right;
            ActiveAbcdSlot = index;
            SelectHeadphonePlayback();

        }
        finally { _suppressAutoSync = false; }
        UndoRedoChanged?.Invoke(); EqChanged?.Invoke(); AbcdChanged?.Invoke(); ScheduleSave();
        return true;
    }

    /// <summary>将音响工作台的指定 A/B/C/D 预设直接热切至虚拟声卡实时生效（不覆盖任何耳机预设槽）。</summary>
    public bool LoadSpeakerAbcdSlotToBridge(int index)
    {
        if (index < 0 || index >= Speaker.AbcdSlots.Count) return false;
        var slot = Speaker.AbcdSlots[index];
        Speaker.ActiveAbcdIndex = index;
        Speaker.TargetId = slot.TargetId;
        Speaker.ChannelEqs = slot.ChannelEqs.ToDictionary(k => k.Key, k => k.Value.Select(b => b.Clone()).ToList(), StringComparer.OrdinalIgnoreCase);
        Speaker.ToneSliderGains = new(slot.ToneSliderGains, StringComparer.OrdinalIgnoreCase);
        ActiveSpeakerBridgeSlot = index;
        ResumePreset();
        SyncAudioEnginesEq();
        ScheduleSave(true);
        return true;
    }

    private void SyncSpeakerAudio()
    {
        var slot = Speaker.AbcdSlots[ActiveSpeakerBridgeSlot];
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
        double pre = flBands.Count == 0 ? 0 : Math.Min(EqMath.ComputeSafePreampDb(flBands, 48000), EqMath.ComputeSafePreampDb(frBands, 48000));
        PlaybackTrimDb = 0;
        SpeakerPlaybackBands = flBands;
        SpeakerPlaybackPreamp = pre;
        Player.UpdateEq(flBands, pre, null, 0, flBands, frBands, Settings.BridgeBalanceDb, 0);
        Bridge.UpdateEq(flBands, pre, flBands, frBands);
        Bridge.UpdateDspControls(Settings.BridgeMasterGainDb, Settings.BridgeBalanceDb, Settings.BridgeLimiterEnabled, 0);
    }

    public void ClearAbcdSlot(int index)
    {
        if (index < 0 || index > 3) return;
        EnsureAbcdSlots();
        if (ActiveAbcdSlot == index) PushUndoSnapshot();
        else { _undo[index].Clear(); _redo[index].Clear(); }
        AbcdSlots[index] = new AbcdSlot { Name = "原声", Source = "原声", IsSaved = true, Left = Left, Right = Right };
        if (ActiveAbcdSlot == index) LoadAbcdSlot(index);
        else { AbcdChanged?.Invoke(); AutoSave(); }
    }

    public bool IsActiveSlotDirty() => false;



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

    internal static string? ResolvePhysicalOutput(IEnumerable<AudioDeviceInfo> devices, string? requestedId, string? preferredId)
    {
        var physical = devices.Where(d => !string.IsNullOrWhiteSpace(d.Id) && !IsVirtualSoundCard(d)).ToArray();
        string? Find(string? id) => physical.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))?.Id;
        return Find(requestedId) ?? Find(preferredId) ?? physical.FirstOrDefault()?.Id;
    }

    internal static bool ShouldRestoreDefault(bool requested, bool switchedHere, bool ranWithTakeover,
        string? managedId, string? currentId) =>
        requested && (switchedHere || ranWithTakeover) && !string.IsNullOrWhiteSpace(managedId)
        && string.Equals(managedId, currentId, StringComparison.OrdinalIgnoreCase);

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
        string outId = ResolvePhysicalOutput(RenderDevices, targetOutputId ?? Settings.RlaAudioOutputId, OutputDeviceId)
            ?? throw new InvalidOperationException("没有可用的真实耳机输出设备。");
        ct.ThrowIfCancellationRequested();
        Settings.RlaAudioOutputId = outId;
        SaveSettings();

        Bridge.PreferExclusive = Settings.BridgePreferExclusive;
        Bridge.LatencyMs = Settings.BridgeLatencyMs;
        SyncAudioEnginesEq();
        Player.Stop();

        bool takeover = Settings.AutoTakeoverWindowsDefault;
        string? before = takeover ? WindowsAudioPolicy.GetDefaultRenderDeviceId() : null;
        int generation;
        lock (_routeGate) generation = ++_routeGeneration;

        // 必须先打开音频设备。启动失败或取消时，本次还没有切换 Windows 输出。
        bool kernel = route == VirtualSoundCardRoute.KernelDriver;
        await Bridge.StartAsync(kernel ? cap!.Id : ren.Id, outId, ct, captureFromInputEndpoint: kernel);
        lock (_routeGate)
        {
            if (generation != _routeGeneration || !Bridge.GetStatus().IsRunning)
                throw new OperationCanceledException("虚拟声卡启动已停止。");
            if (!takeover || !Settings.AutoTakeoverWindowsDefault) return (true, null);

            var current = WindowsAudioPolicy.GetDefaultRenderDeviceId();
            if (string.IsNullOrWhiteSpace(current) || !string.Equals(current, before, StringComparison.OrdinalIgnoreCase))
                return (true, "启动期间系统默认输出已变化或无法读取，已保留系统选择。");

            if (string.Equals(current, ren.Id, StringComparison.OrdinalIgnoreCase))
            {
                // USB 自动挂载后可能已是默认。允许用户主动停止时切回 DAC，但不据此认领系统接管。
                if (!string.Equals(_defaultRoute?.Endpoint, ren.Id, StringComparison.OrdinalIgnoreCase))
                    _defaultRoute = new(ren.Id, outId, false, true);
                return (true, null);
            }

            var previous = ResolvePhysicalOutput(RenderDevices, current, _defaultRoute?.PhysicalOutput ?? outId) ?? outId;
            bool switched = WindowsAudioPolicy.TrySetDefaultRenderDevice(ren.Id, out var warning);
            // Windows 会依次设置多个音频角色，部分失败时多媒体输出也可能已经切换。
            if (switched || string.Equals(WindowsAudioPolicy.GetDefaultRenderDeviceId(), ren.Id, StringComparison.OrdinalIgnoreCase))
                _defaultRoute = new(ren.Id, previous, true, true);
            return (true, warning);
        }
    }

    public string? StopVirtualSoundCard(bool restoreDefault = true) => StopVirtualSoundCardCore(restoreDefault, false);

    private string? StopVirtualSoundCardCore(bool restoreDefault, bool disposing)
    {
        DefaultRoute? owned;
        int generation;
        lock (_routeGate)
        {
            generation = ++_routeGeneration;
            owned = _defaultRoute;
            _defaultRoute = null;
        }
        Bridge.Stop();
        if (owned == null || !restoreDefault || (disposing && !owned.SwitchedHere)) return null;
        RefreshDevicesInternal();
        var target = ResolvePhysicalOutput(RenderDevices, owned.PhysicalOutput, Settings.RlaAudioOutputId);
        lock (_routeGate)
        {
            if (generation != _routeGeneration ||
                !ShouldRestoreDefault(restoreDefault, owned.SwitchedHere, owned.RanWithTakeover && Settings.AutoTakeoverWindowsDefault,
                    owned.Endpoint, WindowsAudioPolicy.GetDefaultRenderDeviceId())) return null;
            if (target == null) return "未找到可用物理输出，请连接耳机或扬声器后检查 Windows 声音设置。";
            WindowsAudioPolicy.TrySetDefaultRenderDevice(target, out var warning);
            return warning;
        }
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
                    WatcherNotice?.Invoke("当前耳机输出已拔出，虚拟声卡已停止。");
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
        FlushEdits();
        _watcherDebounce?.Cancel();
        _watcherDebounce?.Dispose();
        _deviceWatcher?.Dispose();
        if (_deviceWatcher is not null) StopVirtualSoundCardCore(restoreDefault: true, disposing: true);
        Bridge.Dispose();
        Player.Dispose();
    }
}
