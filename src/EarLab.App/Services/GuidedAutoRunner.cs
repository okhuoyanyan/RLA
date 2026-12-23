using System.IO;
using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

public sealed class AutoLevelOutcome
{
    public bool Success { get; init; }
    public MeasurementResult? Measurement { get; init; }
    /// <summary>双声道系统一次同时测得的右耳结果；单声道流程为 null。</summary>
    public MeasurementResult? RightMeasurement { get; init; }
    public double Amplitude { get; init; }
    public string Message { get; init; } = "";
    public List<string> Attempts { get; init; } = new();
}

public sealed class GuidedFitOutcome
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
    public EqFitResult? Fit { get; init; }
    public string TargetName { get; init; } = "";
    public string VersionName { get; init; } = "";
    public string VersionSource { get; init; } = "";
}

/// <summary>
/// 一键流程的自动电平与拟合：先做低电平试音探测，再自动联动优化麦克风输入增益（防止 100% 满增益放大前级底噪/削波）与播放输出幅度；
/// 最多 4 次正式尝试，测量完成后自动还原原系统麦克风音量，避免影响日常通话软件。
/// </summary>
public static class GuidedAutoRunner
{
    public const double StartAmplitude = 0.05;
    public const double MinAmplitude = 0.012;
    public const double MaxAmplitude = 0.30;
    private const int MaxTrials = 4;
    /// <summary>M1 同设备扫频自动测量默认连续采集 3 次并做相干平均（提升 CSD/群延迟信噪比约 +4.8 dB）。</summary>
    public const int AutoSweepRepeats = 3;

    public static async Task<AutoLevelOutcome> MeasureSideAsync(EarLabSession session, ChannelSide side, Action<string>? progress, CancellationToken ct = default)
    {
        string sideName = side == ChannelSide.Left ? "左耳" : "右耳";
        var log = new List<string>();
        void Log(string s) => log.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " " + s);
        AutoLevelOutcome Fail(string msg, MeasurementResult? m = null, double amp = 0) => new() { Success = false, Message = msg, Measurement = m, Amplitude = amp, Attempts = new List<string>(log) };
        string inIdForRestore = session.InputDeviceId;
        float origMicVol = !string.IsNullOrEmpty(inIdForRestore) ? AudioService.GetInputVolumeScalar(inIdForRestore) : -1f;
        float curMicVol = origMicVol;
        bool micVolChanged = false;
        try
        {
            string outId = session.OutputDeviceId, inId = session.InputDeviceId;
            if (string.IsNullOrEmpty(outId) || string.IsNullOrEmpty(inId)) return Fail("请先连接好耳机和人工耳。");
            var mode = session.Audio.DescribeMode(outId, inId, "auto");
            Log($"side={side} auto-mode={mode.Code} micVol={(origMicVol >= 0 ? origMicVol.ToString("P0") : "N/A")} out={session.RenderDevices.FirstOrDefault(d => d.Id == outId)?.Name} in={session.CaptureDevices.FirstOrDefault(d => d.Id == inId)?.Name}");

            // 1) 低电平提示音探测：自动估算最佳播放幅度与麦克风输入增益
            const double probeAmp = StartAmplitude;
            ct.ThrowIfCancellationRequested();
            progress?.Invoke($"正在确认{sideName}连接…");
            var probe = await session.Audio.CheckLevelAsync(outId, inId, side, probeAmp, ct);
            Log($"pilot#1 amp={probeAmp:0.000} mic={curMicVol:P0} playback={probe.PlaybackSucceeded} signal={probe.HasSignal} peak={probe.PeakDb:0.00} rms={probe.RmsDb:0.00} noise={probe.NoiseFloorDb:0.00}");
            if (!probe.PlaybackSucceeded || !probe.HasSignal) return Fail(probe.Message, null, probeAmp);

            // 以提示音峰值为依据预估正式信号幅度
            double targetTonePeak = mode.Code == "M2" ? -9.5 : -10.0;
            double amplitude = Math.Clamp(probeAmp * Math.Pow(10, (targetTonePeak - probe.PeakDb) / 20.0), MinAmplitude, MaxAmplitude);

            // 若麦克风满增益（>= 92%）且导致所需播放幅度极低（<= 0.025），自动调低至 85% 甜蜜点避开前级底噪爆发并重新探测
            if (curMicVol >= 0.92f && (amplitude <= 0.025 || probe.NoiseFloorDb > -48.0))
            {
                float targetMic = 0.85f;
                if (AudioService.TrySetInputVolumeScalar(inId, targetMic))
                {
                    micVolChanged = true;
                    curMicVol = targetMic;
                    await Task.Delay(120, ct);
                    progress?.Invoke("麦克风增益偏高，正在自动回调至 85% 重新校准…");
                    var reProbe = await session.Audio.CheckLevelAsync(outId, inId, side, probeAmp, ct);
                    Log($"pilot-mic-tune mic={curMicVol:P0} amp={probeAmp:0.000} signal={reProbe.HasSignal} peak={reProbe.PeakDb:0.00} noise={reProbe.NoiseFloorDb:0.00}");
                    if (!reProbe.PlaybackSucceeded || !reProbe.HasSignal) return Fail(reProbe.Message, null, probeAmp);
                    amplitude = Math.Clamp(probeAmp * Math.Pow(10, (targetTonePeak - reProbe.PeakDb) / 20.0), MinAmplitude, MaxAmplitude);
                }
            }

            amplitude = Math.Round(amplitude, 4);
            Log($"pilot targetTonePeak={targetTonePeak:0.0} mic={curMicVol:P0} -> estimated amp={amplitude:0.0000}");

            // 2) 正式采集 + 必要时自动联动调整麦克风增益与输出幅度，最多 4 次。
            MeasurementResult? accepted = null;
            double chosenAmp = amplitude;
            float chosenMicVol = curMicVol;
            for (int attempt = 1; attempt <= MaxTrials; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke(attempt == 1 ? $"正在测量{sideName}…" : "正在自动优化音量/增益并复测…");
                var req = new MeasurementRequest
                {
                    OutputDeviceId = outId, InputDeviceId = inId, Side = side, ModeOverride = "auto",
                    Amplitude = Math.Round(amplitude, 4), SweepSeconds = 2.8, NoiseSeconds = 6.0
                };
                var res = await session.Audio.MeasureAsync(req, session.Calibration, null, ct);
                ct.ThrowIfCancellationRequested();
                Log($"trial#{attempt} amp={amplitude:0.0000} mic={curMicVol:P0} mode={res.ModeCode} quality={res.Quality} peak={res.PeakDb:0.00} rms={res.SignalRmsDb:0.00} noise={res.NoiseFloorDb:0.00} snr={res.SnrDb:0.0} clip={res.Clipping} signal={res.HasSignal} shapeWarn={res.Warnings.Any(w => w.StartsWith("质量：曲线", StringComparison.Ordinal))}");

                // 先处理过高/削波：先降软件播放幅度，已达最低仍过载则自动调低 Windows 麦克风输入音量。
                if (res.Clipping || res.PeakDb > -1.5)
                {
                    double desired = res.ModeCode == "M2" ? -7.0 : -9.0;
                    double factor = Math.Pow(10, (desired - res.PeakDb) / 20.0);
                    double lower = Math.Clamp(amplitude * Math.Min(factor, 0.85), MinAmplitude, amplitude);
                    if (lower < amplitude * 0.95)
                    {
                        Log($"adjust down: peak too hot -> next amp={lower:0.0000}");
                        amplitude = Math.Round(lower, 4); continue;
                    }
                    if (curMicVol > 0.45f)
                    {
                        float nextMic = Math.Max(0.40f, curMicVol - 0.15f);
                        if (AudioService.TrySetInputVolumeScalar(inId, nextMic))
                        {
                            micVolChanged = true; curMicVol = nextMic;
                            Log($"adjust down micVol -> {curMicVol:P0} (keeping amp={amplitude:0.0000})");
                            await Task.Delay(120, ct); continue;
                        }
                    }
                    return Fail("输入信号太强，已自动降到安全下限仍过载。请适当调小耳放/系统音量后重试。", res, amplitude);
                }

                if (SealRetakeMessage(res, sideName) is { } sealMessage)
                {
                    Log($"trial#{attempt} stop: {sealMessage}");
                    return Fail(sealMessage, null, amplitude);
                }

                // 信噪比偏低且麦克风仍处高增益区（>= 92%），优先试降到 85% 避开前级噪声爆发
                if (res.HasSignal && res.SnrDb < 26.0 && curMicVol >= 0.92f && attempt < MaxTrials)
                {
                    if (AudioService.TrySetInputVolumeScalar(inId, 0.85f))
                    {
                        micVolChanged = true; curMicVol = 0.85f;
                        amplitude = Math.Round(Math.Clamp(amplitude * 2.5, MinAmplitude, MaxAmplitude), 4);
                        Log($"adjust micVol down for SNR -> mic={curMicVol:P0} next amp={amplitude:0.0000}");
                        await Task.Delay(120, ct); continue;
                    }
                }

                if (!res.HasSignal || res.PeakDb < -38.0 || res.SnrDb < 20.0)
                {
                    bool weak = !res.HasSignal || res.PeakDb < -38.0;
                    // 剩余空间不足一次最小步进时，走到达上限的处理，不再增加输出。
                    if (amplitude + 0.015 <= MaxAmplitude)
                    {
                        double factor = weak ? (res.PeakDb < -90 ? 3.0 : Math.Clamp(Math.Pow(10, (-10.0 - res.PeakDb) / 20.0), 1.8, 4.0)) : 1.8;
                        double higher = Math.Clamp(amplitude * factor, amplitude + 0.015, MaxAmplitude);
                        Log($"adjust up: weak/noisy -> next amp={higher:0.0000}");
                        amplitude = Math.Round(higher, 4); continue;
                    }
                    if (weak && curMicVol >= 0 && curMicVol < 0.98f)
                    {
                        float nextMic = Math.Min(1.0f, curMicVol + 0.15f);
                        if (AudioService.TrySetInputVolumeScalar(inId, nextMic))
                        {
                            micVolChanged = true; curMicVol = nextMic;
                            Log($"adjust up micVol -> {curMicVol:P0}");
                            await Task.Delay(120, ct); continue;
                        }
                    }
                    return Fail(weak ? "输入信号太弱，已提高到安全上限。请确认耳塞装紧，或稍调高人工耳输入增益后再试。" : "信号底噪偏大。请保持环境安静、把耳塞装紧后再试。", res, amplitude);
                }

                if (res.Quality == "NeedsRetake")
                    return Fail("这次结果不够稳定。请确认耳塞在人工耳里装紧、不要触碰线缆，然后再试一次。", res, amplitude);

                accepted = res; chosenAmp = amplitude; chosenMicVol = curMicVol; break;
            }
            if (accepted == null) return Fail("连续调整后仍未得到稳定结果。请检查耳机连接和耳塞密封后再试。", null, amplitude);

            // 3) 若为 M1 同设备扫频，按已锁定最佳电平自动再补采 2 次（共 3 次），做脉冲响应相干平均与同位稳定性统计，
            //    采集波动与实测段功率比分别保存，重复次数不能证明实际底噪改善。
            if (accepted.ModeCode == "M1" && AutoSweepRepeats > 1)
            {
                var captures = new List<MeasurementResult> { accepted };
                for (int r = 2; r <= AutoSweepRepeats; r++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Invoke($"正在测量{sideName}（第 {r}/{AutoSweepRepeats} 次相干平均）…");
                    var repReq = new MeasurementRequest
                    {
                        OutputDeviceId = outId, InputDeviceId = inId, Side = side, ModeOverride = "sweep",
                        Amplitude = Math.Round(chosenAmp, 4), SweepSeconds = 2.8, NoiseSeconds = 6.0
                    };
                    try
                    {
                        var extra = await session.Audio.MeasureAsync(repReq, session.Calibration, null, ct);
                        ct.ThrowIfCancellationRequested();
                        Log($"repeat#{r}/{AutoSweepRepeats} amp={chosenAmp:0.0000} mic={chosenMicVol:P0} quality={extra.Quality} peak={extra.PeakDb:0.00} snr={extra.SnrDb:0.0} clip={extra.Clipping} signal={extra.HasSignal}");
                        if (extra.AnalysisMethod != accepted.AnalysisMethod)
                        {
                            Log($"repeat#{r} skipped: analysis method {extra.AnalysisMethod} differs from {accepted.AnalysisMethod}");
                            continue;
                        }
                        if (SealRetakeMessage(extra, sideName) is { } sealMessage)
                        {
                            Log($"repeat#{r} stop: {sealMessage}");
                            return Fail(sealMessage, null, chosenAmp);
                        }
                        if (extra.HasSignal && !extra.Clipping && extra.ModeCode == "M1" && extra.Quality != "NeedsRetake" &&
                            extra.CaptureSampleRate == accepted.CaptureSampleRate && extra.OutputSampleRate == accepted.OutputSampleRate &&
                            extra.ImpulseResponse.Count == accepted.ImpulseResponse.Count &&
                            extra.CalibrationSha256 == accepted.CalibrationSha256)
                            captures.Add(extra);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception rx)
                    {
                        Log($"repeat#{r} skipped: {rx.Message}");
                    }
                }

                if (captures.Count >= 2)
                {
                    accepted = MergeSweepRepeats(session, captures);
                    Log($"merged repeats={captures.Count} snr={accepted.SnrDb:0.0} stdMean={accepted.RepeatStdMeanDb:0.00} p95={accepted.RepeatStdP95Db:0.00} max={accepted.RepeatStdMaxDb:0.00}");
                }
            }

            ct.ThrowIfCancellationRequested();
            session.SuggestedMeasureAmplitude = chosenAmp;
            string micNote = micVolChanged ? $" · 麦克风 {origMicVol:P0}→{chosenMicVol:P0}" : "";
            string repNote = accepted.RepeatCount >= 2 ? $" · {accepted.RepeatCount}次平均" : "";
            Log($"ACCEPT side={side} amp={chosenAmp:0.0000} mic={chosenMicVol:P0} repeats={accepted.RepeatCount} quality={accepted.Quality} peak={accepted.PeakDb:0.00} snr={accepted.SnrDb:0.0}");
            progress?.Invoke($"{sideName}测量完成{micNote}{repNote}（SNR {accepted.SnrDb:0.0} dB）");
            return new AutoLevelOutcome { Success = true, Measurement = accepted, Amplitude = chosenAmp, Message = $"{sideName}测量完成{micNote}{repNote}（SNR {accepted.SnrDb:0.0} dB）", Attempts = new List<string>(log) };
        }
        catch (OperationCanceledException)
        {
            Log("cancelled"); return Fail("已取消。");
        }
        catch (Exception ex)
        {
            Log("EXCEPTION " + ex); return Fail("测量时遇到问题：" + ex.Message);
        }
        finally
        {
            if (micVolChanged && origMicVol >= 0 && !string.IsNullOrEmpty(inIdForRestore))
            {
                AudioService.TrySetInputVolumeScalar(inIdForRestore, origMicVol);
                Log($"restored micVol={origMicVol:P0}");
            }
            try { File.AppendAllLines(Path.Combine(session.LocalRoot, "auto_log.txt"), log); } catch { }
        }
    }

    // 40 Hz 是夹具读数，仅在本次扫频质量已不合格时提示检查密封。
    internal static string? SealRetakeMessage(MeasurementResult m, string sideName)
    {
        if (m.ModeCode != "M1" || m.IsStereoCapture || !m.HasSignal || m.Clipping ||
            !double.IsFinite(m.PeakDb) || m.PeakDb > -1.5 || !double.IsFinite(m.SnrDb) ||
            (m.SnrDb >= 20 && m.Quality != "NeedsRetake") ||
            m.ImpulseResponse.Count == 0 || Math.Min(m.CaptureSampleRate, m.OutputSampleRate) <= 1000)
            return null;

        // 与原始扫频及已知校准范围取交集，避免平滑曲线或插值端点掩盖缺测。
        if ((m.CalibrationMinHz != 0 || m.CalibrationMaxHz != 0) &&
            !(m.CalibrationMinHz is > 0 and <= 40 && m.CalibrationMaxHz >= 500 && double.IsFinite(m.CalibrationMaxHz)))
            return null;
        if (!CoversBand(m.RawUncalibrated) || !CoversBand(m.RawCalibrated)) return null;

        double drop = FrequencyCurve.InterpolateLog(m.RawCalibrated, 40) - FrequencyCurve.InterpolateLog(m.RawCalibrated, 500);
        if (drop >= -9.0) return null;
        string reason = m.SnrDb < 20 ? $"信噪比偏低（{m.SnrDb:0.0} dB）" : "测量不稳定";
        return $"{sideName}{reason}，40 Hz 比 500 Hz 低 {-drop:0.0} dB，可能漏气。请重新装紧耳塞套、检查密封，保持环境安静后重测。";

        static bool CoversBand(List<CurvePoint> points)
        {
            // 沿用报告的 1/6 倍频程间距上限，并覆盖 100 Hz 以下的低频段。
            if (points.Count <= 50 || points[0].Frequency > 40 || points[^1].Frequency < 500) return false;
            double last = 0;
            foreach (var p in points)
            {
                if (!double.IsFinite(p.Frequency) || p.Frequency <= last || !double.IsFinite(p.ValueDb)) return false;
                if (last > 0 && last < 500 && p.Frequency > 40 && Math.Log2(p.Frequency / last) > 1d / 6 + 1e-6)
                    return false;
                last = p.Frequency;
            }
            return true;
        }
    }

    internal static MeasurementResult MergeSweepRepeats(EarLabSession session, List<MeasurementResult> captures)
    {
        var first = captures[0];
        if (captures.Any(c => c.MeasurementRig != first.MeasurementRig))
            throw new InvalidOperationException("连测的人工耳档案不一致，无法合并。");
        if (captures.Any(c => c.AnalysisMethod != first.AnalysisMethod))
            throw new InvalidOperationException("连测的扫频分析方法不一致，无法合并。");
        int fs = first.CaptureSampleRate > 0 ? first.CaptureSampleRate : first.OutputSampleRate;
        var irInputs = captures
            .Where(c => c.ImpulseResponse.Count >= 64)
            .Select(c => ((IReadOnlyList<double>)c.ImpulseResponse, c.ImpulsePeakIndex))
            .ToList();
        var avgTime = ResponseTimeAnalysis.AverageAlignedImpulseResponses(irInputs, fs);

        // 线性幅值域平均 RawUncalibrated，再重新应用校准与质量标签
        var freqRef = first.RawUncalibrated;
        var avgRaw = new List<CurvePoint>(freqRef.Count);
        for (int i = 0; i < freqRef.Count; i++)
        {
            double f = freqRef[i].Frequency;
            double linSum = 0.0;
            foreach (var c in captures)
            {
                double db = (i < c.RawUncalibrated.Count && Math.Abs(c.RawUncalibrated[i].Frequency - f) < 1e-3)
                    ? c.RawUncalibrated[i].ValueDb
                    : FrequencyCurve.InterpolateLog(c.RawUncalibrated, f);
                linSum += Math.Pow(10.0, db / 20.0);
            }
            avgRaw.Add(new CurvePoint(f, 20.0 * Math.Log10(Math.Max(1e-12, linSum / captures.Count))));
        }

        // 计算同位连测 100 Hz–8 kHz 逐点样本标准差，不再对 1/24 倍频程数据重复平滑。
        double stdMean = -1, stdP95 = -1, stdMax = -1;
        if (captures.Count >= 2 && captures.All(m => m.SmoothCalibrated is { Count: > 1 } curve &&
            curve[0].Frequency <= 100 && curve[^1].Frequency >= 8000))
        {
            var grid = FrequencyCurve.CreateLogGrid(180, 100, 8000);
            var curves = captures.Select(c => FrequencyCurve.NormalizeAt(c.SmoothCalibrated)).ToList();
            var stds = new List<double>(grid.Length);
            foreach (double f in grid)
            {
                double mean = curves.Average(c => FrequencyCurve.InterpolateLog(c, f));
                double variance = curves.Sum(c => { double d = FrequencyCurve.InterpolateLog(c, f) - mean; return d * d; }) / (curves.Count - 1);
                stds.Add(Math.Sqrt(variance));
            }
            stds.Sort();
            stdMean = stds.Average();
            stdP95 = stds[(int)Math.Ceiling(stds.Count * .95) - 1];
            stdMax = stds[^1];
        }
        // 等长采集先平均实测功率再转 dB。10 log10(N) 只是非相关噪声下的理论改善量。
        static double PowerMean(IEnumerable<double> levels) => 10 * Math.Log10(levels.Average(db => Math.Pow(10, db / 10)));
        double avgNoise = PowerMean(captures.Select(c => c.NoiseFloorDb));
        double avgRms = PowerMean(captures.Select(c => c.SignalRmsDb));
        double avgSnr = Math.Clamp(avgRms - avgNoise, 0, 120);
        double maxPeak = captures.Max(c => c.PeakDb);
        // 只合并覆盖全部连测的带内噪声。旧项目没有静音段频谱，不能用全频值代替。
        double? bandNoise = captures.All(c => c.NoiseRms20HzTo20KHzDb is double v && double.IsFinite(v))
            ? PowerMean(captures.Select(c => c.NoiseRms20HzTo20KHzDb!.Value)) : null;
        var excluded = captures.Where(c => c.ExcludedFirstSampleDb.HasValue).ToArray();

        var merged = new MeasurementResult
        {
            MeasurementRig = first.MeasurementRig,
            Side = first.Side,
            ModeCode = first.ModeCode,
            ModeLabel = $"{first.ModeLabel} ({captures.Count}次平均)",
            OutputDeviceId = first.OutputDeviceId,
            OutputDeviceName = first.OutputDeviceName,
            InputDeviceId = first.InputDeviceId,
            InputDeviceName = first.InputDeviceName,
            CaptureSampleRate = first.CaptureSampleRate,
            OutputSampleRate = first.OutputSampleRate,
            PeakDb = maxPeak,
            SignalRmsDb = avgRms,
            NoiseFloorDb = avgNoise,
            NoiseRms20HzTo20KHzDb = bandNoise,
            ExcludedFirstSampleDb = excluded.Select(c => c.ExcludedFirstSampleDb).Max(),
            SnrDb = avgSnr,
            Clipping = captures.Any(c => c.Clipping),
            HasSignal = captures.All(c => c.HasSignal),
            Quality = avgSnr < 20 || captures.Any(c => c.Clipping || !c.HasSignal || c.Quality == "NeedsRetake")
                ? "NeedsRetake" : (avgSnr < 30 || maxPeak < -34 || captures.Any(c => c.Quality != "Good") ? "Usable" : "Good"),
            Warnings = new List<string>(first.Warnings),
            RawUncalibrated = avgRaw,
            CalibrationName = first.CalibrationName,
            WavPath = first.WavPath,
            RepeatWavPaths = captures.Select(c => c.WavPath).OfType<string>().Where(path => path.Length > 0).ToList(),
            AnalysisMethod = first.AnalysisMethod,
            RepeatPhaseSpreadP95Deg = ResponseAnalysis.RepeatPhaseSpreadP95(irInputs, fs),
            Timestamp = DateTimeOffset.Now,
            ImpulseResponse = avgTime.Count >= 1 ? avgTime.ImpulseResponse : first.ImpulseResponse,
            ImpulseWindow = first.ImpulseWindow,
            ImpulsePeakIndex = avgTime.Count >= 1 ? avgTime.ImpulsePeakIndex : first.ImpulsePeakIndex,
            PhaseDegrees = avgTime.Count >= 1 ? avgTime.PhaseDegrees : first.PhaseDegrees,
            GroupDelayMs = avgTime.Count >= 1 ? avgTime.GroupDelayMs : first.GroupDelayMs,
            Decay = avgTime.Count >= 1 ? avgTime.Decay : first.Decay,
            RepeatCount = captures.Count,
            RepeatStdMeanDb = stdMean,
            RepeatStdP95Db = stdP95,
            RepeatStdMaxDb = stdMax,
        };
        session.Audio.ApplyCalibrationAndQuality(merged, session.Calibration);
        if (excluded.Length > 0)
        {
            merged.Warnings.RemoveAll(s => s.StartsWith("质量：前导静音首样点", StringComparison.Ordinal));
            merged.Warnings.Add($"有 {excluded.Length} 次录音首样点出现孤立尖峰，最高 {merged.ExcludedFirstSampleDb:0.000} dBFS。仅在峰值判断时排除该点，原始录音已保留。");
        }
        merged.Warnings.Add($"平均：{captures.Count} 次同位扫频，幅值取线性平均，脉冲对齐叠加。SNR 取各次信号与静音段的平均功率比。");
        return merged;
    }

    /// <summary>
    /// 真双声道人工耳系统：自动找电平后，一次同步采集左右耳并各自给出质量。
    /// 与 MeasureSideAsync 的单声道流程分开，复制通道的单声道麦克风不能走这里。
    /// </summary>
    public static async Task<AutoLevelOutcome> MeasureStereoAsync(EarLabSession session, Action<string>? progress, CancellationToken ct = default)
    {
        var log = new List<string>();
        void Log(string s) => log.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " " + s);
        AutoLevelOutcome Fail(string msg, MeasurementResult? l = null, MeasurementResult? r = null, double amp = 0) => new() { Success = false, Message = msg, Measurement = l, RightMeasurement = r, Amplitude = amp, Attempts = new List<string>(log) };
        try
        {
            string outId = session.OutputDeviceId, inId = session.InputDeviceId;
            if (string.IsNullOrEmpty(outId) || string.IsNullOrEmpty(inId)) return Fail("请先连接好耳机和人工耳。");
            Log($"stereo auto-mode out={session.RenderDevices.FirstOrDefault(d => d.Id == outId)?.Name} in={session.CaptureDevices.FirstOrDefault(d => d.Id == inId)?.Name}");
            var profiles = session.GetStereoCalibration();
            progress?.Invoke("正在依次检查左、右通道和串音…");
            var probe = await session.Audio.DetectCaptureTopologyAsync(outId,inId,StartAmplitude,ct);
            Log($"pilot {probe.Message} peak={probe.PeakDb:0.0} L={probe.LeftRmsDb:0.0} R={probe.RightRmsDb:0.0}");
            if (!probe.IsStereo) return Fail(probe.Message);
            // 用最强输入限制两耳的共同幅度。音量只降不升。
            double amplitude = Math.Round(Math.Clamp(StartAmplitude * Math.Pow(10, (-10.0 - probe.PeakDb) / 20.0), MinAmplitude, StartAmplitude),4);
            MeasurementResult? acceptedL = null, acceptedR = null;
            double chosenAmp = amplitude;
            for (int attempt = 1; attempt <= MaxTrials; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke(attempt == 1 ? "正在同时测量左右耳…" : "正在重新适配音量并双耳复测…");
                var req = new MeasurementRequest { OutputDeviceId = outId, InputDeviceId = inId, Side = ChannelSide.Left, ModeOverride = "auto", Amplitude = Math.Round(amplitude, 4), NoiseSeconds = 6.0 };
                var (l, r) = await session.Audio.MeasureStereoAsync(req, profiles.Left, null, ct, rightCalibration: profiles.Right);
                Log($"trial#{attempt} amp={amplitude:0.0000} L q={l.Quality} peak={l.PeakDb:0.00} snr={l.SnrDb:0.0} clip={l.Clipping} signal={l.HasSignal}; R q={r.Quality} peak={r.PeakDb:0.00} snr={r.SnrDb:0.0} clip={r.Clipping} signal={r.HasSignal}");
                if (!l.HasSignal || !r.HasSignal)
                    return Fail("至少一路没有信号，双耳测量已停止。请检查左右耳塞和接线。", l, r, amplitude);
                if (l.Clipping || r.Clipping || l.PeakDb > -1.5 || r.PeakDb > -1.5)
                {
                    double peak = Math.Max(l.PeakDb, r.PeakDb), factor = Math.Pow(10, (-7.0 - peak) / 20.0);
                    double lower = Math.Clamp(amplitude * Math.Min(factor, 0.85), MinAmplitude, amplitude);
                    if (lower < amplitude * 0.95) { Log($"adjust down: hot peak={peak:0.00} -> next amp={lower:0.0000}"); amplitude = Math.Round(lower, 4); continue; }
                    return Fail("输入信号太强，已经降到最小安全电平仍不合适。请把系统音量调小后重试。", l, r, amplitude);
                }
                bool lWeak = !l.HasSignal || l.PeakDb < -38.0 || l.SnrDb < 20.0;
                bool rWeak = !r.HasSignal || r.PeakDb < -38.0 || r.SnrDb < 20.0;
                if (lWeak || rWeak)
                {
                    string side = lWeak && rWeak ? "左右耳" : lWeak ? "左耳" : "右耳";
                    return Fail(side + "信号偏弱或噪声较大，已停止。请检查耳塞密封和输入连接。", l, r, amplitude);
                }
                if (l.Quality == "NeedsRetake" || r.Quality == "NeedsRetake")
                    return Fail("这次左右耳结果不够稳定。请确认耳塞在人工耳里装紧、不要触碰线缆，然后再试一次。", l, r, amplitude);
                acceptedL = l; acceptedR = r; chosenAmp = amplitude; break;
            }
            if (acceptedL == null || acceptedR == null) return Fail("连续调整后仍未得到稳定结果。请检查耳机连接和耳塞密封后再试。", null, null, amplitude);
            session.SuggestedMeasureAmplitude = chosenAmp;
            Log($"ACCEPT stereo amp={chosenAmp:0.0000} L q={acceptedL.Quality} peak={acceptedL.PeakDb:0.00} snr={acceptedL.SnrDb:0.0}; R q={acceptedR.Quality} peak={acceptedR.PeakDb:0.00} snr={acceptedR.SnrDb:0.0}");
            progress?.Invoke("左右耳同时测量完成");
            return new AutoLevelOutcome { Success = true, Measurement = acceptedL, RightMeasurement = acceptedR, Amplitude = chosenAmp, Message = "双耳同时测量完成", Attempts = new List<string>(log) };
        }
        catch (OperationCanceledException) { Log("cancelled"); return Fail("已取消。"); }
        catch (Exception ex) { Log("EXCEPTION " + ex); return Fail("双耳测量时遇到问题：" + ex.Message); }
        finally { try { File.AppendAllLines(Path.Combine(session.LocalRoot, "auto_log.txt"), log); } catch { } }
    }

    public static bool IsUsable(MeasurementResult? m) => m != null && m.HasSignal && !m.Clipping && m.Quality != "NeedsRetake" && m.SmoothCalibrated.Count > 0;

    internal static bool CanVerifyRig(EarLabSession session) =>
        new[] { session.Left, session.Right }.Where(IsUsable).All(m => m!.MeasurementRig == session.CurrentRig);

    public const double FitToleranceDb = 1.0;
    private const int MaxVerifyRounds = 3;
    private static string _lastVerifyError = "";

    /// <summary>自动取有效耳别的平均，拟合当前目标；仅当 runAcousticVerification=true 时才播放施加 EQ 的测试信号做硬件实测校验。</summary>
    public static async Task<GuidedFitOutcome> FitWithDefaultsAsync(EarLabSession session, CancellationToken ct = default, Action<string>? progress = null,
        IReadOnlyList<CurvePoint>? effectiveTargetPoints = null, string? effectiveTargetName = null, string? recipeId = null, string? recipeName = null, double recipeStrength = 0, string? sourceLabel = null, IReadOnlyDictionary<string, double>? toneSliderGains = null, bool stereoChannelMatch = false, bool runAcousticVerification = false)
    {
        try
        {
            var valid = new List<MeasurementResult>();
            if (IsUsable(session.Left)) valid.Add(session.Left!);
            if (IsUsable(session.Right)) valid.Add(session.Right!);
            if (valid.Count == 0) return new GuidedFitOutcome { Success = false, Message = "还没有可用的测量结果。" };
            var target = session.ActiveTarget;
            if (target == null) return new GuidedFitOutcome { Message = "请先选择与实测人工耳匹配的目标曲线。" };
            var decision = RigCompatibility.Evaluate(session, target);
            if (!decision.CanAutoFit) return new GuidedFitOutcome { Message = decision.Reason };
            if (runAcousticVerification && !CanVerifyRig(session))
                return new GuidedFitOutcome { Message = "当前人工耳档案与原测量不一致，请接回原设备或重新测量。" };

            var owner = session.AbcdSlots[session.ActiveAbcdSlot];
            var left = session.Left;
            var right = session.Right;
            void CheckFitContext()
            {
                ct.ThrowIfCancellationRequested();
                if (session.AbcdSlots[session.ActiveAbcdSlot] != owner || session.ActiveTarget != target ||
                    session.Left != left || session.Right != right || !RigCompatibility.Evaluate(session, target).CanAutoFit ||
                    (runAcousticVerification && !CanVerifyRig(session)))
                    throw new MissingVerificationSignal("方案、目标或测量条件已改变，已停止拟合。");
            }

            var measured = AverageCurves(valid, m => m.SmoothCalibrated);
            // 只允许从已核实的当前标准生成听感偏移，避免其他体系的曲线借用当前标准的身份。
            var evaluationTarget = toneSliderGains is { Count: > 0 }
                ? ToneSliderLibrary.Apply(target.Points, toneSliderGains) : target.Points.ToList();
            if (effectiveTargetPoints is { Count: > 0 } &&
                (effectiveTargetPoints.Count != evaluationTarget.Count ||
                 effectiveTargetPoints.Where((p, i) => p.Frequency != evaluationTarget[i].Frequency ||
                     p.ValueDb != evaluationTarget[i].ValueDb).Any()))
                return new GuidedFitOutcome { Message = "拟合曲线与当前目标及听感设置不一致，已停止拟合。" };
            string evaluationName = string.IsNullOrWhiteSpace(effectiveTargetName) ? target.Name : effectiveTargetName!;
            int requested = session.Settings.FitBands is 5 or 10 or 20 ? session.Settings.FitBands : 20;
            var opts = new EqFitOptions { MaxBands = requested, SampleRate = 48000, FMin = 30, FMax = 10000, FillBands = true, ExtraBandMinImprovementDb = 0 };
            var fitTarget = evaluationTarget.ToList();
            _lastVerifyError = "";
            double beforeRms = EqOptimizer.WeightedRmsDb(measured, evaluationTarget);

            // 非实测校验模式：纯数学瞬时拟合，绝不额外播放粉噪打扰用户
            if (!runAcousticVerification)
            {
                progress?.Invoke($"正在拟合 {requested} 段 EQ…");
                CheckFitContext();
                var instantFit = await Task.Run(() => EqOptimizer.Fit(measured, fitTarget, opts), ct);
                CheckFitContext();
                string instSource = string.IsNullOrWhiteSpace(sourceLabel) ? $"自动调音（{instantFit.Bands.Count} 段）" : sourceLabel!;
                if (toneSliderGains != null) session.SetToneSliderGains(toneSliderGains, pushUndo: false, autoSave: false);
                if (stereoChannelMatch && IsUsable(session.Left) && IsUsable(session.Right))
                {
                    var (lf, rf, recBal, safePreamp) = EqOptimizer.FitStereoPair(session.Left!.SmoothCalibrated, session.Right!.SmoothCalibrated, evaluationTarget, opts);
                    session.SetStereoMatchedEq(instantFit.Bands, lf.Bands, rf.Bands, Math.Min(instantFit.PreampDb, safePreamp), recBal, instSource + " · 双耳独立修正", autoSave: true, fittedTargetName: target.Name);
                }
                else
                {
                    session.SetEq(instantFit.Bands, instantFit.PreampDb, instSource, false, true, fittedTargetName: target.Name);
                }
                var instVer = session.SaveVersion("自动拟合方案");
                session.StatusMessage = $"自动拟合完成：{instantFit.Bands.Count} 段，预测残余 {instantFit.AfterWeightedRmsDb:0.00} dB。";
                session.AutoSave();
                return new GuidedFitOutcome { Success = true, Fit = instantFit, TargetName = evaluationName, VersionName = instVer.Name, VersionSource = instSource, Message = "自动拟合完成" };
            }

            double round1PredRms = double.MaxValue;
            EqFitResult? bestFit = null; VerifyCapture? bestCapture = null;
            int bestRound = 0; double bestVerified = double.MaxValue; bool bestConverged = false;
            for (int round = 1; round <= MaxVerifyRounds; round++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke($"正在拟合 {requested} 段 EQ（第 {round} 轮）…");
                CheckFitContext();
                var fit = await Task.Run(() => EqOptimizer.Fit(measured, fitTarget, opts), ct);
                CheckFitContext();
                double predRms = EqOptimizer.WeightedRmsDb(EqMath.PredictedCurve(measured, fit.Bands, 48000), evaluationTarget);
                if (round == 1) round1PredRms = predRms;
                else if (predRms > round1PredRms + 0.5 || predRms > beforeRms)
                {
                    // 防止残差迭代因硬件低频上限或双耳微差产生反向发散（如预测残差越修越大）
                    break;
                }
                progress?.Invoke($"正在把 EQ 加到测试信号上做第 {round} 轮实测校验…");
                CheckFitContext();
                var capture = await VerifyWithEqAsync(session, fit.Bands, ct, progress);
                CheckFitContext();
                if (capture == null)
                {
                    if (bestFit == null) return new GuidedFitOutcome { Success = false, Message = "自动拟合完成，但把 EQ 加到测试信号后的实测校验未通过：" + (string.IsNullOrWhiteSpace(_lastVerifyError) ? "没有取得有效信号，请确认耳塞装紧、电平可用后重试。" : _lastVerifyError) };
                    break;
                }
                double verified = EqOptimizer.WeightedRmsDb(capture.Average, evaluationTarget);
                bool converged = verified <= FitToleranceDb;
                if (verified < bestVerified)
                {
                    bestVerified = verified; bestFit = fit; bestCapture = capture; bestRound = round; bestConverged = converged;
                }
                if (converged) break;
                if (round == MaxVerifyRounds) break;

                // 实测残差修正：下一轮要求拟合的目标形状 = 目标 + 0.75 × (目标 − 本轮实测)。不直接追着噪声硬加滤波。
                var tn = FrequencyCurve.NormalizeAt(evaluationTarget);
                var vn = FrequencyCurve.NormalizeAt(capture.Average);
                var grid = FrequencyCurve.CreateLogGrid(220, Math.Max(30, opts.FMin), Math.Min(18000, opts.FMax));
                var next = new List<CurvePoint>(grid.Length);
                foreach (double f in grid)
                {
                    double tv = FrequencyCurve.InterpolateLog(tn, f), vv = FrequencyCurve.InterpolateLog(vn, f);
                    next.Add(new CurvePoint(f, tv + 0.75 * (tv - vv)));
                }
                fitTarget = next;
            }
            if (bestFit == null || bestCapture == null)
                return new GuidedFitOutcome { Success = false, Message = "实测校验未取得有效结果，当前已有方案未改动。" };

            string source = string.IsNullOrWhiteSpace(sourceLabel) ? $"自动调音（实测校验 · {bestFit.Bands.Count} 段 · {bestRound} 轮）" : sourceLabel!;
            if (toneSliderGains != null) session.SetToneSliderGains(toneSliderGains, pushUndo: false, autoSave: false);
            if (stereoChannelMatch && IsUsable(session.Left) && IsUsable(session.Right))
            {
                var (lf, rf, recBal, safePreamp) = EqOptimizer.FitStereoPair(session.Left!.SmoothCalibrated, session.Right!.SmoothCalibrated, evaluationTarget, opts);
                session.SetStereoMatchedEq(bestFit.Bands, lf.Bands, rf.Bands, Math.Min(bestFit.PreampDb, safePreamp), recBal, source + " · 双耳独立修正", autoSave: true, fittedTargetName: target.Name);
            }
            else
            {
                session.SetEq(bestFit.Bands, bestFit.PreampDb, source, false, true, fittedTargetName: target.Name);
            }
            session.Verification = new AutoTuneVerification
            {
                TargetId = target.Id, TargetName = evaluationName, RequestedBands = requested, UsedBands = bestFit.Bands.Count, Rounds = bestRound,
                ToleranceDb = FitToleranceDb, BeforeRmsDb = EqOptimizer.WeightedRmsDb(measured, evaluationTarget), PredictedRmsDb = EqOptimizer.WeightedRmsDb(EqMath.PredictedCurve(measured, bestFit.Bands, 48000), evaluationTarget),
                EvaluationTarget = evaluationTarget, RecipeId = recipeId ?? "", RecipeName = recipeName ?? "", RecipeStrength = recipeStrength,
                ToneSliderGains = toneSliderGains == null ? new Dictionary<string, double>() : toneSliderGains.ToDictionary(kv => kv.Key, kv => kv.Value),
                VerifiedRmsDb = bestVerified, Converged = bestConverged, VerifiedPeakDb = bestCapture.PeakDb, VerifiedSnrDb = bestCapture.SnrDb,
                IsStereoSystem = session.MeasurementSystem == CaptureSystemKind.Stereo,
                VerifiedLeft = bestCapture.Left?.SmoothCalibrated.Select(p => new CurvePoint(p.Frequency, p.ValueDb)).ToList() ?? new(),
                VerifiedRight = bestCapture.Right?.SmoothCalibrated.Select(p => new CurvePoint(p.Frequency, p.ValueDb)).ToList() ?? new(),
                VerifiedAverage = bestCapture.Average.Select(p => new CurvePoint(p.Frequency, p.ValueDb)).ToList(),
                Note = bestConverged ? "已用真实加 EQ 的信号复测，并满足容差。" : $"做了 {bestRound} 轮实测校验，最佳偏差仍高于容差；已保留最佳方案，未声称完全拟合。",
                Timestamp = DateTimeOffset.Now
            };
            var ver = session.SaveVersion(bestConverged ? "实测校验方案" : "最佳校验方案");
            session.StatusMessage = bestConverged
                ? $"自动调音完成：{bestFit.Bands.Count} 段，加 EQ 实测加权偏差 {bestVerified:0.00} dB（容差 ≤ {FitToleranceDb:0.0} dB，{bestRound} 轮）。"
                : $"自动调音已保留最佳方案：{bestFit.Bands.Count} 段，加 EQ 实测偏差 {bestVerified:0.00} dB，仍高于 {FitToleranceDb:0.0} dB 容差（{bestRound} 轮）。";
            session.AutoSave();
            return new GuidedFitOutcome { Success = true, Fit = bestFit, TargetName = evaluationName, VersionName = ver.Name, VersionSource = source, Message = bestConverged ? "自动调音完成" : "自动调音完成（未达容差）" };
        }
        catch (MissingVerificationSignal ex) { return new GuidedFitOutcome { Success = false, Message = ex.Message }; }
        catch (OperationCanceledException) { return new GuidedFitOutcome { Success = false, Message = "已取消。" }; }
        catch (Exception ex)
        {
            try { File.AppendAllLines(Path.Combine(session.LocalRoot, "auto_log.txt"), new[] { DateTime.Now.ToString("HH:mm:ss.fff") + " FIT EXCEPTION " + ex }); } catch { }
            return new GuidedFitOutcome { Success = false, Message = "自动调音遇到问题：" + ex.Message };
        }
    }

    private sealed class MissingVerificationSignal(string message) : Exception(message) { }

    private sealed record VerifyCapture(List<CurvePoint> Average, MeasurementResult? Left, MeasurementResult? Right, double PeakDb, double SnrDb);

    private static List<CurvePoint> AverageCurves(IEnumerable<MeasurementResult> valid, Func<MeasurementResult, List<CurvePoint>> selector)
    {
        var curves = valid.Select(selector).ToList();
        if (curves.Count == 0 || curves.Any(c => c.Count < 2))
            throw new InvalidOperationException("缺少可用于拟合的有效频响。");
        double low = curves.Max(c => c[0].Frequency), high = curves.Min(c => c[^1].Frequency);
        if (low >= high || low > 1000 || high < 1000)
            throw new InvalidOperationException("可比较的实测频段未覆盖 1 kHz。");
        var grid = FrequencyCurve.CreateLogGrid(fMin:low,fMax:high);
        var avg = new List<CurvePoint>(grid.Length);
        for (int i = 0; i < grid.Length; i++)
        {
            double v = 0; foreach (var c in curves) v += FrequencyCurve.InterpolateLog(c, grid[i]);
            avg.Add(new CurvePoint(grid[i], v / curves.Count));
        }
        return avg;
    }

    private static async Task<VerifyCapture?> VerifyWithEqAsync(EarLabSession session, List<EqBand> bands, CancellationToken ct, Action<string>? progress)
    {
        string outId = session.OutputDeviceId, inId = session.InputDeviceId;
        if (string.IsNullOrEmpty(outId) || string.IsNullOrEmpty(inId)) return null;
        bool leftOk = IsUsable(session.Left), rightOk = IsUsable(session.Right);
        if (!leftOk && !rightOk) return null;
        bool stereo = session.MeasurementSystem == CaptureSystemKind.Stereo && leftOk && rightOk;
        double baseAmp = Math.Clamp(session.SuggestedMeasureAmplitude, 0.04, 0.30);
        // AudioService.NormalizePostEqLevel 已按宽带 RMS 与 0.88 峰值自动安全缩放，只需留 2.5 dB 声学余量
        double amp = Math.Round(Math.Clamp(baseAmp * 0.75, 0.02, 0.30), 4);
        var log = new List<string>();
        try
        {
            var profiles = stereo ? session.GetStereoCalibration() : default;
            if (stereo)
            {
                progress?.Invoke("正在核对左右输入…");
                var probe = await session.Audio.DetectCaptureTopologyAsync(outId,inId,Math.Min(StartAmplitude,session.SuggestedMeasureAmplitude),ct);
                if (!probe.IsStereo) { _lastVerifyError = probe.Message; return null; }
                amp = Math.Min(amp, Math.Min(StartAmplitude,session.SuggestedMeasureAmplitude));
            }
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (stereo)
                    {
                        progress?.Invoke("正在播放施加当前 EQ 的双耳同步粉噪并复测…");
                        var req = new MeasurementRequest { OutputDeviceId = outId, InputDeviceId = inId, Side = ChannelSide.Left, ModeOverride = "auto", Amplitude = amp, NoiseSeconds = 6.0 };
                        var (l, r) = await session.Audio.MeasureStereoAsync(req, profiles.Left, null, ct, bands, profiles.Right);
                        log.Add($"{DateTime.Now:HH:mm:ss.fff} verifyStereo#{attempt + 1} amp={amp:0.0000} L=({l.Quality},peak={l.PeakDb:0.0},snr={l.SnrDb:0.0},clip={l.Clipping},sig={l.HasSignal}) R=({r.Quality},peak={r.PeakDb:0.0},snr={r.SnrDb:0.0},clip={r.Clipping},sig={r.HasSignal})");
                        if (!IsUsable(l) || !IsUsable(r))
                        {
                            _lastVerifyError = DescribeVerifyFailure(new[] { l, r });
                            if (!l.HasSignal || !r.HasSignal) return null;
                            double next = AdjustVerifyAmp(amp, new[] { l, r });
                            if (next >= amp) return null;
                            amp = next;
                            continue;
                        }
                        var avg = AverageCurves(new[] { l, r }, m => m.SmoothCalibrated);
                        return new VerifyCapture(avg, l, r, Math.Max(l.PeakDb, r.PeakDb), Math.Min(l.SnrDb, r.SnrDb));
                    }
                    else
                    {
                        // 单声道人工耳同一时间只能放入一只耳塞：优先测最近刚测过的那一侧（如换右耳后测右耳），绝不测桌上未放入的另一侧
                        ChannelSide primarySide = rightOk && (!leftOk || session.Right!.Timestamp >= session.Left!.Timestamp)
                            ? ChannelSide.Right : ChannelSide.Left;
                        string primaryName = primarySide == ChannelSide.Right ? "右耳" : "左耳";
                        progress?.Invoke($"正在播放施加当前 EQ 的测试信号并复测{primaryName}…");
                        var req = new MeasurementRequest { OutputDeviceId = outId, InputDeviceId = inId, Side = primarySide, ModeOverride = "auto", Amplitude = amp, SweepSeconds = 2.8, NoiseSeconds = 6.0 };
                        var res = await session.Audio.MeasureAsync(req, session.Calibration, null, ct, bands);
                        log.Add($"{DateTime.Now:HH:mm:ss.fff} verify#{attempt + 1} side={primarySide} amp={amp:0.0000} q={res.Quality} peak={res.PeakDb:0.00} rms={res.SignalRmsDb:0.00} snr={res.SnrDb:0.0} clip={res.Clipping} sig={res.HasSignal}");

                        // 即使前一轮取得有效数据，也立即结束，不换侧、不提高电平。
                        if (!res.HasSignal)
                            throw new MissingVerificationSignal($"{primaryName}没有信号，已停止校验。请检查{primaryName}耳塞是否装紧、接线是否正确，再重新校验。");

                        if (!IsUsable(res))
                        {
                            _lastVerifyError = DescribeVerifyFailure(new[] { res });
                            amp = AdjustVerifyAmp(amp, new[] { res });
                            continue;
                        }
                        MeasurementResult? vl = primarySide == ChannelSide.Left ? res : null;
                        MeasurementResult? vr = primarySide == ChannelSide.Right ? res : null;
                        var avg = AverageCurves(new[] { res }, m => m.SmoothCalibrated);
                        return new VerifyCapture(avg, vl, vr, res.PeakDb, res.SnrDb);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (MissingVerificationSignal) { throw; }
                catch (Exception ex)
                {
                    _lastVerifyError = "加 EQ 校验测量时装置无法播放/采集：" + ex.Message;
                    log.Add($"{DateTime.Now:HH:mm:ss.fff} VERIFY EX {ex.Message}");
                    if (ex is InvalidOperationException && ex.Message.Contains("独占", StringComparison.Ordinal)) break;
                    if (attempt == 2) break;
                }
            }
        }
        finally
        {
            if (log.Count > 0)
                try { File.AppendAllLines(Path.Combine(session.LocalRoot, "auto_log.txt"), log); } catch { }
        }
        if (string.IsNullOrWhiteSpace(_lastVerifyError)) _lastVerifyError = "校验复测结果未达到可用质量（可能削波、信号弱、噪声偏高或曲线异常）。";
        return null;
    }

    private static string DescribeVerifyFailure(IEnumerable<MeasurementResult> results)
    {
        var list = results.ToList();
        if (list.Any(r => r.Clipping || r.PeakDb > -0.5))
            return $"复测信号过强削波（峰值 {list.Max(r => r.PeakDb):0.0} dBFS），已自动降幅仍过载，请适当调小输出音量。";
        if (list.Any(r => !r.HasSignal))
            return $"复测信号过弱（峰值 {list.Min(r => r.PeakDb):0.0} dBFS），请确认耳塞装紧或稍提高输出音量。";
        if (list.Any(r => r.SnrDb < 20))
            return $"复测信噪比偏低（{list.Min(r => r.SnrDb):0.0} dB），请保持环境安静并压紧耳塞。";
        return "复测曲线形态异常（常见于耳塞严重漏气或极低频大跌落），请检查耳塞密封性。";
    }

    private static double AdjustVerifyAmp(double currentAmp, IEnumerable<MeasurementResult> results)
    {
        var list = results.ToList();
        if (list.Any(r => r.Clipping || r.PeakDb > -1.5))
            return Math.Round(Math.Clamp(currentAmp * 0.55, MinAmplitude, MaxAmplitude), 4);
        if (list.Any(r => !r.HasSignal || r.PeakDb < -38.0 || r.SnrDb < 20.0))
            return Math.Round(Math.Clamp(Math.Max(currentAmp * 1.9, currentAmp + 0.04), MinAmplitude, MaxAmplitude), 4);
        return Math.Round(Math.Clamp(currentAmp * 0.78, MinAmplitude, MaxAmplitude), 4);
    }
}
