using System.Text;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Grading;

/// <summary>作答值与标准答案的展示格式化。</summary>
public static class AnswerFormatter
{
    public static string LettersOnly(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var set = new SortedSet<char>();
        foreach (var ch in raw.ToUpperInvariant())
        {
            if (ch >= 'A' && ch <= 'Z') set.Add(ch);
        }
        return new string(set.ToArray());
    }

    public static string FormatLetters(Question question, string? letters)
    {
        var normalized = LettersOnly(letters);
        if (normalized.Length == 0) return string.Empty;
        var parts = new List<string>();
        foreach (var ch in normalized)
        {
            var opt = question.Options.FirstOrDefault(o => string.Equals(o.Label, ch.ToString(), StringComparison.OrdinalIgnoreCase));
            parts.Add(opt is null ? ch.ToString() : $"{ch}. {opt.Text}");
        }
        return string.Join("；", parts);
    }

    public static string FormatBlanks(IReadOnlyList<List<string>> blanks)
    {
        if (blanks.Count == 0) return string.Empty;
        var parts = new List<string>();
        for (var i = 0; i < blanks.Count; i++)
        {
            var alts = blanks[i].Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).ToList();
            var body = alts.Count == 0 ? "（未提供）" : string.Join(" / ", alts);
            parts.Add(blanks.Count > 1 ? $"{Circled(i + 1)} {body}" : body);
        }
        return string.Join("    ", parts);
    }

    public static string FormatCorrectAnswer(Question question)
    {
        switch (question.Type)
        {
            case QuestionType.SingleChoice:
            case QuestionType.MultipleChoice:
            case QuestionType.TrueFalse:
                var formatted = FormatLetters(question, question.Answer);
                return string.IsNullOrEmpty(formatted) ? "（未提供）" : formatted;
            case QuestionType.FillBlank:
                var blanks = FormatBlanks(question.Blanks);
                return string.IsNullOrEmpty(blanks) ? "（未提供）" : blanks;
            case QuestionType.ShortAnswer:
                return string.IsNullOrWhiteSpace(question.ReferenceAnswer) ? "（未提供）" : question.ReferenceAnswer.Trim();
            default:
                return "（未提供）";
        }
    }

    public static string FormatUserAnswer(Question question, IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0) return string.Empty;
        switch (question.Type)
        {
            case QuestionType.SingleChoice:
            case QuestionType.MultipleChoice:
            case QuestionType.TrueFalse:
                var letters = LettersOnly(values.FirstOrDefault());
                return FormatLetters(question, letters);
            case QuestionType.FillBlank:
                var parts = new List<string>();
                for (var i = 0; i < values.Count; i++)
                {
                    var v = (values[i] ?? string.Empty).Trim();
                    if (v.Length == 0 && values.Count == 1) continue;
                    var body = v.Length == 0 ? "（空）" : v;
                    parts.Add(values.Count > 1 ? $"{Circled(i + 1)} {body}" : body);
                }
                return string.Join("    ", parts);
            case QuestionType.ShortAnswer:
                return (values.FirstOrDefault() ?? string.Empty).Trim();
            default:
                return string.Empty;
        }
    }

    public static string Circled(int number)
    {
        if (number >= 1 && number <= 20) return ((char)('①' + number - 1)).ToString();
        return $"({number})";
    }

    public static string ShortAnswerKeywordsPreview(IEnumerable<string> keywords)
    {
        var sb = new StringBuilder();
        foreach (var k in keywords)
        {
            if (sb.Length > 0) sb.Append("；");
            sb.Append(k);
        }
        return sb.ToString();
    }
}
