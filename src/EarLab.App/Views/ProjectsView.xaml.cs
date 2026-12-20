using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EarLab.App.Services;
using Microsoft.Win32;

namespace EarLab.App.Views;

public partial class ProjectsView : UserControl
{
    private readonly EarLabSession _session;
    private bool _subscribed;

    public ProjectsView(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) => Unsubscribe();
        RefreshAll();
    }

    private void Subscribe()
    {
        if (_subscribed) { RefreshAll(); return; }
        _subscribed = true;
        _session.CalibrationChanged += OnCalibrationChanged;
        RefreshAll();
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return; _subscribed = false;
        _session.CalibrationChanged -= OnCalibrationChanged;
    }

    private void OnCalibrationChanged() => Dispatcher.Invoke(RefreshCalibration);
    public void OnActivated() => RefreshAll();

    private void RefreshAll() { RefreshCalibration(); RefreshDataSummary(); }

    private void RefreshCalibration()
    {
        var c = _session.Calibration;
        if (c == null)
        {
            CalSummaryText.Text = "未加载校准 — 曲线只能作为探索用途"; CalSummaryText.Foreground = (Brush)FindResource("GoldBrush");
            CalDetailText.Text = string.Join("\n", _session.CalibrationWarnings);
            CalWarningsText.Text = ""; return;
        }
        CalSummaryText.Text = $"已载入：{c.Name} · {c.RangeLabel} · 标准扣除"; CalSummaryText.Foreground = (Brush)FindResource("GreenBrush");
        CalDetailText.Text = $"原文件：{c.SourcePath}\nSHA-256：{c.Sha256}\n应用方式：测量值 − 校准文件第二列（标准导入）。";
        CalWarningsText.Text = _session.CalibrationWarnings.Count > 0 ? "提醒：" + string.Join("；", _session.CalibrationWarnings) : "";
    }

    private void RefreshDataSummary()
    {
        DataSummaryText.Text = $"OPRA 耳机曲线数据：6,230 个耳机 · 12,594 条预置（CC BY-SA 4.0，作者见“耳机曲线库”页）。\n内置目标 {_session.Targets.Count} 条（AutoEq，MIT）。\n数据目录：{_session.DataRoot}\n本机工程：{_session.LocalRoot}";
    }

    private void ImportCalButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择人工耳校准文件", Filter = "校准文本|*.txt;*.csv;*.frd;*.cal|所有文件|*.*" };
        if (dlg.ShowDialog() != true) return;
        _session.LoadCalibration(dlg.FileName); RefreshCalibration();
        if (_session.Calibration == null) RlaDialog.ShowWarning(Window.GetWindow(this), "校准文件提示", "校准文件无法使用：\n" + string.Join("\n", _session.CalibrationWarnings));
        else InfoStatusText.Text = "已导入校准：" + Path.GetFileName(_session.Calibration.SourcePath);
    }

    private void OpenDataButton_Click(object sender, RoutedEventArgs e) => OpenFolder(_session.DataRoot);
    private void OpenLocalButton_Click(object sender, RoutedEventArgs e) => OpenFolder(_session.LocalRoot);

    private void OpenFolder(string path)
    {
        try { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { InfoStatusText.Text = "无法打开目录：" + ex.Message; }
    }
}
