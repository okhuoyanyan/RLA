using System.IO;
using System.Text.Json;
using EarLab.Dsp;

namespace EarLab.App.Services;

public sealed partial class EarLabSession
{
    private static List<EditSnapshot>[] NewStacks() => Enumerable.Range(0, 4).Select(_ => new List<EditSnapshot>()).ToArray();
    private List<EditSnapshot>[] _undo = NewStacks(), _redo = NewStacks();
    private void ResetUndo() { _undo = NewStacks(); _redo = NewStacks(); }
    public List<ProjectFile> PreviousGroups { get; private set; } = new();
    // 每个字母仅提交它最新的一次拟合。显式保存时等待计算，不等待界面回调。
    internal Dictionary<AbcdSlot, Action> PendingFits { get; } = new();
    public void FlushEdits()
    {
        foreach (var apply in PendingFits.Values.ToArray()) apply();
        if (_deferred[0]?.IsEnabled == true) AutoSave();
        if (_deferred[1]?.IsEnabled == true) SaveSpeakerSession();
    }

    public bool PendingTargetFit { get; set; }
    public bool SingleSideComplete { get; private set; }
    public List<EqBand> SpeakerPlaybackBands { get; private set; } = new();
    public double SpeakerPlaybackPreamp { get; private set; }
    public List<EqBand> PlaybackBands => ActiveSpeakerBridgeSlot >= 0 ? SpeakerPlaybackBands : CurrentBands;
    public double PlaybackTrimDb { get; private set; }
    public double PlaybackPreamp => ActiveSpeakerBridgeSlot >= 0 ? SpeakerPlaybackPreamp : CurrentPreampDb;

    public void ResumePreset()
    {
        Player.SetUsingReference(false);
        Player.SetEqEnabled(true);
        Bridge.SetEqEnabled(true);
    }

    public void SelectHeadphonePlayback()
    {
        ActiveSpeakerBridgeSlot = -1;
        ResumePreset();
        SyncAudioEnginesEq();
    }

    // 旧项目没有独立的拟合来源。只在记录表明做过目标拟合时使用当时保存的目标。
    private string LegacyFittedName(string id, string recordedName, string source, AutoTuneVerification? verification)
    {
        if (verification != null)
            return Targets.FirstOrDefault(t => t.Id == verification.TargetId)?.Name ?? verification.TargetName ?? "";
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(source)) return "";
        if (!(source.StartsWith("实时听感", StringComparison.Ordinal) ||
              source.StartsWith("自动调音", StringComparison.Ordinal) ||
              source.StartsWith("自动拟合", StringComparison.Ordinal) ||
              source.StartsWith("一键自动", StringComparison.Ordinal))) return "";
        return Targets.FirstOrDefault(t => t.Id == id)?.Name ?? recordedName ?? "";
    }

    private void ResetPresets(bool single = false)
    {
        SingleSideComplete = single;
        TargetId = "";
        CurrentBands = new(); LeftBands = new(); RightBands = new();
        ChannelBalanceDb = CurrentPreampDb = 0;
        StereoMatchEnabled = false;
        CurrentEqSource = "原声";
        FittedTargetName = "";
        ToneSliderGains = new(); SavedVersion = null; Verification = null;
        ActiveAbcdSlot = 0;
        AbcdSlots = new();
        EnsureAbcdSlots();
        for (int i = 0; i < 4; i++) WriteSlotCore(i);
        ResetUndo();
        SelectHeadphonePlayback();
        MeasurementsChanged?.Invoke(); SavedVersionChanged?.Invoke(); EqChanged?.Invoke();
        AbcdChanged?.Invoke(); UndoRedoChanged?.Invoke();
    }

    public void InitializePresetsFromMeasurement(bool singleSideComplete = false)
    {
        ResetPresets(singleSideComplete);
        AutoSave();
    }

    public List<EqBand> ManualBands => AbcdSlots[ActiveAbcdSlot].ManualBands;
    private static bool SameBand(EqBand a, EqBand b) =>
        a.Type == b.Type && a.Frequency == b.Frequency && a.GainDb == b.GainDb && a.Q == b.Q && a.Enabled == b.Enabled;

    private void ApplyManualTone()
    {
        var bands = ManualBands.Concat(ToneSliderLibrary.ToDirectEqBands(ToneSliderGains)).Take(20).ToList();
        SetEq(bands, 0, bands.Count > 0 ? "手动调音" : "原声", autoPreamp: true, pushUndo: false);
    }

    public void RestoreGroup(ProjectFile group)
    {
        if (!PreviousGroups.Contains(group)) return;
        FlushEdits();
        var current = BuildProject();
        current.PreviousGroups.Clear();
        var history = PreviousGroups.Where(g => g != group).Append(current).ToList();
        ApplyProject(group);
        PreviousGroups = history;
        SelectHeadphonePlayback();
        AutoSave();
    }

    public void RestoreSpeakerGroup(SpeakerSessionData group)
    {
        if (!Speaker.PreviousGroups.Remove(group)) return;
        var current = Speaker;
        Speaker = group;
        Speaker.PreviousGroups = current.PreviousGroups;
        current.PreviousGroups = new();
        Speaker.PreviousGroups.Add(current);
        LoadSpeakerAbcdSlotToBridge(Speaker.ActiveAbcdIndex);
    }

    public void ArchiveSpeakerGroup()
    {
        if (Speaker.Measurements.Count == 0) return;
        var archive = JsonSerializer.Deserialize<SpeakerSessionData>(JsonSerializer.Serialize(Speaker, JsonOpts), JsonOpts)!;
        archive.PreviousGroups.Clear();
        Speaker.PreviousGroups.Add(archive);
    }

    // 拖动中立即更新声音。在界面空闲时合并磁盘写入，显式保存与关闭始终立即提交。
    private readonly System.Windows.Threading.DispatcherTimer?[] _deferred = new System.Windows.Threading.DispatcherTimer?[2];
    public void ScheduleSave(bool room = false)
    {
        void Commit() { if (room) SaveSpeakerSession(); else AutoSave(); }
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || !dispatcher.CheckAccess()) { Commit(); return; }
        int i = room ? 1 : 0;
        _deferred[i]?.Stop();
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        _deferred[i] = timer;
        timer.Tick += (_, _) => { timer.Stop(); Commit(); };
        timer.Start();
    }

    private sealed class ProjectLocation(string? path = null)
    {
        public string? Path { get; } = path;
        public DateTime Stamp { get; set; } = path == null ? default : File.GetLastWriteTimeUtc(path);
    }
    private ProjectLocation _headphoneFile = new(), _speakerFile = new();
    public string? ProjectPath => _headphoneFile.Path;
    public string? SpeakerProjectPath => _speakerFile.Path;
    public string? SaveError { get; private set; }
    public event Action<string>? SaveFailed;

    private static ProjectLocation WriteProject<T>(string path, T value, ProjectLocation? expected = null)
    {
        if (expected != null && (!File.Exists(path) || expected.Stamp != File.GetLastWriteTimeUtc(path)))
            throw new IOException("项目文件已在外部变动，请另存副本。");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, JsonOpts));
        using var check = JsonDocument.Parse(File.ReadAllBytes(temp));
        if (expected != null && (!File.Exists(path) || expected.Stamp != File.GetLastWriteTimeUtc(path)))
            throw new IOException("项目文件已在外部变动，请另存副本。");
        File.Move(temp, path, true);
        return new(path);
    }

    private void Persist<T>(ProjectLocation file, string localName, T value, bool localOnly = false)
    {
        try
        {
            WriteProject(Path.Combine(LocalRoot, localName), value);
            if (!localOnly && file.Path != null) file.Stamp = WriteProject(file.Path, value, file).Stamp;
            SaveError = null;
        }
        catch (Exception ex)
        {
            SaveError = "保存失败，请另存副本。" + ex.Message;
            SaveFailed?.Invoke(SaveError);
        }
    }

    public void SaveCopy(string path)
    {
        FlushEdits();
        WriteProject(path, BuildProject());
    }

    public void SaveSpeakerProjectTo(string path, bool copy = false)
    {
        FlushEdits();
        Speaker.ProjectVersion = 3;
        var location = WriteProject(path, Speaker);
        if (!copy)
        {
            _deferred[1]?.Stop();
            _speakerFile = location;
            Persist(_speakerFile, "speaker_last_project.json", Speaker, localOnly: true);
        }
    }

    public void ReplaceSpeakerProject(SpeakerSessionData data, string? path = null)
    {
        if (_deferred[1]?.IsEnabled == true) SaveSpeakerSession();
        Speaker = data;
        _speakerFile = data.ProjectVersion >= 3 ? new(path) : new();
        ActiveSpeakerBridgeSlot = -1;
    }
}
