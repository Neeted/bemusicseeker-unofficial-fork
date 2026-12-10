using System;
using System.Globalization;
using System.Windows.Data;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.Views;

/// <summary>
/// 保存された拡大時の表示から、表示切替ボタンの tooltip 文字列を作る converter です。
/// 第2入力に <see cref="ViewModels.ResourceService.Resources"/> を受け取り、言語変更の通知で表示を変えずに再評価します。
/// </summary>
internal class expandedViewToTooltipConverter : IMultiValueConverter
{
    /// <summary>
    /// 拡大時の表示と現在の資源から tooltip を生成します。
    /// 区切り <c>": "</c> は翻訳対象ではなく、言語ごとに変わるのは両側の資源値だけです。
    /// </summary>
    /// <param name="values">0番目は <see cref="PlayerPanelExpandedView"/>、1番目は再評価の契機となる資源（値は使用しません）。</param>
    /// <param name="targetType">未使用。</param>
    /// <param name="parameter">未使用。</param>
    /// <param name="culture">未使用。</param>
    /// <returns>tooltip 文字列。拡大時の表示が未確定の場合は <see cref="Binding.DoNothing"/>。</returns>
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length > 0 && values[0] is PlayerPanelExpandedView view)
        {
            return Resources.Playback_expanded_view + ": " + (view == PlayerPanelExpandedView.BMS_PLAYER
                ? Resources.Playback_expanded_view_bms_player
                : Resources.Playback_expanded_view_sound_only);
        }
        return Binding.DoNothing;
    }

    /// <summary>
    /// 未実装です。
    /// </summary>
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
