using System.Windows;
using System.Windows.Controls;
using TikuMaster.App.Helpers;
using TikuMaster.App.Services;
using TikuMaster.App.ViewModels;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Models;

namespace TikuMaster.App.Views;

public partial class ReportPage : UserControl
{
    private readonly AppServices _services;
    private readonly ReportNavigation _navigation;
    private readonly AttemptReport _report;
    private readonly ReportPageVm _vm;
    private bool _loaded;

    public ReportPage(AppServices services, ReportNavigation navigation)
    {
        InitializeComponent();
        _services = services;
        _navigation = navigation;
        _report = navigation.Report;
        _vm = BuildVm(_report);
        DataContext = _vm;

        BackButtonText.Text = navigation.FromHistory ? "返回答题记录" : "返回题库";
        var bank = services.Store.GetBank(_report.BankId);
        RetryButton.Visibility = bank is not null ? Visibility.Visible : Visibility.Collapsed;

        WrongFilterRadio.Content = $"错题与部分得分（{_vm.WrongCards.Count}）";
        AllFilterRadio.Content = $"全部题目（{_vm.AllCards.Count}）";

        _loaded = true;
        WrongFilterRadio.IsChecked = true;
        ApplyFilter(false);
    }

    private static ReportPageVm BuildVm(AttemptReport report)
    {
        var grade = GradingService.GetGrade(report.ScoreRate);
        var (gradeBg, gradeFg, headline) = grade.Label switch
        {
            "优秀" => ("#E6F7F0", "#087A54", "太棒了，这份掌握度很出色"),
            "良好" => ("#EEF0FF", "#4338CA", "表现不错，离优秀只差一点"),
            "合格" => ("#FEF3E2", "#B45309", "基础已具备，复盘错题就能进阶"),
            _ => ("#FDECEE", "#B91C1C", "别气馁，认真复盘后再来一次")
        };

        var partial = report.PartialCount;
        var wrongOnly = Math.Max(0, report.WrongCount - report.UnansweredCount);
        var summaryParts = new List<string>();
        if (partial > 0) summaryParts.Add($"部分得分 {partial} 题");
        if (wrongOnly > 0) summaryParts.Add($"答错 {wrongOnly} 题");
        if (report.UnansweredCount > 0) summaryParts.Add($"未答 {report.UnansweredCount} 题");
        if (summaryParts.Count == 0) summaryParts.Add("全部答对");

        var vm = new ReportPageVm
        {
            BankTitle = $"{report.BankTitle} · 共 {report.QuestionCount} 题",
            SubmittedText = $"提交于 {Ui.FullDate(report.SubmittedAtUtc)}",
            GradeLabel = grade.Label,
            Headline = headline,
            GradeComment = grade.Comment,
            GradeBg = Ui.Brush(gradeBg),
            GradeFg = Ui.Brush(gradeFg),
            RingBrush = Ui.Brush(Ui.GradeColorHex(report.ScoreRate)),
            TotalScore = report.TotalScore,
            MaxScore = report.MaxScore,
            TotalScoreText = Ui.Score(report.TotalScore),
            MaxScoreText = Ui.Score(report.MaxScore),
            AccuracyText = Ui.Percent(report.Accuracy),
            ScoreRateText = Ui.Percent(report.ScoreRate),
            CorrectText = $"{report.CorrectCount} / {report.QuestionCount}",
            DurationText = Ui.DurationText(report.DurationSeconds),
            SummaryLine = string.Join(" · ", summaryParts)
        };

        foreach (var type in report.TypeScores)
        {
            var colors = Ui.TypeColors(type.Type);
            var detail = $"全对 {type.CorrectCount} / {type.QuestionCount} 题";
            if (type.PartialCount > 0) detail += $" · 部分得分 {type.PartialCount} 题";
            var rate = type.Total > 0 ? type.ScoreRate : 0;
            vm.TypeScores.Add(new TypeScoreVm
            {
                TypeName = type.Type.ToDisplayName(),
                Glyph = type.Type.ToShortName().Substring(0, 1),
                Bg = colors.Bg,
                Fg = colors.Fg,
                EarnedText = $"{Ui.Score(type.Earned)} / {Ui.Score(type.Total)} 分",
                RatePercent = Math.Clamp(rate * 100, 0, 100),
                DetailText = $"{detail} · 得分率 {Ui.Percent(rate)}"
            });
        }

        for (var i = 0; i < report.Results.Count; i++)
        {
            var r = report.Results[i];
            var typeColors = Ui.TypeColors(r.Type);
            var isWrong = !r.IsCorrect && !r.IsPartial;
            var unanswered = !r.IsAnswered;

            string statusText;
            string statusBg, statusFg, statusBar;
            string answerBg, answerBorder, answerLabel, answerFg;

            if (r.IsCorrect)
            {
                statusText = "回答正确";
                statusBg = "#E6F7F0"; statusFg = "#087A54"; statusBar = "#0E9F6E";
                answerBg = "#FAF8F5"; answerBorder = "#E8E4DC"; answerLabel = "#7B8291"; answerFg = "#1F2937";
            }
            else if (r.IsPartial)
            {
                statusText = "部分得分";
                statusBg = "#FEF3E2"; statusFg = "#B45309"; statusBar = "#F59E0B";
                answerBg = "#FFF9EE"; answerBorder = "#F5E1BD"; answerLabel = "#B45309"; answerFg = "#78350F";
            }
            else if (unanswered)
            {
                statusText = "未作答";
                statusBg = "#F1EFEA"; statusFg = "#6B7280"; statusBar = "#C7C1B7";
                answerBg = "#FAF8F5"; answerBorder = "#E8E4DC"; answerLabel = "#7B8291"; answerFg = "#6B7280";
            }
            else
            {
                statusText = "回答错误";
                statusBg = "#FDECEE"; statusFg = "#B91C1C"; statusBar = "#E0564B";
                answerBg = "#FDF3F4"; answerBorder = "#F7D9DC"; answerLabel = "#B43A47"; answerFg = "#7F1D1D";
            }

            var card = new ResultCardVm
            {
                NumberLabel = $"第 {i + 1} 题",
                TypeName = r.Type.ToDisplayName(),
                TypeBg = typeColors.Bg,
                TypeFg = typeColors.Fg,
                ScoreText = $"得分 {Ui.Score(r.EarnedScore)} / {Ui.Score(r.MaxScore)}",
                StatusText = statusText,
                StatusBg = Ui.Brush(statusBg),
                StatusFg = Ui.Brush(statusFg),
                StatusBarBrush = Ui.Brush(statusBar),
                Stem = r.Stem,
                UserAnswer = r.IsAnswered && !string.IsNullOrWhiteSpace(r.UserAnswer) ? r.UserAnswer : "未作答",
                CorrectAnswer = r.CorrectAnswer,
                UserAnswerBg = Ui.Brush(answerBg),
                UserAnswerBorder = Ui.Brush(answerBorder),
                UserAnswerLabel = Ui.Brush(answerLabel),
                UserAnswerFg = Ui.Brush(answerFg),
                Analysis = r.Analysis,
                Feedback = r.Feedback,
                FeedbackLabel = r.UsedAi ? "AI 点评" : "判题反馈",
                GradingMeta = r.UsedAi
                    ? $"AI 判题 · 置信度 {Ui.Percent(r.GradingConfidence)} · {r.GradingElapsedMs} ms"
                    : !string.IsNullOrWhiteSpace(r.FallbackError)
                        ? "AI 判题不可用，已回退本地规则判分"
                        : string.Empty,
                HasKeywords = r.Keywords.Count > 0,
                KeywordSummary = r.Keywords.Count > 0
                    ? $"关键词命中 {r.Keywords.Count(k => k.Hit)} / {r.Keywords.Count}"
                    : string.Empty
            };

            foreach (var k in r.Keywords)
            {
                card.Keywords.Add(new KeywordChipVm
                {
                    Keyword = k.Keyword,
                    Mark = k.Hit ? "✓ " : "○ ",
                    Bg = k.Hit ? Ui.Brush("#E6F7F0") : Ui.Brush("#F3F1EC"),
                    Fg = k.Hit ? Ui.Brush("#087A54") : Ui.Brush("#8A8F9A")
                });
            }

            vm.AllCards.Add(card);
            if (!r.IsCorrect) vm.WrongCards.Add(card);
        }

        return vm;
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        ApplyFilter(ReferenceEquals(sender, AllFilterRadio));
    }

    private void ShowAll_Click(object sender, RoutedEventArgs e)
    {
        AllFilterRadio.IsChecked = true;
    }

    private void ApplyFilter(bool showAll)
    {
        var source = showAll ? _vm.AllCards : _vm.WrongCards;
        ResultsList.ItemsSource = source;
        ResultsList.Visibility = source.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoWrongPanel.Visibility = !showAll && source.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        _services.Host.Navigate(_navigation.FromHistory ? "history" : "library");
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        var bank = _services.Store.GetBank(_report.BankId);
        if (bank is null || bank.Questions.Count == 0)
        {
            _services.Host.ShowToast("题库已删除，无法重新练习", true);
            return;
        }

        if (_services.Store.GetActiveSession(bank.Id) is not null)
        {
            var confirmed = await _services.Host.ConfirmAsync(
                "重新开始练习",
                $"《{bank.Title}》还有一份进行中的答题进度，重新练习将清空该进度并从第 1 题重新作答，确定继续吗？",
                "重新开始", "取消", danger: true);
            if (!confirmed) return;
        }

        _services.Store.RemoveSession(bank.Id);
        _services.Host.Navigate("quiz", bank.Id);
    }
}
