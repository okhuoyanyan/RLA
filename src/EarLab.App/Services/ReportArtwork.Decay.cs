using System.Windows;
using System.Windows.Media;
using EarLab.Dsp;

namespace EarLab.App.Services;

internal sealed partial class ReportArtwork
{
    private const int WaterfallHeight = 572;

    private static bool Drawable(DecayGrid? grid)
    {
        static bool Increasing(List<double> a) => a.Count > 1 && a.All(double.IsFinite)
            && a.Skip(1).Select((x,i) => x > a[i]).All(x=>x);
        return grid is { DynamicRangeDb: >0 } && double.IsFinite(grid.DynamicRangeDb)
            && Increasing(grid.FrequenciesHz) && grid.FrequenciesHz[0]>0 && Increasing(grid.TimesMs)
            && grid.LevelsDb.Count == grid.FrequenciesHz.Count
            && grid.LevelsDb.All(row => row.Count == grid.TimesMs.Count && row.All(double.IsFinite));
    }

    private static DecayGrid? ReportGrid(HeadphoneInspectionSummary s) =>
        s.DecayReport?.WaterfallGrid ?? s.DecayReport?.HighGrid;

    private static int DecayHeight(HeadphoneInspectionSummary s) =>
        Drawable(ReportGrid(s)) ? WaterfallHeight+ListeningHeight(s.DecayInsights) : 0;

    private bool DrawDecay(HeadphoneInspectionSummary s,int y)
    {
        var grid=ReportGrid(s);
        if (grid==null || !Drawable(grid)) return false;
        Rule(48,y,852,y);
        Text("频谱衰减",48,y+21,30,White,true);
        Text("3D 瀑布图   /   山脊越高，残留越强",852,y+31,20,Muted,false,540,true);
        Waterfall(grid,y);
        Text(s.DecayHeadline,48,y+513,29,Mint,true,804);
        DrawListening(s.DecayInsights,y+WaterfallHeight);
        return true;
    }

    private static readonly Color[] RidgeColors =
        new[]{"#1C334C","#3270BA","#35ABC8","#4DCFC9","#73EFD0","#FFDF94"}.Select(ColorOf).ToArray();

    private static LinearGradientBrush LevelGradient(double top,double bottom)
    {
        var brush=new LinearGradientBrush
        {
            MappingMode=BrushMappingMode.Absolute, StartPoint=new(0,bottom), EndPoint=new(0,top)
        };
        for(int i=0;i<RidgeColors.Length;i++)
            brush.GradientStops.Add(new(RidgeColors[i],i/(double)(RidgeColors.Length-1)));
        return brush;
    }

    // 以 log(1 + t/ms) 展开最早几毫秒。轴刻度和每一条山脊共用同一个变换。
    private static IEnumerable<double> TimeTicks(double start,double end)
    {
        yield return start;
        double span=end-start;
        double last=0;
        foreach(double v in new[]{.25,.5,1,2,3,5,8,12,20,30,40})
        {
            if(v>=span) break;
            if(span>=30 && v is not (1 or 3 or 8 or 20)) continue;
            double depth=Math.Log(1+v)/Math.Log(1+span);
            if(depth-last<.155 || 1-depth<.155) continue;
            yield return start+v;
            last=depth;
        }
        yield return end;
    }

    private void Waterfall(DecayGrid grid,int y)
    {
        const double x0=104,span=570,dx=124,dy=164,dz=178;
        var f=grid.FrequenciesHz;
        var t=grid.TimesMs;
        double bottom=y+295;
        double Depth(double ms)=>Math.Log(1+ms-t[0])/Math.Log(1+t[^1]-t[0]);
        double X(double hz,double depth)=>x0+span*Math.Log(hz/f[0])/Math.Log(f[^1]/f[0])+dx*(1-depth);
        double Y(double level,double depth)=>bottom+dy*depth-dz*Math.Clamp(1+level/grid.DynamicRangeDb,0,1);
        Text("dB",81,y+77,19,Muted,false,68,true);
        for(int i=0;i<=4;i++)
        {
            double level=i==0 ? 0 : -grid.DynamicRangeDb*i/4;
            double h=Y(level,0);
            Rule(x0,h,x0+dx+span,h,Line);
            Text(level.ToString("0"),81,h-14,20,Muted,false,67,true);
        }

        var hzTicks=new List<double>{ f[0] };
        foreach(double hz in new[]{100,200,500,1000,2000,5000})
            if (X(hz,1)-X(hzTicks[^1],1)>50 && X(f[^1],1)-X(hz,1)>50) hzTicks.Add(hz);
        hzTicks.Add(f[^1]);
        foreach(double hz in hzTicks)
        {
            double xf=X(hz,1),xb=X(hz,0);
            Rule(xb,Y(0,0),xb,bottom);
            Rule(xb,bottom,xf,bottom+dy);
            Rule(xf,bottom+dy,xf,bottom+dy+6,Muted);
            string label=hz>=1000 ? $"{hz/1000:0.#}k" : hz.ToString("0");
            Text(label,xf-label.Length*5.5,bottom+dy+9,20,Muted);
        }
        Text("Hz",743,bottom+dy+9,20,Muted);
        Text("ms",851,bottom-51,19,Muted,false,60,true);
        foreach(double ms in TimeTicks(t[0],t[^1]))
        {
            double depth=Depth(ms);
            double x=X(f[^1],depth),h=bottom+depth*dy;
            Rule(X(f[0],depth),h,x+9,h,Line);
            Text(ms.ToString("0.##"),x+15,h-14,19,Muted,false,46);
        }

        // 由远及近绘制有遮挡的实测截面。保留早期和末尾，晚期过密时才跳过相邻切片。
        double previous=-1;
        for(int k=0;k<t.Count;k++)
        {
            double depth=Depth(t[k]);
            if(k<t.Count-1 && (depth-previous)*dy<3.1) continue;
            previous=depth;
            var ridge=f.Select((hz,i)=>new Point(X(hz,depth),Y(grid.LevelsDb[i][k],depth))).ToList();
            double floor=bottom+depth*dy;
            var fill=Path([..ridge,new(ridge[^1].X,floor),new(ridge[0].X,floor)],true);
            dc.DrawGeometry(Fade("#123953","#0B1D33",90),null,fill);
            dc.DrawGeometry(null,new Pen(LevelGradient(floor-dz,floor),k==0 ? 3 : 1.85)
                { LineJoin=PenLineJoin.Round },Path(ridge));
        }
    }
}
