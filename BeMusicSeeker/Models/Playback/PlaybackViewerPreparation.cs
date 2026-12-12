#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Ribbit.BMS;
using Ribbit.Logging;

namespace BeMusicSeeker.Models;

/// <summary>同じ採用曲に対する譜面索引とBGAの時系列を、独立した準備結果としてまとめます。</summary>
/// <param name="Chart">完成した描画・密度索引です。準備に失敗した場合はnullです。</param>
/// <param name="Bga">完成したBGAの時系列です。発火がないか抽出に失敗した場合は空です。</param>
internal sealed record PlaybackViewerPreparationResult(PlaybackChartViewerData? Chart, PlaybackBgaTimeline Bga);

/// <summary>採用曲の一回の表示準備を所有し、画面の配送と独立して取り消せるようにします。</summary>
internal sealed class PlaybackViewerPreparation
{
    private readonly CancellationTokenSource cancellation = new();
    private volatile bool cancelled;
    private bool disposed;

    /// <summary>音声や画面を止めず、外側で要求された譜面索引とBGAの時系列を一回の背景処理で準備します。</summary>
    internal PlaybackViewerPreparation(PlaybackViewerPlayback playback)
    {
        Playback = playback;
        Work = Task.Run(BuildData);
    }

    /// <summary>準備の入力にした再生です。引き換え時は参照同一性を照合できます。</summary>
    internal PlaybackViewerPlayback Playback { get; }

    /// <summary>準備と取消資源の解放が完了すると終端します。部分成功を含み、取消時はnullを返します。</summary>
    internal Task<PlaybackViewerPreparationResult?> Work { get; }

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

    private PlaybackViewerPreparationResult? BuildData()
    {
        CancellationToken token = cancellation.Token;
        try
        {
            PlaybackChartViewerData? chart = null;
            try
            {
                chart = new PlaybackChartViewerData(Playback.Chart.CreateDisplayData(token), token, Playback.Duration);
            }
            catch (Exception failure)
            {
                token.ThrowIfCancellationRequested();
                ReportPreparationFailure(failure, "prepare");
            }

            PlaybackBgaTimeline bga = PlaybackBgaTimeline.Empty;
            try
            {
                bga = Playback.Chart.CreateBgaTimeline(token);
            }
            catch (Exception failure)
            {
                token.ThrowIfCancellationRequested();
                ReportPreparationFailure(failure, "prepare-bga");
            }

            token.ThrowIfCancellationRequested();
            return new PlaybackViewerPreparationResult(chart, bga);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        finally
        {
            lock (cancellation)
            {
                disposed = true;
                cancellation.Dispose();
            }
        }
    }

    private static void ReportPreparationFailure(Exception failure, string stage)
    {
        try { NLogWrapper.FileLogger?.Warn(failure, "playback_viewer failed stage=" + stage); }
        catch (Exception) { }
    }
}
