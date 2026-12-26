using TikuMaster.Core.Models;

namespace TikuMaster.Core.Randomization;

/// <summary>
/// 一道题的展示变式。生成过程不会修改源题目；关闭伪随机时各字段与源题目完全一致。
/// </summary>
public sealed class QuestionVariant
{
    private static readonly IReadOnlyDictionary<string, string> EmptyVariables = new Dictionary<string, string>();
    private static readonly IReadOnlyList<string> EmptyWarnings = Array.Empty<string>();

    public Question Source { get; init; } = null!;

    public string QuestionId => Source.Id;

    public int Number { get; init; }
    public QuestionType Type { get; init; }
    public string Stem { get; set; } = string.Empty;
    public List<QuestionOption> Options { get; set; } = new();
    public string Answer { get; set; } = string.Empty;
    public List<List<string>> Blanks { get; set; } = new();
    public string ReferenceAnswer { get; set; } = string.Empty;
    public List<string> Keywords { get; set; } = new();
    public string Analysis { get; set; } = string.Empty;
    public double Score { get; init; }
    public string SectionName { get; set; } = string.Empty;

    /// <summary>生成时伪随机开关是否开启。</summary>
    public bool IsEnabled { get; init; }

    /// <summary>是否实际应用了变式（参数/内容变体、选项乱序、填空答案轮换或简答要点变式）。</summary>
    public bool IsRandomized { get; set; }

    /// <summary>是否成功解析并替换了题目中的模板占位符。</summary>
    public bool TemplateApplied { get; set; }

    /// <summary>是否执行了选项乱序并同步重映射标准答案。</summary>
    public bool OptionsShuffled { get; set; }

    /// <summary>是否执行了多选题选项组合裁剪变式（随机保留部分正确项与干扰项，同步重映射答案）。</summary>
    public bool OptionsPruned { get; set; }

    /// <summary>是否执行了判断题正误表述变式（切换正确/错误、对/错、√/×、T/F 等表述并同步重映射答案）。</summary>
    public bool TrueFalseVaried { get; set; }

    /// <summary>是否执行了填空题同义答案顺序变式（保留全部可接受答案）。</summary>
    public bool BlanksVaried { get; set; }

    /// <summary>是否执行了简答题关键词/参考答案要点顺序变式（保留全部评分关键词）。</summary>
    public bool ShortAnswerVaried { get; set; }

    /// <summary>模板是否有效；为 false 时整题回退为原题内容。</summary>
    public bool IsTemplateValid { get; set; } = true;

    /// <summary>本题实际使用的伪随机种子。</summary>
    public ulong SeedUsed { get; set; }

    /// <summary>本题模板变量取值（名称 → 取值文本）。</summary>
    public IReadOnlyDictionary<string, string> Variables { get; set; } = EmptyVariables;

    public IReadOnlyList<string> Warnings { get; set; } = EmptyWarnings;

    public static QuestionVariant FromSource(Question question, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(question);
        return new QuestionVariant
        {
            Source = question,
            Number = question.Number,
            Type = question.Type,
            Stem = question.Stem,
            Options = question.Options.Select(o => new QuestionOption { Label = o.Label, Text = o.Text }).ToList(),
            Answer = question.Answer,
            Blanks = question.Blanks.Select(b => b.ToList()).ToList(),
            ReferenceAnswer = question.ReferenceAnswer,
            Keywords = question.Keywords.ToList(),
            Analysis = question.Analysis,
            Score = question.Score,
            SectionName = question.SectionName,
            IsEnabled = enabled
        };
    }

    /// <summary>转为独立的 Question 实例（保留原题 Id / 题号 / 分值等属性），供答题渲染与判分复用。</summary>
    public Question ToQuestion()
    {
        return new Question
        {
            Id = Source.Id,
            Number = Number,
            Type = Type,
            Stem = Stem,
            Options = Options.Select(o => new QuestionOption { Label = o.Label, Text = o.Text }).ToList(),
            Answer = Answer,
            Blanks = Blanks.Select(b => b.ToList()).ToList(),
            ReferenceAnswer = ReferenceAnswer,
            Keywords = Keywords.ToList(),
            Analysis = Analysis,
            Score = Score,
            SectionName = SectionName,
            RandomSeed = Source.RandomSeed
        };
    }
}
