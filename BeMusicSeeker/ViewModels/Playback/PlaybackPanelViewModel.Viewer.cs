#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using Ribbit.BMS;
using Ribbit.Logging;

namespace BeMusicSeeker.ViewModels;

public sealed partial class PlaybackPanelViewModel
{
    private readonly object viewerPreparationGate = new();
    private PlaybackViewerPreparation? viewerPreparation;
    private PlaybackViewerPlayback? viewerPlayback;
    private long viewerAcceptedGeneration = -1;
    private PlaybackViewerPreferences viewerPreferences;
    private PlaybackBgaSession? bgaSession;
    private Task bgaRelease = Task.CompletedTask;

    /// <summary>現在の再生に採用済みの内蔵譜面と時計です。準備中・停止中・別方式ではnullです。</summary>
    internal PlaybackViewerPlayback? ViewerPlayback
    {
        get
        {
            PlaybackViewerPlayback? playback = Volatile.Read(ref viewerPlayback);
            return !shutdownStarted && playback?.Generation == Volatile.Read(ref playbackGeneration) ? playback : null;
        }
    }

    /// <summary>受付から失効までの内蔵再生です。Ready前も黒い密度面を確保します。</summary>
    internal bool HasAcceptedViewerSession => !shutdownStarted
        && Volatile.Read(ref viewerAcceptedGeneration) == Volatile.Read(ref playbackGeneration);

    /// <summary>保存に成功した譜面とシークの設定です。</summary>
    internal PlaybackViewerPreferences ViewerPreferences => viewerPreferences;

    /// <summary>有効な候補を保存し、成功した場合だけ現在の表示へ通知します。</summary>
    internal void CommitViewerPreferences(PlaybackViewerPreferences candidate)
    {
        if (shutdownStarted || !SupportsAbsoluteSeek || viewerPreferences == candidate
            || candidate != candidate.Normalize())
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

    /// <summary>次の内蔵再生が読む、保存済みのBMS時計です。</summary>
    internal BmsPlaybackTimingMode ViewerBmsTimingMode => playbackSettings.BmsTimingMode;

    /// <summary>現在の再生を維持したまま、次に採用するBMS時計だけを保存します。</summary>
    internal void CommitViewerBmsTimingMode(BmsPlaybackTimingMode candidate)
    {
        if (shutdownStarted || !SupportsAbsoluteSeek || ViewerBmsTimingMode == candidate
            || candidate is not (BmsPlaybackTimingMode.Standard or BmsPlaybackTimingMode.Lr2))
        {
            return;
        }

        try { playbackSettings.CommitBmsTimingMode(candidate); }
        catch (Exception failure) { ReportPlaybackSettingsSaveFailure(failure); }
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

    private long AdvancePlaybackGeneration(bool beginningInternalPlayback = false)
    {
        bool hadAcceptedSession = HasAcceptedViewerSession;
        long generation = Interlocked.Increment(ref playbackGeneration);
        if (beginningInternalPlayback)
        {
            Volatile.Write(ref viewerAcceptedGeneration, generation);
        }

        CaptureViewerPreparation()?.Cancel();
        PublishViewerPlayback(null, hadAcceptedSession != beginningInternalPlayback);
        return generation;
    }

    private void PublishViewerPlayback(PlaybackViewerPlayback? playback, bool sessionChanged = false)
    {
        bool playbackChanged;
        lock (viewerPreparationGate)
        {
            playbackChanged = !ReferenceEquals(Interlocked.Exchange(ref viewerPlayback, playback), playback);
            if (playbackChanged) { ReleaseBgaSession(); }
        }

        try
        {
            if (sessionChanged) { RaisePropertyChanged(nameof(HasAcceptedViewerSession)); }
            if (playbackChanged)
            {
                RaisePropertyChanged(nameof(ViewerPlayback));
                RaisePropertyChanged(nameof(ShowSeekBar));
            }
        }
        catch (Exception failure)
        {
            // 任意の表示通知の失敗を再生操作に伝播させない。
            try { NLogWrapper.FileLogger?.Warn(failure, "playback_viewer notification failed"); }
            catch (Exception) { }
        }
    }

    /// <summary>大型パネルが表示中の曲と位置の画像を要求します。前曲の媒体を解放中は空で返します。</summary>
    internal PlaybackBgaFrames ReadBgaFrames(PlaybackViewerPlayback playback, PlaybackBgaTimeline timeline, TimeSpan position, long revision)
    {
        lock (viewerPreparationGate)
        {
            if (!ReferenceEquals(playback, ViewerPlayback) || !timeline.HasEvents || !bgaRelease.IsCompleted)
            {
                return PlaybackBgaFrames.Empty;
            }
            bgaSession ??= new PlaybackBgaSession(timeline, playback.TemporaryBgaResources ?? new PlaybackBgaResources(playback.Chart.Path));
            return bgaSession.Update(position, revision);
        }
    }

    /// <summary>大パネルを閉じた曲の素材を解放します。旧Viewから遅れて届いた解除は新しい曲に作用しません。</summary>
    internal void HideBga(PlaybackViewerPlayback? playback)
    {
        lock (viewerPreparationGate)
        {
            if (playback != null && ReferenceEquals(playback, viewerPlayback)) { ReleaseBgaSession(); }
        }
    }

    // viewerPreparationGate 内でのみ呼びます。次の媒体を開く前に直前の読取りと解放が実際に終わるようにします。
    private void ReleaseBgaSession()
    {
        if (bgaSession == null) { return; }
        bgaRelease = bgaSession.CloseAsync();
        bgaRelease.ObserveFault("PlaybackPanel.ReleaseBga");
        bgaSession = null;
    }

    private Task CaptureBgaRelease()
    {
        lock (viewerPreparationGate) { return bgaRelease; }
    }
}
