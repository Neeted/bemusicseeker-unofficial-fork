#nullable enable

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace BeMusicSeeker.Views;

/// <summary>
/// 共通ComboBoxテンプレートの開閉矢印の余白と、候補一覧を開くときの幅の範囲を決めます。
/// </summary>
public static class ComboBoxChrome
{
    /// <summary>
    /// 開閉矢印の外側の余白です。矢印の列はこの余白と矢印の幅だけを確保します。
    /// 既定値は通常のComboBoxで従来どおり右端30 DIPの列の中央に矢印を置く値です。
    /// </summary>
    public static readonly DependencyProperty ArrowMarginProperty =
        DependencyProperty.RegisterAttached(
            "ArrowMargin",
            typeof(Thickness),
            typeof(ComboBoxChrome),
            new FrameworkPropertyMetadata(new Thickness(11, 0, 11, 0), FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>対象ComboBoxの開閉矢印の外側の余白を取得します。</summary>
    public static Thickness GetArrowMargin(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (Thickness)element.GetValue(ArrowMarginProperty);
    }

    /// <summary>対象ComboBoxの開閉矢印の外側の余白を設定します。</summary>
    public static void SetArrowMargin(DependencyObject element, Thickness value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(ArrowMarginProperty, value);
    }

    /// <summary>候補一覧を開くたびに、選択欄の実幅とそのモニターの作業幅を外枠へ適用するかを示します。</summary>
    public static readonly DependencyProperty ConstrainDropDownWidthProperty = DependencyProperty.RegisterAttached(
        "ConstrainDropDownWidth", typeof(bool), typeof(ComboBoxChrome), new PropertyMetadata(false, OnConstrainDropDownWidthChanged));

    /// <summary>対象のPopupを開くときに候補一覧の幅を制限するかを取得します。</summary>
    public static bool GetConstrainDropDownWidth(Popup popup)
    {
        ArgumentNullException.ThrowIfNull(popup);
        return (bool)popup.GetValue(ConstrainDropDownWidthProperty);
    }

    /// <summary>対象のPopupを開くときに候補一覧の幅を制限するかを設定します。</summary>
    public static void SetConstrainDropDownWidth(Popup popup, bool value)
    {
        ArgumentNullException.ThrowIfNull(popup);
        popup.SetValue(ConstrainDropDownWidthProperty, value);
    }

    private static void OnConstrainDropDownWidthChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var popup = (Popup)element;
        if ((bool)e.NewValue) { popup.Opened += ApplyDropDownWidth; }
        else { popup.Opened -= ApplyDropDownWidth; }
    }

    private static void ApplyDropDownWidth(object? sender, EventArgs e)
    {
        if (sender is not Popup { TemplatedParent: ComboBox anchor, Child: FrameworkElement list }
            || PresentationSource.FromVisual(list)?.CompositionTarget is not { } target)
        {
            throw new InvalidOperationException("候補一覧が選択欄のテンプレートまたは表示面に接続されていません。");
        }

        Point origin = anchor.PointToScreen(new Point());
        Point end = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
        // 選択欄と一覧は別の表示面なので、実画面上の幅を一覧側のDPIで換算する。
        (list.MinWidth, list.MaxWidth) = GetDropDownWidthBounds(new Rect(origin, end), target.TransformToDevice.M11, MonitorGeometry.WorkAreaAt);
    }

    /// <summary>選択欄の中心があるモニターの作業幅を上限とし、そこに収まる選択欄の物理幅を下限として、一覧側のDIPで返します。</summary>
    internal static (double Minimum, double Maximum) GetDropDownWidthBounds(Rect anchorPixels, double popupScale, Func<Point, Rect> workAreaAt)
    {
        var center = new Point(anchorPixels.Left + anchorPixels.Width / 2, anchorPixels.Top + anchorPixels.Height / 2);
        double workWidth = workAreaAt(center).Width;
        return (Math.Min(anchorPixels.Width, workWidth) / popupScale, workWidth / popupScale);
    }
}
