using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EarLab.App.Controls;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Views;

public partial class OpraView : UserControl
{
    private readonly EarLabSession _session;
    private OpraDatabase? _db;
    private List<OpraProduct> _all = new();
    private List<OpraProduct> _filtered = new();
    private OpraProduct? _selectedProduct;
    private OpraPreset? _selectedPreset;
    private List<OpraTransferCandidate> _candidates = new();
    private bool _loading, _loaded;
    private bool _syncingTransfer;

    /// <summary>成功把 OPRA 预置或迁移 EQ 写入会话后触发；宿主决定回到哪一页。</summary>
    public event Action<string>? EqLoaded;

    private sealed record SubtypeChoice(string Value, string Label);
    private sealed record TransferChoice(OpraTransferCandidate Candidate) { public string Label => $"{Candidate.Product.DisplayName} · {Candidate.Presets.Count} 条预置"; }
    private static readonly SubtypeChoice[] SubtypeChoices =
    {
        new("in_ear", "入耳式（推荐）"), new("all", "全部类型"), new("over_the_ear", "头戴式"), new("earbuds", "平头/半入耳"), new("on_ear", "压耳式")
    };

    public OpraView(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        SubtypeCombo.ItemsSource = SubtypeChoices; SubtypeCombo.SelectedIndex = 1; // 默认全部类型，搜索 HD 650 等头戴型号不会被入耳筛选隐藏
        Loaded += OnLoaded;
        SetDetailControlsEnabled(false);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        await LoadOpraAsync();
    }

    public void OnActivated() { if (_loaded) return; _ = LoadOpraAsync(); }

    private void SetDetailControlsEnabled(bool enabled)
    {
        LoadPresetButton.IsEnabled = enabled; AProductCombo.IsEnabled = enabled; APresetCombo.IsEnabled = enabled; TransferButton.IsEnabled = enabled;
    }

    private async Task LoadOpraAsync()
    {
        if (_loading || _loaded) return; _loading = true;
        SetDetailControlsEnabled(false); StatsText.Text = "正在加载 OPRA 快照（约 19,500 条）…"; OpraStatusText.Text = "首次加载需要约 1 秒；数据来自本地内置快照，不联网也可用。";
        try
        {
            _db = await _session.EnsureOpraAsync();
            _all = _db.Products; _loaded = true; _loading = false;
            StatsText.Text = $"OPRA · {_db.ProductCount:N0} 个耳机 · {_db.EqCount:N0} 条预置";
            OpraStatusText.Text = "已加载内置 OPRA 快照。参考组由软件按作者/测量来源/目标详情/类型自动归并；未逐组人工审计，迁移结果只作实验性近似。";
            ApplyFilter();
        }
        catch (Exception ex)
        {
            _loading = false; StatsText.Text = "OPRA 未加载"; OpraStatusText.Text = "加载失败：" + ex.Message; OpraStatusText.Foreground = (Brush)FindResource("RedBrush");
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void SubtypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (_db == null || _loading) return;
        string subtype = (SubtypeCombo.SelectedItem as SubtypeChoice)?.Value ?? "in_ear";
        var tokens = (SearchBox.Text ?? "").ToLowerInvariant().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        string? keepId = _selectedProduct?.Id;
        _filtered = _all.Where(p =>
        {
            if (subtype != "all" && p.Subtype != subtype) return false;
            foreach (var t in tokens)
                if (!p.DisplayName.Contains(t, StringComparison.OrdinalIgnoreCase) && !p.Id.Contains(t, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }).ToList();
        FilterCountText.Text = $"{_filtered.Count:N0} / {_all.Count:N0} 个耳机有显示";
        ProductList.ItemsSource = _filtered;
        if (_filtered.Count == 0) { _selectedProduct = null; _selectedPreset = null; PresetList.ItemsSource = null; SelectedProductText.Text = "没有匹配的耳机"; UpdateDetails(); return; }
        var keep = keepId == null ? null : _filtered.FirstOrDefault(p => p.Id == keepId);
        ProductList.SelectedItem = keep ?? _filtered[0];
        if (keep != null) SelectProduct(keep);
    }

    private void ProductList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProductList.SelectedItem is OpraProduct p) SelectProduct(p);
        else { _selectedProduct = null; _selectedPreset = null; PresetList.ItemsSource = null; SelectedProductText.Text = "先选一个耳机"; UpdateDetails(); }
    }

    private void SelectProduct(OpraProduct p)
    {
        _selectedProduct = p; SelectedProductText.Text = p.DisplayName + $" · {p.SubtypeLabel}";
        _selectedPreset = null; PresetList.ItemsSource = null; PresetList.ItemsSource = p.Presets;
        if (p.Presets.Count > 0) PresetList.SelectedIndex = 0; else UpdateDetails();
    }

    private void PresetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedPreset = PresetList.SelectedItem as OpraPreset;
        UpdateDetails();
    }

    private void UpdateDetails()
    {
        var product = _selectedProduct; var preset = _selectedPreset;
        if (product == null) { DetailTitle.Text = "选择一条预置"; DetailMeta.Text = ""; DetailGroup.Text = ""; DetailBands.Text = ""; PresetChart.SetData(Array.Empty<ChartSeries>()); LoadPresetButton.IsEnabled = false; UpdateTransferCandidates(); return; }
        if (preset == null)
        {
            DetailTitle.Text = product.DisplayName; DetailMeta.Text = "该产品在 OPRA 快照中没有可载入的预置。"; DetailGroup.Text = ""; DetailBands.Text = ""; PresetChart.SetData(Array.Empty<ChartSeries>()); LoadPresetButton.IsEnabled = false; LoadedHintText.Text = ""; UpdateTransferCandidates(); return;
        }
        DetailTitle.Text = $"{product.DisplayName} · {preset.Author}";
        DetailMeta.Text = $"来源/详情：{preset.Details} · {preset.Bands.Count} 段" + (preset.UnsupportedBandCount > 0 ? $" · 未识别 {preset.UnsupportedBandCount} 个 band" : "") + $" · 预置总增益 {preset.GainDb:0.0} dB";
        DetailGroup.Text = $"参考组：{preset.ReferenceGroupLabel}（自动归并 · 未完成人工审计）";
        if (preset.Bands.Count == 0) DetailBands.Text = "这一条没有可用的 EQ 频段。";
        else DetailBands.Text = string.Join("\n", preset.Bands.Select((b, i) => $"{i + 1,2}. {EqBand.TypeLabel(b.Type),-8} {b.Frequency,6:0.#} Hz   {b.GainDb:+0.0;-0.0;0.0} dB   Q {b.Q:0.00}"));
        var effect = EqMath.EffectCurve(preset.Bands, 48000, 480);
        var norm = FrequencyCurve.NormalizeAt(effect);
        PresetChart.YMinDb = -24; PresetChart.YMaxDb = 18;
        PresetChart.SetData(new[] { new ChartSeries { Label = "OPRA 预置 EQ 效果（非原始频响）", Points = norm, Color = Color.FromRgb(185, 156, 255), Thickness = 2.2 } });
        LoadPresetButton.IsEnabled = preset.Bands.Count > 0 && !_loading; LoadedHintText.Text = "载入后可继续手改；与你的耳机实测无关。";
        UpdateTransferCandidates();
    }

    private void UpdateTransferCandidates()
    {
        _syncingTransfer = true;
        try
        {
            AProductCombo.ItemsSource = null; APresetCombo.ItemsSource = null; TransferButton.IsEnabled = false; TransferStatus.Text = ""; _candidates = new();
            var product = _selectedProduct; var preset = _selectedPreset;
            if (product == null || preset == null) { TransferIntro.Text = "选一条入耳式 B 的预置。若“我的耳机 A”在同参考组有预置，可用 E_A − E_B 近似 A→B 的音色差；目标曲线自动抵消，无需原始测量数据。"; return; }
            if (product.Subtype != "in_ear") { TransferIntro.Text = "首版只对入耳式开放音色迁移；该产品仍可正常载入 OPRA 预置试听。"; return; }
            if (_db == null) return;
            _candidates = _db.FindTransferCandidates(preset, product);
            if (_candidates.Count == 0)
            {
                TransferIntro.Text = $"参考组「{preset.ReferenceGroupLabel}」中暂无其他入耳式机型的兼容预置，无法用同组差分。可换 B 的其他预置，或直接载入原预置使用。"; return;
            }
            var items = _candidates.Select(c => new TransferChoice(c)).ToList();
            AProductCombo.ItemsSource = items; AProductCombo.IsEnabled = true;
            AProductCombo.SelectedIndex = 0;
            TransferIntro.Text = $"同一参考组「{preset.ReferenceGroupLabel}」内有 {_candidates.Count} 款“我的耳机 A”可选。差分结果由 OPRA 预置反推，仅是近似音色，不是实测原始频响。";
        }
        finally { _syncingTransfer = false; }
        AProductCombo_SelectionChanged(AProductCombo, null!);
    }

    private void AProductCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTransfer) return;
        APresetCombo.ItemsSource = null; APresetCombo.IsEnabled = false; TransferButton.IsEnabled = false; TransferStatus.Text = "";
        if (AProductCombo.SelectedItem is not TransferChoice choice) return;
        APresetCombo.ItemsSource = choice.Candidate.Presets; APresetCombo.IsEnabled = true; APresetCombo.SelectedIndex = 0;
    }

    private void APresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTransfer) return;
        TransferButton.IsEnabled = APresetCombo.SelectedItem is OpraPreset && _selectedPreset != null && _selectedPreset.Bands.Count > 0;
    }

    private void LoadPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProduct == null || _selectedPreset == null || _selectedPreset.Bands.Count == 0) return;
        var p = _selectedPreset; var product = _selectedProduct;
        var bands = p.Bands.Select(b => b.Clone()).ToList();
        double pre = p.GainDb <= 0 ? p.GainDb : EqMath.ComputeSafePreampDb(bands, 48000);
        string source = $"OPRA 预置：{product.DisplayName} · {p.Author} · {p.Details}";
        _session.SetEq(bands, pre, source, false, true);
        _session.StatusMessage = $"已载入 OPRA 预置：{product.DisplayName} · {p.Author}（{p.Details}）";
        if (EqLoaded != null) EqLoaded(source); else (Window.GetWindow(this) as MainWindow)?.ShowPage("tune");
    }

    private async void TransferButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProduct == null || _selectedPreset == null) return;
        if (AProductCombo.SelectedItem is not TransferChoice choice || APresetCombo.SelectedItem is not OpraPreset presetA) return;
        TransferButton.IsEnabled = false; TransferStatus.Foreground = (Brush)FindResource("TextSecondary"); TransferStatus.Text = "正在计算 E_A − E_B 并拟合参数 EQ…";
        try
        {
            var productA = choice.Candidate.Product; var productB = _selectedProduct; var presetB = _selectedPreset;
            int maxBands = _session.Settings.FitBands >= 20 ? 20 : 10;
            var res = await Task.Run(() => ToneTransfer.CreateTransfer(presetA, productA, presetB, productB, maxBands, 48000));
            string source = $"OPRA 迁移：{productA.DisplayName} → {productB.DisplayName}（近似，非实测）";
            _session.SetEq(res.Fit.Bands, res.Fit.PreampDb, source, false, true);
            _session.StatusMessage = res.Summary;
            TransferStatus.Foreground = (Brush)FindResource("GreenBrush"); TransferStatus.Text = res.Summary;
            if (EqLoaded != null) EqLoaded(source); else (Window.GetWindow(this) as MainWindow)?.ShowPage("tune");
        }
        catch (Exception ex)
        {
            TransferStatus.Foreground = (Brush)FindResource("RedBrush"); TransferStatus.Text = "迁移失败：" + ex.Message;
        }
        finally { TransferButton.IsEnabled = APresetCombo.SelectedItem is OpraPreset && AProductCombo.SelectedItem != null && _selectedPreset != null; }
    }
}
