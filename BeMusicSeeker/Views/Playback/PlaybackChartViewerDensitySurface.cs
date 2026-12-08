#nullable enable
using System;
using System.Windows;
using System.Windows.Media;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

/// <summary>既存のシーク操作に添える密度表示面です。ポインターやキー入力は扱いません。</summary>
public sealed class PlaybackChartViewerDensitySurface : FrameworkElement
{
    private PlaybackChartViewerDensity? data;
    private TimeSpan position;
    private TimeSpan duration;
    private DrawingGroup? bars;
    private Size barsSize;

    /// <summary>現在の索引で棒の描画に失敗した状態です。背景と進行線の描画は継続します。</summary>
    internal bool BarsRenderFailed { get; private set; }

    /// <summary>表示中の索引の描画に失敗したとき、所有するパネルへ一度だけ通知します。</summary>
    internal event Action<Exception>? RenderFailed;

    /// <summary>密度面が重なっても下のシーク操作に入力を渡します。</summary>
    public PlaybackChartViewerDensitySurface()
    {
        IsHitTestVisible = false;
    }

    /// <summary>現在曲の秒別集計を表示します。</summary>
    internal PlaybackChartViewerDensity? Data
    {
        get => data;
        set
        {
            if (!ReferenceEquals(value, data))
            {
                data = value;
                BarsRenderFailed = false;
                bars = null;
                InvalidateVisual();
            }
        }
    }

    /// <summary>グラフの進行線と音源の末端を更新します。</summary>
    public void SetPosition(TimeSpan position, TimeSpan duration)
    {
        if (this.duration != duration)
        {
            this.duration = duration;
            bars = null;
            InvalidateVisual();
        }

        if (this.position != position)
        {
            this.position = position;
            InvalidateVisual();
        }
    }

    /// <summary>密度面には既定で32 DIPを割り当てます。</summary>
    protected override Size MeasureOverride(Size availableSize) => new(0, Math.Min(32, availableSize.Height));

    /// <summary>横一画素の内訳は移動先の表示DPIで求め直します。</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        bars = null;
        InvalidateVisual();
    }

    /// <summary>棒を再利用し、描画時の最新時刻に進行線を引きます。</summary>
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 0 || ActualHeight <= 0) { return; }
        if (!TryDrawBars(dc))
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
        }
        if (duration <= TimeSpan.Zero) { return; }

        double lineWidth = Math.Min(3, ActualWidth);
        double center = (double)position.Ticks / duration.Ticks * ActualWidth;
        double left = Math.Clamp(center - lineWidth / 2, 0, ActualWidth - lineWidth);
        dc.DrawRectangle(Brushes.Red, null, new Rect(left, 0, lineWidth, ActualHeight));
    }

    private bool TryDrawBars(DrawingContext dc)
    {
        if (data is not { } density || duration <= TimeSpan.Zero || BarsRenderFailed) { return false; }

        try
        {
            if (bars is null || barsSize != RenderSize)
            {
                bars = BuildBars(density, VisualTreeHelper.GetDpi(this).DpiScaleX);
                barsSize = RenderSize;
            }

            dc.DrawDrawing(bars);
            return true;
        }
        catch (Exception failure)
        {
            BarsRenderFailed = true;
            RenderFailed?.Invoke(failure);
            return false;
        }
    }

    private DrawingGroup BuildBars(PlaybackChartViewerDensity density, double dpi)
    {
        double widthInPixels = ActualWidth * dpi;
        int pixels = (int)Math.Ceiling(widthInPixels);
        var counts = new PlaybackChartViewerDensityCount[pixels];
        int maximum = 0;
        for (int x = 0; x < pixels; x++)
        {
            counts[x] = density.GetColumn(duration, x, widthInPixels);
            maximum = Math.Max(maximum, counts[x].Total);
        }

        var drawing = new DrawingGroup();
        using (DrawingContext dc = drawing.Open())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
            if (maximum > 0)
            {
                double scale = ActualHeight / maximum;
                for (int x = 0; x < pixels; x++)
                {
                    double keys = counts[x].Keys * scale;
                    double scratches = counts[x].Scratches * scale;
                    double left = x / dpi;
                    double width = Math.Min(1 / dpi, ActualWidth - left);
                    if (keys > 0)
                    {
                        dc.DrawRectangle(Brushes.DodgerBlue, null, new Rect(left, ActualHeight - keys, width, keys));
                    }

                    if (scratches > 0)
                    {
                        dc.DrawRectangle(Brushes.IndianRed, null, new Rect(left, ActualHeight - keys - scratches, width, scratches));
                    }
                }
            }
        }

        drawing.Freeze();
        return drawing;
    }
}
