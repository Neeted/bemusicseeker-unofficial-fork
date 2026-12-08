#nullable enable

using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

/// <summary>譜面の隣に、同じ曲内時刻で有効なBGAをベースから順に重ねて表示します。</summary>
public sealed class PlaybackBgaSurface : FrameworkElement
{
    private PlaybackBgaFrames frames;

    /// <summary>各素材の縦横比を保って描画します。同じフレームの間は再描画を要求しません。</summary>
    internal void SetFrames(PlaybackBgaFrames value)
    {
        if (frames == value) { return; }
        frames = value;
        InvalidateVisual();
    }

    /// <summary>黒い表示範囲の中央へ、ベース、中間、上位の素材をそれぞれ収めます。</summary>
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        Size size = RenderSize;
        drawingContext.DrawRectangle(Brushes.Black, null, new Rect(size));
        DrawLayer(frames.Base);
        DrawLayer(frames.Layer);
        DrawLayer(frames.Upper);

        void DrawLayer(BitmapSource? image)
        {
            if (image is null) { return; }
            double scale = Math.Min(size.Width / image.PixelWidth, size.Height / image.PixelHeight);
            double width = image.PixelWidth * scale;
            double height = image.PixelHeight * scale;
            drawingContext.DrawImage(image, new Rect((size.Width - width) / 2, (size.Height - height) / 2, width, height));
        }
    }
}
