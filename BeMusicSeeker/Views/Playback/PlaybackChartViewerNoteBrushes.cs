#nullable enable
using System;
using System.Windows;
using System.Windows.Media;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

/// <summary>レーン色を保ったノーツ頭の装飾ブラシを作ります。</summary>
internal static class PlaybackChartViewerNoteBrushes
{
    /// <summary>ノーツ頭を一回の矩形描画で描ける、凍結済みの装飾ブラシを返します。</summary>
    internal static Brush Create(PlaybackChartViewerNoteSkin skin, int rgb)
    {
        var color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        Brush brush = CreatePattern(skin, color);
        brush.Freeze();
        return brush;
    }

    private static Brush CreatePattern(PlaybackChartViewerNoteSkin skin, Color color)
    {
        if (skin == PlaybackChartViewerNoteSkin.Default)
        {
            // 縦の反射帯を横方向の陰影と一つのブラシに集約し、高密度時も頭一つを一回で描きます。
            return new LinearGradientBrush(
                [
                    new(Mix(color, Colors.White, 0.36), 0),
                    new(Mix(color, Colors.White, 0.14), 0.25),
                    new(Mix(color, Colors.White, 0.28), 0.32),
                    new(Mix(color, Colors.White, 0.83), 0.35),
                    new(Mix(color, Colors.White, 0.23), 0.38),
                    new(color, 0.49),
                    new(Mix(color, Colors.Black, 0.40), 1),
                ], new Point(), new Point(1, 0));
        }

        var drawing = new DrawingGroup();
        using (DrawingContext dc = drawing.Open())
        {
            if (skin == PlaybackChartViewerNoteSkin.Pastel)
            {
                var fill = new LinearGradientBrush(Mix(color, Colors.White, 0.51), Mix(color, Colors.White, 0.24),
                    new Point(), new Point(1, 0));
                dc.DrawRectangle(fill, null, new Rect(0, 0, 1, 1));
                dc.DrawRectangle(new SolidColorBrush(Mix(color, Colors.White, 0.72)), null, new Rect(0, 0, 1, 0.20));
                dc.DrawRectangle(new SolidColorBrush(Mix(color, Colors.Black, 0.15)), null, new Rect(0, 0.80, 1, 0.20));
            }
            else
            {
                var shine = new LinearGradientBrush(
                    [
                        new(color, 0),
                        new(Mix(color, Colors.White, 0.72), 0.38),
                        new(Mix(color, Colors.White, 0.68), 0.62),
                        new(color, 1),
                    ], new Point(), new Point(0, 1));
                dc.DrawRectangle(new SolidColorBrush(Mix(color, Colors.Black, 0.68)), null, new Rect(0, 0, 1, 1));
                dc.DrawRoundedRectangle(shine, null, new Rect(0.035, 0.16, 0.93, 0.68), 0.04, 0.16);
            }
        }

        return new DrawingBrush(drawing);
    }

    private static Color Mix(Color from, Color to, double weight) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * weight),
        (byte)Math.Round(from.G + (to.G - from.G) * weight),
        (byte)Math.Round(from.B + (to.B - from.B) * weight));
}
