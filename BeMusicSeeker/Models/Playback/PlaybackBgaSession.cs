#nullable enable

using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ribbit.BMS;
using Ribbit.Logging;
using Ribbit.Media.Video;

namespace BeMusicSeeker.Models;

/// <summary>同じ曲内位置に対して表示できる各層の凍結済み画像です。</summary>
/// <param name="Base">ベースの画像。</param>
/// <param name="Layer">中間レイヤーの画像。</param>
/// <param name="Upper">上位レイヤーの画像。</param>
internal readonly record struct PlaybackBgaFrames(BitmapSource? Base, BitmapSource? Layer, BitmapSource? Upper)
{
    /// <summary>全層が空の表示です。</summary>
    internal static PlaybackBgaFrames Empty => default;
}

/// <summary>一曲分の BGA を要求された時刻に復号し、層ごとの表示画像を公開します。</summary>
/// <remarks>層ごとのワーカーが素材の入出力、復号器の読取りと解放を所有します。</remarks>
internal sealed class PlaybackBgaSession
{
    private readonly object gate = new();
    private readonly PlaybackBgaTimeline timeline;
    private readonly LayerDecoder[] layers;
    private Task? closeTask;

    /// <summary>同じ曲のイベント列と素材の解決先を使って表示を開始できるようにします。</summary>
    /// <param name="timeline">表示する曲の層別イベント列。</param>
    /// <param name="resources">発火した素材の解決先。</param>
    /// <param name="readVideoFrame">層が所有する復号器から、指定の素材時刻のフレームを読み取る同期処理。</param>
    internal PlaybackBgaSession(PlaybackBgaTimeline timeline, PlaybackBgaResources resources,
        Func<FfmpegVideoDecoder, TimeSpan, CancellationToken, VideoFrame>? readVideoFrame = null)
    {
        this.timeline = timeline;
        readVideoFrame ??= static (decoder, time, token) => decoder.ReadFrame(time, token);
        layers =
        [
            new LayerDecoder(gate, resources, 0, blackKey: false, readVideoFrame),
            new LayerDecoder(gate, resources, 1, timeline.BlackKeyLayers, readVideoFrame),
            new LayerDecoder(gate, resources, 2, timeline.BlackKeyLayers, readVideoFrame),
        ];
    }

    /// <summary>
    /// 現在位置の復号を要求し、利用可能な最新画像を取得します。素材とシークの切替時は旧画像を除外します。
    /// </summary>
    /// <param name="position">曲内時刻。</param>
    /// <param name="seekRevision">明示シークやループで更新される表示世代。</param>
    /// <returns>復号の完了を待たずに取得できる表示。閉鎖後は全層が空になります。</returns>
    internal PlaybackBgaFrames Update(TimeSpan position, long seekRevision)
    {
        lock (gate)
        {
            if (closeTask is not null)
            {
                return PlaybackBgaFrames.Empty;
            }

            return new PlaybackBgaFrames(
                layers[0].RequestFrame(new FrameRequest(timeline.GetEvent(0, position), position, seekRevision)),
                layers[1].RequestFrame(new FrameRequest(timeline.GetEvent(1, position), position, seekRevision)),
                layers[2].RequestFrame(new FrameRequest(timeline.GetEvent(2, position), position, seekRevision)));
        }
    }

    /// <summary>画像を直ちに空にし、開始済みの読取りと素材の解放が終わるまで非同期で待ちます。</summary>
    internal Task CloseAsync()
    {
        lock (gate)
        {
            return closeTask ??= Task.WhenAll(layers[0].Stop(), layers[1].Stop(), layers[2].Stop());
        }
    }

    private readonly record struct FrameRequest(PlaybackBgaEvent? Event, TimeSpan Position, long SeekRevision);

    private sealed class LayerDecoder
    {
        private readonly object gate;
        private readonly PlaybackBgaResources resources;
        private readonly int index;
        private readonly bool blackKey;
        private readonly Func<FfmpegVideoDecoder, TimeSpan, CancellationToken, VideoFrame> readVideoFrame;
        private readonly Channel<FrameRequest> requests = Channel.CreateBounded<FrameRequest>(
            new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
        private readonly Task worker;

        // gate は受付と画像の公開を直列化します。素材への入出力と復号は gate の外で行います。
        private FrameRequest latest;
        private CancellationTokenSource? inFlight;
        private BitmapSource? published;
        private bool settled = true;
        private bool stopped;

        // 復号器と変換済みの動画フレームは、この層のワーカーだけが使います。
        private PlaybackBgaEvent? mediaEvent;
        private FfmpegVideoDecoder? decoder;
        private VideoFrame? videoFrame;
        private BitmapSource? videoBitmap;

        internal LayerDecoder(object gate, PlaybackBgaResources resources, int index, bool blackKey,
            Func<FfmpegVideoDecoder, TimeSpan, CancellationToken, VideoFrame> readVideoFrame)
        {
            this.gate = gate;
            this.resources = resources;
            this.index = index;
            this.blackKey = blackKey;
            this.readVideoFrame = readVideoFrame;
            worker = ReadFramesAsync();
        }

        // 呼出元が gate を保持します。
        internal BitmapSource? RequestFrame(FrameRequest request)
        {
            bool sameEvent = latest.Event == request.Event;
            if (sameEvent && (settled || latest == request))
            {
                return published;
            }

            if (!sameEvent || latest.SeekRevision != request.SeekRevision)
            {
                published = null;
                // ネイティブ側はトークンを照会します。取消で UI スレッド上の復号処理は発生しません。
                inFlight?.Cancel();
            }

            latest = request;
            settled = false;
            requests.Writer.TryWrite(request);
            return published;
        }

        // 呼出元が gate を保持します。
        internal Task Stop()
        {
            stopped = true;
            published = null;
            inFlight?.Cancel();
            requests.Writer.TryComplete();
            return worker;
        }

        private async Task ReadFramesAsync()
        {
            try
            {
                while (await requests.Reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    FrameRequest request;
                    CancellationTokenSource cancellation;
                    lock (gate)
                    {
                        if (stopped)
                        {
                            break;
                        }
                        if (!requests.Reader.TryRead(out request) || settled)
                        {
                            continue;
                        }

                        cancellation = new CancellationTokenSource();
                        inFlight = cancellation;
                    }

                    BitmapSource? result = null;
                    Exception? failure = null;
                    bool publish;
                    try
                    {
                        result = ReadFrame(request, cancellation.Token);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        ReleaseDecoder();
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        ReleaseDecoder();
                        failure = exception;
                    }
                    finally
                    {
                        lock (gate)
                        {
                            publish = !cancellation.IsCancellationRequested;
                            if (publish)
                            {
                                published = result;
                                // 静止画・空の層・故障は同じイベントの時刻が進んでも読み直しません。
                                settled = decoder is null;
                            }
                            inFlight = null;
                            cancellation.Dispose();
                        }
                    }

                    if (publish && failure is not null)
                    {
                        ReportFailure(failure, request.Event?.Start);
                    }
                }
            }
            finally
            {
                ReleaseDecoder();
            }
        }

        private BitmapSource? ReadFrame(FrameRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mediaEvent != request.Event)
            {
                ReleaseDecoder();
                mediaEvent = request.Event;
            }

            if (request.Event is not { FileName: { } name } item)
            {
                return null;
            }

            if (decoder is null)
            {
                string? path = resources.Resolve(name);
                if (path is null)
                {
                    return null;
                }

                string extension = Path.GetExtension(path);
                if (ChartResourceExtensions.IsImageExtension(extension))
                {
                    return ReadImage(path, blackKey);
                }
                if (!ChartResourceExtensions.IsMovieExtension(extension))
                {
                    return null;
                }
                decoder = FfmpegVideoDecoder.Open(path, cancellationToken);
            }

            VideoFrame decoded = readVideoFrame(decoder, request.Position - item.Start, cancellationToken);
            if (!ReferenceEquals(videoFrame, decoded))
            {
                videoBitmap = CreateVideoBitmap(decoded);
                videoFrame = decoded;
            }
            return videoBitmap;
        }

        private void ReleaseDecoder()
        {
            decoder?.Dispose();
            decoder = null;
            videoFrame = null;
            videoBitmap = null;
        }

        private void ReportFailure(Exception failure, TimeSpan? start)
        {
            try
            {
                NLogWrapper.FileLogger?.Warn(failure, "playback_bga_decode_failed layer={Layer} start={Start}", index, start);
            }
            catch (Exception loggingFailure) when (loggingFailure is not OutOfMemoryException)
            {
                // 診断出力の失敗で、後続イベントの読取りを止めません。
            }
        }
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

    private static unsafe BitmapSource CreateVideoBitmap(VideoFrame frame)
    {
        BitmapSource bitmap;
        fixed (byte* pixels = frame.Pixels.Span)
        {
            bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null,
                (IntPtr)pixels, frame.Pixels.Length, frame.Stride);
        }

        bitmap.Freeze();
        return bitmap;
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
