using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public class PhaseReferenceTests
{
    private const int Rate = 48000;
    private const int Gap = 13;

    [Theory]
    [InlineData(120, 0)]
    [InlineData(87.5, .4)]
    public void Sweep_RemovesWindowOffsetButPreservesFilterPhase(double windowMs, double echo)
    {
        var sweep = SweepSignal.GenerateLogSweep(Rate, .6);
        var capture = new double[sweep.Length + 9000];
        for (int i = 0; i < sweep.Length; i++)
        {
            capture[i + 913] += sweep[i];
            capture[i + 913 + Gap] += echo * sweep[i];
        }
        var result = ResponseTimeAnalysis.AnalyzeFromCapturedSweep(capture, sweep, Rate, windowMs);
        int length = (int)(Rate * windowMs / 1000);
        int origin = length / 4;
        Assert.Equal(length, result.ImpulseResponse.Count);
        Assert.Equal(origin, result.ImpulsePeakIndex);
        Assert.Equal(1, result.ImpulseResponse[origin], 10);
        double Hann(int i) => .5 - .5 * Math.Cos(2 * Math.PI * i / (length - 1));
        CheckResponse(result.PhaseDegrees, result.GroupDelayMs, echo * Hann(origin + Gap) / Hann(origin), .06, .001);
    }

    [Theory]
    [InlineData(103, 0)]
    [InlineData(1234, .4)]
    public void Average_AlignsShiftedInvertedPulsesAndInterpolatesBetweenBins(int origin, double echo)
    {
        double[] Pulse(int index, double sign)
        {
            var samples = new double[4096];
            samples[index] = sign;
            samples[index + Gap] = sign * echo;
            return samples;
        }
        var result = ResponseTimeAnalysis.AverageAlignedImpulseResponses(
            [(Pulse(origin, 1), origin), (Pulse(origin + 57, -1), origin + 57)], Rate);
        Assert.Equal(2, result.Count);
        Assert.Equal(origin, result.ImpulsePeakIndex);
        Assert.Equal(echo, result.ImpulseResponse[origin + Gap], 10);
        CheckResponse(result.PhaseDegrees, result.GroupDelayMs, echo, .01, .0005);
    }

    private static void CheckResponse(List<CurvePoint> phase, List<CurvePoint> delay,
        double echo, double degreesTolerance, double msTolerance)
    {
        // H = 1 + echo * exp(-i * angle). 直接用解析式求相位和群延迟。
        double Angle(double f) => 2 * Math.PI * f * Gap / Rate;
        double Degrees(double f) => Math.Atan2(-echo * Math.Sin(Angle(f)), 1 + echo * Math.Cos(Angle(f))) * 180 / Math.PI;
        double Ms(double f) => 1000d * Gap / Rate * echo * (Math.Cos(Angle(f)) + echo)
            / (1 + 2 * echo * Math.Cos(Angle(f)) + echo * echo);

        var grid = FrequencyCurve.CreateLogGrid().Where(f => f >= 100 && f <= 10000).ToArray();
        Assert.Equal(grid, phase.Select(p => p.Frequency));
        Assert.Equal(grid, delay.Select(p => p.Frequency));
        double phaseError = phase.Max(p => Math.Abs(p.ValueDb - (Degrees(p.Frequency) - Degrees(1000))));
        double delayError = delay.Max(p => Math.Abs(p.ValueDb - (Ms(p.Frequency) - Ms(1000))));
        Assert.InRange(phaseError, 0, degreesTolerance);
        Assert.InRange(delayError, 0, msTolerance);
    }
}
