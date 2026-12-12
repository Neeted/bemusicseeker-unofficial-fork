#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BeMusicSeeker.Views;

/// <summary>メインウィンドウのWPF枠とネイティブ描画が接する位置を、画面の物理ピクセルで揃えます。</summary>
internal static class WindowChromeFrameBounds
{
    /// <summary>表示中の枠の内辺を、枠を描くWPFウィンドウ側のDPIで求めます。</summary>
    internal static Rect GetInnerScreenBounds(Border frame)
    {
        Point origin = frame.PointToScreen(new Point());
        Point end = frame.PointToScreen(new Point(frame.RenderSize.Width, frame.RenderSize.Height));
        return CalculateInnerScreenBounds(origin, end, frame.BorderThickness, VisualTreeHelper.GetDpi(frame));
    }

    /// <summary>物理座標に確定した外端から、WPFのレイアウト丸めを各辺に適用した厚さを除きます。</summary>
    internal static Rect CalculateInnerScreenBounds(Point origin, Point end, Thickness thickness, DpiScale dpi)
    {
        double left = origin.X + Math.Round(thickness.Left * dpi.DpiScaleX);
        double top = origin.Y + Math.Round(thickness.Top * dpi.DpiScaleY);
        double right = end.X - Math.Round(thickness.Right * dpi.DpiScaleX);
        double bottom = end.Y - Math.Round(thickness.Bottom * dpi.DpiScaleY);
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
}
