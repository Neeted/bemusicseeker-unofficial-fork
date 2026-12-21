#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;

namespace BeMusicSeeker.Views;

/// <summary>
/// 子を縦に並べ、<see cref="IsFillProperty"/> を指定した一つの子に表示高の残りを割り当てるパネルです。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ScrollViewer"/> の内側では高さの制約が無限になるため、表示高は <see cref="ViewportHeight"/> で受け取ります。
/// 表示高が未確定のときは <see cref="PreferredFillHeight"/> を使い、内容に合わせたウィンドウの初期寸法を決められます。
/// </para>
/// <para>
/// 高さが足りないときは、残りを受け持つ子をその <see cref="FrameworkElement.MinHeight"/> まで縮め、次に <see cref="OverflowProperty"/>
/// を指定した子を、指定した子孫（内側でスクロールする領域）が <see cref="OverflowMinHeight"/> を残す分まで縮めます。
/// それでも足りないときだけ全体の高さが表示高を超え、
/// 外側のスクロールで内容へ届きます。どの子も重ねて配置しません。
/// </para>
/// </remarks>
public sealed class ViewportFillStackPanel : Panel
{
    /// <summary>残りの高さを受け持つ子を指定する添付プロパティです。</summary>
    public static readonly DependencyProperty IsFillProperty = DependencyProperty.RegisterAttached("IsFill", typeof(bool),
        typeof(ViewportFillStackPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    /// <summary>
    /// 子に付けて、高さが足りないときにその子を縮めてよい分を、内側でスクロールする子孫で指定する添付プロパティです。
    /// 子孫は高さの制約に応じて縮む要素（<see cref="ScrollViewer"/> など）にします。
    /// </summary>
    public static readonly DependencyProperty OverflowProperty = DependencyProperty.RegisterAttached("Overflow", typeof(FrameworkElement),
        typeof(ViewportFillStackPanel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    /// <summary><see cref="ViewportHeight"/> の依存関係プロパティです。</summary>
    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(nameof(ViewportHeight), typeof(double),
        typeof(ViewportFillStackPanel), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary><see cref="PreferredFillHeight"/> の依存関係プロパティです。</summary>
    public static readonly DependencyProperty PreferredFillHeightProperty = DependencyProperty.Register(nameof(PreferredFillHeight), typeof(double),
        typeof(ViewportFillStackPanel), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary><see cref="OverflowMinHeight"/> の依存関係プロパティです。</summary>
    public static readonly DependencyProperty OverflowMinHeightProperty = DependencyProperty.Register(nameof(OverflowMinHeight), typeof(double),
        typeof(ViewportFillStackPanel), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private double[] heights = [];

    /// <summary>
    /// 内側でスクロールする領域に残す最小の表示高（DIP）。内容がこれより低ければ内容の高さを残します。
    /// 0まで潰すと内側のスクロールバーも出ず、内容へ届かなくなるためです。
    /// </summary>
    public double OverflowMinHeight
    {
        get => (double)GetValue(OverflowMinHeightProperty);
        set => SetValue(OverflowMinHeightProperty, value);
    }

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

    /// <summary>子を縮めるときに内側でスクロールさせる子孫を返します。</summary>
    public static FrameworkElement? GetOverflow(UIElement element) => (FrameworkElement?)element.GetValue(OverflowProperty);

    /// <summary>子を縮めるときに内側でスクロールさせる子孫を設定します。</summary>
    public static void SetOverflow(UIElement element, FrameworkElement? value) => element.SetValue(OverflowProperty, value);

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        UIElementCollection children = InternalChildren;
        heights = new double[children.Count];
        double width = 0;
        double fixedHeight = 0;
        int fill = -1, shrinkable = -1;
        double overflowHeight = 0;
        for (int index = 0; index < children.Count; index++)
        {
            UIElement child = children[index];
            if (fill < 0 && GetIsFill(child)) { fill = index; continue; }
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            heights[index] = child.DesiredSize.Height;
            fixedHeight += heights[index];
            if (shrinkable < 0 && GetOverflow(child) is { } overflow)
            {
                // 制約なしで測った直後の子孫の高さが、内側のスクロールへ移せる最大量です。
                shrinkable = index;
                overflowHeight = overflow.DesiredSize.Height;
            }
        }
        if (fill < 0) { return new Size(width, fixedHeight); }

        UIElement filled = children[fill];
        // 制約より大きい希望はWPFが切り詰めるため、最小の高さ（余白を含む）は自分で守ります。
        double fillMinimum = filled is FrameworkElement element ? element.MinHeight + element.Margin.Top + element.Margin.Bottom : 0;
        double viewport = !double.IsInfinity(availableSize.Height) ? availableSize.Height : ViewportHeight;
        double fillHeight;
        if (viewport > 0)
        {
            double shortage = fillMinimum - (viewport - fixedHeight);
            if (shortage > 0 && shrinkable >= 0)
            {
                double cut = Math.Min(shortage, Math.Max(0, overflowHeight - OverflowMinHeight));
                heights[shrinkable] -= cut;
                fixedHeight -= cut;
                children[shrinkable].Measure(new Size(availableSize.Width, heights[shrinkable]));
            }
            fillHeight = Math.Max(fillMinimum, viewport - fixedHeight);
        }
        else { fillHeight = Math.Max(fillMinimum, PreferredFillHeight); }
        filled.Measure(new Size(availableSize.Width, fillHeight));
        width = Math.Max(width, filled.DesiredSize.Width);
        heights[fill] = fillHeight;
        return new Size(width, fixedHeight + fillHeight);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        UIElementCollection children = InternalChildren;
        if (heights.Length != children.Count) { return finalSize; }
        double total = 0;
        int fill = -1;
        for (int index = 0; index < children.Count; index++)
        {
            total += heights[index];
            if (fill < 0 && GetIsFill(children[index])) { fill = index; }
        }
        double top = 0;
        for (int index = 0; index < children.Count; index++)
        {
            // 外側の表示域が測った高さより広い分は、残りを受け持つ子へ渡します。
            double height = index == fill ? heights[index] + Math.Max(0, finalSize.Height - total) : heights[index];
            children[index].Arrange(new Rect(0, top, finalSize.Width, height));
            top += height;
        }
        return finalSize;
    }
}
