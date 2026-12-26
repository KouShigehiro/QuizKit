using TikuMaster.Core.Import;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Grading;

/// <summary>单题判分器：客观题精确比对，填空题按空给分，简答题按关键词覆盖率给分。</summary>
public static class AnswerEvaluator
{
    public static bool IsAnswered(Question question, IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0) return false;
        return values.Any(v => !string.IsNullOrWhiteSpace(v));
    }

    public static QuestionResult Evaluate(Question question, IReadOnlyList<string>? values)
    {
        var max = Math.Max(0, question.Score);
        var result = new QuestionResult
        {
            QuestionId = question.Id,
            Number = question.Number,
            Type = question.Type,
            Stem = question.Stem,
            MaxScore = max,
            CorrectAnswer = AnswerFormatter.FormatCorrectAnswer(question),
            Analysis = question.Analysis,
            UserAnswer = AnswerFormatter.FormatUserAnswer(question, values),
            IsAnswered = IsAnswered(question, values)
        };

        switch (question.Type)
        {
            case QuestionType.SingleChoice:
            case QuestionType.MultipleChoice:
            case QuestionType.TrueFalse:
                EvaluateChoice(question, values, result);
                break;
            case QuestionType.FillBlank:
                EvaluateFill(question, values, result);
                break;
            case QuestionType.ShortAnswer:
                EvaluateShortAnswer(question, values, result);
                break;
        }

        if (!result.IsAnswered)
        {
            result.EarnedScore = 0;
            result.IsCorrect = false;
            result.IsPartial = false;
        }

        return result;
    }

    private static void EvaluateChoice(Question question, IReadOnlyList<string>? values, QuestionResult result)
    {
        var expected = AnswerFormatter.LettersOnly(question.Answer);
        var actual = AnswerFormatter.LettersOnly(values?.FirstOrDefault());
        var correct = expected.Length > 0 && string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
        result.EarnedScore = correct ? result.MaxScore : 0;
        result.IsCorrect = correct;
        result.IsPartial = false;
    }

    private static void EvaluateFill(Question question, IReadOnlyList<string>? values, QuestionResult result)
    {
        var blanks = question.Blanks;
        if (blanks.Count == 0)
        {
            result.EarnedScore = 0;
            return;
        }

        var matched = 0;
        for (var i = 0; i < blanks.Count; i++)
        {
            var user = i < (values?.Count ?? 0) ? values![i] : null;
            var userNorm = TextNormalizer.NormalizeForCompare(user);
            if (userNorm.Length == 0) continue;
            var accepted = blanks[i].Select(TextNormalizer.NormalizeForCompare).Where(a => a.Length > 0).ToList();
            if (accepted.Count > 0 && accepted.Contains(userNorm)) matched++;
        }

        if (matched == blanks.Count)
        {
            result.EarnedScore = result.MaxScore;
            result.IsCorrect = true;
            result.IsPartial = false;
        }
        else if (matched > 0)
        {
            result.EarnedScore = Math.Round(result.MaxScore * matched / blanks.Count, 2, MidpointRounding.AwayFromZero);
            result.IsCorrect = false;
            result.IsPartial = true;
        }
        else
        {
            result.EarnedScore = 0;
            result.IsCorrect = false;
            result.IsPartial = false;
        }
    }

    private static void EvaluateShortAnswer(Question question, IReadOnlyList<string>? values, QuestionResult result)
    {
        var keywords = question.Keywords.Count > 0
            ? question.Keywords
            : ShortAnswerKeywordExtractor.Extract(question.ReferenceAnswer);

        var studentNorm = TextNormalizer.NormalizeForCompare(values?.FirstOrDefault());
        var validKeywords = keywords.Where(k => TextNormalizer.NormalizeForCompare(k).Length > 0).ToList();

        if (validKeywords.Count == 0)
        {
            // 没有可用关键词时，退化为参考答案包含度比对
            var refNorm = TextNormalizer.NormalizeForCompare(question.ReferenceAnswer);
            var hit = studentNorm.Length > 0 && refNorm.Length > 0 && (studentNorm.Contains(refNorm) || refNorm.Contains(studentNorm));
            result.EarnedScore = hit ? result.MaxScore : 0;
            result.IsCorrect = hit;
            result.IsPartial = false;
            return;
        }

        var hits = 0;
        foreach (var keyword in validKeywords)
        {
            var norm = TextNormalizer.NormalizeForCompare(keyword);
            var hit = studentNorm.Length > 0 && studentNorm.Contains(norm);
            if (hit) hits++;
            result.Keywords.Add(new KeywordResult { Keyword = keyword, Hit = hit });
        }

        if (hits == validKeywords.Count)
        {
            result.EarnedScore = result.MaxScore;
            result.IsCorrect = true;
            result.IsPartial = false;
        }
        else if (hits > 0)
        {
            var coverage = (double)hits / validKeywords.Count;
            var raw = result.MaxScore * coverage;
            var rounded = TextNormalizer.RoundToHalf(raw);
            rounded = Math.Min(result.MaxScore, rounded);
            if (rounded <= 0) rounded = Math.Min(result.MaxScore, 0.5);
            result.EarnedScore = rounded;
            result.IsCorrect = false;
            result.IsPartial = true;
        }
        else
        {
            result.EarnedScore = 0;
            result.IsCorrect = false;
            result.IsPartial = false;
        }
    }
}
