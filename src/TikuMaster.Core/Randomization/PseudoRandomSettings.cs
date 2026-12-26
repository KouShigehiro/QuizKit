namespace TikuMaster.Core.Randomization;

/// <summary>伪随机种子配置模式。</summary>
public enum RandomSeedMode
{
    /// <summary>全局统一种子：所有题目由同一主种子按题目 ID 派生各自的随机序列。</summary>
    Global = 0,

    /// <summary>单题独立种子：每道题可使用自己的种子，互不影响；未设置时按题目自动派生。</summary>
    PerQuestion = 1
}

/// <summary>题库级伪随机配置。默认关闭，关闭时完全保持原有题目内容与展示逻辑。</summary>
public sealed class PseudoRandomSettings
{
    public const long DefaultGlobalSeed = 20261222L;

    /// <summary>是否启用伪随机变式生成（默认关闭）。</summary>
    public bool Enabled { get; set; }

    public RandomSeedMode Mode { get; set; } = RandomSeedMode.Global;

    /// <summary>全局统一种子（非负整数）。</summary>
    public long GlobalSeed { get; set; } = DefaultGlobalSeed;

    public PseudoRandomSettings Clone() => new()
    {
        Enabled = Enabled,
        Mode = Mode,
        GlobalSeed = GlobalSeed
    };
}
