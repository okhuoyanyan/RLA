using EarLab.App.Audio;
using NAudio.Wave.SampleProviders;

namespace EarLab.App.Tests;

public sealed class PlaybackSwitchTests
{
    [Fact]
    public void ChangingTheTuningAndHoldingOriginalKeepsTheSameStereoStream()
    {
        // 只在内存里读固定正弦波，不创建播放设备。
        const int rate = 48000;
        var source = new SignalGenerator(rate, 2) { Frequency = 1000, Gain = 0.1 };
        var player = new DualEqSampleProvider(source, rate);
        var samples = new float[rate / 10 * 2];
        void CheckOutput(double peak)
        {
            Assert.Equal(samples.Length, player.Read(samples, 0, samples.Length));
            // 跳过前 50 ms，避免把原声切换的渐变算入稳态峰值。
            for (int side = 0; side < 2; side++)
            {
                double measured = 0;
                for (int i = samples.Length / 2 + side; i < samples.Length; i += 2)
                    measured = Math.Max(measured, Math.Abs(samples[i]));
                Assert.InRange(measured, peak - 0.0001, peak + 0.0001);
            }
        }

        player.UpdateSnapshot(new() { Version = 1 });
        CheckOutput(0.1);
        player.UpdateSnapshot(new() { Version = 2, CurrentGain = 0.5 });
        CheckOutput(0.05);
        player.SetOutput(PlaybackBranch.Bypass);
        CheckOutput(0.1);
        player.SetOutput(PlaybackBranch.Current);
        CheckOutput(0.05);
        Assert.Equal(0, player.ReadAndDecayMeters().Clips);
    }
}
