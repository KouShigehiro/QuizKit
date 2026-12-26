using System.Windows.Media;
using TikuMaster.App.Helpers;
using TikuMaster.Core.Models;

namespace TikuMaster.App.ViewModels;

/// <summary>题组导航标签：一个标签对应一个独立的题组模块（每组最多 50 题）。</summary>
public sealed class BatchChipVm : ObservableObject
{
    public int Index { get; init; }
    public string Label { get; init; } = string.Empty;
    public string ToolTip { get; init; } = string.Empty;

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class PreviewItemVm
{
    public string IndexText { get; init; } = "01";
    public string TypeName { get; init; } = string.Empty;
    public string ScoreText { get; init; } = string.Empty;
    public Brush TypeBg { get; init; } = Ui.Brush("#EEF0FF");
    public Brush TypeFg { get; init; } = Ui.Brush("#4338CA");
    public string Stem { get; init; } = string.Empty;
    public string OptionsText { get; init; } = string.Empty;
    public bool HasOptions => !string.IsNullOrWhiteSpace(OptionsText);
    public string AnswerText { get; init; } = string.Empty;
    public string KeywordsText { get; init; } = string.Empty;
    public bool HasKeywords => !string.IsNullOrWhiteSpace(KeywordsText);
    public string AnalysisText { get; init; } = string.Empty;
    public bool HasAnalysis => !string.IsNullOrWhiteSpace(AnalysisText);

    /// <summary>伪随机变式说明（仅在启用伪随机时显示）。</summary>
    public string VariantNote { get; init; } = string.Empty;
    public bool HasVariantNote => !string.IsNullOrWhiteSpace(VariantNote);

    /// <summary>单题独立种子模式下显示种子输入框。</summary>
    public bool ShowSeedEditor { get; init; }

    /// <summary>当前题目在源题库中的原始引用（用于回写单题种子）。</summary>
    public Question SourceQuestion { get; init; } = null!;

    /// <summary>单题种子文本；留空表示按题目自动派生。</summary>
    public string SeedText { get; set; } = string.Empty;
}
