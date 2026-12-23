using EarLab.App.Audio;
using EarLab.Dsp;
using NAudio.CoreAudioApi;

namespace EarLab.App.Services;

public sealed record RoomLevelCheckResult(
    bool Ok,
    double NoiseFloorDb,
    double SuggestedAmplitude,
    double SnrDb,
    string Message,
    bool CanRetryPoint = false);

public sealed class RoomSceneSnapshot
{
    public string TargetId { get; set; } = "";
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..6];
    public string Name { get; set; } = "日常场景";
    public DateTime SavedAt { get; set; } = DateTime.Now;
    public Dictionary<string, List<EqBand>> ChannelEqs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, double> ToneSliderGains { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Note { get; set; } = "";
}

public sealed class SpeakerAbcdSlot
{
    public string Name { get; set; } = "";
    public string TargetId { get; set; } = "";
    public Dictionary<string, double> ToneSliderGains { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<EqBand>> ChannelEqs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool HasData { get; set; }
}

public sealed class SpeakerSessionData
{
    public int ProjectVersion { get; set; }
    public List<SpeakerSessionData> PreviousGroups { get; set; } = new();
    public string ProjectName { get; set; } = "我的客厅音响";
    public string WorkMode { get; set; } = "live"; // "plan" 装修规划 | "live" 实测校准
    public int ActiveAbcdIndex { get; set; } = 0;
    public List<SpeakerAbcdSlot> AbcdSlots { get; set; } = new()
    {
        new() { Name = "A" },
        new() { Name = "B" },
        new() { Name = "C" },
        new() { Name = "D" }
    };
    public RoomConfig Room { get; set; } = new();
    public string OutputDeviceId { get; set; } = "";
    public string InputDeviceId { get; set; } = "";
    public CalibrationProfile? MicrophoneCalibration { get; set; }
    public string CalibratedInputId { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public CalibrationProfile? ActiveCalibration => InputDeviceId == CalibratedInputId ? MicrophoneCalibration : null;
    [System.Text.Json.Serialization.JsonIgnore]
    public string MicrophoneStatus => ActiveCalibration is { } c ? $"{c.Name} · {c.RangeLabel}" : "未校准 · 可导入此麦的 90° 文件";
    public string TargetId { get; set; } = "";
    public string SelectedChannelView { get; set; } = "ALL";
    public string ActiveToneGroup { get; set; } = "人声";
    // 准备下一次测量时可以自由更换方案。已测曲线始终按当时保存的点位解释。
    public MicPlanKind PlanKind { get; set; }
    public MicPlanKind CompletedPlan { get; set; }
    public List<MicReading> PointReadings { get; set; } = new();
    public Dictionary<string, SpeakerChannelMeasurement> Measurements { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SpeakerChannelMeasurement> BaselineMeasurements { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string BaselineLabel { get; set; } = "改造前基准";
    public Dictionary<string, List<EqBand>> ChannelEqs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, double> ToneSliderGains { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<RoomSceneSnapshot> SceneSnapshots { get; set; } = new();
    public TreatmentComparisonReport? LastTreatmentComparison { get; set; }
    public DailyRoomDeltaReport? LastDailyDelta { get; set; }
    public double SubPunchDb { get; set; }
    public double RoomBoomCutDb { get; set; }
    public double VocalClarityDb { get; set; }
    public double AirTrebleDb { get; set; }
    public SubAlignmentAnalysis? LastSubAlignment { get; set; }
    public double AmbientNoiseFloorDb { get; set; } = -65;
    public double SafeAmplitude { get; set; } = 0.16;
    public bool LevelChecked { get; set; }
    public bool LayoutConfirmed { get; set; }
}

/// <summary>
/// 音响多声道发声检测、REW 底噪/安全电平探测、高频时间基准扫频测量引擎。
/// </summary>
public sealed class SpeakerMeasurementService
{
    private readonly AudioService _audio;

    public SpeakerMeasurementService(AudioService audio)
    {
        _audio = audio;
    }

    public static (int SampleRate, int DeviceChannels) InspectOutputFormat(string outputId)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDevice(outputId);
            var mf = dev.AudioClient.MixFormat;
            return (mf.SampleRate, Math.Max(1, mf.Channels));
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("无法读取输出设备，请重新选择声卡。", ex);
        }
    }

    public static void ValidateRouting(int count, SpeakerWiringMode wiring, SpeakerChannelSpec channel)
        => SpeakerSweep.ValidateRouting(count, wiring, channel);

    /// <summary>播放仿 Windows 音响声道核对测试音：点哪个音箱图标就仅让那只音箱发出温和辨识音。</summary>
    public async Task PlayChannelTestToneAsync(
        string outputDeviceId,
        SpeakerChannelSpec channel,
        SpeakerWiringMode wiring,
        int requestedSoundcardChannels,
        double amplitude = 0.16,
        CancellationToken ct = default)
    {
        var (fs, devCh) = InspectOutputFormat(outputDeviceId);
        int chCount = devCh;
        ValidateRouting(chCount, wiring, channel);

        // 低音炮发柔和 45-100 Hz 脉冲，全频箱发清晰友好的提示粉噪+短音
        double[] mono = channel.IsSubwoofer
            ? SweepSignal.GenerateLogSweep(fs, 0.95, Math.Clamp(amplitude * 1.15, 0.05, 0.35), 42, 110, fadeMs: 40)
            : SweepSignal.GeneratePinkNoise(fs, 0.95, seed: 20261219 + channel.WaveChannelIndex, rms: Math.Clamp(amplitude * 0.45, 0.02, 0.15), fadeMs: 25);

        var interleaved = new float[mono.Length * chCount];

        if ((wiring == SpeakerWiringMode.VirtualPhantomCenter || wiring == SpeakerWiringMode.VirtualNoCenterNoSub) && channel.Id == "FC")
        {
            // 虚拟中置测试：FL+FR 同相 -3dB 等功率发声
            for (int i = 0; i < mono.Length; i++)
            {
                float v = (float)(mono[i] * 0.7071);
                interleaved[i * chCount + 0] = v;
                interleaved[i * chCount + 1] = v;
            }
        }
        else if (wiring == SpeakerWiringMode.StereoDacPhysical21 && channel.Id == "LFE")
        {
            // 2.0 声卡接物理 2.1：向 L+R 发超低频测试信号激励低音炮
            for (int i = 0; i < mono.Length; i++)
            {
                float v = (float)(mono[i] * 0.7071);
                interleaved[i * chCount + 0] = v;
                if (chCount > 1) interleaved[i * chCount + 1] = v;
            }
        }
        else if (wiring == SpeakerWiringMode.VirtualNoCenterNoSub && channel.Id == "LFE")
        {
            for (int i = 0; i < mono.Length; i++)
            {
                float v = (float)(mono[i] * 0.5);
                interleaved[i * chCount + 0] = v;
                if (chCount > 1) interleaved[i * chCount + 1] = v;
            }
        }
        else
        {
            int targetIdx = channel.WaveChannelIndex;
            for (int i = 0; i < mono.Length; i++)
                interleaved[i * chCount + targetIdx] = (float)mono[i];
        }

        await AudioService.PlaySamplesAsync(outputDeviceId, interleaved, fs, chCount, preferExclusive: false, ct);
    }

    /// <summary>REW Step 3：先录房间底噪，再温和试探主左音箱响应，自动定出安全高信噪比扫频音量。</summary>
    public async Task<RoomLevelCheckResult> CheckRoomNoiseAndLevelAsync(
        string outputDeviceId, string inputDeviceId, int soundcardChannels, CancellationToken ct = default)
    {
        var (fs, devCh) = InspectOutputFormat(outputDeviceId);
        int chCount = devCh;
        if (chCount < 2) throw new InvalidOperationException("请选择至少有左右两路输出的声卡。");
        int silenceSamples = (int)(fs * 0.9);
        var probe = SweepSignal.GeneratePinkNoise(fs, 0.9, seed: 8812, rms: 0.055, fadeMs: 25);
        var interleaved = new float[(silenceSamples + probe.Length) * chCount];
        for (int i = 0; i < probe.Length; i++)
            interleaved[(silenceSamples + i) * chCount + 0] = (float)probe[i];

        var (mono, _, capFs, _) = await _audio.RecordPlaybackAsync(outputDeviceId, inputDeviceId, interleaved, fs, chCount, ct);
        if (mono.Length < capFs * 1.8)
            return new RoomLevelCheckResult(false, -100, 0.14, 0, "录音不完整，请检查测量麦克风与音箱后重试。");

        static double RmsDb(double[] s, int a, int b)
        {
            a = Math.Clamp(a, 0, s.Length); b = Math.Clamp(b, a, s.Length);
            if (b <= a) return -120;
            double e = 0; for (int i = a; i < b; i++) e += s[i] * s[i];
            return 10 * Math.Log10(Math.Max(1e-24, e / (b - a)));
        }

        double noiseDb = RmsDb(mono, (int)(capFs * 0.25), (int)(capFs * 1.15));
        double sigDb = RmsDb(mono, (int)(capFs * 1.45), Math.Clamp(mono.Length - (int)(capFs * 0.3), (int)(capFs * 1.5), mono.Length));
        double peak = 0; foreach (double x in mono) peak = Math.Max(peak, Math.Abs(x));
        double peakDb = 20 * Math.Log10(Math.Max(1e-12, peak));
        double snr = Math.Clamp(10 * Math.Log10(Math.Max(1e-12, Math.Pow(10, (sigDb - noiseDb) / 10) - 1)), 0, 110);

        if (peakDb > -2)
            return new RoomLevelCheckResult(false, noiseDb, 0.06, snr, $"输入接近失真（峰值 {peakDb:0.0} dBFS），请降低音量后重试。");
        if (snr < 12)
            return new RoomLevelCheckResult(false, noiseDb, 0.25, snr, $"房间底噪偏大或音箱太轻（当前信噪比仅 {snr:0.0} dB）。请检查输入和麦克风位置，减少周围噪声后重试。", CanRetryPoint: true);

        double boostFactor = Math.Clamp(Math.Pow(10, (-14.0 - peakDb) / 20.0), 0.7, 2.2);
        double suggestedAmp = Math.Clamp(0.14 * boostFactor, 0.07, 0.28);
        return new RoomLevelCheckResult(true, noiseDb, suggestedAmp, snr,
            $"底噪 {noiseDb:0.0} dBFS · 试探信噪比 {snr:0.0} dB ✓ 建议扫频幅度 {suggestedAmp:0.00}。");
    }

    /// <summary>
    /// 声学体检扫频：同时输出频响与真实脉冲响应时域指标（ETC 早期反射峰、RT60/T30、C50 清晰度、低频驻波拖尾）。
    /// </summary>
    public async Task<SpeakerChannelMeasurement> MeasureChannelAsync(
        string outputDeviceId,
        string inputDeviceId,
        SpeakerChannelSpec channel,
        SpeakerWiringMode wiring,
        int soundcardChannels,
        CalibrationProfile? calibration,
        double amplitude = 0.16,
        bool useTimingRef = true,
        bool lfeSplitFromStereo = false,
        CancellationToken ct = default,
        RoomConfig? roomContext = null,
        double sweepSecondsOverride = 0,
        MicPoint? micPoint = null)
    {
        var (fs, devCh) = InspectOutputFormat(outputDeviceId);
        int chCount = devCh;
        bool isSubRange = channel.IsSubwoofer;
        var (interleaved, sweep, chirp, fEnd) = SpeakerSweep.Build(fs, chCount, channel, wiring, amplitude,
            useTimingRef, lfeSplitFromStereo, sweepSecondsOverride);

        var (mono, _, capFs, _) = await _audio.RecordPlaybackAsync(outputDeviceId, inputDeviceId, interleaved, fs, chCount, ct);
        if (mono.Length < capFs)
            throw new InvalidOperationException($"{channel.Name} 未采集到有效音频。");

        var (irRes, delay, peakDb, rmsDb, snr) = SpeakerSweep.AnalyzeCapture(mono, capFs, sweep, chirp, fs);
        double upperHz = Math.Min(fEnd, capFs * 0.45);
        var (cal, smoothed) = SpeakerSweep.PrepareResponse(irRes, upperHz, isSubRange, calibration);
        var tdReport = RoomImpulseAnalysis.Analyze(irRes, channel.Id, isSubRange, upperHz, irRes.ValidTailSamples);
        if (roomContext != null && !isSubRange && !lfeSplitFromStereo && roomContext.SpeakerPositions.TryGetValue(channel.Id, out var spkPos))
        {
            var listener = micPoint == null ? RoomGeometryEngine.GetListenerPosition(roomContext) :
                new RoomVertex(micPoint.X, micPoint.Y);
            foreach (var r in tdReport.EarlyReflections)
                r.LikelySource = RoomImpulseAnalysis.GuessLikelyReflector(spkPos, listener, r.PathDiffM, roomContext);
        }

        bool usable = snr >= 15 && rmsDb > -65 && peakDb < -0.1 && smoothed.Count >= 20;

        return new SpeakerChannelMeasurement
        {
            CalibrationNote = calibration == null ? "麦克风频响未校准" : $"麦克风校准 {calibration.RangeLabel}，范围外未补偿",
            CaptureSetup = $"{inputDeviceId}|{outputDeviceId}|{capFs}|{fs}|{wiring}|{calibration?.Sha256}|{calibration?.Invert}",
            ChannelId = channel.Id,
            ChannelName = channel.Name,
            SnrDb = Math.Round(snr, 1),
            PeakDb = Math.Round(peakDb, 1),
            // 扫频段扣底噪 RMS（dBFS），未作绝对声压校准。
            RelativeSplDb = Math.Round(rmsDb, 1),
            HasTimingReference = delay.HasValue,
            TimingNote = delay.HasValue ? "相对左前定位音的主峰估计，未校正时钟漂移" : "未启用定位音，无法比较到达差",
            AcousticDelayMs = Math.Round(delay ?? 0, 2),
            IsUsable = usable,
            Quality = !usable ? "NeedsRetake" : (snr < 25 ? "Usable" : "Good"),
            RawCalibrated = cal,
            SmoothCalibrated = smoothed,
            TimeDomain = tdReport
        };
    }

    /// <summary>日常 5 秒快扫：跳过繁琐底噪自检，用 2.0s 短扫频快速刷新主箱并对比基准指纹。</summary>
    public async Task<Dictionary<string, SpeakerChannelMeasurement>> QuickDailyScanAsync(
        string outputDeviceId,
        string inputDeviceId,
        SpeakerLayoutSpec layout,
        RoomConfig room,
        CalibrationProfile? calibration,
        double safeAmplitude,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        var results = new Dictionary<string, SpeakerChannelMeasurement>(StringComparer.OrdinalIgnoreCase);
        var mains = layout.Channels.Where(c => c.Id is "FL" or "FR").ToList();
        if (mains.Count == 0 && layout.Channels.Count > 0) mains.Add(layout.Channels[0]);
        foreach (var ch in mains)
        {
            progress?.Invoke($"快扫 {ch.Name} (2 秒)…");
            var m = await MeasureChannelAsync(
                outputDeviceId, inputDeviceId, ch, room.WiringMode, room.SoundcardChannels,
                calibration, safeAmplitude, useTimingRef: false, lfeSplitFromStereo: false,
                ct: ct, roomContext: room, sweepSecondsOverride: 2.0);
            results[ch.Id] = m;
        }
        return results;
    }
}
