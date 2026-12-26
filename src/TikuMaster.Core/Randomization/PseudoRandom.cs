using System.Text;

namespace TikuMaster.Core.Randomization;

/// <summary>
/// 确定性伪随机数生成器（SplitMix64）。相同种子在任意运行与平台上都会产生完全一致的序列，
/// 用于题目参数、选项顺序与内容变体的可复现生成。
/// </summary>
public sealed class PseudoRandom
{
    private ulong _state;

    public PseudoRandom(ulong seed)
    {
        Seed = seed;
        _state = seed;
    }

    public ulong Seed { get; }

    public ulong NextUInt64()
    {
        _state += 0x9E3779B97F4A7C15UL;
        var z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public uint NextUInt32() => (uint)(NextUInt64() >> 32);

    public bool NextBool() => (NextUInt64() & 1UL) != 0;

    /// <summary>返回 [0, 1) 均匀分布的浮点数。</summary>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));

    /// <summary>无偏返回 [minInclusive, maxExclusive) 内的整数。</summary>
    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), "上界必须大于下界。");
        return (int)NextInt64(minInclusive, maxExclusive);
    }

    /// <summary>无偏返回 [minInclusive, maxExclusive) 内的长整数。</summary>
    public long NextInt64(long minInclusive, long maxExclusive)
    {
        if (maxExclusive <= minInclusive)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), "上界必须大于下界。");
        var range = unchecked((ulong)maxExclusive - (ulong)minInclusive);
        if (range == 1) return minInclusive;
        if (range == 0)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), "区间跨度超出支持范围。");
        var threshold = (0UL - range) % range;
        ulong value;
        do
        {
            value = NextUInt64();
        } while (value < threshold);
        return unchecked(minInclusive + (long)(value % range));
    }

    /// <summary>使用 Fisher–Yates 算法原地洗牌，每种排列等概率。</summary>
    public void Shuffle<T>(IList<T> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = NextInt(0, i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    public T Pick<T>(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) throw new ArgumentException("集合不能为空。", nameof(items));
        return items[NextInt(0, items.Count)];
    }

    /// <summary>将主种子与稳定字符串键混合，派生出独立且可复现的子种子。</summary>
    public static ulong DeriveSeed(ulong masterSeed, string key)
    {
        key ??= string.Empty;
        var hash = 14695981039346656037UL;
        foreach (var b in Encoding.UTF8.GetBytes(key))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
        return Mix64(masterSeed ^ hash);
    }

    private static ulong Mix64(ulong value)
    {
        var z = value + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
