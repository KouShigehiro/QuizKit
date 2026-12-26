using System.Net;

namespace TikuMaster.Core.Integrations;

/// <summary>内置社交平台标识；自定义平台可使用任意字符串标识。</summary>
public static class PlatformIds
{
    public const string Telegram = "telegram";
    public const string QQ = "qq";
    public const string WeChatOfficialAccount = "wechat";
}

/// <summary>平台配置字段描述，供配置界面动态渲染，新增平台无需修改界面核心逻辑。</summary>
public sealed record PlatformFieldDescriptor(
    string Key,
    string Label,
    bool Secret = false,
    string Placeholder = "",
    string Hint = "",
    string DefaultValue = "");

/// <summary>社交平台元数据描述。</summary>
public sealed class PlatformDescriptor
{
    public string PlatformId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public IReadOnlyList<PlatformFieldDescriptor> Fields { get; init; } = Array.Empty<PlatformFieldDescriptor>();
}

/// <summary>单个社交平台的对接配置，平台特有参数统一存放在 Settings 中。</summary>
public sealed class PlatformConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string PlatformId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public Dictionary<string, string> Settings { get; set; } = new();

    public string Get(string key)
    {
        return Settings is not null && Settings.TryGetValue(key, out var value) ? value ?? string.Empty : string.Empty;
    }

    public void Set(string key, string? value)
    {
        Settings ??= new Dictionary<string, string>();
        if (value is null) Settings.Remove(key);
        else Settings[key] = value;
    }

    public PlatformConfig Clone() => new()
    {
        Id = Id,
        PlatformId = PlatformId,
        DisplayName = DisplayName,
        Enabled = Enabled,
        Settings = new Dictionary<string, string>(Settings ?? new Dictionary<string, string>())
    };
}

/// <summary>待发送的标准消息。</summary>
public sealed class OutboundMessage
{
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string? RecipientOverride { get; set; }
    public Dictionary<string, string> Metadata { get; set; } = new();

    public string ToPlainText()
    {
        var title = (Title ?? string.Empty).Trim();
        var content = (Content ?? string.Empty).Trim();
        if (title.Length == 0) return content;
        if (content.Length == 0) return title;
        return $"{title}\n{content}";
    }
}

/// <summary>平台消息发送结果。</summary>
public sealed class MessageSendResult
{
    public bool Success { get; set; }
    public string PlatformMessageId { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
    public bool Retryable { get; set; }
    public HttpStatusCode? StatusCode { get; set; }
    public long ElapsedMs { get; set; }

    public static MessageSendResult Ok(string? messageId = null, HttpStatusCode? statusCode = null, long elapsedMs = 0) => new()
    {
        Success = true,
        PlatformMessageId = messageId ?? string.Empty,
        StatusCode = statusCode,
        ElapsedMs = elapsedMs
    };

    public static MessageSendResult Fail(string error, bool retryable, HttpStatusCode? statusCode = null, long elapsedMs = 0) => new()
    {
        Success = false,
        Error = error,
        Retryable = retryable,
        StatusCode = statusCode,
        ElapsedMs = elapsedMs
    };
}

/// <summary>平台连通性测试结果。</summary>
public sealed class ConnectionTestResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public long ElapsedMs { get; set; }
}

/// <summary>平台接收到的标准入站消息。</summary>
public sealed class InboundMessage
{
    public string PlatformId { get; set; } = string.Empty;
    public string MessageId { get; set; } = string.Empty;
    public string SenderId { get; set; } = string.Empty;
    public string SenderName { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;
    public string RawPayload { get; set; } = string.Empty;
    public Dictionary<string, string> Metadata { get; set; } = new();
}

/// <summary>内置平台默认配置工厂。</summary>
public static class IntegrationDefaults
{
    public static PlatformConfig CreateConfig(PlatformDescriptor descriptor)
    {
        var config = new PlatformConfig
        {
            PlatformId = descriptor.PlatformId,
            DisplayName = descriptor.DisplayName,
            Enabled = false
        };
        foreach (var field in descriptor.Fields)
            config.Settings[field.Key] = field.DefaultValue ?? string.Empty;
        return config;
    }

    public static IReadOnlyList<PlatformDescriptor> BuiltInDescriptors => new[]
    {
        TelegramPlatform.Metadata,
        QQPlatform.Metadata,
        WeChatOfficialAccountPlatform.Metadata
    };
}
