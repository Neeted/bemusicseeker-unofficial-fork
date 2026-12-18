#nullable enable
using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    private static readonly Brush Pearl = CreateBar(0x858e9a, 0xe2e7ec, 0xf4f6fa);
    private static readonly Brush Sky = CreateBar(0x1684d2, 0x68cdfb, 0xb1efff);

    /// <summary>PMS-beatの下段はパール、上段は空色の反射を持つバーです。</summary>
    internal static Brush PmsBeat(int color) => color == 0xe2e7ec ? Pearl : Sky;

    private static Brush CreateBar(int low, int tint, int rim)
    {
        var drawing = new DrawingGroup();
        using (DrawingContext dc = drawing.Open())
        {
            dc.DrawRoundedRectangle(Gradient([0, .095, .27, .42, .71, .91, 1], [low, tint, rim, tint, low, low, tint],
                Colors.White, 0, false), null, new Rect(0, 0, 1, 1), .03, .1);
            var light = new SolidColorBrush(Color.FromArgb(128, 255, 255, 255));
            dc.DrawRectangle(light, null, new Rect(.03, .02, .94, .09));
            dc.DrawRectangle(light, null, new Rect(.23, .13, .025, .7));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(110, 5, 19, 43)), null, new Rect(.03, .86, .94, .11));
        }
        return Frozen(drawing);
    }

    /// <summary>真円を水平に切り、四隅を描画高の1/4の半径で丸めたPOPの表情を、透過・乗算済みBGRAの画素にします。</summary>
    /// <remarks>帯と球面を同じ法線・切断面の陰影で暗くします。輪郭線・光沢・背景への影は付けません。</remarks>
    internal static BitmapSource Pop(int width, int height, int rgb, bool closed)
    {
        const int samples = 4;
        const int count = samples * samples;
        double radius = width * 0.5;
        double cut = Math.Min(height * 0.5, radius * 0.88);
        // 水平辺に接し、元の円に内接する円弧を、元の円との接点から水平辺まで使う。
        double cornerRadius = cut * 0.5;
        double centerY = cut - cornerRadius;
        double centerDistance = radius - cornerRadius;
        double centerX = Math.Sqrt(centerDistance * centerDistance - centerY * centerY);
        double tangentY = radius * centerY / centerDistance;
        Color pigment = FromRgb(rgb);
        Color stripe = FromRgb(0xe9ebef);
        Color ink = FromRgb(0x152131);
        byte[] pixels = new byte[width * height * 4];
        for (int row = 0; row < height; row++)
        {
            for (int col = 0; col < width; col++)
            {
                double red = 0, green = 0, blue = 0;
                int inside = 0;
                for (int sy = 0; sy < samples; sy++)
                {
                    double y = row + (sy + 0.5) / samples - height * 0.5;
                    if (Math.Abs(y) > cut) { continue; }
                    for (int sx = 0; sx < samples; sx++)
                    {
                        double x = col + (sx + 0.5) / samples - radius;
                        double distance = (x * x + y * y) / (radius * radius);
                        if (distance > 1) { continue; }
                        if (Math.Abs(y) > tangentY && Math.Abs(x) > centerX)
                        {
                            double dx = Math.Abs(x) - centerX;
                            double dy = Math.Abs(y) - centerY;
                            if (dx * dx + dy * dy > cornerRadius * cornerRadius) { continue; }
                        }
                        double normal = Math.Sqrt(1 - distance);
                        double shade = (0.59 + 0.41 * Math.Pow(normal, 0.65))
                            * (1 - 0.19 * Smooth((Math.Abs(y) / cut - 0.47) / 0.53))
                            * (1 - 0.086 * Smooth(0.5 + y / (2 * cut)));
                        Color color = Math.Abs(y) < cut * 0.275 ? stripe : pigment;
                        if (cut >= 3 && width >= 9 && InEye((Math.Abs(x) - width * 0.185) / cut, y / cut))
                        {
                            color = ink;
                            shade = 1;
                        }
                        red += color.R * shade;
                        green += color.G * shade;
                        blue += color.B * shade;
                        inside++;
                    }
                }
                int offset = (row * width + col) * 4;
                pixels[offset] = (byte)Math.Round(blue / count);
                pixels[offset + 1] = (byte)Math.Round(green / count);
                pixels[offset + 2] = (byte)Math.Round(red / count);
                pixels[offset + 3] = (byte)Math.Round(255d * inside / count);
            }
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        image.Freeze();
        return image;

        bool InEye(double x, double y) => closed
            ? Math.Abs(x) < 0.19 && Math.Abs(y + 0.45 + 3.5 * x * x) < 0.061
            : x * x / (0.112 * 0.112) + (y + 0.57) * (y + 0.57) / (0.185 * 0.185) < 1;

        static double Smooth(double value)
        {
            double t = Math.Clamp(value, 0, 1);
            return t * t * (3 - 2 * t);
        }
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
