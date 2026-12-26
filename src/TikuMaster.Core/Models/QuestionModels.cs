using System.Text.Json.Serialization;
using TikuMaster.Core.Randomization;

namespace TikuMaster.Core.Models;

/// <summary>支持的题型。</summary>
public enum QuestionType
{
    SingleChoice = 0,
    MultipleChoice = 1,
    TrueFalse = 2,
    FillBlank = 3,
    ShortAnswer = 4
}

public static class QuestionTypeExtensions
{
    public static string ToDisplayName(this QuestionType type) => type switch
    {
        QuestionType.SingleChoice => "单选题",
        QuestionType.MultipleChoice => "多选题",
        QuestionType.TrueFalse => "判断题",
        QuestionType.FillBlank => "填空题",
        QuestionType.ShortAnswer => "简答题",
        _ => "题目"
    };

    public static string ToShortName(this QuestionType type) => type switch
    {
        QuestionType.SingleChoice => "单选",
        QuestionType.MultipleChoice => "多选",
        QuestionType.TrueFalse => "判断",
        QuestionType.FillBlank => "填空",
        QuestionType.ShortAnswer => "简答",
        _ => "题目"
    };

    /// <summary>
    /// 现实考试常规分值标准（单位：分/题）。
    /// 单选：职业资格考试常见 1 分，学科测验 2–3 分；多选：常见 2 分，部分试卷 3–4 分；
    /// 判断：常见 1 分，部分试卷 2 分；填空：按空计分，常见 1–2 分/空；
    /// 简答：按要点或关键词计分，常见 5–10 分。
    /// </summary>
    public static (double Min, double Default, double Max) ScoreRange(this QuestionType type) => type switch
    {
        QuestionType.SingleChoice => (1, 1, 3),
        QuestionType.MultipleChoice => (2, 2, 4),
        QuestionType.TrueFalse => (1, 1, 2),
        QuestionType.FillBlank => (1, 2, 4),
        QuestionType.ShortAnswer => (4, 5, 10),
        _ => (1, 2, 10)
    };

    /// <summary>未在文档中标注分值时，按现实考试常规标准取题型默认分值。</summary>
    public static double DefaultScore(this QuestionType type) => type.ScoreRange().Default;

    /// <summary>
    /// 按题型常规分值标准生成默认分值；填空题支持按空计分（每空 2 分，单题常规上限 4 分）。
    /// </summary>
    public static double DefaultScore(this QuestionType type, int blankCount)
    {
        if (type == QuestionType.FillBlank && blankCount > 1)
        {
            var range = type.ScoreRange();
            return Math.Clamp(2d * blankCount, range.Min, range.Max);
        }
        return type.DefaultScore();
    }

    /// <summary>将分值四舍五入到 0.5 分，并约束到该题型的常规分值区间。</summary>
    public static double NormalizeScore(this QuestionType type, double score)
    {
        var range = type.ScoreRange();
        var rounded = Math.Round(score * 2, MidpointRounding.AwayFromZero) / 2;
        return Math.Clamp(rounded, range.Min, range.Max);
    }

    /// <summary>判断分值是否落在该题型的常规分值区间内（支持 0.5 分步进）。</summary>
    public static bool IsConventionalScore(this QuestionType type, double score)
    {
        if (double.IsNaN(score) || double.IsInfinity(score) || score <= 0) return false;
        var range = type.ScoreRange();
        return score >= range.Min - 0.0001 && score <= range.Max + 0.0001 &&
               Math.Abs(score * 2 - Math.Round(score * 2)) < 0.0001;
    }
}

/// <summary>题目选项。</summary>
public sealed class QuestionOption
{
    /// <summary>选项字母（A、B、C…）。</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>选项内容。</summary>
    public string Text { get; set; } = string.Empty;
}

/// <summary>一道题目的完整结构化数据。</summary>
public sealed class Question
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>试卷中的原始题号。</summary>
    public int Number { get; set; }

    public QuestionType Type { get; set; }

    /// <summary>题干（已去除内联选项）。</summary>
    public string Stem { get; set; } = string.Empty;

    /// <summary>选项列表，仅选择题与判断题使用。</summary>
    public List<QuestionOption> Options { get; set; } = new();

    /// <summary>客观选择题 / 判断题的标准答案（大写选项字母，多选按字母排序）。</summary>
    public string Answer { get; set; } = string.Empty;

    /// <summary>填空题答案：外层为空格，内层为该空可接受的多种表述。</summary>
    public List<List<string>> Blanks { get; set; } = new();

    /// <summary>简答题参考答案。</summary>
    public string ReferenceAnswer { get; set; } = string.Empty;

    /// <summary>简答题评分关键词。</summary>
    public List<string> Keywords { get; set; } = new();

    /// <summary>题目解析（可为空）。</summary>
    public string Analysis { get; set; } = string.Empty;

    /// <summary>本题分值。</summary>
    public double Score { get; set; }

    /// <summary>所属大题名称（例如“一、单项选择题”）。</summary>
    public string SectionName { get; set; } = string.Empty;

    /// <summary>单题独立伪随机种子（可选；为空时按题目自动派生，不影响原题数据）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? RandomSeed { get; set; }

    [JsonIgnore]
    public bool IsObjective => Type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse or QuestionType.FillBlank;
}

/// <summary>一份导入后的题库。</summary>
public sealed class QuestionBank
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "未命名题库";
    public string SourceFile { get; set; } = string.Empty;
    public DateTime ImportedAtUtc { get; set; } = DateTime.UtcNow;
    public List<Question> Questions { get; set; } = new();

    /// <summary>题库级伪随机变式配置，默认关闭。</summary>
    public PseudoRandomSettings RandomSettings { get; set; } = new();

    [JsonIgnore]
    public double TotalScore => Questions.Sum(q => q.Score);

    [JsonIgnore]
    public int QuestionCount => Questions.Count;

    public Dictionary<QuestionType, int> CountByType()
    {
        var dict = new Dictionary<QuestionType, int>();
        foreach (var q in Questions)
        {
            dict.TryGetValue(q.Type, out var n);
            dict[q.Type] = n + 1;
        }
        return dict;
    }

    public string TypeSummary()
    {
        var counts = CountByType();
        if (counts.Count == 0) return "暂无题目";
        return string.Join(" · ", counts.OrderBy(k => k.Key).Select(k => $"{k.Key.ToShortName()} {k.Value}"));
    }
}

/// <summary>Word 导入结果：题库 + 容错提示。</summary>
public sealed class ImportResult
{
    public QuestionBank Bank { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

/// <summary>导入失败时抛出的业务异常，Message 可直接展示给用户。</summary>
public sealed class ImportException : Exception
{
    public ImportException(string message) : base(message) { }
    public ImportException(string message, Exception inner) : base(message, inner) { }
}
