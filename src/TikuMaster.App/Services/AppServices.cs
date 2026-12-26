using System.IO;
using System.Net.Http;
using TikuMaster.Core.Ai;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Import;
using TikuMaster.Core.Integrations;
using TikuMaster.Core.Models;
using TikuMaster.Core.Notifications;
using TikuMaster.Core.Storage;

namespace TikuMaster.App.Services;

/// <summary>页面导航、弹窗与轻提示的宿主接口，由 MainWindow 实现。</summary>
public interface INavigationHost
{
    void Navigate(string page, object? parameter = null);
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "确定", string cancelText = "取消", bool danger = false);
    Task AlertAsync(string title, string message, string buttonText = "知道了");
    void ShowToast(string message, bool isError = false);
}

public sealed record ReportNavigation(AttemptReport Report, bool FromHistory);

/// <summary>离开页面前需要刷新的状态（例如答题页保存进度）。</summary>
public interface ILeavingAware
{
    void OnLeaving();
}

/// <summary>页面级键盘快捷键处理。</summary>
public interface IKeyHandler
{
    bool HandlePreviewKey(System.Windows.Input.KeyEventArgs e);
}

public sealed class AppServices
{
    public AppStore Store { get; }
    public DocxImportService Importer { get; }
    public GradingService Grader { get; }
    public INavigationHost Host { get; }
    public string SamplesDirectory { get; }

    public HttpClient Http { get; }
    public PlatformRegistry Platforms { get; }
    public NotificationScenarioRegistry Scenarios { get; }
    public AiGradingAssistant AiGrader { get; }
    public NotificationService Notifications { get; }
    public WebhookProcessor Webhooks { get; }

    public AppServices(AppStore store, INavigationHost host)
    {
        Store = store;
        Host = host;
        Importer = new DocxImportService();
        Grader = new GradingService();
        SamplesDirectory = Path.Combine(AppContext.BaseDirectory, "samples");

        Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        Platforms = PlatformRegistry.CreateDefault(Http);
        Scenarios = NotificationScenarioRegistry.CreateDefault();
        AiGrader = new AiGradingAssistant(store.GetAiGradingConfig(), Http);
        Notifications = new NotificationService(Platforms, Scenarios, record => store.AddNotificationLog(record));
        Webhooks = new WebhookProcessor(Platforms);
        ReloadIntegrationSettings();
    }

    /// <summary>从本地存储重新加载 AI、社交平台与通知配置（配置页保存后调用）。</summary>
    public void ReloadIntegrationSettings()
    {
        Store.EnsurePlatformConfigs(Platforms.Descriptors);
        AiGrader.UpdateConfig(Store.GetAiGradingConfig());
        Notifications.Configure(Store.GetNotificationSettings(), Store.PlatformConfigs);
    }

    public List<string> GetSampleFiles()
    {
        if (!Directory.Exists(SamplesDirectory)) return new List<string>();
        return Directory.GetFiles(SamplesDirectory, "*.docx").OrderBy(f => f).ToList();
    }

    public string? GetFlagshipSample()
    {
        var files = GetSampleFiles();
        return files.FirstOrDefault(f => Path.GetFileName(f).Contains("计算机基础")) ?? files.FirstOrDefault();
    }
}
