namespace TikuMaster.Core.Integrations;

/// <summary>社交平台实现注册表。新增平台只需调用 Register，无需修改通知模块或核心逻辑。</summary>
public sealed class PlatformRegistry
{
    private readonly Dictionary<string, IMessagingPlatform> _platforms = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<PlatformDescriptor> Descriptors =>
        _platforms.Values.Select(p => p.Descriptor).OrderBy(d => d.DisplayName, StringComparer.Ordinal).ToList();

    public PlatformRegistry Register(IMessagingPlatform platform)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        var id = platform.Descriptor?.PlatformId;
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("平台描述缺少 PlatformId", nameof(platform));
        _platforms[id] = platform;
        return this;
    }

    public bool TryGet(string? platformId, out IMessagingPlatform platform)
    {
        platform = null!;
        if (string.IsNullOrWhiteSpace(platformId)) return false;
        return _platforms.TryGetValue(platformId.Trim(), out platform!);
    }

    public IMessagingPlatform? Get(string? platformId)
    {
        return TryGet(platformId, out var platform) ? platform : null;
    }

    public static PlatformRegistry CreateDefault(HttpClient? httpClient = null)
    {
        var http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        return new PlatformRegistry()
            .Register(new TelegramPlatform(http))
            .Register(new QQPlatform(http))
            .Register(new WeChatOfficialAccountPlatform(http));
    }
}
