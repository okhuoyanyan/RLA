using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EarLab.Dsp;

namespace EarLab.App.Controls;

/// <summary>CSD / 时频衰减的默认 2D 热图：对数频率 X、时间 Y、颜色=相对电平。</summary>
public sealed class DecayHeatmap : FrameworkElement
{
    private DecayGrid? _data;
    private readonly Typeface _typeface = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    public string EmptyText { get; set; } = "没有时域数据（需要 M1 同设备扫频）";

    public void SetData(DecayGrid? data) { _data = data; InvalidateVisual(); }

    private static Rect PlotRect(double w, double h) => new(52, 12, Math.Max(10, w - 70), Math.Max(10, h - 46));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight; if (w < 60 || h < 60) return;
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(11, 18, 30)), new Pen(new SolidColorBrush(Color.FromRgb(35, 49, 72)), 1), new Rect(0, 0, w, h), 9, 9);
        var plot = PlotRect(w, h);
        if (_data == null || _data.FrequenciesHz.Count < 2 || _data.TimesMs.Count < 2 || _data.LevelsDb.Count == 0)
        {
            dc.DrawText(new FormattedText(EmptyText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _typeface, 12, new SolidColorBrush(Color.FromRgb(140, 158, 180)), 1.0), new Point(20, h / 2 - 8));
            return;
        }
        var d = _data; int iw = Math.Max(1, (int)Math.Round(plot.Width)), ih = Math.Max(1, (int)Math.Round(plot.Height));
        byte[] pixels = new byte[iw * ih * 4];
        double minF = d.FrequenciesHz[0], maxF = d.FrequenciesHz[^1];
        int nf = d.LevelsDb.Count, nt = d.LevelsDb[0].Count;
        for (int y = 0; y < ih; y++)
        {
            double ty = (double)y / Math.Max(1, ih - 1) * (nt - 1);
            int ti = Math.Clamp((int)Math.Round(ty), 0, nt - 1);
            for (int x = 0; x < iw; x++)
            {
                double f = minF * Math.Pow(maxF / minF, (double)x / Math.Max(1, iw - 1));
                int fi = 0; double best = double.MaxValue;
                for (int j = 0; j < nf; j++) { double dd = Math.Abs(Math.Log(d.FrequenciesHz[j] / f)); if (dd < best) { best = dd; fi = j; } }
                double db = d.LevelsDb[fi][ti];
                Color c = ColorMap(db, d.DynamicRangeDb);
                int p = (y * iw + x) * 4; pixels[p] = c.B; pixels[p + 1] = c.G; pixels[p + 2] = c.R; pixels[p + 3] = 255;
            }
        }
        var bmp = BitmapSource.Create(iw, ih, 96, 96, PixelFormats.Bgra32, null, pixels, iw * 4);
        dc.DrawImage(bmp, plot);
        dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(55, 77, 105)), 1), plot);
        var dim = new SolidColorBrush(Color.FromRgb(143, 166, 192));
        foreach (double f in new[] { 50.0, 100, 200, 500, 1000, 2000, 5000, 10000, 16000 })
        {
            if (f < minF || f > maxF) continue;
            double x = plot.Left + Math.Log(f / minF) / Math.Log(maxF / minF) * plot.Width;
            var txt = Text(f >= 1000 ? $"{f / 1000:0.#}k" : $"{f:0}", 10, dim); dc.DrawText(txt, new Point(x - txt.Width / 2, plot.Bottom + 6));
        }
        double tmin = d.TimesMs.Min(), tmax = d.TimesMs.Max();
        for (int i = 0; i <= 4; i++) { double t = tmin + (tmax - tmin) * i / 4; double y = plot.Bottom - (t - tmin) / Math.Max(1e-9, tmax - tmin) * plot.Height; var txt = Text($"{t:0}ms", 10, dim); dc.DrawText(txt, new Point(3, y - 7)); }
        var cap = Text($"0 dB → -{d.DynamicRangeDb:0} dB · 颜色越暖衰减越少 · 时间 0≈脉冲峰", 10, dim); dc.DrawText(cap, new Point(plot.Left, 0));
    }

    private FormattedText Text(string s, double size, Brush b) => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _typeface, size, b, 1.0);

    private static Color ColorMap(double db, double dr)
    {
        double t = Math.Clamp((db + dr) / Math.Max(1, dr), 0, 1);
        // dark → teal → green → gold → red
        (double p, Color c)[] stops = { (0.0, Color.FromRgb(10, 20, 36)), (0.30, Color.FromRgb(17, 55, 93)), (0.55, Color.FromRgb(20, 115, 130)), (0.78, Color.FromRgb(74, 175, 130)), (0.92, Color.FromRgb(238, 190, 80)), (1.0, Color.FromRgb(250, 110, 90)) };
        for (int i = 1; i < stops.Length; i++) if (t <= stops[i].p)
            {
                var a = stops[i - 1]; var b = stops[i]; double u = (t - a.p) / Math.Max(1e-9, b.p - a.p);
                return Color.FromRgb((byte)(a.c.R + (b.c.R - a.c.R) * u), (byte)(a.c.G + (b.c.G - a.c.G) * u), (byte)(a.c.B + (b.c.B - a.c.B) * u));
            }
        return stops[^1].c;
    }
}