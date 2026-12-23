using System.IO;
using System.Text.RegularExpressions;
using EarLab.Dsp;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace EarLab.App.Audio;

public sealed record AudioDeviceInfo(string Id, string Name, int SampleRate, int Channels)
{
    public override string ToString() => Name;
}

public sealed record MeasurementModeInfo(string Code, string Label, string Detail, bool Experimental)
{
    public override string ToString() => Label;
}

public enum ChannelSide { Left, Right }
public enum CaptureSystemKind { Unknown, Mono, Stereo }

public sealed class MeasurementRequest
{
    public string InputDeviceId { get; set; } = "";
    public string OutputDeviceId { get; set; } = "";
    public ChannelSide Side { get; set; } = ChannelSide.Left;
    /// <summary>auto / sweep / noise</summary>
    public string ModeOverride { get; set; } = "auto";
    public double SweepSeconds { get; set; } = 3.2;
    public double NoiseSeconds { get; set; } = 6.0;
    public double Amplitude { get; set; } = 0.18;
}

public sealed class MeasurementResult
{
    public RigProfile? MeasurementRig { get; set; }
    public ChannelSide Side { get; set; }
    public string ModeCode { get; set; } = "M1";
    public string ModeLabel { get; set; } = "";
    public string OutputDeviceId { get; set; } = "";
    public string OutputDeviceName { get; set; } = "";
    public string InputDeviceId { get; set; } = "";
    public string InputDeviceName { get; set; } = "";
    public int CaptureSampleRate { get; set; }
    public int OutputSampleRate { get; set; }
    public double PeakDb { get; set; }
    /// <summary>仅当预留静音中识别出孤立首样点时记录其原始电平（dBFS）；PeakDb 仍包含其余所有点。</summary>
    public double? ExcludedFirstSampleDb { get; set; }
    /// <summary>450 ms 前导静音的 220–420 ms 去直流、20 Hz–20 kHz RMS（dBFS），仅作诊断。</summary>
    public double? NoiseRms20HzTo20KHzDb { get; set; }
    public double SignalRmsDb { get; set; }
    public double NoiseFloorDb { get; set; }
    public double SnrDb { get; set; }
    public bool Clipping { get; set; }
    public bool HasSignal { get; set; }
    public string Quality { get; set; } = "NeedsRetake"; // Good / Usable / NeedsRetake
    public List<string> Warnings { get; set; } = new();
    public List<CurvePoint> RawUncalibrated { get; set; } = new();
    public List<CurvePoint> RawCalibrated { get; set; } = new();
    public List<CurvePoint> SmoothCalibrated { get; set; } = new();
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string CalibrationName { get; set; } = "未校准";
    private bool _isStereoCapture;
    public bool IsStereoCapture
    {
        // 旧工程没有布尔标记，但保存了双耳 M2 专用的模式名称。
        get => _isStereoCapture || ModeLabel == "双声道同步幅频";
        set => _isStereoCapture = value;
    }
    public string CalibrationSha256 { get; set; } = "";
    // 保留采集或显式重新校准时的有效范围。旧档的 0 表示未知，不能套用新设备的范围。
    public double CalibrationMinHz { get; set; }
    public double CalibrationMaxHz { get; set; }
    public double? RepeatPhaseSpreadP95Deg { get; set; }
    public string? AnalysisMethod { get; set; }
    public List<string> RepeatWavPaths { get; set; } = new();
    public string? WavPath { get; set; }
    /// <summary>M1 扫频得到的复频响相位（相对 1 kHz，单位度；M2 为空）。</summary>
    public List<CurvePoint> PhaseDegrees { get; set; } = new();
    /// <summary>M1 群延迟（ms，相对 1 kHz；仅 100 Hz–10 kHz 报出）。</summary>
    public List<CurvePoint> GroupDelayMs { get; set; } = new();
    /// <summary>M1 时频/CSD 分析网格；M2 为空。</summary>
    public DecayGrid? Decay { get; set; }
    /// <summary>M1 门控 120ms 脉冲响应（峰值归一，采样率=输出采样率）；与原始 WAV 一起用于复核。</summary>
    public List<double> ImpulseResponse { get; set; } = new();
    public string? ImpulseWindow { get; set; }
    public int ImpulsePeakIndex { get; set; }
    /// <summary>本次测量内部自动连测并相干平均的次数（M1 自动测量默认 3 次；单次/旧工程为 1）。</summary>
    public int RepeatCount { get; set; } = 1;
    /// <summary>同位连测（100 Hz–8 kHz）逐点离散度：未执行连测时为 -1。</summary>
    public double RepeatStdMeanDb { get; set; } = -1;
    public double RepeatStdP95Db { get; set; } = -1;
    public double RepeatStdMaxDb { get; set; } = -1;
}

public sealed class CaptureTopologyResult
{
    public bool Detected { get; set; }
    public bool IsStereo { get; set; }
    public bool IsReversed { get; set; }
    public double PeakDb { get; set; }
    public int Channels { get; set; }
    public double LeftRmsDb { get; set; }
    public double RightRmsDb { get; set; }
    public string Message { get; set; } = "";
}

public sealed class LevelCheckResult
{
    public bool HasSignal { get; set; }
    public double PeakDb { get; set; }
    public double RmsDb { get; set; }
    public double NoiseFloorDb { get; set; }
    public int CaptureSampleRate { get; set; }
    public bool PlaybackSucceeded { get; set; }
    public string Message { get; set; } = "";
}

public sealed class SealCheckResult
{
    public bool HasSignal { get; set; }
    public bool Sealed { get; set; }
    public double LowToMidDb { get; set; }
    public double PeakDb { get; set; }
    public string StatusLabel { get; set; } = "";
    public string Message { get; set; } = "";
}

/// <summary>Device enumeration, WASAPI capture/playback and real measurement orchestration.</summary>
public sealed class AudioService
{
    // 在录音开始前按请求中的输入端点取快照，避免异步等待期间切换设备或档案影响结果。
    internal Func<string, RigProfile> RigForInput { get; set; } = _ => new();
    private static readonly Regex Prefix = new(@"^(扬声器|耳机|麦克风|线路输入|立体声混音|Speakers|Headphones|Microphone|Line In|Stereo Mix|Headset)\s*[-–—]?\s*", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public List<AudioDeviceInfo> GetRenderDevices() => Enumerate(DataFlow.Render);
    public List<AudioDeviceInfo> GetCaptureDevices() => Enumerate(DataFlow.Capture);

    private static List<AudioDeviceInfo> Enumerate(DataFlow flow)
    {
        var list = new List<AudioDeviceInfo>();
        using var enumerator = new MMDeviceEnumerator();
        foreach (var d in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            try
            {
                int sr = 48000, ch = 2;
                try { var mf = d.AudioClient.MixFormat; sr = mf.SampleRate; ch = mf.Channels; } catch { }
                list.Add(new AudioDeviceInfo(d.ID, d.FriendlyName, sr, ch));
            }
            catch { }
            finally { d.Dispose(); }
        }
        return list;
    }

    public static string NormalizeDeviceName(string friendlyName)
    {
        string s = friendlyName.Trim();
        int lp = s.LastIndexOf('('), rp = s.LastIndexOf(')');
        if (lp >= 0 && rp > lp) s = s.Substring(lp + 1, rp - lp - 1).Trim();
        else s = Prefix.Replace(s, "").Trim();
        return Regex.Replace(s, @"\s+", " ").ToLowerInvariant();
    }

    public bool IsSameHardware(string outputId, string inputId)
    {
        if (string.IsNullOrEmpty(outputId) || string.IsNullOrEmpty(inputId)) return false;
        var renders = GetRenderDevices(); var captures = GetCaptureDevices();
        var r = renders.FirstOrDefault(d => d.Id == outputId); var c = captures.FirstOrDefault(d => d.Id == inputId);
        if (r == null || c == null) return false;
        return string.Equals(NormalizeDeviceName(r.Name), NormalizeDeviceName(c.Name), StringComparison.OrdinalIgnoreCase);
    }

    public MeasurementModeInfo DescribeMode(string outputId, string inputId, string modeOverride = "auto")
    {
        bool same = IsSameHardware(outputId, inputId);
        if (modeOverride == "sweep")
            return new MeasurementModeInfo("M1", "M1 扫频", same ? "设备名称相符，未验证时钟同步" : "强制扫频，独立时钟可能导致频响和相位误差", !same);
        if (modeOverride == "noise")
            return new MeasurementModeInfo("M2", "M2 独立时钟幅频", "粉红噪声 + Welch 功率谱平均；仅幅频，不依赖共时钟", true);
        if (same) return new MeasurementModeInfo("M1", "M1 同设备扫频", "按设备名推断同设备，未验证时钟同步", false);
        return new MeasurementModeInfo("M2", "M2 独立时钟幅频", "输出与输入为不同硬件；粉红噪声 + Welch 平均（实验性）", true);
    }

    public async Task<LevelCheckResult> CheckLevelAsync(string outputId, string inputId, ChannelSide side, double amplitude, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(outputId) || string.IsNullOrEmpty(inputId))
            return new LevelCheckResult { Message = "请先选择输出与输入设备。" };
        CaptureHandle? cap = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var outDev = enumerator.GetDevice(outputId);
            int outRate = outDev.AudioClient.MixFormat.SampleRate;
            var sine = SweepSignal.GenerateSine(outRate, 1.1, 1000, Math.Clamp(amplitude, 0.005, 0.6));
            var stereo = SweepSignal.ToFloat(sine, side == ChannelSide.Left ? 0 : 1, 2);
            cap = CaptureHandle.Start(enumerator.GetDevice(inputId));
            await Task.Delay(220, ct);
            var play = PlaySamplesAsync(outputId, stereo, outRate, 2, false, ct);
            await play;
            await Task.Delay(300, ct);
            var captured = cap.StopAndReadMono();
            return SingleEarPilot.Analyze(captured, cap.SampleRate, side);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new LevelCheckResult { Message = "试音失败：" + ex.Message };
        }
        finally { cap?.Dispose(); }
    }

    /// <summary>P1 佩戴气密性预检：播放 60 Hz + 1 kHz 复合测试音（1 秒），对比低频与中频耦合能量以判断是否漏气。</summary>
    public async Task<SealCheckResult> CheckSealAsync(string outputId, string inputId, ChannelSide side, double amplitude = 0.08, CalibrationProfile? calibration = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(outputId) || string.IsNullOrEmpty(inputId))
            return new SealCheckResult { StatusLabel = "未就绪", Message = "请先选择输出与人工耳输入设备。" };
        CaptureHandle? cap = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var outDev = enumerator.GetDevice(outputId);
            int outRate = outDev.AudioClient.MixFormat.SampleRate;
            double dur = 1.0;
            int n = (int)(outRate * dur);
            double amp = Math.Clamp(amplitude, 0.01, 0.35);
            var mono = new double[n];
            int fade = Math.Max(1, (int)(outRate * 0.03));
            for (int i = 0; i < n; i++)
            {
                double env = Math.Min(1.0, Math.Min(i, n - 1 - i) / (double)fade);
                mono[i] = amp * env * (0.5 * Math.Sin(2 * Math.PI * 60.0 * i / outRate) + 0.5 * Math.Sin(2 * Math.PI * 1000.0 * i / outRate));
            }
            var stereo = SweepSignal.ToFloat(mono, side == ChannelSide.Left ? 0 : 1, 2);
            cap = CaptureHandle.Start(enumerator.GetDevice(inputId));
            await Task.Delay(220, ct);
            await PlaySamplesAsync(outputId, stereo, outRate, 2, false, ct);
            await Task.Delay(280, ct);
            var captured = cap.StopAndReadMono();
            var (peak, rms, _) = AnalyzeCapture(captured, cap.SampleRate);
            if (peak <= -55 || rms <= -72)
                return new SealCheckResult { HasSignal = false, Sealed = false, PeakDb = peak, StatusLabel = "无信号", Message = "未检测到耳塞声音，请确认耳机插好且放入人工耳。" };
            int sStart = Math.Clamp((int)(cap.SampleRate * 0.25), 0, captured.Length);
            int sLen = Math.Max(0, captured.Length - sStart - (int)(cap.SampleRate * 0.25));
            double p60 = GoertzelDb(captured, sStart, sLen, 60.0 / cap.SampleRate);
            double p1k = GoertzelDb(captured, sStart, sLen, 1000.0 / cap.SampleRate);
            if (calibration != null)
            {
                p60 = CalibrationCurve.Apply(new[] { new CurvePoint(60, p60) }, calibration)[0].ValueDb;
                p1k = CalibrationCurve.Apply(new[] { new CurvePoint(1000, p1k) }, calibration)[0].ValueDb;
            }
            double diff = p60 - p1k;
            bool ok = diff >= -7.5;
            string label = diff >= -4.0 ? "气密良好" : diff >= -7.5 ? "基本密封" : "疑似漏气";
            string msg = ok
                ? $"气密性正常（60 Hz 相对 1 kHz：{diff:+0.0;-0.0;0.0} dB），可直接开始测量。"
                : $"低频偏弱（60 Hz 相对 1 kHz：{diff:+0.0;-0.0;0.0} dB），可能存在漏气。建议换更大耳塞套或重新压紧。";
            return new SealCheckResult { HasSignal = true, Sealed = ok, LowToMidDb = diff, PeakDb = peak, StatusLabel = label, Message = msg };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new SealCheckResult { StatusLabel = "检测失败", Message = "气密性检测失败：" + ex.Message };
        }
        finally { cap?.Dispose(); }
    }

    private static double GoertzelDb(double[] data, int start, int len, double freqNorm)
    {
        if (len < 64 || start + len > data.Length) return -120;
        double w = 2 * Math.PI * freqNorm, cw = Math.Cos(w), coeff = 2 * cw, s1 = 0, s2 = 0;
        for (int i = 0; i < len; i++)
        {
            double win = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Math.Max(1, len - 1));
            double s0 = data[start + i] * win + coeff * s1 - s2;
            s2 = s1; s1 = s0;
        }
        double mag = Math.Sqrt(Math.Max(0, s1 * s1 + s2 * s2 - coeff * s1 * s2)) / Math.Max(1, len / 2.0);
        return 20 * Math.Log10(Math.Max(1e-12, mag));
    }

    public async Task<MeasurementResult> MeasureAsync(MeasurementRequest req, CalibrationProfile? calibration, IProgress<string>? progress = null, CancellationToken ct = default, IReadOnlyList<EqBand>? playbackEq = null)
    {
        if (string.IsNullOrEmpty(req.InputDeviceId) || string.IsNullOrEmpty(req.OutputDeviceId)) throw new InvalidOperationException("请先选择输入与输出设备。");
        var rig = RigForInput(req.InputDeviceId);
        var mode = DescribeMode(req.OutputDeviceId, req.InputDeviceId, req.ModeOverride);
        progress?.Report(mode.Code == "M1" ? "准备同设备扫频…" : "准备独立时钟幅频测量…");
        var result = mode.Code == "M1"
            ? await MeasureSweepAsync(req, calibration, mode, progress, ct, playbackEq)
            : await MeasureNoiseAsync(req, calibration, mode, progress, ct, playbackEq);
        result.MeasurementRig = rig;
        return result;
    }

    /// <summary>仅供用户选择双人工耳后调用。左右试音使用相同电平，分别采集两路输入。</summary>
    public async Task<CaptureTopologyResult> DetectCaptureTopologyAsync(string outputId, string inputId, double amplitude = 0.05, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(outputId) || string.IsNullOrEmpty(inputId))
                return new CaptureTopologyResult { Message = "请先选择输出与输入设备。" };
            using var enumerator = new MMDeviceEnumerator();
            using var outDev = enumerator.GetDevice(outputId);
            int rate = outDev.AudioClient.MixFormat.SampleRate;
            var tones = StereoProbe.Generate(rate,amplitude);
            async Task<(double[][] Data,int Rate)> Record(int side)
            {
                ct.ThrowIfCancellationRequested();
                using var cap = CaptureHandle.Start(enumerator.GetDevice(inputId));
                if(cap.Channels<2) throw new InvalidOperationException("当前只有一路采集输入，请选择单耳轮流测试。");
                await Task.Delay(220,ct);
                await PlaySamplesAsync(outputId,SweepSignal.ToFloat(tones,side,2),rate,2,false,ct);
                await Task.Delay(300,ct);
                var data=cap.StopAndReadChannels();
                if(data.Take(2).Any(x=>x.Any(v=>Math.Abs(v)>=0.84)))
                    throw new InvalidOperationException("试音输入过强，已停止。请降低音量。");
                return (data,cap.SampleRate);
            }
            var left=await Record(0);
            var right=await Record(1);
            ct.ThrowIfCancellationRequested();
            if(left.Rate!=right.Rate) return new CaptureTopologyResult { Message="采集格式改变，请重新检查设备。" };
            return StereoProbe.Analyze(left.Data,right.Data,left.Rate);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new CaptureTopologyResult { Message="左右通道识别失败：" + ex.Message }; }
    }
    /// <summary>
    /// 真双声道人工耳系统：同一个已知粉红噪声样本同时送给左右输出通道，采集两个通道后各自做 Welch 分析、校准和独立质量判定。
    /// 不用于单声道系统（那种系统会把同一麦克风复制到两个通道，必须保留左右依次测量）。画质结论来自两路独立的耳塞耦合响应，不是复制。
    /// </summary>
    public async Task<(MeasurementResult Left, MeasurementResult Right)> MeasureStereoAsync(MeasurementRequest req, CalibrationProfile? calibration, IProgress<string>? progress = null, CancellationToken ct = default, IReadOnlyList<EqBand>? playbackEq = null, CalibrationProfile? rightCalibration = null)
    {
        if (string.IsNullOrEmpty(req.InputDeviceId) || string.IsNullOrEmpty(req.OutputDeviceId)) throw new InvalidOperationException("请先选择输入与输出设备。");
        var rig = RigForInput(req.InputDeviceId);
        CaptureHandle? cap = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var outDev = enumerator.GetDevice(req.OutputDeviceId);
            using var inDev = enumerator.GetDevice(req.InputDeviceId);
            string outName = outDev.FriendlyName, inName = inDev.FriendlyName;
            int outFs = outDev.AudioClient.MixFormat.SampleRate;
            double seconds = Math.Clamp(req.NoiseSeconds, 4.0, 10.0);
            double ampRms = Math.Clamp(req.Amplitude * 0.26, 0.0, 0.07);
            var noise = SweepSignal.GeneratePinkNoise(outFs, seconds, 20261216, ampRms);
            var playNoise = playbackEq is { Count: > 0 } ? NormalizePostEqLevel(noise, EqTimeDomain.Apply(noise, playbackEq, outFs)) : noise;
            var both = new float[noise.Length * 2];
            for (int i = 0; i < noise.Length; i++) { float v = (float)playNoise[i]; both[i * 2] = v; both[i * 2 + 1] = v; }
            cap = CaptureHandle.Start(inDev);
            if (cap.Channels < 2) throw new InvalidOperationException("当前输入设备只提供 1 个采集通道，不能做双耳同时测量。请回到单声道测量流程或换用双通道人工耳。");
            await Task.Delay(450, ct);
            progress?.Report("正在同时播放左右粉红噪声并双耳同步采集…");
            await PlaySamplesAsync(req.OutputDeviceId, both, outFs, 2, false, ct);
            await Task.Delay(300, ct);
            progress?.Report("正在分别计算左右耳 Welch 功率谱并校准…");
            var data = cap.StopAndReadChannels();
            if (data.Length < 2) throw new InvalidOperationException("没有读到两个采集通道的数据，请确认双声道人工耳设备。");
            var leftRaw = ResponseAnalysis.AnalyzeWelchNoise(data[0], cap.SampleRate, noise, outFs);
            var rightRaw = ResponseAnalysis.AnalyzeWelchNoise(data[1], cap.SampleRate, noise, outFs);
            var mode = new MeasurementModeInfo("M2", "双声道同步幅频", "左右耳同时采集 · 粉红噪声 + Welch 平均", true);
            req.Side = ChannelSide.Left; var left = BuildResult(req, mode, leftRaw, data[0], calibration, outFs, outName, inName, cap.SampleRate);
            req.Side = ChannelSide.Right; var right = BuildResult(req, mode, rightRaw, data[1], rightCalibration, outFs, outName, inName, cap.SampleRate);
            if (leftRaw.Count == 0) left.Warnings.Add(NoiseAlignmentWarning);
            if (rightRaw.Count == 0) right.Warnings.Add(NoiseAlignmentWarning);
            left.IsStereoCapture = right.IsStereoCapture = true;
            left.MeasurementRig = right.MeasurementRig = rig;
            return (left, right);
        }
        finally { cap?.Dispose(); }
    }
    private async Task<MeasurementResult> MeasureSweepAsync(MeasurementRequest req, CalibrationProfile? calibration, MeasurementModeInfo mode, IProgress<string>? progress, CancellationToken ct, IReadOnlyList<EqBand>? playbackEq)
    {
        CaptureHandle? cap = null;
        string outName = "", inName = "";
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var outDev = enumerator.GetDevice(req.OutputDeviceId);
            var inDev = enumerator.GetDevice(req.InputDeviceId);
            outName = outDev.FriendlyName; inName = inDev.FriendlyName;
            cap = CaptureHandle.Start(inDev);
            int fs = cap.SampleRate;
            double seconds = Math.Clamp(req.SweepSeconds, 1.5, 7.0);
            double amp = Math.Clamp(req.Amplitude, 0.01, 0.45);
            var sweep = SweepSignal.GenerateLogSweep(fs, seconds, amp);
            var playSweep = playbackEq is { Count: > 0 } ? NormalizePostEqLevel(sweep, EqTimeDomain.Apply(sweep, playbackEq, fs)) : sweep;
            var stereo = SweepSignal.ToFloat(playSweep, req.Side == ChannelSide.Left ? 0 : 1, 2);
            await Task.Delay(450, ct);
            progress?.Report("正在播放扫频并采集…");
            var playTask = PlaySamplesAsync(req.OutputDeviceId, stereo, fs, 2, false, ct);
            await Task.Delay(280, ct);
            await playTask;
            await Task.Delay(320, ct);
            progress?.Report("正在反卷积与校准…");
            var captured = cap.StopAndReadMono();
            var detail = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(captured, sweep, fs, 120);
            var result = BuildResult(req, mode, detail.MagnitudeDb, captured, calibration, fs, outName, inName, fs, SweepMethod(detail));
            if (detail.ValidTailSamples < .089 * fs)
            {
                result.Quality = "NeedsRetake";
                result.Warnings.Add("质量：本次扫频缺少有效主峰或完整尾音，无法可靠分析时域。请检查采集设备。");
                return result;
            }
            if (mode.Experimental)
                result.Warnings.Add("强制跨设备扫频可能存在时钟漂移，无法从标称采样率确认相位准确度。");
            result.PhaseDegrees = detail.PhaseDegrees; result.GroupDelayMs = detail.GroupDelayMs; result.Decay = detail.Decay;
            result.ImpulseResponse = detail.ImpulseResponse; result.ImpulsePeakIndex = detail.ImpulsePeakIndex;
            result.ImpulseWindow = Services.CsdInput.HannWindow;
            result.WavPath = SaveRawWav(req.Side, captured, fs);
            return result;
        }
        finally { cap?.Dispose(); }
    }

    private const string NoiseAlignmentWarning = "质量：未能连续匹配播放的粉红噪声。请检查输入通道、录音中断及设备时钟后重测。";

    private async Task<MeasurementResult> MeasureNoiseAsync(MeasurementRequest req, CalibrationProfile? calibration, MeasurementModeInfo mode, IProgress<string>? progress, CancellationToken ct, IReadOnlyList<EqBand>? playbackEq)
    {
        CaptureHandle? cap = null;
        string outName = "", inName = "";
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var outDev = enumerator.GetDevice(req.OutputDeviceId);
            var inDev = enumerator.GetDevice(req.InputDeviceId);
            outName = outDev.FriendlyName; inName = inDev.FriendlyName;
            int outFs = outDev.AudioClient.MixFormat.SampleRate;
            double seconds = Math.Clamp(req.NoiseSeconds, 4.0, 10.0);
            // 噪声有较高峰值因数：按幅度取较小 RMS，避免输入接近满刻度；足够的 SNR 由前导静音底噪单独估计。
            double ampRms = Math.Clamp(req.Amplitude * 0.26, 0.008, 0.07);
            var noise = SweepSignal.GeneratePinkNoise(outFs, seconds, 20261216, ampRms);
            var playNoise = playbackEq is { Count: > 0 } ? NormalizePostEqLevel(noise, EqTimeDomain.Apply(noise, playbackEq, outFs)) : noise;
            var stereo = SweepSignal.ToFloat(playNoise, req.Side == ChannelSide.Left ? 0 : 1, 2);
            cap = CaptureHandle.Start(inDev);
            await Task.Delay(450, ct);
            progress?.Report("正在播放已知粉红噪声（独立时钟幅频）…");
            var playTask = PlaySamplesAsync(req.OutputDeviceId, stereo, outFs, 2, false, ct);
            await playTask;
            await Task.Delay(300, ct);
            progress?.Report("正在计算 Welch 功率谱并校准…");
            var captured = cap.StopAndReadMono();
            var raw = ResponseAnalysis.AnalyzeWelchNoise(captured, cap.SampleRate, noise, outFs);
            var result = BuildResult(req, mode, raw, captured, calibration, outFs, outName, inName, cap.SampleRate);
            if (raw.Count == 0) result.Warnings.Add(NoiseAlignmentWarning);
            return result;
        }
        finally { cap?.Dispose(); }
    }

    internal const string StandardSweepMethod = "sweep-gate-v2";
    internal const string ExtendedSweepMethod = "sweep-gate-v3-bass300";

    internal static string SweepMethod(SweepTimeAnalysis detail) =>
        detail.ExtendedBassWindow ? ExtendedSweepMethod : StandardSweepMethod;

    private MeasurementResult BuildResult(MeasurementRequest req, MeasurementModeInfo mode, List<CurvePoint> raw, double[] captured, CalibrationProfile? calibration, int outRate, string outName, string inName, int captureRate, string analysisMethod = "welch-psd-v2")
    {
        var result = new MeasurementResult
        {
            Side = req.Side, ModeCode = mode.Code, ModeLabel = mode.Label, OutputDeviceId = req.OutputDeviceId, OutputDeviceName = outName,
            InputDeviceId = req.InputDeviceId, InputDeviceName = inName, OutputSampleRate = outRate, CaptureSampleRate = captureRate,
            RawUncalibrated = raw.Select(p => new CurvePoint(p.Frequency, p.ValueDb)).ToList(),
            CalibrationName = calibration?.Name ?? "未校准",
            AnalysisMethod = analysisMethod
        };
        ApplyCalibrationAndQuality(result, calibration, captured, hasSilentLeadIn: true);
        result.Warnings.Insert(0, $"{mode.Label} · {outName} → {inName}");
        return result;
    }

    public void ApplyCalibrationAndQuality(MeasurementResult result, CalibrationProfile? calibration, double[]? captured = null,
        bool hasSilentLeadIn = false)
    {
        result.RawCalibrated = FrequencyCurve.EnsureSorted(CalibrationCurve.Apply(result.RawUncalibrated, calibration));
        result.SmoothCalibrated = FrequencyCurve.SmoothFractionalOctaveOnGrid(result.RawCalibrated, 24);
        result.CalibrationName = calibration?.Name ?? "未校准";
        result.CalibrationSha256 = calibration?.Sha256 ?? "";
        result.CalibrationMinHz = calibration?.Points.FirstOrDefault()?.Frequency ?? 0;
        result.CalibrationMaxHz = calibration?.Points.LastOrDefault()?.Frequency ?? 0;
        result.Warnings.RemoveAll(w => w.StartsWith("校准范围：", StringComparison.Ordinal));
        if (calibration != null && result.RawCalibrated.Count > 0 &&
            (result.CalibrationMinHz > result.RawCalibrated[0].Frequency + .001 ||
             result.CalibrationMaxHz < result.RawCalibrated[^1].Frequency - .001))
            result.Warnings.Add($"校准范围：{result.CalibrationMinHz:0.#}–{result.CalibrationMaxHz:0.#} Hz。范围外仅保留未校准值。");
        if (captured == null) return;
        var (peak, rms, noise, excludedDb, bandDb) = AnalyzeMeasurementCapture(captured, result.CaptureSampleRate, hasSilentLeadIn);
        result.ExcludedFirstSampleDb = excludedDb;
        result.NoiseRms20HzTo20KHzDb = bandDb;
        result.PeakDb = peak; result.SignalRmsDb = rms; result.NoiseFloorDb = noise; result.SnrDb = Math.Clamp(rms - noise, 0, 120);
        result.Clipping = peak >= -0.05; result.HasSignal = peak > -55 && rms > -72;
        result.Warnings.RemoveAll(w => w.StartsWith("质量：", StringComparison.Ordinal) || w.StartsWith("· 质量", StringComparison.Ordinal) || w.StartsWith("提示：40 Hz", StringComparison.Ordinal));
        if (result.ExcludedFirstSampleDb is double first)
            result.Warnings.Add($"质量：前导静音首样点为孤立尖峰（{first:0.000} dBFS），仅此点未计入峰值，原始录音保留。");
        if (result.Clipping) result.Warnings.Add("质量：采集接近满刻度/削波，请降低输出电平后重测。");
        if (!result.HasSignal) result.Warnings.Add("质量：输入信号过弱，请检查人工耳连接与输出电平。");
        if (result.HasSignal && result.SnrDb < 20) result.Warnings.Add($"质量：信噪比偏低（{result.SnrDb:0.0} dB）。");
        if (calibration == null) result.Warnings.Add("质量：未加载人工耳校准，仅可作探索曲线。");
        bool shapeOk = CurveLooksPlausible(result.RawCalibrated);
        if (!shapeOk) result.Warnings.Add("质量：曲线幅值异常（常见于输入耦合弱/高频噪声/时钟失配），本次不可作为正式拟合依据。");
        if (result.HasSignal && result.RawCalibrated.Count > 50)
        {
            double v40 = FrequencyCurve.InterpolateLog(result.RawCalibrated, 40);
            double v500 = FrequencyCurve.InterpolateLog(result.RawCalibrated, 500);
            double drop = v40 - v500;
            if (drop < -9.0) result.Warnings.Add($"提示：40 Hz 相对 500 Hz 低 {Math.Abs(drop):0.0} dB，入耳耳机请确认人工耳塞套已密封压紧。");
        }
        result.Quality = (!result.HasSignal || result.Clipping || !shapeOk || result.SnrDb < 20) ? "NeedsRetake" : (result.SnrDb < 30 || peak < -34 ? "Usable" : "Good");
    }

    private static bool CurveLooksPlausible(List<CurvePoint> curve)
    {
        if (curve.Count < 100) return false;
        var inBand = curve.Where(p => p.Frequency >= 80 && p.Frequency <= 10000 && double.IsFinite(p.ValueDb)).Select(p => p.ValueDb).OrderBy(v => v).ToList();
        if (inBand.Count < 50) return false;
        double lo = inBand[(int)(inBand.Count * 0.05)], hi = inBand[(int)(inBand.Count * 0.95) - 1];
        return (hi - lo) < 45 && hi < 65 && lo > -75;
    }

    private static double[] NormalizePostEqLevel(double[] orig, double[] filtered)
    {
        if (filtered.Length == 0 || orig.Length == 0) return filtered;
        double sumO = 0, sumF = 0, peakF = 0;
        for (int i = 0; i < orig.Length; i++) sumO += orig[i] * orig[i];
        for (int i = 0; i < filtered.Length; i++)
        {
            double v = filtered[i];
            sumF += v * v;
            double a = Math.Abs(v);
            if (a > peakF) peakF = a;
        }
        double rmsO = Math.Sqrt(sumO / orig.Length);
        double rmsF = Math.Sqrt(sumF / filtered.Length);
        if (rmsF < 1e-12 || peakF < 1e-12) return filtered;
        double scale = Math.Min(rmsO / rmsF, 0.88 / peakF);
        if (Math.Abs(scale - 1.0) < 1e-4) return filtered;
        var scaled = new double[filtered.Length];
        for (int i = 0; i < filtered.Length; i++) scaled[i] = filtered[i] * scale;
        return scaled;
    }

    private static (double peak, double rms, double noise) AnalyzeCapture(double[] captured, int sampleRate)
    {
        var (peak, rms, noise, _, _) = AnalyzeMeasurementCapture(captured, sampleRate, hasSilentLeadIn: false);
        return (peak, rms, noise);
    }

    /// <summary>
    /// 播放前先预留 450 ms 静音采集：跳过前 220 ms USB 麦克风开启/DC 瞬态冲击，用 220–420 ms 稳态静默估计底噪，
    /// 再用稳态播放段估计信号 RMS。
    /// </summary>
    private static (double peak, double rms, double noise, double? excludedDb, double? bandDb)
        AnalyzeMeasurementCapture(double[] captured, int sampleRate, bool hasSilentLeadIn)
    {
        if (captured.Length == 0) return (-120, -120, -120, null, null);
        bool reservedSilence = hasSilentLeadIn && sampleRate is >= 8000 and <= 192000;
        sampleRate = Math.Clamp(sampleRate, 8000, 192000);
        static double RmsDb(double[] data, int start, int end)
        {
            start = Math.Clamp(start, 0, data.Length); end = Math.Clamp(end, start, data.Length);
            if (end <= start) return -120;
            double sum = 0; for (int i = start; i < end; i++) sum += data[i] * data[i];
            return 10 * Math.Log10(Math.Max(1e-24, sum / (end - start)));
        }
        int noiseStart = (int)(sampleRate * 0.22);
        int noiseEnd = (int)(sampleRate * 0.42);
        int sigStart = (int)(sampleRate * 0.55);
        int tail = (int)(sampleRate * 0.35);
        int sigEnd = captured.Length - tail;
        bool fullWindow = captured.Length >= (int)(sampleRate * 1.3) && noiseEnd - noiseStart > 512 && sigEnd - sigStart > sampleRate / 2;
        bool excludeFirst = reservedSilence && fullWindow && CaptureDiagnostics.IsIsolatedFirstSample(captured, sampleRate);
        double peak = 0;
        for (int i = excludeFirst ? 1 : 0; i < captured.Length; i++) peak = Math.Max(peak, Math.Abs(captured[i]));
        double peakDb = 20 * Math.Log10(Math.Max(1e-12, peak));
        if (fullWindow)
        {
            double? excludedDb = excludeFirst ? 20 * Math.Log10(Math.Abs(captured[0])) : null;
            double? bandDb = reservedSilence ? CaptureDiagnostics.BandRmsDb(captured.AsSpan(noiseStart, noiseEnd - noiseStart), sampleRate) : null;
            double noisePre = RmsDb(captured, noiseStart, noiseEnd);
            // 使用事先固定的前导区间，避免在前后两段择低引入偏差或把播放尾音当作底噪。
            double sig = RmsDb(captured, sigStart, sigEnd);
            return (peakDb, sig, noisePre, excludedDb, bandDb);
        }
        // 极短采集（异常/测试）回退到块分位估计。
        int block = Math.Max(1, sampleRate / 20);
        int blocks = Math.Max(1, captured.Length / block);
        var blockRms = new List<double>(blocks);
        for (int b = 0; b < blocks; b++)
            blockRms.Add(RmsDb(captured, b * block, Math.Min(captured.Length, (b + 1) * block)));
        blockRms.Sort();
        double fallbackNoise = blockRms[Math.Min(blockRms.Count - 1, Math.Max(0, blockRms.Count / 4))];
        double fallbackSig = blockRms[Math.Min(blockRms.Count - 1, (int)(blockRms.Count * 0.85))];
        return (peakDb, fallbackSig, fallbackNoise, null, null);
    }

    private static string? SaveRawWav(ChannelSide side, double[] samples, int sampleRate)
    {
        try
        {
            string dir = Path.Combine(AppStorage.Root, "captures");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"raw_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{side}.wav");
            using var fs = File.Create(path); using var w = new BinaryWriter(fs);
            int dataLen = samples.Length * 4;
            w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + dataLen); w.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
            w.Write(System.Text.Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)3); w.Write((short)1); w.Write(sampleRate); w.Write(sampleRate * 4); w.Write((short)4); w.Write((short)32);
            w.Write(System.Text.Encoding.ASCII.GetBytes("data")); w.Write(dataLen);
            foreach (double d in samples) w.Write((float)d);
            return path;
        }
        catch { return null; }
    }

    private static WaveFormat CreateMultiChannelFormat(MMDevice device, int sampleRate, int channels)
    {
        try
        {
            var mix = device.AudioClient.MixFormat;
            if (mix.Channels == channels && mix.SampleRate == sampleRate && mix.BitsPerSample == 32 &&
                mix.Encoding is WaveFormatEncoding.IeeeFloat or WaveFormatEncoding.Extensible)
                return mix;
        }
        catch { }
        return WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
    }

    public async Task<(double[] Mono, double[][] AllChannels, int CaptureSampleRate, int OutputSampleRate)> RecordPlaybackAsync(
        string outputDeviceId, string inputDeviceId, float[] interleavedOut, int outRate, int outChannels, CancellationToken ct = default)
    {
        CaptureHandle? cap = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var outDev = enumerator.GetDevice(outputDeviceId);
            using var inDev = enumerator.GetDevice(inputDeviceId);
            cap = CaptureHandle.Start(inDev);
            int capRate = cap.SampleRate;
            await Task.Delay(450, ct);
            await PlaySamplesAsync(outputDeviceId, interleavedOut, outRate, outChannels, false, ct);
            await Task.Delay(380, ct);
            var channels = cap.StopAndReadChannels();
            double[] mono = Array.Empty<double>();
            if (channels.Length > 0)
            {
                int best = 0; double bestE = -1;
                for (int c = 0; c < channels.Length; c++)
                {
                    double e = 0; foreach (double v in channels[c]) e += v * v;
                    if (e > bestE) { bestE = e; best = c; }
                }
                mono = channels[best];
            }
            return (mono, channels, capRate, outRate);
        }
        finally { cap?.Dispose(); }
    }

    public static async Task PlaySamplesAsync(string outputDeviceId, float[] interleaved, int sampleRate, int channels, bool preferExclusive, CancellationToken ct = default)
    {
        await Task.Run(() =>
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(outputDeviceId);
            using var raw = new RawSourceWaveStream(new MemoryStream(FloatBytes(interleaved)), CreateMultiChannelFormat(device, sampleRate, channels));
            Exception? last = null;
            var modes = preferExclusive ? new[] { AudioClientShareMode.Exclusive, AudioClientShareMode.Shared } : new[] { AudioClientShareMode.Shared };
            foreach (var share in modes)
            {
                try
                {
                    using var output = new WasapiOut(device, share, true, 70);
                    using var done = new ManualResetEventSlim(false);
                    output.PlaybackStopped += (_, _) => done.Set();
                    raw.Position = 0;
                    output.Init(raw);
                    ct.ThrowIfCancellationRequested();
                    output.Play();
                    if (!done.Wait(15000, ct)) { output.Stop(); throw new TimeoutException("播放超时。"); }
                    return;
                }
                catch (Exception ex) { last = ex; }
            }
            if (last != null && (uint)last.HResult == 0x8889000Au)
                throw new InvalidOperationException("输出设备被其他播放器独占占用。请暂停/退出它，或把 RLP 改为共享输出后重试。", last);
            throw new InvalidOperationException("WASAPI 播放失败：" + (last?.Message ?? "未知错误"), last);
        }, ct);
    }

    public static float GetInputVolumeScalar(string inputDeviceId)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDevice(inputDeviceId);
            return Math.Clamp(dev.AudioEndpointVolume.MasterVolumeLevelScalar, 0f, 1f);
        }
        catch { return -1f; }
    }

    public static bool TrySetInputVolumeScalar(string inputDeviceId, float scalar)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDevice(inputDeviceId);
            dev.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(scalar, 0.25f, 1.0f);
            return true;
        }
        catch { return false; }
    }

    public static byte[] FloatBytes(float[] interleaved)
    {
        var b = new byte[interleaved.Length * 4];
        Buffer.BlockCopy(interleaved, 0, b, 0, b.Length);
        return b;
    }

    /// <summary>
    /// 测量专用采集句柄：优先以底层 WASAPI 独占模式打开麦克风/人工耳，
    /// 彻底绕过 Windows 11 Voice Clarity（AI 降噪 / 高通滤波 / 噪声门）及各类系统音频增强；
    /// 独占不可用时自动平滑回退共享模式。
    /// </summary>
    private sealed class CaptureHandle : IDisposable
    {
        private readonly MMDevice _device;
        private readonly AudioClient _audioClient;
        private readonly AudioCaptureClient _captureClient;
        private readonly WaveFormat _format;
        private readonly List<double>[] _channelData;
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _pumpTask;
        private bool _stopped;

        public int SampleRate => _format.SampleRate;
        public int Channels => Math.Max(1, _format.Channels);
        public bool IsExclusive { get; }

        private CaptureHandle(MMDevice device, AudioClient audioClient, WaveFormat format, bool isExclusive)
        {
            _device = device;
            _audioClient = audioClient;
            _format = format;
            IsExclusive = isExclusive;
            _captureClient = audioClient.AudioCaptureClient;
            int ch = Math.Max(1, format.Channels);
            _channelData = new List<double>[ch];
            for (int c = 0; c < ch; c++) _channelData[c] = new List<double>(format.SampleRate * 5);
            _pumpTask = Task.Run(PumpLoop);
        }

        public static CaptureHandle Start(MMDevice device, bool preferExclusive = true)
        {
            AudioClient? ac = null;
            WaveFormat? chosenFmt = null;
            bool exclusive = false;

            if (preferExclusive)
            {
                try
                {
                    var probe = device.AudioClient;
                    var mix = probe.MixFormat;
                    int[] rates = new[] { mix.SampleRate, 48000, 44100 }.Distinct().ToArray();
                    // 优先保留设备原生通道数（防止双通道人工耳被降成单声道），并优先更高位深
                    int[] chCounts = mix.Channels >= 2 ? new[] { mix.Channels, 1 } : new[] { 1, 2 };
                    var candidates = new List<WaveFormat>();
                    foreach (int sr in rates)
                    {
                        foreach (int ch in chCounts)
                        {
                            candidates.Add(WaveFormat.CreateIeeeFloatWaveFormat(sr, ch));
                            candidates.Add(new WaveFormat(sr, 24, ch));
                            candidates.Add(new WaveFormat(sr, 16, ch));
                        }
                    }

                    foreach (var cand in candidates)
                    {
                        try
                        {
                            if (!probe.IsFormatSupported(AudioClientShareMode.Exclusive, cand)) continue;
                            long period = 500_000; // 50 ms
                            try
                            {
                                probe.Initialize(AudioClientShareMode.Exclusive, AudioClientStreamFlags.None, period, period, cand, Guid.Empty);
                            }
                            catch (System.Runtime.InteropServices.COMException cex) when ((uint)cex.HResult == 0x88890019u) // AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED
                            {
                                long devPeriod = probe.DefaultDevicePeriod;
                                probe.Initialize(AudioClientShareMode.Exclusive, AudioClientStreamFlags.None, devPeriod, devPeriod, cand, Guid.Empty);
                            }
                            ac = probe;
                            chosenFmt = cand;
                            exclusive = true;
                            break;
                        }
                        catch
                        {
                            try { probe.Dispose(); } catch { }
                            probe = device.AudioClient;
                        }
                    }
                    if (ac == null) { try { probe.Dispose(); } catch { } }
                }
                catch
                {
                    try { ac?.Dispose(); } catch { }
                    ac = null;
                }
            }

            if (ac == null)
            {
                ac = device.AudioClient;
                chosenFmt = ac.MixFormat;
                ac.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None, 500_000, 0, chosenFmt, Guid.Empty);
                exclusive = false;
            }

            ac.Start();
            return new CaptureHandle(device, ac, chosenFmt!, exclusive);
        }

        private static readonly Guid KsSubtypeFloat = new("00000003-0000-0010-8000-00aa00389b71");

        private void PumpLoop()
        {
            int ch = Math.Max(1, _format.Channels);
            int bps = Math.Max(1, _format.BitsPerSample / 8);
            bool isFloat = _format.Encoding == WaveFormatEncoding.IeeeFloat ||
                (_format is WaveFormatExtensible ext && ext.SubFormat == KsSubtypeFloat);
            byte[] tmp = new byte[Math.Max(4096, _audioClient.BufferSize * bps * ch)];

            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    int pkt = _captureClient.GetNextPacketSize();
                    if (pkt <= 0)
                    {
                        Thread.Sleep(4);
                        continue;
                    }
                    var ptr = _captureClient.GetBuffer(out int framesRead, out AudioClientBufferFlags flags);
                    int bytes = framesRead * bps * ch;
                    if (bytes > tmp.Length) tmp = new byte[bytes];
                    bool silent = (flags & AudioClientBufferFlags.Silent) != 0;
                    if (!silent && bytes > 0)
                        System.Runtime.InteropServices.Marshal.Copy(ptr, tmp, 0, bytes);
                    _captureClient.ReleaseBuffer(framesRead);

                    if (framesRead <= 0) continue;
                    lock (_gate)
                    {
                        for (int i = 0; i < framesRead; i++)
                        {
                            for (int c = 0; c < ch; c++)
                            {
                                if (silent) { _channelData[c].Add(0.0); continue; }
                                int off = (i * ch + c) * bps;
                                double v = isFloat
                                    ? BitConverter.ToSingle(tmp, off)
                                    : bps == 2
                                        ? BitConverter.ToInt16(tmp, off) / 32768.0
                                        : bps == 3
                                            ? ((tmp[off] | (tmp[off + 1] << 8) | ((sbyte)tmp[off + 2] << 16)) / 8388608.0)
                                            : BitConverter.ToInt32(tmp, off) / 2147483648.0;
                                _channelData[c].Add(v);
                            }
                        }
                    }
                }
                catch
                {
                    if (_cts.IsCancellationRequested) break;
                    Thread.Sleep(5);
                }
            }
        }

        private double[][] StopCore()
        {
            if (_stopped) return Array.Empty<double[]>();
            _stopped = true;
            _cts.Cancel();
            try { _pumpTask.Wait(600); } catch { }
            try { _audioClient.Stop(); } catch { }
            try { _audioClient.Dispose(); } catch { }
            _cts.Dispose();
            lock (_gate)
            {
                var result = new double[_channelData.Length][];
                for (int c = 0; c < _channelData.Length; c++) result[c] = _channelData[c].ToArray();
                return result;
            }
        }

        public double[] StopAndReadMono()
        {
            var chs = StopCore();
            if (chs.Length == 0 || chs[0].Length == 0) return Array.Empty<double>();
            int best = 0; double bestEnergy = -1;
            for (int c = 0; c < chs.Length; c++)
            {
                double sum = 0;
                var d = chs[c];
                for (int i = 0; i < d.Length; i++) sum += d[i] * d[i];
                if (sum > bestEnergy) { bestEnergy = sum; best = c; }
            }
            return chs[best];
        }

        public double[][] StopAndReadChannels() => StopCore();

        public void Dispose()
        {
            if (!_stopped) StopCore();
            try { _device.Dispose(); } catch { }
        }
    }
}
