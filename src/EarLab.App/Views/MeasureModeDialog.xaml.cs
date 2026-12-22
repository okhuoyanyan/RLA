using System.Windows;
using EarLab.App.Audio;
using EarLab.App.Services;
using Microsoft.Win32;
using System.IO;

namespace EarLab.App.Views;

public partial class MeasureModeDialog : Window
{
    private readonly EarLabSession? _session;
    private StereoCalibrationFiles _profiles;
    public CaptureSystemKind? SelectedMode { get; private set; }

    public MeasureModeDialog(string outputName, string inputName, int inputChannels, CaptureSystemKind currentMode, EarLabSession? session = null)
    {
        InitializeComponent();
        _session = session;
        _profiles = session?.StereoFiles ?? new();
        if (session == null || inputChannels < 2)
        {
            StereoSettings.Visibility = Visibility.Collapsed;
            Height = 428;
        }
        RefreshProfiles();
        DeviceSummaryText.Text = $"输出：{outputName}  →  输入：{inputName}（{inputChannels} 通道）";
        if (inputChannels < 2)
        {
            StereoButton.IsEnabled = false;
            HintText.Text = "当前可用输入不足两路，请选单耳轮流测试。";
        }
        else if (currentMode == CaptureSystemKind.Stereo)
        {
            HintText.Text = "上次使用双耳同步测试。只有一个夹具时，请选单耳轮流测试。";
        }
        else if (currentMode == CaptureSystemKind.Mono)
        {
            HintText.Text = "上次选择：单耳轮流测试。";
        }
    }

    private void RefreshProfiles()
    {
        LeftProfile.Text = Path.GetFileName(_profiles.LeftPath) ?? "未校准";
        RightProfile.Text = Path.GetFileName(_profiles.RightPath) ?? "未校准";
        LeftProfile.ToolTip = _profiles.LeftPath;
        RightProfile.ToolTip = _profiles.RightPath;
    }

    private void PickProfile(object sender, RoutedEventArgs e)
    {
        bool left = ((FrameworkElement)sender).Tag as string == "L";
        var picker = new OpenFileDialog
        {
            Title = (left ? "左侧" : "右侧") + "人工耳校准文件",
            Filter = "校准文件|*.txt;*.csv;*.cal;*.frd;*.dat|所有文件|*.*"
        };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            EarLabSession.ReadStereoProfile(picker.FileName,left ? "左" : "右");
            _profiles = left ? _profiles with { LeftPath=picker.FileName } : _profiles with { RightPath=picker.FileName };
            RefreshProfiles();
            HintText.Text = "点击上方「双耳同步测试」保存选择。两侧可手动选同一文件。";
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"校准文件",MessageBoxButton.OK,MessageBoxImage.Warning); }
    }

    private void ClearProfile(object sender, RoutedEventArgs e)
    {
        _profiles = ((FrameworkElement)sender).Tag as string == "L" ?
            _profiles with { LeftPath=null } : _profiles with { RightPath=null };
        RefreshProfiles();
        HintText.Text = "点击上方「双耳同步测试」保存选择。";
    }
    private void MonoButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedMode = CaptureSystemKind.Mono;
        DialogResult = true;
        Close();
    }

    private void StereoButton_Click(object sender, RoutedEventArgs e)
    {
        try { _session?.SetStereoCalibration(_profiles.LeftPath,_profiles.RightPath); }
        catch (Exception ex)
        {
            MessageBox.Show(this,ex.Message,"校准文件",MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        SelectedMode = CaptureSystemKind.Stereo;
        DialogResult = true;
        Close();
    }
}
