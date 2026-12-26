namespace TikuMaster.Core.Integrations;

/// <summary>Webhook 处理结果。</summary>
public sealed class WebhookResult
{
    public bool Handled { get; set; }
    public InboundMessage? Message { get; set; }
    public string ResponseBody { get; set; } = string.Empty;
    public string? Error { get; set; }
}

/// <summary>标准化的社交平台入站消息处理入口，便于后续挂载 HTTP 服务或机器人命令路由。</summary>
public sealed class WebhookProcessor
{
    private readonly PlatformRegistry _registry;

    public WebhookProcessor(PlatformRegistry registry) => _registry = registry;

    /// <summary>平台解析出入站消息后触发，供上层业务（如答题命令、绑定账号）订阅。</summary>
    public event Action<InboundMessage>? MessageReceived;

    public WebhookResult Process(PlatformConfig config, string payload, IReadOnlyDictionary<string, string>? headers = null, Func<InboundMessage, string>? replyFactory = null)
    {
        if (config is null) return new WebhookResult { Error = "缺少平台配置" };
        if (!_registry.TryGet(config.PlatformId, out var platform))
            return new WebhookResult { Error = $"未注册平台：{config.PlatformId}" };

        try
        {
            var inbound = platform.ParseInbound(config, payload, headers);
            if (inbound is null)
                return new WebhookResult { Handled = false, Error = "无法解析入站消息" };

            MessageReceived?.Invoke(inbound);
            var reply = replyFactory?.Invoke(inbound) ?? string.Empty;
            return new WebhookResult
            {
                Handled = true,
                Message = inbound,
                ResponseBody = platform.BuildWebhookResponse(config, inbound, reply)
            };
        }
        catch (Exception ex)
        {
            return new WebhookResult { Handled = false, Error = "处理入站消息失败：" + ex.Message };
        }
    }
}
