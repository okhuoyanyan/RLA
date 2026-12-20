using System.IO;
using EarLab.Dsp;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace EarLab.App.Audio;

public sealed class PlayerState
{
    public bool HasTrack { get; set; }
    public bool IsPlaying { get; set; }
    public TimeSpan Position { get; set; }
    public TimeSpan Duration { get; set; }
    public string TrackName { get; set; } = "";
    public string FormatText { get; set; } = "";
    public string OutputText { get; set; } = "";
    public bool EqEnabled { get; set; } = true;
    public bool UseReference { get; set; }
    public bool ReferenceAvailable { get; set; }
    public string? Error { get; set; }
    public string PlaylistText { get; set; } = "";
}

internal sealed class EqPlaybackSnapshot
{
    public int Version { get; init; }
    public EqBand[] CurrentLeftBands { get; init; } = Array.Empty<EqBand>();
    public EqBand[] CurrentRightBands { get; init; } = Array.Empty<EqBand>();
    public EqBand[] ReferenceLeftBands { get; init; } = Array.Empty<EqBand>();
    public EqBand[] ReferenceRightBands { get; init; } = Array.Empty<EqBand>();
    public double CurrentGain { get; init; } = 1.0;
    public double ReferenceGain { get; init; } = 1.0;
    public double BypassGain { get; init; } = 1.0;
    public double LeftBalanceLinear { get; init; } = 1.0;
    public double RightBalanceLinear { get; init; } = 1.0;
    public bool LimiterEnabled { get; init; } = true;
    public bool HasReference { get; init; }
}

/// <summary>Local-file audition player with realtime EQ, level-matched bypass and A/B reference branch.</summary>
public sealed class EqPlaybackService : IDisposable
{
    private readonly object _gate = new();
    private readonly List<string> _playlist = new();
    private int _index = -1;
    private MMDevice? _device;
    private WaveStream? _reader;
    private WasapiOut? _output;
    private ISampleProvider? _rootProvider;
    private DualEqSampleProvider? _eqProvider;
    private int _sampleRate = 48000;
    private string _outputDeviceId = "";
    private string _outputText = "";
    private string? _error;
    private bool _eqEnabled = true;
    private bool _useReference;
    private bool _disposed;
    private volatile bool _naturalEnd;
    private List<EqBand> _currentBands = new();
    private List<EqBand>? _currentLeftBands;
    private List<EqBand>? _currentRightBands;
    private double _currentPreamp;
    private List<EqBand>? _referenceBands;
    private double _referencePreamp;
    private double _balanceDb;
    private double _loudnessMatchDb;
    private int _version;
    private EqPlaybackSnapshot _snapshot;
    public event Action? StateChanged;

    public EqPlaybackService() { _snapshot = BuildSnapshot(); }

    public void SetOutputDevice(string? deviceId)
    {
        bool changed;
        lock (_gate)
        {
            changed = !string.Equals(_outputDeviceId, deviceId ?? "", StringComparison.OrdinalIgnoreCase);
            if (changed) { StopLocked(); _outputDeviceId = deviceId ?? ""; _outputText = ""; }
        }
        if (changed) StateChanged?.Invoke();
    }

    public void UpdateEq(IReadOnlyList<EqBand> currentBands, double currentPreamp, IReadOnlyList<EqBand>? referenceBands = null, double referencePreamp = 0,
        IReadOnlyList<EqBand>? leftBands = null, IReadOnlyList<EqBand>? rightBands = null, double balanceDb = 0, double loudnessMatchDb = 0)
    {
        lock (_gate)
        {
            _currentBands = currentBands.Where(b => b.Enabled).Select(b => b.Clone()).ToList();
            _currentLeftBands = leftBands is { Count: > 0 } ? leftBands.Where(b => b.Enabled).Select(b => b.Clone()).ToList() : null;
            _currentRightBands = rightBands is { Count: > 0 } ? rightBands.Where(b => b.Enabled).Select(b => b.Clone()).ToList() : null;
            _currentPreamp = currentPreamp;
            _balanceDb = Math.Clamp(balanceDb, -6, 6);
            _loudnessMatchDb = Math.Clamp(loudnessMatchDb, -18, 0);
            _referenceBands = referenceBands?.Where(b => b.Enabled).Select(b => b.Clone()).ToList();
            _referencePreamp = referencePreamp;
            if (_referenceBands == null) _useReference = false;
            _snapshot = BuildSnapshot();
            if (_eqProvider != null)
            {
                _eqProvider.UpdateSnapshot(_snapshot);
                _eqProvider.SetOutput(_eqEnabled ? (_useReference ? PlaybackBranch.Reference : PlaybackBranch.Current) : PlaybackBranch.Bypass);
            }
        }
        StateChanged?.Invoke();
    }

    public void SetEqEnabled(bool enabled)
    {
        lock (_gate)
        {
            _eqEnabled = enabled;
            if (!enabled) _useReference = false;
            _eqProvider?.SetOutput(enabled ? (_useReference ? PlaybackBranch.Reference : PlaybackBranch.Current) : PlaybackBranch.Bypass);
        }
        StateChanged?.Invoke();
    }

    public void SetUsingReference(bool useReference)
    {
        lock (_gate)
        {
            if (useReference && !_snapshot.HasReference) return;
            _useReference = useReference; if (useReference) _eqEnabled = true;
            _eqProvider?.SetOutput(useReference ? PlaybackBranch.Reference : (_eqEnabled ? PlaybackBranch.Current : PlaybackBranch.Bypass));
        }
        StateChanged?.Invoke();
    }

    public void OpenFiles(IEnumerable<string> paths)
    {
        var files = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) return;
        lock (_gate) { StopLocked(); _playlist.Clear(); _playlist.AddRange(files); _index = 0; _error = null; }
        LoadCurrentAt(TimeSpan.Zero);
        StateChanged?.Invoke();
    }

    public void PlayPause()
    {
        TimeSpan start; bool shouldStart = false;
        lock (_gate)
        {
            if (_output != null && _output.PlaybackState == PlaybackState.Playing) { PauseLocked(); StateChanged?.Invoke(); return; }
            if (_index < 0 || _index >= _playlist.Count) return;
            if (_reader == null || _naturalEnd) start = TimeSpan.Zero;
            else { start = _reader.CurrentTime; if (start >= _reader.TotalTime - TimeSpan.FromMilliseconds(100)) start = TimeSpan.Zero; }
            shouldStart = true;
        }
        if (shouldStart) { LoadCurrentAt(start); StateChanged?.Invoke(); }
    }

    public void Stop()
    {
        lock (_gate) { StopLocked(); }
        StateChanged?.Invoke();
    }

    private void PauseLocked()
    {
        var old = _output; _output = null;
        if (old != null)
        {
            old.PlaybackStopped -= OnPlaybackStopped;
            try { old.Stop(); } catch { }
            try { old.Dispose(); } catch { }
        }
        _eqProvider = null; _rootProvider = null;
        try { _device?.Dispose(); } catch { } _device = null;
    }

    private void StopLocked()
    {
        PauseLocked();
        try { _reader?.Dispose(); } catch { }
        _reader = null; _naturalEnd = false;
    }

    private void LoadCurrentAt(TimeSpan start)
    {
        string path;
        lock (_gate) { if (_index < 0 || _index >= _playlist.Count) return; path = _playlist[_index]; }
        WaveStream? reader = null;
        try
        {
            if (string.IsNullOrEmpty(_outputDeviceId)) throw new InvalidOperationException("请先在测量页或调音页选择输出设备。");
            reader = OpenReader(path);
            if (start > TimeSpan.Zero && start < reader.TotalTime) reader.CurrentTime = start;
            int sr = reader.WaveFormat.SampleRate;
            var provider = reader.ToSampleProvider();
            var eqProvider = new DualEqSampleProvider(BuildStereo(provider), sr);
            eqProvider.UpdateSnapshot(_snapshot);
            eqProvider.SetOutput(_eqEnabled ? (_useReference ? PlaybackBranch.Reference : PlaybackBranch.Current) : PlaybackBranch.Bypass);
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDevice(_outputDeviceId);
            WasapiOut? output = null; Exception? last = null; string text = "";
            foreach (var share in new[] { AudioClientShareMode.Exclusive, AudioClientShareMode.Shared })
            {
                WasapiOut? candidate = null;
                try
                {
                    candidate = new WasapiOut(device, share, true, 80);
                    candidate.Init(eqProvider);
                    candidate.PlaybackStopped += OnPlaybackStopped;
                    candidate.Play();
                    output = candidate; last = null;
                    text = $"{device.FriendlyName} · {(share == AudioClientShareMode.Exclusive ? "独占" : "共享")} · {sr} Hz";
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (candidate != null) { try { candidate.PlaybackStopped -= OnPlaybackStopped; candidate.Dispose(); } catch { } }
                }
            }
            if (output == null) { device.Dispose(); string msg = last != null && (uint)last.HResult == 0x8889000Au ? "输出设备被其他播放器独占占用。请暂停/退出它，或把 RLP 改为共享输出后重试。" : "无法打开输出设备：" + (last?.Message ?? "未知错误"); throw new InvalidOperationException(msg, last); }
            lock (_gate)
            {
                var oldOut = _output; _output = null; if (oldOut != null) oldOut.PlaybackStopped -= OnPlaybackStopped;
                try { oldOut?.Stop(); } catch { }
                try { oldOut?.Dispose(); } catch { }
                try { _reader?.Dispose(); } catch { }
                try { _device?.Dispose(); } catch { }
                _reader = reader; reader = null;
                _device = device; _output = output; _rootProvider = provider; _eqProvider = eqProvider; _sampleRate = sr;
                _outputText = text; _naturalEnd = false; _error = null;
            }
        }
        catch (Exception ex)
        {
            try { reader?.Dispose(); } catch { }
            lock (_gate) { StopLocked(); _error = (ex is InvalidOperationException ? ex.Message : "播放失败：" + ex.Message); _naturalEnd = true; }
        }
    }

    private static WaveStream OpenReader(string path)
    {
        Exception? first = null;
        try { return new MediaFoundationReader(path); } catch (Exception ex) { first = ex; }
        try { return new AudioFileReader(path); } catch (Exception ex) { throw new InvalidOperationException($"无法解码文件（{Path.GetExtension(path)}）：{ex.Message}", first); }
    }

    private static ISampleProvider BuildStereo(ISampleProvider provider) => provider.WaveFormat.Channels == 2 ? provider : new StereoSampleProvider(provider);

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        bool report = false;
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(sender, _output)) return;
            _naturalEnd = true;
            if (e.Exception != null) _error = "播放失败：" + e.Exception.Message;
            report = true;
        }
        if (report) StateChanged?.Invoke();
    }

    public void Next()
    {
        bool ok = false; lock (_gate) { if (_playlist.Count > 0) { _index = (_index + 1) % _playlist.Count; ok = true; } }
        if (ok) { LoadCurrentAt(TimeSpan.Zero); StateChanged?.Invoke(); }
    }

    public void Previous()
    {
        bool ok = false; lock (_gate) { if (_playlist.Count > 0) { _index = (_index - 1 + _playlist.Count) % _playlist.Count; ok = true; } }
        if (ok) { LoadCurrentAt(TimeSpan.Zero); StateChanged?.Invoke(); }
    }

    public void Seek(TimeSpan position)
    {
        lock (_gate)
        {
            if (_reader == null) return;
            try { _reader.CurrentTime = Clamp(position, TimeSpan.Zero, _reader.TotalTime); } catch (Exception ex) { _error = ex.Message; }
        }
        StateChanged?.Invoke();
    }

    private static TimeSpan Clamp(TimeSpan v, TimeSpan lo, TimeSpan hi) => v < lo ? lo : (v > hi ? hi : v);

    public PlayerState GetState()
    {
        lock (_gate)
        {
            var st = new PlayerState
            {
                HasTrack = _reader != null && _index >= 0 && _index < _playlist.Count,
                IsPlaying = _output != null && _output.PlaybackState == PlaybackState.Playing,
                OutputText = _outputText, EqEnabled = _eqEnabled, UseReference = _useReference,
                ReferenceAvailable = _snapshot.HasReference, Error = _error,
                PlaylistText = _playlist.Count == 0 ? "" : $"{(_index + 1)} / {_playlist.Count}",
                FormatText = _reader == null ? "" : FormatWave(_reader.WaveFormat)
            };
            if (_reader != null)
            {
                try { st.Position = _reader.CurrentTime; st.Duration = _reader.TotalTime; } catch { }
                st.TrackName = _index >= 0 && _index < _playlist.Count ? Path.GetFileNameWithoutExtension(_playlist[_index]) : "";
            }
            return st;
        }
    }

    private static string FormatWave(WaveFormat wf)
    {
        string enc = wf.Encoding == WaveFormatEncoding.IeeeFloat ? "float" : (wf.BitsPerSample > 0 ? wf.BitsPerSample + " bit" : wf.Encoding.ToString());
        return $"{wf.SampleRate} Hz · {wf.Channels} ch · {enc}";
    }

    private EqPlaybackSnapshot BuildSnapshot()
    {
        int fs = _sampleRate > 0 ? _sampleRate : 48000;
        var avgGrid = FrequencyCurve.CreateLogGrid(240, 100, 8000);
        var fullGrid = FrequencyCurve.CreateLogGrid(480, 20, 20000);
        var aL = (_currentLeftBands ?? _currentBands).Where(b => b.Enabled).Select(b => b.Clone()).ToList();
        var aR = (_currentRightBands ?? _currentBands).Where(b => b.Enabled).Select(b => b.Clone()).ToList();
        var eaL = EqMath.EvaluateDbFull(aL, avgGrid, fs);
        var eaR = EqMath.EvaluateDbFull(aR, avgGrid, fs);
        double avgA = _currentPreamp + 0.5 * (eaL.Average() + eaR.Average());
        var fullL = EqMath.EvaluateDbFull(aL, fullGrid, fs);
        var fullR = EqMath.EvaluateDbFull(aR, fullGrid, fs);
        double peakA = _currentPreamp + Math.Max(fullL.Length > 0 ? fullL.Max() : 0.0, fullR.Length > 0 ? fullR.Max() : 0.0);
        bool hasRef = _referenceBands != null && _referenceBands.Count > 0;
        double refGainDb = 0, refPeak = -999;
        var b = hasRef ? _referenceBands!.Select(x => x.Clone()).ToList() : new List<EqBand>();
        if (hasRef)
        {
            var eb = EqMath.EvaluateDbFull(b, avgGrid, fs);
            double avgB = _referencePreamp + eb.Average();
            refGainDb = avgA - avgB;
            var fullB = EqMath.EvaluateDbFull(b, fullGrid, fs);
            refPeak = avgA + ((fullB.Length > 0 ? fullB.Max() : 0.0) - eb.Average());
        }
        double worst = Math.Max(Math.Max(peakA, avgA), hasRef ? refPeak : peakA);
        double trim = Math.Min(0.0, -0.5 - worst);
        // 声道平衡仅对更响一侧做衰减（不额外放大以免削波）
        double leftBal = _balanceDb > 0 ? Math.Pow(10, -_balanceDb / 20.0) : 1.0;
        double rightBal = _balanceDb < 0 ? Math.Pow(10, _balanceDb / 20.0) : 1.0;
        return new EqPlaybackSnapshot
        {
            Version = ++_version, CurrentLeftBands = aL.ToArray(), CurrentRightBands = aR.ToArray(),
            ReferenceLeftBands = b.ToArray(), ReferenceRightBands = b.ToArray(),
            CurrentGain = Math.Pow(10, (_currentPreamp + trim + _loudnessMatchDb) / 20.0),
            ReferenceGain = hasRef ? Math.Pow(10, (_referencePreamp + refGainDb + trim + _loudnessMatchDb) / 20.0) : 0,
            BypassGain = Math.Pow(10, (avgA + trim + _loudnessMatchDb) / 20.0),
            LeftBalanceLinear = leftBal, RightBalanceLinear = rightBal,
            LimiterEnabled = true, HasReference = hasRef
        };
    }

    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; StopLocked(); }
    }
}

public enum PlaybackBranch { Current = 0, Reference = 1, Bypass = 2 }

internal sealed class StereoSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _inChannels;
    private float[] _temp = Array.Empty<float>();
    public StereoSampleProvider(ISampleProvider source)
    {
        _source = source; _inChannels = Math.Max(1, source.WaveFormat.Channels);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
    }
    public WaveFormat WaveFormat { get; }
    public int Read(float[] buffer, int offset, int count)
    {
        if (_inChannels == 2) return _source.Read(buffer, offset, count);
        int frames = count / 2; if (frames <= 0) return 0;
        int need = frames * _inChannels;
        if (_temp.Length < need) _temp = new float[need];
        int read = _source.Read(_temp, 0, need);
        int gotFrames = read / _inChannels;
        for (int f = 0; f < gotFrames; f++)
        {
            float l = _temp[f * _inChannels];
            float r = _inChannels >= 2 ? _temp[f * _inChannels + 1] : l;
            buffer[offset + f * 2] = l; buffer[offset + f * 2 + 1] = r;
        }
        return gotFrames * 2;
    }
}

internal sealed class DualEqSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _sampleRate;
    private EqRenderState _state = new();
    private int _appliedVersion = -1;
    private volatile int _mode = (int)PlaybackBranch.Current;
    private int _lastMode = (int)PlaybackBranch.Current;
    private double _fade = 1.0;
    private float _fadeL, _fadeR;
    private float _inPeakL, _inPeakR, _outPeakL, _outPeakR;
    private int _clipCount;
    public DualEqSampleProvider(ISampleProvider source, int sampleRate)
    {
        _source = source; _sampleRate = sampleRate;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
    }
    public WaveFormat WaveFormat { get; }
    public void SetOutput(PlaybackBranch mode) => _mode = (int)mode;
    public void UpdateSnapshot(EqPlaybackSnapshot snapshot) => _state.Snapshot = snapshot;

    public (float InL, float InR, float OutL, float OutR, int Clips) ReadAndDecayMeters()
    {
        var r = (
            Interlocked.Exchange(ref _inPeakL, 0f),
            Interlocked.Exchange(ref _inPeakR, 0f),
            Interlocked.Exchange(ref _outPeakL, 0f),
            Interlocked.Exchange(ref _outPeakR, 0f),
            Interlocked.Exchange(ref _clipCount, 0)
        );
        return r;
    }

    private static double ProcessChain(Biquad[] chain, double x)
    {
        for (int i = 0; i < chain.Length; i++) x = chain[i].Process(x);
        return x;
    }

    private static double SoftLimit(double x, out bool clipped)
    {
        const double thresh = 0.89125; // -1.0 dBFS
        double ax = Math.Abs(x);
        if (ax <= thresh) { clipped = false; return x; }
        clipped = ax >= 0.999;
        double excess = (ax - thresh) / (1.0 - thresh);
        double limited = thresh + (1.0 - thresh) * Math.Tanh(excess);
        return Math.Sign(x) * Math.Min(0.995, limited);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        var snap = _state.Snapshot;
        if (snap == null) return read;
        if (_appliedVersion != snap.Version)
        {
            _state.Build(snap, _sampleRate); _appliedVersion = snap.Version;
            _fade = 1.0; _lastMode = _mode; _fadeL = _fadeR = 0;
        }
        int mode = _mode;
        if (mode != _lastMode) { _lastMode = mode; _fade = 0.0; _fadeL = _state.LastL; _fadeR = _state.LastR; }
        int frames = read / 2;
        double fadeStep = 1.0 / Math.Max(1, _sampleRate * 0.025);
        float inL = 0, inR = 0, outL = 0, outR = 0;
        int clips = 0;
        for (int f = 0; f < frames; f++)
        {
            double l = buffer[offset + f * 2], r = buffer[offset + f * 2 + 1];
            float al = (float)Math.Abs(l), ar = (float)Math.Abs(r);
            if (al > inL) inL = al;
            if (ar > inR) inR = ar;
            double aL = ProcessChain(_state.CurrentL, l) * snap.CurrentGain * snap.LeftBalanceLinear;
            double aR = ProcessChain(_state.CurrentR, r) * snap.CurrentGain * snap.RightBalanceLinear;
            double bL = ProcessChain(_state.ReferenceL, l) * snap.ReferenceGain * snap.LeftBalanceLinear;
            double bR = ProcessChain(_state.ReferenceR, r) * snap.ReferenceGain * snap.RightBalanceLinear;
            double pL = l * snap.BypassGain * snap.LeftBalanceLinear, pR = r * snap.BypassGain * snap.RightBalanceLinear;
            double tL = mode == 2 ? pL : (mode == 1 ? bL : aL);
            double tR = mode == 2 ? pR : (mode == 1 ? bR : aR);
            double oL = tL, oR = tR;
            if (_fade < 1.0)
            {
                _fade = Math.Min(1.0, _fade + fadeStep);
                oL = _fadeL * (1 - _fade) + tL * _fade; oR = _fadeR * (1 - _fade) + tR * _fade;
            }
            if (snap.LimiterEnabled)
            {
                oL = SoftLimit(oL, out bool cL);
                oR = SoftLimit(oR, out bool cR);
                if (cL || cR) clips++;
            }
            else
            {
                if (Math.Abs(oL) >= 0.999 || Math.Abs(oR) >= 0.999) clips++;
                oL = Math.Clamp(oL, -1.0, 1.0);
                oR = Math.Clamp(oR, -1.0, 1.0);
            }
            float aol = (float)Math.Abs(oL), aor = (float)Math.Abs(oR);
            if (aol > outL) outL = aol;
            if (aor > outR) outR = aor;
            _state.LastL = (float)oL; _state.LastR = (float)oR;
            buffer[offset + f * 2] = (float)oL;
            buffer[offset + f * 2 + 1] = (float)oR;
        }
        if (inL > _inPeakL) _inPeakL = inL;
        if (inR > _inPeakR) _inPeakR = inR;
        if (outL > _outPeakL) _outPeakL = outL;
        if (outR > _outPeakR) _outPeakR = outR;
        if (clips > 0) Interlocked.Add(ref _clipCount, clips);
        return read;
    }
}

internal sealed class EqRenderState
{
    public EqPlaybackSnapshot? Snapshot;
    public Biquad[] CurrentL = Array.Empty<Biquad>(), CurrentR = Array.Empty<Biquad>();
    public Biquad[] ReferenceL = Array.Empty<Biquad>(), ReferenceR = Array.Empty<Biquad>();
    public float LastL, LastR;
    public void Build(EqPlaybackSnapshot snap, int fs)
    {
        CurrentL = snap.CurrentLeftBands.Select(b => Biquad.Create(b, fs)).ToArray();
        CurrentR = snap.CurrentRightBands.Select(b => Biquad.Create(b, fs)).ToArray();
        ReferenceL = snap.ReferenceLeftBands.Select(b => Biquad.Create(b, fs)).ToArray();
        ReferenceR = snap.ReferenceRightBands.Select(b => Biquad.Create(b, fs)).ToArray();
        LastL = LastR = 0;
    }
}
