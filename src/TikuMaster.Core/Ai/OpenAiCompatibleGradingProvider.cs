using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Import;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Ai;

/// <summary>
/// OpenAI 兼容 Chat Completions 判题提供方。
/// 支持自定义 BaseUrl / Model / ApiKey，带整体超时、瞬态错误重试、严格 JSON 解析与分值约束。
/// </summary>
public sealed class OpenAiCompatibleGradingProvider : IAiGradingProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly AiGradingConfig _config;

    public OpenAiCompatibleGradingProvider(HttpClient http, AiGradingConfig config)
    {
        _http = http;
        _config = config?.Clone() ?? new AiGradingConfig();
    }

    public string ProviderId => "openai-compatible";

    public async Task<AiGradingResult> GradeAsync(Question question, IReadOnlyList<string>? values, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var timeout = TimeSpan.FromSeconds(Math.Max(0.01, _config.TimeoutSeconds));
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        var url = BuildCompletionsUrl(_config.Endpoint);
        var payload = BuildRequestBody(question, values);
        var maxRetries = Math.Max(0, _config.MaxRetries);

        string responseBody = string.Empty;
        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                if (!string.IsNullOrWhiteSpace(_config.ApiKey))
                    request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _config.ApiKey.Trim());

                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
                responseBody = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var retryable = IsTransientStatus(response.StatusCode);
                    if (retryable && attempt < maxRetries)
                    {
                        await DelayBeforeRetryAsync(attempt, timeoutCts.Token).ConfigureAwait(false);
                        continue;
                    }
                    throw new AiGradingException($"AI 接口返回 HTTP {(int)response.StatusCode}：{Truncate(responseBody, 180)}");
                }

                var result = ParseResponse(responseBody, question, values);
                sw.Stop();
                result.QuestionId = question.Id;
                result.MaxScore = Math.Max(0, question.Score);
                result.ElapsedMilliseconds = sw.ElapsedMilliseconds;
                result.GradingProvider = ProviderId;
                result.UsedAi = true;
                result.FallbackUsed = false;
                return result;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AiGradingException($"AI 判题超时（超过 {timeout.TotalSeconds:0.##} 秒）");
            }
            catch (HttpRequestException ex)
            {
                if (attempt < maxRetries)
                {
                    await DelayBeforeRetryAsync(attempt, timeoutCts.Token).ConfigureAwait(false);
                    continue;
                }
                throw new AiGradingException("AI 接口网络请求失败：" + ex.Message, ex);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
        }

        throw new AiGradingException("AI 判题请求失败：" + Truncate(responseBody, 180));
    }

    private async Task DelayBeforeRetryAsync(int attempt, CancellationToken token)
    {
        var delayMs = Math.Max(0, _config.RetryBaseDelayMs) * (1 << Math.Min(attempt, 10));
        if (delayMs <= 0) return;
        await Task.Delay(TimeSpan.FromMilliseconds(delayMs), token).ConfigureAwait(false);
    }

    private static bool IsTransientStatus(HttpStatusCode status) =>
        (int)status >= 500 || status == HttpStatusCode.TooManyRequests || status == HttpStatusCode.RequestTimeout;

    private static string BuildCompletionsUrl(string? endpoint)
    {
        var trimmed = (endpoint ?? string.Empty).Trim().TrimEnd('/');
        if (trimmed.Length == 0) trimmed = "https://api.openai.com/v1";
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new AiGradingException("AI 接口地址无效：" + endpoint);
        return trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + "/chat/completions";
    }

    private string BuildRequestBody(Question question, IReadOnlyList<string>? values)
    {
        var systemPrompt = "你是一位严谨、公正的阅卷老师。请依据题目、参考答案和评分要点对学生作答进行评分。"
            + "只输出一个 JSON 对象，不要输出 Markdown 代码块或任何额外文字。"
            + "JSON 字段：score（数字，0 到满分之间，可按 0.5 分步进）、confidence（0 到 1 的数字）、feedback（中文详细点评，说明得分理由与改进建议）。";

        var sb = new StringBuilder();
        sb.AppendLine("请评测以下题目的学生作答，并返回 JSON。");
        sb.AppendLine($"题型：{question.Type.ToDisplayName()}");
        sb.AppendLine($"满分：{TextNormalizer.FormatNumber(question.Score)}");
        sb.AppendLine($"题干：{question.Stem}");
        if (question.Options.Count > 0)
            sb.AppendLine("选项：" + string.Join("；", question.Options.Select(o => $"{o.Label}. {o.Text}")));
        if (question.Type == QuestionType.ShortAnswer)
        {
            sb.AppendLine($"参考答案：{question.ReferenceAnswer}");
            if (question.Keywords.Count > 0)
                sb.AppendLine($"评分关键词：{string.Join("、", question.Keywords)}");
        }
        else
        {
            sb.AppendLine($"标准答案：{AnswerFormatter.FormatCorrectAnswer(question)}");
        }
        sb.AppendLine($"学生作答：{AnswerFormatter.FormatUserAnswer(question, values)}");
        sb.AppendLine("评分要求：客观题以标准答案为准；主观题按要点覆盖与语义准确度给分，不因表述方式不同而扣分。");
        sb.Append("请返回 JSON：{\"score\": 0, \"confidence\": 1, \"feedback\": \"...\"}");

        var body = new Dictionary<string, object?>
        {
            ["model"] = _config.Model,
            ["temperature"] = 0,
            ["response_format"] = new Dictionary<string, object?> { ["type"] = "json_object" },
            ["messages"] = new[]
            {
                new Dictionary<string, object?> { ["role"] = "system", ["content"] = systemPrompt },
                new Dictionary<string, object?> { ["role"] = "user", ["content"] = sb.ToString() }
            }
        };
        return JsonSerializer.Serialize(body, JsonOptions);
    }

    private AiGradingResult ParseResponse(string responseBody, Question question, IReadOnlyList<string>? values)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (!TryGetProperty(doc.RootElement, "choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                throw new AiGradingException("AI 响应缺少 choices 字段");
            var first = choices[0];
            if (!TryGetProperty(first, "message", out var message) || !TryGetProperty(message, "content", out var contentElement))
                throw new AiGradingException("AI 响应缺少 message.content 字段");

            var content = contentElement.ValueKind == JsonValueKind.String
                ? contentElement.GetString() ?? string.Empty
                : contentElement.ToString();
            var jsonText = ExtractJsonObject(content);
            using var contentDoc = JsonDocument.Parse(jsonText);
            var root = contentDoc.RootElement;

            if (!TryGetProperty(root, "score", out var scoreElement))
                throw new AiGradingException("AI 判题结果缺少 score 字段");
            if (!TryReadDouble(scoreElement, out var rawScore) || double.IsNaN(rawScore) || double.IsInfinity(rawScore))
                throw new AiGradingException("AI 判题结果 score 无效");

            var maxScore = Math.Max(0, question.Score);
            var clamped = Math.Clamp(rawScore, 0, maxScore);
            var rounded = Math.Min(maxScore, Math.Round(clamped * 2, MidpointRounding.AwayFromZero) / 2);
            var confidence = 0.75;
            if (TryGetProperty(root, "confidence", out var confidenceElement) && TryReadDouble(confidenceElement, out var c))
                confidence = Math.Clamp(c, 0, 1);

            var feedback = string.Empty;
            foreach (var key in new[] { "feedback", "comment", "reason", "analysis" })
            {
                if (TryGetProperty(root, key, out var f) && f.ValueKind == JsonValueKind.String)
                {
                    feedback = (f.GetString() ?? string.Empty).Trim();
                    if (feedback.Length > 0) break;
                }
            }

            var answered = values is not null && values.Any(v => !string.IsNullOrWhiteSpace(v));
            var isCorrect = answered && maxScore > 0 && rounded >= maxScore - 0.001;
            var isPartial = answered && rounded > 0 && !isCorrect;

            if (feedback.Length == 0)
            {
                feedback = isCorrect
                    ? $"AI 判定回答正确，得 {TextNormalizer.FormatNumber(rounded)} 分。"
                    : $"AI 判定得 {TextNormalizer.FormatNumber(rounded)} / {TextNormalizer.FormatNumber(maxScore)} 分。";
            }

            return new AiGradingResult
            {
                QuestionId = question.Id,
                MaxScore = maxScore,
                EarnedScore = rounded,
                IsAnswered = answered,
                IsCorrect = isCorrect,
                IsPartial = isPartial,
                Feedback = feedback,
                Confidence = confidence
            };
        }
        catch (AiGradingException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AiGradingException("AI 判题响应解析失败：" + ex.Message, ex);
        }
    }

    private static string ExtractJsonObject(string content)
    {
        var text = content.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewLine = text.IndexOf('\n');
            if (firstNewLine >= 0) text = text[(firstNewLine + 1)..];
            var fence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) text = text[..fence];
            text = text.Trim();
        }
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start) return text[start..(end + 1)];
        return text;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in element.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static bool TryReadDouble(JsonElement element, out double value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out value)) return true;
        if (element.ValueKind == JsonValueKind.String && double.TryParse(element.GetString(), out value)) return true;
        value = 0;
        return false;
    }

    private static string Truncate(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= max ? text : text[..max] + "…";
    }
}
