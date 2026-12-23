namespace EarLab.Dsp;

/// <summary>先确定路由和扫频长度，再分配输出帧。可脱离音频设备测试。</summary>
public static class SpeakerSweep
{
    public static void ValidateRouting(int count, SpeakerWiringMode wiring, SpeakerChannelSpec channel)
    {
        bool shared = channel.Id == "FC" && wiring is SpeakerWiringMode.VirtualPhantomCenter or SpeakerWiringMode.VirtualNoCenterNoSub
            || channel.IsSubwoofer && wiring is SpeakerWiringMode.StereoDacPhysical21 or SpeakerWiringMode.VirtualNoCenterNoSub;
        int required = shared ? 2 : Math.Max(2, channel.WaveChannelIndex + 1);
        if (count < required)
            throw new InvalidOperationException($"{channel.Name}需要第 {required} 路输出，设备仅有 {count} 路。请检查硬件设置中的声卡和接线方式。");
    }

    public static (float[] Output, double[] Reference, double[] Chirp, double EndHz) Build(
        int fs, int chCount, SpeakerChannelSpec channel, SpeakerWiringMode wiring, double amplitude,
        bool useTimingRef, bool lfeSplitFromStereo = false, double sweepSecondsOverride = 0)
    {
        bool isSubRange = channel.IsSubwoofer;
        if (lfeSplitFromStereo && !isSubRange)
            throw new InvalidOperationException("当前声道不是低音炮。");
        bool sharedSub = isSubRange && (lfeSplitFromStereo || wiring is SpeakerWiringMode.StereoDacPhysical21 or SpeakerWiringMode.VirtualNoCenterNoSub);
        ValidateRouting(chCount, sharedSub ? SpeakerWiringMode.StereoDacPhysical21 : wiring, channel);
        double fStart = 20;
        double fEnd = sharedSub ? 180 : isSubRange ? 220 : Math.Min(20000, fs * 0.45);
        double sweepSec = sweepSecondsOverride > 0.5 ? sweepSecondsOverride : sharedSub ? 2.4 : isSubRange ? 2.2 : 2.8;

        var sweep = SweepSignal.GenerateLogSweep(fs, sweepSec, amplitude, fStart, fEnd, fadeMs: 25);
        if (useTimingRef && fs < 16000)
            throw new InvalidOperationException("当前采样率无法可靠播放高频定位音，请关闭定位音或提高采样率。");
        bool emitTimingChirp = useTimingRef;
        double[] chirp = emitTimingChirp ? RoomAcoustics.GenerateAcousticTimingChirp(fs, Math.Min(0.24, amplitude * 1.15)) : Array.Empty<double>();
        int gapSamples = emitTimingChirp ? (int)(fs * 0.18) : 0;
        int leadSilence = (int)(fs * 0.25);

        int totalFrames = leadSilence + chirp.Length + gapSamples + sweep.Length + (int)(fs * 0.60);
        var interleaved = new float[totalFrames * chCount];

        if (emitTimingChirp)
        {
            for (int i = 0; i < chirp.Length; i++)
                interleaved[(leadSilence + i) * chCount + 0] = (float)chirp[i];
        }

        int sweepOffset = leadSilence + chirp.Length + gapSamples;

        bool sharedCenter = channel.Id == "FC" && wiring is SpeakerWiringMode.VirtualPhantomCenter or SpeakerWiringMode.VirtualNoCenterNoSub;
        if (sharedCenter || sharedSub)
        {
            for (int i = 0; i < sweep.Length; i++)
            {
                float v = (float)(sweep[i] * 0.7071);
                interleaved[(sweepOffset + i) * chCount] = v;
                interleaved[(sweepOffset + i) * chCount + 1] = v;
            }
        }
        else
        {
            for (int i = 0; i < sweep.Length; i++)
                interleaved[(sweepOffset + i) * chCount + channel.WaveChannelIndex] = (float)sweep[i];
        }
        return (interleaved, sweep, chirp, fEnd);
    }

    // https://www.roomeqwizard.com/help/help_en-GB/html/makingmeasurements.html
    // 单个定位音只能消除每轮启动延迟，不能校正独立采样时钟漂移。
    public static (SweepImpulseResult Impulse, double? DelayMs, double PeakDb, double RmsDb, double SnrDb)
        AnalyzeCapture(double[] mono, int capFs, double[] sweep, double[] chirp, int fs)
    {
        var reference = capFs == fs ? sweep : ResponseAnalysis.ResampleReference(sweep, fs, capFs);
        int? expected = null;
        int start = 0;
        if (chirp.Length > 0)
        {
            if (capFs < 16000)
                throw new InvalidOperationException("录音采样率不足以识别定位音，请关闭定位音或提高采样率。");
            var timing = capFs == fs ? chirp : ResponseAnalysis.ResampleReference(chirp, fs, capFs);
            int idx = RoomAcoustics.LocateTimingChirpSample(mono, timing);
            if (idx < 0)
                throw new InvalidOperationException("左前箱定位音缺失或回声干扰。请检查左前箱，或关闭定位音后重测频响。");
            expected = idx + (int)Math.Round((chirp.Length + (int)(fs * 0.18)) * (double)capFs / fs);
            start = Math.Max(0, expected.Value - (int)(capFs * 0.08));
        }

        var result = ResponseAnalysis.AnalyzeSweepWithImpulse(start == 0 ? mono : mono[start..], reference,
            capFs, windowMs: 220, irTailMs: 750);
        int peak = start + result.CapturePeakIndex;
        if (result.ValidTailSamples < capFs * .165 || result.CapturePeakIndex < 0 || peak < capFs / 4 || peak + reference.Length > mono.Length ||
            (expected.HasValue && Math.Abs(peak - expected.Value) > capFs * 0.06))
            throw new InvalidOperationException("扫频主峰定位失败或录音不完整。请核对声道和麦克风后重测。");

        // 静音门可能让预录底噪很低，单靠 RMS 会误收无关声音。直接段平均能量须明显超过末段。
        double Energy(int from, int count)
        {
            double energy = 0;
            for (int i = 0; i < count; i++)
            {
                double sample = result.ImpulseResponse[result.PeakIndex + from + i];
                energy += sample * sample;
            }
            return energy / count;
        }
        int block = capFs / 50;
        if (Energy(0, block) <= 4 * Energy(result.ValidTailSamples - block, block))
            throw new InvalidOperationException("无法从背景声中分辨扫频响应。请检查麦克风、声道和环境噪声。");

        double Power(int offset, int count)
        {
            double sum = 0;
            for (int i = offset; i < offset + count; i++) sum += mono[i] * mono[i];
            return sum / count;
        }
        // 预留 250ms 静音。仅统计扫频区响度，整段检查削波，避免只有定位音的空声道通过。
        double noise = Math.Max(1e-24, Power(capFs / 20, capFs / 6));
        double signal = Math.Max(1e-24, Power(peak, reference.Length) - noise);
        double snr = Math.Clamp(10 * Math.Log10(signal / noise), 0, 120);
        double peakDb = 20 * Math.Log10(Math.Max(1e-12, mono.Max(x => Math.Abs(x))));
        double? delay = expected.HasValue ? (peak - expected.Value) * 1000.0 / capFs : null;
        return (result, delay, peakDb, 10 * Math.Log10(signal), snr);
    }

    public static (List<CurvePoint> Raw, List<CurvePoint> Smooth) PrepareResponse(
        SweepImpulseResult result, double upperHz, bool sub, CalibrationProfile? calibration)
    {
        var raw = result.MagnitudeCurve.Where(p => p.Frequency <= upperHz * (1 + 1e-12)).ToList();
        double anchor = sub ? 80 : 1000;
        if (raw.Count < 20 || raw[0].Frequency > anchor || raw[^1].Frequency < anchor)
            throw new InvalidOperationException("有效扫频范围不足，请检查采样率与扫频设置。");
        var cal = FrequencyCurve.NormalizeAt(calibration != null ? CalibrationCurve.Apply(raw, calibration) : raw, anchor);
        var smooth = FrequencyCurve.SmoothFractionalOctaveOnGrid(cal, 12);
        return (cal, FrequencyCurve.NormalizeAt(smooth, anchor));
    }
}
