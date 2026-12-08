#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using Ribbit.Logging;

namespace BeMusicSeeker.ViewModels;

public sealed partial class PlaybackPanelViewModel
{
    private readonly object viewerPreparationGate = new();
    private PlaybackViewerPreparation? viewerPreparation;
    private PlaybackViewerPlayback? viewerPlayback;
    private PlaybackViewerPreferences viewerPreferences;

    /// <summary>現在の再生に採用済みの内蔵譜面と時計です。準備中・停止中・別方式ではnullです。</summary>
    internal PlaybackViewerPlayback? ViewerPlayback
    {
        get
        {
            PlaybackViewerPlayback? playback = Volatile.Read(ref viewerPlayback);
            return !shutdownStarted && playback?.Generation == Volatile.Read(ref playbackGeneration) ? playback : null;
        }
    }

    /// <summary>保存に成功した譜面とシークの設定です。</summary>
    internal PlaybackViewerPreferences ViewerPreferences => viewerPreferences;

    /// <summary>有効な候補を保存し、成功した場合だけ現在の表示へ通知します。</summary>
    internal void CommitViewerPreferences(PlaybackViewerPreferences candidate)
    {
        if (shutdownStarted || !SupportsAbsoluteSeek || viewerPreferences == candidate
            || candidate.Chart != candidate.Chart.Normalize())
        {
            return;
        }

        try
        {
            playbackSettings.CommitViewerPreferences(candidate);
        }
        catch (Exception failure)
        {
            ReportPlaybackSettingsSaveFailure(failure);
            return;
        }
        viewerPreferences = candidate;
        RaisePropertyChanged(nameof(ViewerPreferences));
    }

    /// <summary>Viewが表示を要求した現在曲の索引だけを準備します。旧準備が実終端に達するまでは、その処理を返します。</summary>
    internal PlaybackViewerPreparation? TryStartViewerPreparation(PlaybackViewerPlayback playback)
    {
        lock (viewerPreparationGate)
        {
            if (!ReferenceEquals(playback, ViewerPlayback)) { return null; }
            if (viewerPreparation is { Work.IsCompleted: false } outstanding)
            {
                if (!ReferenceEquals(outstanding.Playback, playback)) { outstanding.Cancel(); }
                return outstanding;
            }

            var preparation = new PlaybackViewerPreparation(playback);
            viewerPreparation = preparation;
            ReleaseCompletedViewerPreparationAsync(preparation).ObserveFault("PlaybackPanel.ReleaseViewerPreparation");
            return preparation;
        }
    }

    private PlaybackViewerPreparation? CaptureViewerPreparation()
    {
        lock (viewerPreparationGate) { return viewerPreparation; }
    }

    private async Task ReleaseCompletedViewerPreparationAsync(PlaybackViewerPreparation preparation)
    {
        await preparation.Work.ConfigureAwait(false);
        lock (viewerPreparationGate)
        {
            if (ReferenceEquals(preparation, viewerPreparation)) { viewerPreparation = null; }
        }
    }

    private long AdvancePlaybackGeneration()
    {
        long generation = Interlocked.Increment(ref playbackGeneration);
        CaptureViewerPreparation()?.Cancel();
        PublishViewerPlayback(null);
        return generation;
    }

    private void PublishViewerPlayback(PlaybackViewerPlayback? playback)
    {
        if (ReferenceEquals(Interlocked.Exchange(ref viewerPlayback, playback), playback))
        {
            return;
        }

        try
        {
            RaisePropertyChanged(nameof(ViewerPlayback));
        }
        catch (Exception failure)
        {
            // 任意の表示通知の失敗を再生操作に伝播させない。
            try { NLogWrapper.FileLogger?.Warn(failure, "playback_viewer notification failed"); }
            catch (Exception) { }
        }
    }
}
