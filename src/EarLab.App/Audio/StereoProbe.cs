using EarLab.Dsp;

namespace EarLab.App.Audio;

/// <summary>分别播放两次相同的多音信号，比较每次两路输入、每路两次输入的差异。</summary>
public static class StereoProbe
{
    private static readonly int[] Frequencies = [500,1000,2500];
    private const double SeparationDb = 15;

    public static double[] Generate(int sampleRate, double amplitude = 0.05)
    {
        if (sampleRate < 8000 || !double.IsFinite(amplitude) || amplitude <= 0)
            throw new ArgumentOutOfRangeException();
        var signal = new double[(int)Math.Round(0.8*sampleRate)];
        foreach (int f in Frequencies)
        {
            var tone = SweepSignal.GenerateSine(sampleRate,0.8,f,Math.Min(amplitude,0.05)/Frequencies.Length);
            for(int i=0;i<signal.Length;i++) signal[i]+=tone[i];
        }
        return signal;
    }

    private static double Db(double value) => 20*Math.Log10(Math.Max(value,1e-12));

    // 每 50 ms 正交解调一次。取持续至少 300 ms 的信号，忽略开头和结尾的静音、偶发碰撞。
    private static (double Level, double Probe) ToneDb(double[] data,int rate,int frequency)
    {
        int n = rate/20;
        double step = 2*Math.PI*frequency/rate;
        var blocks = new List<double>();
        var probeBlocks = new List<double>();
        for(int start=0;start+n<=data.Length;start+=n)
        {
            double a=0,b=0,energy=0;
            for(int i=0;i<n;i++)
            {
                var (sin,cos)=Math.SinCos(step*i);
                a+=data[start+i]*sin;
                b+=data[start+i]*cos;
                energy+=data[start+i]*data[start+i];
            }
            double magnitudeSquared=a*a+b*b;
            double level=Db(2*Math.Sqrt(magnitudeSquared)/n);
            blocks.Add(level);
            // 主路需有明确的试音峰。白噪声在单个频点的平均功率占比为 2/n，
            // 要求至少 2%，且至少为白噪声期望的 8 倍。串音仍按原始电平判断。
            if(2*magnitudeSquared>=Math.Max(.02*n,16)*energy) probeBlocks.Add(level);
        }
        return (blocks.OrderDescending().ElementAt(5),
            probeBlocks.Count>=6 ? probeBlocks.OrderDescending().ElementAt(5) : Db(0));
    }

    private static bool IsCopy(double[][] pair)
    {
        double a=0,b=0,ab=0;
        for(int i=0;i<pair[0].Length;i++)
        {
            double x=pair[0][i],y=pair[1][i];
            a+=x*x;
            b+=y*y;
            ab+=x*y;
        }
        return a*b>0 && Math.Abs(ab)>0.99999*Math.Sqrt(a*b);
    }

    public static CaptureTopologyResult Analyze(double[][] leftPlayback,double[][] rightPlayback,int sampleRate)
    {
        var result=new CaptureTopologyResult { Channels=Math.Min(leftPlayback.Length,rightPlayback.Length) };
        CaptureTopologyResult Fail(string message) { result.Message=message; return result; }
        if(result.Channels<2) return Fail("输入不足两路，请选择单耳轮流测试。");
        if(leftPlayback.Length!=rightPlayback.Length) return Fail("两次试音的输入通道数发生变化，请重新检查设备。");
        double[][] signals=[leftPlayback[0],leftPlayback[1],rightPlayback[0],rightPlayback[1]];
        if(sampleRate<8000 || signals.Any(x=>x.Length<sampleRate*0.3 || x.Any(v=>!double.IsFinite(v)))
            || signals[0].Length!=signals[1].Length || signals[2].Length!=signals[3].Length)
            return Fail("试音录音不完整，请检查采集连接。");
        result.PeakDb=Db(signals.Max(x=>x.Max(v=>Math.Abs(v))));
        result.LeftRmsDb=Db(Math.Sqrt(signals[0].Average(x=>x*x)));
        result.RightRmsDb=Db(Math.Sqrt(signals[3].Average(x=>x*x)));
        if(result.PeakDb>=-1.5) return Fail("试音输入过强，请降低音量。");
        if(IsCopy(leftPlayback)||IsCopy(rightPlayback)) return Fail("两路输入疑似复制，请检查接线或改用单耳轮流测试。");

        int normal=0,reverse=0,hasLeft=0,hasRight=0;
        bool reverseConflict=false;
        foreach(int f in Frequencies)
        {
            var ll=ToneDb(signals[0],sampleRate,f);
            var lr=ToneDb(signals[1],sampleRate,f);
            var rl=ToneDb(signals[2],sampleRate,f);
            var rr=ToneDb(signals[3],sampleRate,f);
            if(Math.Max(ll.Probe,lr.Probe)>-65) hasLeft++;
            if(Math.Max(rl.Probe,rr.Probe)>-65) hasRight++;
            bool Independent(double a,double b,double x,double y) =>
                Math.Min(a,b)>-65 && Math.Min(a,b)-Math.Max(x,y)>=SeparationDb;
            if(Independent(ll.Probe,rr.Probe,lr.Level,rl.Level)) normal++;
            if(Independent(lr.Probe,rl.Probe,ll.Level,rr.Level)) reverse++;
            reverseConflict |= Independent(lr.Level,rl.Level,ll.Level,rr.Level);
        }
        if(hasLeft<2 || hasRight<2)
            return Fail((hasLeft<2 && hasRight<2 ? "双侧" : hasLeft<2 ? "左侧" : "右侧")+"试音信号不足，请检查耳塞和输入连接。");
        if(reverse>=2)
        {
            result.IsReversed=true;
            return Fail("左右通道疑似反接，请核对左右耳塞位置与输入接线。");
        }
        if(normal<2 || reverseConflict) return Fail("两路输入未能分离，可能共用一路或串音过强。请检查接线或改用单耳轮流测试。");
        result.Detected=result.IsStereo=true;
        result.Message="左右输入独立，支持 M2 双耳同测。";
        return result;
    }
}
