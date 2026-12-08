using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Ribbit.Logging;
using Ribbit.Media;

namespace Ribbit.BMS;

/// <summary>譜面状態、画面素材、再生Taskの寿命を管理し、音声配置は機能別のplayerへ委ねます。</summary>
/// <typeparam name="TImageLoader">譜面画像を表示・解放するloader。</typeparam>
public abstract class BMSPlayer<TImageLoader> : IDisposable where TImageLoader : class, IImageLoader
{
    private sealed class BgaNoteQueue(IEnumerable<BMSFile.Chart.Note> source, Lr2PlaybackClock lr2Clock)
    {
        private readonly BMSFile.Chart.Note[] notes = lr2Clock == null
            ? [.. source]
            : [.. source.Where(note => lr2Clock.IsDispatched(note.AbsoluteTime)).OrderBy(note => note.AbsoluteTime)];
        private int index;

        public void Reset() => index = 0;

        public IEnumerable<BMSFile.Chart.Note> DequeueThrough(TimeSpan time)
        {
            while (index < notes.Length && notes[index].AbsoluteTime <= time)
            {
                yield return notes[index++];
            }
        }
    }

    protected TimeSpan currentTime = TimeSpan.Zero;

    /// <summary>tick、譜面状態更新、pause、seek、速度変更を一つの制御境界へ直列化します。</summary>
    protected readonly object playbackControlSync = new();

    private TimeSpan musicDuration;

    private float playbackRate = 1f;

    private TimeSpan bgaDuration;

    protected Func<TimeSpan> durationProvider;

    private double noteDensity;

    private static bool HasBgaLoaders => typeof(TImageLoader) != typeof(NullImageLoader);

    private readonly BMSPlayerDisplayIndex displayIndex;
    private long seekRevision;

    private BMSPlaybackPracticeState practiceState = BMSPlaybackPracticeState.Empty;

    private readonly BgaNoteQueue bgaBaseNotes;
    private readonly BgaNoteQueue bgaPoorNotes;
    private readonly BgaNoteQueue bgaLayerNotes;

    protected readonly Stopwatch timer = Stopwatch.StartNew();

    protected CancellationTokenSource taskTokenSource;

    protected TimeSpan timerOffset = TimeSpan.Zero;

    protected Task playTask;

    private bool disposedValue;

    private ExceptionDispatchInfo playbackControlFailure;

    /// <summary>BMSだけが持つ従来の画像・分岐データです。bmsonではnullです。</summary>
#nullable enable annotations
    public BMSFile? Bms { get; }
#nullable restore annotations

    /// <summary>一回だけ解析した形式共通の再生入力です。</summary>
    public PlaybackChart Chart { get; }

    /// <summary>現在の曲内時刻です。手動シークの移動先が閉区間外なら曲内反復を解除します。</summary>
    public TimeSpan CurrentTime
    {
        get
        {
            return currentTime;
        }
        set
        {
            MoveTo(value);
        }
    }

    private bool CanPractice => Duration > TimeSpan.Zero && PlayState is PlayState.Playing or PlayState.Paused;

    private bool IsInsideLoop(TimeSpan time) => time >= practiceState.LoopStart && time <= practiceState.LoopEnd;

    /// <summary>確定済みの反復候補と操作可否を、再生制御や音声出力を待たずに取得します。</summary>
    internal BMSPlaybackPracticeState GetPracticeState() => Volatile.Read(ref practiceState);

    private void PublishPracticeState() =>
        PublishPracticeState(practiceState.LoopStart, practiceState.LoopEnd, practiceState.IsLoopEnabled);

    private void PublishPracticeState(TimeSpan? loopStart, TimeSpan? loopEnd, bool enabled)
    {
        if (!CanPractice)
        {
            ClearPracticeState();
            return;
        }

        bool canSeekPrevious = FindMeasureDestination(forward: false).HasValue;
        bool canSeekNext = FindMeasureDestination(forward: true).HasValue;
        if (!practiceState.CanSetLoopPoint
            || practiceState.LoopStart != loopStart || practiceState.LoopEnd != loopEnd
            || practiceState.IsLoopEnabled != enabled
            || practiceState.CanSeekPreviousMeasure != canSeekPrevious || practiceState.CanSeekNextMeasure != canSeekNext)
        {
            // 制御lock内で確定した値だけを公開し、表示側の読取りと定期通知はnativeの終了を待たない。
            Volatile.Write(ref practiceState, new(loopStart, loopEnd, enabled, CanSetLoopPoint: true,
                CanSeekPreviousMeasure: canSeekPrevious, CanSeekNextMeasure: canSeekNext));
        }
    }

    /// <summary>再生中または一時停止中の現在時刻を、AまたはBの候補に確定します。</summary>
    internal void SetLoopPoint(bool isStart)
    {
        lock (playbackControlSync)
        {
            if (!CanPractice)
            {
                return;
            }
            TimeSpan? loopStart = isStart ? currentTime : practiceState.LoopStart;
            TimeSpan? loopEnd = isStart ? practiceState.LoopEnd : currentTime;
            PublishPracticeState(loopStart, loopEnd, practiceState.IsLoopEnabled && loopStart < loopEnd);
        }
    }

    /// <summary>順序が正しいA・Bの反復を指定状態にします。区間外で有効にするとAへ移動します。</summary>
    internal void SetLoopEnabled(bool enabled)
    {
        lock (playbackControlSync)
        {
            if (!CanPractice || !practiceState.HasLoopRange || enabled == practiceState.IsLoopEnabled)
            {
                return;
            }
            if (enabled && !IsInsideLoop(currentTime) && practiceState.LoopStart is TimeSpan start)
            {
                MoveTo(start);
            }
            PublishPracticeState(practiceState.LoopStart, practiceState.LoopEnd, enabled);
        }
    }

    private TimeSpan? FindMeasureDestination(bool forward)
    {
        if (PlayState != PlayState.Paused)
        {
            return null;
        }
        TimeSpan? destination = displayIndex.FindAdjacentMeasure(currentTime, forward);
        return destination <= Duration ? destination : null;
    }

    /// <summary>一時停止を保って、指定方向の最寄りの小節頭へ手動シークします。</summary>
    internal void SeekAdjacentMeasure(bool forward)
    {
        lock (playbackControlSync)
        {
            if (CanPractice && FindMeasureDestination(forward) is TimeSpan destination)
            {
                CurrentTime = destination;
            }
        }
    }

    /// <summary>制御tickと同じ境界で現在時刻を取得し、その時刻を基準に手動シークします。</summary>
    internal void SeekBy(TimeSpan offset)
    {
        lock (playbackControlSync)
        {
            CurrentTime = currentTime + offset;
        }
    }

    private void ClearPracticeState() => Volatile.Write(ref practiceState, BMSPlaybackPracticeState.Empty);

    /// <summary>譜面とBGAに渡す曲内位置と、その位置を採った時点のシーク回数を一緒に読みます。</summary>
    /// <remarks>音声の操作中はそのフレームを見送り、UIでシークや出力の完了を待ちません。</remarks>
    internal bool TryGetViewerPosition(out TimeSpan position, out long revision)
    {
        if (!Monitor.TryEnter(playbackControlSync))
        {
            position = default;
            revision = default;
            return false;
        }
        try
        {
            position = currentTime;
            revision = seekRevision;
            return true;
        }
        finally { Monitor.Exit(playbackControlSync); }
    }

    public TimeSpan BmsDuration => Chart.Duration;

    public TimeSpan MusicDuration
    {
        get
        {
            return musicDuration;
        }
        protected set
        {
            if (musicDuration != value && value >= TimeSpan.Zero)
            {
                musicDuration = value;
                Duration = durationProvider();
            }
        }
    }

    public TimeSpan BgaDuration
    {
        get
        {
            return bgaDuration;
        }
        protected set
        {
            if (bgaDuration != value && value >= TimeSpan.Zero)
            {
                bgaDuration = value;
                Duration = durationProvider();
            }
        }
    }

    public virtual float PlaybackRate
    {
        get
        {
            lock (playbackControlSync)
            {
                return playbackRate;
            }
        }
        set
        {
            lock (playbackControlSync)
            {
                if (playbackRate != value && !(value <= 0f))
                {
                    playbackRate = value;
                    ResetTimer();
                }
            }
        }
    }

    public TimeSpan Duration { get; protected set; }

    public string FileName => Chart.Path;

    public double NoteDensity
    {
        get
        {
            return noteDensity;
        }
        private set
        {
            noteDensity = value;
            if (NoteDensityMax < value)
            {
                NoteDensityMax = value;
            }
        }
    }

    public int Combo { get; private set; }

    public int MaxCombo { get; private set; }

    public double CurrentBpm { get; private set; }

    public TimeSpan StopTime { get; private set; }

    public int CurrentMeasure { get; private set; }

    public double NoteDensityMax { get; private set; }

    protected ReadOnlyCollection<TImageLoader> ImageLoaders { get; set; } = new List<TImageLoader>().AsReadOnly();

    protected TImageLoader BgaBaseLoader { get; set; }

    protected TImageLoader BgaPoorLoader { get; set; }

    protected TImageLoader BgaLayerLoader { get; set; }

    protected TImageLoader StagefileLoader { get; set; }

    protected TImageLoader BannerLoader { get; set; }

    protected TImageLoader BackbmpLoader { get; set; }

    public PlayState PlayState { get; private set; } = PlayState.Stopped;

    protected BMSPlayer()
    {
    }

    public BMSPlayer(BMSFile bms) : this(PlaybackChart.FromBms(bms)) { }

    /// <summary>形式共通の解析結果から表示時刻の索引と画像素材の状態を初期化します。</summary>
    protected BMSPlayer(PlaybackChart chart)
    {
        Chart = chart ?? throw new ArgumentNullException(nameof(chart));
        Bms = chart.Bms;
        displayIndex = new BMSPlayerDisplayIndex(chart);
        // 音声専用プレイヤーでは画像イベントを処理するローダーが作られません。
        BMSFile.Measure bgaMeasures = HasBgaLoaders ? Bms?.Measures : null;
        Lr2PlaybackClock lr2Clock = Bms?.Lr2Clock;
        bgaBaseNotes = new BgaNoteQueue(bgaMeasures?.BgaBaseNotes ?? Enumerable.Empty<BMSFile.Chart.Note>(), lr2Clock);
        bgaPoorNotes = new BgaNoteQueue(bgaMeasures?.BgaPoorNotes ?? Enumerable.Empty<BMSFile.Chart.Note>(), lr2Clock);
        bgaLayerNotes = new BgaNoteQueue(bgaMeasures?.BgaLayerNotes ?? Enumerable.Empty<BMSFile.Chart.Note>(), lr2Clock);
        InitializeLoaders();
        durationProvider = () => TimeSpan.FromTicks(System.Math.Max(BmsDuration.Ticks, System.Math.Max(BgaDuration.Ticks, MusicDuration.Ticks)));
        MusicDuration = TimeSpan.Zero;
        BgaDuration = TimeSpan.Zero;
        CurrentBpm = displayIndex.InitialBpm;
    }

    /// <summary>形式と画像ローダーに応じて素材インデックス用の格納先を初期化します。</summary>
    protected virtual void InitializeLoaders()
    {
        int length = HasBgaLoaders ? Bms?.BmpArray.Length ?? 0 : 0;
        ImageLoaders = Array.AsReadOnly(new TImageLoader[length]);
        BgaBaseLoader = null;
        BgaPoorLoader = null;
        BgaLayerLoader = null;
        StagefileLoader = null;
        BannerLoader = null;
        BackbmpLoader = null;
    }

    public abstract void LoadResources();

    /// <summary>指定時刻を譜面状態へ適用します。</summary>
    protected virtual void ForwardTo(TimeSpan time)
    {
        lock (playbackControlSync)
        {
            if (time > Duration)
            {
                time = Duration;
            }
            else if (time < TimeSpan.Zero)
            {
                time = TimeSpan.Zero;
            }
            if (time == TimeSpan.Zero || time > currentTime)
            {
                currentTime = time;
                ApplyDisplayControls();
                ForwardBgaNotesToCurrentTime();
                ApplyNoteStatistics();
            }
        }
    }

    private void ApplyDisplayControls()
    {
        (CurrentBpm, CurrentMeasure, StopTime) = displayIndex.GetControlsAt(currentTime);
    }

    private void ApplyNoteStatistics()
    {
        (int combo, int density) = displayIndex.GetNoteStatisticsAt(currentTime);
        NoteDensity = density;
        Combo = combo;
    }

    /// <summary>曲の前進で通過した画像イベントを順に画像ローダーへ反映します。</summary>
    protected virtual void ForwardBgaNotesToCurrentTime()
    {
        if (!HasBgaLoaders)
        {
            return;
        }

        foreach (BMSFile.Chart.Note item in bgaBaseNotes.DequeueThrough(currentTime))
        {
            TImageLoader val = ImageLoaders[item.Index];
            if (val != BgaBaseLoader)
            {
                BgaBaseLoader?.Detach();
                BgaBaseLoader = val;
                BgaBaseLoader?.Attach();
            }
        }
        foreach (BMSFile.Chart.Note item2 in bgaPoorNotes.DequeueThrough(currentTime))
        {
            TImageLoader val2 = ImageLoaders[item2.Index];
            if (val2 != BgaPoorLoader)
            {
                BgaPoorLoader?.Detach();
                BgaPoorLoader = val2;
                BgaPoorLoader?.Attach();
            }
        }
        foreach (BMSFile.Chart.Note item3 in bgaLayerNotes.DequeueThrough(currentTime))
        {
            TImageLoader val3 = ImageLoaders[item3.Index];
            if (val3 != BgaLayerLoader)
            {
                BgaLayerLoader?.Detach();
                BgaLayerLoader = val3;
                BgaLayerLoader?.Attach();
            }
        }
    }

    /// <summary>指定時刻の譜面・画面状態を構成し、再生中なら時計を再開します。</summary>
    protected virtual void MoveTo(TimeSpan time)
    {
        lock (playbackControlSync)
        {
            if (time > Duration)
            {
                time = Duration;
            }
            if (time < TimeSpan.Zero)
            {
                time = TimeSpan.Zero;
            }
            // 自動反復は常に区間の始点へ戻るため、区間外へのシークだけが反復を解除します。
            bool keepLoop = practiceState.IsLoopEnabled && IsInsideLoop(time);
            timer.Stop();
            ResetPlaybackState();
            currentTime = time;
            seekRevision++;
            ApplyDisplayControls();
            MoveBgaNotesToCurrentTime();
            timerOffset = currentTime;
            timer.Reset();
            if (PlayState == PlayState.Playing)
            {
                timer.Start();
                SuspendLoaders();
            }
            ApplyNoteStatistics();
            PublishPracticeState(practiceState.LoopStart, practiceState.LoopEnd, keepLoop);
        }
    }

    /// <summary>シーク位置に対応する画像と素材内の時刻を画像ローダーへ反映します。</summary>
    protected virtual void MoveBgaNotesToCurrentTime()
    {
        if (!HasBgaLoaders)
        {
            return;
        }

        foreach (BMSFile.Chart.Note item in bgaBaseNotes.DequeueThrough(currentTime))
        {
            TImageLoader val = ImageLoaders[item.Index];
            if (val == BgaBaseLoader)
            {
                continue;
            }
            BgaBaseLoader?.Detach();
            BgaBaseLoader = val;
            if (BgaBaseLoader != null)
            {
                TimeSpan timeSpan = currentTime - item.AbsoluteTime;
                if (!(BgaBaseLoader.Duration <= timeSpan))
                {
                    BgaBaseLoader.CurrentTime = timeSpan;
                    BgaBaseLoader.Attach();
                }
            }
        }
        foreach (BMSFile.Chart.Note item2 in bgaPoorNotes.DequeueThrough(currentTime))
        {
            TImageLoader val2 = ImageLoaders[item2.Index];
            if (val2 == BgaPoorLoader)
            {
                continue;
            }
            BgaPoorLoader?.Detach();
            BgaPoorLoader = val2;
            if (BgaPoorLoader != null)
            {
                TimeSpan timeSpan2 = currentTime - item2.AbsoluteTime;
                if (!(BgaPoorLoader.Duration <= timeSpan2))
                {
                    BgaPoorLoader.CurrentTime = timeSpan2;
                    BgaPoorLoader.Attach();
                }
            }
        }
        foreach (BMSFile.Chart.Note item3 in bgaLayerNotes.DequeueThrough(currentTime))
        {
            TImageLoader val3 = ImageLoaders[item3.Index];
            if (val3 == BgaLayerLoader)
            {
                continue;
            }
            BgaLayerLoader?.Detach();
            BgaLayerLoader = val3;
            if (BgaLayerLoader != null)
            {
                TimeSpan timeSpan3 = currentTime - item3.AbsoluteTime;
                if (!(BgaLayerLoader.Duration <= timeSpan3))
                {
                    BgaLayerLoader.CurrentTime = timeSpan3;
                    BgaLayerLoader.Attach();
                }
            }
        }
    }

    /// <summary>再生を取り消し、再生Taskと機能固有の後処理が完了するまで合流します。</summary>
    public virtual void Stop()
    {
        Task playbackCompletion;
        bool resetPlaybackState;
        lock (playbackControlSync)
        {
            ClearPracticeState();
            resetPlaybackState = PlayState != PlayState.Stopped;
            if (resetPlaybackState)
            {
                taskTokenSource?.Cancel();
            }
            playbackCompletion = playTask;
        }

        Exception completionFailure = null;
        try
        {
            // 再生Taskは後処理を含む。制御lock外で合流し、lock内の終了処理を妨げない。
            playbackCompletion?.Wait();
            if (resetPlaybackState)
            {
                NLogWrapper.TraceLogger?.Info("BMSPlayer stopped but task did not start");
            }
        }
        catch (Exception ex)
        {
            Exception taskFailure = UnwrapTaskWaitFailure(ex);
            if (IsOnlyCancellation(taskFailure))
            {
                NLogWrapper.TraceLogger?.Info("BMSPlayer stopped and task cancelled : " + ex);
            }
            else
            {
                completionFailure = taskFailure;
            }
        }

        if (resetPlaybackState)
        {
            lock (playbackControlSync)
            {
                ResetPlaybackState();
            }
        }

        if (completionFailure != null)
        {
            ExceptionDispatchInfo.Capture(completionFailure).Throw();
        }
    }

    /// <summary>曲内時刻と表示制御を初期状態へ戻し、BGAを巻き戻して切り離します。</summary>
    protected virtual void ResetPlaybackState()
    {
        currentTime = TimeSpan.Zero;
        bgaBaseNotes.Reset();
        bgaPoorNotes.Reset();
        bgaLayerNotes.Reset();
        foreach (TImageLoader imageLoader in ImageLoaders)
        {
            imageLoader?.Detach();
        }
        BgaBaseLoader?.Detach();
        BgaPoorLoader?.Detach();
        BgaLayerLoader?.Detach();
        StagefileLoader?.Detach();
        BannerLoader?.Detach();
        BackbmpLoader?.Detach();
        NoteDensity = 0.0;
        CurrentBpm = displayIndex.InitialBpm;
        StopTime = TimeSpan.Zero;
        CurrentMeasure = 0;
    }

    public virtual void Pause()
    {
        lock (playbackControlSync)
        {
            if (PlayState == PlayState.Stopped)
            {
                return;
            }
            if (PlayState == PlayState.Playing)
            {
                timer.Stop();
                PlayState = PlayState.Paused;
            }
            else
            {
                timer.Start();
                PlayState = PlayState.Playing;
            }
            SuspendLoaders();
            PublishPracticeState();
        }
    }

    private void SuspendLoaders()
    {
        foreach (TImageLoader imageLoader in ImageLoaders)
        {
            imageLoader?.Suspend();
        }
        BgaBaseLoader?.Suspend();
        BgaPoorLoader?.Suspend();
        BgaLayerLoader?.Suspend();
        StagefileLoader?.Suspend();
        BannerLoader?.Suspend();
        BackbmpLoader?.Suspend();
    }

    private void ResetTimer()
    {
        switch (PlayState)
        {
            case PlayState.Playing:
                timerOffset = currentTime;
                timer.Restart();
                break;
            case PlayState.Paused:
                timerOffset = currentTime;
                timer.Reset();
                break;
            case PlayState.Stopped:
                timerOffset = TimeSpan.Zero;
                timer.Stop();
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    /// <summary>現在の再生状態と曲内時刻から再生時計を再設定します。</summary>
    /// <remarks>派生playerが再生前の準備を終えて再開する直前に呼び、準備時間を再生時間へ含めないために使います。</remarks>
    protected void ResetPlaybackClock()
    {
        lock (playbackControlSync)
        {
            ResetTimer();
        }
    }

    /// <summary>再生を開始し、再生・機能固有の後処理の両方が終わった時点で完了します。</summary>
    public virtual async Task Start()
    {
        Task playbackCompletion;
        lock (playbackControlSync)
        {
            if (PlayState != PlayState.Stopped)
            {
                return;
            }

            try
            {
                playbackControlFailure = null;
                ClearPracticeState();
                OnPlaybackStarting();
                PlayState = PlayState.Playing;
                taskTokenSource = new CancellationTokenSource();
                CancellationToken token = taskTokenSource.Token;
                // tokenはTaskの開始条件にせず、開始前取消でも本体の後処理を必ず通します。
                playbackCompletion = new Task(() => RunPlaybackAndCleanup(token));
                playTask = playbackCompletion;
                playbackCompletion.Start();
                PublishPracticeState();
            }
            catch (Exception playbackFailure)
            {
                playTask = null;
                Exception stoppingFailure = null;
                try
                {
                    OnPlaybackStopping();
                }
                catch (Exception exception)
                {
                    stoppingFailure = exception;
                }
                finally
                {
                    ClearPracticeState();
                    PlayState = PlayState.Stopped;
                    ResetTimer();
                }

                if (stoppingFailure != null)
                {
                    throw new AggregateException(
                        "BMS playback failed and playback cleanup also failed.",
                        playbackFailure,
                        stoppingFailure);
                }

                ExceptionDispatchInfo.Capture(playbackFailure).Throw();
                throw;
            }
        }

        await playbackCompletion;
    }

    private void RunPlaybackAndCleanup(CancellationToken token)
    {
        ExceptionDispatchInfo playbackFailure = null;
        Exception stoppingFailure = null;
        bool completed = false;
        bool timerStarted = false;
        while (!completed)
        {
            lock (playbackControlSync)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (PlayState == PlayState.Playing)
                    {
                        if (!timerStarted)
                        {
                            timer.Restart();
                            timerStarted = true;
                        }

                        TimeSpan wallClockTime = timerOffset
                            + TimeSpan.FromTicks((long)((float)timer.Elapsed.Ticks * playbackRate));
                        if (practiceState.IsLoopEnabled && wallClockTime >= practiceState.LoopEnd
                            && practiceState.LoopStart is TimeSpan start)
                        {
                            // シーク後の時刻で出力を確認し、折返し前の時刻を譜面へ再適用しません。
                            MoveTo(start);
                            OnPlaybackTick(start);
                        }
                        else
                        {
                            completed = wallClockTime >= Duration;
                            TimeSpan playbackTime = completed ? Duration : wallClockTime;
                            OnPlaybackTick(playbackTime);
                            ForwardTo(playbackTime);
                        }
                    }
                }
                catch (OperationCanceledException exception)
                {
                    NLogWrapper.TraceLogger?.Info("BMSPlayer play cancelled");
                    playbackFailure = playbackControlFailure ?? ExceptionDispatchInfo.Capture(exception);
                    playbackControlFailure = null;
                    completed = true;
                }
                catch (Exception exception)
                {
                    playbackFailure = ExceptionDispatchInfo.Capture(exception);
                    completed = true;
                }

                if (completed)
                {
                    try
                    {
                        OnPlaybackStopping();
                    }
                    catch (Exception exception)
                    {
                        stoppingFailure = exception;
                    }
                    finally
                    {
                        ClearPracticeState();
                        PlayState = PlayState.Stopped;
                        ResetTimer();
                    }
                }
            }

            if (!completed)
            {
                Thread.Sleep(1);
            }
        }

        ThrowPlaybackFailures(playbackFailure, stoppingFailure);
    }

    private static void ThrowPlaybackFailures(
        ExceptionDispatchInfo playbackFailure,
        Exception stoppingFailure)
    {
        if (playbackFailure != null)
        {
            if (stoppingFailure != null)
            {
                throw new AggregateException(
                    "BMS playback failed and playback cleanup also failed.",
                    playbackFailure.SourceException,
                    stoppingFailure);
            }

            playbackFailure.Throw();
        }
        if (stoppingFailure != null)
        {
            ExceptionDispatchInfo.Capture(stoppingFailure).Throw();
        }
    }

    /// <summary>再生Task開始前に、機能固有の再生時計と処理資源を準備します。</summary>
    protected virtual void OnPlaybackStarting()
    {
    }

    /// <summary>一回の制御tickで機能固有の状態確認と処理補充を行います。</summary>
    /// <param name="playbackTime">共通の再生時計から算出し、曲長以内へ制限した曲内時刻。</param>
    protected virtual void OnPlaybackTick(TimeSpan playbackTime)
    {
    }

    /// <summary>再生ループ終了後、再生Taskが完了する前に機能固有の資源を回収します。</summary>
    protected virtual void OnPlaybackStopping()
    {
    }

    /// <summary>制御操作の失敗を再生Taskの終了所有者へ渡し、通常の後処理へ合流させます。</summary>
    /// <param name="exception">制御操作で発生し、再生Taskへ公開する主失敗。</param>
    protected void FailPlayback(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        lock (playbackControlSync)
        {
            if (PlayState == PlayState.Stopped || playTask == null || playTask.IsCompleted)
            {
                return;
            }

            playbackControlFailure ??= ExceptionDispatchInfo.Capture(exception);
            taskTokenSource?.Cancel();
        }
    }

    /// <summary>再生Taskと後処理へ合流し、画面素材の解放後に通常取消以外の失敗を呼出元へ返します。</summary>
    protected virtual void Dispose(bool disposing)
    {
        Task playbackCompletion = null;
        Exception completionFailure = null;
        if (disposing)
        {
            lock (playbackControlSync)
            {
                if (!disposedValue)
                {
                    taskTokenSource?.Cancel();
                }
                // 素材の解放済み状態で、再生Taskに残る未回収のnative故障を成功へ変えません。
                playbackCompletion = playTask;
            }

            try
            {
                // 終了callbackが制御lockを必要とするため、Taskの合流はlock外で行います。
                playbackCompletion?.Wait();
                NLogWrapper.TraceLogger?.Info("BMSPlayer disposed but task did not start");
            }
            catch (Exception ex)
            {
                Exception taskFailure = UnwrapTaskWaitFailure(ex);
                if (IsOnlyCancellation(taskFailure))
                {
                    NLogWrapper.TraceLogger?.Info("BMSPlayer disposed and task cancelled: " + ex);
                }
                else
                {
                    completionFailure = taskFailure;
                }
            }
        }

        try
        {
            lock (playbackControlSync)
            {
                if (!disposedValue)
                {
                    if (disposing)
                    {
                        foreach (TImageLoader imageLoader in ImageLoaders)
                        {
                            imageLoader?.Dispose();
                        }
                        BgaBaseLoader?.Dispose();
                        BgaPoorLoader?.Dispose();
                        BgaLayerLoader?.Dispose();
                        StagefileLoader?.Dispose();
                        BannerLoader?.Dispose();
                        BackbmpLoader?.Dispose();
                    }
                    ImageLoaders = null;
                    BgaBaseLoader = null;
                    BgaPoorLoader = null;
                    BgaLayerLoader = null;
                    StagefileLoader = null;
                    BannerLoader = null;
                    BackbmpLoader = null;
                    disposedValue = true;
                }
            }
        }
        catch (Exception disposalFailure) when (completionFailure != null)
        {
            throw new AggregateException(completionFailure, disposalFailure);
        }
        if (completionFailure != null) { ExceptionDispatchInfo.Capture(completionFailure).Throw(); }
    }

    private static Exception UnwrapTaskWaitFailure(Exception exception) =>
        exception is AggregateException { InnerExceptions.Count: 1 } aggregate
            ? aggregate.InnerExceptions[0]
            : exception;

    private static bool IsOnlyCancellation(Exception exception)
    {
        IReadOnlyList<Exception> failures = exception is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions
            : [exception];
        return failures.Count > 0 && failures.All(failure => failure is OperationCanceledException);
    }

    public void Dispose()
    {
        Dispose(disposing: true);
    }
}
