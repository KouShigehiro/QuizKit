using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TikuMaster.App.Helpers;
using TikuMaster.App.Services;
using TikuMaster.App.Views;
using TikuMaster.Core.Storage;

namespace TikuMaster.App;

public partial class MainWindow : Window, INavigationHost
{
    private readonly AppStore _store;
    private readonly AppServices _services;
    private readonly DispatcherTimer _toastTimer;
    private bool _initialised;
    private bool _booted;
    private bool _suppressNav;

    private bool _dialogOpen;
    private TaskCompletionSource<bool>? _dialogTcs;

    private int _toastGeneration;

    public MainWindow()
    {
        InitializeComponent();

        _store = new AppStore();
        _services = new AppServices(_store, this);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            HideToast();
        };

        SmoothScroll.Attach(this);
        _initialised = true;
        Loaded += OnLoaded;
        StateChanged += (_, _) => UpdateMaxGlyph();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_booted) return;
        _booted = true;

        // 支持从命令行/文件关联直接打开 .docx 进入导入预览
        var startupFile = Environment.GetCommandLineArgs()
            .Skip(1)
            .FirstOrDefault(arg => arg.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(arg));
        if (startupFile is not null)
            Navigate("import", startupFile);
        else
            Navigate("library");

        if (!string.IsNullOrWhiteSpace(_store.LoadWarning))
        {
            _ = AlertAsync("本地数据已自动恢复", _store.LoadWarning + "\n\n损坏的数据文件已自动备份，程序已使用全新的本地存储继续运行。");
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        if (PageHost.Children.Count > 0 && PageHost.Children[0] is ILeavingAware leaving)
            leaving.OnLeaving();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_dialogOpen)
        {
            if (e.Key == Key.Escape) CloseDialog(false);
            else if (e.Key == Key.Enter) CloseDialog(true);
            e.Handled = true;
            return;
        }

        if (PageHost.Children.Count > 0 && PageHost.Children[0] is IKeyHandler handler && handler.HandlePreviewKey(e))
            return;

        base.OnPreviewKeyDown(e);
    }

    // ───────────────────────── 窗口控制 ─────────────────────────

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); }
            catch (InvalidOperationException) { /* 忽略拖拽过程中的异常 */ }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void UpdateMaxGlyph()
    {
        MaxGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    // ───────────────────────── 页面导航 ─────────────────────────

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressNav || !_initialised) return;
        if (ReferenceEquals(sender, LibraryNav)) Navigate("library");
        else if (ReferenceEquals(sender, ImportNav)) Navigate("import");
        else if (ReferenceEquals(sender, HistoryNav)) Navigate("history");
        else if (ReferenceEquals(sender, SettingsNav)) Navigate("settings");
        else if (ReferenceEquals(sender, GuideNav)) Navigate("guide");
    }

    public void Navigate(string page, object? parameter = null)
    {
        if (!_initialised || _dialogOpen) return;
        if (PageHost.Children.Count > 0 && PageHost.Children[0] is ILeavingAware leaving)
            leaving.OnLeaving();

        if (page == "import" && parameter is null && PageHost.Children.Count > 0 && PageHost.Children[0] is ImportPage)
            return;

        FrameworkElement next;
        RadioButton navTarget;

        switch (page)
        {
            case "import":
            {
                var importPage = new ImportPage(_services);
                next = importPage;
                navTarget = ImportNav;
                if (parameter is string filePath && !string.IsNullOrWhiteSpace(filePath))
                {
                    importPage.Loaded += (_, _) => _ = importPage.LoadFileAsync(filePath);
                }
                break;
            }
            case "quiz" when parameter is string bankId && bankId.Length > 0:
                next = new QuizPage(_services, bankId);
                navTarget = LibraryNav;
                break;
            case "report" when parameter is ReportNavigation reportNav:
                next = new ReportPage(_services, reportNav);
                navTarget = reportNav.FromHistory ? HistoryNav : LibraryNav;
                break;
            case "history":
                next = new HistoryPage(_services);
                navTarget = HistoryNav;
                break;
            case "settings":
                next = new SettingsPage(_services);
                navTarget = SettingsNav;
                break;
            case "guide":
                next = new GuidePage();
                navTarget = GuideNav;
                break;
            default:
                next = new LibraryPage(_services);
                navTarget = LibraryNav;
                break;
        }

        _suppressNav = true;
        navTarget.IsChecked = true;
        _suppressNav = false;

        PageHost.Children.Clear();
        PageHost.Children.Add(next);
        PlayPageEntrance();
    }

    private void PlayPageEntrance()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        PageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease });
        PageTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
    }

    // ───────────────────────── Toast ─────────────────────────

    public void ShowToast(string message, bool isError = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => ShowToast(message, isError));
            return;
        }

        _toastGeneration++;
        _toastTimer.Stop();
        _toastTimer.Start();

        ToastText.Text = message;
        ToastDot.Fill = Ui.Brush(isError ? "#F87171" : "#34D399");
        ToastBorder.Visibility = Visibility.Visible;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ToastBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        ToastTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease });
    }

    private void HideToast()
    {
        var generation = ++_toastGeneration;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200));
        fade.Completed += (_, _) =>
        {
            if (generation != _toastGeneration || _toastTimer.IsEnabled) return;
            ToastBorder.Visibility = Visibility.Collapsed;
            ToastBorder.BeginAnimation(OpacityProperty, null);
        };
        ToastBorder.BeginAnimation(OpacityProperty, fade);
    }

    // ───────────────────────── 模态弹窗 ─────────────────────────

    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "确定", string cancelText = "取消", bool danger = false)
    {
        return ShowDialogAsync(title, message, confirmText, cancelText, showCancel: true, danger);
    }

    public Task AlertAsync(string title, string message, string buttonText = "知道了")
    {
        return ShowDialogAsync(title, message, buttonText, string.Empty, showCancel: false, danger: false);
    }

    private Task<bool> ShowDialogAsync(string title, string message, string confirmText, string cancelText, bool showCancel, bool danger)
    {
        if (!Dispatcher.CheckAccess())
            return Dispatcher.InvokeAsync(() => ShowDialogAsync(title, message, confirmText, cancelText, showCancel, danger)).Task.Unwrap();
        if (_dialogOpen) return Task.FromResult(false);

        _dialogOpen = true;
        _dialogTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        DialogTitle.Text = title;
        DialogMessage.Text = message;
        DialogConfirmButton.Content = confirmText;
        DialogConfirmButton.Style = (Style)FindResource(danger ? "DangerButton" : "PrimaryButton");
        DialogCancelButton.Content = cancelText;
        DialogCancelButton.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;
        DialogCancelButton.Margin = showCancel ? new Thickness(0, 0, 9, 0) : new Thickness(0);
        DialogIconBadge.Background = Ui.Brush(danger ? "#FDECEE" : "#EEF0FF");
        DialogIcon.Stroke = Ui.Brush(danger ? "#DC3545" : "#4F46E5");

        DialogOverlay.Visibility = Visibility.Visible;
        DialogOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        DialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        DialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });

        return _dialogTcs.Task;
    }

    private void DialogConfirm_Click(object sender, RoutedEventArgs e) => CloseDialog(true);

    private void DialogCancel_Click(object sender, RoutedEventArgs e) => CloseDialog(false);

    private void CloseDialog(bool result)
    {
        if (!_dialogOpen) return;
        _dialogOpen = false;
        DialogOverlay.Visibility = Visibility.Collapsed;
        var tcs = _dialogTcs;
        _dialogTcs = null;
        tcs?.TrySetResult(result);
    }
}
