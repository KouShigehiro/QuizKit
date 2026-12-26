using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using Microsoft.Win32;
using TikuMaster.App.Helpers;
using TikuMaster.App.Services;
using TikuMaster.App.ViewModels;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Models;
using TikuMaster.Core.Randomization;
using TikuMaster.Core.Selection;

namespace TikuMaster.App.Views;

public partial class ImportPage : UserControl
{
    private const int BatchSize = QuestionBatchSplitter.DefaultBatchSize;
    private const int MultiGroupPreviewHeight = 620;

    private readonly AppServices _services;
    private readonly DispatcherTimer _busyTimer;
    private int _busyTick;
    private ImportResult? _pendingResult;

    // 大型文档按需加载状态：完整题库只保留引用，界面一次仅绑定并渲染当前题组（≤50 题）
    private IReadOnlyList<QuestionBatch> _fullBatches = Array.Empty<QuestionBatch>();
    private IReadOnlyList<QuestionBatch> _drawBatches = Array.Empty<QuestionBatch>();
    private IReadOnlyList<QuestionBatch>? _chipsSource;
    private RandomDrawResult? _drawResult;
    private bool _showRandom;
    private int _groupIndex;
    private List<BatchChipVm> _chips = new();
    private bool _syncPseudoUi;
    private IReadOnlyList<string> _allWarnings = Array.Empty<string>();
    private bool _warningsExpanded;
    private const int CollapsedWarningCount = 4;

    public ImportPage(AppServices services)
    {
        InitializeComponent();
        _services = services;
        _busyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _busyTimer.Tick += (_, _) => TickBusyAnimation();
    }

    private enum ViewState { Input, Busy, Preview }

    private void SetState(ViewState state)
    {
        InputState.Visibility = state == ViewState.Input ? Visibility.Visible : Visibility.Collapsed;
        BusyPanel.Visibility = state == ViewState.Busy ? Visibility.Visible : Visibility.Collapsed;
        PreviewState.Visibility = state == ViewState.Preview ? Visibility.Visible : Visibility.Collapsed;
        if (state == ViewState.Busy)
        {
            _busyTick = 0;
            TickBusyAnimation();
            _busyTimer.Start();
        }
        else
        {
            _busyTimer.Stop();
        }
    }

    private void TickBusyAnimation()
    {
        var opacities = new[] { 1.0, 0.45, 0.2 };
        Dot1.Opacity = opacities[_busyTick % 3];
        Dot2.Opacity = opacities[(_busyTick + 1) % 3];
        Dot3.Opacity = opacities[(_busyTick + 2) % 3];
        _busyTick++;
    }

    private async void ChooseFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 Word 题库文档",
            Filter = "Word 文档 (*.docx)|*.docx|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
            await LoadFileAsync(dialog.FileName);
    }

    /// <summary>解析并预览指定文件，供文件选择、拖拽与示例载入复用。</summary>
    public async Task LoadFileAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        _pendingResult = null;
        ResetPreviewInteraction();
        ErrorPanel.Visibility = Visibility.Collapsed;
        BusyFileText.Text = $"文件：{Path.GetFileName(path)}";
        BusyTitle.Text = "正在解析文档";
        SetState(ViewState.Busy);
        MainScroll.ScrollToVerticalOffset(0);

        try
        {
            var result = await Task.Run(() => _services.Importer.Import(path));
            ShowPreview(result);
        }
        catch (ImportException ex)
        {
            ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            ShowError("解析文档时出现意外错误：" + ex.Message);
        }
    }

    private void ShowError(string message)
    {
        _pendingResult = null;
        ResetPreviewInteraction();
        SetState(ViewState.Input);
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
        MainScroll.ScrollToVerticalOffset(0);
    }

    private void ResetPreviewInteraction()
    {
        _fullBatches = Array.Empty<QuestionBatch>();
        _drawBatches = Array.Empty<QuestionBatch>();
        _chipsSource = null;
        _drawResult = null;
        _showRandom = false;
        _groupIndex = 0;
        _chips = new List<BatchChipVm>();
        BatchChips.ItemsSource = null;
        PreviewList.ItemsSource = null;
        PreviewList.Height = double.NaN;
        ScrollViewer.SetVerticalScrollBarVisibility(PreviewList, ScrollBarVisibility.Disabled);
        DrawCountBox.Text = "10";
        DrawErrorText.Visibility = Visibility.Collapsed;
        RandomNoticeBar.Visibility = Visibility.Collapsed;
        BatchBar.Visibility = Visibility.Collapsed;
        ShowAllButton.Visibility = Visibility.Collapsed;
        DrawButtonText.Text = "随机抽取";
        ResetPseudoRandomUi();
    }

    private void ShowPreview(ImportResult result)
    {
        _pendingResult = result;
        var bank = result.Bank;
        bank.RandomSettings ??= new PseudoRandomSettings();
        SyncPseudoRandomUiFromBank();
        TitleBox.Text = bank.Title;
        StatQuestions.Text = bank.QuestionCount.ToString();
        StatScore.Text = Ui.Score(bank.TotalScore);
        StatTypes.Text = bank.CountByType().Count.ToString();
        ConfirmButtonText.Text = $"确认导入（{bank.QuestionCount} 题）";

        // 自动拆分：仅生成题组索引与引用，不创建任何题目展示控件
        _fullBatches = QuestionBatchSplitter.Split(bank.Questions, BatchSize);
        _drawBatches = Array.Empty<QuestionBatch>();
        _chipsSource = null;
        _drawResult = null;
        _showRandom = false;
        _groupIndex = 0;
        DrawCountBox.Text = "10";
        DrawErrorText.Visibility = Visibility.Collapsed;
        BatchChips.ItemsSource = null;
        _chips = new List<BatchChipVm>();

        _allWarnings = result.Warnings;
        _warningsExpanded = false;
        if (result.Warnings.Count > CollapsedWarningCount)
        {
            WarningsList.ItemsSource = result.Warnings.Take(CollapsedWarningCount).ToList();
            WarningsExpandText.Text = $"展开全部 {result.Warnings.Count} 条提示";
            WarningsExpandButton.Visibility = Visibility.Visible;
        }
        else
        {
            WarningsList.ItemsSource = result.Warnings;
            WarningsExpandButton.Visibility = Visibility.Collapsed;
        }
        WarningsPanel.Visibility = result.Warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        RenderCurrentGroup();
        SetState(ViewState.Preview);
        MainScroll.ScrollToVerticalOffset(0);
    }

    /// <summary>
    /// 按需加载当前题组：只构建并绑定本组（≤50 题）的展示项，
    /// 多题组时启用固定高度虚拟化列表，单题组（普通题量文档）保持原有的整页平铺展示。
    /// </summary>
    private void RenderCurrentGroup()
    {
        if (_pendingResult is null) return;
        var bank = _pendingResult.Bank;
        var groups = _showRandom ? _drawBatches : _fullBatches;

        if (groups.Count == 0)
        {
            PreviewList.ItemsSource = null;
            BatchBar.Visibility = Visibility.Collapsed;
            UpdateModeUi(bank);
            return;
        }

        _groupIndex = Math.Clamp(_groupIndex, 0, groups.Count - 1);
        var group = groups[_groupIndex];
        var settings = bank.RandomSettings ??= new PseudoRandomSettings();
        var showSeedEditor = settings.Enabled && settings.Mode == RandomSeedMode.PerQuestion;

        var items = new List<PreviewItemVm>(group.Count);
        foreach (var q in group.Questions) items.Add(CreatePreviewItem(q, settings, showSeedEditor));
        PreviewList.ItemsSource = items;

        var multi = groups.Count > 1;
        if (multi)
        {
            PreviewList.Height = MultiGroupPreviewHeight;
            ScrollViewer.SetVerticalScrollBarVisibility(PreviewList, ScrollBarVisibility.Auto);
        }
        else
        {
            PreviewList.Height = double.NaN;
            ScrollViewer.SetVerticalScrollBarVisibility(PreviewList, ScrollBarVisibility.Disabled);
        }

        UpdateModeUi(bank);
        UpdateBatchUi(groups, group, multi);
    }

    private static PreviewItemVm CreatePreviewItem(Question q, PseudoRandomSettings settings, bool showSeedEditor)
    {
        var variant = settings.Enabled ? PseudoRandomQuestionGenerator.Generate(q, settings) : null;
        var display = variant?.ToQuestion() ?? q;
        var colors = Ui.TypeColors(display.Type);
        return new PreviewItemVm
        {
            IndexText = q.Number.ToString("00"),
            TypeName = display.Type.ToDisplayName(),
            ScoreText = $"{Ui.Score(display.Score)} 分",
            TypeBg = colors.Bg,
            TypeFg = colors.Fg,
            Stem = display.Stem,
            OptionsText = display.Options.Count > 0 ? string.Join("      ", display.Options.Select(o => $"{o.Label}. {o.Text}")) : string.Empty,
            AnswerText = AnswerFormatter.FormatCorrectAnswer(display),
            KeywordsText = display.Keywords.Count > 0 ? "评分关键词：" + string.Join(" · ", display.Keywords) : string.Empty,
            AnalysisText = string.IsNullOrWhiteSpace(display.Analysis) ? string.Empty : "解析：" + display.Analysis.Replace("\n", " "),
            VariantNote = variant is null ? string.Empty : BuildVariantNote(variant),
            ShowSeedEditor = showSeedEditor,
            SourceQuestion = q,
            SeedText = q.RandomSeed?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
        };
    }

    private static string BuildVariantNote(QuestionVariant variant)
    {
        var seedText = variant.SeedUsed.ToString(CultureInfo.InvariantCulture);
        var seedLabel = variant.Source.RandomSeed.HasValue ? "单题种子" : "种子";
        if (!variant.IsTemplateValid)
            return $"伪随机 · {seedLabel} {seedText} · 模板无效已回退原题";
        var features = new List<string>();
        if (variant.TemplateApplied) features.Add(variant.Variables.Count > 0 ? "参数/内容变式" : "表达式变式");
        if (variant.OptionsShuffled) features.Add("选项乱序");
        if (variant.OptionsPruned)
            features.Add($"多选组合变式（{variant.Source.Options.Count}→{variant.Options.Count} 项）");
        if (variant.TrueFalseVaried) features.Add("判断表述变式");
        if (variant.BlanksVaried) features.Add("填空答案变式");
        if (variant.ShortAnswerVaried) features.Add("简答要点变式");
        var featureText = features.Count > 0 ? string.Join(" + ", features) : "原题无变式";
        return $"伪随机 · {seedLabel} {seedText} · {featureText}";
    }

    private void WarningsExpand_Click(object sender, RoutedEventArgs e)
    {
        _warningsExpanded = !_warningsExpanded;
        if (_warningsExpanded)
        {
            WarningsList.ItemsSource = _allWarnings;
            WarningsExpandText.Text = "收起提示";
        }
        else
        {
            WarningsList.ItemsSource = _allWarnings.Take(CollapsedWarningCount).ToList();
            WarningsExpandText.Text = $"展开全部 {_allWarnings.Count} 条提示";
        }
    }

    // ───────────────────────── 伪随机种子与变式配置 ─────────────────────────

    private void ResetPseudoRandomUi()
    {
        _syncPseudoUi = true;
        PseudoRandomToggle.IsChecked = false;
        GlobalSeedRadio.IsChecked = true;
        GlobalSeedBox.Text = PseudoRandomSettings.DefaultGlobalSeed.ToString(CultureInfo.InvariantCulture);
        PseudoRandomErrorText.Visibility = Visibility.Collapsed;
        UpdatePseudoRandomUi();
        _syncPseudoUi = false;
    }

    private void SyncPseudoRandomUiFromBank()
    {
        if (_pendingResult is null)
        {
            ResetPseudoRandomUi();
            return;
        }
        var settings = _pendingResult.Bank.RandomSettings ??= new PseudoRandomSettings();
        _syncPseudoUi = true;
        PseudoRandomToggle.IsChecked = settings.Enabled;
        GlobalSeedRadio.IsChecked = settings.Mode == RandomSeedMode.Global;
        PerQuestionSeedRadio.IsChecked = settings.Mode == RandomSeedMode.PerQuestion;
        GlobalSeedBox.Text = settings.GlobalSeed.ToString(CultureInfo.InvariantCulture);
        PseudoRandomErrorText.Visibility = Visibility.Collapsed;
        UpdatePseudoRandomUi();
        _syncPseudoUi = false;
    }

    private void UpdatePseudoRandomUi()
    {
        var settings = _pendingResult?.Bank.RandomSettings ?? new PseudoRandomSettings();
        var enabled = settings.Enabled;
        var globalMode = settings.Mode == RandomSeedMode.Global;

        PseudoRandomToggleText.Text = enabled ? "伪随机：已开启" : "伪随机：关闭";
        if (!enabled)
            PseudoRandomSummary.Text = "默认关闭，保持原题内容、参数与选项顺序不变";
        else if (globalMode)
            PseudoRandomSummary.Text = $"已开启 · 全局种子 {settings.GlobalSeed} · 所有题目由主种子按题目自动派生子种子";
        else
            PseudoRandomSummary.Text = "已开启 · 单题独立种子 · 每题按卡片内种子独立生成（留空自动派生）";
        PseudoRandomSummary.ToolTip = PseudoRandomSummary.Text;

        GlobalSeedRow.Visibility = globalMode ? Visibility.Visible : Visibility.Collapsed;
        PerQuestionHint.Visibility = globalMode ? Visibility.Collapsed : Visibility.Visible;
        GlobalSeedBox.IsEnabled = globalMode;
        ApplySeedButton.IsEnabled = globalMode;
    }

    private void ShowPseudoRandomError(string message)
    {
        PseudoRandomErrorText.Text = message;
        PseudoRandomErrorText.Visibility = Visibility.Visible;
    }

    private void PseudoRandomToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncPseudoUi || _pendingResult is null) return;
        var settings = _pendingResult.Bank.RandomSettings ??= new PseudoRandomSettings();
        settings.Enabled = PseudoRandomToggle.IsChecked == true;
        PseudoRandomErrorText.Visibility = Visibility.Collapsed;
        UpdatePseudoRandomUi();
        RenderCurrentGroup();
    }

    private void SeedMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncPseudoUi || _pendingResult is null) return;
        var settings = _pendingResult.Bank.RandomSettings ??= new PseudoRandomSettings();
        settings.Mode = GlobalSeedRadio.IsChecked == true ? RandomSeedMode.Global : RandomSeedMode.PerQuestion;
        PseudoRandomErrorText.Visibility = Visibility.Collapsed;
        UpdatePseudoRandomUi();
        RenderCurrentGroup();
    }

    private void ApplySeed_Click(object sender, RoutedEventArgs e)
    {
        if (_syncPseudoUi) return;
        ApplyGlobalSeed();
    }

    private void GlobalSeedBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _syncPseudoUi) return;
        ApplyGlobalSeed();
        e.Handled = true;
    }

    private void ApplyGlobalSeed()
    {
        if (_pendingResult is null) return;
        var settings = _pendingResult.Bank.RandomSettings ??= new PseudoRandomSettings();
        if (settings.Mode != RandomSeedMode.Global) return;
        var raw = GlobalSeedBox.Text.Trim();
        if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var seed))
        {
            ShowPseudoRandomError("全局种子需为不小于 0 的整数（最多 19 位）。");
            GlobalSeedBox.Focus();
            GlobalSeedBox.SelectAll();
            return;
        }
        PseudoRandomErrorText.Visibility = Visibility.Collapsed;
        if (settings.GlobalSeed == seed)
        {
            if (settings.Enabled) RenderCurrentGroup();
            return;
        }
        settings.GlobalSeed = seed;
        UpdatePseudoRandomUi();
        if (settings.Enabled) RenderCurrentGroup();
    }

    private void SeedBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_syncPseudoUi || _pendingResult is null) return;
        if (sender is TextBox { Tag: PreviewItemVm item } box)
            ApplyQuestionSeed(item, box.Text, focusOnError: false);
    }

    private void SeedBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _syncPseudoUi || _pendingResult is null) return;
        if (sender is TextBox { Tag: PreviewItemVm item } box)
        {
            ApplyQuestionSeed(item, box.Text, focusOnError: true);
            e.Handled = true;
        }
    }

    private void ApplyQuestionSeed(PreviewItemVm item, string raw, bool focusOnError)
    {
        raw = raw.Trim();
        long? parsed = null;
        if (raw.Length > 0)
        {
            if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                ShowPseudoRandomError("单题种子需为不小于 0 的整数，留空表示自动派生。");
                if (focusOnError && Keyboard.FocusedElement is TextBox box)
                {
                    box.Focus();
                    box.SelectAll();
                }
                return;
            }
            parsed = value;
        }
        PseudoRandomErrorText.Visibility = Visibility.Collapsed;
        if (item.SourceQuestion.RandomSeed == parsed) return;
        item.SourceQuestion.RandomSeed = parsed;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_pendingResult is not null) RenderCurrentGroup();
        }), DispatcherPriority.Background);
    }

    private void UpdateModeUi(QuestionBank bank)
    {
        if (_showRandom && _drawResult is not null)
        {
            ShowAllButton.Visibility = Visibility.Visible;
            ShowAllButtonText.Text = _fullBatches.Count > 1 ? "返回全部题组" : "显示全部题目";
            DrawButtonText.Text = "重新抽取";
            RandomNoticeBar.Visibility = Visibility.Visible;
            RandomNoticeText.Text = BuildRandomNoticeText(_drawResult, _drawBatches.Count);
            PreviewHint.Text = $"随机抽题结果 · 共 {_drawResult.Questions.Count} 题 · 来自完整题库 {bank.QuestionCount} 题";
        }
        else
        {
            ShowAllButton.Visibility = Visibility.Collapsed;
            DrawButtonText.Text = "随机抽取";
            RandomNoticeBar.Visibility = Visibility.Collapsed;
            PreviewHint.Text = _fullBatches.Count > 1
                ? $"共 {bank.QuestionCount} 题 · 已拆分为 {_fullBatches.Count} 个题组（每组最多 {BatchSize} 题）"
                : $"共 {bank.QuestionCount} 题 · {bank.TypeSummary()}";
        }
        PreviewHint.ToolTip = PreviewHint.Text;
    }

    private static string BuildRandomNoticeText(RandomDrawResult result, int groupCount)
    {
        if (result.FallbackToFullBank)
        {
            return $"题目总数 {result.TotalAvailable} 题，少于配置的抽题数量 {result.RequestedCount} 题，已自动降级为展示全部题目" +
                   $"（共 {result.Questions.Count} 题{(groupCount > 1 ? $"，按 {groupCount} 个题组浏览" : string.Empty)}）。";
        }
        if (result.RequestedCount == result.TotalAvailable)
        {
            return $"抽题数量 {result.RequestedCount} 题等于题库总数，已随机展示全部题目（无重复）。";
        }
        var groupsText = groupCount > 1 ? $"，分为 {groupCount} 个题组展示" : string.Empty;
        return $"已从完整题库 {result.TotalAvailable} 题中无重复随机抽取 {result.Questions.Count} 题{groupsText}。再次点击“重新抽取”可更换题目。";
    }

    private void UpdateBatchUi(IReadOnlyList<QuestionBatch> groups, QuestionBatch group, bool multi)
    {
        if (!multi)
        {
            BatchBar.Visibility = Visibility.Collapsed;
            return;
        }

        BatchBar.Visibility = Visibility.Visible;
        BatchInfoText.Text = _showRandom
            ? $"抽题结果 第 {_groupIndex + 1} / {groups.Count} 组 · 本组 {group.Count} 题"
            : $"题组 {group.Number} / {groups.Count} · 第 {group.StartPosition}–{group.EndPosition} 题（本组 {group.Count} 题，共 {Ui.Score(group.TotalScore)} 分）";
        BatchPrevButton.IsEnabled = _groupIndex > 0;
        BatchNextButton.IsEnabled = _groupIndex < groups.Count - 1;

        if (!ReferenceEquals(_chipsSource, groups))
        {
            _chipsSource = groups;
            _chips = new List<BatchChipVm>(groups.Count);
            foreach (var g in groups)
            {
                _chips.Add(new BatchChipVm
                {
                    Index = g.Index,
                    Label = _showRandom ? (g.Index + 1).ToString() : $"{g.StartPosition}–{g.EndPosition}",
                    ToolTip = _showRandom
                        ? $"抽题结果第 {g.Number} 组（{g.Count} 题）"
                        : $"第 {g.Number} 题组（第 {g.StartPosition}–{g.EndPosition} 题，共 {g.Count} 题）"
                });
            }
            BatchChips.ItemsSource = _chips;
            BatchChipScroll.ScrollToLeftEnd();
        }

        foreach (var chip in _chips) chip.IsSelected = chip.Index == _groupIndex;
    }

    // ───────────────────────── 题组切换与随机抽题 ─────────────────────────

    private void GoToGroup(int index)
    {
        var groups = _showRandom ? _drawBatches : _fullBatches;
        if (index < 0 || index >= groups.Count || index == _groupIndex) return;
        _groupIndex = index;
        RenderCurrentGroup();
    }

    private void BatchPrev_Click(object sender, RoutedEventArgs e) => GoToGroup(_groupIndex - 1);

    private void BatchNext_Click(object sender, RoutedEventArgs e) => GoToGroup(_groupIndex + 1);

    private void BatchChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BatchChipVm chip })
            GoToGroup(chip.Index);
    }

    private void DrawCountBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !e.Text.All(char.IsDigit);
    }

    private void DrawQuestions_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingResult is null) return;
        var raw = DrawCountBox.Text.Trim();
        if (!int.TryParse(raw, out var count) || count <= 0)
        {
            DrawErrorText.Text = "请输入大于 0 的整数作为抽题数量。";
            DrawErrorText.Visibility = Visibility.Visible;
            DrawCountBox.Focus();
            DrawCountBox.SelectAll();
            return;
        }

        DrawErrorText.Visibility = Visibility.Collapsed;
        var bank = _pendingResult.Bank;
        _drawResult = QuestionRandomPicker.Pick(bank.Questions, count);
        _drawBatches = QuestionBatchSplitter.Split(_drawResult.Questions, BatchSize);
        _showRandom = true;
        _groupIndex = 0;
        _chipsSource = null;
        RenderCurrentGroup();
        PreviewToolbar.BringIntoView();
    }

    private void ShowAllQuestions_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingResult is null) return;
        _showRandom = false;
        _drawResult = null;
        _drawBatches = Array.Empty<QuestionBatch>();
        _groupIndex = 0;
        _chipsSource = null;
        DrawErrorText.Visibility = Visibility.Collapsed;
        RenderCurrentGroup();
        PreviewToolbar.BringIntoView();
    }

    private void Reselect_Click(object sender, RoutedEventArgs e)
    {
        _pendingResult = null;
        ResetPreviewInteraction();
        ErrorPanel.Visibility = Visibility.Collapsed;
        SetState(ViewState.Input);
        MainScroll.ScrollToVerticalOffset(0);
    }

    private void ConfirmImport_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingResult is null) return;
        var bank = _pendingResult.Bank;
        var title = TitleBox.Text.Trim();
        bank.Title = title.Length == 0 ? "未命名题库" : title;
        _services.Store.AddBank(bank);
        _pendingResult = null;
        ResetPreviewInteraction();
        var count = bank.QuestionCount;
        var bankTitle = bank.Title;
        _services.Host.ShowToast($"已成功导入《{bankTitle}》，共 {count} 题");
        _services.Host.Navigate("library");
    }

    private void DismissError_Click(object sender, RoutedEventArgs e)
    {
        ErrorPanel.Visibility = Visibility.Collapsed;
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        var file = files[0];
        if (Directory.Exists(file))
        {
            ShowError("请拖入一个 .docx 文件，而不是文件夹。");
            return;
        }
        if (BusyPanel.Visibility == Visibility.Visible) return;
        await LoadFileAsync(file);
    }
}
