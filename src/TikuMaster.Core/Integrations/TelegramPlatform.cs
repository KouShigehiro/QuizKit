using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TikuMaster.Core.Integrations;

/// <summary>Telegram Bot API 平台适配器。</summary>
public sealed class TelegramPlatform : IMessagingPlatform
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly HttpClient _http;

    public TelegramPlatform(HttpClient http) => _http = http;

    public static PlatformDescriptor Metadata { get; } = new()
    {
        PlatformId = PlatformIds.Telegram,
        DisplayName = "Telegram",
        Description = "通过 Telegram Bot API 发送与接收消息，支持私聊、群组与频道。",
        Fields = new[]
        {
            new PlatformFieldDescriptor("botToken", "Bot Token", Secret: true, Placeholder: "123456:ABC-DEF...", Hint: "从 @BotFather 获取"),
            new PlatformFieldDescriptor("chatId", "默认 Chat ID", Placeholder: "@channel 或 -1001234567890", Hint: "通知默认发送目标，可被单条消息覆盖"),
            new PlatformFieldDescriptor("baseUrl", "API 地址（可选）", Placeholder: "https://api.telegram.org", Hint: "留空使用官方地址，可填反向代理地址")
        }
    };

    public PlatformDescriptor Descriptor => Metadata;

    public async Task<MessageSendResult> SendAsync(PlatformConfig config, OutboundMessage message, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var token = config.Get("botToken").Trim();
        if (token.Length == 0)
            return MessageSendResult.Fail("Telegram 未配置 Bot Token", retryable: false, elapsedMs: sw.ElapsedMilliseconds);
        var chatId = (message.RecipientOverride ?? config.Get("chatId")).Trim();
        if (chatId.Length == 0)
            return MessageSendResult.Fail("Telegram 未配置 Chat ID", retryable: false, elapsedMs: sw.ElapsedMilliseconds);

        var url = BuildUrl(config, token, "sendMessage");
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["chat_id"] = chatId,
            ["text"] = message.ToPlainText(),
            ["disable_web_page_preview"] = true
        }, JsonOptions);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            sw.Stop();

            if (!response.IsSuccessStatusCode)
            {
                var retryable = (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests;
                return MessageSendResult.Fail($"Telegram 接口返回 HTTP {(int)response.StatusCode}：{Truncate(body)}", retryable, response.StatusCode, sw.ElapsedMilliseconds);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            if (!ok)
            {
                var desc = root.TryGetProperty("description", out var d) ? d.GetString() : body;
                return MessageSendResult.Fail("Telegram 发送失败：" + Truncate(desc ?? body), retryable: false, response.StatusCode, sw.ElapsedMilliseconds);
            }

            var messageId = string.Empty;
            if (root.TryGetProperty("result", out var result) && result.TryGetProperty("message_id", out var idEl))
                messageId = idEl.ToString();
            return MessageSendResult.Ok(messageId, response.StatusCode, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return MessageSendResult.Fail("Telegram 请求异常：" + ex.Message, retryable: true, elapsedMs: sw.ElapsedMilliseconds);
        }
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(PlatformConfig config, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var token = config.Get("botToken").Trim();
        if (token.Length == 0)
            return new ConnectionTestResult { Success = false, Message = "请先填写 Bot Token" };
        try
        {
            using var response = await _http.GetAsync(BuildUrl(config, token, "getMe"), cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            sw.Stop();
            if (!response.IsSuccessStatusCode)
                return new ConnectionTestResult { Success = false, Message = $"接口返回 HTTP {(int)response.StatusCode}：{Truncate(body)}", ElapsedMs = sw.ElapsedMilliseconds };
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            if (!ok)
                return new ConnectionTestResult { Success = false, Message = "连通性校验失败：" + Truncate(body), ElapsedMs = sw.ElapsedMilliseconds };
            var username = root.TryGetProperty("result", out var result) && result.TryGetProperty("username", out var u) ? u.GetString() : string.Empty;
            return new ConnectionTestResult
            {
                Success = true,
                Message = string.IsNullOrWhiteSpace(username) ? "Telegram 接口连通" : $"已连接 Bot @{username}",
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ConnectionTestResult { Success = false, Message = "请求异常：" + ex.Message, ElapsedMs = sw.ElapsedMilliseconds };
        }
    }

    public InboundMessage? ParseInbound(PlatformConfig config, string payload, IReadOnlyDictionary<string, string>? headers = null)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (!TryGetMessage(root, out var message)) return null;
            var content = message.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String
                ? textEl.GetString() ?? string.Empty
                : message.TryGetProperty("caption", out var capEl) && capEl.ValueKind == JsonValueKind.String
                    ? capEl.GetString() ?? string.Empty
                    : string.Empty;

            var senderId = string.Empty;
            var senderName = string.Empty;
            if (message.TryGetProperty("from", out var from))
            {
                senderId = from.TryGetProperty("id", out var idEl) ? idEl.ToString() : string.Empty;
                var username = from.TryGetProperty("username", out var uEl) ? uEl.GetString() : null;
                var firstName = from.TryGetProperty("first_name", out var fEl) ? fEl.GetString() : null;
                senderName = !string.IsNullOrWhiteSpace(username) ? username! : firstName ?? senderId;
            }

            var chatId = string.Empty;
            if (message.TryGetProperty("chat", out var chat) && chat.TryGetProperty("id", out var chatIdEl))
                chatId = chatIdEl.ToString();
            if (senderId.Length == 0) senderId = chatId;

            var inbound = new InboundMessage
            {
                PlatformId = PlatformIds.Telegram,
                MessageId = message.TryGetProperty("message_id", out var midEl) ? midEl.ToString() : string.Empty,
                SenderId = senderId,
                SenderName = senderName,
                Content = content,
                RawPayload = payload
            };
            if (chatId.Length > 0) inbound.Metadata["chatId"] = chatId;
            return inbound;
        }
        catch
        {
            return null;
        }
    }

    public string BuildWebhookResponse(PlatformConfig config, InboundMessage? message, string replyText = "")
    {
        // Telegram 通过 Bot API 主动回复，无需 Webhook 同步响应体
        return string.Empty;
    }

    private static bool TryGetMessage(JsonElement root, out JsonElement message)
    {
        foreach (var key in new[] { "message", "edited_message", "channel_post", "edited_channel_post" })
        {
            if (root.TryGetProperty(key, out message) && message.ValueKind == JsonValueKind.Object)
                return true;
        }
        message = default;
        return false;
    }

    private static string BuildUrl(PlatformConfig config, string token, string method)
    {
        var baseUrl = config.Get("baseUrl").Trim();
        if (baseUrl.Length == 0) baseUrl = "https://api.telegram.org";
        return $"{baseUrl.TrimEnd('/')}/bot{token}/{method}";
    }

    private static string Truncate(string? text, int max = 180)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= max ? text : text[..max] + "…";
    }
}
