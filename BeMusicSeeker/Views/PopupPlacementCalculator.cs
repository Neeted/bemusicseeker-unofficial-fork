using System;
using System.Windows;

namespace BeMusicSeeker.Views;

/// <summary>開く側と高さを保ったまま、内容幅の変化に合わせて再生設定の横位置を決めます。</summary>
/// <param name="Available">作業領域のうち、選んだ側で基準要素と重ならずに使える範囲です。</param>
/// <param name="AnchorLeft">基準要素の左端です。ポップアップの相対位置の原点に使います。</param>
internal readonly record struct PopupPlacement(Rect Available, double AnchorLeft)
{
    /// <summary>希望幅を使える範囲に収め、基準要素の左端に最も近い横位置の矩形を返します。</summary>
    internal Rect BoundsForWidth(double desiredWidth)
    {
        double width = Math.Min(desiredWidth, Available.Width);
        double left = Math.Max(Available.Left, Math.Min(AnchorLeft, Available.Right - width));
        return new Rect(left, Available.Top, width, Available.Height);
    }
}

/// <summary>
/// 基準要素に付随するポップアップの外形を、基準要素のあるモニターの作業領域の内側へ決める純粋な計算です。
/// 位置と大きさだけを扱い、画面・モニター・DPIの取得は呼び出し側が行います。
/// </summary>
internal static class PopupPlacementCalculator
{
    /// <summary>
    /// 下、上、右、左の順に、縮小せず基準要素へ接して出せる配置を選び、どれにも収まらなければ上下の広い側へ高さを制限して出します。
    /// </summary>
    /// <param name="workArea">基準要素のあるモニターの作業領域。基準要素と同じ座標系（DIP）で、原点は負でも構いません。</param>
    /// <param name="anchor">基準要素の矩形。</param>
    /// <param name="naturalSize">縮小しないポップアップの大きさ。作業領域を超える軸は作業領域の大きさへ丸めます。</param>
    /// <returns>開いた側で幅を調整できる範囲と基準位置。高さが自然な高さより小さい場合は、内容側のスクロールで到達させます。</returns>
    /// <remarks>
    /// 上下では左端を基準要素の左端へ揃えて作業領域の内側へ寄せ、左右では上端を基準要素の上端へ揃えて作業領域の内側へ寄せます。
    /// 上下の空きは作業領域の内側だけで測り、同じ広さなら下を選びます。
    /// </remarks>
    internal static PopupPlacement Calculate(Rect workArea, Rect anchor, Size naturalSize)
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
        if (height <= below)
        {
            return Vertical(anchor.Bottom, height);
        }

        if (height <= above)
        {
            return Vertical(anchor.Top - height, height);
        }

        double top = Math.Max(workArea.Top, Math.Min(anchor.Top, workArea.Bottom - height));
        double rightStart = Math.Clamp(anchor.Right, workArea.Left, workArea.Right);
        if (width <= workArea.Right - rightStart)
        {
            return new PopupPlacement(new Rect(rightStart, top, workArea.Right - rightStart, height), anchor.Left);
        }

        double leftEnd = Math.Clamp(anchor.Left, workArea.Left, workArea.Right);
        if (width <= leftEnd - workArea.Left)
        {
            return new PopupPlacement(new Rect(workArea.Left, top, leftEnd - workArea.Left, height), anchor.Left);
        }

        return below >= above ? Vertical(anchor.Bottom, below) : Vertical(workArea.Top, above);

        PopupPlacement Vertical(double y, double availableHeight)
            => new(new Rect(workArea.Left, Math.Clamp(y, workArea.Top, workArea.Bottom - availableHeight),
                workArea.Width, availableHeight), anchor.Left);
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
