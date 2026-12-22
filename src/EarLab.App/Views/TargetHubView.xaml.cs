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
    private List<TargetCurve> _filtered = new();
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
        var names = _all.Select(t => t.Group).Distinct().ToList();
        var order = new[] { "入耳参考", "头戴参考", "扩散场参考", "测量台参考", "参考", "音箱/房间参考", "诊断基线（非耳机）" };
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
        if (!opra) ApplyFilter((RefList.SelectedItem as TargetCurve)?.Id ?? _session.ActiveTarget?.Id);
    }

    private void RefGroup_SelectionChanged(object? sender, SelectionChangedEventArgs e) => ApplyFilter((RefList.SelectedItem as TargetCurve)?.Id);

    private void RefSearch_TextChanged(object? sender, TextChangedEventArgs e) => ApplyFilter((RefList.SelectedItem as TargetCurve)?.Id);

    private void ApplyFilter(string? keepId)
    {
        if (_syncing) return;
        string query = RefSearchBox.Text.Trim();
        string group = (RefGroupCombo.SelectedItem as GroupChoice)?.Value ?? "";
        var tokens = query.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        _filtered = _all.Where(t =>
        {
            if (!string.IsNullOrEmpty(group) && t.Group != group) return false;
            foreach (var tok in tokens)
            {
                string hay = $"{t.Name} {t.Group} {t.Rig} {t.Summary} {t.Note}";
                if (!hay.Contains(tok, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }).ToList();
        _syncing = true;
        try
        {
            RefCountText.Text = $"{_filtered.Count} / {_all.Count}";
            RefList.ItemsSource = _filtered;
            var chosen = _filtered.FirstOrDefault(t => t.Id == keepId) ?? _filtered.FirstOrDefault();
            RefList.SelectedItem = chosen;
            if (chosen != null) ShowDetail(chosen);
            else
            {
                RefTitleText.Text = "没有匹配的参考目标";
                RefSummaryText.Text = "请清空搜索框或换一个类型；耳机曲线库在上方另一个标签，不受这里的筛选影响。";
                RefGroupText.Text = "参考目标"; RefRigText.Text = ""; RefFitText.Text = ""; RefCautionText.Text = ""; RefSourceText.Text = "";
                ApplyTargetButton.IsEnabled = false;
                RefChart.SetData(Array.Empty<ChartSeries>());
            }
        }
        finally { _syncing = false; }
    }

    private void RefList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (RefList.SelectedItem is TargetCurve t) ShowDetail(t);
    }

    private void ShowDetail(TargetCurve t)
    {
        RefGroupText.Text = t.Group;
        RefRigText.Text = string.IsNullOrWhiteSpace(t.Rig) ? "" : " · " + t.Rig;
        RefTitleText.Text = t.Name;
        RefSummaryText.Text = string.IsNullOrWhiteSpace(t.Summary) ? t.Note : t.Summary;
        RefFitText.Text = string.IsNullOrWhiteSpace(t.FitFor) ? "想尝试这条参考取向，并愿意用自己的听感与实测确认是否适合。" : t.FitFor;
        RefCautionText.Text = string.IsNullOrWhiteSpace(t.Caution) ? "参考曲线不是绝对真理；佩戴、人工耳耦合与个人口味都会改变感受。" : t.Caution;
        RefSourceText.Text = $"来源：{t.Source} · {t.Id} · {t.Note}";
        ApplyTargetButton.Content = _session.ActiveTarget?.Id == t.Id ? $"当前目标 · 返回{(_returnPage == "tune" ? " EQ 工作台" : "自动调音")}" : (_returnPage == "tune" ? "使用此标准并重拟合" : "使用此标准开始自动调音");
        ApplyTargetButton.IsEnabled = true;
        var list = new List<ChartSeries>
        {
            new() { Label = "目标（1 kHz 对齐）", Points = FrequencyCurve.NormalizeAt(t.Points), Color = Color.FromRgb(244, 199, 90), Dashed = true, Thickness = 2.1 }
        };
        var raw = _session.GetAveragedCurve();
        if (raw != null)
            list.Add(new ChartSeries { Label = "你的测量（平均）", Points = FrequencyCurve.NormalizeAt(raw), Color = Color.FromRgb(225, 237, 250), Dashed = false, Thickness = 1.7 });
        RefChart.EmptyText = "选择左侧参考目标查看曲线";
        RefChart.SetData(list);
    }

    private void ApplyTargetButton_Click(object sender, RoutedEventArgs e)
    {
        if (RefList.SelectedItem is not TargetCurve t) return;
        bool changed = _session.ActiveTarget?.Id != t.Id;
        _session.SetActiveTarget(t.Id);
        _session.PendingTargetFit = changed && _returnPage == "home";
        if (changed) _session.StatusMessage = $"已选择调音目标：{t.Name}";
        (Window.GetWindow(this) as MainWindow)?.ShowPage(_returnPage);
    }
}