using System.Windows;
using System.Windows.Media;
using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

internal sealed partial class ReportArtwork
{
    private void DrawTiming(ReportTiming t, int y)
    {
        Rule(48, y+9, 852, y+9);
        Text("时域", 48, y+24, 30, White, true);
        Text("过剩群延迟    " + t.ScaleLabel, 133, y+34, 20, Muted, false, 460);

        const double left = 115, right = 831;
        double top = y+88, bottom = y+240;
        double step = t.Extent / 2;
        double X(double hz) => left + (right-left)*Math.Log10(hz/100)/2;
        double Y(double ms) => (top+bottom)/2 - ms*(bottom-top)/(4*step);
        Point Project(DelaySample p) => new(X(p.Hz), Y(p.Milliseconds!.Value));
        foreach (int f in new[] { 100, 200, 500, 1000, 2000, 5000, 10000 })
        {
            Rule(X(f), top, X(f), bottom);
            string label = f >= 1000 ? f/1000+"k" : f.ToString();
            Text(label, X(f)-label.Length*5, bottom+7, 18, Muted);
        }
        Text("Hz", 92, bottom+7, 18, Muted, false, 45, true);
        for (int i = -2; i <= 2; i++)
        {
            double v = i*step;
            Rule(left, Y(v), right, Y(v), i == 0 ? "#627995" : Line);
            Text(v.ToString("+0.##;-0.##;0", Chinese), 101, Y(v)-12, 18, Muted, false, 55, true);
        }

        foreach (var trace in t.Traces)
        {
            bool second = trace.Side == ChannelSide.Right;
            string color = second ? Gold : Mint;
            var pen = new Pen(Ink(color), 2.7) { LineJoin = PenLineJoin.Round };
            if (second && t.Traces.Length == 2) pen.DashStyle = DashStyles.Dash;
            double x = second || t.Traces.Length == 1 ? 747 : 612;
            dc.DrawLine(pen, new(x, y+48), new(x+43, y+48));
            Text(trace.Label, x+56, y+31, 22, White);
            foreach (var run in trace.Runs)
                dc.DrawGeometry(null, pen, Path(run.Select(Project)));
            if (trace.Deviation >= .005 && !trace.Curve.AtEdge)
                dc.DrawEllipse(Ink("#0E1D2B"), new Pen(Ink(color), 2.5), Project(trace.Peak), 4, 4);
        }

        Text(t.Distribution, 48, y+276, 19, White, false, 804);
        Text(t.Summary, 48, y+308, 21, White, true, 804);
        Text("相对中频，缺测处留空。频段边缘易受分析窗影响，纵轴仅表示显示范围。", 48, y+344, 19, Muted, false, 804);
    }
}
