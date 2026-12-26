using TikuMaster.Core.Models;

namespace TikuMaster.Core.Selection;

/// <summary>
/// 题组模块：大型题库按阈值切分后的独立展示单元。
/// 仅持有原题引用，不复制、不修改题目的题干、选项、答案、解析、分值等任何属性。
/// </summary>
public sealed class QuestionBatch
{
    internal QuestionBatch(int index, int startPosition, int endPosition, IReadOnlyList<Question> questions)
    {
        Index = index;
        StartPosition = startPosition;
        EndPosition = endPosition;
        Questions = questions;
    }

    /// <summary>从 0 开始的题组序号。</summary>
    public int Index { get; }

    /// <summary>从 1 开始的题组编号。</summary>
    public int Number => Index + 1;

    /// <summary>本组第一题在完整题库中的位置（从 1 开始）。</summary>
    public int StartPosition { get; }

    /// <summary>本组最后一题在完整题库中的位置（从 1 开始）。</summary>
    public int EndPosition { get; }

    /// <summary>本组题目（只读列表，顺序与原题库一致）。</summary>
    public IReadOnlyList<Question> Questions { get; }

    public int Count => Questions.Count;

    public double TotalScore
    {
        get
        {
            var total = 0.0;
            for (var i = 0; i < Questions.Count; i++) total += Questions[i].Score;
            return total;
        }
    }

    public string Title => $"题组 {Number}";
}

/// <summary>将题目列表按固定阈值自动拆分为多个独立的题组模块，默认单组不超过 50 题。</summary>
public static class QuestionBatchSplitter
{
    public const int DefaultBatchSize = 50;

    public static IReadOnlyList<QuestionBatch> Split(IReadOnlyList<Question>? questions, int batchSize = DefaultBatchSize)
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize), "单批次题量必须大于 0。");
        if (questions is null || questions.Count == 0)
            return Array.Empty<QuestionBatch>();

        var total = questions.Count;
        var batchCount = (total + batchSize - 1) / batchSize;
        var batches = new List<QuestionBatch>(batchCount);

        for (var offset = 0; offset < total; offset += batchSize)
        {
            var length = Math.Min(batchSize, total - offset);
            var slice = new Question[length];
            for (var i = 0; i < length; i++) slice[i] = questions[offset + i];
            batches.Add(new QuestionBatch(batches.Count, offset + 1, offset + length, slice));
        }

        return batches;
    }
}
