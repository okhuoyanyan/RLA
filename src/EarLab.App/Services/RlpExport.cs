using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EarLab.App.Views;
using EarLab.Dsp;
using Microsoft.Win32;

namespace EarLab.App.Services;

/// <summary>在打开保存窗口前固定方案。导出不依赖正在试听的设备或 RLP 连接。</summary>
internal static class RlpExport
{
    internal sealed record Choice(string Channel, string? PeqJson, string? Error, int Enabled, double Preamp);

    private static Choice Prepare(string channel, IReadOnlyList<EqBand> bands, double preamp)
    {
        var (json, error) = RlpBridgeService.BuildPeq(bands, preamp);
        return new(channel, json, error, bands.Count(b => b.Enabled), preamp);
    }

    internal static Choice[] HeadphoneChoices(EarLabSession session)
    {
        double pre = session.CurrentPreampDb;
        if (!session.StereoMatchEnabled) return [Prepare("", session.CurrentBands, pre)];
        return [
            Prepare("公用", session.CurrentBands, pre),
            Prepare("左耳", session.LeftBands, pre),
            Prepare("右耳", session.RightBands, pre)
        ];
    }

    internal static Choice[] SpeakerChoices(IReadOnlyList<EqBand> fl, IReadOnlyList<EqBand> fr, double pre)
    {
        var left = Prepare("前左 FL", fl, pre);
        var right = Prepare("前右 FR", fr, pre);
        if (left.PeqJson != null && left.PeqJson == right.PeqJson)
            return [left with { Channel = "前置公用" }];
        return [left, right];
    }

    internal static string HeadphoneName(EarLabSession session, string channel = "")
    {
        string model = session.HeadphoneName?.Trim() ?? "";
        if ((model is "" or "我的耳机") && !string.IsNullOrWhiteSpace(session.ProjectName) && session.ProjectName != "未命名项目")
            model = session.ProjectName;
        return DefaultName(model.Length == 0 ? "我的耳机" : model, session.FittedTargetName, channel);
    }

    internal static string SpeakerName(SpeakerSessionData speaker, string channel = "")
    {
        // 与 BuildEffectiveStereoEq 一致，前左有 EQ 时才会使用前置拟合方案。
        string? target = speaker.ChannelEqs.TryGetValue("FL", out var fl) && fl.Count > 0
            ? RoomTargetLibrary.All.FirstOrDefault(t => t.Id == speaker.TargetId)?.Name
            : null;
        return DefaultName(speaker.ProjectName, target, channel);
    }

    internal static void ShowHeadphone(Window owner, EarLabSession session)
    {
        session.PendingFits.GetValueOrDefault(session.AbcdSlots[session.ActiveAbcdSlot])?.Invoke();
        Show(owner, channel => HeadphoneName(session, channel), HeadphoneChoices(session),
            "请选择一套 EQ 用于双耳。左右音量平衡不随文件导出。");
    }

    internal static void ShowSpeaker(Window owner, SpeakerSessionData speaker, List<EqBand> fl, List<EqBand> fr, double pre)
    {
        Show(owner, channel => SpeakerName(speaker, channel), SpeakerChoices(fl, fr, pre),
            "请选择一套前置 EQ 用于左右两侧。其他声道和延时不随文件导出。");
    }

    internal static string DefaultName(string model, string? target, string channel)
    {
        const string separator = " · ";
        string suffix = channel is "左耳" or "右耳" or "前左 FL" or "前右 FR" ? separator + channel : "";
        int chars = 64 - separator.Length - suffix.Length;
        int bytes = 140 - Encoding.UTF8.GetByteCount(separator + suffix);

        // 长名称先为曲线预留一半空间，型号较短时剩余空间归曲线。
        string reserved = Fit(target, chars / 2, bytes / 2, "手动调音");
        string device = Fit(model, chars - reserved.Length, bytes - Encoding.UTF8.GetByteCount(reserved), "RLA");
        string curve = Fit(target, chars - device.Length, bytes - Encoding.UTF8.GetByteCount(device), "手动调音");
        return device + separator + curve + suffix;
    }

    private static string Fit(string? text, int chars, int bytes, string fallback)
    {
        var result = new StringBuilder();
        var elements = StringInfo.GetTextElementEnumerator(text?.Trim() ?? "");
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            if (element.Any(char.IsControl)) continue;
            bytes -= Encoding.UTF8.GetByteCount(element);
            if (result.Length + element.Length > chars || bytes < 0) break;
            result.Append(element);
        }
        string value = result.ToString().Trim();
        return value.Length == 0 ? fallback : value;
    }

    internal static string FileName(string name)
    {
        string stem = ProjectFileDialogs.SafeName(name).TrimEnd(' ', '.');
        if (stem.Length == 0) stem = "RLA";
        string device = stem.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (device.Length == 4 && (device[..3] is "COM" or "LPT") && "123456789¹²³".Contains(device[3])))
            stem = "_" + stem;
        return stem + ".exe";
    }

    private static void Show(Window owner, Func<string, string> defaultName, Choice[] choices, string note)
    {
        const string title = "导出 RLP 调音文件（.exe）";
        if (choices.All(c => c.PeqJson == null))
        {
            RlaDialog.ShowWarning(owner, title, string.Join("\n", choices.Select(c => c.Error).Distinct()));
            return;
        }

        var panel = new StackPanel { Margin = new Thickness(20) };
        var dialog = new Window
        {
            Title = title, Owner = owner, Width = 440, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)owner.FindResource("DarkDialogStyle"),
            MaxHeight = SystemParameters.WorkArea.Height, Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel
            }
        };
        panel.Children.Add(new TextBlock { Text = choices.Length > 1 ? note : "复制文件到另一台电脑，双击选择 RLP 的 EQ 槽位。", TextWrapping = TextWrapping.Wrap, LineHeight = 21 });
        var nameBox = new TextBox { Height = 33, VerticalContentAlignment = VerticalAlignment.Center };
        var save = new Button { Content = "选择保存位置…", IsDefault = true, IsEnabled = false, Style = (Style)owner.FindResource("PrimaryButton") };
        var summary = new TextBlock
        {
            Margin = new Thickness(0, 14, 0, 0), FontSize = 14, TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold, Foreground = (Brush)owner.FindResource("AccentBrush"),
            Text = "选择本次导出的 EQ 方案"
        };
        var names = choices.ToDictionary(c => c.Channel, c => defaultName(c.Channel));
        Choice? selection = null;
        void Select(Choice choice)
        {
            if (selection == null || nameBox.Text == names[selection.Channel])
                nameBox.Text = names[choice.Channel];
            summary.Text = $"{(choice.Channel.Length == 0 ? "" : choice.Channel + "    ·    ")}{choice.Enabled} 段 EQ    ·    前置增益 {choice.Preamp:+0.##;-0.##;0} dB";
            selection = choice;
            save.IsEnabled = true;
        }
        if (choices.Length == 1) Select(choices[0]);
        else
        {
            nameBox.IsEnabled = false;
            foreach (var choice in choices)
            {
                var option = new RadioButton
                {
                    Content = choice.Channel, Foreground = (Brush)owner.FindResource("TextPrimary"),
                    Margin = new Thickness(0, 10, 0, 0), IsEnabled = choice.PeqJson != null
                };
                option.Checked += (_, _) => { nameBox.IsEnabled = true; Select(choice); };
                panel.Children.Add(option);
                if (choice.Error != null)
                    panel.Children.Add(new TextBlock { Text = choice.Error, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)owner.FindResource("GoldBrush") });
            }
        }
        panel.Children.Add(summary);
        panel.Children.Add(new TextBlock { Text = "播放器中的 EQ 名称", Margin = new Thickness(0, 16, 0, 6) });
        panel.Children.Add(nameBox);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        footer.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0, 0, 8, 0), Style = (Style)owner.FindResource("PanelGhostButton") });
        footer.Children.Add(save);
        panel.Children.Add(footer);
        save.Click += (_, _) =>
        {
            if (selection?.PeqJson is not string json) return;
            string name = nameBox.Text.Trim();
            if (name.Length is 0 or > 64 || name.Any(char.IsControl) || Encoding.UTF8.GetByteCount(name) > 140)
            {
                RlaDialog.ShowWarning(dialog, title, "请填写简短名称，最多 64 个英文字符或 46 个汉字，不含控制字符。");
                return;
            }
            var picker = new SaveFileDialog
            {
                Title = title, FileName = FileName(name),
                Filter = "RLPlayer EQ 导入文件 (*.exe)|*.exe", DefaultExt = ".exe", AddExtension = true, OverwritePrompt = true
            };
            try
            {
                if (picker.ShowDialog(dialog) != true) return;
                if (!string.Equals(Path.GetExtension(picker.FileName), ".exe", StringComparison.OrdinalIgnoreCase))
                {
                    RlaDialog.ShowWarning(dialog, title, "请使用 .exe 扩展名保存。");
                    return;
                }
                RlpPortablePackage.Export(picker.FileName, name, json);
            }
            catch (Exception ex) { RlaDialog.ShowError(dialog, "导出失败", ex.Message); return; }
            dialog.DialogResult = true;
            RlaDialog.ShowInfo(owner, "已导出 RLP 调音文件",
                $"{picker.FileName}\n\n把这个 EXE 复制到另一台 Windows 电脑，双击后选择 16 个 EQ 槽位中的一个。需要 RLPlayer 3.6.24 或更新版本，无需安装 RLA。");
        };
        dialog.ShowDialog();
    }
}
