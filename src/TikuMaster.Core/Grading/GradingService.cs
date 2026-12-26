using TikuMaster.Core.Models;
using TikuMaster.Core.Randomization;

namespace TikuMaster.Core.Grading;

/// <summary>判分与成绩报告生成模块。</summary>
public sealed class GradingService
{
    /// <summary>对一次作答进行自动判分并生成完整报告。</summary>
    public AttemptReport Grade(QuestionBank bank, QuizSession session, DateTime? submittedAtUtc = null)
    {
        var submittedAt = submittedAtUtc ?? DateTime.UtcNow;
        var report = new AttemptReport
        {
            BankId = bank.Id,
            BankTitle = bank.Title,
            StartedAtUtc = session.StartedAtUtc,
            SubmittedAtUtc = submittedAt,
            DurationSeconds = Math.Max(0, session.AccumulatedSeconds),
            QuestionCount = bank.Questions.Count
        };

        var randomSettings = bank.RandomSettings ?? new PseudoRandomSettings();
        foreach (var question in bank.Questions)
        {
            session.Answers.TryGetValue(question.Id, out var values);
            // 启用伪随机时按与答题时完全相同的种子重新生成变式再判分，确保选项乱序/参数替换后判分一致
            var effective = randomSettings.Enabled
                ? PseudoRandomQuestionGenerator.Generate(question, randomSettings).ToQuestion()
                : question;
            var result = AnswerEvaluator.Evaluate(effective, values);
            result.Feedback = FeedbackBuilder.Build(effective, result);
            result.GradingProvider = "rule";
            result.GradingConfidence = 1;
            result.GradingElapsedMs = 0;
            report.Results.Add(result);
        }

        Recalculate(report);
        return report;
    }

    /// <summary>按当前逐题结果重新汇总总分、正确率与题型统计（供 AI 判题增强后刷新报告）。</summary>
    public static void Recalculate(AttemptReport report)
    {
        report.QuestionCount = report.Results.Count;
        report.MaxScore = Math.Round(report.Results.Sum(r => r.MaxScore), 2, MidpointRounding.AwayFromZero);
        report.TotalScore = Math.Round(report.Results.Sum(r => r.EarnedScore), 2, MidpointRounding.AwayFromZero);
        report.CorrectCount = report.Results.Count(r => r.IsCorrect);
        report.PartialCount = report.Results.Count(r => r.IsPartial);
        report.UnansweredCount = report.Results.Count(r => !r.IsAnswered);
        report.WrongCount = report.QuestionCount - report.CorrectCount - report.PartialCount;
        report.ScoreRate = report.MaxScore <= 0 ? 0 : report.TotalScore / report.MaxScore;
        report.Accuracy = report.QuestionCount == 0 ? 0 : (double)report.CorrectCount / report.QuestionCount;

        report.TypeScores.Clear();
        foreach (var type in Enum.GetValues<QuestionType>())
        {
            var items = report.Results.Where(r => r.Type == type).ToList();
            if (items.Count == 0) continue;
            report.TypeScores.Add(new TypeScore
            {
                Type = type,
                QuestionCount = items.Count,
                Earned = Math.Round(items.Sum(i => i.EarnedScore), 2, MidpointRounding.AwayFromZero),
                Total = Math.Round(items.Sum(i => i.MaxScore), 2, MidpointRounding.AwayFromZero),
                CorrectCount = items.Count(i => i.IsCorrect),
                PartialCount = items.Count(i => i.IsPartial)
            });
        }
    }

    /// <summary>根据得分率给出等级评语。</summary>
    public static (string Label, string Comment) GetGrade(double scoreRate) => scoreRate switch
    {
        >= 0.9 => ("优秀", "掌握得非常扎实，继续保持这份从容与专注。"),
        >= 0.8 => ("良好", "整体表现不错，再巩固一下细节就更稳了。"),
        >= 0.6 => ("合格", "基础已经具备，重点回顾错题会有明显提升。"),
        _ => ("待提升", "别着急，认真复盘错题与解析，再来一次会更好。")
    };
}
