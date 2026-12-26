using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TikuMaster.App.Helpers;

/// <summary>
/// 触控板 / 鼠标滚轮平滑滚动控制器。
/// 将离散滚轮与精密触控板的小粒度增量统一换算为像素目标位移，
/// 以短时平滑插值驱动 ScrollViewer，消除小增量丢失、跳动和卡顿，
/// 同时支持 Shift 横向滚动、横向控件滚轮滚动，并自动兼容虚拟化列表与窗口内文本框。
/// </summary>
public static class SmoothScroll
{
    private static readonly ConditionalWeakTable<Window, Controller> Controllers = new();

    public static void Attach(Window window)
    {
        if (Controllers.TryGetValue(window, out _)) return;
        Controllers.Add(window, new Controller(window));
    }

    private sealed class Controller
    {
        private const double PixelPerWheelUnit = 0.78;
        private const double PrecisionTouchpadFactor = 0.92;
        private const double HorizontalFactor = 0.82;
        private const double ItemWheelLines = 3.0;
        private const double Interpolation = 0.44;
        private const double SettleEpsilon = 0.45;
        private const double ExternalChangeThreshold = 3.0;

        private readonly Window _window;
        private readonly DispatcherTimer _timer;
        private readonly Dictionary<ScrollViewer, ScrollState> _states = new();

        public Controller(Window window)
        {
            _window = window;
            _timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(15)
            };
            _timer.Tick += OnTick;
            _window.AddHandler(UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnPreviewMouseWheel), true);
            _window.Closed += (_, _) =>
            {
                _timer.Stop();
                _states.Clear();
            };
        }

        private sealed class ScrollState
        {
            public double TargetVertical;
            public double TargetHorizontal;
            public double LastSetVertical;
            public double LastSetHorizontal;
        }

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || e.Delta == 0) return;
            if (e.OriginalSource is not DependencyObject source) return;

            // 多行文本框（如简答题输入框）内部滚动保持原生行为，避免抢滚或误滚整页
            var textBox = FindParent<TextBoxBase>(source);
            if (textBox is not null &&
                (textBox.AcceptsReturn ||
                 (textBox.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled &&
                  textBox.ExtentHeight > textBox.ViewportHeight + 0.5)))
                return;

            var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            ScrollViewer? target = null;
            var horizontal = false;
            for (var node = source; node is not null; node = GetParent(node))
            {
                if (node is not ScrollViewer sv) continue;
                var canVertical = sv.ScrollableHeight > 0.5 &&
                                  sv.ComputedVerticalScrollBarVisibility != Visibility.Collapsed;
                var canHorizontal = sv.ScrollableWidth > 0.5 &&
                                    sv.ComputedHorizontalScrollBarVisibility != Visibility.Collapsed;
                if (!canVertical && !canHorizontal) continue;
                if (shift && canHorizontal)
                {
                    target = sv;
                    horizontal = true;
                    break;
                }
                if (canVertical)
                {
                    target = sv;
                    horizontal = false;
                    break;
                }
                if (canHorizontal)
                {
                    target = sv;
                    horizontal = true;
                    break;
                }
            }
            if (target is null) return;

            e.Handled = true;
            if (!_states.TryGetValue(target, out var state))
            {
                state = new ScrollState
                {
                    TargetVertical = target.VerticalOffset,
                    TargetHorizontal = target.HorizontalOffset,
                    LastSetVertical = target.VerticalOffset,
                    LastSetHorizontal = target.HorizontalOffset
                };
                _states[target] = state;
            }
            else
            {
                SyncExternalChange(target, state);
            }

            var itemBased = target.CanContentScroll &&
                            VirtualizingPanel.GetScrollUnit(target) != ScrollUnit.Pixel;
            var wheelDelta = -e.Delta;
            if (horizontal)
            {
                var move = itemBased ? wheelDelta * ItemWheelLines / 120.0 : wheelDelta * HorizontalFactor;
                state.TargetHorizontal = Math.Clamp(state.TargetHorizontal + move, 0, Math.Max(0, target.ScrollableWidth));
            }
            else
            {
                var scale = Math.Abs(e.Delta) < 120 ? PrecisionTouchpadFactor : PixelPerWheelUnit;
                var move = itemBased ? wheelDelta * ItemWheelLines / 120.0 : wheelDelta * scale;
                state.TargetVertical = Math.Clamp(state.TargetVertical + move, 0, Math.Max(0, target.ScrollableHeight));
            }

            if (!_timer.IsEnabled) _timer.Start();
        }

        private static void SyncExternalChange(ScrollViewer sv, ScrollState state)
        {
            var actualV = sv.VerticalOffset;
            var actualH = sv.HorizontalOffset;
            if (Math.Abs(actualV - state.LastSetVertical) > ExternalChangeThreshold)
            {
                state.TargetVertical = actualV;
                state.LastSetVertical = actualV;
            }
            if (Math.Abs(actualH - state.LastSetHorizontal) > ExternalChangeThreshold)
            {
                state.TargetHorizontal = actualH;
                state.LastSetHorizontal = actualH;
            }
        }

        private void OnTick(object? sender, EventArgs e)
        {
            var anyActive = false;
            foreach (var pair in _states.ToArray())
            {
                var sv = pair.Key;
                var state = pair.Value;
                if (!sv.IsLoaded)
                {
                    _states.Remove(sv);
                    continue;
                }

                SyncExternalChange(sv, state);

                var currentV = sv.VerticalOffset;
                var targetV = Math.Clamp(state.TargetVertical, 0, Math.Max(0, sv.ScrollableHeight));
                state.TargetVertical = targetV;
                if (Math.Abs(targetV - currentV) > SettleEpsilon)
                {
                    var next = currentV + (targetV - currentV) * Interpolation;
                    if (Math.Abs(targetV - next) < SettleEpsilon) next = targetV;
                    sv.ScrollToVerticalOffset(next);
                    state.LastSetVertical = next;
                    anyActive = true;
                }
                else if (currentV != targetV)
                {
                    sv.ScrollToVerticalOffset(targetV);
                    state.LastSetVertical = targetV;
                }

                var currentH = sv.HorizontalOffset;
                var targetH = Math.Clamp(state.TargetHorizontal, 0, Math.Max(0, sv.ScrollableWidth));
                state.TargetHorizontal = targetH;
                if (Math.Abs(targetH - currentH) > SettleEpsilon)
                {
                    var next = currentH + (targetH - currentH) * Interpolation;
                    if (Math.Abs(targetH - next) < SettleEpsilon) next = targetH;
                    sv.ScrollToHorizontalOffset(next);
                    state.LastSetHorizontal = next;
                    anyActive = true;
                }
                else if (currentH != targetH)
                {
                    sv.ScrollToHorizontalOffset(targetH);
                    state.LastSetHorizontal = targetH;
                }

                if (!anyActive &&
                    Math.Abs(sv.VerticalOffset - state.TargetVertical) <= SettleEpsilon &&
                    Math.Abs(sv.HorizontalOffset - state.TargetHorizontal) <= SettleEpsilon)
                {
                    state.TargetVertical = sv.VerticalOffset;
                    state.TargetHorizontal = sv.HorizontalOffset;
                    state.LastSetVertical = sv.VerticalOffset;
                    state.LastSetHorizontal = sv.HorizontalOffset;
                }
            }

            if (!anyActive)
            {
                // 保留状态会误判下一次程序化滚动，清空后下次滚轮会重新以当前偏移为起点
                _states.Clear();
                _timer.Stop();
            }
        }

        private static T? FindParent<T>(DependencyObject source) where T : DependencyObject
        {
            for (var node = source; node is not null; node = GetParent(node))
                if (node is T match) return match;
            return null;
        }

        private static DependencyObject? GetParent(DependencyObject node)
        {
            if (node is Visual || node is System.Windows.Media.Media3D.Visual3D)
                return VisualTreeHelper.GetParent(node) ?? (node as FrameworkElement)?.Parent as DependencyObject;
            return LogicalTreeHelper.GetParent(node);
        }
    }
}
