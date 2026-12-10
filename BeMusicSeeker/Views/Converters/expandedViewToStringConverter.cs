using System;
using System.Globalization;
using System.Windows.Data;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

/// <summary>保存された拡大時の表示から、表示切替ボタンのシンボル名を作ります。</summary>
internal class expandedViewToStringConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is PlayerPanelExpandedView view
            ? view == PlayerPanelExpandedView.BMS_PLAYER ? "music" : "image"
            : Binding.DoNothing;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
