#nullable enable
using System;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace BeMusicSeeker.Views;

/// <summary>再生設定の三つの操作を自然幅で並べ、間の余白だけを均等に広げます。</summary>
/// <remarks>非表示で項目が減る場合は従来の均等割付けです。例えば9KEYSの下段幅・上段幅は二等分します。</remarks>
public sealed class PlaybackSettingsItemRow : UniformGrid
{
    private const double MinimumGap = 8;

    /// <summary>可視項目が減った場合も従来どおり一行に並べます。</summary>
    public PlaybackSettingsItemRow() => Rows = 1;

    /// <summary>三項目の希望幅は、それぞれの自然幅と最小の項目間隔だけです。</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        if (!HasThreeItems()) { return base.MeasureOverride(availableSize); }

        var natural = new Size(double.PositiveInfinity, availableSize.Height);
        double width = 2 * MinimumGap;
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) { continue; }
            child.Measure(natural);
            width += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(width, height);
    }

    /// <summary>先頭と末尾は行の両端に揃え、空いた幅を二つの間隔に分けます。</summary>
    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (!HasThreeItems()) { return base.ArrangeOverride(arrangeSize); }

        double contentWidth = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility != Visibility.Collapsed) { contentWidth += child.DesiredSize.Width; }
        }

        // 狭い作業領域でも項目を圧縮せず、外側の横スクロールで末尾へ移れる自然幅を保ちます。
        double gap = Math.Max(MinimumGap, (arrangeSize.Width - contentWidth) / 2);
        double x = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) { continue; }
            double width = child.DesiredSize.Width;
            child.Arrange(new Rect(x, 0, width, arrangeSize.Height));
            x += width + gap;
        }

        return arrangeSize;
    }

    private bool HasThreeItems()
    {
        int count = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility != Visibility.Collapsed) { count++; }
        }
        return count == 3;
    }
}
