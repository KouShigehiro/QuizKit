using TikuMaster.Core.Ai;
using TikuMaster.Core.Integrations;
using TikuMaster.Core.Notifications;

namespace TikuMaster.Core.Models;

/// <summary>本地存储的根对象。</summary>
public sealed class AppData
{
    public int Version { get; set; } = 1;
    public List<QuestionBank> Banks { get; set; } = new();
    public List<AttemptReport> History { get; set; } = new();
    public Dictionary<string, QuizSession> ActiveSessions { get; set; } = new();

    /// <summary>AI 智能判题助手配置。</summary>
    public AiGradingConfig AiGrading { get; set; } = new();

    /// <summary>第三方社交平台对接配置列表。</summary>
    public List<PlatformConfig> PlatformConfigs { get; set; } = new();

    /// <summary>通用消息通知配置。</summary>
    public NotificationSettings Notifications { get; set; } = new();

    /// <summary>最近的投递记录（新记录在前）。</summary>
    public List<NotificationDeliveryRecord> NotificationLog { get; set; } = new();
}
