using System.Diagnostics;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Models;
using TikuMaster.Core.Randomization;

namespace TikuMaster.Core.Ai;

/// <summary>
/// AI 智能判题助手。
/// 客观题始终使用确定性规则判分保证准确率；主观题（简答题）在配置了 OpenAI 兼容接口时调用 AI 语义判分，
/// 并在超时、网络异常、响应非法或置信度不足时自动回退本地规则判分，保证响应延迟可控。
/// </summary>
public sealed class AiGradingAssistant
{
    private readonly HttpClient _http;
    private readonly RuleBasedGradingProvider _rule = new();
    private readonly object _gate = new();
    private AiGradingConfig _config;

    public AiGradingAssistant(AiGradingConfig? config = null, HttpClient? httpClient = null)
    {
        _config = config?.Clone() ?? new AiGradingConfig();
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    public AiGradingConfig Config
    {
        get { lock (_gate) return _config.Clone(); }
    }

    public void UpdateConfig(AiGradingConfig? config)
    {
        lock (_gate) _config = config?.Clone() ?? new AiGradingConfig();
    }

    public bool UsesAiFor(Question question)
    {
        var config = Config;
        if (!config.Enabled || config.Mode != AiGradingMode.OpenAiCompatible) return false;
        return question.Type == QuestionType.ShortAnswer ? config.UseAiForSubjective : config.UseAiForObjective;
    }

    /// <summary>对单题进行判分：始终先得到规则基线，再按配置决定是否使用 AI 语义判分。</summary>
    public async Task<QuestionResult> GradeQuestionAsync(Question question, IReadOnlyList<string>? values, CancellationToken cancellationToken = default)
    {
        var config = Config;
        var sw = Stopwatch.StartNew();
        var baseline = await _rule.GradeAsync(question, values, cancellationToken).ConfigureAwait(false);
        var result = ToQuestionResult(question, baseline, values);

        if (!ShouldUseAi(question, config) || !result.IsAnswered)
            return result;

        try
        {
            var provider = new OpenAiCompatibleGradingProvider(_http, config);
            var ai = await provider.GradeAsync(question, values, cancellationToken).ConfigureAwait(false);
            if (ai.Confidence < config.MinimumConfidence)
            {
                return BuildFallback(result, sw, $"AI 置信度 {ai.Confidence:0.00} 低于阈值 {config.MinimumConfidence:0.00}，已回退本地规则判分");
            }

            result.EarnedScore = ai.EarnedScore;
            result.IsCorrect = ai.IsCorrect;
            result.IsPartial = ai.IsPartial;
            result.Feedback = string.IsNullOrWhiteSpace(ai.Feedback) ? result.Feedback : ai.Feedback;
            result.GradingProvider = provider.ProviderId;
            result.UsedAi = true;
            result.GradingConfidence = ai.Confidence;
            result.GradingElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return BuildFallback(result, sw, ex.Message);
        }
    }

    /// <summary>对整份答卷进行判分（含 AI 主观题增强），返回最终报告。</summary>
    public async Task<AttemptReport> GradeReportAsync(QuestionBank bank, QuizSession session, DateTime? submittedAtUtc = null, CancellationToken cancellationToken = default)
    {
        var report = new GradingService().Grade(bank, session, submittedAtUtc);
        await EnhanceReportAsync(bank, session, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>在已有规则判分报告上按配置补充 AI 判题结果，并重新汇总分数。</summary>
    public async Task EnhanceReportAsync(QuestionBank bank, QuizSession session, AttemptReport report, CancellationToken cancellationToken = default)
    {
        var config = Config;
        if (!config.Enabled || config.Mode != AiGradingMode.OpenAiCompatible) return;

        var randomSettings = bank.RandomSettings ?? new PseudoRandomSettings();
        var questions = new List<Question>();
        foreach (var question in bank.Questions)
        {
            var effective = randomSettings.Enabled
                ? PseudoRandomQuestionGenerator.Generate(question, randomSettings).ToQuestion()
                : question;
            questions.Add(effective);
        }

        var resultsById = report.Results.ToDictionary(r => r.QuestionId);
        var targets = questions.Where(q => ShouldUseAi(q, config) && resultsById.ContainsKey(q.Id)).ToList();
        if (targets.Count == 0) return;

        using var gate = new SemaphoreSlim(4);
        var tasks = targets.Select(async question =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                session.Answers.TryGetValue(question.Id, out var values);
                var existing = resultsById[question.Id];
                if (!existing.IsAnswered) return;
                var graded = await GradeQuestionAsync(question, values, cancellationToken).ConfigureAwait(false);
                existing.EarnedScore = graded.EarnedScore;
                existing.IsCorrect = graded.IsCorrect;
                existing.IsPartial = graded.IsPartial;
                existing.Feedback = graded.Feedback;
                existing.GradingProvider = graded.GradingProvider;
                existing.UsedAi = graded.UsedAi;
                existing.GradingConfidence = graded.GradingConfidence;
                existing.GradingElapsedMs = graded.GradingElapsedMs;
                existing.FallbackError = graded.FallbackError;
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);
        GradingService.Recalculate(report);
    }

    /// <summary>供配置页测试判题使用。</summary>
    public Task<QuestionResult> TestGradeAsync(Question question, string answer, CancellationToken cancellationToken = default)
    {
        return GradeQuestionAsync(question, new List<string> { answer }, cancellationToken);
    }

    private bool ShouldUseAi(Question question, AiGradingConfig config)
    {
        if (!config.Enabled || config.Mode != AiGradingMode.OpenAiCompatible) return false;
        return question.Type == QuestionType.ShortAnswer ? config.UseAiForSubjective : config.UseAiForObjective;
    }

    private static QuestionResult BuildFallback(QuestionResult ruleResult, Stopwatch sw, string error)
    {
        ruleResult.GradingProvider = "rule-fallback";
        ruleResult.UsedAi = false;
        ruleResult.GradingConfidence = 1;
        ruleResult.GradingElapsedMs = sw.ElapsedMilliseconds;
        ruleResult.FallbackError = error;
        return ruleResult;
    }

    private static QuestionResult ToQuestionResult(Question question, AiGradingResult baseline, IReadOnlyList<string>? values)
    {
        return new QuestionResult
        {
            QuestionId = question.Id,
            Number = question.Number,
            Type = question.Type,
            Stem = question.Stem,
            MaxScore = baseline.MaxScore,
            EarnedScore = baseline.EarnedScore,
            UserAnswer = AnswerFormatter.FormatUserAnswer(question, values),
            CorrectAnswer = AnswerFormatter.FormatCorrectAnswer(question),
            Analysis = question.Analysis,
            IsAnswered = baseline.IsAnswered,
            IsCorrect = baseline.IsCorrect,
            IsPartial = baseline.IsPartial,
            Feedback = baseline.Feedback,
            GradingProvider = baseline.GradingProvider,
            UsedAi = baseline.UsedAi,
            GradingConfidence = baseline.Confidence,
            GradingElapsedMs = baseline.ElapsedMilliseconds,
            FallbackError = baseline.Error ?? string.Empty,
            Keywords = baseline.Keywords.ToList()
        };
    }
}
