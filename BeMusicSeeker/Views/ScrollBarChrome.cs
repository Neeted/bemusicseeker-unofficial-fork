#nullable enable

using System;
using System.Windows;

namespace BeMusicSeeker.Views;

/// <summary>
/// 共通のスクロールバーテンプレートへ、表示と入力領域の指定を渡します。
/// </summary>
public static class ScrollBarChrome
{
    /// <summary>
    /// 背景を通常・拡大・無効のすべてで不透明に表示するかを示します。
    /// 既存用は通常時に背景を表示せず、拡大時だけ半透明で表示するため、既定値はfalseです。
    /// </summary>
    public static readonly DependencyProperty IsOpaqueBackgroundProperty =
        DependencyProperty.RegisterAttached(
            "IsOpaqueBackground",
            typeof(bool),
            typeof(ScrollBarChrome),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>対象ScrollBarの背景が不透明表示かを取得します。</summary>
    public static bool GetIsOpaqueBackground(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsOpaqueBackgroundProperty);
    }

    /// <summary>対象ScrollBarの背景を不透明表示にするかを設定します。</summary>
    public static void SetIsOpaqueBackground(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsOpaqueBackgroundProperty, value);
    }

    /// <summary>スキン欄の縦バーで、描画幅を保ったまま右端10 DIPだけを入力に使うかを示します。</summary>
    public static readonly DependencyProperty HasNarrowVerticalInputProperty =
        DependencyProperty.RegisterAttached("HasNarrowVerticalInput", typeof(bool), typeof(ScrollBarChrome), new PropertyMetadata(false));

    /// <summary>対象の縦バーが右端10 DIPだけで入力を受けるかを取得します。</summary>
    public static bool GetHasNarrowVerticalInput(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(HasNarrowVerticalInputProperty);
    }

    /// <summary>対象の縦バーで、共通の16 DIPの代わりに右端10 DIPを入力領域にします。</summary>
    public static void SetHasNarrowVerticalInput(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(HasNarrowVerticalInputProperty, value);
    }
}
