using EarLab.Dsp;

public class HeadphonePhaseTests
{
    private const int Rate = 48000;

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1440, -1)]
    [InlineData(3111, 1)]
    public void PureDelayAndPolarityDoNotCreateRidges(int index, int sign)
    {
        var ir = new double[5760];
        ir[index] = sign;
        var p = HeadphonePhase.Estimate(ir, index, Rate, 60)!;
        Assert.All(p.Delay, d => Assert.True(Math.Abs(d.Milliseconds!.Value) < 1e-7));
        Assert.NotEmpty(p.ExcessAngles);
        Assert.All(p.ExcessAngles, point => Assert.Equal(sign < 0 ? 180 : 0,point.Degrees!.Value,7));
        Assert.Equal(1, p.Minimum[index], 8);
        Assert.Equal(sign, p.Excess[index], 8);
        Assert.True(p.Excess.Skip(index+1).All(x => Math.Abs(x) < 1e-8));
    }

    [Fact]
    public void MinimumPhaseChangesMagnitudeWithoutExcess()
    {
        var ir = new double[5760];
        for (int i = 0; i < 1500; i++) ir[1440+i] = Math.Pow(.95, i);
        var p = HeadphonePhase.Estimate(ir, 1440, Rate, 70)!;
        Assert.True(p.Minimum.Zip(ir).Max(pair => Math.Abs(pair.First - pair.Second)) < 1e-7);
        Assert.All(p.Delay, d => Assert.True(Math.Abs(d.Milliseconds!.Value) < 1e-6));
        Assert.Equal(1, p.Excess[1440], 7);
    }

    [Fact]
    public void AllPassMatchesAnalyticGroupDelay()
    {
        const double a = .96;
        var ir = new double[5760];
        ir[1440] = -a;
        for (int i = 1; i <= 1500; i++) ir[1440+i] = (1-a*a)*Math.Pow(a, i-1);
        var p = HeadphonePhase.Estimate(ir, 1440, Rate, 65)!;
        Assert.Equal(1, p.Minimum[1440], 7);
        Assert.True(p.Excess.Zip(ir).Max(pair => Math.Abs(pair.First - pair.Second)) < 1e-7);
        Assert.True(p.Delay.First().Milliseconds > .5);
        Assert.True(p.OffsetMs > 0);
        // 已知一阶全通 H(z)=(z^-1-a)/(1-a z^-1)，图上角度不应扣掉 EGD 中位值。
        Assert.All(p.ExcessAngles, sample =>
        {
            var z = System.Numerics.Complex.FromPolarCoordinates(1,-2*Math.PI*sample.Hz/Rate);
            Assert.Equal(((z-a)/(1-a*z)).Phase*180/Math.PI,sample.Degrees!.Value,6);
        });
        Assert.All(p.Delay, d =>
        {
            double expected = 1000d / Rate * (1-a*a) / (1+a*a-2*a*Math.Cos(2*Math.PI*d.Hz/Rate));
            Assert.True(Math.Abs(d.Milliseconds!.Value + p.OffsetMs - expected) < .001);
        });
    }

    [Fact]
    public void NullsBreakCurveAndBadInputsAreRejected()
    {
        var ir = new double[5760];
        Assert.Null(HeadphonePhase.Estimate(ir, 1440, Rate, 60));
        ir[1440] = ir[1446] = 1;
        var p = HeadphonePhase.Estimate(ir, 1440, Rate, 55)!;
        Assert.Contains(p.Delay, x => Math.Abs(x.Hz - 4000) < 5 && x.Milliseconds == null);
        Assert.Contains(p.ExcessAngles, x => Math.Abs(x.Hz - 4000) < 5 && x.Degrees == null);
        Assert.Equal(p.Delay.Select(d=>(d.Hz,d.Milliseconds.HasValue)),
            p.ExcessAngles.Select(d=>(d.Hz,d.Degrees.HasValue)));
        Assert.Contains(p.Delay, x => x.Hz > 4100 && x.Milliseconds != null);
        Assert.All(p.Excess, x => Assert.True(double.IsFinite(x)));
        Assert.Null(HeadphonePhase.Estimate(ir, 1440, Rate, 19));
        Assert.Null(HeadphonePhase.Estimate(ir, 1440, Rate, double.NaN));
        Assert.Null(HeadphonePhase.Estimate(ir, 1440, 0, 55));
        Assert.Null(HeadphonePhase.Estimate(ir, -1, Rate, 55));
        Assert.Null(HeadphonePhase.Estimate(ir[..1500], 1440, Rate, 55));
        ir[0] = double.PositiveInfinity;
        Assert.Null(HeadphonePhase.Estimate(ir, 1440, Rate, 55));
    }
}
