using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public class DecayListeningTests
{
    private static DecayGrid Grid(bool bass, Func<double,int,double> level)
    {
        var hz = Enumerable.Range(0,121)
            .Select(i => bass ? 60+2.0*i : 200*Math.Pow(50,i/120d)).ToList();
        return new()
        {
            FrequenciesHz = hz, Method = "CSD 各频点峰值归一", DynamicRangeDb = 40,
            TimesMs = Enumerable.Range(0,41).Select(i => bass ? i : i/8d).ToList(),
            LevelsDb = hz.Select(f => Enumerable.Range(0,41).Select(i => i == 0 ? 0d : level(f,i)).ToList()).ToList()
        };
    }

    private static IReadOnlyList<ListeningInsight> Insights(DecayGrid? grid,bool bass,double? resonant,double? peak = null)
    {
        var report = new HeadphoneDecayReport("M1",bass ? null : grid,bass ? grid : null,"","")
        {
            WaterfallGrid = grid,
            HighResonanceHz = bass ? null : resonant,
            BassResonanceHz = bass ? resonant : null
        };
        return DecayListening.ForReport(report,peak);
    }

    [Fact]
    public void LongWindowIsTheSourceOfDisplayedValuesAndShortWindowOnlyChecksClaims()
    {
        var report = new HeadphoneDecayReport("M1",Grid(false,(_,_)=>-10),null,"","")
        {
            WaterfallGrid = Grid(false,(_,_)=>-34)
        };
        var cue = Assert.Single(DecayListening.ForReport(report,6500),l=>l.Label=="镲片");
        Assert.Equal("−34 dB",cue.Reading);
        Assert.DoesNotContain("未见持续",cue.Text);
    }

    [Fact]
    public void BrightButBriefRequiresIndependentFrequencyEvidence()
    {
        var g = Grid(false,(_,_) => -32);
        Assert.DoesNotContain(Insights(g,false,null),l => l.Text.Contains("偏亮"));
        var lines = Insights(g,false,null,6500).OrderByDescending(l=>l.Label=="镲片").ToArray();
        Assert.Equal("镲片",lines[0].Label);
        Assert.Contains("偏亮",lines[0].Text);
        Assert.Contains("未见持续金属余振",lines[0].Text);
        Assert.InRange(lines.Length,2,4);
        Assert.Equal("6.5 kHz · 3 ms",lines[0].Evidence);
        Assert.Equal("−32 dB",lines[0].Reading);
        Assert.DoesNotContain(lines,l => l.Text.Contains("延长"));
    }

    [Fact]
    public void OnlyValidatedPersistentPeakCanSuggestMetallicAftertone()
    {
        var g = Grid(false,(f,_) => Math.Abs(f-6500)<380 ? -12 : -40);
        var confirmed = Insights(g,false,6500,6500);
        Assert.Contains("金属余音",confirmed[0].Text);
        Assert.Single(confirmed,l => l.Label=="镲片");
        Assert.DoesNotContain(Insights(g,false,null,6500),l => l.Text.Contains("金属余音"));
        var oneTime = Grid(false,(_,i) => i==24 ? -5 : -40);
        var oneBin = Grid(true,(f,_) => f==130 ? -5 : -40);
        Assert.DoesNotContain(Insights(oneTime,false,6500),l => l.Text.Contains("金属余音"));
        Assert.DoesNotContain(Insights(oneBin,true,130),l => l.Text.Contains("叠在一起"));
    }

    [Fact]
    public void BassFrequencySelectsInstrumentAndEvidence()
    {
        var g = Grid(true,(f,_) => f is >=105 and <180 ? -13 : -40);
        var confirmed = Insights(g,true,130);
        Assert.Equal("贝斯",confirmed[0].Label);
        Assert.Contains("叠在一起",confirmed[0].Text);
        Assert.Equal("130 Hz · 24 ms",confirmed[0].Evidence);
        Assert.Equal("−13 dB",confirmed[0].Reading);
        Assert.Contains(confirmed,l=>l.Reading=="≤−40 dB");
        var relative = Insights(g,true,null);
        Assert.DoesNotContain(relative,l=>l.Text.Contains("叠在一起"));
        Assert.All(Insights(Grid(true,(_,_) => -10),true,null),l=>Assert.Contains("底噪",l.Text));
    }

    [Fact]
    public void PianoContrastAndCymbalBrightnessHaveSeparateEvidence()
    {
        var g = Grid(false,(f,i) => f<850 ? -Math.Min(24,i*2) : -Math.Min(40,i*5));
        var rows = Insights(g,false,null,7290);
        Assert.Equal(2,rows.Count);
        Assert.Contains("敲击",rows[1].Text);
        Assert.Equal("7.29 kHz · 3 ms",rows[1].Evidence);
        Assert.Equal("≤−40 dB",rows[1].Reading);
        Assert.Contains("触键",rows[0].Text);
        Assert.Contains("琴身",rows[0].Text);
        Assert.Equal("200–850 Hz · 3 ms",rows[0].Evidence);
        Assert.Equal("−24 dB",rows[0].Reading);
        var flatBackground = Grid(false,(f,_) => f<850 ? -24 : -40);
        var neutral = Insights(flatBackground,false,null)[0];
        Assert.Contains("底噪",neutral.Text);
        Assert.DoesNotContain("琴身",neutral.Text);
        var shortDifference = Grid(false,(f,i) => f<850 && i==24 ? -24 : -40);
        Assert.DoesNotContain(Insights(shortDifference,false,null),l=>l.Text.Contains("琴身"));
    }

    [Fact]
    public void BassComparisonNeedsBothBandsAndMultipleTimes()
    {
        var g = Grid(true,(f,i) => -Math.Min(40,Math.Min(33,11+i) + (f<105 ? 0 : f<180 ? 3 : 7)));
        var item = Insights(g,true,null)[0];
        Assert.Equal("底鼓",item.Label);
        Assert.Contains("稍晚消退",item.Text);
        Assert.Equal("60–105 Hz · 24 ms",item.Evidence);
        Assert.Equal("−33 dB",item.Reading);
        var upper = Insights(g,true,null)[1];
        Assert.Equal("180–300 Hz · 24 ms",upper.Evidence);
        Assert.Contains("停弓",upper.Text);
        Assert.Equal("≤−40 dB",upper.Reading);
        var uniform = Grid(true,(_,i)=> -Math.Min(40,10+2*i));
        Assert.All(Insights(uniform,true,null),l=>Assert.Contains("残留已较低",l.Text));
        var lateRise = Grid(true,(f,i) => i>25 && f<105 ? -12 : -Math.Min(40,10+2*i));
        Assert.Contains("回升",Insights(lateRise,true,null)[0].Text);
    }

    [Fact]
    public void LateRecoveryAndResonanceOverrideQuickDecay()
    {
        var recovery = Grid(false,(_,i) => i>=27 ? -10 : -35);
        var item = Assert.Single(Insights(recovery,false,null,7000),l=>l.Label=="镲片");
        Assert.DoesNotContain("未见",item.Text);
        Assert.Contains("回升",item.Text);
        var sustained = Grid(true,(f,i) => Math.Abs(f-80)<8 ? -9 : -Math.Min(40,10+2*i));
        var verified = Insights(sustained,true,80)[0];
        Assert.Contains("拖长",verified.Text);
        Assert.DoesNotContain("不易",verified.Text);
    }

    [Fact]
    public void DifferentRegionsCanBeTheMostInformativeEvenWithoutConfirmedResonance()
    {
        var voice = Grid(false,(f,_)=> f is >= 850 and < 2000 ? -13 : -39);
        var low = Grid(true,(f,_)=> f is >=105 and <180 ? -14 : -38);
        Assert.Equal("人声",Insights(voice,false,null)[0].Label);
        Assert.Equal("贝斯",Insights(low,true,null)[0].Label);
        Assert.Contains("底噪",Insights(voice,false,null)[0].Text);
    }

    [Fact]
    public void IndependentImpulseCheckSupportsTheListeningCue()
    {
        var m = new MeasurementResult
        {
            Side = ChannelSide.Left, ModeCode = "M1", CaptureSampleRate = 48000,
            Quality = "Good", HasSignal = true, ImpulsePeakIndex = 0
        };
        m.ImpulseResponse = Enumerable.Range(0,4320).Select(i => i == 0 ? 1 :
            .08 * Math.Exp(-i/1920d) * Math.Sin(2*Math.PI*120*i/48000)).ToList();
        var report = HeadphoneDecayAnalyzer.Analyze([m])!;
        var lines = DecayListening.ForReport(report,null);
        Assert.Contains("叠在一起",lines[0].Text);
        m.ModeCode = "M2";
        var noTimeData = HeadphoneDecayAnalyzer.Analyze([m]);
        Assert.Null(noTimeData);
    }

    [Fact]
    public void ShortMissingOrInvalidInputCannotCreateAdvice()
    {
        Assert.Empty(Insights(null,false,6000,6000));
        var sparse = Grid(true,(_,_)=>-10);
        sparse.TimesMs = [0,8,16,24,32,40];
        sparse.LevelsDb = sparse.LevelsDb.Select(row=>row.Take(6).ToList()).ToList();
        Assert.All(Insights(sparse,true,null),l=>Assert.Contains("底噪",l.Text));
        foreach(bool bass in new[]{false,true})
        {
            var g = Grid(bass,(_,_) => -32);
            g.TimesMs = g.TimesMs.Select(t => t/3).ToList();
            Assert.Empty(Insights(g,bass,null,6500));
            g = Grid(bass,(_,_) => -32);
            g.Method = "M2";
            Assert.Empty(Insights(g,bass,null,6500));
            g.Method = "M1";
            g.LevelsDb[1][1] = double.NaN;
            Assert.Empty(Insights(g,bass,null,6500));
            g.LevelsDb[1].Clear();
            Assert.Empty(Insights(g,bass,null,6500));
        }
    }

    [Theory]
    [InlineData(true,80,"drum")]
    [InlineData(true,130,"bass")]
    [InlineData(true,240,"string")]
    [InlineData(false,440,"piano")]
    [InlineData(false,1200,"vocal")]
    [InlineData(false,3300,"string")]
    [InlineData(false,6300,"treble")]
    public void CompactEvidencePerInstrument(bool bass,double hz,string icon)
    {
        var g = Grid(bass,(f,_) => Math.Abs(f-hz) < .13*hz ? -14 : -32);
        var rows = Insights(g,bass,hz);
        Assert.InRange(rows.Count,2,4);
        Assert.Equal(icon,rows[0].Icon);
        Assert.All(rows,row =>
        {
            Assert.InRange(row.Label.Length,2,4);
            Assert.InRange(row.Text.Length,1,17);
            Assert.EndsWith(" ms",row.Evidence);
            Assert.EndsWith(" dB",row.Reading);
        });
    }
}
