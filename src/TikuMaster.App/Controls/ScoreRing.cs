using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TikuMaster.App.Controls;

/// <summary>圆环得分控件：从顶部开始顺时针绘制进度弧，并在加载时播放动画。</summary>
public sealed class ScoreRing : FrameworkElement
{
    public static readonly DependencyProperty ScoreProperty = DependencyProperty.Register(
        nameof(Score), typeof(double), typeof(ScoreRing),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnValueChanged));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(ScoreRing),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender, OnValueChanged));

    public static readonly DependencyProperty RingBrushProperty = DependencyProperty.Register(
        nameof(RingBrush), typeof(Brush), typeof(ScoreRing),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x4F, 0x46, 0xE5)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(ScoreRing),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xEC, 0xE9, 0xE3)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(ScoreRing),
        new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty DisplayRatioProperty = DependencyProperty.Register(
        "DisplayRatio", typeof(double), typeof(ScoreRing),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private bool _loaded;

    public double Score
    {
        get => (double)GetValue(ScoreProperty);
        set => SetValue(ScoreProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public Brush RingBrush
    {
        get => (Brush)GetValue(RingBrushProperty);
        set => SetValue(RingBrushProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    public ScoreRing()
    {
        Loaded += (_, _) =>
        {
            _loaded = true;
            AnimateTo(TargetRatio());
        };
        Unloaded += (_, _) => _loaded = false;
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ring = (ScoreRing)d;
        if (ring._loaded) ring.AnimateTo(ring.TargetRatio());
    }

    private double TargetRatio()
    {
        if (Maximum <= 0) return 0;
        return Math.Clamp(Score / Maximum, 0, 1);
    }

    private void AnimateTo(double target)
    {
        var animation = new DoubleAnimation
        {
            From = 0,
            To = target,
            Duration = TimeSpan.FromMilliseconds(900),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(DisplayRatioProperty, animation);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 2 || height <= 2) return;

        var center = new Point(width / 2, height / 2);
        var thickness = Math.Max(2, Thickness);
        var radius = Math.Max(1, Math.Min(width, height) / 2 - thickness / 2 - 1);
        var trackPen = new Pen(TrackBrush, thickness);
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        var ratio = (double)GetValue(DisplayRatioProperty);
        if (ratio <= 0.0005) return;
        var ringPen = new Pen(RingBrush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        if (ratio >= 0.9995)
        {
            dc.DrawEllipse(null, ringPen, center, radius, radius);
            return;
        }

        var angle = ratio * 360.0;
        var start = new Point(center.X, center.Y - radius);
        var radians = (angle - 90) * Math.PI / 180.0;
        var end = new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(radius, radius), 0, angle > 180, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, ringPen, geometry);
    }
}
