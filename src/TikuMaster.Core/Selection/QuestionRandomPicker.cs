using System.Security.Cryptography;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Selection;

/// <summary>随机抽题结果，保留原题引用及其全部属性不变。</summary>
public sealed class RandomDrawResult
{
    internal RandomDrawResult(
        IReadOnlyList<Question> questions,
        IReadOnlyList<int> sourceIndices,
        int requestedCount,
        int totalAvailable,
        bool fallbackToFullBank)
    {
        Questions = questions;
        SourceIndices = sourceIndices;
        RequestedCount = requestedCount;
        TotalAvailable = totalAvailable;
        FallbackToFullBank = fallbackToFullBank;
    }

    /// <summary>抽取出的题目（无重复），或降级时的全部题目。</summary>
    public IReadOnlyList<Question> Questions { get; }

    /// <summary>抽中题目在原题库中从 0 开始的下标，与 <see cref="Questions"/> 一一对应。</summary>
    public IReadOnlyList<int> SourceIndices { get; }

    public int RequestedCount { get; }

    public int ActualCount => Questions.Count;

    public int TotalAvailable { get; }

    /// <summary>当题库总数小于配置的抽题数量时自动降级为展示全部题目，此属性为 true。</summary>
    public bool FallbackToFullBank { get; }
}

/// <summary>
/// 随机抽题器：从完整题库中无重复、等概率地抽取指定数量的题目。
/// 采用部分 Fisher-Yates 洗牌，每个题目被抽中的概率相同；未提供随机源时使用密码学安全随机数。
/// </summary>
public static class QuestionRandomPicker
{
    public static RandomDrawResult Pick(IReadOnlyList<Question>? questions, int count, Random? random = null)
    {
        var total = questions?.Count ?? 0;

        if (count <= 0)
            return new RandomDrawResult(Array.Empty<Question>(), Array.Empty<int>(), count, total, false);

        if (questions is null || total == 0)
            return new RandomDrawResult(Array.Empty<Question>(), Array.Empty<int>(), count, 0, true);

        // 边界处理：题库总数小于抽题数量 → 自动降级为展示全部题目（保持原顺序）
        if (count > total)
        {
            var all = new Question[total];
            var allIndices = new int[total];
            for (var i = 0; i < total; i++)
            {
                all[i] = questions[i];
                allIndices[i] = i;
            }
            return new RandomDrawResult(all, allIndices, count, total, true);
        }

        // 部分 Fisher-Yates 洗牌：O(total) 初始化下标，O(count) 抽取，结果无重复且分布均匀
        var indices = new int[total];
        for (var i = 0; i < total; i++) indices[i] = i;

        var pickedQuestions = new Question[count];
        var pickedIndices = new int[count];
        for (var i = 0; i < count; i++)
        {
            var j = i + NextIndex(total - i, random);
            (indices[i], indices[j]) = (indices[j], indices[i]);
            pickedIndices[i] = indices[i];
            pickedQuestions[i] = questions[indices[i]];
        }

        return new RandomDrawResult(pickedQuestions, pickedIndices, count, total, false);
    }

    private static int NextIndex(int maxExclusive, Random? random)
    {
        return random is null ? RandomNumberGenerator.GetInt32(maxExclusive) : random.Next(maxExclusive);
    }
}
