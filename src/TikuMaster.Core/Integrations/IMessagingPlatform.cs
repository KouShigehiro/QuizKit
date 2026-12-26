namespace TikuMaster.Core.Integrations;

/// <summary>
/// 社交平台统一收发接口。新增平台只需实现本接口并注册到 PlatformRegistry，
/// 通知模块与配置界面无需修改核心逻辑。
/// </summary>
public interface IMessagingPlatform
{
    /// <summary>平台元数据（标识、名称、配置字段）。</summary>
    PlatformDescriptor Descriptor { get; }

    /// <summary>发送一条标准消息。</summary>
    Task<MessageSendResult> SendAsync(PlatformConfig config, OutboundMessage message, CancellationToken cancellationToken = default);

    /// <summary>测试平台接口连通性（校验凭据并访问平台只读接口）。</summary>
    Task<ConnectionTestResult> TestConnectionAsync(PlatformConfig config, CancellationToken cancellationToken = default);

    /// <summary>解析平台推送的入站消息载荷；无法识别时返回 null。</summary>
    InboundMessage? ParseInbound(PlatformConfig config, string payload, IReadOnlyDictionary<string, string>? headers = null);

    /// <summary>生成平台 Webhook 需要的响应体（例如微信公众号 XML 回复），无需响应时返回空字符串。</summary>
    string BuildWebhookResponse(PlatformConfig config, InboundMessage? message, string replyText = "");
}
