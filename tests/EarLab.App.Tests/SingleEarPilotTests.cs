using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public class SingleEarPilotTests
{
    private const int Rate = 48000;
    private static double[] Capture(int rate, double amplitude, double frequency = 1000,
        double duration = 1.1, double noise = .0001)
    {
        var random = new Random(42);
        var data = new double[(int)(1.7 * rate)];
        for (int i = 0; i < data.Length; i++) data[i] = noise * (2 * random.NextDouble() - 1);
        var tone = SweepSignal.GenerateSine(rate, duration, frequency, amplitude);
        for (int i = 0; i < tone.Length; i++) data[i + rate / 4] += tone[i];
        return data;
    }

    [Theory]
    [InlineData(8000)]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    [InlineData(192000)]
    public void WeakPilotWithClockDriftAndStartupSpikePasses(int rate)
    {
        var data = Capture(rate, .002, 1000.5);
        data[0] = -1;
        var result = SingleEarPilot.Analyze(data, rate, ChannelSide.Left);
        Assert.True(result.HasSignal, result.Message);
        Assert.InRange(result.PeakDb, -55, -53);
        Assert.InRange(result.NoiseFloorDb, -86, -83);
    }

    [Theory]
    [InlineData(0, 1000, 1.1, .1)]
    [InlineData(.3, 60, 1.1, .0001)]
    [InlineData(.1, 1040, 1.1, .0001)]
    [InlineData(.1, 1000, .3, .0001)]
    [InlineData(.001, 1000, 1.1, .0001)]
    [InlineData(.02, 1000, 1.1, .02)]
    public void UnclearPilotStopsAndIdentifiesSelectedEar(double amp, double hz, double duration, double noise)
    {
        var data = Capture(Rate, amp, hz, duration, noise);
        var result = SingleEarPilot.Analyze(data, Rate, ChannelSide.Right);
        Assert.False(result.HasSignal);
        Assert.Contains("右耳（R）", result.Message);
    }

    [Fact]
    public void ConstantBackgroundToneAndIsolatedSpikeAreNotPilots()
    {
        var data = SweepSignal.GenerateSine(Rate, 1.7, 1000, .05);
        Assert.False(SingleEarPilot.Analyze(data, Rate, ChannelSide.Left).HasSignal);
        Array.Clear(data);
        data[0] = 1;
        Assert.False(SingleEarPilot.Analyze(data, Rate, ChannelSide.Left).HasSignal);
    }

    [Fact]
    public void InvalidOrClippedRecordingsFailClosed()
    {
        var data = Capture(Rate, .1);
        Assert.False(SingleEarPilot.Analyze(data[..Rate], Rate, ChannelSide.Left).HasSignal);
        data[Rate] = double.NaN;
        Assert.False(SingleEarPilot.Analyze(data, Rate, ChannelSide.Left).HasSignal);
        data[Rate] = 1;
        var result = SingleEarPilot.Analyze(data, Rate, ChannelSide.Left);
        Assert.False(result.HasSignal);
        Assert.Contains("削波", result.Message);
    }
}
