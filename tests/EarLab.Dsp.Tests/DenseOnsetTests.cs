using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public class DenseOnsetTests
{
    private static DecayGrid Analyze(int rate,int length,double span,bool dense,int slices=81)
    {
        var ir=new double[length];
        ir[0]=1;
        return ResponseTimeAnalysis.ComputeCumulativeSpectralDecay(ir,0,rate,span,40,slices,16,
            fMin:200,fMax:10000,normalizePerFrequency:true,windowMs:15,denseOnset:dense);
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    [InlineData(96000)]
    public void DenseOnset_HasRealEarlySlicesAndPreservesMarkers(int rate)
    {
        var grid=Analyze(rate,rate/10,40,true);
        Assert.Equal(81,grid.TimesMs.Count);
        double Sample(double ms)=>Math.Round(ms*rate/1000)*1000/rate;
        Assert.Equal(Sample(3),grid.TimesMs[33],9);
        Assert.Equal(Sample(4),grid.TimesMs[44],9);
        Assert.Equal(Sample(24),grid.TimesMs[64],9);
        Assert.Equal(40,grid.TimesMs[^1],9);
        Assert.InRange(grid.TimesMs[1],.08,.11);
        // 脉冲乘前沿升余弦窗，早期两片仍保留主峰的一部分。只修改时间标签会导致此测试失败。
        Assert.All(grid.LevelsDb,row=>
        {
            Assert.Equal(0,row[0],9);
            Assert.InRange(row[1],-10,-.01);
            Assert.InRange(row[2],-39.9,row[1]-.01);
            Assert.Equal(-40,row[4],9);
        });
    }

    [Theory]
    [InlineData(8000,800,40,81)]
    [InlineData(44100,900,40,81)]
    [InlineData(48000,110,40,81)]
    [InlineData(48000,4096,.1,81)]
    [InlineData(48000,4096,5,2)]
    public void DenseOnset_NeverRepeatsSamplesOrExceedsMeasuredSpan(int rate,int length,double span,int slices)
    {
        var grid=Analyze(rate,length,span,true,slices);
        int last=Math.Min((int)Math.Round(span*rate/1000),length*2/3);
        Assert.Equal(Math.Min(last+1,slices),grid.TimesMs.Count);
        Assert.Equal(0,grid.TimesMs[0]);
        Assert.Equal(last*1000d/rate,grid.TimesMs[^1],9);
        int previous=-1;
        foreach(double ms in grid.TimesMs)
        {
            int sample=(int)Math.Round(ms*rate/1000);
            Assert.True(sample>previous);
            Assert.Equal(sample*1000d/rate,ms,9);
            previous=sample;
        }
    }

    [Fact]
    public void DefaultRemainsUniform()
    {
        var ir=new double[4800];
        ir[0]=1;
        var grid=ResponseTimeAnalysis.ComputeCumulativeSpectralDecay(ir,0,48000,timeSpanMs:40,timeSlices:81);
        Assert.Equal(Enumerable.Range(0,81).Select(i=>i*.5),grid.TimesMs);
    }
}
