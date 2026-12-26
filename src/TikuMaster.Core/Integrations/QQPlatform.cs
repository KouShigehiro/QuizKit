using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TikuMaster.Core.Integrations;

/// <summary>QQ 开放平台机器人（QQ Bot API）适配器。</summary>
public sealed class QQPlatform : IMessagingPlatform
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, (string Token, DateTime ExpiresAtUtc)> _tokenCache = new();

    public QQPlatform(HttpClient http) => _http = http;

    public static PlatformDescriptor Metadata { get; } = new()
    {
        PlatformId = PlatformIds.QQ,
        DisplayName = "QQ 机器人",
        Description = "通过 QQ 开放平台官方 Bot API 向用户、群聊或频道推送消息。",
        Fields = new[]
        {
            new PlatformFieldDescriptor("appId", "AppID", Placeholder: "102xxxxxx", Hint: "QQ 开放平台机器人 AppID"),
            new PlatformFieldDescriptor("appSecret", "AppSecret", Secret: true, Hint: "QQ 开放平台机器人 AppSecret"),
            new PlatformFieldDescriptor("accessToken", "AccessToken（可选）", Secret: true, Placeholder: "留空自动获取", Hint: "已有令牌可直接填写；留空则用 AppID/AppSecret 自动换取"),
            new PlatformFieldDescriptor("targetType", "目标类型", Placeholder: "user / group / channel", Hint: "私聊 user、群聊 group、频道 channel", DefaultValue: "user"),
            new PlatformFieldDescriptor("targetId", "目标 ID", Placeholder: "OpenID / GroupOpenID / ChannelID", Hint: "通知默认发送目标"),
            new PlatformFieldDescriptor("baseUrl", "API 地址（可选）", Placeholder: "https://api.sgroup.qq.com", Hint: "留空使用官方地址"),
            new PlatformFieldDescriptor("tokenUrl", "Token 地址（可选）", Placeholder: "https://bots.qq.com/app/getAppAccessToken", Hint: "留空使用官方地址")
        }
    };

    public PlatformDescriptor Descriptor => Metadata;

    public async Task<MessageSendResult> SendAsync(PlatformConfig config, OutboundMessage message, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var targetId = (message.RecipientOverride ?? config.Get("targetId")).Trim();
        if (targetId.Length == 0)
            return MessageSendResult.Fail("QQ 未配置目标 ID", retryable: false, elapsedMs: sw.ElapsedMilliseconds);

        var (token, tokenError, tokenRetryable) = await ResolveTokenAsync(config, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
            return MessageSendResult.Fail(tokenError ?? "QQ 无法获取 AccessToken", tokenRetryable, elapsedMs: sw.ElapsedMilliseconds);

        var targetType = config.Get("targetType").Trim().ToLowerInvariant();
        var baseUrl = config.Get("baseUrl").Trim();
        if (baseUrl.Length == 0) baseUrl = "https://api.sgroup.qq.com";
        var escapedTarget = Uri.EscapeDataString(targetId);
        var path = targetType switch
        {
            "group" => $"/v2/groups/{escapedTarget}/messages",
            "channel" => $"/channels/{escapedTarget}/messages",
            _ => $"/v2/users/{escapedTarget}/messages"
        };
        var url = baseUrl.TrimEnd('/') + path;

        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["content"] = message.ToPlainText(),
            ["msg_type"] = 0,
            ["msg_seq"] = 1
        }, JsonOptions);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            request.Headers.TryAddWithoutValidation("Authorization", "QQBot " + token);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            sw.Stop();
            if (!response.IsSuccessStatusCode)
            {
                var retryable = (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests;
                return MessageSendResult.Fail($"QQ 接口返回 HTTP {(int)response.StatusCode}：{Truncate(body)}", retryable, response.StatusCode, sw.ElapsedMilliseconds);
            }

            string messageId = string.Empty;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("id", out var idEl)) messageId = idEl.ToString();
            }
            catch
            {
                // 部分响应可能为空体，只要 HTTP 2xx 即视为发送成功
            }
            return MessageSendResult.Ok(messageId, response.StatusCode, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return MessageSendResult.Fail("QQ 请求异常：" + ex.Message, retryable: true, elapsedMs: sw.ElapsedMilliseconds);
        }
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(PlatformConfig config, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var (token, tokenError, _) = await ResolveTokenAsync(config, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
            return new ConnectionTestResult { Success = false, Message = tokenError ?? "无法获取 AccessToken", ElapsedMs = sw.ElapsedMilliseconds };

        var baseUrl = config.Get("baseUrl").Trim();
        if (baseUrl.Length == 0) baseUrl = "https://api.sgroup.qq.com";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl.TrimEnd('/') + "/users/@me");
            request.Headers.TryAddWithoutValidation("Authorization", "QQBot " + token);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            sw.Stop();
            if (!response.IsSuccessStatusCode)
                return new ConnectionTestResult { Success = false, Message = $"接口返回 HTTP {(int)response.StatusCode}：{Truncate(body)}", ElapsedMs = sw.ElapsedMilliseconds };

            string name = string.Empty;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("username", out var u)) name = u.GetString() ?? string.Empty;
                else if (doc.RootElement.TryGetProperty("id", out var id)) name = id.ToString();
            }
            catch
            {
                // 忽略非 JSON 响应体
            }
            return new ConnectionTestResult
            {
                Success = true,
                Message = string.IsNullOrWhiteSpace(name) ? "QQ 接口连通" : $"已连接 QQ 机器人 {name}",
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
            if (!root.TryGetProperty("d", out var d) || d.ValueKind != JsonValueKind.Object) return null;
            var content = d.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String
                ? contentEl.GetString() ?? string.Empty
                : string.Empty;
            var senderId = string.Empty;
            var senderName = string.Empty;
            if (d.TryGetProperty("author", out var author) && author.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in new[] { "id", "member_openid", "user_openid", "union_openid" })
                {
                    if (author.TryGetProperty(key, out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    {
                        senderId = idEl.GetString() ?? string.Empty;
                        if (senderId.Length > 0) break;
                    }
                }
                if (author.TryGetProperty("username", out var uEl) && uEl.ValueKind == JsonValueKind.String)
                    senderName = uEl.GetString() ?? string.Empty;
            }

            var inbound = new InboundMessage
            {
                PlatformId = PlatformIds.QQ,
                MessageId = d.TryGetProperty("id", out var midEl) ? midEl.ToString() : string.Empty,
                SenderId = senderId,
                SenderName = string.IsNullOrWhiteSpace(senderName) ? senderId : senderName,
                Content = content.Trim(),
                RawPayload = payload
            };
            foreach (var key in new[] { "group_openid", "channel_id", "guild_id" })
            {
                if (d.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                    inbound.Metadata[key] = v.GetString() ?? string.Empty;
            }
            return inbound;
        }
        catch
        {
            return null;
        }
    }

    public string BuildWebhookResponse(PlatformConfig config, InboundMessage? message, string replyText = "")
    {
        // QQ 机器人通过开放接口异步回复，Webhook 仅需返回 HTTP 200
        return string.Empty;
    }

    private async Task<(string? Token, string? Error, bool Retryable)> ResolveTokenAsync(PlatformConfig config, CancellationToken cancellationToken)
    {
        var directToken = config.Get("accessToken").Trim();
        if (directToken.Length > 0) return (directToken, null, false);

        var appId = config.Get("appId").Trim();
        var secret = config.Get("appSecret").Trim();
        if (appId.Length == 0 || secret.Length == 0)
            return (null, "QQ 未配置 AccessToken 或 AppID/AppSecret", false);

        var tokenUrl = config.Get("tokenUrl").Trim();
        if (tokenUrl.Length == 0) tokenUrl = "https://bots.qq.com/app/getAppAccessToken";
        var cacheKey = $"{appId}|{secret}|{tokenUrl}";
        if (_tokenCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAtUtc > DateTime.UtcNow)
            return (cached.Token, null, false);

        try
        {
            var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["appId"] = appId,
                ["clientSecret"] = secret
            }, JsonOptions);
            using var request = new HttpRequestMessage(HttpMethod.Post, tokenUrl)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var retryable = (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests;
                return (null, $"QQ 获取 AccessToken 失败 HTTP {(int)response.StatusCode}：{Truncate(body)}", retryable);
            }
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var token = root.TryGetProperty("access_token", out var tokenEl) ? tokenEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(token))
                return (null, "QQ 获取 AccessToken 失败：" + Truncate(body), false);
            var expiresSeconds = 7200;
            if (root.TryGetProperty("expires_in", out var expEl))
            {
                if (expEl.ValueKind == JsonValueKind.Number && expEl.TryGetInt32(out var n)) expiresSeconds = n;
                else if (expEl.ValueKind == JsonValueKind.String && int.TryParse(expEl.GetString(), out var n2)) expiresSeconds = n2;
            }
            var expiresAt = DateTime.UtcNow.AddSeconds(Math.Max(60, expiresSeconds - 60));
            _tokenCache[cacheKey] = (token!, expiresAt);
            return (token, null, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, "QQ 获取 AccessToken 异常：" + ex.Message, true);
        }
    }

    private static string Truncate(string? text, int max = 180)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= max ? text : text[..max] + "…";
    }
}
