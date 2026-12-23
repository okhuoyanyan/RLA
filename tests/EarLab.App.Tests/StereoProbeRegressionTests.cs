using EarLab.App.Audio;

namespace EarLab.App.Tests;

public class StereoProbeRegressionTests
{
    private const int Rate = 48000;

    private static double[] Capture(double[] tone, double gain, int seed, double noise = .0001)
    {
        var random = new Random(seed);
        return tone.Select(v => gain * v + noise * (2 * random.NextDouble() - 1)).ToArray();
    }

    [Theory]
    [InlineData(8000)]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void AlternatingBroadbandNoiseIsNotAProbe(int rate)
    {
        var silence = new double[rate];
        var a = Capture(silence, 0, 37, .10);
        var b = Capture(silence, 0, 71, .10);
        var result = StereoProbe.Analyze([a, silence], [silence, b], rate);
        Assert.False(result.IsStereo || result.Detected || result.IsReversed, result.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(-.03)]
    [InlineData(.2)]
    [InlineData(0)]
    public void FixedMonoRouteNeverEnablesStereo(double gain)
    {
        var tone = StereoProbe.Generate(Rate);
        var result = StereoProbe.Analyze(
            [Capture(tone, 1, 1), Capture(tone, gain, 2)],
            [Capture(tone, .4, 3), Capture(tone, .4 * gain, 4)], Rate);
        Assert.False(result.IsStereo || result.Detected || result.IsReversed, result.Message);
    }

    [Fact]
    public void NoisySeparatedInputsTolerateDifferentGainsAndPolarity()
    {
        var tone = StereoProbe.Generate(Rate);
        double[][] a = [Capture(tone, 1, 1), Capture(tone, .02, 2)];
        double[][] b = [Capture(tone, .01, 3), Capture(tone, -.25, 4)];
        var result = StereoProbe.Analyze(a, b, Rate);
        Assert.True(result.IsStereo && result.Detected && !result.IsReversed, result.Message);
        var swapped = StereoProbe.Analyze(b, a, Rate);
        Assert.True(swapped.IsReversed && !swapped.IsStereo && !swapped.Detected, swapped.Message);
    }

    [Fact]
    public void OneGoodSideAndOneNoisySideAreInsufficient()
    {
        var tone = StereoProbe.Generate(Rate);
        var silence = new double[tone.Length];
        var noise = Capture(tone, 0, 99, .1);
        var result = StereoProbe.Analyze([tone, silence], [silence, noise], Rate);
        Assert.False(result.IsStereo || result.Detected, result.Message);
    }

    [Fact]
    public void NoiseCannotHideStrongCrosstalk()
    {
        var tone = StereoProbe.Generate(Rate);
        var leak = Capture(tone, .4, 87, .15);
        var result = StereoProbe.Analyze([tone, leak], [leak, tone], Rate);
        Assert.False(result.IsStereo || result.Detected, result.Message);
    }

    [Fact]
    public void AChangeOfChannelCountInvalidatesTheProbe()
    {
        var tone = StereoProbe.Generate(Rate);
        var silence = new double[tone.Length];
        var result = StereoProbe.Analyze([tone, silence], [silence, tone, silence], Rate);
        Assert.False(result.IsStereo || result.Detected, result.Message);
    }
}
