using System.IO;
using System.Windows.Media.Imaging;
using EarLab.App.Services;
using EarLab.App.Views;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class ReportSharingTests
{
    private static List<CurvePoint> Curve(Func<double,double> db) =>
        FrequencyCurve.CreateLogGrid(500,100,8000).Select(f=>new CurvePoint(f,db(f))).ToList();

    private static ReportComparison.Candidate Candidate(string name,double error,double bass)
    {
        var points=Curve(f=>f<295 ? -bass : 0);
        ReportComparison.Center(points);
        return new(new TargetCurve { Name=name },points,error,error,error,error,error);
    }

    [Fact]
    public void ChangingTheBaselineOnlyChangesTheComparisonAndDoesNotInventAConsensus()
    {
        var actual=Curve(_=>0);
        var a=Candidate("A",2,3.2);
        var b=Candidate("B",2.2,.30);
        var first=ReportEvidence.Build(actual,actual,actual,[a,b],[]);
        var swapped=ReportEvidence.Build(actual,actual,actual,[b with { Error=2 },a],[]);
        Assert.Equal(2, first.CloseCount);
        Assert.NotEmpty(first.Contrasts);
        Assert.True(first.Bands[0].Differences[0]>2);
        Assert.True(first.Bands[0].Differences[1]<.4);
        Assert.Equal(first.Bands[0].RelativeTo1k,swapped.Bands[0].RelativeTo1k);
        Assert.Equal(first.Bands[0].Differences.Reverse(),swapped.Bands[0].Differences);
        Assert.Empty(ReportEvidence.Build(actual,actual,actual,[a,b with { Error=2.201 }],[]).Contrasts);
        Assert.All(actual,p=>Assert.Equal(0,p.ValueDb));
    }

    [Fact]
    public void SavedAndClipboardHtmlContainEscapedProfessionalData()
    {
        var data=Curve(_=>0);
        var candidate=Candidate("测试 <curve> & A",1.7,3.1);
        ListeningInsight row=new("钢琴","高音柔和","5–7 kHz") {LowHz=5000,HighHz=7000};
        var evidence=ReportEvidence.Build(data,data,null,[candidate],[row]);
        var info=new HeadphoneInspectionSummary {Model="A & <B>",HasLeft=true,Evidence=evidence,TargetCurve=candidate.Curve};
        var html=ReportWindow.BuildHtml(info,[1,2,3]);
        Assert.Contains("钢琴 5–7 kHz",html);
        Assert.DoesNotContain("<curve>",html);
        Assert.Contains("测试 &lt;curve&gt; &amp; A",html);
        Assert.Contains("<details",html);
        Assert.Contains("</details><!--EndFragment-->",html);
        Assert.Null(evidence.Ranking.Single().RightDb);
        Assert.DoesNotContain("过剩群延迟",html);
        Assert.DoesNotContain("<script",html);
    }

    [Fact]
    public void SquareSlidesUseOnlyAvailableSectionsAndEncodeOffTheUiThread()
    {
        Exception? error=null;
        var thread=new Thread(()=>
        {
            try
            {
                var curve=Curve(f=>Math.Log(f));
                HeadphoneInspectionSummary Data(bool pair)=>new()
                {
                    Model="示例",HasLeft=true,HasRight=pair,LeftCurve=curve,RightCurve=pair ? curve : null,AvgCurve=curve,
                    ChannelDiffAllDb=pair ? 0 : null, Bands=[new("中频","500 Hz–2 kHz",0,0,"接近 1 kHz")]
                };
                Assert.Equal(1,ReportArtwork.PageCount(new()));
                Assert.Equal(2,ReportArtwork.PageCount(Data(false)));
                var slides=ReportArtwork.Pages(Data(true));
                Assert.Equal(3,slides.Length);
                Assert.All(slides,page=>{Assert.Equal(1080,page.PixelWidth); Assert.Equal(1080,page.PixelHeight); Assert.True(page.IsFrozen);});
                var bytes=Task.Run(()=>ReportGif.Encode(slides)).GetAwaiter().GetResult();
                using var stream=new MemoryStream(bytes);
                var decoded=new GifBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                Assert.Equal(3,decoded.Frames.Count);
                Assert.All(decoded.Frames,frame=>Assert.Equal(1080,frame.PixelWidth));
            }
            catch(Exception ex) { error=ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(error);
    }
}
