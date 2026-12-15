#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BeMusicSeeker.Views;

/// <summary>譜面の自然幅とBGAをひと組として中央へ寄せ、BGAの縦横比を保ちます。</summary>
public sealed class PlaybackChartViewerLayout : Panel
{
    private double aspectRatio = 1;
    private bool swap;
    private double naturalChartWidth;

    /// <summary>配置が変わった譜面とBGAの枠をパネルへ通知します。</summary>
    internal event Action? BoundsChanged;

    private Rect arrangedChartBounds;
    private Rect arrangedBgaBounds;

    /// <summary>BGAの枠の比率と並び順を更新します。BGAの表示は子自身の Visibility に従います。</summary>
    internal void SetArrangement(double aspectRatio, bool swap)
    {
        if (this.aspectRatio != aspectRatio || this.swap != swap)
        {
            this.aspectRatio = aspectRatio;
            this.swap = swap;
            InvalidateMeasure();
        }
    }

    /// <summary>譜面とBGAの寸法を測り、利用できる横幅の中に両方を収めます。</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        if (InternalChildren.Count != 2 || InternalChildren[0] is not Grid { Children.Count: > 0 } chartFrame
            || chartFrame.Children[0] is not PlaybackChartViewerSurface chart)
        {
            return default;
        }

        // 説明文では譜面枠を広げず、譜面面が要求する幅に合わせて折り返します。
        chart.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        naturalChartWidth = chart.DesiredSize.Width;
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height : chart.DesiredSize.Height;
        (double chartWidth, double bgaWidth) = GetWidths(availableSize.Width, height);
        chartFrame.Measure(new Size(chartWidth, height));
        InternalChildren[1].Measure(new Size(bgaWidth, Math.Min(bgaWidth / aspectRatio, height)));
        return new Size(chartWidth + bgaWidth, height);
    }

    /// <summary>二つの枠の物理画素境界を共有し、指定順に中央へ置きます。</summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (InternalChildren.Count != 2) { return finalSize; }
        (double chartWidth, double bgaWidth) = GetWidths(finalSize.Width, finalSize.Height);
        double left = (finalSize.Width - chartWidth - bgaWidth) / 2;
        if (UseLayoutRounding && bgaWidth > 0)
        {
            // WPFは子ごとに位置と幅を丸めるため、先に二枠と余白を整数画素へ割り付けます。
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double remaining = Math.Round(finalSize.Width * dpi) - Math.Round(chartWidth * dpi) - Math.Round(bgaWidth * dpi);
            left = Math.Round(remaining / 2) / dpi;
        }
        double boundary = left + (swap ? bgaWidth : chartWidth);
        double bgaHeight = Math.Min(bgaWidth / aspectRatio, finalSize.Height);
        var chartBounds = new Rect(swap ? boundary : left, 0, chartWidth, finalSize.Height);
        var bgaBounds = new Rect(swap ? left : boundary, (finalSize.Height - bgaHeight) / 2, bgaWidth, bgaHeight);
        InternalChildren[0].Arrange(chartBounds);
        InternalChildren[1].Arrange(bgaBounds);
        if (arrangedChartBounds != chartBounds || arrangedBgaBounds != bgaBounds)
        {
            arrangedChartBounds = chartBounds;
            arrangedBgaBounds = bgaBounds;
            BoundsChanged?.Invoke();
        }
        return finalSize;
    }

    private (double Chart, double Bga) GetWidths(double width, double height)
    {
        double chart = naturalChartWidth;
        double bga = InternalChildren[1].Visibility == Visibility.Collapsed ? 0 : height * aspectRatio;
        double total = chart + bga;
        bool constrained = total > width;
        double scale = constrained ? width / total : 1;
        if (!UseLayoutRounding || bga <= 0)
        {
            return (chart * scale, bga * scale);
        }

        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double widthPixels = Math.Round(width * dpi);
        double chartPixels = Math.Round(chart * scale * dpi);
        double bgaPixels = constrained ? widthPixels - chartPixels : Math.Min(Math.Round(bga * dpi), widthPixels - chartPixels);
        return (chartPixels / dpi, bgaPixels / dpi);
    }
}
