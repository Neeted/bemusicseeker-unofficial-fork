using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BeMusicSeeker.Views;

/// <summary>
/// 共通Sliderスタイルを使うSliderへ、キーボードフォーカス中のホイールによる1段階の増減を与える添付ビヘイビアです。
/// </summary>
/// <remarks>
/// 上回転は↑キー、下回転は↓キーと同じ結果にします。SmallChange・目盛への吸着・縦横・<see cref="Slider.IsDirectionReversed"/>は
/// 方向キーのコマンドへ任せるため、反転Sliderでも「↑キーと同じ」になります。
/// 値を変えたSliderは<see cref="StepCompletedEvent"/>を送り、操作の終端で値を確定する側（再生パネルの音量、設定ウィンドウ）が
/// ドラッグ完了・キー操作の終端と同じ確定へつなぎます。
/// </remarks>
public static class SliderWheelBehavior
{
    /// <summary>ホイールの増減を有効にするかどうかです。共通Sliderスタイルが<see langword="true"/>を設定し、シークバーなど対象外のSliderが上書きします。</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SliderWheelBehavior), new PropertyMetadata(false, OnIsEnabledChanged));

    /// <summary>ホイールの1段階でSliderの値が変わった直後に、そのSliderから送る経路イベントです。</summary>
    public static readonly RoutedEvent StepCompletedEvent = EventManager.RegisterRoutedEvent(
        "StepCompleted", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SliderWheelBehavior));

    /// <summary>ホイールの増減が有効かどうかを取得します。</summary>
    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    /// <summary>ホイールの増減が有効かどうかを設定します。</summary>
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>ホイールの1段階の完了を受け取るハンドラーを追加します。</summary>
    public static void AddStepCompletedHandler(DependencyObject element, RoutedEventHandler handler)
        => (element as UIElement)?.AddHandler(StepCompletedEvent, handler);

    /// <summary>ホイールの1段階の完了を受け取るハンドラーを削除します。</summary>
    public static void RemoveStepCompletedHandler(DependencyObject element, RoutedEventHandler handler)
        => (element as UIElement)?.RemoveHandler(StepCompletedEvent, handler);

    /// <summary>
    /// ホイール1イベントを、フォーカス状態に応じて1段階の増減として処理します。判定・実行・確定通知の唯一の入口です。
    /// </summary>
    /// <param name="slider">ホイールを受けたSlider。</param>
    /// <param name="wheelDelta">ホイールの回転量。符号だけを使い、大きさによらず1段階です。正が上回転です。</param>
    /// <param name="hasKeyboardFocus">Sliderがキーボードフォーカスを持つか。</param>
    /// <returns>ホイールを処理済みにするか。フォーカス中は端で値が動かなくても処理済みにし、フォーカスがない場合や無効なSliderでは未処理のまま親のスクロールへ渡します。</returns>
    internal static bool Step(Slider slider, int wheelDelta, bool hasKeyboardFocus)
    {
        ArgumentNullException.ThrowIfNull(slider);
        if (!hasKeyboardFocus || !slider.IsEnabled || wheelDelta == 0)
        {
            return false;
        }

        double before = slider.Value;
        // 方向キーはIsDirectionReversedで増減が入れ替わるため、↑キーと同じ側のコマンドを選ぶ。
        bool increaseWithUpKey = !slider.IsDirectionReversed;
        RoutedCommand command = (wheelDelta > 0) == increaseWithUpKey ? Slider.IncreaseSmall : Slider.DecreaseSmall;
        command.Execute(null, slider);
        if (slider.Value != before)
        {
            slider.RaiseEvent(new RoutedEventArgs(StepCompletedEvent, slider));
        }

        return true;
    }

    private static void OnIsEnabledChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not Slider slider)
        {
            return;
        }

        slider.PreviewMouseWheel -= OnPreviewMouseWheel;
        if (e.NewValue is true)
        {
            slider.PreviewMouseWheel += OnPreviewMouseWheel;
        }
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var slider = (Slider)sender;
        if (Step(slider, e.Delta, slider.IsKeyboardFocused))
        {
            e.Handled = true;
        }
    }
}
