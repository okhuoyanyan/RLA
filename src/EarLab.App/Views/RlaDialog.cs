using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace EarLab.App.Views;

/// <summary>
/// 全局统一深海军蓝无边框弹窗（彻底替代刺眼的 Windows 白底 MessageBox 与默认灰框输入框）。
/// </summary>
public static class RlaDialog
{
    public static void ShowInfo(Window? owner, string title, string message, string accent = "info")
    {
        BuildAndShow(owner, title, message, confirm: false, accent: accent);
    }

    public static void ShowWarning(Window? owner, string title, string message)
    {
        BuildAndShow(owner, title, message, confirm: false, accent: "warn");
    }

    public static void ShowError(Window? owner, string title, string message)
    {
        BuildAndShow(owner, title, message, confirm: false, accent: "error");
    }

    public static bool Confirm(Window? owner, string title, string message, string okText = "确定", string cancelText = "取消")
    {
        return BuildAndShow(owner, title, message, confirm: true, accent: "warn", okText: okText, cancelText: cancelText);
    }

    private static bool BuildAndShow(Window? owner, string title, string message, bool confirm, string accent, string okText = "确定", string cancelText = "取消")
    {
        var accentCol = accent switch
        {
            "error" => Color.FromRgb(255, 123, 134),
            "warn" => Color.FromRgb(244, 199, 89),
            _ => Color.FromRgb(55, 214, 230)
        };
        var accentBrush = new SolidColorBrush(accentCol); accentBrush.Freeze();

        var win = new Window
        {
            Title = title,
            Width = Math.Clamp(message.Length > 260 ? 560 : 440, 380, 620),
            SizeToContent = SizeToContent.Height,
            MaxHeight = 620,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            Background = new SolidColorBrush(Color.FromRgb(10, 16, 27)),
            Foreground = new SolidColorBrush(Color.FromRgb(234, 241, 251)),
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = owner
        };

        var outer = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(38, 60, 86)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromRgb(10, 16, 27))
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 自定义深色可拖动标题栏
        var header = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(12, 20, 34)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(28, 46, 70)),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        header.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) win.DragMove(); };
        var hDock = new DockPanel { Margin = new Thickness(14, 0, 6, 0) };
        var closeBtn = new Button
        {
            Content = "✕",
            Width = 30,
            Height = 26,
            FontSize = 11.5,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromRgb(160, 180, 205)),
            Cursor = Cursors.Hand,
            FocusVisualStyle = null
        };
        closeBtn.Click += (_, _) => { win.DialogResult = false; win.Close(); };
        DockPanel.SetDock(closeBtn, Dock.Right);
        hDock.Children.Add(closeBtn);
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new Border { Width = 4, Height = 14, CornerRadius = new CornerRadius(2), Background = accentBrush, Margin = new Thickness(0, 0, 8, 0) });
        titleRow.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(234, 241, 251)) });
        hDock.Children.Add(titleRow);
        header.Child = hDock;
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // 可滚动正文
        var scroll = new ScrollViewer
        {
            MaxHeight = 470,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(20, 16, 18, 14)
        };
        scroll.Content = new TextBlock
        {
            Text = message,
            FontSize = 12.5,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(206, 222, 240))
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        // 底部暗色按钮区
        var footer = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(12, 20, 34)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(28, 46, 70)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(16, 10, 16, 10)
        };
        var btnBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (confirm)
        {
            var cancelBtn = new Button
            {
                Content = cancelText,
                MinWidth = 78,
                MinHeight = 32,
                Padding = new Thickness(14, 5, 14, 5),
                Margin = new Thickness(0, 0, 8, 0),
                IsCancel = true,
                Style = Application.Current?.TryFindResource("PanelGhostButton") as Style
            };
            cancelBtn.Click += (_, _) => { win.DialogResult = false; };
            btnBar.Children.Add(cancelBtn);
        }
        var okBtn = new Button
        {
            Content = okText,
            MinWidth = 88,
            MinHeight = 32,
            Padding = new Thickness(16, 5, 16, 5),
            IsDefault = true,
            Style = Application.Current?.TryFindResource("PrimaryButton") as Style
        };
        okBtn.Click += (_, _) => { win.DialogResult = true; };
        btnBar.Children.Add(okBtn);
        footer.Child = btnBar;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        outer.Child = root;
        win.Content = outer;
        return win.ShowDialog() == true;
    }

    public static bool PromptNumber(Window? owner, string title, string prompt, double current, out double result)
    {
        result = current;
        var win = new Window
        {
            Title = title,
            Width = 340,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            Background = new SolidColorBrush(Color.FromRgb(10, 16, 27)),
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = owner
        };
        var outer = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(38, 60, 86)), BorderThickness = new Thickness(1), Background = new SolidColorBrush(Color.FromRgb(10, 16, 27)) };
        var root = new StackPanel();
        var hdr = new Border { Background = new SolidColorBrush(Color.FromRgb(12, 20, 34)), BorderBrush = new SolidColorBrush(Color.FromRgb(28, 46, 70)), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(14, 9, 14, 9) };
        hdr.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) win.DragMove(); };
        hdr.Child = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        root.Children.Add(hdr);

        var body = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        body.Children.Add(new TextBlock { Text = prompt, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(185, 204, 226)), Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap });
        var tb = new TextBox { Text = current.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), Height = 32, Padding = new Thickness(8, 2, 8, 2), FontSize = 13.5, VerticalContentAlignment = VerticalAlignment.Center };
        body.Children.Add(tb);
        root.Children.Add(body);

        var foot = new Border { Background = new SolidColorBrush(Color.FromRgb(12, 20, 34)), BorderBrush = new SolidColorBrush(Color.FromRgb(28, 46, 70)), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 10, 16, 10) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", MinWidth = 72, MinHeight = 30, Margin = new Thickness(0, 0, 8, 0), IsCancel = true, Style = Application.Current?.TryFindResource("PanelGhostButton") as Style };
        var ok = new Button { Content = "确定", MinWidth = 78, MinHeight = 30, IsDefault = true, Style = Application.Current?.TryFindResource("PrimaryButton") as Style };
        double parsed = current;
        bool oked = false;
        ok.Click += (_, _) =>
        {
            if (double.TryParse(tb.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) && v > 0)
            { parsed = v; oked = true; win.DialogResult = true; }
        };
        btns.Children.Add(cancel); btns.Children.Add(ok);
        foot.Child = btns;
        root.Children.Add(foot);
        outer.Child = root;
        win.Content = outer;
        tb.SelectAll(); tb.Focus();
        if (win.ShowDialog() == true && oked) { result = parsed; return true; }
        return false;
    }

    public static string? PromptText(Window? owner, string title, string prompt, string current)
    {
        var win = new Window
        {
            Title = title,
            Width = 340,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            Background = new SolidColorBrush(Color.FromRgb(10, 16, 27)),
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = owner
        };
        var outer = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(38, 60, 86)), BorderThickness = new Thickness(1), Background = new SolidColorBrush(Color.FromRgb(10, 16, 27)) };
        var root = new StackPanel();
        var hdr = new Border { Background = new SolidColorBrush(Color.FromRgb(12, 20, 34)), BorderBrush = new SolidColorBrush(Color.FromRgb(28, 46, 70)), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(14, 9, 14, 9) };
        hdr.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) win.DragMove(); };
        hdr.Child = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        root.Children.Add(hdr);
        var body = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        body.Children.Add(new TextBlock { Text = prompt, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(185, 204, 226)), Margin = new Thickness(0, 0, 0, 8) });
        var tb = new TextBox { Text = current, Height = 32, Padding = new Thickness(8, 2, 8, 2), FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center };
        body.Children.Add(tb);
        root.Children.Add(body);
        var foot = new Border { Background = new SolidColorBrush(Color.FromRgb(12, 20, 34)), BorderBrush = new SolidColorBrush(Color.FromRgb(28, 46, 70)), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 10, 16, 10) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btns.Children.Add(new Button { Content = "取消", MinWidth = 72, MinHeight = 30, Margin = new Thickness(0, 0, 8, 0), IsCancel = true, Style = Application.Current?.TryFindResource("PanelGhostButton") as Style });
        var ok = new Button { Content = "确定", MinWidth = 78, MinHeight = 30, IsDefault = true, Style = Application.Current?.TryFindResource("PrimaryButton") as Style };
        ok.Click += (_, _) => { win.DialogResult = true; };
        btns.Children.Add(ok);
        foot.Child = btns;
        root.Children.Add(foot);
        outer.Child = root;
        win.Content = outer;
        tb.SelectAll(); tb.Focus();
        return win.ShowDialog() == true && !string.IsNullOrWhiteSpace(tb.Text) ? tb.Text.Trim() : null;
    }
}
