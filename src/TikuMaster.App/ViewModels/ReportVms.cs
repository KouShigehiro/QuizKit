using System.Collections.ObjectModel;
using System.Windows.Media;
using TikuMaster.App.Helpers;

namespace TikuMaster.App.ViewModels;

public sealed class TypeScoreVm
{
    public string TypeName { get; init; } = string.Empty;
    public string Glyph { get; init; } = string.Empty;
    public Brush Bg { get; init; } = Ui.Brush("#EEF0FF");
    public Brush Fg { get; init; } = Ui.Brush("#4338CA");
    public string EarnedText { get; init; } = string.Empty;
    public double RatePercent { get; init; }
    public string DetailText { get; init; } = string.Empty;
}

public sealed class KeywordChipVm
{
    public string Keyword { get; init; } = string.Empty;
    public string Mark { get; init; } = string.Empty;
    public Brush Bg { get; init; } = Ui.Brush("#F3F1EC");
    public Brush Fg { get; init; } = Ui.Brush("#8A8F9A");
}

public sealed class ResultCardVm
{
    public string NumberLabel { get; init; } = string.Empty;
    public string TypeName { get; init; } = string.Empty;
    public Brush TypeBg { get; init; } = Ui.Brush("#EEF0FF");
    public Brush TypeFg { get; init; } = Ui.Brush("#4338CA");
    public string ScoreText { get; init; } = string.Empty;
    public string StatusText { get; init; } = string.Empty;
    public Brush StatusBg { get; init; } = Ui.Brush("#F1EFEA");
    public Brush StatusFg { get; init; } = Ui.Brush("#6B7280");
    public Brush StatusBarBrush { get; init; } = Ui.Brush("#C7C1B7");
    public string Stem { get; init; } = string.Empty;
    public string UserAnswer { get; init; } = string.Empty;
    public string CorrectAnswer { get; init; } = string.Empty;
    public Brush UserAnswerBg { get; init; } = Ui.Brush("#FAF8F5");
    public Brush UserAnswerBorder { get; init; } = Ui.Brush("#E8E4DC");
    public Brush UserAnswerLabel { get; init; } = Ui.Brush("#7B8291");
    public Brush UserAnswerFg { get; init; } = Ui.Brush("#1F2937");
    public string Analysis { get; init; } = string.Empty;
    public bool HasAnalysis => !string.IsNullOrWhiteSpace(Analysis);
    public string Feedback { get; init; } = string.Empty;
    public bool HasFeedback => !string.IsNullOrWhiteSpace(Feedback);
    public string FeedbackLabel { get; init; } = "判题反馈";
    public string GradingMeta { get; init; } = string.Empty;
    public bool HasGradingMeta => !string.IsNullOrWhiteSpace(GradingMeta);
    public string KeywordSummary { get; init; } = string.Empty;
    public bool HasKeywords { get; init; }
    public ObservableCollection<KeywordChipVm> Keywords { get; init; } = new();
}

public sealed class ReportPageVm : ObservableObject
{
    public string BankTitle { get; init; } = string.Empty;
    public string SubmittedText { get; init; } = string.Empty;
    public string GradeLabel { get; init; } = string.Empty;
    public string Headline { get; init; } = string.Empty;
    public string GradeComment { get; init; } = string.Empty;
    public Brush GradeBg { get; init; } = Ui.Brush("#EEF0FF");
    public Brush GradeFg { get; init; } = Ui.Brush("#4338CA");
    public Brush RingBrush { get; init; } = Ui.Brush("#4F46E5");

    public double TotalScore { get; init; }
    public double MaxScore { get; init; }
    public string TotalScoreText { get; set; } = "0";
    public string MaxScoreText { get; init; } = "100";
    public string AccuracyText { get; init; } = "0%";
    public string ScoreRateText { get; init; } = "0%";
    public string CorrectText { get; init; } = "0 / 0";
    public string DurationText { get; init; } = "0 秒";
    public string SummaryLine { get; init; } = string.Empty;

    public ObservableCollection<TypeScoreVm> TypeScores { get; init; } = new();
    public ObservableCollection<ResultCardVm> AllCards { get; init; } = new();
    public ObservableCollection<ResultCardVm> WrongCards { get; init; } = new();
}
