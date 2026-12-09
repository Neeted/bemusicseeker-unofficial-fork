#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

internal sealed partial class PlaybackBgaSession
{
    private sealed partial class LayerDecoder
    {
        // キャッシュは件数と BGRA 換算の画素バイト数を制限します。
        // 枠を超える単体も、その発火の復号結果と表示用の参照で扱えます。
        private const int MaxCachedImages = 32;
        private const long MaxCachedBytes = 32 * 1024 * 1024;

        private readonly List<CachedImage> imageCache = new();
        private long cachedBytes;
        private ImageRequest? currentImage;
        private ImageRequest? nextImage;
        private readonly Channel<bool> imageRequests = Channel.CreateBounded<bool>(1);
        private readonly Task imageWorker;

        private void SetImageEvents((PlaybackBgaEvent? Current, PlaybackBgaEvent? Next) requested, bool seek)
        {
            ImageRequest? previousCurrent = currentImage;
            ImageRequest? previousNext = nextImage;
            currentImage = SelectImage(requested.Current, previousCurrent, previousNext, seek);
            nextImage = SelectImage(requested.Next, previousCurrent, previousNext, seek);
            if (PendingImage() is not null)
            {
                imageRequests.Writer.TryWrite(true);
            }
        }

        private ImageRequest? SelectImage(PlaybackBgaEvent? item, ImageRequest? previousCurrent,
            ImageRequest? previousNext, bool seek)
        {
            if (item is not { FileName: { } name } imageEvent)
            {
                return null;
            }

            // 通常進行では、同じ発火の処理中の要求もそのまま使います。
            if (!seek && previousCurrent?.Event == imageEvent) { return previousCurrent; }
            if (!seek && previousNext?.Event == imageEvent) { return previousNext; }
            if (!ChartResourceExtensions.IsImageExtension(Path.GetExtension(name))) { return null; }

            // シーク時は要求を作り直し、保存上限外でも同じ素材の成功画像は引き継ぎます。
            var request = new ImageRequest(imageEvent, name);
            if ((FindPreparedImage(previousCurrent, name) ?? FindPreparedImage(previousNext, name)
                ?? FindCachedImage(name)) is { } bitmap)
            {
                request.Complete(bitmap);
            }
            return request;
        }

        private ImageRequest? PendingImage() =>
            currentImage is { Completed: false } ? currentImage :
            nextImage is { Completed: false } ? nextImage : null;

        private void CloseImages()
        {
            currentImage = null;
            nextImage = null;
            imageCache.Clear();
            cachedBytes = 0;
            imageRequests.Writer.TryComplete();
        }

        private async Task ReadImagesAsync()
        {
            while (await imageRequests.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                imageRequests.Reader.TryRead(out _);
                while (true)
                {
                    ImageRequest? request;
                    lock (gate)
                    {
                        request = PendingImage();
                        if (request is null)
                        {
                            break;
                        }

                        // 同じ素材が続く場合は、現在の枠やその直前に保存した結果を再利用します。
                        if ((FindPreparedImage(currentImage, request.Name) ?? FindCachedImage(request.Name)) is { } bitmap)
                        {
                            request.Complete(bitmap);
                            continue;
                        }
                    }

                    PrepareImage(request);
                }
            }
        }

        private void PrepareImage(ImageRequest request)
        {
            BitmapSource? bitmap = null;
            Exception? failure = null;
            try
            {
                string? path = resources.Resolve(request.Name);
                lock (gate)
                {
                    // 解決先を調べている間に不要になった素材は開きません。
                    if (!IsRequested(request)) { return; }
                }

                if (path is not null)
                {
                    bitmap = ReadImage(path, blackKey);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                failure = exception;
            }

            lock (gate)
            {
                if (!IsRequested(request)) { return; }
                request.Complete(bitmap);
                if (bitmap is not null)
                {
                    CacheImage(request.Name, bitmap);
                }
            }

            if (failure is not null)
            {
                ReportFailure(failure, request.Event.Start);
            }
        }

        // 枠の同一性で、通過済みイベントやシーク前の読取り結果を破棄します。
        private bool IsRequested(ImageRequest request) => request == currentImage || request == nextImage;

        private static BitmapSource? FindPreparedImage(ImageRequest? request, string name) =>
            request is { Bitmap: { } bitmap } && request.Name == name ? bitmap : null;

        private BitmapSource? FindCachedImage(string name)
        {
            foreach (CachedImage image in imageCache)
            {
                // 大小を区別するディレクトリでは別の素材になり得ます。
                if (image.Name == name) { return image.Bitmap; }
            }

            return null;
        }

        private void CacheImage(string name, BitmapSource bitmap)
        {
            long pixels = (long)bitmap.PixelWidth * bitmap.PixelHeight;
            if (pixels > MaxCachedBytes / 4) { return; }

            long bytes = pixels * 4;
            while (imageCache.Count == MaxCachedImages || cachedBytes + bytes > MaxCachedBytes)
            {
                cachedBytes -= imageCache[0].Bytes;
                imageCache.RemoveAt(0);
            }
            imageCache.Add(new CachedImage(name, bitmap, bytes));
            cachedBytes += bytes;
        }

        private sealed class ImageRequest(PlaybackBgaEvent item, string name)
        {
            public PlaybackBgaEvent Event { get; } = item;
            public string Name { get; } = name;
            public BitmapSource? Bitmap { get; private set; }
            public bool Completed { get; private set; }

            public void Complete(BitmapSource? bitmap)
            {
                Bitmap = bitmap;
                Completed = true;
            }
        }

        private readonly record struct CachedImage(string Name, BitmapSource Bitmap, long Bytes);
    }

    private static BitmapSource ReadImage(string path, bool blackKey)
    {
        using FileStream stream = File.OpenRead(path);
        BitmapSource image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        bool needsConversion = image.Format != PixelFormats.Bgra32;
        if (needsConversion)
        {
            image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        }

        if (blackKey)
        {
            int stride = checked(image.PixelWidth * 4);
            byte[] pixels = GC.AllocateUninitializedArray<byte>(checked(stride * image.PixelHeight));
            image.CopyPixels(pixels, stride, 0);
            RemovePureBlack(pixels);
            image = BitmapSource.Create(image.PixelWidth, image.PixelHeight, image.DpiX, image.DpiY,
                PixelFormats.Bgra32, null, pixels, stride);
        }
        else if (needsConversion)
        {
            // BGRA への画素変換も背景側で終えます。
            image = new CachedBitmap(image, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        }

        image.Freeze();
        return image;
    }

    private static void RemovePureBlack(Span<byte> bgra)
    {
        for (int offset = 0; offset < bgra.Length; offset += 4)
        {
            if ((bgra[offset] | bgra[offset + 1] | bgra[offset + 2]) == 0)
            {
                bgra[offset + 3] = 0;
            }
        }
    }
}
