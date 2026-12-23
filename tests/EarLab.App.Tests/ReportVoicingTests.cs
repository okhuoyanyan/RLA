using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class ReportVoicingTests
{
    private static List<CurvePoint> Curve(Func<double,double> shape)
    {
        var curve=FrequencyCurve.CreateLogGrid(801,100,8000).Select(f=>new CurvePoint(f,shape(f))).ToList();
        ReportComparison.Center(curve);
        return curve;
    }

    // 人工指定排序误差，单独检验排序之后的声底筛选。
    private static ReportComparison.Candidate Reference(double error,Func<double,double> difference) =>
        new(new TargetCurve(),Curve(f=>-difference(f)),error,error,error,error,error);

    [Theory]
    [InlineData(.3)]
    [InlineData(-2.5)]
    public void WeakOrOppositeThirdReferenceVetoesTheTraitEvenAtTieBoundary(double weak)
    {
        var flat=Curve(_=>0);
        var a=Reference(2,f=>f<180 ? 2.5 : 0);
        var b=Reference(2,f=>f<180 ? 3 : 0);
        var c=Reference(2.2,f=>f<180 ? weak : 0);
        var result=ReportVoicing.Analyze(flat,flat,flat,[a,b,c]);
        Assert.DoesNotContain("厚",result.Title+result.Music);
        Assert.DoesNotContain("整体接近",result.Title);
        Assert.All(result.Items,row=>Assert.True(row.LowHz==null || row.LowHz>180));
        var outside=ReportVoicing.Analyze(flat,flat,flat,[a,b,c with { Error=2.201 }]);
        Assert.Contains(outside.Items,row=>row.LowHz<180 && row.DeltaDb>1.5);
    }

    [Fact]
    public void SwappingReferencesPreservesTheSharedBandAndUpdatesOnlyItsReading()
    {
        var flat=Curve(_=>0);
        var a=Reference(2,f=>f is >2700 and <4200 ? 5 : 0);
        var b=Reference(2,f=>f is >3150 and <4800 ? 3.6 : 0);
        var ab=ReportVoicing.Analyze(flat,flat,flat,[a,b]);
        var ba=ReportVoicing.Analyze(flat,flat,flat,[b,a]);
        Assert.Equal(ab.Title,ba.Title);
        Assert.Equal(ab.Music,ba.Music);
        var first=ab.Items[0];
        var second=ba.Items[0];
        Assert.Equal(first with { DeltaDb=second.DeltaDb },second);
        Assert.InRange(first.MarkerHz!.Value,3150,4200);
        Assert.Contains(flat,p=>p.Frequency==first.MarkerHz);
        Assert.True(first.DeltaDb>second.DeltaDb);
        foreach (var (item,reference) in new[]{(first,a),(second,b)})
        {
            var points=FrequencyCurve.CreateLogGrid(80,item.LowHz!.Value,item.HighHz!.Value);
            Assert.Equal(points.Average(f=>-FrequencyCurve.InterpolateLog(reference.Curve,f)),item.DeltaDb!.Value,8);
        }
    }

    [Fact]
    public void ASpikeAgainstOneReferenceCannotBecomeTheSharedMarker()
    {
        var flat=Curve(_=>0);
        var a=Reference(2,f=>f is >2700 and <4200 ? 5 : 0);
        var b=Reference(2,f=>f is >3150 and <4800 ? 3.6 : 0);
        var marker=ReportVoicing.Analyze(flat,flat,flat,[a,b]).Items[0].MarkerHz!.Value;
        a.Curve.Single(p=>p.Frequency==marker).ValueDb-=35;
        ReportComparison.Center(a.Curve);
        var row=ReportVoicing.Analyze(flat,flat,flat,[a,b]).Items[0];
        Assert.NotNull(row.MarkerHz);
        Assert.NotEqual(marker,row.MarkerHz);
    }

    [Fact]
    public void OppositeCurvesAreNotNeutralOrAReasonToRecommendAGenre()
    {
        var flat=Curve(_=>0);
        var a=Reference(3,f=>f<900 ? 3 : -3);
        var b=Reference(3,f=>f<900 ? -3 : 3);
        var result=ReportVoicing.Analyze(flat,flat,flat,[a,b]);
        Assert.Contains("未见一致",result.Title);
        Assert.All(result.Items,row=>Assert.Null(row.SliderId));
        Assert.Contains("暂不",result.Music);
    }

    [Fact]
    public void OppositeDirectionsHaveDifferentListeningAdvice()
    {
        var flat=Curve(_=>0);
        var high=ReportVoicing.Analyze(flat,flat,flat,[Reference(1,f=>f>7000 ? 5 : 0)]);
        var low=ReportVoicing.Analyze(flat,flat,flat,[Reference(1,f=>f>7000 ? -5 : 0)]);
        Assert.NotEqual(high.Title,low.Title);
        Assert.NotEqual(high.Music,low.Music);
        foreach (var result in new[]{high,low})
        {
            Assert.InRange(result.Title.Length,4,14);
            Assert.InRange(result.Music.Length,1,25);
            Assert.DoesNotContain(result.Items,row=>row.Text.Contains("留意"));
        }
    }

    [Fact]
    public void EveryActiveSliderHasSpecificAdvice()
    {
        foreach (var tone in TonalSlider.Library)
        foreach (var direction in new[]{true,false})
        {
            var voice=TonalSlider.Describe(tone.Slider.Id,direction);
            Assert.True(!voice.Heading.Contains("局部"),tone.Slider.Id);
            Assert.InRange(voice.Music.Length,1,25);
        }
    }
}
