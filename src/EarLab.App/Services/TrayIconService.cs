using System.Drawing;
using WF = System.Windows.Forms;
using EarLab.App.Services;

namespace EarLab.App.Services;

/// <summary>P0.3 / P2 系统托盘驻留服务：支持虚拟声卡运行期间最小化到托盘，托盘右键快速切换 A/B/C/D 或停止接管。</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly WF.NotifyIcon _icon;
    private readonly EarLabSession _session;
    private readonly Action _showWindow;
    private readonly Action _exitApp;
    private bool _disposed;

    public TrayIconService(EarLabSession session, Action showWindow, Action exitApp)
    {
        _session = session;
        _showWindow = showWindow;
        _exitApp = exitApp;

        _icon = new WF.NotifyIcon
        {
            Text = "RLA · 声学工作台与虚拟声卡",
            Icon = LoadRlaIcon(),
            Visible = false
        };
        _icon.DoubleClick += (_, _) => _showWindow();
        _icon.ContextMenuStrip = BuildMenu();
    }

    public void Show(bool showBalloon = false)
    {
        if (_disposed) return;
        RebuildMenu();
        _icon.Visible = true;
        if (showBalloon)
            _icon.ShowBalloonTip(2000, "RLA 虚拟声卡仍在后台运行", "双击托盘图标可随时恢复声学工作台。", WF.ToolTipIcon.Info);
    }

    public void Hide()
    {
        if (_disposed) return;
        _icon.Visible = false;
    }

    private WF.ContextMenuStrip BuildMenu()
    {
        var menu = new WF.ContextMenuStrip();
        RebuildMenuInto(menu);
        menu.Opening += (_, _) => RebuildMenuInto(menu);
        return menu;
    }

    private void RebuildMenu()
    {
        if (_icon.ContextMenuStrip != null) RebuildMenuInto(_icon.ContextMenuStrip);
    }

    private void RebuildMenuInto(WF.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var openItem = new WF.ToolStripMenuItem("打开 RLA 主界面") { Font = new Font(menu.Font, FontStyle.Bold) };
        openItem.Click += (_, _) => _showWindow();
        menu.Items.Add(openItem);
        menu.Items.Add(new WF.ToolStripSeparator());

        var st = _session.Bridge.GetStatus();
        var statusItem = new WF.ToolStripMenuItem(st.IsRunning ? $"虚拟声卡运行中 → {st.OutputName}" : "虚拟声卡未启动") { Enabled = false };
        menu.Items.Add(statusItem);

        for (int i = 0; i < 4; i++)
        {
            var slot = _session.AbcdSlots[i];
            if (!slot.IsSaved) continue;
            int idx = i;
            var item = new WF.ToolStripMenuItem($"切换方案 {EarLabSession.SlotLetter(i)} · {slot.Name}")
            {
                Checked = _session.ActiveAbcdSlot == i
            };
            item.Click += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => _session.LoadAbcdSlot(idx));
            menu.Items.Add(item);
        }

        menu.Items.Add(new WF.ToolStripSeparator());
        if (st.IsRunning)
        {
            var stopItem = new WF.ToolStripMenuItem("停止虚拟声卡并还原默认输出");
            stopItem.Click += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => _session.StopVirtualSoundCard(true));
            menu.Items.Add(stopItem);
        }
        var exitItem = new WF.ToolStripMenuItem("完全退出 RLA");
        exitItem.Click += (_, _) => _exitApp();
        menu.Items.Add(exitItem);
    }

    private static Icon LoadRlaIcon()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/RLA.ico"));
            if (res?.Stream != null)
            {
                using var s = res.Stream;
                return new Icon(s, new Size(32, 32));
            }
        }
        catch { }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _icon.Visible = false;
        _icon.Dispose();
    }
}
