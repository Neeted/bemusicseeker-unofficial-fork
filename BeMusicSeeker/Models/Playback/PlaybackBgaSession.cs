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
/// <remarks>各層は静止画の先読みと動画の読取りを独立したワーカーで処理します。</remarks>
internal sealed partial class PlaybackBgaSession
{
    private readonly object gate = new();
    private readonly PlaybackBgaTimeline timeline;
    private readonly LayerDecoder[] layers;
    private Task? closeTask;

    /// <summary>同じ曲のイベント列と素材の解決先を使って表示を開始できるようにします。</summary>
    /// <param name="timeline">表示する曲の層別イベント列。</param>
    /// <param name="resources">表示対象と先読み対象の素材の解決先。</param>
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
    /// 現在位置の表示を取得し、次に表示する静止画の復号を要求します。シーク時は旧位置の表示と復号要求を破棄します。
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
                layers[0].Update(timeline.GetEvents(0, position), position, seekRevision),
                layers[1].Update(timeline.GetEvents(1, position), position, seekRevision),
                layers[2].Update(timeline.GetEvents(2, position), position, seekRevision));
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

    private readonly record struct FrameRequest(PlaybackBgaEvent? Event, TimeSpan Position, long SeekRevision, long Generation);

    private sealed partial class LayerDecoder
    {
        private readonly object gate;
        private readonly PlaybackBgaResources resources;
        private readonly int index;
        private readonly bool blackKey;
        private readonly Func<FfmpegVideoDecoder, TimeSpan, CancellationToken, VideoFrame> readVideoFrame;
        private readonly Channel<FrameRequest> requests = Channel.CreateBounded<FrameRequest>(
            new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
        private readonly Task videoWorker;

        // gate は受付と画像の公開を直列化します。素材への入出力と復号は gate の外で行います。
        private FrameRequest latest;
        private CancellationTokenSource? inFlight;
        private BitmapSource? publishedVideo;
        private BitmapSource? shown;
        private (PlaybackBgaEvent? Current, PlaybackBgaEvent? Next) events;
        private PlaybackBgaEvent? movieEvent;
        private long movieGeneration;
        private long seekRevision;
        private bool settled = true;
        private bool stopped;

        // 復号器と変換済みの動画フレームは、この層のワーカーだけが使います。
        private long decoderGeneration;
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
            videoWorker = ReadFramesAsync();
            imageWorker = ReadImagesAsync();
        }

        /// <summary>現在の発火と次の先読み対象を更新し、この層で表示できる画像を返します。</summary>
        /// <remarks>呼出元が gate を保持します。</remarks>
        internal BitmapSource? Update((PlaybackBgaEvent? Current, PlaybackBgaEvent? Next) requested,
            TimeSpan position, long revision)
        {
            bool seek = seekRevision != revision;
            if (seek)
            {
                shown = null;
                seekRevision = revision;
            }

            if (seek || requested != events)
            {
                if (requested.Current != events.Current)
                {
                    PlaybackBgaEvent? nextMovie = requested.Current is { FileName: { } name }
                        && ChartResourceExtensions.IsMovieExtension(Path.GetExtension(name)) ? requested.Current : null;
                    if (movieEvent != nextMovie)
                    {
                        // 動画から離れる要求がワーカーで間引かれても、次の発火には復号器を持ち越しません。
                        movieGeneration++;
                        movieEvent = nextMovie;
                    }
                }

                SetImageEvents(requested, seek);
                events = requested;
            }

            BitmapSource? video = RequestVideoFrame(movieEvent is null
                ? default : new FrameRequest(movieEvent, position, revision, movieGeneration));
            if (currentImage is { Completed: false })
            {
                return shown;
            }

            shown = currentImage?.Bitmap ?? video;
            return shown;
        }

        private BitmapSource? RequestVideoFrame(FrameRequest request)
        {
            bool samePlayback = latest.Generation == request.Generation && latest.SeekRevision == request.SeekRevision;
            if (samePlayback && (settled || latest == request))
            {
                return publishedVideo;
            }

            if (!samePlayback)
            {
                publishedVideo = null;
                // ネイティブ側はトークンを照会します。取消で UI スレッド上の復号処理は発生しません。
                inFlight?.Cancel();
            }

            latest = request;
            settled = false;
            requests.Writer.TryWrite(request);
            return publishedVideo;
        }

        /// <summary>表示と保存画像を空にし、この層のワーカーの終了を待つタスクを返します。</summary>
        /// <remarks>呼出元が gate を保持します。</remarks>
        internal Task Stop()
        {
            stopped = true;
            shown = null;
            publishedVideo = null;
            CloseImages();
            inFlight?.Cancel();
            requests.Writer.TryComplete();
            return Task.WhenAll(videoWorker, imageWorker);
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
                                publishedVideo = result;
                                // 空の層と故障は同じ発火で時刻が進んでも読み直しません。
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
            if (decoderGeneration != request.Generation)
            {
                ReleaseDecoder();
                decoderGeneration = request.Generation;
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
}
