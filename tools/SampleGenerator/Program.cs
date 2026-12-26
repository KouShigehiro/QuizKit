using System.IO.Compression;
using System.Security;
using System.Text;
using TikuMaster.Core.Import;
using TikuMaster.Core.Models;

namespace TikuMaster.SampleGenerator;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        // 压力测试文档生成模式：dotnet run --project tools\SampleGenerator -- --stress <输出路径> [题目数量]
        if (args.Length >= 2 && args[0] == "--stress")
        {
            var count = args.Length >= 3 && int.TryParse(args[2], out var parsed) && parsed > 0 ? parsed : 2500;
            BuildStress(args[1], count);
            Console.WriteLine($"✔ 已生成压力测试文档（{count} 题）：{args[1]}");

            // 立即解析自检：确认大型文档可被正确识别、拆分，并输出耗时供性能评估
            var stressWatch = System.Diagnostics.Stopwatch.StartNew();
            var stressResult = new DocxImportService().Import(args[1]);
            stressWatch.Stop();
            var stressBatches = TikuMaster.Core.Selection.QuestionBatchSplitter.Split(stressResult.Bank.Questions);
            Console.WriteLine($"✔ 解析自检：{stressResult.Bank.QuestionCount} 题，满分 {stressResult.Bank.TotalScore:0.##}，耗时 {stressWatch.ElapsedMilliseconds} ms，警告 {stressResult.Warnings.Count} 条");
            Console.WriteLine($"✔ 题组拆分：{stressBatches.Count} 个题组，最大组 {stressBatches.Max(b => b.Count)} 题");
            foreach (var w in stressResult.Warnings.Take(5)) Console.WriteLine("  ⚠ " + w);
            return 0;
        }

        // 多样化选项示例：dotnet run --project tools\SampleGenerator -- --choices <输出路径>
        if (args.Length >= 2 && args[0] == "--choices")
        {
            BuildChoiceCountSample(args[1]);
            Console.WriteLine($"✔ 已生成 4/5/6/7 选项示例文档：{args[1]}");
            return 0;
        }

        // 填空/简答自动变式示例：dotnet run --project tools\SampleGenerator -- --fillshort <输出路径>
        if (args.Length >= 2 && args[0] == "--fillshort")
        {
            BuildFillShortVariantSample(args[1]);
            Console.WriteLine($"✔ 已生成填空/简答变式示例文档：{args[1]}");
            return 0;
        }

        // 多选题组合变式示例：dotnet run --project tools\SampleGenerator -- --multi <输出路径>
        if (args.Length >= 2 && args[0] == "--multi")
        {
            BuildMultiChoiceVariantSample(args[1]);
            Console.WriteLine($"✔ 已生成多选题组合变式示例文档：{args[1]}");
            return 0;
        }

        // 判断题表述变式示例：dotnet run --project tools\SampleGenerator -- --truefalse <输出路径>
        if (args.Length >= 2 && args[0] == "--truefalse")
        {
            BuildTrueFalseVariantSample(args[1]);
            Console.WriteLine($"✔ 已生成判断题表述变式示例文档：{args[1]}");
            return 0;
        }

        var outDir = args.Length > 0 ? args[0] : Path.Combine(Environment.CurrentDirectory, "samples");
        Directory.CreateDirectory(outDir);

        var files = new List<string>
        {
            Path.Combine(outDir, "示例题库-计算机基础.docx"),
            Path.Combine(outDir, "示例题库-通识素养.docx"),
            Path.Combine(outDir, "示例题库-表格格式.docx"),
            Path.Combine(outDir, "示例题库-伪随机变式.docx")
        };

        BuildComputerBasics(files[0]);
        BuildGeneralKnowledge(files[1]);
        BuildTableBank(files[2]);
        BuildPseudoRandomSample(files[3]);

        // 生成后立即用正式解析器自检，确保示例文档与解析器保持一致
        var importer = new DocxImportService();
        var grader = new TikuMaster.Core.Grading.GradingService();
        var failed = false;
        foreach (var file in files)
        {
            var result = importer.Import(file);
            Console.WriteLine($"✔ {Path.GetFileName(file)} → 《{result.Bank.Title}》 {result.Bank.QuestionCount} 题，满分 {result.Bank.TotalScore:0.##}，{result.Bank.TypeSummary()}");
            foreach (var w in result.Warnings) Console.WriteLine("  ⚠ " + w);

            // 用标准答案作答自检：应得到满分，保证示例文档的参考答案与关键词、判分规则一致
            // 伪随机示例默认开启伪随机，使用按配置种子生成的变式答案进行自检
            if (file == files[3])
            {
                result.Bank.RandomSettings.Enabled = true;
                result.Bank.RandomSettings.Mode = TikuMaster.Core.Randomization.RandomSeedMode.Global;
                result.Bank.RandomSettings.GlobalSeed = TikuMaster.Core.Randomization.PseudoRandomSettings.DefaultGlobalSeed;
            }
            var session = new QuizSession { BankId = result.Bank.Id };
            foreach (var q in result.Bank.Questions)
            {
                var effective = TikuMaster.Core.Randomization.PseudoRandomQuestionGenerator.Generate(q, result.Bank.RandomSettings).ToQuestion();
                if (effective.Stem.Contains('{') || effective.Options.Any(o => o.Text.Contains('{')))
                {
                    failed = true;
                    Console.WriteLine($"  ✘ 第 {q.Number} 题变式仍包含未解析占位符");
                }
                session.Answers[effective.Id] = effective.Type switch
                {
                    QuestionType.FillBlank => effective.Blanks.Select(b => b.FirstOrDefault() ?? string.Empty).ToList(),
                    QuestionType.ShortAnswer => new List<string> { effective.ReferenceAnswer },
                    _ => new List<string> { string.Concat(effective.Answer) }
                };
            }
            var report = grader.Grade(result.Bank, session);
            if (Math.Abs(report.TotalScore - report.MaxScore) > 0.001)
            {
                failed = true;
                Console.WriteLine($"  ✘ 标准答案自检未满分：{report.TotalScore:0.##}/{report.MaxScore:0.##}");
                foreach (var r in report.Results.Where(r => !r.IsCorrect))
                    Console.WriteLine($"     - 第 {r.Number} 题 {r.Type.ToDisplayName()}：{r.EarnedScore:0.##}/{r.MaxScore:0.##}，未命中关键词：{string.Join("、", r.Keywords.Where(k => !k.Hit).Select(k => k.Keyword))}");
            }
            else
            {
                Console.WriteLine($"  ✔ 标准答案自检通过：{report.TotalScore:0.##}/{report.MaxScore:0.##}");
            }
        }
        return failed ? 1 : 0;
    }

    // ───────────────────────── 示例一：计算机基础（标题分区 + 集中参考答案） ─────────────────────────

    private static void BuildComputerBasics(string path)
    {
        var doc = new DocxBuilder();
        doc.Title("计算机基础与信息技术 · 综合练习");
        doc.Center("考试时间：90 分钟    满分：100 分", size: 21, color: "6B7280", spaceAfter: 240);

        doc.SectionHeading("一、单项选择题（本大题共 8 小题，每小题 3 分，共 24 分）");
        doc.Question("1. 在计算机中，负责进行算术运算和逻辑运算的部件是（ ）。 A. 控制器 B. 运算器 C. 存储器 D. 输入设备");
        doc.Question("2. 下列存储设备中，断电后数据不会丢失的是（ ）。");
        doc.Option("A. RAM");
        doc.Option("B. ROM");
        doc.Option("C. 寄存器");
        doc.Option("D. 高速缓存");
        doc.Question("3. 十进制数 45 转换为二进制数是（ ）。 A. 101011 B. 101101 C. 110101 D. 100101");
        doc.Question("4. 下列关于操作系统的叙述中，错误的是（ ）。 Ａ．操作系统是系统软件　Ｂ．操作系统负责管理计算机硬件资源　Ｃ．没有操作系统，用户也能方便地运行应用程序　Ｄ．Windows 与 Linux 都属于操作系统");
        doc.Question("5. 在计算机网络中，IP 地址 192.168.1.10 属于（ ）。 A. A 类地址 B. B 类地址 C. C 类地址 D. D 类地址");
        doc.Question("6. 下列文件扩展名中，通常表示图片文件的是（ ）。");
        doc.Option("A. .docx        B. .png");
        doc.Option("C. .mp3         D. .exe");
        doc.Question("7. 在 Word 中，若要重复使用一组格式设置，最便捷的方法是使用（ ）。 A. 样式 B. 批注 C. 修订 D. 书签");
        doc.Question("8. 下列关于计算机病毒的说法中，正确的是（ ）。 A. 计算机病毒是一种生物病毒 B. 安装杀毒软件后就不会感染任何病毒 C. 计算机病毒具有传染性、潜伏性和破坏性 D. 只要不联网，计算机就不会感染病毒");

        doc.SectionHeading("二、多项选择题（本大题共 5 小题，每小题 4 分，共 20 分）");
        doc.Question("9. 下列属于计算机输入设备的有（ ）。 A. 键盘 B. 鼠标 C. 显示器 D. 扫描仪");
        doc.Question("10. 下列属于系统软件的有（ ）。 A. Windows B. Linux C. Microsoft Word D. Android");
        doc.Question("11. 下列属于计算机网络功能的有（ ）。 A. 资源共享 B. 数据通信 C. 提高计算机主频 D. 分布式处理");
        doc.Question("12. 下列关于算法特征的说法中，正确的有（ ）。 A. 有穷性 B. 确定性 C. 可行性 D. 随机性");
        doc.Question("13. 下列属于人工智能典型应用的有（ ）。 A. 语音识别 B. 图像识别 C. 智能推荐 D. 人工抄写");

        doc.SectionHeading("三、判断题（本大题共 5 小题，每小题 2 分，共 10 分）");
        doc.Question("14. 计算机中的数据都是以二进制形式存储和处理的。（ ）");
        doc.Question("15. 回收站中的文件被删除后，一定无法恢复。（ ）");
        doc.Question("16. TCP/IP 协议是互联网的基础协议。（ ）");
        doc.Question("17. 在 Excel 中，公式“=SUM(A1:A3)”表示求 A1 到 A3 单元格数值之和。（ ）");
        doc.Question("18. 黑客攻击只可能来自外部网络，内部网络绝对安全。（ ）");

        doc.SectionHeading("四、填空题（本大题共 5 小题，每小题 2 分，共 10 分）");
        doc.Question("19. 计算机硬件系统由运算器、控制器、存储器、输入设备和________五大部分组成。");
        doc.Question("20. 在计算机网络中，________协议用于将域名转换为 IP 地址。");
        doc.Question("21. OSI 参考模型共分为________层，TCP/IP 模型共分为________层。");
        doc.Question("22. 在结构化程序设计中，三种基本控制结构是顺序结构、选择结构和________。");
        doc.Question("23. 数据库管理系统的英文缩写是________。");

        doc.SectionHeading("五、简答题（本大题共 4 小题，每小题 9 分，共 36 分）");
        doc.Question("24. 简述计算机病毒的主要特征，并写出至少两种防范措施。");
        doc.Question("25. 简述什么是操作系统，并列举它的两项主要功能。");
        doc.Question("26. 简述 TCP 与 UDP 的主要区别。");
        doc.Question("27. 简述人工智能的概念，并列举三个典型应用领域。");

        doc.PageBreak();
        doc.SectionHeading("参考答案");
        doc.AnswerHeading("一、单项选择题");
        doc.Plain("1.B  2.B  3.B  4.C  5.C  6.B  7.A  8.C");
        doc.AnswerHeading("二、多项选择题");
        doc.Plain("1.ABD  2.ABD  3.ABD  4.ABC  5.ABC");
        doc.AnswerHeading("三、判断题");
        doc.Plain("1.√  2.×  3.√  4.√  5.×");
        doc.AnswerHeading("四、填空题");
        doc.Plain("1. 输出设备");
        doc.Plain("2. DNS/域名系统");
        doc.Plain("3. 7/七；4/四");
        doc.Plain("4. 循环结构/重复结构");
        doc.Plain("5. DBMS/数据库管理系统");
        doc.AnswerHeading("五、简答题");
        doc.Answer("1. 计算机病毒具有传染性、潜伏性、破坏性和可触发性等特征。防范措施包括：安装并及时更新杀毒软件；定期备份数据；不随意打开来历不明的邮件和链接；及时安装操作系统安全补丁。");
        doc.AnswerMeta("关键词：传染性；潜伏性；破坏性；杀毒软件；备份数据；安全补丁");
        doc.AnswerMeta("解析：可从计算机病毒的特征与日常防护两个方面作答，措施合理即可。");
        doc.Answer("2. 操作系统是管理计算机硬件与软件资源的系统软件，是用户与计算机之间的接口。主要功能包括：处理器管理、存储管理、设备管理、文件管理和作业管理，并为用户提供友好的操作界面。");
        doc.AnswerMeta("关键词：系统软件；硬件；软件资源；处理器管理；存储管理；文件管理");
        doc.AnswerMeta("解析：答出操作系统的定义与至少两项主要功能即可。");
        doc.Answer("3. TCP 是面向连接的可靠传输协议，提供流量控制和拥塞控制，传输效率相对较低；UDP 是无连接的传输协议，不保证可靠交付，但开销小、传输速度快，适用于实时性要求较高的场景。");
        doc.AnswerMeta("关键词：面向连接；可靠；无连接；开销小；速度快");
        doc.AnswerMeta("解析：可从连接方式、可靠性、传输效率与适用场景等角度比较。");
        doc.Answer("4. 人工智能是研究、开发用于模拟、延伸和扩展人的智能的理论、方法、技术及应用系统的一门技术科学。典型应用包括语音识别、图像识别、自然语言处理、智能推荐和自动驾驶等。");
        doc.AnswerMeta("关键词：模拟；延伸；扩展；语音识别；图像识别；自然语言处理");
        doc.AnswerMeta("解析：概念围绕“模拟、延伸和扩展人的智能”作答，应用列举三个即可。");

        doc.Save(path);
    }

    // ───────────────────────── 示例二：通识素养（题后内联答案，无集中答案区） ─────────────────────────

    private static void BuildGeneralKnowledge(string path)
    {
        var doc = new DocxBuilder();
        doc.Title("通识素养 · 快速自测");
        doc.Center("考试时间：60 分钟    满分：48 分", size: 21, color: "6B7280", spaceAfter: 240);

        doc.SectionHeading("一、选择题（本大题共 7 小题，每小题 2 分，共 14 分）");
        doc.Question("1. 下列选项中，属于中国古代“四大发明”的是（ ）。 A. 造纸术 B. 地动仪 C. 指南针 D. 火药 【答案】ACD【解析】四大发明为造纸术、印刷术、指南针和火药，地动仪由张衡发明，不在此列。");
        doc.Question("2. “床前明月光”的作者是（ ）。 A. 杜甫 B. 李白 C. 白居易 D. 王维 【答案】B【解析】诗句出自李白的《静夜思》。");
        doc.Question("3. 下列属于可再生能源的有（ ）。 A. 太阳能 B. 风能 C. 煤炭 D. 水能 【答案】ABD【解析】煤炭属于化石能源，不可再生。");
        doc.Question("4. 一年中白昼最长的一天，在北半球通常是（ ）。 A. 春分 B. 夏至 C. 秋分 D. 冬至 【答案】B");
        doc.Question("5. 下列作品与作者对应正确的有（ ）。 A. 《红楼梦》—曹雪芹 B. 《西游记》—吴承恩 C. 《水浒传》—罗贯中 D. 《三国演义》—施耐庵 【答案】AB【解析】《水浒传》的作者是施耐庵，《三国演义》的作者是罗贯中。");
        doc.Question("6. 光在真空中的传播速度约为（ ）。 A. 3×10^5 km/s B. 3×10^8 km/s C. 340 m/s D. 3×10^5 m/s 【答案】A【解析】光在真空中的速度约为 3×10^8 m/s，即 3×10^5 km/s。");
        doc.Question("7. 下列属于中国古典四大名著的有（ ）。 A. 《红楼梦》 B. 《聊斋志异》 C. 《西游记》 D. 《水浒传》 【答案】ACD");

        doc.SectionHeading("二、判断题（本大题共 4 小题，每小题 2 分，共 8 分）");
        doc.Question("8. 水在标准大气压下的沸点是 100℃。（ ） A. 对 B. 错 【答案】A");
        doc.Question("9. “光年”是时间单位。（ ） 【答案】×【解析】光年是光在真空中沿直线传播一年所经过的距离，是长度单位。");
        doc.Question("10. 中国现存最早的一部完整的农书是《齐民要术》。（ ） 【答案】对");
        doc.Question("11. 在雷雨天气中，躲在大树下避雨是安全的。（ ） 【答案】错");

        doc.SectionHeading("三、填空题（本大题共 4 小题，每小题 2 分，共 8 分）");
        doc.Question("12. 我国现行宪法规定，中华人民共和国的一切权力属于________。 答案：人民");
        doc.Question("13. 李白在《望庐山瀑布》中写道：“飞流直下三千尺，疑是________落九天。” 答案：银河");
        doc.Question("14. 地球上面积最大的大洋是________，面积最大的沙漠是________。 答案：太平洋；撒哈拉沙漠");
        doc.Question("15. 被称为“诗仙”的唐代诗人是________。 【答案】李白【解析】李白号“青莲居士”，被后人誉为“诗仙”。");

        doc.SectionHeading("四、简答题（本大题共 2 小题，每小题 9 分，共 18 分）");
        doc.Question("16. 简述可持续发展战略的基本含义。");
        doc.Answer("【答案】可持续发展是指既满足当代人的需要，又不损害后代人的需要的发展。它强调经济发展、社会进步与环境保护之间的协调发展，要求合理利用资源、保护生态环境，实现人与自然的和谐共生。");
        doc.AnswerMeta("关键词：当代人的需要；后代人的需要；经济发展；社会进步；环境保护；协调发展");
        doc.AnswerMeta("解析：围绕“满足当代人需要且不损害后代人需要”作答，并展开说明其内涵。");
        doc.Question("17. 写出至少三条预防近视的日常用眼建议。");
        doc.Answer("【答案】预防近视应做到：保持正确的读写姿势，眼睛与书本保持约一尺距离；连续用眼一段时间后要远眺休息，避免长时间近距离用眼；保证充足的户外活动时间；控制使用电子产品的时间；定期检查视力。");
        doc.AnswerMeta("解析：答出三条合理建议即可，如读写姿势、用眼休息、户外活动、控制电子产品使用等。");

        doc.Save(path);
    }

    // ───────────────────────── 示例三：表格题库（题号/题型/题目/选项/答案/解析/分值/关键词） ─────────────────────────

    private static void BuildTableBank(string path)
    {
        var doc = new DocxBuilder();
        doc.Title("Python 基础 · 表格题库");
        doc.Center("以下题目以表格形式录入，系统可自动识别表头并完成结构化导入。", size: 20, color: "6B7280", spaceAfter: 180);

        var rows = new List<string[]>
        {
            new[] { "题号", "题型", "题目", "选项", "答案", "解析", "分值", "关键词" },
            new[] { "1", "单选题", "下列关于 Python 的说法正确的是（ ）", "A. Python 是一种编译型语言 B. Python 是一种解释型语言 C. Python 不支持面向对象 D. Python 只能用于数据分析", "B", "Python 是解释型、面向对象的高级程序设计语言，应用领域广泛。", "3", "" },
            new[] { "2", "多选题", "下列属于 Python 内置数据类型的有（ ）", "A. list B. tuple C. dict D. array", "ABC", "list、tuple、dict 均为内置类型，array 需要从 array 模块导入。", "4", "" },
            new[] { "3", "判断题", "Python 使用缩进来表示代码块。", "", "正确", "Python 依靠缩进划分代码块，而不是花括号。", "2", "" },
            new[] { "4", "判断题", "列表（list）和元组（tuple）都可以修改其中的元素。", "", "错误", "列表可变，元组不可变。", "2", "" },
            new[] { "5", "填空题", "在 Python 中，用于定义函数的关键字是________。", "", "def", "", "3", "" },
            new[] { "6", "填空题", "表达式 len('Hello') 的值为________。", "", "5", "len 返回字符串的字符个数。", "3", "" },
            new[] { "7", "简答题", "简述 Python 中列表与元组的主要区别。", "", "列表是可变的，可以增加、删除或修改元素；元组是不可变的，一旦创建就不能修改。列表使用方括号，元组使用圆括号。", "从可变性、语法形式和适用场景比较。", "7", "可变；不可变；方括号；圆括号" },
            new[] { "8", "简答题", "写出 Python 中至少三种常用的标准库，并简要说明用途。", "", "os：提供操作系统接口；sys：提供解释器相关功能；math：提供数学运算函数；random：生成随机数；datetime：处理日期和时间；json：读写 JSON 数据。", "答出任意三种标准库及其用途即可。", "8", "os；sys；math；random；datetime；json" }
        };

        doc.Table(rows, new[] { 600, 1000, 2500, 2600, 900, 2300, 600, 1500 });
        doc.Save(path);
    }

    // ───────────────────────── 示例四：伪随机变式题库（参数 / 内容变体 / 选项乱序） ─────────────────────────

    private static void BuildPseudoRandomSample(string path)
    {
        var doc = new DocxBuilder();
        doc.Title("伪随机变式 · 参数与选项示例");
        doc.Center("导入预览时开启“伪随机”，下列题目的参数、选项顺序与答案会随种子可复现地变化。", size: 20, color: "6B7280", spaceAfter: 180);

        doc.SectionHeading("一、单项选择题（本大题共 2 小题，每小题 3 分，共 6 分）");
        doc.Question("1. 计算 {a:2-9} × {b:2-9} 的结果是（ ）。 A. {=a*b} B. {=a*b+1} C. {=a*b-2} D. {=a*b+3} 【答案】A【解析】因为 {a} × {b} = {=a*b}。");
        doc.Question("2. 计算 {a:2-9} + {b:2-9} 的结果是（ ）。 A. {=a+b} B. {=a+b+1} C. {=a+b-1} D. {=a*a+b*b} 【答案】A【解析】{a} + {b} = {=a+b}。");

        doc.SectionHeading("二、多项选择题（本大题共 1 小题，每小题 3 分，共 3 分）");
        doc.Question("3. 下列属于计算机输入设备的有（ ）。 A. 键盘 B. 鼠标 C. 显示器 D. 扫描仪 【答案】ABD【解析】显示器属于输出设备。");

        doc.SectionHeading("三、判断题（本大题共 1 小题，每小题 2 分，共 2 分）");
        doc.Question("4. 判断：{a:1-9} + {b:1-9} = {=a+b}。（ ） 【答案】√【解析】等式恒成立。");

        doc.SectionHeading("四、填空题（本大题共 1 小题，每小题 3 分，共 3 分）");
        doc.Question("5. 计算 {a:2-9} × {b:2-9} 的积是________。 答案：{=a*b}");

        doc.SectionHeading("五、简答题（本大题共 1 小题，每小题 4 分，共 4 分）");
        doc.Question("6. 请围绕 {topic:甲主题|乙主题} 写出 {k:1-5} 条要点。");
        doc.Answer("【答案】{topic} 的参考答案，共 {k} 条要点。");
        doc.AnswerMeta("关键词：{topic}；共 {k} 条要点");
        doc.AnswerMeta("解析：本题考查 {topic}，围绕要点作答即可。");

        doc.Save(path);
    }

    // ───────────────────────── 判断题表述变式示例 ─────────────────────────

    private static void BuildTrueFalseVariantSample(string path)
    {
        var doc = new DocxBuilder();
        doc.Title("判断题 · 伪随机表述变式示例");
        doc.Center("开启伪随机后，判断题会随机切换正确/错误、对/错、√/×、TRUE/FALSE 等表述并调整选项顺序。", size: 20, color: "6B7280", spaceAfter: 180);

        doc.SectionHeading("一、判断题（本大题共 4 小题，每小题 2 分，共 8 分）");
        doc.Question("1. 地球绕太阳公转。 【答案】正确【解析】地球是太阳系的行星，绕太阳公转。");
        doc.Question("2. 地球是太阳系的中心。 【答案】错误【解析】太阳是太阳系的中心。");
        doc.Question("3. 水在标准大气压下 100℃ 沸腾。 【答案】正确【解析】标准大气压下水的沸点为 100℃。");
        doc.Question("4. 声音在真空中传播速度比在空气中快。 【答案】错误【解析】声音不能在真空中传播。");

        doc.Save(path);
    }

    // ───────────────────────── 多选题组合变式示例 ─────────────────────────

    private static void BuildMultiChoiceVariantSample(string path)
    {
        var doc = new DocxBuilder();
        doc.Title("多项选择题 · 伪随机组合变式示例");
        doc.Center("开启伪随机后，多选题会随机保留部分正确项与干扰项，重排选项并同步重映射答案。", size: 20, color: "6B7280", spaceAfter: 180);

        doc.SectionHeading("一、多项选择题（本大题共 2 小题，每小题 5 分，共 10 分）");
        doc.Question("1. 下列属于偶数的有（ ）。 A. 2 B. 3 C. 4 D. 5 【答案】AC【解析】2 和 4 是偶数，3 和 5 是奇数。");
        doc.Question("2. 下列属于奇数的有（ ）。 A. 1 B. 2 C. 3 D. 4 E. 5 F. 6 【答案】ACE【解析】1、3、5 是奇数，2、4、6 是偶数。");

        doc.Save(path);
    }

    // ───────────────────────── 填空/简答自动变式示例 ─────────────────────────

    private static void BuildFillShortVariantSample(string path)
    {
        var doc = new DocxBuilder();
        doc.Title("填空与简答 · 伪随机变式示例");
        doc.Center("无需编写模板：开启伪随机后，填空题轮换同义答案，简答题打乱关键词与要点顺序。", size: 20, color: "6B7280", spaceAfter: 180);

        doc.SectionHeading("一、填空题（本大题共 3 小题，每小题 2 分，共 6 分）");
        doc.Question("1. 计算机硬件系统中，负责输出处理结果的是________。 答案：输出设备/输出装置/OUTPUT");
        doc.Question("2. 地球上面积最大的大洋是________，面积最大的沙漠是________。 答案：太平洋/Pacific；撒哈拉沙漠/Sahara");
        doc.Question("3. 数据库管理系统的英文缩写是________。 答案：DBMS");

        doc.SectionHeading("二、简答题（本大题共 2 小题，每小题 5 分，共 10 分）");
        doc.Question("4. 简述预防近视的日常用眼建议。");
        doc.Answer("【答案】预防近视应做到：保持正确的读写姿势；连续用眼后远眺休息；保证充足的户外活动；控制电子产品使用时间。");
        doc.AnswerMeta("关键词：读写姿势；远眺休息；户外活动；电子产品");
        doc.AnswerMeta("解析：答出四条合理建议即可。");
        doc.Question("5. 简述设备故障排查的一般步骤。");
        doc.Answer("【答案】首先检查电源；其次检查线路；最后检查设备。");
        doc.AnswerMeta("关键词：电源；线路；设备");
        doc.AnswerMeta("解析：按“电源—线路—设备”的顺序排查。");

        doc.Save(path);
    }

    // ───────────────────────── 多样化选项示例（4/5/6/7 个选项） ─────────────────────────

    private static void BuildChoiceCountSample(string path)
    {
        var doc = new DocxBuilder();
        doc.Title("多样化选项示例（4–7 个选项）");
        doc.Center("用于验证 4、5、6、7 个选项场景下的选项展示、答案匹配与自动判分。", size: 20, color: "6B7280", spaceAfter: 180);

        doc.SectionHeading("一、单项选择题（本大题共 3 小题，每小题 2 分，共 6 分）");
        doc.Question("1. 下列数中，既是偶数又是质数的是（ ）。 A. 2 B. 3 C. 4 D. 6 【答案】A【解析】2 是唯一的偶质数。");
        doc.Question("2. 下列各数中，是质数的是（ ）。 A. 9 B. 15 C. 21 D. 25 E. 29 【答案】E【解析】29 是质数，其余均为合数。");
        doc.Question("3. 下列安全色中，表示禁止、停止的是（ ）。 A. 红色 B. 蓝色 C. 黄色 D. 绿色 E. 白色 F. 黑色 G. 紫色 【答案】A【解析】红色表示禁止、停止。");

        doc.SectionHeading("二、多项选择题（本大题共 2 小题，每小题 3 分，共 6 分）");
        doc.Question("4. 下列属于偶数的有（ ）。 A. 2 B. 3 C. 4 D. 5 E. 6 F. 7 【答案】ACE【解析】2、4、6 是偶数。");
        doc.Question("5. 下列属于奇数的有（ ）。 A. 1 B. 3 C. 5 D. 7 E. 9 F. 11 G. 13 【答案】ABCDEFG【解析】1、3、5、7、9、11、13 均为奇数。");

        doc.Save(path);
    }

    // ───────────────────────── 压力测试：包含数千道题的大型文档 ─────────────────────────

    private static void BuildStress(string path, int total)
    {
        var single = total * 48 / 100;
        var multi = total * 20 / 100;
        var trueFalse = total * 16 / 100;
        var fill = total * 10 / 100;
        var shortAnswer = total - single - multi - trueFalse - fill;

        var doc = new DocxBuilder();
        doc.Title($"大型题库压力测试 · {total} 题");
        doc.Center("用于验证数千题文档的解析、题组拆分、按需加载与随机抽题性能。", size: 20, color: "6B7280", spaceAfter: 160);

        doc.SectionHeading($"一、单项选择题（每小题 1 分，共 {single} 分）");
        for (var i = 1; i <= single; i++)
        {
            doc.Question($"{i}. 大型题库单选题第 {i} 题：下列选项中哪一项是本题的标准答案？");
            doc.Option("A. 方案甲（干扰项）");
            doc.Option("B. 方案乙（正确答案）");
            doc.Option("C. 方案丙（干扰项）");
            doc.Option("D. 方案丁（干扰项）");
            doc.Answer("【答案】B");
        }

        doc.SectionHeading($"二、多项选择题（每小题 2 分，共 {multi * 2} 分）");
        for (var i = 1; i <= multi; i++)
        {
            var answer = (i % 3) switch { 0 => "AB", 1 => "ABC", _ => "ABCD" };
            doc.Question($"{i}. 大型题库多选题第 {i} 题：下列选项中符合题意的有哪些？");
            doc.Option("A. 要点甲");
            doc.Option("B. 要点乙");
            doc.Option("C. 要点丙");
            doc.Option("D. 要点丁");
            doc.Answer($"【答案】{answer}");
        }

        doc.SectionHeading($"三、判断题（每小题 1 分，共 {trueFalse} 分）");
        for (var i = 1; i <= trueFalse; i++)
        {
            doc.Question($"{i}. 大型题库判断题第 {i} 题：本命题的表述是正确的。");
            doc.Answer(i % 2 == 0 ? "【答案】正确" : "【答案】错误");
        }

        doc.SectionHeading($"四、填空题（每空 1 分，共 {fill} 分）");
        for (var i = 1; i <= fill; i++)
        {
            doc.Question($"{i}. 大型题库填空题第 {i} 题：本题的标准答案为____。");
            doc.Answer($"【答案】答案{i}");
        }

        doc.SectionHeading($"五、简答题（每小题 2 分，共 {shortAnswer * 2} 分）");
        for (var i = 1; i <= shortAnswer; i++)
        {
            doc.Question($"{i}. 大型题库简答题第 {i} 题：简述本题的三个要点。");
            doc.Answer("【答案】要点一包含关键信息，要点二强调主要特征，要点三说明实际应用。");
            doc.AnswerMeta("关键词：关键信息；主要特征；实际应用");
        }

        doc.Save(path);
    }
}

/// <summary>极简 OOXML 文档生成器：只依赖标准库，产出的 .docx 可被 Word / WPS 正常打开。</summary>
internal sealed class DocxBuilder
{
    private const string Wns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private readonly StringBuilder _body = new();

    public void Title(string text) => AddParagraph(text, bold: true, sizeHalfPoints: 40, align: "center", spaceBefore: 0, spaceAfter: 120);

    public void Center(string text, int size = 21, string color = "374151", int spaceAfter = 120) =>
        AddParagraph(text, bold: false, sizeHalfPoints: size, color: color, align: "center", spaceAfter: spaceAfter);

    public void SectionHeading(string text) =>
        AddParagraph(text, bold: true, sizeHalfPoints: 28, color: "1F2937", spaceBefore: 260, spaceAfter: 140);

    public void AnswerHeading(string text) =>
        AddParagraph(text, bold: true, sizeHalfPoints: 24, color: "374151", spaceBefore: 160, spaceAfter: 80);

    public void Question(string text) =>
        AddParagraph(text, bold: false, sizeHalfPoints: 22, spaceAfter: 80, lineSpacing: 320);

    public void Option(string text) =>
        AddParagraph(text, bold: false, sizeHalfPoints: 22, indentLeft: 420, spaceAfter: 40, lineSpacing: 300);

    public void Plain(string text) =>
        AddParagraph(text, bold: false, sizeHalfPoints: 22, spaceAfter: 70, lineSpacing: 300);

    public void Answer(string text) =>
        AddParagraph(text, bold: false, sizeHalfPoints: 22, spaceAfter: 60, lineSpacing: 300);

    public void AnswerMeta(string text) =>
        AddParagraph(text, bold: false, sizeHalfPoints: 20, color: "4B5563", indentLeft: 240, spaceAfter: 40, lineSpacing: 280);

    public void PageBreak()
    {
        _body.Append("<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>");
    }

    private void AddParagraph(string text, bool bold = false, int sizeHalfPoints = 22, string? color = null,
        string? align = null, int indentLeft = 0, int spaceBefore = 0, int spaceAfter = 80, int lineSpacing = 300)
    {
        var sb = new StringBuilder();
        sb.Append("<w:p><w:pPr>");
        sb.Append($"<w:spacing w:before=\"{spaceBefore}\" w:after=\"{spaceAfter}\" w:line=\"{lineSpacing}\" w:lineRule=\"auto\"/>");
        if (indentLeft > 0) sb.Append($"<w:ind w:left=\"{indentLeft}\"/>");
        if (align is not null) sb.Append($"<w:jc w:val=\"{align}\"/>");
        sb.Append("</w:pPr><w:r><w:rPr>");
        sb.Append("<w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:eastAsia=\"微软雅黑\" w:cs=\"Calibri\"/>");
        if (bold) sb.Append("<w:b/><w:bCs/>");
        if (!string.IsNullOrEmpty(color)) sb.Append($"<w:color w:val=\"{color}\"/>");
        sb.Append($"<w:sz w:val=\"{sizeHalfPoints}\"/><w:szCs w:val=\"{sizeHalfPoints}\"/>");
        sb.Append("</w:rPr>");
        sb.Append($"<w:t xml:space=\"preserve\">{SecurityElement.Escape(text)}</w:t></w:r></w:p>");
        _body.Append(sb);
    }

    public void Table(IReadOnlyList<string[]> rows, IReadOnlyList<int> widths)
    {
        var sb = new StringBuilder();
        sb.Append("<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/><w:tblLook w:val=\"04A0\" w:firstRow=\"1\" w:lastRow=\"0\" w:firstColumn=\"1\" w:lastColumn=\"0\" w:noHBand=\"0\" w:noVBand=\"1\"/><w:tblBorders>");
        foreach (var edge in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
            sb.Append($"<w:{edge} w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"CBD5E1\"/>");
        sb.Append("</w:tblBorders></w:tblPr><w:tblGrid>");
        foreach (var w in widths) sb.Append($"<w:gridCol w:w=\"{w}\"/>");
        sb.Append("</w:tblGrid>");

        for (var r = 0; r < rows.Count; r++)
        {
            var isHeader = r == 0;
            sb.Append("<w:tr>");
            if (isHeader) sb.Append("<w:trPr><w:tblHeader/></w:trPr>");
            for (var c = 0; c < rows[r].Length; c++)
            {
                var width = c < widths.Count ? widths[c] : 1200;
                var cellText = rows[r][c] ?? string.Empty;
                var lines = cellText.Replace("\r", string.Empty).Split('\n');
                sb.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{width}\" w:type=\"dxa\"/>");
                if (isHeader) sb.Append("<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"E8EAF6\"/>");
                sb.Append("</w:tcPr>");
                foreach (var line in lines)
                {
                    sb.Append("<w:p><w:pPr><w:spacing w:before=\"40\" w:after=\"40\" w:line=\"260\" w:lineRule=\"auto\"/></w:pPr><w:r><w:rPr>");
                    sb.Append("<w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:eastAsia=\"微软雅黑\" w:cs=\"Calibri\"/>");
                    if (isHeader) sb.Append("<w:b/><w:bCs/>");
                    sb.Append($"<w:sz w:val=\"{ (isHeader ? 19 : 18) }\"/><w:szCs w:val=\"18\"/>");
                    sb.Append("</w:rPr>");
                    sb.Append($"<w:t xml:space=\"preserve\">{SecurityElement.Escape(line)}</w:t></w:r></w:p>");
                }
                sb.Append("</w:tc>");
            }
            sb.Append("</w:tr>");
        }
        sb.Append("</w:tbl>");
        _body.Append(sb);
        // Word 要求表格后跟一个段落
        _body.Append("<w:p><w:pPr><w:spacing w:after=\"40\"/></w:pPr></w:p>");
    }

    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(path)) File.Delete(path);

        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        var documentXml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            $"<w:document xmlns:w=\"{Wns}\"><w:body>{_body}<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/>" +
            "<w:pgMar w:top=\"1440\" w:right=\"1300\" w:bottom=\"1440\" w:left=\"1300\" w:header=\"851\" w:footer=\"992\" w:gutter=\"0\"/>" +
            "<w:cols w:space=\"425\"/><w:docGrid w:linePitch=\"312\"/></w:sectPr></w:body></w:document>";

        var contentTypes = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
            "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>" +
            "<Override PartName=\"/docProps/app.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.extended-properties+xml\"/>" +
            "</Types>";

        var rootRels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>" +
            "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties\" Target=\"docProps/app.xml\"/>" +
            "</Relationships>";

        var docRels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"></Relationships>";

        var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        var core = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" " +
            "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" " +
            "xmlns:dcmitype=\"http://purl.org/dc/dcmitype/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<dc:title>知答示例题库</dc:title><dc:creator>Kou Shigehiro</dc:creator><cp:lastModifiedBy>Kou Shigehiro</cp:lastModifiedBy>" +
            $"<dcterms:created xsi:type=\"dcterms:W3CDTF\">{now}</dcterms:created><dcterms:modified xsi:type=\"dcterms:W3CDTF\">{now}</dcterms:modified>" +
            "</cp:coreProperties>";

        var app = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\" " +
            "xmlns:vt=\"http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes\">" +
            "<Application>TikuMaster Sample Generator</Application><Company>Kou Shigehiro</Company><AppVersion>1.0</AppVersion></Properties>";

        WriteEntry(zip, "[Content_Types].xml", contentTypes);
        WriteEntry(zip, "_rels/.rels", rootRels);
        WriteEntry(zip, "word/document.xml", documentXml);
        WriteEntry(zip, "word/_rels/document.xml.rels", docRels);
        WriteEntry(zip, "docProps/core.xml", core);
        WriteEntry(zip, "docProps/app.xml", app);
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }
}
