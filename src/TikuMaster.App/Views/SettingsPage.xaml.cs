using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TikuMaster.App.Helpers;
using TikuMaster.App.Services;
using TikuMaster.Core.Ai;
using TikuMaster.Core.Integrations;
using TikuMaster.Core.Models;
using TikuMaster.Core.Notifications;

namespace TikuMaster.App.Views;

public partial class SettingsPage : UserControl
{
    private readonly AppServices _services;
    private readonly Dictionary<string, PlatformEditor> _platformEditors = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ScenarioEditor> _scenarioEditors = new();

    private sealed class PlatformEditor
    {
        public PlatformDescriptor Descriptor = null!;
        public PlatformConfig Config = null!;
        public CheckBox Enabled = null!;
        public Dictionary<string, FrameworkElement> Fields = new();
        public TextBlock Status = null!;
    }

    private sealed class ScenarioEditor
    {
        public INotificationScenario Scenario = null!;
        public CheckBox Enabled = null!;
        public TextBox Targets = null!;
    }

    public SettingsPage(AppServices services)
    {
        InitializeComponent();
        _services = services;
        LoadAll();
    }

    private void LoadAll()
    {
        _services.Store.EnsurePlatformConfigs(_services.Platforms.Descriptors);
        _services.ReloadIntegrationSettings();
        LoadAiConfig();
        BuildPlatformEditors();
        LoadNotificationConfig();
        RefreshLogs();
        AiStatusText.Text = string.Empty;
        NotifyStatusText.Text = string.Empty;
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        LoadAll();
        _services.Host.ShowToast("已重新加载集成配置");
    }

    // ───────────────────────── AI 判题配置 ─────────────────────────

    private void LoadAiConfig()
    {
        var config = _services.Store.GetAiGradingConfig();
        AiEnabledCheck.IsChecked = config.Enabled;
        AiModeCombo.SelectedIndex = config.Mode == AiGradingMode.OpenAiCompatible ? 1 : 0;
        AiEndpointBox.Text = config.Endpoint;
        AiApiKeyBox.Password = config.ApiKey;
        AiModelBox.Text = config.Model;
        AiTimeoutBox.Text = config.TimeoutSeconds.ToString("0.##", CultureInfo.InvariantCulture);
        AiRetriesBox.Text = config.MaxRetries.ToString();
        AiConfidenceBox.Text = config.MinimumConfidence.ToString("0.##", CultureInfo.InvariantCulture);
        AiSubjectiveCheck.IsChecked = config.UseAiForSubjective;
        UpdateAiPanelVisibility();
    }

    private void AiMode_Changed(object sender, SelectionChangedEventArgs e) => UpdateAiPanelVisibility();

    private void UpdateAiPanelVisibility()
    {
        if (AiApiPanel is null) return;
        AiApiPanel.Visibility = AiModeCombo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private AiGradingConfig BuildAiConfigFromUi()
    {
        var existing = _services.Store.GetAiGradingConfig();
        return new AiGradingConfig
        {
            Enabled = AiEnabledCheck.IsChecked == true,
            Mode = AiModeCombo.SelectedIndex == 1 ? AiGradingMode.OpenAiCompatible : AiGradingMode.RuleBased,
            Endpoint = AiEndpointBox.Text.Trim(),
            ApiKey = AiApiKeyBox.Password.Trim(),
            Model = AiModelBox.Text.Trim(),
            TimeoutSeconds = ParseDouble(AiTimeoutBox.Text, 8, 0.5, 120),
            MaxRetries = (int)ParseDouble(AiRetriesBox.Text, 1, 0, 5),
            RetryBaseDelayMs = existing.RetryBaseDelayMs,
            UseAiForSubjective = AiSubjectiveCheck.IsChecked == true,
            UseAiForObjective = existing.UseAiForObjective,
            MinimumConfidence = ParseDouble(AiConfidenceBox.Text, 0.5, 0, 1)
        };
    }

    private void SaveAiConfig(bool showToast)
    {
        _services.Store.SaveAiGradingConfig(BuildAiConfigFromUi());
        _services.ReloadIntegrationSettings();
        if (showToast)
        {
            AiStatusText.Foreground = Ui.Brush("#087A54");
            AiStatusText.Text = "AI 判题配置已保存。";
            _services.Host.ShowToast("AI 判题配置已保存");
        }
    }

    private void SaveAi_Click(object sender, RoutedEventArgs e) => SaveAiConfig(true);

    private async void TestAi_Click(object sender, RoutedEventArgs e)
    {
        SaveAiConfig(false);
        TestAiButton.IsEnabled = false;
        AiStatusText.Foreground = Ui.Brush("#4F46E5");
        AiStatusText.Text = "正在测试判题...";
        try
        {
            var question = new Question
            {
                Id = "settings-test",
                Number = 1,
                Type = QuestionType.ShortAnswer,
                Stem = "简述计算机病毒的主要特点与防护措施。",
                ReferenceAnswer = "计算机病毒具有传染性、潜伏性和破坏性，可以安装杀毒软件并定期备份数据。",
                Keywords = new List<string> { "传染性", "潜伏性", "破坏性", "杀毒软件", "定期备份", "安全补丁" },
                Score = 9
            };
            var answer = "计算机病毒具有传染性、潜伏性和破坏性，可以安装杀毒软件并定期备份数据。";
            var config = _services.AiGrader.Config;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(2, config.TimeoutSeconds + 2)));
            var sw = Stopwatch.StartNew();
            var result = await _services.AiGrader.TestGradeAsync(question, answer, cts.Token);
            sw.Stop();

            var providerLabel = result.UsedAi ? "AI 语义判题" : result.GradingProvider == "rule-fallback" ? "规则回退" : "本地规则";
            var text = $"判题完成（{providerLabel}，{sw.ElapsedMilliseconds} ms）：得分 {Ui.Score(result.EarnedScore)} / {Ui.Score(result.MaxScore)}。{result.Feedback}";
            if (!string.IsNullOrWhiteSpace(result.FallbackError)) text += $"\n回退原因：{result.FallbackError}";
            AiStatusText.Foreground = Ui.Brush(result.UsedAi ? "#087A54" : "#4F46E5");
            AiStatusText.Text = text;
        }
        catch (Exception ex)
        {
            AiStatusText.Foreground = Ui.Brush("#B91C1C");
            AiStatusText.Text = "测试失败：" + ex.Message;
        }
        finally
        {
            TestAiButton.IsEnabled = true;
        }
    }

    // ───────────────────────── 社交平台配置 ─────────────────────────

    private void BuildPlatformEditors()
    {
        PlatformsPanel.Children.Clear();
        _platformEditors.Clear();

        foreach (var descriptor in _services.Platforms.Descriptors)
        {
            var config = _services.Store.GetPlatformConfig(descriptor.PlatformId);
            if (config is null)
            {
                config = IntegrationDefaults.CreateConfig(descriptor);
                _services.Store.SavePlatformConfig(config);
            }

            var editor = new PlatformEditor { Descriptor = descriptor, Config = config };
            var card = new Border
            {
                Background = Ui.Brush("#FAF8F5"),
                BorderBrush = Ui.Brush("#E8E4DC"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16, 14, 16, 14),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var root = new StackPanel();

            var header = new Grid();
            var titleStack = new StackPanel { Margin = new Thickness(0, 0, 80, 0) };
            titleStack.Children.Add(new TextBlock
            {
                Text = descriptor.DisplayName,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Brush("#151922")
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = descriptor.Description,
                FontSize = 12,
                Foreground = Ui.Brush("#7B8291"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });
            header.Children.Add(titleStack);

            var enabled = new CheckBox
            {
                Content = "启用",
                IsChecked = config.Enabled,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Right,
                Foreground = Ui.Brush("#3A4150"),
                FontSize = 13
            };
            editor.Enabled = enabled;
            header.Children.Add(enabled);
            root.Children.Add(header);

            var fieldsGrid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var rowCount = (descriptor.Fields.Count + 1) / 2;
            for (var r = 0; r < rowCount; r++)
                fieldsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (var i = 0; i < descriptor.Fields.Count; i++)
            {
                var field = descriptor.Fields[i];
                var cell = new StackPanel { Margin = new Thickness(0, i >= 2 ? 12 : 0, 0, 0) };
                cell.Children.Add(new TextBlock
                {
                    Text = field.Label,
                    FontSize = 11.5,
                    Foreground = Ui.Brush("#7B8291"),
                    Margin = new Thickness(0, 0, 0, 5)
                });

                FrameworkElement input;
                if (field.Secret)
                {
                    input = new PasswordBox
                    {
                        Height = 36,
                        Padding = new Thickness(10, 7, 10, 7),
                        FontSize = 12.5,
                        Background = Ui.Brush("#FCFBF9"),
                        BorderBrush = Ui.Brush("#E8E4DC"),
                        BorderThickness = new Thickness(1),
                        VerticalContentAlignment = VerticalAlignment.Center,
                        Password = config.Get(field.Key)
                    };
                }
                else
                {
                    var textBox = new TextBox
                    {
                        Height = 36,
                        Padding = new Thickness(10, 7, 10, 7),
                        FontSize = 12.5,
                        VerticalContentAlignment = VerticalAlignment.Center,
                        Text = config.Get(field.Key)
                    };
                    if (TryFindResource("InputTextBox") is Style inputStyle) textBox.Style = inputStyle;
                    if (!string.IsNullOrEmpty(field.Placeholder)) textBox.ToolTip = field.Placeholder;
                    input = textBox;
                }
                cell.Children.Add(input);
                if (!string.IsNullOrEmpty(field.Hint))
                {
                    cell.Children.Add(new TextBlock
                    {
                        Text = field.Hint,
                        FontSize = 10.5,
                        Foreground = Ui.Brush("#A6ABB6"),
                        Margin = new Thickness(0, 3, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    });
                }

                editor.Fields[field.Key] = input;
                Grid.SetRow(cell, i / 2);
                Grid.SetColumn(cell, (i % 2) * 2);
                fieldsGrid.Children.Add(cell);
            }
            root.Children.Add(fieldsGrid);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            var saveButton = new Button
            {
                Content = "保存配置",
                Style = (Style)FindResource("PrimaryButton"),
                Height = 34,
                Padding = new Thickness(14, 0, 14, 0),
                FontSize = 12.5
            };
            saveButton.Click += (_, _) => SavePlatformEditor(editor, true);
            var testButton = new Button
            {
                Content = "测试连接",
                Style = (Style)FindResource("SecondaryButton"),
                Height = 34,
                Padding = new Thickness(14, 0, 14, 0),
                FontSize = 12.5,
                Margin = new Thickness(8, 0, 0, 0)
            };
            testButton.Click += async (_, _) => await TestPlatformConnectionAsync(editor, testButton);
            var sendButton = new Button
            {
                Content = "发送测试消息",
                Style = (Style)FindResource("SecondaryButton"),
                Height = 34,
                Padding = new Thickness(14, 0, 14, 0),
                FontSize = 12.5,
                Margin = new Thickness(8, 0, 0, 0)
            };
            sendButton.Click += async (_, _) => await SendPlatformTestAsync(editor, sendButton);
            actions.Children.Add(saveButton);
            actions.Children.Add(testButton);
            actions.Children.Add(sendButton);
            root.Children.Add(actions);

            var status = new TextBlock
            {
                FontSize = 11.5,
                Foreground = Ui.Brush("#4F46E5"),
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            editor.Status = status;
            root.Children.Add(status);

            card.Child = root;
            PlatformsPanel.Children.Add(card);
            _platformEditors[descriptor.PlatformId] = editor;
        }
    }

    private static string ReadField(FrameworkElement element)
    {
        return element switch
        {
            PasswordBox passwordBox => passwordBox.Password.Trim(),
            TextBox textBox => textBox.Text.Trim(),
            _ => string.Empty
        };
    }

    private static void ApplyPlatformEditor(PlatformEditor editor)
    {
        editor.Config.Enabled = editor.Enabled.IsChecked == true;
        foreach (var field in editor.Descriptor.Fields)
        {
            if (editor.Fields.TryGetValue(field.Key, out var control))
                editor.Config.Set(field.Key, ReadField(control));
        }
    }

    private void SavePlatformEditor(PlatformEditor editor, bool showToast)
    {
        ApplyPlatformEditor(editor);
        _services.Store.SavePlatformConfig(editor.Config);
        _services.ReloadIntegrationSettings();
        if (showToast)
        {
            SetPlatformStatus(editor, "配置已保存。", false);
            _services.Host.ShowToast($"已保存 {editor.Descriptor.DisplayName} 配置");
        }
    }

    private static void SetPlatformStatus(PlatformEditor editor, string message, bool isError)
    {
        editor.Status.Foreground = Ui.Brush(isError ? "#B91C1C" : "#087A54");
        editor.Status.Text = message;
    }

    private async Task TestPlatformConnectionAsync(PlatformEditor editor, Button button)
    {
        SavePlatformEditor(editor, false);
        var platform = _services.Platforms.Get(editor.Descriptor.PlatformId);
        if (platform is null)
        {
            SetPlatformStatus(editor, "未找到平台实现", true);
            return;
        }
        button.IsEnabled = false;
        editor.Status.Foreground = Ui.Brush("#4F46E5");
        editor.Status.Text = "正在测试连接...";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var result = await platform.TestConnectionAsync(editor.Config, cts.Token);
            var elapsed = result.ElapsedMs > 0 ? $"（{result.ElapsedMs} ms）" : string.Empty;
            SetPlatformStatus(editor, (result.Success ? "连接成功：" : "连接失败：") + result.Message + elapsed, !result.Success);
        }
        catch (Exception ex)
        {
            SetPlatformStatus(editor, "测试异常：" + ex.Message, true);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async Task SendPlatformTestAsync(PlatformEditor editor, Button button)
    {
        SavePlatformEditor(editor, false);
        var platform = _services.Platforms.Get(editor.Descriptor.PlatformId);
        if (platform is null)
        {
            SetPlatformStatus(editor, "未找到平台实现", true);
            return;
        }
        button.IsEnabled = false;
        editor.Status.Foreground = Ui.Brush("#4F46E5");
        editor.Status.Text = "正在发送测试消息...";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var result = await platform.SendAsync(editor.Config, new OutboundMessage
            {
                Title = "知答 QuizKit 测试消息",
                Content = "这是一条来自知答 QuizKit 的测试消息，用于验证平台发送链路。"
            }, cts.Token);
            if (result.Success)
                SetPlatformStatus(editor, $"发送成功（{result.ElapsedMs} ms）{(string.IsNullOrEmpty(result.PlatformMessageId) ? string.Empty : "，消息 ID：" + result.PlatformMessageId)}", false);
            else
                SetPlatformStatus(editor, $"发送失败：{result.Error}", true);
        }
        catch (Exception ex)
        {
            SetPlatformStatus(editor, "发送异常：" + ex.Message, true);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    // ───────────────────────── 通知配置 ─────────────────────────

    private void LoadNotificationConfig()
    {
        var settings = _services.Store.GetNotificationSettings();
        NotifyEnabledCheck.IsChecked = settings.Enabled;
        NotifyAttemptsBox.Text = settings.MaxAttempts.ToString();
        NotifyDelayBox.Text = settings.RetryBaseDelayMs.ToString();
        BuildScenarioEditors(settings);
    }

    private void BuildScenarioEditors(NotificationSettings settings)
    {
        ScenariosPanel.Children.Clear();
        _scenarioEditors.Clear();

        foreach (var scenario in _services.Scenarios.All.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            var subscription = settings.GetSubscription(scenario.Key);
            var editor = new ScenarioEditor { Scenario = scenario };

            var border = new Border
            {
                Background = Ui.Brush("#FAF8F5"),
                BorderBrush = Ui.Brush("#E8E4DC"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });

            var left = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            var enabled = new CheckBox
            {
                Content = scenario.DisplayName,
                IsChecked = subscription.Enabled,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Brush("#151922")
            };
            editor.Enabled = enabled;
            left.Children.Add(enabled);
            left.Children.Add(new TextBlock
            {
                Text = scenario.Description,
                FontSize = 11.5,
                Foreground = Ui.Brush("#7B8291"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });
            left.Children.Add(new TextBlock
            {
                Text = $"场景标识：{scenario.Key}",
                FontSize = 10.5,
                Foreground = Ui.Brush("#A6ABB6"),
                Margin = new Thickness(0, 3, 0, 0)
            });
            grid.Children.Add(left);

            var targets = new TextBox
            {
                Height = 34,
                Padding = new Thickness(9, 6, 9, 6),
                FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Text = string.Join(", ", subscription.PlatformIds),
                ToolTip = "目标平台标识（如 telegram, qq, wechat），留空表示全部已启用平台"
            };
            if (TryFindResource("InputTextBox") is Style inputStyle) targets.Style = inputStyle;
            editor.Targets = targets;
            Grid.SetColumn(targets, 1);
            grid.Children.Add(targets);

            border.Child = grid;
            ScenariosPanel.Children.Add(border);
            _scenarioEditors.Add(editor);
        }
    }

    private void SaveNotifyConfig(bool showToast)
    {
        var settings = new NotificationSettings
        {
            Enabled = NotifyEnabledCheck.IsChecked == true,
            MaxAttempts = (int)ParseDouble(NotifyAttemptsBox.Text, 3, 1, 10),
            RetryBaseDelayMs = (int)ParseDouble(NotifyDelayBox.Text, 300, 0, 60000),
            Scenarios = new Dictionary<string, ScenarioSubscription>(StringComparer.OrdinalIgnoreCase)
        };
        foreach (var editor in _scenarioEditors)
        {
            settings.Scenarios[editor.Scenario.Key] = new ScenarioSubscription
            {
                Enabled = editor.Enabled.IsChecked == true,
                PlatformIds = ParseTargets(editor.Targets.Text)
            };
        }
        _services.Store.SaveNotificationSettings(settings);
        _services.ReloadIntegrationSettings();
        if (showToast)
        {
            NotifyStatusText.Foreground = Ui.Brush("#087A54");
            NotifyStatusText.Text = "通知配置已保存。";
            _services.Host.ShowToast("通知配置已保存");
        }
    }

    private void SaveNotify_Click(object sender, RoutedEventArgs e) => SaveNotifyConfig(true);

    private void RefreshLogs_Click(object sender, RoutedEventArgs e) => RefreshLogs();

    private async void SendCustom_Click(object sender, RoutedEventArgs e)
    {
        var content = CustomContentBox.Text.Trim();
        if (content.Length == 0)
        {
            _services.Host.ShowToast("请先填写自定义消息正文", true);
            return;
        }
        var title = string.IsNullOrWhiteSpace(CustomTitleBox.Text) ? "自定义消息通知" : CustomTitleBox.Text.Trim();
        var severity = (NotificationSeverity)Math.Clamp(CustomSeverityCombo.SelectedIndex, 0, 3);
        var targets = ParseTargets(CustomTargetsBox.Text);

        SaveNotifyConfig(false);
        SendCustomButton.IsEnabled = false;
        NotifyStatusText.Foreground = Ui.Brush("#4F46E5");
        NotifyStatusText.Text = "正在发送...";
        try
        {
            var options = targets.Count > 0 ? new NotificationPublishOptions { TargetPlatformIds = targets } : null;
            var result = await _services.Notifications.NotifyCustomAsync(title, content, severity, options);
            if (result.Skipped)
            {
                NotifyStatusText.Foreground = Ui.Brush("#B45309");
                NotifyStatusText.Text = "未发送：" + result.SkipReason;
            }
            else if (result.AllSucceeded)
            {
                NotifyStatusText.Foreground = Ui.Brush("#087A54");
                NotifyStatusText.Text = $"发送成功：{result.SuccessCount} 个平台已送达";
            }
            else
            {
                NotifyStatusText.Foreground = Ui.Brush("#B91C1C");
                var errors = string.Join("；", result.Deliveries.Where(d => !d.Success).Select(d => $"{d.PlatformId}: {d.Error}"));
                NotifyStatusText.Text = $"部分发送失败：成功 {result.SuccessCount}，失败 {result.FailureCount}（{errors}）";
            }
            RefreshLogs();
        }
        catch (Exception ex)
        {
            NotifyStatusText.Foreground = Ui.Brush("#B91C1C");
            NotifyStatusText.Text = "发送异常：" + ex.Message;
        }
        finally
        {
            SendCustomButton.IsEnabled = true;
        }
    }

    private void RefreshLogs()
    {
        LogsPanel.Children.Clear();
        var logs = _services.Store.NotificationLog.Take(20).ToList();
        if (logs.Count == 0)
        {
            LogsPanel.Children.Add(new TextBlock
            {
                Text = "暂无投递记录。启用平台并发送通知后，这里会显示每次投递的结果。",
                FontSize = 12,
                Foreground = Ui.Brush("#A6ABB6"),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (var log in logs)
        {
            var border = new Border
            {
                Background = Ui.Brush("#FAF8F5"),
                BorderBrush = Ui.Brush("#E8E4DC"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badge = new Border
            {
                Background = Ui.Brush(log.Success ? "#E6F7F0" : "#FDECEE"),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            badge.Child = new TextBlock
            {
                Text = log.Success ? "成功" : "失败",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Brush(log.Success ? "#087A54" : "#B91C1C")
            };
            grid.Children.Add(badge);

            var info = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
            info.Children.Add(new TextBlock
            {
                Text = $"{(string.IsNullOrWhiteSpace(log.Title) ? "通知消息" : log.Title)} · {log.PlatformId}",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Brush("#151922"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var detail = $"场景 {log.ScenarioKey} · 尝试 {log.Attempts} 次 · 耗时 {log.ElapsedMs} ms";
            if (!string.IsNullOrWhiteSpace(log.Error)) detail += $" · {log.Error}";
            info.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 11,
                Foreground = Ui.Brush(log.Success ? "#7B8291" : "#B91C1C"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var time = new TextBlock
            {
                Text = Ui.ToLocal(log.CreatedAtUtc).ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                FontSize = 11,
                Foreground = Ui.Brush("#A6ABB6"),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(10, 0, 0, 0)
            };
            Grid.SetColumn(time, 2);
            grid.Children.Add(time);

            border.Child = grid;
            LogsPanel.Children.Add(border);
        }
    }

    // ───────────────────────── 工具 ─────────────────────────

    private static double ParseDouble(string? text, double fallback, double min, double max)
    {
        if (!double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            value = fallback;
        if (double.IsNaN(value) || double.IsInfinity(value)) value = fallback;
        return Math.Clamp(value, min, max);
    }

    private static List<string> ParseTargets(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();
        return text.Split(new[] { ',', '，', ';', '；', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
