using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using TikuMaster.Core.Ai;
using TikuMaster.Core.Integrations;
using TikuMaster.Core.Models;
using TikuMaster.Core.Notifications;

namespace TikuMaster.Core.Storage;

/// <summary>
/// 本地题库、答题记录与进行中会话的持久化存储。
/// 数据默认保存在 %LocalAppData%\KouShigehiro\QuizKit\data\store.json，采用原子写入；
/// 首次启动若发现旧版 TikuMaster 数据目录，会自动复制到新目录以保留题库与记录。
/// </summary>
public sealed class AppStore
{
    private readonly object _gate = new();
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly bool _isDefaultDirectory;

    public string DataDirectory { get; }
    public string StorePath => Path.Combine(DataDirectory, "store.json");
    public AppData Data { get; private set; } = new();
    public string? LoadWarning { get; private set; }
    public string? LastSaveError { get; private set; }

    /// <summary>题库、历史或会话集合发生变化时触发。</summary>
    public event Action? Changed;

    public AppStore(string? dataDirectory = null)
    {
        _isDefaultDirectory = string.IsNullOrWhiteSpace(dataDirectory);
        DataDirectory = _isDefaultDirectory ? GetDefaultDataDirectory() : dataDirectory!;
        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter() }
        };
        Load();
    }

    public static string GetDefaultDataDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "KouShigehiro", "QuizKit", "data");
    }

    private void MigrateLegacyDefaultStore()
    {
        if (!_isDefaultDirectory || File.Exists(StorePath)) return;
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var legacyPath = Path.Combine(local, "KouShigehiro", "TikuMaster", "data", "store.json");
            if (!File.Exists(legacyPath)) return;
            Directory.CreateDirectory(DataDirectory);
            File.Copy(legacyPath, StorePath, true);
        }
        catch
        {
            // 旧数据迁移失败不影响新目录正常启动
        }
    }

    public IReadOnlyList<QuestionBank> Banks => Data.Banks;
    public IReadOnlyList<AttemptReport> History => Data.History;
    public IReadOnlyList<PlatformConfig> PlatformConfigs => Data.PlatformConfigs;
    public IReadOnlyList<NotificationDeliveryRecord> NotificationLog => Data.NotificationLog;

    public QuestionBank? GetBank(string bankId) => Data.Banks.FirstOrDefault(b => b.Id == bankId);

    // ───────────────────────── 集成与通知配置 ─────────────────────────

    public AiGradingConfig GetAiGradingConfig() => Data.AiGrading;

    public void SaveAiGradingConfig(AiGradingConfig config)
    {
        lock (_gate)
        {
            Data.AiGrading = config ?? new AiGradingConfig();
            Persist();
        }
        Changed?.Invoke();
    }

    public PlatformConfig? GetPlatformConfig(string platformId) =>
        Data.PlatformConfigs.FirstOrDefault(c => string.Equals(c.PlatformId, platformId, StringComparison.OrdinalIgnoreCase));

    public void SavePlatformConfig(PlatformConfig config)
    {
        if (config is null) return;
        lock (_gate)
        {
            var index = Data.PlatformConfigs.FindIndex(c => string.Equals(c.Id, config.Id, StringComparison.Ordinal));
            if (index >= 0) Data.PlatformConfigs[index] = config;
            else Data.PlatformConfigs.Add(config);
            Persist();
        }
        Changed?.Invoke();
    }

    /// <summary>为所有已注册平台补齐默认配置（不覆盖已有配置），返回是否新增。</summary>
    public bool EnsurePlatformConfigs(IEnumerable<PlatformDescriptor> descriptors)
    {
        var added = false;
        lock (_gate)
        {
            foreach (var descriptor in descriptors ?? Enumerable.Empty<PlatformDescriptor>())
            {
                if (descriptor is null || string.IsNullOrWhiteSpace(descriptor.PlatformId)) continue;
                if (Data.PlatformConfigs.Any(c => string.Equals(c.PlatformId, descriptor.PlatformId, StringComparison.OrdinalIgnoreCase)))
                    continue;
                Data.PlatformConfigs.Add(IntegrationDefaults.CreateConfig(descriptor));
                added = true;
            }
            if (added) Persist();
        }
        if (added) Changed?.Invoke();
        return added;
    }

    public NotificationSettings GetNotificationSettings() => Data.Notifications;

    public void SaveNotificationSettings(NotificationSettings settings)
    {
        lock (_gate)
        {
            Data.Notifications = settings ?? new NotificationSettings();
            Persist();
        }
        Changed?.Invoke();
    }

    public void AddNotificationLog(NotificationDeliveryRecord record)
    {
        if (record is null) return;
        lock (_gate)
        {
            Data.NotificationLog.Insert(0, record);
            if (Data.NotificationLog.Count > 200)
                Data.NotificationLog.RemoveRange(200, Data.NotificationLog.Count - 200);
            Persist();
        }
    }

    public void ClearNotificationLog()
    {
        lock (_gate)
        {
            Data.NotificationLog.Clear();
            Persist();
        }
    }

    public void AddBank(QuestionBank bank)
    {
        lock (_gate)
        {
            Data.Banks.Insert(0, bank);
            Persist();
        }
        Changed?.Invoke();
    }

    public bool DeleteBank(string bankId)
    {
        bool removed;
        lock (_gate)
        {
            removed = Data.Banks.RemoveAll(b => b.Id == bankId) > 0;
            Data.ActiveSessions.Remove(bankId);
            if (removed) Persist();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    public QuizSession? GetActiveSession(string bankId)
    {
        return Data.ActiveSessions.TryGetValue(bankId, out var session) ? session : null;
    }

    public void SaveSession(QuizSession session)
    {
        session.UpdatedAtUtc = DateTime.UtcNow;
        lock (_gate)
        {
            Data.ActiveSessions[session.BankId] = session;
            Persist();
        }
    }

    public void RemoveSession(string bankId)
    {
        bool removed;
        lock (_gate)
        {
            removed = Data.ActiveSessions.Remove(bankId);
            if (removed) Persist();
        }
        if (removed) Changed?.Invoke();
    }

    public void AddReport(AttemptReport report)
    {
        lock (_gate)
        {
            Data.ActiveSessions.Remove(report.BankId);
            Data.History.Insert(0, report);
            if (Data.History.Count > 100)
                Data.History.RemoveRange(100, Data.History.Count - 100);
            Persist();
        }
        Changed?.Invoke();
    }

    public AttemptReport? GetReport(string reportId) => Data.History.FirstOrDefault(r => r.Id == reportId);

    public void DeleteReport(string reportId)
    {
        bool removed;
        lock (_gate)
        {
            removed = Data.History.RemoveAll(r => r.Id == reportId) > 0;
            if (removed) Persist();
        }
        if (removed) Changed?.Invoke();
    }

    public void ClearHistory()
    {
        lock (_gate)
        {
            Data.History.Clear();
            Persist();
        }
        Changed?.Invoke();
    }

    private void Load()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            MigrateLegacyDefaultStore();
            if (!File.Exists(StorePath))
            {
                Data = new AppData();
                return;
            }

            var json = File.ReadAllText(StorePath, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<AppData>(json, _jsonOptions);
            if (loaded is null)
            {
                Data = new AppData();
                return;
            }

            loaded.Banks ??= new List<QuestionBank>();
            loaded.History ??= new List<AttemptReport>();
            loaded.ActiveSessions ??= new Dictionary<string, QuizSession>();
            loaded.AiGrading ??= new AiGradingConfig();
            loaded.PlatformConfigs ??= new List<PlatformConfig>();
            loaded.Notifications ??= new NotificationSettings();
            loaded.NotificationLog ??= new List<NotificationDeliveryRecord>();
            // 清理不完整的旧数据，避免界面空引用
            loaded.Banks.RemoveAll(b => b is null || b.Questions is null);
            loaded.History.RemoveAll(r => r is null || r.Results is null);
            loaded.PlatformConfigs.RemoveAll(c => c is null || string.IsNullOrWhiteSpace(c.PlatformId));
            foreach (var config in loaded.PlatformConfigs)
                config.Settings ??= new Dictionary<string, string>();
            loaded.Notifications.Scenarios ??= new Dictionary<string, ScenarioSubscription>();
            loaded.NotificationLog.RemoveAll(r => r is null);
            Data = loaded;
        }
        catch (Exception ex)
        {
            LoadWarning = "本地数据文件读取失败，已备份原文件并重新初始化：" + ex.Message;
            try
            {
                if (File.Exists(StorePath))
                {
                    var backup = Path.Combine(DataDirectory, $"store.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                    File.Move(StorePath, backup, true);
                }
            }
            catch
            {
                // 备份失败不影响程序继续启动
            }
            Data = new AppData();
        }
    }

    private void Persist()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            var json = JsonSerializer.Serialize(Data, _jsonOptions);
            var temp = StorePath + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, StorePath, true);
            LastSaveError = null;
        }
        catch (Exception ex)
        {
            LastSaveError = ex.Message;
        }
    }
}
