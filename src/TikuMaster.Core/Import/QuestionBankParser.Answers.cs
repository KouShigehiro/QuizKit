using System.Text;
using System.Text.RegularExpressions;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Import;

public sealed partial class QuestionBankParser
{
    private enum AnswerStartStyle { Unknown, Dot, Paren }

    private sealed class AnswerSectionContext
    {
        public QuestionType? TypeHint { get; init; }
    }

    private sealed class AnswerEntryBuilder
    {
        public int Number { get; init; }
        public StringBuilder Text { get; } = new();
        public StringBuilder Analysis { get; } = new();
        public StringBuilder Keywords { get; } = new();
        public EntryMode Mode { get; set; } = EntryMode.Answer;
    }

    private sealed class AnswerEntry
    {
        public int Number { get; init; }
        public string Text { get; init; } = string.Empty;
        public string Analysis { get; set; } = string.Empty;
        public string KeywordsRaw { get; init; } = string.Empty;
    }

    private static readonly Regex CompactAnswerRegex = new(
        @"\s*(?<num>\d{1,4})\s*[\.．、\)）]\s*(?<ans>正确|错误|TRUE|FALSE|√|×|✓|✔|✗|✘|对|错|是|否|[A-Z](?:[、,，]?[A-Z]){0,25}|T)\s*(?=\d{1,4}\s*[\.．、\)）]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex AnalysisMarkerRegex = new(
        @"(?:【\s*(?:答案)?解析\s*】|(?:答案)?解析\s*[:：])",
        RegexOptions.Compiled);

    /// <summary>处理“参考答案”区域中的一行。</summary>
    private void ProcessAnswerLine(string line)
    {
        var text = line.Trim();
        if (text.Length == 0) return;

        if (TryConsumeAnswerHeadingWithContent(text, out var content))
        {
            FlushAnswerEntry();
            _inAnswer = true;
            _answerSection = new AnswerSectionContext();
            _answerStyle = AnswerStartStyle.Unknown;
            _lastAnswerNumber = 0;
            ProcessAnswerLineCore(content);
            return;
        }

        if (IsAnswerHeading(text))
        {
            FlushAnswerEntry();
            _inAnswer = true;
            _answerSection = new AnswerSectionContext();
            _answerStyle = AnswerStartStyle.Unknown;
            _lastAnswerNumber = 0;
            return;
        }

        if (TryParseSectionHeader(text, out var section))
        {
            FlushAnswerEntry();
            _answerSection = new AnswerSectionContext { TypeHint = section.Type };
            _answerStyle = AnswerStartStyle.Unknown;
            _lastAnswerNumber = 0;
            return;
        }

        ProcessAnswerLineCore(text);
    }

    private void ProcessAnswerLineCore(string line)
    {
        var text = line.Trim();
        if (text.Length == 0) return;

        // 紧跟在一行紧凑答案后的独立“解析：……”行，归属上一条答案
        var leadingAnalysis = AnalysisMarkerRegex.Match(text);
        if (leadingAnalysis.Success && leadingAnalysis.Index == 0 && _answerCurrent is null &&
            _answers.Count > 0 && TryMatchAnalysisLabel(text, out var trailingAnalysis))
        {
            var last = _answers[^1];
            if (!string.IsNullOrWhiteSpace(trailingAnalysis))
                last.Analysis = string.IsNullOrWhiteSpace(last.Analysis)
                    ? trailingAnalysis
                    : last.Analysis + "\n" + trailingAnalysis;
            return;
        }

        // 1) 一行内出现多个紧凑答案：1.A 2.B 3.BC 4.√
        var analysisIdx = AnalysisMarkerRegex.Match(text).Index;
        var hasAnalysisSuffix = analysisIdx > 0 && AnalysisMarkerRegex.Match(text).Success;
        var prefixPart = analysisIdx > 0 ? text[..analysisIdx].Trim() : text;
        var suffixPart = analysisIdx > 0 ? text[analysisIdx..].Trim() : string.Empty;
        if (hasAnalysisSuffix)
        {
            prefixPart = prefixPart.TrimEnd('。', '；', ';', '.', ' ');
        }

        if (TryParseCompactAnswerRun(prefixPart, out var compact) &&
            (compact.Count >= 2 || (compact.Count >= 1 && suffixPart.Length > 0)))
        {
            FlushAnswerEntry();
            foreach (var item in compact)
            {
                _answers.Add(new AnswerEntry
                {
                    Number = item.Number,
                    Text = StripAnswerLabels(item.Text),
                    Analysis = string.Empty,
                    KeywordsRaw = string.Empty
                });
                _lastAnswerNumber = item.Number;
            }
            if (suffixPart.Length > 0 && _answers.Count > 0)
            {
                var last = _answers[^1];
                last.Analysis = StripAnalysisLabels(suffixPart);
            }
            _answerStyle = AnswerStartStyle.Dot;
            _answerCurrent = null;
            return;
        }

        // 2) 新答案条目
        if (TryParseAnswerStart(text, out var number, out var rest, out var style))
        {
            if (_answerCurrent is not null && _answerCurrent.Number == number && _answerStyle == AnswerStartStyle.Dot)
            {
                AppendAnswerContent(_answerCurrent, text);
                return;
            }

            FlushAnswerEntry();
            if (_answerStyle == AnswerStartStyle.Unknown)
                _answerStyle = style == NumberStartStyle.Paren ? AnswerStartStyle.Paren : AnswerStartStyle.Dot;

            _answerCurrent = new AnswerEntryBuilder { Number = number };
            _lastAnswerNumber = number;
            if (rest.Length > 0) AppendAnswerContent(_answerCurrent, rest);
            return;
        }

        // 3) 续行
        if (_answerCurrent is not null)
        {
            AppendAnswerContent(_answerCurrent, text);
        }
    }

    private bool TryParseAnswerStart(string line, out int number, out string rest, out NumberStartStyle style)
    {
        style = NumberStartStyle.None;
        var allowParen = _answerStyle is AnswerStartStyle.Unknown or AnswerStartStyle.Paren;
        if (!TryParseNumberedStart(line, out number, out rest, allowParen, allowSpaceForm: false, out style))
            return false;

        if (_answerStyle == AnswerStartStyle.Dot && style == NumberStartStyle.Paren) return false;
        if (_answerStyle == AnswerStartStyle.Paren && style != NumberStartStyle.Paren) return false;
        return true;
    }

    private static bool TryParseCompactAnswerRun(string text, out List<(int Number, string Text)> items)
    {
        items = new List<(int, string)>();
        var s = text.Trim().TrimEnd('。', '；', ';', '.', ' ');
        if (s.Length == 0) return false;

        var pos = 0;
        while (pos < s.Length)
        {
            while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
            if (pos >= s.Length) break;

            var m = CompactAnswerRegex.Match(s, pos);
            if (!m.Success || m.Index != pos) return false;
            if (!int.TryParse(m.Groups["num"].Value, out var num)) return false;
            items.Add((num, m.Groups["ans"].Value.Trim()));
            var newPos = m.Index + m.Length;
            if (newPos <= pos) return false;
            pos = newPos;
        }
        return items.Count > 0 && pos >= s.Length;
    }

    private void AppendAnswerContent(AnswerEntryBuilder builder, string content)
    {
        foreach (var piece in SplitInlineMarkers(content))
        {
            var p = piece.Trim();
            if (p.Length == 0) continue;

            if (TryMatchAnswerLabel(p, out var answerValue))
            {
                builder.Mode = EntryMode.Answer;
                if (answerValue.Length > 0) AppendLine(builder.Text, answerValue);
                continue;
            }
            if (TryMatchAnalysisLabel(p, out var analysisValue))
            {
                builder.Mode = EntryMode.Analysis;
                if (analysisValue.Length > 0) AppendLine(builder.Analysis, analysisValue);
                continue;
            }
            if (TryMatchKeywordsLabel(p, out var keywordValue))
            {
                builder.Mode = EntryMode.Keywords;
                if (keywordValue.Length > 0) AppendKeywords(builder.Keywords, keywordValue);
                continue;
            }

            switch (builder.Mode)
            {
                case EntryMode.Analysis:
                    AppendLine(builder.Analysis, p);
                    break;
                case EntryMode.Keywords:
                    AppendKeywords(builder.Keywords, p);
                    break;
                default:
                    AppendLine(builder.Text, p);
                    break;
            }
        }
    }

    private static void AppendLine(StringBuilder sb, string text)
    {
        var value = text.Trim();
        if (value.Length == 0) return;
        if (sb.Length > 0) sb.Append('\n');
        sb.Append(value);
    }

    private static void AppendKeywords(StringBuilder sb, string text)
    {
        var value = text.Trim().Trim('；', ';', '，', ',');
        if (value.Length == 0) return;
        if (sb.Length > 0) sb.Append('；');
        sb.Append(value);
    }

    private void FlushAnswerEntry()
    {
        if (_answerCurrent is null) return;

        var answerText = _answerCurrent.Text.ToString().Trim();
        var analysis = StripAnalysisLabels(_answerCurrent.Analysis.ToString().Trim());
        var keywords = _answerCurrent.Keywords.ToString().Trim();
        if (answerText.Length > 0 || analysis.Length > 0)
        {
            _answers.Add(new AnswerEntry
            {
                Number = _answerCurrent.Number,
                Text = answerText,
                Analysis = analysis,
                KeywordsRaw = keywords
            });
        }
        _answerCurrent = null;
    }
}
