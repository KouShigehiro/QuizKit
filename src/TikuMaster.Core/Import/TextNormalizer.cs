using System.Text;
using System.Text.RegularExpressions;

namespace TikuMaster.Core.Import;

/// <summary>文本清洗与比较归一化工具。</summary>
public static class TextNormalizer
{
    private static readonly Regex MultiSpace = new(@"[ \t]{2,}", RegexOptions.Compiled);
    private static readonly Regex ZeroWidth = new(@"[\u200B-\u200F\uFEFF]", RegexOptions.Compiled);

    /// <summary>清洗 Word 中提取出的单行文本：统一全角字母数字、压缩空白、去除不可见字符。</summary>
    public static string CleanLine(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            var c = ch;
            if (c == '\u00A0' || c == '\u3000' || c == '\t') c = ' ';
            else if (c >= 'Ａ' && c <= 'Ｚ') c = (char)(c - 'Ａ' + 'A');
            else if (c >= 'ａ' && c <= 'ｚ') c = (char)(c - 'ａ' + 'a');
            else if (c >= '０' && c <= '９') c = (char)(c - '０' + '0');
            sb.Append(c);
        }

        var text = ZeroWidth.Replace(sb.ToString(), string.Empty);
        text = text.Replace('\r', ' ');
        // 逐行处理，保留段落内的软换行
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = MultiSpace.Replace(lines[i], " ").Trim();
            lines[i] = line;
        }
        return string.Join("\n", lines).Trim();
    }

    /// <summary>将一段可能含换行的文本切分为清洗后的非空行。</summary>
    public static IEnumerable<string> SplitNonEmptyLines(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) yield break;
        foreach (var part in raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = CleanLine(part);
            if (!string.IsNullOrWhiteSpace(line)) yield return line;
        }
    }

    /// <summary>用于答案比对的归一化：全半角统一、忽略大小写、空白与标点符号。</summary>
    public static string NormalizeForCompare(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var form = raw.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var sb = new StringBuilder(form.Length);
        foreach (var ch in form)
        {
            if (char.IsWhiteSpace(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch)) continue;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    public static string ToHalfWidth(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        return raw.Normalize(NormalizationForm.FormKC);
    }

    public static double RoundToHalf(double value) => Math.Round(value * 2, MidpointRounding.AwayFromZero) / 2;

    public static string FormatNumber(double value)
    {
        var rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded - Math.Round(rounded)) < 0.0001) return Math.Round(rounded).ToString("0");
        return rounded.ToString("0.##");
    }
}
