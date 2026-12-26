using System.Diagnostics;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Ai;

/// <summary>本地规则判题提供方：客观题精确匹配、填空题按空给分、简答题按关键词覆盖给分。</summary>
public sealed class RuleBasedGradingProvider : IAiGradingProvider
{
    public string ProviderId => "rule";

    public Task<AiGradingResult> GradeAsync(Question question, IReadOnlyList<string>? values, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var evaluated = AnswerEvaluator.Evaluate(question, values);
        evaluated.Feedback = FeedbackBuilder.Build(question, evaluated);
        evaluated.GradingProvider = ProviderId;
        evaluated.UsedAi = false;
        evaluated.GradingConfidence = 1;
        sw.Stop();
        evaluated.GradingElapsedMs = sw.ElapsedMilliseconds;
        return Task.FromResult(AiGradingResult.FromQuestionResult(evaluated));
    }
}
