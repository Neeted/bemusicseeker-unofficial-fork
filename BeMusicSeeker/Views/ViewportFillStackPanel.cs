#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;

namespace BeMusicSeeker.Views;

/// <summary>
/// 子を縦に並べ、<see cref="IsFillProperty"/> を指定した一つの子に表示高の残りを割り当てるパネルです。
/// </summary>
/// <remarks>
/// <see cref="ScrollViewer"/> の内側では高さの制約が無限になるため、表示高は <see cref="ViewportHeight"/> で受け取ります。
/// 残りが子の <see cref="FrameworkElement.MinHeight"/> を下回るときだけ全体の高さが表示高を超え、外側のスクロールで内容へ届きます。
/// 表示高が未確定のときは <see cref="PreferredFillHeight"/> を使い、内容に合わせたウィンドウの初期寸法を決められます。
/// </remarks>
public sealed class ViewportFillStackPanel : Panel
{
    /// <summary>残りの高さを受け持つ子を指定する添付プロパティです。</summary>
    public static readonly DependencyProperty IsFillProperty = DependencyProperty.RegisterAttached("IsFill", typeof(bool),
        typeof(ViewportFillStackPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    /// <summary><see cref="ViewportHeight"/> の依存関係プロパティです。</summary>
    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(nameof(ViewportHeight), typeof(double),
        typeof(ViewportFillStackPanel), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary><see cref="PreferredFillHeight"/> の依存関係プロパティです。</summary>
    public static readonly DependencyProperty PreferredFillHeightProperty = DependencyProperty.Register(nameof(PreferredFillHeight), typeof(double),
        typeof(ViewportFillStackPanel), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>外側のスクロール領域の表示高（DIP）。0なら未確定です。</summary>
    public double ViewportHeight
    {
        get => (double)GetValue(ViewportHeightProperty);
        set => SetValue(ViewportHeightProperty, value);
    }

    /// <summary>表示高が未確定のときに、残りを受け持つ子へ割り当てる高さ（DIP）。</summary>
    public double PreferredFillHeight
    {
        get => (double)GetValue(PreferredFillHeightProperty);
        set => SetValue(PreferredFillHeightProperty, value);
    }

    /// <summary>子が残りの高さを受け持つかを返します。</summary>
    public static bool GetIsFill(UIElement element) => (bool)element.GetValue(IsFillProperty);

    /// <summary>子が残りの高さを受け持つかを設定します。</summary>
    public static void SetIsFill(UIElement element, bool value) => element.SetValue(IsFillProperty, value);

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0;
        double fixedHeight = 0;
        UIElement? fill = null;
        foreach (UIElement child in InternalChildren)
        {
            if (fill == null && GetIsFill(child)) { fill = child; continue; }
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            fixedHeight += child.DesiredSize.Height;
        }
        if (fill == null) { return new Size(width, fixedHeight); }
        double viewport = !double.IsInfinity(availableSize.Height) ? availableSize.Height : ViewportHeight;
        double remaining = viewport > 0 ? Math.Max(0, viewport - fixedHeight) : PreferredFillHeight;
        fill.Measure(new Size(availableSize.Width, remaining));
        width = Math.Max(width, fill.DesiredSize.Width);
        return new Size(width, fixedHeight + Math.Max(remaining, fill.DesiredSize.Height));
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        double fixedHeight = 0;
        UIElement? fill = null;
        foreach (UIElement child in InternalChildren)
        {
            if (fill == null && GetIsFill(child)) { fill = child; }
            else { fixedHeight += child.DesiredSize.Height; }
        }
        double top = 0;
        foreach (UIElement child in InternalChildren)
        {
            double height = ReferenceEquals(child, fill)
                ? Math.Max(child.DesiredSize.Height, finalSize.Height - fixedHeight) : child.DesiredSize.Height;
            child.Arrange(new Rect(0, top, finalSize.Width, height));
            top += height;
        }
        return finalSize;
    }
}
