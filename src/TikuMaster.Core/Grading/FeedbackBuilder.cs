using System.Text;
using TikuMaster.Core.Import;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Grading;

/// <summary>为单题判分结果生成可读的解析反馈（本地规则，不依赖网络）。</summary>
public static class FeedbackBuilder
{
    public static string Build(Question question, QuestionResult result)
    {
        var sb = new StringBuilder();
        if (!result.IsAnswered)
        {
            sb.Append("本题未作答，不得分。");
            sb.Append($"正确答案：{result.CorrectAnswer}。");
            return sb.ToString();
        }

        switch (question.Type)
        {
            case QuestionType.SingleChoice:
            case QuestionType.MultipleChoice:
            case QuestionType.TrueFalse:
                if (result.IsCorrect)
                {
                    sb.Append($"回答正确，得 {TextNormalizer.FormatNumber(result.EarnedScore)} 分。");
                }
                else
                {
                    var user = string.IsNullOrWhiteSpace(result.UserAnswer) ? "（空）" : result.UserAnswer;
                    sb.Append($"回答错误：你的答案是 {user}，正确答案是 {result.CorrectAnswer}，本题得 0 分。");
                    if (question.Type == QuestionType.MultipleChoice)
                        sb.Append("多选题需全部选对且不漏选才能得分。");
                }
                break;

            case QuestionType.FillBlank:
            {
                var total = question.Blanks.Count;
                if (result.IsCorrect)
                {
                    sb.Append($"填空全部正确（共 {total} 空），得 {TextNormalizer.FormatNumber(result.EarnedScore)} 分。");
                }
                else if (result.IsPartial)
                {
                    sb.Append($"填空题共 {total} 空，部分作答正确，得 {TextNormalizer.FormatNumber(result.EarnedScore)} / {TextNormalizer.FormatNumber(result.MaxScore)} 分。");
                    sb.Append($"正确答案：{result.CorrectAnswer}。请对照检查未得分的空。");
                }
                else
                {
                    sb.Append($"填空题共 {total} 空，作答均未匹配可接受答案，得 0 分。正确答案：{result.CorrectAnswer}。");
                }
                break;
            }

            case QuestionType.ShortAnswer:
            {
                if (result.Keywords.Count > 0)
                {
                    var hits = result.Keywords.Where(k => k.Hit).Select(k => k.Keyword).ToList();
                    var misses = result.Keywords.Where(k => !k.Hit).Select(k => k.Keyword).ToList();
                    sb.Append($"关键词命中 {hits.Count} / {result.Keywords.Count}，得 {TextNormalizer.FormatNumber(result.EarnedScore)} / {TextNormalizer.FormatNumber(result.MaxScore)} 分。");
                    if (hits.Count > 0) sb.Append($"已命中：{string.Join("、", hits)}。");
                    if (misses.Count > 0) sb.Append($"未命中：{string.Join("、", misses)}，建议补充相关要点。");
                    else sb.Append("要点覆盖完整。");
                }
                else if (result.IsCorrect)
                {
                    sb.Append($"回答与参考答案要点一致，得 {TextNormalizer.FormatNumber(result.EarnedScore)} 分。");
                }
                else
                {
                    sb.Append($"回答与参考答案要点存在差距，得 {TextNormalizer.FormatNumber(result.EarnedScore)} / {TextNormalizer.FormatNumber(result.MaxScore)} 分。");
                    sb.Append($"参考答案：{result.CorrectAnswer}。");
                }
                break;
            }
        }

        return sb.ToString();
    }
}
