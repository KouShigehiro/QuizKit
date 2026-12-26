using TikuMaster.Core.Models;

namespace TikuMaster.Core.Ai;

/// <summary>单题 AI / 规则判题结果。</summary>
public sealed class AiGradingResult
{
    public string QuestionId { get; set; } = string.Empty;
    public double EarnedScore { get; set; }
    public double MaxScore { get; set; }
    public bool IsCorrect { get; set; }
    public bool IsPartial { get; set; }
    public bool IsAnswered { get; set; }
    public string Feedback { get; set; } = string.Empty;
    public string GradingProvider { get; set; } = "rule";
    public bool UsedAi { get; set; }
    public bool FallbackUsed { get; set; }
    public double Confidence { get; set; } = 1;
    public long ElapsedMilliseconds { get; set; }
    public string? Error { get; set; }
    public List<KeywordResult> Keywords { get; set; } = new();

    public static AiGradingResult FromQuestionResult(QuestionResult result) => new()
    {
        QuestionId = result.QuestionId,
        EarnedScore = result.EarnedScore,
        MaxScore = result.MaxScore,
        IsCorrect = result.IsCorrect,
        IsPartial = result.IsPartial,
        IsAnswered = result.IsAnswered,
        Feedback = result.Feedback,
        GradingProvider = result.GradingProvider,
        UsedAi = result.UsedAi,
        Confidence = result.GradingConfidence,
        ElapsedMilliseconds = result.GradingElapsedMs,
        Keywords = result.Keywords.ToList()
    };
}

/// <summary>AI 判题服务返回异常或超时时抛出，由助手统一回退到规则判分。</summary>
public sealed class AiGradingException : Exception
{
    public AiGradingException(string message) : base(message) { }
    public AiGradingException(string message, Exception inner) : base(message, inner) { }
}
