#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Diagnostics;
using ManagedBass;
using Ribbit.Media;
using Ribbit.Media.Audio;

namespace Ribbit.BMS;

/// <summary>BMSの realtime 再生区間でlook-ahead予約とMixer時計を管理します。</summary>
internal sealed class BmsRealtimeAudioScheduler : IDisposable
{
    // 同梱BASS_FXのレート・速度・音程の測定から、内部ブロックなどの固定分を加える。
    private const int TempoInputReadAheadMarginFrames = 8192;
    private const int OutputDrainStallSeconds = 10;

    private readonly object sync = new();
    private readonly Func<long> getTimestamp;
    private readonly BmsAudioFrameSchedule schedule;
    private readonly IReadOnlyList<BmsAudioResource?> resourcesByIndex;
    private readonly BmsDirectVoiceTable? directVoices;
    private readonly BassAudioSession session;
    private readonly IBassScheduledMixerNativeBoundary native;
    private readonly long durationSongFrame;
    private readonly long audioEndSongFrame;
    private readonly TimeSpan duration;
    private readonly bool drainsTempoOutput;
    private BmsScheduledAudioMixer scheduledMixer;
    private AudioPcmRenderer? nullDeviceRenderer;
    private float[]? nullDeviceBuffer;
    private long originMixerFrame;
    private long segmentStartSongFrame;
    private long lastTickTimestamp;
    private long maximumTickIntervalTicks;
    private long maximumReservationTicks;
    private long lastNullPullTimestamp;
    private double nullPullRemainder;
    private long generation;
    private double playbackRate;
    private (double Pitch, bool LinkSpeedAndPitch) playbackPitch;
    private long tempoInputReadAheadFrames;
    private (int KeyVolume, int BgmVolume)? busVolumes;
    private long drainStartSongFrame;
    private long? lastDrainProgressTimestamp;
    private long lastDrainProgressSongFrame;
    private bool disposed;

    /// <summary>閉じたoutput pull境界で一つのBMS区間を構成し、最初の範囲を予約します。</summary>
    /// <param name="schedule">出力rate上の発音scheduleです。</param>
    /// <param name="resourcesByIndex">発音に使う復号済み音源です。</param>
    /// <param name="session">mixerを所有する実sessionです。</param>
    /// <param name="native">予約・voice操作を行うnative境界です。</param>
    /// <param name="duration">曲の終了時刻です。</param>
    /// <param name="segmentStartSongFrame">開始またはseek先の曲内frameです。</param>
    /// <param name="playbackRate">この区間の再生速度です。</param>
    /// <param name="generation">区間世代です。</param>
    /// <param name="getTimestamp">同一のStopwatch tick単位を使う時計です。省略時は実時計を使います。</param>
    /// <param name="directVoices">短い発音を直接合成するための変換済み波形の表です。省略時はすべての発音をnative voiceとして予約します。</param>
    /// <param name="pitch">独立モードでのこの区間の半音単位の音程です。</param>
    /// <param name="busVolumes">内蔵のキー音・背景音の音量です。省略時は単一のミキサー経路を使います。</param>
    /// <param name="audioEndSongFrame">実際に予約対象となる発音の排他的な最終フレームです。省略時は曲の終了フレームを使います。</param>
    /// <param name="linkSpeedAndPitch">連動モードでは周波数倍率を先読みに反映します。</param>
    internal BmsRealtimeAudioScheduler(
        BmsAudioFrameSchedule schedule,
        IReadOnlyList<BmsAudioResource?> resourcesByIndex,
        BassAudioSession session,
        IBassScheduledMixerNativeBoundary native,
        TimeSpan duration,
        long segmentStartSongFrame,
        double playbackRate,
        int generation,
        Func<long>? getTimestamp = null,
        BmsDirectVoiceTable? directVoices = null,
        double pitch = 0,
        (int KeyVolume, int BgmVolume)? busVolumes = null,
        long? audioEndSongFrame = null,
        bool linkSpeedAndPitch = false)
    {
        this.directVoices = directVoices;
        this.getTimestamp = getTimestamp ?? Stopwatch.GetTimestamp;
        this.schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
        this.resourcesByIndex = resourcesByIndex ?? throw new ArgumentNullException(nameof(resourcesByIndex));
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.native = native ?? throw new ArgumentNullException(nameof(native));
        this.duration = duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
        durationSongFrame = AudioFrameMath.TimeToFrame(this.duration, schedule.SampleRate);
        this.audioEndSongFrame = audioEndSongFrame ?? durationSongFrame;
        drainsTempoOutput = session.ActualBackend != BassAudioPlayer.DeviceDriver.NULL_DEVICE
            || session.NullOutputProcessing == NullOutputProcessing.Processed;
        if (segmentStartSongFrame < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(segmentStartSongFrame));
        }
        ValidatePlaybackRate(playbackRate);
        ValidatePlaybackPitch(pitch);
        this.segmentStartSongFrame = segmentStartSongFrame;
        this.playbackRate = playbackRate;
        playbackPitch = (pitch, linkSpeedAndPitch);
        tempoInputReadAheadFrames = GetTempoInputReadAheadFrames(playbackRate, pitch, linkSpeedAndPitch);
        this.busVolumes = busVolumes;
        this.generation = generation;
        if (session.State != BassAudioSessionState.Active || session.MixerHandle == 0)
        {
            throw new InvalidOperationException("An active input mixer session is required for BMS playback.");
        }

        try
        {
            CreateSegment(segmentStartSongFrame, initial: true);
        }
        catch (Exception playbackFailure)
        {
            var cleanupFailures = new List<Exception>();
            try
            {
                scheduledMixer?.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                cleanupFailures.Add(cleanupFailure);
            }
            session.ClearRealtimeReservedCallbackFrames();
            if (cleanupFailures.Count != 0)
            {
                _ = session.TryRecordCallbackOutputFailure(AudioPcmRenderStage.ScheduledPlayback);
                cleanupFailures.Insert(0, playbackFailure);
                throw new AggregateException(
                    "Initial BMS audio scheduling failed and cleanup also reported failures.",
                    cleanupFailures);
            }
            throw;
        }
    }

    /// <summary>song frame 0に対応するinput mixer frameを取得します。</summary>
    internal long OriginMixerFrame
    {
        get
        {
            lock (sync)
            {
                return originMixerFrame;
            }
        }
    }

    /// <summary>予約・回収に使う現在の曲内mixer frameを取得します。</summary>
    internal long CurrentSongFrame
    {
        get
        {
            lock (sync)
            {
                ThrowIfDisposed();
                return System.Math.Clamp(
                    scheduledMixer.GetCurrentSongFrame(),
                    segmentStartSongFrame,
                    durationSongFrame);
            }
        }
    }

    /// <summary>性能確認用に予約ownerのframe・寿命・処理時間snapshotを取得します。</summary>
    internal BmsScheduledAudioMixer ScheduledMixerDiagnostics
    {
        get
        {
            lock (sync)
            {
                ThrowIfDisposed();
                return scheduledMixer;
            }
        }
    }

    /// <summary>制御tick間隔の最大実測Stopwatch tick。</summary>
    internal long MaximumTickIntervalTicks => System.Threading.Interlocked.Read(ref maximumTickIntervalTicks);

    /// <summary>reservation処理の最大実測Stopwatch tick。</summary>
    internal long MaximumReservationTicks => System.Threading.Interlocked.Read(ref maximumReservationTicks);

    /// <summary>遅れを許さず区間の次のlook-aheadを予約し、期限切れvoiceを回収します。</summary>
    internal void Tick() => TickCore(advanceNullOutput: true);

    /// <summary>NullDeviceを決定的frame駆動する検証用に、予約だけを一度進めます。</summary>
    internal void TickWithoutNullOutputAdvance() => TickCore(advanceNullOutput: false);

    private void TickCore(bool advanceNullOutput)
    {
        lock (sync)
        {
            ThrowIfDisposed();
            long now = getTimestamp();
            if (lastTickTimestamp != 0)
            {
                UpdateMaximum(ref maximumTickIntervalTicks, now - lastTickTimestamp);
            }
            lastTickTimestamp = now;

            long currentMixerFrame = scheduledMixer.GetCurrentMixerFrame();
            long currentSongFrame = checked(currentMixerFrame - originMixerFrame);
            long logicalCurrentFrame = System.Math.Clamp(
                currentSongFrame,
                segmentStartSongFrame,
                durationSongFrame);
            int reservedCallbackFrames = session.MaximumCallbackFrames;
            long leadFrames = GetLeadFrames(playbackRate, tempoInputReadAheadFrames, reservedCallbackFrames);
            long exclusiveSongFrame = System.Math.Min(
                checked(durationSongFrame + 1),
                checked(logicalCurrentFrame + leadFrames));
            if (exclusiveSongFrame <= segmentStartSongFrame)
            {
                exclusiveSongFrame = checked(segmentStartSongFrame + 1);
            }

            long reservationStarted = getTimestamp();
            try
            {
                scheduledMixer.ReserveBeforeFrame(
                    exclusiveSongFrame,
                    logicalCurrentFrame,
                    audioEvent => audioEvent.AbsoluteTime <= duration,
                    BmsReservationBudget.Start(getTimestamp));
                scheduledMixer.AdvanceAndRetire();
                PublishReservationCallbackLimit(reservedCallbackFrames);
            }
            finally
            {
                UpdateMaximum(ref maximumReservationTicks, getTimestamp() - reservationStarted);
            }

            if (advanceNullOutput && session.ActualBackend == BassAudioPlayer.DeviceDriver.NULL_DEVICE)
            {
                AdvanceNullDevice(now);
            }
        }
    }

    /// <summary>旧設定での出力を続けて新しい先行範囲を予約し、発音を確定してからテンポ・音程・周波数を変更します。</summary>
    internal void ApplyPlaybackTuning(double rate, double pitch, bool linkSpeedAndPitch = false)
    {
        ValidatePlaybackRate(rate);
        ValidatePlaybackPitch(pitch);
        lock (sync)
        {
            ThrowIfDisposed();
            var budget = BmsReservationBudget.Start(getTimestamp);
            long reserveStarted = getTimestamp();
            long readAheadFrames = GetTempoInputReadAheadFrames(rate, pitch, linkSpeedAndPitch);
            try
            {
                ReserveLead(rate, readAheadFrames, budget);
                long songFrame = 0;
                long requiredEnd = 0;
                long? nextStart;
                do
                {
                    nextStart = scheduledMixer.NextEventStartFrame;
                    if (BassAudioPlayer.SetBmsTempoChange(rate, pitch, linkSpeedAndPitch, HasReservedInput))
                    {
                        break;
                    }
                    ReserveBefore(requiredEnd, songFrame, budget);
                }
                while (true);

                // 切替後の取得が先行しても、旧設定の排出範囲は切り替えた位置で判定する。
                if (HasAudioToDrain && readAheadFrames < tempoInputReadAheadFrames && songFrame <= DrainThroughSongFrame)
                {
                    drainStartSongFrame = System.Math.Max(drainStartSongFrame, songFrame);
                }
                playbackRate = rate;
                playbackPitch = (pitch, linkSpeedAndPitch);
                tempoInputReadAheadFrames = readAheadFrames;
                lastTickTimestamp = getTimestamp();

                bool HasReservedInput()
                {
                    songFrame = scheduledMixer.GetCurrentSongFrame();
                    int callbackFrames = session.MaximumCallbackFrames;
                    int pullFrames = callbackFrames == 0 && session.NullOutputProcessing == NullOutputProcessing.Processed
                        ? BassAudioSession.NullOutputBlockFrames : callbackFrames;
                    long firstPullFrames = checked((long)System.Math.Ceiling(pullFrames * rate) + readAheadFrames + 1);
                    requiredEnd = GetReservationEnd(songFrame, firstPullFrames);
                    if (budget.IsExceeded)
                    {
                        throw new TimeoutException("The BMS reservation time budget expired before applying playback tuning.");
                    }
                    if (nextStart < requiredEnd)
                    {
                        return false;
                    }
                    PublishReservationCallbackLimit(callbackFrames);
                    return true;
                }
            }
            finally
            {
                UpdateMaximum(ref maximumReservationTicks, getTimestamp() - reserveStarted);
            }
        }
    }

    /// <summary>Pause解除前に指定速度と現在の音程・連動設定から先行範囲を予約します。</summary>
    internal void EnsureLeadForRate(double rate)
    {
        ValidatePlaybackRate(rate);
        lock (sync)
        {
            ThrowIfDisposed();
            long reserveStarted = getTimestamp();
            try
            {
                long readAhead = rate == playbackRate
                    ? tempoInputReadAheadFrames
                    : GetTempoInputReadAheadFrames(rate, playbackPitch.Pitch, playbackPitch.LinkSpeedAndPitch);
                int callbackFrames = ReserveLead(rate, readAhead, BmsReservationBudget.Start(getTimestamp));
                PublishReservationCallbackLimit(callbackFrames);
            }
            finally
            {
                UpdateMaximum(ref maximumReservationTicks, getTimestamp() - reserveStarted);
            }
        }
    }

    /// <summary>バス経路では予約済みの発音に音量を反映し、次の区間にも引き継ぎます。単一経路では何もしません。</summary>
    internal void SetBusVolumes(int keyVolume, int bgmVolume)
    {
        lock (sync)
        {
            ThrowIfDisposed();
            if (busVolumes == null)
            {
                return;
            }
            scheduledMixer.SetBusVolumes(keyVolume, bgmVolume);
            busVolumes = (keyVolume, bgmVolume);
        }
    }

    /// <summary>曲長到達後の出力が、最終発音のテンポ処理分まで取得済みかを判定します。</summary>
    internal bool IsOutputDrained()
    {
        lock (sync)
        {
            ThrowIfDisposed();
            if (!HasAudioToDrain)
            {
                return true;
            }

            long songFrame = scheduledMixer.GetCurrentSongFrame();
            if (songFrame > DrainThroughSongFrame)
            {
                return true;
            }

            long now = getTimestamp();
            if (lastDrainProgressTimestamp == null || songFrame > lastDrainProgressSongFrame)
            {
                lastDrainProgressSongFrame = songFrame;
                lastDrainProgressTimestamp = now;
            }
            else if (now - lastDrainProgressTimestamp.Value >= OutputDrainStallSeconds * Stopwatch.Frequency)
            {
                session.TryRecordCallbackOutputFailure(AudioPcmRenderStage.ScheduledPlayback);
                throw new TimeoutException("BMS output stopped advancing before tempo output was drained.");
            }
            return false;
        }
    }

    private bool HasAudioToDrain => drainsTempoOutput && audioEndSongFrame > segmentStartSongFrame;

    private long DrainThroughSongFrame => checked(drainStartSongFrame + tempoInputReadAheadFrames);

    /// <summary>Seek用に区間を破棄してsong frameとnative原点を再構成します。</summary>
    internal void Rebase(long songFrame)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(songFrame);
        lock (sync)
        {
            ThrowIfDisposed();
            scheduledMixer.Dispose();
            generation = checked(generation + 1);
            segmentStartSongFrame = System.Math.Min(songFrame, durationSongFrame);
            lastTickTimestamp = getTimestamp();
            CreateSegment(segmentStartSongFrame, initial: false);
        }
    }

    /// <summary>pause時間を予約marginへ含めず、Processed無音出力では取得時計からも除外します。</summary>
    internal void ResetControlInterval()
    {
        lock (sync)
        {
            lastTickTimestamp = getTimestamp();
            lastDrainProgressTimestamp = null;
            if (session.NullOutputProcessing == NullOutputProcessing.Processed)
            {
                lastNullPullTimestamp = lastTickTimestamp;
            }
        }
    }

    private void CreateSegment(long songStartFrame, bool initial)
    {
        long currentMixerFrame = GetCurrentMixerFrame(session, schedule.SampleRate, native);
        int reservedCallbackFrames = session.MaximumCallbackFrames;
        long leadFrames = GetLeadFrames(playbackRate, tempoInputReadAheadFrames, reservedCallbackFrames);
        originMixerFrame = checked(currentMixerFrame - songStartFrame);
        scheduledMixer = new BmsScheduledAudioMixer(
            schedule,
            resourcesByIndex,
            session,
            native,
            originMixerFrame,
            checked((int)generation),
            directVoices,
            busVolumes);
        drainStartSongFrame = audioEndSongFrame;
        lastDrainProgressTimestamp = null;

        long horizon = System.Math.Min(
            checked(durationSongFrame + 1),
            checked(songStartFrame + leadFrames));
        if (horizon <= songStartFrame)
        {
            horizon = checked(songStartFrame + 1);
        }
        long reservationStarted = getTimestamp();
        try
        {
            scheduledMixer.ReserveSegmentBeforeFrame(
                songStartFrame,
                horizon,
                BmsReservationBudget.Start(getTimestamp));
            PublishReservationCallbackLimit(reservedCallbackFrames);
            if (!initial)
            {
                scheduledMixer.AdvanceAndRetire();
            }
        }
        finally
        {
            // 初回開始とSeekは出力を凍結して準備するが、処理時間は再開後の予約余裕に反映する。
            UpdateMaximum(ref maximumReservationTicks, getTimestamp() - reservationStarted);
        }
        if (session.ActualBackend == BassAudioPlayer.DeviceDriver.NULL_DEVICE)
        {
            InitializeNullDevicePull();
            lastNullPullTimestamp = getTimestamp();
        }
    }

    private long GetLeadFrames(double rate, long tempoReadAheadFrames, int callbackFrames)
    {
        double reportedLatencyMilliseconds = session.NegotiationResult.LatencyMilliseconds;
        if (!double.IsFinite(reportedLatencyMilliseconds) || reportedLatencyMilliseconds < 0d)
        {
            throw new InvalidOperationException("The active output backend reported an invalid latency.");
        }

        if (callbackFrames <= 0
            && session.ActualBackend is not BassAudioPlayer.DeviceDriver.NULL_DEVICE)
        {
            throw new InvalidOperationException(
                "The output callback has not reported a pull size; BMS reservation lead cannot be established.");
        }

        long backendOutputFrames = CeilingFrames(reportedLatencyMilliseconds, schedule.SampleRate);
        long pullOutputFrames = checked(backendOutputFrames + callbackFrames);
        long speedScaledOutputFrames = checked((long)System.Math.Ceiling(pullOutputFrames * rate));
        // 遅い予約が次の予約範囲を広げ続ける連鎖を断つため、時間予算と同じ実時間1秒で頭打ちにする。
        long controlAndPreparationTicks = System.Math.Min(
            checked(maximumTickIntervalTicks + maximumReservationTicks),
            BmsReservationBudget.BudgetSeconds * Stopwatch.Frequency);
        long controlAndPreparationFrames = checked((long)System.Math.Ceiling(
            controlAndPreparationTicks
            * (double)schedule.SampleRate
            * rate
            / Stopwatch.Frequency));
        return checked(speedScaledOutputFrames + tempoReadAheadFrames + controlAndPreparationFrames + 1);
    }

    private long GetTempoInputReadAheadFrames(double rate, double pitch, bool linkSpeedAndPitch)
    {
        // 連動時は周波数で速度と音程が同じ比率だけ変わる。先読み幅も入力のフレーム数に換算する。
        double pitchRatio = linkSpeedAndPitch ? rate : System.Math.Pow(2d, pitch / 12d);
        double sequenceMilliseconds = BassAudioPlayer.TempoSequenceMilliseconds * System.Math.Max(1d, System.Math.Max(rate, pitchRatio));
        double seekWindowMilliseconds = BassAudioPlayer.TempoSeekWindowMilliseconds * System.Math.Max(1d, pitchRatio);
        return checked(CeilingFrames(sequenceMilliseconds + seekWindowMilliseconds, schedule.SampleRate)
            + TempoInputReadAheadMarginFrames);
    }

    private int ReserveLead(double rate, long tempoReadAheadFrames, BmsReservationBudget budget)
    {
        long songFrame = scheduledMixer.GetCurrentSongFrame();
        int callbackFrames = session.MaximumCallbackFrames;
        long exclusive = GetReservationEnd(songFrame, GetLeadFrames(rate, tempoReadAheadFrames, callbackFrames));
        ReserveBefore(exclusive, songFrame, budget);
        return callbackFrames;
    }

    private long GetReservationEnd(long songFrame, long leadFrames)
    {
        long songEnd = checked(durationSongFrame + 1);
        long start = System.Math.Max(segmentStartSongFrame, songFrame);
        return start >= songEnd ? songEnd : checked(start + System.Math.Min(leadFrames, songEnd - start));
    }

    private void ReserveBefore(long exclusive, long songFrame, BmsReservationBudget budget) =>
        scheduledMixer.ReserveBeforeFrame(exclusive, System.Math.Max(segmentStartSongFrame, songFrame),
            audioEvent => audioEvent.AbsoluteTime <= duration, budget);

    private void PublishReservationCallbackLimit(int callbackFrames)
    {
        if (callbackFrames > 0)
        {
            session.PublishRealtimeReservedCallbackFrames(callbackFrames);
        }
    }

    private void InitializeNullDevicePull()
    {
        using BassAudioOperationLease operation = BassAudioRuntime.EnterAudioOperation();
        if (session.CoreDeviceIndex >= 0)
        {
            Bass.CurrentDevice = session.CoreDeviceIndex;
        }
        int outputHandle = BassAudioPlayer.OutputMixerHandle;
        if (outputHandle == 0)
        {
            throw new InvalidOperationException("The BMS tempo output handle is unavailable for NullDevice playback.");
        }
        ChannelInfo info = Bass.ChannelGetInfo(outputHandle);
        if (info.Frequency != schedule.SampleRate
            || info.Channels <= 0
            || !info.Flags.HasFlag(BassFlags.Float))
        {
            throw new InvalidOperationException("The BMS NullDevice output format does not match the audio schedule.");
        }
        nullDeviceRenderer = session.NullOutputProcessing == NullOutputProcessing.Processed
            ? session.CallbackPcmRenderer ?? throw new InvalidOperationException("The processed null output renderer is unavailable.")
            : new AudioPcmRenderer(outputHandle, info.Frequency, info.Channels);
        nullDeviceBuffer = new float[checked(BassAudioSession.NullOutputBlockFrames * info.Channels)];
    }

    private void AdvanceNullDevice(long currentTimestamp)
    {
        long elapsedTicks = System.Math.Max(0, currentTimestamp - lastNullPullTimestamp);
        lastNullPullTimestamp = currentTimestamp;
        double elapsedFrames = elapsedTicks * (double)schedule.SampleRate / Stopwatch.Frequency + nullPullRemainder;
        long framesToPull = checked((long)System.Math.Floor(elapsedFrames));
        nullPullRemainder = elapsedFrames - framesToPull;
        if (framesToPull == 0)
        {
            return;
        }

        using BassAudioOperationLease operation = BassAudioRuntime.EnterAudioOperation();
        if (session.CoreDeviceIndex >= 0)
        {
            Bass.CurrentDevice = session.CoreDeviceIndex;
        }
        int outputHandle = BassAudioPlayer.OutputMixerHandle;
        AudioPcmRenderer renderer = nullDeviceRenderer
            ?? throw new InvalidOperationException("The BMS NullDevice pull renderer is unavailable.");
        float[] buffer = nullDeviceBuffer
            ?? throw new InvalidOperationException("The BMS NullDevice pull buffer is unavailable.");

        while (framesToPull > 0)
        {
            int frames = checked((int)System.Math.Min(framesToPull, buffer.Length / renderer.ChannelCount));
            if (session.NullOutputProcessing == NullOutputProcessing.Processed)
            {
                _ = BassAudioPlayer.ReadNullOutputFrames(session, buffer, frames);
                framesToPull -= frames;
                continue;
            }
            if (!renderer.TryReadFrames(
                    outputHandle,
                    buffer,
                    frames,
                    out _,
                    out AudioPcmRenderStage stage,
                    out Errors? error))
            {
                session.TryRecordCallbackOutputFailure(stage, error);
                throw new AudioPcmRenderException(outputHandle, stage, error);
            }
            session.ObserveCallbackPullSize(frames);
            framesToPull -= frames;
        }
    }

    private static long GetCurrentMixerFrame(
        BassAudioSession session,
        int sampleRate,
        IBassScheduledMixerNativeBoundary native)
    {
        using BassAudioOperationLease operation = BassAudioRuntime.EnterAudioOperation();
        if (!ReferenceEquals(BassAudioPlayer.CurrentSessionForAdmittedOperation, session)
            || session.State != BassAudioSessionState.Active)
        {
            throw new InvalidOperationException("The BMS input mixer session is no longer active.");
        }
        if (session.CoreDeviceIndex >= 0)
        {
            Bass.CurrentDevice = session.CoreDeviceIndex;
        }
        ChannelInfo info = Bass.ChannelGetInfo(session.MixerHandle);
        if (info.Frequency != sampleRate
            || info.Channels <= 0
            || !info.Flags.HasFlag(BassFlags.Float))
        {
            throw new InvalidOperationException("The BMS input mixer format changed after schedule creation.");
        }
        long bytesPerFrame = checked((long)info.Channels * sizeof(float));
        long positionBytes = native.GetPosition(session.MixerHandle, PositionFlags.Bytes);
        if (positionBytes < 0)
        {
            Errors error = native.GetError();
            throw new InvalidOperationException(
                "BASS_ChannelGetPosition failed while starting the BMS segment: " + BassNativeErrorFormatter.Format(error));
        }
        if (positionBytes % bytesPerFrame != 0)
        {
            throw new InvalidOperationException("The BMS input mixer position is not frame aligned.");
        }
        return positionBytes / bytesPerFrame;
    }

    private static long CeilingFrames(double milliseconds, int sampleRate)
    {
        if (!double.IsFinite(milliseconds) || milliseconds < 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(milliseconds));
        }
        return checked((long)System.Math.Ceiling(milliseconds * sampleRate / 1000d));
    }

    private static void ValidatePlaybackRate(double rate)
    {
        if (!double.IsFinite(rate) || rate < 0.05d || rate > 50d)
        {
            throw new ArgumentOutOfRangeException(nameof(rate));
        }
    }

    private static void ValidatePlaybackPitch(double pitch)
    {
        if (!double.IsFinite(pitch) || pitch is < -12 or > 12)
        {
            throw new ArgumentOutOfRangeException(nameof(pitch));
        }
    }

    private static void UpdateMaximum(ref long maximum, long value)
    {
        long current;
        do
        {
            current = System.Threading.Interlocked.Read(ref maximum);
            if (current >= value)
            {
                return;
            }
        }
        while (System.Threading.Interlocked.CompareExchange(ref maximum, value, current) != current);
    }

    private void ThrowIfDisposed()
    {
        if (disposed)
        {
            throw new ObjectDisposedException(nameof(BmsRealtimeAudioScheduler));
        }
    }

    /// <summary>残存voiceを共通scheduled mixerへ戻してからnative ownerへ解放します。</summary>
    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            var failures = new List<Exception>();
            try
            {
                scheduledMixer.Dispose();
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
            finally
            {
                session.ClearRealtimeReservedCallbackFrames();
                disposed = true;
            }

            if (failures.Count == 0)
            {
                return;
            }

            _ = session.TryRecordCallbackOutputFailure(AudioPcmRenderStage.ScheduledPlayback);
            if (failures.Count == 1)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            }
            throw new AggregateException(
                "BMS realtime audio cleanup reported multiple failures.",
                failures);
        }
    }
}
