using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using TikuMaster.Core.Ai;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Integrations;
using TikuMaster.Core.Models;
using TikuMaster.Core.Notifications;
using TikuMaster.Core.Storage;

namespace TikuMaster.Tests;

internal static partial class Program
{
    // ───────────────────────── 测试辅助设施 ─────────────────────────

    private sealed record CapturedHttpRequest(string Method, string Url, string Body, Dictionary<string, string> Headers);

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<CapturedHttpRequest, CancellationToken, Task<HttpResponseMessage>> _handler;
        public List<CapturedHttpRequest> Requests { get; } = new();

        public StubHttpMessageHandler(Func<CapturedHttpRequest, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
                headers[header.Key] = string.Join(",", header.Value);
            var captured = new CapturedHttpRequest(request.Method.Method, request.RequestUri?.ToString() ?? string.Empty, body, headers);
            lock (Requests) Requests.Add(captured);
            return await _handler(captured, cancellationToken);
        }
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage ChatCompletionResponse(string contentJson)
    {
        var payload = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { role = "assistant", content = contentJson } } }
        });
        return JsonResponse(payload);
    }

    private static HttpClient CreateStubHttpClient(StubHttpMessageHandler handler) =>
        new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    private static Question MakeShortAnswerQuestion(string id = "short-1", double score = 9)
    {
        return new Question
        {
            Id = id,
            Number = 1,
            Type = QuestionType.ShortAnswer,
            Stem = "简述计算机病毒的主要特点与防护措施。",
            ReferenceAnswer = "计算机病毒具有传染性、潜伏性和破坏性，可以安装杀毒软件并定期备份数据。",
            Keywords = new List<string> { "传染性", "潜伏性", "破坏性", "杀毒软件", "定期备份", "安全补丁" },
            Analysis = "答出病毒特点与至少两项防护措施即可。",
            Score = score
        };
    }

    private sealed class FakeMessagingPlatform : IMessagingPlatform
    {
        private int _sendCalls;

        public FakeMessagingPlatform(string platformId, string displayName = "测试平台")
        {
            Descriptor = new PlatformDescriptor
            {
                PlatformId = platformId,
                DisplayName = displayName,
                Description = "测试用社交平台",
                Fields = new[] { new PlatformFieldDescriptor("recipient", "接收者") }
            };
        }

        public PlatformDescriptor Descriptor { get; }
        public List<OutboundMessage> Sent { get; } = new();
        public Func<PlatformConfig, OutboundMessage, int, MessageSendResult>? Handler { get; set; }
        public int SendCalls => _sendCalls;

        public Task<MessageSendResult> SendAsync(PlatformConfig config, OutboundMessage message, CancellationToken cancellationToken = default)
        {
            lock (Sent) Sent.Add(message);
            var call = Interlocked.Increment(ref _sendCalls);
            var result = Handler?.Invoke(config, message, call) ?? MessageSendResult.Ok("fake-msg-" + call);
            return Task.FromResult(result);
        }

        public Task<ConnectionTestResult> TestConnectionAsync(PlatformConfig config, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ConnectionTestResult { Success = true, Message = "测试平台连通" });

        public InboundMessage? ParseInbound(PlatformConfig config, string payload, IReadOnlyDictionary<string, string>? headers = null) => null;

        public string BuildWebhookResponse(PlatformConfig config, InboundMessage? message, string replyText = "") => string.Empty;
    }

    private sealed class MaintenanceScenario : INotificationScenario
    {
        public string Key => "system.maintenance";
        public string DisplayName => "维护提醒";
        public string Description => "测试自定义场景扩展";
        public NotificationMessage Build(IReadOnlyDictionary<string, object?> data) => new()
        {
            ScenarioKey = Key,
            Title = "维护提醒",
            Body = "系统将于今晚维护",
            Severity = NotificationSeverity.Warning
        };
    }

    private static List<Question> BuildBenchmarkQuestions(out List<List<string>> answers, out double[] expected)
    {
        var questions = new List<Question>
        {
            new() { Id = "b1", Type = QuestionType.SingleChoice, Stem = "1+1=?", Answer = "B", Score = 2, Options = { new QuestionOption { Label = "A", Text = "1" }, new QuestionOption { Label = "B", Text = "2" } } },
            new() { Id = "b2", Type = QuestionType.SingleChoice, Stem = "2+2=?", Answer = "C", Score = 2, Options = { new QuestionOption { Label = "A", Text = "2" }, new QuestionOption { Label = "C", Text = "4" } } },
            new() { Id = "b3", Type = QuestionType.MultipleChoice, Stem = "偶数有?", Answer = "ABD", Score = 3 },
            new() { Id = "b4", Type = QuestionType.MultipleChoice, Stem = "质数有?", Answer = "ABC", Score = 3 },
            new() { Id = "b5", Type = QuestionType.TrueFalse, Stem = "地球是圆的", Answer = "A", Score = 1 },
            new() { Id = "b6", Type = QuestionType.TrueFalse, Stem = "太阳从西边升起", Answer = "B", Score = 1 },
            new() { Id = "b7", Type = QuestionType.FillBlank, Stem = "中国首都是____", Blanks = { new List<string> { "北京", "北京市" } }, Score = 2 },
            new() { Id = "b8", Type = QuestionType.FillBlank, Stem = "一周有____天，一年有____季", Blanks = { new List<string> { "7", "七" }, new List<string> { "4", "四" } }, Score = 4 },
            new() { Id = "b9", Type = QuestionType.FillBlank, Stem = "域名解析服务缩写是____", Blanks = { new List<string> { "DNS" } }, Score = 2 },
            MakeShortAnswerQuestion("b10", 9),
            new() { Id = "b11", Type = QuestionType.ShortAnswer, Stem = "列出三个要点", ReferenceAnswer = "甲；乙；丙", Keywords = new List<string> { "甲", "乙", "丙" }, Score = 6 },
            new() { Id = "b12", Type = QuestionType.ShortAnswer, Stem = "列出三个要点", ReferenceAnswer = "甲；乙；丙", Keywords = new List<string> { "甲", "乙", "丙" }, Score = 6 }
        };
        answers = new List<List<string>>
        {
            new() { "B" },
            new() { "A" },
            new() { "DBA" },
            new() { "AB" },
            new() { "A" },
            new() { "A" },
            new() { "北京市" },
            new() { "七", "" },
            new() { "dns" },
            new() { "计算机病毒具有传染性、潜伏性和破坏性，可以安装杀毒软件并定期备份数据。" },
            new() { "甲、乙、丙" },
            new() { "甲" }
        };
        expected = new[] { 2d, 0d, 3d, 0d, 1d, 0d, 2d, 2d, 2d, 7.5d, 6d, 2d };
        return questions;
    }

    // ───────────────────────── AI 智能判题助手测试 ─────────────────────────

    private static void TestAiGradingAssistant()
    {
        Section("AI 智能判题助手");
        var shortQ = MakeShortAnswerQuestion();
        var fullAnswer = "计算机病毒具有传染性、潜伏性和破坏性，可以安装杀毒软件并定期备份数据。";

        // 1. 本地规则基线
        var ruleAssistant = new AiGradingAssistant(new AiGradingConfig { Mode = AiGradingMode.RuleBased });
        var ruleResult = ruleAssistant.GradeQuestionAsync(shortQ, new List<string> { fullAnswer }).GetAwaiter().GetResult();
        Check(Math.Abs(ruleResult.EarnedScore - 7.5) < 0.001 && ruleResult.IsPartial && ruleResult.GradingProvider == "rule" && !ruleResult.UsedAi,
            "规则判题：简答命中 5/6 关键词得 7.5 分且来源为 rule");
        Check(ruleResult.Feedback.Contains("关键词命中 5 / 6") && ruleResult.Feedback.Contains("安全补丁"),
            "规则判题生成详细反馈并指出未命中要点");

        var choiceQ = new Question
        {
            Id = "choice-1",
            Type = QuestionType.SingleChoice,
            Stem = "下列属于输出设备的是（ ）",
            Options = { new QuestionOption { Label = "A", Text = "键盘" }, new QuestionOption { Label = "B", Text = "显示器" } },
            Answer = "B",
            Score = 2
        };
        var wrongChoice = ruleAssistant.GradeQuestionAsync(choiceQ, new List<string> { "A" }).GetAwaiter().GetResult();
        Check(wrongChoice.EarnedScore == 0 && !wrongChoice.IsCorrect && wrongChoice.Feedback.Contains("回答错误") && wrongChoice.Feedback.Contains("显示器"),
            "客观题答错判 0 分并给出正确答案反馈");
        var rightChoice = ruleAssistant.GradeQuestionAsync(choiceQ, new List<string> { "B" }).GetAwaiter().GetResult();
        Check(Math.Abs(rightChoice.EarnedScore - 2) < 0.001 && rightChoice.IsCorrect && rightChoice.Feedback.Contains("回答正确"),
            "客观题答对得满分并生成肯定反馈");

        var fillQ = new Question
        {
            Id = "fill-1",
            Type = QuestionType.FillBlank,
            Stem = "一周有____天，一年有____季",
            Blanks = { new List<string> { "7", "七" }, new List<string> { "4", "四" } },
            Score = 4
        };
        var partialFill = ruleAssistant.GradeQuestionAsync(fillQ, new List<string> { "七", "" }).GetAwaiter().GetResult();
        Check(Math.Abs(partialFill.EarnedScore - 2) < 0.001 && partialFill.IsPartial && partialFill.Feedback.Contains("部分作答正确"),
            "填空题按空给分并给出逐空检查提示");

        // 2. AI 语义判题成功（Mock OpenAI 兼容接口）
        var aiConfig = new AiGradingConfig
        {
            Mode = AiGradingMode.OpenAiCompatible,
            Endpoint = "https://ai.example.test/v1",
            ApiKey = "sk-test",
            Model = "quiz-model",
            TimeoutSeconds = 2,
            MaxRetries = 1,
            RetryBaseDelayMs = 1,
            UseAiForSubjective = true
        };
        var successHandler = new StubHttpMessageHandler((req, ct) =>
            Task.FromResult(ChatCompletionResponse("{\"score\": 8.5, \"confidence\": 0.92, \"feedback\": \"要点较完整，但缺少安全补丁相关说明。\"}")));
        using var successHttp = CreateStubHttpClient(successHandler);
        var aiAssistant = new AiGradingAssistant(aiConfig, successHttp);
        var aiResult = aiAssistant.GradeQuestionAsync(shortQ, new List<string> { fullAnswer }).GetAwaiter().GetResult();
        Check(Math.Abs(aiResult.EarnedScore - 8.5) < 0.001 && aiResult.IsPartial && aiResult.UsedAi &&
              aiResult.GradingProvider == "openai-compatible" && aiResult.GradingConfidence > 0.9 &&
              aiResult.Feedback.Contains("安全补丁"),
            "AI 语义判题返回评分、置信度与详细点评");
        var aiReq = successHandler.Requests[0];
        Check(successHandler.Requests.Count == 1 && aiReq.Method == "POST" && aiReq.Url == "https://ai.example.test/v1/chat/completions",
            "AI 请求地址按 Endpoint 拼接 /chat/completions");
        Check(aiReq.Headers.TryGetValue("Authorization", out var authHeader) && authHeader == "Bearer sk-test",
            "AI 请求携带 Bearer ApiKey");
        Check(aiReq.Body.Contains("quiz-model") && aiReq.Body.Contains("计算机病毒") && aiReq.Body.Contains("传染性") && aiReq.Body.Contains("json"),
            "AI 请求体包含模型、题干、学生作答与 JSON 约束");
        Check(aiResult.GradingElapsedMs < 1000, $"AI 判题耗时记录在预期内（{aiResult.GradingElapsedMs} ms）");

        // 3. 分值越界自动约束
        var clampHighHandler = new StubHttpMessageHandler((req, ct) =>
            Task.FromResult(ChatCompletionResponse("{\"score\": 999, \"confidence\": 0.9, \"feedback\": \"满分\"}")));
        using var clampHighHttp = CreateStubHttpClient(clampHighHandler);
        var clampedHigh = new AiGradingAssistant(aiConfig, clampHighHttp).GradeQuestionAsync(shortQ, new List<string> { fullAnswer }).GetAwaiter().GetResult();
        Check(Math.Abs(clampedHigh.EarnedScore - 9) < 0.001 && clampedHigh.IsCorrect && !clampedHigh.IsPartial,
            "AI 返回超满分时约束到题目满分并标记正确");
        var clampLowHandler = new StubHttpMessageHandler((req, ct) =>
            Task.FromResult(ChatCompletionResponse("{\"score\": -3, \"confidence\": 0.9, \"feedback\": \"不得分\"}")));
        using var clampLowHttp = CreateStubHttpClient(clampLowHandler);
        var clampedLow = new AiGradingAssistant(aiConfig, clampLowHttp).GradeQuestionAsync(shortQ, new List<string> { fullAnswer }).GetAwaiter().GetResult();
        Check(clampedLow.EarnedScore == 0 && !clampedLow.IsCorrect && !clampedLow.IsPartial,
            "AI 返回负分时约束为 0 分");

        // 4. 低置信度回退规则判分
        var lowConfidenceHandler = new StubHttpMessageHandler((req, ct) =>
            Task.FromResult(ChatCompletionResponse("{\"score\": 9, \"confidence\": 0.2, \"feedback\": \"不确定\"}")));
        using var lowConfidenceHttp = CreateStubHttpClient(lowConfidenceHandler);
        var lowConfidence = new AiGradingAssistant(aiConfig, lowConfidenceHttp).GradeQuestionAsync(shortQ, new List<string> { fullAnswer }).GetAwaiter().GetResult();
        Check(Math.Abs(lowConfidence.EarnedScore - 7.5) < 0.001 && !lowConfidence.UsedAi &&
              lowConfidence.GradingProvider == "rule-fallback" && lowConfidence.FallbackError.Contains("置信度"),
            "AI 置信度不足时自动回退本地规则判分");

        // 5. 非法响应回退
        var malformedHandler = new StubHttpMessageHandler((req, ct) =>
            Task.FromResult(ChatCompletionResponse("not a json object")));
        using var malformedHttp = CreateStubHttpClient(malformedHandler);
        var malformed = new AiGradingAssistant(aiConfig, malformedHttp).GradeQuestionAsync(shortQ, new List<string> { fullAnswer }).GetAwaiter().GetResult();
        Check(Math.Abs(malformed.EarnedScore - 7.5) < 0.001 && !malformed.UsedAi &&
              malformed.GradingProvider == "rule-fallback" && malformed.FallbackError.Length > 0,
            "AI 响应非法时安全回退规则判分");

        // 6. 瞬态 HTTP 错误重试成功
        var retryCount = 0;
        var transientHandler = new StubHttpMessageHandler((req, ct) =>
        {
            var n = Interlocked.Increment(ref retryCount);
            if (n == 1) return Task.FromResult(JsonResponse("{\"error\":\"busy\"}", HttpStatusCode.ServiceUnavailable));
            return Task.FromResult(ChatCompletionResponse("{\"score\": 9, \"confidence\": 0.95, \"feedback\": \"重试后判题成功\"}"));
        });
        using var transientHttp = CreateStubHttpClient(transientHandler);
        var retried = new AiGradingAssistant(aiConfig, transientHttp).GradeQuestionAsync(shortQ, new List<string> { fullAnswer }).GetAwaiter().GetResult();
        Check(retried.UsedAi && Math.Abs(retried.EarnedScore - 9) < 0.001 && transientHandler.Requests.Count == 2,
            "AI 接口 503 瞬态错误自动重试并成功判题");

        // 7. 持续 500 重试耗尽后回退
        var failingHandler = new StubHttpMessageHandler((req, ct) =>
            Task.FromResult(JsonResponse("{\"error\":\"server error\"}", HttpStatusCode.InternalServerError)));
        using var failingHttp = CreateStubHttpClient(failingHandler);
        var exhausted = new AiGradingAssistant(aiConfig, failingHttp).GradeQuestionAsync(shortQ, new List<string> { fullAnswer }).GetAwaiter().GetResult();
        Check(!exhausted.UsedAi && exhausted.GradingProvider == "rule-fallback" &&
              failingHandler.Requests.Count == 2 && Math.Abs(exhausted.EarnedScore - 7.5) < 0.001,
            "AI 持续 500 重试耗尽后回退规则判分");

        // 8. 超时快速回退，保证响应延迟
        var timeoutConfig = aiConfig.Clone();
        timeoutConfig.TimeoutSeconds = 0.05;
        timeoutConfig.MaxRetries = 2;
        var slowHandler = new StubHttpMessageHandler(async (req, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return ChatCompletionResponse("{\"score\": 9, \"confidence\": 0.9, \"feedback\": \"太慢\"}");
        });
        using var slowHttp = CreateStubHttpClient(slowHandler);
        var swTimeout = Stopwatch.StartNew();
        var timedOut = new AiGradingAssistant(timeoutConfig, slowHttp).GradeQuestionAsync(shortQ, new List<string> { fullAnswer }).GetAwaiter().GetResult();
        swTimeout.Stop();
        Check(!timedOut.UsedAi && timedOut.GradingProvider == "rule-fallback" && timedOut.FallbackError.Contains("超时") &&
              swTimeout.ElapsedMilliseconds < 1000 && slowHandler.Requests.Count == 1,
            $"AI 超时在预期延迟内回退规则判分（{swTimeout.ElapsedMilliseconds} ms，请求 {slowHandler.Requests.Count} 次）");

        // 9. AI 语义判分修正规则关键词漏判
        var paraphrase = "病毒会传染、潜伏并破坏文件，应装杀毒软件和定期备份，及时打补丁。";
        var semanticHandler = new StubHttpMessageHandler((req, ct) =>
            Task.FromResult(ChatCompletionResponse("{\"score\": 9, \"confidence\": 0.95, \"feedback\": \"语义完整，覆盖病毒特点与防护措施。\"}")));
        using var semanticHttp = CreateStubHttpClient(semanticHandler);
        var semanticAssistant = new AiGradingAssistant(aiConfig, semanticHttp);
        var ruleParaphrase = ruleAssistant.GradeQuestionAsync(shortQ, new List<string> { paraphrase }).GetAwaiter().GetResult();
        var aiParaphrase = semanticAssistant.GradeQuestionAsync(shortQ, new List<string> { paraphrase }).GetAwaiter().GetResult();
        Check(ruleParaphrase.EarnedScore < 9 && aiParaphrase.UsedAi && Math.Abs(aiParaphrase.EarnedScore - 9) < 0.001,
            "AI 语义判题可修正同义表述导致的关键词漏判");

        // 10. 整卷 AI 增强与汇总刷新
        var bank = new QuestionBank { Title = "AI 判题测试卷" };
        bank.Questions.Add(shortQ);
        bank.Questions.Add(choiceQ);
        var session = new QuizSession { BankId = bank.Id };
        session.Answers[shortQ.Id] = new List<string> { paraphrase };
        session.Answers[choiceQ.Id] = new List<string> { "B" };
        var report = semanticAssistant.GradeReportAsync(bank, session).GetAwaiter().GetResult();
        Check(report.Results.Count == 2 && Math.Abs(report.TotalScore - 11) < 0.001 && Math.Abs(report.MaxScore - 11) < 0.001,
            "整卷 AI 增强后总分与满分正确汇总（11/11）");
        Check(report.Results[0].UsedAi && report.Results[0].Feedback.Contains("语义完整") && report.Results[0].Keywords.Count == 6,
            "整卷报告保留关键词明细并写入 AI 点评");
        Check(report.CorrectCount == 2 && report.WrongCount == 0 && Math.Abs(report.ScoreRate - 1) < 0.001,
            "整卷报告统计字段在 AI 增强后刷新正确");

        // 11. 规则引擎判题准确率与延迟基准
        var benchmark = BuildBenchmarkQuestions(out var benchmarkAnswers, out var expected);
        var benchmarkAssistant = new AiGradingAssistant(new AiGradingConfig { Mode = AiGradingMode.RuleBased });
        var matches = 0;
        var swBench = Stopwatch.StartNew();
        for (var i = 0; i < benchmark.Count; i++)
        {
            var graded = benchmarkAssistant.GradeQuestionAsync(benchmark[i], benchmarkAnswers[i]).GetAwaiter().GetResult();
            if (Math.Abs(graded.EarnedScore - expected[i]) < 0.001 && graded.Feedback.Length > 0) matches++;
        }
        swBench.Stop();
        var accuracy = (double)matches / benchmark.Count;
        var avgLatency = swBench.Elapsed.TotalMilliseconds / benchmark.Count;
        Check(accuracy >= 0.95, $"规则判题基准准确率 {accuracy:P1}（{matches}/{benchmark.Count}）达到可用标准");
        Check(avgLatency < 50, $"规则判题平均响应延迟 {avgLatency:0.00} ms 符合预期");
        Check(benchmark.All(q => q.Score > 0) && matches == benchmark.Count, "全部基准题目分值映射准确");
    }

    // ───────────────────────── 社交平台接入测试 ─────────────────────────

    private static void TestPlatformIntegrations()
    {
        Section("第三方社交平台接入");
        var handler = new StubHttpMessageHandler((req, ct) =>
        {
            if (req.Url.Contains("api.telegram.org"))
            {
                if (req.Url.EndsWith("/getMe"))
                    return Task.FromResult(JsonResponse("{\"ok\":true,\"result\":{\"username\":\"quizkit_bot\"}}"));
                if (req.Url.EndsWith("/sendMessage"))
                    return Task.FromResult(JsonResponse("{\"ok\":true,\"result\":{\"message_id\":42}}"));
            }
            if (req.Url.Contains("qq.example.test"))
            {
                if (req.Url.EndsWith("/token"))
                    return Task.FromResult(JsonResponse("{\"access_token\":\"auto-token\",\"expires_in\":7200}"));
                if (req.Url.Contains("/messages"))
                    return Task.FromResult(JsonResponse("{\"id\":\"qq-msg-1\"}"));
                if (req.Url.EndsWith("/users/@me"))
                    return Task.FromResult(JsonResponse("{\"username\":\"qqbot\"}"));
            }
            if (req.Url.Contains("wx.example.test"))
            {
                if (req.Url.Contains("/cgi-bin/token"))
                    return Task.FromResult(JsonResponse("{\"access_token\":\"wx-token\",\"expires_in\":7200}"));
                if (req.Url.Contains("/cgi-bin/message/custom/send"))
                    return Task.FromResult(JsonResponse("{\"errcode\":0,\"errmsg\":\"ok\",\"msgid\":1001}"));
            }
            if (req.Url.Contains("wx-bad.example.test"))
            {
                if (req.Url.Contains("/cgi-bin/token"))
                    return Task.FromResult(JsonResponse("{\"errcode\":40013,\"errmsg\":\"invalid appid\"}"));
            }
            return Task.FromResult(JsonResponse("{}", HttpStatusCode.NotFound));
        });
        using var http = CreateStubHttpClient(handler);
        var registry = PlatformRegistry.CreateDefault(http);
        Check(registry.Descriptors.Count == 3 &&
              registry.Descriptors.Any(d => d.PlatformId == PlatformIds.Telegram) &&
              registry.Descriptors.Any(d => d.PlatformId == PlatformIds.QQ) &&
              registry.Descriptors.Any(d => d.PlatformId == PlatformIds.WeChatOfficialAccount),
            "平台注册表内置 Telegram / QQ / 微信公众号");

        // Telegram
        var tg = registry.Get(PlatformIds.Telegram)!;
        var tgConfig = new PlatformConfig { PlatformId = PlatformIds.Telegram, Enabled = true };
        tgConfig.Set("botToken", "123:ABC");
        tgConfig.Set("chatId", "-1001");
        var tgSend = tg.SendAsync(tgConfig, new OutboundMessage { Title = "测试通知", Content = "你好" }).GetAwaiter().GetResult();
        Check(tgSend.Success && tgSend.PlatformMessageId == "42", "Telegram 发送成功并解析 message_id");
        var tgReq = handler.Requests.Last();
        Check(tgReq.Method == "POST" && tgReq.Url == "https://api.telegram.org/bot123:ABC/sendMessage",
            "Telegram 请求地址与 Bot Token 拼接正确");
        using (var tgDoc = JsonDocument.Parse(tgReq.Body))
        {
            Check(tgDoc.RootElement.GetProperty("chat_id").GetString() == "-1001" &&
                  tgDoc.RootElement.GetProperty("text").GetString()!.Contains("测试通知") &&
                  tgDoc.RootElement.GetProperty("text").GetString()!.Contains("你好"),
                "Telegram 请求体包含目标 Chat ID 与标题正文");
        }
        var tgConn = tg.TestConnectionAsync(tgConfig).GetAwaiter().GetResult();
        Check(tgConn.Success && tgConn.Message.Contains("quizkit_bot"), "Telegram 连通性测试返回 Bot 信息");
        var tgInbound = tg.ParseInbound(tgConfig, "{\"update_id\":1,\"message\":{\"message_id\":7,\"from\":{\"id\":99,\"username\":\"alice\"},\"chat\":{\"id\":-1001},\"text\":\"查询成绩\"}}");
        Check(tgInbound is not null && tgInbound.PlatformId == PlatformIds.Telegram && tgInbound.SenderId == "99" &&
              tgInbound.Content == "查询成绩" && tgInbound.MessageId == "7",
            "Telegram 入站消息解析为标准 InboundMessage");

        // QQ
        var qq = registry.Get(PlatformIds.QQ)!;
        var qqConfig = new PlatformConfig { PlatformId = PlatformIds.QQ, Enabled = true };
        qqConfig.Set("appId", "app");
        qqConfig.Set("appSecret", "sec");
        qqConfig.Set("accessToken", "tok");
        qqConfig.Set("targetType", "group");
        qqConfig.Set("targetId", "G123");
        qqConfig.Set("baseUrl", "https://qq.example.test");
        var qqSend = qq.SendAsync(qqConfig, new OutboundMessage { Title = "QQ通知", Content = "成绩已生成" }).GetAwaiter().GetResult();
        Check(qqSend.Success && qqSend.PlatformMessageId == "qq-msg-1", "QQ 机器人发送成功并解析消息 ID");
        var qqReq = handler.Requests.Last();
        Check(qqReq.Url == "https://qq.example.test/v2/groups/G123/messages" &&
              qqReq.Headers.TryGetValue("Authorization", out var qqAuth) && qqAuth == "QQBot tok",
            "QQ 群聊接口地址与 Authorization 头正确");
        Check(qqReq.Body.Contains("QQ通知") && qqReq.Body.Contains("成绩已生成"), "QQ 请求体包含通知内容");
        var qqConn = qq.TestConnectionAsync(qqConfig).GetAwaiter().GetResult();
        Check(qqConn.Success && qqConn.Message.Contains("qqbot"), "QQ 连通性测试通过");

        var qqAutoConfig = new PlatformConfig { PlatformId = PlatformIds.QQ, Enabled = true };
        qqAutoConfig.Set("appId", "app");
        qqAutoConfig.Set("appSecret", "sec");
        qqAutoConfig.Set("targetType", "user");
        qqAutoConfig.Set("targetId", "U1");
        qqAutoConfig.Set("baseUrl", "https://qq.example.test");
        qqAutoConfig.Set("tokenUrl", "https://qq.example.test/token");
        var tokenRequestsBefore = handler.Requests.Count(r => r.Url.EndsWith("/token"));
        var qqAuto1 = qq.SendAsync(qqAutoConfig, new OutboundMessage { Content = "自动令牌一" }).GetAwaiter().GetResult();
        var qqAuto2 = qq.SendAsync(qqAutoConfig, new OutboundMessage { Content = "自动令牌二" }).GetAwaiter().GetResult();
        var tokenRequestsAfter = handler.Requests.Count(r => r.Url.EndsWith("/token"));
        Check(qqAuto1.Success && qqAuto2.Success && tokenRequestsAfter - tokenRequestsBefore == 1,
            "QQ 未配置 AccessToken 时自动换取并缓存令牌");
        var qqInbound = qq.ParseInbound(qqConfig, "{\"t\":\"GROUP_AT_MESSAGE_CREATE\",\"d\":{\"id\":\"m1\",\"content\":\"/quiz\",\"author\":{\"id\":\"u1\"},\"group_openid\":\"G123\"}}");
        Check(qqInbound is not null && qqInbound.PlatformId == PlatformIds.QQ && qqInbound.SenderId == "u1" &&
              qqInbound.Content == "/quiz" && qqInbound.MessageId == "m1",
            "QQ 入站消息解析为标准 InboundMessage");

        // WeChat
        var wx = registry.Get(PlatformIds.WeChatOfficialAccount)!;
        var wxConfig = new PlatformConfig { PlatformId = PlatformIds.WeChatOfficialAccount, Enabled = true };
        wxConfig.Set("appId", "wx-app");
        wxConfig.Set("appSecret", "wx-sec");
        wxConfig.Set("openid", "o-user");
        wxConfig.Set("baseUrl", "https://wx.example.test");
        var wxTokenBefore = handler.Requests.Count(r => r.Url.Contains("wx.example.test/cgi-bin/token"));
        var wxSend = wx.SendAsync(wxConfig, new OutboundMessage { Title = "微信通知", Content = "判题完成" }).GetAwaiter().GetResult();
        var wxSend2 = wx.SendAsync(wxConfig, new OutboundMessage { Content = "第二条通知" }).GetAwaiter().GetResult();
        var wxTokenAfter = handler.Requests.Count(r => r.Url.Contains("wx.example.test/cgi-bin/token"));
        Check(wxSend.Success && wxSend2.Success && wxSend.PlatformMessageId == "1001",
            "微信公众号客服消息发送成功并解析 msgid");
        Check(wxTokenAfter - wxTokenBefore == 1, "微信公众号 access_token 自动获取并缓存复用");
        var wxSendReq = handler.Requests.First(r => r.Url.Contains("/cgi-bin/message/custom/send") && r.Body.Contains("判题完成"));
        Check(wxSendReq.Url.Contains("access_token=wx-token") &&
              wxSendReq.Body.Contains("\"touser\":\"o-user\"\") && wxSendReq.Body.Contains("判题完成"),
            "微信公众号请求携带 access_token、OpenID 与正文");
        var wxConn = wx.TestConnectionAsync(wxConfig).GetAwaiter().GetResult();
        Check(wxConn.Success, "微信公众号连通性测试通过");

        var wxXml = "<xml><ToUserName><![CDATA[gh_bot]]></ToUserName><FromUserName><![CDATA[o-user]]></FromUserName>"
            + "<CreateTime>1700000000</CreateTime><MsgType><![CDATA[text]]></MsgType><Content><![CDATA[你好]]></Content><MsgId>888</MsgId></xml>";
        var wxInbound = wx.ParseInbound(wxConfig, wxXml);
        Check(wxInbound is not null && wxInbound.SenderId == "o-user" && wxInbound.Content == "你好" &&
              wxInbound.MessageId == "888" && wxInbound.Metadata["toUser"] == "gh_bot",
            "微信公众号 XML 入站消息解析正确");
        var wxReply = wx.BuildWebhookResponse(wxConfig, wxInbound, "已收到：你好");
        Check(wxReply.Contains("<ToUserName><![CDATA[o-user]]></ToUserName>") &&
              wxReply.Contains("<FromUserName><![CDATA[gh_bot]]></FromUserName>") &&
              wxReply.Contains("已收到：你好"),
            "微信公众号 XML 回复报文生成正确");

        var wxBadConfig = new PlatformConfig { PlatformId = PlatformIds.WeChatOfficialAccount, Enabled = true };
        wxBadConfig.Set("appId", "bad");
        wxBadConfig.Set("appSecret", "bad");
        wxBadConfig.Set("openid", "o-user");
        wxBadConfig.Set("baseUrl", "https://wx-bad.example.test");
        var wxBadSend = wx.SendAsync(wxBadConfig, new OutboundMessage { Content = "失败测试" }).GetAwaiter().GetResult();
        Check(!wxBadSend.Success && !wxBadSend.Retryable && wxBadSend.Error.Contains("invalid appid"),
            "微信公众号凭据错误返回不可重试失败原因");

        // Webhook 处理器（标准化入站入口）
        var processor = new WebhookProcessor(registry);
        var received = new List<InboundMessage>();
        processor.MessageReceived += received.Add;
        var whTg = processor.Process(tgConfig, "{\"message\":{\"message_id\":9,\"from\":{\"id\":88,\"username\":\"bob\"},\"chat\":{\"id\":88},\"text\":\"hi\"}}");
        Check(whTg.Handled && whTg.Message is not null && received.Count == 1 && received[0].Content == "hi",
            "Webhook 处理器解析入站消息并触发 MessageReceived 事件");
        var whWx = processor.Process(wxConfig, wxXml, replyFactory: m => "已收到：" + m.Content);
        Check(whWx.Handled && whWx.ResponseBody.Contains("已收到：你好"), "Webhook 处理器为微信公众号生成同步回复 XML");
        var whUnknown = processor.Process(new PlatformConfig { PlatformId = "unknown-platform" }, "{}");
        Check(!whUnknown.Handled && whUnknown.Error is not null && whUnknown.Error.Contains("未注册"), "未注册平台的 Webhook 返回明确错误");

        // 平台扩展性：新增平台无需修改核心
        var custom = new FakeMessagingPlatform("custom-social");
        registry.Register(custom);
        Check(registry.TryGet("custom-social", out var resolved) && ReferenceEquals(resolved, custom) &&
              registry.Descriptors.Any(d => d.PlatformId == "custom-social"),
            "通过注册表扩展自定义平台成功");
    }

    // ───────────────────────── 通用消息通知模块测试 ─────────────────────────

    private static void TestNotificationModule()
    {
        Section("通用消息通知模块");
        var scenarios = NotificationScenarioRegistry.CreateDefault();
        Check(scenarios.All.Count == 3 &&
              scenarios.TryGet("grading.result", out _) &&
              scenarios.TryGet("system.status", out _) &&
              scenarios.TryGet("custom.message", out _),
            "通知场景注册表内置判题结果 / 系统状态 / 自定义消息");

        var fakeA = new FakeMessagingPlatform("fake-a", "平台A");
        var fakeB = new FakeMessagingPlatform("fake-b", "平台B");
        var registry = new PlatformRegistry().Register(fakeA).Register(fakeB);
        var configA = new PlatformConfig { PlatformId = "fake-a", DisplayName = "平台A", Enabled = true };
        var configB = new PlatformConfig { PlatformId = "fake-b", DisplayName = "平台B", Enabled = true };
        var logs = new List<NotificationDeliveryRecord>();
        var settings = new NotificationSettings { Enabled = true, MaxAttempts = 3, RetryBaseDelayMs = 10 };
        var service = new NotificationService(registry, scenarios, logs.Add);
        service.Configure(settings, new[] { configA, configB });

        // 自定义消息广播到所有已启用平台
        var customDispatch = service.NotifyCustomAsync("测试标题", "测试正文", NotificationSeverity.Info).GetAwaiter().GetResult();
        Check(!customDispatch.Skipped && customDispatch.Deliveries.Count == 2 && customDispatch.AllSucceeded,
            "自定义消息广播到全部已启用平台成功");
        Check(fakeA.Sent.Count == 1 && fakeA.Sent[0].Title == "测试标题" && fakeA.Sent[0].Content == "测试正文" &&
              fakeB.Sent.Count == 1,
            "自定义消息标题与正文正确送达各平台");
        Check(logs.Count == 2 && logs.All(l => l.Success && l.Attempts == 1 && l.ScenarioKey == NotificationScenarioKeys.CustomMessage),
            "投递记录写入成功状态与尝试次数");

        // 判题结果通知
        var report = new AttemptReport
        {
            BankTitle = "计算机基础",
            TotalScore = 73.5,
            MaxScore = 100,
            ScoreRate = 0.735,
            Accuracy = 19.0 / 27,
            QuestionCount = 27,
            CorrectCount = 19,
            PartialCount = 1,
            WrongCount = 7,
            UnansweredCount = 1,
            DurationSeconds = 725
        };
        var gradeDispatch = service.NotifyGradingResultAsync(report).GetAwaiter().GetResult();
        var gradeMessage = gradeDispatch.Message;
        Check(!gradeDispatch.Skipped && gradeDispatch.AllSucceeded &&
              gradeMessage.Title.Contains("判题结果通知") && gradeMessage.Title.Contains("计算机基础"),
            "判题结果通知生成并投递成功");
        Check(gradeMessage.Body.Contains("73.5 / 100") && gradeMessage.Body.Contains("73.5%") &&
              gradeMessage.Body.Contains("正确率") && gradeMessage.Body.Contains("全对 19 题") &&
              gradeMessage.Body.Contains("等级：合格") && gradeMessage.Severity == NotificationSeverity.Info,
            "判题结果通知正文包含得分、得分率、正确率与等级评语");
        Check(fakeA.Sent.Last().Content.Contains("计算机基础") && fakeB.Sent.Last().Content.Contains("73.5"),
            "判题结果通知正文实际送达平台");

        // 系统状态通知
        var statusDispatch = service.NotifySystemStatusAsync("通知服务", "正常", "运行良好").GetAwaiter().GetResult();
        Check(statusDispatch.Message.Title.Contains("系统状态通知 · 通知服务") &&
              statusDispatch.Message.Body.Contains("状态：正常") &&
              statusDispatch.Message.Body.Contains("详情：运行良好") &&
              statusDispatch.Message.Severity == NotificationSeverity.Success,
            "系统状态通知内容与严重级别正确");
        var errorStatus = service.NotifySystemStatusAsync("AI 判题", "异常", "接口超时").GetAwaiter().GetResult();
        Check(errorStatus.Message.Severity == NotificationSeverity.Error, "系统异常状态通知标记为 Error 级别");

        // 重试与指数退避
        var retryDelays = new List<TimeSpan>();
        var flaky = new FakeMessagingPlatform("flaky");
        flaky.Handler = (cfg, msg, call) => call <= 2
            ? MessageSendResult.Fail("临时失败 " + call, retryable: true)
            : MessageSendResult.Ok("flaky-ok");
        var retryRegistry = new PlatformRegistry().Register(flaky);
        var retryLogs = new List<NotificationDeliveryRecord>();
        var retryService = new NotificationService(retryRegistry, scenarios, retryLogs.Add,
            delay: (span, ct) => { retryDelays.Add(span); return Task.CompletedTask; });
        retryService.Configure(new NotificationSettings { Enabled = true, MaxAttempts = 3, RetryBaseDelayMs = 10 },
            new[] { new PlatformConfig { PlatformId = "flaky", Enabled = true } });
        var retryResult = retryService.NotifyCustomAsync("重试", "内容").GetAwaiter().GetResult();
        Check(retryResult.AllSucceeded && flaky.SendCalls == 3 && retryResult.Deliveries[0].Attempts == 3 &&
              retryLogs.Count == 1 && retryLogs[0].Success && retryLogs[0].PlatformMessageId == "flaky-ok",
            "瞬态失败自动重试并最终投递成功");
        Check(retryDelays.Count == 2 && Math.Abs(retryDelays[0].TotalMilliseconds - 10) < 0.01 &&
              Math.Abs(retryDelays[1].TotalMilliseconds - 20) < 0.01,
            "重试采用指数退避间隔（10ms → 20ms）");

        // 重试耗尽 + 平台失败隔离
        var failing = new FakeMessagingPlatform("always-fail");
        failing.Handler = (cfg, msg, call) => MessageSendResult.Fail("持续失败", retryable: true);
        var healthy = new FakeMessagingPlatform("healthy");
        var isolationRegistry = new PlatformRegistry().Register(failing).Register(healthy);
        var isolationService = new NotificationService(isolationRegistry, scenarios);
        isolationService.Configure(new NotificationSettings { Enabled = true, MaxAttempts = 2, RetryBaseDelayMs = 1 },
            new[]
            {
                new PlatformConfig { PlatformId = "always-fail", Enabled = true },
                new PlatformConfig { PlatformId = "healthy", Enabled = true }
            });
        var isolationResult = isolationService.NotifyCustomAsync("隔离测试", "正文").GetAwaiter().GetResult();
        Check(!isolationResult.Skipped && isolationResult.Deliveries.Count == 2 &&
              isolationResult.SuccessCount == 1 && isolationResult.FailureCount == 1,
            "单平台失败不影响其他平台投递（失败隔离）");
        var failRecord = isolationResult.Deliveries.First(d => d.PlatformId == "always-fail");
        var okRecord = isolationResult.Deliveries.First(d => d.PlatformId == "healthy");
        Check(!failRecord.Success && failRecord.Attempts == 2 && failRecord.Error.Contains("持续失败") &&
              okRecord.Success && okRecord.Attempts == 1,
            "重试耗尽记录失败原因与尝试次数，健康平台正常成功");

        // 不可重试失败只尝试一次
        var nonRetryable = new FakeMessagingPlatform("bad-config");
        nonRetryable.Handler = (cfg, msg, call) => MessageSendResult.Fail("配置错误", retryable: false);
        var nonRetryRegistry = new PlatformRegistry().Register(nonRetryable);
        var nonRetryService = new NotificationService(nonRetryRegistry, scenarios);
        nonRetryService.Configure(new NotificationSettings { Enabled = true, MaxAttempts = 5, RetryBaseDelayMs = 1 },
            new[] { new PlatformConfig { PlatformId = "bad-config", Enabled = true } });
        var nonRetryResult = nonRetryService.NotifyCustomAsync("不可重试", "正文").GetAwaiter().GetResult();
        Check(!nonRetryResult.AllSucceeded && nonRetryResult.Deliveries[0].Attempts == 1 && nonRetryable.SendCalls == 1,
            "不可重试错误立即结束且不浪费重试次数");

        // 开关与目标过滤
        var disabledService = new NotificationService(registry, scenarios);
        disabledService.Configure(new NotificationSettings { Enabled = false }, new[] { configA });
        var masterOff = disabledService.NotifyCustomAsync("关闭", "正文").GetAwaiter().GetResult();
        Check(masterOff.Skipped && masterOff.SkipReason.Contains("总开关"), "通知总开关关闭时跳过投递");

        var scenarioOffSettings = new NotificationSettings { Enabled = true };
        scenarioOffSettings.Scenarios[NotificationScenarioKeys.CustomMessage] = new ScenarioSubscription { Enabled = false };
        disabledService.Configure(scenarioOffSettings, new[] { configA });
        var scenarioOff = disabledService.NotifyCustomAsync("关闭", "正文").GetAwaiter().GetResult();
        Check(scenarioOff.Skipped && scenarioOff.SkipReason.Contains("已关闭"), "单个通知场景关闭时跳过投递");

        var noneEnabled = new NotificationService(registry, scenarios);
        noneEnabled.Configure(new NotificationSettings { Enabled = true },
            new[] { new PlatformConfig { PlatformId = "fake-a", Enabled = false } });
        var noTarget = noneEnabled.NotifyCustomAsync("无目标", "正文").GetAwaiter().GetResult();
        Check(noTarget.Skipped && noTarget.SkipReason.Contains("没有已启用"), "没有已启用平台时跳过并说明原因");

        var filterSettings = new NotificationSettings { Enabled = true };
        filterSettings.Scenarios[NotificationScenarioKeys.CustomMessage] = new ScenarioSubscription
        {
            Enabled = true,
            PlatformIds = new List<string> { "fake-b" }
        };
        var filterService = new NotificationService(registry, scenarios);
        filterService.Configure(filterSettings, new[] { configA, configB });
        var sentABefore = fakeA.Sent.Count;
        var sentBBefore = fakeB.Sent.Count;
        var filtered = filterService.NotifyCustomAsync("定向", "仅B").GetAwaiter().GetResult();
        Check(filtered.AllSucceeded && filtered.Deliveries.Count == 1 &&
              filtered.Deliveries[0].PlatformId == "fake-b" &&
              fakeA.Sent.Count == sentABefore && fakeB.Sent.Count == sentBBefore + 1,
            "场景订阅可按平台过滤投递目标");

        var overrideDispatch = filterService.PublishAsync(
            NotificationScenarioKeys.CustomMessage,
            new Dictionary<string, object?> { ["title"] = "覆盖目标", ["content"] = "仅A" },
            new NotificationPublishOptions { TargetPlatformIds = new List<string> { "fake-a" } }).GetAwaiter().GetResult();
        Check(overrideDispatch.AllSucceeded && overrideDispatch.Deliveries.Count == 1 &&
              overrideDispatch.Deliveries[0].PlatformId == "fake-a",
            "单次发布可覆盖目标平台列表");

        // 未注册场景 / 自定义场景扩展
        var unknownScenario = filterService.PublishAsync("not.registered", null).GetAwaiter().GetResult();
        Check(unknownScenario.Skipped && unknownScenario.SkipReason.Contains("未注册"), "未注册通知场景返回明确跳过原因");

        scenarios.Register(new MaintenanceScenario());
        var customScenarioDispatch = filterService.PublishAsync("system.maintenance", null).GetAwaiter().GetResult();
        Check(!customScenarioDispatch.Skipped && customScenarioDispatch.AllSucceeded &&
              customScenarioDispatch.Message.Title == "维护提醒" &&
              customScenarioDispatch.Message.Severity == NotificationSeverity.Warning,
            "运行时注册新通知场景即可投递，无需修改核心逻辑");

        // 配置与投递日志持久化
        var dir = Path.Combine(Path.GetTempPath(), "QuizKitIntegrationTests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AppStore(dir);
            var added = store.EnsurePlatformConfigs(IntegrationDefaults.BuiltInDescriptors);
            Check(added && store.PlatformConfigs.Count == 3 && store.PlatformConfigs.All(c => !c.Enabled),
                "首次启动自动补齐内置平台默认配置且默认关闭");
            Check(!store.EnsurePlatformConfigs(IntegrationDefaults.BuiltInDescriptors), "重复补齐不会新增重复配置");

            store.SaveAiGradingConfig(new AiGradingConfig
            {
                Mode = AiGradingMode.OpenAiCompatible,
                Endpoint = "https://api.example.test/v1",
                ApiKey = "sk-persist",
                Model = "persist-model",
                TimeoutSeconds = 3,
                MaxRetries = 2,
                UseAiForSubjective = true,
                MinimumConfidence = 0.6
            });

            var tgConfig = store.GetPlatformConfig(PlatformIds.Telegram)!;
            tgConfig.Enabled = true;
            tgConfig.Set("botToken", "persist-token");
            tgConfig.Set("chatId", "999");
            store.SavePlatformConfig(tgConfig);

            var persistSettings = new NotificationSettings { Enabled = true, MaxAttempts = 4, RetryBaseDelayMs = 50 };
            persistSettings.Scenarios[NotificationScenarioKeys.GradingResult] = new ScenarioSubscription
            {
                Enabled = true,
                PlatformIds = new List<string> { PlatformIds.Telegram }
            };
            store.SaveNotificationSettings(persistSettings);
            store.AddNotificationLog(new NotificationDeliveryRecord
            {
                ScenarioKey = NotificationScenarioKeys.GradingResult,
                Title = "判题结果通知",
                PlatformId = PlatformIds.Telegram,
                Success = true,
                Attempts = 2,
                PlatformMessageId = "persist-msg"
            });

            var reloaded = new AppStore(dir);
            Check(reloaded.GetAiGradingConfig().Mode == AiGradingMode.OpenAiCompatible &&
                  reloaded.GetAiGradingConfig().ApiKey == "sk-persist" &&
                  reloaded.GetAiGradingConfig().Model == "persist-model" &&
                  reloaded.GetAiGradingConfig().TimeoutSeconds == 3 &&
                  reloaded.GetAiGradingConfig().MinimumConfidence == 0.6,
                "AI 判题配置持久化并在重启后恢复");
            var reloadedTg = reloaded.GetPlatformConfig(PlatformIds.Telegram);
            Check(reloadedTg is not null && reloadedTg.Enabled && reloadedTg.Get("botToken") == "persist-token" &&
                  reloadedTg.Get("chatId") == "999",
                "社交平台配置持久化并在重启后恢复");
            Check(reloaded.GetNotificationSettings().MaxAttempts == 4 &&
                  reloaded.GetNotificationSettings().RetryBaseDelayMs == 50 &&
                  reloaded.GetNotificationSettings().GetSubscription(NotificationScenarioKeys.GradingResult).PlatformIds.Contains(PlatformIds.Telegram),
                "通知订阅与重试配置持久化并在重启后恢复");
            Check(reloaded.NotificationLog.Count == 1 && reloaded.NotificationLog[0].Success &&
                  reloaded.NotificationLog[0].PlatformMessageId == "persist-msg" &&
                  reloaded.NotificationLog[0].Attempts == 2,
                "通知投递日志持久化并在重启后恢复");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    // ───────────────────────── 端到端联调测试 ─────────────────────────

    private static void TestEndToEndIntegration()
    {
        Section("端到端联调（AI 判题 → 报告 → 社交平台通知）");
        var dir = Path.Combine(Path.GetTempPath(), "QuizKitE2ETests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new StubHttpMessageHandler((req, ct) =>
            {
                if (req.Url.Contains("ai.e2e.test"))
                    return Task.FromResult(ChatCompletionResponse("{\"score\": 9, \"confidence\": 0.95, \"feedback\": \"AI 点评：要点完整，表述准确。\"}"));
                if (req.Url.Contains("api.telegram.org") && req.Url.EndsWith("/sendMessage"))
                    return Task.FromResult(JsonResponse("{\"ok\":true,\"result\":{\"message_id\":501}}"));
                if (req.Url.Contains("api.weixin.qq.com/cgi-bin/token"))
                    return Task.FromResult(JsonResponse("{\"access_token\":\"e2e-token\",\"expires_in\":7200}"));
                if (req.Url.Contains("api.weixin.qq.com/cgi-bin/message/custom/send"))
                    return Task.FromResult(JsonResponse("{\"errcode\":0,\"errmsg\":\"ok\",\"msgid\":502}"));
                return Task.FromResult(JsonResponse("{}", HttpStatusCode.NotFound));
            });
            using var http = CreateStubHttpClient(handler);
            var registry = PlatformRegistry.CreateDefault(http);
            var store = new AppStore(dir);
            store.EnsurePlatformConfigs(registry.Descriptors);

            var tg = store.GetPlatformConfig(PlatformIds.Telegram)!;
            tg.Enabled = true;
            tg.Set("botToken", "e2e-token");
            tg.Set("chatId", "e2e-chat");
            store.SavePlatformConfig(tg);

            var wx = store.GetPlatformConfig(PlatformIds.WeChatOfficialAccount)!;
            wx.Enabled = true;
            wx.Set("appId", "e2e-app");
            wx.Set("appSecret", "e2e-secret");
            wx.Set("openid", "e2e-openid");
            store.SavePlatformConfig(wx);

            store.SaveAiGradingConfig(new AiGradingConfig
            {
                Enabled = true,
                Mode = AiGradingMode.OpenAiCompatible,
                Endpoint = "https://ai.e2e.test/v1",
                ApiKey = "e2e-key",
                Model = "e2e-model",
                TimeoutSeconds = 2,
                MaxRetries = 0,
                UseAiForSubjective = true
            });
            store.SaveNotificationSettings(new NotificationSettings { Enabled = true, MaxAttempts = 2, RetryBaseDelayMs = 1 });

            var assistant = new AiGradingAssistant(store.GetAiGradingConfig(), http);
            var bank = new QuestionBank { Title = "端到端联调试卷" };
            var shortQ = MakeShortAnswerQuestion("e2e-short", 9);
            var choiceQ = new Question
            {
                Id = "e2e-choice",
                Type = QuestionType.SingleChoice,
                Stem = "1+1=?",
                Options = { new QuestionOption { Label = "A", Text = "1" }, new QuestionOption { Label = "B", Text = "2" } },
                Answer = "B",
                Score = 2
            };
            bank.Questions.Add(shortQ);
            bank.Questions.Add(choiceQ);
            var session = new QuizSession { BankId = bank.Id, AccumulatedSeconds = 60 };
            session.Answers[shortQ.Id] = new List<string> { "病毒会传染、潜伏并破坏文件，应装杀毒软件和定期备份，及时打补丁。" };
            session.Answers[choiceQ.Id] = new List<string> { "B" };

            var report = assistant.GradeReportAsync(bank, session).GetAwaiter().GetResult();
            store.AddReport(report);
            Check(Math.Abs(report.TotalScore - 11) < 0.001 && report.Results[0].UsedAi &&
                  report.Results[0].Feedback.Contains("AI 点评"),
                "联调：AI 判题助手完成整卷评分并生成详细反馈");

            var notifications = new NotificationService(registry, NotificationScenarioRegistry.CreateDefault(), store.AddNotificationLog);
            notifications.Configure(store.GetNotificationSettings(), store.PlatformConfigs);
            var dispatch = notifications.NotifyGradingResultAsync(report).GetAwaiter().GetResult();
            Check(!dispatch.Skipped && dispatch.Deliveries.Count == 2 && dispatch.AllSucceeded,
                "联调：判题结果通知通过 Telegram 与微信公众号投递成功");

            var tgRequest = handler.Requests.Last(r => r.Url.Contains("api.telegram.org"));
            var wxRequest = handler.Requests.Last(r => r.Url.Contains("cgi-bin/message/custom/send"));
            Check(tgRequest.Url.Contains("bote2e-token/sendMessage") &&
                  tgRequest.Body.Contains("端到端联调试卷") && tgRequest.Body.Contains("11 / 11"),
                "联调：Telegram 收到包含题库与总分的判题结果");
            Check(wxRequest.Url.Contains("access_token=e2e-token") &&
                  wxRequest.Body.Contains("\"touser\":\"e2e-openid\"\") &&
                  wxRequest.Body.Contains("端到端联调试卷") && wxRequest.Body.Contains("11 / 11"),
                "联调：微信公众号收到包含题库与总分的判题结果");

            var statusDispatch = notifications.NotifySystemStatusAsync("QuizKit", "正常", "联调测试完成").GetAwaiter().GetResult();
            Check(statusDispatch.AllSucceeded && statusDispatch.Deliveries.Count == 2,
                "联调：系统状态通知同样复用已接入平台");

            var reloaded = new AppStore(dir);
            Check(reloaded.NotificationLog.Count == 4 && reloaded.NotificationLog.All(l => l.Success),
                "联调：4 条投递记录全部成功并已持久化");
            Check(reloaded.History.Count == 1 && reloaded.History[0].Results[0].UsedAi &&
                  reloaded.History[0].Results[0].Feedback.Contains("AI 点评"),
                "联调：含 AI 反馈的成绩报告持久化并可恢复");
            Check(reloaded.PlatformConfigs.Count(c => c.Enabled) == 2 &&
                  reloaded.GetAiGradingConfig().Mode == AiGradingMode.OpenAiCompatible,
                "联调：平台与 AI 配置在重启后保持可用");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }
}
