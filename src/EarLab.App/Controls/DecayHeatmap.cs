using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EarLab.Dsp;

namespace EarLab.App.Controls;

/// <summary>
/// 通用 ARTA 风格 3D CSD 瀑布图（默认）与 2D 时频热力图切换控件：
/// - 3D 瀑布图采用画家算法逐层遮挡填充，对数频率 X、衰减电平 dB Y、时间 ms Z；
/// - 支持鼠标左键拖动微调斜角透视，双击复位为经典 ARTA 视角。
/// </summary>
public sealed class DecayHeatmap : FrameworkElement
{
    private DecayGrid? _data;
    private readonly Typeface _typeface = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly Typeface _bold = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private bool _waterfall3D = true;
    private double _skewXFrac = 0.16; // 3D 时间轴向右倾斜比例
    private double _skewYFrac = 0.42; // 3D 时间轴向下展开比例
    private bool _dragging;
    private Point _lastPt;

    public string EmptyText { get; set; } = "没有时域数据（需要 M1 同设备扫频）";
    public string SubtitleText { get; set; } = "";

    public bool Waterfall3D
    {
        get => _waterfall3D;
        set { if (_waterfall3D != value) { _waterfall3D = value; InvalidateVisual(); } }
    }

    public DecayHeatmap()
    {
        ClipToBounds = true;
        Cursor = Cursors.Arrow;
    }

    public void SetData(DecayGrid? data) { _data = data; InvalidateVisual(); }

    public void ResetView()
    {
        _skewXFrac = 0.16;
        _skewYFrac = 0.42;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!_waterfall3D) return;
        if (e.ClickCount == 2) { ResetView(); e.Handled = true; return; }
        _dragging = true;
        _lastPt = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || !_waterfall3D) return;
        var p = e.GetPosition(this);
        double dx = p.X - _lastPt.X;
        double dy = p.Y - _lastPt.Y;
        _lastPt = p;
        _skewXFrac = Math.Clamp(_skewXFrac - dx * 0.0008, 0.04, 0.28);
        _skewYFrac = Math.Clamp(_skewYFrac + dy * 0.0012, 0.20, 0.56);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragging) { _dragging = false; ReleaseMouseCapture(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 80 || h < 80) return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var bgBrush = new SolidColorBrush(Color.FromRgb(4, 7, 13)); bgBrush.Freeze();
        var borderPen = new Pen(new SolidColorBrush(Color.FromRgb(35, 49, 72)), 1.0); borderPen.Freeze();
        dc.DrawRoundedRectangle(bgBrush, borderPen, new Rect(0, 0, w, h), 8, 8);

        if (_data == null || _data.FrequenciesHz.Count < 2 || _data.TimesMs.Count < 2 || _data.LevelsDb.Count == 0)
        {
            var empty = Text(EmptyText, 12, new SolidColorBrush(Color.FromRgb(140, 158, 180)), dpi, false);
            dc.DrawText(empty, new Point((w - empty.Width) * 0.5, (h - empty.Height) * 0.5));
            return;
        }

        if (_waterfall3D) RenderWaterfall3D(dc, w, h, dpi, _data);
        else RenderHeatmap2D(dc, w, h, dpi, _data);
    }

    private void RenderWaterfall3D(DrawingContext dc, double w, double h, double dpi, DecayGrid d)
    {
        double dr = Math.Max(1, d.DynamicRangeDb);
        double minF = d.FrequenciesHz[0], maxF = d.FrequenciesHz[^1];
        double logSpan = Math.Log(maxF / minF);
        int nf = d.LevelsDb.Count;
        int nt = d.LevelsDb[0].Count;
        double tMin = d.TimesMs[0], tMax = d.TimesMs[^1];

        // 布局：左侧留 dB 色条与刻度，右侧留斜向时间轴，底部留频率轴，顶部留标题
        double padL = 62, padR = 54, padT = 30, padB = 42;
        double innerW = Math.Max(120, w - padL - padR);
        double innerH = Math.Max(120, h - padT - padB);

        double shiftXTotal = innerW * _skewXFrac;
        double shiftYTotal = innerH * _skewYFrac;
        double plotW = innerW - shiftXTotal;
        double ampH = innerH - shiftYTotal;

        // 后排 (t = 0) 右上角；前排 (t = Tmax) 左下角 —— 与 ARTA 经典视角一致！
        Point Proj(double uFreq, double vDb01, double wTime)
        {
            // wTime: 0 = back (t=0), 1 = front (t=Tmax)
            double x = padL + shiftXTotal * (1.0 - wTime) + uFreq * plotW;
            double baseY = padT + ampH + wTime * shiftYTotal;
            double y = baseY - vDb01 * ampH;
            return new Point(x, y);
        }

        // 标题
        var title = Text("累积频谱衰减   /   CSD", 13, new SolidColorBrush(Color.FromRgb(218, 228, 240)), dpi, true);
        dc.DrawText(title, new Point((w - title.Width) * 0.5, 7));

        // 3D 框架线（后墙、右侧面与底板）
        var framePen = new Pen(new SolidColorBrush(Color.FromArgb(135, 96, 128, 162)), 0.9); framePen.Freeze();
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(55, 78, 108, 140)), 0.7); gridPen.Freeze();

        var b00 = Proj(0, 0, 0); var b10 = Proj(1, 0, 0); var b01 = Proj(0, 1, 0); var b11 = Proj(1, 1, 0);
        var f00 = Proj(0, 0, 1); var f10 = Proj(1, 0, 1); var f01 = Proj(0, 1, 1); var f11 = Proj(1, 1, 1);

        // 经典 ARTA 深宝蓝底平面
        var floorGeo = new StreamGeometry();
        using (var ctx = floorGeo.Open())
        {
            ctx.BeginFigure(b00, true, true);
            ctx.LineTo(b10, true, false);
            ctx.LineTo(f10, true, false);
            ctx.LineTo(f00, true, false);
        }
        floorGeo.Freeze();
        var floorFill = new SolidColorBrush(Color.FromRgb(14, 33, 58)); floorFill.Freeze();
        dc.DrawGeometry(floorFill, null, floorGeo);

        // 后墙网格线
        dc.DrawLine(framePen, b00, b01);
        dc.DrawLine(framePen, b01, b11);
        dc.DrawLine(framePen, b11, b10);
        dc.DrawLine(framePen, b10, f10);
        dc.DrawLine(framePen, b11, f11);
        dc.DrawLine(framePen, f10, f11);
        dc.DrawLine(framePen, b01, f01);
        dc.DrawLine(framePen, b00, f00);
        for (int g = 1; g < 5; g++)
        {
            double v = g / 5.0;
            dc.DrawLine(gridPen, Proj(0, v, 0), Proj(1, v, 0));
            dc.DrawLine(gridPen, Proj(1, v, 0), Proj(1, v, 1));
        }

        // 画家算法：从后 (t = 0) 向前 (t = Tmax) 逐层绘制遮挡曲线

        var occBrush = new SolidColorBrush(Color.FromArgb(246, 5, 10, 20)); occBrush.Freeze();

        // 预计算每个频率的归一化横坐标 uFreq
        var uFreqs = new double[nf];
        for (int j = 0; j < nf; j++)
            uFreqs[j] = Math.Clamp(Math.Log(d.FrequenciesHz[j] / minF) / logSpan, 0, 1);

        // 为了保持清晰的丝滑山脊线条与高性能，最多按 nt 绘制，若 nf 较稀也可直接用折线
        for (int k = 0; k < nt; k++)
        {
            double wt = (d.TimesMs[k]-tMin)/(tMax-tMin);
            var pts = new Point[nf];
            var vals = new double[nf];
            for (int j = 0; j < nf; j++)
            {
                double db = Math.Clamp(d.LevelsDb[j][k], -dr, 0.0);
                double v = (db + dr) / dr;
                vals[j] = v;
                pts[j] = Proj(uFreqs[j], v, wt);
            }

            // 1) 遮挡底面多边形（压住后面切片，形成干净的 3D 隐藏线消除效果！）
            var pLeftBase = Proj(uFreqs[0], 0, wt);
            var pRightBase = Proj(uFreqs[^1], 0, wt);
            var poly = new StreamGeometry();
            using (var ctx = poly.Open())
            {
                ctx.BeginFigure(pLeftBase, true, true);
                for (int j = 0; j < nf; j++) ctx.LineTo(pts[j], true, false);
                ctx.LineTo(pRightBase, true, false);
            }
            poly.Freeze();
            dc.DrawGeometry(occBrush, null, poly);

            // 同电平共享画笔，拖动视角时不为每段折线重复创建对象。
            for (int j = 0; j < nf - 1; j++)
            {
                double value = 0.5*(vals[j]+vals[j+1]);
                dc.DrawLine(RidgePens[(int)Math.Round(value*255)],pts[j],pts[j+1]);
            }
        }

        // 前排底边与竖边清晰收口
        dc.DrawLine(framePen, f00, f10);
        dc.DrawLine(framePen, f00, f01);

        // 左侧竖向 dB 渐变色条 + 刻度
        double barX = padL - 22;
        double barW = 8;
        var barRect = new Rect(f01.X - (padL - barX), f01.Y, barW, ampH);
        // 用实际前排左轴位置对齐 dB 刻度
        barRect = new Rect(f00.X - 18, f01.Y, barW, f00.Y - f01.Y);
        var grad = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        foreach (var (v,c) in Stops) grad.GradientStops.Add(new(c,1-v));
        grad.Freeze();
        dc.DrawRectangle(grad, new Pen(new SolidColorBrush(Color.FromRgb(80, 102, 128)), 0.8), barRect);

        var dim = new SolidColorBrush(Color.FromRgb(186, 202, 222)); dim.Freeze();
        var dbTitle = Text("dB", 12, dim, dpi, true);
        dc.DrawText(dbTitle, new Point(barRect.Left - 8, barRect.Top - dbTitle.Height - 2));

        int dbTicks = dr==40 ? 4 : 5;
        for (int i = 0; i <= dbTicks; i++)
        {
            double frac = (double)i / dbTicks;
            double dbVal = -frac * dr;
            double y = barRect.Top + frac * barRect.Height;
            var lbl = Text(i == 0 ? "0" : $"{dbVal:0}", 11, dim, dpi, false);
            dc.DrawText(lbl, new Point(barRect.Left - lbl.Width - 4, y - lbl.Height * 0.5));
        }

        // 底部对数频率轴刻度
        foreach (double f in Ticks(maxF))
        {
            if (f < minF * 0.99 || f > maxF * 1.01) continue;
            double u = Math.Clamp(Math.Log(f / minF) / logSpan, 0, 1);
            var tp = Proj(u, 0, 1);
            dc.DrawLine(framePen, tp, new Point(tp.X, tp.Y + 4));
            var txt = Text(f >= 1000 ? $"{f / 1000:0.#}k" : $"{f:0}", 11, dim, dpi, false);
            dc.DrawText(txt, new Point(tp.X - txt.Width * 0.5, tp.Y + 5));
        }
        var fAxis = Text("F (Hz)", 10.5, dim, dpi, true);
        dc.DrawText(fAxis, new Point((f00.X + f10.X - fAxis.Width) * 0.5, f00.Y + 20));

        // 右侧斜向时间轴刻度 (0 → Tmax ms)
        int tTicks = Math.Abs(tMax-40)<.01 ? 4 : 5;
        for (int i = 0; i <= tTicks; i++)
        {
            double wt = (double)i / tTicks;
            double tVal = tMin + wt * (tMax - tMin);
            var tp = Proj(1, 0, wt);
            dc.DrawLine(framePen, tp, new Point(tp.X + 4, tp.Y));
            string tStr = i == tTicks ? $"{tVal:0.##} ms" : (tVal == 0 ? "0" : $"{tVal:0.##}");
            var lbl = Text(tStr, 11, dim, dpi, false);
            dc.DrawText(lbl, new Point(tp.X + 6, tp.Y - lbl.Height * 0.5));
        }

        // 左下角副标题 & 右下角交互提示
        if (!string.IsNullOrWhiteSpace(SubtitleText))
        {
            var sub = Text(SubtitleText, 10, new SolidColorBrush(Color.FromRgb(150, 170, 194)), dpi, false);
            dc.DrawText(sub, new Point(12, h - sub.Height - 6));
        }
        var hint = Text("拖动调整视角 · 双击复位", 9.5, new SolidColorBrush(Color.FromArgb(145, 145, 168, 192)), dpi, false);
        dc.DrawText(hint, new Point(w - hint.Width - 10, h - hint.Height - 6));
    }

    private static double[] Ticks(double maxF) => maxF<=301
        ? [60,80,100,125,150,200,250,300]
        : [20,30,50,100,200,300,500,1000,2000,3000,5000,8000,10000,16000,20000];

    private static (int Index,double Weight)[] Coordinates(double[] axis,int length)
    {
        var result=new (int,double)[length];
        for (int i=0,k=0;i<length;i++)
        {
            double x=axis[0]+(axis[^1]-axis[0])*i/(length-1);
            while(k<axis.Length-2 && axis[k+1]<x) k++;
            result[i]=(k,(x-axis[k])/(axis[k+1]-axis[k]));
        }
        return result;
    }

    private void RenderHeatmap2D(DrawingContext dc, double w, double h, double dpi, DecayGrid d)
    {
        var plot = new Rect(68,36,Math.Max(10,w-152),Math.Max(10,h-76));
        int iw=(int)Math.Round(plot.Width),ih=(int)Math.Round(plot.Height);
        int[] pixels=new int[iw*ih];
        var cols=Coordinates(d.FrequenciesHz.Select(x=>Math.Log(x)).ToArray(),iw);
        var rows=Coordinates(d.TimesMs.ToArray(),ih);
        double dr=Math.Max(1,d.DynamicRangeDb);
        int pixel=0;
        foreach(var (k,ty) in rows)
        foreach(var (i,tx) in cols)
        {
            var a=d.LevelsDb[i]; var b=d.LevelsDb[i+1];
            double left=a[k]+ty*(a[k+1]-a[k]);
            double right=b[k]+ty*(b[k+1]-b[k]);
            double value=Math.Clamp(1+(left+tx*(right-left))/dr,0,1);
            pixels[pixel++]=Palette[(int)Math.Round(255*value)];
        }
        var bmp=BitmapSource.Create(iw,ih,96,96,PixelFormats.Bgra32,null,pixels,iw*4);
        dc.DrawImage(bmp,plot);
        var dim=new SolidColorBrush(Color.FromRgb(194,213,232));
        var guide=new Pen(new SolidColorBrush(Color.FromArgb(58,230,246,255)),1);
        double minF=d.FrequenciesHz[0],maxF=d.FrequenciesHz[^1];
        foreach(double f in Ticks(maxF))
        {
            if(f<minF-.01 || f>maxF+.01) continue;
            double x=plot.Left+Math.Log(f/minF)/Math.Log(maxF/minF)*plot.Width;
            dc.DrawLine(guide,new(x,plot.Top),new(x,plot.Bottom+4));
            var label=Text(f>=1000 ? $"{f/1000:0.#}k" : $"{f:0}",12,dim,dpi,false);
            dc.DrawText(label,new(x-label.Width/2,plot.Bottom+8));
        }
        dc.DrawText(Text("Hz",12,dim,dpi,true),new(plot.Right+30,plot.Bottom+8));
        double start=d.TimesMs[0],end=d.TimesMs[^1];
        var scale=new LinearGradientBrush{StartPoint=new(0,1),EndPoint=new(0,0)};
        foreach(var (v,c) in Stops) scale.GradientStops.Add(new(c,v));
        dc.DrawRectangle(scale,null,new Rect(plot.Right+22,plot.Top,13,plot.Height));
        for(int i=0;i<=4;i++)
        {
            double y=plot.Top+plot.Height*i/4;
            double time=start+(end-start)*i/4;
            var timeLabel=Text($"{time:0.##}",12,dim,dpi,false);
            dc.DrawText(timeLabel,new(plot.Left-12-timeLabel.Width,y-8));
            dc.DrawLine(guide,new(plot.Left-5,y),new(plot.Right,y));
            var level=Text(i==0 ? "0" : $"{-dr*i/4:0}",12,dim,dpi,false);
            dc.DrawText(level,new(plot.Right+42,y-8));
        }
        dc.DrawText(Text("ms",12,dim,dpi,true),new(plot.Left-31,6));
        dc.DrawText(Text("dB",12,dim,dpi,true),new(plot.Right+24,6));
        dc.DrawText(Text(SubtitleText+"    ·    时间从上往下，颜色越暖代表残留越强",12,dim,dpi,false),new(plot.Left+8,6));
    }

    private FormattedText Text(string s, double size, Brush b, double dpi, bool bold) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? _bold : _typeface, size, b, dpi);

    /// <summary>与报告共用深蓝、青绿、浅金的衰减图色阶。</summary>
    private static readonly (double p, Color c)[] Stops =
    {
        (0,Color.FromRgb(17,30,53)),(.2,Color.FromRgb(26,68,123)),
        (.4,Color.FromRgb(20,109,154)),(.6,Color.FromRgb(20,159,173)),
        (.8,Color.FromRgb(99,233,207)),(1,Color.FromRgb(255,223,148))
    };

    private static readonly Color[] Colors=Enumerable.Range(0,256).Select(i=>ArtaColorMap(i/255d)).ToArray();
    private static readonly int[] Palette=Colors.Select(c=>(255<<24)|(c.R<<16)|(c.G<<8)|c.B).ToArray();
    private static readonly Pen[] RidgePens=Colors.Select((c,i)=>
    {
        var pen=new Pen(new SolidColorBrush(c),i<4 ? .7 : 1.35);
        pen.Freeze();
        return pen;
    }).ToArray();

    private static Color ArtaColorMap(double t)
    {
        var stops=Stops;
        for (int i = 1; i < stops.Length; i++)
        {
            if (t <= stops[i].p)
            {
                var a = stops[i - 1]; var b = stops[i];
                double u = (t - a.p) / Math.Max(1e-9, b.p - a.p);
                return Color.FromRgb(
                    (byte)(a.c.R + (b.c.R - a.c.R) * u),
                    (byte)(a.c.G + (b.c.G - a.c.G) * u),
                    (byte)(a.c.B + (b.c.B - a.c.B) * u));
            }
        }
        return stops[^1].c;
    }
}
