using EarLab.App.Audio;

namespace EarLab.App.Tests;

// 信号只在内存里生成。没有播放、录音或系统设备依赖。
public class StereoProbeTests
{
    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void DistinguishesTwoInputsFromTwoCopies(int rate)
    {
        var tone = StereoProbe.Generate(rate);
        var silent = new double[tone.Length];
        var normal = StereoProbe.Analyze([tone, silent], [silent, tone], rate);
        Assert.True(normal.Detected && normal.IsStereo, normal.Message);
        Assert.False(normal.IsReversed);
        var reversed = StereoProbe.Analyze([silent, tone], [tone, silent], rate);
        Assert.True(reversed.IsReversed && !reversed.IsStereo);
        Assert.False(StereoProbe.Analyze([tone, silent], [silent, silent], rate).IsStereo);
        Assert.False(StereoProbe.Analyze([tone, tone], [tone, tone], rate).IsStereo);
        Assert.False(StereoProbe.Analyze([tone, silent], [tone, silent], rate).IsStereo);
        Assert.False(StereoProbe.Analyze([tone], [tone], rate).IsStereo);
        var copy = tone.Select(x => -0.02 * x).ToArray();
        Assert.False(StereoProbe.Analyze([tone, copy], [copy, tone], rate).IsStereo);
    }

    [Fact]
    public void RejectsBadCaptureAndStrongLeakageButAcceptsSmallLeakage()
    {
        const int rate = 48000;
        var rnd = new Random(10);
        var signal = StereoProbe.Generate(rate);
        double[] Leak(double gain) => signal.Select(x => x * gain + (rnd.NextDouble() - .5) * .0003).ToArray();
        bool Pass(double[] x) => StereoProbe.Analyze([signal, x], [x, signal], rate).IsStereo;
        Assert.True(Pass(Leak(.02)));
        Assert.False(Pass(Leak(.55)));
        Assert.False(Pass([]));
        var corrupt = Leak(.01);
        corrupt[0] = 1;
        Assert.False(Pass(corrupt));
        corrupt[0] = double.NaN;
        Assert.False(Pass(corrupt));
    }
}
