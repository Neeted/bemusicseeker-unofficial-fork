#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;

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
        InternalChildren[1].Measure(new Size(bgaWidth, bgaWidth / aspectRatio));
        return new Size(chartWidth + bgaWidth, height);
    }

    /// <summary>同じ幅で比較した二つの枠を、指定された順に中心へ置きます。</summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (InternalChildren.Count != 2) { return finalSize; }
        (double chartWidth, double bgaWidth) = GetWidths(finalSize.Width, finalSize.Height);
        double left = (finalSize.Width - chartWidth - bgaWidth) / 2;
        double bgaHeight = bgaWidth / aspectRatio;
        var chartBounds = new Rect(swap ? left + bgaWidth : left, 0, chartWidth, finalSize.Height);
        var bgaBounds = new Rect(swap ? left : left + chartWidth, (finalSize.Height - bgaHeight) / 2, bgaWidth, bgaHeight);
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
        double scale = total > width ? width / total : 1;
        return (chart * scale, bga * scale);
    }
}
