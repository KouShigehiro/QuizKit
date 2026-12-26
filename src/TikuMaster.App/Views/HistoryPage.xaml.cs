using System.Windows;
using System.Windows.Controls;
using TikuMaster.App.Helpers;
using TikuMaster.App.Services;
using TikuMaster.App.ViewModels;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Models;

namespace TikuMaster.App.Views;

public partial class HistoryPage : UserControl
{
    private readonly AppServices _services;
    private readonly HistoryPageVm _vm = new();

    public HistoryPage(AppServices services)
    {
        InitializeComponent();
        _services = services;
        DataContext = _vm;
        Loaded += (_, _) => Refresh();
        Refresh();
    }

    public void Refresh()
    {
        var store = _services.Store;
        var history = store.History;
        _vm.Items.Clear();

        foreach (var report in history)
        {
            var grade = GradingService.GetGrade(report.ScoreRate);
            var bankExists = store.GetBank(report.BankId) is not null;
            _vm.Items.Add(new HistoryItemVm
            {
                ReportId = report.Id,
                BankId = report.BankId,
                Title = report.BankTitle,
                GradeLabel = grade.Label,
                GradeBg = Ui.Brush(GradeBgFor(grade.Label)),
                GradeFg = Ui.Brush(GradeFgFor(grade.Label)),
                RingBrush = Ui.Brush(Ui.GradeColorHex(report.ScoreRate)),
                Score = report.TotalScore,
                MaxScore = Math.Max(1, report.MaxScore),
                ScoreText = Ui.Score(report.TotalScore),
                MetaText = $"{Ui.FriendlyDate(report.SubmittedAtUtc)} · 用时 {Ui.DurationText(report.DurationSeconds)} · 共 {report.QuestionCount} 题",
                DetailText = $"得分 {Ui.Score(report.TotalScore)} / {Ui.Score(report.MaxScore)} 分 · 得分率 {Ui.Percent(report.ScoreRate)} · 正确率 {Ui.Percent(report.Accuracy)} · 全对 {report.CorrectCount} 题",
                RetryVisibility = bankExists ? Visibility.Visible : Visibility.Collapsed,
                DeletedVisibility = bankExists ? Visibility.Collapsed : Visibility.Visible
            });
        }

        var hasItems = history.Count > 0;
        _vm.CountText = $"{history.Count} 次";
        _vm.AverageRateText = hasItems ? Ui.Percent(history.Average(r => r.ScoreRate)) : "—";
        _vm.BestRateText = hasItems ? Ui.Percent(history.Max(r => r.ScoreRate)) : "—";
        _vm.TotalTimeText = hasItems ? Ui.DurationText(history.Sum(r => r.DurationSeconds)) : "0 秒";
        _vm.Subtitle = hasItems
            ? $"共保存 {history.Count} 次练习记录，点击任意记录可回看完整成绩报告"
            : "每一次练习都会留存成绩与错题，方便回顾与对比";
        _vm.ListVisibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        _vm.EmptyVisibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        _vm.SummaryVisibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        _vm.ClearVisibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string GradeBgFor(string label) => label switch
    {
        "优秀" => "#E6F7F0",
        "良好" => "#EEF0FF",
        "合格" => "#FEF3E2",
        _ => "#FDECEE"
    };

    private static string GradeFgFor(string label) => label switch
    {
        "优秀" => "#087A54",
        "良好" => "#4338CA",
        "合格" => "#B45309",
        _ => "#B91C1C"
    };

    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HistoryItemVm vm }) return;
        var report = _services.Store.GetReport(vm.ReportId);
        if (report is null)
        {
            _services.Host.ShowToast("该成绩报告已不存在", true);
            Refresh();
            return;
        }
        _services.Host.Navigate("report", new ReportNavigation(report, true));
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HistoryItemVm vm }) return;
        var bank = _services.Store.GetBank(vm.BankId);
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

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HistoryItemVm vm }) return;
        var confirmed = await _services.Host.ConfirmAsync(
            "删除这条记录",
            $"确定删除《{vm.Title}》的这条成绩记录吗？\n\n删除后无法恢复，题库与其他记录不受影响。",
            "删除记录", "取消", danger: true);
        if (!confirmed) return;
        _services.Store.DeleteReport(vm.ReportId);
        Refresh();
        _services.Host.ShowToast("已删除该条成绩记录");
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        var count = _services.Store.History.Count;
        if (count == 0) return;
        var confirmed = await _services.Host.ConfirmAsync(
            "清空答题记录",
            $"确定清空全部 {count} 条历史成绩记录吗？\n\n题库与进行中的答题进度不受影响，但历史成绩将无法恢复。",
            "清空记录", "取消", danger: true);
        if (!confirmed) return;
        _services.Store.ClearHistory();
        Refresh();
        _services.Host.ShowToast("已清空全部答题记录");
    }

    private void GoLibrary_Click(object sender, RoutedEventArgs e)
    {
        _services.Host.Navigate("library");
    }
}
