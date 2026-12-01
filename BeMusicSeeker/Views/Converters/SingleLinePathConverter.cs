using System;
using System.Globalization;
using System.Windows.Data;

namespace BeMusicSeeker.Views;

/// <summary>候補行の表示用にパスの改行を空白へ置換します。フォルダー名に含まれるUnicodeの行区切りも対象です。</summary>
internal sealed class SingleLinePathConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => (value as string)?.ReplaceLineEndings(" ");

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
