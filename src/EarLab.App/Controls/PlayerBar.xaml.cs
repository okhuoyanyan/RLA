using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EarLab.App.Services;
using Microsoft.Win32;

namespace EarLab.App.Controls;

public partial class PlayerBar : UserControl
{
    private EarLabSession? _session;
    private readonly DispatcherTimer _timer;
    private bool _updating;
    private bool _draggingSeek;

    public PlayerBar()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => RefreshUi();
        Loaded += OnLoaded;
        Unloaded += (_, _) => _timer.Stop();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_session != null) return;
        _session = App.Services;
        _session.Player.StateChanged += OnPlayerStateChanged;
        _timer.Start();
        RefreshUi();
    }

    private void OnPlayerStateChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshUi)); return; }
        RefreshUi();
    }

    public void RefreshUi()
    {
        if (_session == null || _updating) return;
        _updating = true;
        try
        {
            var st = _session.Player.GetState();
            TrackTitle.Text = st.HasTrack ? st.TrackName : "未选择曲目 · 点『打开音乐』试听当前 EQ";
            FormatText.Text = st.HasTrack ? $"{st.PlaylistText} · {st.FormatText}" : "WAV / FLAC / AIFF / ALAC / MP3 / AAC";
            SeekSlider.IsEnabled = st.HasTrack && st.Duration.TotalSeconds > 0;
            if (!_draggingSeek && st.HasTrack)
            {
                SeekSlider.Maximum = Math.Max(1, st.Duration.TotalSeconds);
                SeekSlider.Value = Math.Clamp(st.Position.TotalSeconds, 0, SeekSlider.Maximum);
            }
            TimeText.Text = $"{Fmt(st.Position)} / {Fmt(st.Duration)}";
            PlayButton.Content = st.IsPlaying ? "暂停" : "播放";
            PlayButton.IsEnabled = st.HasTrack || _session.Player.GetState().HasTrack;
            PrevButton.IsEnabled = st.HasTrack; NextButton.IsEnabled = st.HasTrack; StopButton.IsEnabled = st.HasTrack;
            EqCheck.IsEnabled = st.HasTrack; EqCheck.IsChecked = st.EqEnabled;
            AbButton.IsEnabled = st.ReferenceAvailable;
            AbButton.Content = st.ReferenceAvailable ? (st.UseReference ? "对比：对比版本" : "对比：当前调音") : "A/B 对比（先保存）";
            string idleOut = _session.RenderDevices.FirstOrDefault(d => d.Id == _session.OutputDeviceId)?.Name ?? "输出未选";
            OutputBadge.Text = !string.IsNullOrWhiteSpace(st.OutputText) ? st.OutputText : (st.HasTrack ? idleOut : "试听输出 · " + idleOut);
            OutputBadge.ToolTip = string.IsNullOrWhiteSpace(st.OutputText) ? idleOut : st.OutputText;
            if (!string.IsNullOrEmpty(st.Error))
            {
                MessageText.Text = st.Error;
                MessageText.Foreground = (Brush)FindResource("RedBrush");
                MessageText.ToolTip = st.Error;
            }
            else if (!st.HasTrack)
            {
                MessageText.Text = "本地文件试听 · 实时挂接当前 EQ · 不上传";
                MessageText.Foreground = (Brush)FindResource("TextMuted"); MessageText.ToolTip = null;
            }
            else if (st.IsPlaying)
            {
                MessageText.Text = st.UseReference ? "正在听：已保存的对比版本" : (st.EqEnabled ? "正在听：当前调音（实时 EQ）" : "正在听：无 EQ 直通（近似响度对齐）");
                MessageText.Foreground = (Brush)FindResource("TextSecondary"); MessageText.ToolTip = null;
            }
            else
            {
                MessageText.Text = st.ReferenceAvailable ? "已暂停 · 可用 A/B 对比当前与初始版本" : "已暂停 · 可在微调页保存对比版本";
                MessageText.Foreground = (Brush)FindResource("TextMuted"); MessageText.ToolTip = null;
            }
        }
        finally { _updating = false; }
    }

    private static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");

    private void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = "选择本地音乐文件（可多选）",
            Filter = "音频文件|*.wav;*.flac;*.aiff;*.aif;*.alac;*.m4a;*.mp3;*.aac;*.wma|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true) { _session.Player.OpenFiles(dlg.FileNames); RefreshUi(); }
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e) { _session?.Player.PlayPause(); RefreshUi(); }
    private void StopButton_Click(object sender, RoutedEventArgs e) { _session?.Player.Stop(); RefreshUi(); }
    private void NextButton_Click(object sender, RoutedEventArgs e) { _session?.Player.Next(); RefreshUi(); }
    private void PrevButton_Click(object sender, RoutedEventArgs e) { _session?.Player.Previous(); RefreshUi(); }

    private void EqCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _session == null) return;
        _session.SetEqEnabled(EqCheck.IsChecked == true);
        RefreshUi();
    }

    private void AbButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        var st = _session.Player.GetState();
        if (!st.ReferenceAvailable) return;
        _session.UseReference(!st.UseReference);
        RefreshUi();
    }

    private void SeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) { _draggingSeek = true; }
    private void SeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingSeek) return;
        _draggingSeek = false;
        if (_session != null) { _session.Player.Seek(TimeSpan.FromSeconds(SeekSlider.Value)); RefreshUi(); }
    }
}
