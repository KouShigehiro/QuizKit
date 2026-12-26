using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using TikuMaster.App.Helpers;

namespace TikuMaster.App.ViewModels;

public sealed class HistoryItemVm
{
    public string ReportId { get; init; } = string.Empty;
    public string BankId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string GradeLabel { get; init; } = string.Empty;
    public Brush GradeBg { get; init; } = Ui.Brush("#EEF0FF");
    public Brush GradeFg { get; init; } = Ui.Brush("#4338CA");
    public Brush RingBrush { get; init; } = Ui.Brush("#4F46E5");
    public double Score { get; init; }
    public double MaxScore { get; init; } = 100;
    public string ScoreText { get; init; } = "0";
    public string MetaText { get; init; } = string.Empty;
    public string DetailText { get; init; } = string.Empty;
    public Visibility RetryVisibility { get; init; } = Visibility.Visible;
    public Visibility DeletedVisibility { get; init; } = Visibility.Collapsed;
}

public sealed class HistoryPageVm : ObservableObject
{
    public ObservableCollection<HistoryItemVm> Items { get; } = new();

    private string _subtitle = string.Empty;
    public string Subtitle { get => _subtitle; set => SetProperty(ref _subtitle, value); }

    private string _countText = "0";
    public string CountText { get => _countText; set => SetProperty(ref _countText, value); }

    private string _averageRateText = "—";
    public string AverageRateText { get => _averageRateText; set => SetProperty(ref _averageRateText, value); }

    private string _bestRateText = "—";
    public string BestRateText { get => _bestRateText; set => SetProperty(ref _bestRateText, value); }

    private string _totalTimeText = "0 秒";
    public string TotalTimeText { get => _totalTimeText; set => SetProperty(ref _totalTimeText, value); }

    private Visibility _listVisibility = Visibility.Collapsed;
    public Visibility ListVisibility { get => _listVisibility; set => SetProperty(ref _listVisibility, value); }

    private Visibility _emptyVisibility = Visibility.Visible;
    public Visibility EmptyVisibility { get => _emptyVisibility; set => SetProperty(ref _emptyVisibility, value); }

    private Visibility _clearVisibility = Visibility.Collapsed;
    public Visibility ClearVisibility { get => _clearVisibility; set => SetProperty(ref _clearVisibility, value); }

    private Visibility _summaryVisibility = Visibility.Collapsed;
    public Visibility SummaryVisibility { get => _summaryVisibility; set => SetProperty(ref _summaryVisibility, value); }
}
