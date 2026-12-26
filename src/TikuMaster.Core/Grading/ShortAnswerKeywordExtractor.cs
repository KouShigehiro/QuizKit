using System.Text;
using System.Text.RegularExpressions;
using TikuMaster.Core.Import;

namespace TikuMaster.Core.Grading;

/// <summary>
/// 简答题关键词生成器。
/// 优先使用文档中显式给出的关键词；未给出时，从参考答案中按停用连接词与标点切分出关键短语。
/// 算法完全本地、确定、可解释，不依赖任何在线服务。
/// </summary>
public static class ShortAnswerKeywordExtractor
{
    private static readonly string[] Connectors =
    {
        "参考答案", "言之有理即可", "意思相近即可", "意思答对即可", "其他合理答案", "酌情给分",
        "指的是", "是指", "就是", "以及", "并且", "而且", "或者", "同时", "从而", "因此",
        "所以", "通过", "其中", "包括", "包含", "具有", "进行", "实现", "能够", "可以",
        "需要", "应当", "应该", "由于", "因为", "但是", "然而", "及其", "等等", "起来",
        "下来", "出来", "一个", "一种", "这个", "那个", "这些", "那些", "我们", "他们",
        "它们", "必须", "主要", "重要", "基本", "之间", "之后", "之前", "对于", "关于",
        "为了", "作为", "成为", "称为", "叫做", "属于", "用于", "用来", "以便", "进而",
        "不仅", "还是", "以及", "及其", "以及", "每个", "各个", "分别", "相互", "彼此",
        "一定", "不断", "逐步", "充分", "有效", "直接", "间接", "共同", "统一", "整个"
    };

    private static readonly Regex ConnectorRegex = new(
        string.Join("|", Connectors.OrderByDescending(c => c.Length).Select(Regex.Escape)),
        RegexOptions.Compiled);

    private static readonly Regex ClauseSplit = new(@"[。；;！？!?，,、：:\r\n]+", RegexOptions.Compiled);
    private static readonly Regex ListBullet = new(@"^\s*(?:[（(【\[]?\s*(?:\d{1,2}|[一二三四五六七八九十]+|[①-⑳])\s*[）)】\].、．:：]|[•·\-—●▪◆※*]+)\s*", RegexOptions.Compiled);
    private static readonly Regex BracketNotes = new(@"[（(][^（）()]*(?:分|酌情|言之有理|意思|即可|每点|每空|每答)[^（）()]*[）)]", RegexOptions.Compiled);
    private static readonly Regex BracketWrappers = new(@"[（(【】\[\]""“”'‘’《》<>「」『』]", RegexOptions.Compiled);

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "答", "答案", "参考答案", "如下", "略", "即可", "正确", "错误", "对", "错", "是", "否",
        "什么", "为什么", "怎样", "如何", "主要", "基本", "重要", "内容", "方面", "问题", "如下所述",
        "言之有理即可", "意思相近即可", "意思答对即可", "其他合理答案亦可", "其他合理答案也可", "其他答案合理即可"
    };

    private static readonly char[] TrimChars = { ' ', '\t', '的', '了', '着', '过', '等', '：', ':', '；', ';', '，', ',', '。', '.', '、' };

    /// <summary>从参考答案中自动提取关键词。</summary>
    public static List<string> Extract(string? referenceAnswer)
    {
        if (string.IsNullOrWhiteSpace(referenceAnswer)) return new List<string>();

        var text = referenceAnswer.Normalize(NormalizationForm.FormKC);
        text = BracketNotes.Replace(text, " ");
        text = ListBullet.Replace(text, " ");
        // 去掉开头的“答/答案/参考答案”标签
        text = Regex.Replace(text, @"^\s*(?:参考)?答案\s*[:：]?\s*", string.Empty);

        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawClause in ClauseSplit.Split(text))
        {
            var clause = rawClause.Trim();
            if (clause.Length == 0) continue;

            clause = ConnectorRegex.Replace(clause, "|");
            foreach (var piece in clause.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                foreach (var sub in SplitConjunctions(piece))
                {
                    foreach (var term in Refine(sub))
                    {
                        var key = TextNormalizer.NormalizeForCompare(term);
                        if (key.Length < 2 || StopWords.Contains(key)) continue;
                        if (!seen.Add(key)) continue;
                        candidates.Add(term);
                        if (candidates.Count >= 12) return candidates;
                    }
                }
            }
        }

        if (candidates.Count == 0)
        {
            var fallback = CollapseSpaces(BracketWrappers.Replace(text, " ")).Trim();
            if (fallback.Length > 30) fallback = fallback[..30];
            if (fallback.Length > 0) candidates.Add(fallback);
        }
        return candidates;
    }

    /// <summary>清洗显式关键词（如“关键词：A；B；C”）。</summary>
    public static List<string> ParseExplicit(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
        var text = raw.Normalize(NormalizationForm.FormKC);
        text = Regex.Replace(text, @"^\s*(?:关键词|得分点|评分关键词|给分点)\s*[:：]\s*", string.Empty);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in Regex.Split(text, @"[；;|｜、，,\n\r]+"))
        {
            var term = BracketWrappers.Replace(part, " ").Trim(' ', '“', '”', '"', '\'');
            term = ListBullet.Replace(term, string.Empty).Trim();
            if (term.Length < 1) continue;
            var key = TextNormalizer.NormalizeForCompare(term);
            if (key.Length == 0 || !seen.Add(key)) continue;
            result.Add(term);
        }
        return result;
    }

    private static IEnumerable<string> SplitConjunctions(string input)
    {
        var text = input.Trim();
        if (text.Length < 5) { yield return text; yield break; }

        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is not ('和' or '与' or '及' or '或' or '而' or '但' or '且' or '并')) continue;
            var leftLen = i - start;
            var rightLen = text.Length - i - 1;
            if (leftLen >= 2 && rightLen >= 2)
            {
                var left = text[start..i].Trim();
                if (left.Length >= 2) yield return left;
                start = i + 1;
            }
        }
        var tail = text[start..].Trim();
        if (tail.Length > 0) yield return tail;
    }

    private static IEnumerable<string> Refine(string raw)
    {
        var term = raw.Trim();
        term = ListBullet.Replace(term, string.Empty);
        term = BracketWrappers.Replace(term, " ");
        term = CollapseSpaces(term).Trim();
        term = Regex.Replace(term, @"^(?:是指|指的是|就是|所谓|其中|包括|包含|具有|进行|实现|能够|可以|需要|应当|应该|通过|把|将|被|使|让)\s*", string.Empty);
        term = term.Trim(TrimChars);
        if (term.Length == 0) yield break;

        // 含“的”的偏正短语拆成更小的名词性片段，便于与同义表述匹配
        if (term.Length > 6 && term.Contains('的'))
        {
            var parts = term.Split('的', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length > 1)
            {
                foreach (var part in parts)
                {
                    var p = part.Trim(TrimChars);
                    if (p.Length >= 2 && p.Length <= 12) yield return p;
                }
                yield break;
            }
        }

        if (term.Length <= 12 && term.Length >= 2)
            yield return term;
    }

    private static string CollapseSpaces(string text) => Regex.Replace(text, @"\s+", " ");
}
