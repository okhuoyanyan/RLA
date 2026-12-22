using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using EarLab.App.Services;
using EarLab.App.Views;

namespace EarLab.App;

public partial class MainWindow : Window
{
    private readonly EarLabSession _session;
    private readonly Dictionary<string, FrameworkElement> _pages = new();
    private readonly TargetHubView _targetHub;
    private TrayIconService? _tray;
    private bool _ready, _navigating, _forceExit;
    private string _current = "";
    private string _targetReturn = "home";

    public MainWindow(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        VersionText.Text = AppStorage.VersionLabel;
        _pages["home"] = new HomeView(session);
        _pages["speaker"] = new SpeakerView(session);
        _pages["measure"] = new MeasurementView(session);
        _pages["tune"] = new TuningView(session);
        _pages["bridge"] = new BridgeView(session);
        _pages["projects"] = new ProjectsView(session);
        _targetHub = new TargetHubView(session);
        _pages["targets"] = _targetHub;
        _tray = new TrayIconService(
            session,
            () => Dispatcher.BeginInvoke(() => { Show(); WindowState = WindowState.Normal; Activate(); _tray?.Hide(); }),
            () => Dispatcher.BeginInvoke(() => { _forceExit = true; Close(); }));
        _ready = true;
        ShowPage("home");
        Closing += MainWindow_Closing;
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try { _session.FlushEdits(); _session.AutoSave(); _session.SaveSpeakerSession(); } catch { }
        if (!_forceExit && _session.Settings.MinimizeToTray && _session.Bridge.GetStatus().IsRunning)
        {
            e.Cancel = true;
            Hide();
            _tray?.Show(showBalloon: true);
            return;
        }
        _tray?.Dispose();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void WindowDragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (MaximizeButton == null || WindowFrame == null || MaximizeIcon == null || RestoreIcon == null) return;
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreIcon.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
        MaximizeButton.ToolTip = maximized ? "还原" : "最大化";
        WindowFrame.BorderThickness = new Thickness(maximized ? 0 : 1);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, Marshal.SizeOf<int>());
        }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (sender is RadioButton rb && rb.Tag is string page) ShowPage(page);
    }

    /// <summary>打开统一调音目标中心；返回时回到调用页（home / tune）。</summary>
    public void ShowTargetLibrary(string returnPage)
    {
        _targetReturn = returnPage is "home" or "tune" ? returnPage : "home";
        ShowPage("targets");
    }

    public void ShowPage(string page)
    {
        if (page is "measure" or "tune")
        {
            if (!_ready) return;
            ShowExpertOverlay(page);
            return;
        }
        if (_navigating || !_pages.TryGetValue(page, out var view)) return;
        CloseExpertOverlay();
        _navigating = true;
        try { ShowPageCore(page, view); }
        finally { _navigating = false; }
    }

    /// <summary>在单页工作台之上打开专家工具；不换掉工作台页面、不改变当前导航。</summary>
    public void ShowExpertOverlay(string kind)
    {
        if (kind is not ("measure" or "tune") || !_pages.TryGetValue(kind, out var view)) return;
        PrepareWorkbenchForOverlay();
        ExpertHost.Content = view;
        ExpertTitle.Text = kind == "tune" ? "专业 PEQ 精修 · 20 段（专家抽屉）" : "手动测量与设备校准（专家抽屉）";
        ExpertOverlay.Visibility = Visibility.Visible;
        switch (view)
        {
            case MeasurementView m: m.OnActivated(); break;
            case TuningView t: t.OnActivated(); break;
        }
    }

    private void PrepareWorkbenchForOverlay()
    {
        if (!ReferenceEquals(PageHost.Content, _pages["home"]))
        {
            _navigating = true;
            try
            {
                _current = "home"; PageHost.Content = _pages["home"]; PlayerBar.Visibility = Visibility.Visible;
                if (_pages["home"] is HomeView h) h.OnActivated();
                if (NavHome.IsChecked != true) NavHome.IsChecked = true;
                PlayerBar.RefreshUi();
            }
            finally { _navigating = false; }
        }
    }

    private void CloseExpertOverlay()
    {
        if (ExpertOverlay == null || ExpertOverlay.Visibility != Visibility.Visible) return;
        ExpertOverlay.Visibility = Visibility.Collapsed;
        ExpertHost.Content = null;
    }

    private void ExpertCloseButton_Click(object sender, RoutedEventArgs e) => CloseExpertOverlay();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ExpertOverlay.Visibility == Visibility.Visible)
        {
            CloseExpertOverlay();
            e.Handled = true;
            return;
        }

        // 编辑文本框内保留系统原生的输入/文本撤销行为；一旦光标移出输入框，即全窗口响应调音快捷键
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase tb && !tb.IsReadOnly)
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        var mods = Keyboard.Modifiers;
        var hv = _pages.TryGetValue("home", out var hvObj) ? hvObj as HomeView : null;

        if (_current == "speaker" && _pages["speaker"] is SpeakerView room)
        {
            if (mods == ModifierKeys.None)
            {
                int number = e.Key switch { Key.D1 or Key.NumPad1 => 0, Key.D2 or Key.NumPad2 => 1, Key.D3 or Key.NumPad3 => 2, Key.D4 or Key.NumPad4 => 3, _ => -1 };
                if (number >= 0 && room.TrySwitchAbcdByShortcut(number)) { e.Handled = true; return; }
            }
            if (mods.HasFlag(ModifierKeys.Control))
            {
                if (e.Key == Key.S) { room.SaveByShortcut(); e.Handled = true; return; }
                if (e.Key is Key.Z or Key.Y) { room.UndoRoomEdit(e.Key == Key.Y || mods.HasFlag(ModifierKeys.Shift)); e.Handled = true; return; }
            }
        }

        if ((mods & ModifierKeys.Control) != 0 && (mods & ModifierKeys.Alt) == 0)
        {
            bool shift = (mods & ModifierKeys.Shift) != 0;
            if ((e.Key == Key.Z && shift) || e.Key == Key.Y)
            {
                hv?.CancelLiveToneSync();
                if (_session.Redo())
                {
                    hv?.ShowShortcutHint("已重做上一步调音 (Ctrl+Y)");
                    e.Handled = true;
                    return;
                }
            }
            else if (e.Key == Key.Z)
            {
                hv?.CancelLiveToneSync();
                if (_session.Undo())
                {
                    hv?.ShowShortcutHint("已撤销上一步调音 (Ctrl+Z)");
                    e.Handled = true;
                    return;
                }
            }
            else if (e.Key == Key.S)
            {
                hv?.SaveByShortcut();
                e.Handled = true;
                return;
            }
            else if (e.Key is Key.E or Key.B)
            {
                bool next = !_session.Player.GetState().EqEnabled;
                _session.SetEqEnabled(next);
                if (_session.Bridge.GetStatus().IsRunning) _session.Bridge.SetEqEnabled(next);
                PlayerBar.RefreshUi();
                hv?.ShowShortcutHint(next ? "已启用 EQ 调音 (Ctrl+E)" : "已切换为无 EQ 直通对比 (Ctrl+E)");
                e.Handled = true;
                return;
            }
            else if (e.Key is Key.D0 or Key.NumPad0 && _current == "home" && ExpertOverlay.Visibility != Visibility.Visible)
            {
                hv?.ResetToneSlidersByShortcut();
                e.Handled = true;
                return;
            }
        }
        else if (mods == ModifierKeys.None)
        {
            if (e.Key == Key.Space &&
                Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase and not ComboBox and not ComboBoxItem)
            {
                var st = _session.Player.GetState();
                if (st.HasTrack)
                {
                    _session.Player.PlayPause();
                    PlayerBar.RefreshUi();
                    e.Handled = true;
                    return;
                }
            }
            if (_current == "home" && ExpertOverlay.Visibility != Visibility.Visible && hv != null)
            {
                int idx = e.Key switch { Key.D1 or Key.NumPad1 => 0, Key.D2 or Key.NumPad2 => 1, Key.D3 or Key.NumPad3 => 2, Key.D4 or Key.NumPad4 => 3, _ => -1 };
                if (idx >= 0 && hv.TrySwitchAbcdByShortcut(idx))
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        base.OnPreviewKeyDown(e);
    }

    private void ShowPageCore(string page, FrameworkElement view)
    {
        _current = page; PageHost.Content = view;
        if (page == "targets")
        {
            foreach (var rb in new[] { NavHome, NavSpeaker, NavBridge, NavProjects }) rb.IsChecked = false;
            _targetHub.Open(_targetReturn);
        }
        else
        {
            RadioButton? rb = page switch { "home" => NavHome, "speaker" => NavSpeaker, "bridge" => NavBridge, "projects" => NavProjects, _ => null };
            if (rb != null && rb.IsChecked != true) rb.IsChecked = true;
        }
        PlayerBar.Visibility = page is "measure" or "bridge" or "targets" ? Visibility.Collapsed : Visibility.Visible;
        switch (view)
        {
            case HomeView h: h.OnActivated(); break;
            case SpeakerView sp: sp.OnActivated(); break;
            case MeasurementView m: m.OnActivated(); break;
            case TuningView t: t.OnActivated(); break;
            case BridgeView b: b.OnActivated(); break;
            case TargetHubView th: th.OnActivated(); break;
            case ProjectsView p: p.OnActivated(); break;
        }
        if (page != "targets") PlayerBar.RefreshUi();
    }

    public string CurrentPage => _current;
}
