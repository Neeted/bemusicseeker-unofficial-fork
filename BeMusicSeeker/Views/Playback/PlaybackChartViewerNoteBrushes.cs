#nullable enable
using System;
using System.Windows;
using System.Windows.Media;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

/// <summary>装飾ノーツの固定テクスチャを作るための、凍結済みの配色を用意します。</summary>
internal static class PlaybackChartViewerNoteBrushes
{
    private static readonly double[] MetalStops = [0, .16, .22, .285, .35, .51, .73, .885, 1];
    private static readonly double[] PastelStops = [.05, .5, .94];
    private static readonly BeatBrushes Scratch = PrepareBeat(
        [0xb60008, 0xe22c36, 0xf4535c, 0xffd3d2, 0xf96368, 0xed0b14, 0x9e060c, 0xb9151a, 0x8d060c], 0xff989e,
        [0xfe8887, 0xdb5759, 0xa92329], [0x57090c, 0xef555c, 0xff9d9f, 0xffd7d7]);
    private static readonly BeatBrushes White = PrepareBeat(
        [0x828282, 0xa4a4a4, 0xb5b5b5, 0xeeeeee, 0xa1a1a1, 0x737373, 0x424242, 0x686868, 0x404040], 0xffffff,
        [0xe0e0e0, 0xaeaeae, 0x727272], [0x424242, 0x888888, 0xdadada, 0xfcfcfc]);
    private static readonly BeatBrushes Blue = PrepareBeat(
        [0x213df1, 0x4967f4, 0x7894fc, 0xe0e8ff, 0x5978f2, 0x223fe1, 0x0a17be, 0x182bd0, 0x0c188e], 0xdae7ff,
        [0x8ccbff, 0x50a5e7, 0x1677c2], [0x13207a, 0x146ce9, 0x19bafe, 0x38f4e7]);

    /// <summary>装飾されたbeat系ノーツのブラシを元の鍵色から選びます。上ホイールは青鍵、下は皿に対応します。</summary>
    internal static Brush GetBeat(PlaybackChartViewerNoteSkin skin, int color)
    {
        BeatBrushes brushes = color switch
        {
            PlaybackChartViewerLanes.WhiteNote => White,
            PlaybackChartViewerLanes.BlueNote or PlaybackChartViewerLanes.WheelUpNote => Blue,
            PlaybackChartViewerLanes.ScratchNote or PlaybackChartViewerLanes.WheelDownNote => Scratch,
            _ => throw new ArgumentOutOfRangeException(nameof(color)),
        };
        return skin switch
        {
            PlaybackChartViewerNoteSkin.Default => brushes.Default,
            PlaybackChartViewerNoteSkin.Pastel => brushes.Pastel,
            PlaybackChartViewerNoteSkin.Light => brushes.Light,
            _ => throw new ArgumentOutOfRangeException(nameof(skin)),
        };
    }

    /// <summary>PMS専用Defaultの、レーン色・白・レーン色を等幅で切り替えるブラシです。</summary>
    internal static Brush CreatePms(int rgb)
    {
        Color color = FromRgb(rgb);
        var brush = new LinearGradientBrush(
            [new(color, 0), new(color, 1d / 3), new(Colors.White, 1d / 3),
             new(Colors.White, 2d / 3), new(color, 2d / 3), new(color, 1)],
            new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private static BeatBrushes PrepareBeat(int[] metal, int tint, int[] pastel, int[] light)
    {
        var metallic = new DrawingGroup();
        using (DrawingContext dc = metallic.Open())
        {
            DrawBands(dc, MetalStops, metal, FromRgb(tint), .32, Colors.Black, .41, beveled: false);
        }

        var beveled = new DrawingGroup();
        using (DrawingContext dc = beveled.Open())
        {
            DrawBands(dc, PastelStops, pastel, Colors.White, .22, FromRgb(0x100d10), .21, beveled: true);
        }

        var stepped = new DrawingGroup();
        using (DrawingContext dc = stepped.Open())
        {
            DrawLayer(0, 0, 0);
            DrawLayer(1, .035, .18);
            DrawLayer(2, .065, .30);
            DrawLayer(3, .085, .39);

            void DrawLayer(int index, double x, double y)
                => dc.DrawRectangle(new SolidColorBrush(FromRgb(light[index])), null, new Rect(x, y, 1 - 2 * x, 1 - 2 * y));
        }

        return new BeatBrushes(Frozen(metallic), Frozen(beveled), Frozen(stepped));
    }

    private static void DrawBands(DrawingContext dc, double[] offsets, int[] palette, Color tint, double topWeight,
        Color shadow, double bottomWeight, bool beveled)
    {
        dc.DrawRectangle(Gradient(offsets, palette, tint, topWeight, beveled), null, new Rect(0, 0, 1, .2));
        dc.DrawRectangle(Gradient(offsets, palette, Colors.Black, 0, beveled), null, new Rect(0, .2, 1, .6));
        dc.DrawRectangle(Gradient(offsets, palette, shadow, bottomWeight, beveled), null, new Rect(0, .8, 1, .2));
    }

    private static LinearGradientBrush Gradient(double[] offsets, int[] palette, Color tint, double weight, bool beveled)
    {
        var stops = new GradientStopCollection();
        if (beveled)
        {
            Color left = Mix(FromRgb(palette[0]), tint, weight);
            Color highlight = Mix(left, Colors.White, .24);
            stops.Add(new GradientStop(highlight, 0));
            stops.Add(new GradientStop(highlight, .04));
            stops.Add(new GradientStop(left, .04));
        }

        for (int i = 0; i < palette.Length; i++)
        {
            stops.Add(new GradientStop(Mix(FromRgb(palette[i]), tint, weight), offsets[i]));
        }

        if (beveled)
        {
            Color right = Mix(FromRgb(palette[^1]), tint, weight);
            Color shade = Mix(right, FromRgb(0x170d11), .23);
            stops.Add(new GradientStop(right, .96));
            stops.Add(new GradientStop(shade, .96));
            stops.Add(new GradientStop(shade, 1));
        }
        return new LinearGradientBrush(stops, new Point(0, 0), new Point(1, 0));
    }

    private static Brush Frozen(DrawingGroup drawing)
    {
        var brush = new DrawingBrush(drawing);
        brush.Freeze();
        return brush;
    }

    private static Color FromRgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Color Mix(Color from, Color to, double weight) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * weight),
        (byte)Math.Round(from.G + (to.G - from.G) * weight),
        (byte)Math.Round(from.B + (to.B - from.B) * weight));

    private readonly record struct BeatBrushes(Brush Default, Brush Pastel, Brush Light);
}
