using System.Text;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Import;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Notifications;

/// <summary>判题结果通知场景。</summary>
public sealed class GradingResultScenario : INotificationScenario
{
    public string Key => NotificationScenarioKeys.GradingResult;
    public string DisplayName => "判题结果通知";
    public string Description => "交卷并完成判分后，推送得分、正确率、等级评语等成绩摘要。";

    public NotificationMessage Build(IReadOnlyDictionary<string, object?> data)
    {
        if (data is null || !data.TryGetValue("report", out var raw) || raw is not AttemptReport report)
            throw new ArgumentException("判题结果通知缺少 report 数据");

        var grade = GradingService.GetGrade(report.ScoreRate);
        var title = string.IsNullOrWhiteSpace(report.BankTitle) ? "判题结果通知" : $"判题结果通知 · {report.BankTitle}";
        var sb = new StringBuilder();
        sb.AppendLine($"题库：{report.BankTitle}");
        sb.AppendLine($"得分：{TextNormalizer.FormatNumber(report.TotalScore)} / {TextNormalizer.FormatNumber(report.MaxScore)}（得分率 {FormatPercent(report.ScoreRate)}）");
        sb.AppendLine($"正确率：{FormatPercent(report.Accuracy)} · 全对 {report.CorrectCount} 题 · 部分得分 {report.PartialCount} 题 · 错误 {report.WrongCount} 题 · 未答 {report.UnansweredCount} 题");
        sb.AppendLine($"等级：{grade.Label} · {grade.Comment}");
        sb.Append($"用时：{FormatDuration(report.DurationSeconds)}");

        var severity = report.ScoreRate >= 0.8 ? NotificationSeverity.Success
            : report.ScoreRate >= 0.6 ? NotificationSeverity.Info
            : NotificationSeverity.Warning;

        return new NotificationMessage
        {
            ScenarioKey = Key,
            Title = title,
            Body = sb.ToString(),
            Severity = severity,
            Metadata =
            {
                ["reportId"] = report.Id,
                ["bankId"] = report.BankId,
                ["scoreRate"] = report.ScoreRate.ToString("0.####")
            }
        };
    }

    private static string FormatPercent(double rate) => Math.Round(Math.Clamp(rate, 0, 1) * 100, 1).ToString("0.#") + "%";

    private static string FormatDuration(double seconds)
    {
        var total = (int)Math.Max(0, Math.Round(seconds));
        var m = total / 60;
        var s = total % 60;
        return m > 0 ? $"{m} 分 {s} 秒" : $"{s} 秒";
    }
}

/// <summary>系统状态通知场景。</summary>
public sealed class SystemStatusScenario : INotificationScenario
{
    public string Key => NotificationScenarioKeys.SystemStatus;
    public string DisplayName => "系统状态通知";
    public string Description => "推送服务健康状态、组件异常或运行摘要等系统级消息。";

    public NotificationMessage Build(IReadOnlyDictionary<string, object?> data)
    {
        var component = ReadString(data, "component", "QuizKit");
        var status = ReadString(data, "status", "正常");
        var message = ReadString(data, "message", string.Empty);
        var timestamp = data is not null && data.TryGetValue("timestamp", out var ts) && ts is DateTime dt
            ? dt
            : DateTime.Now;

        var severity = status.Contains("异常", StringComparison.Ordinal) || status.Contains("故障", StringComparison.Ordinal) || status.Contains("error", StringComparison.OrdinalIgnoreCase)
            ? NotificationSeverity.Error
            : status.Contains("警告", StringComparison.Ordinal) || status.Contains("warn", StringComparison.OrdinalIgnoreCase)
                ? NotificationSeverity.Warning
                : NotificationSeverity.Success;

        var sb = new StringBuilder();
        sb.AppendLine($"组件：{component}");
        sb.AppendLine($"状态：{status}");
        if (!string.IsNullOrWhiteSpace(message)) sb.AppendLine($"详情：{message}");
        sb.Append($"时间：{timestamp:yyyy-MM-dd HH:mm:ss}");

        return new NotificationMessage
        {
            ScenarioKey = Key,
            Title = $"系统状态通知 · {component}",
            Body = sb.ToString(),
            Severity = severity,
            Metadata = { ["component"] = component, ["status"] = status }
        };
    }

    private static string ReadString(IReadOnlyDictionary<string, object?>? data, string key, string fallback)
    {
        if (data is not null && data.TryGetValue(key, out var value) && value is not null)
        {
            var text = value.ToString();
            if (!string.IsNullOrWhiteSpace(text)) return text!.Trim();
        }
        return fallback;
    }
}

/// <summary>自定义消息推送场景。</summary>
public sealed class CustomMessageScenario : INotificationScenario
{
    public string Key => NotificationScenarioKeys.CustomMessage;
    public string DisplayName => "自定义消息推送";
    public string Description => "向指定平台推送任意标题与正文内容，可用于人工通知或第三方系统联动。";

    public NotificationMessage Build(IReadOnlyDictionary<string, object?> data)
    {
        var title = data is not null && data.TryGetValue("title", out var t) && t is not null ? t.ToString()?.Trim() : null;
        if (string.IsNullOrWhiteSpace(title)) title = "自定义消息通知";
        var content = data is not null && data.TryGetValue("content", out var c) && c is not null ? c.ToString() ?? string.Empty : string.Empty;
        var severity = NotificationSeverity.Info;
        if (data is not null && data.TryGetValue("severity", out var s) && s is not null)
        {
            if (s is NotificationSeverity sev) severity = sev;
            else if (Enum.TryParse<NotificationSeverity>(s.ToString(), true, out var parsed)) severity = parsed;
        }

        return new NotificationMessage
        {
            ScenarioKey = Key,
            Title = title!,
            Body = content,
            Severity = severity
        };
    }
}
