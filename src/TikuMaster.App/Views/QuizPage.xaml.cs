using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TikuMaster.App.Helpers;
using TikuMaster.App.Services;
using TikuMaster.App.ViewModels;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Models;
using TikuMaster.Core.Randomization;
using TikuMaster.Core.Selection;

namespace TikuMaster.App.Views;

public partial class QuizPage : UserControl, ILeavingAware, IKeyHandler
{
    private const int NavGroupSize = QuestionBatchSplitter.DefaultBatchSize;

    private readonly AppServices _services;
    private readonly QuizPageVm _vm = new();
    private readonly DispatcherTimer _tickTimer;
    private readonly DispatcherTimer _saveDebounce;

    private QuestionBank _bank = null!;
    private QuizSession _session = null!;
    private bool _ready;
    private bool _finished;
    private bool _suppress;
    private bool _resumed;
    private bool _resumeToastShown;
    private int _currentIndex;
    private int _navGroupStart = -1;
    private int _answeredCount;
    private readonly Dictionary<string, Question> _displayCache = new();
    private double _accumulatedSeconds;
    private DateTime _runningSince = DateTime.UtcNow;
    private int _tickCount;

    public QuizPage(AppServices services, string bankId)
    {
        InitializeComponent();
        _services = services;
        DataContext = _vm;

        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tickTimer.Tick += TickTimer_Tick;
        _saveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _saveDebounce.Tick += (_, _) =>
        {
            _saveDebounce.Stop();
            SaveNow();
        };

        Loaded += OnLoaded;

        var bank = services.Store.GetBank(bankId);
        if (bank is null || bank.Questions.Count == 0)
        {
            Loaded += (_, _) =>
            {
                _services.Host.ShowToast("题库不存在或已被删除", true);
                _services.Host.Navigate("library");
            };
            return;
        }

        _bank = bank;
        _bank.RandomSettings ??= new PseudoRandomSettings();
        _vm.BankTitle = bank.Title;
        UpdatePseudoRandomBadge();

        var existing = services.Store.GetActiveSession(bankId);
        if (existing is not null)
        {
            _session = existing;
            _resumed = true;
        }
        else
        {
            _session = new QuizSession { BankId = bankId, StartedAtUtc = DateTime.UtcNow, CurrentIndex = 0 };
            services.Store.SaveSession(_session);
        }

        _session.Answers ??= new Dictionary<string, List<string>>();
        _session.Marked ??= new HashSet<string>();
        _accumulatedSeconds = Math.Max(0, _session.AccumulatedSeconds);
        _runningSince = DateTime.UtcNow;
        _currentIndex = Math.Clamp(_session.CurrentIndex, 0, bank.Questions.Count - 1);
        _answeredCount = bank.Questions.Count(IsAnswered);
        _ready = true;

        LoadQuestion(_currentIndex);
        UpdateTimerText();
        _tickTimer.Start();
    }

    // ───────────────────────── 会话生命周期 ─────────────────────────

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        UpdateTimerText();
        if (_resumed && !_resumeToastShown)
        {
            _resumeToastShown = true;
            _services.Host.ShowToast("已恢复上次答题进度，继续加油");
        }
    }

    public void OnLeaving()
    {
        SaveNow();
        _tickTimer.Stop();
        _saveDebounce.Stop();
    }

    public bool HandlePreviewKey(KeyEventArgs e)
    {
        if (!_ready || _finished) return false;
        if (Keyboard.FocusedElement is TextBox) return false;
        if (e.Key == Key.Left && _currentIndex > 0)
        {
            GoTo(_currentIndex - 1);
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.Right && _currentIndex < _bank.Questions.Count - 1)
        {
            GoTo(_currentIndex + 1);
            e.Handled = true;
            return true;
        }
        return false;
    }

    private double ElapsedSeconds() => _accumulatedSeconds + Math.Max(0, (DateTime.UtcNow - _runningSince).TotalSeconds);

    private void TickTimer_Tick(object? sender, EventArgs e)
    {
        if (!_ready) return;
        UpdateTimerText();
        _tickCount++;
        if (_tickCount % 15 == 0 && !_finished) SaveNow();
    }

    private void UpdateTimerText()
    {
        _vm.TimerText = Ui.Clock(ElapsedSeconds());
    }

    /// <summary>累加有效答题时间并原子写入本地存储，供断点续答使用。</summary>
    private void SaveNow()
    {
        if (!_ready || _finished) return;
        var now = DateTime.UtcNow;
        _accumulatedSeconds += Math.Max(0, (now - _runningSince).TotalSeconds);
        _runningSince = now;
        _session.AccumulatedSeconds = _accumulatedSeconds;
        _session.CurrentIndex = _currentIndex;
        _services.Store.SaveSession(_session);
    }

    private void ScheduleSave()
    {
        if (!_ready || _finished) return;
        _saveDebounce.Stop();
        _saveDebounce.Start();
    }

    private bool IsAnswered(Question q)
    {
        return _session.Answers.TryGetValue(q.Id, out var values) && AnswerEvaluator.IsAnswered(q, values);
    }

    /// <summary>按题增量维护已答计数，避免大型题库在每次输入时全量遍历统计。</summary>
    private void TrackAnsweredChange(bool wasAnswered, Question q)
    {
        var nowAnswered = IsAnswered(q);
        if (wasAnswered == nowAnswered) return;
        _answeredCount += nowAnswered ? 1 : -1;
    }

    // ───────────────────────── 题目加载与渲染 ─────────────────────────

    private void UpdatePseudoRandomBadge()
    {
        if (_bank.RandomSettings.Enabled)
        {
            PseudoRandomBadge.Visibility = Visibility.Visible;
            PseudoRandomBadgeText.Text = _bank.RandomSettings.Mode == RandomSeedMode.Global
                ? $"伪随机 · 全局种子 {_bank.RandomSettings.GlobalSeed}"
                : "伪随机 · 单题独立种子";
        }
        else
        {
            PseudoRandomBadge.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>按需生成当前题的伪随机变式（默认关闭时直接返回原题，不产生额外开销）。</summary>
    private Question GetDisplayQuestion(Question source)
    {
        var settings = _bank.RandomSettings;
        if (settings is null || !settings.Enabled) return source;
        if (_displayCache.TryGetValue(source.Id, out var cached)) return cached;
        var generated = PseudoRandomQuestionGenerator.Generate(source, settings).ToQuestion();
        _displayCache[source.Id] = generated;
        return generated;
    }

    private void LoadQuestion(int index)
    {
        _suppress = true;
        _currentIndex = Math.Clamp(index, 0, _bank.Questions.Count - 1);
        _session.CurrentIndex = _currentIndex;
        var q = GetDisplayQuestion(_bank.Questions[_currentIndex]);
        _session.Answers.TryGetValue(q.Id, out var saved);
        saved ??= new List<string>();
        var colors = Ui.TypeColors(q.Type);

        var vm = new CurrentQuestionVm
        {
            TypeName = q.Type.ToDisplayName(),
            NumberLabel = $"第 {_currentIndex + 1} 题",
            ScoreLabel = $"{Ui.Score(q.Score)} 分",
            TypeBg = colors.Bg,
            TypeFg = colors.Fg,
            Stem = q.Stem,
            IsMultiple = q.Type == QuestionType.MultipleChoice,
            IsSingleLike = q.Type is QuestionType.SingleChoice or QuestionType.TrueFalse && q.Options.Count >= 2,
            IsFill = q.Type == QuestionType.FillBlank,
            IsShort = q.Type == QuestionType.ShortAnswer,
            ShortHint = $"本题 {Ui.Score(q.Score)} 分 · 按关键词匹配判分，写出关键要点即可得分",
            ShortAnswerText = q.Type == QuestionType.ShortAnswer ? (saved.FirstOrDefault() ?? string.Empty) : string.Empty
        };

        if (q.Type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse)
        {
            var selected = saved.Count > 0 ? AnswerFormatter.LettersOnly(saved[0]) : string.Empty;
            foreach (var opt in q.Options)
            {
                var optionVm = new QuizOptionVm
                {
                    Label = opt.Label,
                    Text = opt.Text,
                    IsMulti = q.Type == QuestionType.MultipleChoice,
                    IsSelected = selected.Contains(opt.Label.ToUpperInvariant())
                };
                optionVm.OnSelectionChanged = OnChoiceChanged;
                vm.Options.Add(optionVm);
            }
        }

        if (q.Type == QuestionType.FillBlank)
        {
            for (var i = 0; i < q.Blanks.Count; i++)
            {
                var blank = new BlankInputVm
                {
                    Label = q.Blanks.Count > 1 ? $"第 {i + 1} 空" : "答案",
                    Text = i < saved.Count ? saved[i] : string.Empty
                };
                blank.OnChanged = OnBlankChanged;
                vm.Blanks.Add(blank);
            }
        }

        _vm.Current = vm;
        ShortAnswerBox.Text = vm.ShortAnswerText;
        _suppress = false;

        UpdateShortState();
        UpdateMarkButton();
        UpdateNavItems();
        UpdateHeader();
        QuestionScroll.ScrollToVerticalOffset(0);
    }

    private void UpdateShortState()
    {
        var isShort = _ready && _vm.Current.IsShort;
        var isEmpty = ShortAnswerBox.Text.Length == 0;
        ShortPlaceholder.Visibility = isShort && isEmpty ? Visibility.Visible : Visibility.Collapsed;
        ShortCountText.Text = $"{ShortAnswerBox.Text.Length} 字";
    }

    // ───────────────────────── 作答事件 ─────────────────────────

    private void OnChoiceChanged()
    {
        if (_suppress || !_ready || _finished) return;
        var q = _bank.Questions[_currentIndex];
        var wasAnswered = IsAnswered(q);
        var letters = new string(_vm.Current.Options.Where(o => o.IsSelected).Select(o => o.Label[0]).OrderBy(c => c).ToArray());
        if (letters.Length == 0)
            _session.Answers.Remove(q.Id);
        else
            _session.Answers[q.Id] = new List<string> { letters };
        TrackAnsweredChange(wasAnswered, q);

        SaveNow();
        UpdateNavItems();
        UpdateHeader();
    }

    private void OnBlankChanged()
    {
        if (_suppress || !_ready || _finished) return;
        var q = _bank.Questions[_currentIndex];
        var wasAnswered = IsAnswered(q);
        var values = _vm.Current.Blanks.Select(b => b.Text).ToList();
        if (values.All(string.IsNullOrWhiteSpace))
            _session.Answers.Remove(q.Id);
        else
            _session.Answers[q.Id] = values;
        TrackAnsweredChange(wasAnswered, q);

        ScheduleSave();
        UpdateNavItems();
        UpdateHeader();
    }

    private void ShortAnswer_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppress || !_ready || _finished) return;
        if (!_vm.Current.IsShort) return;

        var q = _bank.Questions[_currentIndex];
        var wasAnswered = IsAnswered(q);
        var text = ShortAnswerBox.Text;
        if (string.IsNullOrWhiteSpace(text))
            _session.Answers.Remove(q.Id);
        else
            _session.Answers[q.Id] = new List<string> { text };
        TrackAnsweredChange(wasAnswered, q);

        UpdateShortState();
        ScheduleSave();
        UpdateNavItems();
        UpdateHeader();
    }

    private void Mark_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _finished) return;
        var q = _bank.Questions[_currentIndex];
        if (!_session.Marked.Add(q.Id)) _session.Marked.Remove(q.Id);
        SaveNow();
        UpdateMarkButton();
        UpdateNavItems();
    }

    // ───────────────────────── 导航与状态刷新 ─────────────────────────

    private void GoTo(int index)
    {
        if (!_ready || _finished) return;
        if (index < 0 || index >= _bank.Questions.Count || index == _currentIndex) return;
        SaveNow();
        LoadQuestion(index);
        SaveNow();
    }

    private void Prev_Click(object sender, RoutedEventArgs e)
    {
        if (_currentIndex > 0) GoTo(_currentIndex - 1);
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _finished) return;
        if (_currentIndex >= _bank.Questions.Count - 1)
            await SubmitAsync();
        else
            GoTo(_currentIndex + 1);
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QuizNavItemVm item })
            GoTo(item.Index);
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        SaveNow();
        _services.Host.ShowToast("答题进度已保存，可随时继续");
        _services.Host.Navigate("library");
    }

    private void UpdateHeader()
    {
        var total = _bank.Questions.Count;
        var answered = Math.Clamp(_answeredCount, 0, total);
        _vm.ProgressFractionText = $"第 {_currentIndex + 1} / {total} 题";
        _vm.AnsweredText = $"已答 {answered} 题 · 未答 {total - answered} 题";
        _vm.ProgressPercent = total > 0 ? answered * 100.0 / total : 0;
        PrevButton.IsEnabled = _currentIndex > 0;
        _vm.NextButtonText = _currentIndex >= total - 1 ? "提交答卷" : "下一题";
    }

    private void UpdateMarkButton()
    {
        var q = _bank.Questions[_currentIndex];
        var marked = _session.Marked.Contains(q.Id);
        MarkButtonText.Text = marked ? "已标记" : "标记本题";
        MarkButton.Foreground = marked ? Ui.Brush("#B45309") : Ui.Brush("#3A4150");
        MarkButton.Background = marked ? Ui.Brush("#FEF3E2") : Ui.Brush("#FFFFFF");
        MarkButton.BorderBrush = marked ? Ui.Brush("#F3D2A4") : Ui.Brush("#E8E4DC");
    }

    private void NavGroupPrev_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _finished) return;
        var groupStart = (_currentIndex / NavGroupSize) * NavGroupSize;
        if (groupStart <= 0) return;
        GoTo(Math.Max(0, groupStart - NavGroupSize));
    }

    private void NavGroupNext_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _finished) return;
        var groupEnd = Math.Min(_bank.Questions.Count, (_currentIndex / NavGroupSize + 1) * NavGroupSize);
        if (groupEnd >= _bank.Questions.Count) return;
        GoTo(groupEnd);
    }

    /// <summary>
    /// 题号导航按需加载：一次仅创建并刷新当前题组（最多 50 题）的题号，
    /// 大型题库通过“上组 / 下组”切换，避免一次性生成数千个按钮导致卡顿。
    /// </summary>
    private void UpdateNavItems()
    {
        var total = _bank.Questions.Count;
        var groupStart = (_currentIndex / NavGroupSize) * NavGroupSize;
        var groupEnd = Math.Min(total, groupStart + NavGroupSize);
        var groupCount = groupEnd - groupStart;

        if (_navGroupStart != groupStart || _vm.NavItems.Count != groupCount)
        {
            _navGroupStart = groupStart;
            _vm.NavItems.Clear();
            for (var i = groupStart; i < groupEnd; i++)
                _vm.NavItems.Add(new QuizNavItemVm { Index = i });
        }

        for (var i = groupStart; i < groupEnd; i++)
        {
            var q = _bank.Questions[i];
            var item = _vm.NavItems[i - groupStart];
            var answered = IsAnswered(q);
            var marked = _session.Marked.Contains(q.Id);
            var current = i == _currentIndex;

            if (current)
            {
                item.Background = Ui.Brush("#4F46E5");
                item.Foreground = Ui.Brush("#FFFFFF");
                item.BorderBrush = Ui.Brush(marked ? "#F59E0B" : "#4F46E5");
                item.MarkDotVisibility = marked ? Visibility.Visible : Visibility.Collapsed;
                item.MarkDotBrush = Ui.Brush("#FDE68A");
            }
            else if (answered)
            {
                item.Background = Ui.Brush("#EEF0FF");
                item.Foreground = Ui.Brush("#4338CA");
                item.BorderBrush = Ui.Brush(marked ? "#F59E0B" : "#D9DBFF");
                item.MarkDotVisibility = marked ? Visibility.Visible : Visibility.Collapsed;
                item.MarkDotBrush = Ui.Brush("#F59E0B");
            }
            else
            {
                item.Background = Ui.Brush("#F7F5F1");
                item.Foreground = Ui.Brush("#7B8291");
                item.BorderBrush = Ui.Brush(marked ? "#F59E0B" : "#ECE9E3");
                item.MarkDotVisibility = marked ? Visibility.Visible : Visibility.Collapsed;
                item.MarkDotBrush = Ui.Brush("#F59E0B");
            }

            var status = current ? "当前题" : answered ? "已作答" : "未作答";
            item.ToolTip = $"第 {i + 1} 题 · {status}{(marked ? " · 已标记" : string.Empty)}";
        }

        var grouped = total > NavGroupSize;
        NavGroupBar.Visibility = grouped ? Visibility.Visible : Visibility.Collapsed;
        if (grouped)
        {
            NavGroupInfoText.Text = $"第 {groupStart + 1}–{groupEnd} 题 / 共 {total} 题";
            NavGroupPrevButton.IsEnabled = groupStart > 0;
            NavGroupNextButton.IsEnabled = groupEnd < total;
        }
    }

    // ───────────────────────── 交卷 ─────────────────────────

    private async void Submit_Click(object sender, RoutedEventArgs e)
    {
        await SubmitAsync();
    }

    private async Task SubmitAsync()
    {
        if (!_ready || _finished) return;
        SaveNow();
        _answeredCount = _bank.Questions.Count(IsAnswered);
        var unanswered = _bank.Questions.Count - _answeredCount;
        bool confirmed;
        if (unanswered > 0)
        {
            confirmed = await _services.Host.ConfirmAsync(
                "还有题目未完成",
                $"还有 {unanswered} 道题未作答，确定现在交卷吗？\n\n未作答的题目将按 0 分计入成绩，交卷后会自动判分并生成成绩报告。",
                "仍然交卷", "继续答题");
        }
        else
        {
            confirmed = await _services.Host.ConfirmAsync(
                "提交答卷",
                "你已完成全部题目，确定提交并自动判分吗？",
                "提交并查看报告", "再检查一下");
        }
        if (!confirmed || _finished) return;

        _finished = true;
        _tickTimer.Stop();
        _saveDebounce.Stop();

        var report = await _services.AiGrader.GradeReportAsync(_bank, _session, DateTime.UtcNow);
        _services.Store.AddReport(report);
        _services.Host.Navigate("report", new ReportNavigation(report, false));
        _ = NotifyGradingResultSafeAsync(report);
    }

    /// <summary>判题结果通知异步发送，失败不影响本地成绩报告查看。</summary>
    private async Task NotifyGradingResultSafeAsync(AttemptReport report)
    {
        try
        {
            await _services.Notifications.NotifyGradingResultAsync(report);
        }
        catch
        {
            // 通知投递异常已在投递记录中体现，不打断用户查看报告
        }
    }
}

/// <summary>根据选项所属题型选择单选卡片或复选卡片模板，避免两种控件同时绑定同一选项集合。</summary>
public sealed class QuizOptionTemplateSelector : DataTemplateSelector
{
    public DataTemplate? SingleTemplate { get; set; }
    public DataTemplate? MultiTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        return item is QuizOptionVm { IsMulti: true } ? MultiTemplate : SingleTemplate;
    }
}
