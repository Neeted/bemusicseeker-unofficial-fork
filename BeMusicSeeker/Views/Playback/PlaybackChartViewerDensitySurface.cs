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
    private bool showSpeedLines = true;
    private PlaybackChartViewerDrawStyle drawStyle;
    private Size barsSize;
    private readonly DrawingVisual progress = new();
    private readonly TranslateTransform progressOffset = new();
    private Size progressSize;

    /// <summary>現在の索引で棒の描画に失敗した状態です。背景と進行線の描画は継続します。</summary>
    internal bool BarsRenderFailed { get; private set; }

    /// <summary>表示中の索引の描画に失敗したとき、所有するパネルへ一度だけ通知します。</summary>
    internal event Action<Exception>? RenderFailed;

    /// <summary>密度面が重なっても下のシーク操作に入力を渡します。</summary>
    /// <remarks>
    /// 進行線は毎フレーム動くため、子ビジュアルの変換だけで移動させます。
    /// 密度面自体を再描画の対象にすると、棒と速度線の描画内容も毎フレーム描き直されます。
    /// </remarks>
    public PlaybackChartViewerDensitySurface()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        progress.Transform = progressOffset;
        AddVisualChild(progress);
    }

    /// <summary>進行線の子ビジュアルだけを持ちます。</summary>
    protected override int VisualChildrenCount => 1;

    /// <summary>棒と速度線は <see cref="OnRender"/> の内容として、その上に進行線を重ねます。</summary>
    protected override Visual GetVisualChild(int index)
        => index == 0 ? progress : throw new ArgumentOutOfRangeException(nameof(index));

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

    /// <summary>秒別の打点は保ったまま、重ねる実効速度線に使う描画方式を更新します。</summary>
    internal PlaybackChartViewerDrawStyle DrawStyle
    {
        get => drawStyle;
        set
        {
            if (drawStyle == value) { return; }
            drawStyle = value;
            bars = null;
            InvalidateVisual();
        }
    }

    /// <summary>密度の棒に実効速度の横線を重ねます。</summary>
    internal bool ShowSpeedLines
    {
        get => showSpeedLines;
        set
        {
            if (showSpeedLines != value)
            {
                showSpeedLines = value;
                bars = null;
                InvalidateVisual();
            }
        }
    }

    /// <summary>グラフの進行線と音源の末端を更新します。位置だけの変化では棒と速度線を描き直しません。</summary>
    public void SetPosition(TimeSpan position, TimeSpan duration)
    {
        if (this.duration != duration)
        {
            this.duration = duration;
            bars = null;
            InvalidateVisual();
        }

        this.position = position;
        UpdateProgress();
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

    /// <summary>寸法に合わせて進行線の長さと位置を求め直します。</summary>
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateProgress();
    }

    /// <summary>棒と速度線を再利用して描きます。進行線は子ビジュアルが描きます。</summary>
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 0 || ActualHeight <= 0) { return; }
        if (!TryDrawBars(dc))
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
        }
    }

    private void UpdateProgress()
    {
        const double lineWidth = 3;
        bool visible = duration > TimeSpan.Zero && ActualWidth > 0 && ActualHeight > 0;
        Size size = visible ? new Size(lineWidth, ActualHeight) : Size.Empty;
        if (size != progressSize)
        {
            progressSize = size;
            using DrawingContext dc = progress.RenderOpen();
            if (visible)
            {
                dc.DrawRectangle(Brushes.Red, null, new Rect(size));
            }
        }

        if (visible)
        {
            // 線は現在位置を中心に描き、帯の両端では帯の外側を切ります。
            progressOffset.X = (double)position.Ticks / duration.Ticks * ActualWidth - lineWidth / 2;
        }
    }

    private bool TryDrawBars(DrawingContext dc)
    {
        if (data is not { } density || duration <= TimeSpan.Zero || BarsRenderFailed) { return false; }

        try
        {
            if (bars is null || barsSize != RenderSize)
            {
                bars = BuildBars(density, VisualTreeHelper.GetDpi(this));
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

    private DrawingGroup BuildBars(PlaybackChartViewerDensity density, DpiScale dpiScale)
    {
        double dpi = dpiScale.DpiScaleX;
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

            if (ShowSpeedLines)
            {
                DrawSpeedLines(dc, density.SpeedTimelineFor(DrawStyle), widthInPixels, dpiScale);
            }
        }

        drawing.Freeze();
        return drawing;
    }

    private void DrawSpeedLines(DrawingContext dc, PlaybackChartViewerSpeedTimeline timeline, double widthInPixels, DpiScale scale)
    {
        // 線の厚みと行を物理画素に揃え、同じ画素で重なる線の色を描画順の優先度だけで決めます。
        double rowsPerDip = scale.DpiScaleY;
        int thickness = Math.Max(1, (int)Math.Round(Math.Min(1, ActualHeight) * rowsPerDip));
        int usableRows = Math.Max(0, (int)Math.Floor(ActualHeight * rowsPerDip) - thickness);
        foreach (PlaybackChartViewerSpeedLineRun line in timeline.BuildLines(duration, widthInPixels, usableRows))
        {
            Brush brush = line.Kind switch
            {
                PlaybackChartViewerSpeedLineKind.Stopped => Brushes.Magenta,
                PlaybackChartViewerSpeedLineKind.Main => Brushes.Lime,
                PlaybackChartViewerSpeedLineKind.Minimum => Brushes.Blue,
                PlaybackChartViewerSpeedLineKind.Maximum => Brushes.Red,
                _ => Brushes.Yellow,
            };
            double left = line.Column / scale.DpiScaleX;
            double width = Math.Min(line.ColumnCount / scale.DpiScaleX, ActualWidth - left);
            double top = line.Row / rowsPerDip;
            double height = Math.Min(thickness / rowsPerDip, ActualHeight - top);
            if (width > 0 && height > 0)
            {
                dc.DrawRectangle(brush, null, new Rect(left, top, width, height));
            }
        }
    }
}
