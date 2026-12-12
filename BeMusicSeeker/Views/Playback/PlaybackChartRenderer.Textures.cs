#nullable enable
using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct2D1;

namespace BeMusicSeeker.Views;

internal sealed partial class PlaybackChartRenderer
{
    /// <summary>表示寸法の画素数を求めます。空の画像は作らないため、最小を1画素にします。</summary>
    internal static int PixelLength(double length) => Math.Max(1, (int)Math.Round(length));

    /// <summary>図形の範囲を指定した画素数へ写し、アンチエイリアスした素材を描画先へ転送します。</summary>
    /// <remarks>
    /// 表示と同じ画素数で作ると、描画時に拡縮せずに済みます。
    /// 高解像度の素材を毎フレーム線形補間で大きく縮めると、補間が画素を間引いて輪郭が欠けるためです。
    /// </remarks>
    internal static PlaybackViewerBitmap CreateTexture(ID2D1DeviceContext target, Rect bounds, int width, int height,
        Action<DrawingContext> draw)
    {
        double scaleX = width / bounds.Width;
        double scaleY = height / bounds.Height;
        return CreateTexture(target, width, height, dc =>
        {
            dc.PushTransform(new MatrixTransform(scaleX, 0, 0, scaleY, -bounds.X * scaleX, -bounds.Y * scaleY));
            draw(dc);
            dc.Pop();
        });
    }

    /// <summary>画素座標で描いた素材を描画先へ転送します。画像は高品質の補間で拡縮します。</summary>
    internal static PlaybackViewerBitmap CreateTexture(ID2D1DeviceContext target, int width, int height, Action<DrawingContext> draw)
    {
        BitmapSource image = CaptureTexture(width, height, draw);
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
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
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
