using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using TikuMaster.Core.Models;

namespace TikuMaster.Core.Import;

public abstract record DocBlock;
public sealed record ParagraphBlock(string Text) : DocBlock;
public sealed record TableBlock(IReadOnlyList<IReadOnlyList<string>> Rows) : DocBlock;

public sealed class DocxContent
{
    public List<DocBlock> Blocks { get; } = new();
}

/// <summary>
/// 轻量、无第三方依赖的 .docx 正文读取器。
/// 直接解析 OOXML，按文档顺序读取段落与表格，并对 Word 的严格/过渡命名空间保持容错。
/// </summary>
public static class DocxReader
{
    public static DocxContent Read(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ImportException("请选择一个 Word 文档。");
        if (!File.Exists(filePath))
            throw new ImportException("找不到所选文件，请确认文件是否已被移动或删除。");

        var ext = Path.GetExtension(filePath);
        if (ext.Equals(".doc", StringComparison.OrdinalIgnoreCase))
            throw new ImportException("暂不支持旧版 .doc 格式，请在 Word 中“另存为” .docx 后再导入。");
        if (!ext.Equals(".docx", StringComparison.OrdinalIgnoreCase))
            throw new ImportException("仅支持 .docx 格式的 Word 文档，请重新选择文件。");

        try
        {
            using var zip = ZipFile.OpenRead(filePath);
            var documentEntry = zip.Entries.FirstOrDefault(e => e.FullName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase))
                ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("document.xml", StringComparison.OrdinalIgnoreCase) && e.FullName.Contains("word/", StringComparison.OrdinalIgnoreCase));
            if (documentEntry is null)
                throw new ImportException("这个文件不是有效的 .docx 文档（缺少正文内容）。");

            XDocument doc;
            using (var stream = documentEntry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            }))
            {
                doc = XDocument.Load(reader, LoadOptions.None);
            }

            var body = doc.Root?.Descendants().FirstOrDefault(e => e.Name.LocalName == "body");
            if (body is null)
                throw new ImportException("文档中未找到正文区域，无法解析题目。");

            var content = new DocxContent();
            ReadContainer(body, content);
            return content;
        }
        catch (ImportException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            throw new ImportException("文件不是有效的 .docx 文档或已损坏。请用 Word 打开后重新另存为 .docx 再试。", ex);
        }
        catch (XmlException ex)
        {
            throw new ImportException("文档内容解析失败，文件可能已损坏。请用 Word 打开后重新另存为 .docx 再试。", ex);
        }
        catch (IOException ex)
        {
            throw new ImportException("读取文件失败，文件可能正被其他程序占用。请关闭 Word 后重试。", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ImportException("没有权限读取该文件，请将文件复制到桌面或文档目录后重试。", ex);
        }
    }

    private static void ReadContainer(XElement container, DocxContent content)
    {
        foreach (var element in container.Elements())
        {
            switch (element.Name.LocalName)
            {
                case "p":
                    var text = ReadParagraph(element);
                    var cleaned = TextNormalizer.CleanLine(text);
                    if (!string.IsNullOrWhiteSpace(cleaned))
                        content.Blocks.Add(new ParagraphBlock(cleaned));
                    break;

                case "tbl":
                    var rows = ReadTable(element);
                    if (rows.Count > 0)
                        content.Blocks.Add(new TableBlock(rows));
                    break;

                case "sdt":
                    var sdtContent = element.Elements().FirstOrDefault(e => e.Name.LocalName == "sdtContent");
                    if (sdtContent is not null) ReadContainer(sdtContent, content);
                    break;

                case "customXml":
                case "smartTag":
                    ReadContainer(element, content);
                    break;
            }
        }
    }

    private static string ReadParagraph(XElement paragraph)
    {
        var sb = new StringBuilder();
        foreach (var node in paragraph.Descendants())
        {
            switch (node.Name.LocalName)
            {
                case "t":
                    sb.Append(node.Value);
                    break;
                case "tab":
                    sb.Append(' ');
                    break;
                case "br":
                case "cr":
                    sb.Append('\n');
                    break;
            }
        }
        return sb.ToString();
    }

    private static List<IReadOnlyList<string>> ReadTable(XElement table)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var row in table.Elements().Where(e => e.Name.LocalName == "tr"))
        {
            var cells = new List<string>();
            foreach (var cell in row.Elements().Where(e => e.Name.LocalName == "tc"))
            {
                var parts = new List<string>();
                ReadCellContent(cell, parts);
                var cellText = string.Join("\n", parts.Where(p => !string.IsNullOrWhiteSpace(p))).Trim();
                cells.Add(cellText);
            }
            if (cells.Count > 0 && cells.Any(c => !string.IsNullOrWhiteSpace(c)))
                rows.Add(cells);
        }
        return rows;
    }

    private static void ReadCellContent(XElement cell, List<string> parts)
    {
        foreach (var element in cell.Elements())
        {
            switch (element.Name.LocalName)
            {
                case "p":
                    var text = TextNormalizer.CleanLine(ReadParagraph(element));
                    if (!string.IsNullOrWhiteSpace(text)) parts.Add(text);
                    break;
                case "tbl":
                    foreach (var nestedRow in ReadTable(element))
                        parts.Add(string.Join("  ", nestedRow.Where(c => !string.IsNullOrWhiteSpace(c))));
                    break;
                case "sdt":
                    var sdtContent = element.Elements().FirstOrDefault(e => e.Name.LocalName == "sdtContent");
                    if (sdtContent is not null) ReadCellContent(sdtContent, parts);
                    break;
            }
        }
    }
}
