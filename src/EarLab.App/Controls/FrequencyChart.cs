using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using EarLab.Dsp;

namespace EarLab.App.Controls;

public sealed class ChartSeries
{
    public string Label { get; set; } = "";
    public IReadOnlyList<CurvePoint> Points { get; set; } = Array.Empty<CurvePoint>();
    public Color Color { get; set; } = Colors.White;
    public double Thickness { get; set; } = 2.0;
    public bool Dashed { get; set; }
    public bool Visible { get; set; } = true;
}

public sealed class ChartHandle
{
    public int Index { get; set; }
    public double Frequency { get; set; }
    public double GainDb { get; set; }
    public Color Color { get; set; } = Colors.DeepSkyBlue;
}

public sealed class ChartBandEditEventArgs : EventArgs
{
    public int Index { get; init; }
    public double Frequency { get; init; }
    public double GainDb { get; init; }
    public bool Completed { get; init; }
}

/// <summary>Self-drawn log-frequency response chart: grid, crosshair, legend and draggable EQ handles.</summary>
public sealed class FrequencyChart : FrameworkElement
{
    private IReadOnlyList<ChartSeries> _series = Array.Empty<ChartSeries>();
    private IReadOnlyList<ChartHandle> _handles = Array.Empty<ChartHandle>();
    private Point? _mouse;
    private int _dragIndex = -1;
    private int _hoverHandleIndex = -1;
    private double _viewMinHz = 20, _viewMaxHz = 20000;
    private bool _panning;
    private Point _panStart;
    private double _panMinHz, _panMaxHz, _panYMin, _panYMax;
    private (double MinHz, double MaxHz, string? Label)? _highlightBand;
    private const double DefaultYMinDb = -24, DefaultYMaxDb = 18;
    private readonly Typeface _typeface = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly Typeface _boldTypeface = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public double YMinDb { get; set; } = -24;
    public double YMaxDb { get; set; } = 18;
    public bool AllowHandleDrag { get; set; }
    public string EmptyText { get; set; } = "尚无曲线";
    public string YLabel { get; set; } = "dB re 1 kHz";
    public event EventHandler<ChartBandEditEventArgs>? HandleDragged;
    public event EventHandler? ViewChanged;
    public double ViewMinHz => _viewMinHz;
    public double ViewMaxHz => _viewMaxHz;
    public bool IsZoomed => _viewMinHz > 20.01 || _viewMaxHz < 19999.9 || Math.Abs(YMinDb - DefaultYMinDb) > .01 || Math.Abs(YMaxDb - DefaultYMaxDb) > .01;

    private static readonly Brush PlotBackground = Frozen(new SolidColorBrush(Color.FromRgb(11, 18, 30)));
    private static readonly Brush BorderBrush = Frozen(new SolidColorBrush(Color.FromRgb(35, 49, 72)));
    private static readonly Brush GridMinor = Frozen(new SolidColorBrush(Color.FromArgb(105, 39, 55, 80)));
    private static readonly Brush GridMajor = Frozen(new SolidColorBrush(Color.FromArgb(165, 48, 67, 98)));
    private static readonly Brush TextDim = Frozen(new SolidColorBrush(Color.FromRgb(116, 137, 165)));
    private static readonly Brush TextSoft = Frozen(new SolidColorBrush(Color.FromRgb(170, 188, 212)));
    private static readonly Brush CrossBrush = Frozen(new SolidColorBrush(Color.FromArgb(120, 170, 195, 225)));
    private static readonly Brush ReadoutBg = Frozen(new SolidColorBrush(Color.FromArgb(225, 12, 20, 34)));
    private static readonly Pen PlotBorderPen = FrozenPen(new Pen(BorderBrush, 1));

    public FrequencyChart()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }
    private static Pen FrozenPen(Pen p) { p.Freeze(); return p; }

    public void SetData(IEnumerable<ChartSeries> series, IEnumerable<ChartHandle>? handles = null)
    {
        _series = series.Where(s => s.Visible && s.Points.Count > 0).ToList();
        _handles = handles?.ToList() ?? new List<ChartHandle>();
        InvalidateVisual();
    }

    /// <summary>高亮显示当前正在调节的人声/乐器频段区域。</summary>
    public void SetHighlightBand(double? minHz, double? maxHz, string? label = null)
    {
        if (minHz is > 0 && maxHz is > 0 && maxHz > minHz)
            _highlightBand = (minHz.Value, maxHz.Value, label);
        else
            _highlightBand = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight; if (w < 40 || h < 40) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var full = new Rect(0, 0, w, h);
        dc.DrawRoundedRectangle(PlotBackground, PlotBorderPen, full, 10, 10);
        double left = 55, right = 20, top = 18, bottom = 38;
        double pw = Math.Max(10, w - left - right), ph = Math.Max(10, h - top - bottom);
        var plot = new Rect(left, top, pw, ph);
        dc.PushClip(new RectangleGeometry(plot));
        // highlighted tone-slider frequency band
        if (_highlightBand is { } hb)
        {
            double x1 = MapX(Math.Clamp(hb.MinHz, _viewMinHz, _viewMaxHz), plot);
            double x2 = MapX(Math.Clamp(hb.MaxHz, _viewMinHz, _viewMaxHz), plot);
            if (x2 > x1 + 1)
            {
                var bandBrush = Frozen(new SolidColorBrush(Color.FromArgb(34, 55, 214, 230)));
                var bandPen = FrozenPen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(95, 55, 214, 230))), 1));
                dc.DrawRectangle(bandBrush, bandPen, new Rect(x1, top, x2 - x1, ph));
                if (!string.IsNullOrWhiteSpace(hb.Label))
                {
                    var lbl = Text(hb.Label, 10.5, Frozen(new SolidColorBrush(Color.FromArgb(220, 145, 235, 245))), dpi, true);
                    double lx = Math.Clamp((x1 + x2 - lbl.Width) / 2, left + 6, left + pw - lbl.Width - 6);
                    dc.DrawText(lbl, new Point(lx, top + 6));
                }
            }
        }
        // horizontal grid
        for (double db = Math.Ceiling(YMinDb / 5) * 5; db <= YMaxDb + 0.001; db += 5)
        {
            double y = MapY(db, plot);
            bool major = Math.Abs(db % 10) < 0.01;
            var pen = new Pen(major ? GridMajor : GridMinor, major ? 1.0 : 0.7);
            if (major && Math.Abs(db) < 0.001) pen = new Pen(Frozen(new SolidColorBrush(Color.FromArgb(190, 76, 104, 145))), 1.2);
            pen.Freeze(); dc.DrawLine(pen, new Point(left, y), new Point(left + pw, y));
        }
        double[] freqs = { 20, 30, 40, 50, 60, 70, 80, 90, 100, 200, 300, 400, 500, 600, 700, 800, 900, 1000, 2000, 3000, 4000, 5000, 6000, 7000, 8000, 9000, 10000, 20000 };
        double[] labeled = { 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 };
        foreach (double f in freqs)
        {
            if (f < _viewMinHz * 0.995 || f > _viewMaxHz * 1.005) continue;
            double x = MapX(f, plot);
            bool major = labeled.Contains(f);
            var pen = new Pen(major ? GridMajor : GridMinor, major ? 1.0 : 0.65); pen.Freeze();
            dc.DrawLine(pen, new Point(x, top), new Point(x, top + ph));
        }
        // curves
        foreach (var s in _series)
        {
            if (s.Points.Count < 2) continue;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                bool first = true;
                foreach (var p in s.Points)
                {
                    if (!double.IsFinite(p.ValueDb)) continue;
                    var pt = new Point(MapX(p.Frequency, plot), MapY(p.ValueDb, plot));
                    if (first) { ctx.BeginFigure(pt, false, false); first = false; }
                    else ctx.LineTo(pt, true, true);
                }
            }
            geo.Freeze();
            var pen = new Pen(new SolidColorBrush(s.Color), s.Thickness) { LineJoin = PenLineJoin.Round };
            if (s.Dashed) pen.DashStyle = new DashStyle(new double[] { 5, 4 }, 0);
            pen.Freeze(); dc.DrawGeometry(null, pen, geo);
        }
        // handles
        if (AllowHandleDrag && _handles.Count > 0)
        {
            int activeIdx = _dragIndex >= 0 ? _dragIndex : _hoverHandleIndex;
            ChartHandle? activeHandle = null;
            Point activePt = default;

            void DrawSingleHandle(ChartHandle handle, Point pt, bool isActive)
            {
                double r = isActive ? 10.5 : 8.5;
                var outerGlow = new Pen(new SolidColorBrush(Color.FromArgb(180, 7, 15, 26)), isActive ? 4.0 : 2.8); outerGlow.Freeze();
                dc.DrawEllipse(null, outerGlow, pt, r, r);

                var fill = new SolidColorBrush(isActive ? Color.FromRgb(18, 42, 66) : Color.FromArgb(238, 11, 25, 44));
                fill.Freeze();
                var ringColor = isActive ? Color.FromRgb(244, 199, 89) : handle.Color;
                var ring = new Pen(new SolidColorBrush(ringColor), isActive ? 2.4 : 1.9);
                ring.Freeze();
                dc.DrawEllipse(fill, ring, pt, r, r);

                string num = (handle.Index + 1).ToString(CultureInfo.InvariantCulture);
                double fontSize = isActive ? 10.5 : (num.Length >= 2 ? 9.5 : 10.5);
                var txt = Text(num, fontSize, Brushes.White, dpi, true);
                dc.DrawText(txt, new Point(pt.X - txt.Width / 2, pt.Y - txt.Height / 2 - 0.5));
            }

            foreach (var handle in _handles)
            {
                var pt = new Point(MapX(handle.Frequency, plot), MapY(handle.GainDb, plot));
                if (pt.X < left - 12 || pt.X > left + pw + 12 || pt.Y < top - 12 || pt.Y > top + ph + 12) continue;
                if (handle.Index == activeIdx)
                {
                    activeHandle = handle;
                    activePt = pt;
                    continue;
                }
                DrawSingleHandle(handle, pt, false);
            }

            if (activeHandle != null)
            {
                DrawSingleHandle(activeHandle, activePt, true);
                string badge = $"#{activeHandle.Index + 1} · {FreqReadout(activeHandle.Frequency)} · {activeHandle.GainDb:+0.0;-0.0;0.0} dB";
                var bt = Text(badge, 11, Brushes.White, dpi, true);
                double bw = bt.Width + 14, bh = bt.Height + 8;
                double bx = Math.Clamp(activePt.X + 14, left + 4, left + pw - bw - 4);
                double by = activePt.Y - bh - 10 < top + 4 ? activePt.Y + 14 : activePt.Y - bh - 10;
                dc.DrawRoundedRectangle(ReadoutBg, new Pen(new SolidColorBrush(Color.FromRgb(244, 199, 89)), 1.2), new Rect(bx, by, bw, bh), 5, 5);
                dc.DrawText(bt, new Point(bx + 7, by + 4));
            }
        }
        dc.Pop();
        // axis labels
        for (double db = Math.Ceiling(YMinDb / 10) * 10; db <= YMaxDb + 0.001; db += 10)
        {
            double y = MapY(db, plot);
            var txt = Text((db > 0 ? "+" : "") + db.ToString("0", CultureInfo.InvariantCulture), 10.5, TextDim, dpi);
            dc.DrawText(txt, new Point(left - txt.Width - 8, y - txt.Height / 2));
        }
        foreach (double f in LabelTicks())
        {
            double x = MapX(f, plot);
            if (x < left - 15 || x > left + pw + 15) continue;
            var txt = Text(FreqLabel(f), 10.5, TextDim, dpi);
            dc.DrawText(txt, new Point(x - txt.Width / 2, top + ph + 8));
        }
        var yl = Text(YLabel, 10, TextDim, dpi);
        dc.DrawText(yl, new Point(left, 2));
        // legend
        if (_series.Count > 0)
        {
            double lx = left + 10, ly = top + 8;
            double maxLegendW = 0;
            foreach (var s in _series.Where(s => !string.IsNullOrEmpty(s.Label)).Take(7)) maxLegendW = Math.Max(maxLegendW, Text(s.Label, 11, TextSoft, dpi).Width + 34);
            double legendH = 18 * Math.Min(7, _series.Count(s => !string.IsNullOrEmpty(s.Label))) + 8;
            if (maxLegendW > 0)
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(185, 10, 17, 29)), new Pen(BorderBrush, 0.8), new Rect(lx - 6, ly - 4, maxLegendW, legendH), 6, 6);
                double row = ly;
                foreach (var s in _series.Where(s => !string.IsNullOrEmpty(s.Label)).Take(7))
                {
                    var pen = new Pen(new SolidColorBrush(s.Color), 2.2);
                    if (s.Dashed) pen.DashStyle = new DashStyle(new double[] { 4, 3 }, 0); pen.Freeze();
                    dc.DrawLine(pen, new Point(lx, row + 7), new Point(lx + 18, row + 7));
                    dc.DrawText(Text(s.Label, 11, TextSoft, dpi), new Point(lx + 24, row));
                    row += 18;
                }
            }
        }
        if (_series.Count == 0 && _handles.Count == 0)
        {
            var empty = Text(EmptyText, 14, TextDim, dpi);
            dc.DrawText(empty, new Point(left + (pw - empty.Width) / 2, top + ph / 2 - empty.Height / 2));
        }
        // crosshair and readout
        if (_mouse is { } m && plot.Contains(m) && _dragIndex < 0 && _hoverHandleIndex < 0)
        {
            double f = MapFreq(m.X, plot);
            double x = MapX(f, plot);
            var crossPen = new Pen(CrossBrush, 1) { DashStyle = new DashStyle(new double[] { 2, 2 }, 0) }; crossPen.Freeze();
            dc.DrawLine(crossPen, new Point(x, top), new Point(x, top + ph));
            dc.DrawLine(crossPen, new Point(left, m.Y), new Point(left + pw, m.Y));
            var lines = new List<(string text, Brush brush)> { (FreqReadout(f), Brushes.White) };
            foreach (var s in _series.Where(s => !string.IsNullOrEmpty(s.Label)).Take(5))
            {
                double v = FrequencyCurve.InterpolateLog(s.Points, f);
                lines.Add(($"{s.Label}  {v:+0.0;-0.0;0.0} dB", new SolidColorBrush(s.Color)));
                dc.DrawEllipse(new SolidColorBrush(s.Color), null, new Point(x, MapY(v, plot)), 2.8, 2.8);
            }
            double boxW = lines.Max(l => Text(l.text, 11, l.brush, dpi).Width) + 18;
            double boxH = lines.Count * 17 + 10;
            double bx = Math.Min(left + pw - boxW - 4, Math.Max(left + 4, x + 14));
            double by = top + 8;
            dc.PushClip(new RectangleGeometry(plot));
            dc.DrawRoundedRectangle(ReadoutBg, new Pen(BorderBrush, 1), new Rect(bx, by, boxW, boxH), 6, 6);
            double ty = by + 5;
            foreach (var l in lines) { dc.DrawText(Text(l.text, 11, l.brush, dpi), new Point(bx + 9, ty)); ty += 17; }
            dc.Pop();
        }
    }

    private FormattedText Text(string text, double size, Brush brush, double dpi, bool bold = false)
        => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? _boldTypeface : _typeface, size, brush, dpi);

    private static Rect PlotRect(double w, double h) => new(55, 18, Math.Max(10, w - 75), Math.Max(10, h - 56));
    private double MapX(double f, Rect plot) => plot.Left + Math.Clamp(Math.Log(f / _viewMinHz) / Math.Log(_viewMaxHz / _viewMinHz), 0, 1) * plot.Width;
    private double MapY(double db, Rect plot) => plot.Top + (YMaxDb - Math.Clamp(db, YMinDb - 2, YMaxDb + 2)) / (YMaxDb - YMinDb) * plot.Height;
    private double MapFreq(double x, Rect plot) => _viewMinHz * Math.Exp(Math.Clamp((x - plot.Left) / plot.Width, 0, 1) * Math.Log(_viewMaxHz / _viewMinHz));
    private double MapDb(double y, Rect plot) => YMaxDb - Math.Clamp((y - plot.Top) / plot.Height, 0, 1) * (YMaxDb - YMinDb);
    public void ResetView()
    {
        _viewMinHz = 20; _viewMaxHz = 20000; YMinDb = DefaultYMinDb; YMaxDb = DefaultYMaxDb;
        InvalidateVisual(); ViewChanged?.Invoke(this, EventArgs.Empty);
    }
    private IEnumerable<double> LabelTicks()
    {
        var list = new List<double>();
        for (double dec = 10; dec <= 20000; dec *= 10)
            foreach (double m in new[] { 1.0, 2.0, 5.0 })
            {
                double f = dec * m;
                if (f >= 20 && f <= 20000 && f >= _viewMinHz * 0.9 && f <= _viewMaxHz * 1.1) list.Add(f);
            }
        if (list.Count < 2) { list.Add(_viewMinHz); list.Add(_viewMaxHz); }
        return list;
    }
    private static string FreqLabel(double f) => f >= 1000 ? (f / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "k" : f.ToString("0", CultureInfo.InvariantCulture);
    private static string FreqReadout(double f) => f >= 1000 ? $"{f / 1000:0.00} kHz" : $"{f:0} Hz";

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);
        _mouse = pos;
        var plot = PlotRect(ActualWidth, ActualHeight);
        if (_panning)
        {
            double dx = pos.X - _panStart.X, dy = pos.Y - _panStart.Y;
            double logSpan = Math.Log(_panMaxHz / _panMinHz);
            double fmin = _panMinHz * Math.Exp(-dx / Math.Max(1, plot.Width) * logSpan);
            double fmax = _panMaxHz * Math.Exp(-dx / Math.Max(1, plot.Width) * logSpan);
            double yspan = _panYMax - _panYMin;
            double ymax = _panYMax + dy / Math.Max(1, plot.Height) * yspan;
            SetViewRange(fmin, fmax, ymax - yspan, ymax);
            return;
        }
        if (_dragIndex >= 0)
        {
            var h = _handles.FirstOrDefault(x => x.Index == _dragIndex);
            if (h != null)
            {
                double f = Math.Clamp(MapFreq(pos.X, plot), 20, 20000);
                double g = Math.Clamp(MapDb(pos.Y, plot), YMinDb, YMaxDb);
                HandleDragged?.Invoke(this, new ChartBandEditEventArgs { Index = _dragIndex, Frequency = f, GainDb = g, Completed = false });
            }
        }
        else
        {
            int hit = AllowHandleDrag ? HitHandle(pos) : -1;
            _hoverHandleIndex = hit;
            Cursor = _panning ? Cursors.Hand : hit >= 0 ? Cursors.SizeAll : Cursors.Cross;
        }
        InvalidateVisual();
    }

    private void SetViewRange(double fmin, double fmax, double ymin, double ymax)
    {
        double minHz = 20, maxHz = 20000;
        fmax = Math.Min(fmax, maxHz);
        fmin = Math.Max(fmin, minHz);
        if (fmax <= fmin * 1.05) return;
        if (fmin <= minHz) { fmax = Math.Min(maxHz, fmax * (minHz / Math.Max(1, fmin))); fmin = minHz; }
        if (fmax >= maxHz) { fmin = Math.Max(minHz, fmin * (maxHz / fmax)); fmax = maxHz; }
        if (fmax <= fmin * 1.05) return;
        double span = Math.Clamp(ymax - ymin, 8, 64);
        double center = (ymin + ymax) / 2;
        YMinDb = Math.Round(center - span / 2); YMaxDb = Math.Round(center + span / 2);
        _viewMinHz = fmin; _viewMaxHz = fmax;
        InvalidateVisual(); ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var plot = PlotRect(ActualWidth, ActualHeight); var pos = e.GetPosition(this);
        if (!plot.Contains(pos)) return;
        double factor = e.Delta > 0 ? 0.82 : 1 / 0.82;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            double anc = MapDb(pos.Y, plot), span = YMaxDb - YMinDb;
            double newSpan = Math.Clamp(span * factor, 8, 64);
            double frac = Math.Clamp((pos.Y - plot.Top) / plot.Height, 0, 1);
            double max = anc + frac * newSpan;
            SetViewRange(_viewMinHz, _viewMaxHz, max - newSpan, max);
        }
        else
        {
            double f = MapFreq(pos.X, plot), span = Math.Log(_viewMaxHz / _viewMinHz);
            double newSpan = Math.Clamp(span * factor, Math.Log(1.25), Math.Log(1000));
            double frac = Math.Clamp((pos.X - plot.Left) / plot.Width, 0, 1);
            double lf = Math.Log(f);
            SetViewRange(Math.Exp(lf - frac * newSpan), Math.Exp(lf + (1 - frac) * newSpan), YMinDb, YMaxDb);
        }
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.Middle) BeginPan(e.GetPosition(this), e);
    }

    private void BeginPan(Point p, MouseEventArgs e)
    {
        _panning = true; _panStart = p; _panMinHz = _viewMinHz; _panMaxHz = _viewMaxHz; _panYMin = YMinDb; _panYMax = YMaxDb;
        CaptureMouse(); Cursor = Cursors.Hand; e.Handled = true; Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var plot = PlotRect(ActualWidth, ActualHeight);
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (e.Key == Key.Home || e.Key == Key.Back) { ResetView(); e.Handled = true; return; }
        double k = e.Key == Key.Add || e.Key == Key.OemPlus ? 0.82 : e.Key == Key.Subtract || e.Key == Key.OemMinus ? 1 / 0.82 : 1;
        if (k != 1)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                double centerDb = (YMinDb + YMaxDb) / 2, span = YMaxDb - YMinDb;
                SetViewRange(_viewMinHz, _viewMaxHz, centerDb - span * k / 2, centerDb + span * k / 2);
            }
            else
                SetViewRange(1000 - (1000 - _viewMinHz) * k, 1000 + (_viewMaxHz - 1000) * k, YMinDb, YMaxDb);
            e.Handled = true;
        }
        else if (ctrl && (e.Key == Key.Left || e.Key == Key.Right))
        {
            double span = _viewMaxHz - _viewMinHz, step = (e.Key == Key.Left ? -0.12 : 0.12) * span;
            SetViewRange(_viewMinHz + step, _viewMaxHz + step, YMinDb, YMaxDb); e.Handled = true;
        }
    }

    private int HitHandle(Point pos)
    {
        if (!AllowHandleDrag || _handles.Count == 0) return -1;
        var plot = PlotRect(ActualWidth, ActualHeight);
        int best = -1; double bestD = 15 * 15;
        foreach (var h in _handles)
        {
            double dx = MapX(h.Frequency, plot) - pos.X, dy = MapY(h.GainDb, plot) - pos.Y;
            double d = dx * dx + dy * dy; if (d < bestD) { bestD = d; best = h.Index; }
        }
        return best;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var pos = e.GetPosition(this);
        Focus();
        if (e.ClickCount == 2 && HitHandle(pos) < 0) { ResetView(); e.Handled = true; return; }
        if (Keyboard.IsKeyDown(Key.Space) && HitHandle(pos) < 0) { BeginPan(pos, e); return; }
        int hit = HitHandle(pos);
        if (hit >= 0) { _dragIndex = hit; CaptureMouse(); e.Handled = true; }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_panning) { _panning = false; ReleaseMouseCapture(); Cursor = Cursors.Cross; e.Handled = true; return; }
        if (_dragIndex >= 0)
        {
            int idx = _dragIndex; _dragIndex = -1; ReleaseMouseCapture();
            var plot = PlotRect(ActualWidth, ActualHeight); var pos = e.GetPosition(this);
            HandleDragged?.Invoke(this, new ChartBandEditEventArgs { Index = idx, Frequency = Math.Clamp(MapFreq(pos.X, plot), 20, 20000), GainDb = Math.Clamp(MapDb(pos.Y, plot), YMinDb, YMaxDb), Completed = true });
            e.Handled = true;
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_dragIndex < 0 && !_panning) { _mouse = null; _hoverHandleIndex = -1; InvalidateVisual(); }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _panning = false;
        _dragIndex = -1;
    }
}
