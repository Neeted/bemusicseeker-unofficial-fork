#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace BeMusicSeeker.Views;

/// <summary>実Track上に反復の候補と範囲を描き、シークへの入力を通します。</summary>
internal sealed class PlaybackLoopAdorner : Adorner
{
    private static readonly DependencyProperty MarkerBrushProperty = DependencyProperty.Register(
        "MarkerBrush", typeof(Brush), typeof(PlaybackLoopAdorner),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly Slider slider;
    private TimeSpan? start;
    private TimeSpan? end;
    private TimeSpan duration;
    private bool isEnabled;

    /// <summary>既存のSlider上へ反復候補を描く表示を作ります。</summary>
    internal PlaybackLoopAdorner(Slider slider) : base(slider)
    {
        this.slider = slider;
        IsHitTestVisible = false;
        SetResourceReference(MarkerBrushProperty, "Playback.ControlForegroundBrush");
    }

    /// <summary>最新の候補と曲長を反映し、正順の区間を有効状態に応じた濃さで描きます。</summary>
    internal void UpdateRange(TimeSpan? start, TimeSpan? end, TimeSpan duration, bool isEnabled)
    {
        this.start = start;
        this.end = end;
        this.duration = duration;
        this.isEnabled = isEnabled;
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnRender(DrawingContext drawingContext)
    {
        if (duration <= TimeSpan.Zero
            || slider.Template?.FindName("PART_Track", slider) is not Track { Thumb: Thumb thumb } track
            || track.ActualWidth <= thumb.ActualWidth)
        {
            return;
        }

        // Trackの端から半つまみ分を除いた区間が、値の上下限に対応します。
        double radius = thumb.ActualWidth / 2d;
        Point left = track.TranslatePoint(new Point(radius, track.ActualHeight / 2d), slider);
        Point right = track.TranslatePoint(new Point(track.ActualWidth - radius, track.ActualHeight / 2d), slider);
        double minX = track.IsDirectionReversed ? right.X : left.X;
        double maxX = track.IsDirectionReversed ? left.X : right.X;
        double y = left.Y;
        double? startX = start is TimeSpan a ? minX + (maxX - minX) * (a.Ticks / (double)duration.Ticks) : null;
        double? endX = end is TimeSpan b ? minX + (maxX - minX) * (b.Ticks / (double)duration.Ticks) : null;
        var brush = (Brush)GetValue(MarkerBrushProperty);
        if (start < end && startX is double rangeStart && endX is double rangeEnd)
        {
            drawingContext.PushOpacity(isEnabled ? 0.65d : 0.32d);
            drawingContext.DrawRectangle(brush, null, new Rect(Math.Min(rangeStart, rangeEnd), y - 2d, Math.Abs(rangeEnd - rangeStart), 4d));
            drawingContext.Pop();
        }
        if (startX is double aX)
        {
            drawingContext.DrawRectangle(brush, null, new Rect(aX - 1d, y - 6d, 2d, 6d));
        }
        if (endX is double bX)
        {
            drawingContext.DrawRectangle(brush, null, new Rect(bX - 1d, y, 2d, 6d));
        }
    }
}
