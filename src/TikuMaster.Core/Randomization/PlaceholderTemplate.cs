using System.Globalization;
using System.Text.RegularExpressions;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Randomization;

/// <summary>题目模板占位符的解析与求值结果。</summary>
internal sealed class ResolvedFields
{
    public string Stem { get; set; } = string.Empty;
    public List<string> Options { get; set; } = new();
    public List<List<string>> Blanks { get; set; } = new();
    public string ReferenceAnswer { get; set; } = string.Empty;
    public List<string> Keywords { get; set; } = new();
    public string Analysis { get; set; } = string.Empty;

    public static ResolvedFields FromQuestion(Question question)
    {
        return new ResolvedFields
        {
            Stem = question.Stem,
            Options = question.Options.Select(o => o.Text).ToList(),
            Blanks = question.Blanks.Select(b => b.ToList()).ToList(),
            ReferenceAnswer = question.ReferenceAnswer,
            Keywords = question.Keywords.ToList(),
            Analysis = question.Analysis
        };
    }
}

/// <summary>
/// 题目可变参数 / 内容变体模板：
///   {name:min-max}        整数范围变量（含负值，如 {-5-5}）
///   {name:选项A|选项B}    内容变体选项
///   {name}                引用同一道题内已定义的变量
///   {=表达式}             整数表达式（支持 + - * / % 与括号）
/// 未识别的花括号原样保留，避免影响普通题目的原有文本。
/// </summary>
internal sealed class PlaceholderTemplate
{
    public const long MaxAbsValue = 1_000_000;
    public const long MaxSpan = 2_000_000;
    private const int MaxChoices = 100;
    private const int MaxChoiceLength = 80;

    private static readonly Regex PlaceholderRegex = new(@"\{(?<inner>[^{}\r\n]+)\}", RegexOptions.Compiled);
    private static readonly Regex IdentifierRegex = new(@"^[\p{L}_][\p{L}\p{Nd}_]*$", RegexOptions.Compiled);
    private static readonly Regex RangeRegex = new(@"^(?<min>-?\d+)\s*-\s*(?<max>-?\d+)$", RegexOptions.Compiled);

    private readonly List<VariableDefinition> _definitions = new();
    private readonly HashSet<string> _definedNames = new(StringComparer.Ordinal);
    private bool _hasExpressions;

    public bool HasTemplate { get; private set; }
    public string? Error { get; private set; }

    private sealed record VariableDefinition(string Name, bool IsRange, long Min, long Max, string[] Choices);

    public static PlaceholderTemplate Parse(Question question)
    {
        var template = new PlaceholderTemplate();
        foreach (var text in EnumerateTexts(question))
        {
            if (string.IsNullOrEmpty(text) || !text.Contains('{')) continue;
            foreach (Match match in PlaceholderRegex.Matches(text))
            {
                var inner = match.Groups["inner"].Value;
                template.ScanPlaceholder(inner);
            }
        }
        template.HasTemplate = template._definitions.Count > 0 || template._hasExpressions;
        return template;
    }

    private void ScanPlaceholder(string inner)
    {
        if (inner.Length == 0) return;
        if (inner[0] == '=')
        {
            if (inner.Length == 1 || string.IsNullOrWhiteSpace(inner[1..]))
                Error ??= "表达式占位符不能为空";
            else
                _hasExpressions = true;
            return;
        }

        var colon = inner.IndexOf(':');
        if (colon <= 0) return; // 引用或普通花括号，在求值阶段按是否已定义决定是否替换

        var name = inner[..colon].Trim();
        var spec = inner[(colon + 1)..].Trim();
        if (!IdentifierRegex.IsMatch(name)) return;

        var range = RangeRegex.Match(spec);
        if (range.Success)
        {
            if (!long.TryParse(range.Groups["min"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var min) ||
                !long.TryParse(range.Groups["max"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var max))
            {
                Error ??= $"变量 {name} 的取值范围格式无效";
                return;
            }
            if (min > max)
            {
                Error ??= $"变量 {name} 的取值范围下界大于上界";
                return;
            }
            if (min < -MaxAbsValue || max > MaxAbsValue || max - min > MaxSpan)
            {
                Error ??= $"变量 {name} 的取值范围超出允许边界";
                return;
            }
            AddDefinition(new VariableDefinition(name, true, min, max, Array.Empty<string>()));
            return;
        }

        if (spec.Contains('|'))
        {
            var choices = spec.Split('|').Select(s => s.Trim()).ToArray();
            if (choices.Length == 0 || choices.Any(c => c.Length == 0))
            {
                Error ??= $"变量 {name} 的候选内容不能为空";
                return;
            }
            if (choices.Length > MaxChoices || choices.Any(c => c.Length > MaxChoiceLength))
            {
                Error ??= $"变量 {name} 的候选内容超出允许边界";
                return;
            }
            AddDefinition(new VariableDefinition(name, false, 0, 0, choices));
        }
        // 其他 {x:y} 形态视为普通文本，原样保留
    }

    private void AddDefinition(VariableDefinition definition)
    {
        if (_definedNames.Add(definition.Name))
            _definitions.Add(definition);
    }

    private static IEnumerable<string> EnumerateTexts(Question question)
    {
        yield return question.Stem;
        foreach (var option in question.Options) yield return option.Text;
        foreach (var blank in question.Blanks)
            foreach (var alt in blank)
                yield return alt;
        yield return question.ReferenceAnswer;
        foreach (var keyword in question.Keywords) yield return keyword;
        yield return question.Analysis;
    }

    /// <summary>
    /// 按确定顺序为变量取值并替换全部文本字段。任何越界或表达式错误都会使整题回退，
    /// 绝不让半成品或越界值进入题目。
    /// </summary>
    public bool TryResolve(Question question, PseudoRandom rng, out ResolvedFields fields, out Dictionary<string, string> variables, out string? error)
    {
        fields = ResolvedFields.FromQuestion(question);
        variables = new Dictionary<string, string>(StringComparer.Ordinal);
        error = null;
        if (Error is not null)
        {
            error = Error;
            return false;
        }
        if (!HasTemplate) return true;

        foreach (var definition in _definitions)
        {
            if (definition.IsRange)
            {
                var value = rng.NextInt64(definition.Min, definition.Max + 1);
                variables[definition.Name] = value.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                variables[definition.Name] = definition.Choices[rng.NextInt(0, definition.Choices.Length)];
            }
        }

        try
        {
            fields.Stem = ResolveText(fields.Stem, variables);
            for (var i = 0; i < fields.Options.Count; i++)
                fields.Options[i] = ResolveText(fields.Options[i], variables);
            for (var bi = 0; bi < fields.Blanks.Count; bi++)
            {
                for (var ai = 0; ai < fields.Blanks[bi].Count; ai++)
                    fields.Blanks[bi][ai] = ResolveText(fields.Blanks[bi][ai], variables);
            }
            fields.ReferenceAnswer = ResolveText(fields.ReferenceAnswer, variables);
            for (var i = 0; i < fields.Keywords.Count; i++)
                fields.Keywords[i] = ResolveText(fields.Keywords[i], variables);
            fields.Analysis = ResolveText(fields.Analysis, variables);
            return true;
        }
        catch (TemplateSolveException ex)
        {
            error = ex.Message;
            fields = ResolvedFields.FromQuestion(question);
            variables.Clear();
            return false;
        }
    }

    private static string ResolveText(string text, IReadOnlyDictionary<string, string> variables)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('{')) return text;
        return PlaceholderRegex.Replace(text, match =>
        {
            var inner = match.Groups["inner"].Value;
            if (inner.Length > 0 && inner[0] == '=')
            {
                var expression = inner[1..];
                if (!IntegerExpression.TryEvaluate(expression, variables, out var value, out var expressionError))
                    throw new TemplateSolveException(expressionError ?? "表达式计算失败");
                return value.ToString(CultureInfo.InvariantCulture);
            }

            var colon = inner.IndexOf(':');
            var name = colon >= 0 ? inner[..colon].Trim() : inner.Trim();
            if (colon >= 0 && !IdentifierRegex.IsMatch(name)) return match.Value;
            return variables.TryGetValue(name, out var resolved) ? resolved : match.Value;
        });
    }

    private sealed class TemplateSolveException : Exception
    {
        public TemplateSolveException(string message) : base(message) { }
    }
}
