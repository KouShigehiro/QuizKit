using System.Globalization;
using System.Text.RegularExpressions;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Import;

public sealed partial class QuestionBankParser
{
    // ───────────────────────── 正则定义 ─────────────────────────

    private static readonly Regex HeaderEnumPrefix = new(
        @"^(?:第\s*[一二三四五六七八九十百]+\s*部分|[一二三四五六七八九十]+\s*[、.．:：]|[（(]\s*[一二三四五六七八九十]+\s*[)）])\s*",
        RegexOptions.Compiled);

    private static readonly Regex HeaderTypePrefix = new(
        @"^(?<type>单项选择题|单选题|多项选择题|多选题|不定项选择题|不定项选择|选择题|判断题|填空题|简答题|名词解释题?|论述题|问答题|案例分析题?|综合题|计算题|分析题|应用分析题?|材料分析题?)(?<tail>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex PerScoreRegex = new(
        @"(?:每小?题|每小题|每题|每个小题)\s*(?:共)?\s*(\d+(?:\.\d+)?)\s*分",
        RegexOptions.Compiled);

    private static readonly Regex TotalScoreRegex = new(
        @"(?:共|满分|合计|总计)\s*(?:有)?\s*(\d+(?:\.\d+)?)\s*分",
        RegexOptions.Compiled);

    private static readonly Regex StemScoreMarker = new(
        @"[（(]\s*(?:本题|本小题|每小题)?\s*(\d+(?:\.\d+)?)\s*分\s*[)）]",
        RegexOptions.Compiled);

    private static readonly Regex AnswerHeadingRegex = new(
        @"^[【\[]?\s*(?:参考答案(?:[及与和](?:解析|评分标准))?|标准答案|答案(?:[及与和](?:解析|评分标准))?|参考答案部分|答案部分|评分标准)\s*[】\]]?\s*(?:[（(][^）)]*[）)])?\s*[:：]?\s*$",
        RegexOptions.Compiled);

    private static readonly Regex AnswerHeadingWithContentRegex = new(
        @"^[【\[]?\s*(?<h>参考答案[及与和](?:解析|评分标准)|参考答案|标准答案|答案[及与和](?:解析|评分标准))\s*[】\]]?\s*[:：]\s*(?<rest>.+)$",
        RegexOptions.Compiled);

    private static readonly Regex InlineMarkerRegex = new(
        @"(?:【\s*(?:参考|正确|标准)?答案\s*】|【\s*(?:答案)?解析\s*】|【\s*(?:关键词|得分点|评分关键词)\s*】|(?:参考|正确|标准)?答案\s*[:：]|(?:答案)?解析\s*[:：]|(?:关键词|得分点|评分关键词)\s*[:：])",
        RegexOptions.Compiled);

    private static readonly Regex AnswerLabelRegex = new(
        @"^(?:【\s*(?:参考|正确|标准)?答案\s*】|(?:参考|正确|标准)?答案\s*[:：])\s*(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex AnalysisLabelRegex = new(
        @"^(?:【\s*(?:答案)?解析\s*】|(?:答案)?解析\s*[:：])\s*(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex KeywordsLabelRegex = new(
        @"^(?:【\s*(?:关键词|得分点|评分关键词)\s*】|(?:关键词|得分点|评分关键词)\s*[:：])\s*(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex OptionMarkerRegex = new(
        @"(?<![A-Za-z0-9])(?:[（(]\s*(?<paren>[A-Z])\s*[)）]|(?<plain>[A-Z])\s*[\.．、:：\)）])",
        RegexOptions.Compiled);

    private static readonly Regex SpaceFormOptionRegex = new(
        @"^(?<letter>[A-Z])(?:[\s\u3000]+)(?<body>\S.*)$",
        RegexOptions.Compiled);

    private static readonly Regex BlankMarkerRegex = new(
        @"_{2,}|＿{2,}|[（(]\s+[)）]",
        RegexOptions.Compiled);

    private static readonly Regex EmptyParenRegex = new(
        @"[（(]\s*[)）]",
        RegexOptions.Compiled);

    private static readonly Regex BulletPrefixRegex = new(
        @"^[\s•·\-—●▪◆※*]*$",
        RegexOptions.Compiled);

    // 章节/篇边界：用于在按章重新编号的题库中重置题号，避免后续章节被误判为“题号不递增”而丢弃
    private static readonly Regex ChapterBoundaryRegex = new(
        @"^(?:第\s*[零〇一二三四五六七八九十百千0-9]+\s*[章篇节](?:\s|[\u3000:：、.．]|$)|[上下中]\s*篇(?:\s|[\u3000:：、]|$))",
        RegexOptions.Compiled);

    // 题干开头的显式题型标记（如【单选】【多选】【判断】），作为识别题号笔误/重排的强信号
    private static readonly Regex InlineQuestionTypeTagRegex = new(
        @"^【\s*(?:单项选择|多项选择|单选|多选|判断|填空|简答)题?\s*】",
        RegexOptions.Compiled);

    // 提取并移除题干开头的题型标记（支持【单选】【多选】【判断】等及带“题”字写法）
    private static readonly Regex LeadingInlineTypeTagRegex = new(
        @"^【\s*(?:单项选择|多项选择|不定项选择|单选|多选|判断|填空|简答|名词解释|论述|问答|案例分析|综合|计算|分析|应用分析|材料分析)题?\s*】\s*",
        RegexOptions.Compiled);

    // 题干末尾与选项 A 粘连且缺少点号：如“…的是( )。A联锁装置是…”（要求题干含括号空位，避免误拆普通文本）
    private static readonly Regex GluedFirstOptionRegex = new(
        @"^(?<stem>.+?[。．！？）)][\s\u3000]*)A(?=[\u4e00-\u9fff])(?<body>.+)$",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static QuestionType? StripLeadingInlineTypeTag(ref string text)
    {
        var m = LeadingInlineTypeTagRegex.Match(text);
        if (!m.Success) return null;
        var type = MapTypeName(m.Groups[0].Value.Trim('【', '】', ' ', '\u3000'));
        if (type is null) return null;
        text = text[m.Length..].TrimStart();
        return type;
    }

    /// <summary>尝试拆分“题干…( )。A选项内容”这种与题干同段的粘连选项 A。</summary>
    private static bool TrySplitGluedFirstOption(string text, out string stemPrefix, out QuestionOption optionA)
    {
        stemPrefix = string.Empty;
        optionA = null!;
        var m = GluedFirstOptionRegex.Match(text);
        if (!m.Success) return false;
        var stemPart = m.Groups["stem"].Value.Trim();
        if (!Regex.IsMatch(stemPart, @"[（(]\s*[)）]")) return false;
        var body = CleanOptionBody(m.Groups["body"].Value);
        if (body.Length == 0) return false;
        stemPrefix = stemPart;
        optionA = new QuestionOption { Label = "A", Text = body };
        return true;
    }

    private static bool IsChapterBoundary(string line)
    {
        var text = line.Trim();
        if (text.Length == 0 || text.Length > 80) return false;
        return ChapterBoundaryRegex.IsMatch(text);
    }

    // ───────────────────────── 大题标题识别 ─────────────────────────

    private static bool TryParseSectionHeader(string line, out SectionContext section)
    {
        section = new SectionContext();
        var text = line.Trim();
        if (text.Length == 0 || text.Length > 100) return false;

        var enumMatch = HeaderEnumPrefix.Match(text);
        var hadEnum = enumMatch.Success;
        var rest = hadEnum ? text[enumMatch.Length..].TrimStart() : text;

        var m = HeaderTypePrefix.Match(rest);
        if (!m.Success) return false;

        var typeName = m.Groups["type"].Value;
        var tail = m.Groups["tail"].Value.Trim();
        var tailTrim = tail.TrimStart('：', ':', ' ', '\u3000', '-', '—').TrimStart();

        if (tail.Length > 0)
        {
            var startsParen = tailTrim.StartsWith("（") || tailTrim.StartsWith("(");
            if (tailTrim.StartsWith("：") || tailTrim.StartsWith(":"))
            {
                var afterColon = tailTrim.TrimStart('：', ':', ' ').Trim();
                if (afterColon.Length > 0 && !afterColon.Contains('分'))
                    return false;
            }
            else if (!startsParen)
            {
                // 没有括号说明的“选择题：下列……”不是大题标题
                if (!hadEnum) return false;
                if (text.Length > 40) return false;
                if (tail.Contains('？') || tail.Contains('?')) return false;
                if (tail.StartsWith("下列") || tail.StartsWith("关于") || tail.StartsWith("以下")) return false;
                if (Regex.IsMatch(tail, @"[（(]\s*[)）]")) return false;
            }
        }

        var type = MapTypeName(typeName);
        section = new SectionContext
        {
            Type = type,
            RawHeader = text,
            PerQuestionScore = TryParseDouble(PerScoreRegex.Match(text)),
            TotalScore = TryParseDouble(TotalScoreRegex.Match(text))
        };
        return true;
    }

    private static double? TryParseDouble(Match match)
    {
        if (!match.Success) return null;
        if (double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return value;
        return null;
    }

    /// <summary>将题型名称映射为枚举；无法确定具体类型时返回 null（交由答案推断）。</summary>
    private static QuestionType? MapTypeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var name = raw.Replace(" ", string.Empty).Replace("\u3000", string.Empty);
        if (name.Contains("不定项") || name.Contains("多选") || name.Contains("多项选择")) return QuestionType.MultipleChoice;
        if (name.Contains("单选") || name.Contains("单项选择")) return QuestionType.SingleChoice;
        if (name is "选择题" or "选择" or "客观题") return null;
        if (name.Contains("判断")) return QuestionType.TrueFalse;
        if (name.Contains("填空")) return QuestionType.FillBlank;
        if (name.Contains("主观") || name.Contains("简答") || name.Contains("名词解释") || name.Contains("论述") ||
            name.Contains("问答") || name.Contains("案例") || name.Contains("综合") || name.Contains("计算") ||
            name.Contains("分析") || name.Contains("应用") || name.Contains("材料") || name.Contains("解答") ||
            name.Contains("证明") || name.Contains("绘图") || name.Contains("作图"))
            return QuestionType.ShortAnswer;
        return null;
    }

    private static bool IsAnswerHeading(string line)
    {
        return AnswerHeadingRegex.IsMatch(line.Trim());
    }

    private static bool TryConsumeAnswerHeadingWithContent(string line, out string content)
    {
        content = string.Empty;
        var m = AnswerHeadingWithContentRegex.Match(line.Trim());
        if (!m.Success) return false;
        content = m.Groups["rest"].Value.Trim();
        return content.Length > 0;
    }

    // ───────────────────────── 题号识别 ─────────────────────────

    private enum NumberStartStyle { None, Dot, Paren, Space }

    private static bool TryParseNumberedStart(string line, out int number, out string rest,
        bool allowParen, bool allowSpaceForm, out NumberStartStyle style)
    {
        number = 0;
        rest = string.Empty;
        style = NumberStartStyle.None;
        var text = line.TrimStart();
        if (text.Length == 0) return false;

        var m = Regex.Match(text, @"^第\s*(\d{1,4})\s*题\s*[\.．、:：]?\s*(.*)$");
        if (!m.Success)
            m = Regex.Match(text, @"^(\d{1,4})\s*[\.．、\)）:：]\s*(.*)$");
        if (m.Success)
        {
            if (!int.TryParse(m.Groups[1].Value, out number)) return false;
            rest = m.Groups[2].Value.Trim();
            style = NumberStartStyle.Dot;
            return true;
        }

        if (allowParen)
        {
            var mp = Regex.Match(text, @"^[（(]\s*(\d{1,4})\s*[)）]\s*(.*)$");
            if (mp.Success && int.TryParse(mp.Groups[1].Value, out number))
            {
                rest = mp.Groups[2].Value.Trim();
                style = NumberStartStyle.Paren;
                return true;
            }
        }

        if (allowSpaceForm)
        {
            var ms = Regex.Match(text, @"^(\d{1,4})\s+(\S.*)$");
            if (ms.Success && int.TryParse(ms.Groups[1].Value, out number))
            {
                rest = ms.Groups[2].Value.Trim();
                style = NumberStartStyle.Space;
                return true;
            }
        }

        return false;
    }

    // ───────────────────────── 行内标记拆分 ─────────────────────────

    /// <summary>把“题干 答案：A 解析：…”拆成多个片段，片段保留其前缀标记。</summary>
    private static List<string> SplitInlineMarkers(string line)
    {
        var segments = new List<string>();
        if (string.IsNullOrWhiteSpace(line)) return segments;

        var matches = InlineMarkerRegex.Matches(line);
        if (matches.Count == 0)
        {
            segments.Add(line.Trim());
            return segments;
        }

        var positions = new List<int> { 0 };
        foreach (Match m in matches)
        {
            if (m.Index > 0 && m.Index != positions[^1]) positions.Add(m.Index);
        }
        positions.Add(line.Length);

        for (var i = 0; i < positions.Count - 1; i++)
        {
            var a = positions[i];
            var b = positions[i + 1];
            if (b <= a) continue;
            var piece = line[a..b].Trim();
            if (piece.Length > 0) segments.Add(piece);
        }
        return segments;
    }

    private static bool TryMatchAnswerLabel(string piece, out string value)
    {
        var m = AnswerLabelRegex.Match(piece.Trim());
        value = m.Success ? m.Groups[1].Value.Trim() : string.Empty;
        return m.Success;
    }

    private static bool TryMatchAnalysisLabel(string piece, out string value)
    {
        var m = AnalysisLabelRegex.Match(piece.Trim());
        value = m.Success ? m.Groups[1].Value.Trim() : string.Empty;
        return m.Success;
    }

    private static bool TryMatchKeywordsLabel(string piece, out string value)
    {
        var m = KeywordsLabelRegex.Match(piece.Trim());
        value = m.Success ? m.Groups[1].Value.Trim() : string.Empty;
        return m.Success;
    }

    private static string StripAnswerLabels(string raw)
    {
        var text = raw.Trim();
        for (var i = 0; i < 4; i++)
        {
            var m = AnswerLabelRegex.Match(text);
            if (!m.Success) break;
            if (m.Groups[1].Value.Length == 0)
            {
                text = string.Empty;
                break;
            }
            text = text[(m.Length - m.Groups[1].Length)..].TrimStart();
        }
        return text.Trim();
    }

    private static string StripAnalysisLabels(string raw)
    {
        var text = raw.Trim();
        for (var i = 0; i < 4; i++)
        {
            var m = AnalysisLabelRegex.Match(text);
            if (!m.Success) break;
            text = m.Groups[1].Value.TrimStart();
            if (text.Length == 0) break;
        }
        return text.Trim();
    }

    // ───────────────────────── 选项识别 ─────────────────────────

    private readonly record struct OptionMarker(int Index, int Length, char Letter);

    private static List<OptionMarker> GetOptionMarkers(string text)
    {
        var result = new List<OptionMarker>();
        foreach (Match m in OptionMarkerRegex.Matches(text))
        {
            var letter = m.Groups["paren"].Success ? m.Groups["paren"].Value[0] : m.Groups["plain"].Value[0];
            result.Add(new OptionMarker(m.Index, m.Length, letter));
        }
        return result;
    }

    private static bool IsPrefixWhitespaceOrBullet(string prefix) => BulletPrefixRegex.IsMatch(prefix);

    private static string CleanOptionBody(string raw)
    {
        var text = raw.Replace("\r", " ").Replace("\n", " ").Replace('\u3000', ' ');
        text = Regex.Replace(text, @"[ \t]{2,}", " ");
        return text.Trim().TrimEnd('；', ';', '，', ',');
    }

    private static string JoinContinuation(string existing, string extra)
    {
        existing = existing.Trim();
        extra = extra.Trim();
        if (extra.Length == 0) return existing;
        if (existing.Length == 0) return extra;
        return existing + " " + extra;
    }

    /// <summary>从一段文本中拆出内联选项（A、B 至少两个标记）。</summary>
    private static bool TryExtractInlineOptions(string text, out string prefix, out List<QuestionOption> options)
    {
        prefix = string.Empty;
        options = new List<QuestionOption>();
        var flattened = text.Replace("\r", " ").Replace("\n", " ");
        var markers = GetOptionMarkers(flattened);
        if (markers.Count < 2) return false;

        for (var i = 0; i < markers.Count; i++)
        {
            if (markers[i].Letter != 'A') continue;
            var first = markers[i];
            var segs = new List<(char Letter, string Body)>();
            var currentLetter = first.Letter;
            var bodyStart = first.Index + first.Length;

            for (var j = i + 1; j < markers.Count; j++)
            {
                var marker = markers[j];
                if (marker.Index < bodyStart) continue;
                // 允许内联选项字母存在间隔或跳过（如 A、B、C、E），标签会在后续统一规整
                if (marker.Letter > currentLetter)
                {
                    segs.Add((currentLetter, flattened[bodyStart..marker.Index]));
                    currentLetter = marker.Letter;
                    bodyStart = marker.Index + marker.Length;
                }
            }
            segs.Add((currentLetter, flattened[bodyStart..]));

            if (segs.Count < 2) continue;
            if (string.IsNullOrWhiteSpace(segs[0].Body) || string.IsNullOrWhiteSpace(segs[1].Body)) continue;

            var candidatePrefix = flattened[..first.Index].Trim();
            var candidateOptions = new List<QuestionOption>();
            foreach (var (letter, body) in segs)
            {
                var cleaned = CleanOptionBody(body);
                if (cleaned.Length == 0) continue;
                candidateOptions.Add(new QuestionOption { Label = letter.ToString(), Text = cleaned });
            }
            if (candidateOptions.Count < 2) continue;

            prefix = candidatePrefix;
            options = candidateOptions;
            return true;
        }
        return false;
    }

    /// <summary>尝试把一行内容识别为当前题目的选项。</summary>
    private static bool TryConsumeOptionLine(string text, QuestionDraft draft)
    {
        var hint = draft.TypeOverride ?? draft.Section?.Type;
        if (hint is QuestionType.FillBlank or QuestionType.ShortAnswer) return false;
        if (draft.Mode is EntryMode.Analysis or EntryMode.Keywords) return false;

        var allowSpaceForm = hint is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse
                             || draft.Mode == EntryMode.Options;

        if (draft.Options.Count == 0)
        {
            if (hint is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse
                && TrySplitGluedFirstOption(text, out var gluedStem, out var gluedOptionA))
            {
                AppendStemLine(draft, gluedStem);
                draft.Options.Add(gluedOptionA);
                draft.Mode = EntryMode.Options;
                return true;
            }

            if (TryExtractInlineOptions(text, out var prefix, out var inlineOptions))
            {
                if (prefix.Length > 0) AppendStemLine(draft, prefix);
                draft.Options.AddRange(inlineOptions);
                draft.Mode = EntryMode.Options;
                return true;
            }

            var markers = GetOptionMarkers(text);
            // 明确标注为选择题时允许首个选项不是 A（原文选项顺序错乱或缺失个别选项），后续按字母归类
            var allowAnyStart = hint is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse;
            if (markers.Count > 0 && (markers[0].Letter == 'A' || allowAnyStart) && IsPrefixWhitespaceOrBullet(text[..markers[0].Index]))
            {
                AddOptionSegments(draft, text, markers, 0);
                draft.Mode = EntryMode.Options;
                return true;
            }

            if (allowSpaceForm)
            {
                var ms = SpaceFormOptionRegex.Match(text);
                if (ms.Success && ms.Groups["letter"].Value[0] == 'A')
                {
                    draft.Options.Add(new QuestionOption
                    {
                        Label = "A",
                        Text = CleanOptionBody(ms.Groups["body"].Value)
                    });
                    draft.Mode = EntryMode.Options;
                    return true;
                }
            }
            return false;
        }

        var expected = (char)(draft.Options[^1].Label[0] + 1);
        var lineMarkers = GetOptionMarkers(text);
        if (lineMarkers.Count > 0)
        {
            var first = lineMarkers[0];
            var before = text[..first.Index];
            if (IsPrefixWhitespaceOrBullet(before))
            {
                var existing = draft.Options.FirstOrDefault(o => o.Label[0] == first.Letter);
                if (first.Letter < expected && existing is not null)
                {
                    // 同字母选项重复出现，视为该选项的续行
                    var extra = CleanOptionBody(text[(first.Index + first.Length)..]);
                    existing.Text = JoinContinuation(existing.Text, extra);
                    draft.Mode = EntryMode.Options;
                    return true;
                }
                if (existing is not null && first.Letter < expected)
                {
                    draft.Mode = EntryMode.Options;
                    return true;
                }
                AddOptionSegments(draft, text, lineMarkers, 0);
                draft.Mode = EntryMode.Options;
                return true;
            }

            if (first.Letter == expected)
            {
                AppendToLastOption(draft, before);
                AddOptionSegments(draft, text, lineMarkers, 0);
                draft.Mode = EntryMode.Options;
                return true;
            }
            return false;
        }

        if (allowSpaceForm)
        {
            var ms = SpaceFormOptionRegex.Match(text);
            if (ms.Success && ms.Groups["letter"].Value[0] == expected)
            {
                draft.Options.Add(new QuestionOption
                {
                    Label = expected.ToString(),
                    Text = CleanOptionBody(ms.Groups["body"].Value)
                });
                draft.Mode = EntryMode.Options;
                return true;
            }
        }

        return false;
    }

    private static void AddOptionSegments(QuestionDraft draft, string text, List<OptionMarker> markers, int startMarkerIndex)
    {
        var first = markers[startMarkerIndex];
        var currentLetter = first.Letter;
        var nextLetter = (char)(currentLetter + 1);
        var bodyStart = first.Index + first.Length;

        void AddSegment(char letter, string body)
        {
            var cleaned = CleanOptionBody(body);
            var existing = draft.Options.FirstOrDefault(o => o.Label[0] == letter);
            if (existing is not null)
            {
                existing.Text = JoinContinuation(existing.Text, cleaned);
            }
            else
            {
                draft.Options.Add(new QuestionOption { Label = letter.ToString(), Text = cleaned });
            }
        }

        for (var j = startMarkerIndex + 1; j < markers.Count; j++)
        {
            var marker = markers[j];
            if (marker.Index < bodyStart) continue;
            if (marker.Letter == nextLetter)
            {
                AddSegment(currentLetter, text[bodyStart..marker.Index]);
                currentLetter = nextLetter;
                nextLetter = (char)(nextLetter + 1);
                bodyStart = marker.Index + marker.Length;
            }
        }
        AddSegment(currentLetter, text[bodyStart..]);
    }

    private static void AppendToLastOption(QuestionDraft draft, string text)
    {
        if (draft.Options.Count == 0) return;
        draft.Options[^1].Text = JoinContinuation(draft.Options[^1].Text, CleanOptionBody(text));
    }

    private static (List<QuestionOption> Options, List<string> Warnings) CleanupOptions(List<QuestionOption> rawOptions)
    {
        var warnings = new List<string>();
        var merged = new List<QuestionOption>();
        foreach (var opt in rawOptions)
        {
            var label = (opt.Label ?? string.Empty).Trim().ToUpperInvariant();
            if (label.Length == 0) label = "A";
            label = label[..1];
            var text = CleanOptionBody(opt.Text ?? string.Empty);
            var existing = merged.FirstOrDefault(o => o.Label == label);
            if (existing is not null)
            {
                existing.Text = JoinContinuation(existing.Text, text);
            }
            else
            {
                merged.Add(new QuestionOption { Label = label, Text = text });
            }
        }
        merged = merged.OrderBy(o => o.Label[0]).ToList();
        return (merged, warnings);
    }

    /// <summary>
    /// 选项标识与实际选项数量自动对齐：依次规范为 A、B、C…（最多 26 个），
    /// 并将标准答案字母从原标识重映射到新标识，避免出现“选项缺失 D 或数量与字母不对应”。
    /// </summary>
    private static (List<QuestionOption> Options, string Answer) NormalizeChoiceOptions(List<QuestionOption> options, string answer)
    {
        if (options.Count == 0 || options.Count > 26) return (options, answer);
        var map = new Dictionary<char, char>();
        var normalized = new List<QuestionOption>(options.Count);
        for (var i = 0; i < options.Count; i++)
        {
            var oldLabel = options[i].Label.Length > 0 ? options[i].Label[0] : (char)('A' + i);
            var newLabel = (char)('A' + i);
            if (!map.ContainsKey(oldLabel)) map[oldLabel] = newLabel;
            normalized.Add(new QuestionOption { Label = newLabel.ToString(), Text = options[i].Text });
        }
        if (answer.Length == 0) return (normalized, answer);

        var remapped = new SortedSet<char>();
        foreach (var ch in answer.ToUpperInvariant())
        {
            if (ch < 'A' || ch > 'Z') continue;
            remapped.Add(map.TryGetValue(ch, out var mapped) ? mapped : ch);
        }
        return (normalized, new string(remapped.ToArray()));
    }
}
