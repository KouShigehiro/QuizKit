using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TikuMaster.App.Helpers;
using TikuMaster.App.Services;
using TikuMaster.App.ViewModels;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Models;

namespace TikuMaster.App.Views;

public partial class LibraryPage : UserControl
{
    private readonly AppServices _services;
    private readonly LibraryViewModel _vm = new();

    public LibraryPage(AppServices services)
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
        _vm.Stats.Clear();
        _vm.Stats.Add(new StatVm
        {
            Value = store.Banks.Count.ToString(),
            Label = "题库数量",
            Hint = "份已导入",
            Icon = (Geometry)Application.Current.FindResource("IconDoc"),
            IconBg = Ui.Brush("#EEF0FF"), IconFg = Ui.Brush("#4F46E5")
        });
        _vm.Stats.Add(new StatVm
        {
            Value = store.Banks.Sum(b => b.QuestionCount).ToString(),
            Label = "题目总数",
            Hint = "覆盖 5 大题型",
            Icon = (Geometry)Application.Current.FindResource("IconList"),
            IconBg = Ui.Brush("#FFF0EC"), IconFg = Ui.Brush("#E0564B")
        });
        _vm.Stats.Add(new StatVm
        {
            Value = store.History.Count.ToString(),
            Label = "累计练习",
            Hint = "次已完成",
            Icon = (Geometry)Application.Current.FindResource("IconTrophy"),
            IconBg = Ui.Brush("#E6F7F0"), IconFg = Ui.Brush("#0E9F6E")
        });
        _vm.Stats.Add(new StatVm
        {
            Value = store.History.Count > 0 ? Ui.Percent(store.History.Average(r => r.ScoreRate)) : "—",
            Label = "平均得分率",
            Hint = "全部练习",
            Icon = (Geometry)Application.Current.FindResource("IconChart"),
            IconBg = Ui.Brush("#FFF4E5"), IconFg = Ui.Brush("#D97706")
        });

        _vm.Banks.Clear();
        foreach (var bank in store.Banks)
        {
            var session = store.GetActiveSession(bank.Id);
            var answered = 0;
            if (session is not null)
            {
                answered = bank.Questions.Count(q =>
                    session.Answers.TryGetValue(q.Id, out var vals) && AnswerEvaluator.IsAnswered(q, vals));
            }

            var glyph = bank.Title.FirstOrDefault(c => char.IsLetterOrDigit(c) && !char.IsPunctuation(c));
            var colors = VmPalette.ForId(bank.Id);
            _vm.Banks.Add(new BankCardVm
            {
                BankId = bank.Id,
                Title = bank.Title,
                Glyph = glyph == default ? "题" : glyph.ToString(),
                GlyphBg = colors.Bg,
                GlyphFg = colors.Fg,
                SourceLine = $"{bank.SourceFile} · 导入于 {Ui.FriendlyDate(bank.ImportedAtUtc)}",
                TypeSummary = bank.TypeSummary(),
                TotalsLine = $"共 {bank.QuestionCount} 题 · 满分 {Ui.Score(bank.TotalScore)} 分",
                HasSession = session is not null,
                SessionProgress = bank.QuestionCount > 0 ? answered * 100.0 / bank.QuestionCount : 0,
                SessionText = session is null
                    ? string.Empty
                    : $"上次答到第 {Math.Clamp(session.CurrentIndex + 1, 1, Math.Max(1, bank.QuestionCount))} 题 · 已答 {answered}/{bank.QuestionCount}"
            });
        }

        _vm.BankCountText = store.Banks.Count.ToString();
        _vm.Recent.Clear();
        foreach (var report in store.History.Take(5))
        {
            var grade = GradingService.GetGrade(report.ScoreRate);
            _vm.Recent.Add(new RecentVm
            {
                ReportId = report.Id,
                Title = report.BankTitle,
                SubLine = $"{Ui.FriendlyDate(report.SubmittedAtUtc)} · 用时 {Ui.DurationText(report.DurationSeconds)}",
                ScoreText = Ui.Score(report.TotalScore),
                PercentText = $"得分率 {Ui.Percent(report.ScoreRate)}",
                Grade = grade.Label,
                RingBrush = Ui.Brush(Ui.GradeColorHex(report.ScoreRate))
            });
        }

        EmptyBanksPanel.Visibility = store.Banks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BanksList.Visibility = store.Banks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyRecentPanel.Visibility = _vm.Recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentList.Visibility = _vm.Recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ImportWord_Click(object sender, RoutedEventArgs e)
    {
        _services.Host.Navigate("import");
    }

    private async void LoadSample_Click(object sender, RoutedEventArgs e)
    {
        var sample = _services.GetFlagshipSample();
        if (sample is null || !System.IO.File.Exists(sample))
        {
            await _services.Host.AlertAsync("未找到示例文档", "安装目录的 samples 文件夹中没有找到内置示例题库。你仍然可以通过“导入 Word 题库”选择自己的文档。");
            return;
        }
        _services.Host.Navigate("import", sample);
    }

    private void BankStart_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BankCardVm vm })
            _services.Host.Navigate("quiz", vm.BankId);
    }

    private async void BankDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BankCardVm vm }) return;
        var bank = _services.Store.GetBank(vm.BankId);
        if (bank is null) return;
        var message = $"确定要删除《{vm.Title}》吗？\n\n题库中的 {bank.QuestionCount} 道题目与未完成的答题进度将被移除，已生成的历史成绩报告仍会保留。";
        var confirmed = await _services.Host.ConfirmAsync("删除题库", message, "删除题库", "再想想", danger: true);
        if (!confirmed) return;
        _services.Store.DeleteBank(vm.BankId);
        Refresh();
        _services.Host.ShowToast($"已删除题库《{vm.Title}》");
    }

    private void RecentOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RecentVm vm }) return;
        var report = _services.Store.GetReport(vm.ReportId);
        if (report is null) return;
        _services.Host.Navigate("report", new ReportNavigation(report, true));
    }

    private void AllHistory_Click(object sender, RoutedEventArgs e)
    {
        _services.Host.Navigate("history");
    }
}
