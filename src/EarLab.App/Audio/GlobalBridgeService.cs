using System.IO;
using EarLab.Dsp;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace EarLab.App.Audio;

public enum GlobalBridgeState { Stopped, Starting, Running, Error }

public sealed class GlobalBridgeStatus
{
    public GlobalBridgeState State { get; init; } = GlobalBridgeState.Stopped;
    public bool IsRunning => State == GlobalBridgeState.Running;
    public string SourceName { get; init; } = "";
    public string OutputName { get; init; } = "";
    public string OutputMode { get; init; } = "";
    public string FormatText { get; init; } = "";
    public string? Error { get; init; }
    public bool EqEnabled { get; init; } = true;
    public double CapturedSeconds { get; init; }
    public double BufferMs { get; init; }
    public int LatencyMs { get; init; } = 50;
    public double MasterGainDb { get; init; }
    public double BalanceDb { get; init; }
    public bool LimiterEnabled { get; init; } = true;
    public float InputPeakL { get; init; }
    public float InputPeakR { get; init; }
    public float OutputPeakL { get; init; }
    public float OutputPeakR { get; init; }
    public int RecentClipCount { get; init; }
}

/// <summary>
/// 试验性全局音效桥：WASAPI loopback 捕获指定输出端点的系统混音 → 双声道 → 当前 EQ/前置增益 → WASAPI 输出到真实 DAC。
/// 仅 win32 用户态，不安装 APO 或驱动。源设备应是系统“默认播放设备”的虚拟/备用输出端点。
/// 假设 >2 声道源的前两路（FL/FR）代表左右声道；不处理独立环绕、空间音效对象或受保护音频。
/// </summary>
public sealed class GlobalBridgeService : IDisposable
{
    private readonly object _gate = new();
    private readonly object _eqGate = new();
    private WasapiCapture? _capture;
    private WasapiOut? _output;
    private BufferedWaveProvider? _buffer;
    private MMDevice? _captureDevice;
    private MMDevice? _outputDevice;
    private DualEqSampleProvider? _eq;
    private CancellationTokenSource? _startCts;
    private GlobalBridgeState _state = GlobalBridgeState.Stopped;
    private string _sourceId = "", _sourceName = "", _outputId = "", _outputName = "", _outputMode = "", _formatText = "", _error = "";
    private int _captureRate = 48000, _captureChannels = 2, _captureBytesPerSample = 4, _outputRate = 48000;
    private long _capturedBytes;
    private string _eqKey = "";
    private List<EqBand> _bands = new();
    private List<EqBand>? _leftBands;
    private List<EqBand>? _rightBands;
    private double _preamp;
    private double _masterGainDb;
    private double _balanceDb;
    private double _loudnessMatchDb;
    private bool _limiterEnabled = true;
    private bool _eqEnabled = true;
    private int _latencyMs = 50;
    private bool _disposed;
    private bool _stopping;
    private int _version;
    private EqPlaybackSnapshot _snapshot = new();

    public event Action? StateChanged;

    /// <summary>默认优先独占输出以减小混音影响；诊断或部分仅支持共享的虚拟设备可设为 false。</summary>
    public bool PreferExclusive { get; set; } = true;

    public int LatencyMs
    {
        get { lock (_gate) return _latencyMs; }
        set { lock (_gate) _latencyMs = Math.Clamp(value, 20, 120); }
    }

    public GlobalBridgeStatus GetStatus()
    {
        DualEqSampleProvider? eqRef;
        lock (_gate) eqRef = _eq;
        float inL = 0, inR = 0, outL = 0, outR = 0; int clips = 0;
        if (eqRef != null) (inL, inR, outL, outR, clips) = eqRef.ReadAndDecayMeters();
        lock (_gate)
        {
            // _capturedBytes is byte count: IEEE float (32-bit) must not be counted as 16-bit samples.
            double sec = _captureRate > 0 && _captureChannels > 0 ? _capturedBytes / (double)(Math.Max(1, _captureBytesPerSample) * _captureChannels * _captureRate) : 0;
            double buffered = 0;
            try { buffered = _buffer?.BufferedDuration.TotalMilliseconds ?? 0; } catch { }
            return new GlobalBridgeStatus
            {
                State = _state, SourceName = _sourceName, OutputName = _outputName,
                OutputMode = _outputMode, FormatText = _formatText,
                Error = string.IsNullOrEmpty(_error) ? null : _error,
                EqEnabled = _eqEnabled, CapturedSeconds = Math.Max(0, sec), BufferMs = Math.Max(0, buffered),
                LatencyMs = _latencyMs, MasterGainDb = _masterGainDb, BalanceDb = _balanceDb, LimiterEnabled = _limiterEnabled,
                InputPeakL = inL, InputPeakR = inR, OutputPeakL = outL, OutputPeakR = outR, RecentClipCount = clips
            };
        }
    }

    /// <summary>来自会话的当前调音：活动 EQ 频段（支持左右独立）、安全前置增益。运行中调用立即平滑生效。</summary>
    public void UpdateEq(IReadOnlyList<EqBand> bands, double preampDb, IReadOnlyList<EqBand>? leftBands = null, IReadOnlyList<EqBand>? rightBands = null)
    {
        lock (_eqGate)
        {
            _bands = bands.Where(b => b.Enabled).Select(b => b.Clone()).ToList();
            _leftBands = leftBands is { Count: > 0 } ? leftBands.Where(b => b.Enabled).Select(b => b.Clone()).ToList() : null;
            _rightBands = rightBands is { Count: > 0 } ? rightBands.Where(b => b.Enabled).Select(b => b.Clone()).ToList() : null;
            _preamp = preampDb;
            _eqKey = string.Join(";", _bands.Select(b => $"{b.Type}:{b.Frequency:0.###}:{b.GainDb:0.###}:{b.Q:0.####}")) + $"|{preampDb:0.###}|{_outputRate}";
            PushSnapshotLocked();
        }
    }

    public void UpdateDspControls(double masterGainDb, double balanceDb, bool limiterEnabled, double loudnessMatchDb = 0)
    {
        lock (_eqGate)
        {
            _masterGainDb = Math.Clamp(masterGainDb, -12, 6);
            _balanceDb = Math.Clamp(balanceDb, -6, 6);
            _limiterEnabled = limiterEnabled;
            _loudnessMatchDb = Math.Clamp(loudnessMatchDb, -18, 0);
            PushSnapshotLocked();
        }
    }

    private void PushSnapshotLocked()
    {
        var snap = BuildSnapshotLocked();
        _snapshot = snap;
        var eq = _eq;
        if (eq != null)
        {
            eq.UpdateSnapshot(snap);
            if (!_disposed) eq.SetOutput(_eqEnabled ? PlaybackBranch.Current : PlaybackBranch.Bypass);
        }
    }

    public void SetEqEnabled(bool enabled)
    {
        lock (_eqGate)
        {
            _eqEnabled = enabled;
            _eq?.SetOutput(enabled ? PlaybackBranch.Current : PlaybackBranch.Bypass);
        }
    }

    private EqPlaybackSnapshot BuildSnapshotLocked()
    {
        int fs = _outputRate > 0 ? _outputRate : 48000;
        var aL = (_leftBands ?? _bands).Where(b => b.Enabled).Select(b => b.Clone()).ToList();
        var aR = (_rightBands ?? _bands).Where(b => b.Enabled).Select(b => b.Clone()).ToList();
        var avgGrid = FrequencyCurve.CreateLogGrid(240, 100, 8000);
        var fullGrid = FrequencyCurve.CreateLogGrid(480, 20, 20000);
        var eaL = EqMath.EvaluateDbFull(aL, avgGrid, fs);
        var eaR = EqMath.EvaluateDbFull(aR, avgGrid, fs);
        double avgA = _preamp + 0.5 * (eaL.Average() + eaR.Average());
        var fullL = EqMath.EvaluateDbFull(aL, fullGrid, fs);
        var fullR = EqMath.EvaluateDbFull(aR, fullGrid, fs);
        double peakA = _preamp + Math.Max(fullL.Length > 0 ? fullL.Max() : 0.0, fullR.Length > 0 ? fullR.Max() : 0.0);
        double worst = Math.Max(peakA, avgA);
        double trim = Math.Min(0.0, -0.5 - worst);
        double leftBal = _balanceDb > 0 ? Math.Pow(10, -_balanceDb / 20.0) : 1.0;
        double rightBal = _balanceDb < 0 ? Math.Pow(10, _balanceDb / 20.0) : 1.0;
        double masterLin = Math.Pow(10, (_masterGainDb + _loudnessMatchDb) / 20.0);
        return new EqPlaybackSnapshot
        {
            Version = ++_version,
            CurrentLeftBands = aL.ToArray(),
            CurrentRightBands = aR.ToArray(),
            ReferenceLeftBands = Array.Empty<EqBand>(),
            ReferenceRightBands = Array.Empty<EqBand>(),
            CurrentGain = Math.Pow(10, (_preamp + trim) / 20.0) * masterLin,
            ReferenceGain = 0,
            BypassGain = Math.Pow(10, (avgA + trim) / 20.0) * masterLin,
            LeftBalanceLinear = leftBal,
            RightBalanceLinear = rightBal,
            LimiterEnabled = _limiterEnabled,
            HasReference = false
        };
    }

    /// <param name="captureFromInputEndpoint">true = 直接采集 RLA AUDIO Capture 录音端点；false = 采集指定播放端点的 WASAPI loopback。</param>
    public async Task StartAsync(string sourceId, string outputId, CancellationToken ct = default, bool captureFromInputEndpoint = false)
    {
        if (string.IsNullOrEmpty(sourceId) || string.IsNullOrEmpty(outputId)) throw new InvalidOperationException("请选择虚拟源和输出设备。");
        if (string.Equals(sourceId, outputId, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("捕获源与输出不能是同一个设备（会形成回环）。请把系统默认输出选为虚拟声卡，并在这里选真实 DAC。");
        if (_disposed) throw new ObjectDisposedException(nameof(GlobalBridgeService));
        Stop(); // 重复启动前先清理旧会话；Stop 的 StateChanged 可能在 UI 上闪一下，紧接着 Starting
        var startCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate)
        {
            _startCts = startCts;
            _state = GlobalBridgeState.Starting;
            _error = "";
            _sourceId = sourceId; _outputId = outputId;
            _capturedBytes = 0;
            _stopping = false;
        }
        StateChanged?.Invoke();
        WasapiCapture? capture = null;
        WasapiOut? output = null;
        BufferedWaveProvider? buffer = null;
        MMDevice? srcDev = null, outDev = null;
        DualEqSampleProvider? eq = null;
        try
        {
            using var en = new MMDeviceEnumerator();
            srcDev = en.GetDevice(sourceId);
            outDev = en.GetDevice(outputId);
            string srcName = srcDev.FriendlyName, outName = outDev.FriendlyName;
            int outRate = outDev.AudioClient.MixFormat.SampleRate;
            capture = captureFromInputEndpoint ? new WasapiCapture(srcDev, true, 50) : new WasapiLoopbackCapture(srcDev);
            var fmt = capture.WaveFormat;
            if (fmt.Encoding != WaveFormatEncoding.IeeeFloat && fmt.Encoding != WaveFormatEncoding.Extensible)
                throw new InvalidOperationException($"虚拟源返回了不支持的采集格式（{fmt.Encoding}）。请改用 32 位浮点或 PCM 的 WASAPI 播放端点。");
            buffer = new BufferedWaveProvider(fmt) { BufferDuration = TimeSpan.FromSeconds(2), DiscardOnBufferOverflow = true, ReadFully = false };
            var capRef = capture;
            capRef.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded <= 0) return;
                try { buffer.AddSamples(e.Buffer, 0, e.BytesRecorded); Interlocked.Add(ref _capturedBytes, e.BytesRecorded); } catch { }
            };
            capRef.RecordingStopped += (_, e) =>
            {
                bool notify = false;
                lock (_gate)
                {
                    if (_stopping || !ReferenceEquals(_capture, capRef)) return;
                    _state = GlobalBridgeState.Error;
                    _error = e.Exception != null ? "系统声音采集中断：" + e.Exception.Message : "系统声音采集已停止（源设备被移除或重新配置）。";
                    notify = true;
                }
                if (notify) StateChanged?.Invoke();
            };
            capture.StartRecording();
            lock (_gate)
            {
                _capture = capture; _buffer = buffer; _captureDevice = srcDev; _outputDevice = outDev;
                _captureRate = fmt.SampleRate; _captureChannels = Math.Max(1, fmt.Channels); _captureBytesPerSample = Math.Max(1, fmt.BitsPerSample / 8); _outputRate = outRate;
                _sourceName = srcName; _outputName = outName; _formatText = $"{(captureFromInputEndpoint ? "RLA 捕获" : "回环")} {fmt.Channels}ch/{fmt.SampleRate}Hz → 双声道/{outRate}Hz";
            }
            int preDelayMs = Math.Clamp(_latencyMs * 2, 60, 200);
            await Task.Delay(preDelayMs, startCts.Token);
            ISampleProvider samples = new PaddedSampleProvider(buffer.ToSampleProvider());
            int srcChannels = fmt.Channels;
            if (srcChannels != 2) samples = new StereoSampleProvider(samples); // 1ch 复制；>2ch 取前两路 FL/FR
            if (fmt.SampleRate != outRate) samples = new WdlResamplingSampleProvider(samples, outRate);
            lock (_eqGate)
            {
                var snap = BuildSnapshotLocked();
                eq = new DualEqSampleProvider(samples, outRate);
                eq.UpdateSnapshot(snap);
                eq.SetOutput(_eqEnabled ? PlaybackBranch.Current : PlaybackBranch.Bypass);
            }
            Exception? last = null;
            string shareLabel = "";
            int outLat = Math.Clamp(_latencyMs, 20, 120);
            var shareModes = PreferExclusive ? new[] { AudioClientShareMode.Exclusive, AudioClientShareMode.Shared } : new[] { AudioClientShareMode.Shared };
            foreach (var share in shareModes)
            {
                WasapiOut? candidate = null;
                try
                {
                    candidate = new WasapiOut(outDev, share, true, outLat);
                    candidate.Init(eq);
                    candidate.Play();
                    output = candidate;
                    shareLabel = share == AudioClientShareMode.Exclusive ? "独占输出" : "共享输出";
                    last = null;
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (candidate != null) { try { candidate.Dispose(); } catch { } }
                }
            }
            if (output == null)
            {
                if (last != null && (uint)last.HResult == 0x8889000Au)
                    throw new InvalidOperationException("输出设备被其他播放器独占占用。请暂停/退出占用它的播放器，再启动桥接。", last);
                throw new InvalidOperationException("无法打开输出设备：" + (last?.Message ?? "未知错误"), last);
            }
            var outRef = output;
            outRef.PlaybackStopped += (_, e) =>
            {
                bool notify = false;
                lock (_gate)
                {
                    if (_stopping || !ReferenceEquals(_output, outRef)) return;
                    _state = GlobalBridgeState.Error;
                    _error = e.Exception != null ? "输出中断：" + e.Exception.Message : "输出流已停止。";
                    notify = true;
                }
                if (notify) StateChanged?.Invoke();
            };
            lock (_gate)
            {
                _output = output; _eq = eq; _outputMode = $"{shareLabel} · {outRate} Hz"; _state = GlobalBridgeState.Running; _error = "";
            }
            output = null; eq = null;
        }
        catch (OperationCanceledException)
        {
            lock (_gate) { _state = GlobalBridgeState.Stopped; _error = "启动已取消。"; }
            CleanupLocal(ref capture, ref output, ref buffer, ref srcDev, ref outDev, ref eq);
            StateChanged?.Invoke();
            throw;
        }
        catch (Exception ex)
        {
            lock (_gate) { _state = GlobalBridgeState.Error; _error = ex is InvalidOperationException ? ex.Message : "启动桥接失败：" + ex.Message; _capture = null; _output = null; _buffer = null; _eq = null; _captureDevice = null; _outputDevice = null; }
            CleanupLocal(ref capture, ref output, ref buffer, ref srcDev, ref outDev, ref eq);
            StateChanged?.Invoke();
            throw new InvalidOperationException(ex is InvalidOperationException ? ex.Message : "启动桥接失败：" + ex.Message, ex);
        }
        finally
        {
            if (ReferenceEquals(_startCts, startCts)) { _startCts = null; startCts.Dispose(); }
            else startCts.Dispose();
        }
        StateChanged?.Invoke();
    }

    private static void CleanupLocal(ref WasapiCapture? capture, ref WasapiOut? output, ref BufferedWaveProvider? buffer, ref MMDevice? srcDev, ref MMDevice? outDev, ref DualEqSampleProvider? eq)
    {
        if (output != null) { try { output.Stop(); } catch { } try { output.Dispose(); } catch { } output = null; }
        if (capture != null) { try { capture.StopRecording(); } catch { } try { capture.Dispose(); } catch { } capture = null; }
        if (buffer != null) { try { buffer.ClearBuffer(); } catch { } buffer = null; }
        eq = null; try { srcDev?.Dispose(); } catch { } srcDev = null; try { outDev?.Dispose(); } catch { } outDev = null;
    }

    public void Stop()
    {
        WasapiCapture? cap; WasapiOut? outDev; BufferedWaveProvider? buf; MMDevice? sdev, odev; CancellationTokenSource? cts;
        lock (_gate)
        {
            _stopping = true;
            cap = _capture; outDev = _output; buf = _buffer; sdev = _captureDevice; odev = _outputDevice; cts = _startCts;
            _capture = null; _output = null; _buffer = null; _captureDevice = null; _outputDevice = null; _eq = null; _startCts = null;
            _state = GlobalBridgeState.Stopped; _error = ""; _sourceName = ""; _outputName = ""; _formatText = ""; _outputMode = "";
        }
        try { cts?.Cancel(); } catch { }
        if (outDev != null) { try { outDev.Stop(); } catch { } try { outDev.Dispose(); } catch { } }
        if (cap != null) { try { cap.StopRecording(); } catch { } try { cap.Dispose(); } catch { } }
        if (buf != null) { try { buf.ClearBuffer(); } catch { } }
        try { sdev?.Dispose(); } catch { } try { odev?.Dispose(); } catch { }
        cts?.Dispose();
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

/// <summary>把任意采样提供器的欠载补成静音，保证 WASAPI 输出线程始终获得满帧，避免短暂无系统声音就停止。</summary>
internal sealed class PaddedSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    public PaddedSampleProvider(ISampleProvider source) { _source = source; WaveFormat = source.WaveFormat; }
    public WaveFormat WaveFormat { get; }
    public int Read(float[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = _source.Read(buffer, offset + total, count - total);
            if (n <= 0) break;
            total += n;
        }
        if (total < count) Array.Clear(buffer, offset + total, count - total);
        return count;
    }
}