using System.Windows;
using System.Windows.Controls;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Views;

public partial class BlindTestWindow : Window
{
    private sealed record SlotChoice(int Index, string Label);

    private readonly EarLabSession _session;
    private readonly int _restoreSlot;
    private readonly Random _rng = new();
    private const int TotalRounds = 6;
    private int _round = 1, _hits, _answered;
    private bool _xIsRight;
    private bool _initializing = true;

    public BlindTestWindow(EarLabSession session)
    {
        _session = session;
        _restoreSlot = session.ActiveAbcdSlot;
        InitializeComponent();
        var choices = Enumerable.Range(0, 4)
            .Where(i => session.AbcdSlots[i].IsSaved)
            .Select(i => new SlotChoice(i, $"{EarLabSession.SlotLetter(i)} · {session.AbcdSlots[i].Name}"))
            .ToList();
        LeftSlotCombo.ItemsSource = choices;
        RightSlotCombo.ItemsSource = choices;
        if (choices.Count >= 2)
        {
            LeftSlotCombo.SelectedIndex = 0;
            RightSlotCombo.SelectedIndex = 1;
        }
        _initializing = false;
        Closing += (_, _) =>
        {
            if (_restoreSlot is >= 0 and <= 3 && _session.AbcdSlots[_restoreSlot].IsSaved)
                _session.LoadAbcdSlot(_restoreSlot);
        };
        StartNewTest();
    }

    private SlotChoice? Choice1 => LeftSlotCombo.SelectedItem as SlotChoice;
    private SlotChoice? Choice2 => RightSlotCombo.SelectedItem as SlotChoice;

    private void SlotCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing) StartNewTest();
    }

    private void RestartButton_Click(object sender, RoutedEventArgs e) => StartNewTest();

    private void StartNewTest()
    {
        _round = 1; _hits = 0; _answered = 0;
        SummaryCard.Visibility = Visibility.Collapsed;
        GuessPanel.IsEnabled = true;
        PrepareRound();
    }

    private void PrepareRound()
    {
        _xIsRight = _rng.Next(2) == 1;
        RoundText.Text = $"第 {_round} / {TotalRounds} 轮";
        ScoreText.Text = $"已答 {_answered} 轮 · 命中 {_hits}";
        if (Choice1 != null && Choice2 != null)
        {
            Listen1Button.Content = $"试听 1 ({EarLabSession.SlotLetter(Choice1.Index)})";
            Listen2Button.Content = $"试听 2 ({EarLabSession.SlotLetter(Choice2.Index)})";
            ActivateSlot(Choice1.Index, "方案 1");
        }
    }

    private void ActivateSlot(int slotIndex, string label)
    {
        if (slotIndex < 0 || slotIndex > 3 || !_session.AbcdSlots[slotIndex].IsSaved) return;
        var s = _session.AbcdSlots[slotIndex];
        var grid = FrequencyCurve.CreateLogGrid(120, 100, 8000);
        double MinMid(AbcdSlot x)
        {
            var en = x.Bands.Where(b => b.Enabled).ToList();
            double avg = en.Count == 0 ? 0 : EqMath.EvaluateDbFull(en, grid, 48000).Average();
            var full = FrequencyCurve.CreateLogGrid(160, 20, 20000);
            double peak = x.PreampDb + (en.Count == 0 ? 0 : EqMath.EvaluateDbFull(en, full, 48000).Max());
            double trim = Math.Min(0.0, -0.5 - Math.Max(peak, x.PreampDb + avg));
            return x.PreampDb + avg + trim;
        }
        double matchDb = 0;
        if (Choice1 != null && Choice2 != null)
        {
            double m1 = MinMid(_session.AbcdSlots[Choice1.Index]);
            double m2 = MinMid(_session.AbcdSlots[Choice2.Index]);
            double cur = MinMid(s);
            matchDb = Math.Clamp(Math.Min(m1, m2) - cur, -15, 0);
        }
        var lb = s.StereoMatchEnabled && s.LeftBands.Count > 0 ? s.LeftBands : null;
        var rb = s.StereoMatchEnabled && s.RightBands.Count > 0 ? s.RightBands : null;
        double bal = Math.Clamp(_session.Settings.BridgeBalanceDb + s.ChannelBalanceDb, -6, 6);
        _session.Player.UpdateEq(s.Bands, s.PreampDb, _session.SavedVersion?.Bands, _session.SavedVersion?.PreampDb ?? 0, lb, rb, bal, matchDb);
        _session.Bridge.UpdateEq(s.Bands, s.PreampDb, lb, rb);
        _session.Bridge.UpdateDspControls(_session.Settings.BridgeMasterGainDb, bal, _session.Settings.BridgeLimiterEnabled, matchDb);
        PlayingStateText.Text = $"当前正在试听：{label}（已等响对齐 {matchDb:+0.0;-0.0;0.0} dB）";
    }

    private void Listen1Button_Click(object sender, RoutedEventArgs e)
    {
        if (Choice1 != null) ActivateSlot(Choice1.Index, "方案 1");
    }

    private void Listen2Button_Click(object sender, RoutedEventArgs e)
    {
        if (Choice2 != null) ActivateSlot(Choice2.Index, "方案 2");
    }

    private void ListenXButton_Click(object sender, RoutedEventArgs e)
    {
        var x = _xIsRight ? Choice2 : Choice1;
        if (x != null) ActivateSlot(x.Index, "神秘 X");
    }

    private void Guess1Button_Click(object sender, RoutedEventArgs e) => SubmitGuess(guessedRight: false);
    private void Guess2Button_Click(object sender, RoutedEventArgs e) => SubmitGuess(guessedRight: true);

    private void SubmitGuess(bool guessedRight)
    {
        if (Choice1 == null || Choice2 == null || Choice1.Index == Choice2.Index)
        {
            RlaDialog.ShowInfo(this, "提示", "请先选择两个不同的方案槽进行对比。");
            return;
        }
        _answered++;
        if (guessedRight == _xIsRight) _hits++;
        if (_round >= TotalRounds)
        {
            GuessPanel.IsEnabled = false;
            ScoreText.Text = $"已完成 {TotalRounds} 轮 · 命中 {_hits} / {TotalRounds}";
            SummaryCard.Visibility = Visibility.Visible;
            bool significant = _hits >= 5;
            SummaryTitle.Text = significant
                ? $"区分显著：{_hits} / {TotalRounds} 次准确分辨！"
                : $"未达显著区分：{_hits} / {TotalRounds} 次命中";
            SummaryBody.Text = significant
                ? "在等响条件下你能够稳定听出两套方案的真实音色差异，可按偏好放心选用。"
                : "在消除响度差后两套方案听感非常接近，说明之前的偏好可能部分受音量差影响，可任选其一或加大听感差距后再对比。";
            return;
        }
        _round++;
        PrepareRound();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
