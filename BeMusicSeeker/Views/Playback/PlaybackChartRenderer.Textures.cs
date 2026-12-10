#nullable enable
using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct2D1;

namespace BeMusicSeeker.Views;

internal sealed partial class PlaybackChartRenderer
{
    /// <summary>初期準備時に、固定図形を使うスキンの素材を描画先へ転送します。</summary>
    internal static PlaybackViewerBitmap CreateTexture(ID2D1DeviceContext target, Rect bounds, double scale,
        Action<DrawingContext> draw)
    {
        int width = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale));
        int height = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));
        double scaleX = width / bounds.Width;
        double scaleY = height / bounds.Height;
        BitmapSource image = CaptureTexture(width, height, dc =>
        {
            dc.PushTransform(new MatrixTransform(scaleX, 0, 0, scaleY, -bounds.X * scaleX, -bounds.Y * scaleY));
            draw(dc);
            dc.Pop();
        });

        var texture = new PlaybackViewerBitmap(target);
        try
        {
            texture.SetSource(image);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    private static BitmapSource CaptureTexture(int width, int height, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            draw(dc);
        }

        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }
}
