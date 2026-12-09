#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Ribbit.Logging;

namespace BeMusicSeeker.Models;

/// <summary>採用譜面からの一回の索引準備を所有し、画面の配送と独立して取り消せるようにします。</summary>
internal sealed class PlaybackViewerPreparation
{
    private readonly CancellationTokenSource cancellation = new();
    private volatile bool cancelled;
    private bool disposed;

    /// <summary>音声や画面を止めず、外側で要求された譜面の索引を背景で準備します。</summary>
    internal PlaybackViewerPreparation(PlaybackViewerPlayback playback)
    {
        Playback = playback;
        Work = Task.Run(BuildData);
    }

    /// <summary>準備の入力にした再生です。引き換え時は参照同一性を照合できます。</summary>
    internal PlaybackViewerPlayback Playback { get; }

    /// <summary>索引の計算と取消資源の解放が完了すると終端します。失敗・取消には索引を返しません。</summary>
    internal Task<PlaybackChartViewerData?> Work { get; }

    /// <summary>計算直後に取消が届いた場合も、配送前に古い結果を棄却します。</summary>
    internal bool Cancelled => cancelled;

    /// <summary>準備の実終端を待たずに取消を要求します。</summary>
    internal void Cancel()
    {
        lock (cancellation)
        {
            if (cancelled) { return; }
            cancelled = true;
            if (!disposed) { cancellation.Cancel(); }
        }
    }

    private PlaybackChartViewerData? BuildData()
    {
        CancellationToken token = cancellation.Token;
        try { return new PlaybackChartViewerData(Playback.Chart.CreateDisplayData(token), token, Playback.Duration); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception failure)
        {
            try { NLogWrapper.FileLogger?.Warn(failure, "playback_viewer failed stage=prepare"); }
            catch (Exception) { }
            return null;
        }
        finally
        {
            lock (cancellation)
            {
                disposed = true;
                cancellation.Dispose();
            }
        }
    }
}
