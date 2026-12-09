using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.Utils;
using Ribbit.BMS;
using Ribbit.Logging;

namespace BeMusicSeeker.Models;

/// <summary>内蔵の曲開始が準備完了時に取得する、パネルの音量候補とセッション内の調整値です。</summary>
/// <param name="MasterVolume">共通音量です。</param>
/// <param name="KeyVolume">内蔵のキー音の音量です。</param>
/// <param name="BgmVolume">内蔵のBGMの音量です。</param>
/// <param name="Speed">譜面時計の速度倍率です。</param>
/// <param name="Pitch">音程の半音単位の変化量です。</param>
/// <param name="LinkSpeedAndPitch">速度に応じて音程も変える連動モードです。</param>
internal sealed record PlaybackPanelAudioSnapshot(int MasterVolume, int KeyVolume, int BgmVolume, double Speed, double Pitch, bool LinkSpeedAndPitch = false);

public class InternalBMSAutoPlayerSoundOnly : ObservableObject, IBMSPlayer, INotifyPropertyChanged, INextSongPreloadPlayer
{
    /// <summary>内蔵parserと音声経路はbmsonを受理します。</summary>
    public bool SupportsBmson => true;

    private readonly IPlayerSettingsGateway playerSettingsGateway;

    private readonly IAudioPlaybackRuntime audioPlaybackRuntime;

    private readonly Action<Action<object, EventArgs>, object> exitEventDispatcher;

    private readonly Func<string, BMSAutoPlayer> autoPlayerFactory;

    private readonly TimeSpan outputReadyTimeout;

    private readonly SemaphoreSlim startStopGate = new(1, 1);
    private readonly NextSongPreloadOwner preload;

    private readonly Stopwatch _timer = Stopwatch.StartNew();

    private Task _infloopTask;

    private BMSAutoPlayer _player;

    private readonly object _sharedObjectLock = new();

    // 交換前のプレイヤーで変更した候補を引き継ぐ際、最新のマスター音量操作を上書きしないために使います。
    private readonly object masterVolumeGate = new();

    private readonly Action _playbackThreadAction;

    private Action<object, EventArgs> _onExitEvent;

    private bool _playbackTaskCompletedSuccessfully;

    private int propertyNotificationFailureReported;

    private bool _fastForwarding;

    private bool _fastBackwarding;

    private TimeSpan _StopTime;

    private TimeSpan _BmsDuration;

    private TimeSpan _MusicDuration;

    private int _CurrentVoices;

    private int _MaxVoices;

    private int _NoteDensity;

    private int _NoteDensityMax;

    private int _Bpm;

    private int _MinBpm;

    private int _MaxBpm;

    private double _Total;

    private int _Combo;

    private int _Notes;

    private int _Measure;

    private int _LastMeasure;

    private TimeSpan _duration = TimeSpan.MinValue;

    /// <summary>音声設定、再生runtime、終了callbackのdispatch境界を使って内部playerを作成します。</summary>
    /// <param name="playerSettingsGateway">再生設定のsnapshotを取得するgatewayです。</param>
    /// <param name="audioPlaybackRuntime">音声出力runtimeです。</param>
    /// <param name="exitEventDispatcher">指定時は捕捉した終了callbackをdispatchします。未指定なら直接呼び出します。</param>
    /// <param name="songPreparation">解析と復号の準備境界です。未指定なら現在のsessionで共通loaderを使います。</param>
    /// <param name="autoPlayerFactory">指定時は譜面パスからプレイヤーを作成します。未指定なら開始時のタイミング方式で譜面を読み込みます。</param>
    /// <param name="outputReadyTimeout">初回出力観測だけの待機上限です。通常は10秒、期限失敗の検査でのみ差し替えます。</param>
    internal InternalBMSAutoPlayerSoundOnly(
        IPlayerSettingsGateway playerSettingsGateway,
        IAudioPlaybackRuntime audioPlaybackRuntime,
        Action<Action<object, EventArgs>, object> exitEventDispatcher = null,
        Func<string, BMSAutoPlayer> autoPlayerFactory = null,
        Func<NextSongPreloadInput, CancellationToken, PreparedBmsSong> songPreparation = null,
        TimeSpan? outputReadyTimeout = null)
    {
        this.playerSettingsGateway = playerSettingsGateway
            ?? throw new ArgumentNullException(nameof(playerSettingsGateway));
        this.audioPlaybackRuntime = audioPlaybackRuntime
            ?? throw new ArgumentNullException(nameof(audioPlaybackRuntime));
        this.exitEventDispatcher = exitEventDispatcher;
        this.outputReadyTimeout = outputReadyTimeout ?? TimeSpan.FromSeconds(10);
        this.autoPlayerFactory = autoPlayerFactory;
        preload = new NextSongPreloadOwner(songPreparation ?? ((input, token) =>
        {
            Ribbit.Media.Audio.BassAudioSession session = BmsAudioResourceLoader.CaptureActiveSession();
            token.ThrowIfCancellationRequested();
            var chart = PlaybackChart.Load(input.Path, input.TimingMode);
            return PreparedBmsSong.Prepare(chart, Ribbit.Media.BassAudioPlayer.DefaultVolume, token, session);
        }));
        _playbackThreadAction = CreatePlaybackThreadAction();
    }

    public TimeSpan StopTime
    {
        get
        {
            return _StopTime;
        }
        private set
        {
            if (!(_StopTime == value))
            {
                _StopTime = value;
                NotifyPropertyChangedBestEffort(nameof(StopTime));
            }
        }
    }

    public TimeSpan BmsDuration
    {
        get
        {
            return _BmsDuration;
        }
        private set
        {
            if (!(_BmsDuration == value))
            {
                _BmsDuration = value;
                NotifyPropertyChangedBestEffort(nameof(BmsDuration));
            }
        }
    }

    public TimeSpan MusicDuration
    {
        get
        {
            return _MusicDuration;
        }
        private set
        {
            if (!(_MusicDuration == value))
            {
                _MusicDuration = value;
                NotifyPropertyChangedBestEffort(nameof(MusicDuration));
            }
        }
    }

    public int CurrentVoices
    {
        get
        {
            return _CurrentVoices;
        }
        private set
        {
            if (_CurrentVoices != value)
            {
                _CurrentVoices = value;
                NotifyPropertyChangedBestEffort(nameof(CurrentVoices));
            }
        }
    }

    public int MaxVoices
    {
        get
        {
            return _MaxVoices;
        }
        private set
        {
            if (_MaxVoices != value)
            {
                _MaxVoices = value;
                NotifyPropertyChangedBestEffort(nameof(MaxVoices));
            }
        }
    }

    public int NoteDensity
    {
        get
        {
            return _NoteDensity;
        }
        private set
        {
            if (_NoteDensity != value)
            {
                _NoteDensity = value;
                NotifyPropertyChangedBestEffort(nameof(NoteDensity));
            }
        }
    }

    public int NoteDensityMax
    {
        get
        {
            return _NoteDensityMax;
        }
        private set
        {
            if (_NoteDensityMax != value)
            {
                _NoteDensityMax = value;
                NotifyPropertyChangedBestEffort(nameof(NoteDensityMax));
            }
        }
    }

    public int Bpm
    {
        get
        {
            return _Bpm;
        }
        private set
        {
            if (_Bpm != value)
            {
                _Bpm = value;
                NotifyPropertyChangedBestEffort(nameof(Bpm));
            }
        }
    }

    public int MinBpm
    {
        get
        {
            return _MinBpm;
        }
        private set
        {
            if (_MinBpm != value)
            {
                _MinBpm = value;
                NotifyPropertyChangedBestEffort(nameof(MinBpm));
            }
        }
    }

    public int MaxBpm
    {
        get
        {
            return _MaxBpm;
        }
        private set
        {
            if (_MaxBpm != value)
            {
                _MaxBpm = value;
                NotifyPropertyChangedBestEffort(nameof(MaxBpm));
            }
        }
    }

    public double Total
    {
        get
        {
            return _Total;
        }
        private set
        {
            if (_Total != value)
            {
                _Total = value;
                NotifyPropertyChangedBestEffort(nameof(Total));
            }
        }
    }

    public int Combo
    {
        get
        {
            return _Combo;
        }
        private set
        {
            if (_Combo != value)
            {
                _Combo = value;
                NotifyPropertyChangedBestEffort(nameof(Combo));
            }
        }
    }

    public int Notes
    {
        get
        {
            return _Notes;
        }
        private set
        {
            if (_Notes != value)
            {
                _Notes = value;
                NotifyPropertyChangedBestEffort(nameof(Notes));
            }
        }
    }

    public int Measure
    {
        get
        {
            return _Measure;
        }
        private set
        {
            if (_Measure != value)
            {
                _Measure = value;
                NotifyPropertyChangedBestEffort(nameof(Measure));
            }
        }
    }

    public int LastMeasure
    {
        get
        {
            return _LastMeasure;
        }
        private set
        {
            if (_LastMeasure != value)
            {
                _LastMeasure = value;
                NotifyPropertyChangedBestEffort(nameof(LastMeasure));
            }
        }
    }

    public string ExePath
    {
        get
        {
            throw new NotImplementedException();
        }
        set
        {
            throw new NotImplementedException();
        }
    }

    public TimeSpan Duration
    {
        get
        {
            return _duration;
        }
        private set
        {
            if (!(_duration == value))
            {
                _duration = value;
                NotifyPropertyChangedBestEffort(nameof(Duration));
            }
        }
    }

#nullable enable annotations
    /// <summary>VMがReadyと再生世代を照合した後、現在の採用譜面と時計を捕捉するために使います。</summary>
    internal BMSAutoPlayer? ReadViewerPlayer() => Volatile.Read(ref _player);
#nullable restore annotations

    /// <summary>現曲の再生位置です。現曲がなければ変更せず、seekの実故障はplayerの演奏Task終端と局所診断へ渡します。</summary>
    public TimeSpan CurrentTime
    {
        get
        {
            return _player?.CurrentTime ?? TimeSpan.MinValue;
        }
        set
        {
            BMSAutoPlayer player = _player;
            if (player == null) { return; }
            try
            {
                if (player.CurrentTime != value)
                {
                    player.CurrentTime = value;
                    NotifyPropertyChangedBestEffort(nameof(CurrentTime));
                }
            }
            catch (Exception failure)
            {
                // native seekの故障はplayer自身の出力故障・演奏Task終端へ渡されています。
                // ここで表示用に再送出せず、元のseek原因を局所診断します。
                LogPlaybackDiagnostic(failure, "seek");
            }
        }
    }

    /// <summary>現曲のエンジンが所有する反復候補と小節移動の可否を返します。</summary>
    internal BMSPlaybackPracticeState GetPracticeState() => _player?.GetPracticeState() ?? BMSPlaybackPracticeState.Empty;

#nullable enable annotations
    /// <summary>受付時の演奏にAまたはBを設定する操作を捕捉します。現曲がなければnullです。</summary>
    internal Action? CaptureLoopPointSetting(bool isStart)
    {
        BMSAutoPlayer? player = _player;
        return player == null ? null : () => player.SetLoopPoint(isStart);
    }

    /// <summary>受付時の演奏で反復を切り替える操作を捕捉します。現曲がなければnullです。</summary>
    internal Action? CaptureLoopSwitch(bool enabled) => CapturePracticeSeek(player => player.SetLoopEnabled(enabled));

    /// <summary>受付時の演奏で隣の小節頭へシークする操作を捕捉します。現曲がなければnullです。</summary>
    internal Action? CaptureAdjacentMeasureSeek(bool forward) => CapturePracticeSeek(player => player.SeekAdjacentMeasure(forward));

    private Action? CapturePracticeSeek(Action<BMSAutoPlayer> seek)
    {
        BMSAutoPlayer? player = _player;
        return player == null ? null : () =>
        {
            try { seek(player); }
            catch (Exception failure) { LogPlaybackDiagnostic(failure, "seek"); }
        };
    }
#nullable restore annotations

    private void NotifyCurrentTimeChanged() => NotifyPropertyChangedBestEffort(nameof(CurrentTime));

    private void NotifyPropertyChangedBestEffort(string propertyName)
    {
        try { RaisePropertyChanged(propertyName); }
        catch (Exception failure)
        {
            // 40ms周期の表示で同じ購読先故障を同期記録し続けないよう、開始要求ごとに一度だけ診断します。
            if (Interlocked.Exchange(ref propertyNotificationFailureReported, 1) == 0)
            {
                LogPlaybackDiagnostic(failure, "property_changed property=" + propertyName);
            }
        }
    }

    private static void LogPlaybackDiagnostic(Exception failure, string stage)
    {
        try { NLogWrapper.FileLogger?.Warn(failure, "internal_player_failed stage=" + stage); }
        catch { /* 任意診断の失敗は再生結果・native解放を変更しません。 */ }
    }

    private Action CreatePlaybackThreadAction()
    {
        return delegate
        {
            Action<object, EventArgs> onExitEvent = null;
            lock (_sharedObjectLock)
            {
                _timer.Restart();
            }
            double num = 0.2;
            double value = 5.0;
            int num2 = 5;
            var timeSpan = TimeSpan.FromSeconds(0.0 - num);
            while (true)
            {
                lock (_sharedObjectLock)
                {
                    // cleanup後のseekでCurrentTimeは戻り得るため、完了後は時計値を再判定しません。
                    if (_player != null && !_playbackTaskCompletedSuccessfully)
                    {
                        TimeSpan elapsed = _timer.Elapsed;
                        if (_fastForwarding || _fastBackwarding)
                        {
                            if (elapsed - timeSpan > TimeSpan.FromSeconds(num))
                            {
                                if (elapsed - timeSpan > TimeSpan.FromSeconds(value))
                                {
                                    num2 = 10;
                                }
                                if (_fastForwarding)
                                {
                                    _player.SeekBy(TimeSpan.FromSeconds(num2 * num));
                                }
                                else
                                {
                                    _player.SeekBy(TimeSpan.FromSeconds(-num2 * num));
                                }
                                timeSpan = elapsed;
                                continue;
                            }
                        }
                        else
                        {
                            num2 = 5;
                            timeSpan = elapsed;
                        }
                        StopTime = _player.StopTime;
                        CurrentVoices = audioPlaybackRuntime.CurrentVoices;
                        MaxVoices = audioPlaybackRuntime.MaxVoices;
                        NoteDensity = (int)_player.NoteDensity;
                        NoteDensityMax = (int)_player.NoteDensityMax;
                        Combo = _player.Combo;
                        Bpm = (int)(_player.CurrentBpm * _player.AppliedPlaybackRate);
                        Measure = _player.CurrentMeasure;
                        goto IL_01ff;
                    }
                    _timer.Reset();
                    _infloopTask = null;
                    onExitEvent = _playbackTaskCompletedSuccessfully ? _onExitEvent : null;
                    _onExitEvent = null;
                }
                break;
            IL_01ff:
                // シークの表示は現曲の状態を読み直すため、監視lockの外で通知します。
                NotifyCurrentTimeChanged();
                Thread.Sleep(40);
            }
            while (_fastForwarding || _fastBackwarding)
            {
                Thread.Sleep(1);
            }
            if (onExitEvent != null)
            {
                if (exitEventDispatcher == null)
                {
                    onExitEvent(this, null);
                }
                else
                {
                    exitEventDispatcher(onExitEvent, this);
                }
            }
        };
    }

    public void ChangePlayside()
    {
    }

    /// <summary>既存の同期player契約です。UI経路はCloseAsyncで停止終端を待ち、同期入口はworkerでのみ使います。</summary>
    public void CloseProcess()
    {
        CloseAsync().GetAwaiter().GetResult();
    }

    /// <summary>先読みと旧曲の停止を待ち、表示通知の成否によらずplayerとruntimeの解放を試みます。実解放の故障は保持して返します。</summary>
    public async Task CloseAsync()
    {
        await startStopGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Exception failure = null;
            try { await preload.InvalidateAsync().ConfigureAwait(false); }
            catch (Exception exception) { failure = exception; }
            try { await Task.Run(() => CloseProcessCore(null)).ConfigureAwait(false); }
            catch (Exception exception) { failure = failure == null ? exception : new AggregateException(failure, exception); }
            if (failure != null) { ExceptionDispatchInfo.Capture(failure).Throw(); }
        }
        finally { startStopGate.Release(); }
    }

    /// <summary>現在曲の開始後に一件だけ準備します。曲の途中では候補を差し替えません。</summary>
    async Task INextSongPreloadPlayer.PrepareNextAsync(NextSongPreloadInput input, Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onFailure);
        await startStopGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_sharedObjectLock) { if (_player == null) { return; } }
            BmsPlaybackTimingMode timingMode = playerSettingsGateway.CaptureSnapshot().InternalBmsPlaybackTimingMode;
            Task<PreparedBmsSong> preparation = preload.Request(input.WithTimingMode(timingMode));
            ObservePreloadFailureAsync(preparation, onFailure).ObserveFault("InternalPlayer.NextSong");
        }
        finally { startStopGate.Release(); }
    }

    private async Task ObservePreloadFailureAsync(Task<PreparedBmsSong> preparation, Action<Exception> onFailure)
    {
        Exception failure;
        try { await preparation.ConfigureAwait(false); return; }
        catch (OperationCanceledException) { return; }
        catch (Exception exception) when (NextSongPreloadOwner.IsInputFailure(exception)) { return; }
        catch (Exception exception) { failure = exception; }

        await startStopGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 先に実開始や停止が引き取った失敗は、その呼出元だけが報告します。
            if (!preload.Owns(preparation)) { return; }
            try { await preload.InvalidateAsync().ConfigureAwait(false); }
            catch (Exception exception) when (ReferenceEquals(exception, failure)) { }
            try { await Task.Run(() => CloseProcessCore(null)).ConfigureAwait(false); }
            catch (Exception cleanupFailure) { failure = new AggregateException(failure, cleanupFailure); }
        }
        finally { startStopGate.Release(); }

        Task.FromException(failure).ObserveFault("InternalPlayer.NextSong");
        // 通知は開始停止gateの外です。呼出元は捕捉した曲の状態だけを更新します。
        onFailure(failure);
    }

    private void CloseProcessCore(BMSAutoPlayer expectedPlayer)
    {
        BMSAutoPlayer releasedPlayer;
        Exception cleanupFailure = null;
        lock (_sharedObjectLock)
        {
            if (expectedPlayer != null && !ReferenceEquals(_player, expectedPlayer))
            {
                return;
            }

            releasedPlayer = _player;
            _player = null;
            _playbackTaskCompletedSuccessfully = false;
            _fastForwarding = false;
            _fastBackwarding = false;
            try
            {
                Duration = TimeSpan.MinValue;
                NotifyCurrentTimeChanged();
                StopTime = releasedPlayer?.StopTime ?? TimeSpan.Zero;
                CurrentVoices = 0;
                audioPlaybackRuntime.ClearMaxVoices();
                MaxVoices = audioPlaybackRuntime.MaxVoices;
                NoteDensity = (int)(releasedPlayer?.NoteDensity ?? 0.0);
                NoteDensityMax = (int)(releasedPlayer?.NoteDensityMax ?? 0.0);
                UpdateDisplayedBpm(releasedPlayer, resetToInitialBpm: true);
                Total = releasedPlayer?.Chart.Total ?? 0.0;
                Combo = releasedPlayer?.Combo ?? 0;
                Notes = releasedPlayer?.Chart.TotalNoteCount ?? 0;
                Measure = releasedPlayer?.CurrentMeasure ?? 0;
                LastMeasure = releasedPlayer?.Chart.LastMeasure ?? 0;
            }
            catch (Exception failure)
            {
                // 通知は各setterで隔離済みです。実runtime・状態取得の失敗でも必要な解放を放棄しません。
                cleanupFailure = failure;
            }
        }
        // 停止合流は表示monitor外で行い、再生終了側の状態確認を妨げません。
        try { releasedPlayer?.Dispose(); }
        catch (Exception failure)
        {
            cleanupFailure = cleanupFailure == null ? failure : new AggregateException(cleanupFailure, failure);
        }
        try { audioPlaybackRuntime.Free(); }
        catch (Exception failure)
        {
            cleanupFailure = cleanupFailure == null ? failure : new AggregateException(cleanupFailure, failure);
        }
        if (cleanupFailure != null) { ExceptionDispatchInfo.Capture(cleanupFailure).Throw(); }
    }

    public void DecreaseHighSpeed()
    {
    }

    public void FastBackwardPlayingBMSfileEnd()
    {
        lock (_sharedObjectLock)
        {
            _fastForwarding = false;
            _fastBackwarding = false;
        }
    }

    public void FastBackwardPlayingBMSfileStart()
    {
        lock (_sharedObjectLock)
        {
            _fastForwarding = false;
            _fastBackwarding = true;
            if (_player != null)
            {
                _player.SeekBy(TimeSpan.FromSeconds(-1.0));
            }
        }
    }

    public void FastForwardPlayingBMSfileEnd()
    {
        lock (_sharedObjectLock)
        {
            _fastForwarding = false;
            _fastBackwarding = false;
        }
    }

    public void FastForwardPlayingBMSfileStart()
    {
        lock (_sharedObjectLock)
        {
            _fastBackwarding = false;
            _fastForwarding = true;
            if (_player != null)
            {
                _player.SeekBy(TimeSpan.FromSeconds(1.0));
            }
        }
    }

    public void IncreaseHighSpeed()
    {
    }

    public void PausePlayingBMSfileToggle()
    {
        lock (_sharedObjectLock)
        {
            _player?.Pause();
        }
    }

    /// <summary>既存APIは準備だけでなく演奏と後片付けの終端まで待ちます。</summary>
    public Task PlayStart(string bmsFilePath, Action<object, EventArgs> onExitEventHandler = null) =>
        BeginStart(bmsFilePath, onExitEventHandler, allowPreload: true).Completion;

    /// <summary>準備・開始の成功と、演奏の終了を独立して観測できる開始操作です。</summary>
    PlaybackStartOperation INextSongPreloadPlayer.BeginStart(string path, Action<object, EventArgs> onExit, bool allowPreload,
        Action<Exception> onPlaybackFailure, Func<PlaybackPanelAudioSnapshot> capturePanelAudio)
        => BeginStart(path, onExit, allowPreload, onPlaybackFailure, capturePanelAudio);

    /// <summary>同じ対象の先読みTaskを一回採用し、開始成功と演奏終端を別々に返します。</summary>
    /// <param name="onPlaybackFailure">Ready成功後の停止をこの開始が所有した場合だけ、通常取消以外の終端故障を通知します。</param>
    /// <param name="capturePanelAudio">指定時は準備中にも更新されるパネル値を取得します。通知や画面の待機を伴わない捕捉境界です。</param>
    internal PlaybackStartOperation BeginStart(string path, Action<object, EventArgs> onExit, bool allowPreload,
        Action<Exception> onPlaybackFailure = null, Func<PlaybackPanelAudioSnapshot> capturePanelAudio = null)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = ready.Task.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        Task completion = StartCoreAsync(path, onExit, allowPreload, ready, onPlaybackFailure, capturePanelAudio);
        return new PlaybackStartOperation(ready.Task, completion, audioPlaybackRuntime as IPlaybackNativeObservation);
    }

    private async Task StartCoreAsync(string bmsFilePath, Action<object, EventArgs> onExitEventHandler,
        bool allowPreload, TaskCompletionSource ready, Action<Exception> onPlaybackFailure,
        Func<PlaybackPanelAudioSnapshot> capturePanelAudio)
    {
        BMSAutoPlayer bMSAutoPlayer = null;
        Task playbackTask = null;
        await startStopGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Interlocked.Exchange(ref propertyNotificationFailureReported, 0);
            if (!LongPathFileSystem.FileExists(bmsFilePath))
            {
                throw new FileNotFoundException(BeMusicSeeker.Properties.Resources.Error_BmsFileNotFound, bmsFilePath);
            }
            // 停止を先に要求し、同じ対象の復号が終わるまでは旧sessionを維持します。
            BMSAutoPlayer previousPlayer;
            lock (_sharedObjectLock)
            {
                previousPlayer = _player;
                _player = null;
                _onExitEvent = null;
                _playbackTaskCompletedSuccessfully = false;
                _fastForwarding = false;
                _fastBackwarding = false;
            }
            // 旧曲を外した時点で曲長を無効にします。旧曲の停止合流や先読みの取得を待ちません。
            Duration = TimeSpan.MinValue;
            await Task.Run(() => previousPlayer?.DisposeBeforeNextSong()).ConfigureAwait(false);
            PlayerSettingsSnapshot settings = playerSettingsGateway.CaptureSnapshot();
            BmsPlaybackTimingMode timingMode = settings.InternalBmsPlaybackTimingMode;
            PreparedBmsSong prepared = await preload.TakeAsync(
                allowPreload ? NextSongPreloadInput.Capture(bmsFilePath, timingMode) : null).ConfigureAwait(false);
            await Task.Run(() =>
            {
                MusicDuration = TimeSpan.MinValue;
                BmsDuration = TimeSpan.MinValue;
                NotifyCurrentTimeChanged();
                _ = audioPlaybackRuntime.Initialize(settings);
                lock (masterVolumeGate)
                {
                    if (capturePanelAudio?.Invoke() is { } panelAudio && panelAudio.MasterVolume != settings.PlayerVolume)
                    {
                        audioPlaybackRuntime.SetVolume(panelAudio.MasterVolume);
                    }
                }
                if (prepared == null)
                {
                    bMSAutoPlayer = autoPlayerFactory != null
                        ? autoPlayerFactory(bmsFilePath)
                        : new BMSAutoPlayer(PlaybackChart.Load(bmsFilePath, timingMode));
                    bMSAutoPlayer.LoadResources();
                }
                else
                {
                    bMSAutoPlayer = new BMSAutoPlayer(prepared.Chart);
                    bMSAutoPlayer.AdoptPreparedSong(prepared);
                }
            }).ConfigureAwait(false);
            // 出力初期化と復号は完了済みです。出力・表示lockを保持せず実pullの一回観測を待ちます。
            await audioPlaybackRuntime.WaitForOutputReadyAsync().WaitAsync(outputReadyTimeout).ConfigureAwait(false);
            await Task.Run(() =>
            {
                lock (_sharedObjectLock)
                {
                    // まだ予約区間がないため、この時点の調整はBMS側の開始値だけを変更します。
                    PlaybackPanelAudioSnapshot panelAudio = capturePanelAudio?.Invoke();
                    bMSAutoPlayer.SetBusVolumes(panelAudio?.KeyVolume ?? settings.KeyVolume, panelAudio?.BgmVolume ?? settings.BgmVolume);
                    if (panelAudio != null)
                    {
                        bMSAutoPlayer.SetPlaybackTuning(panelAudio.Speed, panelAudio.Pitch, panelAudio.LinkSpeedAndPitch);
                    }
                    _player = bMSAutoPlayer;
                    Duration = bMSAutoPlayer.Duration;
                    CurrentTime = TimeSpan.Zero;
                    MusicDuration = bMSAutoPlayer.MusicDuration;
                    BmsDuration = bMSAutoPlayer.BmsDuration;
                    StopTime = bMSAutoPlayer.StopTime;
                    CurrentVoices = 0;
                    audioPlaybackRuntime.ClearMaxVoices();
                    MaxVoices = audioPlaybackRuntime.MaxVoices;
                    NoteDensity = (int)bMSAutoPlayer.NoteDensity;
                    NoteDensityMax = (int)bMSAutoPlayer.NoteDensityMax;
                    UpdateDisplayedBpm(bMSAutoPlayer);
                    Total = bMSAutoPlayer.Chart.Total;
                    Combo = bMSAutoPlayer.Combo;
                    Notes = bMSAutoPlayer.Chart.TotalNoteCount;
                    Measure = bMSAutoPlayer.CurrentMeasure;
                    LastMeasure = bMSAutoPlayer.Chart.LastMeasure;
                    if (Duration == TimeSpan.Zero)
                    {
                        throw new InvalidDataException("Zero duration BMS file: " + bmsFilePath);
                    }
                    _onExitEvent = onExitEventHandler;
                }
                playbackTask = bMSAutoPlayer.Start();
                if (playbackTask.IsFaulted || playbackTask.IsCanceled)
                {
                    playbackTask.GetAwaiter().GetResult();
                }
                lock (_sharedObjectLock)
                {
                    if (_infloopTask == null)
                    {
                        _infloopTask = Task.Run(_playbackThreadAction);
                        _infloopTask.ObserveFault("PlayStart");
                    }
                }
            }).ConfigureAwait(false);
            ready.TrySetResult();
        }
        catch (Exception failure)
        {
            // 旧曲の解放・準備は順に待ちます。途中で失敗しても残った先読みを終えてからFreeします。
            try { await preload.InvalidateAsync().ConfigureAwait(false); }
            catch (Exception preparationFailure) { failure = new AggregateException(failure, preparationFailure); }
            try
            {
                await Task.Run(() => CleanupFailedStart(bMSAutoPlayer, failure, closeCurrentPlayer: true)).ConfigureAwait(false);
            }
            catch (Exception cleanupFailure) { failure = cleanupFailure; }
            ready.TrySetException(failure);
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
        finally { startStopGate.Release(); }
        try
        {
            await playbackTask.ConfigureAwait(false);
            lock (_sharedObjectLock)
            {
                if (ReferenceEquals(_player, bMSAutoPlayer))
                {
                    _playbackTaskCompletedSuccessfully = true;
                }
            }
        }
        catch (Exception failure)
        {
            bool ownsFailure;
            await startStopGate.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (_sharedObjectLock) { ownsFailure = ReferenceEquals(_player, bMSAutoPlayer); }
                if (ownsFailure)
                {
                    // 演奏が故障しても、同じsessionで先読み中の入力・decoder終端より先にFreeしません。
                    try { await preload.InvalidateAsync().ConfigureAwait(false); }
                    catch (Exception preparationFailure) { failure = new AggregateException(failure, preparationFailure); }
                    try { await Task.Run(() => CleanupFailedStart(bMSAutoPlayer, failure)).ConfigureAwait(false); }
                    catch (Exception cleanupFailure) { failure = cleanupFailure; }
                }
                // 外されたplayerのDispose故障は、Close・背景監視・切替の所有者だけが報告します。
            }
            finally { startStopGate.Release(); }
            if (ownsFailure && onPlaybackFailure != null && !IsOnlyCancellation(failure))
            {
                try { onPlaybackFailure(failure); }
                catch (Exception notificationFailure)
                {
                    Task.FromException(notificationFailure).ObserveFault("InternalPlayer.PlaybackFailureNotification");
                }
            }
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }

    private static bool IsOnlyCancellation(Exception failure) => failure is OperationCanceledException
        || (failure is AggregateException aggregate && aggregate.InnerExceptions.Count > 0
            && aggregate.InnerExceptions.All(IsOnlyCancellation));

    private void CleanupFailedStart(
        BMSAutoPlayer failedPlayer,
        Exception startupFailure,
        bool closeCurrentPlayer = false)
    {
        Exception cleanupFailure = null;
        bool disposeUnpublished;
        lock (_sharedObjectLock)
        {
            disposeUnpublished = closeCurrentPlayer && failedPlayer != null && !ReferenceEquals(_player, failedPlayer);
        }
        if (disposeUnpublished)
        {
            try { failedPlayer.Dispose(); }
            catch (Exception exception) { cleanupFailure = exception; }
        }

        try
        {
            CloseProcessCore(closeCurrentPlayer ? null : failedPlayer);
        }
        catch (Exception exception)
        {
            cleanupFailure = cleanupFailure == null
                ? exception
                : new AggregateException(cleanupFailure, exception);
        }
        if (cleanupFailure != null)
        {
            throw new AggregateException(
                "Internal player startup failed and its cleanup could not be completed.",
                startupFailure,
                cleanupFailure);
        }
    }

    public void RestartPlayingBMSfile()
    {
        lock (_sharedObjectLock)
        {
            if (_player != null)
            {
                _player.CurrentTime = TimeSpan.Zero;
            }
        }
    }

    public void ShowEffect()
    {
    }

    public void ShowInfo()
    {
    }

    /// <summary>保存済み設定を変更せず、現在再生の音量だけを即時更新します。</summary>
    public void VolumeChanged(int volume)
    {
        lock (masterVolumeGate) { audioPlaybackRuntime.SetVolume(volume); }
    }

    /// <summary>現在曲のキー音とBGMの音量を同時に更新します。準備中の曲は開始時にパネル値を取得します。</summary>
    internal void SetBusVolumes(int keyVolume, int bgmVolume)
    {
        BMSAutoPlayer player;
        lock (_sharedObjectLock) { player = _player; }
        try { player?.SetBusVolumes(keyVolume, bgmVolume); }
        catch (Exception failure) { LogPlaybackDiagnostic(failure, "bus volumes"); }
    }

    /// <summary>現在曲の速度・音程・連動を同時に更新します。準備中の曲は開始時にパネル値を取得します。</summary>
    internal void SetPlaybackTuning(double speed, double pitch, bool linkSpeedAndPitch = false)
    {
        BMSAutoPlayer player;
        lock (_sharedObjectLock) { player = _player; }
        if (player == null)
        {
            return;
        }

        try
        {
            player.SetPlaybackTuning(speed, pitch, linkSpeedAndPitch);
            lock (_sharedObjectLock)
            {
                if (ReferenceEquals(_player, player))
                {
                    UpdateDisplayedBpm(player);
                }
            }
        }
        catch (Exception failure) { LogPlaybackDiagnostic(failure, "playback tuning"); }
    }

    private void UpdateDisplayedBpm(BMSAutoPlayer player, bool resetToInitialBpm = false)
    {
        double rate = player?.AppliedPlaybackRate ?? 1d;
        double bpm = (resetToInitialBpm ? player?.Chart.DisplayBpm : player?.CurrentBpm) ?? 0d;
        Bpm = (int)(bpm * rate);
        MinBpm = (int)((player?.Chart.DisplayMinBpm ?? 0d) * rate);
        MaxBpm = (int)((player?.Chart.DisplayMaxBpm ?? 0d) * rate);
    }
}
