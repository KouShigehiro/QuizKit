using System.Collections.ObjectModel;
using System.Windows.Media;
using TikuMaster.App.Helpers;

namespace TikuMaster.App.ViewModels;

public sealed class StatVm
{
    public string Value { get; init; } = "0";
    public string Label { get; init; } = string.Empty;
    public string Hint { get; init; } = string.Empty;
    public Geometry? Icon { get; init; }
    public Brush IconBg { get; init; } = Ui.Brush("#EEF0FF");
    public Brush IconFg { get; init; } = Ui.Brush("#4F46E5");
}

public sealed class BankCardVm
{
    public string BankId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Glyph { get; init; } = "题";
    public Brush GlyphBg { get; init; } = Ui.Brush("#EEF0FF");
    public Brush GlyphFg { get; init; } = Ui.Brush("#4338CA");
    public string SourceLine { get; init; } = string.Empty;
    public string TypeSummary { get; init; } = string.Empty;
    public string TotalsLine { get; init; } = string.Empty;
    public bool HasSession { get; init; }
    public double SessionProgress { get; init; }
    public string SessionText { get; init; } = string.Empty;
    public string ActionText => HasSession ? "继续答题" : "开始答题";
}

public sealed class RecentVm
{
    public string ReportId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string SubLine { get; init; } = string.Empty;
    public string ScoreText { get; init; } = "0";
    public string PercentText { get; init; } = string.Empty;
    public string Grade { get; init; } = string.Empty;
    public Brush RingBrush { get; init; } = Ui.Brush("#4F46E5");
}

public sealed class LibraryViewModel : ObservableObject
{
    public ObservableCollection<StatVm> Stats { get; } = new();
    public ObservableCollection<BankCardVm> Banks { get; } = new();
    public ObservableCollection<RecentVm> Recent { get; } = new();

    private string _bankCountText = "0";
    public string BankCountText
    {
        get => _bankCountText;
        set => SetProperty(ref _bankCountText, value);
    }
}

internal static class VmPalette
{
    private static readonly (string Bg, string Fg)[] Palette =
    {
        ("#EEF0FF", "#4338CA"), ("#FFF0EC", "#C2410C"), ("#E6F7F0", "#087A54"),
        ("#FFF4E5", "#B45309"), ("#F3E8FF", "#7E22CE"), ("#E8F2FF", "#1D4ED8")
    };

    public static (Brush Bg, Brush Fg) ForId(string id, bool soft = false)
    {
        var hash = 0;
        foreach (var c in id) hash = unchecked(hash * 31 + c);
        var pair = Palette[Math.Abs(hash) % Palette.Length];
        if (soft) return (Ui.Brush("#F5F3EF"), Ui.Brush(pair.Fg));
        return (Ui.Brush(pair.Bg), Ui.Brush(pair.Fg));
    }
}
