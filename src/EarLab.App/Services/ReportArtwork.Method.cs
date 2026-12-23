using System.Windows;
using System.Windows.Media;
using EarLab.Dsp;

namespace EarLab.App.Services;

internal sealed partial class ReportArtwork
{
    private void DrawTargets(HeadphoneInspectionSummary s,int y)
    {
        dc.DrawRoundedRectangle(Fade("#20394B","#17273D"),null,new Rect(44,y,812,116),18,18);
        if (s.Evidence is not {CloseCount: >1} e)
        {
            Text(s.MatchLabel,68,y+15,20,Muted);
            Text(s.TargetName,68,y+50,32,White,true,554);
            if (s.ShapeRmsDb is double rms)
            {
                Text("频响形状差",830,y+14,20,Muted,false,180,true);
                Text($"{rms:0.00} dB",830,y+45,36,Gold,true,195,true);
            }
            return;
        }
        Text(s.MatchLabel,68,y+10,19,Muted,false,520);
        Text("频响形状差",830,y+10,18,Muted,false,200,true);
        for (int i=0;i<2;i++)
        {
            var m=e.Ranking[i];
            int row=y+36+i*35;
            if (i==0) dc.DrawLine(new Pen(Ink(Gold),3){DashStyle=DashStyles.Dash},new(68,row+19),new(115,row+19));
            Text(m.Name,128,row,25,White,true,530);
            Text($"{m.ErrorDb:0.00} dB",830,row,25,Gold,true,172,true);
        }
    }

    private static int MusicHeight(HeadphoneInspectionSummary s) => s.Music.Length==0 ? 0 : 104;

    private void DrawMusic(HeadphoneInspectionSummary s,int y)
    {
        if (s.Music.Length==0) return;
        dc.DrawRoundedRectangle(Fade("#103738","#15283A"),null,new Rect(44,y+1,812,78),15,15);
        Text("试听推荐",65,y+23,23,Mint,true,112);
        Rule(186,y+23,186,y+57,"#386062",1.5);
        Text(s.Music,209,y+22,24,White,true,625);
    }

    private static int ContrastHeight(HeadphoneInspectionSummary s) =>
        s.Evidence is { Contrasts.Count: >0 } e ? 98+e.Contrasts.Count*62 : 0;

    private void DrawContrast(HeadphoneInspectionSummary s,int y)
    {
        var e=s.Evidence!;
        Text("随参考变化的听感",48,y,24,White,true);
        Text("同一副耳机   /   相对偏差",852,y+6,18,Muted,false,350,true);
        for (int i=0;i<2;i++) Text(e.Ranking[i].Name,350+258*i,y+43,20,Muted,true,238);
        for (int j=0;j<e.Contrasts.Count;j++)
        {
            var b=e.Contrasts[j];
            int top=y+78+j*62;
            dc.DrawRoundedRectangle(Ink("#15273B"),null,new Rect(45,top,810,54),10,10);
            Text(b.Label??"频段",60,top+11,21,White,true,97);
            Text(b.Range,168,top+13,18,Muted,false,161);
            for (int i=0;i<2;i++)
            {
                int x=350+258*i;
                Text(b.Reading(i),x,top+11,21,White,true,110);
                Text(ReportEvidence.Signed(b.Differences[i]),x+226,top+12,20,Gold,true,111,true);
            }
        }
    }

    private void DrawPair(HeadphoneInspectionSummary s,int y)
    {
        Rule(48,y,852,y);
        Text("左右一致性",48,y+13,28,White,true);
        Text($"整体形状差   {s.ChannelDiffAllDb:0.00} dB",852,y+16,25,Mint,true,439,true);
        if (s.LeftCurve==null || s.RightCurve==null) return;
        int[] edges=[100,200,500,2000,5000,8000];
        string[] labels=["100–200 Hz","200–500 Hz","0.5–2 kHz","2–5 kHz","5–8 kHz"];
        var differences=new double[5];
        for (int i=0;i<5;i++)
        {
            var values=FrequencyCurve.CreateLogGrid(80,edges[i],edges[i+1]).Select(f=>
                FrequencyCurve.InterpolateLog(s.LeftCurve,f)-FrequencyCurve.InterpolateLog(s.RightCurve,f));
            double rms=Math.Sqrt(values.Average(d=>d*d));
            differences[i]=Math.Round(rms,2);
            int x=46+163*i;
            dc.DrawRoundedRectangle(Ink("#13263A"),null,new Rect(x,y+66,154,83),12,12);
            Text(labels[i],x+14,y+74,18,Muted,false,134);
            Text($"{rms:0.00} dB",x+14,y+101,22,White,true,129);
        }
        double largest=differences.Max();
        string detail=largest<1 ? "五个频段均低于 1 dB"
            : differences.Count(v=>v==largest)==1 ? labels[Array.IndexOf(differences,largest)]+" 差异最大"
            : $"分段差异最高 {largest:0.00} dB";
        Text(detail,215,y+22,19,Muted,false,310);
    }

    // 没有时域数据时，用第三页展开已对齐的左右频响。与上方数据相同，仅在共同带宽内绘制。
    private void DrawPairCurves(HeadphoneInspectionSummary s,int y)
    {
        if (s.LeftCurve==null || s.RightCurve==null) return;
        Text("左右频响",48,y+10,28,White,true);
        Text("100 Hz–8 kHz    /    dB",200,y+19,18,Muted);
        var grid=FrequencyCurve.CreateLogGrid(385,100,8000);
        var rows=new[]{s.LeftCurve,s.RightCurve}.Select(curve=>grid.Select(f=>FrequencyCurve.InterpolateLog(curve,f)).ToArray()).ToArray();
        double max=5*Math.Ceiling(rows.Max(v=>v.Max())/5), min=5*Math.Floor(rows.Min(v=>v.Min())/5);
        if(max-min<5){max+=5;min-=5;}
        double X(double f)=>93+739*Math.Log(f/100)/Math.Log(80);
        double Y(double db)=>y+79+202*(max-db)/(max-min);
        for(int j=0;j<=4;j++)
        {
            double db=min+(max-min)*j/4;
            Text($"{db:0.##}",80,Y(db)-12,17,Muted,false,55,true);
            Rule(93,Y(db),832,Y(db));
        }
        foreach(int hz in new[]{100,200,500,1000,2000,5000,8000})
        {
            Rule(X(hz),y+79,X(hz),y+281);
            Text(hz>999 ? hz/1000+"k" : hz.ToString(),X(hz)-14,y+288,18,Muted);
        }
        for (int i=0;i<2;i++)
        {
            var pen=new Pen(Ink(i==0 ? Mint : Gold),3){LineJoin=PenLineJoin.Round};
            if (i==1) pen.DashStyle=DashStyles.Dash;
            int x=612+135*i;
            dc.DrawLine(pen,new(x,y+32),new(x+40,y+32));
            Text(i==0 ? "左耳" : "右耳",x+53,y+16,21,White);
            dc.DrawGeometry(null,pen,Path(grid.Select((hz,k)=>new Point(X(hz),Y(rows[i][k])))));
        }
        Text("已扣除两侧平均电平差，曲线越重合，左右调音越接近。",48,y+344,21,Muted);
    }

    private void Footer(HeadphoneInspectionSummary s,int height)
    {
        int y=height-124;
        Rule(48,y,852,y);
        Text(s.Conditions,48,y+18,18,Muted,false,373);
        Text("RLA 声学工作台",852,y+15,22,Mint,true,355,true);
        Text((s.TargetCurve!=null ? "听感取向来自原机频响。" : "仅展示原机实测。")+"100 Hz 以下易受密封影响，8 kHz 以上易受佩戴影响。",48,y+61,18,Muted,false,805);
    }
}
