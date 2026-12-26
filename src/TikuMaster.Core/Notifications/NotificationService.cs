using System.Diagnostics;
using TikuMaster.Core.Integrations;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Notifications;

/// <summary>
/// 通用消息通知模块：按场景生成标准消息，路由到已启用的社交平台，并带重试、退避、失败隔离与投递记录。
/// 新增平台或提醒场景都通过注册表扩展，无需修改本服务核心逻辑。
/// </summary>
public sealed class NotificationService
{
    private readonly PlatformRegistry _registry;
    private readonly NotificationScenarioRegistry _scenarios;
    private readonly Action<NotificationDeliveryRecord>? _logSink;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _gate = new();

    private NotificationSettings _settings = new();
    private List<PlatformConfig> _platforms = new();

    public NotificationService(
        PlatformRegistry registry,
        NotificationScenarioRegistry scenarios,
        Action<NotificationDeliveryRecord>? logSink = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _scenarios = scenarios ?? throw new ArgumentNullException(nameof(scenarios));
        _logSink = logSink;
        _delay = delay ?? ((span, token) => Task.Delay(span, token));
    }

    /// <summary>更新运行时配置快照（配置页保存后调用）。</summary>
    public void Configure(NotificationSettings? settings, IEnumerable<PlatformConfig>? platformConfigs)
    {
        var settingsCopy = settings?.Clone() ?? new NotificationSettings();
        var configs = new List<PlatformConfig>();
        if (platformConfigs is not null)
        {
            foreach (var config in platformConfigs)
                if (config is not null) configs.Add(config.Clone());
        }
        lock (_gate)
        {
            _settings = settingsCopy;
            _platforms = configs;
        }
    }

    public NotificationSettings CurrentSettings
    {
        get { lock (_gate) return _settings.Clone(); }
    }

    /// <summary>按场景标识发布通知（新增场景无需修改本方法）。</summary>
    public async Task<NotificationDispatchResult> PublishAsync(
        string scenarioKey,
        IReadOnlyDictionary<string, object?>? data = null,
        NotificationPublishOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        NotificationSettings settings;
        List<PlatformConfig> configs;
        lock (_gate)
        {
            settings = _settings;
            configs = _platforms;
        }

        var result = new NotificationDispatchResult();
        if (!settings.Enabled)
        {
            result.Skipped = true;
            result.SkipReason = "通知总开关已关闭";
            return result;
        }

        if (!_scenarios.TryGet(scenarioKey, out var scenario))
        {
            result.Skipped = true;
            result.SkipReason = $"未注册通知场景：{scenarioKey}";
            return result;
        }

        var subscription = settings.GetSubscription(scenario.Key);
        if (!subscription.Enabled)
        {
            result.Skipped = true;
            result.SkipReason = $"通知场景已关闭：{scenario.Key}";
            return result;
        }

        NotificationMessage message;
        try
        {
            message = scenario.Build(data ?? new Dictionary<string, object?>());
        }
        catch (Exception ex)
        {
            result.Skipped = true;
            result.SkipReason = "场景内容生成失败：" + ex.Message;
            return result;
        }

        if (options?.TargetPlatformIds is { Count: > 0 })
            message.TargetPlatformIds = options.TargetPlatformIds.ToList();
        if (options?.RecipientOverride is not null)
            message.RecipientOverride = options.RecipientOverride;

        var targetIds = message.TargetPlatformIds.Count > 0 ? message.TargetPlatformIds : subscription.PlatformIds;
        var candidates = configs.Where(c => c.Enabled).ToList();
        if (targetIds.Count > 0)
        {
            candidates = candidates.Where(c =>
                targetIds.Any(t => string.Equals(t, c.PlatformId, StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(t, c.Id, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        if (candidates.Count == 0)
        {
            result.Message = message;
            result.Skipped = true;
            result.SkipReason = "没有已启用的目标平台";
            return result;
        }

        result.Message = message;
        foreach (var config in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = await DeliverAsync(config, message, settings, cancellationToken).ConfigureAwait(false);
            result.Deliveries.Add(record);
            try { _logSink?.Invoke(record); }
            catch { /* 投递记录写入失败不影响发送结果 */ }
        }
        return result;
    }

    public Task<NotificationDispatchResult> NotifyGradingResultAsync(AttemptReport report, NotificationPublishOptions? options = null, CancellationToken cancellationToken = default)
    {
        return PublishAsync(
            NotificationScenarioKeys.GradingResult,
            new Dictionary<string, object?> { ["report"] = report },
            options,
            cancellationToken);
    }

    public Task<NotificationDispatchResult> NotifySystemStatusAsync(string component, string status, string message, NotificationPublishOptions? options = null, CancellationToken cancellationToken = default)
    {
        return PublishAsync(
            NotificationScenarioKeys.SystemStatus,
            new Dictionary<string, object?>
            {
                ["component"] = component,
                ["status"] = status,
                ["message"] = message,
                ["timestamp"] = DateTime.Now
            },
            options,
            cancellationToken);
    }

    public Task<NotificationDispatchResult> NotifyCustomAsync(string title, string content, NotificationSeverity severity = NotificationSeverity.Info, NotificationPublishOptions? options = null, CancellationToken cancellationToken = default)
    {
        return PublishAsync(
            NotificationScenarioKeys.CustomMessage,
            new Dictionary<string, object?>
            {
                ["title"] = title,
                ["content"] = content,
                ["severity"] = severity
            },
            options,
            cancellationToken);
    }

    private async Task<NotificationDeliveryRecord> DeliverAsync(PlatformConfig config, NotificationMessage message, NotificationSettings settings, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var record = new NotificationDeliveryRecord
        {
            NotificationId = message.Id,
            ScenarioKey = message.ScenarioKey,
            Title = message.Title,
            PlatformId = config.PlatformId,
            ConfigId = config.Id
        };

        if (!_registry.TryGet(config.PlatformId, out var platform))
        {
            record.Error = $"平台未注册：{config.PlatformId}";
            record.ElapsedMs = sw.ElapsedMilliseconds;
            return record;
        }

        var outbound = message.ToOutboundMessage();
        var maxAttempts = Math.Max(1, settings.MaxAttempts);
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            record.Attempts = attempt;
            MessageSendResult sendResult;
            try
            {
                sendResult = await platform.SendAsync(config, outbound, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                record.Error = "发送已取消";
                break;
            }
            catch (Exception ex)
            {
                sendResult = MessageSendResult.Fail("平台发送异常：" + ex.Message, retryable: true);
            }

            if (sendResult.Success)
            {
                record.Success = true;
                record.PlatformMessageId = sendResult.PlatformMessageId ?? string.Empty;
                record.Error = string.Empty;
                break;
            }

            record.Error = string.IsNullOrWhiteSpace(sendResult.Error) ? "发送失败" : sendResult.Error;
            if (!sendResult.Retryable || attempt >= maxAttempts) break;

            var delayMs = Math.Max(0, settings.RetryBaseDelayMs) * (1 << Math.Min(attempt - 1, 10));
            if (delayMs > 0)
                await _delay(TimeSpan.FromMilliseconds(delayMs), cancellationToken).ConfigureAwait(false);
        }

        record.ElapsedMs = sw.ElapsedMilliseconds;
        return record;
    }
}
