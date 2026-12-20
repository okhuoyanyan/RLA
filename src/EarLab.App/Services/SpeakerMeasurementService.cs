using EarLab.App.Audio;
using EarLab.Dsp;
using NAudio.CoreAudioApi;

namespace EarLab.App.Services;

public sealed record RoomLevelCheckResult(
    bool Ok,
    double NoiseFloorDb,
    double SuggestedAmplitude,
    double SnrDb,
    string Message);

public sealed class RoomSceneSnapshot
{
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
    public string TargetId { get; set; } = "harman_room";
    public Dictionary<string, double> ToneSliderGains { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<EqBand>> ChannelEqs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool HasData { get; set; }
}

public sealed class SpeakerSessionData
{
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
    public string TargetId { get; set; } = "harman_room";
    public string SelectedChannelView { get; set; } = "ALL";
    public string ActiveToneGroup { get; set; } = "人声";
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
        catch
        {
            return (48000, 2);
        }
    }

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
        int chCount = Math.Max(2, Math.Min(devCh, Math.Max(2, requestedSoundcardChannels)));
        if (devCh > requestedSoundcardChannels && channel.WaveChannelIndex >= requestedSoundcardChannels)
            chCount = devCh;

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
            int targetIdx = Math.Clamp(channel.WaveChannelIndex, 0, chCount - 1);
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
        int chCount = Math.Max(2, Math.Min(devCh, Math.Max(2, soundcardChannels)));

        // 前 0.9s 纯静音测房间底噪，后 0.9s 发带限 500–2000Hz 柔和粉噪试探房间声压
        int silenceSamples = (int)(fs * 0.9);
        var probe = SweepSignal.GeneratePinkNoise(fs, 0.9, seed: 8812, rms: 0.055, fadeMs: 25);
        var interleaved = new float[(silenceSamples + probe.Length) * chCount];
        for (int i = 0; i < probe.Length; i++)
            interleaved[(silenceSamples + i) * chCount + 0] = (float)probe[i];

        var (mono, _, capFs, _) = await _audio.RecordPlaybackAsync(outputDeviceId, inputDeviceId, interleaved, fs, chCount, ct);
        if (mono.Length < capFs)
            return new RoomLevelCheckResult(false, -100, 0.14, 0, "未录到有效声音，请确认测量麦克风和音箱已接通并打开音量。");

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
        double snr = Math.Clamp(sigDb - noiseDb, 0, 110);

        if (peakDb > -2)
            return new RoomLevelCheckResult(true, noiseDb, 0.06, snr, $"音量略高（峰值 {peakDb:0.0} dBFS），已自动调低安全扫频增益为 0.06。");
        if (snr < 12)
            return new RoomLevelCheckResult(false, noiseDb, 0.25, snr, $"房间底噪偏大或音箱太轻（当前信噪比仅 {snr:0.0} dB）。请稍微调大音箱物理音量或减少周围噪声后重试。");

        double boostFactor = Math.Clamp(Math.Pow(10, (-14.0 - peakDb) / 20.0), 0.7, 2.2);
        double suggestedAmp = Math.Clamp(0.14 * boostFactor, 0.07, 0.28);
        return new RoomLevelCheckResult(true, noiseDb, suggestedAmp, snr,
            $"底噪 {noiseDb:0.0} dBFS · 试探信噪比 {snr:0.0} dB ✓ 已自动锁定安全扫频幅度 {suggestedAmp:0.00}。");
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
        double sweepSecondsOverride = 0)
    {
        var (fs, devCh) = InspectOutputFormat(outputDeviceId);
        int chCount = Math.Max(2, Math.Min(devCh, Math.Max(2, soundcardChannels)));

        bool isSubRange = channel.IsSubwoofer && !lfeSplitFromStereo;
        double fStart = 20;
        double fEnd = isSubRange ? 220 : Math.Min(20000, fs * 0.45);
        double sweepSec = sweepSecondsOverride > 0.5 ? sweepSecondsOverride : (isSubRange ? 2.2 : 2.8);

        var sweep = SweepSignal.GenerateLogSweep(fs, sweepSec, amplitude, fStart, fEnd, fadeMs: 25);
        bool emitTimingChirp = useTimingRef && channel.Id != "FL";
        double[] chirp = emitTimingChirp ? RoomAcoustics.GenerateAcousticTimingChirp(fs, Math.Min(0.24, amplitude * 1.15)) : Array.Empty<double>();
        int gapSamples = emitTimingChirp ? (int)(fs * 0.18) : 0;
        int leadSilence = (int)(fs * 0.25);

        int totalFrames = leadSilence + chirp.Length + gapSamples + sweep.Length + (int)(fs * 0.15);
        var interleaved = new float[totalFrames * chCount];

        if (emitTimingChirp)
        {
            for (int i = 0; i < chirp.Length; i++)
                interleaved[(leadSilence + i) * chCount + 0] = (float)chirp[i];
        }

        int sweepOffset = leadSilence + chirp.Length + gapSamples;
        if ((wiring == SpeakerWiringMode.VirtualPhantomCenter || wiring == SpeakerWiringMode.VirtualNoCenterNoSub) && channel.Id == "FC")
        {
            for (int i = 0; i < sweep.Length; i++)
            {
                float v = (float)(sweep[i] * 0.7071);
                interleaved[(sweepOffset + i) * chCount + 0] = v;
                interleaved[(sweepOffset + i) * chCount + 1] = v;
            }
        }
        else if (lfeSplitFromStereo || (wiring == SpeakerWiringMode.StereoDacPhysical21 && channel.Id == "LFE"))
        {
            var subSweep = SweepSignal.GenerateLogSweep(fs, 2.4, amplitude, 20, 180, fadeMs: 25);
            for (int i = 0; i < subSweep.Length; i++)
            {
                float v = (float)(subSweep[i] * 0.7071);
                interleaved[(sweepOffset + i) * chCount + 0] = v;
                if (chCount > 1) interleaved[(sweepOffset + i) * chCount + 1] = v;
            }
            sweep = subSweep;
        }
        else
        {
            int idx = Math.Clamp(channel.WaveChannelIndex, 0, chCount - 1);
            for (int i = 0; i < sweep.Length; i++)
                interleaved[(sweepOffset + i) * chCount + idx] = (float)sweep[i];
        }

        var (mono, _, capFs, _) = await _audio.RecordPlaybackAsync(outputDeviceId, inputDeviceId, interleaved, fs, chCount, ct);
        if (mono.Length < capFs)
            throw new InvalidOperationException($"{channel.Name} 未采集到有效音频。");

        // 计算时间零点与脉冲响应到达差
        double acousticDelayMs = 0;
        double[] playbackForDeconv = sweep;
        double[] capturedForDeconv = mono;

        if (capFs != fs)
            playbackForDeconv = ResampleLinear(sweep, fs, capFs);

        if (emitTimingChirp && chirp.Length > 0)
        {
            double[] chirpCap = capFs == fs ? chirp : ResampleLinear(chirp, fs, capFs);
            int chirpIdx = RoomAcoustics.LocateTimingChirpSample(mono, chirpCap);
            if (chirpIdx >= 0)
            {
                int expectedSweepStart = chirpIdx + chirpCap.Length + (int)(capFs * 0.18);
                int sliceStart = Math.Max(0, expectedSweepStart - (int)(capFs * 0.08));
                int sliceLen = Math.Min(mono.Length - sliceStart, playbackForDeconv.Length + (int)(capFs * 0.35));
                if (sliceLen > playbackForDeconv.Length / 2)
                {
                    capturedForDeconv = new double[sliceLen];
                    Array.Copy(mono, sliceStart, capturedForDeconv, 0, sliceLen);
                }
            }
        }

        var irRes = ResponseAnalysis.AnalyzeSweepWithImpulse(capturedForDeconv, playbackForDeconv, capFs, windowMs: 220, irTailMs: 650);
        var raw = irRes.MagnitudeCurve;
        // 低音炮通道只保留 20-250 Hz 有效段，防止扫频终止区产生伪高频
        if (isSubRange || lfeSplitFromStereo)
        {
            raw = raw.Where(p => p.Frequency <= 250).ToList();
        }

        var tdReport = RoomImpulseAnalysis.Analyze(irRes, channel.Id, isSubRange || lfeSplitFromStereo);
        if (roomContext != null && !isSubRange && !lfeSplitFromStereo && roomContext.SpeakerPositions.TryGetValue(channel.Id, out var spkPos))
        {
            var listener = RoomGeometryEngine.GetListenerPosition(roomContext);
            foreach (var r in tdReport.EarlyReflections)
                r.LikelySource = RoomImpulseAnalysis.GuessLikelyReflector(spkPos, listener, r.PathDiffM, roomContext);
        }

        var cal = calibration != null ? CalibrationCurve.Apply(raw, calibration) : raw;
        var smoothed = FrequencyCurve.SmoothFractionalOctave(FrequencyCurve.NormalizeAt(cal), 12);

        double peak = 0, sigSum = 0;
        int nStart = Math.Clamp((int)(capFs * 0.1), 0, mono.Length);
        int nEnd = Math.Clamp((int)(capFs * 0.3), nStart, mono.Length);
        double noiseSum = 0;
        for (int i = nStart; i < nEnd; i++) noiseSum += mono[i] * mono[i];
        for (int i = 0; i < mono.Length; i++)
        {
            peak = Math.Max(peak, Math.Abs(mono[i]));
            sigSum += mono[i] * mono[i];
        }
        double peakDb = 20 * Math.Log10(Math.Max(1e-12, peak));
        double rmsDb = 10 * Math.Log10(Math.Max(1e-24, sigSum / Math.Max(1, mono.Length)));
        double noiseDb = 10 * Math.Log10(Math.Max(1e-24, noiseSum / Math.Max(1, nEnd - nStart)));
        double snr = Math.Clamp(rmsDb - noiseDb, 0, 120);
        bool usable = snr >= 15 && peakDb > -52 && peakDb < -0.1 && smoothed.Count >= 20;

        // 计算 200-2000Hz（低音炮用 40-100Hz）相对参考声压
        double relSpl = smoothed.Where(p => isSubRange ? (p.Frequency >= 40 && p.Frequency <= 100) : (p.Frequency >= 250 && p.Frequency <= 2000))
                                .Select(p => p.ValueDb).DefaultIfEmpty(0).Average();

        return new SpeakerChannelMeasurement
        {
            ChannelId = channel.Id,
            ChannelName = channel.Name,
            SnrDb = Math.Round(snr, 1),
            PeakDb = Math.Round(peakDb, 1),
            RelativeSplDb = Math.Round(relSpl + rmsDb, 1),
            AcousticDelayMs = Math.Round(acousticDelayMs, 2),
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

    private static double[] ResampleLinear(double[] src, int fromRate, int toRate)
    {
        if (fromRate == toRate || src.Length == 0) return src;
        int outLen = Math.Max(1, (int)Math.Round(src.Length * (toRate / (double)fromRate)));
        var dst = new double[outLen];
        double ratio = (double)fromRate / toRate;
        for (int i = 0; i < outLen; i++)
        {
            double pos = i * ratio;
            int idx = (int)pos;
            double frac = pos - idx;
            double a = src[Math.Min(idx, src.Length - 1)];
            double b = src[Math.Min(idx + 1, src.Length - 1)];
            dst[i] = a + (b - a) * frac;
        }
        return dst;
    }
}
