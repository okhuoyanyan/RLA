using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EarLab.App.Controls;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Views;

/// <summary>统一的“调音目标”中心：参考标准详情 + 合并进同一入口的 OPRA 耳机曲线库。</summary>
public partial class TargetHubView : UserControl
{
    private readonly EarLabSession _session;
    private readonly OpraView _opra;
    private List<TargetCurve> _all = new();
    private sealed record TargetRow(TargetCurve Target, RigDecision Decision);
    private List<GroupChoice> _groups = new();
    private string _returnPage = "home";
    private bool _syncing, _opraTab;

    private sealed record GroupChoice(string Value, string Label);

    public TargetHubView(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        _opra = new OpraView(session) { Margin = new Thickness(0) };
        _opra.EqLoaded += _ => { if (Window.GetWindow(this) is MainWindow mw) mw.ShowPage("tune"); };
        RefGroupCombo.SelectionChanged += RefGroup_SelectionChanged;
        RefList.SelectionChanged += RefList_SelectionChanged;
        RefSearchBox.TextChanged += RefSearch_TextChanged;
    }

    public void Open(string returnPage)
    {
        _returnPage = returnPage;
        _all = _session.Targets.ToList();
        ReferenceTabButton.Content = $"参考目标 · {_all.Count} 条";
        var names = _all.Select(t => t.Group).Distinct().ToList();
        var order = new[] { "入耳参考", "头戴参考", "扩散场参考", "RLA 试听变体", "测量台参考", "参考", "音箱/房间参考", "诊断基线（非耳机）" };
        names = names.OrderBy(n => { int i = Array.IndexOf(order, n); return i < 0 ? 99 : i; }).ThenBy(n => n).ToList();
        _groups = new List<GroupChoice> { new("", $"全部类型（{_all.Count}）") };
        _groups.AddRange(names.Select(n => new GroupChoice(n, n)));
        _syncing = true;
        try { RefGroupCombo.ItemsSource = _groups; RefGroupCombo.SelectedIndex = 0; RefSearchBox.Text = ""; }
        finally { _syncing = false; }
        ShowTab(false);
        ApplyFilter(_session.ActiveTarget?.Id);
    }

    public void OnActivated()
    {
        if (_opraTab) _opra.OnActivated();
        if (_all.Count == 0) Open(_returnPage);
        else if (!_opraTab) ApplyFilter(SelectedTarget?.Id);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.ShowPage(_returnPage);

    private void ReferenceTab_Click(object sender, RoutedEventArgs e) => ShowTab(false);
    private void OpraTab_Click(object sender, RoutedEventArgs e) => ShowTab(true);

    private void ShowTab(bool opra)
    {
        _opraTab = opra;
        ReferencePanel.Visibility = opra ? Visibility.Collapsed : Visibility.Visible;
        OpraPanel.Visibility = opra ? Visibility.Visible : Visibility.Collapsed;
        if (opra && OpraHost.Content == null)
        {
            OpraHost.Content = _opra;
            _opra.OnActivated();
        }
        ReferenceTabButton.Style = (Style)FindResource(opra ? "PanelGhostButton" : "PrimaryButton");
        OpraTabButton.Style = (Style)FindResource(opra ? "PrimaryButton" : "PanelGhostButton");
        ReferenceTabButton.Padding = new Thickness(15, 8, 15, 8);
        OpraTabButton.Padding = new Thickness(15, 8, 15, 8);
        if (!opra) ApplyFilter(SelectedTarget?.Id ?? _session.ActiveTarget?.Id);
    }

    private void RefGroup_SelectionChanged(object? sender, SelectionChangedEventArgs e) => ApplyFilter(SelectedTarget?.Id);

    private void RefSearch_TextChanged(object? sender, TextChangedEventArgs e) => ApplyFilter(SelectedTarget?.Id);

    private void ApplyFilter(string? keepId)
    {
        if (_syncing) return;
        string query = RefSearchBox.Text.Trim();
        string group = (RefGroupCombo.SelectedItem as GroupChoice)?.Value ?? "";
        var tokens = query.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var filtered = _all.Select(t => new TargetRow(t, RigCompatibility.Evaluate(_session, t))).Where(row =>
        {
            var t = row.Target;
            if (!string.IsNullOrEmpty(group) && t.Group != group) return false;
            string hay = $"{t.Name} {t.Group} {t.Rig} {t.Source} {row.Decision.TargetLabel} {row.Decision.Label} {t.Summary} {t.Note}";
            return tokens.All(tok => hay.Contains(tok, StringComparison.OrdinalIgnoreCase));
        }).ToList();
        _syncing = true;
        try
        {
            RefCountText.Text = $"{filtered.Count} / {_all.Count}";
            RefList.ItemsSource = filtered;
            var chosen = filtered.FirstOrDefault(row => row.Target.Id == keepId)
                ?? filtered.FirstOrDefault(row => row.Decision.CanAutoFit);
            RefList.SelectedItem = chosen;
            if (chosen != null) { RefList.ScrollIntoView(chosen); ShowDetail(chosen.Target); }
            else
            {
                RefTitleText.Text = filtered.Count == 0 ? "没有匹配的参考目标" : "请从左侧选择参考曲线";
                RefSummaryText.Text = filtered.Count == 0 ? "请清空搜索框或换一个类型。" :
                    "当前列表没有可自动拟合的目标。选中一条曲线即可查看适用的人工耳、来源及限制。";
                ShowCompatibility(_session, null, RefDecisionText);
                RefGroupText.Text = "参考目标";
                RefRigText.Text = "";
                DetailBody.Visibility = Visibility.Collapsed;
                ApplyTargetButton.IsEnabled = false;
                RefChart.SetData(Array.Empty<ChartSeries>());
            }
        }
        finally { _syncing = false; }
    }

    private TargetCurve? SelectedTarget => (RefList.SelectedItem as TargetRow)?.Target;

    private void RefList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (SelectedTarget is { } t) ShowDetail(t);
    }

    private void ShowDetail(TargetCurve t)
    {
        DetailBody.Visibility = Visibility.Visible;
        DetailScroll.ScrollToTop();
        RefGroupText.Text = t.Group;
        var decision = RigCompatibility.Evaluate(_session, t);
        RefRigText.Text = t.Rig;
        ShowCompatibility(_session, t, RefDecisionText);
        RefTitleText.Text = t.Name;
        RefSummaryText.Text = string.IsNullOrWhiteSpace(t.Summary) ? t.Note : t.Summary;
        RefFitText.Text = string.IsNullOrWhiteSpace(t.FitFor) ? "想尝试这条参考取向，并愿意用自己的听感与实测确认是否适合。" : t.FitFor;
        RefCautionText.Text = string.IsNullOrWhiteSpace(t.Caution) ? "参考曲线不是绝对真理；佩戴、人工耳耦合与个人口味都会改变感受。" : t.Caution;
        RefSourceText.Text = $"来源：{SourceLabel(t)} · {t.Id}\n" +
            string.Join("\n", new[] { t.SourceUrl, t.License, t.Note }.Where(s => !string.IsNullOrWhiteSpace(s)));
        ApplyTargetButton.Content = !decision.CanAutoFit
            ? decision.CanExplore ? "仅作手动参考…" : "仅可查看"
            : _session.ActiveTarget?.Id == t.Id ? "当前目标 · 返回"
            : _returnPage == "home" && (GuidedAutoRunner.IsUsable(_session.Left) || GuidedAutoRunner.IsUsable(_session.Right))
                ? "使用此标准并拟合" : "选为调音目标";
        ApplyTargetButton.IsEnabled = decision.CanAutoFit || decision.CanExplore;
        var list = new List<ChartSeries>
        {
            new() { Label = "目标（1 kHz 对齐）", Points = FrequencyCurve.NormalizeAt(t.Points), Color = Color.FromRgb(244, 199, 90), Dashed = true, Thickness = 2.1 }
        };
        var raw = _session.GetAveragedCurve();
        if (raw != null && decision.CanAutoFit)
            list.Add(new ChartSeries { Label = "你的测量（平均）", Points = FrequencyCurve.NormalizeAt(raw), Color = Color.FromRgb(225, 237, 250), Dashed = false, Thickness = 1.7 });
        RefChart.EmptyText = "选择左侧参考目标查看曲线";
        RefChart.SetData(list);
    }

    private static string SourceLabel(TargetCurve t) => string.IsNullOrWhiteSpace(t.Source) ? "未注明" : t.Source;

    internal static void ShowCompatibility(EarLabSession session, TargetCurve? target, TextBlock text)
    {
        var basis = session.HasMeasurement ? "实测" : "当前设备（未测）";
        if (target == null)
        {
            string rig = session.RigConflict ? "左右耳体系不同" :
                session.HasMeasurement ? RigProfile.TypeLabel(session.MeasuredRigKind) : session.CurrentRig.Label;
            text.Text = $"{basis}：{rig} · 可手动调节";
            text.Foreground = (Brush)text.FindResource("TextMuted");
            text.ToolTip = null;
            return;
        }
        var d = RigCompatibility.Evaluate(session, target);
        text.Text = $"{basis}：{d.MeasurementLabel} · 目标：{d.TargetLabel} · {d.Label}" +
            (d.CanAutoFit ? "" : $" · {d.Reason} 已停用自动拟合。");
        text.Foreground = d.CanAutoFit ? (Brush)text.FindResource("AccentBrush") : Brushes.Gold;
        text.ToolTip = $"{d.Reason}\n来源：{SourceLabel(target)}\n{target.SourceUrl}";
    }

    private void ApplyTargetButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTarget is not { } t) return;
        var decision = RigCompatibility.Evaluate(_session, t);
        if (!decision.CanAutoFit)
        {
            if (!decision.CanExplore) { ShowDetail(t); return; }
            var choice = MessageBox.Show(Window.GetWindow(this),
                $"{t.Name}\n{decision.Reason}\n\n曲线差异可能来自测量设备，照着差值调节可能导致声音失真。仅显示参考线，滑杆直接调整 EQ，不自动拟合。继续吗？",
                "仅作手动参考", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (choice != MessageBoxResult.Yes) return;
        }
        bool changed = _session.ActiveTarget?.Id != t.Id;
        _session.SetActiveTarget(t.Id);
        _session.PendingTargetFit = changed && _returnPage == "home" && decision.CanAutoFit
            && (GuidedAutoRunner.IsUsable(_session.Left) || GuidedAutoRunner.IsUsable(_session.Right));
        if (changed) _session.StatusMessage = decision.CanAutoFit ? $"已选择调音目标：{t.Name}" : $"仅作手动参考：{t.Name}";
        (Window.GetWindow(this) as MainWindow)?.ShowPage(_returnPage);
    }
}
