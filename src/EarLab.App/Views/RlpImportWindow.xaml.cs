using System.Windows;
using System.Windows.Controls;
using EarLab.App.Services;

namespace EarLab.App.Views;

public partial class RlpImportWindow : Window
{
    private readonly EarLabSession _session;
    private RlpConnectionStatus? _status;

    public bool Imported { get; private set; }
    public string ImportedSlotId { get; private set; } = "";
    public string ImportedName { get; private set; } = "";
    public string ActiveGroup => _status?.ActiveId ?? "";

    public RlpImportWindow(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        if (session.ActiveSpeakerBridgeSlot < 0)
            session.PendingFits.GetValueOrDefault(session.AbcdSlots[session.ActiveAbcdSlot])?.Invoke();
        NameBox.Text = session.ActiveSpeakerBridgeSlot >= 0
            ? RlpExport.SpeakerName(session.Speaker)
            : RlpExport.HeadphoneName(session);
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _status = null;
        ImportButton.IsEnabled = false; RetryButton.IsEnabled = false; SlotList.IsEnabled = false;
        ConnectionText.Text = "正在连接 RLP…";
        MessageText.Text = "正在读取 RLP 的 16 个 EQ 槽位…"; MessageBorder.Visibility = Visibility.Visible;
        try
        {
            var st = await RlpBridgeService.GetStatusAsync();
            _status = st;
            bool storeOnly = RlpBridgeService.SupportsStoreOnly(st);
            ConnectionText.Text = $"已连接 RLPlayer {st.Version} · {(storeOnly ? "支持仅保存 EQ 槽位（不动 A–D 组）" : $"旧版接口 · 当前配置组 {st.ActiveId}")}";
            var choices = st.Slots.Select(s => new RlpSlotChoice
            {
                Slot = s,
                Display = s.Id.PadLeft(2, '0') + " · " + (s.Empty ? "空位" : (string.IsNullOrWhiteSpace(s.Name) ? "未命名方案" : s.Name))
            }).ToList();
            SlotList.ItemsSource = choices;
            SlotList.SelectedItem = choices.FirstOrDefault(c => c.Slot.Empty) ?? choices.FirstOrDefault();
            SlotList.IsEnabled = true;
            int n = _session.PlaybackBands.Count(b => b.Enabled);
            SummaryText.Text = $"将导入：{n} 段已启用 EQ · 前置 {_session.PlaybackPreamp:0.0} dB · 当前方案：{_session.CurrentEqSource}";
            var (_, err) = RlpBridgeService.BuildSaveForm(_session, st, "1", NameBox.Text);
            MessageText.Text = err ?? (storeOnly
                ? "确认槽位与名称后点「保存到 RLP EQ」。仅写入该 EQ 槽位，不会修改你当前的 A–D 配置组。"
                : "当前 RLP 低于 3.6.24，保存时会同时载入当前配置组；建议升级到 RLPlayer 3.6.24。");
            ImportButton.Content = storeOnly ? "保存到 RLP EQ" : "导入并载入 RLP";
            ImportButton.IsEnabled = err == null;
            RetryButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            ConnectionText.Text = "未连接 RLP";
            MessageText.Text = ex.Message + "\nRLP 需先打开并完成启动；RLA 不会启动或修改 RLP。";
            MessageBorder.Visibility = Visibility.Visible;
            RetryButton.IsEnabled = true;
        }
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

    private async void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (Imported) { Close(); return; }
        if (_status == null) return;
        if (SlotList.SelectedItem is not RlpSlotChoice choice)
        {
            MessageText.Text = "请先在 16 个槽位里选择一个。";
            return;
        }
        string name = NameBox.Text.Trim();
        if (name.Length > 64) { name = name[..64]; NameBox.Text = name; }
        ImportButton.IsEnabled = false; RetryButton.IsEnabled = false; CancelButton.IsEnabled = false; NameBox.IsEnabled = false; SlotList.IsEnabled = false;
        MessageText.Text = "正在写入 RLP 并载入当前配置组…";
        try
        {
            await RlpBridgeService.ImportAsync(_session, _status, choice.Slot.Id, name);
            Imported = true; ImportedSlotId = choice.Slot.Id; ImportedName = name;
            bool storeOnly = RlpBridgeService.SupportsStoreOnly(_status);
            MessageText.Text = storeOnly
                ? $"已保存到 RLP EQ 槽位 {choice.Slot.Id.PadLeft(2, '0')}「{name}」（未改动当前配置组 {_status.ActiveId}）。可在 RLP 的 EQ 列表里随时载入。"
                : $"已导入 RLP：槽位 {choice.Slot.Id.PadLeft(2, '0')}「{name}」→ 配置组 {_status.ActiveId}。可在 RLP 的 EQ 列表里选择它。";
            ConnectionText.Text = $"已连接 RLPlayer {_status.Version} · {(storeOnly ? "已写入 EQ 槽位（不动 A–D 组）" : $"当前配置组 {_status.ActiveId}")}";
            ImportButton.Content = "完成"; ImportButton.IsEnabled = true; RetryButton.IsEnabled = false; CancelButton.Content = "关闭";
        }
        catch (Exception ex)
        {
            MessageText.Text = ex.Message;
            ImportButton.IsEnabled = true; RetryButton.IsEnabled = true; CancelButton.IsEnabled = true; NameBox.IsEnabled = true; SlotList.IsEnabled = true;
        }
    }

    private sealed class RlpSlotChoice
    {
        public RlpEqSlotInfo Slot { get; set; } = new();
        public string Display { get; set; } = "";
        public override string ToString() => Display;
    }
}
