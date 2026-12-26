using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using TikuMaster.App.Helpers;

namespace TikuMaster.App.ViewModels;

public sealed class QuizOptionVm : ObservableObject
{
    public string Label { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public bool IsMulti { get; init; }
    public Action? OnSelectionChanged { get; set; }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value)) OnSelectionChanged?.Invoke();
        }
    }
}

public sealed class BlankInputVm : ObservableObject
{
    public string Label { get; init; } = "答案";
    public Action? OnChanged { get; set; }

    private string _text = string.Empty;
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty)) OnChanged?.Invoke();
        }
    }
}

public sealed class CurrentQuestionVm
{
    public string TypeName { get; init; } = string.Empty;
    public string NumberLabel { get; init; } = string.Empty;
    public string ScoreLabel { get; init; } = string.Empty;
    public Brush TypeBg { get; init; } = Ui.Brush("#EEF0FF");
    public Brush TypeFg { get; init; } = Ui.Brush("#4338CA");
    public string Stem { get; init; } = string.Empty;
    public bool IsMultiple { get; init; }
    public bool IsSingleLike { get; init; }
    public bool IsChoice => IsMultiple || IsSingleLike;
    public bool IsFill { get; init; }
    public bool IsShort { get; init; }
    public string ShortHint { get; init; } = string.Empty;
    public string ShortAnswerText { get; init; } = string.Empty;
    public ObservableCollection<QuizOptionVm> Options { get; } = new();
    public ObservableCollection<BlankInputVm> Blanks { get; } = new();
}

public sealed class QuizNavItemVm : ObservableObject
{
    public int Index { get; init; }
    public string Label => (Index + 1).ToString();

    private Brush _background = Ui.Brush("#F7F5F1");
    public Brush Background { get => _background; set => SetProperty(ref _background, value); }

    private Brush _foreground = Ui.Brush("#7B8291");
    public Brush Foreground { get => _foreground; set => SetProperty(ref _foreground, value); }

    private Brush _borderBrush = Ui.Brush("#ECE9E3");
    public Brush BorderBrush { get => _borderBrush; set => SetProperty(ref _borderBrush, value); }

    private Visibility _markDotVisibility = Visibility.Collapsed;
    public Visibility MarkDotVisibility { get => _markDotVisibility; set => SetProperty(ref _markDotVisibility, value); }

    private Brush _markDotBrush = Ui.Brush("#F59E0B");
    public Brush MarkDotBrush { get => _markDotBrush; set => SetProperty(ref _markDotBrush, value); }

    private string _toolTip = string.Empty;
    public string ToolTip { get => _toolTip; set => SetProperty(ref _toolTip, value); }
}

public sealed class QuizPageVm : ObservableObject
{
    public ObservableCollection<QuizNavItemVm> NavItems { get; } = new();

    private CurrentQuestionVm _current = new();
    public CurrentQuestionVm Current { get => _current; set => SetProperty(ref _current, value); }

    private string _bankTitle = string.Empty;
    public string BankTitle { get => _bankTitle; set => SetProperty(ref _bankTitle, value); }

    private string _timerText = "00:00";
    public string TimerText { get => _timerText; set => SetProperty(ref _timerText, value); }

    private string _progressFractionText = string.Empty;
    public string ProgressFractionText { get => _progressFractionText; set => SetProperty(ref _progressFractionText, value); }

    private string _answeredText = string.Empty;
    public string AnsweredText { get => _answeredText; set => SetProperty(ref _answeredText, value); }

    private double _progressPercent;
    public double ProgressPercent { get => _progressPercent; set => SetProperty(ref _progressPercent, value); }

    private string _nextButtonText = "下一题";
    public string NextButtonText { get => _nextButtonText; set => SetProperty(ref _nextButtonText, value); }
}
