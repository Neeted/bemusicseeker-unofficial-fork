using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Diagnostics;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Logging;
using Ribbit.Util.Extensions;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// 画面側へ渡す起動ライブラリ初期化の元の失敗を表します。
/// </summary>
internal sealed class StartupLibraryInitializationFailurePresentation
{
    /// <summary>
    /// 変更不能な失敗通知要求を作成します。
    /// </summary>
    /// <param name="exception">元の初期化失敗。</param>
    internal StartupLibraryInitializationFailurePresentation(Exception exception)
    {
        Exception = exception ?? throw new ArgumentNullException(nameof(exception));
    }

    /// <summary>
    /// 元の初期化失敗を取得します。
    /// </summary>
    internal Exception Exception { get; }
}

/// <summary>
/// 画面の境界で起動ライブラリ初期化の失敗を通知します。
/// </summary>
internal interface IStartupLibraryInitializationFailurePresenter
{
    /// <summary>
    /// 変更不能な起動失敗要求を通知します。
    /// </summary>
    /// <param name="presentation">失敗通知要求。</param>
    void Present(StartupLibraryInitializationFailurePresentation presentation);
}

/// <summary>
/// 既存の起動枠とL/P受付を管理し、保存済みデータ・必要出力・LR2の終端を手続きで結びます。
/// </summary>
internal sealed class StartupLibraryInitializationWorkflowOwner
{
    private readonly SemaphoreSlim operationGate;
    private readonly ApplicationDatabaseScope databaseScope;
    private readonly BmsDatabaseLoadOptions databaseLoadOptions;
    private readonly Func<Task> temporaryStartupCompletion;

    /// <summary>
    /// 起動ライブラリ初期化の管理主体を作成します。
    /// </summary>
    /// <param name="operationGate">起動と再読込みを直列化する既存の共有gate。</param>
    /// <param name="databaseScope">schema検査とモデル生成・終了処理で共有するDB所有者。</param>
    /// <param name="databaseLoadOptions">構成で捕捉済みのDB読取り方式。</param>
    /// <param name="temporaryStartupCompletion">一時領域の起動時整理の完了を返す窓口。省略時はアプリ全体の一時領域を使います。</param>
    internal StartupLibraryInitializationWorkflowOwner(ApplicationDatabaseScope databaseScope, BmsDatabaseLoadOptions databaseLoadOptions, SemaphoreSlim operationGate,
        Func<Task> temporaryStartupCompletion = null)
    {
        this.temporaryStartupCompletion = temporaryStartupCompletion ?? (() => TempDirectoryPublisher.StartupCompletion);
        this.databaseScope = databaseScope ?? throw new ArgumentNullException(nameof(databaseScope));
        this.databaseLoadOptions = databaseLoadOptions ?? throw new ArgumentNullException(nameof(databaseLoadOptions));
        this.operationGate = operationGate
            ?? throw new ArgumentNullException(nameof(operationGate));
    }

    /// <summary>検証済みDBの限定候補を作業スレッドで読み、親受付前に既存YesNo判断を捕捉します。成功した前段の境界で終了を伝播し、実際の読取・画面障害は保持します。予約やDB作成はしません。</summary>
    /// <param name="songDbPath">検証済み設定が指定する候補読取対象DB。</param>
    /// <param name="lr2TableNormalizationRoot">読込み側と同じ基準の補正用ルート。LR2連携モードの実効LR2ルートで、決まらなければ空です。</param>
    /// <param name="dialogs">受付外で利用者判断を待つ既存の画面通知先。</param>
    /// <param name="isShutdownRequested">既存の終了寿命。新しい利用者取消や共有予約は持ちません。</param>
    /// <param name="trace">候補の読取りと利用者の入力待ちを分ける性能記録。省略時は記録しません。</param>
    internal async Task<LeapYearFolderRepairApproval> PrepareLeapYearFolderRepairAsync(string songDbPath, string lr2TableNormalizationRoot, IUiDialogService dialogs, Func<bool> isShutdownRequested = null,
        StartupPreparationTrace trace = null)
    {
        trace ??= StartupPreparationTrace.Disabled;
        void ThrowIfShutdownRequested()
        {
            if (isShutdownRequested?.Invoke() == true) { throw new OperationCanceledException(); }
        }
        ThrowIfShutdownRequested();
        var service = new BmsLibraryInitializationService();
        IReadOnlyList<LeapYearFolderRepairCandidate> unreadable = [];
        IReadOnlyList<LeapYearFolderRepairCandidate> candidates;
        using (StartupPreparationTrace.Span inspection = trace.Begin("leap_year_inspect"))
        {
            candidates = await Task.Run(() =>
                service.CaptureLeapYearFolderRepairCandidates(new BmsLibraryDbGateway(databaseScope, databaseLoadOptions, songDbPath), lr2TableNormalizationRoot, out unreadable));
            inspection?.Complete(result: "candidates=" + candidates.Count);
        }
        ThrowIfShutdownRequested();
        List<LeapYearFolderRepairCandidate> approved = [];
        using StartupPreparationTrace.Span userInput = candidates.Count > 0 ? trace.Begin("leap_year_user_input") : null;
        foreach (LeapYearFolderRepairCandidate candidate in candidates)
        {
            ThrowIfShutdownRequested();
            UiDialogResult result = await dialogs.ConfirmAsync(new UiConfirmationRequest(candidate.ConfirmationMessage,
                BeMusicSeeker.Properties.Resources.MessageBoxTitle_Warning, UiDialogButton.YesNo, UiDialogIcon.Exclamation, UiDialogDefaultResult.No));
            if (result?.Status == UiDialogStatus.AppClosing) { ThrowIfShutdownRequested(); }
            UiDialogRoute.ThrowIfNotShown(result, "Startup leap-year folder repair confirmation");
            ThrowIfShutdownRequested();
            if (result.IsAccepted && result.DefaultResult == UiDialogDefaultResult.Yes) { approved.Add(candidate); }
        }
        userInput?.Complete();
        return new(songDbPath, candidates.Count > 0, approved, unreadable);
    }

    /// <summary>親受付とDB/writer保護の解放後、実補正の対象と既存警告を通知します。表示失敗は修復結果に合成せず、残りの通知も試みます。</summary>
    /// <param name="notification">この要求で確定した実修復の結果。nullなら通知せず終端します。</param>
    /// <param name="dialogs">親受付外の実通知Taskを所有する既存の表示先。</param>
    /// <param name="isShutdownRequested">呼出元の終了寿命。要求済みなら後続の通知を開始しません。</param>
    /// <param name="isCurrent">捕捉した要求の一致確認。旧要求から新しい通知を開始しません。</param>
    internal async Task PresentLeapYearFolderRepairAsync(LeapYearFolderRepairNotification notification, IUiDialogService dialogs, Func<bool> isShutdownRequested = null, Func<bool> isCurrent = null)
    {
        if (notification == null) { return; }
        foreach ((string path, Exception failure) in notification.Failures)
        {
            await PresentNotificationAsync(new UiMessageRequest(
                string.Format(BeMusicSeeker.Properties.Resources.Error_FailedToChangeDate, DisplayedExceptionMessage.Format(failure)) + Environment.NewLine + path,
                BeMusicSeeker.Properties.Resources.MessageBoxTitle_Error, UiDialogButton.OK, UiDialogIcon.Hand, UiDialogDefaultResult.OK),
                dialogs, isShutdownRequested, isCurrent, "Startup leap-year folder repair failure notification").ConfigureAwait(false);
        }
        if (notification.ShowWarning)
        {
            await PresentNotificationAsync(new UiMessageRequest(BeMusicSeeker.Properties.Resources.Warn_LR2LeapYearBugDetected,
                BeMusicSeeker.Properties.Resources.MessageBoxTitle_Warning, UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK),
                dialogs, isShutdownRequested, isCurrent, "Startup leap-year warning notification").ConfigureAwait(false);
        }
    }

    internal static string BuildAppSchemaRepairWarningMessage(AppSchemaPreflightResult preflightResult)
    {
        if (preflightResult == null)
        {
            throw new ArgumentNullException(nameof(preflightResult));
        }
        return BeMusicSeeker.Properties.Resources.AppSchemaRepairWarningMessage;
    }

    private bool schemaRepairApprovedForSession;

    /// <summary>親受付前にschemaの検査と既存の確認を終えます。取消は修復せず終了要求として返し、呼出元が受付解放後の既存Closeへ渡します。終了中は新規確認を開始しません。検査と利用者の入力待ちは <paramref name="trace"/> に分けて記録します。</summary>
    internal async Task<(AppSchemaPreflightResult Approval, bool ExitRequested)> PrepareSchemaAsync(StartupSettingsSnapshot settings, IUiDialogService dialogs,
        Func<bool> isShutdownRequested, StartupPreparationTrace trace = null)
    {
        trace ??= StartupPreparationTrace.Disabled;
        void CheckShutdown() { if (isShutdownRequested()) { throw new OperationCanceledException(); } }
        CheckShutdown();
        var service = new AppSchemaPreflightService(databaseScope);
        AppSchemaPreflightResult preflight;
        using (StartupPreparationTrace.Span inspection = trace.Begin("schema_inspect"))
        {
            preflight = await Task.Run(() => service.Inspect(settings.LR2SongDBPath)).ConfigureAwait(false);
            inspection?.Complete();
        }
        CheckShutdown();
        if (preflight.WarnRequired && !schemaRepairApprovedForSession)
        {
            CheckShutdown();
            using StartupPreparationTrace.Span userInput = trace.Begin("schema_user_input");
            UiDialogResult confirmation = await dialogs.ConfirmAsync(new UiConfirmationRequest(BuildAppSchemaRepairWarningMessage(preflight),
                BeMusicSeeker.Properties.Resources.AppSchemaRepairWarningTitle, UiDialogButton.OKCancel, UiDialogIcon.Exclamation, UiDialogDefaultResult.Cancel)).ConfigureAwait(false);
            userInput?.Complete();
            if (confirmation?.Status == UiDialogStatus.AppClosing && isShutdownRequested()) { throw new OperationCanceledException(); }
            UiDialogRoute.ThrowIfNotShown(confirmation, "App schema repair startup confirmation");
            CheckShutdown();
            if (!confirmation.IsAccepted) { return (null, true); }
            schemaRepairApprovedForSession = true;
        }
        return (preflight, false);
    }

    /// <summary>親L/P取得後に再検査し、受付前に承認した修復範囲でDB準備を終えます。新たに警告が必要な変更は受付外で再判断するため失敗させます。</summary>
    internal Task ApplyPreparedSchemaAsync(StartupSettingsSnapshot settings, AppSchemaPreflightResult approved)
        => Task.Run(() =>
        {
            var service = new AppSchemaPreflightService(databaseScope);
            AppSchemaPreflightResult current = service.Inspect(settings.LR2SongDBPath);
            if (current.WarnRequired && !approved.WarnRequired && !schemaRepairApprovedForSession)
            {
                throw new InvalidOperationException(BeMusicSeeker.Properties.Resources.AppSchemaRepairWarningMessage);
            }
            ApplyAppSchemaRepairForStartupOrThrow(service, current, settings.LR2SongDBPath);
        });

    private void ApplyAppSchemaRepairForStartupOrThrow(
        AppSchemaPreflightService appSchemaPreflightService,
        AppSchemaPreflightResult preflightResult,
        string songDbPath)
    {
        var gateway = new BmsLibraryDbGateway(databaseScope, databaseLoadOptions, songDbPath);
        if (preflightResult.WarnRequired || preflightResult.NeedsAppSchemaVersionRepair || preflightResult.RepairRequired)
        {
            gateway.RepairAppOwnedSchema();
        }
        else
        {
            gateway.EnsureAppOwnedSchema();
        }
        AppSchemaPreflightResult finalResult = appSchemaPreflightService.Inspect(songDbPath);
        if (finalResult.NeedsAppSchemaVersionRepair
            || finalResult.RepairRequired)
        {
            throw new InvalidOperationException("app schema repair did not converge.");
        }
    }

    /// <summary>親がL/Pを一度所有し、設定適用では呼出元の生存権限を借用します。部分取得時は副作用なく解放します。</summary>
    internal StartupRequiredOperationLease AcquireRequiredOperation(ChartFileOperationSynchronizer libraryAdmission,
        ChartFileOperationSynchronizer playlistAdmission, LibraryFileMutationCapability capability = null)
    {
        LibraryFileMutationLease libraryLease = capability != null ? libraryAdmission.Borrow(capability)
            : libraryAdmission.TryEnter(out IDisposable acquiredLibrary) ? (LibraryFileMutationLease)acquiredLibrary
            : throw CreateAdmissionFailure(libraryAdmission);
        try
        {
            LibraryFileMutationLease playlistLease = capability?.PlaylistCapability != null ? playlistAdmission.Borrow(capability.PlaylistCapability)
                : playlistAdmission.TryEnter(out IDisposable acquiredPlaylist) ? (LibraryFileMutationLease)acquiredPlaylist
                : throw CreateAdmissionFailure(playlistAdmission);
            return new StartupRequiredOperationLease(libraryLease, playlistLease);
        }
        catch { libraryLease.Dispose(); throw; }
    }

    private static Exception CreateAdmissionFailure(ChartFileOperationSynchronizer admission)
        => admission.IsAdmissionClosed ? new OperationCanceledException()
            : new InvalidOperationException(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy);

    /// <summary>成功公開後の警告と初回案内を受付外で待ちます。通知だけの失敗を初期化結果へ返さず、終了と要求の鮮度は維持します。</summary>
    /// <param name="stoppedOutputs">必須出力が止めた表。出力先が重なる表は、表名と出力先の一覧を一件の警告にまとめます。未登録の追加基点は既存の文言のまま理由ごとに分けて、一件の警告にまとめます。</param>
    /// <param name="temporaryDirectoryResolution">管理一時領域のルートの確定結果。指定フォルダーを使えず既定の場所へ戻していれば、プロセスにつき一度だけ警告します。</param>
    internal async Task PresentCompletionNotificationsAsync(LeapYearFolderRepairNotification repair, bool showRootWarning,
        bool firstStartup, IUiDialogService dialogs, Func<bool> shutdownRequested, Func<bool> isCurrent, IReadOnlyList<UiMessageRequest> backupNotifications = null, Exception lr2Failure = null,
        IReadOnlyList<PlaylistStoppedOutput> stoppedOutputs = null, Task<BeMusicSeeker.Runtime.TemporaryDirectoryResolution> temporaryDirectoryResolution = null)
    {
        foreach (UiMessageRequest request in backupNotifications ?? [])
        {
            await PresentNotificationAsync(request, dialogs, shutdownRequested, isCurrent, "Startup backup notification").ConfigureAwait(false);
        }
        await PresentLeapYearFolderRepairAsync(repair, dialogs, shutdownRequested, isCurrent).ConfigureAwait(false);
        if (showRootWarning) { await Show(BeMusicSeeker.Properties.Resources.Warning_LR2RootPathNotSet, BeMusicSeeker.Properties.Resources.Warning, UiDialogIcon.Exclamation).ConfigureAwait(false); }
        foreach (UiMessageRequest request in CreateStoppedOutputNotifications(stoppedOutputs))
        {
            await PresentNotificationAsync(request, dialogs, shutdownRequested, isCurrent, "Startup stopped output notification").ConfigureAwait(false);
        }
        if (lr2Failure != null)
        {
            await Show(BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_lr2_song_db_sync
                + Environment.NewLine + DisplayedExceptionMessage.Format(lr2Failure), BeMusicSeeker.Properties.Resources.Error, UiDialogIcon.Hand).ConfigureAwait(false);
        }
        await PresentTemporaryDirectoryFallbackAsync(temporaryDirectoryResolution, dialogs, shutdownRequested, isCurrent).ConfigureAwait(false);
        if (firstStartup) { await Show(BeMusicSeeker.Properties.Resources.Msg_init_completed, BeMusicSeeker.Properties.Resources.Information, UiDialogIcon.Asterisk).ConfigureAwait(false); }

        Task Show(string message, string title, UiDialogIcon image)
            => PresentNotificationAsync(new UiMessageRequest(message, title, UiDialogButton.OK, image, UiDialogDefaultResult.OK),
                dialogs, shutdownRequested, isCurrent, "Startup completion notification");
    }

    // 設定の再適用や全再初期化で起動の初期化が再度走っても、警告を繰り返さないための印です。
    private bool temporaryDirectoryFallbackNotified;

    /// <summary>
    /// 一時フォルダの指定を使えず既定の場所へ戻した確定結果があれば、プロセスにつき一度だけ警告します。起動は止めません。
    /// 確定結果は待ちますが同期的には待たず、要求が現行でなければ消費せず次の完了通知へ持ち越します。
    /// </summary>
    private async Task PresentTemporaryDirectoryFallbackAsync(Task<BeMusicSeeker.Runtime.TemporaryDirectoryResolution> resolutionTask,
        IUiDialogService dialogs, Func<bool> shutdownRequested, Func<bool> isCurrent)
    {
        if (resolutionTask == null || temporaryDirectoryFallbackNotified) { return; }
        BeMusicSeeker.Runtime.TemporaryDirectoryResolution resolution;
        try { resolution = await resolutionTask.ConfigureAwait(false); }
        catch (Exception failure)
        {
            // 確定そのものの失敗は診断ログが持つため、通知だけを省く。
            try { NLogWrapper.FileLogger?.Warn(failure, "startup_temp_directory_resolution_failed"); }
            catch { }
            return;
        }
        if (!resolution.IsFallback || isCurrent?.Invoke() == false || temporaryDirectoryFallbackNotified) { return; }
        temporaryDirectoryFallbackNotified = true;
        await PresentNotificationAsync(new UiMessageRequest(
            string.Format(BeMusicSeeker.Properties.Resources.TempDirectory_startup_fallback_warning,
                resolution.ConfiguredFolder, resolution.EffectiveRoot, DisplayedExceptionMessage.Format(resolution.Failure)),
            BeMusicSeeker.Properties.Resources.Warning, UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK),
            dialogs, shutdownRequested, isCurrent, "Startup temporary directory fallback notification").ConfigureAwait(false);
    }

    /// <summary>
    /// 必須出力が止めた表を、受付の解放後に通知する要求へ変換します。理由ごとに最大一件です。
    /// 未登録の追加基点は既存の文言を表ごとに整形して一件へまとめ、出力先が重なる表は導入文と「表名: 出力先」の一覧の一件にします。
    /// </summary>
    internal static IReadOnlyList<UiMessageRequest> CreateStoppedOutputNotifications(IReadOnlyList<PlaylistStoppedOutput> stoppedOutputs)
    {
        List<UiMessageRequest> requests = [];
        PlaylistStoppedOutput[] unregistered = [.. (stoppedOutputs ?? []).Where(stopped => stopped.Reason == PlaylistOutputStopReason.UnregisteredBase)];
        if (unregistered.Length > 0)
        {
            requests.Add(new(string.Join(Environment.NewLine, unregistered.Select(stopped => string.Format(
                BeMusicSeeker.Properties.Resources.Warn_UnregisteredCustomFolderOutputBase, stopped.TableName, stopped.BaseName))),
                BeMusicSeeker.Properties.Resources.Warning, UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK));
        }
        PlaylistStoppedOutput[] collisions = [.. (stoppedOutputs ?? []).Where(stopped => stopped.Reason == PlaylistOutputStopReason.Collision)];
        if (collisions.Length > 0)
        {
            requests.Add(new(PlaylistOperationNotificationOwner.CreateStoppedOutputsText(collisions).Format(),
                BeMusicSeeker.Properties.Resources.Warning, UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK));
        }
        return requests;
    }

    // 起動後の案内だけを扱います。事前のConfirmAsyncには適用しません。
    private static async Task PresentNotificationAsync(UiMessageRequest request, IUiDialogService dialogs,
        Func<bool> shutdownRequested, Func<bool> isCurrent, string route)
    {
        if (isCurrent?.Invoke() == false) { return; }
        if (shutdownRequested?.Invoke() == true) { throw new OperationCanceledException(); }
        try
        {
            UiDialogResult result = await dialogs.ShowMessageAsync(request).ConfigureAwait(false);
            if (result?.Status == UiDialogStatus.AppClosing && shutdownRequested?.Invoke() == true) { throw new OperationCanceledException(); }
            UiDialogRoute.ThrowIfNotShown(result, route);
        }
        catch (OperationCanceledException) when (shutdownRequested?.Invoke() == true) { throw; }
        catch (Exception failure)
        {
            try { NLogWrapper.FileLogger?.Warn(failure, "startup_notification_failed route=" + route); }
            catch { }
        }
        if (shutdownRequested?.Invoke() == true) { throw new OperationCanceledException(); }
    }

    /// <summary>モデルの既存走査警告結果を、受付外の既存表示要求へ変換します。</summary>
    internal static UiMessageRequest CreateScanWarningNotification(LibraryScanWarning warning)
    {
        string reason = string.IsNullOrWhiteSpace(warning.Reason) ? "unknown" : warning.Reason;
        string format = warning.Kind switch
        {
            LibraryScanWarningKind.EverythingFallback => BeMusicSeeker.Properties.Resources.Warn_EverythingFallbackScanUsed,
            LibraryScanWarningKind.Incomplete => BeMusicSeeker.Properties.Resources.Warn_FileScanSkippedIncomplete,
            LibraryScanWarningKind.EmptyWithExistingData => BeMusicSeeker.Properties.Resources.Warn_EmptyScanWithExistingDbSkipped,
            _ => throw new ArgumentOutOfRangeException(nameof(warning))
        };
        return new(string.Format(format, reason), BeMusicSeeker.Properties.Resources.MessageBoxTitle_Warning,
            UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK);
    }

    /// <summary>独立した保存ヘッダーとファイル走査を並列に読み、ローカル出力、必要LR2同期を順に直接待ちます。</summary>
    /// <param name="isShutdownRequested">既存Shellの終了受付も含め、選択の前後で確認する寿命。</param>
    /// <param name="dialogs">保留復元の未確定失敗に限り明示選択を待つ画面窓口。</param>
    /// <param name="scoreNotificationObserver">親の局所結果への単純受渡し。採用は本体で完了し、返された純通知は実親L/P解放後に実行します。</param>
    /// <param name="forceBeatorajaBmtProjection">今回の必要BMT出力に署名一致による省略を適用しないか。</param>
    /// <param name="isNormalStartup">描画後の通常起動だけ、未読込の所属行を譜面情報と並行して読みます。</param>
    internal async Task<StartupRequiredInitializationResult> InitializeRequiredAsync(BMSLibrary library, BMSPlaylist playlist,
        Lr2SongDbSyncWorkflowOwner lr2Workflow, PerformanceInteraction performanceInteraction, LibraryFileMutationCapability capability, IUiDialogService dialogs, OperationProgressRequest originatingRequest = null, CustomFolderOutputSettingsSnapshot customFolderSettings = null,
        LeapYearFolderRepairApproval leapYearRepairApproval = null, Action<LeapYearFolderRepairNotification> repairNotificationObserver = null, Action<LibraryScanWarning> warningObserver = null, Action<ScoreAdoptionNotification> scoreNotificationObserver = null, bool forceBeatorajaBmtProjection = false, Func<bool> isShutdownRequested = null, bool isNormalStartup = true)
    {
        Task<LibraryFileInitializationResult> filesTask = Task.Run(() => library.InitializeStartup([], null, performanceInteraction, capability, originatingRequest, leapYearRepairApproval, repairNotificationObserver, warningObserver, scoreNotificationObserver));
        Task<bool> headersTask;
        try { headersTask = playlist.LoadStartupHeadersAsync(capability.PlaylistCapability); }
        catch (Exception failure) { headersTask = Task.FromException<bool>(failure); }
        // 一方が失敗しても開始済みの相手とcleanupを回収してから親受付を解放する。
        await Task.WhenAll(filesTask, headersTask).ConfigureAwait(false);
        LibraryFileInitializationResult fileResult = await filesTask.ConfigureAwait(false);
        if (await RestorePendingPackagesAsync(library, capability, fileResult.Options, dialogs, isShutdownRequested).ConfigureAwait(false))
        { return new(fileResult, null, ExitRequested: true); }
        if (library.IsShutdownRequested) { throw new OperationCanceledException(); }
        BmsLibraryOptionsSnapshot options = fileResult.Options ?? library.Lr2Synchronization.CurrentOptionsSnapshot;
        bool canSynchronize = options.OperationModeLR2DB && !fileResult.SkipLr2Synchronization;
        bool prepareAllCustomFolders = canSynchronize
            && library.Lr2Synchronization.EvaluateLr2SongDbSyncStatus(true, DateTime.UtcNow).IsNeeded;
        (RequiredChartInfoHydrationResult chartInfo, PlaylistStartupOutputsResult outputs) =
            await CompleteRequiredLocalAsync(library, playlist, fileResult, await headersTask.ConfigureAwait(false),
                prepareAllCustomFolders, capability, originatingRequest, customFolderSettings, forceBeatorajaBmtProjection, isNormalStartup, isShutdownRequested).ConfigureAwait(false);

        Exception lr2Failure = null;
        bool convergenceReady = fileResult.CatalogFullyApplied && !options.OperationModeLR2DB;
        if (canSynchronize)
        {
            try
            {
                bool synchronized = await lr2Workflow.SynchronizeAtStartupAsync("required_initialization", fileResult,
                    outputs.PreparedSurface, capability, originatingRequest, options).ConfigureAwait(false);
                convergenceReady = fileResult.CatalogFullyApplied && synchronized;
            }
            catch (OperationCanceledException) when (library.IsShutdownRequested) { throw; }
            catch (Exception failure)
            {
                library.Lr2Synchronization.RecordLr2SongDbSyncFailure(string.Empty,
                    library.Lr2SongDbSyncRequestedVersion, failure, "failed");
                lr2Failure = failure;
                Task.FromException(failure).ObserveFault("RequiredStartupLr2Sync");
            }
        }
        if (library.IsShutdownRequested) { throw new OperationCanceledException(); }
        return new(fileResult, lr2Failure, chartInfo, CatalogConvergenceReady: convergenceReady, StoppedOutputs: outputs.StoppedOutputs);
    }

    /// <summary>稼働中の再初期化でファイル更新と必須の局所出力・参照・ChartInfoを完了します。</summary>
    /// <param name="isShutdownRequested">既存Shellの終了受付も含め、選択の前後で確認する寿命。</param>
    /// <param name="dialogs">保留復元の未確定失敗に限り明示選択を待つ画面窓口。</param>
    /// <param name="scoreNotificationObserver">親の局所結果への単純受渡し。採用は本体で完了し、返された純通知は実親L/P解放後に実行します。</param>
    internal async Task<StartupRequiredInitializationResult> ReinitializeAsync(BMSLibrary library, BMSPlaylist playlist,
        LibraryFileMutationCapability capability, IUiDialogService dialogs, OperationProgressRequest originatingRequest = null,
        LeapYearFolderRepairApproval leapYearRepairApproval = null, Action<LeapYearFolderRepairNotification> repairNotificationObserver = null, Action<LibraryScanWarning> warningObserver = null, Action<ScoreAdoptionNotification> scoreNotificationObserver = null, Func<bool> isShutdownRequested = null)
    {
        LibraryFileInitializationResult result = await Task.Run(() => library.ReinitializeUnderAdmission(capability, originatingRequest, leapYearRepairApproval, repairNotificationObserver, warningObserver, scoreNotificationObserver)).ConfigureAwait(false);
        if (await RestorePendingPackagesAsync(library, capability, result.Options, dialogs, isShutdownRequested).ConfigureAwait(false))
        { return new(result, null, ExitRequested: true); }
        (RequiredChartInfoHydrationResult chartInfo, PlaylistStartupOutputsResult outputs) =
            await CompleteRequiredLocalAsync(library, playlist, result, verifyRows: false,
                prepareAllCustomFolders: false, capability, originatingRequest).ConfigureAwait(false);
        return new(result, null, chartInfo, CatalogConvergenceReady: result.CatalogFullyApplied, StoppedOutputs: outputs.StoppedOutputs);
    }

    /// <summary>保留全復元だけを再試行し、未確定失敗に対する明示選択を同じ親L/P内で待ちます。モデルの保護は各APIの終端で解放済みです。</summary>
    /// <param name="library">今回のライブラリ。</param>
    /// <param name="capability">呼出元が実終端まで保持するL/P権限。</param>
    /// <param name="options">ファイル段階が捕捉した今回の設定。</param>
    /// <param name="dialogs">型付き選択を表示する既存の窓口。</param>
    /// <param name="isShutdownRequested">モデル終了通知前の既存Shell終了受付も確認する寿命。</param>
    /// <returns>通常の終了経路への引渡しを明示選択した場合だけ真。</returns>
    internal async Task<bool> RestorePendingPackagesAsync(BMSLibrary library, LibraryFileMutationCapability capability,
        BmsLibraryOptionsSnapshot options, IUiDialogService dialogs, Func<bool> isShutdownRequested = null)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        // 整理が消す入力を実在するものとして復元しないよう、起動時整理の後に読む。整理の失敗は診断済みで、復元の成否に影響させない。
        await temporaryStartupCompletion().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        PendingPackageRestoreException currentFailure;
        try
        {
            await library.RestorePendingPackagesUnderAdmissionAsync(capability, options).ConfigureAwait(false);
            return false;
        }
        catch (PendingPackageRestoreException failure) { currentFailure = failure; }
        while (true)
        {
            // DB確定後の通知・配送・Readyの失敗はこのcatchへ含めず、通常の初期化失敗へ返す。
            try { NLogWrapper.FileLogger?.Warn(currentFailure.InnerException ?? currentFailure, "pending_package_restore_failed"); }
            catch { /* 元の復元原因を診断の失敗で置き換えません。 */ }
            if (library.IsShutdownRequested || isShutdownRequested?.Invoke() == true) { throw new OperationCanceledException(); }
            UiWindowDialogResult<PendingPackageRestoreChoice> response = await dialogs.ShowWindowAsync(
                new UiWindowDialogRequest<PendingPackageRestoreWindow, PendingPackageRestoreChoice>(
                    () => new PendingPackageRestoreWindow(currentFailure.InnerException?.Message ?? currentFailure.Message),
                    window => window.Choice)).ConfigureAwait(false);
            if (library.IsShutdownRequested || isShutdownRequested?.Invoke() == true) { throw new OperationCanceledException(); }
            if (response.Status is not (UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser))
            { throw new InvalidOperationException(string.Format(BeMusicSeeker.Properties.Resources.Error_PendingRestoreDialogFailedFormat, response.Status), response.Error); }
            if (!response.IsAccepted || response.Value == PendingPackageRestoreChoice.None)
            { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(currentFailure).Throw(); }
            if (response.Value == PendingPackageRestoreChoice.Exit) { return true; }
            try
            {
                if (response.Value == PendingPackageRestoreChoice.Reset)
                { await library.ResetPendingPackagesUnderAdmissionAsync(capability).ConfigureAwait(false); }
                else if (response.Value == PendingPackageRestoreChoice.Retry)
                { await library.RestorePendingPackagesUnderAdmissionAsync(capability, options).ConfigureAwait(false); }
                else { throw new InvalidOperationException(BeMusicSeeker.Properties.Resources.Error_PendingRestoreChoiceUnknown); }
                return false;
            }
            catch (PendingPackageRestoreException failure) { currentFailure = failure; }
        }
    }

    private static async Task<(RequiredChartInfoHydrationResult ChartInfo, PlaylistStartupOutputsResult Outputs)> CompleteRequiredLocalAsync(
        BMSLibrary library, BMSPlaylist playlist, LibraryFileInitializationResult fileResult, bool verifyRows, bool prepareAllCustomFolders,
        LibraryFileMutationCapability capability, OperationProgressRequest originatingRequest, CustomFolderOutputSettingsSnapshot customFolderSettings = null, bool forceBeatorajaBmtProjection = false,
        bool isNormalStartup = false, Func<bool> isShutdownRequested = null)
    {
        bool Stopping() => library.IsShutdownRequested || isShutdownRequested?.Invoke() == true;
        if (Stopping()) { throw new OperationCanceledException(); }
        if (fileResult.NormalOutputBasePathChange is { } pathChange)
        {
            customFolderSettings = (customFolderSettings ?? playlist.GetCustomFolderOutputSettings()).WithDirectoryPaths(
                path => BmsLibraryOptionsSnapshot.ApplyConfirmedRootPrefixes(path, [pathChange.Previous], [pathChange.Current]));
        }
        (RequiredChartInfoHydrationResult chartInfo, PlaylistEntriesHydrationOwner.StartupRead entries) = await PrepareRequiredDataAsync(isNormalStartup,
            () => playlist.BeginStartupEntriesRead(capability.PlaylistCapability, Stopping),
            () => Task.Run(() => library.EnsureRequiredStartupData(capability, originatingRequest))).ConfigureAwait(false);
        if (Stopping())
        {
            // 出力準備へ進まない場合も、回収した所属行の実失敗を終了取消で置き換えない。
            if (entries != null) { await entries.Rows.ConfigureAwait(false); }
            throw new OperationCanceledException();
        }
        PlaylistStartupOutputsResult outputs = await playlist.CompleteStartupOutputsAsync(verifyRows, prepareAllCustomFolders,
            capability.PlaylistCapability, originatingRequest, customFolderSettings, forceBeatorajaBmtProjection,
            fileResult.NormalOutputBasePathChange, entries).ConfigureAwait(false);
        if (library.IsShutdownRequested) { throw new OperationCanceledException(); }
        return (chartInfo, outputs);
    }

    /// <summary>通常起動では未公開の所属行と譜面情報を親受付内で読みます。両方を回収し、所属行の失敗は出力準備の従来の反映地点へ渡します。</summary>
    internal static async Task<(RequiredChartInfoHydrationResult ChartInfo, PlaylistEntriesHydrationOwner.StartupRead Entries)> PrepareRequiredDataAsync(
        bool isNormalStartup, Func<PlaylistEntriesHydrationOwner.StartupRead> beginEntriesRead, Func<Task<RequiredChartInfoHydrationResult>> prepareCharts)
    {
        PlaylistEntriesHydrationOwner.StartupRead entries = isNormalStartup ? beginEntriesRead() : null;
        try
        {
            return (await prepareCharts().ConfigureAwait(false), entries);
        }
        finally
        {
            // 譜面情報側が失敗しても、接続を解放するまで待ち、同時に失敗した所属行の例外で元の失敗を置き換えない。
            if (entries != null) { await ((Task)entries.Rows).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); }
        }
    }

    /// <summary>
    /// 共有gateを取得し、一度だけ解放するleaseを返します。
    /// </summary>
    /// <returns>取得した共有gateの型付きlease。</returns>
    internal async Task<StartupLibraryInitializationGateLease> AcquireGateAsync()
    {
        await operationGate.WaitAsync();
        return new StartupLibraryInitializationGateLease(operationGate);
    }
}

/// <summary>
/// 取得済みの起動gateを所有し、一度だけ解放します。
/// </summary>
internal sealed class StartupLibraryInitializationGateLease : IDisposable
{
    private SemaphoreSlim operationGate;

    /// <summary>
    /// 取得済みgateのleaseを作成します。
    /// </summary>
    /// <param name="operationGate">このleaseが所有するgate。</param>
    internal StartupLibraryInitializationGateLease(SemaphoreSlim operationGate)
    {
        this.operationGate = operationGate
            ?? throw new ArgumentNullException(nameof(operationGate));
    }

    /// <summary>
    /// 取得したgateを一度だけ解放します。
    /// </summary>
    public void Dispose()
    {
        SemaphoreSlim gate = Interlocked.Exchange(ref operationGate, null);
        gate?.Release();
    }
}

/// <summary>親が保持する受付と派生権限を一括解放します。子の借用は親受付を解放しません。</summary>
internal sealed class StartupRequiredOperationLease : IDisposable
{
    private readonly LibraryFileMutationLease libraryLease;
    private readonly LibraryFileMutationLease playlistLease;
    private readonly LibraryFileMutationCapability libraryAuthority;
    private readonly LibraryFileMutationCapability playlistAuthority;

    internal StartupRequiredOperationLease(LibraryFileMutationLease libraryLease, LibraryFileMutationLease playlistLease)
    {
        this.libraryLease = libraryLease;
        this.playlistLease = playlistLease;
        libraryAuthority = libraryLease.CreateMutationCapability();
        playlistAuthority = playlistLease.CreateMutationCapability();
        Capability = libraryAuthority.WithPlaylistCapability(playlistAuthority);
    }

    /// <summary>全必須処理とcleanupの終端まで生存するL/P権限です。</summary>
    internal LibraryFileMutationCapability Capability { get; }

    public void Dispose()
    {
        Capability.Dispose();
        playlistAuthority.Dispose();
        libraryAuthority.Dispose();
        playlistLease.Dispose();
        libraryLease.Dispose();
    }
}

/// <summary>ローカル成功・LR2単独失敗と、親受付解放後に引き渡す明示終了選択を区別します。ローカル失敗は例外で伝播します。</summary>
/// <param name="CatalogConvergenceReady">正本・索引と今回の必須処理が成功し、必須UIの成功後に受付へ公開できる事実です。LR2起動では全体同期の実完了または完了済みの確認も必要です。</param>
/// <param name="ExitRequested">保留復元の選択で明示した終了です。通常成功と出力・後続の開始より前に、親受付解放後の既存Closeへ渡します。</param>
/// <param name="StoppedOutputs">必須出力が止めた表（衝突した表、未登録の追加基点を使う表）の不変の事実です。受付の保持中は通知せず、受付の解放後に一件ずつ通知します。</param>
internal sealed record StartupRequiredInitializationResult(LibraryFileInitializationResult FileResult, Exception Lr2Failure,
    RequiredChartInfoHydrationResult ChartInfo = null, bool ExitRequested = false, bool CatalogConvergenceReady = false,
    IReadOnlyList<PlaylistStoppedOutput> StoppedOutputs = null);
