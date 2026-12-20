using System.Windows;
using EarLab.App.Audio;

namespace EarLab.App.Views;

public partial class MeasureModeDialog : Window
{
    public CaptureSystemKind? SelectedMode { get; private set; }

    public MeasureModeDialog(string outputName, string inputName, int inputChannels, CaptureSystemKind currentMode)
    {
        InitializeComponent();
        DeviceSummaryText.Text = $"输出：{outputName}  →  输入：{inputName}（{inputChannels} 通道）";
        if (inputChannels < 2)
        {
            StereoButton.IsEnabled = false;
            HintText.Text = "当前采集设备仅报告 1 个通道，仅可使用「单耳轮流测试」。";
        }
        else if (currentMode == CaptureSystemKind.Stereo)
        {
            HintText.Text = "上次选择：双耳同步测试（若您当前是单孔人工耳，请改选单耳轮流测试）。";
        }
        else if (currentMode == CaptureSystemKind.Mono)
        {
            HintText.Text = "上次选择：单耳轮流测试。";
        }
    }

    private void MonoButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedMode = CaptureSystemKind.Mono;
        DialogResult = true;
        Close();
    }

    private void StereoButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedMode = CaptureSystemKind.Stereo;
        DialogResult = true;
        Close();
    }
}
