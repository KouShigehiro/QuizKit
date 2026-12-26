namespace TikuMaster.Core.Ai;

/// <summary>AI 判题工作模式。</summary>
public enum AiGradingMode
{
    /// <summary>本地规则引擎：完全离线、确定性判分，适合客观题与基础关键词判分。</summary>
    RuleBased = 0,

    /// <summary>OpenAI 兼容 Chat Completions 接口：对主观题进行语义判分与详细点评。</summary>
    OpenAiCompatible = 1
}

/// <summary>AI 智能判题助手配置。</summary>
public sealed class AiGradingConfig
{
    /// <summary>是否启用智能判题助手（关闭后全部使用本地规则判分）。</summary>
    public bool Enabled { get; set; } = true;

    public AiGradingMode Mode { get; set; } = AiGradingMode.RuleBased;

    /// <summary>OpenAI 兼容接口根地址，例如 https://api.openai.com/v1 。</summary>
    public string Endpoint { get; set; } = "https://api.openai.com/v1";

    public string ApiKey { get; set; } = string.Empty;

    public string Model { get; set; } = "gpt-4o-mini";

    /// <summary>单次 AI 判题的整体超时时间（秒），超时自动回退本地规则判分。</summary>
    public double TimeoutSeconds { get; set; } = 8;

    /// <summary>遇到 429 / 5xx / 网络错误时的额外重试次数。</summary>
    public int MaxRetries { get; set; } = 1;

    /// <summary>重试基础退避时间（毫秒），按指数增长。</summary>
    public int RetryBaseDelayMs { get; set; } = 250;

    /// <summary>是否对简答题使用 AI 语义判分。</summary>
    public bool UseAiForSubjective { get; set; } = true;

    /// <summary>是否对客观题使用 AI 覆盖判分（默认关闭，确保客观题精确匹配）。</summary>
    public bool UseAiForObjective { get; set; } = false;

    /// <summary>AI 结果置信度低于该阈值时回退本地规则判分。</summary>
    public double MinimumConfidence { get; set; } = 0.5;

    public AiGradingConfig Clone() => new()
    {
        Enabled = Enabled,
        Mode = Mode,
        Endpoint = Endpoint,
        ApiKey = ApiKey,
        Model = Model,
        TimeoutSeconds = TimeoutSeconds,
        MaxRetries = MaxRetries,
        RetryBaseDelayMs = RetryBaseDelayMs,
        UseAiForSubjective = UseAiForSubjective,
        UseAiForObjective = UseAiForObjective,
        MinimumConfidence = MinimumConfidence
    };
}
