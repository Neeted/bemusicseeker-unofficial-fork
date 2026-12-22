using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.ViewModels;

internal sealed class ShutdownPreparationResult
{
    internal ShutdownPreparationResult(
        string reason,
        long elapsedMs,
        bool slowWaitLogged,
        int sqliteCloseFailureCount)
    {
        Reason = reason ?? "shutdown";
        ElapsedMs = elapsedMs;
        SlowWaitLogged = slowWaitLogged;
        SqliteCloseFailureCount = Math.Max(0, sqliteCloseFailureCount);
    }

    internal string Reason { get; }

    internal long ElapsedMs { get; }

    internal bool SlowWaitLogged { get; }

    internal int SqliteCloseFailureCount { get; }

    internal string ToLogFields()
    {
        return "reason=" + FormatForLog(Reason)
            + " elapsedMs=" + ElapsedMs
            + " slowWaitLogged=" + FormatBool(SlowWaitLogged)
            + " sqliteCloseFailureCount=" + SqliteCloseFailureCount;
    }

    private static string FormatBool(bool value)
    {
        return value.ToString().ToLowerInvariant();
    }

    private static string FormatForLog(string value)
    {
        return (value ?? string.Empty).Replace(Environment.NewLine, " | ");
    }
}

internal sealed class ShellShutdownWorkflowCompletionReceipt
{
    internal ShellShutdownWorkflowCompletionReceipt(
        string reason,
        bool preparationSucceeded,
        Exception exception = null)
    {
        Reason = reason ?? "window_close";
        PreparationSucceeded = preparationSucceeded;
        Exception = exception;
    }

    internal string Reason { get; }

    internal bool PreparationSucceeded { get; }

    internal Exception Exception { get; }

    internal bool CloseAllowed => true;
}

/// <summary>
/// Owns the shell close/update preparation arbitration while WPF remains the terminal shutdown host.
/// </summary>
internal sealed class ShellShutdownWorkflowOwner
{
    private readonly ApplicationDatabaseScope databaseScope;

    private static readonly TimeSpan ShutdownDrainWarningThreshold = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan ShutdownQueueDrainWarningThreshold = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan PerformanceDiagnosticsDrainLimit = TimeSpan.FromSeconds(5);

    private readonly object syncRoot = new();

    private readonly TaskCompletionSource<Task> shutdownStartCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly StartupUpdateWorkflowOwner startupUpdateWorkflow;

    private readonly ScoreViewerRegistrationWorkflowOwner scoreViewerRegistrationWorkflow;

    private readonly ElevatedProcessWarningWorkflowOwner elevatedProcessWarningWorkflow;

    private readonly StartupBackgroundTaskSchedulerOwner startupBackgroundTaskScheduler;

    private readonly RegularChartListOwner regularChartListOwner;

    private readonly PlaylistWorkspaceViewModel playlistWorkspace;

    private readonly PlaylistReferenceApplyWorkflowOwner playlistReferenceApplyWorkflow;

    private readonly PlayHistoryWorkflowOwner playHistoryWorkflowOwner;

    private readonly PackageInstallWorkflowOwner packageInstallWorkflow;

    private readonly ChartMaintenanceWorkflowOwner maintenanceRescanWorkflow;

    private readonly FolderAutoRenameWorkflowOwner folderAutoRenameWorkflow;

    private readonly PlaybackPanelViewModel playbackPanel;

    private readonly ISettingsEditSession settingsEditSession;
    private DeferredSettingsWriter DeferredSettings => settingsEditSession.Values.Deferred;
    private Task discardedSettingsCompletion;

    private readonly ChartFileOperationSynchronizer operationAdmission;

    private readonly ChartFileOperationSynchronizer playlistOperationAdmission;

    private readonly SemaphoreSlim mainOperationSemaphore;

    private readonly StartupProgressWorkflowOwner startupProgressWorkflowOwner;

    private readonly Action<string> markCoordinatedShutdownStarted;

    private readonly Action requestApplicationShutdown;

    private readonly Func<Task> startApplicationRestart;

    private readonly IUiDialogService restartFailureDialogs;

    private readonly Action<Exception> reportRestartFailure;

    private readonly Func<Task> stopPerformanceDiagnostics;

    private readonly Func<Func<Task>, Task> dispatchToUi;

    private readonly Action<string> logShutdown;

    private readonly Action<string> logShutdownWarning;

    private readonly Func<string, string> formatTextForLog;

    private readonly Func<Action<string, Exception>, Task> completeTemporaryDirectories;

    private readonly Action<Exception> reportSettingsSaveFailure;

    private BMSLibrary files;

    private BMSPlaylist tables;

    private bool libraryAttached;

    private bool playlistAttached;

    private int shutdownRequested;

    private Task<ShutdownPreparationResult> preparationTask;

    private Task<ShellShutdownWorkflowCompletionReceipt> windowCloseTask;

    private bool closingOrClosed;

    private bool preparationStarted;

    private bool preparationRunning;

    private bool preparationCompleted;

    private bool preparationWasUpdate;

    private bool closeAllowed;

    private bool updatePreparationFailurePending;

    private Task terminalShutdownTask;

    private int terminalApplicationShutdownRequested;

    private Task failureDrainTask;

    private bool operationModeRestartRequestPending;

    private bool operationModeRestartAccepted;

    private Func<Task> terminalApplicationDataUninstall;


    /// <summary>
    /// 構成の新規L/Pと譜面ビューア登録の受付を閉じ、終了準備、実終端の回収、最終的なApplication終了要求を調整します。
    /// </summary>
    /// <param name="startupUpdateWorkflow">終了準備を共有する起動更新処理。</param>
    /// <param name="scoreViewerRegistrationWorkflow">終了時に受付を閉じ、一時コピーの回収まで待つ譜面ビューア登録処理。</param>
    /// <param name="elevatedProcessWarningWorkflow">終了開始を通知する昇格警告処理。</param>
    /// <param name="startupBackgroundTaskScheduler">受理済み起動処理の実終端を所有する主体。</param>
    /// <param name="regularChartListOwner">停止と背景処理の終端を待つ通常一覧。</param>
    /// <param name="playlistWorkspace">表示・同期等の終端を待つプレイリスト。</param>
    /// <param name="playHistoryWorkflowOwner">表示更新の終端を待つ履歴処理。</param>
    /// <param name="packageInstallWorkflow">終了時に取消し、受理済み導入の終端を待つ主体。</param>
    /// <param name="maintenanceRescanWorkflow">終了時に取消し、再走査の終端を待つ主体。</param>
    /// <param name="folderAutoRenameWorkflow">終了時に取消し、改名の終端を待つ主体。</param>
    /// <param name="playbackPanel">終端の後処理で停止・回収する再生主体。</param>
    /// <param name="settingsEditSession">終端の後処理で保存する設定セッション。</param>
    /// <param name="operationAdmission">Close開始時に新規要求を閉じる構成のL受付。</param>
    /// <param name="playlistOperationAdmission">Close開始時に新規要求を閉じる構成のP受付。</param>
    /// <param name="mainOperationSemaphore">進行中の初期化・再読込みを待つ既存境界。</param>
    /// <param name="startupProgressWorkflowOwner">終了待ち中の画面入力を制御する起動進捗。</param>
    /// <param name="markCoordinatedShutdownStarted">終了準備前に協調終了を記録する処理。</param>
    /// <param name="requestApplicationShutdown">実終端の後処理後にApplication終了を要求する処理。</param>
    /// <param name="startApplicationRestart">終端の後処理後に後継プロセスを起動する処理。</param>
    /// <param name="restartFailureDialogs">shell が利用可能な間に再起動失敗と撤去結果を通知する窓口。必須で、構成の再起動失敗の窓口を渡します。</param>
    /// <param name="reportRestartFailure">再起動失敗を通知できなかった場合の報告処理。</param>
    /// <param name="stopPerformanceDiagnostics">終了準備で性能診断の終端を待つ処理。</param>
    /// <param name="dispatchToUi">画面上の終端処理を所有Dispatcherへ渡す処理。</param>
    /// <param name="logShutdown">通常の終了診断を記録する処理。</param>
    /// <param name="logShutdownWarning">終了時の警告診断を記録する処理。</param>
    /// <param name="formatTextForLog">終了診断用に値を整形する処理。</param>
    /// <param name="completeTemporaryDirectories">DBの終端後に一時ディレクトリの回収完了を待つ処理。</param>
    /// <param name="reportSettingsSaveFailure">owner lock外で保存警告を通知する処理。通知失敗時も後処理を継続します。</param>
    /// <param name="databaseScope">読取り専用接続も含む同じ構成のDB終端を待つ所有者。</param>
    internal ShellShutdownWorkflowOwner(
        ApplicationDatabaseScope databaseScope,
        StartupUpdateWorkflowOwner startupUpdateWorkflow,
        ScoreViewerRegistrationWorkflowOwner scoreViewerRegistrationWorkflow,
        ElevatedProcessWarningWorkflowOwner elevatedProcessWarningWorkflow,
        StartupBackgroundTaskSchedulerOwner startupBackgroundTaskScheduler,
        RegularChartListOwner regularChartListOwner,
        PlaylistWorkspaceViewModel playlistWorkspace,
        PlayHistoryWorkflowOwner playHistoryWorkflowOwner,
        PackageInstallWorkflowOwner packageInstallWorkflow,
        ChartMaintenanceWorkflowOwner maintenanceRescanWorkflow,
        FolderAutoRenameWorkflowOwner folderAutoRenameWorkflow,
        PlaybackPanelViewModel playbackPanel,
        ISettingsEditSession settingsEditSession,
        ChartFileOperationSynchronizer operationAdmission,
        ChartFileOperationSynchronizer playlistOperationAdmission,
        SemaphoreSlim mainOperationSemaphore,
        StartupProgressWorkflowOwner startupProgressWorkflowOwner,
        Action<string> markCoordinatedShutdownStarted,
        Action requestApplicationShutdown,
        Func<Task> stopPerformanceDiagnostics,
        Func<Func<Task>, Task> dispatchToUi,
        Action<string> logShutdown,
        Action<string> logShutdownWarning,
        Func<string, string> formatTextForLog,
        Func<Action<string, Exception>, Task> completeTemporaryDirectories,
        IUiDialogService restartFailureDialogs,
        Action<Exception> reportSettingsSaveFailure = null,
        Func<Task> startApplicationRestart = null,
        Action<Exception> reportRestartFailure = null)
    {
        this.databaseScope = databaseScope ?? throw new ArgumentNullException(nameof(databaseScope));
        this.startupUpdateWorkflow = startupUpdateWorkflow ?? throw new ArgumentNullException(nameof(startupUpdateWorkflow));
        this.scoreViewerRegistrationWorkflow = scoreViewerRegistrationWorkflow ?? throw new ArgumentNullException(nameof(scoreViewerRegistrationWorkflow));
        this.elevatedProcessWarningWorkflow = elevatedProcessWarningWorkflow ?? throw new ArgumentNullException(nameof(elevatedProcessWarningWorkflow));
        this.startupBackgroundTaskScheduler = startupBackgroundTaskScheduler ?? throw new ArgumentNullException(nameof(startupBackgroundTaskScheduler));
        this.regularChartListOwner = regularChartListOwner ?? throw new ArgumentNullException(nameof(regularChartListOwner));
        this.playlistWorkspace = playlistWorkspace ?? throw new ArgumentNullException(nameof(playlistWorkspace));
        playlistReferenceApplyWorkflow = playlistWorkspace.PlaylistReferenceApplyWorkflow;
        this.playHistoryWorkflowOwner = playHistoryWorkflowOwner ?? throw new ArgumentNullException(nameof(playHistoryWorkflowOwner));
        this.packageInstallWorkflow = packageInstallWorkflow ?? throw new ArgumentNullException(nameof(packageInstallWorkflow));
        this.maintenanceRescanWorkflow = maintenanceRescanWorkflow ?? throw new ArgumentNullException(nameof(maintenanceRescanWorkflow));
        this.folderAutoRenameWorkflow = folderAutoRenameWorkflow ?? throw new ArgumentNullException(nameof(folderAutoRenameWorkflow));
        this.playbackPanel = playbackPanel ?? throw new ArgumentNullException(nameof(playbackPanel));
        this.settingsEditSession = settingsEditSession ?? throw new ArgumentNullException(nameof(settingsEditSession));
        this.operationAdmission = operationAdmission ?? throw new ArgumentNullException(nameof(operationAdmission));
        this.playlistOperationAdmission = playlistOperationAdmission ?? throw new ArgumentNullException(nameof(playlistOperationAdmission));
        this.mainOperationSemaphore = mainOperationSemaphore ?? throw new ArgumentNullException(nameof(mainOperationSemaphore));
        this.startupProgressWorkflowOwner = startupProgressWorkflowOwner ?? throw new ArgumentNullException(nameof(startupProgressWorkflowOwner));
        this.markCoordinatedShutdownStarted = markCoordinatedShutdownStarted ?? throw new ArgumentNullException(nameof(markCoordinatedShutdownStarted));
        this.requestApplicationShutdown = requestApplicationShutdown ?? throw new ArgumentNullException(nameof(requestApplicationShutdown));
        this.startApplicationRestart = startApplicationRestart;
        this.restartFailureDialogs = restartFailureDialogs ?? throw new ArgumentNullException(nameof(restartFailureDialogs));
        this.reportRestartFailure = reportRestartFailure;
        this.stopPerformanceDiagnostics = stopPerformanceDiagnostics ?? throw new ArgumentNullException(nameof(stopPerformanceDiagnostics));
        this.dispatchToUi = dispatchToUi ?? throw new ArgumentNullException(nameof(dispatchToUi));
        this.logShutdown = logShutdown ?? throw new ArgumentNullException(nameof(logShutdown));
        this.logShutdownWarning = logShutdownWarning ?? throw new ArgumentNullException(nameof(logShutdownWarning));
        this.formatTextForLog = formatTextForLog ?? throw new ArgumentNullException(nameof(formatTextForLog));
        this.completeTemporaryDirectories = completeTemporaryDirectories ?? throw new ArgumentNullException(nameof(completeTemporaryDirectories));
        this.reportSettingsSaveFailure = reportSettingsSaveFailure;
        startupUpdateWorkflow.BindShutdownPreparation(PrepareForStartupUpdateAsync);
    }

    /// <summary>
    /// 保存済み動作モードで後継 process を起動するため、MainWindow に通常 Close を要求します。
    /// </summary>
    internal event Action OperationModeRestartRequested;

    internal bool IsShutdownRequested => Volatile.Read(ref shutdownRequested) != 0;

    internal void AttachLibrary(BMSLibrary library)
    {
        if (library == null)
        {
            throw new ArgumentNullException(nameof(library));
        }
        bool requestShutdown;
        lock (syncRoot)
        {
            files = library;
            Volatile.Write(ref libraryAttached, true);
            requestShutdown = IsShutdownRequested;
        }
        if (requestShutdown)
        {
            TryShutdownStep("library_late_attach", () => library.RequestShutdown("late_attach"));
        }
    }

    internal void AttachPlaylist(BMSPlaylist playlist)
    {
        if (playlist == null)
        {
            throw new ArgumentNullException(nameof(playlist));
        }
        bool requestShutdown;
        lock (syncRoot)
        {
            tables = playlist;
            Volatile.Write(ref playlistAttached, true);
            requestShutdown = IsShutdownRequested;
        }
        if (requestShutdown)
        {
            TryShutdownStep("playlist_late_attach", () => playlist.RequestShutdown("late_attach"));
        }
    }

    /// <summary>
    /// 終了資源の実完了を共有し、再生の停止後に設定保存と終了時の状態保存を回収します。
    /// 多重要求も同じ Task を待ち、owner lock 中には処理を開始しない。
    /// </summary>
    internal Task CompleteTerminalShutdownAsync()
    {
        TaskCompletionSource completion;
        lock (syncRoot)
        {
            if (terminalShutdownTask != null)
            {
                return terminalShutdownTask;
            }
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            terminalShutdownTask = completion.Task;
        }
        _ = CompleteTerminalShutdownAndPublishAsync(completion);
        return completion.Task;
    }

    private async Task CompleteTerminalShutdownAndPublishAsync(TaskCompletionSource completion)
    {
        try
        {
            await dispatchToUi(CompleteTerminalShutdownCoreAsync).ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    private async Task CompleteTerminalShutdownCoreAsync()
    {
        playbackPanel.BeginShutdown();
        TryShutdownStep("set_ui_unblocked", () => startupProgressWorkflowOwner.SetStartupUiInteractionBlocked(false));
        Task regularChartListStop = BeginShutdownRequested("terminal_close");
        // 終了準備を経ずに終端処理へ到達する場合も、一時領域の回収より先に登録の実終端を待ちます。
        await scoreViewerRegistrationWorkflow.WaitForIdleAsync().ConfigureAwait(true);
        try
        {
            await regularChartListStop.ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            logShutdown("regularChartListStop_final_failed message=" + exception.Message);
        }
        // 非同期停止も最初の await までは呼出元で動くため、player lock を待つ前から worker へ移します。
        try { await Task.Run(playbackPanel.CloseForShutdown).ConfigureAwait(true); }
        catch (Exception exception) { TryShutdownStep("player_close", () => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw()); }
        try
        {
            await (discardedSettingsCompletion ?? DeferredSettings.StopAsync(discard: false)).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            LogWarningSafely(exception, "deferred_settings_save_failed");
            TryShutdownStep("settings_save_notification", () => reportSettingsSaveFailure?.Invoke(exception));
        }
        try
        {
            settingsEditSession.Save();
        }
        catch (Exception exception)
        {
            LogWarningSafely(exception, "settings_save_failed");
            TryShutdownStep("settings_save_notification", () => reportSettingsSaveFailure?.Invoke(exception));
        }
        TryShutdownStep("audio_native_runtime", Ribbit.Media.Audio.BassAudioRuntime.Shutdown);
        try
        {
            var databaseWaitTracker = new ShutdownWaitTracker();
            await WaitForDatabaseGatesAsync(databaseWaitTracker).ConfigureAwait(true);
            await WaitForSqliteConnectionsIdleAsync(databaseWaitTracker).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            logShutdown("lr2DbProcessLocksFinal_failed message=" + exception.Message);
        }
        try
        {
            await completeTemporaryDirectories((path, exception) =>
                logShutdown("temp_remove_failed path=" + path + " message=" + exception.Message)).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            logShutdown("temp_remove_failed message=" + exception.Message);
        }
        await CompleteOperationModeRestartAsync().ConfigureAwait(true);
        if (terminalApplicationDataUninstall != null)
        {
            try { await terminalApplicationDataUninstall().ConfigureAwait(true); }
            catch (Exception exception) { LogWarningSafely(exception, "application_data_uninstall_terminal_failed"); }
        }
        await databaseScope.WaitForConnectionsIdleAsync().ConfigureAwait(true);
        ThrowIfSqliteCloseFailed();
    }

    /// <summary>通常Close・更新・モード変更と同じUI Dispatcherで撤去を先着判定し、新規受付を停止します。終端待機は要求元へ返しません。</summary>
    internal async Task<bool> RequestApplicationDataUninstallAsync(ApplicationDataUninstallWorkflowOwner uninstall, string songDbPath)
    {
        bool accepted = false;
        await dispatchToUi(() =>
        {
            lock (syncRoot)
            {
                if (closingOrClosed || preparationStarted || windowCloseTask != null || terminalShutdownTask != null
                    || operationModeRestartRequestPending || operationModeRestartAccepted || startupUpdateWorkflow.IsShutdownPreparationStarted)
                { return Task.CompletedTask; }
                terminalApplicationDataUninstall = async () => { await uninstall.CompleteAsync(songDbPath, restartFailureDialogs).ConfigureAwait(true); };
                closingOrClosed = true;
                CloseOperationAdmissions();
                accepted = true;
            }
            startupUpdateWorkflow.NotifyClosing();
            BeginShutdownRequested("application_data_uninstall");
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        return accepted;
    }

    private async Task CompleteOperationModeRestartAsync()
    {
        bool restartRequested;
        lock (syncRoot)
        {
            restartRequested = operationModeRestartAccepted;
        }
        if (!restartRequested)
        {
            return;
        }

        try
        {
            if (startApplicationRestart == null)
            {
                throw new InvalidOperationException("Application restart start boundary is not configured.");
            }
            await startApplicationRestart().ConfigureAwait(true);
            logShutdown("application_restart_started");
        }
        catch (Exception exception)
        {
            LogWarningSafely(exception, "application_restart_failed");
            await PresentOperationModeRestartFailureAsync(exception).ConfigureAwait(true);
        }
    }

    private async Task PresentOperationModeRestartFailureAsync(Exception exception)
    {
        Exception notificationFailure = null;
        try
        {
            UiDialogResult result = await restartFailureDialogs.ShowMessageAsync(new UiMessageRequest(
                BeMusicSeeker.Properties.Resources.Error_RestartApplicationFailed
                    + Environment.NewLine
                    + Environment.NewLine
                    + exception.Message,
                BeMusicSeeker.Properties.Resources.Error,
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Hand,
                System.Windows.MessageBoxResult.OK)).ConfigureAwait(true);
            UiDialogRoute.ThrowIfNotShown(result, "Restart failure notification");
        }
        catch (Exception failure)
        {
            notificationFailure = failure;
            LogWarningSafely(failure, "application_restart_failure_notification_failed");
        }

        if (notificationFailure != null)
        {
            try
            {
                reportRestartFailure?.Invoke(notificationFailure);
            }
            catch (Exception reportFailure)
            {
                LogWarningSafely(reportFailure, "application_restart_failure_report_failed");
            }
        }
    }

    /// <summary>
    /// Requests process termination through the composed application-lifetime boundary exactly once.
    /// The shell calls this only after window-state capture and terminal resource cleanup complete.
    /// </summary>
    internal void RequestTerminalApplicationShutdown()
    {
        if (Interlocked.Exchange(ref terminalApplicationShutdownRequested, 1) != 0)
        {
            return;
        }

        requestApplicationShutdown();
    }

    internal bool IsClosingOrClosed
    {
        get
        {
            lock (syncRoot)
            {
                return closingOrClosed;
            }
        }
    }

    internal bool IsShutdownPreparationStarted
    {
        get
        {
            lock (syncRoot)
            {
                return preparationStarted;
            }
        }
    }

    internal bool IsShutdownPreparationRunning
    {
        get
        {
            lock (syncRoot)
            {
                return preparationRunning;
            }
        }
    }

    internal bool IsShutdownPrepared
    {
        get
        {
            lock (syncRoot)
            {
                return preparationCompleted;
            }
        }
    }

    internal bool IsCloseAllowed
    {
        get
        {
            lock (syncRoot)
            {
                return closeAllowed;
            }
        }
    }

    internal Task<ShutdownPreparationResult> PrepareForStartupUpdateAsync(string reason)
    {
        Task<ShutdownPreparationResult> preparation = EnsurePreparationAsync(reason, updatePreparation: true);
        bool preparationBelongsToUpdate;
        lock (syncRoot)
        {
            preparationBelongsToUpdate = preparationWasUpdate;
        }
        if (preparationBelongsToUpdate)
        {
            _ = AllowCloseAfterStartupUpdateTerminalAsync(preparation);
        }
        return preparation;
    }

    internal bool ConsumeUpdatePreparationFailure()
    {
        lock (syncRoot)
        {
            if (!updatePreparationFailurePending)
            {
                return false;
            }
            updatePreparationFailurePending = false;
            return true;
        }
    }

    /// <summary>初期化の明示終了選択を実Windowの通常Closeへ配送します。終了準備や終端のreceiptは要求元へ返しません。</summary>
    internal event Action InitializationExitRequested;

    /// <summary>親受付と初期化gateの解放後に通常Closeだけを要求します。UI配送の完了だけを待ち、呼出元自身の終了待機は作りません。</summary>
    internal Task RequestInitializationExitAsync()
        => dispatchToUi(() =>
        {
            if (IsClosingOrClosed) { return Task.CompletedTask; }
            Action request = InitializationExitRequested
                ?? throw new InvalidOperationException("Initialization exit request has no MainWindow subscriber.");
            request();
            return Task.CompletedTask;
        });

    internal Task<ShellShutdownWorkflowCompletionReceipt> RequestWindowCloseAsync()
    {
        TryBeginWindowCloseRequest(out Task<ShellShutdownWorkflowCompletionReceipt> request);
        return request;
    }

    /// <summary>
    /// 動作モード変更を Close/update の先着判定と同じ UI dispatcher で受け付けます。
    /// 保存に失敗した場合は例外を返し、終了準備を開始しません。
    /// </summary>
    /// <param name="request">保存対象の動作モードと履歴表示 target identity。</param>
    /// <returns>mode restart が先着として受理された場合は <see langword="true"/>。</returns>
    internal Task<bool> RequestOperationModeRestartAsync(OperationModeRestartRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        return DispatchOperationModeRestartAsync(request);
    }

    private async Task<bool> DispatchOperationModeRestartAsync(OperationModeRestartRequest request)
    {
        Task<bool> acceptanceTask = null;
        await dispatchToUi(
            () =>
            {
                acceptanceTask = AcceptOperationModeRestartAsync(request);
                return acceptanceTask;
            }).ConfigureAwait(false);
        return await acceptanceTask.ConfigureAwait(false);
    }

    private Task<bool> AcceptOperationModeRestartAsync(OperationModeRestartRequest request)
    {
        if (OperationModeRestartRequested == null)
        {
            throw new InvalidOperationException("Operation mode restart request has no MainWindow subscriber.");
        }

        lock (syncRoot)
        {
            if (operationModeRestartRequestPending
                || operationModeRestartAccepted
                || windowCloseTask != null
                || closingOrClosed
                || preparationStarted
                || terminalShutdownTask != null
                || startupUpdateWorkflow.IsShutdownPreparationStarted)
            {
                return Task.FromResult(false);
            }

            operationModeRestartRequestPending = true;
        }

        try
        {
            request.BeforeSave?.Invoke();
            settingsEditSession.SaveEnvironmentForRestart(request.Environment, request.HistoryIdentity);
            lock (syncRoot)
            {
                operationModeRestartAccepted = true;
                operationModeRestartRequestPending = false;
            }
            startupUpdateWorkflow.NotifyClosing();
            OperationModeRestartRequested();
            return Task.FromResult(true);
        }
        catch
        {
            lock (syncRoot)
            {
                operationModeRestartRequestPending = false;
            }
            throw;
        }
    }

    /// <summary>
    /// 通常終了の受付前に音量操作を確定し、未保存設定の保存を待ちます。
    /// 保存失敗時は利用者の再試行・破棄・取消を待ち、先に受理済みの終端があればその処理へ合流します。
    /// </summary>
    internal async Task<(bool Close, bool Discard)> ResolveWindowCloseSettingsAsync(IUiDialogService dialogs)
    {
        while (!HasAcceptedShutdown())
        {
            playbackPanel.CompleteVolumeAdjustment();
            if (!DeferredSettings.HasPending) { return (true, false); }
            if (await DeferredSettings.FlushAsync().ConfigureAwait(true)) { continue; }
            if (HasAcceptedShutdown()) { return (true, false); }

            UiDialogResult result = await dialogs.ConfirmAsync(new UiConfirmationRequest(
                Resources.SettingsExitUnsaved, Resources.Confirm,
                MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel)).ConfigureAwait(true);
            if (HasAcceptedShutdown()) { return (true, false); }
            UiDialogRoute.ThrowIfNotShown(result, "Unsaved settings exit confirmation");
            if (result.Status == UiDialogStatus.Rejected) { return (true, true); }
            if (result.Status != UiDialogStatus.Accepted) { return (false, false); }
        }
        return (true, false);
    }

    private bool HasAcceptedShutdown()
    {
        lock (syncRoot)
        {
            return closingOrClosed || operationModeRestartAccepted || terminalShutdownTask != null
                || startupUpdateWorkflow.IsShutdownPreparationStarted;
        }
    }

    /// <summary>終了の受付を閉じ、同じ準備Taskを返します。明示破棄は受付時に遅延保存を停止します。</summary>
    internal bool TryBeginWindowCloseRequest(out Task<ShellShutdownWorkflowCompletionReceipt> request, bool discardSettings = false)
    {
        TaskCompletionSource<ShellShutdownWorkflowCompletionReceipt> completion;
        lock (syncRoot)
        {
            if (windowCloseTask != null)
            {
                request = windowCloseTask;
                return false;
            }

            closingOrClosed = true;
            CloseOperationAdmissions();
            completion = new TaskCompletionSource<ShellShutdownWorkflowCompletionReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
            windowCloseTask = completion.Task;
            request = windowCloseTask;
        }
        if (discardSettings) { discardedSettingsCompletion = DeferredSettings.StopAsync(discard: true); }
        _ = CompleteWindowCloseAsync(completion);
        return true;
    }

    private async Task CompleteWindowCloseAsync(TaskCompletionSource<ShellShutdownWorkflowCompletionReceipt> completion)
    {
        try
        {
            elevatedProcessWarningWorkflow.NotifyClosing();
            bool startupUpdateWasActive = startupUpdateWorkflow.NotifyClosing();
            Task startupUpdateTerminal = startupUpdateWorkflow.WaitForTerminalAsync();
            bool preparationAlreadyStarted = IsShutdownPreparationStarted;
            if (startupUpdateWasActive
                && startupUpdateWorkflow.IsShutdownPreparationStarted
                && !preparationAlreadyStarted)
            {
                await startupUpdateWorkflow.WaitForShutdownPreparationRequestAsync().ConfigureAwait(false);
                preparationAlreadyStarted = IsShutdownPreparationStarted;
            }
            if (startupUpdateWasActive && !preparationAlreadyStarted)
            {
                await startupUpdateWorkflow.WaitForIdleAsync().ConfigureAwait(false);
                await startupUpdateTerminal.ConfigureAwait(false);
            }

            Task<ShutdownPreparationResult> preparation = EnsurePreparationAsync("window_close", updatePreparation: false);
            try
            {
                await preparation.ConfigureAwait(false);
                if (startupUpdateWasActive && preparationAlreadyStarted)
                {
                    await startupUpdateWorkflow.WaitForIdleAsync().ConfigureAwait(false);
                }
                await startupUpdateTerminal.ConfigureAwait(false);
                MarkCloseAllowed();
                completion.TrySetResult(new ShellShutdownWorkflowCompletionReceipt("window_close", preparationSucceeded: true));
            }
            catch (Exception exception)
            {
                LogWarningSafely(exception, "shell_shutdown preparation failed");
                if (startupUpdateWasActive && preparationAlreadyStarted)
                {
                    try
                    {
                        await startupUpdateWorkflow.WaitForIdleAsync().ConfigureAwait(false);
                    }
                    catch (Exception drainException)
                    {
                        LogWarningSafely(drainException, "shell_shutdown startup update drain failed");
                    }
                    try
                    {
                        await startupUpdateTerminal.ConfigureAwait(false);
                    }
                    catch (Exception drainException)
                    {
                        LogWarningSafely(drainException, "shell_shutdown startup update terminal drain failed");
                    }
                }
                else
                {
                    try
                    {
                        await startupUpdateTerminal.ConfigureAwait(false);
                    }
                    catch (Exception drainException)
                    {
                        LogWarningSafely(drainException, "shell_shutdown startup update terminal drain failed");
                    }
                }
                MarkCloseAllowed();
                completion.TrySetResult(new ShellShutdownWorkflowCompletionReceipt("window_close", preparationSucceeded: false, exception));
            }
        }
        catch (Exception exception)
        {
            LogWarningSafely(exception, "shell_shutdown close arbitration failed");
            MarkPreparationCompleted();
            MarkCloseAllowed();
            completion.TrySetResult(new ShellShutdownWorkflowCompletionReceipt("window_close", preparationSucceeded: false, exception));
        }
    }

    private Task<ShutdownPreparationResult> EnsurePreparationAsync(string reason, bool updatePreparation)
    {
        TaskCompletionSource<ShutdownPreparationResult> completion;
        string normalizedReason = reason ?? (updatePreparation ? "update" : "window_close");
        lock (syncRoot)
        {
            if (preparationTask != null)
            {
                return preparationTask;
            }

            preparationStarted = true;
            preparationRunning = true;
            closingOrClosed = true;
            CloseOperationAdmissions();
            preparationWasUpdate = updatePreparation;
            completion = new TaskCompletionSource<ShutdownPreparationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            preparationTask = completion.Task;
        }

        try
        {
            Task dispatchTask = dispatchToUi(() => RunPreparationAsync(completion, normalizedReason, updatePreparation));
            if (dispatchTask == null)
            {
                throw new InvalidOperationException("Shutdown preparation UI dispatch returned no task.");
            }
            _ = ObservePreparationDispatchAsync(dispatchTask, completion, updatePreparation);
        }
        catch (Exception exception)
        {
            CompletePreparationFailure(completion, exception, updatePreparation);
        }
        return completion.Task;
    }

    private async Task ObservePreparationDispatchAsync(
        Task dispatchTask,
        TaskCompletionSource<ShutdownPreparationResult> completion,
        bool updatePreparation)
    {
        try
        {
            await dispatchTask.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            CompletePreparationFailure(completion, exception, updatePreparation);
        }
    }

    private async Task RunPreparationAsync(
        TaskCompletionSource<ShutdownPreparationResult> completion,
        string reason,
        bool updatePreparation)
    {
        try
        {
            markCoordinatedShutdownStarted(reason);
            ShutdownPreparationResult result = await PrepareShutdownCoreAsync(reason).ConfigureAwait(false);
            await StopPerformanceDiagnosticsSafelyAsync().ConfigureAwait(false);
            MarkPreparationCompleted();
            completion.TrySetResult(result);
        }
        catch (Exception exception)
        {
            CompletePreparationFailure(completion, exception, updatePreparation);
        }
    }

    private async Task StopPerformanceDiagnosticsSafelyAsync()
    {
        try
        {
            Task stopTask = stopPerformanceDiagnostics();
            if (stopTask == null)
            {
                throw new InvalidOperationException("Performance diagnostics stop returned no task.");
            }

            if (await Task.WhenAny(
                    stopTask,
                    Task.Delay(PerformanceDiagnosticsDrainLimit)).ConfigureAwait(false) != stopTask)
            {
                logShutdownWarning("performance_diagnostics_stop_timed_out");
                return;
            }

            await stopTask.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogWarningSafely(exception, "performance_diagnostics_stop_failed");
        }
    }

    private void CompletePreparationFailure(
        TaskCompletionSource<ShutdownPreparationResult> completion,
        Exception exception,
        bool updatePreparation)
    {
        Task failureDrain = StartFailureDrain();
        _ = CompletePreparationFailureAfterDrainAsync(completion, exception, updatePreparation, failureDrain);
    }

    private async Task CompletePreparationFailureAfterDrainAsync(
        TaskCompletionSource<ShutdownPreparationResult> completion,
        Exception exception,
        bool updatePreparation,
        Task failureDrain)
    {
        try
        {
            await failureDrain.ConfigureAwait(false);
        }
        catch (Exception shutdownException)
        {
            LogWarningSafely(shutdownException, "shell_shutdown cancellation fallback failed");
        }
        await StopPerformanceDiagnosticsSafelyAsync().ConfigureAwait(false);
        lock (syncRoot)
        {
            preparationRunning = false;
            preparationCompleted = true;
            if (updatePreparation)
            {
                updatePreparationFailurePending = true;
            }
        }
        completion.TrySetException(exception);
    }

    private Task StartFailureDrain()
    {
        lock (syncRoot)
        {
            if (failureDrainTask == null)
            {
                failureDrainTask = DrainAfterPreparationFailureAsync();
            }
            return failureDrainTask;
        }
    }

    private async Task DrainAfterPreparationFailureAsync()
    {
        Task regularChartListStop = BeginShutdownRequested("preparation_failure");
        var stopwatch = Stopwatch.StartNew();
        await CollectShutdownPreparationResultAsync(
            "preparation_failure",
            stopwatch,
            regularChartListStop).ConfigureAwait(false);
    }

    private void MarkPreparationCompleted()
    {
        lock (syncRoot)
        {
            preparationRunning = false;
            preparationCompleted = true;
        }
    }

    private async Task AllowCloseAfterStartupUpdateTerminalAsync(Task<ShutdownPreparationResult> preparation)
    {
        await startupUpdateWorkflow.WaitForTerminalAsync().ConfigureAwait(false);
        try
        {
            await preparation.ConfigureAwait(false);
        }
        catch
        {
        }
        MarkCloseAllowed();
    }

    private void MarkCloseAllowed()
    {
        lock (syncRoot)
        {
            closeAllowed = true;
        }
    }

    private async Task<ShutdownPreparationResult> PrepareShutdownCoreAsync(string reason)
    {
        Task regularChartListStop = BeginShutdownRequested(reason);
        var stopwatch = Stopwatch.StartNew();
        logShutdown("prepare_start reason=" + formatTextForLog(reason));
        TryShutdownStep("set_ui_blocked", () => startupProgressWorkflowOwner.SetStartupUiInteractionBlocked(true));

        ShutdownPreparationResult result = await CollectShutdownPreparationResultAsync(
            reason,
            stopwatch,
            regularChartListStop).ConfigureAwait(false);
        logShutdown("prepare_done " + result.ToLogFields());
        ThrowIfSqliteCloseFailed();
        return result;
    }

    private async Task<ShutdownPreparationResult> CollectShutdownPreparationResultAsync(
        string reason,
        Stopwatch stopwatch = null,
        Task regularChartListStopTask = null)
    {
        stopwatch ??= Stopwatch.StartNew();
        var waitTracker = new ShutdownWaitTracker();
        await WaitForScoreViewerRegistrationIdleAsync(waitTracker).ConfigureAwait(false);
        await WaitForTaskCompletionAsync(
            "regularChartListWarmup",
            regularChartListStopTask,
            ShutdownDrainWarningThreshold,
            waitTracker,
            () => "running=" + FormatBool(regularChartListOwner.IsVirtualOrderPrewarmRunning)).ConfigureAwait(false);
        await (regularChartListStopTask ?? Task.CompletedTask).ConfigureAwait(false);
        await WaitForDropInstallQueueIdleAsync(waitTracker).ConfigureAwait(false);
        try { await playlistWorkspace.WaitForPlaylistUrlIdleAsync().ConfigureAwait(false); }
        catch (OperationCanceledException) { /* 終了取消し後も全実Taskの終端を回収した。 */ }
        catch (Exception exception)
        {
            // WhenAllは全URL操作の実終端後に失敗する。元の要求の故障は保持し、独立した終了待機を飛ばさない。
            LogWarningSafely(exception, "playlist_url_shutdown_failed");
        }
        await WaitForMaintenanceRescanIdleAsync(waitTracker).ConfigureAwait(false);
        await WaitForFolderAutoRenameIdleAsync(waitTracker).ConfigureAwait(false);
        await WaitForPlaylistBuildIdleAsync(waitTracker).ConfigureAwait(false);
        await WaitForPlaylistSummaryDataBuildIdleAsync(waitTracker).ConfigureAwait(false);
        await WaitForStartupBackgroundTasksIdleAsync(waitTracker).ConfigureAwait(false);
        Task playlistLibraryIndexPrewarmTask = playlistWorkspace.GetPlaylistLibraryIndexPrewarmTask();
        await WaitForTaskCompletionAsync(
            "playlistLibraryIndexPrewarm",
            playlistLibraryIndexPrewarmTask,
            ShutdownQueueDrainWarningThreshold,
            waitTracker,
            () => "completed=" + FormatBool(playlistLibraryIndexPrewarmTask == null || playlistLibraryIndexPrewarmTask.IsCompleted)).ConfigureAwait(false);
        await WaitForPlayHistoryRefreshIdleAsync(waitTracker).ConfigureAwait(false);
        await WaitForMainOperationIdleAsync(waitTracker).ConfigureAwait(false);
        await WaitForLibraryShutdownBlockingWorkAsync(waitTracker).ConfigureAwait(false);
        await WaitForPlaylistShutdownBlockingWorkAsync(waitTracker).ConfigureAwait(false);
        await WaitForDeferredPlaylistWorkersIdleAsync(waitTracker).ConfigureAwait(false);
        await WaitForPlaylistReloadCleanupIdleAsync(waitTracker).ConfigureAwait(false);
        await WaitForDatabaseGatesAsync(waitTracker).ConfigureAwait(false);
        await WaitForSqliteConnectionsIdleAsync(waitTracker).ConfigureAwait(false);
        int sqliteCloseFailureCount = databaseScope.SqliteCloseFailureCount;
        stopwatch.Stop();
        return new ShutdownPreparationResult(
            reason,
            stopwatch.ElapsedMilliseconds,
            waitTracker.SlowWaitLogged,
            sqliteCloseFailureCount);
    }

    private void CloseOperationAdmissions()
    {
        operationAdmission.CloseAdmission();
        playlistOperationAdmission.CloseAdmission();
        scoreViewerRegistrationWorkflow.CloseAdmission();
    }

    private Task BeginShutdownRequested(string reason)
    {
        CloseOperationAdmissions();
        if (Interlocked.CompareExchange(ref shutdownRequested, 1, 0) != 0)
        {
            return shutdownStartCompletion.Task.Unwrap();
        }
        TryShutdownStep("playlist_index_shutdown", playlistWorkspace.MarkPlaylistLibraryIndexShutdownRequested);
        Task regularChartListStop = Task.CompletedTask;
        try
        {
            regularChartListStop = regularChartListOwner.StopAsync() ?? Task.CompletedTask;
        }
        catch (Exception exception)
        {
            logShutdown("regularChartListStop_failed message=" + exception.Message);
        }
        RequestShutdownCancellation(reason ?? "shutdown");
        shutdownStartCompletion.TrySetResult(regularChartListStop);
        return regularChartListStop;
    }

    private void RequestShutdownCancellation(string reason)
    {
        TryShutdownStep("playlist_url", playlistWorkspace.RequestPlaylistUrlShutdown);
        TryShutdownStep("library", () =>
        {
            if (Volatile.Read(ref libraryAttached))
            {
                files.RequestShutdown(reason);
            }
        });
        TryShutdownStep("playlist", () =>
        {
            if (Volatile.Read(ref playlistAttached))
            {
                tables.RequestShutdown(reason);
            }
        });
        TryShutdownStep("playlist_build", playlistWorkspace.CancelDetailBuilds);
        TryShutdownStep("playlist_summary", playlistWorkspace.StopPlaylistSummaryDataBuild);
        TryShutdownStep("external_table_catalog", playlistWorkspace.CancelExternalTableCollectionLoadForShutdown);
        TryShutdownStep("play_history", () =>
        {
            playHistoryWorkflowOwner.Deactivate();
            playHistoryWorkflowOwner.ClearQueuedRefreshes();
            playHistoryWorkflowOwner.CancelDisplayTargetCatalogRefreshesForShutdown();
        });
        TryShutdownStep("playlist_index_prewarm", playlistWorkspace.CancelPlaylistLibraryIndexPrewarmForShutdown);
        TryShutdownStep("playlist_reload_cleanup", playlistWorkspace.CancelPlaylistReloadCleanupForShutdown);
        TryShutdownStep("maintenance_rescan", maintenanceRescanWorkflow.RequestShutdown);
        TryShutdownStep("folder_auto_rename", folderAutoRenameWorkflow.RequestShutdown);
        TryShutdownStep("package_install", packageInstallWorkflow.RequestShutdown);
        TryShutdownStep("startup_background_queue", () => startupBackgroundTaskScheduler.RequestShutdown(reason));
    }

    private sealed class ShutdownWaitTracker
    {
        private int slowWaitLogged;

        internal bool SlowWaitLogged => Volatile.Read(ref slowWaitLogged) != 0;

        internal void MarkSlowWaitLogged()
        {
            Interlocked.Exchange(ref slowWaitLogged, 1);
        }
    }

    private async Task WaitForScoreViewerRegistrationIdleAsync(ShutdownWaitTracker tracker)
    {
        Task registrationIdle = scoreViewerRegistrationWorkflow.WaitForIdleAsync();
        await WaitForTaskCompletionAsync(
            "scoreViewerRegistration",
            registrationIdle,
            ShutdownQueueDrainWarningThreshold,
            tracker,
            () => "idle=" + FormatBool(registrationIdle.IsCompleted)).ConfigureAwait(false);
        await registrationIdle.ConfigureAwait(false);
    }

    private async Task WaitForDropInstallQueueIdleAsync(ShutdownWaitTracker tracker)
    {
        Task queueIdle = packageInstallWorkflow.WaitForIdleAsync();
        await WaitForTaskCompletionAsync(
            "dropInstallQueue",
            queueIdle,
            ShutdownQueueDrainWarningThreshold,
            tracker,
            () => "idle=" + FormatBool(packageInstallWorkflow.IsIdle)).ConfigureAwait(false);
        await queueIdle.ConfigureAwait(false);
    }

    private async Task WaitForMaintenanceRescanIdleAsync(ShutdownWaitTracker tracker)
    {
        Task maintenanceRescanIdle = maintenanceRescanWorkflow.WaitForIdleAsync();
        await WaitForTaskCompletionAsync(
            "maintenanceRescan",
            maintenanceRescanIdle,
            ShutdownQueueDrainWarningThreshold,
            tracker,
            () => "idle=" + FormatBool(maintenanceRescanWorkflow.IsIdle)).ConfigureAwait(false);
        await maintenanceRescanIdle.ConfigureAwait(false);
    }

    private async Task WaitForFolderAutoRenameIdleAsync(ShutdownWaitTracker tracker)
    {
        Task folderAutoRenameIdle = folderAutoRenameWorkflow.WaitForIdleAsync();
        await WaitForTaskCompletionAsync(
            "folderAutoRename",
            folderAutoRenameIdle,
            ShutdownQueueDrainWarningThreshold,
            tracker,
            () => "idle=" + FormatBool(folderAutoRenameWorkflow.IsIdle)).ConfigureAwait(false);
        await folderAutoRenameIdle.ConfigureAwait(false);
    }

    private async Task WaitForPlaylistBuildIdleAsync(ShutdownWaitTracker tracker)
    {
        Task detailBuildIdle = playlistWorkspace.WaitForDetailBuildIdleAsync();
        await WaitForTaskCompletionAsync(
            "playlistBuild",
            detailBuildIdle,
            ShutdownQueueDrainWarningThreshold,
            tracker,
            () => playlistWorkspace.DescribeDetailBuildState(FormatBool)).ConfigureAwait(false);
        await detailBuildIdle.ConfigureAwait(false);
    }

    private async Task WaitForPlaylistSummaryDataBuildIdleAsync(ShutdownWaitTracker tracker)
    {
        Task summaryBuildIdle = playlistWorkspace.WaitForPlaylistSummaryDataBuildIdleAsync();
        await WaitForTaskCompletionAsync(
            "playlistSummaryDataBuild",
            summaryBuildIdle,
            ShutdownQueueDrainWarningThreshold,
            tracker,
            () => "idle=" + FormatBool(playlistWorkspace.IsPlaylistSummaryDataBuildIdle)).ConfigureAwait(false);
        await summaryBuildIdle.ConfigureAwait(false);
    }

    private async Task WaitForStartupBackgroundTasksIdleAsync(ShutdownWaitTracker tracker)
    {
        Task startupBackgroundIdle = startupBackgroundTaskScheduler.WaitForFullyIdleAsync();
        await WaitForTaskCompletionAsync(
            "startupBackgroundTasks",
            startupBackgroundIdle,
            ShutdownDrainWarningThreshold,
            tracker,
            startupBackgroundTaskScheduler.DescribeWaitState).ConfigureAwait(false);
        await startupBackgroundIdle.ConfigureAwait(false);
    }

    private async Task WaitForPlayHistoryRefreshIdleAsync(ShutdownWaitTracker tracker)
    {
        Task refreshQueuesIdle = playHistoryWorkflowOwner.WaitForRefreshQueuesIdleAsync();
        await WaitForTaskCompletionAsync(
            "playHistoryRefresh",
            refreshQueuesIdle,
            ShutdownQueueDrainWarningThreshold,
            tracker,
            () => playHistoryWorkflowOwner.DescribeRefreshQueues()
                + " " + playHistoryWorkflowOwner.DescribeDisplayTargetCatalogRefresh()).ConfigureAwait(false);
        await refreshQueuesIdle.ConfigureAwait(false);
        await WaitForConditionAsync(
            "playHistoryRefresh",
            () => playHistoryWorkflowOwner.IsDisplayTargetCatalogRefreshIdle,
            ShutdownQueueDrainWarningThreshold,
            tracker,
            () => playHistoryWorkflowOwner.DescribeRefreshQueues()
                + " " + playHistoryWorkflowOwner.DescribeDisplayTargetCatalogRefresh()).ConfigureAwait(false);
    }

    private async Task WaitForDeferredPlaylistWorkersIdleAsync(ShutdownWaitTracker tracker)
    {
        await WaitForConditionAsync(
            "deferredPlaylistWorkers",
            () => playlistReferenceApplyWorkflow.IsIdle,
            ShutdownQueueDrainWarningThreshold,
            tracker,
            () => playlistReferenceApplyWorkflow.DescribeWaitState()
                + " " + "playlistSyncOwnedByPlaylistAdmission=true").ConfigureAwait(false);
    }

    private async Task WaitForPlaylistReloadCleanupIdleAsync(ShutdownWaitTracker tracker)
    {
        Task reloadCleanupIdle = playlistWorkspace.WaitForPlaylistReloadCleanupIdleAsync();
        await WaitForTaskCompletionAsync(
            "playlistReloadCleanup",
            reloadCleanupIdle,
            ShutdownQueueDrainWarningThreshold,
            tracker,
            playlistWorkspace.DescribePlaylistReloadCleanupWaitState).ConfigureAwait(false);
        await reloadCleanupIdle.ConfigureAwait(false);
    }

    private async Task WaitForLibraryShutdownBlockingWorkAsync(ShutdownWaitTracker tracker)
    {
        if (Volatile.Read(ref libraryAttached))
        {
            await files.OperationAdmission.WaitForIdleAsync().ConfigureAwait(false);
        }
        await WaitForConditionAsync(
            "libraryShutdownWork",
            () => !Volatile.Read(ref libraryAttached) || !files.HasShutdownBlockingWork,
            ShutdownDrainWarningThreshold,
            tracker,
            () => !Volatile.Read(ref libraryAttached) ? "library=unattached" : files.GetShutdownBlockingWorkLogFields()).ConfigureAwait(false);
    }

    private async Task WaitForPlaylistShutdownBlockingWorkAsync(ShutdownWaitTracker tracker)
    {
        if (Volatile.Read(ref playlistAttached)) { await tables.WaitForPlaylistMutationIdleAsync().ConfigureAwait(false); }
        await WaitForConditionAsync(
            "playlistShutdownWork",
            () => !Volatile.Read(ref playlistAttached) || !tables.HasShutdownBlockingWork,
            ShutdownDrainWarningThreshold,
            tracker,
            () => !Volatile.Read(ref playlistAttached) ? "playlist=unattached" : tables.GetShutdownBlockingWorkLogFields()).ConfigureAwait(false);
    }

    private async Task WaitForSqliteConnectionsIdleAsync(ShutdownWaitTracker tracker)
    {
        Task idle = databaseScope.WaitForConnectionsIdleAsync();
        await WaitForTaskCompletionAsync(
            "sqliteConnections", idle, ShutdownQueueDrainWarningThreshold, tracker,
            () => "activeSqliteConnectionCount=" + databaseScope.ActiveConnectionCount).ConfigureAwait(false);
        await idle.ConfigureAwait(false);
    }

    // 接続数ゼロは解放の完了だけを示す。過去のclose失敗を同じappの正常終了へ読み替えません。
    private void ThrowIfSqliteCloseFailed()
    {
        if (databaseScope.SqliteCloseFailureCount != 0)
        {
            throw new IOException(BeMusicSeeker.Properties.Resources.DatabaseConnectionCloseFailed);
        }
    }

    private async Task WaitForTaskCompletionAsync(
        string target,
        Task task,
        TimeSpan warningThreshold,
        ShutdownWaitTracker tracker,
        Func<string> describeState)
    {
        if (task == null || task.IsCompleted)
        {
            return;
        }
        LogWaitStart(target);
        var stopwatch = Stopwatch.StartNew();
        bool warningLogged = false;
        var warningDelay = Task.Delay(warningThreshold);
        if (await Task.WhenAny(task, warningDelay).ConfigureAwait(false) == warningDelay)
        {
            // 閾値のTaskが先に完了した時点で閾値へ達したものとし、タイマー粒度による経過時間の誤差で記録を落とさない。
            LogSlowWaitIfNeeded(target, stopwatch, warningThreshold, tracker, ref warningLogged, describeState, thresholdReached: true);
            await Task.WhenAny(task).ConfigureAwait(false);
        }
    }

    private async Task WaitForConditionAsync(
        string target,
        Func<bool> isIdle,
        TimeSpan warningThreshold,
        ShutdownWaitTracker tracker,
        Func<string> describeState)
    {
        if (isIdle())
        {
            return;
        }
        LogWaitStart(target);
        var stopwatch = Stopwatch.StartNew();
        bool warningLogged = false;
        while (true)
        {
            await Task.Delay(100).ConfigureAwait(false);
            if (isIdle())
            {
                return;
            }
            LogSlowWaitIfNeeded(target, stopwatch, warningThreshold, tracker, ref warningLogged, describeState);
        }
    }

    private async Task WaitForMainOperationIdleAsync(ShutdownWaitTracker tracker)
    {
        Task waitTask = mainOperationSemaphore.WaitAsync();
        await WaitForTaskCompletionAsync(
            "mainOperationSemaphore",
            waitTask,
            ShutdownDrainWarningThreshold,
            tracker,
            () => "semaphoreAvailable=false").ConfigureAwait(false);
        await waitTask.ConfigureAwait(false);
        mainOperationSemaphore.Release();
    }

    private async Task WaitForDatabaseGatesAsync(ShutdownWaitTracker tracker)
    {
        var drain = Task.Run(() =>
        {
            // 開始済み操作の終端後に、外側の再入leaseも同じスレッド内で回収します。
            using (databaseScope.EnterSong()) { }
            using (databaseScope.EnterScore()) { }
        });
        await WaitForTaskCompletionAsync(
            "lr2DbProcessLocks", drain, ShutdownDrainWarningThreshold, tracker,
            () => "databaseGateDrainCompleted=" + FormatBool(drain.IsCompleted)).ConfigureAwait(false);
        await drain.ConfigureAwait(false);
    }

    private void LogWaitStart(string target)
    {
        try
        {
            logShutdown("wait_start target=" + formatTextForLog(target));
        }
        catch (Exception exception)
        {
            // 待機箇所の診断が失敗しても、受理済み処理の実終端を待ち続けます。
            LogWarningSafely(exception, "shutdown_wait_start_log_failed");
        }
    }

    private void LogSlowWaitIfNeeded(
        string target,
        Stopwatch stopwatch,
        TimeSpan warningThreshold,
        ShutdownWaitTracker tracker,
        ref bool warningLogged,
        Func<string> describeState,
        bool thresholdReached = false)
    {
        if (warningLogged || (!thresholdReached && stopwatch.Elapsed < warningThreshold))
        {
            return;
        }
        warningLogged = true;
        tracker?.MarkSlowWaitLogged();
        string state = string.Empty;
        if (describeState != null)
        {
            try
            {
                state = describeState();
            }
            catch (Exception exception)
            {
                state = "stateFailed=" + exception.GetType().Name;
            }
        }
        logShutdownWarning("wait_slow target=" + formatTextForLog(target)
            + " elapsedMs=" + stopwatch.ElapsedMilliseconds
            + (string.IsNullOrWhiteSpace(state) ? string.Empty : " " + state));
    }

    private void TryShutdownStep(string name, Action action)
    {
        try
        {
            action?.Invoke();
        }
        catch (Exception exception)
        {
            logShutdown((name ?? "step") + "_failed message=" + exception.Message);
        }
    }

    private void LogWarningSafely(Exception exception, string context)
    {
        try
        {
            logShutdownWarning(context + " message=" + exception.Message);
        }
        catch
        {
        }
    }

    private static string FormatBool(bool value)
    {
        return value.ToString().ToLowerInvariant();
    }
}
