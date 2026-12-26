using System.Globalization;
using System.Text.RegularExpressions;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Randomization;

/// <summary>
/// 题目伪随机变式生成器：可选开关，默认关闭；
/// 开启后按固定种子确定性生成可变参数、内容变体，对选择题选项乱序（同步重映射标准答案），
/// 并为未使用模板的填空题轮换同义答案顺序、为简答题打乱关键词与要点顺序（均保留全部有效答案/关键词，判分语义不变）。
/// 不修改源题目，相同种子 + 相同题目恒得相同结果。
/// </summary>
public static class PseudoRandomQuestionGenerator
{
    private const ulong PerQuestionMasterSeed = 0x54494B554D415354UL; // "TIKUMAST"

    // 参考答案中含有顺序提示词时不再重排要点，避免破坏“首先/其次/最后”等逻辑关系
    private static readonly Regex ReferenceSequenceCueRegex = new(
        @"(首先|其次|再次|然后|最后|第一|第二|第三|第四|第五|其一|其二|其三|^\s*\d+\s*[\.、．\)）]|[①②③④⑤⑥⑦⑧⑨⑩])",
        RegexOptions.Compiled | RegexOptions.Multiline);

    // 含“以上都对/上述/都不正确”等元选项时不裁剪选项，避免破坏选项间的指代关系
    private static readonly Regex MultipleChoiceMetaOptionRegex = new(
        @"(以上|上述|全都|全部正确|全部不正确|都正确|都不正确|均正确|均不正确)",
        RegexOptions.Compiled);

    // 判断题等价的正误表述组合（True 文本, False 文本）
    private static readonly (string TrueText, string FalseText)[] TrueFalsePairings =
    {
        ("正确", "错误"), ("对", "错"), ("√", "×"), ("TRUE", "FALSE"), ("T", "F"), ("是", "否")
    };

    /// <summary>解析某道题在指定配置下实际使用的种子。</summary>
    public static ulong ResolveSeed(Question question, RandomSeedMode mode, long globalSeed)
    {
        ArgumentNullException.ThrowIfNull(question);
        var key = string.IsNullOrWhiteSpace(question.Id) ? $"number:{question.Number}" : $"question:{question.Id}";
        if (mode == RandomSeedMode.PerQuestion)
        {
            if (question.RandomSeed.HasValue)
                return unchecked((ulong)question.RandomSeed.Value);
            // 单题模式未显式配置种子时，仅由题目自身稳定标识派生，不受全局种子影响
            return PseudoRandom.DeriveSeed(PerQuestionMasterSeed, "per-question:" + key);
        }
        return PseudoRandom.DeriveSeed(unchecked((ulong)globalSeed), "global:" + key);
    }

    /// <summary>生成一道题的展示变式。settings 为空或 Enabled=false 时返回与源题完全一致的内容。</summary>
    public static QuestionVariant Generate(Question question, PseudoRandomSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(question);
        settings ??= new PseudoRandomSettings();
        var variant = QuestionVariant.FromSource(question, settings.Enabled);
        if (!settings.Enabled)
            return variant;

        var seed = ResolveSeed(question, settings.Mode, settings.GlobalSeed);
        variant.SeedUsed = seed;
        var rng = new PseudoRandom(seed);

        // 判断题表述变式使用可顺序推进的种子（全局种子或显式单题种子），
        // 确保同一题连续 10 个种子恰好覆盖全部 10 种表述/顺序组合，相邻种子不重复。
        long? sequentialSeed = settings.Mode switch
        {
            RandomSeedMode.Global => settings.GlobalSeed,
            RandomSeedMode.PerQuestion when question.RandomSeed.HasValue => question.RandomSeed.Value,
            _ => null
        };

        var template = PlaceholderTemplate.Parse(question);
        var resolved = template.TryResolve(question, rng, out var fields, out var variables, out var error);
        if (!resolved)
        {
            // 模板非法或越界：整题回退为原题内容，不进行任何部分替换
            variant.IsTemplateValid = false;
            variant.Warnings = new[] { error ?? "题目变式模板无效，已保留原题内容。" };
            return variant;
        }

        variant.Stem = fields.Stem;
        variant.Options = fields.Options
            .Select((text, i) => new QuestionOption { Label = question.Options[i].Label, Text = text })
            .ToList();
        variant.Blanks = fields.Blanks.Select(b => b.ToList()).ToList();
        variant.ReferenceAnswer = fields.ReferenceAnswer;
        variant.Keywords = fields.Keywords.ToList();
        variant.Analysis = fields.Analysis;
        variant.Variables = new Dictionary<string, string>(variables);
        variant.TemplateApplied = template.HasTemplate;

        if (question.Type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse
            && variant.Options.Count > 1)
        {
            if (question.Type == QuestionType.MultipleChoice)
                BuildMultipleChoiceVariant(question, variant, rng);
            else if (question.Type == QuestionType.TrueFalse)
                BuildTrueFalseVariant(question, variant, rng, sequentialSeed);
            else
                ShuffleOptions(question, variant, rng);
        }
        else if (!template.HasTemplate && question.Type == QuestionType.FillBlank)
        {
            RandomizeFillBlankAnswers(variant, rng);
        }
        else if (!template.HasTemplate && question.Type == QuestionType.ShortAnswer)
        {
            RandomizeShortAnswerItems(variant, rng);
        }

        variant.IsRandomized = variant.TemplateApplied || variant.OptionsShuffled || variant.OptionsPruned ||
                               variant.TrueFalseVaried || variant.BlanksVaried || variant.ShortAnswerVaried;
        return variant;
    }

    /// <summary>
    /// 判断题伪随机变式：在正确/错误、对/错、√/×、TRUE/FALSE、T/F、是/否等等价表述中随机切换，
    /// 并随机决定正误选项顺序，同步重映射标准答案字母。
    /// 若原选项不是可识别的正误表述（如“上升/下降”），则退化为原有的选项乱序行为。
    /// </summary>
    private static void BuildTrueFalseVariant(Question source, QuestionVariant variant, PseudoRandom rng, long? sequentialSeed)
    {
        if (variant.Options.Count != 2)
        {
            ShuffleOptions(source, variant, rng);
            return;
        }

        var flags = GetCorrectFlags(source, 2);
        var correctIndexes = Enumerable.Range(0, 2).Where(i => flags[i]).ToList();
        if (correctIndexes.Count != 1)
        {
            ShuffleOptions(source, variant, rng);
            return;
        }

        var firstTrue = TryParseTrueFalseText(variant.Options[0].Text);
        var secondTrue = TryParseTrueFalseText(variant.Options[1].Text);
        if (firstTrue is null || secondTrue is null || firstTrue == secondTrue)
        {
            ShuffleOptions(source, variant, rng);
            return;
        }

        var answerIsTrue = correctIndexes[0] == 0 ? firstTrue.Value : secondTrue.Value;
        var originalPairIndex = FindTrueFalsePairing(variant.Options[0].Text, variant.Options[1].Text);
        var candidates = new List<int>(TrueFalsePairings.Length);
        for (var i = 0; i < TrueFalsePairings.Length; i++)
        {
            if (i != originalPairIndex) candidates.Add(i);
        }

        var total = candidates.Count * 2;
        int variantIndex;
        if (sequentialSeed.HasValue)
        {
            var key = string.IsNullOrWhiteSpace(source.Id) ? $"number:{source.Number}" : $"question:{source.Id}";
            var offset = (int)(PseudoRandom.DeriveSeed(0x54525545FA4C5345UL, "tf-cycle:" + key) % (ulong)total);
            variantIndex = (int)((unchecked((ulong)sequentialSeed.Value) + (ulong)offset) % (ulong)total);
        }
        else
        {
            variantIndex = rng.NextInt(0, total);
        }
        var pairing = TrueFalsePairings[candidates[variantIndex % candidates.Count]];
        var trueFirst = variantIndex / candidates.Count == 0;
        var options = trueFirst
            ? new List<QuestionOption>
            {
                new() { Label = "A", Text = pairing.TrueText },
                new() { Label = "B", Text = pairing.FalseText }
            }
            : new List<QuestionOption>
            {
                new() { Label = "A", Text = pairing.FalseText },
                new() { Label = "B", Text = pairing.TrueText }
            };
        variant.Options = options;
        variant.Answer = trueFirst
            ? (answerIsTrue ? "A" : "B")
            : (answerIsTrue ? "B" : "A");
        variant.OptionsShuffled = true;
        variant.TrueFalseVaried = true;
    }

    private static bool? TryParseTrueFalseText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var normalized = text.Trim().TrimEnd('。', '.', '；', ';').Trim().ToUpperInvariant();
        return normalized switch
        {
            "正确" or "对" or "对的" or "正确的" or "√" or "✓" or "✔" or "TRUE" or "T" or "是" => true,
            "错误" or "错" or "错的" or "错误的" or "不正确" or "×" or "✗" or "✘" or "FALSE" or "F" or "否" => false,
            _ => null
        };
    }

    private static int FindTrueFalsePairing(string firstText, string secondText)
    {
        var a = firstText.Trim();
        var b = secondText.Trim();
        for (var i = 0; i < TrueFalsePairings.Length; i++)
        {
            var pair = TrueFalsePairings[i];
            if ((string.Equals(a, pair.TrueText, StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(b, pair.FalseText, StringComparison.OrdinalIgnoreCase)) ||
                (string.Equals(a, pair.FalseText, StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(b, pair.TrueText, StringComparison.OrdinalIgnoreCase)))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// 多选题伪随机变式：
    /// 1) 随机保留部分正确项（至少保留 2 个，保持多选题语义）与干扰项（至少保留 1 个）；
    /// 2) 打乱保留选项顺序并重新编号 A、B、C…，同步重映射正确答案字母。
    /// 若干扰项不足 2 个、含“以上都对”等元选项或存在空选项，则仅进行选项乱序，保持原有行为。
    /// </summary>
    private static void BuildMultipleChoiceVariant(Question source, QuestionVariant variant, PseudoRandom rng)
    {
        var count = variant.Options.Count;
        var correctFlags = GetCorrectFlags(source, count);
        var correctIndexes = Enumerable.Range(0, count).Where(i => correctFlags[i]).ToList();
        var distractorIndexes = Enumerable.Range(0, count).Where(i => !correctFlags[i]).ToList();

        if (correctIndexes.Count == 0 || distractorIndexes.Count < 2 ||
            MultipleChoiceMetaOptionRegex.IsMatch(variant.Stem) ||
            variant.Options.Any(o => string.IsNullOrWhiteSpace(o.Text)) ||
            variant.Options.Any(o => MultipleChoiceMetaOptionRegex.IsMatch(o.Text)))
        {
            ShuffleOptions(source, variant, rng);
            return;
        }

        // 保持至少 2 个正确项；干扰项至少保留 1 个，且题干/选项文本均为原题子集
        var keepCorrectCount = correctIndexes.Count >= 3
            ? rng.NextInt(2, correctIndexes.Count + 1)
            : correctIndexes.Count;
        var keepDistractorCount = rng.NextInt(1, distractorIndexes.Count + 1);

        rng.Shuffle(correctIndexes);
        rng.Shuffle(distractorIndexes);
        var selected = correctIndexes.Take(keepCorrectCount)
            .Concat(distractorIndexes.Take(keepDistractorCount))
            .ToList();
        rng.Shuffle(selected);

        var options = new List<QuestionOption>(selected.Count);
        var answerLetters = new List<char>();
        for (var newIndex = 0; newIndex < selected.Count; newIndex++)
        {
            var oldIndex = selected[newIndex];
            var label = OptionLabel(newIndex);
            options.Add(new QuestionOption { Label = label, Text = variant.Options[oldIndex].Text });
            if (correctFlags[oldIndex] && label.Length == 1) answerLetters.Add(label[0]);
        }
        answerLetters.Sort();

        variant.Options = options;
        variant.Answer = new string(answerLetters.ToArray());
        variant.OptionsShuffled = true;
        variant.OptionsPruned = selected.Count < count;
    }

    private static bool[] GetCorrectFlags(Question source, int optionCount)
    {
        var flags = new bool[optionCount];
        var answer = (source.Answer ?? string.Empty).ToUpperInvariant();
        for (var i = 0; i < optionCount; i++)
        {
            var label = source.Options.Count > i ? source.Options[i].Label?.Trim() : null;
            var ch = !string.IsNullOrEmpty(label) ? char.ToUpperInvariant(label![0]) : (char)('A' + i);
            flags[i] = ch >= 'A' && ch <= 'Z' && answer.IndexOf(ch) >= 0;
        }
        if (flags.Any(f => f)) return flags;

        // 兜底：若选项标签不规范，按答案字母对应的位置索引映射
        for (var i = 0; i < optionCount && i < 26; i++)
        {
            var ch = (char)('A' + i);
            if (answer.IndexOf(ch) >= 0) flags[i] = true;
        }
        return flags;
    }

    /// <summary>
    /// 填空题自动变式：每个空若有多个可接受表述，按种子打乱顺序并轮换首选答案；
    /// 所有同义表述完整保留，任何有效表述仍可得分，不改变题目难度与判分规则。
    /// </summary>
    private static void RandomizeFillBlankAnswers(QuestionVariant variant, PseudoRandom rng)
    {
        var changed = false;
        foreach (var blank in variant.Blanks)
        {
            if (blank.Count < 2 || blank.Distinct(StringComparer.Ordinal).Count() < 2) continue;
            rng.Shuffle(blank);
            changed = true;
        }
        if (changed) variant.BlanksVaried = true;
    }

    /// <summary>
    /// 简答题自动变式：打乱评分关键词顺序，并在不含顺序提示词时打乱参考答案要点顺序；
    /// 全部关键词与要点均保留，按关键词覆盖判分的规则与结果不受影响。
    /// </summary>
    private static void RandomizeShortAnswerItems(QuestionVariant variant, PseudoRandom rng)
    {
        var changed = false;
        if (TryShuffle(variant.Keywords, rng)) changed = true;
        if (TryShuffleReferenceAnswer(variant.ReferenceAnswer, rng, out var varied))
        {
            variant.ReferenceAnswer = varied;
            changed = true;
        }
        if (changed) variant.ShortAnswerVaried = true;
    }

    private static bool TryShuffleReferenceAnswer(string text, PseudoRandom rng, out string result)
    {
        result = text;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (ReferenceSequenceCueRegex.IsMatch(trimmed)) return false;

        // 多行要点
        var lines = trimmed.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count >= 2 && TryShuffle(lines, rng))
        {
            result = string.Join("\n", lines);
            return true;
        }

        // 分号分隔的并列要点；保留“总述：”前缀不动
        var trailing = string.Empty;
        var body = trimmed;
        if (body.EndsWith("。") || body.EndsWith(".") || body.EndsWith("；") || body.EndsWith(";"))
        {
            trailing = body[^1].ToString();
            body = body[..^1];
        }
        var semiParts = body.Split(new[] { '；', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        if (semiParts.Count >= 2)
        {
            var intro = string.Empty;
            var first = semiParts[0];
            var colon = first.IndexOfAny(new[] { '：', ':' });
            if (colon > 0)
            {
                intro = first[..(colon + 1)];
                semiParts[0] = first[(colon + 1)..].Trim();
                semiParts = semiParts.Where(s => s.Length > 0).ToList();
            }
            if (TryShuffle(semiParts, rng))
            {
                result = intro + string.Join("；", semiParts) + trailing;
                return true;
            }
        }

        // 多个完整句子：保留首句总述，只打乱其后的分点句
        var sentences = Regex.Split(trimmed, @"(?<=[。！？!?])")
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        if (sentences.Count >= 3)
        {
            var lead = sentences[0];
            var rest = sentences.Skip(1).ToList();
            if (TryShuffle(rest, rng))
            {
                result = lead + string.Concat(rest);
                return true;
            }
        }
        return false;
    }

    private static bool TryShuffle(List<string> items, PseudoRandom rng)
    {
        if (items.Count < 2 || items.Distinct(StringComparer.Ordinal).Count() < 2) return false;
        rng.Shuffle(items);
        return true;
    }

    private static void ShuffleOptions(Question source, QuestionVariant variant, PseudoRandom rng)
    {
        var count = variant.Options.Count;
        var order = Enumerable.Range(0, count).ToList();
        rng.Shuffle(order);

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var shuffled = new List<QuestionOption>(count);
        for (var newIndex = 0; newIndex < count; newIndex++)
        {
            var oldIndex = order[newIndex];
            var newLabel = OptionLabel(newIndex);
            shuffled.Add(new QuestionOption { Label = newLabel, Text = variant.Options[oldIndex].Text });

            var oldLabel = source.Options[oldIndex].Label?.Trim();
            if (!string.IsNullOrEmpty(oldLabel)) map[oldLabel] = newLabel;
            if (oldIndex < 26 && !map.ContainsKey(((char)('A' + oldIndex)).ToString()))
                map[((char)('A' + oldIndex)).ToString()] = newLabel;
        }

        var remapped = new SortedSet<char>();
        foreach (var ch in (source.Answer ?? string.Empty).ToUpperInvariant())
        {
            if (ch < 'A' || ch > 'Z') continue;
            if (map.TryGetValue(ch.ToString(), out var newLabel) && newLabel.Length > 0)
                remapped.Add(newLabel[0]);
            else
                remapped.Add(ch);
        }

        variant.Options = shuffled;
        variant.Answer = new string(remapped.ToArray());
        variant.OptionsShuffled = true;
    }

    private static string OptionLabel(int index)
    {
        return index < 26 ? ((char)('A' + index)).ToString() : "O" + (index + 1).ToString(CultureInfo.InvariantCulture);
    }
}
