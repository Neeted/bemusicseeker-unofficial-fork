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
    private bool viewerSessionAccepted;
    private PlaybackViewerPreferences viewerPreferences;
    private BgaDisplay? bgaDisplay;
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

    /// <summary>内蔵再生の受付から停止まで黒い密度面を確保します。自然終了から次のReadyまでを含みます。</summary>
    internal bool HasAcceptedViewerSession => !shutdownStarted && Volatile.Read(ref viewerSessionAccepted);

    // sessionGate 内で参照します。自然終了で時計を失効した後、次曲の受付が旧PLAY・PAUSEを消すまでの状態です。
    private bool IsViewerContinuationPending => HasAcceptedViewerSession && ViewerPlayback is null && IsPlaybackReady;

    /// <summary>保存に成功した譜面とシークの設定です。</summary>
    internal PlaybackViewerPreferences ViewerPreferences => viewerPreferences;

    /// <summary>設定欄と譜面面が共有する現在曲の実配置です。</summary>
    internal PlaybackChartViewerPlacement? ViewerPlacement => ViewerPlayback?.Placement;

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
        // Readyでの配置生成と確定値の更新を同じ境界で順序付けます。保存と通知はロック外です。
        lock (sessionGate)
        {
            if (ViewerPlayback is { } playback)
            {
                playback.Placement = playback.Placement.WithSettings(viewerPreferences.Chart, candidate.Chart);
            }
            viewerPreferences = candidate;
        }
        RaisePropertyChanged(nameof(ViewerPreferences));
    }

    /// <summary>表示中の曲と対応する側の方式を保存します。数値指定では実配置も同時に保存します。</summary>
    internal void CommitViewerArrangement(PlaybackViewerPlayback? expected, bool isRight, PlaybackChartViewerArrangement arrangement)
    {
        if (!ReferenceEquals(expected, ViewerPlayback)
            || (isRight && (expected == null || expected.Placement.SourceKeys(true).IsEmpty)))
        {
            return;
        }

        PlaybackViewerPreferences preferences = viewerPreferences;
        PlaybackChartViewerSideSettings side = ViewerSide(preferences.Chart, isRight);
        if (side.Arrangement == arrangement) { return; }
        if (arrangement == PlaybackChartViewerArrangement.Numeric && expected is not null)
        {
            side = expected.Placement.CaptureSequence(isRight, side);
        }
        CommitViewerSide(preferences, isRight, side with { Arrangement = arrangement });
    }

    /// <summary>画面に表示した曲が引き続き有効なときだけ、その側の数値指定を保存します。</summary>
    internal void CommitViewerSequence(PlaybackViewerPlayback expected, bool isRight, string text)
    {
        if (!ReferenceEquals(expected, ViewerPlayback)) { return; }
        int count = expected.Placement.SourceKeys(isRight).Length;
        PlaybackViewerPreferences preferences = viewerPreferences;
        PlaybackChartViewerSideSettings side = ViewerSide(preferences.Chart, isRight);
        if (count > 0 && side.Arrangement == PlaybackChartViewerArrangement.Numeric)
        {
            CommitViewerSide(preferences, isRight, side.WithSequence(count, text));
        }
    }

    /// <summary>表示中の曲の片側だけを再抽選し、保存済みの方式と数値指定を維持します。</summary>
    internal void RerollViewerArrangement(PlaybackViewerPlayback expected, bool isRight)
    {
        lock (sessionGate)
        {
            if (!ReferenceEquals(expected, ViewerPlayback)) { return; }
            PlaybackChartViewerPlacement next = expected.Placement.Reroll(isRight, ViewerSide(viewerPreferences.Chart, isRight));
            if (ReferenceEquals(next, expected.Placement)) { return; }
            expected.Placement = next;
        }
        RaisePropertyChanged(nameof(ViewerPlacement));
    }

    private static PlaybackChartViewerSideSettings ViewerSide(PlaybackChartViewerSettings chart, bool isRight)
        => isRight ? chart.Right : chart.Left;

    private void CommitViewerSide(PlaybackViewerPreferences preferences, bool isRight, PlaybackChartViewerSideSettings side)
        => CommitViewerPreferences(preferences with
        {
            Chart = isRight
            ? preferences.Chart with { Right = side }
            : preferences.Chart with { Left = side }
        });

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

    private long AdvancePlaybackGeneration(bool keepDensityBand = false)
    {
        bool hadAcceptedSession = HasAcceptedViewerSession;
        long generation = Interlocked.Increment(ref playbackGeneration);
        Volatile.Write(ref viewerSessionAccepted, keepDensityBand);

        CaptureViewerPreparation()?.Cancel();
        PublishViewerPlayback(null, hadAcceptedSession != keepDensityBand);
        RefreshPracticeState();
        return generation;
    }

    private void ReleaseDensityBand(long generation)
    {
        lock (sessionGate)
        {
            if (!IsCurrentPlaybackGeneration(generation) || !IsViewerContinuationPending) { return; }
            Volatile.Write(ref viewerSessionAccepted, false);
            PublishViewerPlayback(null, sessionChanged: true);
        }
    }

    private void PublishViewerPlayback(PlaybackViewerPlayback? playback, bool sessionChanged = false)
    {
        bool playbackChanged;
        lock (viewerPreparationGate)
        {
            playbackChanged = !ReferenceEquals(Interlocked.Exchange(ref viewerPlayback, playback), playback);
            if (playbackChanged)
            {
                bgaDisplay = null;
                ReleaseBgaSession();
            }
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

    /// <summary>大型のBGA面へ、現在曲の素材を読み取る表示受付を発行します。</summary>
    internal BgaDisplay? OpenBgaDisplay(PlaybackViewerPlayback playback, PlaybackBgaTimeline timeline)
    {
        lock (viewerPreparationGate)
        {
            if (!ReferenceEquals(playback, ViewerPlayback) || !timeline.HasEvents) { return null; }
            ReleaseBgaSession();
            return bgaDisplay = new BgaDisplay(this, playback, timeline);
        }
    }

    /// <summary>閉鎖済みの表示から同じ曲の復号を再開しないための受付です。</summary>
    internal sealed class BgaDisplay(
        PlaybackPanelViewModel owner, PlaybackViewerPlayback playback, PlaybackBgaTimeline timeline)
    {
        /// <summary>この表示の曲内位置に対応する、準備済みの凍結画像を返します。</summary>
        internal PlaybackBgaFrames ReadFrames(PlaybackClockFrame clock)
        {
            lock (owner.viewerPreparationGate)
            {
                if (!ReferenceEquals(owner.bgaDisplay, this) || !ReferenceEquals(playback, owner.ViewerPlayback)
                    || !owner.bgaRelease.IsCompleted)
                {
                    return PlaybackBgaFrames.Empty;
                }

                owner.bgaSession ??= new PlaybackBgaSession(timeline,
                    playback.TemporaryBgaResources ?? new PlaybackBgaResources(playback.Chart.Path));
                return owner.bgaSession.Update(clock.Position, clock.Revision);
            }
        }

        /// <summary>この表示の画像受付を閉じ、素材の解放を開始します。</summary>
        internal void Close()
        {
            lock (owner.viewerPreparationGate)
            {
                if (!ReferenceEquals(owner.bgaDisplay, this)) { return; }
                owner.bgaDisplay = null;
                owner.ReleaseBgaSession();
            }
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
