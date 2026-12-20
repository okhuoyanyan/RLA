using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace EarLab.App.Controls;

/// <summary>
/// 统一深色自定义窗口边框与系统命令绑定，彻底替代刺眼的 Windows 白色标题栏。
/// </summary>
public static class DarkWindowChrome
{
    public static readonly DependencyProperty EnableProperty =
        DependencyProperty.RegisterAttached("Enable", typeof(bool), typeof(DarkWindowChrome),
            new PropertyMetadata(false, OnEnableChanged));

    public static bool GetEnable(DependencyObject obj) => (bool)obj.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject obj, bool value) => obj.SetValue(EnableProperty, value);

    private static void OnEnableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window win || (bool)e.NewValue != true) return;

        win.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(win)));
        win.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(win)));
        win.CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) =>
        {
            if (win.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(win);
            else SystemCommands.MaximizeWindow(win);
        }));
        win.CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (_, _) => SystemCommands.RestoreWindow(win)));

        win.SourceInitialized += (_, _) =>
        {
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(win).Handle, 20, ref dark, Marshal.SizeOf<int>());
            }
            catch { }
        };
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
