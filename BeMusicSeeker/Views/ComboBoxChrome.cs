#nullable enable

using System;
using System.Windows;

namespace BeMusicSeeker.Views;

/// <summary>
/// 共通ComboBoxテンプレートへ渡す開閉矢印の配置を保持します。
/// テンプレートを複製せずに、省スペース用Styleだけが矢印まわりの余白を詰められるようにします。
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
}
