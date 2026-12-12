#nullable enable
using System;

namespace BeMusicSeeker.Models;

/// <summary>ノーツ表示時間(ms)と緑数字の換算です。保存するのはミリ秒だけで、緑数字は表示と入力のための値です。</summary>
/// <remarks>緑数字はミリ秒の3/5を整数に丸めた値です。decimalで計算し、2進浮動小数の誤差で中点が丸め違いになるのを避けます。</remarks>
internal static class PlaybackChartViewerGreenNumber
{
    /// <summary>ノーツ表示時間として保存できる最小のミリ秒です。</summary>
    internal const double MinimumMilliseconds = 1;

    /// <summary>ノーツ表示時間として保存できる最大のミリ秒です。</summary>
    internal const double MaximumMilliseconds = 5000;

    /// <summary>保存したミリ秒に対応する緑数字を、四捨五入（中点は0から遠い方）で求めます。</summary>
    internal static int FromMilliseconds(double milliseconds)
        => (int)Math.Round((decimal)milliseconds * 3 / 5, MidpointRounding.AwayFromZero);

    /// <summary>確定した緑数字をミリ秒へ換算し、小数第2位に丸めます。保存できる範囲に収まらなければ偽を返します。</summary>
    internal static bool TryToMilliseconds(int greenNumber, out double milliseconds)
    {
        decimal converted = Math.Round((decimal)greenNumber * 5 / 3, 2, MidpointRounding.AwayFromZero);
        milliseconds = (double)converted;
        return converted >= (decimal)MinimumMilliseconds && converted <= (decimal)MaximumMilliseconds;
    }
}
