using System.Globalization;
using System.Windows;
using System.Windows.Media;
using EarLab.Dsp;

namespace EarLab.App.Controls;

public enum AcousticChartMode
{
    EtcCurve = 0,     // 0–45 ms 能量时间曲线（叠显改造前后 + 标出反射峰）
    BandDecayRt60 = 1, // 63–8kHz 衰减时间（T30 或 T20）
    LowWaterfall = 2  // 35–280Hz 低频驻波拖尾时间 ms（验收低频陷阱）
}

/// <summary>
/// 极简直观的时域声学体检图表：支持 ETC 反射脉冲曲线、分段 T30/T20、低频驻波拖尾对比。
/// </summary>
public sealed class AcousticDecayChart : FrameworkElement
{
    private AcousticChartMode _mode = AcousticChartMode.EtcCurve;
    private RoomTimeDomainReport? _current;
    private RoomTimeDomainReport? _baseline;
    private string _emptyText = "完成一次扫频测量后，这里将展示真实脉冲响应、反射峰与混响衰减";
    private readonly Typeface _tf = new(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly Typeface _bold = new(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public AcousticDecayChart() { ClipToBounds = true; }

    public void SetData(AcousticChartMode mode, RoomTimeDomainReport? current, RoomTimeDomainReport? baseline = null, string? emptyText = null)
    {
        _mode = mode;
        _current = current;
        _baseline = baseline;
        if (emptyText != null) _emptyText = emptyText;
        InvalidateVisual();
    }

    private FormattedText Txt(string s, double sz, Brush b, double dpi, bool bold = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? _bold : _tf, sz, b, dpi);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w < 120 || h < 90) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var bg = new SolidColorBrush(Color.FromRgb(10, 18, 31)); bg.Freeze();
        dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, w, h), 8, 8);

        if (_current == null || (_mode == AcousticChartMode.EtcCurve && _current.EtcEnvelopeDb.Count == 0)
            || (_mode == AcousticChartMode.LowWaterfall && _current.LowFreqSlices.Count == 0)
            || (_mode == AcousticChartMode.BandDecayRt60 && _current.BandDecays.Count == 0))
        {
            var emptyB = new SolidColorBrush(Color.FromRgb(118, 140, 168)); emptyB.Freeze();
            var t = Txt(_current == null ? _emptyText : _mode == AcousticChartMode.EtcCurve ?
                "带宽或尾音不足，无法分辨早期反射" : "尾音、动态范围或衰减拟合不足，请保持安静后复测", 12, emptyB, dpi);
            dc.DrawText(t, new Point((w - t.Width) * 0.5, (h - t.Height) * 0.5));
            return;
        }

        double padL = 48, padR = 18, padT = 28, padB = 30;
        double pw = Math.Max(40, w - padL - padR);
        double ph = Math.Max(40, h - padT - padB);
        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(26, 42, 64)), 1.0); gridPen.Freeze();
        var muteB = new SolidColorBrush(Color.FromRgb(130, 152, 180)); muteB.Freeze();
        var cyan = Color.FromRgb(55, 214, 230);
        var gold = Color.FromRgb(244, 199, 89);
        var green = Color.FromRgb(111, 227, 161);
        var red = Color.FromRgb(255, 118, 130);

        if (_mode == AcousticChartMode.EtcCurve)
        {
            double maxMs = 45.0;
            double minDb = -42.0, maxDb = 2.0;
            // Grid
            foreach (double db in new[] { 0, -10, -20, -30, -40 })
            {
                double y = padT + (maxDb - db) / (maxDb - minDb) * ph;
                dc.DrawLine(gridPen, new Point(padL, y), new Point(padL + pw, y));
                var lt = Txt($"{db:0}dB", 9.5, muteB, dpi);
                dc.DrawText(lt, new Point(padL - lt.Width - 6, y - lt.Height * 0.5));
            }
            foreach (double ms in new[] { 0, 5, 10, 15, 20, 30, 40 })
            {
                double x = padL + ms / maxMs * pw;
                dc.DrawLine(gridPen, new Point(x, padT), new Point(x, padT + ph));
                var lt = Txt($"{ms:0}ms", 9.5, muteB, dpi);
                dc.DrawText(lt, new Point(x - lt.Width * 0.5, padT + ph + 6));
            }
            // -15dB recommended threshold line
            double yThr = padT + (maxDb - (-15)) / (maxDb - minDb) * ph;
            var thrPen = new Pen(new SolidColorBrush(Color.FromArgb(140, green.R, green.G, green.B)), 1.0) { DashStyle = DashStyles.Dash };
            thrPen.Freeze();
            dc.DrawLine(thrPen, new Point(padL, yThr), new Point(padL + pw, yThr));
            var thrLbl = Txt("反射参考线 (-15 dB 以下)", 9.5, new SolidColorBrush(green), dpi);
            dc.DrawText(thrLbl, new Point(padL + pw - thrLbl.Width - 4, yThr - thrLbl.Height - 2));

            void DrawEtc(RoomTimeDomainReport rep, Color col, bool dashed, double thick)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    bool first = true;
                    for (int i = 0; i < rep.EtcEnvelopeDb.Count; i++)
                    {
                        double ms = i * rep.EtcStepMs;
                        if (ms > maxMs) break;
                        double db = Math.Clamp(rep.EtcEnvelopeDb[i], minDb, maxDb);
                        var pt = new Point(padL + ms / maxMs * pw, padT + (maxDb - db) / (maxDb - minDb) * ph);
                        if (first) { ctx.BeginFigure(pt, false, false); first = false; }
                        else ctx.LineTo(pt, true, false);
                    }
                }
                geo.Freeze();
                var pen = new Pen(new SolidColorBrush(col), thick) { DashStyle = dashed ? DashStyles.Dash : DashStyles.Solid };
                pen.Freeze();
                dc.DrawGeometry(null, pen, geo);
            }

            if (_baseline != null && _baseline.EtcEnvelopeDb.Count > 0)
                DrawEtc(_baseline, gold, dashed: true, thick: 1.5);
            DrawEtc(_current, cyan, dashed: false, thick: 2.0);

            foreach (var r in _current.EarlyReflections)
            {
                if (r.TimeMs > maxMs) continue;
                double x = padL + r.TimeMs / maxMs * pw;
                double y = padT + (maxDb - Math.Clamp(r.LevelDb, minDb, maxDb)) / (maxDb - minDb) * ph;
                Color rc = r.Severity == "Critical" ? red : gold;
                dc.DrawEllipse(new SolidColorBrush(rc), new Pen(Brushes.White, 1.0), new Point(x, y), 4, 4);
            }

            var title = Txt(_baseline != null ? "ETC 能量时间曲线（虚线=改造前 · 实线=当前）" : "ETC 能量时间曲线（高亮尖峰为疑似反射）", 10.5, new SolidColorBrush(cyan), dpi, true);
            dc.DrawText(title, new Point(padL, 7));
            return;
        }

        if (_mode == AcousticChartMode.BandDecayRt60)
        {
            var bands = _current.BandDecays;
            if (bands.Count == 0) return;
            double maxSec = 1.0;
            foreach (var b in bands) maxSec = Math.Max(maxSec, b.Rt60BestSec);
            if (_baseline != null) foreach (var b in _baseline.BandDecays) maxSec = Math.Max(maxSec, b.Rt60BestSec);
            maxSec = maxSec * 1.18;

            foreach (double s in new[] { 0.0, 0.2, 0.4, 0.6, 0.8, 1.0 })
            {
                if (s > maxSec) continue;
                double y = padT + (maxSec - s) / maxSec * ph;
                dc.DrawLine(gridPen, new Point(padL, y), new Point(padL + pw, y));
                var lt = Txt($"{s:0.0}s", 9.5, muteB, dpi);
                dc.DrawText(lt, new Point(padL - lt.Width - 6, y - lt.Height * 0.5));
            }
            double slotW = pw / bands.Count;
            for (int i = 0; i < bands.Count; i++)
            {
                var b = bands[i];
                double cx = padL + (i + 0.5) * slotW;
                double barW = Math.Min(28, slotW * 0.34);

                if (_baseline?.BandDecays.FirstOrDefault(x => x.CenterHz == b.CenterHz && x.Reliable) is { } prior)
                {
                    double bs = Math.Clamp(prior.Rt60BestSec, 0, maxSec);
                    double bh = bs / maxSec * ph;
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(145, gold.R, gold.G, gold.B)), null,
                        new Rect(cx - barW - 2, padT + ph - bh, barW, bh), 2, 2);
                }
                double cs = b.Reliable ? Math.Clamp(b.Rt60BestSec, 0, maxSec) : 0;
                double ch = cs / maxSec * ph;
                Color bc = cyan;
                double xLeft = _baseline != null ? cx + 2 : cx - barW * 0.5;
                dc.DrawRoundedRectangle(new SolidColorBrush(bc), null, new Rect(xLeft, padT + ph - ch, barW, ch), 2, 2);

                string hzLbl = b.CenterHz >= 1000 ? $"{b.CenterHz / 1000:0}k" : $"{b.CenterHz:0}";
                var ft = Txt(hzLbl, 9.5, muteB, dpi);
                dc.DrawText(ft, new Point(cx - ft.Width * 0.5, padT + ph + 6));
                var vt = Txt(b.Reliable ? $"{b.Rt60BestSec:0.00}" : "—", 8.5, Brushes.White, dpi);
                dc.DrawText(vt, new Point(xLeft + barW * 0.5 - vt.Width * 0.5, Math.Max(padT + 2, padT + ph - ch - 13)));
            }
            var t2 = Txt(_baseline != null ? "分频衰减估计 T30 或 T20（金=基准 · 青=当前）" : "分频衰减估计 T30 或 T20（— 表示无可靠拟合）", 10.5, new SolidColorBrush(cyan), dpi, true);
            dc.DrawText(t2, new Point(padL, 7));
            return;
        }

        // Low-frequency waterfall decay slices (35..280 Hz)
        {
            var slices = _current.LowFreqSlices;
            if (slices.Count == 0) return;
            double maxMs = Math.Max(450, slices.Max(s => s.DecayMs) * 1.15);
            if (_baseline != null && _baseline.LowFreqSlices.Count > 0)
                maxMs = Math.Max(maxMs, _baseline.LowFreqSlices.Max(s => s.DecayMs) * 1.15);


            foreach (double m in new[] { 0, 200, 400, 600, 800, 1000 })
            {
                if (m > maxMs) continue;
                double y = padT + (maxMs - m) / maxMs * ph;
                dc.DrawLine(gridPen, new Point(padL, y), new Point(padL + pw, y));
                var lt = Txt($"{m:0}ms", 9.5, muteB, dpi);
                dc.DrawText(lt, new Point(padL - lt.Width - 6, y - lt.Height * 0.5));
            }
            double yGood = padT + (maxMs - 300) / maxMs * ph;
            var goodPen = new Pen(new SolidColorBrush(Color.FromArgb(145, green.R, green.G, green.B)), 1.0) { DashStyle = DashStyles.Dash };
            goodPen.Freeze();
            dc.DrawLine(goodPen, new Point(padL, yGood), new Point(padL + pw, yGood));
            var gl = Txt("紧凑低频参考线 (300 ms)", 9.5, new SolidColorBrush(green), dpi);
            dc.DrawText(gl, new Point(padL + pw - gl.Width - 4, Math.Max(padT + 2, yGood - 14)));

            double slotW = pw / slices.Count;
            for (int i = 0; i < slices.Count; i++)
            {
                var s = slices[i];
                double cx = padL + (i + 0.5) * slotW;
                double bw = Math.Min(24, slotW * 0.34);
                if (_baseline?.LowFreqSlices.FirstOrDefault(x => x.FreqHz == s.FreqHz) is { } prior)
                {
                    double bh = Math.Clamp(prior.DecayMs, 0, maxMs) / maxMs * ph;
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(140, gold.R, gold.G, gold.B)), null,
                        new Rect(cx - bw - 1.5, padT + ph - bh, bw, bh), 2, 2);
                }
                double ch = Math.Clamp(s.DecayMs, 0, maxMs) / maxMs * ph;
                Color bc = s.DecayMs > 420 ? red : s.DecayMs > 300 ? gold : green;
                double xLeft = _baseline != null ? cx + 1.5 : cx - bw * 0.5;
                dc.DrawRoundedRectangle(new SolidColorBrush(bc), null, new Rect(xLeft, padT + ph - ch, bw, ch), 2, 2);
                var ft = Txt($"{s.FreqHz:0}", 9, muteB, dpi);
                dc.DrawText(ft, new Point(cx - ft.Width * 0.5, padT + ph + 6));
            }
            var t3 = Txt(_baseline != null ? "低频衰减 30 dB 估计（金=基准 · 彩=当前）" : "低频衰减 30 dB 估计（仅显示通过拟合检查的频带）", 10.5, new SolidColorBrush(cyan), dpi, true);
            dc.DrawText(t3, new Point(padL, 7));
        }
    }
}
