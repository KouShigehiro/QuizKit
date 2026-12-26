using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml.Linq;

namespace TikuMaster.Core.Integrations;

/// <summary>微信公众号（客服消息接口）适配器。</summary>
public sealed class WeChatOfficialAccountPlatform : IMessagingPlatform
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, (string Token, DateTime ExpiresAtUtc)> _tokenCache = new();

    public WeChatOfficialAccountPlatform(HttpClient http) => _http = http;

    public static PlatformDescriptor Metadata { get; } = new()
    {
        PlatformId = PlatformIds.WeChatOfficialAccount,
        DisplayName = "微信公众号",
        Description = "通过微信公众号客服消息接口发送通知，并支持解析公众号 XML 入站消息。",
        Fields = new[]
        {
            new PlatformFieldDescriptor("appId", "AppID", Placeholder: "wx1234567890abcdef", Hint: "微信公众号 AppID"),
            new PlatformFieldDescriptor("appSecret", "AppSecret", Secret: true, Hint: "微信公众号 AppSecret"),
            new PlatformFieldDescriptor("openid", "默认接收者 OpenID", Placeholder: "oXXXXXXXXXXXXXXXX", Hint: "通知默认发送的用户 OpenID"),
            new PlatformFieldDescriptor("baseUrl", "API 地址（可选）", Placeholder: "https://api.weixin.qq.com", Hint: "留空使用官方地址")
        }
    };

    public PlatformDescriptor Descriptor => Metadata;

    public async Task<MessageSendResult> SendAsync(PlatformConfig config, OutboundMessage message, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var openId = (message.RecipientOverride ?? config.Get("openid")).Trim();
        if (openId.Length == 0)
            return MessageSendResult.Fail("微信公众号未配置接收者 OpenID", retryable: false, elapsedMs: sw.ElapsedMilliseconds);

        var (token, tokenError, tokenRetryable) = await GetAccessTokenAsync(config, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
            return MessageSendResult.Fail(tokenError ?? "微信公众号无法获取 access_token", tokenRetryable, elapsedMs: sw.ElapsedMilliseconds);

        var baseUrl = BaseUrl(config);
        var url = $"{baseUrl}/cgi-bin/message/custom/send?access_token={Uri.EscapeDataString(token)}";
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["touser"] = openId,
            ["msgtype"] = "text",
            ["text"] = new Dictionary<string, object?> { ["content"] = message.ToPlainText() }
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
                return MessageSendResult.Fail($"微信公众号接口返回 HTTP {(int)response.StatusCode}：{Truncate(body)}", retryable, response.StatusCode, sw.ElapsedMilliseconds);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var errCode = root.TryGetProperty("errcode", out var errEl) && errEl.TryGetInt32(out var code) ? code : 0;
            if (errCode != 0)
            {
                var errMsg = root.TryGetProperty("errmsg", out var msgEl) ? msgEl.GetString() ?? body : body;
                var retryable = errCode is 40001 or 42001 or -1 or 45009;
                if (errCode is 40001 or 42001) InvalidateToken(config);
                return MessageSendResult.Fail($"微信公众号发送失败（{errCode}）：{Truncate(errMsg)}", retryable, response.StatusCode, sw.ElapsedMilliseconds);
            }
            var msgId = root.TryGetProperty("msgid", out var idEl) ? idEl.ToString() : string.Empty;
            return MessageSendResult.Ok(msgId, response.StatusCode, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return MessageSendResult.Fail("微信公众号请求异常：" + ex.Message, retryable: true, elapsedMs: sw.ElapsedMilliseconds);
        }
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(PlatformConfig config, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var (token, error, _) = await GetAccessTokenAsync(config, cancellationToken).ConfigureAwait(false);
        sw.Stop();
        if (string.IsNullOrWhiteSpace(token))
            return new ConnectionTestResult { Success = false, Message = error ?? "无法获取 access_token", ElapsedMs = sw.ElapsedMilliseconds };
        return new ConnectionTestResult { Success = true, Message = "微信公众号接口连通，access_token 获取成功", ElapsedMs = sw.ElapsedMilliseconds };
    }

    public InboundMessage? ParseInbound(PlatformConfig config, string payload, IReadOnlyDictionary<string, string>? headers = null)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try
        {
            var doc = XDocument.Parse(payload);
            var root = doc.Root;
            if (root is null) return null;
            var from = root.Element("FromUserName")?.Value ?? string.Empty;
            var to = root.Element("ToUserName")?.Value ?? string.Empty;
            var content = root.Element("Content")?.Value ?? string.Empty;
            var msgId = root.Element("MsgId")?.Value ?? string.Empty;
            var createTimeRaw = root.Element("CreateTime")?.Value;
            var receivedAt = DateTime.UtcNow;
            if (long.TryParse(createTimeRaw, out var unix))
            {
                try { receivedAt = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime; }
                catch { /* 保留当前时间 */ }
            }

            var inbound = new InboundMessage
            {
                PlatformId = PlatformIds.WeChatOfficialAccount,
                MessageId = msgId,
                SenderId = from,
                SenderName = from,
                Content = content.Trim(),
                ReceivedAtUtc = receivedAt,
                RawPayload = payload
            };
            inbound.Metadata["toUser"] = to;
            var msgType = root.Element("MsgType")?.Value;
            if (!string.IsNullOrWhiteSpace(msgType)) inbound.Metadata["msgType"] = msgType!;
            return inbound;
        }
        catch
        {
            return null;
        }
    }

    public string BuildWebhookResponse(PlatformConfig config, InboundMessage? message, string replyText = "")
    {
        if (message is null) return "success";
        var toUser = message.SenderId;
        var fromUser = message.Metadata.TryGetValue("toUser", out var to) ? to : string.Empty;
        var reply = string.IsNullOrWhiteSpace(replyText) ? "已收到您的消息" : replyText;
        var createTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return $"<xml><ToUserName><![CDATA[{toUser}]]></ToUserName>"
            + $"<FromUserName><![CDATA[{fromUser}]]></FromUserName>"
            + $"<CreateTime>{createTime}</CreateTime>"
            + "<MsgType><![CDATA[text]]></MsgType>"
            + $"<Content><![CDATA[{reply.Replace("]]>", "]]]]><![CDATA[>")}]]></Content></xml>";
    }

    private async Task<(string? Token, string? Error, bool Retryable)> GetAccessTokenAsync(PlatformConfig config, CancellationToken cancellationToken)
    {
        var appId = config.Get("appId").Trim();
        var secret = config.Get("appSecret").Trim();
        if (appId.Length == 0 || secret.Length == 0)
            return (null, "微信公众号未配置 AppID / AppSecret", false);

        var baseUrl = BaseUrl(config);
        var cacheKey = $"{baseUrl}|{appId}|{secret}";
        if (_tokenCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAtUtc > DateTime.UtcNow)
            return (cached.Token, null, false);

        var url = $"{baseUrl}/cgi-bin/token?grant_type=client_credential&appid={Uri.EscapeDataString(appId)}&secret={Uri.EscapeDataString(secret)}";
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var retryable = (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests;
                return (null, $"微信公众号获取 access_token 失败 HTTP {(int)response.StatusCode}：{Truncate(body)}", retryable);
            }
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var token = root.TryGetProperty("access_token", out var tokenEl) ? tokenEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(token))
            {
                var errMsg = root.TryGetProperty("errmsg", out var msgEl) ? msgEl.GetString() : body;
                return (null, "微信公众号获取 access_token 失败：" + Truncate(errMsg ?? body), false);
            }
            var expiresSeconds = 7200;
            if (root.TryGetProperty("expires_in", out var expEl) && expEl.TryGetInt32(out var n))
                expiresSeconds = n;
            _tokenCache[cacheKey] = (token!, DateTime.UtcNow.AddSeconds(Math.Max(60, expiresSeconds - 60)));
            return (token, null, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, "微信公众号获取 access_token 异常：" + ex.Message, true);
        }
    }

    private void InvalidateToken(PlatformConfig config)
    {
        var cacheKey = $"{BaseUrl(config)}|{config.Get("appId").Trim()}|{config.Get("appSecret").Trim()}";
        _tokenCache.TryRemove(cacheKey, out _);
    }

    private static string BaseUrl(PlatformConfig config)
    {
        var baseUrl = config.Get("baseUrl").Trim();
        if (baseUrl.Length == 0) baseUrl = "https://api.weixin.qq.com";
        return baseUrl.TrimEnd('/');
    }

    private static string Truncate(string? text, int max = 180)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= max ? text : text[..max] + "…";
    }
}
