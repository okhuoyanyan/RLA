using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>一张独立的矢量画布。只在最后栅格化，共用同一个预览、剪贴板和文件图源。</summary>
internal sealed partial class ReportArtwork(DrawingContext dc)
{
    private const string White = "#F3F8FF", Muted = "#A0B6CD", Mint = "#62F6DC", Gold = "#FFD288", Line = "#29394B";
    private static Color ColorOf(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static SolidColorBrush Ink(string hex) => new(ColorOf(hex));
    private static LinearGradientBrush Fade(string a,string b,double angle=0) => new(ColorOf(a),ColorOf(b),angle);
    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");

    private const int TimingHeight = 386;
    private const int PairHeight = 174;
    private const int OverviewHeight = 738;
    internal const int PageSize = 900;
    internal static int PageCount(HeadphoneInspectionSummary s) =>
        !s.HasAny || FeatureHeight(s)==0 && s.Timing==null && !s.ChannelDiffAllDb.HasValue
            ? 1 : s.Timing != null || s.ChannelDiffAllDb.HasValue ? 3 : 2;

    public static BitmapSource Render(HeadphoneInspectionSummary s)
    {
        int height = !s.HasAny ? 630 : OverviewHeight + FeatureHeight(s) + MusicHeight(s) + ContrastHeight(s) +
            (s.Timing == null ? 0 : TimingHeight) + (s.ChannelDiffAllDb.HasValue ? PairHeight : 0) + 132;
        return Raster(height, 2, art => art.Draw(s,height));
    }

    // 从相同的数据和绘图组件重新排版，每页都有型号和单位，不裁切长图。
    internal static BitmapSource[] Pages(HeadphoneInspectionSummary s)
    {
        int count = PageCount(s);
        return Enumerable.Range(0,count).Select(i => Raster(PageSize,1.2,art => art.DrawPage(s,i,count))).ToArray();
    }

    private static BitmapSource Raster(int height, double scale, Action<ReportArtwork> draw)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen()) draw(new ReportArtwork(context));
        var image = new RenderTargetBitmap((int)Math.Round(900*scale),(int)Math.Round(height*scale),
            96*scale,96*scale,PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    private double Text(string value,double x,double y,double size,string color=White,bool bold=false,double width=800,bool right=false)
    {
        var face = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"),FontStyles.Normal,
            bold ? FontWeights.Bold : FontWeights.Normal,FontStretches.Normal);
        var text = new FormattedText(value,Chinese,FlowDirection.LeftToRight,face,size,Ink(color),2);
        double scale = Math.Min(1,width / Math.Max(1,text.Width));
        dc.PushTransform(new TranslateTransform(right ? x-text.Width*scale : x,y + text.Height*(1-scale)/2));
        dc.PushTransform(new ScaleTransform(scale,scale));
        dc.DrawText(text,new Point());
        dc.Pop();
        dc.Pop();
        return text.Width*scale;
    }

    private void Rule(double x,double y,double x2,double y2,string color=Line,double thickness=1) =>
        dc.DrawLine(new Pen(Ink(color),thickness),new(x,y),new(x2,y2));

    private static StreamGeometry Path(IEnumerable<Point> points, bool filled=false)
    {
        var shape = new StreamGeometry();
        using var context = shape.Open();
        var list = points.ToList();
        context.BeginFigure(list[0],filled,filled);
        context.PolyLineTo(list.GetRange(1,list.Count-1),true,true);
        return shape;
    }

    private void Header(HeadphoneInspectionSummary s,int height)
    {
        dc.DrawRectangle(Fade("#102238","#090F1B",83),null,new Rect(0,0,900,height));
        dc.DrawEllipse(new RadialGradientBrush(ColorOf("#4239D9C5"),ColorOf("#0039D9C5")),null,new(739,122),353,307);
        // 一组逐渐旋转的偏心环，模拟振膜的轮廓，和下方真实曲线分离。
        dc.PushClip(new RectangleGeometry(new Rect(0,0,900,202)));
        for (int i=0;i<60;i++)
        {
            double t = i/59d;
            var center = new Point(704+146*t,107-80*t);
            dc.PushTransform(new RotateTransform(-47+98*t,center.X,center.Y));
            dc.DrawEllipse(null,new Pen(Fade("#0959ACFF","#C764FFE1",22),1.45),center,102+80*t,44+57*t);
            dc.Pop();
        }
        dc.Pop();
        for(int i=0;i<5;i++)
        {
            double h = new[]{12,24,36,20,10}[i];
            dc.DrawRoundedRectangle(Ink(Mint),null,new Rect(48+i*8,56-h/2,5,h),2.5,2.5);
        }
        Text("RLA",98,32,34,White,true);
        Text("耳 机 检 测 报 告",190,42,20,Muted,true);
        if (s.Model.Length > 17)
            dc.DrawRectangle(Fade("#FC102135","#64102135"),null,new Rect(36,95,832,98));
        Text(s.Model,44,84,71,White,true,s.Model.Length > 17 ? 804 : 548);
        if (s.HasAny) Text(s.RigLine,48,180,19,Muted,false,585);
        if (!s.HasAny)
        {
            Text("暂无可比较的原机测量",48,440,28,Muted);
            Text(s.TargetName,48,493,23,Gold);
            Text("本报告由 RLA 声学工作台生成",852,height-56,19,Mint,true,420,true);
            return;
        }
    }

    private void Overview(HeadphoneInspectionSummary s)
    {
        dc.PushTransform(new TranslateTransform(0,-188));
        Plot(s);
        dc.Pop();
        bool marked = s.FeatureHz is >=20 and <=20000 && s.FeatureDeltaDb.HasValue;
        Text(s.SignatureTitle,47,537,37,Mint,true,marked ? 475 : 805);
        if (marked && s.FeatureHz is double hz && s.FeatureDeltaDb is double delta)
        {
            double width=Text(TuningReportBuilder.FeatureLabel(hz,delta),852,548,21,"#FFB882",true,294,true);
            dc.DrawEllipse(Ink("#0E1D2B"),new Pen(Ink("#FFB882"),3),new(835-width,563),5,5);
        }
        DrawTargets(s,603);
    }

    private void Draw(HeadphoneInspectionSummary s,int height)
    {
        Header(s,height);
        if (!s.HasAny) return;
        Overview(s);
        int y=OverviewHeight;
        DrawFeatures(s,y);
        y+=FeatureHeight(s);
        DrawMusic(s,y);
        y+=MusicHeight(s);
        if (ContrastHeight(s)>0)
        {
            DrawContrast(s,y);
            y+=ContrastHeight(s);
        }
        if (s.ChannelDiffAllDb != null)
        {
            DrawPair(s,y);
            y+=PairHeight;
        }
        if (s.Timing != null) DrawTiming(s.Timing,y);
        Footer(s,height);
    }

    private void DrawPage(HeadphoneInspectionSummary s,int page,int count)
    {
        Header(s,PageSize);
        if (!s.HasAny) return;
        if (page==0)
        {
            Overview(s);
            Text(s.Evidence?.CloseCount>1 ? "听感取向依据相近参考的共同特征。虚线为第一条参考。" :
                s.TargetCurve==null ? s.Conditions : "虚线为图示参考，实线为未调音的测量结果。",48,756,21,Muted);
        }
        else if (page==1)
        {
            int y=206;
            DrawFeatures(s,y);
            y+=FeatureHeight(s);
            DrawMusic(s,y);
            y+=MusicHeight(s);
            if (ContrastHeight(s)>0)
            {
                if (y+ContrastHeight(s)+99<804 && s.Evidence is { Shared.Count: >0 } e)
                {
                    var common=e.Shared[0];
                    Text(common.Range+"   /   "+common.Label,48,y+3,21,White,true,300);
                    Text($"{e.Ranking[0].Name}   {ReportEvidence.Signed(common.Differences[0])}",852,y+2,20,Muted,false,485,true);
                    Text($"{e.Ranking[1].Name}   {ReportEvidence.Signed(common.Differences[1])}",852,y+37,20,Muted,false,485,true);
                    Rule(48,y+76,852,y+76);
                    y+=97;
                }
                double scale=Math.Min(1d,(804-y)/(double)ContrastHeight(s));
                dc.PushTransform(new TranslateTransform(450*(1-scale),y));
                dc.PushTransform(new ScaleTransform(scale,scale));
                DrawContrast(s,0);
                dc.Pop();
                dc.Pop();
            }
            else if (s.TargetCurve!=null)
            {
                Text("读数对照    "+s.TargetName,48,y+28,22,Muted,false,800);
                Text(s.SignatureTitle,48,y+78,35,Mint,true,800);
            }
            else Text("展示已测频段相对 1 kHz 的电平，未使用调音参考。",48,y+30,21,Muted);
        }
        else
        {
            int y=210;
            if (s.ChannelDiffAllDb!=null)
            {
                DrawPair(s,y);
                y+=PairHeight;
            }
            if (s.Timing!=null) DrawTiming(s.Timing,y);
            else DrawPairCurves(s,y+10);
        }
        Rule(48,812,852,812);
        Text(page switch { 0=>"原机频响",1=>s.TargetCurve==null ? "频段分布" : "听感取向",_=>s.Timing==null ? "左右对比" : "测量细节" },
            48,834,23,White,true);
        Text($"RLA   /   {page+1:00}   ·   {count:00}",852,835,20,Mint,true,310,true);
        for (int i=0;i<count;i++) dc.DrawRoundedRectangle(Ink(i==page ? Mint : "#365168"),null,
            new Rect(450-26*count+i*52,849,41,5),2.5,2.5);
    }

    private void BandRow(int row,BandInspection b)
    {
        int y=row*RowHeight;
        dc.PushTransform(new TranslateTransform(48,y+6));
        dc.DrawGeometry(null,new Pen(Ink(Mint),2.6){LineJoin=PenLineJoin.Round},Geometry.Parse(IconPath("wave")));
        dc.Pop();
        Text(b.Label,111,y+6,26,White,true);
        Text(b.Commentary,216,y+8,24,"#D9E6F4",false,374);
        Text(b.RangeLabel,718,y+11,19,Muted,false,125,true);
        Text(b.SignedBiasDb.ToString("+0.0;-0.0;0.0",CultureInfo.InvariantCulture)+" dB",852,y+7,24,Mint,true,120,true);
    }

    private void Plot(HeadphoneInspectionSummary s)
    {
        Text("原机频响",48,418,30,White,true);
        Text(s.TargetCurve==null ? "相对 1 kHz / dB" : "带内均值对齐 / dB",185,429,19,Muted);
        Rule(494,442,533,442,Mint,4);
        Text(s.ChannelLabel,548,425,22,White);
        if (s.TargetCurve != null)
        {
            dc.DrawLine(new Pen(Ink(Gold),3){DashStyle=DashStyles.Dash},new(689,442),new(733,442));
            Text("图示参考",750,425,22,White);
        }
        bool markFeature = s.FeatureHz is >=20 and <=20000 && s.FeatureDeltaDb.HasValue;
        const double l=94,r=836,bottom=671;
        double top=488;
        var measured=s.AvgCurve;
        if(measured is not {Count:>1}) return;
        var vals=measured.Concat(s.TargetCurve ?? []).Select(p=>p.ValueDb).ToArray();
        double step=Math.Max(5,Math.Ceiling((vals.Max()-vals.Min())/25)*5);
        double max=Math.Ceiling(vals.Max()/step)*step;
        double min=Math.Floor(vals.Min()/step)*step;
        if(max<=min){max+=step;min-=step;}
        double X(double hz) => l+(r-l)*Math.Log10(hz/20)/3;
        double Y(double db) => top+(bottom-top)*(max-db)/(max-min);
        foreach(int f in new[]{20,50,100,200,500,1000,2000,5000,10000,20000})
        {
            Rule(X(f),top,X(f),bottom);
            string mark=f>=1000 ? f/1000+"k" : f.ToString();
            Text(mark,X(f)-mark.Length*5.4,bottom+11,19,Muted);
        }
        for(double v=min;v<=max;v+=step)
        {
            Rule(l,Y(v),r,Y(v),v==0 ? "#627995" : Line);
            Text(v.ToString("+0;-0;0"),77,Y(v)-13,19,Muted,false,60,true);
        }
        dc.PushClip(new RectangleGeometry(new Rect(l,top-4,r-l,bottom-top+8)));
        var points=measured.Select(p=>new Point(X(p.Frequency),Y(p.ValueDb))).ToList();
        dc.DrawGeometry(Fade("#5962F6DC","#0062F6DC",90),null,Path([..points,new(points[^1].X,bottom),new(points[0].X,bottom)],true));
        if(s.TargetCurve != null)
            dc.DrawGeometry(null,new Pen(Ink(Gold),3.1){DashStyle=DashStyles.Dash},Path(s.TargetCurve.Select(p=>new Point(X(p.Frequency),Y(p.ValueDb)))));
        dc.DrawGeometry(null,new Pen(Ink(Mint),4.4){LineJoin=PenLineJoin.Round},Path(points));
        dc.Pop();
        if (markFeature && s.FeatureHz is double hz)
        {
            double x=X(hz),y=Y(FrequencyCurve.InterpolateLog(measured,hz));
            const string accent="#FFB882";
            dc.DrawEllipse(Ink("#0E1D2B"),new Pen(Ink(accent),3),new(x,y),5,5);
        }
    }
}
