using System.Globalization;
using System.Windows;
using System.Windows.Media;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Views;

/// <summary>只读时域图。频率轴用对数，脉冲用线性时间，空值断线且不插值。</summary>
public sealed class TimeDiagnosticPlot : FrameworkElement
{
    private (double X, double? Y)[] _points = [];
    private bool _wave;
    private bool _angle;
    private double? _excessExtent;

    public void PhaseAngle(IEnumerable<PhaseAngleSample> data)
    {
        _excessExtent = null;
        _wave = false;
        _angle = true;
        _points = data.Where(p => p.Hz is >= 100 and <= 10000)
            .Select(p => (p.Hz,p.Degrees)).ToArray();
        InvalidateVisual();
    }

    internal static bool ConnectAngle(double previous,double current) => Math.Abs(previous-current) <= 180;

    public void Delay(IEnumerable<DelaySample> data)
    {
        _excessExtent = null;
        _angle = _wave = false;
        _points = data.Where(p => p.Hz is >= 100 and <= 10000)
            .Select(p => (p.Hz, p.Milliseconds)).ToArray();
        InvalidateVisual();
    }

    internal void ExcessDelay(ExcessDelayCurve curve, double extent)
    {
        _angle = _wave = false;
        _excessExtent = extent;
        _points = curve.Runs.SelectMany(run => run.Append(new DelaySample(0, null)))
            .Select(p => (p.Hz, p.Milliseconds)).ToArray();
        InvalidateVisual();
    }

    public void Impulse(IReadOnlyList<double> samples, int origin, int rate)
    {
        _excessExtent = null;
        _angle = false;
        _wave = true;
        int start = Math.Max(0, origin - rate / 1000);
        int end = Math.Min(samples.Count, origin + rate / 200 + 1);
        double scale = samples.Max(x => Math.Abs(x));
        _points = Enumerable.Range(start, end-start)
            .Select(i => ((i-origin)*1000d/rate, (double?)(samples[i]/scale))).ToArray();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth - 87, height = ActualHeight - 40;
        if (width < 80 || height < 24) return;
        var font = new Typeface("Segoe UI");
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string text, double x, double y, double align = .5)
        {
            var t = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                font, 11, Brushes.LightSteelBlue, dpi);
            dc.DrawText(t, new Point(x - align*t.Width, y-8));
        }
        if (!_points.Any(p => p.Y is double value && double.IsFinite(value)))
        {
            Label("缺少有效数据", ActualWidth/2, ActualHeight/2);
            return;
        }
        double extent = _angle ? 180 : _wave ? 1 : _excessExtent ?? Math.Max(.02,
            _points.Where(p => p.Y is double value && double.IsFinite(value)).Max(p => Math.Abs(p.Y!.Value)));
        double X(double x) => 56 + width * (_wave ? (x+1)/6 : Math.Log10(x/100)/2);
        double Y(double y) => 12 + height * (1-y/extent)/2;
        var grid = new Pen(new SolidColorBrush(Color.FromRgb(42,67,90)), 1);
        foreach (double x in _wave ? new double[] {-1,0,1,2,3,4,5} : [100,200,500,1000,2000,5000,10000])
        {
            dc.DrawLine(grid, new(X(x),12), new(X(x),12+height));
            Label(_wave ? $"{x} ms" : (x >= 1000 ? $"{x/1000} kHz" : $"{x} Hz"), X(x), height+28);
        }
        for (int i = -2; i <= 2; i++)
        {
            double y = i*extent/2;
            dc.DrawLine(i == 0 ? new Pen(Brushes.SlateGray, 1) : grid, new(56,Y(y)), new(width+56,Y(y)));
            Label(y.ToString("0.###") + (_angle ? "°" : ""), 49, Y(y), 1);
        }
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            bool connected = false;
            double previous = 0;
            foreach (var p in _points)
            {
                if (p.Y is not double y || !double.IsFinite(y)) { connected = false; continue; }
                var at = new Point(X(p.X), Y(y));
                if (connected && (!_angle || ConnectAngle(previous,y))) g.LineTo(at, true, false);
                else g.BeginFigure(at, false, false);
                previous = y;
                connected = true;
            }
        }
        if (_excessExtent.HasValue) dc.PushClip(new RectangleGeometry(new Rect(56,12,width,height)));
        dc.DrawGeometry(null, new Pen(_wave ? Brushes.LightSkyBlue : _angle ? Brushes.Gold : Brushes.Turquoise,1.5), path);
        if (_excessExtent.HasValue) dc.Pop();
    }
}
