using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class TonalHighlightsTests
{
    private static List<CurvePoint> Curve(Func<double,double> shape) =>
        FrequencyCurve.CreateLogGrid(800).Select(f=>new CurvePoint(f,shape(f))).ToList();

    private static (string Title, IReadOnlyList<ListeningInsight> Items) Analyze(Func<double,double> shape)
    {
        var avg = Curve(shape);
        return TonalHighlights.Analyze(avg,Curve(_=>0),avg,avg);
    }

    [Fact]
    public void CloseToReferenceDoesNotForceFourTraits()
    {
        var result = Analyze(f=>.45*Math.Sin(Math.Log2(f/1000)*6));
        Assert.Contains("接近参考", result.Title);
        Assert.Equal(2,result.Items.Count);
        Assert.All(result.Items,i=>{Assert.Null(i.MarkerHz); Assert.InRange(i.DeltaDb!.Value,-.5,.5);});
    }

    [Theory]
    [InlineData(100,200,5,"低频")]
    [InlineData(200,500,-4,"中低频")]
    [InlineData(2000,5000,4,"中高频")]
    [InlineData(5000,8000,-4,"高频")]
    public void IsolatedBroadTraitsWinWithoutDuplicates(double low,double high,double gain,string label)
    {
        // 在频带边界明确放置样点，避免插值把外侧的台阶引入均值。
        var data = Curve(f=>f>=low && f<=high ? gain : 0);
        data.Add(new(low,gain));
        data.Add(new(high,gain));
        var sampled = FrequencyCurve.EnsureSorted(data);
        var result = TonalHighlights.Analyze(sampled,Curve(_=>0),sampled,sampled);
        Assert.Contains(label,result.Title);
        var primary=Assert.Single(result.Items,i=>i.MarkerHz!=null);
        Assert.InRange(primary.MarkerHz!.Value,low,high);
        Assert.Equal(gain,primary.DeltaDb!.Value,1);
    }

    [Fact]
    public void TrebleAndBassAreRelativeToReference()
    {
        double Reference(double f) => f<200 ? 5 : 0;
        var target = Curve(Reference);
        var avg = Curve(f=>Reference(f)+(f<200?-2:f>=8000?12:f>=5000?6:0));
        var result = TonalHighlights.Analyze(avg,target,avg,avg);
        Assert.StartsWith("高频高于参考",result.Title);
        Assert.Contains("kHz",result.Items[0].Evidence);
        Assert.InRange(result.Items[0].DeltaDb!.Value,5.8,6.2);
        var bass = Assert.Single(result.Items,i=>i.DeltaDb < 0);
        Assert.Contains("低于参考",bass.Text);
        Assert.True(bass.DeltaDb<0);
        Assert.Equal(2,result.Items.Count);
    }

    [Fact]
    public void AboveEightKhzAndIsolatedSpikesNeverDriveTitle()
    {
        var avg = Curve(f=>f>8000?15:0);
        avg[340].ValueDb=40;
        avg[565].ValueDb=-40;
        var result = TonalHighlights.Analyze(avg,Curve(_=>0),avg,avg);
        Assert.All(result.Items,i=>Assert.Null(i.MarkerHz));
    }

    [Theory]
    [InlineData(2900,6,"中高频")]
    [InlineData(380,-6,"中低频")]
    public void SustainedLocalFeatureHasSupportOnBothSides(double center,double gain,string label)
    {
        var result = Analyze(f=>gain*Math.Exp(-.5*Math.Pow(Math.Log2(f/center)/.11,2)));
        Assert.Contains(label,result.Title);
        var primary=Assert.Single(result.Items,i=>i.MarkerHz!=null);
        Assert.InRange(primary.MarkerHz!.Value,center*.95,center*1.05);
        Assert.Equal(Math.Sign(gain),Math.Sign(primary.DeltaDb!.Value));
    }

    [Fact]
    public void OppositeEarsAreNotReportedAsSharedTimbre()
    {
        var l=Curve(f=>f<200?9:0);
        var r=Curve(f=>f<200?-3:0);
        var avg=Curve(f=>f<200?3:0);
        var result=TonalHighlights.Analyze(avg,Curve(_=>0),l,r);
        Assert.Equal("balance",result.Items[0].Icon);
        Assert.Contains("左",result.Items[0].Text);
        Assert.DoesNotContain("复测",result.Items[0].Text);
        Assert.DoesNotContain("饱满",result.Title);
        var one=TonalHighlights.Analyze(l,Curve(_=>0),l,null);
        Assert.Contains("左耳",one.Title);
        Assert.DoesNotContain(one.Items,i=>i.Icon=="balance");
    }

    [Fact]
    public void AdjacentShiftsDescribeTheChangeInEmphasis()
    {
        var result=Analyze(f=>f<170?-2:f<300?2:0);
        Assert.Contains(result.Items,i=>i.DeltaDb<0);
        Assert.Contains(result.Items,i=>i.DeltaDb>0);
    }

    [Fact]
    public void DiverseTraitsAreBoundedAndRanked()
    {
        var result=Analyze(f=>f<200?-4:f<500?3:f<850?-3:f<2000?0:f<5000?4:7);
        Assert.InRange(result.Items.Count,2,4);
        Assert.Contains(result.Items,i=>i.DeltaDb>3);
        Assert.Equal(result.Items.Count,result.Items.DistinctBy(i=>i.Label).Count());
        Assert.All(result.Items,i=>
        {
            Assert.InRange(i.Label.Length,2,4);
            Assert.InRange(i.Text.Length,1,17);
            Assert.Contains("Hz",i.Evidence);
            Assert.DoesNotContain("dB",i.Evidence);
            Assert.NotNull(ToneSliderLibrary.Find(i.SliderId!));
        });
    }

    [Theory]
    [InlineData(145)]
    [InlineData(380)]
    [InlineData(560)]
    [InlineData(850)]
    [InlineData(1350)]
    [InlineData(2250)]
    [InlineData(3600)]
    [InlineData(6200)]
    public void MatchUsesSliderInfluenceAndRealFrequency(double center)
    {
        var result = Analyze(f=>-6*Math.Exp(-.5*Math.Pow(Math.Log2(f/center)/.13,2)));
        Assert.InRange(result.Items.Count,2,4);
        var marked=Assert.Single(result.Items,i=>i.MarkerHz!=null);
        var slider=ToneSliderLibrary.Find(marked.SliderId!)!;
        var band=ToneSliderLibrary.GetHighlightBand(slider);
        Assert.InRange(marked.MarkerHz!.Value,band.MinHz,band.MaxHz);
        Assert.InRange(marked.MarkerHz.Value,.95*center,1.05*center);
        Assert.True(marked.DeltaDb< -2);
        Assert.DoesNotContain("dB",marked.Evidence);
    }

    [Fact]
    public void ReliableValleySurvivesSeveralStrongerPeaks()
    {
        static double Bell(double f,double center)=>Math.Exp(-.5*Math.Pow(Math.Log2(f/center)/.13,2));
        var result=Analyze(f=>10*Bell(f,75)+8*Bell(f,320)-4*Bell(f,1500)+7*Bell(f,3300)+9*Bell(f,6800));
        Assert.InRange(result.Items.Count,2,4);
        Assert.Contains(result.Items,i=>i.DeltaDb< -2 && i.MarkerHz is >1400 and <1600);
        Assert.Contains(result.Items,i=>i.DeltaDb>4);
        Assert.Equal(result.Items.Count,result.Items.DistinctBy(i=>i.SliderId).Count());
    }

    [Fact]
    public void AFlatResponseGetsDistinctNeutralComparisonsNotMarkers()
    {
        var result=Analyze(_=>0);
        Assert.Equal(2,result.Items.Count);
        Assert.All(result.Items,i=>
        {
            Assert.Null(i.MarkerHz);
            Assert.Equal(0,i.DeltaDb);
            Assert.NotNull(ToneSliderLibrary.Find(i.SliderId!));
        });
        Assert.NotEqual(result.Items[0].SliderId,result.Items[1].SliderId);
    }

    [Fact]
    public void BrokenDataCannotBecomeTimbre()
    {
        var flat=Curve(_=>0);
        var broken=Curve(_=>3);
        broken[120].ValueDb=double.NaN;
        foreach(var invalid in new[]{broken,flat.Take(6).ToList(),flat.AsEnumerable().Reverse().ToList(),new List<CurvePoint>()})
        {
            var result=TonalHighlights.Analyze(invalid,flat,null,null);
            Assert.Contains("不足",result.Title);
            Assert.DoesNotContain("NaN",Assert.Single(result.Items).Evidence);
        }
    }
}
