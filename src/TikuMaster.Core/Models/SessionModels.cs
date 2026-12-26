namespace TikuMaster.Core.Models;

/// <summary>一次进行中的答题会话，用于断点续答。</summary>
public sealed class QuizSession
{
    public string BankId { get; set; } = string.Empty;

    /// <summary>题目 Id → 作答值。选择题/判断题/简答题为单元素；填空题为各空作答。</summary>
    public Dictionary<string, List<string>> Answers { get; set; } = new();

    /// <summary>被标记为“待回顾”的题目 Id。</summary>
    public HashSet<string> Marked { get; set; } = new();

    public int CurrentIndex { get; set; }

    /// <summary>此前累计的有效答题秒数（不含本次打开后的时间）。</summary>
    public double AccumulatedSeconds { get; set; }

    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>简答题单个关键词的命中情况。</summary>
public sealed class KeywordResult
{
    public string Keyword { get; set; } = string.Empty;
    public bool Hit { get; set; }
}

/// <summary>单题判分结果。</summary>
public sealed class QuestionResult
{
    public string QuestionId { get; set; } = string.Empty;
    public int Number { get; set; }
    public QuestionType Type { get; set; }
    public string Stem { get; set; } = string.Empty;
    public double MaxScore { get; set; }
    public double EarnedScore { get; set; }
    public string UserAnswer { get; set; } = string.Empty;
    public string CorrectAnswer { get; set; } = string.Empty;
    public string Analysis { get; set; } = string.Empty;
    public bool IsAnswered { get; set; }
    public bool IsCorrect { get; set; }
    public bool IsPartial { get; set; }
    public List<KeywordResult> Keywords { get; set; } = new();

    /// <summary>判题解析反馈（规则判分或 AI 判题生成）。</summary>
    public string Feedback { get; set; } = string.Empty;

    /// <summary>判题来源：rule / openai-compatible / rule-fallback。</summary>
    public string GradingProvider { get; set; } = "rule";

    /// <summary>是否由 AI 模型完成最终评分。</summary>
    public bool UsedAi { get; set; }

    /// <summary>AI 判题置信度（0–1），规则判分固定为 1。</summary>
    public double GradingConfidence { get; set; } = 1;

    /// <summary>本题判题耗时（毫秒）。</summary>
    public long GradingElapsedMs { get; set; }

    /// <summary>AI 判题失败并回退规则判分时的原因（正常判分时为空）。</summary>
    public string FallbackError { get; set; } = string.Empty;
}

/// <summary>按题型汇总的得分。</summary>
public sealed class TypeScore
{
    public QuestionType Type { get; set; }
    public double Earned { get; set; }
    public double Total { get; set; }
    public int QuestionCount { get; set; }
    public int CorrectCount { get; set; }
    public int PartialCount { get; set; }

    public double ScoreRate => Total <= 0 ? 0 : Earned / Total;
    public double FullCorrectRate => QuestionCount == 0 ? 0 : (double)CorrectCount / QuestionCount;
}

/// <summary>完整成绩报告，同时作为历史记录持久化。</summary>
public sealed class AttemptReport
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string BankId { get; set; } = string.Empty;
    public string BankTitle { get; set; } = string.Empty;
    public DateTime StartedAtUtc { get; set; }
    public DateTime SubmittedAtUtc { get; set; }
    public double DurationSeconds { get; set; }

    public double TotalScore { get; set; }
    public double MaxScore { get; set; }

    /// <summary>得分率 = 总得分 / 满分。</summary>
    public double ScoreRate { get; set; }

    /// <summary>正确率 = 完全答对的题目数 / 总题数。</summary>
    public double Accuracy { get; set; }

    public int QuestionCount { get; set; }
    public int CorrectCount { get; set; }
    public int PartialCount { get; set; }
    public int WrongCount { get; set; }
    public int UnansweredCount { get; set; }

    public List<QuestionResult> Results { get; set; } = new();
    public List<TypeScore> TypeScores { get; set; } = new();
}
