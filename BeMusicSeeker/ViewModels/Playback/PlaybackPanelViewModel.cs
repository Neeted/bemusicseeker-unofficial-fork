using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using Livet;
using Livet.Commands;
using Ribbit.BMS;
using Ribbit.Logging;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// Owns the playback adapter and telemetry exposed by the playback panel.
/// </summary>
public sealed partial class PlaybackPanelViewModel : ViewModel,
    IChartMutationPlaybackPort,
    ISelectedChartAudioConversionPlaybackPort,
    ISettingsDialogPlaybackRuntimePort
{
    private readonly IPlaybackUiDispatcher uiDispatcher;

    private readonly IPlaybackChartQueue playbackQueue;

    private readonly IPlaybackSettingsStore playbackSettings;

    private readonly IPlaybackDialogService playbackDialogs;
    private readonly IExternalProgramLaunchGateway externalProgramLaunchGateway;
    private readonly Action<Exception> reportSettingsSaveFailure;

    private readonly Action<Exception> warnInvalidChart;

    private readonly ChartFileOperationSynchronizer chartFileOperations;

    private readonly object sessionGate = new();

    private readonly SemaphoreSlim playerOperationGate = new(1, 1);

    private readonly SemaphoreSlim playerReplacementGate = new(1, 1);

    // 曲開始・変更前停止と必要な準備の合流を順序付けます。演奏全体や背景の先読み実行中は保持しません。
    private readonly SemaphoreSlim playbackInputGate = new(1, 1);

    private volatile IBMSPlayer bmsPlayer;
    private volatile PlaybackPanelAudioSnapshot panelAudio;

    private long playbackGeneration;
    /// <summary>シークのドラッグを受け付けている間だけ true。<see cref="sessionGate"/> で保護します。</summary>
    private bool seekDragActive;
    /// <summary>シークのドラッグの開始で一時停止した再生世代。終了時の再開の予約で、<see cref="sessionGate"/> で保護します。</summary>
    private long? seekDragPausedGeneration;

    // 明示停止の前後だけを区別します。通常選曲の世代更新では受理済み入力を失効させません。
    private long playbackStopEpoch;

    private volatile bool shutdownStarted;

    private ChartFile nowPlayingBmsFile;

    private ChartFile displayedBmsPlayerFile;

    private object nowPlayingLocator;

    private BMSLibrary library;

    private IExternalPlayerWindowHost windowHost;

    private TimeSpan currentlyPlayingDuration;

    private BMSPlaybackPracticeState practiceState = BMSPlaybackPracticeState.Empty;

    private TimeSpan currentlyPlayingStopTime;

    private TimeSpan currentlyPlayingBmsDuration;

    private TimeSpan currentlyPlayingMusicDuration;

    private int currentlyPlayingCurrentVoices;

    private int currentlyPlayingMaxVoices;

    private int currentlyPlayingNoteDensity;

    private int currentlyPlayingNoteDensityMax;

    private int currentlyPlayingBpm;

    private int currentlyPlayingMinBpm;

    private int currentlyPlayingMaxBpm;

    private double currentlyPlayingTotal;

    private int currentlyPlayingCombo;

    private int currentlyPlayingNotes;

    private int currentlyPlayingMeasure;

    private int currentlyPlayingLastMeasure;

    private string bmsPlayerHeaderTitle = string.Empty;

    private string bmsPlayerHeaderSubtitle = string.Empty;

    private string bmsPlayerHeaderArtist = string.Empty;

    private ViewModelCommand nextCommand;
    private ViewModelCommand previousCommand;
    private ViewModelCommand restartCommand;
    private ViewModelCommand startCommand;
    private ViewModelCommand stopCommand;
    private ViewModelCommand fastForwardStartCommand;
    private ViewModelCommand fastForwardEndCommand;
    private ViewModelCommand fastBackwardStartCommand;
    private ViewModelCommand fastBackwardEndCommand;
    private ViewModelCommand showInfoCommand;
    private ViewModelCommand showEffectCommand;
    private ViewModelCommand changePlaysideCommand;
    private ViewModelCommand increaseHighSpeedCommand;
    private ViewModelCommand decreaseHighSpeedCommand;
    private ViewModelCommand setLoopStartCommand;
    private ViewModelCommand setLoopEndCommand;
    private ViewModelCommand seekPreviousMeasureCommand;
    private ViewModelCommand seekNextMeasureCommand;

    private sealed class PlaybackStartObservation
    {
        internal PlaybackStartObservation(
            long generation,
            IBMSPlayer player,
            ChartFile file,
            Action<object, EventArgs, long, IBMSPlayer, ChartFile> onExit)
        {
            Generation = generation;
            Player = player;
            File = file;
            OnExit = onExit;
        }

        internal long Generation { get; }

        internal IBMSPlayer Player { get; }

        internal ChartFile File { get; }

        internal Action<object, EventArgs, long, IBMSPlayer, ChartFile> OnExit { get; }

        internal bool StartCompleted { get; set; }

        internal bool StartSucceeded { get; set; }

        internal bool ExitRequested { get; set; }

        internal object ExitSender { get; set; }

        internal EventArgs ExitArgs { get; set; }

        internal bool ExitClaimed { get; set; }
    }

    /// <summary>一時試聴で、開始境界の後に一時素材を回収するまで保持する製品既定の時間です。</summary>
    internal static readonly TimeSpan DefaultTemporaryPreviewHold = TimeSpan.FromSeconds(2);

    /// <summary>一時試聴で、開始境界の後に一時素材を回収するまで待つこのインスタンスの時間です。</summary>
    internal TimeSpan TemporaryPreviewHold { get; }

    /// <summary>再生操作・候補設定・通知を接続します。音量の項目保存失敗は再生失敗と分けて通知します。</summary>
    /// <param name="temporaryPreviewHold">
    /// 一時試聴の保持時間です。製品は省略して <see cref="DefaultTemporaryPreviewHold"/> を使います。保持の長さを検査しない経路で、既定の実時間を待たずに確認するためのものです。
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="temporaryPreviewHold"/> が負、または <see cref="int.MaxValue"/> ミリ秒を超えます。</exception>
    internal PlaybackPanelViewModel(
        IBMSPlayer player,
        IPlaybackUiDispatcher uiDispatcher,
        IPlaybackChartQueue playbackQueue,
        IPlaybackSettingsStore playbackSettings,
        IPlaybackDialogService playbackDialogs,
        Action<Exception> warnInvalidChart,
        ChartFileOperationSynchronizer chartFileOperations,
        Action<Exception> reportSettingsSaveFailure = null,
        TimeSpan? temporaryPreviewHold = null,
        IExternalProgramLaunchGateway externalProgramLaunchGateway = null)
    {
        TemporaryPreviewHold = temporaryPreviewHold ?? DefaultTemporaryPreviewHold;
        if (TemporaryPreviewHold < TimeSpan.Zero || TemporaryPreviewHold.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(temporaryPreviewHold));
        }
        this.uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        this.playbackQueue = playbackQueue ?? throw new ArgumentNullException(nameof(playbackQueue));
        this.playbackSettings = playbackSettings ?? throw new ArgumentNullException(nameof(playbackSettings));
        this.playbackDialogs = playbackDialogs ?? throw new ArgumentNullException(nameof(playbackDialogs));
        this.externalProgramLaunchGateway = externalProgramLaunchGateway ?? ExternalProgramLaunchGatewayPolicy.Current;
        this.reportSettingsSaveFailure = reportSettingsSaveFailure ?? playbackDialogs.NotifySettingsSaveFailure;
        this.warnInvalidChart = warnInvalidChart ?? throw new ArgumentNullException(nameof(warnInvalidChart));
        this.chartFileOperations = chartFileOperations ?? throw new ArgumentNullException(nameof(chartFileOperations));
        viewerPreferences = playbackSettings.LoadViewerPreferences();
        PropertyChanged += OnAutoPanelPropertyChanged;
        panelAudio = new PlaybackPanelAudioSnapshot(playbackSettings.PlayerVolume, playbackSettings.KeyVolume,
            playbackSettings.BgmVolume, Speed: 1d, Pitch: 0d, LinkSpeedAndPitch: playbackSettings.LinkSpeedAndPitch);
        InitializePlayer(player);
    }

    /// <summary>次曲入力をUIで受け付け、捕捉した停止境界で背景処理へ渡します。</summary>
    public ViewModelCommand NextCommand => nextCommand ??= CreateAcceptedPlaybackCommand(() => AcceptNextPlayback(), "PlaybackPanel.Next");
    /// <summary>前曲入力をUIで受け付け、捕捉した停止境界で背景処理へ渡します。</summary>
    public ViewModelCommand PreviousCommand => previousCommand ??= CreateAcceptedPlaybackCommand(() => AcceptPreviousPlayback(), "PlaybackPanel.Previous");
    public ViewModelCommand RestartCommand => restartCommand ??= CreateBackgroundCommand(RestartPlayingBmsFile, "PlaybackPanel.Restart");
    /// <summary>再生入力の停止境界と面要求をUIで受け付け、背景処理へ渡します。</summary>
    public ViewModelCommand StartCommand => startCommand ??= CreateAcceptedPlaybackCommand(() => AcceptStartPlayback(forceNewPlay: false), "PlaybackPanel.Start");
    /// <summary>UIで現在曲と停止前の未開始入力を失効させ、捕捉した停止処理を背景へ渡します。</summary>
    public ViewModelCommand StopCommand => stopCommand ??= CreateAcceptedPlaybackCommand(AcceptStopButtonPlayback, "PlaybackPanel.Stop");
    public ViewModelCommand FastForwardStartCommand => fastForwardStartCommand ??= CreateBackgroundCommand(FastForwardStart, "PlaybackPanel.FastForwardStart");
    public ViewModelCommand FastForwardEndCommand => fastForwardEndCommand ??= CreateBackgroundCommand(FastForwardEnd, "PlaybackPanel.FastForwardEnd");
    public ViewModelCommand FastBackwardStartCommand => fastBackwardStartCommand ??= CreateBackgroundCommand(FastBackwardStart, "PlaybackPanel.FastBackwardStart");
    public ViewModelCommand FastBackwardEndCommand => fastBackwardEndCommand ??= CreateBackgroundCommand(FastBackwardEnd, "PlaybackPanel.FastBackwardEnd");
    public ViewModelCommand ShowInfoCommand => showInfoCommand ??= CreateBackgroundCommand(ShowInfo, "PlaybackPanel.ShowInfo");
    public ViewModelCommand ShowEffectCommand => showEffectCommand ??= CreateBackgroundCommand(ShowEffect, "PlaybackPanel.ShowEffect");
    public ViewModelCommand ChangePlaysideCommand => changePlaysideCommand ??= CreateBackgroundCommand(ChangePlayside, "PlaybackPanel.ChangePlayside");
    public ViewModelCommand IncreaseHighSpeedCommand => increaseHighSpeedCommand ??= CreateBackgroundCommand(IncreaseHighSpeed, "PlaybackPanel.IncreaseHighSpeed");
    public ViewModelCommand DecreaseHighSpeedCommand => decreaseHighSpeedCommand ??= CreateBackgroundCommand(DecreaseHighSpeed, "PlaybackPanel.DecreaseHighSpeed");

    /// <summary>現曲の時刻を曲内反復のAに設定します。</summary>
    public ViewModelCommand SetLoopStartCommand =>
        setLoopStartCommand ??= new(() => SetLoopPoint(isStart: true), () => !shutdownStarted);

    /// <summary>現曲の時刻を曲内反復のBに設定します。</summary>
    public ViewModelCommand SetLoopEndCommand =>
        setLoopEndCommand ??= new(() => SetLoopPoint(isStart: false), () => !shutdownStarted);

    /// <summary>一時停止中に手前の小節頭へシークします。</summary>
    public ViewModelCommand SeekPreviousMeasureCommand =>
        seekPreviousMeasureCommand ??= new(() => SeekAdjacentMeasure(forward: false), () => !shutdownStarted);

    /// <summary>一時停止中に先の小節頭へシークします。</summary>
    public ViewModelCommand SeekNextMeasureCommand =>
        seekNextMeasureCommand ??= new(() => SeekAdjacentMeasure(forward: true), () => !shutdownStarted);

    private ViewModelCommand CreateAcceptedPlaybackCommand(Func<Func<Task>> accept, string routeName) =>
        new(() => StartBackgroundPlaybackAction(accept(), routeName).ObserveFault(routeName), () => !shutdownStarted);

    private long CapturePlaybackStopEpoch()
    {
        lock (sessionGate) { return playbackStopEpoch; }
    }

    private Task StartBackgroundPlaybackAction(Func<Task> action, string routeName, PlaybackInputReceipt receipt = null) =>
        shutdownStarted ? Task.CompletedTask : Task.Run(() => ObservePlaybackActionAsync(action, routeName, receipt));

    private async Task ObservePlaybackActionAsync(Func<Task> action, string routeName, PlaybackInputReceipt receipt = null)
    {
        if (shutdownStarted) { return; }
        try
        {
            Task operation = action();
            receipt?.CaptureAction(operation);
            await operation.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            Task.FromException(exception).ObserveFault(routeName);
            NotifyPlaybackFailureSafely(exception);
        }
    }

    private ViewModelCommand CreateBackgroundCommand(Action action, string routeName) =>
        new(() => StartBackgroundPlaybackAction(action, routeName).ObserveFault(routeName), () => !shutdownStarted);

    private Task StartBackgroundPlaybackAction(Action action, string routeName) =>
        StartBackgroundPlaybackAction(() =>
        {
            action();
            return Task.CompletedTask;
        }, routeName);

    private NextPlaybackPlayerRequest nextPlayerRequest;

    /// <summary>同じ保存済み設定から捕捉した方式、生成手段、形式能力を保持します。</summary>
    private sealed record NextPlaybackPlayerRequest(
        PlaybackPlayerKind Kind, Func<IBMSPlayer> CreatePlayer, bool SupportsBmson, bool AllowsTemporaryInstall, ExternalPlaybackProgram Program = null);

    /// <summary>
    /// 一時コピー試聴の開始がLの使用中で拒否されたことを、同じ選曲の終端へ伝えます。
    /// 試聴入力の受付（<see cref="playbackInputGate"/>）の保持中だけ読み書きします。
    /// 初回候補の拒否では自然終了した元曲の再生状態を解除します。明示開始では受付の解放後に警告します。
    /// </summary>
    private TemporaryPlaybackOutcome temporaryPlaybackOutcome;

    private enum TemporaryPlaybackOutcome
    {
        None,
        Busy,
        RequiresInternalPlayer
    }

    /// <summary>
    /// 試聴同士の受理済み開始は順次実行し、推定・変更中の新しい開始は副作用前に拒否します。
    /// 譜面ビューアの登録用コピー中は通常の試聴を許可します。
    /// 明示的な開始（自然終了の次曲・<paramref name="stopIfBusy"/> の経路以外）がLの使用中で拒否された場合だけ、試聴入力の受付を解放した後に警告を一度表示します。
    /// </summary>
    private async Task RunPlaybackSelectionAsync(long acceptedStopEpoch, Func<long, NextPlaybackPlayerRequest, Task> selectAndStart, bool stopIfBusy = false,
        (long Generation, IBMSPlayer Player, ChartFile File)? naturalExit = null)
    {
        bool explicitStart = !naturalExit.HasValue && !stopIfBusy;
        // 変更中の入力を予約して後から再生しません。受付済みの開始は変更側の停止が待ちます。
        lock (sessionGate)
        {
            if (shutdownStarted || acceptedStopEpoch != playbackStopEpoch) { return; }
        }
        if (!naturalExit.HasValue && chartFileOperations.BlocksOrdinaryPlayback)
        {
            if (stopIfBusy) { await CaptureStopPlayback(closeProcess: true, invalidateInputs: false)().ConfigureAwait(false); }
            else { await NotifyLibraryOperationBusyAsync().ConfigureAwait(false); }
            return;
        }
        bool rejectedBusy = false;
        TemporaryPlaybackOutcome temporaryOutcome;
        await playbackInputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            rejectedBusy = await RunAdmittedPlaybackSelectionAsync(acceptedStopEpoch, selectAndStart, stopIfBusy, naturalExit).ConfigureAwait(false);
        }
        finally
        {
            temporaryOutcome = temporaryPlaybackOutcome;
            temporaryPlaybackOutcome = TemporaryPlaybackOutcome.None;
            playbackInputGate.Release();
        }
        if ((rejectedBusy || temporaryOutcome == TemporaryPlaybackOutcome.Busy) && explicitStart)
        {
            await NotifyLibraryOperationBusyAsync().ConfigureAwait(false);
        }
        if (temporaryOutcome == TemporaryPlaybackOutcome.RequiresInternalPlayer && !shutdownStarted)
        {
            try { await playbackDialogs.NotifyTemporaryPlaybackRequiresInternalPlayerAsync().ConfigureAwait(false); }
            catch (Exception failure)
            {
                Task.FromException(failure).ObserveFault("PlaybackPanel.TemporaryPlaybackRequiresInternalPlayerNotification");
            }
        }
    }

    /// <summary>試聴入力の受付の保持中に選曲・開始を実行し、明示開始がLの使用中で拒否された場合はtrueを返します。</summary>
    private async Task<bool> RunAdmittedPlaybackSelectionAsync(long acceptedStopEpoch, Func<long, NextPlaybackPlayerRequest, Task> selectAndStart, bool stopIfBusy,
        (long Generation, IBMSPlayer Player, ChartFile File)? naturalExit)
    {
        long previousGeneration;
        NextPlaybackPlayerRequest request;
        lock (sessionGate)
        {
            if (shutdownStarted || acceptedStopEpoch != playbackStopEpoch) { return false; }
            previousGeneration = playbackGeneration;
            request = nextPlayerRequest;
        }
        if (naturalExit is { } acceptedExit)
        {
            lock (sessionGate)
            {
                if (acceptedExit.Generation != playbackGeneration
                    || !ReferenceEquals(acceptedExit.Player, bmsPlayer)
                    || !ReferenceEquals(acceptedExit.File, NowPlayingChart)) { return false; }
            }
        }
        if (chartFileOperations.BlocksOrdinaryPlayback)
        {
            if (naturalExit is { } busyExit)
            {
                await TryStopPlaybackForGeneration(busyExit.Generation, busyExit.File).ConfigureAwait(false);
                return false;
            }
            if (stopIfBusy)
            {
                await CaptureStopPlayback(closeProcess: true, invalidateInputs: false)().ConfigureAwait(false);
                return false;
            }
            return true;
        }
        await selectAndStart(previousGeneration, request).ConfigureAwait(false);
        bool generationChanged;
        lock (sessionGate) { generationChanged = previousGeneration != playbackGeneration; }
        if (temporaryPlaybackOutcome == TemporaryPlaybackOutcome.Busy)
        {
            // 入力不良で世代が進んだ候補は選曲側が処理します。初回候補の拒否だけ、自然終了の元曲をここで停止します。
            if (!generationChanged && naturalExit is { } temporaryBusyExit)
            {
                await TryStopPlaybackForGeneration(temporaryBusyExit.Generation, temporaryBusyExit.File).ConfigureAwait(false);
            }
            return false;
        }
        if (generationChanged)
        {
            await PrepareNextSongAsync().ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>
    /// 明示的な試聴開始がLの使用中で拒否されたことを一度だけ警告します。終了開始後とL受付の閉鎖後は警告しません。
    /// 表示の失敗は診断へ残し、試聴の失敗通知へ置き換えません。
    /// </summary>
    private async Task NotifyLibraryOperationBusyAsync()
    {
        if (shutdownStarted || chartFileOperations.IsAdmissionClosed) { return; }
        try { await playbackDialogs.NotifyLibraryOperationBusyAsync().ConfigureAwait(false); }
        catch (Exception exception) { Task.FromException(exception).ObserveFault("PlaybackPanel.LibraryOperationBusyNotice"); }
    }

    /// <summary>
    /// 終了処理が UI を待機可能にする前に、再生操作の受付と古い終了 callback を失効させる。
    /// 通常の停止では呼ばず、この owner の受付は再開しない。
    /// </summary>
    internal void BeginShutdown()
    {
        if (shutdownStarted)
        {
            return;
        }
        // sessionGate は通常の player control 中にも保持されるため、UI の終了受付では待たない。
        // observation の current 判定もこの flag を見るので、generation の更新は不要。
        bool hadAcceptedViewerSession = HasAcceptedViewerSession;
        shutdownStarted = true;
        CloseAutoOpenedPanelForShutdown();
        CaptureViewerPreparation()?.Cancel();
        PublishViewerPlayback(null, hadAcceptedViewerSession);
        CompleteVolumeAdjustment();
        RaisePropertyChanged(nameof(CanToggleLoop));
        ViewModelCommand[] commands = [nextCommand, previousCommand, restartCommand, startCommand,
            stopCommand, fastForwardStartCommand, fastForwardEndCommand, fastBackwardStartCommand,
            fastBackwardEndCommand, showInfoCommand, showEffectCommand, changePlaysideCommand,
            increaseHighSpeedCommand, decreaseHighSpeedCommand, setLoopStartCommand, setLoopEndCommand,
            seekPreviousMeasureCommand, seekNextMeasureCommand];
        foreach (ViewModelCommand command in commands)
        {
            command?.RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// 受付を閉じた後、先行する曲開始・停止へ合流し、現在曲・先読み・譜面準備を解放します。workerから呼びます。
    /// </summary>
    internal async Task CloseForShutdown()
    {
        await playbackInputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await CloseProcessCore(forShutdown: true).ConfigureAwait(false);
        }
        finally
        {
            playbackInputGate.Release();
            if (CaptureViewerPreparation() is { } preparation)
            {
                await preparation.Work.ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 一時導入試聴が参照するライブラリを接続します。再構築時の交換は、旧・新ライブラリに共通する
    /// 生存中の論理受付権限の下で行い、再生セッションやプレイヤーの交換は行いません。
    /// </summary>
    /// <param name="library">接続する非nullのライブラリ。</param>
    /// <param name="capability">受理済み再構築の共通受付権限。初回または同じライブラリの接続では省略できます。</param>
    internal void AttachLibrary(BMSLibrary library, LibraryFileMutationCapability capability = null)
    {
        if (library == null)
        {
            throw new ArgumentNullException(nameof(library));
        }
        capability?.Validate(library.OperationAdmission);
        if (this.library != null && !ReferenceEquals(this.library, library))
        {
            if (capability == null)
            {
                throw new InvalidOperationException("Playback library is already attached.");
            }
            capability.Validate(this.library.OperationAdmission);
        }
        this.library = library;
    }

    Task IChartMutationPlaybackPort.StopPlaybackForMutationAsync() => StopPlaybackForMutationAsync();

    Task ISelectedChartAudioConversionPlaybackPort.StopPlayback()
    {
        return StopPlayback(closeProcess: true);
    }

    internal event EventHandler PlaybackStarting;

    internal event EventHandler PlaybackStarted;

    internal void HandleTableSelection(object row)
    {
        if (NowPlayingChart == null && GridRowResolver.TryGetPlaybackChart(row, out ChartFile bmsFile))
        {
            SetBmsPlayerHeader(bmsFile);
        }
    }

    /// <summary>次回要求または現在playerの形式能力で明示行を検査して要求を投入し、入力時に停止・一時停止なら受付後に面選択を一度投稿します。競合・形式拒否では投稿しません。</summary>
    /// <returns>既存のbackground再生要求の実終端。UIへの面要求の配送完了は待ちません。</returns>
    /// <param name="receipt">当該入力だけの受取先。通常入力では省略し、再生・通知・停止の所有は変えません。</param>
    internal Task HandleTableRowActivation(int rowIndex, object row, Action requestPlayerSurface = null, PlaybackInputReceipt receipt = null)
    {
        Func<Task> action = AcceptTableRowActivation(rowIndex, row, requestPlayerSurface, receipt, out bool rejectedBusy);
        if (action != null) { return StartBackgroundPlaybackAction(action, "PlaybackPanel.ActivateRow", receipt); }
        // 使用中による拒否も開始receiptを作らず、警告だけを背景で一度表示します。
        return rejectedBusy ? StartBackgroundPlaybackAction(NotifyLibraryOperationBusyAsync, "PlaybackPanel.ActivateRowBusy") : Task.CompletedTask;
    }

    /// <summary>UI入力時に行と停止境界を受け付け、一回実行する短命な開始処理を返します。workerで再受付しません。</summary>
    /// <returns>受理した開始処理。入力を拒否した場合はnullで、業務Taskと開始receiptを作りません。</returns>
#nullable enable annotations
    internal Func<Task>? AcceptTableRowActivation(int rowIndex, object row, Action requestPlayerSurface = null, PlaybackInputReceipt receipt = null)
        => AcceptTableRowActivation(rowIndex, row, requestPlayerSurface, receipt, out _);

    /// <summary>行の起動を受け付け、Lの使用中による拒否を他の拒否と区別して返します。</summary>
    /// <param name="rejectedBusy">有効な行の起動をLの使用中で拒否した場合true。終了開始後・受付閉鎖・無効な行ではfalseです。</param>
    private Func<Task>? AcceptTableRowActivation(int rowIndex, object row, Action requestPlayerSurface, PlaybackInputReceipt receipt, out bool rejectedBusy)
    {
        rejectedBusy = false;
        long acceptedStopEpoch = CapturePlaybackStopEpoch();
        if (shutdownStarted || rowIndex < 0
            || rowIndex >= playbackQueue.Count
            || !GridRowResolver.TryGetPlaybackChart(row, out ChartFile bmsFile)
            || (bmsFile.Kind == ChartFileKind.Bmson && !SupportsBmsonForNextPlayback() && !NeedsTemporaryInstall(bmsFile)))
        {
            return null;
        }
        if (chartFileOperations.BlocksOrdinaryPlayback)
        {
            rejectedBusy = !chartFileOperations.IsAdmissionClosed;
            return null;
        }
        Action acceptedSurfaceRequest = IsStoppedOrPaused ? requestPlayerSurface : null;
        return () => ExecuteTableRowActivationCore(acceptedStopEpoch, rowIndex, row, acceptedSurfaceRequest, receipt);
    }

#nullable restore annotations

    /// <summary>直接の行起動も停止境界を捕捉し、受理済みの面要求と同一行の再検査を維持して実行します。</summary>
    internal Task ExecuteTableRowActivation(int rowIndex, object expectedRow, Action acceptedSurfaceRequest = null, PlaybackInputReceipt receipt = null) =>
        ExecuteTableRowActivationCore(CapturePlaybackStopEpoch(), rowIndex, expectedRow, acceptedSurfaceRequest, receipt);

    private Task ExecuteTableRowActivationCore(long acceptedStopEpoch, int rowIndex, object expectedRow, Action acceptedSurfaceRequest, PlaybackInputReceipt receipt) =>
        RunPlaybackSelectionAsync(acceptedStopEpoch, async (generation, request) =>
        {
            if (rowIndex < 0 || rowIndex >= playbackQueue.Count)
            {
                return;
            }

            object currentRow;
            try
            {
                currentRow = playbackQueue.GetRow(rowIndex);
            }
            catch
            {
                return;
            }
            if (!ReferenceEquals(currentRow, expectedRow))
            {
                return;
            }

            await StartAtIndex(rowIndex, currentRow, useInitialRow: true, generation, request, acceptedSurfaceRequest, receipt: receipt, acceptedStopEpoch: acceptedStopEpoch).ConfigureAwait(false);
        });

    /// <summary>
    /// 準備または再生中の現在譜面です。譜面情報を変更せず、再生状態の対象として保持します。
    /// </summary>
#nullable enable annotations
    internal ChartFile? NowPlayingChart
    {
        get => nowPlayingBmsFile;
        private set
        {
            if (value == null) { nowPlayingLocator = null; }
            if (ReferenceEquals(nowPlayingBmsFile, value))
            {
                return;
            }

            bool hasChartChanged = (nowPlayingBmsFile == null) != (value == null);
            nowPlayingBmsFile = value;
            PlaybackStatusChanged?.Invoke();
            RaisePropertyChanged(nameof(NowPlayingChart));
            RaisePropertyChanged(nameof(HasNowPlayingChart));
            RaisePlaybackStatusPropertiesChanged();
            SyncAutoPanelSequence();
            if (hasChartChanged)
            {
                if (nextPlayerRequest != null) { NotifyCurrentPlaybackControlsChanged(); }
                else { RaisePropertyChanged(nameof(CanSeekToPosition)); }
                if (nextPlayerRequest?.Program != null) { NotifyAttachedPlayerAvailabilityChanged(); }
            }
        }
    }

    /// <summary>
    /// ヘッダーと表示素材の対象譜面です。対象未設定時はnullです。
    /// </summary>
    internal ChartFile? DisplayedChart
    {
        get => displayedBmsPlayerFile;
        private set
        {
            if (!ReferenceEquals(displayedBmsPlayerFile, value))
            {
                displayedBmsPlayerFile = value;
                RaisePropertyChanged(nameof(DisplayedChart));
            }
        }
    }

#nullable restore annotations

    private ChartFileStatus playbackStatus;

    /// <summary>ボタンbinding用の現行再生bitです。保存・検索・score状態を混在させません。</summary>
    public int PlaybackStatusValue => (int)playbackStatus;

    private ChartFileStatus PlaybackStatus
    {
        get => playbackStatus;
        set
        {
            playbackStatus = value & ChartFileStatus.PLAYALL;
            PlaybackStatusChanged?.Invoke();
            RaisePropertyChanged(nameof(PlaybackStatusValue));
        }
    }

    /// <summary>対象・再生状態の変化を一覧の表示再評価へ渡します。譜面情報と行には状態を保存しません。</summary>
    internal event Action PlaybackStatusChanged;

    /// <summary>種類と実pathで現在の対象を照合し、行のstatus読取りへ再生bitだけを渡します。nullはNONEです。</summary>
#nullable enable annotations
    internal ChartFileStatus GetPlaybackStatus(ChartFile? chart)
    {
        lock (sessionGate)
        {
            return chart != null && NowPlayingChart != null && chart.Kind == NowPlayingChart.Kind
                && string.Equals(chart.Path, NowPlayingChart.Path, StringComparison.OrdinalIgnoreCase)
                ? playbackStatus : ChartFileStatus.NONE;
        }
    }
#nullable restore annotations

    /// <summary>外部プレーヤー表示のbindingへ現在の再生対象の有無を公開します。</summary>
    public bool HasNowPlayingChart => NowPlayingChart != null;

    public bool IsPlaying => NowPlayingChart != null && playbackStatus.HasFlag(ChartFileStatus.PLAY);

    public bool IsPaused => NowPlayingChart != null && playbackStatus.HasFlag(ChartFileStatus.PAUSE);

    public bool IsStoppedOrPaused => NowPlayingChart == null || IsPaused;

    /// <summary>現在曲に再生中または一時停止中の操作を行える状態です。</summary>
    public bool IsPlaybackReady => IsPlaying || IsPaused;

    /// <summary>
    /// 保存されたパネルの開閉です。設定すると、利用者による開閉として扱い、進行中の内蔵再生の一続きでは自動の開閉をやめます。
    /// </summary>
    public PlayerPanelState PlayerPanelState
    {
        get => playbackSettings.PlayerPanelState;
        set
        {
            lock (sessionGate)
            {
                if (playbackSettings.PlayerPanelState == value) { return; }
                autoPanelSequence?.MarkUserControlled();
                ApplyPanelState(value);
            }
        }
    }

    /// <summary>保存された、パネルを開いたときの表示です。実際の表示は表示面の有無で決まり、この値は書き換えません。</summary>
    public PlayerPanelExpandedView PlayerPanelExpandedView => playbackSettings.PlayerPanelExpandedView;

    /// <summary>
    /// 拡大時の表示を「BMSプレイヤー」と「音声のみ」で切り替えて即時に保存します。
    /// 保存に失敗した場合は通知を一度出し、確定値と表示を変えません。パネルの開閉は変えません。
    /// </summary>
    internal void ToggleExpandedView()
    {
        if (shutdownStarted) { return; }
        PlayerPanelExpandedView next = PlayerPanelExpandedView == PlayerPanelExpandedView.BMS_PLAYER
            ? PlayerPanelExpandedView.SOUND_ONLY
            : PlayerPanelExpandedView.BMS_PLAYER;
        try { playbackSettings.CommitPlayerPanelExpandedView(next); }
        catch (Exception failure)
        {
            ReportPlaybackSettingsSaveFailure(failure);
            return;
        }
        RaisePropertyChanged(nameof(PlayerPanelExpandedView));
    }

    /// <summary>パネルの開閉を反転します。利用者による開閉として扱います。</summary>
    internal void ToggleCompactPanel() => PlayerPanelState ^= PlayerPanelState.TITLE_SMALL;

    /// <summary>
    /// 外部プレイヤーの面の要求を受けます。面を表示できて拡大時の表示が <see cref="PlayerPanelExpandedView.BMS_PLAYER"/> のときだけ、
    /// 閉じているパネルを開きます。拡大時の表示は変えません。内蔵プレイヤーでは呼びません。
    /// </summary>
    /// <param name="externalSurfaceAvailable">外部プレイヤーの面を今表示できるかどうか。</param>
    internal void RequestExternalPlayerSurface(bool externalSurfaceAvailable)
    {
        if (!externalSurfaceAvailable || PlayerPanelExpandedView != PlayerPanelExpandedView.BMS_PLAYER) { return; }
        lock (sessionGate)
        {
            // 内蔵の一続きが外部方式への切替で終わる場合も、同じ開始の要求が開いた状態を最終結果にします。
            autoPanelSequence?.MarkUserControlled();
            if (PlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL)) { ApplyPanelState(PlayerPanelState & ~PlayerPanelState.TITLE_SMALL); }
        }
    }

    private void ApplyPanelState(PlayerPanelState value)
    {
        playbackSettings.PlayerPanelState = value;
        RaisePropertyChanged(nameof(PlayerPanelState));
        RaisePlayerHeaderPropertiesChanged();
    }

    public bool RepeatPlayMode
    {
        get => playbackSettings.RepeatPlay;
        set => SetPlaybackSetting(playbackSettings.RepeatPlay, value, v => playbackSettings.RepeatPlay = v, nameof(RepeatPlayMode));
    }

    public bool FolderSkipPlayMode
    {
        get => playbackSettings.FolderSkipPlay;
        set => SetPlaybackSetting(playbackSettings.FolderSkipPlay, value, v => playbackSettings.FolderSkipPlay = v, nameof(FolderSkipPlayMode));
    }

    public bool SinglePlayMode
    {
        get => playbackSettings.SinglePlay;
        set => SetPlaybackSetting(playbackSettings.SinglePlay, value, v => playbackSettings.SinglePlay = v, nameof(SinglePlayMode));
    }

    /// <summary>現在曲があれば実プレイヤー、停止中に保留があれば次回方式の操作項目を表示します。</summary>
    internal PlaybackPlayerKind ControlsPlayerKind =>
        (HasNowPlayingChart ? null : nextPlayerRequest?.Kind) ?? bmsPlayer switch
        {
            uBMplay => PlaybackPlayerKind.Ubmplay,
            BMIIDXView2015 => PlaybackPlayerKind.BmiIdxView,
            LR2body => PlaybackPlayerKind.Lr2,
            _ => PlaybackPlayerKind.Internal
        };

    /// <summary>現在曲または停止中の次回方式が内蔵のとき、キー音・BGM・速度・音程と連動の切替を表示します。</summary>
    public bool ShowsInternalAudioControls => ControlsPlayerKind == PlaybackPlayerKind.Internal;

    /// <summary>内蔵またはレガシー方式の音量など、パネルで扱う設定を表示できるかを示します。</summary>
    public bool CanControlPlaybackSession => HasNowPlayingChart || nextPlayerRequest?.Program == null;

    /// <summary>現在の再生や受理済み開始を中止できる方式、またはmBMplayで停止を扱います。</summary>
    public bool CanStopPlayback => CanControlPlaybackSession || UsesMbmplayNavigation;

    /// <summary>この先の前後送りを扱えるかを示します。</summary>
    public bool CanNavigatePlayback => nextPlayerRequest?.Program is not { IsMbmplay: false };

    /// <summary>mBMplayの前後送りを一覧の選択位置から行うかを示します。</summary>
    public bool UsesMbmplayNavigation => nextPlayerRequest?.Program is { IsMbmplay: true };

    /// <summary>終了後の自動選曲を設定できる方式かを示します。</summary>
    public bool CanConfigureAutomaticPlayback => nextPlayerRequest?.Program == null;

    /// <summary>操作欄の方式が早送り・巻き戻しに対応するかを示します。</summary>
    public bool CanSeek => ControlsPlayerKind is PlaybackPlayerKind.Internal or PlaybackPlayerKind.Ubmplay or PlaybackPlayerKind.BmiIdxView;

    /// <summary>操作欄の方式が曲内の指定時刻へのシークに対応するかを示します。</summary>
    public bool SupportsAbsoluteSeek => ControlsPlayerKind == PlaybackPlayerKind.Internal;

    /// <summary>現在の内蔵再生で正の曲長を取得済みかを示し、曲長と再生時刻の表示に使います。</summary>
    public bool CanSeekToPosition => HasNowPlayingChart && SupportsAbsoluteSeek && currentlyPlayingDuration > TimeSpan.Zero;

    /// <summary>現在の世代に開始済みの譜面と時計があり、時刻を指定できる間だけシークバーを表示します。</summary>
    internal bool ShowSeekBar => ViewerPlayback is { } playback && playback.Duration > TimeSpan.Zero
        && IsPlaybackReady && CanSeekToPosition;

    /// <summary>現曲を実内蔵プレイヤーで再生中または一時停止中で、反復候補を採れる状態です。</summary>
    public bool CanSetLoopPoint => !shutdownStarted && PracticeState.CanSetLoopPoint;

    /// <summary>反復の始点候補です。</summary>
    public TimeSpan? LoopStart => PracticeState.LoopStart;

    /// <summary>反復の終点候補です。</summary>
    public TimeSpan? LoopEnd => PracticeState.LoopEnd;

    /// <summary>現在のAとBで曲内反復を切り替えられる状態です。</summary>
    public bool CanToggleLoop => !shutdownStarted && PracticeState.HasLoopRange;

    /// <summary>現在のAとBの間の曲内反復を取得・変更します。</summary>
    public bool IsPracticeLoopEnabled
    {
        get => PracticeState.IsLoopEnabled;
        set => SetLoopEnabled(value);
    }

    /// <summary>一時停止を保って手前の小節頭へ移動できる状態です。</summary>
    public bool CanSeekPreviousMeasure => PracticeState.CanSeekPreviousMeasure;

    /// <summary>一時停止を保って先の小節頭へ移動できる状態です。</summary>
    public bool CanSeekNextMeasure => PracticeState.CanSeekNextMeasure;

    /// <summary>一回の演奏から読み取った反復候補と移動方向を、画面がまとめて使うための値です。</summary>
    internal BMSPlaybackPracticeState PracticeState => Volatile.Read(ref practiceState);

    /// <summary>操作欄の方式がハイスピード変更に対応するかを示します。</summary>
    public bool CanChangeHighSpeed => ControlsPlayerKind is PlaybackPlayerKind.Ubmplay or PlaybackPlayerKind.BmiIdxView;

    /// <summary>操作欄の方式が譜面情報表示に対応するかを示します。</summary>
    public bool CanShowInfo => ControlsPlayerKind is PlaybackPlayerKind.Internal or PlaybackPlayerKind.Ubmplay;

    /// <summary>内蔵の情報欄は常時、uBMplayの情報表示は再生または一時停止中に切り替えられます。</summary>
    public bool IsInfoAvailable => ControlsPlayerKind switch
    {
        PlaybackPlayerKind.Internal => true,
        PlaybackPlayerKind.Ubmplay => IsPlaybackReady,
        _ => false
    };

    /// <summary>操作欄の方式がエフェクト表示に対応するかを示します。</summary>
    public bool CanShowEffect => ControlsPlayerKind == PlaybackPlayerKind.Ubmplay;

    /// <summary>操作欄の方式がプレイサイド変更に対応するかを示します。</summary>
    public bool CanChangePlayside => ControlsPlayerKind == PlaybackPlayerKind.Ubmplay;

    public bool UseExternalPanelImage => playbackSettings.UseExternalPanelImage;

    public string StagefilePath => playbackSettings.StagefilePath;

    /// <summary>外部プレイヤーの表示面に使う親ホストが、メイン画面から接続されたかを示します。</summary>
    internal bool HasAttachedWindowHost => windowHost != null;

    /// <summary>表示面の判定に使う、現在利用できる実プレイヤーがuBMplayかを示します。</summary>
    internal bool UsesUbMplay => CanControlPlaybackSession && bmsPlayer is uBMplay;

    /// <summary>表示面の判定に使う、現在利用できる実プレイヤーがLR2かを示します。</summary>
    internal bool UsesLr2Body => CanControlPlaybackSession && bmsPlayer is LR2body;

    /// <summary>表示面の判定に使う、現在利用できる実プレイヤーがBMIIDXView2015かを示します。</summary>
    internal bool UsesBmiIdxView => CanControlPlaybackSession && bmsPlayer is BMIIDXView2015;

    /// <summary>接続中の実プレイヤーが通知した曲長です。別窓方式の待機中はゼロです。</summary>
    public TimeSpan CurrentlyPlayingDuration
    {
        get => CanControlPlaybackSession ? currentlyPlayingDuration : TimeSpan.Zero;
        private set
        {
            if (currentlyPlayingDuration == value) { return; }
            bool positiveDurationChanged = (currentlyPlayingDuration > TimeSpan.Zero) != (value > TimeSpan.Zero);
            currentlyPlayingDuration = value;
            RaisePropertyChanged(nameof(CurrentlyPlayingDuration));
            if (positiveDurationChanged)
            {
                RaisePropertyChanged(nameof(CanSeekToPosition));
                RaisePropertyChanged(nameof(ShowSeekBar));
                RefreshPracticeState();
            }
        }
    }

    /// <summary>
    /// 現在のプレイヤーの再生時刻を取得または設定します。内蔵では、現在の再生世代がReadyに達し、
    /// 正の曲長が確定した再生中または一時停止中に設定できます。
    /// </summary>
    public TimeSpan CurrentlyPlayingTime
    {
        get
        {
            lock (sessionGate)
            {
                return bmsPlayer?.CurrentTime ?? TimeSpan.MinValue;
            }
        }
        set
        {
            lock (sessionGate)
            {
                if (shutdownStarted || bmsPlayer == null || !CanControlPlaybackSession
                    || (bmsPlayer is InternalBMSAutoPlayerSoundOnly && !ShowSeekBar))
                {
                    RaisePropertyChanged(nameof(CurrentlyPlayingTime));
                    return;
                }

                bmsPlayer.CurrentTime = value;
                RaisePropertyChanged(nameof(CurrentlyPlayingTime));
                RefreshPracticeState();
            }
        }
    }

    public TimeSpan CurrentlyPlayingStopTime
    {
        get => currentlyPlayingStopTime;
        private set => SetPlaybackValue(ref currentlyPlayingStopTime, value, nameof(CurrentlyPlayingStopTime));
    }

    public TimeSpan CurrentlyPlayingBmsDuration
    {
        get => currentlyPlayingBmsDuration;
        private set => SetPlaybackValue(ref currentlyPlayingBmsDuration, value, nameof(CurrentlyPlayingBmsDuration));
    }

    public TimeSpan CurrentlyPlayingMusicDuration
    {
        get => currentlyPlayingMusicDuration;
        private set => SetPlaybackValue(ref currentlyPlayingMusicDuration, value, nameof(CurrentlyPlayingMusicDuration));
    }

    public int CurrentlyPlayingCurrentVoices
    {
        get => currentlyPlayingCurrentVoices;
        private set => SetPlaybackValue(ref currentlyPlayingCurrentVoices, value, nameof(CurrentlyPlayingCurrentVoices));
    }

    public int CurrentlyPlayingMaxVoices
    {
        get => currentlyPlayingMaxVoices;
        private set => SetPlaybackValue(ref currentlyPlayingMaxVoices, value, nameof(CurrentlyPlayingMaxVoices));
    }

    public int CurrentlyPlayingNoteDensity
    {
        get => currentlyPlayingNoteDensity;
        private set => SetPlaybackValue(ref currentlyPlayingNoteDensity, value, nameof(CurrentlyPlayingNoteDensity));
    }

    public int CurrentlyPlayingNoteDensityMax
    {
        get => currentlyPlayingNoteDensityMax;
        private set => SetPlaybackValue(ref currentlyPlayingNoteDensityMax, value, nameof(CurrentlyPlayingNoteDensityMax));
    }

    public int CurrentlyPlayingBpm
    {
        get => currentlyPlayingBpm;
        private set => SetPlaybackValue(ref currentlyPlayingBpm, value, nameof(CurrentlyPlayingBpm));
    }

    public int CurrentlyPlayingMinBpm
    {
        get => currentlyPlayingMinBpm;
        private set => SetPlaybackValue(ref currentlyPlayingMinBpm, value, nameof(CurrentlyPlayingMinBpm));
    }

    public int CurrentlyPlayingMaxBpm
    {
        get => currentlyPlayingMaxBpm;
        private set => SetPlaybackValue(ref currentlyPlayingMaxBpm, value, nameof(CurrentlyPlayingMaxBpm));
    }

    public double CurrentlyPlayingTotal
    {
        get => currentlyPlayingTotal;
        private set => SetPlaybackValue(ref currentlyPlayingTotal, value, nameof(CurrentlyPlayingTotal));
    }

    public int CurrentlyPlayingCombo
    {
        get => currentlyPlayingCombo;
        private set => SetPlaybackValue(ref currentlyPlayingCombo, value, nameof(CurrentlyPlayingCombo));
    }

    public int CurrentlyPlayingNotes
    {
        get => currentlyPlayingNotes;
        private set => SetPlaybackValue(ref currentlyPlayingNotes, value, nameof(CurrentlyPlayingNotes));
    }

    public int CurrentlyPlayingMeasure
    {
        get => currentlyPlayingMeasure;
        private set => SetPlaybackValue(ref currentlyPlayingMeasure, value, nameof(CurrentlyPlayingMeasure));
    }

    public int CurrentlyPlayingLastMeasure
    {
        get => currentlyPlayingLastMeasure;
        private set => SetPlaybackValue(ref currentlyPlayingLastMeasure, value, nameof(CurrentlyPlayingLastMeasure));
    }

    /// <summary>
    /// Replaces the adapter after settings changes and rebinds its telemetry events.
    /// </summary>
    private void InitializePlayer(IBMSPlayer player)
    {
        if (player == null)
        {
            throw new ArgumentNullException(nameof(player));
        }
        var preparedState = PlayerStateSnapshot.Capture(player);
        player.PropertyChanged += BmsPlayerPropertyChanged;
        bmsPlayer = player;
        ApplyPlayerState(preparedState);
        RaisePropertyChanged(nameof(CurrentlyPlayingTime));
    }

    /// <summary>既存playerの停止と置換を実終端まで待ちます。必須起動はhost接続を親受付解放後の画面境界へ委ねます。</summary>
    /// <param name="player">新しいplayer。</param>
    /// <param name="clearPlaybackStatus">置換後に既存の再生状態を消去する場合は真。</param>
    /// <param name="deferWindowHostAttachment">必須起動の実host接続を受付外で行う場合は真。</param>
    internal async Task ReplacePlayerAsync(IBMSPlayer player, bool clearPlaybackStatus = false, bool deferWindowHostAttachment = false)
    {
        await ReplacePlayerCoreAsync(player, clearPlaybackStatus, deferWindowHostAttachment).ConfigureAwait(false);
    }

    /// <summary>次曲要求は捕捉済み世代を置換へ引き継ぎ、停止による未採用をnullで返します。実故障はそのまま返します。</summary>
    private async Task<long?> ReplacePlayerCoreAsync(IBMSPlayer player, bool clearPlaybackStatus,
        bool deferWindowHostAttachment, long? expectedGeneration = null, NextPlaybackPlayerRequest adoptedRequest = null)
    {
        if (player == null)
        {
            throw new ArgumentNullException(nameof(player));
        }

        await playerReplacementGate.WaitAsync().ConfigureAwait(false);
        try
        {
            IBMSPlayer previousPlayer;
            IExternalPlayerWindowHost currentWindowHost;
            bool samePlayer;
            lock (sessionGate)
            {
                if (expectedGeneration.HasValue && !IsCurrentPlaybackGeneration(expectedGeneration.Value)) { return null; }
                samePlayer = ReferenceEquals(bmsPlayer, player);
                previousPlayer = bmsPlayer;
                currentWindowHost = windowHost;
                if (samePlayer && ReferenceEquals(nextPlayerRequest, adoptedRequest)) { nextPlayerRequest = null; }
            }
            if (samePlayer)
            {
                await uiDispatcher.DispatchAsync(() =>
                {
                    RefreshPlayerState(player);
                    NotifyCurrentPlaybackControlsChanged();
                }).ConfigureAwait(false);
                lock (sessionGate) { return expectedGeneration ?? playbackGeneration; }
            }

            var preparedState = PlayerStateSnapshot.Capture(player);
            if (!deferWindowHostAttachment && currentWindowHost != null && player is IExternalWindowPlayer externalWindowPlayer)
            {
                externalWindowPlayer.AttachWindowHost(currentWindowHost);
            }
            player.PropertyChanged += BmsPlayerPropertyChanged;

            long replacementGeneration;
            bool keepViewerSession;
            lock (sessionGate)
            {
                if (expectedGeneration.HasValue && !IsCurrentPlaybackGeneration(expectedGeneration.Value))
                {
                    player.PropertyChanged -= BmsPlayerPropertyChanged;
                    return null;
                }
                if (!ReferenceEquals(bmsPlayer, previousPlayer))
                {
                    player.PropertyChanged -= BmsPlayerPropertyChanged;
                    throw new InvalidOperationException(
                        "Playback player changed while a settings replacement was being prepared.");
                }
                keepViewerSession = expectedGeneration.HasValue && HasAcceptedViewerSession && player is InternalBMSAutoPlayerSoundOnly;
                replacementGeneration = AdvancePlaybackGeneration(keepViewerSession);
            }

            try
            {
                return await ReplacePlayerAfterPreparationAsync(
                        player,
                        previousPlayer,
                        preparedState,
                        clearPlaybackStatus,
                        replacementGeneration,
                        allowStartCancellation: expectedGeneration.HasValue,
                        adoptedRequest)
                    .ConfigureAwait(false);
            }
            catch when (keepViewerSession)
            {
                ReleaseViewerSession(replacementGeneration);
                throw;
            }
        }
        finally
        {
            playerReplacementGate.Release();
        }
    }

    private async Task<long?> ReplacePlayerAfterPreparationAsync(
        IBMSPlayer player,
        IBMSPlayer previousPlayer,
        PlayerStateSnapshot preparedState,
        bool clearPlaybackStatus,
        long replacementGeneration,
        bool allowStartCancellation,
        NextPlaybackPlayerRequest adoptedRequest)
    {
        bool adopted = false;
        try
        {
            await Task.Run(async () =>
            {
                await playerOperationGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (previousPlayer is INextSongPreloadPlayer preloadPlayer) { await preloadPlayer.CloseAsync().ConfigureAwait(false); }
                    else { previousPlayer?.CloseProcess(); }
                    lock (sessionGate)
                    {
                        if (!ReferenceEquals(bmsPlayer, previousPlayer)
                            || playbackGeneration != replacementGeneration)
                        {
                            if (allowStartCancellation) { return; }
                            throw new InvalidOperationException(
                                "Playback player changed while a settings replacement was in progress.");
                        }
                        if (previousPlayer != null)
                        {
                            previousPlayer.PropertyChanged -= BmsPlayerPropertyChanged;
                        }
                        bmsPlayer = player;
                        adopted = true;
                        if (ReferenceEquals(nextPlayerRequest, adoptedRequest)) { nextPlayerRequest = null; }
                    }
                }
                finally { playerOperationGate.Release(); }
            }).ConfigureAwait(false);
        }
        catch
        {
            player.PropertyChanged -= BmsPlayerPropertyChanged;
            throw;
        }

        if (!adopted)
        {
            player.PropertyChanged -= BmsPlayerPropertyChanged;
            return null;
        }

        await uiDispatcher.DispatchAsync(() =>
        {
            lock (sessionGate)
            {
                if (!ReferenceEquals(bmsPlayer, player))
                {
                    return;
                }
                if (clearPlaybackStatus && playbackGeneration == replacementGeneration)
                {
                    ClearCurrentPlaybackStatus();
                    NowPlayingChart = null;
                }
                ApplyPlayerState(preparedState);
                RaisePropertyChanged(nameof(CurrentlyPlayingTime));
                NotifyCurrentPlaybackControlsChanged();
                NotifyAttachedPlayerAvailabilityChanged();
            }
        }).ConfigureAwait(false);
        return replacementGeneration;
    }

    internal void AttachWindowHost(IExternalPlayerWindowHost windowHost)
    {
        if (windowHost == null)
        {
            throw new ArgumentNullException(nameof(windowHost));
        }

        lock (sessionGate)
        {
            this.windowHost = windowHost;
            if (RequirePlayer() is IExternalWindowPlayer externalWindowPlayer)
            {
                externalWindowPlayer.AttachWindowHost(windowHost);
            }
        }
    }

    /// <summary>通常の player close。終了受付後の遅い要求は terminal close に委ねる。</summary>
    internal Task CloseProcess() => CloseProcessCore(forShutdown: false);

    private async Task CloseProcessCore(bool forShutdown)
    {
        IBMSPlayer player;
        long stoppedGeneration;
        lock (sessionGate)
        {
            if (bmsPlayer == null)
            {
                return;
            }

            stoppedGeneration = AdvancePlaybackGeneration();
            player = bmsPlayer;
        }
        await CloseCapturedPlayer(player, stoppedGeneration, forShutdown).ConfigureAwait(false);
    }

    /// <summary>現行 session の player 開始を試みる。終了受付後や失効済みの要求は false を返す。</summary>
    internal Task<bool> TryPlayStart(long expectedGeneration, string bmsFilePath, Action<object, EventArgs> onExitEventHandler)
    {
        Task<bool> playStartTask = TryPlayStart(
            expectedGeneration,
            bmsFilePath,
            onExitEventHandler == null ? null : (sender, args, _, _, _) => onExitEventHandler(sender, args),
            out PlaybackStartObservation observation,
            waitForLegacyCompletion: true);
        return playStartTask;
    }

    private Task<bool> TryPlayStart(
        long expectedGeneration,
        string bmsFilePath,
        Action<object, EventArgs, long, IBMSPlayer, ChartFile> onExitEventHandler,
        out PlaybackStartObservation observation,
        bool waitForLegacyCompletion = false,
        bool allowPreload = true, PlaybackInputReceipt receipt = null, PlaybackBgaResources temporaryBgaResources = null)
    {
        IBMSPlayer player;
        ChartFile file;
        PlaybackStartObservation currentObservation;
        lock (sessionGate)
        {
            player = RequirePlayer();
            file = NowPlayingChart;
            if (shutdownStarted || file == null || expectedGeneration != playbackGeneration)
            {
                observation = null;
                return Task.FromResult(false);
            }

            PlaybackStatus |= ChartFileStatus.LOADING;
            RaisePlaybackStatusPropertiesChanged();

            currentObservation = new PlaybackStartObservation(
                expectedGeneration,
                player,
                file,
                onExitEventHandler);
            observation = currentObservation;
        }

        if (player is INextSongPreloadPlayer preloadPlayer)
        {
            return StartWithReadyAsync(preloadPlayer, bmsFilePath, currentObservation, allowPreload, receipt, temporaryBgaResources);
        }

        return StartLegacyAsync(bmsFilePath, currentObservation, waitForLegacyCompletion);
    }

    private async Task<bool> StartLegacyAsync(string bmsFilePath, PlaybackStartObservation currentObservation,
        bool waitForCompletion)
    {
        IBMSPlayer player = currentObservation.Player;
        ChartFile file = currentObservation.File;
        long expectedGeneration = currentObservation.Generation;
        Task playStartTask;
        await playerOperationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (sessionGate)
            {
                if (!IsCurrentPlaybackObservation(currentObservation))
                {
                    return false;
                }
            }
            playStartTask = player.PlayStart(
                bmsFilePath,
                (sender, e) => HandlePlaybackExit(currentObservation, sender, e));
        }
        finally { playerOperationGate.Release(); }
        if (playStartTask == null)
        {
            throw new InvalidOperationException("The playback player returned no start task.");
        }
        bool completedSynchronously;
        Task<bool> observedTask = null;
        lock (sessionGate)
        {
            if (!playStartTask.IsFaulted && !playStartTask.IsCanceled
                && expectedGeneration == playbackGeneration
                && ReferenceEquals(player, bmsPlayer)
                && ReferenceEquals(file, NowPlayingChart))
            {
                PlaybackStatus &= ~ChartFileStatus.LOADING;
                PlaybackStatus |= ChartFileStatus.PLAY;
                RaisePlaybackStatusPropertiesChanged();
            }

            completedSynchronously = playStartTask.IsCompleted;
            if (!completedSynchronously)
            {
                observedTask = ObservePlaybackStartAsync(playStartTask, currentObservation);
            }
        }
        if (completedSynchronously)
        {
            if (!playStartTask.IsFaulted && !playStartTask.IsCanceled)
            {
                CompletePlaybackStartObservation(currentObservation, succeeded: true, failure: null);
            }
            return await AwaitPlaybackCompletionAsync(playStartTask).ConfigureAwait(false);
        }
        if (observedTask != null)
        {
            TrackPlaybackStart(observedTask);
            // 選曲側は操作待機とPlayStartの同期呼出しまでを開始境界とします。
            // 返却Taskの終了まで一時コピーや選曲の受付を保持せず、終了・故障の観測は継続します。
            if (!waitForCompletion)
            {
                return true;
            }
            return await observedTask.ConfigureAwait(false);
        }
        throw new InvalidOperationException("Playback start observation was not created.");
    }

    private async Task<bool> StartWithReadyAsync(INextSongPreloadPlayer player, string path,
        PlaybackStartObservation observation, bool allowPreload, PlaybackInputReceipt receipt, PlaybackBgaResources temporaryBgaResources)
    {
        await playerOperationGate.WaitAsync().ConfigureAwait(false);
        PlaybackStartOperation operation;
        try
        {
            lock (sessionGate)
            {
                if (!IsCurrentPlaybackObservation(observation)) { return false; }
            }
            void OnExit(object sender, EventArgs args) => HandlePlaybackExit(observation, sender, args);
            void OnFailure(Exception failure) => HandlePreloadFailure(observation.Generation, observation.Player, observation.File, failure);
            operation = player.BeginStart(path, OnExit, allowPreload, OnFailure, () => panelAudio);
            receipt?.CaptureStart(new PlaybackStartReceipt(observation.Generation, observation.File.Path, path,
                operation.Ready, operation.Completion, operation.NativeObservation));
            // 開始失敗はReady側で扱い、演奏中の失敗だけを後続のCompletion観測へ渡します。
            operation.Completion.ObserveFault("PlaybackPanel.InternalCompletion");
            await operation.Ready.ConfigureAwait(false);
            lock (sessionGate)
            {
                if (!IsCurrentPlaybackObservation(observation)) { return false; }
                if (player is InternalBMSAutoPlayerSoundOnly internalPlayer
                    && internalPlayer.ReadViewerPlayer() is { } readyPlayer)
                {
                    var playback = new PlaybackViewerPlayback(readyPlayer, observation.Generation, viewerPreferences.Chart,
                        temporaryBgaResources, viewerArrangements);
                    // アダプターからの曲長通知の配送順に依存せず、採用した世代の曲長でシークを開きます。
                    CurrentlyPlayingDuration = playback.Duration;
                    PublishViewerPlayback(playback);
                }
                PlaybackStatus &= ~ChartFileStatus.LOADING;
                PlaybackStatus |= ChartFileStatus.PLAY;
                RaisePlaybackStatusPropertiesChanged();
            }
        }
        finally { playerOperationGate.Release(); }
        TrackPlaybackStart(ObservePlaybackStartAsync(operation.Completion, observation, notifyFailure: false));
        return true;
    }

    private void OnNaturalPlaybackExit(object sender, EventArgs args, long generation, IBMSPlayer player, ChartFile file) =>
        ObservePlaybackActionAsync(() => NextCore(sender, args, (generation, player, file)), "PlaybackPanel.NaturalNext")
            .ObserveFault("PlaybackPanel.NaturalNext");

    private static bool NeedsTemporaryInstall(ChartFile chart) =>
        !string.IsNullOrWhiteSpace(chart?.InstallDestination)
        && LongPathFileSystem.DirectoryExists(chart.InstallDestination);

    private async Task PrepareNextSongAsync()
    {
        IBMSPlayer player;
        ChartFile currentFile;
        object locator;
        long generation;
        PlaybackModeSnapshot modes;
        lock (sessionGate)
        {
            player = bmsPlayer;
            currentFile = NowPlayingChart;
            locator = nowPlayingLocator;
            generation = playbackGeneration;
            if (shutdownStarted || currentFile == null || (!IsPlaying && !IsPaused)) { return; }
            modes = CapturePlaybackModes();
        }
        if (player is not INextSongPreloadPlayer preloadPlayer) { return; }
        int currentIndex = playbackQueue.IndexOfPlaybackItem(locator, currentFile);
        if (currentIndex < 0) { return; }
        int count = playbackQueue.Count;
        var cursor = new PlaybackCandidateCursor(MovePlaybackIndex(currentIndex, 1, count, modes.RepeatPlay),
            count, 1, modes, currentIndex, GetPlaybackFolderIdentity(currentFile));
        PlaybackQueueItem candidate = FindNextPlaybackCandidate(cursor, player.SupportsBmson, allowsTemporaryInstall: true);
        ChartFile chart = candidate.Chart;
        if (chart == null) { return; }
        if (NeedsTemporaryInstall(chart)) { return; }
        NextSongPreloadInput input;
        try { input = NextSongPreloadInput.Capture(chart.Path); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { return; }

        await playerOperationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (sessionGate)
            {
                if (shutdownStarted || generation != playbackGeneration
                    || !ReferenceEquals(currentFile, NowPlayingChart) || !ReferenceEquals(player, bmsPlayer)) { return; }
            }
            await preloadPlayer.PrepareNextAsync(input,
                failure => HandlePreloadFailure(generation, player, currentFile, failure)).ConfigureAwait(false);
        }
        finally { playerOperationGate.Release(); }
    }

    private void HandlePreloadFailure(long generation, IBMSPlayer player, ChartFile file, Exception failure)
    {
        // 内蔵playerが準備と現在曲の停止を終えた通知です。遅い通知で新しい曲を停止しません。
        lock (sessionGate)
        {
            if (!shutdownStarted && generation == playbackGeneration
                && ReferenceEquals(player, bmsPlayer) && ReferenceEquals(file, NowPlayingChart))
            {
                ClearPlaybackStateWithoutExternalCall(closeProcess: false);
            }
        }
        // 別の明示再生が先に始まっていても、回収済みの故障自体は隠しません。
        NotifyPlaybackFailureSafely(failure);
    }

    private static async Task<bool> AwaitPlaybackCompletionAsync(Task playStartTask)
    {
        await playStartTask;
        return true;
    }

    private async Task<bool> ObservePlaybackStartAsync(
        Task playStartTask,
        PlaybackStartObservation observation,
        bool notifyFailure = true)
    {
        try
        {
            await playStartTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            CompletePlaybackStartObservation(observation, succeeded: false, failure: null);
            throw;
        }
        catch (Exception exception)
        {
            CompletePlaybackStartObservation(observation, succeeded: false, failure: notifyFailure ? exception : null);
            throw;
        }
        CompletePlaybackStartObservation(observation, succeeded: true, failure: null);
        return true;
    }

    private static void TrackPlaybackStart(Task<bool> playStartTask)
    {
        ((Task)playStartTask).ObserveFault("PlaybackPanel.PlaybackStartObservation");
    }

    private void CompletePlaybackStartObservation(
        PlaybackStartObservation observation,
        bool succeeded,
        Exception failure)
    {
        Action<object, EventArgs, long, IBMSPlayer, ChartFile> exitCallback = null;
        long exitGeneration = 0;
        object exitSender = null;
        EventArgs exitArgs = null;
        bool stoppedCurrentPlayback = false;
        lock (sessionGate)
        {
            observation.StartCompleted = true;
            observation.StartSucceeded = succeeded;
            if (IsCurrentPlaybackObservation(observation))
            {
                if (!succeeded)
                {
                    ClearPlaybackStateWithoutExternalCall(closeProcess: false);
                    stoppedCurrentPlayback = true;
                }
                else if (observation.ExitRequested && !observation.ExitClaimed)
                {
                    observation.ExitClaimed = true;
                    exitGeneration = AdvancePlaybackGenerationForExit(observation);
                    exitCallback = observation.OnExit;
                    exitSender = observation.ExitSender;
                    exitArgs = observation.ExitArgs;
                }
            }
        }
        if (failure != null && (stoppedCurrentPlayback || PlaybackExitFailureException.RequiresNotification(failure)))
        {
            NotifyPlaybackFailureSafely(failure);
        }
        if (exitCallback != null)
        {
            InvokePlaybackExitCallback(exitCallback, exitSender, exitArgs, exitGeneration, observation);
        }
    }

    private void HandlePlaybackExit(PlaybackStartObservation observation, object sender, EventArgs e)
    {
        if (e is PlaybackExitEventArgs failedExit)
        {
            if (failedExit.FailureNotificationOwnedByCaller) { return; }
            lock (sessionGate)
            {
                if (observation.ExitClaimed) { return; }
                observation.ExitClaimed = true;
                if (IsCurrentPlaybackObservation(observation))
                {
                    ClearPlaybackStateWithoutExternalCall(closeProcess: false);
                }
            }
            // 古い世代の表示は消しませんが、復元の実故障は隠しません。
            NotifyPlaybackFailureSafely(failedExit.Failure);
            return;
        }
        Action<object, EventArgs, long, IBMSPlayer, ChartFile> exitCallback = null;
        long exitGeneration = 0;
        lock (sessionGate)
        {
            if (!IsCurrentPlaybackObservation(observation))
            {
                return;
            }

            if (!observation.StartCompleted)
            {
                observation.ExitRequested = true;
                observation.ExitSender = sender;
                observation.ExitArgs = e;
                return;
            }

            if (!observation.StartSucceeded || observation.ExitClaimed)
            {
                return;
            }

            observation.ExitClaimed = true;
            exitGeneration = AdvancePlaybackGenerationForExit(observation);
            exitCallback = observation.OnExit;
        }
        if (exitCallback != null)
        {
            InvokePlaybackExitCallback(exitCallback, sender, e, exitGeneration, observation);
        }
    }

    private long AdvancePlaybackGenerationForExit(PlaybackStartObservation observation) =>
        AdvancePlaybackGeneration(keepViewerSession: HasAcceptedViewerSession
            && observation.OnExit == OnNaturalPlaybackExit
            && (nextPlayerRequest is null or { Kind: PlaybackPlayerKind.Internal })
            && (!SinglePlayMode || RepeatPlayMode));

    private bool IsCurrentPlaybackObservation(PlaybackStartObservation observation)
    {
        return !shutdownStarted && observation != null
            && observation.Generation == playbackGeneration
            && ReferenceEquals(observation.Player, bmsPlayer)
            && ReferenceEquals(observation.File, NowPlayingChart);
    }

    private void InvokePlaybackExitCallback(
        Action<object, EventArgs, long, IBMSPlayer, ChartFile> exitCallback,
        object sender,
        EventArgs e,
        long generation,
        PlaybackStartObservation observation)
    {
        try
        {
            exitCallback(sender, e, generation, observation.Player, observation.File);
        }
        catch (Exception exception)
        {
            Task.FromException(exception).ObserveFault("PlaybackPanel.PlaybackExit");
        }
    }

    private void StopAfterPlaybackStartFailure(
        PlaybackStartObservation observation,
        Exception failure)
    {
        if (IsPlaybackStartObservationCompleted(observation)) { return; }
        bool clearedCurrentPlayback = TryClearPlaybackForStartObservation(observation);
        // 内蔵playerが引き取った準備Taskのfatalは、Stopによる表示失効後も開始側が報告します。
        // 自然終了から移譲された復元故障も通知しますが、旧世代の表示更新や通常の外部開始・入力不良の遅い通知には広げません。
        if (clearedCurrentPlayback
            || PlaybackExitFailureException.RequiresNotification(failure)
            || (observation?.Player is INextSongPreloadPlayer && !NextSongPreloadOwner.IsInputFailure(failure)))
        {
            NotifyPlaybackFailureSafely(failure);
        }
    }

    private bool TryClearPlaybackForStartObservation(PlaybackStartObservation observation)
    {
        lock (sessionGate)
        {
            if (shutdownStarted || (observation != null && !IsCurrentPlaybackObservation(observation)))
            {
                return false;
            }
            ClearPlaybackStateWithoutExternalCall(closeProcess: false);
        }
        return true;
    }

    private async Task<bool> TryStopPlaybackForGeneration(long generation, ChartFile file)
    {
        IBMSPlayer playerToClose;
        long stoppedGeneration;
        lock (sessionGate)
        {
            if (shutdownStarted || generation != playbackGeneration || !ReferenceEquals(file, NowPlayingChart))
            {
                return false;
            }
            playerToClose = ClearPlaybackStateWithoutExternalCall(closeProcess: true);
            stoppedGeneration = playbackGeneration;
        }
        await CloseCapturedPlayer(playerToClose, stoppedGeneration).ConfigureAwait(false);
        return true;
    }

    private void NotifyPlaybackFailureSafely(Exception failure)
    {
        try { NLogWrapper.FileLogger?.Warn(failure, "playback_failed"); }
        catch { /* 診断故障は元原因の通知と再生結果を変更しません。 */ }
        try
        {
            playbackDialogs.NotifyPlaybackFailure(failure);
        }
        catch (Exception notificationFailure)
        {
            Task.FromException(notificationFailure).ObserveFault("PlaybackPanel.PlaybackFailureNotification");
        }
    }

    private bool IsPlaybackStartObservationCompleted(PlaybackStartObservation observation)
    {
        lock (sessionGate)
        {
            return observation?.StartCompleted == true;
        }
    }

    /// <summary>選択譜面の再生または一時停止を行う。終了受付後は操作しない。</summary>
    internal Task Start(bool forceNewPlay = true, Action requestPlayerSurface = null) =>
        AcceptStartPlayback(forceNewPlay, requestPlayerSurface)();

    /// <summary>再生ボタンの入力時条件を保持して既存選曲へ渡し、故障を既存の通知経路で終端します。</summary>
    /// <returns>既存のbackground再生要求の実終端。UIへの面要求の配送完了は待ちません。</returns>
    internal Task HandlePlayButton(Action requestPlayerSurface, PlaybackInputReceipt receipt = null) =>
        StartBackgroundPlaybackAction(AcceptStartPlayback(false, requestPlayerSurface, receipt), "PlaybackPanel.PlayButton", receipt);

    /// <summary>再生入力時の停止境界と面要求を捕捉し、一回実行する業務処理を返します。</summary>
    internal Func<Task> AcceptStartPlayback(bool forceNewPlay = true, Action requestPlayerSurface = null, PlaybackInputReceipt receipt = null)
    {
        long acceptedStopEpoch = CapturePlaybackStopEpoch();
        Action acceptedSurfaceRequest = IsStoppedOrPaused ? requestPlayerSurface : null;
        (int Index, object Row)? acceptedSelection = nextPlayerRequest?.Program != null ? CaptureSelectedRow() : null;
        return () => StartCore(acceptedStopEpoch, forceNewPlay, acceptedSurfaceRequest, acceptedSelection, receipt);
    }

    private (int Index, object Row) CaptureSelectedRow()
    {
        int index = playbackQueue.SelectedIndex;
        return (index, index >= 0 && index < playbackQueue.Count ? playbackQueue.GetRow(index) : null);
    }

    private Task StartCore(long acceptedStopEpoch, bool forceNewPlay, Action acceptedSurfaceRequest,
        (int Index, object Row)? acceptedSelection, PlaybackInputReceipt receipt) =>
        RunPlaybackSelectionAsync(acceptedStopEpoch, async (generation, request) =>
        {
            if (!forceNewPlay && NowPlayingChart != null)
            {
                PostPlayerSurfaceRequest(acceptedSurfaceRequest);
                TogglePause();
                return;
            }

            if (request?.Program != null)
            {
                (int selectedIndex, object selectedRow) = acceptedSelection ?? CaptureSelectedRow();
                if (selectedRow != null)
                {
                    await StartAtIndex(selectedIndex, selectedRow, true, generation, request, receipt: receipt, acceptedStopEpoch: acceptedStopEpoch).ConfigureAwait(false);
                }
                return;
            }
            int index = playbackQueue.SelectedIndex;
            if (index >= 0 && index < playbackQueue.Count)
            {
                await StartAtIndex(index, null, false, generation, request, acceptedSurfaceRequest, receipt: receipt).ConfigureAwait(false);
            }
            else
            {
                // 競合と無関係な空選択でも、入力時の面選択意図を維持します。
                PostPlayerSurfaceRequest(acceptedSurfaceRequest);
                lock (sessionGate)
                {
                    // 空選択は現曲が残る同じ世代だけを解除します。停止済みなら捕捉Closeの世代を保ちます。
                    if (IsCurrentPlaybackGeneration(generation) && NowPlayingChart != null)
                    {
                        ClearPlaybackStateWithoutExternalCall(closeProcess: false);
                    }
                }
            }
        });

    /// <summary>次の有効な譜面へ前方向に進み、手動の初回候補ゼロは現在曲を維持します。開始時入力不良後も同方向で探索し、終了受付後は操作しません。</summary>
    internal Task Next(object sender = null, EventArgs e = null) => AcceptNextPlayback(sender, e)();

    private Task NextCore(object sender, EventArgs e,
        (long Generation, IBMSPlayer Player, ChartFile File)? naturalExit = null, PlaybackInputReceipt receipt = null) =>
        AcceptNextPlayback(sender, e, naturalExit, receipt)();

    /// <summary>次曲入力の停止境界を受付時に捕捉します。自然終了は元曲の識別も保持します。</summary>
    internal Func<Task> AcceptNextPlayback(object sender = null, EventArgs e = null,
        (long Generation, IBMSPlayer Player, ChartFile File)? naturalExit = null, PlaybackInputReceipt receipt = null)
    {
        long acceptedStopEpoch = CapturePlaybackStopEpoch();
        return () => NavigatePlayback(acceptedStopEpoch, sender, direction: 1, naturalExit, receipt);
    }

    /// <summary>次ボタンの通常workerを起動し、呼出し元だけに当該業務Taskと開始を返します。</summary>
    internal Task HandleNextButton(PlaybackInputReceipt receipt = null) =>
        StartBackgroundPlaybackAction(AcceptNextPlayback(receipt: receipt), "PlaybackPanel.Next", receipt);

    /// <summary>停止ボタンの通常workerを起動し、実停止Taskを当該入力へ返します。</summary>
    internal Task HandleStopButton(PlaybackInputReceipt receipt = null) =>
        StartBackgroundPlaybackAction(AcceptStopButtonPlayback(), "PlaybackPanel.Stop", receipt);

    private Func<Task> AcceptStopButtonPlayback()
    {
        lock (sessionGate)
        {
            if (shutdownStarted) { return () => Task.CompletedTask; }
            if (NowPlayingChart == null && nextPlayerRequest?.Program is { } program)
            {
                if (!program.IsMbmplay) { return () => Task.CompletedTask; }
                playbackStopEpoch++;
                return () => StopMbmplayAsync(program);
            }
            return AcceptStopPlayback(closeProcess: true);
        }
    }

    private async Task StopMbmplayAsync(ExternalPlaybackProgram program)
    {
        await playbackInputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (shutdownStarted) { return; }
            LaunchExternalProgram(ExternalProgramLaunchRequest.WithoutChart("mBMplay.Stop", program.ExecutablePath, "-t"));
        }
        finally { playbackInputGate.Release(); }
    }

    /// <summary>前の有効な譜面へ後方向に戻り、初回候補ゼロは現在曲を維持します。開始時入力不良後も同方向で探索し、終了受付後は操作しません。</summary>
    internal Task Previous(object sender = null, EventArgs e = null) => AcceptPreviousPlayback(sender, e)();

    /// <summary>前曲入力の停止境界を受付時に捕捉し、一回実行する業務処理を返します。</summary>
    internal Func<Task> AcceptPreviousPlayback(object sender = null, EventArgs e = null)
    {
        long acceptedStopEpoch = CapturePlaybackStopEpoch();
        return () => NavigatePlayback(acceptedStopEpoch, sender, direction: -1);
    }

    private Task NavigatePlayback(long acceptedStopEpoch, object sender, int direction,
        (long Generation, IBMSPlayer Player, ChartFile File)? naturalExit = null, PlaybackInputReceipt receipt = null) =>
        RunPlaybackSelectionAsync(acceptedStopEpoch, async (generation, request) =>
        {
            if (request?.Program is { } program)
            {
                if (naturalExit is { } exit)
                {
                    await TryStopPlaybackForGeneration(exit.Generation, exit.File).ConfigureAwait(false);
                }
                else if (program.IsMbmplay)
                {
                    await NavigateMbmplayAsync(direction, generation, acceptedStopEpoch, program).ConfigureAwait(false);
                }
                return;
            }

            ChartFile currentFile;
            object locator;
            PlaybackModeSnapshot modes;
            lock (sessionGate)
            {
                currentFile = NowPlayingChart;
                locator = nowPlayingLocator;
                modes = CapturePlaybackModes();
            }
            if (currentFile == null) { return; }
            int currentIndex = playbackQueue.IndexOfPlaybackItem(locator, currentFile);
            if (sender != null && modes.SinglePlay)
            {
                if (!modes.RepeatPlay)
                {
                    await CaptureStopPlayback(closeProcess: true, invalidateInputs: false)().ConfigureAwait(false);
                    return;
                }
                var current = new PlaybackQueueItem(currentIndex, currentFile, locator);
                await StartAtIndex(currentIndex, null, false, generation, request,
                    cursor: PlaybackCandidateCursor.CurrentOnly(current), receipt: receipt).ConfigureAwait(false);
                return;
            }
            if (currentIndex < 0)
            {
                if (sender != null) { await CaptureStopPlayback(closeProcess: true, invalidateInputs: false)().ConfigureAwait(false); }
                return;
            }
            int count = playbackQueue.Count;
            int index = MovePlaybackIndex(currentIndex, direction, count, modes.RepeatPlay);
            var cursor = new PlaybackCandidateCursor(index, count, direction, modes, currentIndex,
                GetPlaybackFolderIdentity(currentFile));
            if (index >= 0 && index < count)
            {
                await StartAtIndex(index, null, false, generation, request, cursor: cursor, capturedModes: modes,
                    preserveCurrentOnInitialEmpty: sender == null, receipt: receipt).ConfigureAwait(false);
            }
            else if (sender != null) { await CaptureStopPlayback(closeProcess: true, invalidateInputs: false)().ConfigureAwait(false); }
        }, stopIfBusy: direction > 0 && sender != null, naturalExit: naturalExit);

    private async Task NavigateMbmplayAsync(int direction, long generation, long acceptedStopEpoch, ExternalPlaybackProgram program)
    {
        int count = playbackQueue.Count;
        int origin = playbackQueue.SelectedIndex;
        if (origin < 0 || origin >= count) { return; }
        PlaybackQueueItem selected = playbackQueue.CapturePlaybackItem(origin);
        if (selected.Locator == null) { return; }

        PlaybackModeSnapshot modes = CapturePlaybackModes();
        int index = MovePlaybackIndex(origin, direction, count, modes.RepeatPlay);
        var cursor = new PlaybackCandidateCursor(index, count, direction, modes, origin, GetPlaybackFolderIdentity(selected.Chart));
        PlaybackQueueItem candidate = FindNextPlaybackCandidate(cursor, program.SupportsBmson, allowsTemporaryInstall: false, program);
        if (candidate.Chart != null)
        {
            await LaunchExternalPlaybackAsync(program, candidate, generation, acceptedStopEpoch).ConfigureAwait(false);
        }
    }

    /// <summary>先行するプレイヤー操作の終端を待ち、以前の演奏を閉じて対象を一回起動します。</summary>
    private async Task LaunchExternalPlaybackAsync(ExternalPlaybackProgram program, PlaybackQueueItem candidate, long generation, long acceptedStopEpoch, bool explicitStart = false)
    {
        ChartFile file = candidate.Chart;
        int currentIndex = playbackQueue.IndexOfPlaybackItem(candidate.Locator, file);
        if (currentIndex < 0) { return; }
        if (!LongPathFileSystem.FileExists(file.Path))
        {
            if (explicitStart) { throw new FileNotFoundException("The chart file does not exist.", file.Path); }
            return;
        }
        if (program.Arguments == null)
        {
            throw new InvalidOperationException("The saved external playback arguments are invalid.");
        }
        var request = new ExternalProgramLaunchRequest(program.IsMbmplay ? "mBMplay.Play" : "ExternalPlayback.Play",
            program.ExecutablePath, file.Path, program.Arguments.Expand(file.Path));

        IBMSPlayer playerToClose = null;
        lock (sessionGate)
        {
            if (!IsCurrentPlaybackGeneration(generation) || acceptedStopEpoch != playbackStopEpoch) { return; }
            if (NowPlayingChart != null)
            {
                playerToClose = ClearPlaybackStateWithoutExternalCall(closeProcess: true);
                generation = playbackGeneration;
            }
        }
        if (playerToClose == null)
        {
            // 表示を解除した先行StopがClose中でも、その操作の終端まで別窓を起動しません。
            await playerOperationGate.WaitAsync().ConfigureAwait(false);
            playerOperationGate.Release();
        }
        else { await CloseCapturedPlayer(playerToClose, generation).ConfigureAwait(false); }

        lock (sessionGate)
        {
            if (!IsCurrentPlaybackGeneration(generation) || acceptedStopEpoch != playbackStopEpoch) { return; }
        }
        currentIndex = playbackQueue.IndexOfPlaybackItem(candidate.Locator, file);
        if (currentIndex < 0) { return; }
        playbackQueue.SelectedIndex = currentIndex;
        SetBmsPlayerHeader(file);
        LaunchExternalProgram(request);
    }

    private void LaunchExternalProgram(ExternalProgramLaunchRequest request)
    {
        ExternalProgramLaunchResult result = externalProgramLaunchGateway.Launch(request);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(result.Diagnostic, result.Exception);
        }
    }

    private static string GetPlaybackFolderIdentity(ChartFile file) =>
        string.IsNullOrWhiteSpace(file?.Path) ? null : Path.GetDirectoryName(file.Path);

    private PlaybackModeSnapshot CapturePlaybackModes() =>
        new(playbackSettings.RepeatPlay, playbackSettings.FolderSkipPlay, playbackSettings.SinglePlay);

    private readonly record struct PlaybackModeSnapshot(bool RepeatPlay, bool FolderSkipPlay, bool SinglePlay);

    private static int MovePlaybackIndex(int index, int direction, int count, bool repeat)
    {
        index += direction;
        if (repeat && index == count) { return 0; }
        if (repeat && index == -1) { return count - 1; }
        return index;
    }

    /// <summary>一要求の方向・送り元folder・一巡予算を保持します。失敗した候補で基準を更新しません。</summary>
    private sealed class PlaybackCandidateCursor(int index, int count, int direction, PlaybackModeSnapshot modes,
        int originIndex, string originFolder, PlaybackQueueItem? initial = null, bool currentOnly = false)
    {
        internal int Index = index;
        internal int Remaining = currentOnly ? 1 : count;
        internal int Count { get; } = count;
        internal int Direction { get; } = direction;
        internal PlaybackModeSnapshot Modes { get; } = modes;
        internal int OriginIndex { get; } = originIndex;
        internal string OriginFolder { get; } = originFolder;
        internal PlaybackQueueItem? Initial = initial;
        internal bool IsCurrentOnly { get; } = currentOnly;

        internal static PlaybackCandidateCursor CurrentOnly(PlaybackQueueItem item) =>
            new(item.Index, 1, 1, default, item.Index, null, item, currentOnly: true);
    }

    /// <summary>各行の訪問時に予算を消費し、利用可能性を先に判定してから固定folder条件を適用します。</summary>
    private PlaybackQueueItem FindNextPlaybackCandidate(PlaybackCandidateCursor cursor, bool supportsBmson, bool allowsTemporaryInstall, ExternalPlaybackProgram program = null)
    {
        while (cursor.Remaining > 0 && (cursor.IsCurrentOnly || cursor.Index >= 0 && cursor.Index < cursor.Count))
        {
            cursor.Remaining--;
            int index = cursor.Index;
            PlaybackQueueItem candidate = cursor.Initial ?? playbackQueue.CapturePlaybackItem(index);
            cursor.Initial = null;
            cursor.Index = MovePlaybackIndex(index, cursor.Direction, cursor.Count, cursor.Modes.RepeatPlay);
            ChartFile chart = candidate.Chart;
            if (chart == null || chart.Kind == ChartFileKind.Bmson && !supportsBmson
                || string.IsNullOrWhiteSpace(chart.Path) || !LongPathFileSystem.FileExists(chart.Path)
                || !allowsTemporaryInstall && NeedsTemporaryInstall(chart)
                || program != null && !program.CanOpen(chart)) { continue; }
            if (!cursor.IsCurrentOnly && cursor.Modes.FolderSkipPlay && index != cursor.OriginIndex
                && string.Equals(cursor.OriginFolder, GetPlaybackFolderIdentity(chart), StringComparison.OrdinalIgnoreCase)) { continue; }
            return candidate;
        }
        return default;
    }

    /// <summary>呼出時に停止境界を捕捉し、曲選択ゲート取得後に次回player要求と形式能力を一回採用して指定行以降を再生します。</summary>
    internal Task StartAtIndex(int index)
    {
        long acceptedStopEpoch = CapturePlaybackStopEpoch();
        return RunPlaybackSelectionAsync(acceptedStopEpoch, (generation, request) =>
            StartAtIndex(index, initialRow: null, useInitialRow: false, generation, request, acceptedStopEpoch: acceptedStopEpoch));
    }

    /// <summary>一要求のcursorで開始し、手動送りの初回候補ゼロだけは元曲を維持します。ロード入力不良後の枯渇は停止します。</summary>
    private async Task StartAtIndex(int index, object initialRow, bool useInitialRow, long generation,
        NextPlaybackPlayerRequest request, Action acceptedSurfaceRequest = null,
        PlaybackModeSnapshot? capturedModes = null, PlaybackCandidateCursor cursor = null, bool preserveCurrentOnInitialEmpty = false, PlaybackInputReceipt receipt = null, long acceptedStopEpoch = 0)
    {
        PlaybackModeSnapshot modes = capturedModes ?? CapturePlaybackModes();
        bool supportsBmson;
        bool allowsTemporaryInstall;
        lock (sessionGate)
        {
            supportsBmson = request?.SupportsBmson ?? RequirePlayer().SupportsBmson;
            allowsTemporaryInstall = request?.AllowsTemporaryInstall ?? bmsPlayer is not (uBMplay or BMIIDXView2015 or LR2body);
        }
        if (cursor == null)
        {
            int count = playbackQueue.Count;
            if (index < 0 || index >= count) { return; }
            PlaybackQueueItem initial = playbackQueue.CapturePlaybackItem(index, useInitialRow ? initialRow : null);
            if (!allowsTemporaryInstall && NeedsTemporaryInstall(initial.Chart))
            {
                temporaryPlaybackOutcome = TemporaryPlaybackOutcome.RequiresInternalPlayer;
                return;
            }
            if (request?.Program is { } program)
            {
                if (initial.Chart is { } chart && program.CanOpen(chart))
                {
                    await LaunchExternalPlaybackAsync(program, initial, generation, acceptedStopEpoch, explicitStart: true).ConfigureAwait(false);
                }
                return;
            }
            if (useInitialRow && (initial.Chart == null || initial.Chart.Kind == ChartFileKind.Bmson && !supportsBmson)) { return; }
            cursor = new(index, count, 1, modes, index, GetPlaybackFolderIdentity(initial.Chart), initial);
        }
        ChartFile failedChart = null;
    ResolveCandidate:
        lock (sessionGate) { if (!IsCurrentPlaybackGeneration(generation)) { return; } }
        PlaybackQueueItem candidate = FindNextPlaybackCandidate(cursor, supportsBmson, allowsTemporaryInstall);
        if (candidate.Chart == null)
        {
            if (!preserveCurrentOnInitialEmpty) { await CaptureStopPlayback(closeProcess: true, invalidateInputs: false)().ConfigureAwait(false); }
            return;
        }
        index = candidate.Index;
        ChartFile bmsFile = candidate.Chart;
        PlaybackStartObservation observation = null;
        Exception temporaryFailure = null;
        if (NeedsTemporaryInstall(bmsFile))
        {
            // 回収・元名復元と受付解放を終えてから、同じ要求のcursorへ入力失敗を戻します。
            if (!chartFileOperations.TryEnter(out IDisposable operationGate))
            {
                // 警告の要否は選曲の終端が明示開始かで判断し、受付の解放後に表示します。
                if (!chartFileOperations.IsAdmissionClosed) { temporaryPlaybackOutcome = TemporaryPlaybackOutcome.Busy; }
                if (failedChart != null)
                {
                    // 候補を続けて探す間だけ残した失敗曲を、同じ要求が開始した世代に限定して解除します。
                    await TryStopPlaybackForGeneration(generation, failedChart).ConfigureAwait(false);
                }
                return;
            }
            (long startedGeneration, PlaybackStartObservation startedObservation, Exception failure) =
                await StartTemporarilyInstalledChart(bmsFile, bmsFile, index,
                    bmsFile.InstallDestination, operationGate, request, generation, acceptedSurfaceRequest, candidate.Locator, receipt).ConfigureAwait(false);
            acceptedSurfaceRequest = null;
            request = null;
            if (failure == null) { return; }
            generation = startedGeneration;
            observation = startedObservation;
            temporaryFailure = failure;
        }
        else
        {
            long? appliedGeneration;
            try { appliedGeneration = await ApplyPlayerForNextPlaybackAsync(request, generation).ConfigureAwait(false); }
            finally { PostPlayerSurfaceRequest(acceptedSurfaceRequest); }
            acceptedSurfaceRequest = null;
            request = null;
            if (!appliedGeneration.HasValue) { return; }
            long? startedGeneration = BeginPlaybackCore(bmsFile, appliedGeneration.Value, candidate.Locator);
            if (!startedGeneration.HasValue) { return; }
            generation = startedGeneration.Value;
            if (index >= 0) { playbackQueue.SelectedIndex = index; }
        }
        try
        {
            if (temporaryFailure != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(temporaryFailure).Throw(); }
            Task<bool> playStartTask = TryPlayStart(
                generation,
                bmsFile.Path,
                OnNaturalPlaybackExit,
                out observation, receipt: receipt);
            if (!await playStartTask.ConfigureAwait(false))
            {
                receipt?.CaptureFailure(new InvalidOperationException("The playback start was rejected."));
                return;
            }
        }
        catch (OperationCanceledException canceled)
        {
            receipt?.CaptureFailure(canceled);
            if (!IsPlaybackStartObservationCompleted(observation))
            {
                TryClearPlaybackForStartObservation(observation);
            }
            return;
        }
        catch (Exception value) when (NextSongPreloadOwner.IsInputFailure(value))
        {
            receipt?.CaptureFailure(value);
            if (IsPlaybackStartObservationCompleted(observation)
                || (observation != null && !IsCurrentPlaybackObservation(observation)))
            {
                return;
            }
            warnInvalidChart(value);
            preserveCurrentOnInitialEmpty = false;
            if (cursor.Remaining <= 0)
            {
                TryClearPlaybackForStartObservation(observation);
                return;
            }
            failedChart = bmsFile;
            goto ResolveCandidate;
        }
        catch (Exception ex)
        {
            receipt?.CaptureFailure(ex);
            StopAfterPlaybackStartFailure(observation, ex);
            return;
        }
        NotifyPlaybackStarted(generation);
    }

    /// <summary>パッケージ内の相対配置を保った一時素材で開始し、既存のReadyと保持時間の後に所有物を回収して元の譜面名を復元します。残留は受付解放後に一度だけ通知し、開始失敗と独立した回収失敗を呼出元の候補探索へ返します。</summary>
    private async Task<(long Generation, PlaybackStartObservation Observation, Exception Failure)> StartTemporarilyInstalledChart(
        ChartFile playbackChart,
        ChartFile bmsFile,
        int index,
        string installDestination,
        IDisposable operationGate,
        NextPlaybackPlayerRequest request,
        long expectedGeneration,
        Action acceptedSurfaceRequest,
        object locator, PlaybackInputReceipt receipt)
    {
        long generation = 0;
        Exception primaryFailure = null;
        PlaybackStartObservation playbackStartObservation = null;
        var temporaryFiles = new temporarilyCopyFiles(wait: (int)TemporaryPreviewHold.TotalMilliseconds);
        try
        {
            using (operationGate)
            {
                long? appliedGeneration;
                try
                {
                    if (library == null)
                    {
                        throw new InvalidOperationException("Playback library must be attached before temporary-install playback.");
                    }
                    appliedGeneration = await ApplyPlayerForNextPlaybackAsync(request, expectedGeneration).ConfigureAwait(false);
                }
                finally { PostPlayerSurfaceRequest(acceptedSurfaceRequest); }
                if (!appliedGeneration.HasValue) { return (generation, playbackStartObservation, primaryFailure); }
                long? startedGeneration = BeginPlaybackCore(bmsFile, appliedGeneration.Value, locator);
                if (!startedGeneration.HasValue) { return (generation, playbackStartObservation, primaryFailure); }
                generation = startedGeneration.Value;
                playbackQueue.SelectedIndex = index;
                ChartPackage chartPackage = library.ChartPackagesPending
                .FirstOrDefault(package => ContainsChartTarget(package, playbackChart));
                if (chartPackage == null)
                {
                    chartPackage = ChartPackage.FromChartEntries([PackageChartEntry.FromChart(playbackChart)]);
                    chartPackage.delete_parent = false;
                }

                string originalPath = bmsFile.Path;
                string workingPath = originalPath;
                bool directoryPackage = LongPathFileSystem.DirectoryExists(chartPackage.path);
                string sourceRoot = directoryPackage ? chartPackage.path : Path.GetDirectoryName(originalPath);
                Task<bool> playbackStartTask = null;
                try
                {
                    string temporaryPath = FindTemporaryPlaybackSourcePath(originalPath, sourceRoot, installDestination);
                    if (!string.Equals(originalPath, temporaryPath, StringComparison.OrdinalIgnoreCase))
                    {
                        LongPathFileSystem.MoveFile(originalPath, temporaryPath, overwrite: false);
                        workingPath = temporaryPath;
                    }

                    List<string> sourceFiles = [];
                    if (directoryPackage)
                    {
                        string[] permittedExtensions =
                        [
                            .. ChartFileKindResolver.BmsExtensions,
                            ".bmson",
                        .. ChartResourceExtensions.AudioExtensions,
                        .. ChartResourceExtensions.ImageExtensions,
                    ];
                        sourceFiles = [.. LongPathFileSystem.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
                        .Where(file => permittedExtensions.Any(extension => file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))];
                    }
                    else
                    {
                        sourceFiles.Add(workingPath);
                    }

                    using (temporaryFiles)
                    {
                        temporaryFiles.CopyFiles(sourceFiles, sourceRoot, installDestination);
                        string playbackPath = Path.Combine(installDestination, Path.GetRelativePath(sourceRoot, workingPath));
                        try
                        {
                            playbackStartTask = TryPlayStart(
                                generation,
                                playbackPath,
                                OnNaturalPlaybackExit,
                                out playbackStartObservation,
                                allowPreload: false, receipt: receipt,
                                temporaryBgaResources: temporaryFiles.CreateBgaResources(playbackPath, sourceRoot, installDestination, directoryPackage));
                            if (!await playbackStartTask.ConfigureAwait(false))
                            {
                                receipt?.CaptureFailure(new InvalidOperationException("The temporary playback start was rejected."));
                                return (generation, playbackStartObservation, primaryFailure);
                            }
                        }
                        catch (OperationCanceledException canceled)
                        {
                            receipt?.CaptureFailure(canceled);
                            if (!IsPlaybackStartObservationCompleted(playbackStartObservation))
                            {
                                TryClearPlaybackForStartObservation(playbackStartObservation);
                            }
                            return (generation, playbackStartObservation, primaryFailure);
                        }
                        catch (Exception ex)
                        {
                            primaryFailure = ex;

                        }
                    }
                }
                catch (Exception failure)
                {
                    primaryFailure = failure;
                    throw;
                }
                finally
                {
                    if (!string.Equals(originalPath, workingPath, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            LongPathFileSystem.MoveFile(workingPath, originalPath, overwrite: false);
                            workingPath = originalPath;
                        }
                        catch (Exception restoreFailure) when (primaryFailure != null)
                        {
                            ReportTemporaryPlaybackCleanupFailure(restoreFailure, "restore", workingPath, originalPath);
                            primaryFailure = new AggregateException(primaryFailure, restoreFailure);
                        }
                    }
                }
                if (primaryFailure != null && temporaryFiles.CleanupFailure is Exception cleanupFailure)
                {
                    primaryFailure = new AggregateException(primaryFailure, cleanupFailure);
                }
                if (playbackStartTask != null && primaryFailure == null)
                {
                    NotifyPlaybackStarted(generation);
                }
            }
            return (generation, playbackStartObservation, primaryFailure);
        }
        catch
        {
            try { await TryStopPlaybackForGeneration(generation, bmsFile).ConfigureAwait(false); }
            catch (Exception stopFailure)
            {
                ReportTemporaryPlaybackCleanupFailure(stopFailure, "stop", bmsFile.Path, null);
            }
            throw;
        }
        finally
        {
            // usingによる全回収、元名復元の試行、変更受付の解放後に操作単位で一度だけ案内します。
            if (temporaryFiles.HasCleanupFailure)
            {
                try { await playbackDialogs.NotifyTemporaryFilesRemainAsync(installDestination).ConfigureAwait(false); }
                catch (Exception notificationFailure)
                {
                    Task.FromException(notificationFailure).ObserveFault("PlaybackPanel.TemporaryFilesRemainNotification");
                }
            }
        }
    }

    /// <summary>入力元の兄弟と同相対の配置先のファイル・ディレクトリを避け、既存の末尾「_」規則で最終名を決めます。探索中は入力元を移動せず、配置先が空なら元名を維持します。</summary>
    private static string FindTemporaryPlaybackSourcePath(string originalPath, string sourceRoot, string installDestination)
    {
        string candidate = originalPath;
        while (LongPathFileSystem.EntryExists(Path.Combine(installDestination, Path.GetRelativePath(sourceRoot, candidate)))
            || (!string.Equals(candidate, originalPath, StringComparison.OrdinalIgnoreCase)
                && LongPathFileSystem.EntryExists(candidate)))
        {
            string name = Path.GetFileNameWithoutExtension(candidate) + "_" + Path.GetExtension(candidate);
            candidate = Path.Combine(Path.GetDirectoryName(originalPath), name);
        }
        return candidate;
    }

    /// <summary>元の試聴失敗を保持したまま、復元・停止の二次失敗を対象path付きで局所診断します。</summary>
    private static void ReportTemporaryPlaybackCleanupFailure(Exception failure, string operation, string path, string restorePath)
    {
        try { NLogWrapper.FileLogger?.Warn(failure, $"temporary_preview_{operation}_failed path={path} restorePath={restorePath}"); }
        catch { /* 任意の診断故障で主失敗を変更しません。 */ }
    }

    private static bool ContainsChartTarget(ChartPackage chartPackage, ChartFile chart)
    {
        return chartPackage != null
            && chart != null
            && (chartPackage.ChartEntries ?? []).Any(entry => entry?.IsSameChartTarget(chart) == true);
    }

    /// <summary>譜面変更受付の内側で未開始入力を失効させ、準備と一時配置の回収へ合流して現playerの実停止を待ちます。</summary>
    /// <remarks>呼出側はChartFileOperationSynchronizerを保持します。L中のUI Stopは許可しますが、その世代更新を資源停止済みとは扱いません。終了受付・Close故障では成功を返さず、物理変更へ進ませません。</remarks>
    internal async Task StopPlaybackForMutationAsync()
    {
        lock (sessionGate)
        {
            if (shutdownStarted) { throw new OperationCanceledException(); }
            playbackStopEpoch++;
            ClearPlaybackStateWithoutExternalCall(closeProcess: true);
        }
        await playbackInputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(CaptureBgaRelease(), CloseActiveAudioForMutationAsync()).ConfigureAwait(false);
            // terminal側へ停止を委ねた場合は、変更側を成功として物理書込みへ進めません。
            if (shutdownStarted) { throw new OperationCanceledException(); }
        }
        finally { playbackInputGate.Release(); }
    }

    private async Task CloseActiveAudioForMutationAsync()
    {
        IBMSPlayer player;
        long stoppedGeneration;
        await playerOperationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (sessionGate)
            {
                if (shutdownStarted) { throw new OperationCanceledException(); }
                // Lと入力gateが新規開始を防ぎ、操作gateが置換旧playerの回収へ合流します。
                // UI Stopの世代変化によらず、この現playerの実Closeを変更前停止が所有します。
                player = bmsPlayer;
                stoppedGeneration = playbackGeneration;
            }
            await ClosePlayerAsync(player).ConfigureAwait(false);
        }
        finally { playerOperationGate.Release(); }
        RefreshClosedPlayer(player, stoppedGeneration);
    }

    /// <summary>旧表示を解除し、形式共通の譜面を新しい世代の現行選曲として所有します。終了受付後は状態を変更しません。</summary>
    internal long BeginPlayback(ChartFile bmsFile, int rowIndex)
    {
        ArgumentNullException.ThrowIfNull(bmsFile);
        lock (sessionGate) { if (shutdownStarted) { return playbackGeneration; } }
        PlaybackQueueItem item = playbackQueue.CapturePlaybackItem(rowIndex);
        object locator = PlaybackQueueItem.SameChart(item.Chart, bmsFile) ? item.Locator : null;
        long? generation = BeginPlaybackCore(bmsFile, locator: locator);
        lock (sessionGate) { return generation ?? playbackGeneration; }
    }

    /// <summary>停止による失効確認と現在曲の確定を同じsession排他内で行い、同一要求自身の更新世代を返します。</summary>
    private long? BeginPlaybackCore(ChartFile bmsFile, long? expectedGeneration = null, object locator = null)
    {
        if (bmsFile == null)
        {
            throw new ArgumentNullException(nameof(bmsFile));
        }

        long generation;
        lock (sessionGate)
        {
            if (shutdownStarted || (expectedGeneration.HasValue && !IsCurrentPlaybackGeneration(expectedGeneration.Value)))
            {
                return null;
            }
            AdvancePlaybackGeneration(keepViewerSession: bmsPlayer is InternalBMSAutoPlayerSoundOnly);
            ClearCurrentPlaybackStatus();
            // 同じ内蔵プレイヤーでも、旧曲の解放や新曲の準備を待つ前に絶対シークを無効にします。
            if (bmsPlayer is InternalBMSAutoPlayerSoundOnly) { CurrentlyPlayingDuration = TimeSpan.MinValue; }
            nowPlayingLocator = locator;
            NowPlayingChart = bmsFile;
            PlaybackStatus = ChartFileStatus.NONE;
            SetBmsPlayerHeader(bmsFile);
            generation = playbackGeneration;
        }
        DispatchPlaybackEvent(PlaybackStarting, generation);
        return generation;
    }

    internal void NotifyPlaybackStarted(long expectedGeneration)
    {
        DispatchPlaybackEvent(PlaybackStarted, expectedGeneration);
    }

    /// <summary>通常の停止を行う。再開可能な受付を維持し、終了受付後は terminal に解放を委ねる。</summary>
    internal Task StopPlayback(bool closeProcess = false) => AcceptStopPlayback(closeProcess)();

    /// <summary>停止を同期受付して未開始入力と現曲を失効させ、捕捉したplayerだけを停止する処理を返します。</summary>
    internal Func<Task> AcceptStopPlayback(bool closeProcess = false) => CaptureStopPlayback(closeProcess, invalidateInputs: true);

    private Func<Task> CaptureStopPlayback(bool closeProcess, bool invalidateInputs)
    {
        IBMSPlayer playerToClose;
        long stoppedGeneration;
        lock (sessionGate)
        {
            if (shutdownStarted) { return () => Task.CompletedTask; }
            if (invalidateInputs) { playbackStopEpoch++; }
            playerToClose = ClearPlaybackStateWithoutExternalCall(closeProcess || bmsPlayer is INextSongPreloadPlayer);
            stoppedGeneration = playbackGeneration;
        }
        return () => CloseCapturedPlayer(playerToClose, stoppedGeneration);
    }

    private IBMSPlayer ClearPlaybackStateWithoutExternalCall(bool closeProcess)
    {
        IBMSPlayer playerToClose = closeProcess ? bmsPlayer : null;
        if (!closeProcess || playerToClose != null)
        {
            AdvancePlaybackGeneration();
        }
        ClearCurrentPlaybackStatus();
        NowPlayingChart = null;
        return playerToClose;
    }

    private Task CloseCapturedPlayer(IBMSPlayer player, long stoppedGeneration, bool forShutdown = false)
        => Task.WhenAll(CaptureBgaRelease(), CloseCapturedAudioPlayer(player, stoppedGeneration, forShutdown));

    private async Task CloseCapturedAudioPlayer(IBMSPlayer player, long stoppedGeneration, bool forShutdown)
    {
        if (player == null)
        {
            return;
        }
        await playerOperationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // capture 済みの通常停止が terminal close 後に player を再度操作しない。
            lock (sessionGate)
            {
                if ((shutdownStarted && !forShutdown) || !ReferenceEquals(player, bmsPlayer)
                    || stoppedGeneration != playbackGeneration) { return; }
            }
            await ClosePlayerAsync(player).ConfigureAwait(false);
        }
        finally { playerOperationGate.Release(); }
        RefreshClosedPlayer(player, stoppedGeneration);
    }

    private static Task ClosePlayerAsync(IBMSPlayer player) => player switch
    {
        null => Task.CompletedTask,
        INextSongPreloadPlayer preloadPlayer => preloadPlayer.CloseAsync(),
        _ => Task.Run(player.CloseProcess)
    };

    private void RefreshClosedPlayer(IBMSPlayer player, long stoppedGeneration)
    {
        if (player == null) { return; }
        DispatchToUi(() =>
        {
            lock (sessionGate)
            {
                if (ReferenceEquals(player, bmsPlayer) && stoppedGeneration == playbackGeneration)
                {
                    RefreshPlayerState(player);
                }
            }
        });
    }

    /// <summary>利用者の明示的な操作として一時停止を切り替える。終了受付後は player を操作しない。</summary>
    /// <remarks>シークのドラッグが予約した再開を取り消し、ドラッグの終了が明示操作の結果を上書きしないようにします。</remarks>
    internal void TogglePause()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            seekDragPausedGeneration = null;
            TogglePauseCore();
        }
    }

    /// <summary>シークのドラッグの開始を受け付け、再生中なら同期的に一時停止します。</summary>
    /// <remarks>
    /// 連続したシークは移動ごとに音声の予約を作り直すため、再生したままでは移動の合間に短い音が出ます。
    /// 同じドラッグの二回目以降の呼出し、終了受付後、再生中以外（明示的な一時停止・準備中・停止）では player を操作しません。
    /// 切替の失敗は再生失敗の通知へ渡し、入力イベントの呼出し元へ送出しません。
    /// </remarks>
    internal void BeginSeekDrag()
    {
        try
        {
            lock (sessionGate)
            {
                if (shutdownStarted || seekDragActive || (bmsPlayer is InternalBMSAutoPlayerSoundOnly && !ShowSeekBar))
                {
                    return;
                }
                seekDragActive = true;
                if (!IsPlaying)
                {
                    return;
                }
                TogglePauseCore();
                seekDragPausedGeneration = playbackGeneration;
            }
        }
        catch (Exception exception)
        {
            Task.FromException(exception).ObserveFault("PlaybackPanel.SeekDrag");
            NotifyPlaybackFailureSafely(exception);
        }
    }

    /// <summary>シークのドラッグの終了を受け付け、開始時に一時停止した同じ再生世代が一時停止のままなら再開します。</summary>
    /// <remarks>
    /// 再開の予約は一回だけ消費するため、終了の通知が重複しても、切替に失敗しても、再び切り替えません。
    /// 曲の切替・停止で再生世代が変わった場合と、利用者が明示的に切り替えた場合は、その状態を保ちます。
    /// </remarks>
    internal void EndSeekDrag()
    {
        try
        {
            lock (sessionGate)
            {
                long? pausedGeneration = seekDragPausedGeneration;
                seekDragActive = false;
                seekDragPausedGeneration = null;
                if (shutdownStarted || pausedGeneration != playbackGeneration || !IsPaused)
                {
                    return;
                }
                TogglePauseCore();
            }
        }
        catch (Exception exception)
        {
            Task.FromException(exception).ObserveFault("PlaybackPanel.SeekDrag");
            NotifyPlaybackFailureSafely(exception);
        }
    }

    /// <summary>表示状態と player の一時停止を切り替えます。呼出し元が終了受付前であることを確認します。</summary>
    private void TogglePauseCore()
    {
        lock (sessionGate)
        {
            if (NowPlayingChart != null)
            {
                if (IsPlaying)
                {
                    PlaybackStatus &= ~ChartFileStatus.PLAYALL;
                    PlaybackStatus |= ChartFileStatus.PAUSE;
                }
                else if (IsPaused)
                {
                    PlaybackStatus &= ~ChartFileStatus.PLAYALL;
                    PlaybackStatus |= ChartFileStatus.PLAY;
                }
                RaisePlaybackStatusPropertiesChanged();
            }
            RequirePlayer().PausePlayingBMSfileToggle();
            RefreshPracticeState();
        }
    }

    private void SetLoopPoint(bool isStart) =>
        RunPracticeOperation(() => CanSetLoopPoint, player => player.CaptureLoopPointSetting(isStart), changesTime: false);

    private void SetLoopEnabled(bool enabled) =>
        RunPracticeOperation(() => CanToggleLoop, player => player.CaptureLoopSwitch(enabled), changesTime: true);

    private void SeekAdjacentMeasure(bool forward) =>
        RunPracticeOperation(() => CanSetLoopPoint && IsPaused,
            player => player.CaptureAdjacentMeasureSeek(forward), changesTime: true);

#nullable enable annotations
    private void RunPracticeOperation(Func<bool> canOperate, Func<InternalBMSAutoPlayerSoundOnly, Action?> capture, bool changesTime)
    {
        InternalBMSAutoPlayerSoundOnly? player;
        Action? operation;
        long generation;
        lock (sessionGate)
        {
            player = bmsPlayer as InternalBMSAutoPlayerSoundOnly;
            if (player == null || !ShowSeekBar || !canOperate())
            {
                return;
            }
            generation = playbackGeneration;
            operation = capture(player);
        }
        if (operation == null)
        {
            return;
        }

        // 同じ内蔵アダプターで曲を替えても、受付時のエンジンだけを操作します。
        operation();
        lock (sessionGate)
        {
            if (!IsCurrentPlaybackGeneration(generation) || !ReferenceEquals(player, bmsPlayer))
            {
                return;
            }
            if (changesTime)
            {
                RaisePropertyChanged(nameof(CurrentlyPlayingTime));
            }
            RefreshPracticeState();
        }
    }
#nullable restore annotations

    private BMSPlaybackPracticeState ReadSessionPracticeState() =>
        ShowSeekBar && bmsPlayer is InternalBMSAutoPlayerSoundOnly player
            ? player.GetPracticeState() : BMSPlaybackPracticeState.Empty;

    private void RefreshPracticeState()
    {
        // 定期時刻通知は反復・小節の公開値が変化した場合だけ、現曲の状態を確定し直します。
        if (ReferenceEquals(PracticeState, ReadSessionPracticeState()))
        {
            return;
        }

        BMSPlaybackPracticeState previous;
        BMSPlaybackPracticeState state;
        lock (sessionGate)
        {
            previous = practiceState;
            state = ReadSessionPracticeState();
            if (ReferenceEquals(previous, state))
            {
                return;
            }
            Volatile.Write(ref practiceState, state);
        }
        if (previous.LoopStart != state.LoopStart) { RaisePropertyChanged(nameof(LoopStart)); }
        if (previous.LoopEnd != state.LoopEnd) { RaisePropertyChanged(nameof(LoopEnd)); }
        if (previous.CanSetLoopPoint != state.CanSetLoopPoint) { RaisePropertyChanged(nameof(CanSetLoopPoint)); }
        if (previous.HasLoopRange != state.HasLoopRange) { RaisePropertyChanged(nameof(CanToggleLoop)); }
        if (previous.IsLoopEnabled != state.IsLoopEnabled) { RaisePropertyChanged(nameof(IsPracticeLoopEnabled)); }
        if (previous.CanSeekPreviousMeasure != state.CanSeekPreviousMeasure) { RaisePropertyChanged(nameof(CanSeekPreviousMeasure)); }
        if (previous.CanSeekNextMeasure != state.CanSeekNextMeasure) { RaisePropertyChanged(nameof(CanSeekNextMeasure)); }
    }

    /// <summary>再生位置を先頭へ戻す。終了受付後は player を操作しない。</summary>
    internal void RestartPlayingBmsFile()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            RequirePlayer().RestartPlayingBMSfile();
            RefreshPracticeState();
        }
    }

    /// <summary>早送りを開始する。終了受付後は player を操作しない。</summary>
    internal void FastForwardStart()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            if (NowPlayingChart != null)
            {
                PlaybackStatus |= ChartFileStatus.FORWARD;
                RaisePlaybackStatusPropertiesChanged();
            }
            RequirePlayer().FastForwardPlayingBMSfileStart();
            RefreshPracticeState();
        }
    }

    /// <summary>早送りを終える。終了受付後は player を操作しない。</summary>
    internal void FastForwardEnd()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            if (NowPlayingChart != null)
            {
                PlaybackStatus &= ~ChartFileStatus.FORWARD;
                RaisePlaybackStatusPropertiesChanged();
            }
            RequirePlayer().FastForwardPlayingBMSfileEnd();
        }
    }

    /// <summary>巻き戻しを開始する。終了受付後は player を操作しない。</summary>
    internal void FastBackwardStart()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            if (NowPlayingChart != null)
            {
                PlaybackStatus |= ChartFileStatus.BACKWARD;
                RaisePlaybackStatusPropertiesChanged();
            }
            RequirePlayer().FastBackwardPlayingBMSfileStart();
            RefreshPracticeState();
        }
    }

    /// <summary>巻き戻しを終える。終了受付後は player を操作しない。</summary>
    internal void FastBackwardEnd()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            if (NowPlayingChart != null)
            {
                PlaybackStatus &= ~ChartFileStatus.BACKWARD;
                RaisePlaybackStatusPropertiesChanged();
            }
            RequirePlayer().FastBackwardPlayingBMSfileEnd();
        }
    }

    /// <summary>player の情報表示を切り替える。終了受付後は操作しない。</summary>
    internal void ShowInfo()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            RequirePlayer().ShowInfo();
        }
    }

    /// <summary>player の effect 表示を切り替える。終了受付後は操作しない。</summary>
    internal void ShowEffect()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            RequirePlayer().ShowEffect();
        }
    }

    /// <summary>player のプレイ側を切り替える。終了受付後は操作しない。</summary>
    internal void ChangePlayside()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            RequirePlayer().ChangePlayside();
        }
    }

    /// <summary>player のハイスピードを上げる。終了受付後は操作しない。</summary>
    internal void IncreaseHighSpeed()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            RequirePlayer().IncreaseHighSpeed();
        }
    }

    /// <summary>player のハイスピードを下げる。終了受付後は操作しない。</summary>
    internal void DecreaseHighSpeed()
    {
        lock (sessionGate)
        {
            if (shutdownStarted)
            {
                return;
            }
            RequirePlayer().DecreaseHighSpeed();
        }
    }

    /// <summary>
    /// Gets the active playback title shown in the panel header.
    /// </summary>
    public string PlayerHeaderTitle => bmsPlayerHeaderTitle;

    /// <summary>
    /// Gets the active playback subtitle shown in the panel header.
    /// </summary>
    public string PlayerHeaderSubtitle => bmsPlayerHeaderSubtitle;

    /// <summary>
    /// Gets the active playback artist shown in the panel header.
    /// </summary>
    public string PlayerHeaderArtist => bmsPlayerHeaderArtist;

    /// <summary>
    /// Gets the BMS player title cache used when the BMS panel is active.
    /// </summary>
    internal string BmsPlayerHeaderTitle => bmsPlayerHeaderTitle;

    /// <summary>
    /// Gets the BMS player subtitle cache used when the BMS panel is active.
    /// </summary>
    internal string BmsPlayerHeaderSubtitle => bmsPlayerHeaderSubtitle;

    /// <summary>
    /// Gets the BMS player artist cache used when the BMS panel is active.
    /// </summary>
    internal string BmsPlayerHeaderArtist => bmsPlayerHeaderArtist;

    /// <summary>
    /// 現在再生へ即時反映する音量候補です。保存済み値は操作終端まで変更しません。
    /// </summary>
    public int PlayerVolume
    {
        get => playbackSettings.PlayerVolume;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (shutdownStarted || value == PlayerVolume) { return; }
            playbackSettings.PlayerVolume = value;
            panelAudio = panelAudio with { MasterVolume = value };
            RaisePropertyChanged(nameof(PlayerVolume));
            bmsPlayer?.VolumeChanged(value);
        }
    }

    /// <summary>現在の内蔵再生へ即時反映するキー音の音量候補です。操作終端で全曲共通の値として保存します。</summary>
    public int KeyVolume
    {
        get => playbackSettings.KeyVolume;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (shutdownStarted || value == KeyVolume) { return; }
            playbackSettings.KeyVolume = value;
            panelAudio = panelAudio with { KeyVolume = value };
            RaisePropertyChanged(nameof(KeyVolume));
            ApplyBusVolumes(panelAudio);
        }
    }

    /// <summary>現在の内蔵再生へ即時反映するBGMの音量候補です。操作終端で全曲共通の値として保存します。</summary>
    public int BgmVolume
    {
        get => playbackSettings.BgmVolume;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (shutdownStarted || value == BgmVolume) { return; }
            playbackSettings.BgmVolume = value;
            panelAudio = panelAudio with { BgmVolume = value };
            RaisePropertyChanged(nameof(BgmVolume));
            ApplyBusVolumes(panelAudio);
        }
    }

    /// <summary>内蔵再生の実効速度です。速度を操作したときは0.50〜2.00の0.05刻みを使います。</summary>
    public double PlaybackSpeed
    {
        get => panelAudio.Speed;
        set
        {
            PlaybackPanelAudioSnapshot current = panelAudio;
            if (shutdownStarted || !double.IsFinite(value) || value == current.Speed) { return; }

            double speed = Math.Round(Math.Clamp(value, 0.5d, 2d) * 20d, MidpointRounding.AwayFromZero) / 20d;
            if (speed == current.Speed) { return; }

            SetPlaybackTuning(current, current with
            {
                Speed = speed,
                Pitch = current.LinkSpeedAndPitch ? 12d * Math.Log2(speed) : current.Pitch
            });
        }
    }

    /// <summary>内蔵再生の実効音程です。音程を操作したときは−12〜+12の1半音刻みを使います。</summary>
    public double PlaybackPitch
    {
        get => panelAudio.Pitch;
        set
        {
            PlaybackPanelAudioSnapshot current = panelAudio;
            if (shutdownStarted || !double.IsFinite(value) || value == current.Pitch) { return; }

            double pitch = Math.Round(Math.Clamp(value, -12d, 12d), MidpointRounding.AwayFromZero);
            if (pitch == current.Pitch) { return; }

            SetPlaybackTuning(current, current with
            {
                Speed = current.LinkSpeedAndPitch ? Math.Pow(2d, pitch / 12d) : current.Speed,
                Pitch = pitch
            });
        }
    }

    /// <summary>内蔵再生の速度と音程を連動させます。保存に成功した切替だけを適用します。</summary>
    public bool LinkSpeedAndPitch
    {
        get => panelAudio.LinkSpeedAndPitch;
        set
        {
            PlaybackPanelAudioSnapshot current = panelAudio;
            if (value == current.LinkSpeedAndPitch || shutdownStarted
                || !ShowsInternalAudioControls || !CanControlPlaybackSession) { return; }

            try { playbackSettings.CommitLinkSpeedAndPitch(value); }
            catch (Exception failure)
            {
                ReportPlaybackSettingsSaveFailure(failure);
                RaisePropertyChanged(nameof(LinkSpeedAndPitch));
                return;
            }

            SetPlaybackTuning(current, current with
            {
                Pitch = value ? 12d * Math.Log2(current.Speed) : current.Pitch,
                LinkSpeedAndPitch = value
            });
        }
    }

    private void ApplyBusVolumes(PlaybackPanelAudioSnapshot snapshot) =>
        (bmsPlayer as InternalBMSAutoPlayerSoundOnly)?.SetBusVolumes(snapshot.KeyVolume, snapshot.BgmVolume);

    private void SetPlaybackTuning(PlaybackPanelAudioSnapshot previous, PlaybackPanelAudioSnapshot next)
    {
        panelAudio = next;
        (bmsPlayer as InternalBMSAutoPlayerSoundOnly)?.SetPlaybackTuning(next.Speed, next.Pitch, next.LinkSpeedAndPitch);
        if (previous.Speed != next.Speed) { RaisePropertyChanged(nameof(PlaybackSpeed)); }
        if (previous.Pitch != next.Pitch) { RaisePropertyChanged(nameof(PlaybackPitch)); }
        if (previous.LinkSpeedAndPitch != next.LinkSpeedAndPitch) { RaisePropertyChanged(nameof(LinkSpeedAndPitch)); }
    }

    /// <summary>音量操作の最終値だけを保存し、保存失敗では表示と現在再生を最新の確定音量へ戻します。同値の終端通知は保存しません。</summary>
    internal void CompleteVolumeAdjustment()
    {
        try { playbackSettings.CommitVolumeAdjustments(); }
        catch (Exception failure)
        {
            PlaybackPanelAudioSnapshot attempted = panelAudio;
            RefreshAudioVolumesFromSettings();
            PlaybackPanelAudioSnapshot restored = panelAudio;
            if (attempted.MasterVolume != restored.MasterVolume)
            {
                try { bmsPlayer?.VolumeChanged(restored.MasterVolume); }
                catch (Exception restoreFailure) { Task.FromException(restoreFailure).ObserveFault("PlaybackPanel.VolumeRestore"); }
            }
            if (attempted.KeyVolume != restored.KeyVolume || attempted.BgmVolume != restored.BgmVolume)
            {
                ApplyBusVolumes(restored);
            }
            ReportPlaybackSettingsSaveFailure(failure);
        }
    }

    private void RefreshAudioVolumesFromSettings()
    {
        panelAudio = panelAudio with { MasterVolume = PlayerVolume, KeyVolume = KeyVolume, BgmVolume = BgmVolume };
        RaisePropertyChanged(nameof(PlayerVolume));
        RaisePropertyChanged(nameof(KeyVolume));
        RaisePropertyChanged(nameof(BgmVolume));
    }

    private void ReportPlaybackSettingsSaveFailure(Exception failure)
    {
        if (shutdownStarted) { Task.FromException(failure).ObserveFault("PlaybackPanel.SettingsSaveDuringShutdown"); }
        else
        {
            try { reportSettingsSaveFailure(failure); }
            catch (Exception notificationFailure) { Task.FromException(notificationFailure).ObserveFault("PlaybackPanel.SettingsSaveFailureNotification"); }
        }
    }

    /// <summary>
    /// Updates the BMS player header cache from the currently selected or playing BMS file.
    /// </summary>
    /// <param name="bmsFile">BMS file whose metadata should be displayed.</param>


    /// <summary>共通譜面の既存metadataをヘッダーへ接続します。nullは表示対象を解除します。</summary>
#nullable enable annotations
    internal void SetBmsPlayerHeader(ChartFile? bmsFile)
    {
        DisplayedChart = bmsFile;
        bool changed = SetHeaderValue(ref bmsPlayerHeaderTitle, bmsFile?.RawTitle ?? string.Empty)
            | SetHeaderValue(ref bmsPlayerHeaderSubtitle, bmsFile?.Subtitle ?? string.Empty)
            | SetHeaderValue(ref bmsPlayerHeaderArtist, bmsFile?.Artist ?? string.Empty);
        if (changed)
        {
            RaisePlayerHeaderPropertiesChanged();
        }
    }
#nullable restore annotations

    private static bool SetHeaderValue(ref string storage, string value)
    {
        value ??= string.Empty;
        if (storage == value)
        {
            return false;
        }

        storage = value;
        return true;
    }

    private void RaisePlayerHeaderPropertiesChanged()
    {
        RaisePropertyChanged(nameof(PlayerHeaderTitle));
        RaisePropertyChanged(nameof(PlayerHeaderSubtitle));
        RaisePropertyChanged(nameof(PlayerHeaderArtist));
    }

    private void ClearCurrentPlaybackStatus()
    {
        if (NowPlayingChart == null)
        {
            return;
        }

        PlaybackStatus &= ~ChartFileStatus.PLAYALL;
        RaisePlaybackStatusPropertiesChanged();
    }

    private void RaisePlaybackStatusPropertiesChanged()
    {
        RaisePropertyChanged(nameof(IsPlaying));
        RaisePropertyChanged(nameof(IsPaused));
        RaisePropertyChanged(nameof(IsStoppedOrPaused));
        RaisePropertyChanged(nameof(IsPlaybackReady));
        RaisePropertyChanged(nameof(ShowSeekBar));
        RaisePropertyChanged(nameof(IsInfoAvailable));
        RefreshPracticeState();
    }

    private void SetPlaybackSetting(bool currentValue, bool newValue, Action<bool> assign, string propertyName)
    {
        if (currentValue != newValue)
        {
            lock (sessionGate) { assign(newValue); }
            RaisePropertyChanged(propertyName);
        }
    }

    /// <summary>保存済みの画像・音量・再生モード設定を通知します。player能力は実置換完了時に通知します。</summary>
    internal void NotifySettingsChanged()
    {
        RaisePropertyChanged(nameof(PlayerPanelState));
        RaisePropertyChanged(nameof(PlayerPanelExpandedView));
        RaisePropertyChanged(nameof(RepeatPlayMode));
        RaisePropertyChanged(nameof(FolderSkipPlayMode));
        RaisePropertyChanged(nameof(SinglePlayMode));
        RaisePropertyChanged(nameof(UseExternalPanelImage));
        RaisePropertyChanged(nameof(StagefilePath));
        RefreshAudioVolumesFromSettings();
        RaisePlayerHeaderPropertiesChanged();
    }

    private void NotifyCurrentPlaybackControlsChanged()
    {
        SyncAutoPanelSequence();
        RaisePropertyChanged(nameof(ControlsPlayerKind));
        RaisePropertyChanged(nameof(ShowsInternalAudioControls));
        RaisePropertyChanged(nameof(CanControlPlaybackSession));
        RaisePropertyChanged(nameof(CanStopPlayback));
        RaisePropertyChanged(nameof(CanSeek));
        RaisePropertyChanged(nameof(SupportsAbsoluteSeek));
        RaisePropertyChanged(nameof(CanSeekToPosition));
        RaisePropertyChanged(nameof(ShowSeekBar));
        RaisePropertyChanged(nameof(CanChangeHighSpeed));
        RaisePropertyChanged(nameof(CanShowInfo));
        RaisePropertyChanged(nameof(IsInfoAvailable));
        RaisePropertyChanged(nameof(CanShowEffect));
        RaisePropertyChanged(nameof(CanChangePlayside));
        RefreshPracticeState();
    }

    private void NotifyAttachedPlayerAvailabilityChanged()
    {
        RaisePropertyChanged(nameof(CurrentlyPlayingDuration));
        RaisePropertyChanged(nameof(UsesUbMplay));
        RaisePropertyChanged(nameof(UsesLr2Body));
        RaisePropertyChanged(nameof(UsesBmiIdxView));
    }

    private void SetNextPlaybackPlayerRequest(NextPlaybackPlayerRequest request)
    {
        bool attachedPlayerAvailabilityChanged;
        lock (sessionGate)
        {
            bool couldUseAttachedPlayer = CanControlPlaybackSession;
            nextPlayerRequest = request;
            attachedPlayerAvailabilityChanged = couldUseAttachedPlayer != CanControlPlaybackSession;
        }
        RaisePropertyChanged(nameof(CanNavigatePlayback));
        RaisePropertyChanged(nameof(UsesMbmplayNavigation));
        RaisePropertyChanged(nameof(CanConfigureAutomaticPlayback));
        NotifyCurrentPlaybackControlsChanged();
        if (attachedPlayerAvailabilityChanged) { NotifyAttachedPlayerAvailabilityChanged(); }
    }

    private bool SupportsBmsonForNextPlayback()
    {
        lock (sessionGate) { return nextPlayerRequest?.SupportsBmson ?? RequirePlayer().SupportsBmson; }
    }

    /// <summary>候補検査と必要な一時配置の受付を通過した開始で捕捉済み要求を採用します。失敗時と置換中の新保存は保持します。</summary>
    private async Task<long?> ApplyPlayerForNextPlaybackAsync(NextPlaybackPlayerRequest request, long generation)
    {
        bool wasViewerContinuationPending;
        lock (sessionGate)
        {
            if (!IsCurrentPlaybackGeneration(generation)) { return null; }
            wasViewerContinuationPending = IsViewerContinuationPending;
        }
        if (request == null) { return generation; }
        try
        {
            return await ReplacePlayerCoreAsync(request.CreatePlayer(), false, false, generation, request).ConfigureAwait(false);
        }
        catch when (wasViewerContinuationPending)
        {
            ReleaseViewerSession(generation);
            throw;
        }
    }

    /// <summary>同じ開始要求が保持する世代だけを有効とし、停止済みの要求を新世代へ乗り換えません。</summary>
    private bool IsCurrentPlaybackGeneration(long generation) => !shutdownStarted && generation == playbackGeneration;

    void ISettingsDialogPlaybackRuntimePort.UsePlayerForNextPlayback(
        PlaybackPlayerKind kind, Func<IBMSPlayer> createPlayer, bool supportsBmson, bool allowsTemporaryInstall)
    {
        ArgumentNullException.ThrowIfNull(createPlayer);
        SetNextPlaybackPlayerRequest(new(kind, createPlayer, supportsBmson, allowsTemporaryInstall));
    }

    /// <summary>別窓起動を次回の新規開始に設定します。すでに進行中の演奏は維持します。</summary>
    internal void UseExternalProgramForNextPlayback(ExternalPlaybackProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        SetNextPlaybackPlayerRequest(new(program.Kind, null, program.SupportsBmson, AllowsTemporaryInstall: false, program));
    }

    void ISettingsDialogPlaybackRuntimePort.UseExternalProgramForNextPlayback(ExternalPlaybackProgram program) =>
        UseExternalProgramForNextPlayback(program);

    void ISettingsDialogPlaybackRuntimePort.NotifySettingsChanged()
        => NotifySettingsChanged();

    Task IAudioDeviceTestPlaybackPort.StopPlayback()
        => StopPlayback(closeProcess: true);

    private sealed class PlayerStateSnapshot
    {
        private PlayerStateSnapshot(
            TimeSpan duration,
            TimeSpan stopTime,
            TimeSpan bmsDuration,
            TimeSpan musicDuration,
            int currentVoices,
            int maxVoices,
            int noteDensity,
            int noteDensityMax,
            int bpm,
            int minBpm,
            int maxBpm,
            double total,
            int combo,
            int notes,
            int measure,
            int lastMeasure)
        {
            Duration = duration;
            StopTime = stopTime;
            BmsDuration = bmsDuration;
            MusicDuration = musicDuration;
            CurrentVoices = currentVoices;
            MaxVoices = maxVoices;
            NoteDensity = noteDensity;
            NoteDensityMax = noteDensityMax;
            Bpm = bpm;
            MinBpm = minBpm;
            MaxBpm = maxBpm;
            Total = total;
            Combo = combo;
            Notes = notes;
            Measure = measure;
            LastMeasure = lastMeasure;
        }

        internal TimeSpan Duration { get; }

        internal TimeSpan StopTime { get; }

        internal TimeSpan BmsDuration { get; }

        internal TimeSpan MusicDuration { get; }

        internal int CurrentVoices { get; }

        internal int MaxVoices { get; }

        internal int NoteDensity { get; }

        internal int NoteDensityMax { get; }

        internal int Bpm { get; }

        internal int MinBpm { get; }

        internal int MaxBpm { get; }

        internal double Total { get; }

        internal int Combo { get; }

        internal int Notes { get; }

        internal int Measure { get; }

        internal int LastMeasure { get; }

        internal static PlayerStateSnapshot Capture(IBMSPlayer player)
        {
            return new PlayerStateSnapshot(
                player.Duration,
                player.StopTime,
                player.BmsDuration,
                player.MusicDuration,
                player.CurrentVoices,
                player.MaxVoices,
                player.NoteDensity,
                player.NoteDensityMax,
                player.Bpm,
                player.MinBpm,
                player.MaxBpm,
                player.Total,
                player.Combo,
                player.Notes,
                player.Measure,
                player.LastMeasure);
        }
    }

    private void DispatchPlaybackEvent(EventHandler handler, long expectedGeneration)
    {
        DispatchToUi(() =>
        {
            bool isCurrent;
            lock (sessionGate)
            {
                isCurrent = !shutdownStarted && expectedGeneration == playbackGeneration && NowPlayingChart != null;
            }
            if (isCurrent)
            {
                handler?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private void BmsPlayerPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (sender is InternalBMSAutoPlayerSoundOnly internalPlayer && e?.PropertyName == nameof(IBMSPlayer.Duration))
        {
            // 同じ実プレイヤーの旧曲長が、UI配送待ちの間に新曲の曲長として復元されるのを防ぎます。
            long generation = Volatile.Read(ref playbackGeneration);
            DispatchToUi(() =>
            {
                lock (sessionGate)
                {
                    if (generation == playbackGeneration && ReferenceEquals(internalPlayer, bmsPlayer))
                    {
                        CurrentlyPlayingDuration = internalPlayer.Duration;
                    }
                }
            });
            return;
        }

        DispatchToUi(() =>
        {
            if (!ReferenceEquals(sender, bmsPlayer))
            {
                return;
            }

            RefreshPlayerState(bmsPlayer, e?.PropertyName);
        });
    }

    private void ApplyPlayerState(PlayerStateSnapshot state)
    {
        CurrentlyPlayingDuration = state.Duration;
        CurrentlyPlayingStopTime = state.StopTime;
        CurrentlyPlayingBmsDuration = state.BmsDuration;
        CurrentlyPlayingMusicDuration = state.MusicDuration;
        CurrentlyPlayingCurrentVoices = state.CurrentVoices;
        CurrentlyPlayingMaxVoices = state.MaxVoices;
        CurrentlyPlayingNoteDensity = state.NoteDensity;
        CurrentlyPlayingNoteDensityMax = state.NoteDensityMax;
        CurrentlyPlayingBpm = state.Bpm;
        CurrentlyPlayingMinBpm = state.MinBpm;
        CurrentlyPlayingMaxBpm = state.MaxBpm;
        CurrentlyPlayingTotal = state.Total;
        CurrentlyPlayingCombo = state.Combo;
        CurrentlyPlayingNotes = state.Notes;
        CurrentlyPlayingMeasure = state.Measure;
        CurrentlyPlayingLastMeasure = state.LastMeasure;
    }

    private void RefreshPlayerState(IBMSPlayer player, string propertyName = null)
    {
        if (player == null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.Duration))
        {
            CurrentlyPlayingDuration = player.Duration;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.CurrentTime))
        {
            RaisePropertyChanged(nameof(CurrentlyPlayingTime));
            RefreshPracticeState();
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.StopTime))
        {
            CurrentlyPlayingStopTime = player.StopTime;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.BmsDuration))
        {
            CurrentlyPlayingBmsDuration = player.BmsDuration;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.MusicDuration))
        {
            CurrentlyPlayingMusicDuration = player.MusicDuration;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.CurrentVoices))
        {
            CurrentlyPlayingCurrentVoices = player.CurrentVoices;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.MaxVoices))
        {
            CurrentlyPlayingMaxVoices = player.MaxVoices;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.NoteDensity))
        {
            CurrentlyPlayingNoteDensity = player.NoteDensity;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.NoteDensityMax))
        {
            CurrentlyPlayingNoteDensityMax = player.NoteDensityMax;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.Bpm))
        {
            CurrentlyPlayingBpm = player.Bpm;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.MinBpm))
        {
            CurrentlyPlayingMinBpm = player.MinBpm;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.MaxBpm))
        {
            CurrentlyPlayingMaxBpm = player.MaxBpm;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.Total))
        {
            CurrentlyPlayingTotal = player.Total;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.Combo))
        {
            CurrentlyPlayingCombo = player.Combo;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.Notes))
        {
            CurrentlyPlayingNotes = player.Notes;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.Measure))
        {
            CurrentlyPlayingMeasure = player.Measure;
        }
        if (string.IsNullOrWhiteSpace(propertyName) || propertyName == nameof(IBMSPlayer.LastMeasure))
        {
            CurrentlyPlayingLastMeasure = player.LastMeasure;
        }
    }

    private void PostPlayerSurfaceRequest(Action request)
    {
        if (request == null || shutdownStarted) { return; }
        try
        {
            uiDispatcher.Dispatch(() =>
            {
                if (shutdownStarted) { return; }
                try { request(); }
                catch (Exception failure) { Task.FromException(failure).ObserveFault("PlaybackPanel.SurfaceRequest"); }
            });
        }
        catch (Exception failure) { Task.FromException(failure).ObserveFault("PlaybackPanel.SurfaceRequestDispatch"); }
    }

    private void DispatchToUi(Action action)
    {
        uiDispatcher.Dispatch(action);
    }

    private IBMSPlayer RequirePlayer()
    {
        return bmsPlayer ?? throw new InvalidOperationException("PlaybackPanelViewModel player is not initialized.");
    }

    private void SetPlaybackValue<T>(ref T storage, T value, string propertyName)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
        {
            return;
        }

        storage = value;
        RaisePropertyChanged(propertyName);
    }
}
