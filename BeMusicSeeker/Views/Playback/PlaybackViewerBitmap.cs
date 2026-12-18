#nullable enable
using System;
using System.Buffers;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ribbit.Media.Video;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DXGI;
using Vortice.Mathematics;
using D2DPixelFormat = Vortice.DCommon.PixelFormat;
using Point = System.Windows.Point;
using Premultiply = Vortice.Direct2D1.Effects.Premultiply;
using Rect = System.Windows.Rect;

namespace BeMusicSeeker.Views;

/// <summary>一つのDirect2D画像を描画先と同じデバイスに保持します。動画の同寸フレームは画素だけを更新します。</summary>
internal sealed class PlaybackViewerBitmap(ID2D1DeviceContext target) : IDisposable
{
    private static readonly D2DPixelFormat bitmapFormat = new(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied);

    private readonly int maximumBitmapSize = (int)target.MaximumBitmapSize;
    private ID2D1Bitmap? bitmap;
    private ID2D1Bitmap1? videoInput;
    private ID2D1Effect? premultiply;
    private object? source;

    /// <summary>同じ描画スレッドのスプライトバッチに渡すアトラスです。所有権はこの画像に残ります。</summary>
    internal ID2D1Bitmap? Bitmap => bitmap;

    /// <summary>同じ画像の再転送を避け、画像が消えたときはデバイス側の保持も解きます。</summary>
    internal unsafe void SetSource(BitmapSource? value)
    {
        if (ReferenceEquals(source, value)) { return; }
        if (value is null)
        {
            Dispose();
            return;
        }

        ReleaseVideoResources();
        BitmapSource pixels = value;
        // 表示可能な解像度を超える画像も、縦横比を保って一枚のテクスチャに収めます。
        double scale = (double)maximumBitmapSize / Math.Max(pixels.PixelWidth, pixels.PixelHeight);
        if (scale < 1)
        {
            pixels = new TransformedBitmap(pixels, new ScaleTransform(scale, scale));
        }
        if (pixels.Format != PixelFormats.Pbgra32)
        {
            pixels = new FormatConvertedBitmap(pixels, PixelFormats.Pbgra32, null, 0);
        }
        int stride = checked(pixels.PixelWidth * 4);
        int length = checked(stride * pixels.PixelHeight);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            fixed (byte* pointer = buffer)
            {
                nint address = (nint)pointer;
                pixels.CopyPixels(Int32Rect.Empty, address, length, stride);
                var size = new SizeI(pixels.PixelWidth, pixels.PixelHeight);
                if (bitmap is not null && bitmap.PixelSize == size)
                {
                    bitmap.CopyFromMemory(address, (uint)stride).CheckError();
                }
                else
                {
                    var properties = new BitmapProperties(bitmapFormat, 96, 96);
                    ID2D1Bitmap replacement = target.CreateBitmap(size, address, (uint)stride, properties);
                    bitmap?.Dispose();
                    bitmap = replacement;
                }
            }
            source = value;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>新しい動画フレームの所有済みBGRAを転送し、拡縮用にGPU上でアルファを乗算します。</summary>
    /// <remarks>描画対象を設定して BeginDraw した後、クリップの外から呼びます。</remarks>
    internal void SetVideoFrame(VideoFrame value)
    {
        if (ReferenceEquals(source, value)) { return; }

        int largestSide = Math.Max(value.Width, value.Height);
        if (largestSide <= maximumBitmapSize)
        {
            UploadVideo(value.Pixels.Span, new SizeI(value.Width, value.Height), value.Stride);
        }
        else
        {
            double scale = (double)maximumBitmapSize / largestSide;
            int width = Math.Max(1, (int)Math.Round(value.Width * scale));
            int height = Math.Max(1, (int)Math.Round(value.Height * scale));
            int stride = checked(width * 4);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(checked(stride * height));
            try
            {
                // デバイスの上限を越える場合だけ縮小します。元のBGRAを画素単位で選び、透明色も保持します。
                ReadOnlySpan<byte> pixels = value.Pixels.Span;
                for (int y = 0; y < height; y++)
                {
                    int sourceY = (int)((y + 0.5) * value.Height / height);
                    int sourceRow = sourceY * value.Stride;
                    int destinationRow = y * stride;
                    for (int x = 0; x < width; x++)
                    {
                        int sourceX = (int)((x + 0.5) * value.Width / width);
                        pixels.Slice(sourceRow + sourceX * 4, 4).CopyTo(buffer.AsSpan(destinationRow + x * 4, 4));
                    }
                }
                UploadVideo(buffer, new SizeI(width, height), stride);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        source = value;
    }

    private unsafe void UploadVideo(ReadOnlySpan<byte> pixels, SizeI size, int stride)
    {
        fixed (byte* pointer = pixels)
        {
            if (videoInput is null || videoInput.PixelSize != size)
            {
                videoInput?.Dispose();
                videoInput = null;
                bitmap?.Dispose();
                bitmap = null;
                // BGRAのD2Dビットマップはstraight指定を受け付けないため、値をそのまま効果の入力に渡します。
                videoInput = target.CreateBitmap(size, (nint)pointer, (uint)stride,
                    new BitmapProperties1(bitmapFormat, 96, 96, BitmapOptions.None));
                bitmap = target.CreateBitmap(size, nint.Zero, 0,
                    new BitmapProperties1(bitmapFormat, 96, 96, BitmapOptions.Target));
            }
            else
            {
                videoInput.CopyFromMemory((nint)pointer, (uint)stride).CheckError();
            }
        }

        premultiply ??= new Premultiply(target);
        premultiply.SetInput(0, videoInput, true);
        // 元の画素位置で乗算してから補間し、透明な画素の色が隣の画素へ混じるのを防ぎます。
        using ID2D1Image? previousTarget = target.Target;
        using ID2D1Image output = premultiply.Output;
        Matrix3x2 previousTransform = target.Transform;
        UnitMode previousUnit = target.UnitMode;
        try
        {
            target.Target = bitmap;
            target.Transform = Matrix3x2.Identity;
            target.UnitMode = UnitMode.Pixels;
            target.DrawImage(output, null, null, InterpolationMode.NearestNeighbor, CompositeMode.SourceCopy);
        }
        finally
        {
            target.Target = previousTarget;
            target.UnitMode = previousUnit;
            target.Transform = previousTransform;
        }
    }

    /// <summary>転送済みの画像の画素数です。画像がなければ空です。</summary>
    internal SizeI PixelSize => bitmap?.PixelSize ?? default;

    /// <summary>
    /// 表示寸法で作った画像を、左上を物理画素の境目に揃えて指定の不透明度で等倍に描きます。拡縮しないため補間で輪郭がぼけません。
    /// </summary>
    internal void DrawAligned(Point topLeft, DpiScale dpi, float opacity = 1)
    {
        if (bitmap is not null)
        {
            Point origin = AlignToPixel(target, topLeft, dpi);
            SizeI size = bitmap.PixelSize;
            var destination = new RawRectF((float)origin.X, (float)origin.Y,
                (float)(origin.X + size.Width / dpi.DpiScaleX), (float)(origin.Y + size.Height / dpi.DpiScaleY));
            target.DrawBitmap(bitmap, destination, opacity, BitmapInterpolationMode.NearestNeighbor, null);
        }
    }

    /// <summary>描画先の平行移動を含め、DIPの点を最も近い物理画素の境目へ移します。</summary>
    internal static Point AlignToPixel(ID2D1DeviceContext target, Point point, DpiScale dpi)
    {
        Matrix3x2 transform = target.Transform;
        return new Point(
            Math.Round((point.X + transform.M31) * dpi.DpiScaleX) / dpi.DpiScaleX - transform.M31,
            Math.Round((point.Y + transform.M32) * dpi.DpiScaleY) / dpi.DpiScaleY - transform.M32);
    }

    /// <summary>既に転送した画像を指定したDIP矩形へ描きます。元のアルファと指定した不透明度を掛け合わせます。</summary>
    internal void Draw(Rect bounds, float opacity = 1)
    {
        if (bitmap is not null && bounds.Width > 0 && bounds.Height > 0 && opacity > 0)
        {
            var destination = new RawRectF((float)bounds.Left, (float)bounds.Top, (float)bounds.Right, (float)bounds.Bottom);
            target.DrawBitmap(bitmap, destination, opacity, BitmapInterpolationMode.Linear, null);
        }
    }

    /// <summary>画像と対応するデバイス資源を解放します。</summary>
    public void Dispose()
    {
        ReleaseVideoResources();
        bitmap?.Dispose();
        bitmap = null;
        source = null;
    }

    private void ReleaseVideoResources()
    {
        premultiply?.Dispose();
        premultiply = null;
        videoInput?.Dispose();
        videoInput = null;
    }
}
