#nullable enable
using System;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace BeMusicSeeker.Views;

/// <summary>再生設定の三つの操作を自然幅で並べ、間の余白だけを均等に広げます。</summary>
/// <remarks>
/// 非表示で項目が減る場合と三項目以外の行は、可視項目を同じ幅の列に置き、列の間だけに <see cref="ColumnGap"/> を空けます。
/// 例えば9KEYSの下段幅・上段幅は二等分します。行の右端に余白を残さず、外側の余白だけで左右を揃えるためです。
/// </remarks>
public sealed class PlaybackSettingsItemRow : UniformGrid
{
    private const double MinimumGap = 8;

    /// <summary>三項目以外の行で、等幅の列の間に空ける幅です。</summary>
    public static readonly DependencyProperty ColumnGapProperty = DependencyProperty.Register(
        nameof(ColumnGap), typeof(double), typeof(PlaybackSettingsItemRow),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    /// <summary>可視項目が減った場合も従来どおり一行に並べます。</summary>
    public PlaybackSettingsItemRow() => Rows = 1;

    /// <summary>三項目以外の行で、等幅の列の間に空ける幅です。行の両端には空けません。</summary>
    public double ColumnGap
    {
        get => (double)GetValue(ColumnGapProperty);
        set => SetValue(ColumnGapProperty, value);
    }

    /// <summary>三項目の希望幅は、それぞれの自然幅と最小の項目間隔だけです。それ以外は等幅の列と列間です。</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        int count = VisibleCount();
        if (count != 3) { return MeasureColumns(availableSize, count); }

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

    /// <summary>三項目は先頭と末尾を行の両端に揃え、空いた幅を二つの間隔に分けます。それ以外は等幅の列に置きます。</summary>
    protected override Size ArrangeOverride(Size arrangeSize)
    {
        int count = VisibleCount();
        if (count != 3) { return ArrangeColumns(arrangeSize, count); }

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

    private Size MeasureColumns(Size availableSize, int count)
    {
        if (count == 0) { return default; }
        double gaps = ColumnGap * (count - 1);
        double column = double.IsInfinity(availableSize.Width)
            ? double.PositiveInfinity
            : Math.Max(0, (availableSize.Width - gaps) / count);
        var constraint = new Size(column, availableSize.Height);
        double widest = 0;
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) { continue; }
            child.Measure(constraint);
            widest = Math.Max(widest, child.DesiredSize.Width);
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(widest * count + gaps, height);
    }

    private Size ArrangeColumns(Size arrangeSize, int count)
    {
        if (count == 0) { return arrangeSize; }
        double column = Math.Max(0, (arrangeSize.Width - ColumnGap * (count - 1)) / count);
        double x = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) { continue; }
            child.Arrange(new Rect(x, 0, column, arrangeSize.Height));
            x += column + ColumnGap;
        }

        return arrangeSize;
    }

    private int VisibleCount()
    {
        int count = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility != Visibility.Collapsed) { count++; }
        }
        return count;
    }
}
