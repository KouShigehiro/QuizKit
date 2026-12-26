using System.Globalization;
using System.Windows.Media;
using TikuMaster.Core.Import;
using TikuMaster.Core.Models;

namespace TikuMaster.App.Helpers;

/// <summary>界面层的格式化与配色辅助。</summary>
public static class Ui
{
    private static readonly Dictionary<string, SolidColorBrush> BrushCache = new();

    public static SolidColorBrush Brush(string hex)
    {
        if (BrushCache.TryGetValue(hex, out var cached)) return cached;
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        BrushCache[hex] = brush;
        return brush;
    }

    public static string Score(double value) => TextNormalizer.FormatNumber(value);

    public static string Percent(double ratio)
    {
        var pct = Math.Round(ratio * 100, 1, MidpointRounding.AwayFromZero);
        return Math.Abs(pct - Math.Round(pct)) < 0.05 ? $"{Math.Round(pct):0}%" : $"{pct:0.#}%";
    }

    public static string Clock(double seconds)
    {
        var total = (int)Math.Max(0, Math.Round(seconds));
        var h = total / 3600;
        var m = total % 3600 / 60;
        var s = total % 60;
        return h > 0 ? $"{h:00}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }

    public static string DurationText(double seconds)
    {
        var total = (int)Math.Max(0, Math.Round(seconds));
        if (total < 60) return $"{total} 秒";
        var m = total / 60;
        var s = total % 60;
        if (m < 60) return s == 0 ? $"{m} 分钟" : $"{m} 分 {s} 秒";
        return $"{m / 60} 小时 {m % 60} 分";
    }

    public static DateTime ToLocal(DateTime utc) => utc.Kind == DateTimeKind.Utc ? utc.ToLocalTime() : utc;

    public static string FriendlyDate(DateTime utc)
    {
        var local = ToLocal(utc);
        var today = DateTime.Today;
        if (local.Date == today) return $"今天 {local:HH:mm}";
        if (local.Date == today.AddDays(-1)) return $"昨天 {local:HH:mm}";
        if (local.Year == today.Year) return local.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
        return local.ToString("yyyy年M月d日", CultureInfo.InvariantCulture);
    }

    public static string FullDate(DateTime utc) => ToLocal(utc).ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);

    public static (SolidColorBrush Bg, SolidColorBrush Fg) TypeColors(QuestionType type) => type switch
    {
        QuestionType.SingleChoice => (Brush("#EEF0FF"), Brush("#4338CA")),
        QuestionType.MultipleChoice => (Brush("#F3E8FF"), Brush("#7E22CE")),
        QuestionType.TrueFalse => (Brush("#E6F7F0"), Brush("#087A54")),
        QuestionType.FillBlank => (Brush("#FFF4E5"), Brush("#B45309")),
        QuestionType.ShortAnswer => (Brush("#E8F2FF"), Brush("#1D4ED8")),
        _ => (Brush("#F1EFEA"), Brush("#4B5563"))
    };

    public static string GradeColorHex(double scoreRate) => scoreRate switch
    {
        >= 0.9 => "#0E9F6E",
        >= 0.8 => "#4F46E5",
        >= 0.6 => "#D97706",
        _ => "#E0564B"
    };

    public static string LetterOf(int index) => index >= 0 && index < 26 ? ((char)('A' + index)).ToString() : index.ToString();
}
