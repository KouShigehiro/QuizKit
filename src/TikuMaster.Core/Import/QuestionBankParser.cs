using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Import;

/// <summary>
/// Word 题库解析核心：把段落/表格文本流解析成结构化题目与标准答案。
/// 支持：大题标题、内联/分行选项、题后答案、集中参考答案（紧凑与逐题格式）、表格题库，
/// 并对常见格式偏差（全角字母、题号后缺标点、答案含解析等）做容错处理。
/// </summary>
public sealed partial class QuestionBankParser
{
    private enum EntryMode { Stem, Options, Answer, Analysis, Keywords }

    private sealed class SectionContext
    {
        public QuestionType? Type { get; init; }
        public double? PerQuestionScore { get; init; }
        public double? TotalScore { get; init; }
        public string RawHeader { get; init; } = string.Empty;
    }

    private sealed class QuestionDraft
    {
        public int Number { get; init; }
        public SectionContext? Section { get; init; }
        public QuestionType? TypeOverride { get; init; }
        public double? ScoreOverride { get; init; }
        public int Order { get; init; }
        public StringBuilder Stem { get; } = new();
        public List<QuestionOption> Options { get; } = new();
        public string? RawAnswer { get; set; }
        public string? AnalysisRaw { get; set; }
        public string? KeywordsRaw { get; set; }
        public EntryMode Mode { get; set; } = EntryMode.Stem;
    }

    private sealed class TableQuestionRow
    {
        public int? Number { get; init; }
        public QuestionType? TypeHint { get; init; }
        public string Stem { get; init; } = string.Empty;
        public string Options { get; init; } = string.Empty;
        public string Answer { get; init; } = string.Empty;
        public string Analysis { get; init; } = string.Empty;
        public double? Score { get; init; }
        public string Keywords { get; init; } = string.Empty;
    }

    private abstract record ParseEvent(int Order);
    private sealed record LineEvent(int Order, string Text) : ParseEvent(Order);
    private sealed record AnswerKeyTableEvent(int Order) : ParseEvent(Order);
    private sealed record RowQuestionEvent(int Order, TableQuestionRow Row) : ParseEvent(Order);

    private readonly List<QuestionDraft> _drafts = new();
    private readonly List<AnswerEntry> _answers = new();
    private readonly List<string> _warnings = new();
    private readonly List<string> _preamble = new();

    private SectionContext? _section;
    private QuestionDraft? _current;
    private AnswerEntryBuilder? _answerCurrent;
    private AnswerSectionContext? _answerSection;
    private AnswerStartStyle _answerStyle = AnswerStartStyle.Unknown;
    private int _lastAnswerNumber;
    private bool _inAnswer;
    private bool _seenSection;
    private int _lastQuestionNumber;

    public static ImportResult Parse(DocxContent content, string sourceFile, string? fallbackTitle = null)
    {
        var parser = new QuestionBankParser();
        return parser.Run(content, sourceFile, fallbackTitle);
    }

    private ImportResult Run(DocxContent content, string sourceFile, string? fallbackTitle)
    {
        var events = BuildEvents(content);
        foreach (var ev in events)
        {
            switch (ev)
            {
                case AnswerKeyTableEvent:
                    FlushCurrentQuestion();
                    FlushAnswerEntry();
                    _inAnswer = true;
                    _answerSection = new AnswerSectionContext();
                    _answerStyle = AnswerStartStyle.Unknown;
                    _lastAnswerNumber = 0;
                    break;

                case RowQuestionEvent rowEvent:
                    if (!_inAnswer) ProcessRowQuestion(rowEvent.Row, rowEvent.Order);
                    break;

                case LineEvent lineEvent:
                    ProcessLine(lineEvent.Text, lineEvent.Order);
                    break;
            }
        }

        FlushCurrentQuestion();
        FlushAnswerEntry();

        return Assemble(sourceFile, fallbackTitle);
    }

    // ───────────────────────── 文档事件流构建 ─────────────────────────

    private static List<ParseEvent> BuildEvents(DocxContent content)
    {
        var events = new List<ParseEvent>();
        var order = 0;

        foreach (var block in content.Blocks)
        {
            if (block is ParagraphBlock paragraph)
            {
                foreach (var line in TextNormalizer.SplitNonEmptyLines(paragraph.Text))
                    events.Add(new LineEvent(order++, line));
            }
            else if (block is TableBlock table)
            {
                if (TryBuildQuestionTable(table.Rows, out var rowQuestions))
                {
                    foreach (var row in rowQuestions)
                        events.Add(new RowQuestionEvent(order++, row));
                }
                else if (TryBuildAnswerKeyTable(table.Rows, out var answerLines))
                {
                    events.Add(new AnswerKeyTableEvent(order++));
                    foreach (var line in answerLines)
                        events.Add(new LineEvent(order++, line));
                }
                else
                {
                    foreach (var line in FlattenGenericTable(table.Rows))
                        events.Add(new LineEvent(order++, line));
                }
            }
        }

        return events;
    }

    private static string CleanCell(string? cell)
    {
        if (string.IsNullOrWhiteSpace(cell)) return string.Empty;
        return cell.Replace("\r", "\n").Trim();
    }

    private static string HeaderKey(string? cell)
    {
        return TextNormalizer.CleanLine(cell).Replace("\n", string.Empty).Replace(" ", string.Empty);
    }

    private static bool TryBuildQuestionTable(IReadOnlyList<IReadOnlyList<string>> rows, out List<TableQuestionRow> result)
    {
        result = new List<TableQuestionRow>();
        if (rows.Count < 2) return false;

        var header = rows[0];
        int typeCol = -1, stemCol = -1, optionsCol = -1, answerCol = -1, analysisCol = -1, scoreCol = -1, keywordsCol = -1, numberCol = -1;

        for (var c = 0; c < header.Count; c++)
        {
            var h = HeaderKey(header[c]);
            if (h.Length == 0) continue;

            if (analysisCol < 0 && (h.Contains("解析") || h.Contains("详解"))) analysisCol = c;
            else if (answerCol < 0 && h.Contains("答案")) answerCol = c;
            else if (optionsCol < 0 && h.Contains("选项")) optionsCol = c;
            else if (stemCol < 0 && (h.Contains("题干") || h.Contains("题目") || h.Contains("问题") || h.Contains("试题") || h == "内容")) stemCol = c;
            else if (typeCol < 0 && (h.Contains("题型") || h.Contains("类型") || h == "类别")) typeCol = c;
            else if (scoreCol < 0 && (h.Contains("分值") || h.Contains("分数") || h == "分")) scoreCol = c;
            else if (keywordsCol < 0 && (h.Contains("关键词") || h.Contains("得分点") || h.Contains("给分点") || h.Contains("评分点"))) keywordsCol = c;
            else if (numberCol < 0 && (h.Contains("题号") || h == "序号" || h == "编号")) numberCol = c;
        }

        if (stemCol < 0 || answerCol < 0) return false;

        string Cell(IReadOnlyList<string> row, int col) => col >= 0 && col < row.Count ? CleanCell(row[col]) : string.Empty;

        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            var stem = Cell(row, stemCol);
            if (string.IsNullOrWhiteSpace(stem)) continue;

            int? number = null;
            if (numberCol >= 0)
            {
                var m = Regex.Match(Cell(row, numberCol), @"\d{1,4}");
                if (m.Success && int.TryParse(m.Value, out var n)) number = n;
            }

            double? score = null;
            if (scoreCol >= 0)
            {
                var m = Regex.Match(Cell(row, scoreCol), @"\d+(?:\.\d+)?");
                if (m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var sc) && sc > 0)
                    score = sc;
            }

            var typeText = typeCol >= 0 ? HeaderKey(Cell(row, typeCol)) : string.Empty;
            result.Add(new TableQuestionRow
            {
                Number = number,
                TypeHint = typeText.Length > 0 ? MapTypeName(typeText) : null,
                Stem = stem,
                Options = Cell(row, optionsCol),
                Answer = Cell(row, answerCol),
                Analysis = Cell(row, analysisCol),
                Score = score,
                Keywords = Cell(row, keywordsCol)
            });
        }

        return result.Count > 0;
    }

    private static bool TryBuildAnswerKeyTable(IReadOnlyList<IReadOnlyList<string>> rows, out List<string> lines)
    {
        lines = new List<string>();
        if (rows.Count < 2) return false;

        var header = rows[0];
        var numberCol = -1;
        var answerCol = -1;
        var analysisCol = -1;
        for (var c = 0; c < header.Count; c++)
        {
            var h = HeaderKey(header[c]);
            if (h.Length == 0) continue;
            if (numberCol < 0 && (h.Contains("题号") || h.Contains("序号") || h.Contains("编号"))) numberCol = c;
            else if (analysisCol < 0 && (h.Contains("解析") || h.Contains("详解"))) analysisCol = c;
            else if (answerCol < 0 && h.Contains("答案")) answerCol = c;
            else if (h.Contains("题干") || h.Contains("题目") || h.Contains("选项") || h.Contains("题型")) return false;
        }
        if (numberCol < 0 || answerCol < 0) return false;

        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (numberCol >= row.Count || answerCol >= row.Count) continue;
            var numMatch = Regex.Match(row[numberCol] ?? string.Empty, @"\d{1,4}");
            if (!numMatch.Success || !int.TryParse(numMatch.Value, out var num)) continue;
            var answerLines = TextNormalizer.SplitNonEmptyLines(row[answerCol]).ToList();
            if (answerLines.Count == 0) continue;

            for (var i = 0; i < answerLines.Count; i++)
                lines.Add(i == 0 ? $"{num}. {answerLines[i]}" : answerLines[i]);

            if (analysisCol >= 0 && analysisCol < row.Count)
            {
                var analysisLines = TextNormalizer.SplitNonEmptyLines(row[analysisCol]).ToList();
                for (var i = 0; i < analysisLines.Count; i++)
                    lines.Add(i == 0 ? "解析：" + analysisLines[i] : analysisLines[i]);
            }
        }

        return lines.Count > 0;
    }

    private static IEnumerable<string> FlattenGenericTable(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        foreach (var row in rows)
        {
            var cells = row.Select(c => (c ?? string.Empty).Replace("\r", string.Empty).Trim())
                .Where(c => c.Length > 0).ToList();
            if (cells.Count == 0) continue;

            string joined;
            if (cells.Count >= 2 && Regex.IsMatch(cells[0], @"^\d{1,4}$"))
                joined = cells[0] + ". " + string.Join("  ", cells.Skip(1));
            else
                joined = string.Join("  ", cells);

            foreach (var line in TextNormalizer.SplitNonEmptyLines(joined))
                yield return line;
        }
    }

    // ───────────────────────── 题目区域处理 ─────────────────────────

    private void ProcessLine(string line, int order)
    {
        var text = line.Trim();
        if (text.Length == 0) return;

        if (_inAnswer)
        {
            ProcessAnswerLine(text);
            return;
        }

        if (IsChapterBoundary(text))
        {
            // 章节切换：结束上一题并将题号计数归零，兼容按章独立编号的整本题库文档
            FlushCurrentQuestion();
            _section = null;
            _lastQuestionNumber = 0;
            return;
        }

        if (TryParseSectionHeader(text, out var section))
        {
            FlushCurrentQuestion();
            _section = section;
            _seenSection = true;
            _lastQuestionNumber = 0;
            return;
        }

        if (TryConsumeAnswerHeadingWithContent(text, out var answerContent))
        {
            if (_current is not null || _drafts.Count > 0)
            {
                FlushCurrentQuestion();
                FlushAnswerEntry();
                _inAnswer = true;
                _answerSection = new AnswerSectionContext();
                _answerStyle = AnswerStartStyle.Unknown;
                _lastAnswerNumber = 0;
                ProcessAnswerLineCore(answerContent);
            }
            return;
        }

        if (IsAnswerHeading(text))
        {
            if (_current is not null || _drafts.Count > 0)
            {
                FlushCurrentQuestion();
                FlushAnswerEntry();
                _inAnswer = true;
                _answerSection = new AnswerSectionContext();
                _answerStyle = AnswerStartStyle.Unknown;
                _lastAnswerNumber = 0;
            }
            return;
        }

        if (TryParseQuestionStart(text, out var number, out var rest))
        {
            FlushCurrentQuestion();
            var inlineType = StripLeadingInlineTypeTag(ref rest);
            _current = new QuestionDraft { Number = number, Section = _section, TypeOverride = inlineType, Order = order };
            _lastQuestionNumber = number;
            foreach (var piece in SplitInlineMarkers(rest))
                ProcessQuestionContent(piece);
            return;
        }

        if (_current is not null)
        {
            foreach (var piece in SplitInlineMarkers(text))
                ProcessQuestionContent(piece);
            return;
        }

        if (!_seenSection)
            _preamble.Add(text);
    }

    private bool TryParseQuestionStart(string line, out int number, out string rest)
    {
        rest = string.Empty;
        number = 0;
        if (!TryParseNumberedStart(line, out var parsedNumber, out rest, allowParen: true, allowSpaceForm: true, out var style))
            return false;
        if (parsedNumber <= 0) return false;

        // 带【单选】【多选】【判断】等显式题型标签的行一定是新题：
        // 即使原文题号有笔误（如 1031 误写成 2930）或跨节重排，也能按顺序恢复收录
        if (InlineQuestionTypeTagRegex.IsMatch(rest))
        {
            number = _lastQuestionNumber == 0 || parsedNumber == _lastQuestionNumber + 1
                ? parsedNumber
                : _lastQuestionNumber + 1;
            return true;
        }

        var accepted = style switch
        {
            NumberStartStyle.Dot => _lastQuestionNumber == 0 || parsedNumber > _lastQuestionNumber,
            NumberStartStyle.Paren => _lastQuestionNumber == 0 || parsedNumber == _lastQuestionNumber + 1,
            _ => parsedNumber == _lastQuestionNumber + 1
        };
        if (!accepted) return false;
        number = parsedNumber;
        return true;
    }

    private void ProcessRowQuestion(TableQuestionRow row, int order)
    {
        FlushCurrentQuestion();
        var number = row.Number ?? (_lastQuestionNumber + 1);
        _current = new QuestionDraft
        {
            Number = number,
            Section = _section,
            TypeOverride = row.TypeHint,
            ScoreOverride = row.Score,
            Order = order
        };
        _lastQuestionNumber = number;

        if (!string.IsNullOrWhiteSpace(row.Stem))
        {
            foreach (var line in TextNormalizer.SplitNonEmptyLines(row.Stem))
            {
                foreach (var piece in SplitInlineMarkers(line))
                    ProcessQuestionContent(piece);
            }
        }

        if (!string.IsNullOrWhiteSpace(row.Options))
        {
            foreach (var line in TextNormalizer.SplitNonEmptyLines(row.Options))
                ProcessQuestionContent(line);
        }

        InjectLabeledContent("答案", row.Answer);
        InjectLabeledContent("解析", row.Analysis);
        InjectLabeledContent("关键词", row.Keywords);

        FlushCurrentQuestion();
    }

    private void InjectLabeledContent(string label, string content)
    {
        if (string.IsNullOrWhiteSpace(content) || _current is null) return;
        var lines = TextNormalizer.SplitNonEmptyLines(content).ToList();
        if (lines.Count == 0) return;
        ProcessQuestionContent($"{label}：{lines[0]}");
        for (var i = 1; i < lines.Count; i++)
            ProcessQuestionContent(lines[i]);
    }

    private void ProcessQuestionContent(string piece)
    {
        if (_current is null) return;
        var text = piece.Trim();
        if (text.Length == 0) return;

        // 已经进入解析后，段内再次出现的“答案：/解析：”属于解析正文（常见于原文解析中夹带未编号题目），
        // 不应覆盖或拼接本题的标准答案；仅保留关键词标记的识别。
        if (_current.Mode == EntryMode.Analysis && _current.AnalysisRaw is not null)
        {
            if (TryMatchKeywordsLabel(text, out var trailingKeywords))
            {
                _current.KeywordsRaw = AppendKeywordValue(_current.KeywordsRaw, trailingKeywords);
                _current.Mode = EntryMode.Keywords;
                return;
            }
            _current.AnalysisRaw = AppendLineValue(_current.AnalysisRaw, text);
            return;
        }

        if (TryMatchAnswerLabel(text, out var answerValue))
        {
            _current.RawAnswer = AppendLineValue(_current.RawAnswer, answerValue);
            _current.Mode = EntryMode.Answer;
            return;
        }
        if (TryMatchKeywordsLabel(text, out var keywordsValue))
        {
            _current.KeywordsRaw = AppendKeywordValue(_current.KeywordsRaw, keywordsValue);
            _current.Mode = EntryMode.Keywords;
            return;
        }
        if (TryMatchAnalysisLabel(text, out var analysisValue))
        {
            _current.AnalysisRaw = AppendLineValue(_current.AnalysisRaw, analysisValue);
            _current.Mode = EntryMode.Analysis;
            return;
        }

        if (_current.Mode == EntryMode.Analysis && _current.AnalysisRaw is not null)
        {
            _current.AnalysisRaw = AppendLineValue(_current.AnalysisRaw, text);
            return;
        }
        if (_current.Mode == EntryMode.Keywords && _current.KeywordsRaw is not null)
        {
            _current.KeywordsRaw = AppendKeywordValue(_current.KeywordsRaw, text);
            return;
        }

        if (TryConsumeOptionLine(text, _current))
            return;

        if (_current.Options.Count > 0)
        {
            AppendToLastOption(_current, text);
            return;
        }

        if (_current.Mode == EntryMode.Answer && _current.RawAnswer is not null)
        {
            _current.RawAnswer = AppendLineValue(_current.RawAnswer, text);
            return;
        }

        AppendStemLine(_current, text);
        _current.Mode = EntryMode.Stem;
    }

    private static void AppendStemLine(QuestionDraft draft, string text)
    {
        var value = text.Trim();
        if (value.Length == 0) return;
        if (draft.Stem.Length > 0) draft.Stem.Append('\n');
        draft.Stem.Append(value);
    }

    private static string? AppendLineValue(string? existing, string value)
    {
        var v = value.Trim();
        if (v.Length == 0) return existing ?? string.Empty;
        if (string.IsNullOrWhiteSpace(existing)) return v;
        return existing.TrimEnd() + "\n" + v;
    }

    private static string? AppendKeywordValue(string? existing, string value)
    {
        var v = value.Trim().Trim('；', ';', '，', ',');
        if (v.Length == 0) return existing;
        if (string.IsNullOrWhiteSpace(existing)) return v;
        return existing.TrimEnd('；', ';', ' ', '\n') + "；" + v;
    }

    private void FlushCurrentQuestion()
    {
        if (_current is null) return;
        _drafts.Add(_current);
        _current = null;
    }

    // ───────────────────────── 答案匹配与组装 ─────────────────────────

    private ImportResult Assemble(string sourceFile, string? fallbackTitle)
    {
        var drafts = _drafts;
        if (drafts.Count == 0)
        {
            throw new ImportException(
                "没有在文档中识别到题目。请确认题目按“1. 题干”“2. 题干”的格式编号，并包含“参考答案”部分或题后答案。\n" +
                "支持的常见格式：一、单项选择题（每题2分）…… 1. 题干（ ）A. … B. … 参考答案：1.A 2.B");
        }

        var assigned = MapAnswers(drafts, _answers);
        var accepted = new List<(QuestionDraft Draft, Question Question, double? ScoreOverride)>();

        for (var i = 0; i < drafts.Count; i++)
        {
            var draft = drafts[i];
            var entry = assigned[i];
            var inlineAnswer = draft.RawAnswer;
            var hasInline = !string.IsNullOrWhiteSpace(inlineAnswer);

            if (entry is not null)
            {
                if (!hasInline) draft.RawAnswer = entry.Text;
                if (string.IsNullOrWhiteSpace(draft.AnalysisRaw)) draft.AnalysisRaw = entry.Analysis;
                if (string.IsNullOrWhiteSpace(draft.KeywordsRaw)) draft.KeywordsRaw = entry.KeywordsRaw;
            }

            var question = TryBuildQuestion(draft, out var scoreOverride, out var skipReason);
            if (question is not null)
            {
                accepted.Add((draft, question, scoreOverride));
            }
            else if (!string.IsNullOrEmpty(skipReason))
            {
                if (!_warnings.Contains(skipReason)) _warnings.Add(skipReason);
            }
        }

        if (accepted.Count == 0)
        {
            var anyAnswer = _answers.Count > 0 || drafts.Any(d => !string.IsNullOrWhiteSpace(d.RawAnswer));
            if (!anyAnswer)
            {
                throw new ImportException(
                    "已识别到题目，但没有找到标准答案。请在文档末尾添加“参考答案”部分（例如“参考答案：1.A 2.B 3.√”或逐题列出），"
                    + "也可以在每道题后直接写“答案：A”或“【答案】A”。");
            }
            throw new ImportException(
                "识别到了题目和答案，但未能正确匹配。请检查答案编号是否与题号一致，或答案是否位于“参考答案”标题之后。\n" +
                string.Join("\n", _warnings.Take(3)));
        }

        AssignScores(accepted, _warnings);

        var bank = new QuestionBank
        {
            Title = ChooseTitle(sourceFile, fallbackTitle),
            SourceFile = Path.GetFileName(sourceFile),
            ImportedAtUtc = DateTime.UtcNow,
            Questions = accepted.Select(a => a.Question).ToList()
        };

        return new ImportResult
        {
            Bank = bank,
            Warnings = _warnings.Distinct().ToList()
        };
    }

    private List<AnswerEntry?> MapAnswers(List<QuestionDraft> drafts, List<AnswerEntry> entries)
    {
        var assigned = new AnswerEntry?[drafts.Count];
        if (entries.Count == 0) return assigned.ToList();

        var missing = Enumerable.Range(0, drafts.Count)
            .Where(i => string.IsNullOrWhiteSpace(drafts[i].RawAnswer)).ToList();
        if (missing.Count == 0)
        {
            // 所有题目都有题后答案，集中答案仅用于补充解析
            var map = entries.GroupBy(e => e.Number).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
            for (var i = 0; i < drafts.Count; i++)
                if (map.TryGetValue(drafts[i].Number, out var e)) assigned[i] = e;
            return assigned.ToList();
        }

        var entryNumbersUnique = entries.Select(e => e.Number).Distinct().Count() == entries.Count;
        var draftNumbersUnique = drafts.Select(d => d.Number).Distinct().Count() == drafts.Count;
        var missingNumbersUnique = missing.Select(i => drafts[i].Number).Distinct().Count() == missing.Count;

        // 1) 题号唯一：按题号精确匹配
        if (entryNumbersUnique && (draftNumbersUnique || missingNumbersUnique))
        {
            var map = entries.ToDictionary(e => e.Number);
            if (draftNumbersUnique)
            {
                for (var i = 0; i < drafts.Count; i++)
                    if (map.TryGetValue(drafts[i].Number, out var e)) assigned[i] = e;
            }
            else
            {
                foreach (var i in missing)
                    if (map.TryGetValue(drafts[i].Number, out var e)) assigned[i] = e;
            }
            return assigned.ToList();
        }

        // 2) 答案数量与缺失答案的题目数量一致：按顺序配对
        if (entries.Count == missing.Count)
        {
            for (var k = 0; k < missing.Count; k++)
                assigned[missing[k]] = entries[k];
            return assigned.ToList();
        }

        // 3) 答案数量与总题数一致：按顺序整体配对
        if (entries.Count == drafts.Count)
        {
            for (var i = 0; i < drafts.Count; i++)
                assigned[i] = entries[i];
            return assigned.ToList();
        }

        // 4) 先按相同题号贪心匹配，剩余按顺序补齐
        var used = new bool[entries.Count];
        foreach (var i in missing)
        {
            for (var j = 0; j < entries.Count; j++)
            {
                if (used[j]) continue;
                if (entries[j].Number == drafts[i].Number)
                {
                    assigned[i] = entries[j];
                    used[j] = true;
                    break;
                }
            }
        }

        var leftDrafts = missing.Where(i => assigned[i] is null).ToList();
        var leftEntries = Enumerable.Range(0, entries.Count).Where(j => !used[j]).ToList();
        if (leftDrafts.Count == leftEntries.Count)
        {
            for (var k = 0; k < leftDrafts.Count; k++)
            {
                assigned[leftDrafts[k]] = entries[leftEntries[k]];
                used[leftEntries[k]] = true;
            }
        }

        // 对已有题后答案的题目，尽量补充同题号的解析
        for (var i = 0; i < drafts.Count; i++)
        {
            if (assigned[i] is not null) continue;
            for (var j = 0; j < entries.Count; j++)
            {
                if (used[j]) continue;
                if (entries[j].Number == drafts[i].Number)
                {
                    assigned[i] = entries[j];
                    used[j] = true;
                    break;
                }
            }
        }

        return assigned.ToList();
    }

    private void AssignScores(List<(QuestionDraft Draft, Question Question, double? ScoreOverride)> accepted, List<string> warnings)
    {
        foreach (var group in accepted.GroupBy(a => a.Draft.Section))
        {
            var section = group.Key;
            var items = group.ToList();
            var perScore = section?.PerQuestionScore;
            var totalScore = section?.TotalScore;

            // 显式分值（题干标注 / 表格分值列 / 大题每小题分值）优先，但需符合题型常规区间
            foreach (var item in items)
            {
                var explicitScore = item.ScoreOverride is > 0
                    ? item.ScoreOverride.Value
                    : perScore is > 0 ? perScore.Value : (double?)null;
                if (explicitScore is > 0)
                {
                    var normalized = item.Question.Type.NormalizeScore(explicitScore.Value);
                    if (Math.Abs(normalized - explicitScore.Value) > 0.0001)
                    {
                        var range = item.Question.Type.ScoreRange();
                        warnings.Add($"第 {item.Question.Number} 题分值 {explicitScore.Value:0.##} 分超出{item.Question.Type.ToDisplayName()}常规区间（{range.Min:0.##}–{range.Max:0.##} 分），已按常规分值调整为 {normalized:0.##} 分。");
                    }
                    item.Question.Score = normalized;
                    continue;
                }

                // 未标注单题分值但给出了大题总分：按题均分配，四舍五入到 0.5 分并约束到题型常规区间
                item.Question.Score = 0;
            }

            var pending = items.Where(i => i.Question.Score <= 0).ToList();
            var distributed = false;
            if (pending.Count > 0 && totalScore is > 0)
            {
                var fixedSum = items.Where(i => i.Question.Score > 0).Sum(i => i.Question.Score);
                var remaining = totalScore.Value - fixedSum;
                if (remaining > 0)
                {
                    var average = remaining / pending.Count;
                    foreach (var item in pending)
                        item.Question.Score = item.Question.Type.NormalizeScore(average);
                    distributed = true;
                }
            }

            foreach (var item in items)
            {
                if (item.Question.Score <= 0)
                {
                    var blankCount = item.Question.Type == QuestionType.FillBlank ? item.Question.Blanks.Count : 0;
                    item.Question.Score = item.Question.Type.DefaultScore(blankCount);
                }
                item.Question.Score = Math.Round(item.Question.Score, 2, MidpointRounding.AwayFromZero);
            }

            if (section?.PerQuestionScore is null && section?.TotalScore is > 0 &&
                pending.Count > 0 && !distributed)
            {
                warnings.Add($"“{section.RawHeader}”的总分不足以分配给题目，已按题型默认分值计分。");
            }
        }
    }

    private string ChooseTitle(string sourceFile, string? fallbackTitle)
    {
        foreach (var line in _preamble)
        {
            var text = line.Trim();
            if (text.Length < 2) continue;
            if (Regex.IsMatch(text, @"^(?:考试时间|答题时间|注意事项|考生须知|考试须知|本试卷|满分|姓名|班级|学号|说明|请将|请在|命题|总分|题号|得分|评卷)"))
                continue;
            if (text.Length > 70) text = text[..70];
            return text.Trim('《', '》', ' ');
        }
        if (!string.IsNullOrWhiteSpace(fallbackTitle)) return fallbackTitle.Trim();
        var name = Path.GetFileNameWithoutExtension(sourceFile);
        return string.IsNullOrWhiteSpace(name) ? "导入题库" : name;
    }

    // ───────────────────────── 单题构建 ─────────────────────────

    private static readonly HashSet<string> TrueWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "√", "✓", "✔", "对", "正确", "是", "T", "TRUE", "Y", "YES", "成立", "真"
    };

    private static readonly HashSet<string> FalseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "×", "✗", "✘", "X", "错", "错误", "否", "F", "FALSE", "N", "NO", "不成立", "假"
    };

    private static List<QuestionOption> DefaultTrueFalseOptions() => new()
    {
        new QuestionOption { Label = "A", Text = "正确" },
        new QuestionOption { Label = "B", Text = "错误" }
    };

    private Question? TryBuildQuestion(QuestionDraft draft, out double? scoreOverride, out string skipReason)
    {
        skipReason = string.Empty;
        scoreOverride = draft.ScoreOverride;
        var localWarnings = new List<string>();
        var hint = draft.TypeOverride ?? draft.Section?.Type;

        var stem = draft.Stem.ToString().Trim();
        var options = draft.Options.Select(o => new QuestionOption { Label = o.Label, Text = o.Text }).ToList();

        if (options.Count == 0 && hint is not (QuestionType.FillBlank or QuestionType.ShortAnswer) && stem.Length > 0)
        {
            if (TryExtractInlineOptions(stem, out var stemPrefix, out var inlineOptions))
            {
                stem = stemPrefix.Trim();
                options = inlineOptions;
            }
        }

        if (options.Count > 0)
            options = CleanupOptions(options).Options;

        var rawAnswer = (draft.RawAnswer ?? string.Empty).Trim();
        if (rawAnswer.Length == 0)
        {
            skipReason = $"第 {draft.Number} 题未找到匹配的标准答案，已跳过。";
            return null;
        }

        // 题干中的分值标记，如“（2分）”
        var scoreMatches = StemScoreMarker.Matches(stem);
        if (scoreMatches.Count > 0)
        {
            if (scoreOverride is null &&
                double.TryParse(scoreMatches[0].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var stemScore) &&
                stemScore > 0)
                scoreOverride = stemScore;
            stem = StemScoreMarker.Replace(stem, string.Empty);
        }

        stem = NormalizeStem(stem);
        if (stem.Length == 0)
        {
            skipReason = $"第 {draft.Number} 题题干为空，已跳过。";
            return null;
        }

        var analysis = StripAnalysisLabels(draft.AnalysisRaw ?? string.Empty);
        var keywordsRaw = draft.KeywordsRaw ?? string.Empty;
        var cleanRaw = StripAnswerLabels(rawAnswer);
        var (answerWithoutKeywords, embeddedKeywords) = ExtractKeywordLines(cleanRaw);
        keywordsRaw = JoinKeywordValues(keywordsRaw, embeddedKeywords);
        cleanRaw = answerWithoutKeywords.Trim();

        // 答案引用了缺失的选项字母时，尝试从已有选项文本中拆出被空白粘连的选项（如“A．限制 B淘汰”）
        if (options.Count > 0)
            options = RepairOptionsFromAnswer(options, cleanRaw);

        if (cleanRaw.Length == 0)
        {
            skipReason = $"第 {draft.Number} 题的标准答案为空，已跳过。";
            return null;
        }

        QuestionType type;
        var answer = string.Empty;
        var blanks = new List<List<string>>();
        var referenceAnswer = string.Empty;
        var keywords = new List<string>();

        if (hint is QuestionType.SingleChoice or QuestionType.MultipleChoice)
        {
            if (options.Count < 2)
            {
                skipReason = $"第 {draft.Number} 题选项不足两个，无法作为选择题导入，已跳过。";
                return null;
            }

            var (letters, invalid) = ParseChoiceLetters(cleanRaw, options);
            if (hint == QuestionType.SingleChoice &&
                (letters.Length > 1 || invalid.Length > 0) &&
                TryInferSingleChoiceLetterFromAnalysis(analysis, options, out var inferredLetter))
            {
                localWarnings.Add($"第 {draft.Number} 题答案“{Shorten(cleanRaw)}”与单选题不符，已根据解析修正为 {inferredLetter}。");
                letters = inferredLetter;
                invalid = string.Empty;
            }
            if (letters.Length == 0)
            {
                skipReason = $"第 {draft.Number} 题的标准答案“{Shorten(cleanRaw)}”无法识别为选项字母，已跳过。";
                return null;
            }
            if (invalid.Length > 0)
                localWarnings.Add($"第 {draft.Number} 题答案包含超出选项范围的字母 {invalid}，已忽略。");

            type = hint == QuestionType.MultipleChoice
                ? QuestionType.MultipleChoice
                : (letters.Length > 1 ? QuestionType.MultipleChoice : QuestionType.SingleChoice);

            if (hint == QuestionType.SingleChoice && letters.Length > 1)
                localWarnings.Add($"第 {draft.Number} 题位于单选题区，但答案包含多个选项，已自动调整为多选题。");

            answer = letters;
        }
        else if (hint == QuestionType.TrueFalse)
        {
            if (options.Count < 2) options = DefaultTrueFalseOptions();
            if (options.Count > 2) options = options.Take(2).ToList();

            if (!TryParseTrueFalse(cleanRaw, options, out var tfLetter))
            {
                skipReason = $"第 {draft.Number} 题的标准答案“{Shorten(cleanRaw)}”无法识别为正确/错误，已跳过。";
                return null;
            }
            type = QuestionType.TrueFalse;
            answer = tfLetter;
        }
        else if (hint == QuestionType.FillBlank)
        {
            blanks = ParseFillBlanks(cleanRaw, stem);
            if (blanks.Count == 0)
            {
                skipReason = $"第 {draft.Number} 题的填空题答案无法解析，已跳过。";
                return null;
            }
            type = QuestionType.FillBlank;
        }
        else if (hint == QuestionType.ShortAnswer)
        {
            keywords = ShortAnswerKeywordExtractor.ParseExplicit(keywordsRaw);
            referenceAnswer = NormalizeReferenceAnswer(cleanRaw);
            if (referenceAnswer.Length == 0)
            {
                skipReason = $"第 {draft.Number} 题的参考答案为空，已跳过。";
                return null;
            }
            if (keywords.Count == 0) keywords = ShortAnswerKeywordExtractor.Extract(referenceAnswer);
            type = QuestionType.ShortAnswer;
        }
        else
        {
            // 未标注题型：根据选项与答案自动推断
            if (options.Count < 2) options.Clear();

            if (options.Count >= 2)
            {
                var (letters, invalid) = ParseChoiceLetters(cleanRaw, options);
                if (letters.Length > 0)
                {
                    if (invalid.Length > 0)
                        localWarnings.Add($"第 {draft.Number} 题答案包含超出选项范围的字母 {invalid}，已忽略。");
                    type = letters.Length > 1 ? QuestionType.MultipleChoice : QuestionType.SingleChoice;
                    answer = letters;
                }
                else if (TryParseTrueFalse(cleanRaw, options, out var tfLetter))
                {
                    type = QuestionType.TrueFalse;
                    answer = tfLetter;
                }
                else
                {
                    skipReason = $"第 {draft.Number} 题包含选项，但标准答案“{Shorten(cleanRaw)}”无法识别为选项字母或判断结果，已跳过。";
                    return null;
                }
            }
            else if (TryParseTrueFalseWords(cleanRaw, out var tfWordLetter))
            {
                type = QuestionType.TrueFalse;
                options = DefaultTrueFalseOptions();
                answer = tfWordLetter;
            }
            else if (LooksLikeFillBlankStem(stem))
            {
                blanks = ParseFillBlanks(cleanRaw, stem);
                if (blanks.Count == 0)
                {
                    skipReason = $"第 {draft.Number} 题的填空题答案无法解析，已跳过。";
                    return null;
                }
                type = QuestionType.FillBlank;
            }
            else
            {
                type = QuestionType.ShortAnswer;
                keywords = ShortAnswerKeywordExtractor.ParseExplicit(keywordsRaw);
                referenceAnswer = NormalizeReferenceAnswer(cleanRaw);
                if (keywords.Count == 0) keywords = ShortAnswerKeywordExtractor.Extract(referenceAnswer);
            }
        }

        // 选择题/判断题选项标识按实际数量统一规整为 A、B、C…，并同步重映射标准答案字母
        if ((type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse) && options.Count > 0)
            (options, answer) = NormalizeChoiceOptions(options, answer);

        var question = new Question
        {
            Id = Guid.NewGuid().ToString("N"),
            Number = draft.Number,
            Type = type,
            Stem = stem,
            Options = options,
            Answer = answer,
            Blanks = blanks,
            ReferenceAnswer = referenceAnswer,
            Keywords = keywords,
            Analysis = analysis,
            SectionName = draft.Section?.RawHeader ?? string.Empty
        };

        foreach (var warning in localWarnings)
            if (!_warnings.Contains(warning)) _warnings.Add(warning);

        return question;
    }

    private static string NormalizeStem(string stem)
    {
        var text = stem.Replace("\r", "\n").Replace('\u3000', ' ').Trim();
        text = Regex.Replace(text, @"[ \t]+\n", "\n");
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        text = Regex.Replace(text, @"[ \t]{2,}", " ");
        return text.Trim().TrimEnd('；', ';');
    }

    private static string NormalizeReferenceAnswer(string raw)
    {
        var lines = new List<string>();
        foreach (var line in raw.Replace("\r", "\n").Split('\n'))
        {
            var l = line.Trim();
            if (l.Length == 0)
            {
                if (lines.Count > 0 && lines[^1].Length > 0) lines.Add(string.Empty);
                continue;
            }
            l = StripAnswerLabels(l);
            l = Regex.Replace(l, @"^(?:答|解|参考答案)\s*[:：]\s*", string.Empty).Trim();
            if (l.Length > 0) lines.Add(l);
        }
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return string.Join("\n", lines).Trim();
    }

    private static (string Reference, string Keywords) ExtractKeywordLines(string raw)
    {
        var kept = new List<string>();
        var keywordLines = new List<string>();
        foreach (var line in raw.Replace("\r", "\n").Split('\n'))
        {
            var trimmed = line.Trim();
            if (TryMatchKeywordsLabel(trimmed, out var value))
            {
                if (value.Length > 0) keywordLines.Add(value);
                continue;
            }
            kept.Add(line);
        }
        var reference = string.Join("\n", kept).Trim();
        return (reference, string.Join("；", keywordLines));
    }

    private static string JoinKeywordValues(string a, string b)
    {
        a = a.Trim().Trim('；', ';');
        b = b.Trim().Trim('；', ';');
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;
        return a.TrimEnd('；', ';') + "；" + b;
    }

    private static string Shorten(string text, int max = 16)
    {
        var flat = text.Replace("\n", " ").Trim();
        return flat.Length <= max ? flat : flat[..max] + "…";
    }

    // ───────────────────────── 答案类型解析 ─────────────────────────

    /// <summary>
    /// 若标准答案引用了尚不存在的选项字母，则在其他选项文本中寻找“空白 + 字母 + 文本”的粘连片段并拆分
    /// （例：选项 A 的文本为“限制 B淘汰”，答案为 B 时拆出选项 B“淘汰”）。
    /// </summary>
    private static List<QuestionOption> RepairOptionsFromAnswer(List<QuestionOption> options, string rawAnswer)
    {
        var text = StripAnswerLabels(rawAnswer).Normalize(NormalizationForm.FormKC).Trim();
        if (text.Length == 0) return options;
        var compact = Regex.Replace(text, @"[\s\u3000、,，;；/／\\和及与。\.．:：]+", string.Empty);
        if (compact.Length == 0 || !Regex.IsMatch(compact, @"^[A-Za-z]+$")) return options;

        var changed = false;
        foreach (var ch in compact.ToUpperInvariant())
        {
            if (options.Any(o => o.Label.Length > 0 && o.Label[0] == ch)) continue;
            foreach (var option in options)
            {
                if (string.IsNullOrWhiteSpace(option.Text)) continue;
                var m = Regex.Match(option.Text, @"(?<prefix>.+?)\s+" + ch + @"(?<body>[\u4e00-\u9fffA-Za-z].*)$");
                if (!m.Success) continue;
                var prefix = m.Groups["prefix"].Value.Trim();
                var body = CleanOptionBody(m.Groups["body"].Value);
                if (prefix.Length == 0 || body.Length == 0) continue;
                option.Text = prefix;
                options.Add(new QuestionOption { Label = ch.ToString(), Text = body });
                changed = true;
                break;
            }
        }
        return changed ? options.OrderBy(o => o.Label[0]).ToList() : options;
    }

    /// <summary>
    /// 单选题答案与选项不匹配时（如原文把答案误写成 ABCDE 或含不存在的 E），
    /// 尝试从解析里的“正确答案为…：选项内容”反推出唯一匹配的选项字母。
    /// </summary>
    private static bool TryInferSingleChoiceLetterFromAnalysis(string analysis, List<QuestionOption> options, out string letter)
    {
        letter = string.Empty;
        if (string.IsNullOrWhiteSpace(analysis) || options.Count == 0) return false;
        var m = Regex.Match(analysis, @"正确答案(?:为|是)\s*[A-Za-z、,，\s]+?[:：]\s*(?<text>[^。；;\r\n]+)");
        if (!m.Success) return false;
        var target = TextNormalizer.NormalizeForCompare(m.Groups["text"].Value);
        if (target.Length == 0) return false;

        var hits = new List<QuestionOption>();
        foreach (var option in options)
        {
            var text = TextNormalizer.NormalizeForCompare(option.Text);
            if (text.Length == 0) continue;
            if (text == target ||
                (target.Length >= 4 && text.StartsWith(target, StringComparison.Ordinal)) ||
                (text.Length >= 4 && target.StartsWith(text, StringComparison.Ordinal)))
                hits.Add(option);
        }
        if (hits.Count != 1) return false;
        letter = hits[0].Label;
        return true;
    }

    private static (string Letters, string Invalid) ParseChoiceLetters(string raw, List<QuestionOption> options)
    {
        var text = StripAnswerLabels(raw).Normalize(NormalizationForm.FormKC).Trim();
        text = text.TrimEnd('。', '；', ';', '.', ' ');

        var available = new HashSet<char>(options.Select(o => o.Label[0]));
        var compact = Regex.Replace(text, @"[\s\u3000、,，;；/／\\和及与。\.．:：]+", string.Empty);
        if (compact.Length > 0 && Regex.IsMatch(compact, @"^[A-Za-z]+$"))
            return ValidateLetters(compact, available);

        // 支持“A. 选项内容”形式
        var m = Regex.Match(text, @"^[（(【\[]?\s*([A-Za-z])\s*[）)】\]]?\s*[\.．、:：\)）]?\s*(.+)$", RegexOptions.Singleline);
        if (m.Success)
        {
            var letter = m.Groups[1].Value.ToUpperInvariant()[0];
            var rest = TextNormalizer.NormalizeForCompare(m.Groups[2].Value);
            if (rest.Length > 0 && available.Contains(letter))
            {
                var opt = options.FirstOrDefault(o => o.Label[0] == letter && TextNormalizer.NormalizeForCompare(o.Text) == rest);
                if (opt is not null) return (letter.ToString(), string.Empty);
            }
        }

        return (string.Empty, string.Empty);
    }

    private static (string Letters, string Invalid) ValidateLetters(string compact, HashSet<char> available)
    {
        var valid = new SortedSet<char>();
        var invalid = new SortedSet<char>();
        foreach (var ch in compact.ToUpperInvariant())
        {
            if (ch < 'A' || ch > 'Z') continue;
            if (available.Contains(ch)) valid.Add(ch);
            else invalid.Add(ch);
        }
        return (new string(valid.ToArray()), new string(invalid.ToArray()));
    }

    private static bool TryParseTrueFalseWords(string raw, out string letter)
    {
        letter = string.Empty;
        var text = StripAnswerLabels(raw).Normalize(NormalizationForm.FormKC).Trim();
        text = text.Trim('。', '.', '；', ';', ' ', '（', '）', '(', ')', '【', '】', '[', ']');
        if (TrueWords.Contains(text))
        {
            letter = "A";
            return true;
        }
        if (FalseWords.Contains(text))
        {
            letter = "B";
            return true;
        }
        return false;
    }

    private static bool TryParseTrueFalse(string raw, List<QuestionOption> options, out string letter)
    {
        letter = string.Empty;
        var text = StripAnswerLabels(raw).Normalize(NormalizationForm.FormKC).Trim();
        text = text.TrimEnd('。', '；', ';', '.', ' ');

        // 直接的选项字母
        if (text.Length == 1 && text[0] >= 'A' && text[0] <= 'Z' && options.Any(o => o.Label[0] == text[0]))
        {
            letter = text;
            return true;
        }

        // “A. 正确”形式
        var m = Regex.Match(text, @"^[（(【\[]?\s*([A-Za-z])\s*[）)】\]]?\s*[\.．、:：\)）]\s*(.+)$", RegexOptions.Singleline);
        if (m.Success)
        {
            var l = m.Groups[1].Value.ToUpperInvariant()[0];
            var rest = TextNormalizer.NormalizeForCompare(m.Groups[2].Value);
            var opt = options.FirstOrDefault(o => o.Label[0] == l);
            if (opt is not null && TextNormalizer.NormalizeForCompare(opt.Text) == rest)
            {
                letter = l.ToString();
                return true;
            }
        }

        bool isTrue;
        var flat = text.Trim('（', '）', '(', ')', '【', '】', '[', ']');
        if (TrueWords.Contains(flat)) isTrue = true;
        else if (FalseWords.Contains(flat)) isTrue = false;
        else return false;

        var wantTrue = isTrue;
        var matching = options.FirstOrDefault(o =>
        {
            var norm = TextNormalizer.NormalizeForCompare(o.Text).ToUpperInvariant();
            return wantTrue
                ? norm is "正确" or "对" or "是" or "TRUE" or "T" or "YES" or "Y" or "√" or "成立" or "真"
                : norm is "错误" or "错" or "否" or "FALSE" or "F" or "NO" or "N" or "×" or "不成立" or "假";
        });
        if (matching is not null)
        {
            letter = matching.Label;
            return true;
        }

        var fallback = isTrue ? "A" : "B";
        if (options.Any(o => o.Label == fallback))
        {
            letter = fallback;
            return true;
        }
        return false;
    }

    private static bool LooksLikeFillBlankStem(string stem)
    {
        return BlankMarkerRegex.IsMatch(stem) || EmptyParenRegex.IsMatch(stem);
    }

    private static int CountStemBlanks(string stem)
    {
        var underscores = Regex.Matches(stem, @"_{2,}|＿{2,}").Count;
        var parens = EmptyParenRegex.Matches(stem).Count;
        return Math.Max(1, underscores + parens);
    }

    private static List<List<string>> ParseFillBlanks(string rawAnswer, string stem)
    {
        var text = StripAnswerLabels(rawAnswer).Normalize(NormalizationForm.FormKC).Replace("\r", "\n").Trim();
        if (text.Length == 0) return new List<List<string>>();

        var explicitParts = TrySplitNumberedFill(text);
        var stemBlanks = CountStemBlanks(stem);
        List<string> parts;

        if (explicitParts.Count >= 2)
        {
            parts = explicitParts;
        }
        else if (stemBlanks <= 1)
        {
            parts = new List<string> { text };
        }
        else
        {
            var sep = Regex.Split(text, @"[|;；\n]+").Select(CleanFillPart).Where(p => p.Length > 0).ToList();
            if (sep.Count >= 2)
            {
                parts = sep;
            }
            else
            {
                var tokens = Regex.Split(text, @"[\s、，,]").Select(CleanFillPart).Where(p => p.Length > 0).ToList();
                parts = tokens.Count == stemBlanks ? tokens : new List<string> { text };
            }
        }

        var result = new List<List<string>>();
        var singleBlank = parts.Count == 1;
        foreach (var part in parts)
        {
            var cleaned = CleanFillPart(part);
            if (cleaned.Length == 0) continue;
            IEnumerable<string> alternatives;
            if (singleBlank)
            {
                // 两侧都是英文字母/数字的斜杠视为术语的一部分（如 TCP/IP），其余斜杠视为近义分隔符
                alternatives = Regex.Split(cleaned, @"(?<![A-Za-z0-9])/|/(?![A-Za-z0-9])|[|;]");
            }
            else
            {
                alternatives = Regex.Split(cleaned, @"(?<![A-Za-z0-9])/|/(?![A-Za-z0-9])");
            }
            var alts = alternatives.Select(CleanFillPart).Where(a => a.Length > 0).Distinct().ToList();
            if (alts.Count == 0) continue;
            result.Add(alts);
        }

        return result;
    }

    private static string CleanFillPart(string raw)
    {
        var text = raw.Trim();
        text = StripAnswerLabels(text);
        text = text.Trim().TrimEnd('。', '；', ';', '，', ',', ' ');
        return text.Trim();
    }

    private static List<string> TrySplitNumberedFill(string text)
    {
        var result = new List<string>();

        // ① ② ③ …（支持到 ⑳）
        var circled = Regex.Matches(text, @"[①-⑳]");
        if (circled.Count >= 2)
        {
            var prefix = text[..circled[0].Index].Trim().Trim('：', ':', ' ');
            if (prefix.Length == 0)
            {
                for (var i = 0; i < circled.Count; i++)
                {
                    var start = circled[i].Index + circled[i].Length;
                    var end = i + 1 < circled.Count ? circled[i + 1].Index : text.Length;
                    result.Add(text[start..end].Trim());
                }
                return result.Where(p => p.Length > 0).ToList();
            }
        }

        // (1) / 1)
        var matches = Regex.Matches(text, @"(?<!\d)\(?\(\d{1,2}\)\)\s*");
        if (matches.Count >= 2)
        {
            var ok = true;
            for (var i = 0; i < matches.Count; i++)
            {
                if (!int.TryParse(matches[i].Groups[1].Value, out var n) || n != i + 1)
                {
                    ok = false;
                    break;
                }
                if (i == 0 && text[..matches[i].Index].Trim(' ', '：', ':', '；', ';').Length > 0)
                {
                    ok = false;
                    break;
                }
            }
            if (ok)
            {
                for (var i = 0; i < matches.Count; i++)
                {
                    var start = matches[i].Index + matches[i].Length;
                    var end = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
                    result.Add(text[start..end].Trim());
                }
                return result.Where(p => p.Length > 0).ToList();
            }
        }

        return result;
    }
}
