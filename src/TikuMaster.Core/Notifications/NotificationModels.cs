using TikuMaster.Core.Integrations;

namespace TikuMaster.Core.Notifications;

public enum NotificationSeverity
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

/// <summary>标准化的通知消息。</summary>
public sealed class NotificationMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ScenarioKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public NotificationSeverity Severity { get; set; } = NotificationSeverity.Info;

    /// <summary>目标平台标识列表；为空表示订阅配置或全部已启用平台。</summary>
    public List<string> TargetPlatformIds { get; set; } = new();

    /// <summary>可选的单条消息接收者覆盖值。</summary>
    public string? RecipientOverride { get; set; }

    public Dictionary<string, string> Metadata { get; set; } = new();
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public OutboundMessage ToOutboundMessage() => new()
    {
        Title = Title,
        Content = Body,
        RecipientOverride = RecipientOverride,
        Metadata = new Dictionary<string, string>(Metadata)
    };
}

/// <summary>通知场景统一接口。新增提醒场景只需实现本接口并注册，无需修改通知服务核心逻辑。</summary>
public interface INotificationScenario
{
    string Key { get; }
    string DisplayName { get; }
    string Description { get; }

    /// <summary>根据业务载荷构建标准通知消息。</summary>
    NotificationMessage Build(IReadOnlyDictionary<string, object?> data);
}

public static class NotificationScenarioKeys
{
    public const string GradingResult = "grading.result";
    public const string SystemStatus = "system.status";
    public const string CustomMessage = "custom.message";
}

/// <summary>通知场景注册表。</summary>
public sealed class NotificationScenarioRegistry
{
    private readonly Dictionary<string, INotificationScenario> _scenarios = new(StringComparer.OrdinalIgnoreCase);

    public NotificationScenarioRegistry Register(INotificationScenario scenario)
    {
        if (scenario is null) throw new ArgumentNullException(nameof(scenario));
        if (string.IsNullOrWhiteSpace(scenario.Key)) throw new ArgumentException("通知场景缺少 Key", nameof(scenario));
        _scenarios[scenario.Key] = scenario;
        return this;
    }

    public bool TryGet(string? key, out INotificationScenario scenario)
    {
        scenario = null!;
        if (string.IsNullOrWhiteSpace(key)) return false;
        return _scenarios.TryGetValue(key.Trim(), out scenario!);
    }

    public IReadOnlyList<INotificationScenario> All => _scenarios.Values.ToList();

    public static NotificationScenarioRegistry CreateDefault() =>
        new NotificationScenarioRegistry()
            .Register(new GradingResultScenario())
            .Register(new SystemStatusScenario())
            .Register(new CustomMessageScenario());
}

/// <summary>单个通知场景的订阅设置。</summary>
public sealed class ScenarioSubscription
{
    public bool Enabled { get; set; } = true;

    /// <summary>该场景允许推送的平台标识列表；为空表示所有已启用平台。</summary>
    public List<string> PlatformIds { get; set; } = new();

    public ScenarioSubscription Clone() => new()
    {
        Enabled = Enabled,
        PlatformIds = new List<string>(PlatformIds ?? new List<string>())
    };
}

/// <summary>通用消息通知设置。</summary>
public sealed class NotificationSettings
{
    /// <summary>通知总开关。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>单平台最大尝试次数（含首次）。</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>重试基础退避时间（毫秒），指数增长。</summary>
    public int RetryBaseDelayMs { get; set; } = 300;

    public Dictionary<string, ScenarioSubscription> Scenarios { get; set; } = new();

    public ScenarioSubscription GetSubscription(string key)
    {
        if (Scenarios is not null && Scenarios.TryGetValue(key, out var subscription) && subscription is not null)
            return subscription;
        return new ScenarioSubscription();
    }

    public NotificationSettings Clone()
    {
        var copy = new NotificationSettings
        {
            Enabled = Enabled,
            MaxAttempts = MaxAttempts,
            RetryBaseDelayMs = RetryBaseDelayMs,
            Scenarios = new Dictionary<string, ScenarioSubscription>(StringComparer.OrdinalIgnoreCase)
        };
        if (Scenarios is not null)
        {
            foreach (var pair in Scenarios)
                if (pair.Value is not null) copy.Scenarios[pair.Key] = pair.Value.Clone();
        }
        return copy;
    }
}

/// <summary>单平台单条通知的投递记录。</summary>
public sealed class NotificationDeliveryRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string NotificationId { get; set; } = string.Empty;
    public string ScenarioKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string PlatformId { get; set; } = string.Empty;
    public string ConfigId { get; set; } = string.Empty;
    public bool Success { get; set; }
    public int Attempts { get; set; }
    public string Error { get; set; } = string.Empty;
    public string PlatformMessageId { get; set; } = string.Empty;
    public long ElapsedMs { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>一次通知发布的结果（包含各目标平台的投递记录）。</summary>
public sealed class NotificationDispatchResult
{
    public NotificationMessage Message { get; set; } = new();
    public bool Skipped { get; set; }
    public string SkipReason { get; set; } = string.Empty;
    public List<NotificationDeliveryRecord> Deliveries { get; set; } = new();

    public int SuccessCount => Deliveries.Count(d => d.Success);
    public int FailureCount => Deliveries.Count(d => !d.Success);
    public bool AllSucceeded => Deliveries.Count > 0 && Deliveries.All(d => d.Success);
}

/// <summary>单次发布的可选覆盖参数。</summary>
public sealed class NotificationPublishOptions
{
    public List<string>? TargetPlatformIds { get; set; }
    public string? RecipientOverride { get; set; }
}
