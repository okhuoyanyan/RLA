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
}
