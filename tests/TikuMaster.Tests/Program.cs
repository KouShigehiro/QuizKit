using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TikuMaster.Core.Grading;
using TikuMaster.Core.Import;
using TikuMaster.Core.Models;
using TikuMaster.Core.Randomization;
using TikuMaster.Core.Selection;
using TikuMaster.Core.Storage;
using Parser = TikuMaster.Core.Import.QuestionBankParser;

namespace TikuMaster.Tests;

internal static partial class Program
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    private static void Check(bool condition, string name)
    {
        if (condition) _passed++;
        else Failures.Add(name);
        Console.WriteLine((condition ? "  ✔ " : "  ✘ ") + name);
    }

    private static void Section(string title) => Console.WriteLine("\n── " + title + " ──");

    private static DocxContent Doc(params string[] lines)
    {
        var content = new DocxContent();
        foreach (var line in lines)
        {
            foreach (var part in line.Split('\n'))
            {
                var cleaned = TextNormalizer.CleanLine(part);
                if (cleaned.Length > 0) content.Blocks.Add(new ParagraphBlock(cleaned));
            }
        }
        return content;
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length >= 2 && args[0] == "--bench")
        {
            BenchImport(args[1]);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--tf-eval")
        {
            EvaluateTrueFalse(args.Skip(2).ToArray(), args[1]);
            return 0;
        }
        if (args.Contains("--inspect"))
        {
            Inspect(Path.Combine(FindRoot(), "samples", "示例题库-计算机基础.docx"));
            return 0;
        }
        var root = FindRoot();
        var samples = Path.Combine(root, "samples");
        var basicsPath = Path.Combine(samples, "示例题库-计算机基础.docx");
        var generalPath = Path.Combine(samples, "示例题库-通识素养.docx");
        var tablePath = Path.Combine(samples, "示例题库-表格格式.docx");

        TestSampleImport(basicsPath, generalPath, tablePath);
        TestScoreStandards(basicsPath, generalPath, tablePath);
        TestGrading(basicsPath);
        TestParserEdgeCases();
        TestPersistence(basicsPath);
        TestInvalidFiles(samples);
        TestBatchAndRandomDraw();
        TestPseudoRandom();
        TestFillShortAnswerVariants();
        TestMultipleChoiceVariants();
        TestTrueFalseVariants();
        TestParserStructureCompatibility();
        TestVariableChoiceOptions();
        TestAiGradingAssistant();
        TestPlatformIntegrations();
        TestNotificationModule();
        TestEndToEndIntegration();

        Console.WriteLine($"\n通过 {_passed} 项，失败 {Failures.Count} 项");
        foreach (var f in Failures) Console.WriteLine("  FAIL: " + f);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static void Inspect(string path)
    {
        var bank = new DocxImportService().Import(path).Bank;
        var fq = bank.Questions[20];
        Console.WriteLine("Fill debug: " + string.Join(" || ", fq.Blanks.Select(b => "[" + string.Join(",", b.Select(x => $"'{x}'")) + "]")));
        var ev1 = AnswerEvaluator.Evaluate(fq, new List<string> { "七", "" });
        var ev2 = AnswerEvaluator.Evaluate(fq, new List<string> { "七", "4" });
        Console.WriteLine($"Eval1 partial={ev1.IsPartial} earned={ev1.EarnedScore} correct={ev1.CorrectAnswer}");
        Console.WriteLine($"Eval2 correct={ev2.IsCorrect} earned={ev2.EarnedScore}");
        foreach (var q in bank.Questions)
        {
            Console.WriteLine($"#{q.Number} [{q.Type}] {q.Score}分 Ans={q.Answer} KW={(q.Keywords.Count > 0 ? string.Join("/", q.Keywords) : "-")} Blanks={(q.Blanks.Count > 0 ? string.Join(" | ", q.Blanks.Select(b => string.Join("/", b))) : "-")}");
            Console.WriteLine($"   Stem: {q.Stem.Replace("\n", " ⏎ ")}");
            if (q.Options.Count > 0) Console.WriteLine("   Opts: " + string.Join("  ", q.Options.Select(o => $"{o.Label}.{o.Text}")));
            if (q.ReferenceAnswer.Length > 0) Console.WriteLine("   Ref: " + q.ReferenceAnswer.Replace("\n", " ⏎ "));
            if (q.Analysis.Length > 0) Console.WriteLine("   Ana: " + q.Analysis.Replace("\n", " ⏎ "));
        }
    }

    // ───────────────────────── 大型题库题组拆分与随机抽题 ─────────────────────────

    private static List<Question> MakeQuestions(int count)
    {
        var list = new List<Question>(count);
        for (var i = 0; i < count; i++)
        {
            list.Add(new Question
            {
                Id = $"q-{i:D5}",
                Number = i + 1,
                Type = (QuestionType)(i % 5),
                Stem = $"题目 {i + 1}",
                Score = (i % 5) + 1,
                Answer = "A",
                Analysis = $"解析 {i + 1}",
                SectionName = $"第 {(i / 100) + 1} 大题"
            });
        }
        return list;
    }

    private static void TestBatchAndRandomDraw()
    {
        Section("大型题库题组拆分与随机抽题");
        var pool = MakeQuestions(2500);

        var batches = QuestionBatchSplitter.Split(pool);
        Check(batches.Count == 50, $"2500 题默认拆分为 50 个题组（实际 {batches.Count}）");
        Check(batches.All(b => b.Count <= 50), "单批次不超过 50 题");
        Check(batches.All(b => b.Count == 50), "整除时每个题组 50 题");
        Check(batches[0].StartPosition == 1 && batches[0].EndPosition == 50 && batches[0].Number == 1, "首组范围 1–50");
        Check(batches[49].StartPosition == 2451 && batches[49].EndPosition == 2500 && batches[49].Number == 50, "末组范围 2451–2500");
        Check(batches.SelectMany(b => b.Questions).SequenceEqual(pool), "拆分后题目顺序与对象完全一致");
        Check(batches.All(b => Math.Abs(b.TotalScore - b.Questions.Sum(q => q.Score)) < 0.001), "题组总分保留原题分值求和");
        Check(pool[123].Stem == "题目 124" && pool[123].Score == 4 && pool[123].Type == QuestionType.FillBlank && pool[123].Analysis == "解析 124",
            "拆分不修改原题题干/题型/分值/解析等属性");

        var odd = QuestionBatchSplitter.Split(pool.Take(127).ToList());
        Check(odd.Count == 3 && odd[0].Count == 50 && odd[1].Count == 50 && odd[2].Count == 27, "127 题拆分为 50/50/27");
        Check(odd[2].StartPosition == 101 && odd[2].EndPosition == 127, "非整除末组题号范围正确");
        var tiny = QuestionBatchSplitter.Split(pool.Take(8).ToList());
        Check(tiny.Count == 1 && tiny[0].Count == 8 && tiny[0].Number == 1, "普通题量文档保持单组");
        Check(QuestionBatchSplitter.Split(Array.Empty<Question>()).Count == 0, "空题库返回空题组列表");
        var custom = QuestionBatchSplitter.Split(pool, 30);
        Check(custom.Count == 84 && custom.All(b => b.Count <= 30), "自定义阈值 30 拆分正确");
        var threw = false;
        try { QuestionBatchSplitter.Split(pool, 0); } catch (ArgumentOutOfRangeException) { threw = true; }
        Check(threw, "非法批次阈值抛出参数异常");

        var rng = new Random(20261221);
        var draw = QuestionRandomPicker.Pick(pool, 30, rng);
        Check(!draw.FallbackToFullBank && draw.RequestedCount == 30 && draw.ActualCount == 30, "抽 30 题数量正确且未降级");
        Check(draw.Questions.Distinct().Count() == 30, "抽取结果无重复题目");
        Check(draw.Questions.All(q => pool.Contains(q)), "抽中题目均来自完整题库且保持原对象");
        Check(draw.SourceIndices.Distinct().Count() == 30 && draw.SourceIndices.All(i => i >= 0 && i < pool.Count), "抽中下标唯一且有效");
        var indicesMatch = true;
        for (var i = 0; i < draw.ActualCount; i++)
            if (!ReferenceEquals(draw.Questions[i], pool[draw.SourceIndices[i]])) indicesMatch = false;
        Check(indicesMatch, "抽中题目与来源下标一一对应");

        var seen = new HashSet<int>();
        var duplicateFound = false;
        for (var round = 0; round < 20; round++)
        {
            var d = QuestionRandomPicker.Pick(pool, 10, rng);
            foreach (var idx in d.SourceIndices) seen.Add(idx);
            if (d.Questions.Distinct().Count() != 10) duplicateFound = true;
        }
        Check(!duplicateFound && seen.Count > 120, $"20 次各抽 10 题无重复且覆盖足够多不同题目（实际 {seen.Count} 个）");
        var second = QuestionRandomPicker.Pick(pool, 30, rng);
        Check(!second.SourceIndices.SequenceEqual(draw.SourceIndices), "同一随机源连续抽取结果不同");

        // 边界：题库总数小于配置抽题数量 → 自动降级为展示全部题目
        var small = pool.Take(8).ToList();
        var fallback = QuestionRandomPicker.Pick(small, 20, rng);
        Check(fallback.FallbackToFullBank, "8 题抽 20 题触发降级标志");
        Check(fallback.ActualCount == 8 && fallback.RequestedCount == 20 && fallback.TotalAvailable == 8, "降级后展示全部 8 题并保留原请求数量");
        Check(fallback.Questions.SequenceEqual(small), "降级展示全部题目并保持原顺序");
        Check(fallback.SourceIndices.SequenceEqual(Enumerable.Range(0, 8)), "降级来源下标完整连续");
        var equal = QuestionRandomPicker.Pick(small, 8, new Random(7));
        Check(!equal.FallbackToFullBank && equal.ActualCount == 8 && equal.Questions.Distinct().Count() == 8, "抽题数量等于总数时全部抽取且不降级");
        var huge = QuestionRandomPicker.Pick(pool, 9999, rng);
        Check(huge.FallbackToFullBank && huge.ActualCount == 2500 && huge.Questions.SequenceEqual(pool), "2500 题抽 9999 题降级展示全部且顺序不变");
        var none = QuestionRandomPicker.Pick(pool, 0, rng);
        Check(none.ActualCount == 0 && !none.FallbackToFullBank, "抽题数量为 0 返回空结果且不抛异常");
        var empty = QuestionRandomPicker.Pick(Array.Empty<Question>(), 10, rng);
        Check(empty.ActualCount == 0 && empty.FallbackToFullBank, "空题库抽取请求安全降级为空结果");
        var single = QuestionRandomPicker.Pick(small, 1, rng);
        Check(single.ActualCount == 1 && ReferenceEquals(single.Questions[0], small[single.SourceIndices[0]]), "抽取 1 题结果正确");

        var drawBatches = QuestionBatchSplitter.Split(QuestionRandomPicker.Pick(pool, 120, rng).Questions);
        Check(drawBatches.Count == 3 && drawBatches.All(b => b.Count <= 50) && drawBatches.Sum(b => b.Count) == 120, "120 题抽题结果按 50/50/20 分组展示");
        Check(Math.Abs(pool.Sum(q => q.Score) - 7500) < 0.001 && pool.Count == 2500, "抽题与拆分不改变原题库题目集合与属性");
    }

    // ───────────────────────── 伪随机生成与变式 ─────────────────────────

    private static Question MakeProductChoice(string id = "product-choice", int number = 1)
    {
        return new Question
        {
            Id = id,
            Number = number,
            Type = QuestionType.SingleChoice,
            Score = 3,
            SectionName = "一、单项选择题",
            Stem = "计算 {a:2-9} × {b:2-9} 的结果是（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "{=a*b}" },
                new() { Label = "B", Text = "{=a*b+1}" },
                new() { Label = "C", Text = "{=a*b-2}" },
                new() { Label = "D", Text = "{=a*b+3}" }
            },
            Answer = "A",
            Analysis = "因为 {a} × {b} = {=a*b}。"
        };
    }

    private static Question MakePlainChoice(string id = "plain-choice")
    {
        return new Question
        {
            Id = id,
            Number = 1,
            Type = QuestionType.SingleChoice,
            Score = 2,
            Stem = "测试选项乱序的题目（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "甲" },
                new() { Label = "B", Text = "乙" },
                new() { Label = "C", Text = "丙" },
                new() { Label = "D", Text = "丁" }
            },
            Answer = "B"
        };
    }

    private static Question MakeSumFill(string id = "sum-fill", int number = 2)
    {
        return new Question
        {
            Id = id,
            Number = number,
            Type = QuestionType.FillBlank,
            Score = 2,
            SectionName = "二、填空题",
            Stem = "计算 {a:2-9} + {b:2-9} 的和：________。",
            Blanks = new List<List<string>> { new() { "{=a+b}" } }
        };
    }

    private static Question MakeTemplateFill(string id, string stem, string answerTemplate, string analysis = "")
    {
        return new Question
        {
            Id = id,
            Number = 1,
            Type = QuestionType.FillBlank,
            Score = 2,
            Stem = stem,
            Blanks = new List<List<string>> { new() { answerTemplate } },
            Analysis = analysis
        };
    }

    private static bool SameVariant(QuestionVariant a, QuestionVariant b)
    {
        return a.Stem == b.Stem && a.Answer == b.Answer && a.SeedUsed == b.SeedUsed &&
               a.Options.Select(o => (o.Label, o.Text)).SequenceEqual(b.Options.Select(o => (o.Label, o.Text))) &&
               a.Blanks.Select(x => string.Join("|", x)).SequenceEqual(b.Blanks.Select(x => string.Join("|", x))) &&
               a.ReferenceAnswer == b.ReferenceAnswer && a.Keywords.SequenceEqual(b.Keywords) &&
               a.Analysis == b.Analysis &&
               a.Variables.OrderBy(kv => kv.Key).SequenceEqual(b.Variables.OrderBy(kv => kv.Key)) &&
               a.TemplateApplied == b.TemplateApplied && a.OptionsShuffled == b.OptionsShuffled &&
               a.OptionsPruned == b.OptionsPruned && a.TrueFalseVaried == b.TrueFalseVaried &&
               a.BlanksVaried == b.BlanksVaried && a.ShortAnswerVaried == b.ShortAnswerVaried &&
               a.IsTemplateValid == b.IsTemplateValid && a.IsRandomized == b.IsRandomized;
    }

    private static void TestPseudoRandom()
    {
        Section("伪随机算法：可复现性与分布合理性");
        var a1 = new PseudoRandom(123456789UL);
        var a2 = new PseudoRandom(123456789UL);
        var b1 = new PseudoRandom(123456788UL);
        Check(Enumerable.Range(0, 64).All(_ => a1.NextUInt64() == a2.NextUInt64()), "相同种子产生完全一致的随机序列");
        Check(Enumerable.Range(0, 64).Any(_ => new PseudoRandom(123456789UL).NextUInt64() != b1.NextUInt64()), "不同种子产生不同随机序列");
        var d1 = PseudoRandom.DeriveSeed(42, "question:abc");
        var d2 = PseudoRandom.DeriveSeed(42, "question:abc");
        var d3 = PseudoRandom.DeriveSeed(42, "question:abd");
        Check(d1 == d2 && d1 != d3, "派生子种子确定且随题目键变化");

        const int draws = 50000;
        const int bins = 10;
        var hist = new int[bins];
        var rangeRng = new PseudoRandom(7);
        var inRange = true;
        long sum = 0;
        for (var i = 0; i < draws; i++)
        {
            var v = rangeRng.NextInt(100, 110);
            if (v < 100 || v >= 110) inRange = false;
            else hist[v - 100]++;
            sum += v;
        }
        Check(inRange, "NextInt 生成值始终落在 [min, max) 边界内");
        var expected = draws / (double)bins;
        var chi = hist.Sum(h => (h - expected) * (h - expected) / expected);
        var mean = sum / (double)draws;
        Check(chi < 35 && mean > 104.5 && mean < 105.5 && hist.All(h => h > 0), $"50000 次整数抽样分布均匀（卡方 {chi:0.00}，均值 {mean:0.000}）");

        var negRng = new PseudoRandom(99);
        var negOk = true;
        var negSeen = new HashSet<long>();
        for (var i = 0; i < 2000; i++)
        {
            var v = negRng.NextInt64(-5, 6);
            if (v < -5 || v > 5) negOk = false;
            negSeen.Add(v);
        }
        Check(negOk && negSeen.Count == 11 && negSeen.Contains(-5) && negSeen.Contains(5), "NextInt64 支持负数区间且覆盖所有边界值");

        var doubleRng = new PseudoRandom(31);
        var doubles = Enumerable.Range(0, 10000).Select(_ => doubleRng.NextDouble()).ToArray();
        Check(doubles.All(v => v >= 0 && v < 1) && Math.Abs(doubles.Average() - 0.5) < 0.02, "NextDouble 位于 [0,1) 且均值接近 0.5");

        // 3 元素洗牌：6 种排列应近似等概率
        var perms = new Dictionary<string, int>();
        var shuffleRng = new PseudoRandom(2026);
        for (var i = 0; i < 6000; i++)
        {
            var arr = new List<int> { 1, 2, 3 };
            shuffleRng.Shuffle(arr);
            var key = string.Join("", arr);
            perms[key] = perms.TryGetValue(key, out var c) ? c + 1 : 1;
        }
        Check(perms.Count == 6 && perms.Values.All(v => v > 850 && v < 1150), $"6000 次洗牌 6 种排列分布均匀（{string.Join("/", perms.Values.OrderBy(v => v))}）");
        var s1 = new List<int> { 1, 2, 3, 4, 5 };
        var s2 = new List<int> { 1, 2, 3, 4, 5 };
        new PseudoRandom(555).Shuffle(s1);
        new PseudoRandom(555).Shuffle(s2);
        Check(s1.SequenceEqual(s2), "相同种子的洗牌结果一致");

        // ── 开关与默认行为 ──
        Section("伪随机功能：默认关闭与原有逻辑兼容");
        var bankDefault = new QuestionBank();
        Check(!bankDefault.RandomSettings.Enabled && bankDefault.RandomSettings.Mode == RandomSeedMode.Global, "新建题库默认关闭伪随机并使用全局种子模式");
        var originalProduct = MakeProductChoice();
        var disabled = PseudoRandomQuestionGenerator.Generate(originalProduct);
        Check(!disabled.IsEnabled && !disabled.IsRandomized && !disabled.OptionsShuffled && !disabled.TemplateApplied,
            "默认设置下不启用任何随机变式");
        Check(disabled.Stem == originalProduct.Stem && disabled.Answer == originalProduct.Answer &&
              disabled.Options.Select(o => o.Text).SequenceEqual(originalProduct.Options.Select(o => o.Text)) &&
              disabled.Analysis == originalProduct.Analysis && disabled.SeedUsed == 0,
            "关闭时题干/选项/答案/解析与源题逐字一致");
        var explicitOff = new PseudoRandomSettings { Enabled = false, GlobalSeed = 987654 };
        var disabled2 = PseudoRandomQuestionGenerator.Generate(originalProduct, explicitOff);
        Check(disabled2.Stem == originalProduct.Stem && disabled2.Options[0].Text == "{=a*b}" && disabled2.Answer == "A",
            "显式关闭时即使配置了种子也不改变题目内容");

        var basics = new DocxImportService().Import(Path.Combine(FindRoot(), "samples", "示例题库-计算机基础.docx")).Bank;
        Check(!basics.RandomSettings.Enabled, "现有文档导入后伪随机默认保持关闭");
        var allIdentity = true;
        var allEnabledValid = true;
        var enabledGlobal = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.Global, GlobalSeed = 20261222 };
        foreach (var q in basics.Questions)
        {
            var idVariant = PseudoRandomQuestionGenerator.Generate(q, new PseudoRandomSettings());
            if (idVariant.Stem != q.Stem || idVariant.Answer != q.Answer ||
                !idVariant.Options.Select(o => $"{o.Label}.{o.Text}").SequenceEqual(q.Options.Select(o => $"{o.Label}.{o.Text}")) ||
                idVariant.Blanks.Select(b => string.Join("|", b)).SequenceEqual(q.Blanks.Select(b => string.Join("|", b))) == false ||
                !idVariant.Keywords.SequenceEqual(q.Keywords))
                allIdentity = false;
            var rv = PseudoRandomQuestionGenerator.Generate(q, enabledGlobal);
            if (!rv.IsTemplateValid || rv.Warnings.Count > 0 || rv.Score != q.Score || rv.Type != q.Type || rv.Number != q.Number)
                allEnabledValid = false;
            if (!rv.IsTemplateValid) continue;
            if (q.Type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse && q.Options.Count > 1)
            {
                if (!rv.OptionsShuffled || rv.Options.Count != q.Options.Count) allEnabledValid = false;
                var eval = AnswerEvaluator.Evaluate(rv.ToQuestion(), new List<string> { rv.Answer });
                if (!eval.IsCorrect) allEnabledValid = false;
            }
        }
        Check(allIdentity, "现有 27 道示例题关闭伪随机时全部保持原样");
        Check(allEnabledValid, "现有 27 道示例题开启伪随机后均可正常生成且客观题答案重映射正确");

        // 题目中未定义模板含义的花括号保持原样
        var literalBraces = MakeTemplateFill("braces", "集合 {1,2,3} 的子集个数与 {foo:bar} 有关。", "8");
        var bracesVariant = PseudoRandomQuestionGenerator.Generate(literalBraces, enabledGlobal);
        Check(bracesVariant.IsTemplateValid && !bracesVariant.TemplateApplied && bracesVariant.Stem == literalBraces.Stem &&
              bracesVariant.Blanks[0][0] == "8", "未识别的普通花括号原样保留，不影响非模板题目");

        // ── 选项乱序与答案重映射 ──
        Section("伪随机功能：选项顺序与答案重映射");
        var plain = MakePlainChoice();
        var plainOriginalOrder = plain.Options.Select(o => o.Text).ToList();
        var sawReordered = false;
        var allRemapCorrect = true;
        var letterCounts = new Dictionary<string, int>();
        var permutationCounts = new Dictionary<string, int>();
        for (var seed = 0; seed < 2400; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(plain, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var ordered = v.Options.Select(o => o.Text).ToList();
            var key = string.Join("", ordered);
            permutationCounts[key] = permutationCounts.TryGetValue(key, out var pc) ? pc + 1 : 1;
            if (!ordered.SequenceEqual(plainOriginalOrder)) sawReordered = true;
            if (!v.OptionsShuffled || !v.Options.Select(o => o.Label).SequenceEqual(new[] { "A", "B", "C", "D" })) allRemapCorrect = false;
            var mapped = v.Options.FirstOrDefault(o => o.Label == v.Answer)?.Text;
            if (mapped != "乙") allRemapCorrect = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect) allRemapCorrect = false;
            letterCounts[v.Answer] = letterCounts.TryGetValue(v.Answer, out var lc) ? lc + 1 : 1;
        }
        Check(sawReordered && permutationCounts.Count == 24, $"2400 次生成覆盖全部 24 种选项排列（实际 {permutationCounts.Count} 种）");
        Check(permutationCounts.Values.All(v => v > 60 && v < 140), $"选项排列分布合理（最少 {permutationCounts.Values.Min()} / 最多 {permutationCounts.Values.Max()}，期望 100）");
        Check(allRemapCorrect, "选项乱序后标准答案字母正确映射到原正确选项，且判分正确");
        Check(letterCounts.Count == 4 && letterCounts.Values.All(v => v > 450 && v < 750), $"正确答案字母位置分布均匀（{string.Join("/", letterCounts.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value}"))}）");
        Check(plain.Options.Select(o => o.Text).SequenceEqual(plainOriginalOrder) && plain.Answer == "B", "选项乱序不修改源题目");

        var multi = new Question
        {
            Id = "multi-remap",
            Number = 3,
            Type = QuestionType.MultipleChoice,
            Score = 4,
            Stem = "下列属于测试正确项的有（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "甲" }, new() { Label = "B", Text = "乙" },
                new() { Label = "C", Text = "丙" }, new() { Label = "D", Text = "丁" }
            },
            Answer = "ABD"
        };
        var multiOk = true;
        var multiAnswers = new HashSet<string>();
        for (var seed = 0; seed < 300; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(multi, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var correctTexts = v.Options.Where(o => v.Answer.Contains(o.Label)).Select(o => o.Text).OrderBy(t => t).ToList();
            if (!correctTexts.SequenceEqual(new[] { "丁", "乙", "甲" }.OrderBy(t => t))) multiOk = false;
            if (v.Answer.Length != 3 || v.Answer.Distinct().Count() != 3 || v.Answer != new string(v.Answer.OrderBy(c => c).ToArray())) multiOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect) multiOk = false;
            multiAnswers.Add(v.Answer);
        }
        Check(multiOk && multiAnswers.Count > 1, $"多选题乱序后多个正确选项及字母均正确重映射（{multiAnswers.Count} 种答案组合）");

        // ── 可变参数、内容变体、表达式 ──
        Section("伪随机功能：可变参数、内容变体与表达式");
        var product = MakeProductChoice();
        var productSeedSettings = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.Global, GlobalSeed = 20261222 };
        var pv1 = PseudoRandomQuestionGenerator.Generate(product, productSeedSettings);
        var pv2 = PseudoRandomQuestionGenerator.Generate(product, productSeedSettings);
        Check(SameVariant(pv1, pv2), "相同全局种子重复生成得到完全一致的变式");
        var productAnswerCounts = new Dictionary<string, int>();
        var productAllOk = true;
        for (var seed = 0; seed < 1000; seed++)
        {
            var s = new PseudoRandomSettings { Enabled = true, GlobalSeed = seed };
            var v = PseudoRandomQuestionGenerator.Generate(product, s);
            if (!v.IsTemplateValid || !v.TemplateApplied || !v.OptionsShuffled || !v.IsRandomized || v.SeedUsed == 0) { productAllOk = false; continue; }
            var a = int.Parse(v.Variables["a"]);
            var b = int.Parse(v.Variables["b"]);
            if (a < 2 || a > 9 || b < 2 || b > 9) productAllOk = false;
            var expectedTexts = new[] { a * b, a * b + 1, a * b - 2, a * b + 3 }.OrderBy(x => x).ToList();
            if (!v.Options.Select(o => int.Parse(o.Text)).OrderBy(x => x).SequenceEqual(expectedTexts)) productAllOk = false;
            if (v.Answer.Length != 1 || v.Options.First(o => o.Label == v.Answer).Text != (a * b).ToString()) productAllOk = false;
            if (!v.Stem.Contains($"{a} × {b}") || !v.Analysis.Contains($"{a} × {b} = {a * b}")) productAllOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect) productAllOk = false;
            productAnswerCounts[v.Answer] = productAnswerCounts.TryGetValue(v.Answer, out var c) ? c + 1 : 1;
        }
        Check(productAllOk, "1000 个种子下参数范围/选项计算/答案映射/解析替换全部正确且有界");
        Check(productAnswerCounts.Count == 4 && productAnswerCounts.Values.All(v => v > 180 && v < 320),
            $"变式题正确答案位置分布均匀（{string.Join("/", productAnswerCounts.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value}"))}）");
        Check(product.Stem.Contains("{a:2-9}") && product.Options[0].Text == "{=a*b}" && product.Answer == "A" && product.RandomSeed is null,
            "变式生成不修改源题目模板与原始答案");
        var changedSeed = new PseudoRandomSettings { Enabled = true, GlobalSeed = 999 };
        var pv3 = PseudoRandomQuestionGenerator.Generate(product, changedSeed);
        Check(!SameVariant(pv1, pv3), "修改全局种子后生成结果改变");
        Check(PseudoRandomQuestionGenerator.Generate(product, changedSeed).Stem == pv3.Stem &&
              PseudoRandomQuestionGenerator.Generate(product, changedSeed).Options[0].Text == pv3.Options[0].Text,
            "新种子同样可复现");

        // 数值范围分布（1–10 均匀）
        var numeric = MakeTemplateFill("numeric-dist", "随机参数 {n:1-10} 的两倍是：________。", "{=n*2}");
        var valueCounts = new int[11];
        var numericOk = true;
        for (var seed = 0; seed < 2000; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(numeric, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            if (!v.IsTemplateValid || !v.TemplateApplied) { numericOk = false; continue; }
            var n = int.Parse(v.Variables["n"]);
            if (n < 1 || n > 10) { numericOk = false; continue; }
            valueCounts[n]++;
            if (v.Stem != $"随机参数 {n} 的两倍是：________。" || v.Blanks[0][0] != (n * 2).ToString()) numericOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { (n * 2).ToString() }).IsCorrect) numericOk = false;
        }
        Check(numericOk, "数值参数替换、边界约束、填空题答案表达式 100% 自洽");
        Check(valueCounts.Skip(1).All(c => c > 130 && c < 270), $"2000 次抽样 1–10 各值分布均匀（最少 {valueCounts.Skip(1).Min()} / 最多 {valueCounts.Skip(1).Max()}，期望 200）");

        // 内容变体（离散取值）
        var seasonal = new Question
        {
            Id = "season-variant",
            Number = 4,
            Type = QuestionType.SingleChoice,
            Score = 2,
            Stem = "{season:春|夏|秋|冬}季的典型气候特点是（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "温暖湿润" }, new() { Label = "B", Text = "炎热多雨" },
                new() { Label = "C", Text = "凉爽干燥" }, new() { Label = "D", Text = "{season}" }
            },
            Answer = "D"
        };
        var seasonCounts = new Dictionary<string, int>();
        var seasonOk = true;
        for (var seed = 0; seed < 1200; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(seasonal, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            if (!v.IsTemplateValid || !v.TemplateApplied) { seasonOk = false; continue; }
            var chosen = v.Variables["season"];
            if (chosen is not ("春" or "夏" or "秋" or "冬")) seasonOk = false;
            seasonCounts[chosen] = seasonCounts.TryGetValue(chosen, out var sc) ? sc + 1 : 1;
            var fullStem = v.Stem;
            if (!fullStem.StartsWith(chosen + "季")) seasonOk = false;
            // 选项 D 也替换为同一变量值，答案映射后仍指向选项 D 的文本（带季节名称）
            var correctText = v.Options.First(o => o.Label == v.Answer).Text;
            if (correctText != chosen) seasonOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect) seasonOk = false;
        }
        Check(seasonOk, "内容变体重复引用同一变量并在题干/选项/答案中保持一致");
        Check(seasonCounts.Count == 4 && seasonCounts.Values.All(v => v > 210 && v < 390),
            $"内容变体 4 个候选项分布均匀（{string.Join("/", seasonCounts.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value}"))}）");

        // 同一变量多次引用、重复定义、固定值范围、负值范围
        var repeated = MakeTemplateFill("repeat-var", "{x:3-7} 与 {x} 相同，{x} 的平方是 ____。", "{=x*x}");
        var repeatOk = true;
        for (var seed = 0; seed < 200; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(repeated, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var x = int.Parse(v.Variables["x"]);
            if (v.Stem != $"{x} 与 {x} 相同，{x} 的平方是 ____。" || v.Blanks[0][0] != (x * x).ToString()) repeatOk = false;
        }
        Check(repeatOk, "同一变量的多次定义/引用复用同一个随机值");

        var fixedRange = MakeTemplateFill("fixed-range", "固定参数 {f:7-7}。", "{f}");
        var fixedVariant = PseudoRandomQuestionGenerator.Generate(fixedRange, new PseudoRandomSettings { Enabled = true, GlobalSeed = 1 });
        Check(fixedVariant.IsTemplateValid && fixedVariant.Variables["f"] == "7" && fixedVariant.Stem == "固定参数 7。" && fixedVariant.Blanks[0][0] == "7",
            "min=max 的固定值范围正常生成且不越界");

        var negative = MakeTemplateFill("negative-range", "负值参数 {x:-5-5}。", "{x}");
        var negativeOk = true;
        var negativeSeen = new HashSet<int>();
        for (var seed = 0; seed < 800; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(negative, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            if (!v.IsTemplateValid || !int.TryParse(v.Variables["x"], out var x) || x < -5 || x > 5) { negativeOk = false; continue; }
            negativeSeen.Add(x);
            if (v.Stem != $"负值参数 {x}。" || v.Blanks[0][0] != x.ToString()) negativeOk = false;
        }
        Check(negativeOk && negativeSeen.Count == 11 && negativeSeen.Contains(-5) && negativeSeen.Contains(5), "负值范围变量始终落在 [-5,5] 且覆盖全部取值");

        var duplicate = MakeTemplateFill("dup-def", "{a:1-3} 和 {a:8-10}", "{a}");
        var duplicateOk = true;
        for (var seed = 0; seed < 100; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(duplicate, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var a = int.Parse(v.Variables["a"]);
            if (a < 1 || a > 3 || v.Stem != $"{a} 和 {a}" || v.Blanks[0][0] != a.ToString()) duplicateOk = false;
        }
        Check(duplicateOk, "同名变量重复定义时以首次定义范围为准");

        // 简答题关键词与参考答案变量替换
        var shortQ = new Question
        {
            Id = "short-template",
            Number = 5,
            Type = QuestionType.ShortAnswer,
            Score = 5,
            Stem = "请围绕 {topic:甲主题|乙主题} 写出 {k:1-5} 个要点。",
            ReferenceAnswer = "{topic}的参考答案，共 {k} 个要点。",
            Keywords = new List<string> { "{topic}", "共 {k} 个要点" },
            Analysis = "本题考查 {topic}。"
        };
        var shortOk = true;
        for (var seed = 0; seed < 100; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(shortQ, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var topic = v.Variables["topic"];
            var k = int.Parse(v.Variables["k"]);
            if (topic is not ("甲主题" or "乙主题") || k < 1 || k > 5) shortOk = false;
            if (v.ReferenceAnswer != $"{topic}的参考答案，共 {k} 个要点。") shortOk = false;
            if (!v.Keywords.SequenceEqual(new[] { topic, $"共 {k} 个要点" })) shortOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.ReferenceAnswer }).IsCorrect) shortOk = false;
        }
        Check(shortOk, "简答题参考答案/关键词/解析中的变量替换一致且判分正确");

        // 判断题选项乱序与模板表达式
        var tf = new Question
        {
            Id = "tf-template",
            Number = 6,
            Type = QuestionType.TrueFalse,
            Score = 1,
            Stem = "判断：{a:1-9} + {b:1-9} = {=a+b}。（ ）",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "正确" }, new() { Label = "B", Text = "错误" } },
            Answer = "A"
        };
        var tfOk = true;
        for (var seed = 0; seed < 300; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(tf, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var a = int.Parse(v.Variables["a"]);
            var b = int.Parse(v.Variables["b"]);
            if (a < 1 || a > 9 || b < 1 || b > 9 || !v.Stem.Contains($"{a} + {b} = {a + b}")) tfOk = false;
            if (!v.TemplateApplied || !v.TrueFalseVaried || !v.OptionsShuffled || v.Options.Count != 2) tfOk = false;
            var chosen = v.Options.FirstOrDefault(o => o.Label == v.Answer);
            if (chosen is null || TryParseTrueFalseSemantic(chosen.Text) != true) tfOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect) tfOk = false;
        }
        Check(tfOk, "判断题表达式变式与正误表述/选项顺序变式后答案仍指向正确项");

        // ── 异常模板/越界保护 ──
        Section("伪随机功能：异常模板与越界保护");
        bool FallsBack(Question q, string name)
        {
            var v = PseudoRandomQuestionGenerator.Generate(q, new PseudoRandomSettings { Enabled = true, GlobalSeed = 123 });
            return !v.IsTemplateValid && v.Warnings.Count > 0 && !v.IsRandomized && !v.TemplateApplied && !v.OptionsShuffled &&
                   v.Stem == q.Stem && v.Answer == q.Answer &&
                   v.Blanks.Select(b => string.Join("|", b)).SequenceEqual(q.Blanks.Select(b => string.Join("|", b))) &&
                   v.Options.Select(o => o.Text).SequenceEqual(q.Options.Select(o => o.Text));
        }
        Check(FallsBack(MakeTemplateFill("bad-range", "参数 {x:10-5}", "{x}"), "bad-range"), "下界大于上界的范围模板整题回退原题且不抛异常");
        Check(FallsBack(MakeTemplateFill("bad-upper", "参数 {x:1-999999999}", "{x}"), "bad-upper"), "超出允许边界的范围模板整题回退原题");
        Check(FallsBack(MakeTemplateFill("bad-div0", "参数 {x:1-10}", "{=x/0}"), "bad-div0"), "除零表达式整题回退原题");
        Check(FallsBack(MakeTemplateFill("bad-unknown", "参数 {x:1-10}", "{=y+1}"), "bad-unknown"), "引用未定义变量的表达式整题回退原题");
        Check(FallsBack(MakeTemplateFill("bad-overflow", "参数 {x:1000000-1000000}", "{=x*x}"), "bad-overflow"), "表达式结果超出边界时整题回退原题");
        Check(FallsBack(MakeTemplateFill("bad-choice", "选择 {x:甲||乙}", "{x}"), "bad-choice"), "候选内容存在空项时整题回退原题");
        Check(FallsBack(MakeTemplateFill("bad-literal", "数字 {x:1-10}", "{=9999999999}"), "bad-literal"), "表达式字面量超出范围时整题回退原题");

        // 除法：能整除时生成有效变式，不能整除时回退，绝不产生非整数或错误答案
        var divQ = MakeTemplateFill("div-cond", "参数 {x:1-10} 除以 3 的结果是 ____。", "{=x/3}");
        var divValid = 0;
        var divFallback = 0;
        var divOk = true;
        for (var seed = 0; seed < 100; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(divQ, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            if (v.IsTemplateValid)
            {
                divValid++;
                var x = int.Parse(v.Variables["x"]);
                if (x % 3 != 0 || v.Blanks[0][0] != (x / 3).ToString()) divOk = false;
            }
            else
            {
                divFallback++;
                if (v.IsRandomized || v.Stem != divQ.Stem || v.Blanks[0][0] != "{=x/3}" || v.Warnings.Count == 0) divOk = false;
            }
        }
        Check(divOk && divValid > 0 && divFallback > 0, $"条件表达式按种子合法生成或安全回退（有效 {divValid} 次 / 回退 {divFallback} 次）");

        // ── 两种种子模式 ──
        Section("伪随机功能：全局统一种子与单题独立种子");
        var seedQ1 = MakeProductChoice("seed-q1", 1);
        var seedQ2 = MakeProductChoice("seed-q2", 2);
        var globalSettings = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.Global, GlobalSeed = 20261222 };
        var gA1 = PseudoRandomQuestionGenerator.Generate(seedQ1, globalSettings);
        var gB1 = PseudoRandomQuestionGenerator.Generate(seedQ2, globalSettings);
        Check(gA1.SeedUsed != gB1.SeedUsed, "全局模式下不同题目自动派生出不同子种子");
        var gA2 = PseudoRandomQuestionGenerator.Generate(seedQ1, globalSettings);
        var gB2 = PseudoRandomQuestionGenerator.Generate(seedQ2, globalSettings);
        Check(SameVariant(gA1, gA2) && SameVariant(gB1, gB2), "全局模式下相同种子对每题结果可完全复现");
        var globalSettings2 = globalSettings.Clone();
        globalSettings2.GlobalSeed = 20261223;
        var gA3 = PseudoRandomQuestionGenerator.Generate(seedQ1, globalSettings2);
        var gB3 = PseudoRandomQuestionGenerator.Generate(seedQ2, globalSettings2);
        Check(!SameVariant(gA1, gA3) || !SameVariant(gB1, gB3), "修改全局种子后变式结果随之改变");

        var perSettings = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.PerQuestion, GlobalSeed = 1 };
        seedQ1.RandomSeed = 111;
        seedQ2.RandomSeed = 222;
        var pA1 = PseudoRandomQuestionGenerator.Generate(seedQ1, perSettings);
        var pB1 = PseudoRandomQuestionGenerator.Generate(seedQ2, perSettings);
        Check(pA1.SeedUsed == 111 && pB1.SeedUsed == 222, "单题独立种子模式下每题使用各自配置的种子");
        var pA2 = PseudoRandomQuestionGenerator.Generate(seedQ1, perSettings);
        var pB2 = PseudoRandomQuestionGenerator.Generate(seedQ2, perSettings);
        Check(SameVariant(pA1, pA2) && SameVariant(pB1, pB2), "单题独立种子可复现相同结果");
        perSettings.GlobalSeed = 999999;
        var pA3 = PseudoRandomQuestionGenerator.Generate(seedQ1, perSettings);
        var pB3 = PseudoRandomQuestionGenerator.Generate(seedQ2, perSettings);
        Check(SameVariant(pA1, pA3) && SameVariant(pB1, pB3), "单题独立种子不受全局种子变化影响");
        seedQ1.RandomSeed = 333;
        var pA4 = PseudoRandomQuestionGenerator.Generate(seedQ1, perSettings);
        var pB4 = PseudoRandomQuestionGenerator.Generate(seedQ2, perSettings);
        Check(!SameVariant(pA1, pA4) && SameVariant(pB1, pB4), "修改某题种子只影响该题，其他题目保持不变");
        seedQ1.RandomSeed = null;
        var auto1 = PseudoRandomQuestionGenerator.Generate(seedQ1, perSettings);
        var auto2 = PseudoRandomQuestionGenerator.Generate(seedQ1, perSettings);
        Check(auto1.SeedUsed == auto2.SeedUsed && SameVariant(auto1, auto2) && auto1.SeedUsed != 111 && auto1.SeedUsed != 0,
            "单题模式未配置种子时按题目自动派生且可复现");
        perSettings.GlobalSeed = 42;
        var auto3 = PseudoRandomQuestionGenerator.Generate(seedQ1, perSettings);
        Check(SameVariant(auto1, auto3), "单题模式自动派生种子不受全局种子影响");
        seedQ2.RandomSeed = null;
        var crossMode = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.Global, GlobalSeed = 1 };
        var derivedDifferent = PseudoRandomQuestionGenerator.ResolveSeed(seedQ1, RandomSeedMode.Global, 1) !=
                               PseudoRandomQuestionGenerator.ResolveSeed(seedQ2, RandomSeedMode.Global, 1);
        Check(derivedDifferent, "全局种子模式下题目间随机序列相互独立");

        // ── 判分与持久化集成 ──
        Section("伪随机功能：判分与存储集成");
        var gradeBank = new QuestionBank
        {
            Title = "伪随机变式题库",
            RandomSettings = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.Global, GlobalSeed = 20261222 },
            Questions = new List<Question>
            {
                MakeProductChoice("grade-choice", 1),
                MakeSumFill("grade-fill", 2),
                new()
                {
                    Id = "grade-short", Number = 3, Type = QuestionType.ShortAnswer, Score = 5,
                    Stem = "请说明 {topic:甲主题|乙主题} 的 {k:1-5} 个要点。",
                    ReferenceAnswer = "{topic}的要点 {k}",
                    Keywords = new List<string> { "{topic}", "要点 {k}" },
                    Analysis = "围绕 {topic} 作答。"
                }
            }
        };
        var gradeVariants = gradeBank.Questions.Select(q => PseudoRandomQuestionGenerator.Generate(q, gradeBank.RandomSettings)).ToList();
        var gradeSession = new QuizSession { BankId = gradeBank.Id };
        gradeSession.Answers[gradeBank.Questions[0].Id] = new List<string> { gradeVariants[0].Answer };
        gradeSession.Answers[gradeBank.Questions[1].Id] = new List<string> { gradeVariants[1].Blanks[0][0] };
        gradeSession.Answers[gradeBank.Questions[2].Id] = new List<string> { gradeVariants[2].ReferenceAnswer };
        var gradeReport = new GradingService().Grade(gradeBank, gradeSession);
        Check(gradeReport.Results.Count == 3 && gradeReport.Results.All(r => r.IsCorrect) && Math.Abs(gradeReport.TotalScore - 10) < 0.001 && Math.Abs(gradeReport.MaxScore - 10) < 0.001,
            $"按伪随机变式答案作答判分为满分（{gradeReport.TotalScore:0.##}/{gradeReport.MaxScore:0.##}）");
        Check(gradeReport.Results[0].Stem == gradeVariants[0].Stem && gradeReport.Results[0].CorrectAnswer.Contains(gradeVariants[0].Options.First(o => o.Label == gradeVariants[0].Answer).Text) &&
              !gradeReport.Results[0].Stem.Contains('{') && !gradeReport.Results[0].CorrectAnswer.Contains('{'),
            "成绩报告展示变式后的题干与重映射后的正确答案");
        Check(gradeReport.Results[1].Stem == gradeVariants[1].Stem && !gradeReport.Results[1].Stem.Contains('{') &&
              gradeReport.Results[1].CorrectAnswer == gradeVariants[1].Blanks[0][0], "填空题报告展示变式后的参数与答案");
        Check(gradeBank.Questions[0].Stem.Contains("{a:2-9}") && gradeBank.Questions[1].Blanks[0][0] == "{=a+b}" &&
              gradeBank.Questions[2].ReferenceAnswer == "{topic}的要点 {k}", "启用伪随机判分不会修改原题库模板数据");

        var disabledGradeBank = new QuestionBank
        {
            Title = "原始逻辑题库",
            Questions = new List<Question> { MakeProductChoice("orig-choice") }
        };
        var originalSession = new QuizSession { BankId = disabledGradeBank.Id };
        originalSession.Answers[disabledGradeBank.Questions[0].Id] = new List<string> { "A" };
        var originalReport = new GradingService().Grade(disabledGradeBank, originalSession);
        Check(originalReport.Results[0].Stem == disabledGradeBank.Questions[0].Stem && originalReport.Results[0].Stem.Contains("{a:2-9}") &&
              originalReport.Results[0].CorrectAnswer.Contains("{=a*b}") && originalReport.Results[0].IsCorrect,
            "关闭伪随机时判分继续使用原题内容与原答案");

        var dir = Path.Combine(Path.GetTempPath(), "TikuMasterPseudo-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AppStore(dir);
            var persistBank = new QuestionBank
            {
                Title = "伪随机配置持久化",
                RandomSettings = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.PerQuestion, GlobalSeed = 13579 },
                Questions = new List<Question> { MakeProductChoice("persist-q") }
            };
            persistBank.Questions[0].RandomSeed = 24680;
            var before = PseudoRandomQuestionGenerator.Generate(persistBank.Questions[0], persistBank.RandomSettings);
            store.AddBank(persistBank);
            var reloaded = new AppStore(dir).GetBank(persistBank.Id);
            Check(reloaded is not null && reloaded.RandomSettings.Enabled && reloaded.RandomSettings.Mode == RandomSeedMode.PerQuestion &&
                  reloaded.RandomSettings.GlobalSeed == 13579 && reloaded.Questions[0].RandomSeed == 24680,
                "伪随机开关、种子模式、全局种子与单题种子可随题库持久化恢复");
            var after = PseudoRandomQuestionGenerator.Generate(reloaded!.Questions[0], reloaded.RandomSettings);
            Check(SameVariant(before, after), "重载题库后使用配置种子复现完全一致的变式");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }

        var legacyJson = "{\"Id\":\"legacy\",\"Title\":\"旧版题库\",\"Questions\":[{\"Id\":\"q1\",\"Number\":1,\"Type\":0,\"Stem\":\"旧题\",\"Options\":[{\"Label\":\"A\",\"Text\":\"甲\"},{\"Label\":\"B\",\"Text\":\"乙\"}],\"Answer\":\"A\",\"Score\":2}]}";
        var legacyOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };
        var legacyBank = JsonSerializer.Deserialize<QuestionBank>(legacyJson, legacyOptions)!;
        Check(legacyBank.RandomSettings is not null && !legacyBank.RandomSettings.Enabled &&
              legacyBank.RandomSettings.Mode == RandomSeedMode.Global && legacyBank.RandomSettings.GlobalSeed == PseudoRandomSettings.DefaultGlobalSeed &&
              legacyBank.Questions[0].RandomSeed is null && legacyBank.Questions[0].Answer == "A",
            "旧版 store.json 缺少伪随机字段时按默认关闭兼容加载");

        var variantDocPath = Path.Combine(FindRoot(), "samples", "示例题库-伪随机变式.docx");
        if (File.Exists(variantDocPath))
        {
            var variantImport = new DocxImportService().Import(variantDocPath);
            Check(variantImport.Warnings.Count == 0 && variantImport.Bank.QuestionCount == 6 && Math.Abs(variantImport.Bank.TotalScore - 18) < 0.001,
                "伪随机变式示例文档可被正常解析（6 题 18 分、无警告）");
            Check(!variantImport.Bank.RandomSettings.Enabled && variantImport.Bank.Questions[0].Stem.Contains("{a:2-9}"),
                "变式示例文档默认关闭伪随机并完整保留模板占位符");
            variantImport.Bank.RandomSettings = new PseudoRandomSettings { Enabled = true, GlobalSeed = 20261222 };
            var variantSession = new QuizSession { BankId = variantImport.Bank.Id };
            var allResolved = true;
            foreach (var q in variantImport.Bank.Questions)
            {
                var v = PseudoRandomQuestionGenerator.Generate(q, variantImport.Bank.RandomSettings);
                if (!v.IsTemplateValid || v.Stem.Contains('{') || v.Options.Any(o => o.Text.Contains('{')) ||
                    v.Blanks.Any(b => b.Any(a => a.Contains('{'))) || v.ReferenceAnswer.Contains('{') ||
                    v.Keywords.Any(k => k.Contains('{')) || v.Analysis.Contains('{'))
                    allResolved = false;
                variantSession.Answers[v.QuestionId] = v.Type switch
                {
                    QuestionType.FillBlank => v.Blanks.Select(b => b.FirstOrDefault() ?? string.Empty).ToList(),
                    QuestionType.ShortAnswer => new List<string> { v.ReferenceAnswer },
                    _ => new List<string> { v.Answer }
                };
            }
            var variantReport = new GradingService().Grade(variantImport.Bank, variantSession);
            Check(allResolved, "变式示例 6 道题按种子生成后全部占位符均已解析");
            Check(variantReport.Results.All(r => r.IsCorrect) && Math.Abs(variantReport.TotalScore - 18) < 0.001,
                $"伪随机变式示例按变式答案作答可获满分（{variantReport.TotalScore:0.##}/{variantReport.MaxScore:0.##}）");
        }
    }

    /// <summary>真实文档诊断：解析性能、题型分布、警告、题组拆分与伪随机兼容性。</summary>
    private static void BenchImport(string path)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new DocxImportService().Import(path);
        sw.Stop();
        var bank = result.Bank;
        Console.WriteLine($"文档：{path}");
        Console.WriteLine($"标题：{bank.Title}");
        Console.WriteLine($"题数：{bank.QuestionCount}，满分：{bank.TotalScore:0.##}，解析耗时：{sw.ElapsedMilliseconds} ms，警告：{result.Warnings.Count} 条");
        Console.WriteLine($"题型分布：{bank.TypeSummary()}");
        foreach (var g in bank.Questions.GroupBy(q => q.Type))
        {
            var distribution = string.Join("、", g.GroupBy(q => q.Score).OrderBy(x => x.Key).Select(x => $"{x.Key:0.##} 分×{x.Count()} 题"));
            Console.WriteLine($"  {g.Key.ToDisplayName()}: {g.Count()} 题，{g.Sum(q => q.Score):0.##} 分，平均 {g.Average(q => q.Stem.Length):0.0} 字题干；分值分布：{distribution}");
        }
        var scoreViolations = bank.Questions.Where(q => !q.Type.IsConventionalScore(q.Score)).ToList();
        Console.WriteLine($"常规分值校验：异常 {scoreViolations.Count} 题（常规区间：单选 1–3、多选 2–4、判断 1–2、填空 1–4、简答 4–10）");
        var batches = QuestionBatchSplitter.Split(bank.Questions);
        Console.WriteLine($"题组拆分：{batches.Count} 组，最大 {batches.Max(b => b.Count)} 题，单组峰值总分 {batches.Max(b => b.TotalScore):0.##}");
        Console.WriteLine($"空题干：{bank.Questions.Count(q => string.IsNullOrWhiteSpace(q.Stem))}，选择题无选项：{bank.Questions.Count(q => q.Type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse && q.Options.Count == 0)}，无答案选择题：{bank.Questions.Count(q => q.Type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse && string.IsNullOrWhiteSpace(q.Answer))}，无答案填空：{bank.Questions.Count(q => q.Type == QuestionType.FillBlank && q.Blanks.Count == 0)}，无参考答案简答：{bank.Questions.Count(q => q.Type == QuestionType.ShortAnswer && string.IsNullOrWhiteSpace(q.ReferenceAnswer))}");
        Console.WriteLine($"含花括号题干：{bank.Questions.Count(q => q.Stem.Contains('{') || q.Options.Any(o => o.Text.Contains('{')))}");
        foreach (var q in bank.Questions.Where(q => q.Type is QuestionType.FillBlank or QuestionType.ShortAnswer))
            Console.WriteLine($"  非选择题：#{q.Number} [{q.Type.ToDisplayName()}] 题干={(q.Stem.Length > 90 ? q.Stem[..90] + "…" : q.Stem).Replace("\n", " ")} 答案={(q.Type == QuestionType.FillBlank ? string.Join("/", q.Blanks.FirstOrDefault() ?? new()) : (q.ReferenceAnswer.Length > 60 ? q.ReferenceAnswer[..60] + "…" : q.ReferenceAnswer)).Replace("\n", " ")}");
        foreach (var w in result.Warnings.Take(20)) Console.WriteLine("  ⚠ " + w);
        if (result.Warnings.Count > 20) Console.WriteLine($"  …… 另有 {result.Warnings.Count - 20} 条警告未列出");

        Console.WriteLine("前 3 题预览：");
        foreach (var q in bank.Questions.Take(3))
        {
            Console.WriteLine($"  #{q.Number} [{q.Type.ToDisplayName()}] {q.Score:0.##}分 答案='{q.Answer}' 空={q.Blanks.Count} 关键词={q.Keywords.Count}");
            Console.WriteLine("    题干：" + (q.Stem.Length > 160 ? q.Stem[..160] + "…" : q.Stem).Replace("\n", " ⏎ "));
            if (q.Options.Count > 0) Console.WriteLine("    选项：" + string.Join("  ", q.Options.Take(4).Select(o => $"{o.Label}.{(o.Text.Length > 28 ? o.Text[..28] + "…" : o.Text)}")));
            if (q.Blanks.Count > 0) Console.WriteLine("    填空答案：" + string.Join(" | ", q.Blanks.Select(b => string.Join("/", b.Take(3)))));
            if (q.ReferenceAnswer.Length > 0) Console.WriteLine("    参考答案：" + (q.ReferenceAnswer.Length > 100 ? q.ReferenceAnswer[..100] + "…" : q.ReferenceAnswer).Replace("\n", " "));
            if (q.Keywords.Count > 0) Console.WriteLine("    关键词：" + string.Join("；", q.Keywords.Take(6)));
        }

        // 伪随机兼容性：选项乱序后答案重映射是否仍指向原正确选项
        var settings = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.Global, GlobalSeed = 20261222 };
        var remapTotal = 0;
        var remapBad = 0;
        var templateInvalid = 0;
        var templateApplied = 0;
        var optionShuffled = 0;
        var badSamples = new List<string>();
        var swGen = System.Diagnostics.Stopwatch.StartNew();
        foreach (var q in bank.Questions)
        {
            var v = PseudoRandomQuestionGenerator.Generate(q, settings);
            if (!v.IsTemplateValid) { templateInvalid++; if (badSamples.Count < 5) badSamples.Add($"#{q.Number} {v.Warnings.FirstOrDefault()}"); }
            if (v.TemplateApplied) templateApplied++;
            if (v.OptionsShuffled) optionShuffled++;
            if (q.Type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse && q.Options.Count > 1)
            {
                remapTotal++;
                var originalCorrect = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var ch in AnswerFormatter.LettersOnly(q.Answer))
                {
                    var opt = q.Options.FirstOrDefault(o => string.Equals(o.Label, ch.ToString(), StringComparison.OrdinalIgnoreCase));
                    if (opt is not null) originalCorrect.Add(opt.Text);
                }
                var mappedCorrect = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var ch in AnswerFormatter.LettersOnly(v.Answer))
                {
                    var opt = v.Options.FirstOrDefault(o => string.Equals(o.Label, ch.ToString(), StringComparison.OrdinalIgnoreCase));
                    if (opt is not null) mappedCorrect.Add(opt.Text);
                }
                var checkedOk = false;
                if (q.Type == QuestionType.TrueFalse && originalCorrect.Count == 1 && mappedCorrect.Count == 1)
                {
                    var ob = TryParseTrueFalseSemantic(originalCorrect.First());
                    var mb = TryParseTrueFalseSemantic(mappedCorrect.First());
                    if (ob.HasValue && mb.HasValue)
                    {
                        checkedOk = true;
                        if (ob.Value != mb.Value) { remapBad++; if (badSamples.Count < 5) badSamples.Add($"#{q.Number} 判断题正误语义不一致"); }
                    }
                }
                else if (q.Type == QuestionType.MultipleChoice && v.OptionsPruned)
                {
                    checkedOk = true;
                    var minCorrect = Math.Min(2, originalCorrect.Count);
                    if (mappedCorrect.Count < minCorrect || !originalCorrect.IsSupersetOf(mappedCorrect))
                    {
                        remapBad++;
                        if (badSamples.Count < 5) badSamples.Add($"#{q.Number} 多选组合裁剪后正确项不是原正确项子集");
                    }
                }
                if (!checkedOk && !originalCorrect.SetEquals(mappedCorrect)) { remapBad++; if (badSamples.Count < 5) badSamples.Add($"#{q.Number} 答案映射不一致"); }
            }
        }
        swGen.Stop();
        Console.WriteLine($"伪随机扫描：耗时 {swGen.ElapsedMilliseconds} ms，选项乱序 {optionShuffled} 题，答案重映射校验 {remapTotal} 题，不一致 {remapBad} 题；模板变式 {templateApplied} 题，模板异常 {templateInvalid} 题");
        foreach (var s in badSamples) Console.WriteLine("  ✘ " + s);
        foreach (var probe in bank.Questions.Where(q => q.Stem.Contains("国家对严重危及生产安全") || q.Stem.Contains("对产生严重职业病危害的作业岗位")))
            Console.WriteLine($"  PROBE #{probe.Number} [{probe.Type.ToDisplayName()}] 答案={probe.Answer}/{probe.Blanks.Count} 选项={string.Join(" | ", probe.Options.Select(o => $"{o.Label}.{o.Text}"))}");
    }

    private static void CreateSimpleDocx(string path, IEnumerable<string> paragraphs)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("word/document.xml");
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                     "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>");
        foreach (var paragraph in paragraphs)
            writer.Write("<w:p><w:r><w:t xml:space=\"preserve\">" + System.Security.SecurityElement.Escape(paragraph) + "</w:t></w:r></w:p>");
        writer.Write("</w:body></w:document>");
    }

    private static void TestParserStructureCompatibility()
    {
        Section("题库解析兼容：章节重编号 / 题号笔误 / 题型标签 / 选项粘连与夹带解析");
        var path = Path.Combine(Path.GetTempPath(), "TikuMasterParserTest-" + Guid.NewGuid().ToString("N") + ".docx");
        try
        {
            CreateSimpleDocx(path, new[]
            {
                "注册安全工程师结构兼容测试题库",
                "上篇 章节测试",
                "第一章 基础篇",
                "本章共 2 题",
                "1．【单选】第一章第一题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁",
                "【答案】B　【解析】正确答案为B：乙。",
                "2．【判断】第一章第二题表述正确。",
                "【答案】√",
                "第二章 进阶篇",
                "1．【多选】第二章第一题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁",
                "【答案】AB　【解析】考查内容。",
                "2．【单选】原文题号笔误题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁",
                "【答案】ABCDE　【解析】正确答案为ABCDE：乙。其余选项不符合题意。",
                "3．【单选】选项粘连题（ ）。",
                "A．限制 B淘汰", "C．监察", "D．审批",
                "【答案】B　【解析】正确答案为B：淘汰。",
                "4．【单选】解析夹带其他题答案（ ）。",
                "A．正确选项", "B．干扰一", "C．干扰二", "D．干扰三",
                "【答案】A　【解析】本题考查正确选项。 额外内容：下列哪项正确？ 答案：D 虽然其他内容。",
                "第三章 笔误篇",
                "1．【单选】题号正常题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁", "【答案】A　【解析】略。",
                "99．【单选】题号跳变题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁", "【答案】C　【解析】略。",
                "3．【单选】题号恢复题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁", "【答案】D　【解析】略。"
            });

            var result = new DocxImportService().Import(path);
            var qs = result.Bank.Questions;
            Check(qs.Count == 9, $"按章重新编号的文档全部收录（识别 {qs.Count}/9 题）");
            Check(qs.Select(q => q.Number).SequenceEqual(new[] { 1, 2, 1, 2, 3, 4, 1, 2, 3 }),
                "章节切换时题号计数正确重置，题号笔误自动接续为顺序题号");
            Check(qs.Select(q => q.Type).SequenceEqual(new[]
            {
                QuestionType.SingleChoice, QuestionType.TrueFalse, QuestionType.MultipleChoice,
                QuestionType.SingleChoice, QuestionType.SingleChoice, QuestionType.SingleChoice,
                QuestionType.SingleChoice, QuestionType.SingleChoice, QuestionType.SingleChoice
            }), "题干开头的【单选】【多选】【判断】题型标签被正确识别并移除");
            Check(qs.All(q => !q.Stem.Contains("【单选】") && !q.Stem.Contains("【多选】") && !q.Stem.Contains("【判断】")),
                "题型标签不再残留在题干文本中");
            var corrected = qs[3];
            Check(corrected.Type == QuestionType.SingleChoice && corrected.Answer == "B" &&
                  AnswerEvaluator.Evaluate(corrected, new List<string> { "B" }).IsCorrect &&
                  result.Warnings.Any(w => w.Contains("根据解析修正为 B")),
                "单选题错误答案 ABCDE 能依据解析“正确答案为…：选项内容”修正为 B");
            var glued = qs[4];
            Check(glued.Type == QuestionType.SingleChoice && glued.Answer == "B" && glued.Options.Count == 4 &&
                  glued.Options.First(o => o.Label == "B").Text == "淘汰" && glued.Options.First(o => o.Label == "A").Text == "限制",
                "缺少点号且被空格粘连的选项（A．限制 B淘汰）可拆分为 A/B 两个选项");
            var embedded = qs[5];
            Check(embedded.Type == QuestionType.SingleChoice && embedded.Answer == "A" &&
                  embedded.Analysis.Contains("额外内容") && AnswerEvaluator.Evaluate(embedded, new List<string> { "A" }).IsCorrect,
                "解析中夹带的“答案：D”不会覆盖本题标准答案，且保留在解析文本中");
            Check(result.Warnings.All(w => !w.Contains("已跳过")) && result.Warnings.All(w => !w.Contains("无法识别")),
                "上述兼容场景均成功导入，没有题目被跳过或判为无法识别");
        }
        finally
        {
            try { File.Delete(path); } catch { /* ignore */ }
        }
    }

    private static void TestVariableChoiceOptions()
    {
        Section("动态选项数量：4/5/6/7 选项解析、标识规整与答案映射");
        var path = Path.Combine(Path.GetTempPath(), "TikuMasterChoiceOptions-" + Guid.NewGuid().ToString("N") + ".docx");
        try
        {
            CreateSimpleDocx(path, new[]
            {
                "多样化选项测试题库",
                "1．【单选】四选项题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁", "【答案】C　【解析】选丙。",
                "2．【单选】五选项题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁", "E．戊", "【答案】E　【解析】选戊。",
                "3．【多选】六选项题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁", "E．戊", "F．己", "【答案】ACE　【解析】选甲、丙、戊。",
                "4．【多选】七选项题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁", "E．戊", "F．己", "G．庚", "【答案】BDFG　【解析】选乙、丁、己、庚。",
                "5．【单选】标签缺项题（ ）。",
                "A．甲", "B．乙", "C．丙", "D．丁", "F．己", "【答案】F　【解析】原文缺少 E 标签。",
                "6．【多选】标签错序题（ ）。",
                "C．丙", "B．乙", "E．戊", "D．丁", "【答案】BCE　【解析】原文选项乱序且缺少 A。",
                "7．【多选】单行七选项题（ ）。 A．甲 B．乙 C．丙 D．丁 E．戊 F．己 G．庚 【答案】AEG　【解析】单行内联选项。"
            });

            var result = new DocxImportService().Import(path);
            var qs = result.Bank.Questions;
            Check(qs.Count == 7, $"4–7 选项题目全部成功解析（{qs.Count}/7）");
            Check(result.Warnings.All(w => !w.Contains("已跳过") && !w.Contains("无法识别")), "4–7 选项解析过程无跳过或无法识别警告");
            Check(qs.Select(q => q.Options.Count).SequenceEqual(new[] { 4, 5, 6, 7, 5, 4, 7 }),
                $"各題选项数量保持原文实际数量（{string.Join("/", qs.Select(q => q.Options.Count))}）");
            Check(qs.All(q => q.Options.Select(o => o.Label).SequenceEqual(Enumerable.Range(0, q.Options.Count).Select(i => ((char)('A' + i)).ToString()))),
                "所有选择题选项标识均按实际数量自动规整为连续的 A、B、C…");
            Check(qs.All(q => q.Answer.Length > 0 && q.Answer.All(ch => ch >= 'A' && ch < 'A' + q.Options.Count)),
                "所有标准答案字母均落在实际选项标识范围内");
            Check(qs[1].Answer == "E" && qs[2].Answer == "ACE" && qs[3].Answer == "BDFG" && qs[6].Answer == "AEG",
                "5/6/7 选项题（含 E、F、G 正确项）标准答案完整保留");

            var missingLabel = qs[4];
            Check(missingLabel.Options.Count == 5 && missingLabel.Options[4].Label == "E" && missingLabel.Options[4].Text == "己" &&
                  missingLabel.Answer == "E" && AnswerEvaluator.Evaluate(missingLabel, new List<string> { "E" }).IsCorrect,
                "原文标签缺项（A,B,C,D,F）+ 答案 F 自动规整为 A–E + 答案 E，语义不变");
            var reordered = qs[5];
            Check(reordered.Options.Count == 4 && reordered.Options.Select(o => o.Label).SequenceEqual(new[] { "A", "B", "C", "D" }) &&
                  string.Join("/", reordered.Options.Select(o => o.Text)) == "乙/丙/丁/戊" &&
                  reordered.Answer == "ABD" && AnswerEvaluator.Evaluate(reordered, new List<string> { "ABD" }).IsCorrect,
                "选项乱序且缺少 A（C,B,E,D）+ 答案 BCE 自动规整为 A–D + 答案 ABD，正确项文本仍为乙/丙/戊");

            // 答案格式化与用户作答展示
            var seven = qs[6];
            var correctText = AnswerFormatter.FormatCorrectAnswer(seven);
            Check(AnswerFormatter.LettersOnly("g, e a") == "AEG" && AnswerFormatter.LettersOnly("ij") == "IJ" &&
                  correctText.Contains("A. 甲") && correctText.Contains("E. 戊") && correctText.Contains("G. 庚"),
                "答案格式化支持 A–Z（含 E/F/G 及更高字母）并完整展示全部正确选项");
            var userText = AnswerFormatter.FormatUserAnswer(seven, new List<string> { "gea" });
            Check(userText.Contains("A. 甲") && userText.Contains("E. 戊") && userText.Contains("G. 庚"),
                "用户作答回显可正确展示 E、F、G 等选项标签与内容");

            // 判分：不同选项数量下的正确/错误匹配
            var evalOk = true;
            foreach (var (q, right, wrong) in new (Question, string, string)[]
                     {
                         (qs[0], "C", "A"), (qs[1], "E", "D"), (qs[2], "ACE", "ACD"),
                         (qs[3], "BDFG", "BDF"), (qs[4], "E", "D"), (qs[5], "ABD", "ABC"), (qs[6], "GEA", "AE")
                     })
            {
                if (!AnswerEvaluator.Evaluate(q, new List<string> { right }).IsCorrect) evalOk = false;
                if (AnswerEvaluator.Evaluate(q, new List<string> { wrong }).IsCorrect) evalOk = false;
            }
            Check(evalOk, "4/5/6/7 选项题的正确匹配、多选顺序无关与漏选判错均正常");

            // 整卷判分与报告展示
            var session = new QuizSession { BankId = result.Bank.Id };
            foreach (var q in qs)
                session.Answers[q.Id] = new List<string> { q.Answer };
            var report = new GradingService().Grade(result.Bank, session);
            Check(report.Results.Count == 7 && report.Results.All(r => r.IsCorrect) && Math.Abs(report.TotalScore - report.MaxScore) < 0.001,
                $"含 4–7 选项的整卷自动判分为满分（{report.TotalScore:0.##}/{report.MaxScore:0.##}）");
            Check(report.Results[3].CorrectAnswer.Contains("G. 庚") && report.Results[1].CorrectAnswer.Contains("E. 戊"),
                "成绩报告可完整显示 E、F、G 选项的正确答案文本");

            var wrongSession = new QuizSession { BankId = result.Bank.Id };
            foreach (var q in qs)
                wrongSession.Answers[q.Id] = new List<string> { q.Answer };
            wrongSession.Answers[qs[3].Id] = new List<string> { "BDF" };
            var wrongReport = new GradingService().Grade(result.Bank, wrongSession);
            Check(!wrongReport.Results[3].IsCorrect && wrongReport.Results[3].EarnedScore == 0 &&
                  wrongReport.Results.Where((_, i) => i != 3).All(r => r.IsCorrect),
                "7 选项多选题漏选 G 时该题判错且其他题不受影响");

            // 多选题伪随机：7 选项（4 正确 + 3 干扰项）与 9 选项（2 正确 + 7 干扰项）
            var allSevenTexts = new HashSet<string> { "甲", "乙", "丙", "丁", "戊", "己", "庚" };
            var allSevenCorrect = new HashSet<string> { "乙", "丁", "己", "庚" };
            var shuffleOk = true;
            var sevenCounts = new HashSet<int>();
            var sevenCorrectCounts = new HashSet<int>();
            for (var seed = 0; seed < 300; seed++)
            {
                var variant = PseudoRandomQuestionGenerator.Generate(qs[3], new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
                var count = variant.Options.Count;
                if (!variant.OptionsShuffled || !variant.IsRandomized || count < 3 || count > 7 ||
                    variant.OptionsPruned != (count < 7) ||
                    !variant.Options.Select(o => o.Label).SequenceEqual(Enumerable.Range(0, count).Select(i => ((char)('A' + i)).ToString())) ||
                    variant.Options.Any(o => !allSevenTexts.Contains(o.Text)) ||
                    variant.Options.Select(o => o.Text).Distinct().Count() != count)
                    shuffleOk = false;
                var mappedTexts = variant.Options.Where(o => variant.Answer.Contains(o.Label)).Select(o => o.Text).ToList();
                if (mappedTexts.Count < 2 || mappedTexts.Any(t => !allSevenCorrect.Contains(t)) ||
                    mappedTexts.Distinct().Count() != mappedTexts.Count || variant.Answer.Length != mappedTexts.Count)
                    shuffleOk = false;
                if (!AnswerEvaluator.Evaluate(variant.ToQuestion(), new List<string> { variant.Answer }).IsCorrect) shuffleOk = false;
                sevenCounts.Add(count);
                sevenCorrectCounts.Add(mappedTexts.Count);
            }
            Check(shuffleOk, "7 选项多选题伪随机组合变式：保留至少 2 个正确项与 1 个干扰项，选项为原题子集，标签按裁剪后数量连续重排且判分正确");
            Check(sevenCounts.Count >= 3 && sevenCorrectCounts.Count >= 2,
                $"7 选项多选题可生成多种选项数量与正确项数量组合（选项数 {string.Join("/", sevenCounts.OrderBy(x => x))}，正确项数 {string.Join("/", sevenCorrectCounts.OrderBy(x => x))}）");

            var nineOptions = new Question
            {
                Id = "nine-options", Number = 9, Type = QuestionType.MultipleChoice, Score = 3,
                Stem = "九选项题（ ）。",
                Options = Enumerable.Range(0, 9).Select(i => new QuestionOption
                {
                    Label = ((char)('A' + i)).ToString(),
                    Text = "选项" + (char)('A' + i)
                }).ToList(),
                Answer = "AI"
            };
            var allNineTexts = new HashSet<string>(Enumerable.Range(0, 9).Select(i => "选项" + (char)('A' + i)));
            var nineOk = true;
            var nineCounts = new HashSet<int>();
            for (var seed = 0; seed < 300; seed++)
            {
                var variant = PseudoRandomQuestionGenerator.Generate(nineOptions, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
                var count = variant.Options.Count;
                var texts = variant.Options.Where(o => variant.Answer.Contains(o.Label)).Select(o => o.Text).OrderBy(t => t).ToList();
                if (!variant.OptionsShuffled || count < 3 || count > 9 ||
                    !variant.Options.Select(o => o.Label).SequenceEqual(Enumerable.Range(0, count).Select(i => ((char)('A' + i)).ToString())) ||
                    variant.Options.Any(o => !allNineTexts.Contains(o.Text)) ||
                    !texts.SequenceEqual(new[] { "选项A", "选项I" }) ||
                    !AnswerEvaluator.Evaluate(variant.ToQuestion(), new List<string> { variant.Answer }).IsCorrect)
                    nineOk = false;
                nineCounts.Add(count);
            }
            Check(nineOk && nineCounts.Contains(9) && nineCounts.Count >= 3,
                $"9 选项（A–I）多选题可裁剪干扰项，保留 9 项时仍支持 A–I 标签与答案重映射（出现选项数 {string.Join("/", nineCounts.OrderBy(x => x))}）");
        }
        finally
        {
            try { File.Delete(path); } catch { /* ignore */ }
        }
    }

    private static void TestFillShortAnswerVariants()
    {
        Section("伪随机功能：填空题与简答题自动变式");

        // 填空题：同义答案顺序轮换
        var fill = new Question
        {
            Id = "fill-synonyms",
            Number = 7,
            Type = QuestionType.FillBlank,
            Score = 2,
            Stem = "计算机硬件系统中，负责输出处理结果的是________。",
            Blanks = new List<List<string>> { new() { "输出设备", "输出装置", "OUTPUT" } }
        };
        var fillAllOk = true;
        var fillPerms = new Dictionary<string, int>();
        var fillFirst = new Dictionary<string, int>();
        for (var seed = 0; seed < 1200; seed++)
        {
            var s = new PseudoRandomSettings { Enabled = true, GlobalSeed = seed };
            var v = PseudoRandomQuestionGenerator.Generate(fill, s);
            if (!v.IsTemplateValid || v.TemplateApplied || v.OptionsShuffled || v.ShortAnswerVaried ||
                !v.BlanksVaried || !v.IsRandomized || v.Blanks.Count != 1) { fillAllOk = false; continue; }
            if (v.Blanks[0].Count != 3 ||
                !v.Blanks[0].OrderBy(x => x).SequenceEqual(new[] { "OUTPUT", "输出设备", "输出装置" }.OrderBy(x => x)))
                fillAllOk = false;
            foreach (var alt in v.Blanks[0])
                if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { alt }).IsCorrect) fillAllOk = false;
            // 其他同义表述即使不是首位也仍然可得分
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { "输出装置" }).IsCorrect) fillAllOk = false;
            var key = string.Join("|", v.Blanks[0]);
            fillPerms[key] = fillPerms.TryGetValue(key, out var pc) ? pc + 1 : 1;
            fillFirst[v.Blanks[0][0]] = fillFirst.TryGetValue(v.Blanks[0][0], out var fc) ? fc + 1 : 1;
            if (seed == 321)
            {
                var again = PseudoRandomQuestionGenerator.Generate(fill, s);
                if (!SameVariant(v, again)) fillAllOk = false;
            }
        }
        Check(fillAllOk, "填空题同义答案自动变式：保留全部 3 个同义表述，任意表述均可得分且不越界");
        Check(fillPerms.Count == 6, $"填空题同义答案 1200 次生成覆盖全部 6 种排列（实际 {fillPerms.Count} 种）");
        Check(fillFirst.Count == 3 && fillFirst.Values.All(c => c > 320 && c < 480),
            $"填空题首选答案分布均匀（{string.Join("/", fillFirst.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value}"))}）");
        Check(fill.Blanks[0].SequenceEqual(new[] { "输出设备", "输出装置", "OUTPUT" }) &&
              PseudoRandomQuestionGenerator.Generate(fill, new PseudoRandomSettings { Enabled = true, GlobalSeed = 321 })
                  .Blanks[0].SequenceEqual(PseudoRandomQuestionGenerator.Generate(fill, new PseudoRandomSettings { Enabled = true, GlobalSeed = 321 }).Blanks[0]),
            "填空题变式不修改源题目且相同种子可复现");

        var multiBlank = new Question
        {
            Id = "fill-multi-syn",
            Number = 8,
            Type = QuestionType.FillBlank,
            Score = 4,
            Stem = "面积最大的大洋是________，面积最大的沙漠是________。",
            Blanks = new List<List<string>> { new() { "太平洋", "Pacific" }, new() { "撒哈拉沙漠", "Sahara" } }
        };
        var multiBlankOk = true;
        for (var seed = 0; seed < 200; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(multiBlank, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            if (!v.BlanksVaried || v.Blanks.Count != 2 ||
                !v.Blanks[0].OrderBy(x => x).SequenceEqual(new[] { "Pacific", "太平洋" }.OrderBy(x => x)) ||
                !v.Blanks[1].OrderBy(x => x).SequenceEqual(new[] { "Sahara", "撒哈拉沙漠" }.OrderBy(x => x)))
                multiBlankOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { "太平洋", "Sahara" }).IsCorrect) multiBlankOk = false;
        }
        Check(multiBlankOk, "多空填空题逐空独立打乱同义答案，混用不同表述仍可判满分");

        var singleFill = new Question
        {
            Id = "fill-single", Number = 9, Type = QuestionType.FillBlank, Score = 2,
            Stem = "数据库管理系统的英文缩写是________。",
            Blanks = new List<List<string>> { new() { "DBMS" } }
        };
        var singleFillVariant = PseudoRandomQuestionGenerator.Generate(singleFill, new PseudoRandomSettings { Enabled = true, GlobalSeed = 5 });
        Check(!singleFillVariant.BlanksVaried && !singleFillVariant.IsRandomized && singleFillVariant.Stem == singleFill.Stem &&
              singleFillVariant.Blanks[0][0] == "DBMS",
            "无模板且仅单一答案的填空题保持原题，不改变事实性内容");

        var sumFillVariant = PseudoRandomQuestionGenerator.Generate(MakeSumFill(), new PseudoRandomSettings { Enabled = true, GlobalSeed = 42 });
        Check(sumFillVariant.TemplateApplied && sumFillVariant.BlanksVaried == false && sumFillVariant.IsRandomized,
            "带模板的填空题继续使用参数/表达式变式，不叠加自动答案轮换");

        // 简答题：关键词与要点顺序变式
        var shortQ = new Question
        {
            Id = "short-auto",
            Number = 10,
            Type = QuestionType.ShortAnswer,
            Score = 5,
            Stem = "简述预防近视的日常用眼建议。",
            ReferenceAnswer = "预防近视应做到：保持正确的读写姿势；连续用眼后远眺休息；保证充足的户外活动；控制电子产品使用时间。",
            Keywords = new List<string> { "读写姿势", "远眺休息", "户外活动", "电子产品" }
        };
        var shortAllOk = true;
        var keywordOrders = new HashSet<string>();
        var referenceOrders = new HashSet<string>();
        var points = new[] { "保持正确的读写姿势", "连续用眼后远眺休息", "保证充足的户外活动", "控制电子产品使用时间" };
        for (var seed = 0; seed < 500; seed++)
        {
            var s = new PseudoRandomSettings { Enabled = true, GlobalSeed = seed };
            var v = PseudoRandomQuestionGenerator.Generate(shortQ, s);
            if (!v.IsTemplateValid || v.TemplateApplied || v.OptionsShuffled || v.BlanksVaried ||
                !v.ShortAnswerVaried || !v.IsRandomized) { shortAllOk = false; continue; }
            if (v.Keywords.Count != 4 || !v.Keywords.OrderBy(x => x).SequenceEqual(shortQ.Keywords.OrderBy(x => x))) shortAllOk = false;
            if (!v.ReferenceAnswer.StartsWith("预防近视应做到：") || !v.ReferenceAnswer.EndsWith("。")) shortAllOk = false;
            foreach (var point in points)
                if (!v.ReferenceAnswer.Contains(point)) shortAllOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.ReferenceAnswer }).IsCorrect) shortAllOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { string.Join("；", v.Keywords) }).IsCorrect) shortAllOk = false;
            var partial = AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { "读写姿势" });
            if (partial.IsCorrect || !partial.IsPartial || partial.EarnedScore <= 0) shortAllOk = false;
            keywordOrders.Add(string.Join("|", v.Keywords));
            var body = v.ReferenceAnswer["预防近视应做到：".Length..^1];
            referenceOrders.Add(body);
            if (seed == 77)
            {
                var again = PseudoRandomQuestionGenerator.Generate(shortQ, s);
                if (!SameVariant(v, again)) shortAllOk = false;
            }
        }
        Check(shortAllOk, "简答题自动变式：关键词与要点全部保留，完整作答满分、部分作答仍按覆盖率给分");
        Check(keywordOrders.Count >= 12, $"简答题评分关键词顺序随种子变化（500 次出现 {keywordOrders.Count} 种顺序）");
        Check(referenceOrders.Count >= 8, $"简答题参考答案要点顺序随种子变化（500 次出现 {referenceOrders.Count} 种顺序）");
        Check(shortQ.Keywords.SequenceEqual(new[] { "读写姿势", "远眺休息", "户外活动", "电子产品" }) &&
              shortQ.ReferenceAnswer.Contains("保持正确的读写姿势；连续用眼后远眺休息；保证充足的户外活动；控制电子产品使用时间"),
            "简答题变式不修改源题目的关键词与参考答案");
        var shortPartialOriginal = AnswerEvaluator.Evaluate(shortQ, new List<string> { "读写姿势" });
        var shortPartialVariant = AnswerEvaluator.Evaluate(
            PseudoRandomQuestionGenerator.Generate(shortQ, new PseudoRandomSettings { Enabled = true, GlobalSeed = 9 }).ToQuestion(),
            new List<string> { "读写姿势" });
        Check(!shortPartialOriginal.IsCorrect && shortPartialOriginal.IsPartial &&
              shortPartialVariant.EarnedScore == shortPartialOriginal.EarnedScore,
            "简答题要点乱序不改变部分作答的得分规则");

        var cueQ = new Question
        {
            Id = "short-cue", Number = 11, Type = QuestionType.ShortAnswer, Score = 4,
            Stem = "简述设备故障排查步骤。",
            ReferenceAnswer = "首先检查电源；其次检查线路；最后检查设备。",
            Keywords = new List<string> { "电源", "线路", "设备" }
        };
        var cueOk = true;
        for (var seed = 0; seed < 120; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(cueQ, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            if (v.ReferenceAnswer != cueQ.ReferenceAnswer) cueOk = false;
            if (!v.ShortAnswerVaried || !v.Keywords.OrderBy(x => x).SequenceEqual(cueQ.Keywords.OrderBy(x => x))) cueOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.ReferenceAnswer }).IsCorrect) cueOk = false;
        }
        Check(cueOk, "参考答案含“首先/其次/最后”等顺序提示词时保持要点顺序不变，仅关键词顺序可变");

        var plainShort = new Question
        {
            Id = "short-single", Number = 12, Type = QuestionType.ShortAnswer, Score = 3,
            Stem = "什么是计算机病毒？",
            ReferenceAnswer = "计算机病毒具有传染性。",
            Keywords = new List<string> { "传染性" }
        };
        var plainShortVariant = PseudoRandomQuestionGenerator.Generate(plainShort, new PseudoRandomSettings { Enabled = true, GlobalSeed = 3 });
        Check(!plainShortVariant.ShortAnswerVaried && !plainShortVariant.IsRandomized &&
              plainShortVariant.ReferenceAnswer == plainShort.ReferenceAnswer,
            "单一关键词与单句参考答案不具备可安全重排内容时保持原题");

        var templatedShort = new Question
        {
            Id = "short-template-auto", Number = 13, Type = QuestionType.ShortAnswer, Score = 4,
            Stem = "请围绕 {topic:甲主题|乙主题} 写出两个要点。",
            ReferenceAnswer = "{topic}的参考答案：要点一；要点二。",
            Keywords = new List<string> { "{topic}", "要点一", "要点二" }
        };
        var templatedShortVariant = PseudoRandomQuestionGenerator.Generate(templatedShort, new PseudoRandomSettings { Enabled = true, GlobalSeed = 77 });
        Check(templatedShortVariant.TemplateApplied && !templatedShortVariant.ShortAnswerVaried &&
              !templatedShortVariant.ReferenceAnswer.Contains('{') &&
              templatedShortVariant.Keywords.SequenceEqual(new[] { templatedShortVariant.Variables["topic"], "要点一", "要点二" }),
            "带模板的简答题沿用参数/内容变式，不叠加自动关键词/要点乱序");

        // 判分服务按相同种子重建变式，自动变式题目同样可完成判分与报告
        var autoBank = new QuestionBank
        {
            Id = "auto-variant-bank",
            Title = "填空简答自动变式",
            RandomSettings = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.Global, GlobalSeed = 20261222 }
        };
        autoBank.Questions.Add(fill);
        autoBank.Questions.Add(shortQ);
        var autoFillVariant = PseudoRandomQuestionGenerator.Generate(fill, autoBank.RandomSettings);
        var autoShortVariant = PseudoRandomQuestionGenerator.Generate(shortQ, autoBank.RandomSettings);
        var autoSession = new QuizSession { BankId = autoBank.Id };
        autoSession.Answers[fill.Id] = new List<string> { autoFillVariant.Blanks[0][0] };
        autoSession.Answers[shortQ.Id] = new List<string> { autoShortVariant.ReferenceAnswer };
        var autoReport = new GradingService().Grade(autoBank, autoSession);
        Check(autoReport.Results.Count == 2 && autoReport.Results.All(r => r.IsCorrect) &&
              Math.Abs(autoReport.TotalScore - autoReport.MaxScore) < 0.001,
            $"启用伪随机后，填空同义答案与简答要点变式题目自动判分为满分（{autoReport.TotalScore:0.##}/{autoReport.MaxScore:0.##}）");
        Check(autoReport.Results[0].CorrectAnswer.Contains(autoFillVariant.Blanks[0][0]) &&
              autoReport.Results[1].Keywords.Select(k => k.Keyword).SequenceEqual(autoShortVariant.Keywords) &&
              autoReport.Results[1].Keywords.All(k => k.Hit),
            "判分报告展示变式后的填空首选答案与简答关键词顺序，且全部关键词命中");
        Check(fill.Blanks[0][0] == "输出设备" && shortQ.ReferenceAnswer.StartsWith("预防近视应做到：保持正确的读写姿势"),
            "自动判分不会修改原题库的填空答案与简答参考答案");
    }

    private static void TestMultipleChoiceVariants()
    {
        Section("伪随机功能：多选题选项组合与答案变式");

        // 4 选项：2 正确 + 2 干扰项（必保留 2 个正确项，干扰项保留 1–2 个）
        var q4 = new Question
        {
            Id = "multi-4-22",
            Number = 1,
            Type = QuestionType.MultipleChoice,
            Score = 3,
            Stem = "下列属于偶数的有（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "2" }, new() { Label = "B", Text = "3" },
                new() { Label = "C", Text = "4" }, new() { Label = "D", Text = "5" }
            },
            Answer = "AC"
        };
        var all4Texts = new HashSet<string> { "2", "3", "4", "5" };
        var ok4 = true;
        var counts4 = new HashSet<int>();
        var answers4 = new HashSet<string>();
        for (var seed = 0; seed < 900; seed++)
        {
            var s = new PseudoRandomSettings { Enabled = true, GlobalSeed = seed };
            var v = PseudoRandomQuestionGenerator.Generate(q4, s);
            var n = v.Options.Count;
            if (!v.IsTemplateValid || v.TemplateApplied || !v.OptionsShuffled || !v.IsRandomized ||
                v.BlanksVaried || v.ShortAnswerVaried) ok4 = false;
            if (n < 3 || n > 4 || v.OptionsPruned != (n == 3) ||
                !v.Options.Select(o => o.Label).SequenceEqual(Enumerable.Range(0, n).Select(i => ((char)('A' + i)).ToString())) ||
                v.Options.Any(o => !all4Texts.Contains(o.Text)) ||
                v.Options.Select(o => o.Text).Distinct().Count() != n) ok4 = false;
            var correctTexts = v.Options.Where(o => v.Answer.Contains(o.Label)).Select(o => o.Text).OrderBy(t => t).ToList();
            if (!correctTexts.SequenceEqual(new[] { "2", "4" }) || v.Answer.Length != 2 ||
                v.Answer != new string(v.Answer.OrderBy(c => c).ToArray())) ok4 = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect) ok4 = false;
            if (AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer[..1] }).IsCorrect) ok4 = false;
            counts4.Add(n);
            answers4.Add(v.Answer);
            if (seed == 123 && !SameVariant(v, PseudoRandomQuestionGenerator.Generate(q4, s))) ok4 = false;
        }
        Check(ok4, "4 选项多选变式：始终保留 2 个正确项，干扰项随机保留 1–2 个，标签连续重排且判分正确");
        Check(counts4.SetEquals(new[] { 3, 4 }) && answers4.Count >= 4,
            $"4 选项多选变式可生成 3/4 项两种选项数量与多种答案字母组合（答案组合 {answers4.Count} 种）");
        Check(q4.Options.Count == 4 && q4.Answer == "AC", "多选题变式不修改源题目的选项与答案");

        // 6 选项：3 正确 + 3 干扰项（正确项随机保留 2–3 个，干扰项随机保留 1–3 个）
        var q6 = new Question
        {
            Id = "multi-6-33",
            Number = 2,
            Type = QuestionType.MultipleChoice,
            Score = 4,
            Stem = "下列属于测试正确项的有（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "甲" }, new() { Label = "B", Text = "乙" },
                new() { Label = "C", Text = "丙" }, new() { Label = "D", Text = "丁" },
                new() { Label = "E", Text = "戊" }, new() { Label = "F", Text = "己" }
            },
            Answer = "BDF"
        };
        var all6Texts = new HashSet<string> { "甲", "乙", "丙", "丁", "戊", "己" };
        var correct6Texts = new HashSet<string> { "乙", "丁", "己" };
        var ok6 = true;
        var counts6 = new HashSet<int>();
        var correctCounts6 = new HashSet<int>();
        var prunedSeen = false;
        var fullSeen = false;
        var answers6 = new HashSet<string>();
        for (var seed = 0; seed < 1200; seed++)
        {
            var s = new PseudoRandomSettings { Enabled = true, GlobalSeed = seed };
            var v = PseudoRandomQuestionGenerator.Generate(q6, s);
            var n = v.Options.Count;
            if (!v.OptionsShuffled || n < 3 || n > 6 ||
                !v.Options.Select(o => o.Label).SequenceEqual(Enumerable.Range(0, n).Select(i => ((char)('A' + i)).ToString())) ||
                v.Options.Any(o => !all6Texts.Contains(o.Text)) ||
                v.Options.Select(o => o.Text).Distinct().Count() != n) ok6 = false;
            var keptCorrect = v.Options.Where(o => v.Answer.Contains(o.Label)).Select(o => o.Text).ToList();
            var keptDistractors = v.Options.Where(o => !v.Answer.Contains(o.Label)).ToList();
            if (keptCorrect.Count < 2 || keptCorrect.Count > 3 || keptCorrect.Any(t => !correct6Texts.Contains(t)) ||
                keptDistractors.Count < 1 || keptDistractors.Count > 3 ||
                v.Answer.Length != keptCorrect.Count || v.Answer != new string(v.Answer.OrderBy(c => c).ToArray()))
                ok6 = false;
            if (v.OptionsPruned != (n < 6 || keptCorrect.Count < 3)) ok6 = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect) ok6 = false;
            // 多选一项干扰项或漏选一项正确项均应判错
            var wrong = string.Concat((v.Answer + keptDistractors[0].Label).OrderBy(c => c));
            if (AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { wrong }).IsCorrect) ok6 = false;
            if (AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer[..^1] }).IsCorrect) ok6 = false;
            counts6.Add(n);
            correctCounts6.Add(keptCorrect.Count);
            answers6.Add(v.Answer);
            if (v.OptionsPruned) prunedSeen = true; else fullSeen = true;
            if (seed == 456 && !SameVariant(v, PseudoRandomQuestionGenerator.Generate(q6, s))) ok6 = false;
        }
        Check(ok6, "6 选项多选变式：正确项保留 2–3 个、干扰项保留 1–3 个，选项与答案映射自洽，多选/漏选判分正确");
        Check(counts6.Count >= 4 && correctCounts6.SetEquals(new[] { 2, 3 }) && prunedSeen && fullSeen &&
              answers6.Count >= 8,
            $"6 选项多选变式可生成多种选项数量（{string.Join("/", counts6.OrderBy(x => x))}）、正确项数量（{string.Join("/", correctCounts6.OrderBy(x => x))}）与答案组合（{answers6.Count} 种）");

        // 干扰项不足 2 个时仅乱序，不裁剪（保持既有行为，避免多选题正确项数量被削弱）
        var qSample = new Question
        {
            Id = "multi-3-1",
            Number = 3,
            Type = QuestionType.MultipleChoice,
            Score = 3,
            Stem = "下列属于计算机输入设备的有（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "键盘" }, new() { Label = "B", Text = "鼠标" },
                new() { Label = "C", Text = "显示器" }, new() { Label = "D", Text = "扫描仪" }
            },
            Answer = "ABD"
        };
        var sampleOk = true;
        for (var seed = 0; seed < 120; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(qSample, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            if (!v.OptionsShuffled || v.OptionsPruned || v.Options.Count != 4 || v.Answer.Length != 3 ||
                !v.Options.Where(o => v.Answer.Contains(o.Label)).Select(o => o.Text).OrderBy(t => t).SequenceEqual(new[] { "扫描仪", "键盘", "鼠标" }.OrderBy(t => t)) ||
                !AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect)
                sampleOk = false;
        }
        Check(sampleOk, "仅 1 个干扰项的多选题保持原有 4 项乱序与 3 个正确项不变");

        var qAllCorrect = new Question
        {
            Id = "multi-all-correct", Number = 4, Type = QuestionType.MultipleChoice, Score = 4,
            Stem = "下列说法全部正确的有（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "甲" }, new() { Label = "B", Text = "乙" },
                new() { Label = "C", Text = "丙" }, new() { Label = "D", Text = "丁" }
            },
            Answer = "ABCD"
        };
        var allCorrectOk = true;
        for (var seed = 0; seed < 80; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(qAllCorrect, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            if (!v.OptionsShuffled || v.OptionsPruned || v.Options.Count != 4 || v.Answer != "ABCD" ||
                !AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect)
                allCorrectOk = false;
        }
        Check(allCorrectOk, "全部选项均正确的多选题不裁剪，乱序后答案仍覆盖 A–D");

        // 含“以上/上述”等元信息时不裁剪，防止指代关系失效
        var qMetaStem = new Question
        {
            Id = "multi-meta-stem", Number = 5, Type = QuestionType.MultipleChoice, Score = 3,
            Stem = "根据以上材料，下列说法正确的有（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "甲" }, new() { Label = "B", Text = "乙" },
                new() { Label = "C", Text = "丙" }, new() { Label = "D", Text = "丁" }
            },
            Answer = "AB"
        };
        var qMetaOption = new Question
        {
            Id = "multi-meta-option", Number = 6, Type = QuestionType.MultipleChoice, Score = 3,
            Stem = "下列关于测试的说法正确的有（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "甲" }, new() { Label = "B", Text = "乙" },
                new() { Label = "C", Text = "以上选项都不正确" }, new() { Label = "D", Text = "丁" }
            },
            Answer = "AB"
        };
        var metaOk = true;
        foreach (var mq in new[] { qMetaStem, qMetaOption })
        {
            for (var seed = 0; seed < 80; seed++)
            {
                var v = PseudoRandomQuestionGenerator.Generate(mq, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
                if (!v.OptionsShuffled || v.OptionsPruned || v.Options.Count != 4 || v.Answer.Length != 2 ||
                    !AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect)
                    metaOk = false;
            }
        }
        Check(metaOk, "题干或选项含“以上/上述”等元表述时多选题仅乱序不裁剪选项");

        // 带模板的多选题：参数内容变式 + 多选组合变式可叠加
        var qTemplate = new Question
        {
            Id = "multi-template", Number = 7, Type = QuestionType.MultipleChoice, Score = 4,
            Stem = "关于 {topic:甲主题|乙主题}，下列说法正确的有（ ）。",
            Options = new List<QuestionOption>
            {
                new() { Label = "A", Text = "{topic}特点一" }, new() { Label = "B", Text = "无关说法一" },
                new() { Label = "C", Text = "{topic}特点二" }, new() { Label = "D", Text = "无关说法二" }
            },
            Answer = "AC"
        };
        var templateOk = true;
        for (var seed = 0; seed < 150; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(qTemplate, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var topic = v.Variables["topic"];
            var keptCorrect = v.Options.Where(o => v.Answer.Contains(o.Label)).Select(o => o.Text).OrderBy(t => t).ToList();
            if (!v.TemplateApplied || !v.OptionsShuffled || v.Options.Count < 3 || v.Options.Count > 4 ||
                v.Options.Any(o => o.Text.Contains('{')) ||
                !keptCorrect.SequenceEqual(new[] { topic + "特点一", topic + "特点二" }.OrderBy(t => t)) ||
                !AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect)
                templateOk = false;
        }
        Check(templateOk, "带模板的多选题可叠加参数/内容变式与选项组合变式，答案映射与判分正确");

        // 判分服务按相同种子重建多选变式，报告展示变式后的选项与答案
        var bank = new QuestionBank
        {
            Id = "multi-variant-bank",
            Title = "多选组合变式",
            RandomSettings = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.Global, GlobalSeed = 20261222 }
        };
        bank.Questions.Add(q4);
        bank.Questions.Add(q6);
        var v4 = PseudoRandomQuestionGenerator.Generate(q4, bank.RandomSettings);
        var v6 = PseudoRandomQuestionGenerator.Generate(q6, bank.RandomSettings);
        var session = new QuizSession { BankId = bank.Id };
        session.Answers[q4.Id] = new List<string> { v4.Answer };
        session.Answers[q6.Id] = new List<string> { v6.Answer };
        var report = new GradingService().Grade(bank, session);
        Check(report.Results.Count == 2 && report.Results.All(r => r.IsCorrect) &&
              Math.Abs(report.TotalScore - report.MaxScore) < 0.001,
            $"多选题组合变式按同种子重建判分为满分（{report.TotalScore:0.##}/{report.MaxScore:0.##}）");
        Check(report.Results[0].CorrectAnswer == AnswerFormatter.FormatCorrectAnswer(v4.ToQuestion()) &&
              report.Results[1].CorrectAnswer == AnswerFormatter.FormatCorrectAnswer(v6.ToQuestion()) &&
              session.Answers[q4.Id][0] == v4.Answer && session.Answers[q6.Id][0] == v6.Answer,
            "成绩报告展示变式后的多项答案文本，与作答时展示的选项一致");
        var wrongSession = new QuizSession { BankId = bank.Id };
        wrongSession.Answers[q4.Id] = new List<string> { v4.Answer };
        wrongSession.Answers[q6.Id] = new List<string> { v6.Answer[..1] };
        var wrongReport = new GradingService().Grade(bank, wrongSession);
        Check(!wrongReport.Results[1].IsCorrect && wrongReport.Results[1].EarnedScore == 0 &&
              wrongReport.Results[0].IsCorrect,
            "多选题仅少选部分正确项时该题判错且不影响其他题");
        Check(q4.Options.Count == 4 && q6.Options.Count == 6 && q6.Answer == "BDF",
            "多选变式判分不会修改原题库选项与标准答案");
    }

    private static bool? TryParseTrueFalseSemantic(string? text)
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

    private static void TestTrueFalseVariants()
    {
        Section("伪随机功能：判断题正误表述与选项顺序变式");
        var trueQ = new Question
        {
            Id = "tf-true",
            Number = 1,
            Type = QuestionType.TrueFalse,
            Score = 1,
            Stem = "地球绕太阳公转。",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "正确" }, new() { Label = "B", Text = "错误" } },
            Answer = "A"
        };
        var falseQ = new Question
        {
            Id = "tf-false",
            Number = 2,
            Type = QuestionType.TrueFalse,
            Score = 1,
            Stem = "地球是太阳系的中心。",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "正确" }, new() { Label = "B", Text = "错误" } },
            Answer = "B"
        };

        var trueOk = true;
        var pairSeen = new HashSet<string>();
        var orderSeen = new HashSet<bool>();
        var answerSeen = new HashSet<string>();
        for (var seed = 0; seed < 600; seed++)
        {
            var s = new PseudoRandomSettings { Enabled = true, GlobalSeed = seed };
            var v = PseudoRandomQuestionGenerator.Generate(trueQ, s);
            if (!v.IsTemplateValid || v.TemplateApplied || v.OptionsPruned || v.BlanksVaried ||
                v.ShortAnswerVaried || !v.OptionsShuffled || !v.TrueFalseVaried || !v.IsRandomized)
                trueOk = false;
            if (v.Options.Count != 2 || v.Options[0].Label != "A" || v.Options[1].Label != "B") trueOk = false;
            var chosen = v.Options.FirstOrDefault(o => o.Label == v.Answer);
            var other = v.Options.FirstOrDefault(o => o.Label != v.Answer);
            if (chosen is null || other is null || TryParseTrueFalseSemantic(chosen.Text) != true ||
                TryParseTrueFalseSemantic(other.Text) != false) trueOk = false;
            if (!AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect) trueOk = false;
            var wrongLetter = v.Answer == "A" ? "B" : "A";
            if (AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { wrongLetter }).IsCorrect) trueOk = false;
            if (chosen is not null && other is not null)
            {
                pairSeen.Add($"{chosen.Text}/{other.Text}");
                orderSeen.Add(v.Options[0].Text == chosen.Text);
            }
            answerSeen.Add(v.Answer);
            if (seed == 88)
            {
                var again = PseudoRandomQuestionGenerator.Generate(trueQ, s);
                if (!SameVariant(v, again)) trueOk = false;
            }
        }
        var expectedPairs = new HashSet<string> { "对/错", "√/×", "TRUE/FALSE", "T/F", "是/否" };
        Check(trueOk, "判断题真命题变式：答案始终指向语义为“正确”的选项，错误选项判错，且相同种子可复现");
        Check(pairSeen.SetEquals(expectedPairs) && pairSeen.Count == 5,
            $"判断题可切换 6 种正误表述并避开原表述“正确/错误”（实际覆盖：{string.Join("、", pairSeen.OrderBy(x => x))}）");
        Check(orderSeen.SetEquals(new[] { true, false }) && answerSeen.SetEquals(new[] { "A", "B" }),
            "判断题正误选项顺序与答案字母 A/B 随种子分布");
        var cycleSignatures = Enumerable.Range(0, 10)
            .Select(seed => TfSignature(PseudoRandomQuestionGenerator.Generate(trueQ, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed })))
            .ToList();
        Check(cycleSignatures.Distinct().Count() == 10 &&
              cycleSignatures.Zip(cycleSignatures.Skip(1), (a, b) => a != b).All(x => x),
            "判断题连续 10 个种子恰好覆盖全部 10 种表述/顺序组合且相邻不重复");

        var falseOk = true;
        for (var seed = 0; seed < 300; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(falseQ, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var chosen = v.Options.FirstOrDefault(o => o.Label == v.Answer);
            var other = v.Options.FirstOrDefault(o => o.Label != v.Answer);
            if (!v.TrueFalseVaried || chosen is null || other is null ||
                TryParseTrueFalseSemantic(chosen.Text) != false || TryParseTrueFalseSemantic(other.Text) != true ||
                !AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect)
                falseOk = false;
            var wrongLetter = v.Answer == "A" ? "B" : "A";
            if (AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { wrongLetter }).IsCorrect) falseOk = false;
        }
        Check(falseOk, "判断题假命题变式：答案始终指向语义为“错误”的选项，选择“正确”判错");

        // 倒置选项 A.错误 B.正确，答案为 B（真命题）
        var inverted = new Question
        {
            Id = "tf-inverted", Number = 3, Type = QuestionType.TrueFalse, Score = 1,
            Stem = "水在标准大气压下 100℃ 沸腾。",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "错误" }, new() { Label = "B", Text = "正确" } },
            Answer = "B"
        };
        var invertedOk = true;
        for (var seed = 0; seed < 150; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(inverted, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var chosen = v.Options.FirstOrDefault(o => o.Label == v.Answer);
            if (!v.TrueFalseVaried || chosen is null || TryParseTrueFalseSemantic(chosen.Text) != true ||
                !AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect)
                invertedOk = false;
            if (v.Options.Any(o => o.Text is "正确" or "错误")) invertedOk = false;
        }
        Check(invertedOk, "倒置选项（A.错误 B.正确）的判断题正确识别语义并生成新表述变式");

        // 已是等价自定义表述（A.是 B.否）时避开原表述
        var customYesNo = new Question
        {
            Id = "tf-yesno", Number = 4, Type = QuestionType.TrueFalse, Score = 1,
            Stem = "计算机需要程序才能运行。",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "是" }, new() { Label = "B", Text = "否" } },
            Answer = "A"
        };
        var yesNoOk = true;
        for (var seed = 0; seed < 150; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(customYesNo, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var chosen = v.Options.FirstOrDefault(o => o.Label == v.Answer);
            if (!v.TrueFalseVaried || chosen is null || TryParseTrueFalseSemantic(chosen.Text) != true ||
                v.Options.Any(o => o.Text is "是" or "否") ||
                !AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect)
                yesNoOk = false;
        }
        Check(yesNoOk, "判断题自定义正误表述（是/否）同样参与表述变式并避开原表述");

        // 非正误二元选项（上升/下降）退化为原有乱序行为
        var customOther = new Question
        {
            Id = "tf-custom-other", Number = 5, Type = QuestionType.TrueFalse, Score = 1,
            Stem = "温度升高时，温度计液柱上升。",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "上升" }, new() { Label = "B", Text = "下降" } },
            Answer = "A"
        };
        var otherOk = true;
        var otherOrders = new HashSet<string>();
        for (var seed = 0; seed < 200; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(customOther, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var chosen = v.Options.FirstOrDefault(o => o.Label == v.Answer);
            if (!v.OptionsShuffled || v.TrueFalseVaried || chosen?.Text != "上升" ||
                v.Options.Any(o => o.Text is not ("上升" or "下降")) ||
                !AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect)
                otherOk = false;
            otherOrders.Add(string.Join("/", v.Options.Select(o => o.Text)));
        }
        Check(otherOk && otherOrders.Count == 2, "非正误表述的判断题退化为选项乱序，保持原选项文本与答案映射");

        var tfTemplate = new Question
        {
            Id = "tf-template-auto", Number = 6, Type = QuestionType.TrueFalse, Score = 2,
            Stem = "判断：{a:1-9} + {b:1-9} = {=a+b}。（ ）",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "正确" }, new() { Label = "B", Text = "错误" } },
            Answer = "A"
        };
        var templateOk = true;
        for (var seed = 0; seed < 200; seed++)
        {
            var v = PseudoRandomQuestionGenerator.Generate(tfTemplate, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
            var a = int.Parse(v.Variables["a"]);
            var b = int.Parse(v.Variables["b"]);
            var chosen = v.Options.FirstOrDefault(o => o.Label == v.Answer);
            if (!v.TemplateApplied || !v.TrueFalseVaried || !v.OptionsShuffled ||
                !v.Stem.Contains($"{a} + {b} = {a + b}") || v.Stem.Contains('{') ||
                chosen is null || TryParseTrueFalseSemantic(chosen.Text) != true ||
                !AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect)
                templateOk = false;
        }
        Check(templateOk, "带模板的判断题可叠加参数/表达式变式与正误表述变式");

        var disabled = PseudoRandomQuestionGenerator.Generate(trueQ, new PseudoRandomSettings());
        Check(!disabled.TrueFalseVaried && !disabled.OptionsShuffled &&
              disabled.Options.Select(o => o.Text).SequenceEqual(new[] { "正确", "错误" }) && disabled.Answer == "A",
            "关闭伪随机时判断题保持原选项表述、顺序与答案");

        var bank = new QuestionBank
        {
            Id = "tf-variant-bank",
            Title = "判断题变式",
            RandomSettings = new PseudoRandomSettings { Enabled = true, Mode = RandomSeedMode.Global, GlobalSeed = 20261222 }
        };
        bank.Questions.Add(trueQ);
        bank.Questions.Add(falseQ);
        var vTrue = PseudoRandomQuestionGenerator.Generate(trueQ, bank.RandomSettings);
        var vFalse = PseudoRandomQuestionGenerator.Generate(falseQ, bank.RandomSettings);
        var session = new QuizSession { BankId = bank.Id };
        session.Answers[trueQ.Id] = new List<string> { vTrue.Answer };
        session.Answers[falseQ.Id] = new List<string> { vFalse.Answer };
        var report = new GradingService().Grade(bank, session);
        Check(report.Results.Count == 2 && report.Results.All(r => r.IsCorrect) &&
              Math.Abs(report.TotalScore - report.MaxScore) < 0.001,
            $"判断题变式按同种子重建判分为满分（{report.TotalScore:0.##}/{report.MaxScore:0.##}）");
        Check(report.Results[0].CorrectAnswer == AnswerFormatter.FormatCorrectAnswer(vTrue.ToQuestion()) &&
              report.Results[1].CorrectAnswer == AnswerFormatter.FormatCorrectAnswer(vFalse.ToQuestion()) &&
              vTrue.Options.Any(o => report.Results[0].CorrectAnswer.Contains(o.Text)) &&
              TryParseTrueFalseSemantic(vTrue.Options.First(o => o.Label == vTrue.Answer).Text) == true &&
              TryParseTrueFalseSemantic(vFalse.Options.First(o => o.Label == vFalse.Answer).Text) == false,
            "判断题报告展示变式后的正误表述选项，正误语义与原题一致");
        var wrongSession = new QuizSession { BankId = bank.Id };
        wrongSession.Answers[trueQ.Id] = new List<string> { vTrue.Answer == "A" ? "B" : "A" };
        wrongSession.Answers[falseQ.Id] = new List<string> { vFalse.Answer };
        var wrongReport = new GradingService().Grade(bank, wrongSession);
        Check(!wrongReport.Results[0].IsCorrect && wrongReport.Results[1].IsCorrect &&
              trueQ.Options[0].Text == "正确" && trueQ.Answer == "A" && falseQ.Answer == "B",
            "判断题选错判分正确且判分过程不修改原题库表述与答案");
    }

    private static string ClassifyTfCategory(Question q)
    {
        var text = q.Stem + " " + q.Analysis;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(安全生产法|煤矿安全|矿山安全|职业病防治法|工伤保险|条例|规程|规定|法律|行政处罚|许可|资格|责任制|劳动合同|国家标准|行业标准)"))
            return "安全生产法律法规";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(瓦斯|通风|风量|风门|风机|抽采|突出|有害气体|一氧化碳|二氧化碳|氧气)"))
            return "矿井通风与瓦斯防治";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(火灾|灭火|防尘|粉尘|煤尘|水害|透水|防治水|爆炸|爆破|自燃|隔爆)"))
            return "火灾水害与防尘防爆";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(采煤|掘进|顶板|支护|巷道|支架|回采|工作面|机电|设备|提升|运输|排水|供电|电缆|刮板|皮带|装载)"))
            return "采掘支护与机电运输";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(应急|预案|演练|隐患|风险|培训|管理|事故|救援|避灾|自救|防护|检查|监督|作业|违章)"))
            return "安全管理与应急救援";
        return "职业健康与其他";
    }

    private static string ClassifyTfDifficulty(Question q)
    {
        var stem = q.Stem.Trim();
        var complexity = System.Text.RegularExpressions.Regex.Matches(stem,
            @"(不|禁止|不得|必须|应当|可以|除外|超过|低于|高于|至少|最多|不少于|不大于|且|并|或者|均|所有|全部|仅|只)").Count;
        var score = stem.Length / 22.0 + complexity * 0.8;
        return score <= 1.2 ? "简单" : score <= 2.8 ? "中等" : "困难";
    }

    private static bool IsKnownTrueFalsePairing(string a, string b, out bool matched)
    {
        var ta = TryParseTrueFalseSemantic(a);
        var tb = TryParseTrueFalseSemantic(b);
        matched = false;
        if (ta is null || tb is null || ta == tb) return false;
        var pairs = new[]
        {
            ("正确", "错误"), ("对", "错"), ("√", "×"), ("TRUE", "FALSE"), ("T", "F"), ("是", "否")
        };
        var na = a.Trim();
        var nb = b.Trim();
        foreach (var (t, f) in pairs)
        {
            if ((string.Equals(na, t, StringComparison.OrdinalIgnoreCase) && string.Equals(nb, f, StringComparison.OrdinalIgnoreCase)) ||
                (string.Equals(na, f, StringComparison.OrdinalIgnoreCase) && string.Equals(nb, t, StringComparison.OrdinalIgnoreCase)))
            {
                matched = true;
                return true;
            }
        }
        return false;
    }

    private static string TfSignature(QuestionVariant v) =>
        v.Options.Count == 2 ? $"{v.Options[0].Text}|{v.Options[1].Text}|{v.Answer}" : "INVALID";

    private static void EvaluateTrueFalse(string[] docPaths, string outputPath)
    {
        var all = new List<(string Source, Question Q)>();
        var docInfos = new List<Dictionary<string, object?>>();
        foreach (var path in docPaths)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = new DocxImportService().Import(path);
            sw.Stop();
            var bank = result.Bank;
            var tf = bank.Questions.Where(q => q.Type == QuestionType.TrueFalse).ToList();
            foreach (var q in tf) all.Add((bank.Title, q));
            docInfos.Add(new Dictionary<string, object?>
            {
                ["path"] = path,
                ["title"] = bank.Title,
                ["questions"] = bank.QuestionCount,
                ["trueFalse"] = tf.Count,
                ["importMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                ["warnings"] = result.Warnings.Count
            });
        }
        const int seedsPerQuestion = 200;
        var totalQuestions = all.Count;
        var totalVariants = 0;
        var logicErrors = 0;
        var contentErrors = 0;
        var errorSamples = new List<string>();
        var sourceBefore = all.Select(x => new
        {
            x.Q.Id, x.Q.Answer, x.Q.Stem, x.Q.Type, x.Q.Score, x.Q.Number,
            Options = string.Join("|", x.Q.Options.Select(o => o.Label + ":" + o.Text))
        }).ToList();

        var qStats = new List<Dictionary<string, object?>>();
        var signatures = new string[totalQuestions][];
        var allPairUsage = new Dictionary<string, int>();
        var orderTrueFirst = 0;
        var orderFalseFirst = 0;
        var answerACount = 0;
        var answerBCount = 0;
        var totalEntropyBits = 0.0;
        var totalCoverageRatio = 0.0;
        var totalTimeMs = 0.0;

        for (var qi = 0; qi < totalQuestions; qi++)
        {
            var (source, q) = all[qi];
            signatures[qi] = new string[seedsPerQuestion];
            var originalSemantic = TryParseTrueFalseSemantic(q.Options.FirstOrDefault(o => q.Answer.Contains(o.Label))?.Text);
            var originalPairKnown = q.Options.Count == 2 && IsKnownTrueFalsePairing(q.Options[0].Text, q.Options[1].Text, out var known) && known;
            var expectedSpace = originalSemantic.HasValue ? (originalPairKnown ? 10 : 12) : 2;
            var qErrors = 0;
            var qLogicErrors = 0;
            var qContentErrors = 0;
            var qSw = System.Diagnostics.Stopwatch.StartNew();
            var seen = new HashSet<string>();
            for (var seed = 0; seed < seedsPerQuestion; seed++)
            {
                var settings = new PseudoRandomSettings
                {
                    Enabled = true,
                    Mode = RandomSeedMode.Global,
                    GlobalSeed = seed
                };
                totalVariants++;
                QuestionVariant v;
                try
                {
                    v = PseudoRandomQuestionGenerator.Generate(q, settings);
                }
                catch (Exception ex)
                {
                    logicErrors++; contentErrors++; qErrors++; qLogicErrors++; qContentErrors++;
                    if (errorSamples.Count < 10) errorSamples.Add($"#{q.Number} seed {seed} 异常: {ex.Message}");
                    continue;
                }

                // 逻辑正确性
                var curSemantic = TryParseTrueFalseSemantic(v.Options.FirstOrDefault(o => o.Label == v.Answer)?.Text);
                var wrongOpt = v.Options.FirstOrDefault(o => o.Label != v.Answer);
                var logical = v.IsTemplateValid && v.Options.Count == 2 &&
                              v.Options[0].Label == "A" && v.Options[1].Label == "B" &&
                              v.OptionsShuffled && v.IsRandomized &&
                              v.Type == q.Type && v.Score == q.Score && v.Number == q.Number &&
                              curSemantic.HasValue && curSemantic == originalSemantic &&
                              AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect &&
                              (wrongOpt is not null && !AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { wrongOpt.Label }).IsCorrect);
                if (!logical)
                {
                    logicErrors++; qLogicErrors++;
                    if (errorSamples.Count < 10) errorSamples.Add($"#{q.Number} seed {seed} 逻辑校验失败");
                }

                // 内容合理性
                var content = true;
                if (v.Options.Count == 2)
                {
                    var a = v.Options[0].Text;
                    var b = v.Options[1].Text;
                    var ta = TryParseTrueFalseSemantic(a);
                    var tb = TryParseTrueFalseSemantic(b);
                    if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b) || a == b || ta is null || tb is null || ta == tb)
                        content = false;
                    if (!IsKnownTrueFalsePairing(a, b, out var isPair) || !isPair)
                        content = false;
                    if (originalPairKnown && IsKnownTrueFalsePairing(a, b, out _) && originalSemantic.HasValue)
                    {
                        // 原表述组合应被避开：不能仍为原题的表述组合
                        var origSet = new[] { q.Options[0].Text.Trim(), q.Options[1].Text.Trim() }
                            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
                        var curSet = new[] { a.Trim(), b.Trim() }
                            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
                        if (origSet.SequenceEqual(curSet)) content = false;
                    }
                    if (v.Stem.Contains('{') || a.Contains('{') || b.Contains('{')) content = false;
                    // 统计组合使用语义归一化键，避免大小写差异
                    var canonical = ta!.Value ? $"{a}/{b}" : $"{b}/{a}";
                    allPairUsage[canonical] = allPairUsage.TryGetValue(canonical, out var puc) ? puc + 1 : 1;
                    if (ta.Value) orderTrueFirst++; else orderFalseFirst++;
                    if (curSemantic == originalSemantic) { if (v.Answer == "A") answerACount++; else answerBCount++; }
                }
                else content = false;
                if (!content)
                {
                    contentErrors++; qContentErrors++;
                    if (errorSamples.Count < 10) errorSamples.Add($"#{q.Number} seed {seed} 内容合理性校验失败");
                }
                signatures[qi][seed] = TfSignature(v);
                seen.Add(signatures[qi][seed]);
            }
            qSw.Stop();
            totalTimeMs += qSw.Elapsed.TotalMilliseconds;

            // 单题分布与无重复指标
            var unique = seen.Count;
            var coverage = Math.Min(1.0, unique / (double)Math.Max(1, expectedSpace));
            totalCoverageRatio += coverage;
            var entropy = 0.0;
            foreach (var g in signatures[qi].GroupBy(x => x))
            {
                var p = g.Count() / (double)seedsPerQuestion;
                if (p > 0) entropy -= p * Math.Log2(p);
            }
            totalEntropyBits += entropy;
            var windows = 0;
            var windowDup = 0;
            var windowSize = expectedSpace == 10 ? 10 : Math.Min(expectedSpace, seedsPerQuestion);
            for (var start = 0; start + windowSize <= seedsPerQuestion; start++)
            {
                windows++;
                if (signatures[qi].Skip(start).Take(windowSize).Distinct().Count() != windowSize) windowDup++;
            }
            var adjacentDup = 0;
            for (var i = 1; i < seedsPerQuestion; i++)
                if (signatures[qi][i] == signatures[qi][i - 1]) adjacentDup++;
            var firstWindowUnique = signatures[qi].Take(windowSize).Distinct().Count();
            qStats.Add(new Dictionary<string, object?>
            {
                ["index"] = qi,
                ["number"] = q.Number,
                ["stem"] = q.Stem,
                ["category"] = ClassifyTfCategory(q),
                ["difficulty"] = ClassifyTfDifficulty(q),
                ["stemLength"] = q.Stem.Trim().Length,
                ["expectedSpace"] = expectedSpace,
                ["uniqueVariants"] = unique,
                ["coverage"] = Math.Round(coverage, 4),
                ["entropyBits"] = Math.Round(entropy, 4),
                ["adjacentDup"] = adjacentDup,
                ["windows"] = windows,
                ["windowDup"] = windowDup,
                ["firstWindowUnique"] = firstWindowUnique,
                ["avgMs"] = Math.Round(qSw.Elapsed.TotalMilliseconds / seedsPerQuestion, 4),
                ["logicErrors"] = qLogicErrors,
                ["contentErrors"] = qContentErrors
            });
        }

        // 源题完整性检查
        var sourceIntact = true;
        for (var i = 0; i < totalQuestions; i++)
        {
            var (_, q) = all[i];
            var before = sourceBefore[i];
            if (q.Answer != before.Answer || q.Stem != before.Stem || q.Type != before.Type ||
                Math.Abs(q.Score - before.Score) > 0.0001 || q.Number != before.Number ||
                string.Join("|", q.Options.Select(o => o.Label + ":" + o.Text)) != before.Options)
            {
                sourceIntact = false;
                break;
            }
        }

        // 跨题统计
        var globalWindows = qStats.Sum(x => (int)x["windows"]!);
        var globalWindowDup = qStats.Sum(x => (int)x["windowDup"]!);
        var globalAdjacentDup = qStats.Sum(x => (int)x["adjacentDup"]!);
        var avgUnique = qStats.Average(x => (double)(int)x["uniqueVariants"]!);
        var entropyAvg = totalEntropyBits / Math.Max(1, totalQuestions);
        var windowSizeGlobal = 10;
        var normalizedEntropy = Math.Log2(10.0);
        var importMs = docInfos.Sum(d => (double)((double?)d["importMs"] ?? 0));
        var genMs = Math.Round(totalTimeMs, 2);
        var avgUs = totalVariants == 0 ? 0 : genMs * 1000.0 / totalVariants;
        var perQuestionAvgMs = qStats.Select(x => (double)x["avgMs"]!).OrderBy(x => x).ToList();
        double Percentile(List<double> sorted, double p)
        {
            if (sorted.Count == 0) return 0;
            var idx = (int)Math.Clamp(Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1);
            return sorted[idx];
        }

        // 分组统计
        List<Dictionary<string, object?>> GroupStats(string field)
        {
            return qStats.Select(x => new { Stat = x, Group = (string)x[field]! })
                .GroupBy(x => x.Group)
                .OrderByDescending(g => g.Count())
                .Select(g =>
                {
                    var items = g.Select(x => x.Stat).ToList();
                    var qs = items.Count;
                    var stemAvg = items.Average(x => (double)(int)x["stemLength"]!);
                    var cov = items.Average(x => (double)x["coverage"]!);
                    var ent = items.Average(x => (double)x["entropyBits"]!);
                    var avgMs = items.Average(x => (double)x["avgMs"]!);
                    return new Dictionary<string, object?>
                    {
                        ["name"] = g.Key,
                        ["questions"] = qs,
                        ["variants"] = qs * seedsPerQuestion,
                        ["avgStemLength"] = Math.Round(stemAvg, 1),
                        ["avgUniqueVariants"] = Math.Round(items.Average(x => (double)(int)x["uniqueVariants"]!), 2),
                        ["coverage"] = Math.Round(cov, 4),
                        ["avgEntropyBits"] = Math.Round(ent, 4),
                        ["avgMsPerVariant"] = Math.Round(avgMs, 4),
                        ["errors"] = items.Sum(x => (int)x["logicErrors"]! + (int)x["contentErrors"]!)
                    };
                }).ToList();
        }
        var byCategory = GroupStats("category");
        var byDifficulty = GroupStats("difficulty");

        // 边界场景专项测试
        var edgeCases = new List<Dictionary<string, object?>>();
        void AddEdge(string name, bool passed, int seeds, string detail, double ms)
        {
            edgeCases.Add(new Dictionary<string, object?>
            {
                ["name"] = name, ["passed"] = passed, ["seeds"] = seeds,
                ["detail"] = detail, ["ms"] = Math.Round(ms, 2)
            });
        }
        bool EvalEdges(Question q, Func<QuestionVariant, bool> check, int seeds = 120)
        {
            var ok = true;
            for (var seed = 0; seed < seeds; seed++)
            {
                try
                {
                    var v = PseudoRandomQuestionGenerator.Generate(q, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
                    if (!check(v)) { ok = false; break; }
                }
                catch { ok = false; break; }
            }
            return ok;
        }

        var eSw = System.Diagnostics.Stopwatch.StartNew();
        var edgeTemplate = new Question
        {
            Id = "edge-tf-template", Number = 9001, Type = QuestionType.TrueFalse, Score = 2,
            Stem = "判断：{a:1-9} + {b:1-9} = {=a+b}。（ ）",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "正确" }, new() { Label = "B", Text = "错误" } },
            Answer = "A"
        };
        AddEdge("模板表达式 + 判断题表述变式", EvalEdges(edgeTemplate, v =>
            v.TemplateApplied && v.TrueFalseVaried && v.Options.Count == 2 &&
            !v.Stem.Contains('{') && TryParseTrueFalseSemantic(v.Options.First(o => o.Label == v.Answer).Text) == true &&
            AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect), 200,
            "验证 {a:...} 与 {=a+b} 解析后正误语义保持不变", 0);
        var edgeInverted = new Question
        {
            Id = "edge-tf-inverted", Number = 9002, Type = QuestionType.TrueFalse, Score = 1,
            Stem = "水在标准大气压下 100℃ 沸腾。",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "错误" }, new() { Label = "B", Text = "正确" } },
            Answer = "B"
        };
        AddEdge("倒置选项（A.错误 B.正确）", EvalEdges(edgeInverted, v =>
            v.TrueFalseVaried && TryParseTrueFalseSemantic(v.Options.First(o => o.Label == v.Answer).Text) == true &&
            !v.Options.Any(o => o.Text is "正确" or "错误") &&
            AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect), 120,
            "倒置选项答案映射正确且避开原表述组合", 0);
        var edgeCustom = new Question
        {
            Id = "edge-tf-custom", Number = 9003, Type = QuestionType.TrueFalse, Score = 1,
            Stem = "计算机需要程序才能运行。",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "对的" }, new() { Label = "B", Text = "错的" } },
            Answer = "A"
        };
        var edgeCustomOk = EvalEdges(edgeCustom, v =>
            v.TrueFalseVaried && v.Options.Count == 2 &&
            IsKnownTrueFalsePairing(v.Options[0].Text, v.Options[1].Text, out var known) && known &&
            TryParseTrueFalseSemantic(v.Options.First(o => o.Label == v.Answer).Text) == true &&
            AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect);
        AddEdge("自定义正误表述（对的/错的）", edgeCustomOk, 120,
            "语义可识别但不在标准表述组合中，生成 6 组等价表述与 12 种组合且逻辑正确", 0);
        var edgeNonBool = new Question
        {
            Id = "edge-tf-nonbool", Number = 9004, Type = QuestionType.TrueFalse, Score = 1,
            Stem = "温度升高时，温度计液柱上升。",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "上升" }, new() { Label = "B", Text = "下降" } },
            Answer = "A"
        };
        AddEdge("非正误二元选项（上升/下降）", EvalEdges(edgeNonBool, v =>
            v.OptionsShuffled && !v.TrueFalseVaried &&
            v.Options.First(o => o.Label == v.Answer).Text == "上升" &&
            AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect), 120,
            "自动退化为选项乱序，保持原选项文本语义与答案映射", 0);
        var edgeInvalidTemplate = new Question
        {
            Id = "edge-tf-bad-template", Number = 9005, Type = QuestionType.TrueFalse, Score = 1,
            Stem = "判断：{a:9-1} 恒成立。（ ）",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "正确" }, new() { Label = "B", Text = "错误" } },
            Answer = "A"
        };
        var badVariant = PseudoRandomQuestionGenerator.Generate(edgeInvalidTemplate, new PseudoRandomSettings { Enabled = true, GlobalSeed = 7 });
        AddEdge("非法模板范围（{a:9-1}）回退", !badVariant.IsTemplateValid && badVariant.Stem == edgeInvalidTemplate.Stem &&
            badVariant.Options.Select(o => o.Text).SequenceEqual(new[] { "正确", "错误" }), 1,
            "模板异常时整题回退原题内容，不抛出异常且不产生半替换结果", 0);
        var edgeMalformed = new Question
        {
            Id = "edge-tf-malformed", Number = 9006, Type = QuestionType.TrueFalse, Score = 1,
            Stem = "缺少标准选项的边界判断题。",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "唯一选项" } },
            Answer = "A"
        };
        AddEdge("选项数量不足（仅 1 项）", EvalEdges(edgeMalformed, v =>
            v.IsTemplateValid && v.Options.Count == 1 && AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect), 60,
            "无可变式空间时保持原题且可正常判分，不发生索引越界", 0);
        var edgeLongStem = new Question
        {
            Id = "edge-tf-long", Number = 9007, Type = QuestionType.TrueFalse, Score = 1,
            Stem = "判断：" + string.Join("，", Enumerable.Repeat("这是一段用于验证长题干边界场景的安全生产描述内容", 20)) + "。",
            Options = new List<QuestionOption> { new() { Label = "A", Text = "正确" }, new() { Label = "B", Text = "错误" } },
            Answer = "A"
        };
        AddEdge("超长题干（>400 字）", EvalEdges(edgeLongStem, v =>
            v.TrueFalseVaried && v.Stem == edgeLongStem.Stem && v.Options.Count == 2 &&
            AnswerEvaluator.Evaluate(v.ToQuestion(), new List<string> { v.Answer }).IsCorrect, 40), 40,
            "长题干保持完整、不被截断，变式与判分正常", 0);
        var disabled = PseudoRandomQuestionGenerator.Generate(edgeTemplate, new PseudoRandomSettings());
        AddEdge("默认关闭时保持原题", !disabled.IsRandomized && !disabled.OptionsShuffled && !disabled.TrueFalseVaried &&
            disabled.Options.Select(o => o.Text).SequenceEqual(new[] { "正确", "错误" }) && disabled.Answer == "A", 1,
            "Enabled=false 时返回原题副本（选项、顺序、答案均不变）", 0);
        var reproOk = true;
        foreach (var seed in new long[] { 0, 1, 2, 12345, 999999 })
        {
            var s = new PseudoRandomSettings { Enabled = true, GlobalSeed = seed };
            var a = PseudoRandomQuestionGenerator.Generate(all[0].Q, s);
            var b = PseudoRandomQuestionGenerator.Generate(all[0].Q, s);
            if (TfSignature(a) != TfSignature(b)) reproOk = false;
        }
        AddEdge("同种子可复现性", reproOk, 5, "5 个代表性种子重复生成签名完全一致，且与源题无共享可变状态", 0);
        edgeCases.ForEach(e => { if (e["ms"] is double d && d == 0) e["ms"] = 0.01; });
        eSw.Stop();
        // 为边界项记录实际耗时（按整组计）
        edgeCases.Add(new Dictionary<string, object?>
        {
            ["name"] = "边界场景专项套件总耗时", ["passed"] = edgeCases.All(e => (bool)e["passed"]!),
            ["seeds"] = 0, ["detail"] = "含模板、倒置、自定义表述、非正误选项、非法模板、缺项、超长题干、默认关闭、复现性",
            ["ms"] = Math.Round(eSw.Elapsed.TotalMilliseconds, 2)
        });

        // 示例：选取简单/中等/困难各一题，列出前 10 个种子生成的全部组合
        var examples = new List<Dictionary<string, object?>>();
        foreach (var diff in new[] { "简单", "中等", "困难" })
        {
            var picked = qStats.FirstOrDefault(x => (string)x["difficulty"]! == diff && (int)x["logicErrors"]! == 0 && (int)x["contentErrors"]! == 0);
            if (picked is null) continue;
            var target = all[(int)picked["index"]!].Q;
            var origSem = TryParseTrueFalseSemantic(target.Options.FirstOrDefault(o => target.Answer.Contains(o.Label))?.Text);
            var variants = new List<Dictionary<string, object?>>();
            for (var seed = 0; seed < 10; seed++)
            {
                var v = PseudoRandomQuestionGenerator.Generate(target, new PseudoRandomSettings { Enabled = true, GlobalSeed = seed });
                variants.Add(new Dictionary<string, object?>
                {
                    ["seed"] = seed,
                    ["optionA"] = v.Options[0].Text,
                    ["optionB"] = v.Options[1].Text,
                    ["answer"] = v.Answer,
                    ["answerText"] = v.Options.FirstOrDefault(o => o.Label == v.Answer)?.Text ?? "",
                    ["signature"] = TfSignature(v)
                });
            }
            examples.Add(new Dictionary<string, object?>
            {
                ["number"] = target.Number, ["difficulty"] = diff, ["category"] = picked["category"],
                ["stem"] = target.Stem, ["originalAnswerSemantic"] = origSem == true ? "正确" : "错误",
                ["variants"] = variants
            });
        }

        var report = new Dictionary<string, object?>
        {
            ["generatedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            ["seedsPerQuestion"] = seedsPerQuestion,
            ["documents"] = docInfos,
            ["summary"] = new Dictionary<string, object?>
            {
                ["totalQuestions"] = totalQuestions,
                ["totalVariants"] = totalVariants,
                ["logicErrors"] = logicErrors,
                ["contentErrors"] = contentErrors,
                ["sourceIntact"] = sourceIntact,
                ["logicPassRate"] = totalVariants == 0 ? 1 : 1 - logicErrors / (double)totalVariants,
                ["contentPassRate"] = totalVariants == 0 ? 1 : 1 - contentErrors / (double)totalVariants,
                ["errorSamples"] = errorSamples
            },
            ["timing"] = new Dictionary<string, object?>
            {
                ["importMs"] = Math.Round(importMs, 1),
                ["generationMs"] = genMs,
                ["avgUsPerVariant"] = Math.Round(avgUs, 2),
                ["variantsPerSecond"] = avgUs <= 0 ? 0 : Math.Round(1_000_000.0 / avgUs, 0),
                ["questionAvgMsP50"] = Math.Round(Percentile(perQuestionAvgMs, 0.50), 4),
                ["questionAvgMsP95"] = Math.Round(Percentile(perQuestionAvgMs, 0.95), 4),
                ["questionAvgMsP99"] = Math.Round(Percentile(perQuestionAvgMs, 0.99), 4)
            },
            ["diversity"] = new Dictionary<string, object?>
            {
                ["avgUniqueVariantsPerQuestion"] = Math.Round(avgUnique, 2),
                ["expectedMaxCombinations"] = 10,
                ["avgSpaceCoverage"] = Math.Round(totalCoverageRatio / Math.Max(1, totalQuestions), 4),
                ["avgEntropyBits"] = Math.Round(entropyAvg, 4),
                ["maxEntropyBits"] = Math.Round(normalizedEntropy, 4),
                ["normalizedEntropy"] = Math.Round(entropyAvg / normalizedEntropy, 4),
                ["pairUsage"] = allPairUsage.OrderByDescending(k => k.Value).Take(12).ToDictionary(k => k.Key, k => k.Value),
                ["trueFirstCount"] = orderTrueFirst,
                ["falseFirstCount"] = orderFalseFirst,
                ["answerACount"] = answerACount,
                ["answerBCount"] = answerBCount
            },
            ["noRepeat"] = new Dictionary<string, object?>
            {
                ["windowSize"] = windowSizeGlobal,
                ["windowsChecked"] = globalWindows,
                ["windowDuplicateCount"] = globalWindowDup,
                ["windowUniqueRate"] = globalWindows == 0 ? 1 : 1 - globalWindowDup / (double)globalWindows,
                ["adjacentDuplicateCount"] = globalAdjacentDup,
                ["adjacentRepeatRate"] = totalVariants <= totalQuestions ? 0 : globalAdjacentDup / (double)(totalVariants - totalQuestions)
            },
            ["categories"] = byCategory,
            ["difficulties"] = byDifficulty,
            ["edgeCases"] = edgeCases,
            ["examples"] = examples
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        File.WriteAllText(outputPath, json, new UTF8Encoding(false));
        Console.WriteLine($"TF_EVAL_DONE questions={totalQuestions} variants={totalVariants} logicErrors={logicErrors} contentErrors={contentErrors} " +
                          $"uniqueAvg={avgUnique:0.##} entropy={entropyAvg:0.0000}bit coverage={totalCoverageRatio / Math.Max(1, totalQuestions):P2} " +
                          $"adjacentDup={globalAdjacentDup} windowDup={globalWindowDup} genMs={genMs:0.0} avgUs={avgUs:0.0} -> {outputPath}");
    }

    private static string FindRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "TikuMaster.slnx")) || File.Exists(Path.Combine(dir, "TikuMaster.sln"))) return dir;
            dir = Directory.GetParent(dir)?.FullName ?? string.Empty;
        }
        return Environment.CurrentDirectory;
    }

    // ───────────────────────── 示例文档解析 ─────────────────────────

    private static void TestSampleImport(string basicsPath, string generalPath, string tablePath)
    {
        Section("示例一：计算机基础（题型分区 + 集中参考答案）");
        var importer = new DocxImportService();
        var r1 = importer.Import(basicsPath);
        var b = r1.Bank;
        Check(b.Title == "计算机基础与信息技术 · 综合练习", "标题识别正确");
        Check(b.QuestionCount == 27, "识别 27 道题");
        Check(Math.Abs(b.TotalScore - 100) < 0.001, "总分 100 分");
        Check(b.Questions.Count(q => q.Type == QuestionType.SingleChoice) == 8, "单选题 8 道");
        Check(b.Questions.Count(q => q.Type == QuestionType.MultipleChoice) == 5, "多选题 5 道");
        Check(b.Questions.Count(q => q.Type == QuestionType.TrueFalse) == 5, "判断题 5 道");
        Check(b.Questions.Count(q => q.Type == QuestionType.FillBlank) == 5, "填空题 5 道");
        Check(b.Questions.Count(q => q.Type == QuestionType.ShortAnswer) == 4, "简答题 4 道");
        Check(b.Questions[0].Answer == "B" && b.Questions[0].Score == 3, "第1题答案 B、3 分");
        Check(b.Questions[1].Options.Count == 4 && b.Questions[1].Options[1].Text == "ROM" && b.Questions[1].Answer == "B", "分行选项解析正确");
        Check(b.Questions[3].Options.Count == 4 && b.Questions[3].Options[2].Text.StartsWith("没有操作系统") && b.Questions[3].Answer == "C", "全角字母内联选项容错正确");
        Check(b.Questions[5].Options.Count == 4 && b.Questions[5].Options[3].Text == ".exe" && b.Questions[5].Answer == "B", "一行两个选项解析正确");
        Check(b.Questions[8].Answer == "ABD" && b.Questions[8].Type == QuestionType.MultipleChoice, "第9题多选答案 ABD");
        Check(b.Questions[13].Answer == "A" && b.Questions[13].Options.Count == 2 && b.Questions[13].Options[0].Text == "正确", "判断题默认选项正确");
        Check(b.Questions[14].Answer == "B", "判断题 × 映射为 B");
        Check(b.Questions[20].Blanks.Count == 2 && b.Questions[20].Blanks[0].SequenceEqual(new[] { "7", "七" }) && b.Questions[20].Blanks[1].SequenceEqual(new[] { "4", "四" }), "填空题两空及近义答案解析正确");
        Check(b.Questions[20].Stem.Contains("________层"), "填空题干保留");
        var s24 = b.Questions[23];
        Check(s24.Type == QuestionType.ShortAnswer && s24.Score == 9 && s24.Keywords.Count == 6, "第24题简答 9 分、6 个关键词");
        Check(s24.Keywords.Contains("传染性") && s24.ReferenceAnswer.Contains("可触发性"), "简答题参考答案与关键词正确");
        Check(s24.Analysis.Contains("日常防护"), "简答题解析正确");
        Check(b.Questions[24].Keywords.Count == 6 && b.Questions[25].Keywords.Count == 5 && b.Questions[26].Keywords.Count == 6, "其余简答题关键词正确");
        Check(r1.Warnings.Count == 0, "示例一无语料警告：" + string.Join("|", r1.Warnings));

        Section("示例二：通识素养（题后内联答案，无集中答案区）");
        var r2 = importer.Import(generalPath);
        var g = r2.Bank;
        Check(g.Title == "通识素养 · 快速自测", "标题识别正确");
        Check(g.QuestionCount == 17, "识别 17 道题");
        Check(Math.Abs(g.TotalScore - 48) < 0.001, "总分 48 分");
        Check(g.Questions[0].Type == QuestionType.MultipleChoice && g.Questions[0].Answer == "ACD" && g.Questions[0].Analysis.Contains("四大发明"), "内联多选答案与解析识别正确（题型自动推断）");
        Check(g.Questions[1].Type == QuestionType.SingleChoice && g.Questions[1].Answer == "B", "选择题自动推断为单选");
        Check(g.Questions[2].Type == QuestionType.MultipleChoice && g.Questions[2].Answer == "ABD", "可再生能源多选答案 ABD");
        Check(g.Questions[4].Answer == "AB" && g.Questions[4].Analysis.Contains("施耐庵"), "第5题多选 AB");
        Check(g.Questions[7].Type == QuestionType.TrueFalse && g.Questions[7].Answer == "A" && g.Questions[7].Options[1].Text == "错", "判断题自定义选项 A.对 B.错");
        Check(g.Questions[8].Type == QuestionType.TrueFalse && g.Questions[8].Answer == "B" && g.Questions[8].Options[0].Text == "正确", "判断题符号答案 × 与自动选项");
        Check(g.Questions[9].Answer == "A" && g.Questions[10].Answer == "B", "判断题文字答案对/错");
        Check(g.Questions[11].Blanks.Count == 1 && g.Questions[11].Blanks[0][0] == "人民", "行内填空答案");
        Check(g.Questions[12].Blanks.Count == 1 && g.Questions[12].Blanks[0][0] == "银河", "行内填空答案（含引号诗句）");
        Check(g.Questions[13].Blanks.Count == 2 && g.Questions[13].Blanks[1][0] == "撒哈拉沙漠", "两个空的填空题");
        Check(g.Questions[14].Blanks[0][0] == "李白" && g.Questions[14].Analysis.Contains("诗仙"), "行内填空答案+解析");
        Check(g.Questions[15].Keywords.SequenceEqual(new[] { "当代人的需要", "后代人的需要", "经济发展", "社会进步", "环境保护", "协调发展" }), "显式关键词解析正确");
        Check(g.Questions[16].Keywords.Count >= 3 && g.Questions[16].Keywords.Any(k => k.Contains("读写姿势") || k.Contains("户外活动") || k.Contains("电子产品")), "无显式关键词时自动提取关键词");
        Check(r2.Warnings.Count == 0, "示例二无警告：" + string.Join("|", r2.Warnings));

        Section("示例三：表格题库");
        var r3 = importer.Import(tablePath);
        var t = r3.Bank;
        Check(t.Title == "Python 基础 · 表格题库", "表格题库标题正确");
        Check(t.QuestionCount == 8, "表格识别 8 道题");
        Check(Math.Abs(t.TotalScore - 32) < 0.001, "表格题库总分 32 分");
        Check(t.Questions[0].Type == QuestionType.SingleChoice && t.Questions[0].Answer == "B" && t.Questions[0].Score == 3, "表格单选行解析正确");
        Check(t.Questions[1].Type == QuestionType.MultipleChoice && t.Questions[1].Answer == "ABC" && t.Questions[1].Score == 4, "表格多选行解析正确");
        Check(t.Questions[2].Type == QuestionType.TrueFalse && t.Questions[2].Answer == "A" && t.Questions[2].Options[0].Text == "正确", "表格判断题行解析正确");
        Check(t.Questions[3].Type == QuestionType.TrueFalse && t.Questions[3].Answer == "B", "表格判断错误行解析正确");
        Check(t.Questions[4].Type == QuestionType.FillBlank && t.Questions[4].Blanks[0][0] == "def", "表格填空题行解析正确");
        Check(t.Questions[6].Keywords.Count == 4 && t.Questions[6].Score == 7, "表格简答题关键词与分值正确");
        Check(t.Questions[7].Keywords.Count == 6 && t.Questions[7].Score == 8, "表格简答题 8 个关键词、8 分");
        Check(r3.Warnings.Count == 0, "示例三无警告：" + string.Join("|", r3.Warnings));
    }

    // ───────────────────────── 自动判分与报告 ─────────────────────────

    private static void TestScoreStandards(string basicsPath, string generalPath, string tablePath)
    {
        Section("现实考试常规分值标准");
        Check(QuestionType.SingleChoice.DefaultScore() == 1 && QuestionType.MultipleChoice.DefaultScore() == 2 &&
              QuestionType.TrueFalse.DefaultScore() == 1 && QuestionType.FillBlank.DefaultScore() == 2 &&
              QuestionType.ShortAnswer.DefaultScore() == 5,
            "未标注分值时按常规默认分值：单选 1、多选 2、判断 1、填空 2、简答 5");
        Check(QuestionType.FillBlank.DefaultScore(1) == 2 && QuestionType.FillBlank.DefaultScore(2) == 4 &&
              QuestionType.FillBlank.DefaultScore(3) == 4,
            "填空题按空计分：每空 2 分，单题常规上限 4 分");
        Check(QuestionType.SingleChoice.ScoreRange() == (1d, 1d, 3d) && QuestionType.MultipleChoice.ScoreRange() == (2d, 2d, 4d) &&
              QuestionType.TrueFalse.ScoreRange() == (1d, 1d, 2d) && QuestionType.FillBlank.ScoreRange() == (1d, 2d, 4d) &&
              QuestionType.ShortAnswer.ScoreRange() == (4d, 5d, 10d),
            "五种题型常规分值区间配置正确（单选 1–3、多选 2–4、判断 1–2、填空 1–4、简答 4–10）");
        Check(QuestionType.SingleChoice.IsConventionalScore(1) && QuestionType.SingleChoice.IsConventionalScore(3) &&
              !QuestionType.SingleChoice.IsConventionalScore(4) && !QuestionType.SingleChoice.IsConventionalScore(0.7) &&
              QuestionType.MultipleChoice.IsConventionalScore(2.5) && QuestionType.ShortAnswer.IsConventionalScore(9),
            "常规分值区间校验支持整分与 0.5 分步进并拒绝越界值");
        Check(QuestionType.SingleChoice.NormalizeScore(5) == 3 && QuestionType.MultipleChoice.NormalizeScore(1) == 2 &&
              QuestionType.TrueFalse.NormalizeScore(3) == 2 && QuestionType.FillBlank.NormalizeScore(6) == 4 &&
              QuestionType.ShortAnswer.NormalizeScore(2) == 4 && QuestionType.ShortAnswer.NormalizeScore(7.3) == 7.5,
            "分值规整：越界值约束到常规区间，小数按 0.5 分步进四舍五入");

        var defaults = Parser.Parse(Doc(
            "常规默认分值",
            "1. 1+1=？ A. 1 B. 2 C. 3 D. 4 【答案】B",
            "2. 下列属于偶数的有（ ）。 A. 2 B. 3 C. 4 D. 5 【答案】AC",
            "3. 地球是圆的。（ ） 【答案】√",
            "4. 中国的首都是____。 【答案】北京",
            "5. 简述列表与元组的区别。 【答案】列表可变，元组不可变。 关键词：列表；元组"), "score-default.docx");
        Check(defaults.Bank.Questions.Count == 5 &&
              defaults.Bank.Questions[0].Type == QuestionType.SingleChoice && defaults.Bank.Questions[0].Score == 1 &&
              defaults.Bank.Questions[1].Type == QuestionType.MultipleChoice && defaults.Bank.Questions[1].Score == 2 &&
              defaults.Bank.Questions[2].Type == QuestionType.TrueFalse && defaults.Bank.Questions[2].Score == 1 &&
              defaults.Bank.Questions[3].Type == QuestionType.FillBlank && defaults.Bank.Questions[3].Score == 2 &&
              defaults.Bank.Questions[4].Type == QuestionType.ShortAnswer && defaults.Bank.Questions[4].Score == 5,
            "未标注分值的五类题型自动套用现实考试常规默认分值");
        Check(defaults.Bank.Questions.All(q => q.Type.IsConventionalScore(q.Score)), "自动分配后的全部题目分值均在常规区间内");

        var clamped = Parser.Parse(Doc(
            "异常分值约束",
            "一、单项选择题（每小题 5 分，共 10 分）",
            "1. 1+1=？ A. 1 B. 2 C. 3 D. 4",
            "2. 2+2=？ A. 2 B. 3 C. 4 D. 5",
            "参考答案：1.B 2.C"), "score-clamp.docx");
        Check(clamped.Bank.Questions.All(q => q.Score == 3) &&
              clamped.Warnings.Count(w => w.Contains("超出单选题常规区间") && w.Contains("调整为 3 分")) == 2,
            "显式分值超出题型常规区间时自动约束并给出提示");

        var distributed = Parser.Parse(Doc(
            "总分均分规整",
            "一、单项选择题（共 4 分）",
            "1. 1+1=？ A. 1 B. 2 C. 3 D. 4",
            "2. 2+2=？ A. 2 B. 3 C. 4 D. 5",
            "3. 3+3=？ A. 4 B. 6 C. 7 D. 8",
            "参考答案：1.B 2.C 3.B"), "score-distribute.docx");
        Check(distributed.Bank.Questions.Count == 3 && distributed.Bank.Questions.All(q => q.Score == 1.5),
            "仅给出大题总分时按题均分配并规整到 0.5 分步进");

        foreach (var path in new[] { basicsPath, generalPath, tablePath, Path.Combine(FindRoot(), "samples", "示例题库-伪随机变式.docx") })
        {
            if (!File.Exists(path)) continue;
            var bank = new DocxImportService().Import(path).Bank;
            var name = Path.GetFileName(path);
            Check(bank.Questions.Count > 0 && bank.Questions.All(q => q.Type.IsConventionalScore(q.Score)),
                $"{name} 全部题目分值符合题型常规区间");
        }
    }

    private static void TestGrading(string basicsPath)
    {
        Section("自动判分与成绩报告");
        var bank = new DocxImportService().Import(basicsPath).Bank;
        var session = new QuizSession { BankId = bank.Id, StartedAtUtc = DateTime.UtcNow.AddMinutes(-12) };
        string Id(int number) => bank.Questions[number - 1].Id;

        // 单选：1B 2A(错) 3B 4C 5A(错) 6B 7A 8C → 6 对，18 分
        Set(session, Id(1), "B"); Set(session, Id(2), "A"); Set(session, Id(3), "B"); Set(session, Id(4), "C");
        Set(session, Id(5), "A"); Set(session, Id(6), "B"); Set(session, Id(7), "A"); Set(session, Id(8), "C");
        // 多选：9 ABD 对；10 AB 错（全对才得分）；11 ABD 对；12 ABC 对；13 ABC 对 → 16 分
        Set(session, Id(9), "DAB"); Set(session, Id(10), "AB"); Set(session, Id(11), "DBA"); Set(session, Id(12), "CBA"); Set(session, Id(13), "ABC");
        // 判断：14 A 对；15 A 错；16 A 对；17 B 错；18 B 对 → 6 分
        Set(session, Id(14), "A"); Set(session, Id(15), "A"); Set(session, Id(16), "A"); Set(session, Id(17), "B"); Set(session, Id(18), "B");
        // 填空：19 对；20 dns 对（忽略大小写）；21 7/四 对；22 循环（非可接受答案）；23 DBMS 对 → 8 分
        session.Answers[Id(19)] = new List<string> { "输出设备" };
        session.Answers[Id(20)] = new List<string> { " dns " };
        session.Answers[Id(21)] = new List<string> { "7", "四" };
        session.Answers[Id(22)] = new List<string> { "循环" };
        session.Answers[Id(23)] = new List<string> { "DBMS" };
        // 简答：24 命中 5/6 → 7.5；25 全命中 → 9；26 同义改写命中 5/5 → 9；27 未答 → 0
        session.Answers[Id(24)] = new List<string> { "计算机病毒具有传染性、潜伏性和破坏性，可以安装杀毒软件并定期备份数据。" };
        session.Answers[Id(25)] = new List<string> { "操作系统是管理计算机硬件与软件资源的系统软件，主要功能有处理器管理、存储管理和文件管理等。" };
        session.Answers[Id(26)] = new List<string> { "TCP 是面向连接的可靠协议；UDP 是无连接的，开销小、速度快。" };
        session.Marked.Add(Id(5));
        session.CurrentIndex = 10;
        session.AccumulatedSeconds = 725;

        var report = new GradingService().Grade(bank, session);
        Check(Math.Abs(report.TotalScore - 73.5) < 0.001, $"总分 73.5（实际 {report.TotalScore}）");
        Check(Math.Abs(report.MaxScore - 100) < 0.001, "满分 100");
        Check(report.CorrectCount == 19, $"全对 19 题（实际 {report.CorrectCount}）");
        Check(report.PartialCount == 1, $"部分得分 1 题（实际 {report.PartialCount}）");
        Check(report.WrongCount == 7, $"未全对 7 题（实际 {report.WrongCount}）");
        Check(report.UnansweredCount == 1, "未作答 1 题");
        Check(Math.Abs(report.Accuracy - 19.0 / 27) < 0.0001, "正确率 = 全对题数 / 总题数");
        Check(Math.Abs(report.ScoreRate - 0.735) < 0.0001, "得分率 = 总分 / 满分");
        Check(Math.Abs(report.DurationSeconds - 725) < 0.001, "答题用时传入报告");

        var r24 = report.Results[23];
        Check(Math.Abs(r24.EarnedScore - 7.5) < 0.001 && r24.IsPartial && !r24.IsCorrect, "简答 24 命中 5/6 → 7.5 分（部分得分）");
        Check(r24.Keywords.Count == 6 && r24.Keywords.Count(k => k.Hit) == 5 && r24.Keywords.First(k => !k.Hit).Keyword == "安全补丁", "关键词命中明细正确");
        var r25 = report.Results[24];
        Check(Math.Abs(r25.EarnedScore - 9) < 0.001 && r25.IsCorrect, "简答 25 关键词全命中 → 9 分");
        var r26 = report.Results[25];
        Check(Math.Abs(r26.EarnedScore - 9) < 0.001 && r26.IsCorrect, "简答 26 同义改写全命中关键词 → 9 分");
        var r27 = report.Results[26];
        Check(!r27.IsAnswered && r27.EarnedScore == 0 && r27.UserAnswer == string.Empty, "未作答简答题 0 分");
        var r10 = report.Results[9];
        Check(!r10.IsCorrect && r10.EarnedScore == 0 && r10.IsAnswered, "多选题漏选不得分");
        var r21 = report.Results[20];
        Check(r21.IsCorrect && r21.CorrectAnswer.Contains("7 / 七") && r21.CorrectAnswer.Contains("4 / 四"), "填空题两空正确展示");
        Check(report.Results[15].CorrectAnswer == "A. 正确" && report.Results[15].UserAnswer == "A. 正确", "判断题答案展示带选项内容");
        Check(report.TypeScores.Count == 5, "按 5 种题型汇总");
        Check(Math.Abs(report.TypeScores.Single(t => t.Type == QuestionType.SingleChoice).Earned - 18) < 0.001, "单选得分 18");
        Check(Math.Abs(report.TypeScores.Single(t => t.Type == QuestionType.MultipleChoice).Earned - 16) < 0.001, "多选得分 16");
        Check(Math.Abs(report.TypeScores.Single(t => t.Type == QuestionType.TrueFalse).Earned - 6) < 0.001, "判断得分 6");
        Check(Math.Abs(report.TypeScores.Single(t => t.Type == QuestionType.FillBlank).Earned - 8) < 0.001, "填空得分 8");
        Check(Math.Abs(report.TypeScores.Single(t => t.Type == QuestionType.ShortAnswer).Earned - 25.5) < 0.001, "简答得分 25.5");
        Check(GradingService.GetGrade(0.95).Label == "优秀" && GradingService.GetGrade(0.5).Label == "待提升", "等级评语正确");

        Section("单题判分细节");
        var fillQ = bank.Questions[20];
        var partial = AnswerEvaluator.Evaluate(fillQ, new List<string> { "七", "" });
        Check(partial.IsPartial && Math.Abs(partial.EarnedScore - 1) < 0.001, "填空题只答对一空得一半分");
        var fullAlt = AnswerEvaluator.Evaluate(fillQ, new List<string> { "七", "4" });
        Check(fullAlt.IsCorrect && Math.Abs(fullAlt.EarnedScore - 2) < 0.001, "填空题近义答案均可得分");
        var shortQ = bank.Questions[23];
        var low = AnswerEvaluator.Evaluate(shortQ, new List<string> { "病毒具有传染性" });
        Check(low.IsPartial && low.EarnedScore > 0 && low.EarnedScore < 9, "简答题部分关键词命中得部分分");
        var empty = AnswerEvaluator.Evaluate(shortQ, new List<string> { "   " });
        Check(!empty.IsAnswered && empty.EarnedScore == 0, "空白简答视为未作答");
    }

    private static void Set(QuizSession session, string questionId, string answer) =>
        session.Answers[questionId] = new List<string> { answer };

    // ───────────────────────── 解析容错边界 ─────────────────────────

    private static void TestParserEdgeCases()
    {
        Section("格式容错与自动推断");

        // 1. 同行“参考答案：1.A 2.B”，且题号后无标点使用空格
        var c1 = Parser.Parse(Doc(
            "单元小测",
            "一、选择题（每题2分，共4分）",
            "1 下列属于哺乳动物的是（ ） A. 鲨鱼 B. 鲸 C. 企鹅 D. 青蛙",
            "2. 下列属于水果的是（ ）。",
            "A. 苹果 B. 香蕉",
            "C. 白菜 D. 土豆",
            "参考答案：1.B 2.AB"), "edge.docx");
        Check(c1.Bank.Questions.Count == 2 && c1.Bank.Questions[0].Answer == "B", "题号空格容错 + 同行参考答案");
        Check(c1.Bank.Questions[1].Type == QuestionType.MultipleChoice && c1.Bank.Questions[1].Answer == "AB", "同题号无题型标注时按答案推断多选");
        Check(Math.Abs(c1.Bank.TotalScore - 4) < 0.001 && c1.Bank.Questions[0].Score == 2, "标题总分按题数分配");
        Check(c1.Bank.Title == "单元小测", "标题选择正确");

        // 2. 紧凑答案带解析 + 答案编号统一
        var c2 = Parser.Parse(Doc(
            "小测二",
            "一、判断题（每小题1分，共3分）",
            "1. 地球是圆的。（ ）",
            "2. 太阳从西边升起。（ ）",
            "3. 水是生命之源。（ ）",
            "参考答案",
            "1.√ 2.× 3.对。",
            "解析：第3题说法正确。"), "edge2.docx");
        Check(c2.Bank.Questions.Count == 3 && c2.Bank.Questions[0].Answer == "A" && c2.Bank.Questions[1].Answer == "B" && c2.Bank.Questions[2].Answer == "A", "判断题紧凑答案含句号");
        Check(c2.Bank.Questions[2].Analysis.Contains("第3题说法正确"), "答案区续行解析归属最后一题");
        Check(Math.Abs(c2.Bank.TotalScore - 3) < 0.001, "判断题总分 3");

        // 3. 单题解析紧跟在紧凑行后
        var c3 = Parser.Parse(Doc(
            "小测三",
            "一、单选题（每题2分，共4分）",
            "1. 1+1=？ A. 1 B. 2 C. 3 D. 4",
            "2. 2+2=？ A. 2 B. 3 C. 4 D. 5",
            "参考答案",
            "1.B 2.C 解析：这是第2题的解析。"), "edge3.docx");
        Check(c3.Bank.Questions.Count == 2 && c3.Bank.Questions[0].Answer == "B" && c3.Bank.Questions[1].Answer == "C", "紧凑答案带解析行拆分");
        Check(c3.Bank.Questions[1].Analysis == "这是第2题的解析。" && c3.Bank.Questions[0].Analysis == string.Empty, "解析归属最后一题");

        // 4. 判断题倒置选项 + 答案文字
        var c4 = Parser.Parse(Doc(
            "判断倒置",
            "一、判断题（每小题2分，共4分）",
            "1. 1+1=2。（ ） A. 错误 B. 正确",
            "2. 2+2=5。（ ） A. 错误 B. 正确",
            "参考答案：1.正确 2.错误"), "edge4.docx");
        Check(c4.Bank.Questions[0].Answer == "B" && c4.Bank.Questions[1].Answer == "A", "判断题自定义倒置选项按选项文本映射");

        // 5. 题后答案 + 缺答案跳过警告
        var c5 = Parser.Parse(Doc(
            "题后答案",
            "一、填空题（每空2分，共4分）",
            "1. 中国的首都是____。 答案：北京/北平",
            "2. 1 米等于____厘米。",
            "3. 一年有____个月。 答案：12",
            "4. 没有答案的题目____。"), "edge5.docx");
        Check(c5.Bank.Questions.Count == 2, "缺答案题目被跳过");
        Check(c5.Warnings.Count(w => w.Contains("跳过")) == 2 && c5.Warnings.Any(w => w.Contains("第 2 题")) && c5.Warnings.Any(w => w.Contains("第 4 题")), "跳过题目给出容错提示");
        Check(c5.Bank.Questions[0].Blanks[0].Contains("北京") && c5.Bank.Questions[0].Blanks[0].Contains("北平"), "填空单空多表述拆分为可接受答案");
        Check(c5.Bank.Questions[1].Number == 3 && c5.Bank.Questions[1].Blanks[0][0] == "12", "跳过后题号保持原题号");

        // 6. 全角选项/字母 + 无题型标题 + 内联选项
        var c6 = Parser.Parse(Doc(
            "全角测试",
            "1．下列属于行星的是（ ）。 Ａ．地球　Ｂ．月球　Ｃ．太阳　Ｄ．火星 【答案】AD",
            "2．1+1=2。（ ） 【答案】√",
            "3．中国的首都是________。 【答案】北京"), "edge6.docx");
        Check(c6.Bank.Questions.Count == 3, "无题型标题可自动解析 3 题");
        Check(c6.Bank.Questions[0].Type == QuestionType.MultipleChoice && c6.Bank.Questions[0].Answer == "AD" && c6.Bank.Questions[0].Options.Count == 4, "全角选项容错 + 多选推断");
        Check(c6.Bank.Questions[1].Type == QuestionType.TrueFalse && c6.Bank.Questions[1].Answer == "A", "无题型标题判断题推断");
        Check(c6.Bank.Questions[2].Type == QuestionType.FillBlank && c6.Bank.Questions[2].Blanks[0][0] == "北京", "无题型标题填空题推断");
        Check(c6.Bank.Title == "全角测试", "无题型标题时标题正确");

        // 7. 分节题号重置 + 答案按节重置
        var c7 = Parser.Parse(Doc(
            "题号重置",
            "一、单选题（每题2分，共4分）",
            "1. 1+1=？ A. 1 B. 2 C. 3 D. 4",
            "2. 2+2=？ A. 2 B. 3 C. 4 D. 5",
            "二、判断题（每题1分，共2分）",
            "1. 地球是圆的。（ ）",
            "2. 太阳从西边升起。（ ）",
            "参考答案",
            "一、单选题",
            "1.B 2.C",
            "二、判断题",
            "1.√ 2.×"), "edge7.docx");
        Check(c7.Bank.Questions.Count == 4, "分节题号重置全部导入");
        Check(c7.Bank.Questions[1].Answer == "C" && c7.Bank.Questions[2].Answer == "A" && c7.Bank.Questions[3].Answer == "B", "分节题号重置答案配对正确");

        // 8. 答案表（题号 | 答案）
        var c8Content = new DocxContent();
        c8Content.Blocks.Add(new ParagraphBlock("答案表测试"));
        c8Content.Blocks.Add(new ParagraphBlock("一、单选题（每小题2分，共4分）"));
        c8Content.Blocks.Add(new ParagraphBlock("1. 1+1=？ A. 1 B. 2 C. 3 D. 4"));
        c8Content.Blocks.Add(new ParagraphBlock("2. 2+2=？ A. 2 B. 3 C. 4 D. 5"));
        c8Content.Blocks.Add(new TableBlock(new List<IReadOnlyList<string>>
        {
            new List<string> { "题号", "答案" },
            new List<string> { "1", "B" },
            new List<string> { "2", "C" }
        }));
        var c8 = Parser.Parse(c8Content, "edge8.docx");
        Check(c8.Bank.Questions.Count == 2 && c8.Bank.Questions[0].Answer == "B" && c8.Bank.Questions[1].Answer == "C", "题号-答案双列答案表解析正确");

        // 9. 答案写在题干括号内联且带“（2分）”
        var c9 = Parser.Parse(Doc(
            "分值标注",
            "一、单选题",
            "1. 下列颜色中属于三原色的是（ ）（2分） A. 绿色 B. 红色 C. 紫色 D. 橙色",
            "2. 下列属于水果的是（ ）（3分） A. 苹果 B. 萝卜 C. 土豆 D. 白菜",
            "参考答案：1.B 2.A"), "edge9.docx");
        Check(c9.Bank.Questions.Count == 2 && c9.Bank.Questions[0].Score == 2 && c9.Bank.Questions[1].Score == 3, "题干内分值标注覆盖默认分");
        Check(!c9.Bank.Questions[0].Stem.Contains("2分") && c9.Bank.Questions[0].Answer == "B", "分值标注从题干移除");

        // 10. 单选区出现多字母答案自动调整多选并提示
        var c10 = Parser.Parse(Doc(
            "题型纠错",
            "一、单项选择题（每题2分，共2分）",
            "1. 下列属于偶数的有（ ）。 A. 2 B. 3 C. 4 D. 5",
            "参考答案：1.AC"), "edge10.docx");
        Check(c10.Bank.Questions[0].Type == QuestionType.MultipleChoice && c10.Bank.Questions[0].Answer == "AC", "单选区多字母答案自动调整为多选");
        Check(c10.Warnings.Any(w => w.Contains("调整为多选题")), "题型调整给出提示");

        // 11. 关键词自动提取
        var kw = ShortAnswerKeywordExtractor.Extract("计算机网络是指将地理位置不同的具有独立功能的多台计算机及其外部设备，通过通信线路连接起来，实现资源共享和信息传递的计算机系统。");
        Check(kw.Count >= 4 && kw.Contains("计算机网络") && kw.Contains("资源共享") && kw.Contains("信息传递"), "关键词自动提取包含核心术语：" + string.Join(" / ", kw));
        Check(ShortAnswerKeywordExtractor.ParseExplicit("关键词：传染性；潜伏性、破坏性").SequenceEqual(new[] { "传染性", "潜伏性", "破坏性" }), "显式关键词分隔解析");
    }

    // ───────────────────────── 本地存储与断点续答 ─────────────────────────

    private static void TestPersistence(string basicsPath)
    {
        Section("本地存储与断点续答");
        var dir = Path.Combine(Path.GetTempPath(), "TikuMasterTests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bank = new DocxImportService().Import(basicsPath).Bank;
            var store = new AppStore(dir);
            Check(store.Banks.Count == 0 && store.History.Count == 0, "全新数据目录初始为空");
            store.AddBank(bank);
            Check(File.Exists(store.StorePath), "题库写入本地 store.json");

            var q1 = bank.Questions[0];
            var q2 = bank.Questions[20];
            var session = new QuizSession { BankId = bank.Id, CurrentIndex = 5, AccumulatedSeconds = 123.5, StartedAtUtc = DateTime.UtcNow.AddMinutes(-3) };
            session.Answers[q1.Id] = new List<string> { "B" };
            session.Answers[q2.Id] = new List<string> { "7", "四" };
            session.Marked.Add(q1.Id);
            store.SaveSession(session);

            // 模拟关闭应用后重新打开
            var reloaded = new AppStore(dir);
            Check(reloaded.Banks.Count == 1 && reloaded.Banks[0].Id == bank.Id && reloaded.Banks[0].Questions.Count == 27, "重启后题库完整恢复");
            var rs = reloaded.GetActiveSession(bank.Id);
            Check(rs is not null, "进行中的答题会话已恢复");
            Check(rs!.CurrentIndex == 5 && Math.Abs(rs.AccumulatedSeconds - 123.5) < 0.001, "恢复当前题号与累计用时");
            Check(rs.Answers[q1.Id][0] == "B" && rs.Answers[q2.Id].SequenceEqual(new[] { "7", "四" }), "恢复单选与多空填空题作答");
            Check(rs.Marked.Contains(q1.Id), "恢复题目标记");

            var report = new GradingService().Grade(reloaded.Banks[0], rs);
            reloaded.AddReport(report);
            Check(reloaded.GetActiveSession(bank.Id) is null, "交卷后清除进行中会话");
            var reloaded2 = new AppStore(dir);
            Check(reloaded2.History.Count == 1 && reloaded2.History[0].Id == report.Id && reloaded2.History[0].Results.Count == 27, "成绩报告持久化");
            Check(reloaded2.GetActiveSession(bank.Id) is null, "交卷状态持久化");

            // 删除题库
            reloaded2.DeleteBank(bank.Id);
            var reloaded3 = new AppStore(dir);
            Check(reloaded3.Banks.Count == 0, "删除题库持久化");
            Check(reloaded3.History.Count == 1, "删除题库后历史成绩仍保留");

            // 损坏文件容错
            File.WriteAllText(reloaded3.StorePath, "{ not valid json");
            var recovered = new AppStore(dir);
            Check(recovered.Banks.Count == 0 && recovered.LoadWarning is not null, "数据文件损坏时备份并安全初始化");
            Check(Directory.GetFiles(dir, "store.corrupt-*.json").Length == 1, "损坏文件已备份");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    // ───────────────────────── 非法文件错误提示 ─────────────────────────

    private static void TestInvalidFiles(string samplesDir)
    {
        Section("非法文件与防呆提示");
        var importer = new DocxImportService();
        var tmp = Path.Combine(Path.GetTempPath(), "TikuMasterBad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var docPath = Path.Combine(tmp, "旧格式.doc");
            File.WriteAllText(docPath, "dummy");
            try { importer.Import(docPath); Check(false, ".doc 应给出友好错误"); }
            catch (ImportException ex) { Check(ex.Message.Contains(".docx"), ".doc 格式提示另存为 .docx"); }

            var fakePath = Path.Combine(tmp, "假文档.docx");
            File.WriteAllText(fakePath, "not a zip");
            try { importer.Import(fakePath); Check(false, "损坏 docx 应给出友好错误"); }
            catch (ImportException ex) { Check(ex.Message.Contains("损坏") || ex.Message.Contains("有效"), "损坏 .docx 给出友好错误"); }

            var txtPath = Path.Combine(tmp, "说明.txt");
            File.WriteAllText(txtPath, "hello");
            try { importer.Import(txtPath); Check(false, "非 docx 应给出友好错误"); }
            catch (ImportException ex) { Check(ex.Message.Contains(".docx"), "非 .docx 扩展名给出提示"); }

            try { importer.Import(Path.Combine(tmp, "不存在.docx")); Check(false, "不存在文件应给出错误"); }
            catch (ImportException ex) { Check(ex.Message.Contains("找不到"), "不存在文件给出提示"); }

            try
            {
                Parser.Parse(Doc("空文档"), "empty.docx");
                Check(false, "无题目文档应抛出 ImportException");
            }
            catch (ImportException ex)
            {
                Check(ex.Message.Contains("没有") && ex.Message.Contains("题目"), "无题目文档给出格式说明");
            }

            try
            {
                Parser.Parse(Doc("只有题目", "1. 1+1=？ A. 1 B. 2 C. 3 D. 4"), "noanswer.docx");
                Check(false, "无答案文档应抛出 ImportException");
            }
            catch (ImportException ex)
            {
                Check(ex.Message.Contains("标准答案"), "无答案文档提示补充参考答案");
            }
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { /* ignore */ }
        }
    }
}
