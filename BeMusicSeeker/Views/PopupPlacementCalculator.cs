using System;
using System.Windows;

namespace BeMusicSeeker.Views;

/// <summary>
/// 基準要素に付随するポップアップの外形を、基準要素のあるモニターの作業領域の内側へ決める純粋な計算です。
/// 位置と大きさだけを扱い、画面・モニター・DPIの取得は呼び出し側が行います。
/// </summary>
internal static class PopupPlacementCalculator
{
    /// <summary>
    /// 上下の広い側、右、左の順に、縮小せず基準要素へ接して出せる配置を選び、どれにも収まらなければ上下の広い側へ高さを制限して出します。
    /// </summary>
    /// <param name="workArea">基準要素のあるモニターの作業領域。基準要素と同じ座標系（DIP）で、原点は負でも構いません。</param>
    /// <param name="anchor">基準要素の矩形。</param>
    /// <param name="naturalSize">縮小しないポップアップの大きさ。作業領域を超える軸は作業領域の大きさへ丸めます。</param>
    /// <returns>常に作業領域へ含まれる外形矩形。高さが自然な高さより小さい場合は、内容側のスクロールで到達させます。</returns>
    /// <remarks>
    /// 上下では左端を基準要素の左端へ揃えて作業領域の内側へ寄せ、左右では上端を基準要素の上端へ揃えて作業領域の内側へ寄せます。
    /// 上下の空きは作業領域の内側だけで測り、同じ広さなら下を選びます。
    /// </remarks>
    internal static Rect Calculate(Rect workArea, Rect anchor, Size naturalSize)
    {
        Validate(workArea, nameof(workArea));
        Validate(anchor, nameof(anchor));
        if (!double.IsFinite(naturalSize.Width) || !double.IsFinite(naturalSize.Height)
            || naturalSize.Width < 0 || naturalSize.Height < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(naturalSize));
        }

        double width = Math.Min(naturalSize.Width, workArea.Width);
        double height = Math.Min(naturalSize.Height, workArea.Height);
        double above = Math.Clamp(anchor.Top - workArea.Top, 0, workArea.Height);
        double below = Math.Clamp(workArea.Bottom - anchor.Bottom, 0, workArea.Height);
        bool preferBelow = below >= above;
        double verticalSpace = preferBelow ? below : above;
        if (height <= verticalSpace)
        {
            return Vertical(workArea, anchor, width, height, preferBelow);
        }

        if (width <= Math.Max(0, workArea.Right - anchor.Right))
        {
            return Horizontal(workArea, anchor, width, height, anchor.Right);
        }

        if (width <= Math.Max(0, anchor.Left - workArea.Left))
        {
            return Horizontal(workArea, anchor, width, height, anchor.Left - width);
        }

        return Vertical(workArea, anchor, width, verticalSpace, preferBelow);
    }

    private static Rect Vertical(Rect workArea, Rect anchor, double width, double height, bool below)
    {
        double left = Math.Clamp(anchor.Left, workArea.Left, workArea.Right - width);
        double top = below ? anchor.Bottom : anchor.Top - height;
        top = Math.Clamp(top, workArea.Top, workArea.Bottom - height);
        return new Rect(left, top, width, height);
    }

    private static Rect Horizontal(Rect workArea, Rect anchor, double width, double height, double left)
    {
        double top = Math.Min(anchor.Top, workArea.Bottom - height);
        top = Math.Max(top, workArea.Top);
        return new Rect(Math.Clamp(left, workArea.Left, workArea.Right - width), top, width, height);
    }

    private static void Validate(Rect rectangle, string name)
    {
        if (rectangle.IsEmpty || !double.IsFinite(rectangle.Left) || !double.IsFinite(rectangle.Top)
            || !double.IsFinite(rectangle.Right) || !double.IsFinite(rectangle.Bottom)
            || rectangle.Width <= 0 || rectangle.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }
}
