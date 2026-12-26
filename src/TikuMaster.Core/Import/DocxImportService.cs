using TikuMaster.Core.Models;

namespace TikuMaster.Core.Import;

/// <summary>Word 题库导入模块的统一入口。</summary>
public sealed class DocxImportService
{
    /// <summary>解析指定 .docx 文件，返回结构化题库与容错提示。失败时抛出 ImportException。</summary>
    public ImportResult Import(string filePath)
    {
        try
        {
            var content = DocxReader.Read(filePath);
            var fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
            return QuestionBankParser.Parse(content, filePath, fallbackTitle);
        }
        catch (ImportException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ImportException("解析文档时出现意外错误：" + ex.Message, ex);
        }
    }

    /// <summary>异步解析，避免阻塞界面线程。</summary>
    public Task<ImportResult> ImportAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Import(filePath);
        }, cancellationToken);
    }
}
