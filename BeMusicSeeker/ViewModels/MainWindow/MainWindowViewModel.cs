using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Diagnostics;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.Runtime;
using BeMusicSeeker.Views.Dialogs;
using Livet;
using Livet.EventListeners;
using NLog;
using Ribbit.Logging;
using Ribbit.Util.Extensions;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// Supplies the shell lifecycle state required before a library reload can run.
/// </summary>
internal interface IMainWindowInitializationStatePort
{
    /// <summary>
    /// Gets whether the shell has completed its library initialization boundary.
    /// </summary>
    bool IsInitializationCompleted { get; }
}

/// <summary>
/// BeMusicSeeker のメイン画面を制御する ViewModel です。
/// ライブラリ（BMSファイル群）やプレイリストの管理、各ビュー状態の維持、内蔵および外部BMSプレイヤー機能の連携のほか、
/// UI (MainWindow) とのデータバインディングやルーティングを担います。
/// </summary>
public partial class MainWindowViewModel : ViewModel,
    ISettingsDialogStatePort,
    IStartupLibraryApplicationPort,
    IMainWindowInitializationStatePort
{
    /// <summary>
    /// Gets status-bar progress presentation state owned by the composed progress hub.
    /// </summary>
    public OperationProgressHubViewModel ProgressHub { get; }

    internal ChartMutationActivityOwner ChartMutationActivity { get; private set; }

    /// <summary>
    /// Gets the composed package-install workflow that owns dropped and playlist-url ingress.
    /// </summary>
    internal PackageInstallWorkflowOwner PackageInstallWorkflow { get; private set; }

    /// <summary>
    /// Gets the composed all-owned maintenance rescan workflow.
    /// </summary>
    internal ChartMaintenanceWorkflowOwner MaintenanceRescanWorkflow { get; private set; }

    /// <summary>
    /// Gets the composed folder auto-rename workflow.
    /// </summary>
    internal FolderAutoRenameWorkflowOwner FolderAutoRenameWorkflow { get; private set; }

    /// <summary>譜面ビューア登録の操作、進捗、中断と終了を共有する管理主体です。</summary>
    internal ScoreViewerRegistrationWorkflowOwner ScoreViewerRegistration { get; private set; }

    internal ZeroNoteMaintenanceWorkflowOwner ZeroNoteMaintenance { get; private set; }

    internal PackageCatalogWorkflowOwner PackageCatalog { get; private set; }

    internal DuplicateMaintenanceWorkflowOwner DuplicateMaintenanceWorkflow { get; private set; }

    /// <summary>統合候補一覧の安全性確認の手順です。ボタン・メニュー・チェックの操作を受けます。</summary>
    internal DuplicateMergeVerificationWorkflowOwner DuplicateMergeVerification { get; private set; }

    /// <summary>分裂配置のツリーを選んだときの探索と、探索条件の調整・再探索の手順を管理します。探索条件の行の入力と「再探索」ボタンが接続します。</summary>
    public SplitPlacementSearchWorkflowOwner SplitPlacementSearch { get; private set; }

    /// <summary>重複音源のツリーを選んだときの探索の手順を管理します。</summary>
    public AudioDuplicateSearchWorkflowOwner AudioDuplicateSearch { get; private set; }

    /// <summary>整理候補一覧の確認の手順です。ボタンとメニューの操作を受けます。</summary>
    internal AudioDuplicateVerificationWorkflowOwner AudioDuplicateVerification { get; private set; }

    /// <summary>整理候補一覧からの整理の手順です。ボタンの操作を受けます。</summary>
    internal AudioDuplicateOrganizeWorkflowOwner AudioDuplicateOrganize { get; private set; }

    internal SelectedChartMutationWorkflowOwner SelectedChartMutations { get; private set; }

    internal SelectedChartExternalActionWorkflowOwner SelectedChartExternalActions { get; private set; }

    internal SelectedChartResourceHealthWorkflowOwner SelectedChartResourceHealth { get; private set; }

    internal ChartInfoParseFailureRemovalWorkflowOwner ChartInfoParseFailureRemoval { get; private set; }

    internal SelectedChartAudioConversionWorkflowOwner SelectedChartAudioConversion { get; private set; }

    internal Lr2SongDbSyncWorkflowOwner Lr2SongDbSyncWorkflow { get; private set; }

    /// <summary>
    /// Gets the file-diff reload owner that sequences library reload before LR2 song DB synchronization.
    /// </summary>
    internal FileDiffReloadWorkflowOwner FileDiffReloadWorkflow { get; private set; }

    internal PendingPackageWorkflowOwner PendingPackages { get; private set; }

    /// <summary>
    /// Gets the playlist-table reload owner that sequences table storage reload and external sync queueing.
    /// </summary>
    internal PlaylistTablesReloadWorkflowOwner PlaylistTablesReloadWorkflow { get; private set; }

    /// <summary>
    /// Gets the score-only reload owner for the library score-storage operation.
    /// </summary>

    /// <summary>
    /// Gets the one-shot startup update workflow owned by application composition.
    /// </summary>
    internal StartupUpdateWorkflowOwner StartupUpdateWorkflow { get; private set; }

    internal ElevatedProcessWarningWorkflowOwner ElevatedProcessWarningWorkflow { get; private set; }

    /// <summary>起動の完了後に一度だけ判断する、GitHubのスター依頼の所有者です。</summary>
    internal GitHubStarPromptWorkflowOwner GitHubStarPromptWorkflow { get; private set; }

    internal ShellActivationWorkflowOwner ShellActivationWorkflow { get; private set; }

    internal ShellShutdownWorkflowOwner ShellShutdownWorkflow { get; private set; }

    /// <summary>画面の保存状況と終了処理で共有する、構成固有の設定保存を取得します。</summary>
    internal DeferredSettingsWriter DeferredSettings => applicationComposition.SettingsEditSession.Values.Deferred;

    /// <summary>
    /// Gets playback adapter state and telemetry while chart-row traversal remains on the shell ViewModel.
    /// </summary>
    public PlaybackPanelViewModel PlaybackPanel { get; }

    /// <summary>
    /// Gets main chart-table binding state while refresh orchestration remains in the shell ViewModel.
    /// </summary>
    public MainChartListViewModel MainChartList { get; }

    /// <summary>
    /// Gets settings owned by the MainWindow view-host boundary.
    /// </summary>
    public IMainWindowViewSettingsStore ViewSettings { get; }

    /// <summary>
    /// 構築時に捕捉した「起動時にインストール保留を選択」の値を取得します。初期一覧のモードと画面側の初期選択が同じ値に従い、
    /// 設定を後から変えても起動中の初期選択を動かさないために、設定ストアではなくここに固定します。
    /// </summary>
    internal bool StartupInitialSelectionIsInstallPending { get; }

    /// <summary>
    /// Gets playlist detail/summary presentation state while shell workflows remain in the root ViewModel.
    /// </summary>
    public PlaylistWorkspaceViewModel PlaylistWorkspace { get; }

    /// <summary>
    /// Gets the chart-list filter input state owned by the chart-list feature.
    /// </summary>
    public ChartListFilterViewModel ChartFilters { get; }

    /// <summary>
    /// Gets the library-folder tree presentation owner.
    /// </summary>
    public LibraryFolderTreeViewModel LibraryFolderTree { get; }

    /// <summary>
    /// Gets the installed and pending package tree presentation owner.
    /// </summary>
    public InstallTreeViewModel InstallTree { get; }

    /// <summary>
    /// Gets the maintenance tree presentation owner.
    /// </summary>
    public MaintenanceTreeViewModel MaintenanceTree { get; }

    /// <summary>
    /// 統合候補一覧の管理主体を取得します。重複ツリーの先頭のノードで選んだ画面が、この一覧を表示します。
    /// </summary>
    public DuplicateMergeCandidateListOwner DuplicateMergeCandidateList { get; }

    /// <summary>
    /// 分裂配置の統合候補一覧の管理主体を取得します。分裂配置ツリーの先頭のノードで選んだ画面が、この一覧を表示します。
    /// 状態は重複の統合候補一覧とは独立です。
    /// </summary>
    public DuplicateMergeCandidateListOwner SplitPlacementMergeCandidateList { get; }

    /// <summary>分裂配置の統合候補一覧の安全性確認の手順です。</summary>
    internal DuplicateMergeVerificationWorkflowOwner SplitPlacementMergeVerification { get; private set; }

    /// <summary>
    /// 重複音源の整理候補一覧の管理主体を取得します。重複音源ツリーの先頭のノードで選んだ画面が、この一覧を表示します。
    /// 状態は統合候補一覧とは独立で、型も別です。
    /// </summary>
    public AudioDuplicateCandidateListOwner AudioDuplicateCandidateList { get; }

    /// <summary>
    /// 現在の画面種別が重複音源かです。共用の検索欄・件数と、専用の表・操作の行を、整理候補一覧の管理主体へ接続するかを決めます。
    /// 新しい独立した状態は持たず、画面種別から導きます。
    /// </summary>
    public bool DisplaysAudioDuplicateCandidateList
    {
        get
        {
            lock (playHistoryViewRequestLock) { return treeViewFilterTypeSelected == MainViewUpdateMode.AudioDuplicateFilterSelected; }
        }
    }

    /// <summary>
    /// 共用の検索欄・除外欄・表示切替えが束縛される、表示中の一覧の管理主体です。重複音源の画面種別では整理候補一覧、それ以外では統合候補一覧（<see cref="DisplayedCandidateList"/>）です。
    /// 画面種別が変わると変更を通知します。
    /// </summary>
    public ViewModel DisplayedCandidatePresentation
        => DisplaysAudioDuplicateCandidateList ? AudioDuplicateCandidateList : DisplayedCandidateList;

    /// <summary>
    /// 統合候補一覧の共用の表と操作の行き先が、分裂配置の管理主体かです。重複か分裂配置の画面種別を選んだときに決まり、
    /// その他の画面種別では最後に選んだ側を保ちます。離れている間に共用の表の行集合を差し替えて、行の選択を失わないためです。
    /// </summary>
    public bool DisplaysSplitPlacementCandidateList
    {
        get
        {
            lock (playHistoryViewRequestLock) { return displaysSplitPlacementCandidateList; }
        }
    }

    /// <summary>共用の統合候補一覧の表・検索欄・件数・操作が束縛される、表示中の統合候補一覧の管理主体です。画面種別が変わると変更を通知します。</summary>
    public DuplicateMergeCandidateListOwner DisplayedCandidateList
        => DisplaysSplitPlacementCandidateList ? SplitPlacementMergeCandidateList : DuplicateMergeCandidateList;

    /// <summary>表示中の統合候補一覧に対応する、安全性確認の手順です。</summary>
    internal DuplicateMergeVerificationWorkflowOwner DisplayedCandidateVerification
        => DisplaysSplitPlacementCandidateList ? SplitPlacementMergeVerification : DuplicateMergeVerification;

    internal RegularChartListOwner RegularChartList => regularChartListOwner;

    public PlayHistoryWorkflowOwner PlayHistory { get; }

    /// <summary>
    /// 起動・リロード進捗の対象 operation 種別です。
    /// </summary>
    private enum UiRefreshChannel
    {
        None = 0,
        LibraryMainView = 1,
        LibraryFolderTree = 2,
        InstallTree = 4,
        PlaylistTree = 8,
        DuplicateTree = 16
    }

    private const UiRefreshChannel StartupBasicPresentationChannels =
        UiRefreshChannel.LibraryFolderTree
        | UiRefreshChannel.PlaylistTree;



    private bool initializationCompleted;

    public bool IsInitializationCompleted => initializationCompleted;

    private bool hasActiveLibraryProfile;

    public bool HasActiveLibraryProfile => hasActiveLibraryProfile;



    private BMSLibrary files;

    /// <summary>現在のライブラリ所属と不変譜面値を、表示の独立観測へ捕捉します。未構成時はnullです。</summary>
    internal CatalogChartCollectionSnapshot CaptureLibraryCatalog()
        => files?.CaptureNormalLibraryChartSnapshot();

    private BMSPlaylist tables;

    private event EventHandler libraryOperationAvailabilityChanged;

    private event Action<Lr2PlayHistorySchemaStatusSnapshot> lr2PlayHistorySchemaStatusChanged;

    Task<StartupInitializationResult> ISettingsDialogStatePort.InitializeLibraryAsync(LibraryFileMutationCapability capability,
        LeapYearFolderRepairApproval leapYearRepairApproval, Action<LeapYearFolderRepairNotification> repairNotificationObserver, bool forceBeatorajaBmtProjection,
        Action initializationCommitted)
        => InitializeLibraryAsync(isNormalStartup: false, capability, leapYearRepairApproval, repairNotificationObserver, forceBeatorajaBmtProjection, initializationCommitted);

    /// <summary>設定画面を閉じた後の処理・必須公開の失敗を、通常起動と同じ文面で非同期に1回通知します。表示の失敗は診断へ残します。</summary>
    async Task ISettingsDialogStatePort.PresentInitializationFailureAsync(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        try
        {
            if (!IsRequiredInitializationShutdownRequested)
            {
                UiDialogResult result = await FileDbMutationDialogs.ShowMessageAsync(CreateInitializationFailureMessage(failure));
                UiDialogRoute.ThrowIfNotShown(result, "Settings initialization failure notification");
            }
        }
        catch (Exception presentationFailure) { ReportStartupLibraryInitializationFailurePresentationFailure(failure, presentationFailure); }
        LogInitializationFailure(failure);
    }

    /// <summary>通常起動の構築失敗と、設定画面を閉じた後の初期化失敗が共有する通知の文面です（予期しないエラーの文言に元の例外を続けます）。</summary>
    private static UiMessageRequest CreateInitializationFailureMessage(Exception failure)
        => new(BeMusicSeeker.Properties.Resources.Msg_error_unexpected + Environment.NewLine + failure,
            BeMusicSeeker.Properties.Resources.Error, MessageBoxButton.OK, MessageBoxImage.Hand, MessageBoxResult.OK);

    /// <summary>通知と同じ失敗を、版情報つきの形式でログへ記録します。</summary>
    private static void LogInitializationFailure(Exception failure)
        => NLogWrapper.GetLogger(typeof(MainWindowViewModel)).Error(failure,
            (Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? string.Empty) + " - " + Environment.NewLine + failure, null);

    Task<LeapYearFolderRepairApproval> ISettingsDialogStatePort.PrepareLibraryInitializationAsync()
    {
        if (SettingDialog.BuildDeficiencies().Count > 0) { return Task.FromResult<LeapYearFolderRepairApproval>(null); }
        StartupSettingsSnapshot settings = GetStartupSettingsSnapshot();
        return startupLibraryInitializationWorkflowOwner.PrepareLeapYearFolderRepairAsync(
            settings.OperationModeLR2DB ? settings.LR2SongDBPath : applicationComposition.ApplicationPathSnapshot.StandaloneSongDbPath,
            BmsLibraryInitializationService.GetLr2TableNormalizationRoot(settings.OperationModeLR2DB, settings.LR2RootPath),
            FileDbMutationDialogs, () => IsRequiredInitializationShutdownRequested);
    }

    Task ISettingsDialogStatePort.PresentLeapYearFolderRepairAsync(LeapYearFolderRepairNotification notification)
        => IsRequiredInitializationShutdownRequested ? Task.CompletedTask
            : startupLibraryInitializationWorkflowOwner.PresentLeapYearFolderRepairAsync(notification, FileDbMutationDialogs, () => IsRequiredInitializationShutdownRequested);

    Task<StartupInitializationResult> ISettingsDialogStatePort.ReloadScoresOnlyAsync(LibraryFileMutationCapability capability)
        => ReloadScoresOnlyUnderAdmissionAsync(capability);

    Task<StartupInitializationResult> ISettingsDialogStatePort.ReloadFileDiffAsync(LibraryFileMutationCapability capability, Lr2SearchRootSnapshot searchRoots)
        => ReloadFileDiffUnderAdmissionAsync(capability, searchRoots);

    void ISettingsDialogStatePort.ReevaluatePendingPackagesForSearchRoots(LibraryFileMutationCapability capability, out Action publication)
        => files.ReevaluatePendingPackagesForSearchRoots(capability, out publication);

    Task ISettingsDialogStatePort.PresentLibraryDirectoryWarningAsync(LibraryDirectoryPreflightException failure)
        => PresentLibraryDirectoryWarningAsync(failure, LibraryDirectoryWarningPhase.Late, "Settings reload directory preflight warning");

    Task ISettingsDialogStatePort.CleanUpTemporaryFilesAsync() => PackageCatalog.CleanUpTemporaryFilesAsync();

    event EventHandler ISettingsDialogStatePort.LibraryOperationAvailabilityChanged
    {
        add => libraryOperationAvailabilityChanged += value;
        remove => libraryOperationAvailabilityChanged -= value;
    }

    event Action<Lr2PlayHistorySchemaStatusSnapshot> ISettingsDialogStatePort.Lr2PlayHistorySchemaStatusChanged
    {
        add => lr2PlayHistorySchemaStatusChanged += value;
        remove => lr2PlayHistorySchemaStatusChanged -= value;
    }

    private readonly ApplicationComposition applicationComposition;

    /// <summary>構成が全体で共有する通知・確認の窓口をshellへ渡します。更新案内・更新失敗・表の通知・プレイ履歴の取得失敗の通知がこの窓口へ届きます。プレイリスト系とシェルの操作失敗の通知は <see cref="PlaylistWorkspaceDialogService"/> へ届き、一部の同期経路は移行まで固定の窓口を使います。</summary>
    internal IUiDialogService DialogService => applicationComposition.DialogService;

    /// <summary>元ファイルを読む間は既存のライブラリ変更受付を共有し、指定移動元だけの所持譜面を同じ索引から捕捉します。</summary>
    internal DuplicateAudioPreview CreateAudioInspectionPreview() => new(applicationComposition.OperationAdmission,
        captureMergeInputs: files.CaptureDuplicateAudioMergeInputs);

    /// <summary>仮想整理用の上書き設定と内蔵再生の確定値を捕捉します。設定を変更しません。</summary>
    internal (PlayerSettingsSnapshot Player, bool Smart, bool KeepProtected) CaptureAudioInspectionSettings()
    {
        Settings values = applicationComposition.SettingsEditSession.Values;
        return (applicationComposition.CapturePlayerSettings(), values.EnableSmartComponentOverwrite,
            values.KeepSmartOverwriteProtectedFilesByRenaming);
    }

    /// <summary>構成で選ばれたプレイリスト作業領域の通知・確認の窓口をshellへ渡します。専用の指定がなければ共通の窓口と同じです。プレイリスト系の通知・確認と、シェル全般の操作失敗の通知がこの窓口へ届きます。</summary>
    internal IUiDialogService PlaylistWorkspaceDialogService => applicationComposition.PlaylistWorkspaceDialogService;

    /// <summary>構成で選ばれた設定画面の表示・操作窓口をshellへ渡します。</summary>
    internal IUiDialogService SettingsDialogService => applicationComposition.SettingsDialogService;

    /// <summary>任意の変更結果通知に使う共有dialog窓口を画面へ渡します。</summary>
    internal IUiDialogService FileDbMutationDialogs => applicationComposition.FileDbMutationDialogs;

    private readonly PlayHistoryRuntimeEventReporter playHistoryRuntimeEventReporter;

    private readonly StartupLibraryConstructionOwner startupLibraryConstructionOwner;

    private readonly StartupLibraryInitializationWorkflowOwner startupLibraryInitializationWorkflowOwner;

    private readonly IStartupLibraryInitializationFailurePresenter startupLibraryInitializationFailurePresenter;

    private readonly IUiScheduler uiScheduler;

    private readonly IApplicationLifetimePort applicationLifetime;

    private readonly IMainWindowInitializationStatePort initializationStatePort;

    internal IExternalShellGateway ExternalShellGateway => applicationComposition.ExternalShellGateway;

    private void DispatchUiAction(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal)
    {
        if (action == null)
        {
            return;
        }

        if (uiScheduler.CanExecuteInline)
        {
            action();
            return;
        }

        uiScheduler.Schedule(action, priority);
    }

    private readonly Func<StartupSettingsSnapshot> startupSettingsProvider;

    private readonly Func<CustomFolderOutputSettingsSnapshot> customFolderOutputSettingsProvider;

    private readonly IPlayHistoryDisplaySettingsStore playHistoryDisplaySettingsStore;

    internal IPlayHistoryDisplaySettingsStore PlayHistoryDisplaySettingsStore => playHistoryDisplaySettingsStore;

    private StartupSettingsSnapshot GetStartupSettingsSnapshot()
    {
        return startupSettingsProvider()
            ?? throw new InvalidOperationException("Startup settings provider returned null.");
    }

    private async Task PresentLibraryDirectoryWarningAsync(
        LibraryDirectoryPreflightException failure,
        LibraryDirectoryWarningPhase phase,
        string routeName)
    {
        if (failure == null)
        {
            throw new ArgumentNullException(nameof(failure));
        }

        try
        {
            string message = LibraryDirectoryWarningFormatter.Format(failure, phase);
            UiDialogResult result = await FileDbMutationDialogs.ShowMessageAsync(new UiMessageRequest(
                message,
                BeMusicSeeker.Properties.Resources.Warning,
                MessageBoxButton.OK,
                MessageBoxImage.Exclamation,
                MessageBoxResult.OK));
            UiDialogRoute.ThrowIfNotShown(result, routeName);
        }
        catch (Exception presentationException)
        {
            NLogWrapper.FileLogger?.Warn(
                presentationException,
                routeName + " failed for directory preflight failure: " + failure.Message);
        }
    }

    private StartupProgressVersionSnapshot CaptureStartupProgressVersionSnapshot()
    {
        return new StartupProgressVersionSnapshot
        {
            ScoreHydrationCompletedVersion = files?.ScoreHydrationCompletedVersion ?? 0,
            ScoreHydrationRequestedVersion = files?.ScoreHydrationRequestedVersion ?? 0,
            ChartInfoHydrationCompletedVersion = files?.ChartInfoHydrationCompletedVersion ?? 0,
            PlaylistEntriesHydrationCompletedVersion = tables?.PlaylistEntriesHydrationCompletedVersion ?? 0,
            LibraryDatabaseLoadCompletedVersion = files?.LibraryDatabaseLoadCompletedVersion ?? 0,
            LibraryFileEnumerationCompletedVersion = files?.LibraryFileEnumerationCompletedVersion ?? 0,
            LibraryFileDiffCompletedVersion = files?.LibraryFileDiffCompletedVersion ?? 0
        };
    }

    private void PrepareStartupProgressOperation(
        StartupProgressOperationKind operationKind,
        long operationToken)
    {
        ProgressHub?.ResetStartupBackgroundInitializationPresentation();
        files?.BeginLibraryInitializationProgressOperation(operationToken);
        lock (startupBackgroundTaskProgressSynchronization)
        {
            startupPostInitializationWarmupOwner?.Reset("startup_operation_reset");
            startupBackgroundTaskScheduler.Reset(
                false, operationToken);
            ProgressHub?.BeginBackgroundProgressGeneration(startupBackgroundTaskScheduler.CurrentGeneration);
            lock (startupInitializationCompletionLock)
            {
                startupInitializationCompleteStopwatch = operationKind == StartupProgressOperationKind.Startup
                    ? Stopwatch.StartNew()
                    : null;
                startupInitializationCompleteLogged = false;
                startupPostInitializationCompletionTracking = operationKind is StartupProgressOperationKind.Startup or StartupProgressOperationKind.FullReinitialize;
                startupPostInitializationCompletionLogged = false;
                startupPostInitializationWarmupScheduled = false;
                startupPostInitializationWarmupCompleted = false;
                startupCompletionContinuationToken = 0L;
            }
        }
    }

    private void DispatchStartupProgressPresentation(Action action)
    {
        DispatchUiAction(action);
    }

    private bool IsStartupCompletionTokenCurrent(long expectedOperationToken)
    {
        if (expectedOperationToken == 0L
            || startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(expectedOperationToken))
        {
            return true;
        }
        if (startupProgressWorkflowOwner.GetActiveStartupProgressOperationToken() != 0L)
        {
            return false;
        }
        lock (startupInitializationCompletionLock)
        {
            return startupCompletionContinuationToken == expectedOperationToken;
        }
    }

    private void MarkNonStartupBackgroundSchedulingComplete()
    {
        startupBackgroundTaskScheduler.MarkRequiredInitializationSchedulingComplete();
        startupBackgroundTaskScheduler.MarkPostInitializationSchedulingComplete();
    }

    internal static bool IsCurrentStartupPostInitializationCallback(
        long operationToken,
        long schedulerGeneration,
        Func<long, bool> isOperationTokenCurrent,
        Func<long, bool> isSchedulerGenerationCurrent)
    {
        return isOperationTokenCurrent(operationToken)
            && isSchedulerGenerationCurrent(schedulerGeneration);
    }

    private void TryLogStartupInitializationComplete(long expectedOperationToken = 0L)
    {
        if (expectedOperationToken != 0L
            && !IsStartupCompletionTokenCurrent(expectedOperationToken))
        {
            return;
        }
        StartupProgressOperationKind currentOperationKind = startupProgressWorkflowOwner.CurrentOperationKind;
        bool startupCompletionContinuation = currentOperationKind == StartupProgressOperationKind.None
            && expectedOperationToken != 0L
            && IsStartupCompletionTokenCurrent(expectedOperationToken);
        if (currentOperationKind != StartupProgressOperationKind.Startup
            && !startupCompletionContinuation)
        {
            return;
        }
        bool completionAlreadyLogged;
        lock (startupInitializationCompletionLock)
        {
            completionAlreadyLogged = startupInitializationCompleteLogged;
        }
        if (completionAlreadyLogged)
        {
            return;
        }

        long elapsedMs;
        lock (startupBackgroundTaskProgressSynchronization)
        {
            lock (startupInitializationCompletionLock)
            {
                if (expectedOperationToken != 0L
                    && !IsStartupCompletionTokenCurrent(expectedOperationToken))
                {
                    return;
                }
                if (startupInitializationCompleteLogged || startupInitializationCompleteStopwatch == null)
                {
                    return;
                }
                if (!startupProgressWorkflowOwner.IsStartupInitializationRequiredProgressComplete(expectedOperationToken))
                {
                    return;
                }
                startupInitializationCompleteLogged = true;
                elapsedMs = startupInitializationCompleteStopwatch.ElapsedMilliseconds;
            }
        }
        if (expectedOperationToken != 0L
            && !IsStartupCompletionTokenCurrent(expectedOperationToken))
        {
            return;
        }
        LogUiSuppression("startup_initialization_complete elapsedMs=" + elapsedMs);
        LogUiSuppression(startupBackgroundTaskScheduler.BuildSummaryLog(elapsedMs));
    }

    private void TryLogStartupPostInitializationComplete()
    {
        if (ShellShutdownWorkflow?.IsShutdownRequested == true
            || !startupBackgroundTaskScheduler.IsStarted
            || !startupBackgroundTaskScheduler.IsPostInitializationSchedulingComplete)
        {
            return;
        }
        if (!startupBackgroundTaskScheduler.IsFullyIdle)
        {
            return;
        }
        bool shouldLog;
        lock (startupInitializationCompletionLock)
        {
            shouldLog = startupPostInitializationCompletionTracking
                && startupPostInitializationWarmupScheduled
                && startupPostInitializationWarmupCompleted
                && !startupPostInitializationCompletionLogged;
            if (shouldLog)
            {
                startupPostInitializationCompletionLogged = true;
            }
        }
        if (!shouldLog)
        {
            return;
        }
        // 終了待機用markerは全追跡の終端を維持し、起動親の寿命は起動所属の集計で決めます。
        LogUiSuppression("startup_post_initialization_maintenance_complete");
        if (Net10PerformanceLog.IsEnabled && startupPerformanceInteraction.InteractionId > 0L)
        {
            Net10PerformanceLog.Write(
                startupPerformanceInteraction,
                "post_initialization_maintenance_complete",
                "kind=post_initialization");
        }
    }

    private void CompleteStartupPostInitializationWarmup(
        StartupPostInitializationWarmupCompletion completion)
    {
        long operationToken = completion.Request.OperationToken;
        long schedulerGeneration = completion.Request.SchedulerGeneration;
        if (!IsCurrentStartupPostInitializationCallback(
                operationToken,
                schedulerGeneration,
                IsStartupCompletionTokenCurrent,
                startupBackgroundTaskScheduler.IsCurrentGeneration))
        {
            return;
        }
        lock (startupInitializationCompletionLock)
        {
            if (!IsCurrentStartupPostInitializationCallback(
                    operationToken,
                    schedulerGeneration,
                    IsStartupCompletionTokenCurrent,
                    startupBackgroundTaskScheduler.IsCurrentGeneration))
            {
                return;
            }
            startupPostInitializationWarmupCompleted = true;
        }
        startupBackgroundTaskScheduler.CompleteAdditionalWarmup(operationToken, schedulerGeneration);
        LogMainViewBuild("post_startup_warmup terminal reason=" + completion.Request.Reason
            + " operationToken=" + operationToken
            + " schedulerGeneration=" + schedulerGeneration
            + " kind=" + completion.Kind
            + " failedStage=" + completion.FailedStage);
        TryLogStartupPostInitializationComplete();
    }

    private Lr2ConfigOwner lr2config;

    private PropertyChangedEventListener listenerForBMSLibrary;

    private readonly object lockThis = new();

    private static readonly SemaphoreSlim _semaphore = new(1, 1);

    private readonly ChartFileOperationSynchronizer chartFileOperations;

    private static readonly Logger installPerformanceLogger = NLogWrapper.GetLogger("InstallPerformance.MainWindowViewModel");

    private static readonly bool installPerformanceLoggingEnabled = CommandLineSwitches.IsInfoLoggingEnabled;

    private int suppressUiUpdateDepth;

    private UiRefreshChannel suppressedUiRefreshMask = UiRefreshChannel.None;

    private UiRefreshChannel pendingUiRefreshMask = UiRefreshChannel.None;





    private bool playlistSummaryRefreshQueued;

    private readonly object lockUiSuppression = new();

    private readonly object startupInitializationCompletionLock = new();

    private readonly object startupBackgroundTaskProgressSynchronization = new();

    private readonly StartupBackgroundTaskSchedulerOwner startupBackgroundTaskScheduler;

    private readonly StartupPostInitializationWarmupOwner startupPostInitializationWarmupOwner;

    // 設定ダイアログ構築時のReload後に一度だけ捕捉し、同じプロセスの全体再初期化でも維持します。
    private readonly int startupSortCachePrewarmPriority;

    private Stopwatch startupInitializationCompleteStopwatch;

    private bool startupInitializationCompleteLogged;

    private bool startupPostInitializationCompletionTracking;

    private bool startupPostInitializationCompletionLogged;

    private bool startupPostInitializationWarmupScheduled;

    private bool startupPostInitializationWarmupCompleted;



    private long startupCompletionContinuationToken;

    private Stopwatch startupReadyInstallStopwatch;

    private Stopwatch startupReadyOperableStopwatch;

    private PerformanceInteraction startupPerformanceInteraction;

    private bool startupReadyDataLogged;

    private bool startupReadyUiLogged;

    private bool startupReadyDataReached;

    private bool startupReadyUiReached;

    private bool startupReadyOperableReached;

    private string _WindowTitle = "BeMusicSeeker Unofficial Fork - ";

    private PlayHistoryWorkflowOwner playHistoryWorkflowOwner => PlayHistory;

    private readonly object playHistoryViewRequestLock = new();

    private readonly RegularChartListOwner regularChartListOwner;

    private readonly StartupProgressWorkflowOwner startupProgressWorkflowOwner;

    private MainViewUpdateMode treeViewFilterTypeSelected;
    private object treeViewFilterParameterSelected;
    // 重複・分裂配置のどちらを最後に選んだか。共用の統合候補一覧の行き先で、画面種別と同じ排他区間で更新する。
    private bool displaysSplitPlacementCandidateList;
    // UIへ適用した画面対象と受付参照を対応付け、依存更新で旧対象を後発要求へ付け替えないようにする。
    private RegularChartNavigationRequest appliedNavigation;

    public SettingsDialogViewModel SettingDialog { get; private set; }

    private static void LogUiSuppression(string message)
    {
        if (installPerformanceLoggingEnabled)
        {
            installPerformanceLogger.Info(message);
        }
    }

    private static void LogUiSuppressionWarning(string message)
    {
        if (installPerformanceLoggingEnabled)
        {
            installPerformanceLogger.Warn(message);
        }
    }

    private static void LogInitStage(string stage, string scope)
    {
        if (installPerformanceLoggingEnabled)
        {
            installPerformanceLogger.Info("init_stage " + stage + " scope=" + scope);
        }
    }

    private static void LogMainViewBuild(string message)
    {
        if (installPerformanceLoggingEnabled && Net10PerformanceLog.IsEnabled)
        {
            string normalized = message ?? string.Empty;
            int separator = normalized.IndexOf(' ');
            string stage = separator > 0 ? normalized[..separator] : "main_view_diagnostic";
            string fields = separator > 0 ? normalized[(separator + 1)..] : normalized;
            var interaction = PerformanceInteraction.Start("main_view");
            Net10PerformanceLog.Write(interaction, stage, fields);
        }
    }

    private static void LogMainViewBuildWarning(string message)
    {
        if (installPerformanceLoggingEnabled)
        {
            installPerformanceLogger.Warn(message);
        }
    }

    private static void ReportPlayHistoryRuntimeEvent(PlayHistoryRuntimeEvent runtimeEvent)
    {
        if (runtimeEvent.Exception != null)
        {
            NLogWrapper.FileLogger?.Warn(runtimeEvent.Exception, runtimeEvent.Message);
        }
        else if (runtimeEvent.IsWarning)
        {
            LogMainViewBuildWarning(runtimeEvent.Message);
        }
        else
        {
            LogMainViewBuild(runtimeEvent.Message);
        }
    }

    /// <summary>
    /// プレイリスト source build の診断ログを出力します。
    /// </summary>
    /// <param name="message">出力するログ本文。</param>

    /// <summary>
    /// プレイリスト source からの view 適用ログを出力します。
    /// </summary>
    /// <param name="message">出力するログ本文。</param>
    private static void LogPlaylistViewApply(string message)
    {
        LogMainViewBuild("playlist_view_apply " + message);
    }

    /// <summary>
    /// playlist source/view の所有権と世代遷移を診断ログへ出力します。
    /// </summary>
    /// <param name="message">出力するログ本文。</param>
    private static void LogPlaylistRetention(string message)
    {
        LogMainViewBuild(message);
    }

    private static void LogPlaylistSummaryBulkWarning(string message)
    {
        NLogWrapper.FileLogger?.Warn(message);
    }

    private static void LogExternalPlaylistImportWarning(Exception exception, string message)
    {
        NLogWrapper.FileLogger?.Warn(exception, message);
    }

    private static void LogExternalPlaylistImportInfo(string message)
    {
        NLogWrapper.FileLogger?.Info(message);
    }

    private static void LogBeatorajaTableUrlImportWarning(Exception exception, string message)
    {
        NLogWrapper.FileLogger?.Warn(exception, message);
    }

    private static void LogBeatorajaTableUrlImportInfo(string message)
    {
        NLogWrapper.FileLogger?.Info(message);
    }

    /// <summary>
    /// playlist build request / worker の制御ログを出力します。
    /// </summary>
    /// <param name="message">出力するログ本文。</param>
    private static void LogPlaylistWorker(string message)
    {
        LogMainViewBuild(message);
    }

    /// <summary>
    /// playlist reload operation と cleanup の診断ログを出力します。
    /// </summary>
    private static void LogPlaylistReload(string message)
    {
        LogMainViewBuild(message);
    }

    /// <summary>
    /// playlist request の keyword filter を同値判定向けに正規化します。
    /// </summary>
    internal static string NormalizePlaylistKeywordFilter(string keywordFilter)
    {
        return PlaylistRequestFactory.NormalizeKeywordFilter(keywordFilter);
    }

    /// <summary>
    /// request identity に source rebuild 前の quiet window を適用するかを返します。
    /// </summary>
    private static bool ShouldUsePlaylistBuildCoalescingWindow(MainViewUpdateMode mode, MainViewUpdateMode requestedMode)
    {
        return IsPlaylistViewMode(mode) || requestedMode == MainViewUpdateMode.TreeViewFilterNotChanged;
    }

    /// <summary>
    /// playlist 系表示モードかどうかを判定します。
    /// </summary>
    /// <param name="mode">判定対象モード。</param>
    /// <returns>playlist 系であれば <see langword="true"/>。</returns>
    private static bool IsPlaylistViewMode(MainViewUpdateMode mode)
    {
        return mode == MainViewUpdateMode.PlaylistFilterSelected || mode == MainViewUpdateMode.PlaylistNotOwnedFilterSelected;
    }

    /// <summary>
    /// 現在の更新要求がプレイリスト詳細ビューの再描画経路を使うべきかを判定します。
    /// </summary>
    /// <param name="mode">今回の更新モード。</param>
    /// <param name="currentTreeMode">現在選択中の tree モード。</param>
    /// <returns>プレイリスト詳細ビューの再描画経路を使う場合は <see langword="true"/>。</returns>
    private static bool IsPlaylistTreeActive(MainViewUpdateMode mode, MainViewUpdateMode currentTreeMode)
    {
        return ChartListRefreshCoordinator.IsPlaylistTreeActive(mode, currentTreeMode);
    }

    /// <summary>
    /// playlist 詳細表示の activation state を更新します。
    /// </summary>
    /// <param name="playlistDetailActive">playlist 詳細表示中かどうか。</param>
    private void UpdatePlaylistDetailActivation(bool playlistDetailActive)
    {
        if (!playlistDetailActive)
        {
            return;
        }
        if (!PlaylistWorkspace.IsPlaylistDetailViewActive)
        {
            PlaylistWorkspace.InitializePlaylistDetailSort(regularChartListOwner.CaptureSortParameters());
        }
        PlaylistWorkspace.InitializePlaylistDetailFilter(ChartFilters.CaptureSnapshot());
    }

    /// <summary>
    /// 現在の playlist open readiness snapshot を返します。
    /// </summary>
    private PlaylistOpenReadinessSnapshot CapturePlaylistOpenReadinessSnapshot()
    {
        bool playlistRefRunning = !PlaylistWorkspace.PlaylistReferenceApplyWorkflow.IsIdle;
        int playlistRefLastCompletedVersion = PlaylistWorkspace.PlaylistReferenceApplyWorkflow.LastCompletedVersion;
        BMSLibrary.ScoreRuntimeState scoreState = default;
        if (files != null)
        {
            scoreState = files.GetScoreRuntimeStateForDiagnostics();
        }
        PlaylistLibraryIndexReadinessSnapshot libraryIndexSnapshot = PlaylistWorkspace.CapturePlaylistLibraryIndexReadinessSnapshot();
        return new PlaylistOpenReadinessSnapshot
        {
            StartupReadyDataReached = startupReadyDataReached,
            StartupReadyUiReached = startupReadyUiReached,
            StartupReadyOperableReached = startupReadyOperableReached,
            PlaylistRefDeferredRunning = playlistRefRunning,
            PlaylistRefDeferredLastCompletedVersion = playlistRefLastCompletedVersion,
            PlaylistLibraryIndexState = libraryIndexSnapshot.State,
            PlaylistLibraryIndexBuildMs = libraryIndexSnapshot.BuildElapsedMs,
            ScoreSnapshotReady = scoreState.SnapshotReady,
            ScoreSnapshotVersion = scoreState.SnapshotVersion,
            ScoreHydrationRunning = scoreState.HydrationRunning,
            ScoreHydrationCompletedVersion = scoreState.HydrationCompletedVersion,
            RankingRefreshRunning = scoreState.RankingRefreshRunning,
            RankingRefreshCompletedVersion = scoreState.RankingRefreshCompletedVersion
        };
    }

    private async Task WaitForPlaylistReloadCleanupDispatcherIdleAsync()
    {
        if (!uiScheduler.IsAvailable)
        {
            return;
        }
        await uiScheduler.InvokeAsync(delegate
        {
        }, UiSchedulePriority.ContextIdle).ConfigureAwait(false);
        await uiScheduler.InvokeAsync(delegate
        {
        }, UiSchedulePriority.ApplicationIdle).ConfigureAwait(false);
    }

    private static void CollectPlaylistReloadCleanupGarbage()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private ChartListSortParameters CaptureActiveMainViewSortParameters()
    {
        return IsPlaylistDetailWorkflowActive
            ? PlaylistWorkspace.CapturePlaylistDetailSortParameters()
            : regularChartListOwner.CaptureSortParameters();
    }

    private bool IsPlaylistDetailWorkflowActive =>
        PlaylistWorkspace.IsPlaylistDetailViewActive && !PlaylistWorkspace.IsPlaylistSummaryMode;

    private static bool IsSameReferenceSequence<T>(List<T> left, List<T> right) where T : class
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }
        if (left == null || right == null || left.Count != right.Count)
        {
            return false;
        }
        for (int i = 0; i < left.Count; i++)
        {
            if (!ReferenceEquals(left[i], right[i]))
            {
                return false;
            }
        }
        return true;
    }

    private void BeginUiUpdateSuppression(UiRefreshChannel mask)
    {
        if (mask == UiRefreshChannel.None)
        {
            return;
        }
        int suppressDepth;
        UiRefreshChannel suppressedMask;
        lock (lockUiSuppression)
        {
            if (suppressUiUpdateDepth == 0)
            {
                pendingUiRefreshMask = UiRefreshChannel.None;
            }
            suppressUiUpdateDepth++;
            suppressedUiRefreshMask |= mask;
            suppressDepth = suppressUiUpdateDepth;
            suppressedMask = suppressedUiRefreshMask;
        }
        LogUiSuppression("ui_suppress begin depth=" + suppressDepth + " mask=" + mask + " suppressed=" + suppressedMask);
    }


    private bool TrySuppress(UiRefreshChannel channel)
    {
        if (channel == UiRefreshChannel.None)
        {
            return false;
        }
        bool suppressed = false;
        bool pendingChanged = false;
        int suppressDepth = 0;
        UiRefreshChannel pendingMask = UiRefreshChannel.None;
        lock (lockUiSuppression)
        {
            if (suppressUiUpdateDepth > 0 && (suppressedUiRefreshMask & channel) != 0)
            {
                suppressed = true;
                UiRefreshChannel uiRefreshChannel = pendingUiRefreshMask;
                pendingUiRefreshMask |= channel;
                pendingChanged = uiRefreshChannel != pendingUiRefreshMask;
                suppressDepth = suppressUiUpdateDepth;
                pendingMask = pendingUiRefreshMask;
            }
        }
        if (pendingChanged)
        {
            LogUiSuppression("ui_suppress pending depth=" + suppressDepth + " channel=" + channel + " pending=" + pendingMask);
        }
        return suppressed;
    }

    /// <summary>サマリー要求を一回のUI予約へまとめます。再初期化で表を抑制する間だけ延期し、別一覧の抑制には従属しません。</summary>
    private void SchedulePlaylistSummaryRefresh()
    {
        if (IsRequiredInitializationShutdownRequested || !PlaylistWorkspace.HasDeferredPlaylistSummaryRefresh())
        {
            return;
        }
        lock (lockUiSuppression)
        {
            if (IsPlaylistSummaryRefreshDeferredUnsafe())
            {
                pendingUiRefreshMask |= UiRefreshChannel.PlaylistTree;
                return;
            }
            if (playlistSummaryRefreshQueued) { return; }
            playlistSummaryRefreshQueued = true;
        }

        int callbackStarted = 0;
        void ReleaseUnstartedReservation()
        {
            if (Interlocked.CompareExchange(ref callbackStarted, 1, 0) == 0)
            {
                lock (lockUiSuppression) { playlistSummaryRefreshQueued = false; }
            }
        }

        IUiScheduledOperation operation;
        try
        {
            // UIからの要求もenqueueし、同じDispatcher turnのData/Presentation要求をworkspaceの既存状態へ集めます。
            operation = uiScheduler.Schedule(() =>
            {
                Interlocked.Exchange(ref callbackStarted, 1);
                try
                {
                    DrainQueuedPlaylistSummaryRefresh();
                }
                catch (Exception exception)
                {
                    NLogWrapper.FileLogger?.Error(exception, "playlist_summary_refresh_failed");
                }
            }, UiSchedulePriority.Background);
            if (operation == null || !operation.IsAccepted)
            {
                ReleaseUnstartedReservation();
                if (!IsRequiredInitializationShutdownRequested)
                {
                    throw new InvalidOperationException("The UI scheduler rejected the playlist-summary refresh.");
                }
                return;
            }
        }
        catch
        {
            ReleaseUnstartedReservation();
            throw;
        }
        operation.Completion.ObserveFault("playlist_summary_refresh_dispatch");
        _ = operation.Completion.ContinueWith(
            _ => ReleaseUnstartedReservation(),
            CancellationToken.None,
            TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>予約済み要求をロック外で取り出し、処理中に届いた追加要求だけ次のUI予約へ渡します。</summary>
    private void DrainQueuedPlaylistSummaryRefresh()
    {
        try
        {
            bool deferred;
            lock (lockUiSuppression)
            {
                deferred = IsPlaylistSummaryRefreshDeferredUnsafe();
                if (deferred) { pendingUiRefreshMask |= UiRefreshChannel.PlaylistTree; }
            }
            if (!deferred && !IsRequiredInitializationShutdownRequested)
            {
                PlaylistWorkspace.DrainDeferredPlaylistSummaryRefresh(
                    dataRefreshRequired: false,
                    rebuildAsync: true);
            }
        }
        finally
        {
            lock (lockUiSuppression) { playlistSummaryRefreshQueued = false; }
        }
        SchedulePlaylistSummaryRefresh();
    }

    // 呼出元はlockUiSuppressionを保持します。起動・表の再初期化による抑制だけを判定します。
    private bool IsPlaylistSummaryRefreshDeferredUnsafe()
        => suppressUiUpdateDepth > 0 && (suppressedUiRefreshMask & UiRefreshChannel.PlaylistTree) != 0;

    private bool IsPlaylistTreePresentationDeferred() => TrySuppress(UiRefreshChannel.PlaylistTree);

    private void PlaylistWorkspacePlaylistPresentationRefreshRequested(
        object sender,
        PlaylistPresentationRefreshRequestedEventArgs request)
    {
        if (sender is not PlaylistWorkspaceViewModel workspace)
        {
            throw new InvalidOperationException(
                "Playlist presentation refresh request sender is not the composed workspace.");
        }
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        switch (request.Kind)
        {
            case PlaylistPresentationRefreshKind.SummaryData:
                SchedulePlaylistSummaryRefresh();
                return;
            case PlaylistPresentationRefreshKind.SummaryPresentation:
                workspace.RequestDeferredPlaylistSummaryPresentationRefresh();
                SchedulePlaylistSummaryRefresh();
                return;
            case PlaylistPresentationRefreshKind.Tree:
                workspace.ApplyPlaylistTreePresentationRefresh(
                    request.Reason,
                    IsPlaylistTreePresentationDeferred());
                return;
            case PlaylistPresentationRefreshKind.HydrationCompleted:
                if (!workspace.TryBeginPlaylistHydrationNotification(
                    request.HydrationSourceStore,
                    request.HydrationSourceTables,
                    request.HydrationNotificationGeneration,
                    request.HydrationCompletionReceipt))
                {
                    return;
                }
                if (!workspace.PublishPlaylistEntriesHydrationCompleted(
                    request.HydrationVersion,
                    request.HydrationSourceStore,
                    request.HydrationSourceTables,
                    request.HydrationNotificationGeneration,
                    request.HydrationCompletionReceipt))
                {
                    return;
                }
                bool hydrationPresentationApplied = workspace.ExecuteCurrentPlaylistHydrationNotification(
                    request.HydrationSourceStore,
                    request.HydrationSourceTables,
                    request.HydrationNotificationGeneration,
                    request.HydrationCompletionReceipt,
                    () =>
                    {
                        bool hydrationDeferred = IsPlaylistTreePresentationDeferred();
                        workspace.ApplyPlaylistEntriesHydrationCompleted(
                            request.HydrationVersion,
                            hydrationDeferred,
                            request.HydrationSourceStore,
                            request.HydrationSourceTables,
                            request.HydrationNotificationGeneration,
                            request.HydrationCompletionReceipt);
                    });
                if (!hydrationPresentationApplied)
                {
                    return;
                }
                return;
            default:
                throw new InvalidOperationException(
                    "Unknown playlist presentation refresh request kind: " + request.Kind);
        }
    }

    private void EndUiUpdateSuppression(bool scheduleFlush = true)
    {
        long operationToken = startupProgressWorkflowOwner.GetActiveStartupProgressOperationToken();
        UiRefreshChannel uiRefreshChannel = UiRefreshChannel.None;
        bool playlistSummaryRefreshPending;
        int suppressDepth = 0;
        lock (lockUiSuppression)
        {
            if (suppressUiUpdateDepth <= 0)
            {
                suppressUiUpdateDepth = 0;
                suppressedUiRefreshMask = UiRefreshChannel.None;
                pendingUiRefreshMask = UiRefreshChannel.None;
                return;
            }
            suppressUiUpdateDepth--;
            suppressDepth = suppressUiUpdateDepth;
            if (suppressUiUpdateDepth == 0)
            {
                uiRefreshChannel = pendingUiRefreshMask;
                pendingUiRefreshMask = UiRefreshChannel.None;
                suppressedUiRefreshMask = UiRefreshChannel.None;
            }
        }
        playlistSummaryRefreshPending = suppressDepth == 0
            && PlaylistWorkspace.HasDeferredPlaylistSummaryRefresh();
        LogUiSuppression("ui_suppress end depth=" + suppressDepth + " flush=" + uiRefreshChannel
            + " playlistSummaryRefreshPending=" + playlistSummaryRefreshPending);
        // 必須初期化は抑止のcleanupだけをここで終え、親受付解放後の実InvokeAsyncで画面へ反映する。
        if (!scheduleFlush) { return; }
        if (uiRefreshChannel == UiRefreshChannel.None && !playlistSummaryRefreshPending)
        {
            startupReadyInstallStopwatch = null;
            startupReadyOperableStopwatch = null;
            startupReadyDataLogged = false;
            startupReadyUiLogged = false;
        }
        if (uiRefreshChannel == UiRefreshChannel.None && !playlistSummaryRefreshPending)
        {
            return;
        }
        Action flush = delegate
        {
            if (!startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(operationToken))
            {
                LogUiSuppression("ui_suppress flush_skipped_stale token=" + operationToken + " mask=" + uiRefreshChannel
                    + " playlistSummaryRefreshPending=" + playlistSummaryRefreshPending);
                return;
            }
            if (uiRefreshChannel != UiRefreshChannel.None)
            {
                FlushPendingUiRefresh(uiRefreshChannel, operationToken);
            }
            else if (playlistSummaryRefreshPending)
            {
                SchedulePlaylistSummaryRefresh();
            }
        };
        if (!uiScheduler.IsAvailable && uiScheduler.CanExecuteInline)
        {
            flush();
        }
        else
        {
            uiScheduler.Schedule(flush);
        }
    }

    private void TryLogStartupReadyData(long operationToken)
    {
        if (startupReadyInstallStopwatch == null || startupReadyDataLogged)
        {
            return;
        }
        if (!startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(operationToken))
        {
            return;
        }
        LogUiSuppression("startup_ready_data elapsedMs=" + startupReadyInstallStopwatch.ElapsedMilliseconds);
        if (Net10PerformanceLog.IsEnabled && startupPerformanceInteraction.InteractionId > 0L)
        {
            Net10PerformanceLog.Write(
                startupPerformanceInteraction,
                "snapshot_query_projection",
                "checkpoint=data_ready elapsedMs=" + startupReadyInstallStopwatch.ElapsedMilliseconds);
        }
        startupReadyDataLogged = true;
    }

    private void TryLogStartupReadyUi(UiRefreshChannel mask)
    {
        TryLogStartupReadyUi(mask, startupProgressWorkflowOwner.GetActiveStartupProgressOperationToken());
    }

    private void TryLogStartupReadyUi(UiRefreshChannel mask, long operationToken)
    {
        if (!IsStartupReadyUiMaskSatisfied(mask))
        {
            return;
        }
        if (startupReadyInstallStopwatch == null || startupReadyUiLogged)
        {
            return;
        }
        if (!startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(operationToken))
        {
            return;
        }
        bool flag = (mask & UiRefreshChannel.PlaylistTree) != 0;
        LogUiSuppression("startup_ready_ui elapsedMs=" + startupReadyInstallStopwatch.ElapsedMilliseconds + " playlistRefreshed=" + flag.ToString().ToLowerInvariant());
        if (Net10PerformanceLog.IsEnabled && startupPerformanceInteraction.InteractionId > 0L)
        {
            Net10PerformanceLog.Write(
                startupPerformanceInteraction,
                "ui_applied",
                "checkpoint=ready_ui elapsedMs=" + startupReadyInstallStopwatch.ElapsedMilliseconds
                + " playlistRefreshed=" + flag.ToString().ToLowerInvariant());
        }
        startupReadyUiLogged = true;
    }

    private static bool IsStartupReadyUiMaskSatisfied(UiRefreshChannel mask)
    {
        return (mask & UiRefreshChannel.InstallTree) != 0;
    }

    private void TryLogStartupReadyInstall(UiRefreshChannel mask)
    {
        TryLogStartupReadyInstall(mask, startupProgressWorkflowOwner.GetActiveStartupProgressOperationToken());
    }

    private void TryLogStartupReadyInstall(UiRefreshChannel mask, long operationToken)
    {
        if (!IsStartupReadyInstallMaskSatisfied(mask))
        {
            return;
        }
        if (startupReadyInstallStopwatch == null)
        {
            return;
        }
        if (!startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(operationToken))
        {
            return;
        }
        LogUiSuppression("startup_ready_install elapsedMs=" + startupReadyInstallStopwatch.ElapsedMilliseconds);
        startupReadyInstallStopwatch = null;
        startupReadyDataLogged = false;
        startupReadyUiLogged = false;
    }

    private static bool IsStartupReadyInstallMaskSatisfied(UiRefreshChannel mask)
    {
        return (mask & UiRefreshChannel.InstallTree) != 0;
    }

    private void TryLogStartupReadyOperable(long operationToken)
    {
        if (startupReadyOperableStopwatch == null || !initializationCompleted)
        {
            return;
        }
        if (!startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(operationToken))
        {
            return;
        }
        LogUiSuppression("startup_ready_operable elapsedMs=" + startupReadyOperableStopwatch.ElapsedMilliseconds);
        if (Net10PerformanceLog.IsEnabled && startupPerformanceInteraction.InteractionId > 0L)
        {
            Net10PerformanceLog.Write(
                startupPerformanceInteraction,
                "first_useful_visible",
                "checkpoint=startup_ready_operable elapsedMs=" + startupReadyOperableStopwatch.ElapsedMilliseconds);
        }
        startupReadyOperableStopwatch = null;
    }

    private Task RefreshLibraryMainViewForCurrentFilter()
    {
        RegularChartNavigationRequest navigation = appliedNavigation;
        return regularChartListOwner.RefreshCurrentViewAsync(navigation, () =>
            RefreshChartRowsViewCaptured(MainViewUpdateMode.TreeViewFilterNotChanged, navigation: navigation));
    }

    private void RefreshLibraryMainViewForDataDependency(MainViewDataDependency dependency, string reason)
    {
        ChartListFilterSnapshot filters = ChartFilters.CaptureSnapshot();
        ChartListSortParameters sortParameters = CaptureActiveMainViewSortParameters();
        MainViewRefreshDecision decision = MainViewRefreshDecisionService.Build(
            treeViewFilterTypeSelected,
            regularChartListOwner.HasTreeFilter,
            filters.KeywordFilter,
            filters.ModeFilter,
            sortParameters?.ColumnsName,
            PlaylistWorkspace.IsPlaylistDetailViewActive,
            dependency,
            reason);
        LogMainViewBuild("main_view_refresh_decision reason=" + decision.Reason
            + " dependency=" + decision.Dependency
            + " sortDependency=" + decision.SortDependency
            + " action=" + decision.Action
            + " detail=" + decision.Detail
            + " mode=" + treeViewFilterTypeSelected
            + " sortColumn=" + (sortParameters?.ColumnsName ?? "(default_title)")
            + " keywordEmpty=" + string.IsNullOrWhiteSpace(filters.KeywordFilter).ToString().ToLowerInvariant()
            + " modeFilter=" + filters.ModeFilter
            + " folderFilterApplied=" + regularChartListOwner.HasTreeFilter.ToString().ToLowerInvariant()
            + " isPlaylistDetailView=" + PlaylistWorkspace.IsPlaylistDetailViewActive.ToString().ToLowerInvariant());
        if (!decision.ShouldRefresh)
        {
            if (decision.ShouldRefreshDisplay)
            {
                if (!TryRefreshMainViewDisplayForDataDependency(dependency))
                {
                    if (TrySuppress(UiRefreshChannel.LibraryMainView))
                    {
                        return;
                    }
                    RefreshLibraryMainViewForCurrentFilter();
                }
            }
            return;
        }
        if (TrySuppress(UiRefreshChannel.LibraryMainView))
        {
            return;
        }
        RefreshLibraryMainViewForCurrentFilter();
    }

    private bool TryRefreshMainViewDisplayForDataDependency(MainViewDataDependency dependency)
    {
        if (dependency == MainViewDataDependency.Warning
            || dependency == MainViewDataDependency.Maintenance)
        {
            if (TrySuppress(UiRefreshChannel.LibraryMainView))
            {
                return true;
            }
        }
        if (MainChartList.Rows is not ChartListVirtualView virtualView)
        {
            return false;
        }
        if (dependency == MainViewDataDependency.Warning
            || dependency == MainViewDataDependency.Maintenance)
        {
            regularChartListOwner.PrepareResourceHealthIndexForView(
                files,
                treeViewFilterTypeSelected,
                dependency == MainViewDataDependency.Maintenance
                    ? "normal_library_maintenance_display"
                    : "normal_library_warning_display");
        }
        virtualView.ForEachRealizedRow(row => row.RefreshDisplayForDataDependency(dependency));
        MainChartList.RequestDisplayRefresh();
        return true;
    }

    private void LibraryFolderTreeCacheRefreshRequested(
        object sender,
        LibraryFolderTreeRefreshRequestedEventArgs e)
    {
        if (TrySuppress(UiRefreshChannel.LibraryFolderTree))
        {
            return;
        }
        long activeOperationToken = startupProgressWorkflowOwner.GetActiveStartupProgressOperationToken();
        bool startupOperationActive = startupProgressWorkflowOwner.IsOperationActive
            && startupProgressWorkflowOwner.CurrentOperationKind == StartupProgressOperationKind.Startup;
        PerformanceInteraction interaction = e.Interaction.InteractionId > 0L
            ? e.Interaction
            : startupOperationActive
                ? startupPerformanceInteraction
                : default;
        LibraryFolderTree.ScheduleDeferredRefresh(
            activeOperationToken,
            interaction);
    }

    private void LibraryFolderTreeDeferredRefreshCompleted(
        object sender,
        LibraryFolderTreeRefreshCompletedEventArgs e)
    {
        LogUiSuppression("library_folder_tree_ready operationToken=" + e.OperationToken);
    }

    private void InstallTreePresentationChanged(
        object sender,
        InstallTreePresentationChangedEventArgs e)
    {
        InstallTreePresentationSection sections = e?.Sections ?? InstallTreePresentationSection.None;
        if ((sections & InstallTreePresentationSection.Installed) != 0
            && treeViewFilterTypeSelected == MainViewUpdateMode.NewlyInstalledFolderSelected
            && !TrySuppress(UiRefreshChannel.LibraryMainView))
        {
            RefreshChartRowsView(MainViewUpdateMode.TreeViewFilterNotChanged);
        }
        if ((sections & InstallTreePresentationSection.Pending) != 0
            && treeViewFilterTypeSelected == MainViewUpdateMode.PendingInstallFolderSelected
            && !TrySuppress(UiRefreshChannel.LibraryMainView))
        {
            RefreshChartRowsView(MainViewUpdateMode.TreeViewFilterNotChanged);
        }
        if (TrySuppress(UiRefreshChannel.InstallTree))
        {
            return;
        }
        InstallTree.ApplyPresentation(sections);
    }

    private void MaintenanceTreeDuplicatePresentationChanged(
        object sender,
        MaintenanceTreeDuplicatePresentationChangedEventArgs e)
    {
        RefreshDuplicatePresentationAfterGroupsChanged(e?.Reason);
    }

    /// <summary>
    /// 分裂配置の結果の変更・失効を、ツリー（重複と同じ更新抑制のチャネル）と、分裂配置の一覧を表示中なら一覧へ反映します。
    /// 一覧は構築時点の現在値を読むため、失効では空になり、自動で探索し直しません。
    /// </summary>
    private void MaintenanceTreeSplitPlacementPresentationChanged(
        object sender,
        MaintenanceTreeDuplicatePresentationChangedEventArgs e)
    {
        if (!TrySuppress(UiRefreshChannel.DuplicateTree))
        {
            MaintenanceTree.ApplySplitPlacementPresentation();
        }
        if (treeViewFilterTypeSelected == MainViewUpdateMode.SplitPlacementFilterSelected
            && !TrySuppress(UiRefreshChannel.LibraryMainView))
        {
            RefreshLibraryMainViewForCurrentFilter().ObserveFault("splitPlacementPresentation");
        }
    }

    /// <summary>
    /// 重複音源の結果の変更・失効を、ツリー（重複と同じ更新抑制のチャネル）と、整理候補一覧を表示中なら一覧へ反映します。
    /// 一覧は構築時点の現在値を読むため、失効では空になり、自動で探索し直しません。
    /// </summary>
    private void MaintenanceTreeAudioDuplicatePresentationChanged(
        object sender,
        MaintenanceTreeDuplicatePresentationChangedEventArgs e)
    {
        if (!TrySuppress(UiRefreshChannel.DuplicateTree))
        {
            MaintenanceTree.ApplyAudioDuplicatePresentation();
        }
        if (treeViewFilterTypeSelected == MainViewUpdateMode.AudioDuplicateFilterSelected
            && !TrySuppress(UiRefreshChannel.LibraryMainView))
        {
            RefreshLibraryMainViewForCurrentFilter().ObserveFault("audioDuplicatePresentation");
        }
    }

    private void FlushPendingUiRefresh(UiRefreshChannel mask)
    {
        FlushPendingUiRefresh(mask, startupProgressWorkflowOwner.GetActiveStartupProgressOperationToken());
    }

    private void FlushPendingUiRefresh(UiRefreshChannel mask, long operationToken)
    {
        FlushPendingUiRefresh(mask, operationToken, logReadiness: true);
    }

    private void FlushPendingUiRefresh(UiRefreshChannel mask, long operationToken, bool logReadiness)
        => FlushRequiredUiRefreshAsync(mask, operationToken, logReadiness).ObserveFault("Library presentation refresh");

    /// <summary>今回の確定通知を既存drainで配送してから、ライブラリ、保留、表一覧と選択中詳細の必須表示を待ちます。独立readerやwarmupのidleを追加しません。</summary>
    private async Task FlushRequiredUiRefreshAsync(UiRefreshChannel mask, long operationToken, bool logReadiness)
    {
        LogUiSuppression("ui_suppress flush mask=" + mask);
        UiRefreshChannel requestedMask = mask;
        var stopwatchTotal = Stopwatch.StartNew();
        long num = 0L;
        long num2 = 0L;
        long num3 = 0L;
        long num4 = 0L;
        long num5 = 0L;
        bool flag = false;
        if ((mask & UiRefreshChannel.InstallTree) != 0)
        {
            var stopwatch = Stopwatch.StartNew();
            InstallTree.ApplyPresentation(
                InstallTreePresentationSection.Installed | InstallTreePresentationSection.Pending);
            stopwatch.Stop();
            num = stopwatch.ElapsedMilliseconds;
        }
        if ((mask & UiRefreshChannel.PlaylistTree) != 0)
        {
            var stopwatch2 = Stopwatch.StartNew();
            PlayHistory.RefreshDisplayTargetCatalog();
            PlaylistWorkspace.RefreshPlaylistTreePresentation();
            UpdateChartKeywordSearchContext();
            stopwatch2.Stop();
            num2 = stopwatch2.ElapsedMilliseconds;
        }
        if ((mask & UiRefreshChannel.LibraryFolderTree) != 0)
        {
            flag = true;
        }
        if ((mask & UiRefreshChannel.DuplicateTree) != 0)
        {
            var stopwatch4 = Stopwatch.StartNew();
            MaintenanceTree.ApplyDuplicateGroupsPresentation();
            MaintenanceTree.ApplySplitPlacementPresentation();
            MaintenanceTree.ApplyAudioDuplicatePresentation();
            stopwatch4.Stop();
            num4 = stopwatch4.ElapsedMilliseconds;
        }
        if ((mask & UiRefreshChannel.LibraryMainView) != 0)
        {
            var stopwatch5 = Stopwatch.StartNew();
            // 同じ操作から遅れて届くreset通知が、この必須表示の候補を失効させる前に配送を終える。
            if (files != null) { await regularChartListOwner.DeliverPendingLibraryChangesAsync(files, CancellationToken.None); }
            await RefreshLibraryMainViewForCurrentFilter();
            stopwatch5.Stop();
            num5 = stopwatch5.ElapsedMilliseconds;
        }
        if (num > 1000)
        {
            LogUiSuppressionWarning("ui_stall_install_tree elapsedMs=" + num + " mask=" + mask);
        }
        if (num2 > 1000)
        {
            LogUiSuppressionWarning("ui_stall_playlist_tree elapsedMs=" + num2 + " mask=" + mask);
        }
        if (num5 > 1000)
        {
            LogUiSuppressionWarning("ui_stall_main_view elapsedMs=" + num5 + " filter=" + treeViewFilterTypeSelected + " mask=" + mask);
        }
        stopwatchTotal.Stop();
        LogUiSuppression("ui_suppress flush_install_tree_ms=" + num + " flush_playlist_tree_ms=" + num2 + " flush_library_folder_tree_ms=" + num3 + " flush_duplicate_tree_ms=" + num4 + " flush_library_main_view_ms=" + num5 + " flush_total_ms=" + stopwatchTotal.ElapsedMilliseconds + " deferred_library_folder_tree=" + flag + " requested_mask=" + requestedMask + " flushed_mask=" + mask);
        bool playlistSummaryDataRefreshRequired = (mask & UiRefreshChannel.PlaylistTree) != 0;
        PlaylistWorkspace.DrainDeferredPlaylistSummaryRefresh(
            playlistSummaryDataRefreshRequired,
            rebuildAsync: true);
        if (logReadiness)
        {
            TryLogStartupReadyUi(mask, operationToken);
            TryLogStartupReadyInstall(mask, operationToken);
        }
        if (flag)
        {
            LibraryFolderTree.ScheduleDeferredRefresh(
                operationToken,
                startupProgressWorkflowOwner.IsOperationActive
                    && startupProgressWorkflowOwner.CurrentOperationKind == StartupProgressOperationKind.Startup
                    ? startupPerformanceInteraction
                    : default);
        }
        if (logReadiness)
        {
            TryLogStartupReadyOperable(operationToken);
        }
    }

    private void PackageCatalogMutationPhasePublished(
        object sender,
        PackageCatalogMutationPhaseEventArgs e)
    {
        switch (e.Phase)
        {
            case PackageCatalogMutationPhase.RefreshSuppressionStarted:
                BeginUiUpdateSuppression(UiRefreshChannel.LibraryMainView | UiRefreshChannel.InstallTree);
                break;
            case PackageCatalogMutationPhase.RefreshSuppressionEnded:
                EndUiUpdateSuppression();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(e.Phase), e.Phase, "Unsupported package catalog mutation phase.");
        }
    }

    private void DuplicateMaintenanceWorkflowChanged(
        object sender,
        DuplicateMaintenanceWorkflowChangedEventArgs e)
    {
        switch (e)
        {
            case DuplicateMaintenanceRefreshSuppressionChangedEventArgs suppressionChanged:
                if (suppressionChanged.IsSuppressed)
                {
                    BeginUiUpdateSuppression(
                        UiRefreshChannel.LibraryMainView
                        | UiRefreshChannel.LibraryFolderTree
                        | UiRefreshChannel.InstallTree
                        | UiRefreshChannel.DuplicateTree);
                }
                else
                {
                    EndUiUpdateSuppression();
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(e),
                    e,
                    "Unsupported duplicate-maintenance workflow change.");
        }
    }

    private void SelectedChartMutationWorkflowChanged(
        object sender,
        SelectedChartMutationWorkflowChangedEventArgs e)
    {
        switch (e)
        {
            case SelectedChartMutationRefreshSuppressionChangedEventArgs suppressionChanged:
                if (!suppressionChanged.IsSuppressed)
                {
                    EndUiUpdateSuppression();
                    break;
                }
                UiRefreshChannel refreshMask = suppressionChanged.Scope switch
                {
                    SelectedChartMutationRefreshScope.Pending =>
                        UiRefreshChannel.LibraryMainView | UiRefreshChannel.InstallTree,
                    SelectedChartMutationRefreshScope.Library =>
                        UiRefreshChannel.LibraryMainView
                        | UiRefreshChannel.LibraryFolderTree
                        | UiRefreshChannel.InstallTree
                        | UiRefreshChannel.DuplicateTree,
                    _ => throw new ArgumentOutOfRangeException(
                        nameof(suppressionChanged.Scope),
                        suppressionChanged.Scope,
                        "Unsupported selected chart mutation refresh scope.")
                };
                BeginUiUpdateSuppression(refreshMask);
                break;
            case SelectedChartMutationAppliedEventArgs mutationApplied:
                if (mutationApplied.LibraryPathChanged)
                {
                    regularChartListOwner.QueueLatestNormalLibraryRefreshNotification("library_charts_changed");
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(e),
                    e,
                    "Unsupported selected chart mutation workflow change.");
        }
    }

    private void PendingPackageWorkflowChanged(
        object sender,
        PendingPackageWorkflowChangedEventArgs e)
    {
        switch (e)
        {
            case PendingPackageRefreshSuppressionChangedEventArgs suppressionChanged:
                if (!suppressionChanged.IsSuppressed)
                {
                    EndUiUpdateSuppression();
                    break;
                }
                UiRefreshChannel refreshMask = suppressionChanged.Scope switch
                {
                    PendingPackageRefreshScope.DestinationState =>
                        UiRefreshChannel.LibraryMainView | UiRefreshChannel.InstallTree,
                    PendingPackageRefreshScope.PackageMutation =>
                        UiRefreshChannel.LibraryMainView
                        | UiRefreshChannel.InstallTree
                        | UiRefreshChannel.LibraryFolderTree
                        | UiRefreshChannel.DuplicateTree,
                    _ => throw new ArgumentOutOfRangeException(
                        nameof(suppressionChanged.Scope),
                        suppressionChanged.Scope,
                        "Unsupported install-destination refresh scope.")
                };
                BeginUiUpdateSuppression(refreshMask);
                break;
            case PendingPackageMutationAppliedEventArgs mutationApplied:
                if (mutationApplied.HasLocalDestinationProjection)
                { mutationApplied.Presentation = uiScheduler.InvokeAsync(() => ApplyPendingPackageMutation(mutationApplied)); }
                else if (!TryDispatchPackageInstallUi(() => ApplyPendingPackageMutation(mutationApplied)))
                {
                    ReportPackageInstallWorkflowNotificationFailure(
                        new InvalidOperationException("Pending-package workflow UI publication was rejected."));
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(e), e, "Unsupported pending-package workflow change.");
        }
    }

    private void ApplyPendingPackageMutation(PendingPackageMutationAppliedEventArgs mutationApplied)
    {
        regularChartListOwner.ApplyPendingDestinationProjection(mutationApplied);
        if (mutationApplied.InstallDestinationStateChanged)
        {
            InvalidateNormalLibrarySortDependency(
                MainViewDataDependency.InstallDestination,
                NormalLibraryInstallDestinationChangedReason);
        }
        if (mutationApplied.IdentitySortKeyChanged
            || mutationApplied.InstallDestinationStateChanged && !mutationApplied.HasLocalDestinationProjection)
        {
            RefreshLibraryMainViewForDataDependency(
                mutationApplied.IdentitySortKeyChanged
                    ? MainViewDataDependency.IdentitySortKey
                    : MainViewDataDependency.InstallDestination,
                NormalLibraryInstallDestinationChangedReason);
        }
        else if (mutationApplied.DisplayStateChanged)
        {
            MainChartList.RequestDisplayRefresh();
        }
    }

    public string WindowTitle
    {
        get
        {
            return _WindowTitle;
        }
        set
        {
            if (!(_WindowTitle == value))
            {
                _WindowTitle = value;
                RaisePropertyChanged("WindowTitle");
            }
        }
    }

    private void RefreshNormalLibraryAfterSourceChanged(string reason)
    {
        if (TrySuppress(UiRefreshChannel.LibraryMainView | UiRefreshChannel.PlaylistTree))
        {
            return;
        }
        RegularChartNavigationRequest navigation = appliedNavigation;
        regularChartListOwner.RefreshCurrentViewAsync(navigation, () =>
        {
            // 重複の元データ変更は既存のグループ通知経路へ分担し、他の現在対象だけを再表示します。
            if (treeViewFilterTypeSelected == MainViewUpdateMode.DuplicateFilterSelected)
            {
                return Task.CompletedTask;
            }
            return RefreshChartRowsViewCaptured(MainViewUpdateMode.TreeViewFilterNotChanged, navigation: navigation);
        });
    }

    private void IncrementNormalLibrarySourceGenerationForBmsonSync(
        BmsonLibraryRowCacheSyncResult result,
        string reasonPrefix)
    {
        ConsumeNormalLibrarySourceChangeForBmsonSync(result, reasonPrefix, out _);
    }

    private bool ConsumeNormalLibrarySourceChangeForBmsonSync(
        BmsonLibraryRowCacheSyncResult result,
        string reasonPrefix,
        out bool sourceGenerationChanged)
    {
        sourceGenerationChanged = false;
        if (!result.SourceChanged)
        {
            return false;
        }

        if (regularChartListOwner.TryInvalidateSourceForCatalogRevision(
            files?.CatalogRevision ?? 0,
            out int cacheCount))
        {
            sourceGenerationChanged = true;
            LogNormalLibrarySortCacheInvalidation(
                "source",
                ResolveBmsonSourceGenerationReason(result, reasonPrefix),
                cacheCount);
            return true;
        }

        regularChartListOwner.InvalidateVirtualSourceRows();
        return true;
    }

    private void InvalidateNormalLibraryIdentitySortKeys(string reason)
    {
        bool clearSourceRows = ShouldClearVirtualNormalLibrarySourceRowsForSortKeyChange(reason);
        int cacheCount = regularChartListOwner.InvalidateIdentitySortKeys(clearSourceRows);
        LogNormalLibrarySortCacheInvalidation("sort_key", reason, cacheCount);
    }

    private void InvalidateNormalLibrarySortDependency(MainViewDataDependency dependency, string reason)
    {
        int removedCount = regularChartListOwner.InvalidateSortCacheByDependency(dependency, out int cacheCount);
        LogNormalLibrarySortCacheInvalidation("dependency", reason, cacheCount, dependency, removedCount);
    }

    private void InvalidateNormalLibrarySortKeysForBmsonSync(BmsonLibraryRowCacheSyncResult result, string reason = null)
    {
        if (!result.SortKeyChanged)
        {
            return;
        }

        InvalidateNormalLibraryIdentitySortKeys(result.SourceIdentityChanged
            ? NormalLibraryBmsonSourceIdentityChangedReason
            : (string.IsNullOrWhiteSpace(reason) ? NormalLibraryBmsonSortKeyChangedReason : reason));
    }

    private const string NormalLibraryBmsonSortKeyChangedReason = "bmson_sort_key_changed";


    private const string NormalLibraryInstallDestinationChangedReason = "install_destination_changed";

    private const string NormalLibraryWarningChangedReason = "warning_changed";

    private const string NormalLibraryBmsonSourceIdentityChangedReason = "bmson_source_identity_changed";



    private static bool ShouldClearVirtualNormalLibrarySourceRowsForSortKeyChange(string reason)
    {
        return MainViewRefreshDecisionService.ShouldClearSourceRowsForSortKeyChange(reason);
    }

    private void LogNormalLibrarySortCacheInvalidation(string reason, string detail, int cacheCountBefore)
    {
        LogMainViewBuild("normal_library_sort_cache_invalidate reason=" + (reason ?? string.Empty)
            + " detail=" + (detail ?? string.Empty)
            + " cacheCountBefore=" + cacheCountBefore
            + " sourceGeneration=" + regularChartListOwner.SourceGeneration
            + " sortKeyGeneration=" + regularChartListOwner.SortKeyGeneration);
    }

    private void LogNormalLibrarySortCacheInvalidation(string reason, string detail, int cacheCountBefore, MainViewDataDependency dependency, int removedCount)
    {
        LogMainViewBuild("normal_library_sort_cache_invalidate reason=" + (reason ?? string.Empty)
            + " detail=" + (detail ?? string.Empty)
            + " dependency=" + dependency
            + " cacheCountBefore=" + cacheCountBefore
            + " removed=" + removedCount
            + " sourceGeneration=" + regularChartListOwner.SourceGeneration
            + " sortKeyGeneration=" + regularChartListOwner.SortKeyGeneration
            + " warningGeneration=" + regularChartListOwner.WarningGeneration
            + " installDestinationGeneration=" + regularChartListOwner.InstallDestinationGeneration
            + " maintenanceGeneration=" + regularChartListOwner.MaintenanceGeneration
            + " referenceTablesGeneration=" + regularChartListOwner.ReferenceTablesGeneration);
    }

    private void ScheduleStartupPostInitializationWarmup(string reason, long operationToken)
    {
        long schedulerGeneration;
        lock (startupInitializationCompletionLock)
        {
            if (!startupPostInitializationCompletionTracking
                || startupPostInitializationWarmupScheduled)
            {
                return;
            }
            startupPostInitializationWarmupScheduled = true;
            schedulerGeneration = startupBackgroundTaskScheduler.CurrentGeneration;
        }
        startupBackgroundTaskScheduler.RegisterAdditionalWarmup(operationToken, schedulerGeneration);
        startupPostInitializationWarmupOwner.Schedule(
            new StartupPostInitializationWarmupRequest(
                reason,
                operationToken,
                schedulerGeneration));
    }

    private static void RunStartupPostInitializationWarmupStage(
        RegularChartListPrewarmLease lease,
        string reason,
        CancellationToken cancellationToken,
        Action<BMSLibrary, string> warmup)
    {
        cancellationToken.ThrowIfCancellationRequested();
        warmup(lease.Library, "post_startup_" + (reason ?? string.Empty));
        cancellationToken.ThrowIfCancellationRequested();
    }


    /// <summary>
    /// Creates chart playback-stop targets from package entries without materializing bmson compatibility adapters.
    /// </summary>
    /// <param name="packages">Packages whose entries may overlap the currently playing chart directory.</param>
    /// <returns>Charts that should be considered before package mutation.</returns>
    internal static List<ChartFile> CreatePackagePlaybackTargetSnapshot(IEnumerable<ChartPackage> packages)
    {
        return [.. (packages ?? [])
            .Where(package => package != null)
            .SelectMany(package => package.ChartEntries)
            .Select(entry => entry?.Chart)
            .Where(chart => chart != null)];
    }

    private void SyncMainChartListSortPresentation()
    {
        bool isPlayHistory = MainChartList.CurrentOperationContext.OperationSection == MainViewOperationSection.PlayHistory;
        ChartListSortParameters sortParameters = isPlayHistory
            ? playHistoryWorkflowOwner.CaptureSortParameters(out _)
            : CaptureActiveMainViewSortParameters();
        MainChartList.SetSortPresentation(
            CreateMainChartListSortPresentation(sortParameters),
            isPlayHistory ? MainChartListSortTarget.PlayHistory : MainChartListSortTarget.Regular);
    }

    private static MainChartListSortPresentation CreateMainChartListSortPresentation(ChartListSortParameters sortParameters)
    {
        return sortParameters == null
            ? null
            : new MainChartListSortPresentation(sortParameters.ColumnsName, sortParameters.Direction);
    }

    /// <summary>
    /// 最新の一覧更新要求を識別するIDを返します。
    /// MainWindow 側の描画遅延計測ログを main_view_build と突き合わせるために使用します。
    /// </summary>
    public long LastMainViewBuildRequestId => MainChartList.LastCompletion.RequestId;

    /// <summary>
    /// 最新の main_view_build 完了時刻 (Stopwatch タイムスタンプ) を返します。
    /// </summary>
    public long LastMainViewBuildEndTimestamp => MainChartList.LastCompletion.EndTimestamp;

    /// <summary>
    /// 最新の main_view_build を実行したスレッドIDを返します。
    /// </summary>
    public int LastMainViewBuildThreadId => MainChartList.LastCompletion.ThreadId;

    /// <summary>
    /// 最新の main_view_build 実行時モードを int 値で返します。
    /// </summary>
    public int LastMainViewBuildMode => (int)MainChartList.LastCompletion.Mode;

    /// <summary>実必須UIの成功公開前と変更作業中だけ操作を抑止します。完了表示・通知・任意通信の寿命は含めません。</summary>
    public bool IsLibraryOperationInProgress
    {
        get
        {
            long operationToken = startupProgressWorkflowOwner.GetActiveStartupProgressOperationToken();
            bool completionPublished;
            lock (startupInitializationCompletionLock)
            {
                completionPublished = operationToken != 0L && startupCompletionContinuationToken == operationToken;
            }
            return startupProgressWorkflowOwner.IsStartupUiInteractionBlocked
                || (startupProgressWorkflowOwner.IsOperationActive
                    && !completionPublished
                    && (!startupProgressWorkflowOwner.IsFailed || !startupProgressWorkflowOwner.IsRetryableFailure))
                || ChartMutationActivity.IsActive;
        }
    }

    private void ChartMutationActivityChanged(object sender, EventArgs e)
    {
        RaisePropertyChanged(nameof(IsLibraryOperationInProgress));
        RaiseLibraryOperationAvailabilityChanged();
    }

    private void RaiseLibraryOperationAvailabilityChanged()
        => libraryOperationAvailabilityChanged?.Invoke(this, EventArgs.Empty);

    private void ChartFiltersModeFilterChanged(object sender, EventArgs e)
    {
        if (!regularChartListOwner.IsCurrentNavigation(appliedNavigation)) { return; }
        ChartListFilterSnapshot filters = ChartFilters.CaptureSnapshot();
        if (filters.ModeFilter == ChartModeFilter.None)
        {
            return;
        }

        if (PlaylistWorkspace.TryRequestPlaylistDetailFilter(MainViewUpdateMode.ModeFilterUpdated, filters))
        {
            return;
        }
        RefreshChartRowsView(MainViewUpdateMode.ModeFilterUpdated);
    }

    private void ChartFiltersKeywordFilterChanged(object sender, EventArgs e)
    {
        if (!regularChartListOwner.IsCurrentNavigation(appliedNavigation)) { return; }
        ChartListFilterSnapshot filters = ChartFilters.CaptureSnapshot();
        if (PlaylistWorkspace.TryRequestPlaylistDetailFilter(MainViewUpdateMode.KeywordFilterUpdated, filters))
        {
            return;
        }
        bool isPlayHistorySelected;
        lock (playHistoryViewRequestLock)
        {
            isPlayHistorySelected = treeViewFilterTypeSelected == MainViewUpdateMode.PlayHistorySelected;
        }
        if (isPlayHistorySelected)
        {
            playHistoryWorkflowOwner.UpdateKeywordIdentity(
                NormalizePlaylistKeywordFilter(filters.KeywordFilter),
                advanceRevision: true);
        }
        if (isPlayHistorySelected)
        {
            playHistoryWorkflowOwner.QueueKeywordFilterRefresh(
                NormalizePlaylistKeywordFilter(filters.KeywordFilter),
                advanceRevision: false);
        }
        else
        {
            Task<RegularChartListEntryResult> refresh = RefreshRegularKeywordAsync();
            refresh.ObserveFault("refreshRegularKeyword");
            if (RegularKeywordRefreshStarted != null)
            {
                foreach (Action<string, Task<RegularChartListEntryResult>> observer in RegularKeywordRefreshStarted.GetInvocationList())
                {
                    try { observer(filters.KeywordFilter, refresh); }
                    catch (Exception failure) { Task.FromException(failure).ObserveFault("keywordObserver"); }
                }
            }
        }
    }

    /// <summary>通常一覧の検索setterが開始した実Taskを一度通知します。観測者は操作前に購読し、そのTaskだけを待ちます。</summary>
    internal event Action<string, Task<RegularChartListEntryResult>> RegularKeywordRefreshStarted;

    private async Task<RegularChartListEntryResult> RefreshRegularKeywordAsync()
    {
        RegularChartListEntryResult result = default;
        await RefreshChartRowsView(MainViewUpdateMode.KeywordFilterUpdated, regularCompletion: value => result = value);
        return result;
    }

    private void SchedulePlayHistoryDisplayTargetCatalogRefresh(Action refresh)
    {
        if (!uiScheduler.IsAvailable)
        {
            if (uiScheduler.CanExecuteInline)
            {
                Task.Run(refresh).ObserveFault("QueuePlayHistoryDisplayTargetsRefresh");
            }
            else
            {
                PlayHistory.RejectDisplayTargetCatalogRefreshScheduling();
            }
            return;
        }
        IUiScheduledOperation operation = uiScheduler.Schedule(refresh, UiSchedulePriority.Background);
        if (!operation.IsAccepted)
        {
            PlayHistory.RejectDisplayTargetCatalogRefreshScheduling();
            throw new InvalidOperationException("The UI scheduler rejected the play-history display-target refresh.");
        }
        _ = operation.Completion.ContinueWith(
            completedOperation =>
            {
                if (completedOperation.IsFaulted)
                {
                    _ = completedOperation.Exception;
                }
                if (operation.IsAborted)
                {
                    PlayHistory.RejectDisplayTargetCatalogRefreshScheduling();
                }
            },
            TaskScheduler.Default);
    }

    private GridKeywordSearchContext GetCurrentChartKeywordSearchContext()
    {
        if (treeViewFilterTypeSelected == MainViewUpdateMode.PlayHistorySelected)
        {
            return GridKeywordSearchContext.PlayHistory;
        }
        return IsPlaylistViewMode(treeViewFilterTypeSelected)
            ? GridKeywordSearchContext.PlaylistDetail
            : GridKeywordSearchContext.ChartList;
    }

    private void UpdateChartKeywordSearchContext()
    {
        GridKeywordSearchContext context = GetCurrentChartKeywordSearchContext();
        IReadOnlyList<string> playlistNameCandidates = context == GridKeywordSearchContext.PlaylistSummary
            ? []
            : PlaylistWorkspace.GetPlaylistKeywordValueCandidates();
        ChartFilters.UpdateKeywordSearchContext(context, playlistNameCandidates);
    }

    public bool IS_WIN8OR10 => Environment.OSVersion.IsLaterOrEqual(OperatingSystemExt.WindowsProductName.WindowsServer2012);

    /// <summary>
    /// Initializes the shell ViewModel with its explicit application and startup-library boundaries.
    /// </summary>
    /// <param name="composition">The composition for the shell's other feature services.</param>
    /// <param name="startupLibraryFactory">The factory used for ordered startup library construction.</param>
    /// <param name="fileDiffReloadWorkflow">An optional typed reload owner for consumer-boundary tests; production composition creates the owner from the shell's actual reload delegate.</param>
    /// <param name="initializationStatePort">An optional lifecycle-state port for consumer-boundary tests; production composition uses this ViewModel's own state.</param>
    /// <param name="startupLibraryInitializationFailurePresenter">起動時のライブラリ初期化失敗の通知先。省略時は構成の共通のダイアログ窓口で通知します。</param>
    internal MainWindowViewModel(
        ApplicationComposition composition,
        IStartupLibraryFactory startupLibraryFactory,
        FileDiffReloadWorkflowOwner fileDiffReloadWorkflow = null,
        IMainWindowInitializationStatePort initializationStatePort = null,
        IStartupLibraryInitializationFailurePresenter startupLibraryInitializationFailurePresenter = null)
    {
        if (composition == null)
        {
            throw new ArgumentNullException(nameof(composition));
        }
        if (startupLibraryFactory == null)
        {
            throw new ArgumentNullException(nameof(startupLibraryFactory));
        }
        applicationComposition = composition;
        chartFileOperations = composition.OperationAdmission;
        playHistoryRuntimeEventReporter = new PlayHistoryRuntimeEventReporter(ReportPlayHistoryRuntimeEvent);
        startupLibraryConstructionOwner = new StartupLibraryConstructionOwner(startupLibraryFactory);
        startupLibraryInitializationWorkflowOwner = new StartupLibraryInitializationWorkflowOwner(applicationComposition.DatabaseScope, applicationComposition.RuntimeOptions.DatabaseLoadOptions, _semaphore);
        this.startupLibraryInitializationFailurePresenter = startupLibraryInitializationFailurePresenter
            ?? new DefaultStartupLibraryInitializationFailurePresenter(composition.DialogService);
        uiScheduler = composition.UiScheduler;
        applicationLifetime = composition.ApplicationLifetime;
        this.initializationStatePort = initializationStatePort ?? this;
        startupSettingsProvider = composition.StartupSettingsProvider;
        ViewSettings = composition.MainWindowViewSettingsStore;
        startupBackgroundTaskScheduler = new StartupBackgroundTaskSchedulerOwner(
            () => ShellShutdownWorkflow?.IsShutdownRequested == true,
            LogUiSuppression,
            LogUiSuppressionWarning,
            LogShutdown,
            FormatTextForLog,
            (generation, revision) =>
            {
                TryLogStartupPostInitializationComplete();
            },
            startupBackgroundTaskProgressSynchronization);
        startupProgressWorkflowOwner = new StartupProgressWorkflowOwner(
            CaptureStartupProgressVersionSnapshot,
            PrepareStartupProgressOperation,
            DispatchStartupProgressPresentation,
            LogUiSuppression,
            TryLogStartupInitializationComplete,
            startupBackgroundTaskProgressSynchronization);
        StartupInitialSelectionIsInstallPending = GetStartupSettingsSnapshot().StartupSelectInstallPending;
        treeViewFilterTypeSelected = StartupInitialSelectionIsInstallPending
            ? MainViewUpdateMode.PendingInstallFolderSelected : MainViewUpdateMode.FolderFilterSelected;
        treeViewFilterParameterSelected = null;
        appliedNavigation = null;
        customFolderOutputSettingsProvider = composition.CustomFolderOutputSettingsProvider;
        playHistoryDisplaySettingsStore = composition.PlayHistoryDisplaySettingsStore;
        MainChartList = composition.CreateMainChartListViewModel(
            DispatchMainChartListPresentationAction,
            LogMainViewBuild);
        MainChartList.SetOperationContext(treeViewFilterTypeSelected);
        PlaylistWorkspace = composition.CreatePlaylistWorkspaceViewModel(
            DispatchMainChartListAction,
            MainChartList,
            () => tables,
            () => PlaylistWorkspace.PlaylistTreeTables,
            LogPlaylistViewApply,
            LogPlaylistRetention,
            request =>
            {
                if (PackageInstallWorkflow == null)
                {
                    throw new InvalidOperationException("Package install workflow is not composed.");
                }
                return PackageInstallWorkflow.TryEnqueue(request);
            },
            uri => ExternalShellGateway.Open(ExternalShellRequest.OpenUrl(uri.ToString())),
            LogExternalPlaylistImportWarning,
            LogExternalPlaylistImportInfo,
            LogBeatorajaTableUrlImportWarning,
            LogBeatorajaTableUrlImportInfo,
            () => files,
            () => lr2config,
            LogPlaylistSummaryBulkWarning,
            new ObservableCollection<BMSTable>(),
            (reason, work) => startupBackgroundTaskScheduler.Queue("playlist_library_index_prewarm", reason, null, work),
            () => startupReadyOperableReached,
            () => treeViewFilterTypeSelected,
            WaitForPlaylistReloadCleanupDispatcherIdleAsync,
            () => ShellShutdownWorkflow?.IsShutdownRequested == true,
            CollectPlaylistReloadCleanupGarbage,
            LogPlaylistReload,
            (exception, message) => NLogWrapper.FileLogger?.Warn(exception, message),
            (reason, work) => startupBackgroundTaskScheduler.Queue(
                "external_playlist_sync",
                reason,
                null,
                work,
                shutdownReason => { }),
            (reason, work) => startupBackgroundTaskScheduler.Queue(
                "playlist_ref_apply",
                reason,
                null,
                work,
                shutdownReason => PlaylistWorkspace.PlaylistReferenceApplyWorkflow.DiscardForShutdown(shutdownReason)),
            ApplyMainChartListPresentationActionAsync,
            () => uiScheduler.CanExecuteInline,
            () => PackageInstallWorkflow.WaitForIdleAsync(),
            (library, checkOnly) => PackageInstallWorkflow.AdmitPlaylistCollection(library, checkOnly),
            library => PackageInstallWorkflow.CreatePlaylistManualInstallSession(library));
        PlaylistWorkspace.ProgressRequestFactory = startupBackgroundTaskScheduler.CaptureProgressRequest;
        PlaylistWorkspace.RequestProgressReporter = startupBackgroundTaskScheduler.ReportRequestProgress;
        PlaylistWorkspace.PlaylistReferenceApplyWorkflow.ProgressRequestFactory = startupBackgroundTaskScheduler.CaptureProgressRequest;
        PlaylistWorkspace.PlaylistReferenceApplyWorkflow.RequestProgressReporter = startupBackgroundTaskScheduler.ReportRequestProgress;
        PlaylistWorkspace.ConfigureCatalogNotificationQueue(QueueMainChartListAction);
        PlaylistTablesReloadWorkflow = new PlaylistTablesReloadWorkflowOwner(
            request => tables.ReloadTablesAsync(exportBeatorajaBmt: false, request.Capability),
            request => PlaylistWorkspace.RunExternalPlaylistSyncAsync(
                request.Reason, request.FromReloadTables, request.PublishReferenceReceipt,
                request.OperationToken, request.Capability));
        PlaylistWorkspace.TreeSelectionAccepted += (_, request) => request.Navigation = regularChartListOwner.AcceptNavigation();
        PlaylistWorkspace.TreeSelectionActivated += PlaylistWorkspaceTreeSelectionActivated;
        PlaylistWorkspace.PlaylistLampNavigationRequested += PlaylistWorkspacePlaylistLampNavigationRequested;
        PlaylistWorkspace.PlaylistPresentationRefreshRequested += PlaylistWorkspacePlaylistPresentationRefreshRequested;
        PlaylistWorkspace.PlaylistDetailReloadRefreshRequested += PlaylistWorkspacePlaylistDetailReloadRefreshRequested;
        PlaylistWorkspace.PlaylistTablesPresentationChanged += PlaylistWorkspacePlaylistTablesPresentationChanged;
        PlaylistWorkspace.PlaylistKeywordValueCandidatesChanged += PlaylistWorkspacePlaylistKeywordValueCandidatesChanged;
        PlaylistWorkspace.PlaylistEntriesHydrationRequested += PlaylistWorkspacePlaylistEntriesHydrationRequested;
        PlaylistWorkspace.PlaylistEntriesHydrationCompleted += PlaylistWorkspacePlaylistEntriesHydrationCompleted;
        PlaylistWorkspace.PlaylistExternalSyncQueued += PlaylistWorkspacePlaylistExternalSyncQueued;
        PlaylistWorkspace.PlaylistExternalSyncCompleted += PlaylistWorkspacePlaylistExternalSyncCompleted;
        PlaylistWorkspace.PlaylistExternalSyncReferenceApplied += PlaylistWorkspacePlaylistExternalSyncReferenceApplied;
        PlaylistWorkspace.PlaylistReferenceApplyWorkflow.Queued += PlaylistReferenceApplyWorkflowQueued;
        PlaylistWorkspace.PlaylistReferenceApplyWorkflow.Completed += PlaylistReferenceApplyWorkflowCompleted;
        MainWindowChildComposition childComposition = composition.CreateMainWindowChildComposition(
            MainChartList,
            PlaylistWorkspace,
            applicationComposition.CreateDefaultBmsPlayer,
            chartFileOperations,
            LogMainViewBuild,
            DispatchMainChartListAction,
             LogMainViewBuildWarning,
             TryDispatchPackageInstallUi,
             () => files,
            startupProgressWorkflowOwner,
            ReportPackageInstallWorkflowNotificationFailure,
            (library, progress, cancellationToken, capability, readFailures) => library.RescanAllOwnedChartMaintenance(progress, cancellationToken, capability, readFailures),
            action => Task.Run(action),
            message => NLogWrapper.FileLogger?.Info(message),
            ReportMaintenanceRescanWorkflowNotificationFailure,
            ReportMaintenanceRescanWorkflowFailure,
            action => Task.Run(action),
            message => NLogWrapper.FileLogger?.Info(message),
            ReportFolderAutoRenameWorkflowNotificationFailure,
            ReportFolderAutoRenameWorkflowFailure,
            zeroNoteLibraryProvider: () => files,
            packageCatalogLibraryProvider: () => files,
            showDuplicateFileCheckConfirmProvider: () => GetStartupSettingsSnapshot().ShowDuplicateFileCheckConfirmMsg,
            duplicateMaintenanceLibraryProvider: () => files,
            selectedChartMutationLibraryProvider: () => files,
            selectedChartResourceHealthLibraryProvider: () => files,
            chartInfoParseFailureRemovalLibraryProvider: () => files,
            lr2SongDbSyncWorkflow: new Lr2SongDbSyncWorkflowOwner(
                new BmsLr2SongDbSyncWorkflowRuntime(
                    () => files,
                    () => tables,
                    () => GetStartupSettingsSnapshot().OperationModeLR2DB)),
            libraryFolderTreeLog: LogUiSuppression,
            libraryFolderTreeLogWarning: LogUiSuppressionWarning);
        ProgressHub = childComposition.ProgressHub;
        startupBackgroundTaskScheduler.ProgressChanged += status =>
            DispatchStartupProgressPresentation(() => ProgressHub.UpdateBackgroundTaskProgress(status));
        startupBackgroundTaskScheduler.AdditionalProgressChanged += status =>
            DispatchStartupProgressPresentation(() => ProgressHub.UpdateAdditionalProgress(status));
        ChartMutationActivity = childComposition.ChartMutationActivity;
        ChartMutationActivity.ActivityChanged += ChartMutationActivityChanged;
        PlaybackPanel = childComposition.PlaybackPanel;
        MainChartList.RowProjection.SetPlaybackStatusProvider(PlaybackPanel.GetPlaybackStatus);
        PlaybackPanel.PlaybackStatusChanged += () => DispatchUiAction(MainChartList.RequestDisplayRefresh);
        ChartFilters = childComposition.ChartFilters;
        LibraryFolderTree = childComposition.LibraryFolderTree;
        LibraryFolderTree.ConfigureDeferredRefreshScheduler(
            (reason, work) => startupBackgroundTaskScheduler.Queue(
                "library_folder_tree_refresh",
                reason,
                null,
                work));
        LibraryFolderTree.CacheRefreshRequested += LibraryFolderTreeCacheRefreshRequested;
        LibraryFolderTree.DeferredRefreshCompleted += LibraryFolderTreeDeferredRefreshCompleted;
        InstallTree = childComposition.InstallTree;
        InstallTree.PresentationChanged += InstallTreePresentationChanged;
        MaintenanceTree = childComposition.MaintenanceTree;
        MaintenanceTree.DuplicatePresentationChanged += MaintenanceTreeDuplicatePresentationChanged;
        MaintenanceTree.SplitPlacementPresentationChanged += MaintenanceTreeSplitPlacementPresentationChanged;
        MaintenanceTree.DuplicatePreparationProvider = () => regularChartListOwner?.PrepareDuplicateDataAsync("duplicate_tree");
        DuplicateMergeCandidateList = childComposition.DuplicateMergeCandidateList;
        SplitPlacementMergeCandidateList = childComposition.SplitPlacementMergeCandidateList;
        AudioDuplicateCandidateList = childComposition.AudioDuplicateCandidateList;
        MaintenanceTree.AudioDuplicatePresentationChanged += MaintenanceTreeAudioDuplicatePresentationChanged;
        ChartFilters.ModeFilterChanged += ChartFiltersModeFilterChanged;
        ChartFilters.KeywordFilterChanged += ChartFiltersKeywordFilterChanged;
        UpdateChartKeywordSearchContext();
        PlayHistory = childComposition.PlayHistory;
        PackageInstallWorkflow = childComposition.PackageInstallWorkflow;
        PackageInstallWorkflow.CompletionPublished += PackageInstallWorkflowCompletionPublished;
        PackageInstallWorkflow.FailurePublished += PackageInstallWorkflowFailurePublished;
        MaintenanceRescanWorkflow = childComposition.MaintenanceRescanWorkflow;
        FolderAutoRenameWorkflow = childComposition.FolderAutoRenameWorkflow;
        FolderAutoRenameWorkflow.CompletionPublished += FolderAutoRenameWorkflowCompletionPublished;
        FolderAutoRenameWorkflow.FailurePublished += FolderAutoRenameWorkflowFailurePublished;
        FolderAutoRenameWorkflow.RefreshSuppressionChanged += FolderAutoRenameWorkflowRefreshSuppressionChanged;
        StartupUpdateWorkflow = childComposition.StartupUpdateWorkflow;
        ElevatedProcessWarningWorkflow = childComposition.ElevatedProcessWarningWorkflow;
        GitHubStarPromptWorkflow = childComposition.GitHubStarPromptWorkflow;
        ShellActivationWorkflow = new ShellActivationWorkflowOwner(
            StartupUpdateWorkflow,
            ElevatedProcessWarningWorkflow,
            GitHubStarPromptWorkflow,
            InitializeRenderedShellAsync);
        ScoreViewerRegistration = childComposition.ScoreViewerRegistrationWorkflow;
        ZeroNoteMaintenance = childComposition.ZeroNoteMaintenanceWorkflow;
        PackageCatalog = childComposition.PackageCatalogWorkflow;
        PackageCatalog.MutationPhasePublished += PackageCatalogMutationPhasePublished;
        DuplicateMaintenanceWorkflow = childComposition.DuplicateMaintenanceWorkflow;
        DuplicateMergeVerification = childComposition.DuplicateMergeVerification;
        SplitPlacementMergeVerification = childComposition.SplitPlacementMergeVerification;
        SplitPlacementSearch = childComposition.SplitPlacementSearch;
        AudioDuplicateSearch = childComposition.AudioDuplicateSearch;
        AudioDuplicateVerification = childComposition.AudioDuplicateVerification;
        AudioDuplicateOrganize = childComposition.AudioDuplicateOrganize;
        DuplicateMaintenanceWorkflow.WorkflowChanged += DuplicateMaintenanceWorkflowChanged;
        SelectedChartMutations = childComposition.SelectedChartMutations;
        SelectedChartMutations.WorkflowChanged += SelectedChartMutationWorkflowChanged;
        SelectedChartExternalActions = childComposition.SelectedChartExternalActions;
        SelectedChartResourceHealth = childComposition.SelectedChartResourceHealth;
        ChartInfoParseFailureRemoval = childComposition.ChartInfoParseFailureRemoval;
        SelectedChartAudioConversion = childComposition.SelectedChartAudioConversion;
        Lr2SongDbSyncWorkflow = childComposition.Lr2SongDbSyncWorkflow;
        FileDiffReloadWorkflow = fileDiffReloadWorkflow ?? new FileDiffReloadWorkflowOwner(
            request => Task.Run(delegate
            {
                LogInitStage("file_diff_reload_call", "ReloadFileDiff");
                return files.ReloadFileDiff(request.Capability, request.WarningObserver, request.SearchRoots);
            }),
            (request, pathChange) => Task.Run(() => tables.SynchronizeNormalOutputBasePathChangeAsync(
                pathChange, request.Reason, request.Capability.PlaylistCapability)),
            () => tables.ApplyRequiredLibraryReferencesAsync());
        PendingPackages = childComposition.PendingPackageWorkflow;
        PendingPackages.WorkflowChanged += PendingPackageWorkflowChanged;
        PlayHistory.ConfigureDisplayTargetPersistence(identity => playHistoryDisplaySettingsStore.SelectedDisplayTargetIdentity = identity);
        PlayHistory.ConfigureDisplayTargetCatalogRefresh(
            () => ShellShutdownWorkflow?.IsShutdownRequested == true,
            PlaylistWorkspace.CapturePlaylistTreeTablesSnapshot,
            SchedulePlayHistoryDisplayTargetCatalogRefresh);
        PlayHistory.PeriodRequestActivated += PlayHistoryPeriodRequestActivated;
        PlayHistory.ConfigureViewRefreshScheduler(
            () => ShellShutdownWorkflow?.IsShutdownRequested == true,
            request => RefreshChartRowsView(MainViewUpdateMode.KeywordFilterUpdated, request));
        PlayHistory.ConfigureDetailSourceRetirement(() =>
        {
            PlaylistSourceRetirementRequest retirement =
                PlaylistWorkspace.PrepareDetailSourceRetirementWithoutPublishing();
            PlaylistWorkspace.PublishDetailSourceRetirement(retirement);
            return retirement;
        });
        PlayHistory.ConfigureViewExecution(new PlayHistoryViewExecutionDependencies(
            () => files,
            () => tables,
            ResolvePlayHistoryReadSourceContext,
            InvokeMainChartListPresentationAction,
            (request, progress) => ReportPlayHistoryReadWorkflowProgress(
                request.PeriodRequest,
                request.RequestId,
                progress),
            () =>
            {
                lock (playHistoryViewRequestLock)
                {
                    return treeViewFilterTypeSelected;
                }
            },
            MainChartList,
            PlaylistWorkspace,
            DialogService));
        PlayHistory.SummaryFilterRefreshRequested += (_, _) => PlayHistory.QueueKeywordFilterRefresh(
            NormalizePlaylistKeywordFilter(ChartFilters.KeywordFilter));
        startupProgressWorkflowOwner.PropertyChanged += StartupProgressWorkflowOwnerPropertyChanged;
        PlaylistWorkspace.PlaylistDetailSortChanged += PlaylistWorkspacePlaylistDetailSortChanged;
        PlaylistWorkspace.PlaylistDetailFilterChanged += PlaylistWorkspacePlaylistDetailFilterChanged;
        regularChartListOwner = childComposition.RegularChartListOwner;
        regularChartListOwner.ConfigureDuplicateNavigationDialogs(FileDbMutationDialogs);
        PlaylistWorkspace.SetLibraryChangeDelivery(regularChartListOwner.DeliverPendingLibraryChangesAsync);
        startupPostInitializationWarmupOwner = new StartupPostInitializationWarmupOwner(
            () =>
            {
                BMSLibrary library = files;
                return library != null
                    && regularChartListOwner.TryBeginVirtualOrderPrewarm(
                        library,
                        out RegularChartListPrewarmLease lease)
                    ? lease
                    : null;
            },
            lease => regularChartListOwner.CancelVirtualOrderPrewarm(lease),
            (lease, reason, cancellationToken) => RunStartupPostInitializationWarmupStage(
                lease,
                reason,
                cancellationToken,
                (library, stageReason) => library.WarmOwnedRealPathDirectoryView(stageReason)),
            (lease, reason, cancellationToken) => RunStartupPostInitializationWarmupStage(
                lease,
                reason,
                cancellationToken,
                (library, stageReason) => library.WarmInstallDestinationOverlaySnapshot(stageReason)),
            (lease, reason, cancellationToken) => RunStartupPostInitializationWarmupStage(
                lease,
                reason,
                cancellationToken,
                (library, stageReason) => library.WarmInstalledPrimaryHashLookup(stageReason)),
            (lease, reason, cancellationToken) => RunStartupPostInitializationWarmupStage(
                lease,
                reason,
                cancellationToken,
                (library, stageReason) => library.WarmOwnedChartHashIndexSnapshot(stageReason)),
            (lease, reason) =>
            {
                IReadOnlyList<VirtualNormalLibrarySortDescriptor> descriptors =
                    RegularChartListOwner.CreateVirtualOrderPrewarmDescriptors(startupSortCachePrewarmPriority);
                NLogWrapper.FileLogger?.Info("virtual_order_prewarm selected maxPriority=" + startupSortCachePrewarmPriority
                    + " descriptorCount=" + descriptors.Count);
                bool includeBmsonRows = ShouldIncludeBmsonLibraryRowsInMainView(
                    MainViewUpdateMode.FolderFilterSelected,
                    MainViewUpdateMode.FolderFilterSelected);
                regularChartListOwner.RunVirtualOrderPrewarm(
                    lease,
                    lease.Library,
                    includeBmsonRows,
                    descriptors,
                    reason);
            },
            (name, expectedGeneration, ownerSequence) => startupBackgroundTaskScheduler.Reserve(
                name,
                expectedGeneration,
                ownerSequence),
            (reservation, reason, work, discard) => startupBackgroundTaskScheduler.QueueReserved(
                reservation,
                reason,
                work,
                discard),
            startupBackgroundTaskScheduler.CancelQueued,
            CompleteStartupPostInitializationWarmup,
            (exception, stage) => LogMainViewBuild(
                "post_startup_warmup failure stage=" + stage
                + " exception=" + exception.GetType().Name
                + " message=" + FormatTextForLog(exception.Message)));
        regularChartListOwner.NormalLibraryRefreshApplied += RegularChartListOwnerNormalLibraryRefreshApplied;
        regularChartListOwner.RefreshSuppressionChanged += RegularChartListOwnerRefreshSuppressionChanged;
        regularChartListOwner.TreeNavigationPresentationRequested += RegularChartListOwnerTreeNavigationPresentationRequested;
        regularChartListOwner.MaintenanceNavigationPresentationRequested += RegularChartListOwnerMaintenanceNavigationPresentationRequested;
        regularChartListOwner.DuplicateDataReady += RegularChartListOwnerDuplicateDataReady;
        regularChartListOwner.InstallNavigationPresentationRequested += RegularChartListOwnerInstallNavigationPresentationRequested;
        MainChartList.SortRequested += MainChartListSortRequested;
        MainChartList.OperationContextChanged += (_, _) =>
        {
            SyncMainChartListSortPresentation();
            UpdateChartKeywordSearchContext();
        };
        MainChartList.CellEditBeginningRequested += MainChartListCellEditBeginningRequested;
        MainChartList.CellEditStarted += MainChartListCellEditStarted;
        MainChartList.CellEditEndedRequested += MainChartListCellEditEndedRequested;
        regularChartListOwner.SortChanged += RegularChartListOwnerSortChanged;
        regularChartListOwner.SortRefreshRequested += RegularChartListOwnerSortRefreshRequested;

        ShellShutdownWorkflow = new ShellShutdownWorkflowOwner(
            applicationComposition.DatabaseScope,
            StartupUpdateWorkflow,
            ScoreViewerRegistration,
            ElevatedProcessWarningWorkflow,
            startupBackgroundTaskScheduler,
            regularChartListOwner,
            PlaylistWorkspace,
            playHistoryWorkflowOwner,
            PackageInstallWorkflow,
            MaintenanceRescanWorkflow,
            FolderAutoRenameWorkflow,
            PlaybackPanel,
            applicationComposition.SettingsEditSession,
            applicationComposition.OperationAdmission,
            applicationComposition.PlaylistOperationAdmission,
            _semaphore,
            startupProgressWorkflowOwner,
            applicationLifetime.MarkCoordinatedShutdownStarted,
            applicationLifetime.RequestShutdown,
            Net10PerformanceLog.StopAsync,
            DispatchShellShutdownActionAsync,
            LogShutdown,
            LogShutdownWarning,
            FormatTextForLog,
            applicationLifetime.CompleteTemporaryDirectoriesAsync,
            applicationComposition.RestartFailureDialogs,
            applicationComposition.ReportTerminalSettingsSaveFailure,
            applicationLifetime.RestartApplicationAsync,
            applicationComposition.ReportRestartFailure);
        ProgressHub.AttachPlaylistProgressSources(
            PlaylistWorkspace,
            DispatchMainChartListAction,
            () => ShellShutdownWorkflow?.IsClosingOrClosed == true);
        ProgressHub.AttachChartInfoBackfillProgressSource(DispatchMainChartListAction);
        ProgressHub.AttachScoreViewerRegistrationProgressSource(ScoreViewerRegistration, uiScheduler);
        PlayHistory.SortChanged += PlayHistorySortChanged;
        PlayHistory.SortRefreshRequested += ChartListOwnerSortRefreshRequested;
        PlayHistory.RestoreDisplayTargetIdentity(playHistoryDisplaySettingsStore.SelectedDisplayTargetIdentity);
        PlayHistory.RefreshDisplayTargetSetsFromSettings(
            playHistoryDisplaySettingsStore.DisplayTargetSetsJson,
            queueRefreshWhenSelectionChanges: false);
        SettingDialog = applicationComposition.CreateSettingDialogViewModel(
            statePort: this,
            workspacePort: PlaylistWorkspace,
            customFolderOutputPort: PlaylistWorkspace,
            playHistoryPort: PlayHistory,
            searchRootRuntimePort: LibraryFolderTree,
            playerFactoryPort: applicationComposition,
            playbackRuntimePort: PlaybackPanel,
            lr2SongDbSyncWorkflow: Lr2SongDbSyncWorkflow,
            requestOperationModeRestart: ShellShutdownWorkflow.RequestOperationModeRestartAsync);
        startupSortCachePrewarmPriority = applicationComposition.SettingsEditSession.Values.StartupSortCachePrewarmPriority;
    }

    private void MainChartListSortRequested(object sender, MainChartListSortRequestedEventArgs request)
    {
        if (request.Target == MainChartListSortTarget.PlayHistory)
        {
            PlayHistory.QueueSort(request);
        }
        else if (!PlaylistWorkspace.TryRequestPlaylistDetailSort(request.ColumnName, request.Direction))
        {
            regularChartListOwner.QueueSort(request, appliedNavigation);
        }
    }

    private void MainChartListCellEditBeginningRequested(object sender, MainChartListCellEditBeginningEventArgs request)
    {
        MainChartListCellEditContext context = request.Context;
        if (string.IsNullOrWhiteSpace(context.PropertyName))
        {
            return;
        }
        if (context.Row is PlaylistDetailRow)
        {
            request.Accepted = PlaylistWorkspace.CanBeginDetailEdit(context);
            return;
        }
        request.Accepted = regularChartListOwner.CanBeginCellEdit(context);
    }

    private void MainChartListCellEditStarted(object sender, MainChartListCellEditContext context)
    {
        if (context.Row is PlaylistDetailRow)
        {
            PlaylistWorkspace.BeginDetailEdit(context);
        }
    }

    /// <summary>UIの既存操作が開始した同じTaskを、再実行権限なしで通知します。</summary>
    internal event Action<ScenarioUiOperationInput, Task> ScenarioOperationStarted;

    /// <summary>通常動作では観測専用snapshotを生成しません。</summary>
    internal bool HasScenarioOperationObservers => ScenarioOperationStarted != null;

    /// <summary>任意観測者の失敗を業務Taskへ混入させません。</summary>
    internal void PublishScenarioOperation(ScenarioUiOperationInput input, Task operation)
    {
        if (input == null || ScenarioOperationStarted == null) { return; }
        foreach (Action<ScenarioUiOperationInput, Task> observer in ScenarioOperationStarted.GetInvocationList())
        {
            try { observer(input, operation); }
            catch (Exception failure) { Task.FromException(failure).ObserveFault("scenarioOperationObserver"); }
        }
    }

    private void MainChartListCellEditEndedRequested(object sender, MainChartListCellEditEndedEventArgs request)
    {
        MainChartListCellEditContext context = request.Context;
        if (context.Row is PlaylistDetailRow)
        {
            ScenarioUiOperationInput input = ScenarioOperationStarted == null ? null : ScenarioUiOperationInput.Capture(this, "cell-edit", [context.Row], edit: request);
            Task operation = PlaylistWorkspace.CompleteDetailEdit(request);
            PublishScenarioOperation(input, operation);
            operation.ObserveFault("playlistDetailCellEditCommit");
            return;
        }
        ScenarioUiOperationInput regularInput = ScenarioOperationStarted == null ? null : ScenarioUiOperationInput.Capture(this, "cell-edit", [context.Row], edit: request);
        Task regularOperation = regularChartListOwner.CompleteCellEdit(request);
        PublishScenarioOperation(regularInput, regularOperation);
        regularOperation.ObserveFault("regularChartListCellEditCommit");
    }

    /// <summary>一回取得した同じ確定batchを、workspaceと通常一覧の既存接続へ渡します。</summary>
    private void RegularChartListOwnerNormalLibraryRefreshApplied(
        object sender,
        NormalLibraryRefreshAppliedEventArgs request)
    {
        if (request?.NotificationBatch?.HasRefreshNotification != true)
        {
            return;
        }


        PlaylistWorkspace.ApplyLibraryChanges(files, request.NotificationBatch);
        bool refreshPlayHistory = PlayHistory.ApplyLibraryChanges(request.NotificationBatch);
        MainViewRefreshAction action = PlayHistory.IsViewActive
            ? (refreshPlayHistory ? MainViewRefreshAction.Refresh : MainViewRefreshAction.RefreshDisplay)
            : regularChartListOwner.ApplyNotificationPresentation(
                files, request.NotificationBatch, treeViewFilterTypeSelected,
                treeViewFilterParameterSelected as ChartPackage, ChartFilters.CaptureSnapshot(), PlaylistWorkspace.IsPlaylistDetailViewActive);
        if (refreshPlayHistory || action == MainViewRefreshAction.Refresh)
        {
            if (TrySuppress(UiRefreshChannel.LibraryMainView)) { return; }
            if (!refreshPlayHistory && request.NotificationBatch.HasEffect(LibraryChartRefreshEffects.SourceChanged))
            {
                RefreshNormalLibraryAfterSourceChanged(request.Reason);
            }
            else
            {
                RefreshLibraryMainViewForCurrentFilter();
            }
        }
    }

    private void RegularChartListOwnerTreeNavigationPresentationRequested(
        object sender,
        RegularChartTreeNavigationPresentationRequestedEventArgs request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        if (!regularChartListOwner.IsCurrentNavigation(request.Navigation)) { return; }
        if (request.KeywordPresentationRefreshRequired)
        {
            UpdateChartKeywordSearchContext();
        }
        request.Presentation = RefreshChartRowsViewCaptured(request.RefreshMode, navigation: request.Navigation);
    }

    /// <summary>完成通知を受けた時点の有効な重複選択を表示します。表示と失敗通知の終端は一覧の所有者が回収します。</summary>
    private void RegularChartListOwnerDuplicateDataReady(object sender, RegularDuplicateDataReadyEventArgs ready)
    {
        if (!ReferenceEquals(ready.Library, files) || !ready.Input.IsCurrent) { return; }
        RegularChartNavigationRequest navigation = regularChartListOwner.CaptureNavigation();
        if (navigation?.DuplicateContext == null || !regularChartListOwner.IsCurrentNavigation(navigation)) { return; }
        regularChartListOwner.PresentDuplicateData(() => RefreshChartRowsViewCaptured(
            ReferenceEquals(appliedNavigation, navigation) ? MainViewUpdateMode.TreeViewFilterNotChanged : MainViewUpdateMode.DuplicateFilterSelected,
            navigation.DuplicateContext, navigation: navigation, duplicateInput: ready.Input), FileDbMutationDialogs);
    }

    private void RegularChartListOwnerMaintenanceNavigationPresentationRequested(
        object sender,
        RegularChartMaintenanceNavigationPresentationRequestedEventArgs request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        if (!regularChartListOwner.IsCurrentNavigation(request.Navigation)) { return; }
        if (request.KeywordPresentationRefreshRequired)
        {
            UpdateChartKeywordSearchContext();
        }
        if (request.Mode == MainViewUpdateMode.DuplicateFilterSelected
            || request.Mode == MainViewUpdateMode.ScoreViewerUnregisteredFilterSelected && !request.RefreshRequested)
        {
            SetTreeViewFilterSelection(request.Mode, request.Parameter, request.Navigation);
            UpdateChartKeywordSearchContext();
        }
        if (request.RefreshRequested)
        {
            request.Presentation = RefreshChartRowsViewCaptured(request.Mode, request.Parameter, navigation: request.Navigation);
        }
    }

    private void RegularChartListOwnerInstallNavigationPresentationRequested(
        object sender,
        RegularChartInstallNavigationPresentationRequestedEventArgs request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        if (!regularChartListOwner.IsCurrentNavigation(request.Navigation)) { return; }
        if (request.KeywordPresentationRefreshRequired)
        {
            UpdateChartKeywordSearchContext();
        }
        request.Presentation = RefreshChartRowsViewCaptured(request.Mode, request.Parameter, navigation: request.Navigation);
    }

    /// <summary>実ツリー選択が開始した詳細表示Taskと要求版を読取り専用で通知します。</summary>
    internal event Action<int, Task> PlaylistDetailSelectionStarted;

    private void PlaylistWorkspaceTreeSelectionActivated(
        object sender,
        PlaylistTreeSelectionActivatedEventArgs request)
    {
        if (request == null)
        {
            return;
        }
        if (!regularChartListOwner.IsCurrentNavigation(request.Navigation)) { return; }
        if (request.IsSummary)
        {
            regularChartListOwner.PrepareForMainViewRefresh();
            SetTreeViewFilterSelection(MainViewUpdateMode.PlaylistFilterSelected, null, request.Navigation);
            PlayHistory.ClearSummaryPresentation();
            if (request.SummaryModeChanged)
            {
                UpdateChartKeywordSearchContext();
            }
            return;
        }
        PlaylistDetailSelection selection = request.Detail;
        if (request.SummaryModeChanged)
        {
            UpdateChartKeywordSearchContext();
        }
        Task presentation = RefreshChartRowsViewCaptured(
            selection.Filter == PlaylistDetailFilter.PlaylistNotOwnedFilterSelected
                ? MainViewUpdateMode.PlaylistNotOwnedFilterSelected
                : MainViewUpdateMode.PlaylistFilterSelected,
            selection, navigation: request.Navigation);
        Action<int, Task> observers = PlaylistDetailSelectionStarted;
        if (observers != null)
        {
            int version;
            lock (PlaylistWorkspace.DetailBuildState.SyncRoot) { version = PlaylistWorkspace.DetailBuildState.RequestVersion; }
            foreach (Action<int, Task> observer in observers.GetInvocationList())
            {
                try { observer(version, presentation); }
                catch (Exception failure) { Task.FromException(failure).ObserveFault("playlistDetailSelectionObserver"); }
            }
        }
    }

    private void PlaylistWorkspacePlaylistDetailReloadRefreshRequested(object sender, EventArgs e)
    {
        InvokeMainChartListPresentationAction(
            () =>
            {
                if (PlaylistWorkspace.ShouldRefreshPlaylistDetailAfterReload(treeViewFilterTypeSelected))
                {
                    RefreshChartRowsView(MainViewUpdateMode.TreeViewFilterNotChanged);
                }
            });
    }

    private void RegularChartListOwnerSortChanged(object sender, MainChartListSortRequestedEventArgs request)
    {
        if (!regularChartListOwner.IsCurrentNavigation(appliedNavigation)) { return; }
        if (MainChartList.CurrentOperationContext.OperationSection != MainViewOperationSection.PlayHistory && !IsPlaylistDetailWorkflowActive)
        {
            SyncMainChartListSortPresentation();
        }
    }

    private void PlayHistorySortChanged(object sender, MainChartListSortRequestedEventArgs request)
    {
        if (MainChartList.CurrentOperationContext.OperationSection == MainViewOperationSection.PlayHistory)
        {
            SyncMainChartListSortPresentation();
        }
    }

    private void PlayHistoryPeriodRequestActivated(
        object sender,
        PlayHistoryViewRequestActivatedEventArgs eventArgs)
    {
        PlayHistoryViewRequest request = eventArgs?.Request;
        if (request == null)
        {
            return;
        }

        RegularChartNavigationRequest navigation = regularChartListOwner.AcceptNavigation();
        PlaylistWorkspace.RequestPlaylistSummaryMode(enabled: false);
        PlaylistWorkspace.ClearPlaylistDetailSelection();
        lock (playHistoryViewRequestLock)
        {
            treeViewFilterTypeSelected = MainViewUpdateMode.PlayHistorySelected;
            treeViewFilterParameterSelected = null;
            appliedNavigation = navigation;
        }
        MainChartList.SetScoreViewerViewSelected(false);
        DuplicateMergeCandidateList.SetTreeSelected(false);
        SplitPlacementMergeCandidateList.SetTreeSelected(false);
        AudioDuplicateCandidateList.SetTreeSelected(false);
        RaiseDisplayedCandidateListChanged();

        var refresh = Task.Run(() => RefreshChartRowsViewCaptured(MainViewUpdateMode.PlayHistorySelected, request, navigation: navigation));
        refresh.ObserveFault("playHistoryPeriodSelect");
        PlayHistory.NotifyViewRefreshStarted(request, refresh);
    }

    private void RegularChartListOwnerSortRefreshRequested(object sender, RegularChartSortRefreshRequestedEventArgs request)
    {
        if (regularChartListOwner.IsCurrentSortRequest(request)
            && (ReferenceEquals(request.Navigation, appliedNavigation) && regularChartListOwner.IsCurrentNavigation(request.Navigation))
            && MainChartList.CurrentOperationContext.OperationSection != MainViewOperationSection.PlayHistory
            && !IsPlaylistDetailWorkflowActive)
        {
            request.Presentation = RefreshChartRowsViewCaptured(MainViewUpdateMode.SortUpdated,
                expectedSortTarget: MainChartListSortTarget.Regular, navigation: request.Navigation);
        }
    }

    private void ChartListOwnerSortRefreshRequested(object sender, MainChartListSortRequestedEventArgs request)
    {
        if (PlayHistory.IsCurrentSortRequest(request)
            && MainChartList.CurrentOperationContext.OperationSection == MainViewOperationSection.PlayHistory)
        {
            RefreshChartRowsView(MainViewUpdateMode.SortUpdated, expectedSortTarget: request.Target);
        }
    }

    private void DispatchMainChartListAction(Action action)
    {
        DispatchUiAction(action);
    }

    private void QueueMainChartListAction(Action action)
    {
        if (action == null)
        {
            return;
        }

        IUiScheduledOperation operation = uiScheduler.Schedule(action);
        if (operation == null || !operation.IsAccepted)
        {
            throw new InvalidOperationException(
                "Playlist catalog notification could not be queued."
                + (string.IsNullOrWhiteSpace(operation?.RejectionReason)
                    ? string.Empty
                    : " reason=" + operation.RejectionReason));
        }
    }

    private Task DispatchShellShutdownActionAsync(Func<Task> action)
    {
        if (action == null)
        {
            throw new ArgumentNullException(nameof(action));
        }

        if (uiScheduler.CanExecuteInline)
        {
            return action();
        }
        if (!uiScheduler.IsAvailable)
        {
            return Task.FromException(new InvalidOperationException("The UI dispatcher is shutting down."));
        }
        return uiScheduler.InvokeAsync(action, UiSchedulePriority.Normal);
    }

    private void DispatchMainChartListPresentationAction(Action action)
    {
        InvokeMainChartListPresentationAction(action);
    }

    private Task ApplyMainChartListPresentationActionAsync(Action action)
    {
        if (!InvokeMainChartListPresentationAction(action))
        {
            return Task.FromException(
                new InvalidOperationException("The UI dispatcher is shutting down."));
        }
        return Task.CompletedTask;
    }

    private bool InvokeMainChartListPresentationAction(Action action)
    {
        if (action == null)
        {
            throw new ArgumentNullException(nameof(action));
        }

        if (uiScheduler.CanExecuteInline)
        {
            action();
            return true;
        }
        if (!uiScheduler.IsAvailable)
        {
            return false;
        }

        try
        {
            uiScheduler.Invoke(action, UiSchedulePriority.Normal);
            return true;
        }
        catch (InvalidOperationException) when (!uiScheduler.IsAvailable)
        {
            return false;
        }
        catch (OperationCanceledException) when (!uiScheduler.IsAvailable)
        {
            return false;
        }
    }

    private void PlaylistWorkspacePlaylistDetailSortChanged(
        object sender,
        MainChartListSortRequestedEventArgs request)
    {
        if (!regularChartListOwner.IsCurrentNavigation(appliedNavigation)) { return; }
        if (!IsPlaylistDetailWorkflowActive
            || !PlaylistWorkspace.IsCurrentPlaylistDetailSortRequest(request))
        {
            return;
        }

        MainChartList.SetSortPresentation(
            CreateMainChartListSortPresentation(PlaylistWorkspace.CapturePlaylistDetailSortParameters()),
            MainChartListSortTarget.Regular);
        RefreshChartRowsView(MainViewUpdateMode.SortUpdated, expectedSortTarget: MainChartListSortTarget.Regular);
    }

    private void PlaylistWorkspacePlaylistDetailFilterChanged(
        object sender,
        PlaylistDetailFilterChangedEventArgs request)
    {
        if (!regularChartListOwner.IsCurrentNavigation(appliedNavigation)) { return; }
        if (!IsPlaylistDetailWorkflowActive
            || !PlaylistWorkspace.IsCurrentPlaylistDetailFilterRequest(request))
        {
            return;
        }

        RefreshChartRowsView(request.UpdateMode);
    }


    private void StartupProgressWorkflowOwnerPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e?.PropertyName == nameof(StartupProgressWorkflowOwner.IsStartupUiInteractionBlocked)
            || e.PropertyName == nameof(StartupProgressWorkflowOwner.IsOperationActive)
            || e.PropertyName == nameof(StartupProgressWorkflowOwner.IsFailed)
            || e.PropertyName == nameof(StartupProgressWorkflowOwner.IsRetryableFailure))
        {
            RaisePropertyChanged(nameof(IsLibraryOperationInProgress));
            RaiseLibraryOperationAvailabilityChanged();
        }
    }

    private void UpdateLr2SongDbSyncRuntimeStatus(Lr2SongDbSyncStatusSnapshot snapshot)
    {
        ProgressHub.UpdateLr2SongDbSyncStatus(
            Lr2SongDbSyncStatusMapper.Create(snapshot, DateTime.Now, files?.Lr2Synchronization.ProgressRequest));
    }

    private static void LogShutdown(string message)
    {
        string line = "shutdown " + (message ?? string.Empty);
        NLogWrapper.FileLogger?.Info(line);
        if (installPerformanceLoggingEnabled)
        {
            installPerformanceLogger.Info(line);
        }
    }

    private static void LogShutdownWarning(string message)
    {
        string line = "shutdown " + (message ?? string.Empty);
        NLogWrapper.FileLogger?.Warn(line);
        if (installPerformanceLoggingEnabled)
        {
            installPerformanceLogger.Warn(line);
        }
    }

    private static string FormatTextForLog(string value)
    {
        return (value ?? string.Empty).Replace(Environment.NewLine, " | ");
    }

    private static string FormatBool(bool value)
    {
        return value.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// 対象解決前にPを非待機取得し、DB一覧・必須項目読込み・外部同期・出力と参照公開の実終端を同じ権限で待ちます。
    /// 対象ごとの保存済みサマリーは全件の終端を待たずに公開し、操作全体の受付・進捗・必須処理の寿命とは分離します。
    /// 競合要求はBusyとして未開始で終了し、予約・再実行しません。
    /// </summary>
    internal async Task ReloadTablesAsync()
    {
        if (!initializationCompleted || IsRequiredInitializationShutdownRequested) { return; }
        if (!tables.TryEnterPlaylistMutation(out IDisposable admission))
        {
            if (!IsRequiredInitializationShutdownRequested) { await FileDbMutationDialogs.ShowMessageAsync(UiMessageRequest.CreateWarning(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy, BeMusicSeeker.Properties.Resources.Warning)); }
            return;
        }
        StartupInitializationResult result = null;
        // 取込み中に集まった通知は、Pを解放した後にまとめて表示を依頼します。
        await PlaylistWorkspace.RunWithPlaylistOperationNotificationsAsync(async () =>
        {
            using (admission)
            using (LibraryFileMutationCapability authority = tables.CreatePlaylistMutationCapability(admission))
            {
                await _semaphore.WaitAsync();
                long operationToken = startupProgressWorkflowOwner.StartStartupProgressOperation(StartupProgressOperationKind.ReloadTables);
                BeginUiUpdateSuppression(UiRefreshChannel.LibraryMainView);
                try
                {
                    await PlaylistTablesReloadWorkflow.ReloadAsync(new(operationToken, authority)).LoggingAndPropagate("ReloadTables");
                    await tables.ApplyRequiredLibraryReferencesAsync();
                    result = new(StartupInitializationOutcome.Succeeded, GetStartupSettingsSnapshot(), operationToken,
                        OperationKind: StartupProgressOperationKind.ReloadTables);
                }
                catch (Exception failure) { result = CreateLimitedInitializationFailure(operationToken, StartupProgressOperationKind.ReloadTables, failure); }
                finally { EndUiUpdateSuppression(scheduleFlush: false); _semaphore.Release(); }
            }
        }, "reload tables notification");
        await CompleteLimitedInitializationAsync(result);
    }

    /// <summary>スコアのみの明示要求をLで受け付け、受付外で必要表示を完了します。ファイル・表・hostを再初期化しません。</summary>
    internal Task ReloadScoresOnlyAsync()
        => RunLibraryInputOperationAsync(ReloadScoresOnlyUnderAdmissionAsync, "ReloadScoresOnly");

    /// <summary>保存スコアと投影を同じL権限で終え、表示と順位後続に必要な結果を局所で返します。</summary>
    private async Task<StartupInitializationResult> ReloadScoresOnlyUnderAdmissionAsync(LibraryFileMutationCapability capability)
    {
        if (!initializationStatePort.IsInitializationCompleted) { return null; }
        await _semaphore.WaitAsync();
        long operationToken = startupProgressWorkflowOwner.StartStartupProgressOperation(StartupProgressOperationKind.ScoreOnly);
        BeginUiUpdateSuppression(UiRefreshChannel.LibraryMainView);
        ScoreAdoptionNotification scoreNotification = null;
        try
        {
            LibraryFileInitializationResult result = await Task.Run(() => files.InitializeScoresOnlyUnderAdmission(capability,
                new(startupBackgroundTaskScheduler.CurrentGeneration, operationToken, "score_only", operationToken), notification => scoreNotification = notification));
            PublishLatestLr2PlayHistorySchemaStatusSnapshotFromLibrary();
            return new(StartupInitializationOutcome.Succeeded, GetStartupSettingsSnapshot(), operationToken,
                RequiredResult: new(result, null), OperationKind: StartupProgressOperationKind.ScoreOnly, ScoreNotification: scoreNotification);
        }
        catch (Exception failure) { return CreateLimitedInitializationFailure(operationToken, StartupProgressOperationKind.ScoreOnly, failure) with { ScoreNotification = scoreNotification }; }
        finally { EndUiUpdateSuppression(scheduleFlush: false); _semaphore.Release(); }
    }

    /// <summary>差分再読込みの停止・変更・必要参照までL/Pを所有し、受付外で表示と失敗通知を終えます。未受理ならnull、受理済みなら実終端結果を返します。</summary>
    internal Task<StartupInitializationResult> ReloadFileDiffAsync()
        => RunLibraryInputOperationAsync(capability => ReloadFileDiffUnderAdmissionAsync(capability), "ReloadFileDiff", requiresPlaylist: true);

    /// <summary>有限の入力変更を非待機で受け付け、局所結果を親解放後の同じ必須UI終端へ渡します。</summary>
    private async Task<StartupInitializationResult> RunLibraryInputOperationAsync(Func<LibraryFileMutationCapability, Task<StartupInitializationResult>> operation, string routeName, bool requiresPlaylist = false)
    {
        if (!initializationStatePort.IsInitializationCompleted || IsRequiredInitializationShutdownRequested) { return null; }
        if (!chartFileOperations.TryEnter(out IDisposable lease))
        {
            if (!IsRequiredInitializationShutdownRequested) { await FileDbMutationDialogs.ShowMessageAsync(UiMessageRequest.CreateWarning(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy, BeMusicSeeker.Properties.Resources.Warning)); }
            return null;
        }
        IDisposable playlistLease = null;
        if (requiresPlaylist && !applicationComposition.PlaylistOperationAdmission.TryEnter(out playlistLease))
        {
            lease.Dispose();
            if (!IsRequiredInitializationShutdownRequested) { await FileDbMutationDialogs.ShowMessageAsync(UiMessageRequest.CreateWarning(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy, BeMusicSeeker.Properties.Resources.Warning)); }
            return null;
        }
        StartupInitializationResult result;
        using (lease)
        using (playlistLease)
        using (LibraryFileMutationCapability playlistCapability = (playlistLease as LibraryFileMutationLease)?.CreateMutationCapability())
        using (LibraryFileMutationCapability original = chartFileOperations.CreateMutationCapability(lease))
        using (LibraryFileMutationCapability capability = original.WithPlaylistCapability(playlistCapability))
        {
            result = await operation(capability);
        }
        return await CompleteLimitedInitializationAsync(result, routeName);
    }

    /// <summary>親解放済みの限定操作を完了し、実失敗を既存警告のあと元例外として返します。</summary>
    private async Task<StartupInitializationResult> CompleteLimitedInitializationAsync(StartupInitializationResult result, string routeName = "ReloadTables")
    {
        if (result == null) { return null; }
        result = await CompleteRequiredInitializationAfterAdmissionAsync(result);
        if (result.Failure is LibraryDirectoryPreflightException directoryFailure)
        {
            await PresentLibraryDirectoryWarningAsync(directoryFailure, LibraryDirectoryWarningPhase.Late, routeName + " directory preflight warning");
        }
        if (result.Failure != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(result.Failure).Throw(); }
        return result;
    }

    /// <summary>限定操作の実失敗を設定不備と区別します。終了による取消だけは終了結果へ返し、継続可否は既存の管理状態へ委ねます。</summary>
    private StartupInitializationResult CreateLimitedInitializationFailure(long operationToken, StartupProgressOperationKind kind, Exception failure)
        => failure is OperationCanceledException && IsRequiredInitializationShutdownRequested
            ? new(StartupInitializationOutcome.ShutdownRequested, GetStartupSettingsSnapshot(), operationToken, OperationKind: kind)
            : new(StartupInitializationOutcome.OperationFailed, GetStartupSettingsSnapshot(), operationToken, Failure: failure, OperationKind: kind);

    /// <summary>同じL/Pで差分と必要LR2・保存済み表参照を終え、実表示前の結果を返します。</summary>
    private async Task<StartupInitializationResult> ReloadFileDiffUnderAdmissionAsync(LibraryFileMutationCapability capability, Lr2SearchRootSnapshot searchRoots = null)
    {
        if (!initializationStatePort.IsInitializationCompleted) { return null; }
        await PlaybackPanel.StopPlaybackForMutationAsync();
        await _semaphore.WaitAsync();
        long operationToken = startupProgressWorkflowOwner.StartStartupProgressOperation(StartupProgressOperationKind.ReloadFileDiff);
        BeginUiUpdateSuppression(UiRefreshChannel.LibraryMainView | UiRefreshChannel.LibraryFolderTree | UiRefreshChannel.InstallTree | UiRefreshChannel.DuplicateTree);
        var scanWarnings = new ConcurrentDictionary<LibraryScanWarningKind, LibraryScanWarning>();
        IReadOnlyList<UiMessageRequest> CaptureNotifications() => Array.AsReadOnly(scanWarnings.Values.OrderBy(warning => warning.Kind)
            .Select(StartupLibraryInitializationWorkflowOwner.CreateScanWarningNotification).ToArray());
        StartupInitializationResult operationResult;
        try
        {
            LibraryFileInitializationResult result = await FileDiffReloadWorkflow.ReloadAsync(new("ReloadFileDiff", capability,
                warning => scanWarnings.TryAdd(warning.Kind, warning), searchRoots)).LoggingAndPropagate("ReloadFileDiff");
            operationResult = new(StartupInitializationOutcome.Succeeded, GetStartupSettingsSnapshot(), operationToken,
                RequiredResult: new(result, null, CatalogConvergenceReady: result.CatalogFullyApplied), OperationKind: StartupProgressOperationKind.ReloadFileDiff, BackupNotifications: CaptureNotifications());
        }
        catch (Exception failure) { operationResult = CreateLimitedInitializationFailure(operationToken, StartupProgressOperationKind.ReloadFileDiff, failure) with { BackupNotifications = CaptureNotifications() }; }
        finally { EndUiUpdateSuppression(scheduleFlush: false); _semaphore.Release(); }
        return await CompleteAcceptedDuplicateInputAsync(operationResult, capability);
    }

    /// <summary>修復候補の読取り前にL/Pを事前検査し、確認中は予約せず、実受付後の全再初期化と解放後の通知・後続を終えます。</summary>
    internal async Task ReinitializeLibraryAsync()
    {
        if (IsRequiredInitializationShutdownRequested || !initializationCompleted) { return; }
        if (!chartFileOperations.CanEnter || !applicationComposition.PlaylistOperationAdmission.CanEnter)
        {
            await FileDbMutationDialogs.ShowMessageAsync(UiMessageRequest.CreateWarning(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy, BeMusicSeeker.Properties.Resources.Warning));
            return;
        }
        LeapYearFolderRepairNotification notification = null;
        LeapYearFolderRepairApproval approval = await startupLibraryInitializationWorkflowOwner.PrepareLeapYearFolderRepairAsync(
            files.InitializationSongDbPath, files.InitializationLr2TableNormalizationRoot, FileDbMutationDialogs, () => IsRequiredInitializationShutdownRequested);
        await RunLibraryInputOperationAsync(async capability =>
        {
            StartupInitializationResult result = await ReinitializeLibraryUnderAdmissionAsync(capability, approval, value => notification = value);
            return result with { RepairNotification = notification };
        }, "FullReinitialize", requiresPlaylist: true);
    }

    /// <summary>既存組の保存データ・全差分・必須出力を親受付内で終え、選択した段階の変更不能な結果を返します。</summary>
    private async Task<StartupInitializationResult> ReinitializeLibraryUnderAdmissionAsync(LibraryFileMutationCapability capability, LeapYearFolderRepairApproval approval,
        Action<LeapYearFolderRepairNotification> repairNotificationObserver)
    {
        await PlaybackPanel.StopPlaybackForMutationAsync();
        await _semaphore.WaitAsync();
        long operationToken = startupProgressWorkflowOwner.StartStartupProgressOperation(StartupProgressOperationKind.FullReinitialize);
        startupProgressWorkflowOwner.SetStartupUiInteractionBlocked(true);
        var scanWarnings = new ConcurrentDictionary<LibraryScanWarningKind, LibraryScanWarning>();
        IReadOnlyList<UiMessageRequest> CaptureNotifications() => Array.AsReadOnly(scanWarnings.Values.OrderBy(warning => warning.Kind)
            .Select(StartupLibraryInitializationWorkflowOwner.CreateScanWarningNotification).ToArray());
        ScoreAdoptionNotification scoreNotification = null;
        StartupInitializationResult operationResult;
        try
        {
            BeginUiUpdateSuppression(UiRefreshChannel.LibraryMainView | UiRefreshChannel.LibraryFolderTree | UiRefreshChannel.InstallTree
                | UiRefreshChannel.PlaylistTree | UiRefreshChannel.DuplicateTree);
            StartupRequiredInitializationResult required = await startupLibraryInitializationWorkflowOwner.ReinitializeAsync(files, tables, capability, FileDbMutationDialogs,
                new(startupBackgroundTaskScheduler.CurrentGeneration, operationToken, "reinitialize", operationToken), approval, repairNotificationObserver, warning => scanWarnings.TryAdd(warning.Kind, warning), notification => scoreNotification = notification, () => IsRequiredInitializationShutdownRequested);
            if (required.ExitRequested)
            {
                return new(StartupInitializationOutcome.ExitRequested, GetStartupSettingsSnapshot(), operationToken,
                    RequiredResult: required, OperationKind: StartupProgressOperationKind.FullReinitialize, ScoreNotification: scoreNotification);
            }
            startupReadyDataReached = true;
            operationResult = new(StartupInitializationOutcome.Succeeded, GetStartupSettingsSnapshot(), operationToken,
                RequiredResult: required, OperationKind: StartupProgressOperationKind.FullReinitialize, BackupNotifications: CaptureNotifications(), ScoreNotification: scoreNotification);
        }
        catch (Exception failure) { operationResult = CreateLimitedInitializationFailure(operationToken, StartupProgressOperationKind.FullReinitialize, failure) with { BackupNotifications = CaptureNotifications(), ScoreNotification = scoreNotification }; }
        finally
        {
            EndUiUpdateSuppression(scheduleFlush: false);
            _semaphore.Release();
            startupProgressWorkflowOwner.MarkStartupProgressFailureCleanupComplete(operationToken);
        }
        return await CompleteAcceptedDuplicateInputAsync(operationResult, capability);
    }

    /// <summary>親受付の存続中に必要な重複データを準備し、先行する変更の失敗結果も保持します。</summary>
    private async Task<StartupInitializationResult> CompleteAcceptedDuplicateInputAsync(
        StartupInitializationResult result, LibraryFileMutationCapability capability)
    {
        try
        {
            if (files != null) { await files.CompleteAcceptedDuplicateDataAsync(capability); }
            return result;
        }
        catch (Exception failure)
        {
            return result with
            {
                Outcome = StartupInitializationOutcome.OperationFailed,
                Failure = result.Failure == null ? failure : new AggregateException(result.Failure, failure)
            };
        }
    }

    private Lr2ConfigOwner CreateLR2PlayerConfig(StartupSettingsSnapshot startupSettings)
    {
        if (startupSettings.OperationModeLR2DB && lr2config != null)
        {
            return lr2config;
        }
        return applicationComposition.ResolveLr2Config(startupSettings.LR2ConfigXmlPath);
    }

    /// <summary>
    /// 起動・受理済み再構築の共通受付を取得または借用してライブラリを画面の各管理主体へ接続し、
    /// 一時導入試聴の参照交換にも同ownerの生存権限を渡します。
    /// </summary>
    /// <param name="library">今回構築した非nullのライブラリ。</param>
    /// <param name="capability">必須手続きの受付から得た権限。本番の起動・再構築では常に渡します。nullは受付を持たない直接の接続で、非待機取得します。</param>
    void IStartupLibraryApplicationPort.AttachStartupLibrary(BMSLibrary library, LibraryFileMutationCapability capability)
    {
        if (library == null)
        {
            throw new ArgumentNullException(nameof(library));
        }

        IDisposable operationGate = capability == null ? null : chartFileOperations.Borrow(capability);
        if (operationGate == null && !chartFileOperations.TryEnter(out operationGate))
        {
            // 本番の起動・再構築は必須手続きの受付を取得した権限を必ず渡すため、ここへは到達しない不変条件の診断です。
            // 利用者への使用中の案内は受付の取得側（Warn_LibraryOperationBusy）が担うため、表示リソースにしません。
            throw new InvalidOperationException("A chart-file operation is already active during startup attachment.");
        }
        using (operationGate)
        {
            using LibraryFileMutationCapability attachmentCapability = chartFileOperations.CreateMutationCapability(operationGate);
            files = library;
            ShellShutdownWorkflow.AttachLibrary(files);
            PackageInstallWorkflow.AttachLibrary(files);
            MaintenanceRescanWorkflow.AttachLibrary(files);
            FolderAutoRenameWorkflow.AttachLibrary(files);
            regularChartListOwner.AttachNormalLibraryRefreshSource(files);
            DuplicateMergeCandidateList.AttachLibrary(files);
            SplitPlacementMergeCandidateList.AttachLibrary(files);
            AudioDuplicateCandidateList.AttachLibrary(files);
            PlaybackPanel.AttachLibrary(files, attachmentCapability);
        }
    }

    void IStartupLibraryApplicationPort.AttachStartupServices(StartupLibraryServices services)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        files = services.Library;
        tables = services.Playlist;
        files.StartupBackgroundTaskScheduler = (name, reason, dependency, work) => startupBackgroundTaskScheduler.Queue(name, reason, dependency, work);
        files.StartupBackgroundTaskReporter = startupBackgroundTaskScheduler.Report;
        files.StartupExecutionProgressReporterFactory = startupBackgroundTaskScheduler.CaptureExecutionProgressReporter;
        files.StartupProgressRequestFactory = startupBackgroundTaskScheduler.CaptureProgressRequest;
        files.StartupRequestProgressReporter = startupBackgroundTaskScheduler.ReportRequestProgress;
        files.AttachStartupRequestProgressSources();
        files.StartupBackgroundWorkSnapshotProvider = startupBackgroundTaskScheduler.CaptureWorkSnapshot;
        tables.StartupBackgroundTaskScheduler = (name, reason, dependency, work) => startupBackgroundTaskScheduler.Queue(name, reason, dependency, work);
        tables.ProgressRequestFactory = startupBackgroundTaskScheduler.CaptureProgressRequest;
        tables.RequestProgressReporter = startupBackgroundTaskScheduler.ReportRequestProgress;
        tables.BmtOutput.ProgressRequestFactory = startupBackgroundTaskScheduler.CaptureProgressRequest;
        tables.BmtOutput.RequestProgressReporter = startupBackgroundTaskScheduler.ReportRequestProgress;
        tables.BmtOutput.ExportProgressReporter = PlaylistWorkspace.ReportPlaylistSyncProgress;
        tables.BmtOutput.FailureReporter = PlaylistWorkspace.ReportBmtOutputFailures;
        tables.CustomFolderOutputRepairProgressReporter = PlaylistWorkspace.ReportPlaylistSyncProgress;
        ShellShutdownWorkflow.AttachPlaylist(tables);
        PlaylistWorkspace.RefreshPlaylistTreeTables(tables, files);
        PlaylistWorkspace.SetDetailDataSource(
            applicationComposition.CreatePlaylistDetailDataSource(files, tables, MainChartList));
    }

    /// <summary>
    /// 起動処理を直列化し、設定画面への案内は排他とUI抑止の解放後に行います。
    /// </summary>
    /// <returns>必須処理とUIの適用に成功し、この操作の完了を公開した場合だけ true。任意の案内の表示成否は含みません。</returns>
    internal async Task<bool> InitializeAsync()
    {
        StartupInitializationResult result = await InitializeRenderedShellAsync();
        return result.IsCompletedSuccessfully;
    }

    /// <summary>実Windowの初期化と既存bool入口が共用する本番処理です。観測のため別の初期化を実行しません。</summary>
    private Task<StartupInitializationResult> InitializeRenderedShellAsync()
        => InitializeLibraryAsync(isNormalStartup: true);

    /// <summary>親L/P解放後の必須UIで実hostを接続する画面境界です。成功property通知を接続開始の根拠にしません。</summary>
    internal event Action RequiredStartupUiApplying;

    /// <summary>
    /// 採用済みスコアの取得失敗を、親L/P解放後にスコアの公開の後・失敗の終端や完了の前の位置で表示し、利用者の応答まで待ちます。
    /// 終了の要求の後は表示せず診断へ残します。表示の失敗は診断だけに残し、起動の結果と完了の公開を変えません。
    /// </summary>
    private async Task PresentScoreReadFailureAsync(BMSLibrary.OperationDialogMessage notice)
    {
        try
        {
            if (IsRequiredInitializationShutdownRequested)
            {
                NLogWrapper.FileLogger?.Warn("startup_score_read_failure_notice_skipped reason=shutdown_requested");
                return;
            }
            await FileDbMutationReport.ShowOperationMessagesAsync(FileDbMutationDialogs, [notice]);
        }
        catch (Exception failure)
        {
            FileDbMutationReport.LogNotificationFailure(failure);
        }
    }

    /// <summary>親L/P解放後に必須UI・hostを直接待ち、同じ操作の成功公開・解禁・任意登録閉鎖と開始を順に終えます。</summary>
    /// <remarks>ScoreOnlyはプレイリスト入力を変えないためURL補完を予約せず、起動・全再初期化等の既存契機を維持します。</remarks>
    private async Task<StartupInitializationResult> CompleteRequiredInitializationAfterAdmissionAsync(StartupInitializationResult result, bool isNormalStartup = false)
    {
        try
        {
            if (result == null) { return null; }
            if (result.Outcome == StartupInitializationOutcome.ExitRequested)
            {
                // 初期化自身の終端を待つshutdownをここでawaitしない。実L/P・gate・UI抑止は呼出元で解放済み。
                startupProgressWorkflowOwner.SetStartupUiInteractionBlocked(false);
                await ShellShutdownWorkflow.RequestInitializationExitAsync();
                return result;
            }
            ScoreAdoptionNotification scoreNotification = result.ScoreNotification;
            result = result with { ScoreNotification = null };
            scoreNotification?.Publication?.Invoke();
            if (scoreNotification?.ReadFailure != null)
            {
                await PresentScoreReadFailureAsync(scoreNotification.ReadFailure);
            }
            if (result.Failure != null)
            {
                CompleteStartupFailureAfterAdmission(result.OperationToken, result.Failure);
                await RefreshAfterLimitedFailureAsync(result);
                // 再表示を待つ間に終了や新しい操作が始まり得るため、案内と後続の開始はここで判定する。
                if (IsStartupCompletionTokenCurrent(result.OperationToken) && !IsRequiredInitializationShutdownRequested)
                {
                    MarkNonStartupBackgroundSchedulingComplete();
                    startupBackgroundTaskScheduler.Start();
                    try
                    {
                        await startupLibraryInitializationWorkflowOwner.PresentLeapYearFolderRepairAsync(result.RepairNotification, FileDbMutationDialogs,
                            () => IsRequiredInitializationShutdownRequested, () => IsStartupCompletionTokenCurrent(result.OperationToken));
                        await startupLibraryInitializationWorkflowOwner.PresentCompletionNotificationsAsync(null, false, false,
                            FileDbMutationDialogs, () => IsRequiredInitializationShutdownRequested, () => IsStartupCompletionTokenCurrent(result.OperationToken), result.BackupNotifications,
                            temporaryDirectoryResolution: applicationLifetime.GetTemporaryDirectoryResolutionAsync());
                    }
                    catch (Exception secondaryNotificationFailure) { ReportStartupLibraryInitializationFailurePresentationFailure(result.Failure, secondaryNotificationFailure); }
                }
                return result;
            }
            if (result.Outcome != StartupInitializationOutcome.Succeeded || result.CompletionPublished)
            {
                if (result.Outcome == StartupInitializationOutcome.SettingsRequired && IsStartupCompletionTokenCurrent(result.OperationToken)
                    && !IsRequiredInitializationShutdownRequested)
                {
                    startupProgressWorkflowOwner.SetStartupUiInteractionBlocked(false);
                    if (result.Deficiencies != null)
                    {
                        try { NLogWrapper.FileLogger?.Warn("startup_setting_validation_failed " + SettingsDeficiency.FormatDiagnostic(result.Deficiencies)); }
                        catch (Exception diagnosticFailure) { ReportStartupSettingsValidationNotificationFailure(diagnosticFailure); }
                        try
                        {
                            if (isNormalStartup && applicationLifetime.IsFirstStartup) { SettingDialog?.RequestInitialSetupLanguageDialog(); }
                            else
                            {
                                // 設定画面の案内欄と同じ一覧の行を添えます。
                                UiDialogResult warning = await FileDbMutationDialogs.ShowMessageAsync(new UiMessageRequest(
                                    SettingsDeficiency.FormatStartupWarning(result.Deficiencies), BeMusicSeeker.Properties.Resources.Warning,
                                    MessageBoxButton.OK, MessageBoxImage.Exclamation, MessageBoxResult.OK));
                                if (warning?.Status == UiDialogStatus.AppClosing && IsRequiredInitializationShutdownRequested) { throw new OperationCanceledException(); }
                                UiDialogRoute.ThrowIfNotShown(warning, "Startup settings validation notification");
                            }
                        }
                        catch (OperationCanceledException) when (IsRequiredInitializationShutdownRequested) { throw; }
                        catch (Exception validationNotificationFailure) { ReportStartupSettingsValidationNotificationFailure(validationNotificationFailure); }
                    }
                }
                return result;
            }
            ArgumentNullException.ThrowIfNull(result.Settings);
            if (IsRequiredInitializationShutdownRequested) { throw new OperationCanceledException(); }
            long operationToken = result.OperationToken;
            if (!IsStartupCompletionTokenCurrent(operationToken)) { return result; }
            await uiScheduler.InvokeAsync(() =>
            {
                if (IsRequiredInitializationShutdownRequested) { throw new OperationCanceledException(); }
                if (!IsStartupCompletionTokenCurrent(operationToken)) { return Task.CompletedTask; }
                return FlushRequiredUiRefreshAsync(GetRequiredUiRefreshChannels(result.OperationKind), operationToken, logReadiness: true);
            });
            if (IsRequiredInitializationShutdownRequested) { throw new OperationCanceledException(); }
            if (!IsStartupCompletionTokenCurrent(operationToken)) { return result; }
            if (result.OperationKind == StartupProgressOperationKind.Startup)
            {
                await uiScheduler.InvokeAsync(() =>
                {
                    if (IsRequiredInitializationShutdownRequested) { throw new OperationCanceledException(); }
                    if (IsStartupCompletionTokenCurrent(operationToken)) { RequiredStartupUiApplying?.Invoke(); }
                    return Task.CompletedTask;
                });
                if (IsRequiredInitializationShutdownRequested) { throw new OperationCanceledException(); }
                if (!IsStartupCompletionTokenCurrent(operationToken)) { return result; }
            }
            if (result.RequiredResult?.CatalogConvergenceReady == true) { files.MarkCatalogPathConvergenceCompleted(); }
            startupReadyUiReached = true;
            startupProgressWorkflowOwner.MarkStartupProgressPhaseCompleted(StartupProgressPhase.StartupReadyUi, operationToken);
            if (!IsStartupCompletionTokenCurrent(operationToken)) { return result; }
            startupReadyOperableReached = true;
            bool firstStartup = result.OperationKind == StartupProgressOperationKind.Startup && applicationLifetime.IsFirstStartup;
            if (firstStartup) { applicationLifetime.CompleteFirstStartup(); }
            initializationCompleted = true;
            hasActiveLibraryProfile = true;
            RaisePropertyChanged(nameof(IsInitializationCompleted));
            RaisePropertyChanged(nameof(HasActiveLibraryProfile));
            RaiseLibraryOperationAvailabilityChanged();
            result = result with { CompletionPublished = true };
            if (!IsStartupCompletionTokenCurrent(operationToken)) { return result; }
            lock (startupInitializationCompletionLock) { startupCompletionContinuationToken = operationToken; }
            startupProgressWorkflowOwner.CompleteRequiredInitialization(operationToken);
            if (!IsStartupCompletionTokenCurrent(operationToken)) { return result; }
            startupProgressWorkflowOwner.SetStartupUiInteractionBlocked(false);
            if (IsRequiredInitializationShutdownRequested) { return result; }
            if (!IsStartupCompletionTokenCurrent(operationToken)) { return result; }
            TryLogStartupReadyOperable(operationToken);
            long additionalGeneration = startupBackgroundTaskScheduler.CurrentGeneration;
            using (startupBackgroundTaskScheduler.BeginAdmissionScope(operationToken, additionalGeneration))
            {
                if (result.OperationKind is StartupProgressOperationKind.Startup or StartupProgressOperationKind.FullReinitialize)
                {
                    ProgressHub.BeginStartupBackgroundInitializationPresentation(operationToken, additionalGeneration);
                    startupBackgroundTaskScheduler.BeginAdditionalProgress(operationToken, additionalGeneration);
                }
                files.ScheduleInitializationFollowUp(result.RequiredResult?.FileResult.FollowUp, result.RequiredResult?.ChartInfo);
                if (result.OperationKind != StartupProgressOperationKind.ScoreOnly)
                {
                    tables.SchedulePlaylistUrlCompletionRefresh("initialization_completed");
                    PlaylistWorkspace.SchedulePlaylistLibraryIndexPrewarm("initialize_completed");
                }
                if (result.OperationKind is StartupProgressOperationKind.Startup or StartupProgressOperationKind.FullReinitialize)
                {
                    ScheduleStartupPostInitializationWarmup("required_ui_completed", operationToken);
                }
                if (result.OperationKind == StartupProgressOperationKind.Startup)
                {
                    // 未開始要求には取得資源がないため、終了受付はShellShutdownの通知でだけ閉じます。
                    startupBackgroundTaskScheduler.Queue("external_table_catalog", "Initialize", null,
                        () => PlaylistWorkspace.LoadExternalTableCollectionAsync(result.Settings.TableListURL, BMSPlaylist.GetBMSTableInfoAsync));
                    if (!result.Settings.SkipInitPlaylistLoad) { PlaylistWorkspace.QueueExternalPlaylistSync("Initialize", false, true, 0); }
                }
                startupBackgroundTaskScheduler.MarkRequiredInitializationSchedulingComplete();
                startupBackgroundTaskScheduler.MarkPostInitializationSchedulingComplete();
                startupBackgroundTaskScheduler.Start();
            }
            await startupLibraryInitializationWorkflowOwner.PresentCompletionNotificationsAsync(
                result.RepairNotification, result.ShowRootWarning, firstStartup, FileDbMutationDialogs,
                () => IsRequiredInitializationShutdownRequested, () => IsStartupCompletionTokenCurrent(operationToken), result.BackupNotifications, result.RequiredResult?.Lr2Failure, result.RequiredResult?.StoppedOutputs,
                applicationLifetime.GetTemporaryDirectoryResolutionAsync());
            if (IsRequiredInitializationShutdownRequested)
            {
                if (result.Failure != null) { return result; }
                throw new OperationCanceledException();
            }
            return result;
        }
        catch (OperationCanceledException) when (IsRequiredInitializationShutdownRequested && result.Failure == null)
        {
            return result with { Outcome = StartupInitializationOutcome.ShutdownRequested };
        }
        catch (Exception failure)
        {
            Exception primaryFailure = result.Failure ?? failure;
            if (result.Failure != null) { ReportStartupLibraryInitializationFailurePresentationFailure(primaryFailure, failure); }
            CompleteStartupFailureAfterAdmission(result.OperationToken, primaryFailure);
            return result with { Outcome = result.CompletionPublished ? result.Outcome : StartupInitializationOutcome.OperationFailed, Failure = primaryFailure };
        }
    }

    /// <summary>操作の終端で必ず反映する表示の範囲を、操作の種別から選びます。成功と失敗の終端で共用します。</summary>
    private static UiRefreshChannel GetRequiredUiRefreshChannels(StartupProgressOperationKind operationKind) => operationKind switch
    {
        StartupProgressOperationKind.ScoreOnly => UiRefreshChannel.LibraryMainView,
        StartupProgressOperationKind.ReloadTables => UiRefreshChannel.LibraryMainView | UiRefreshChannel.PlaylistTree,
        _ => UiRefreshChannel.LibraryMainView | UiRefreshChannel.LibraryFolderTree | UiRefreshChannel.InstallTree | UiRefreshChannel.PlaylistTree | UiRefreshChannel.DuplicateTree
    };

    /// <summary>限定操作の処理が失敗した場合も、失敗までに確定した変更を配送し、選択中の画面を成功時と同じ範囲で再表示します。</summary>
    /// <remarks>
    /// 処理中の表示更新は抑止とともに破棄され、確定後の失敗では変更通知が公開されないこともあるため、保留や通知の有無では判定しません。
    /// 通常起動の失敗は表示の準備が完了していないため対象外です。再表示の失敗は診断だけに残し、元の失敗を置き換えません。
    /// </remarks>
    private async Task RefreshAfterLimitedFailureAsync(StartupInitializationResult result)
    {
        if (result.OperationKind == StartupProgressOperationKind.Startup || !CanRefresh()) { return; }
        try
        {
            await uiScheduler.InvokeAsync(() => CanRefresh()
                ? FlushRequiredUiRefreshAsync(GetRequiredUiRefreshChannels(result.OperationKind), result.OperationToken, logReadiness: false)
                : Task.CompletedTask);
        }
        catch (OperationCanceledException) when (!CanRefresh()) { }
        catch (Exception refreshFailure) { ReportStartupLibraryInitializationFailurePresentationFailure(result.Failure, refreshFailure); }

        bool CanRefresh() => IsStartupCompletionTokenCurrent(result.OperationToken) && !IsRequiredInitializationShutdownRequested;
    }

    /// <summary>親解放後に元の失敗とcleanupを既存進捗へ確定します。通知から再入した新tokenは変更しません。</summary>
    private void CompleteStartupFailureAfterAdmission(long operationToken, Exception failure)
    {
        if (!IsStartupCompletionTokenCurrent(operationToken)) { return; }
        if (!startupProgressWorkflowOwner.IsFailed)
        {
            startupProgressWorkflowOwner.FailStartupProgressOperation(failure.Message, failure is LibraryDirectoryPreflightException);
        }
        if (!startupProgressWorkflowOwner.IsRetryableFailure)
        {
            startupProgressWorkflowOwner.MarkStartupProgressFailureCleanupComplete(operationToken);
        }
    }

    Task<StartupInitializationResult> ISettingsDialogStatePort.CompleteRequiredInitializationAfterAdmissionAsync(StartupInitializationResult result)
        => CompleteRequiredInitializationAfterAdmissionAsync(result);

    /// <summary>構成済みモデルまたは画面寿命の終了を、起動成功・解禁の直前に確認します。</summary>
    private bool IsRequiredInitializationShutdownRequested => ShellShutdownWorkflow?.IsShutdownRequested == true || files?.IsShutdownRequested == true
        || chartFileOperations.IsAdmissionClosed || applicationComposition.PlaylistOperationAdmission.IsAdmissionClosed;

    private async Task<StartupInitializationResult> InitializeLibraryAsync(bool isNormalStartup, LibraryFileMutationCapability capability = null,
        LeapYearFolderRepairApproval leapYearRepairApproval = null, Action<LeapYearFolderRepairNotification> repairNotificationObserver = null, bool forceBeatorajaBmtProjection = false,
        Action initializationCommitted = null)
    {
        StartupLibraryInitializationGateLease initializationGate =
            await startupLibraryInitializationWorkflowOwner.AcquireGateAsync();
        Exception initializationFailure = null;
        Exception constructionFailure = null;
        LibraryDirectoryPreflightException directoryFailure = null;
        StartupSettingsSnapshot initializedSettings = null;
        LeapYearFolderRepairNotification repairNotification = null;
        ScoreAdoptionNotification scoreNotification = null;
        LibraryDirectoryWarningPhase directoryWarningPhase =
            LibraryDirectoryWarningPhase.Early;
        StartupInitializationOutcome outcome;
        StartupInitializationResult initializationResult = null;
        var scanWarnings = new ConcurrentDictionary<LibraryScanWarningKind, LibraryScanWarning>();
        try
        {
            using (initializationGate)
            {
                initializationResult = await InitializeCoreAsync(
                    phase => directoryWarningPhase = phase,
                    settings => initializedSettings = settings, capability, exception => constructionFailure = exception, leapYearRepairApproval,
                    notification => { repairNotification = notification; repairNotificationObserver?.Invoke(notification); },
                    warning => scanWarnings.TryAdd(warning.Kind, warning), notification => scoreNotification = notification, forceBeatorajaBmtProjection,
                    initializationCommitted);
                outcome = initializationResult.Outcome;
            }
        }
        catch (LibraryDirectoryPreflightException failure)
        {
            initializationFailure = failure;
            outcome = StartupInitializationOutcome.SettingsRequired;
        }
        catch (OperationCanceledException) when (IsRequiredInitializationShutdownRequested)
        {
            outcome = StartupInitializationOutcome.ShutdownRequested;
        }
        catch (Exception failure)
        {
            initializationFailure = failure;
            outcome = StartupInitializationOutcome.OperationFailed;
        }
        initializationResult ??= new(outcome, initializedSettings, startupProgressWorkflowOwner.GetActiveStartupProgressOperationToken());
        initializationResult = initializationResult with { Failure = constructionFailure ?? initializationFailure ?? initializationResult.Failure };
        initializationResult = initializationResult with
        {
            RepairNotification = repairNotification,
            ScoreNotification = scoreNotification,
            BackupNotifications = Array.AsReadOnly((initializationResult.BackupNotifications ?? [])
                .Concat(scanWarnings.Values.OrderBy(warning => warning.Kind).Select(StartupLibraryInitializationWorkflowOwner.CreateScanWarningNotification)).ToArray()),
            // 捕捉済みの実効LR2ルートで判定し、song.db と設定XMLから推測できた環境では警告しません。
            ShowRootWarning = isNormalStartup && initializedSettings?.OperationModeLR2DB == true && string.IsNullOrWhiteSpace(initializedSettings.LR2RootPath)
        };
        if (capability == null && outcome != StartupInitializationOutcome.ShutdownRequested)
        {
            initializationResult = await CompleteRequiredInitializationAfterAdmissionAsync(initializationResult, isNormalStartup);
            outcome = initializationResult.Outcome;
        }
        initializationFailure = initializationResult.Failure;
        if (initializationFailure is LibraryDirectoryPreflightException directoryException)
        {
            directoryFailure = directoryException;
            initializationFailure = null;
        }

        if (IsRequiredInitializationShutdownRequested && outcome == StartupInitializationOutcome.Succeeded && !initializationResult.CompletionPublished)
        {
            outcome = StartupInitializationOutcome.ShutdownRequested;
        }
        if (outcome == StartupInitializationOutcome.ShutdownRequested)
        {
            return initializationResult with { Outcome = outcome };
        }
        if (capability != null) { return initializationResult with { Outcome = outcome }; }
        if (constructionFailure != null)
        {
            try
            {
                if (!IsRequiredInitializationShutdownRequested)
                {
                    UiDialogResult result = await FileDbMutationDialogs.ShowMessageAsync(CreateInitializationFailureMessage(constructionFailure));
                    UiDialogRoute.ThrowIfNotShown(result, "Startup library construction failure notification");
                }
            }
            catch (Exception presentationFailure) { ReportStartupLibraryInitializationFailurePresentationFailure(constructionFailure, presentationFailure); }
            LogInitializationFailure(constructionFailure);
        }

        if (initializationFailure != null && constructionFailure == null)
        {
            PresentStartupLibraryInitializationFailure(initializationFailure);
        }

        if (directoryFailure != null)
        {
            // 設定の必須継続では外側leaseのcleanup・解放後に通知し、通知からの再試行を妨げません。
            await PresentLibraryDirectoryWarningAsync(
                directoryFailure,
                directoryWarningPhase,
                "Startup directory preflight warning");
        }

        if (isNormalStartup && outcome == StartupInitializationOutcome.SettingsRequired && !IsRequiredInitializationShutdownRequested
            && !(initializationResult.Deficiencies != null && applicationLifetime.IsFirstStartup))
        {
            SettingDialog?.RequestOpen();
        }
        return initializationResult with { Outcome = outcome };
    }

    private async Task<StartupInitializationResult> InitializeCoreAsync(
        Action<LibraryDirectoryWarningPhase> recordDirectoryWarningPhase,
        Action<StartupSettingsSnapshot> recordStartupSettings, LibraryFileMutationCapability capability,
        Action<Exception> recordLibraryConstructionFailure, LeapYearFolderRepairApproval leapYearRepairApproval,
        Action<LeapYearFolderRepairNotification> repairNotificationObserver, Action<LibraryScanWarning> warningObserver, Action<ScoreAdoptionNotification> scoreNotificationObserver, bool forceBeatorajaBmtProjection,
        Action initializationCommitted = null)
    {
        if (IsRequiredInitializationShutdownRequested) { throw new OperationCanceledException(); }
        if (capability == null && (!chartFileOperations.CanEnter || !applicationComposition.PlaylistOperationAdmission.CanEnter))
        {
            if (IsRequiredInitializationShutdownRequested) { throw new OperationCanceledException(); }
            throw new InvalidOperationException(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy);
        }
        startupProgressWorkflowOwner.SetStartupUiInteractionBlocked(true);
        LogInitStage("start", "Initialize");
        initializationCompleted = false;
        startupReadyOperableReached = false;
        RaisePropertyChanged(nameof(IsInitializationCompleted));
        if (hasActiveLibraryProfile)
        {
            hasActiveLibraryProfile = false;
            RaisePropertyChanged(nameof(HasActiveLibraryProfile));
            RaiseLibraryOperationAvailabilityChanged();
        }
        _ = string.Empty;
        string text = BeMusicSeeker.Models.Update.UpdateCheckService.GetCurrentVersionText();
        WindowTitle = "BeMusicSeeker Unofficial Fork - " + text;
        StartupSettingsSnapshot startupSettings = null;
        Lr2ConfigOwner startupLr2Config;
        AppSchemaPreflightResult schemaApproval = null;
        CustomFolderOutputSettingsSnapshot startupCustomFolderSettings = null;
        long operationToken = 0L;
        try
        {
            startupSettings = GetStartupSettingsSnapshot();
            recordStartupSettings?.Invoke(startupSettings);
            if (startupSettings.OperationModeLR2DB)
            {
                startupCustomFolderSettings = customFolderOutputSettingsProvider()
                    ?? throw new InvalidOperationException("Custom-folder output settings provider returned null during startup.");
            }
            (bool configValid, Lr2ConfigOwner config) = await StartupLibraryConstructionOwner.PrepareDirectoriesAsync(
                startupSettings,
                startupCustomFolderSettings, applicationComposition.Lr2ConfigSession);
            startupLr2Config = config;
            // 起動時検査の一覧をそのまま設定画面へ公開し、警告の行・案内欄・開始ボタンを食い違わせません。
            // 設定XMLを解決できない場合は、一覧が同じ解決を検査できなくても一般／LR2環境の項目を必ず含めます。
            IReadOnlyList<SettingsDeficiency> deficiencies = SettingDialog.RefreshStartupDeficiencies(configValid);
            if (deficiencies.Count > 0)
            {
                return new(StartupInitializationOutcome.SettingsRequired, startupSettings, Deficiencies: deficiencies);
            }
        }
        catch (LibraryDirectoryPreflightException failure)
        {
            SettingDialog.RefreshDeficiencies();
            recordDirectoryWarningPhase?.Invoke(LibraryDirectoryWarningPhase.Early);
            operationToken = startupProgressWorkflowOwner.StartStartupProgressOperation(
                StartupProgressOperationKind.Startup);
            return new(StartupInitializationOutcome.SettingsRequired, startupSettings, operationToken, Failure: failure);
        }
        catch (OperationCanceledException) when (IsRequiredInitializationShutdownRequested) { throw; }
        catch (Exception ex)
        {
            operationToken = startupProgressWorkflowOwner.StartStartupProgressOperation(StartupProgressOperationKind.Startup);
            recordLibraryConstructionFailure(ex);
            return new(StartupInitializationOutcome.OperationFailed, OperationToken: operationToken);
        }
        recordDirectoryWarningPhase?.Invoke(LibraryDirectoryWarningPhase.Late);
        try
        {
            if (startupSettings.OperationModeLR2DB)
            {
                (AppSchemaPreflightResult approval, bool exitRequested) = await startupLibraryInitializationWorkflowOwner.PrepareSchemaAsync(startupSettings, FileDbMutationDialogs,
                    () => IsRequiredInitializationShutdownRequested);
                if (exitRequested) { return new(StartupInitializationOutcome.ExitRequested, startupSettings); }
                schemaApproval = approval;
            }
        }
        catch (OperationCanceledException) when (IsRequiredInitializationShutdownRequested) { throw; }
        catch (Exception ex)
        {
            operationToken = startupProgressWorkflowOwner.StartStartupProgressOperation(StartupProgressOperationKind.Startup);
            recordLibraryConstructionFailure(ex);
            return new(StartupInitializationOutcome.OperationFailed, OperationToken: operationToken);
        }
        if (capability == null)
        {
            leapYearRepairApproval = await startupLibraryInitializationWorkflowOwner.PrepareLeapYearFolderRepairAsync(
                startupSettings.OperationModeLR2DB ? startupSettings.LR2SongDBPath : applicationComposition.ApplicationPathSnapshot.StandaloneSongDbPath,
                BmsLibraryInitializationService.GetLr2TableNormalizationRoot(startupSettings.OperationModeLR2DB, startupSettings.LR2RootPath),
                FileDbMutationDialogs, () => IsRequiredInitializationShutdownRequested);
        }
        ArgumentNullException.ThrowIfNull(leapYearRepairApproval);
        using StartupRequiredOperationLease requiredOperation = startupLibraryInitializationWorkflowOwner.AcquireRequiredOperation(
            chartFileOperations, applicationComposition.PlaylistOperationAdmission, capability);
        capability = requiredOperation.Capability;
        try
        {
            // 読取り専用の準備がすべて終わった位置です。呼出元はここで画面を閉じ、通知が例外なら最初の書込みを始めず構築失敗と同じ経路で返します。
            initializationCommitted?.Invoke();
            if (schemaApproval != null) { await startupLibraryInitializationWorkflowOwner.ApplyPreparedSchemaAsync(startupSettings, schemaApproval); }
            StartupLibraryConstructionOwner.RepairCustomFolderSearchRoots(startupSettings, startupLr2Config);
            LibraryProfile libraryProfile = StartupLibraryConstructionOwner.CreateProfile(applicationComposition.DatabaseScope, startupSettings, startupLr2Config, applicationComposition.ApplicationPathSnapshot);
            lr2config = startupLr2Config;
            if (startupLr2Config != null) { applicationComposition.Lr2ConfigSession.Adopt(startupLr2Config, startupSettings.LR2RootPath); }
            StartupLibraryServices libraryServices = startupLibraryConstructionOwner.CreateAndApply(
                libraryProfile,
                this, capability, files, tables);
            files = libraryServices.Library;
            tables = libraryServices.Playlist;
            LibraryFolderTree.AttachLibrary(files);
            InstallTree.AttachLibrary(files);
            MaintenanceTree.AttachLibrary(files);
            DuplicateMergeCandidateList.AttachLibrary(files);
            SplitPlacementMergeCandidateList.AttachLibrary(files);
            AudioDuplicateCandidateList.AttachLibrary(files);
            IBMSPlayer configuredBmsPlayer = applicationComposition.CreateBmsPlayer(
                startupSettings,
                () => CreateLR2PlayerConfig(startupSettings));
            if (configuredBmsPlayer != null)
            {
                await PlaybackPanel.ReplacePlayerAsync(configuredBmsPlayer, deferWindowHostAttachment: true);
            }
            if (startupSettings.ExternalPlaybackProgram is { } externalProgram)
            {
                PlaybackPanel.UseExternalProgramForNextPlayback(externalProgram);
            }
            if (IsRequiredInitializationShutdownRequested) { throw new OperationCanceledException(); }
            operationToken = startupProgressWorkflowOwner.StartStartupProgressOperation(
                StartupProgressOperationKind.Startup);
        }
        catch (LibraryDirectoryPreflightException failure)
        {
            operationToken = startupProgressWorkflowOwner.StartStartupProgressOperation(StartupProgressOperationKind.Startup);
            return new(StartupInitializationOutcome.SettingsRequired, startupSettings, operationToken, Failure: failure);
        }
        catch (OperationCanceledException) when (IsRequiredInitializationShutdownRequested) { throw; }
        catch (Exception ex)
        {
            operationToken = startupProgressWorkflowOwner.StartStartupProgressOperation(StartupProgressOperationKind.Startup);
            // 構成失敗も親受付と開始済み処理の解放後に通知する。通知先からの明示再試行を妨げない。
            recordLibraryConstructionFailure(ex);
            return new(StartupInitializationOutcome.OperationFailed, startupSettings, operationToken);
        }
        regularChartListOwner.InitializeColumnPresentation(treeViewFilterTypeSelected);
        listenerForBMSLibrary?.Dispose();
        listenerForBMSLibrary = new PropertyChangedEventListener(files);
        listenerForBMSLibrary.RegisterHandler(() => files.LibraryInitializationProgressVersion, delegate
        {
            startupProgressWorkflowOwner.UpdateStartupProgressLibraryInitializationStatuses(
                files.GetLibraryInitializationProgressSnapshots());
        });
        listenerForBMSLibrary.RegisterHandler(() => files.LibraryDatabaseLoadCompletedVersion, delegate
        {
            startupProgressWorkflowOwner.TryCompleteStartupProgressLibraryDatabaseLoad(files.LibraryDatabaseLoadCompletedVersion);
        });
        listenerForBMSLibrary.RegisterHandler(() => files.LibraryFileEnumerationCompletedVersion, delegate
        {
            startupProgressWorkflowOwner.TryCompleteStartupProgressLibraryFileEnumeration(files.LibraryFileEnumerationCompletedVersion);
        });
        listenerForBMSLibrary.RegisterHandler(() => files.LibraryFileDiffCompletedVersion, delegate
        {
            startupProgressWorkflowOwner.TryCompleteStartupProgressLibraryFileDiff(files.LibraryFileDiffCompletedVersion);
        });
        listenerForBMSLibrary.RegisterHandler(() => files.ScoreHydrationRequestedVersion, delegate
        {
            startupProgressWorkflowOwner.TrackStartupProgressScoreHydrationRequested(files.ScoreHydrationRequestedVersion, files.ScoreHydrationProgressRequest);
        });
        listenerForBMSLibrary.RegisterHandler(() => files.ScoreHydrationCompletedVersion, delegate
        {
            startupProgressWorkflowOwner.TryCompleteStartupProgressScoreHydration(files.ScoreHydrationCompletedVersion);
        });
        // scoreのload・hydration・rankingは確定キー通知、ChartInfoは通常batchの確定キーで表示へ届く。
        // 完了版やCatalogRevisionから再構築を重ねると、局所更新後に全sourceを再投影してしまう。
        listenerForBMSLibrary.RegisterHandler(() => files.ChartInfoHydrationRequestedVersion, delegate
        {
            startupProgressWorkflowOwner.TrackStartupProgressChartInfoHydrationRequested(files.ChartInfoHydrationRequestedVersion, files.ChartInfoHydrationProgressRequest);
        });
        listenerForBMSLibrary.RegisterHandler(() => files.ChartInfoHydrationCompletedVersion, delegate
        {
            startupProgressWorkflowOwner.TryCompleteStartupProgressChartInfoHydration(files.ChartInfoHydrationCompletedVersion);
        });
        listenerForBMSLibrary.RegisterHandler(() => files.ChartInfoHydrationProgressSnapshot, delegate
        {
            startupProgressWorkflowOwner.UpdateStartupProgressChartInfoHydrationStatus(files.ChartInfoHydrationProgressSnapshot);
        });
        // 件数は作業スレッドから譜面ごとに届くため、Hubが最新値へ集約して表示側へ投入する。
        listenerForBMSLibrary.RegisterHandler(() => files.ChartInfoBackfillProgressSnapshot, delegate
        {
            ProgressHub?.UpdateChartInfoBackfillProgress(files.ChartInfoBackfillProgressSnapshot);
        });
        listenerForBMSLibrary.RegisterHandler(() => files.Lr2SongDbSyncStatusVersion, delegate
        {
            UpdateLr2SongDbSyncRuntimeStatus(files.GetLr2SongDbSyncStatusSnapshot());
        });
        listenerForBMSLibrary.RegisterHandler(() => files.InstallEstimationProgressVersion, delegate
        {
            UpdateInstallEstimationProgressStatus(files.GetInstallEstimationProgressSnapshot());
        });
        UpdateInstallEstimationProgressStatus(files.GetInstallEstimationProgressSnapshot());
        IReadOnlyList<UiMessageRequest> backupNotifications = await StartupLibraryConstructionOwner.PrepareBackupAsync(applicationComposition.DatabaseScope, startupSettings);
        Thread.Yield();
        startupReadyInstallStopwatch = Stopwatch.StartNew();
        startupReadyOperableStopwatch = Stopwatch.StartNew();
        startupPerformanceInteraction = PerformanceInteraction.Start(
            "startup",
            operationToken);
        if (Net10PerformanceLog.IsEnabled)
        {
            Net10PerformanceLog.Write(
                startupPerformanceInteraction,
                "input_accepted",
                "operationToken=" + operationToken);
            Net10PerformanceLog.Write(
                startupPerformanceInteraction,
                "owner_queued",
                "operationToken=" + operationToken);
        }
        startupReadyDataLogged = false;
        startupReadyUiLogged = false;
        startupReadyDataReached = false;
        startupReadyUiReached = false;
        startupReadyOperableReached = false;
        StartupRequiredInitializationResult requiredResult;
        try
        {
            requiredResult = await InitializeStartupLibraryFilesAsync(
                () => startupLibraryInitializationWorkflowOwner.InitializeRequiredAsync(
                    files, tables, Lr2SongDbSyncWorkflow, startupPerformanceInteraction, capability, FileDbMutationDialogs,
                    new(startupBackgroundTaskScheduler.CurrentGeneration, operationToken, "required_initialization", operationToken),
                    startupCustomFolderSettings, leapYearRepairApproval, repairNotificationObserver, warningObserver, scoreNotificationObserver, forceBeatorajaBmtProjection, () => IsRequiredInitializationShutdownRequested));
        }
        catch (Exception failure)
        {
            try { await files.CompleteAcceptedDuplicateDataAsync(capability); }
            catch (Exception preparationFailure) { throw new AggregateException(failure, preparationFailure); }
            throw;
        }
        if (requiredResult.ExitRequested)
        { return new(StartupInitializationOutcome.ExitRequested, startupSettings, operationToken, RequiredResult: requiredResult); }
        await files.CompleteAcceptedDuplicateDataAsync(capability);
        if (IsRequiredInitializationShutdownRequested) { return new(StartupInitializationOutcome.ShutdownRequested); }
        return new(StartupInitializationOutcome.Succeeded, startupSettings, operationToken, RequiredResult: requiredResult, BackupNotifications: backupNotifications);
    }

    /// <summary>必須管理主体の完了中はUI更新を抑制し、確定後の画面接続を適用します。失敗通知は親受付解放後の呼出元が担当します。</summary>
    /// <param name="initializeRequired">必須起動の実終端までを待つ管理主体の操作。</param>
    /// <returns>LR2単独失敗を既存の状態表示へ接続した必須処理の結果。終了取消とローカル失敗は例外で伝播します。</returns>
    internal async Task<StartupRequiredInitializationResult> InitializeStartupLibraryFilesAsync(
        Func<Task<StartupRequiredInitializationResult>> initializeRequired)
    {
        ArgumentNullException.ThrowIfNull(initializeRequired);
        BeginUiUpdateSuppression(
            UiRefreshChannel.LibraryMainView | UiRefreshChannel.LibraryFolderTree | UiRefreshChannel.InstallTree
                | UiRefreshChannel.PlaylistTree | UiRefreshChannel.DuplicateTree);
        try
        {
            StartupRequiredInitializationResult result = await initializeRequired();
            if (result.ExitRequested) { return result; }
            if (result.Lr2Failure != null) { UpdateLr2SongDbSyncRuntimeStatus(files.GetLr2SongDbSyncStatusSnapshot()); }
            PublishLatestLr2PlayHistorySchemaStatusSnapshotFromLibrary();
            LogInitStage("files_initialize_done", "Initialize");
            long operationToken = startupProgressWorkflowOwner.GetActiveStartupProgressOperationToken();
            startupReadyDataReached = true;
            startupProgressWorkflowOwner.MarkStartupProgressPhaseCompleted(StartupProgressPhase.StartupReadyData, operationToken);
            TryLogStartupReadyData(operationToken);
            return result;
        }
        finally
        {
            EndUiUpdateSuppression(scheduleFlush: false);
            LogInitStage("ui_suppress_end_called", "Initialize");
        }
    }

    /// <summary>開始済みTaskと親受付の解放後、元のローカル失敗を既存の通知経路へ渡します。</summary>
    private void PresentStartupLibraryInitializationFailure(Exception ex)
    {
        try
        {
            // 起動の実Taskは回収し元失敗を保持しますが、終了開始後に新しい失敗画面を開きません。
            if (!IsRequiredInitializationShutdownRequested)
            {
                startupLibraryInitializationFailurePresenter.Present(
                    new StartupLibraryInitializationFailurePresentation(ex));
            }
        }
        catch (Exception presentationException)
        {
            ReportStartupLibraryInitializationFailurePresentationFailure(
                ex,
                presentationException);
        }
        Logger currentClassLogger = NLogWrapper.GetLogger(typeof(MainWindowViewModel));
        string version = Assembly.GetEntryAssembly().GetName().Version.ToString();
        currentClassLogger.Error(ex, version + " - " + Environment.NewLine + ex.ToString(), null);
    }

    /// <summary>設定不備が確定した後の任意案内・診断の失敗を局所記録し、設定修復の必要性と元の結果を変更しません。</summary>
    private static void ReportStartupSettingsValidationNotificationFailure(Exception failure)
    {
        try { NLogWrapper.FileLogger?.Warn(failure, "startup_setting_validation_notification_failed"); }
        catch
        {
            // 任意の診断失敗で設定修復の事実を変えたり、再帰的な通知を開始したりしません。
        }
    }

    private static void ReportStartupLibraryInitializationFailurePresentationFailure(
        Exception initializationException,
        Exception presentationException)
    {
        try
        {
            NLogWrapper.FileLogger?.Warn(
                presentationException,
                "startup_library_initialization_failure_presentation_failed primary_failure="
                    + initializationException);
        }
        catch
        {
            // Diagnostic reporting is secondary to preserving the original initialization failure policy.
        }
    }

    private void PlaylistWorkspacePlaylistTablesPresentationChanged(object sender, EventArgs e)
    {
        UpdateChartKeywordSearchContext();
        PlayHistory.QueueDisplayTargetCatalogRefresh();
    }

    private void PlaylistWorkspacePlaylistKeywordValueCandidatesChanged(object sender, EventArgs e)
    {
        UpdateChartKeywordSearchContext();
    }

    private void PlaylistWorkspacePlaylistEntriesHydrationRequested(
        object sender,
        PlaylistEntriesHydrationVersionChangedEventArgs e)
    {
        if (sender is not PlaylistWorkspaceViewModel workspace)
        {
            throw new InvalidOperationException(
                "Playlist hydration request sender is not the composed workspace.");
        }
        if (!workspace.TryBeginPlaylistHydrationNotification(
            e?.SourceStore,
            e?.SourceTables,
            e?.Generation ?? 0L,
            e?.CompletionReceipt))
        {
            return;
        }
        workspace.ExecuteCurrentPlaylistHydrationNotification(
            e?.SourceStore,
            e?.SourceTables,
            e?.Generation ?? 0L,
            e?.CompletionReceipt,
            () =>
            {
                startupProgressWorkflowOwner.TrackStartupProgressPlaylistEntriesHydrationRequested(
                    e?.Version ?? 0,
                    e?.Request?.OperationToken ?? 0, e?.Request);
            });
    }

    private void PlaylistWorkspacePlaylistEntriesHydrationCompleted(
        object sender,
        PlaylistEntriesHydrationVersionChangedEventArgs e)
    {
        if (sender is not PlaylistWorkspaceViewModel workspace)
        {
            throw new InvalidOperationException(
                "Playlist hydration completion sender is not the composed workspace.");
        }
        void ApplyHydrationLifecycle()
        {
            int version = e?.Version ?? 0;
            long operationToken = e?.Request?.OperationToken ?? 0;
            startupProgressWorkflowOwner.TryCompleteStartupProgressPlaylistEntriesHydration(version, operationToken);
            startupProgressWorkflowOwner.TryCompleteStartupProgressPlaylistReferenceFromHydration(version, operationToken);
            if (PlayHistory.SelectedDisplayTarget.UsesProjection)
            {
                playHistoryWorkflowOwner.QueueDisplayTargetRefresh(
                    PlayHistory.SelectedDisplayTarget?.Identity ?? string.Empty);
            }
        }
        if (e?.CompletionReceipt != null)
        {
            workspace.ExecuteCurrentPlaylistHydrationNotification(
                e.SourceStore,
                e.SourceTables,
                e.Generation,
                e.CompletionReceipt,
                ApplyHydrationLifecycle);
            return;
        }
        ApplyHydrationLifecycle();
    }

    private void PlaylistWorkspacePlaylistExternalSyncQueued(
        object sender,
        PlaylistExternalSyncRequestEventArgs request)
    {
        if (request == null || !startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(request.OperationToken))
        {
            return;
        }
        startupProgressWorkflowOwner.TrackStartupProgressExternalSyncRequest(request.Reason, request.Version, request.OperationToken, request.ProgressRequest);
        if (request.PublishesReferenceReceipt)
        {
            startupProgressWorkflowOwner.TrackStartupProgressPlaylistReferenceRequest(
                "DeferredExternalSync:" + request.Reason,
                request.Version,
                request.OperationToken, request.ProgressRequest);
        }
    }

    private void PlaylistWorkspacePlaylistExternalSyncCompleted(
        object sender,
        PlaylistExternalSyncCompletionEventArgs completion)
    {
        if (completion == null || !startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(completion.OperationToken))
        {
            return;
        }
        if (completion.WasSkipped && completion.PublishesReferenceReceipt)
        {
            startupProgressWorkflowOwner.TryCompleteStartupProgressPlaylistReference(completion.Version, completion.OperationToken);
        }
        startupProgressWorkflowOwner.TryCompleteStartupProgressExternalSync(completion.Version, completion.OperationToken);
    }

    private void PlaylistWorkspacePlaylistExternalSyncReferenceApplied(
        object sender,
        PlaylistExternalSyncReferenceAppliedEventArgs request)
    {
        if (request == null || !startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(request.OperationToken))
        {
            return;
        }
        startupProgressWorkflowOwner.TryCompleteStartupProgressPlaylistReference(request.Version, request.OperationToken);
    }

    private void PlaylistReferenceApplyWorkflowQueued(
        object sender,
        PlaylistReferenceApplyQueuedEventArgs request)
    {
        if (request == null || !startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(request.OperationToken))
        {
            return;
        }
        startupProgressWorkflowOwner.TrackStartupProgressPlaylistReferenceRequest(request.Reason, request.Version, request.OperationToken, request.ProgressRequest);
        startupProgressWorkflowOwner.TrackStartupProgressPlaylistEntriesHydrationDirectRequest(
            request.Version,
            "playlist_ref_deferred:" + request.Reason,
            request.OperationToken, request.ProgressRequest);
    }

    private void PlaylistReferenceApplyWorkflowCompleted(
        object sender,
        PlaylistReferenceApplyCompletedEventArgs completion)
    {
        if (completion == null || !startupProgressWorkflowOwner.IsStartupProgressOperationTokenCurrent(completion.OperationToken))
        {
            return;
        }
        startupProgressWorkflowOwner.TryCompleteStartupProgressPlaylistEntriesHydration(completion.Version, completion.OperationToken);
        startupProgressWorkflowOwner.TryCompleteStartupProgressPlaylistReference(completion.Version, completion.OperationToken);
    }

    /// <summary>現在表示の入口がUI適用済み参照を一度捕捉します。内部の遅い配送も同じ参照を渡し、nullを後発要求へ取り直しません。</summary>
    private Task RefreshChartRowsView(MainViewUpdateMode mode, object parameter = null,
        MainChartListSortTarget? expectedSortTarget = null, RegularChartListSubsetSource confirmedUnresolvedDuplicateSource = null,
        Action<RegularChartListEntryResult> regularCompletion = null)
        => RefreshChartRowsViewCaptured(mode, parameter, expectedSortTarget, appliedNavigation, confirmedUnresolvedDuplicateSource,
            regularCompletion: regularCompletion);

    /// <summary>
    /// 指定された更新モードとパラメータに基づいて、メインの chart row 表示用コレクションを生成・更新します。
    /// ツリーでのフォルダ選択、プレイリストや難易度表の適用、Missingファイル等の保守フィルタ、およびキーワードやキーモードでの絞り込み等を行います。<br/>
    /// このメソッドの実行には、規模に応じて時間がかかるため内部でタイマー計測し遅延を制御・ロギングする機構が含まれています。
    /// </summary>
    /// <param name="mode">更新の契機（どのフィルタや要素が変更されたかを示す更新モード）。</param>
    /// <param name="parameter">選択されたプレイリスト（BMSTable）やフォルダ名などの追加パラメータ。明示された古い履歴要求は一覧構築を失効させる前に拒否します。無い場合は null。</param>
    /// <param name="expectedSortTarget">受付した並べ替えが現在の操作区分へ属する場合だけ更新します。</param>
    /// <param name="navigation">元の画面受付です。最初の表示副作用より前に判定し、行採用まで同じ参照を渡します。</param>
    /// <param name="confirmedUnresolvedDuplicateSource">保守後の選択解決で所属消失を確定した空一覧です。データ未準備とは区別します。</param>
    /// <param name="duplicateInput">完成通知で捕捉した重複結果です。未準備の入力では一覧候補を作成しません。</param>
    private Task RefreshChartRowsViewCaptured(
        MainViewUpdateMode mode,
        object parameter = null,
        MainChartListSortTarget? expectedSortTarget = null,
        RegularChartNavigationRequest navigation = null,
        RegularChartListSubsetSource confirmedUnresolvedDuplicateSource = null,
        RegularDuplicateViewInput duplicateInput = null,
        Action<RegularChartListEntryResult> regularCompletion = null)
    {
        if (!regularChartListOwner.IsCurrentNavigation(navigation)) { return Task.CompletedTask; }
        if (expectedSortTarget.HasValue
            && expectedSortTarget.Value != (MainChartList.CurrentOperationContext.OperationSection == MainViewOperationSection.PlayHistory
                ? MainChartListSortTarget.PlayHistory
                : MainChartListSortTarget.Regular))
        {
            return Task.CompletedTask;
        }
        var viewBuildStopwatch = Stopwatch.StartNew();
        MainViewUpdateMode requestedMode = mode;
        var playHistoryRequest = parameter as PlayHistoryViewRequest;
        if ((mode == MainViewUpdateMode.PlayHistorySelected
                || (mode == MainViewUpdateMode.KeywordFilterUpdated && playHistoryRequest != null))
            && (playHistoryRequest == null || !playHistoryWorkflowOwner.IsCurrentRequest(playHistoryRequest.RequestId)))
        {
            playHistoryRuntimeEventReporter.ReportStaleViewRequest(
                mode,
                requestedMode,
                parameter,
                playHistoryRequest?.PeriodRequest ?? parameter as PlayHistoryPeriodRequest,
                playHistoryRequest?.RequestId ?? 0L,
                playHistoryWorkflowOwner.CurrentRequestId,
                viewBuildStopwatch.ElapsedMilliseconds);
            return Task.CompletedTask;
        }
        regularChartListOwner.PrepareForMainViewRefresh();
        MainViewOperationSection previousOperationSection = MainChartList.CurrentOperationContext.OperationSection;
        MainViewUpdateMode activeTreeViewFilterMode = MainViewUpdateMode.TreeViewFilterNotChanged;
        object activeTreeViewFilterParameter = null;
        bool hasActiveTreeViewFilterSnapshot = false;
        if (mode == MainViewUpdateMode.TreeViewFilterNotChanged)
        {
            GetTreeViewFilterSelection(out activeTreeViewFilterMode, out activeTreeViewFilterParameter);
            mode = activeTreeViewFilterMode;
            parameter = activeTreeViewFilterParameter;
            hasActiveTreeViewFilterSnapshot = true;
        }
        else if (mode == MainViewUpdateMode.KeywordFilterUpdated && parameter is PlayHistoryViewRequest playHistoryKeywordRequest)
        {
            if (files == null)
            {
                return Task.CompletedTask;
            }
            LogPlayHistoryViewExecution(PlayHistory.ExecuteView(
                new PlayHistoryViewExecutionRequest(
                    mode,
                    requestedMode,
                    parameter,
                    viewBuildStopwatch,
                    playHistoryKeywordRequest,
                    ChartFilters.CaptureSnapshot().KeywordFilter,
                    PlayHistory.SelectedDisplayTarget)));
            return Task.CompletedTask;
        }
        else if (mode < MainViewUpdateMode.KeywordFilterUpdated && mode != MainViewUpdateMode.PlayHistorySelected)
        {
            if (mode is MainViewUpdateMode.DuplicateFilterSelected or MainViewUpdateMode.SplitPlacementFilterSelected
                or MainViewUpdateMode.AudioDuplicateFilterSelected)
            {
                parameter = NormalizeDuplicateViewParameter(parameter);
            }
            SetTreeViewFilterSelection(mode, parameter, navigation);
            activeTreeViewFilterMode = mode;
            activeTreeViewFilterParameter = IsPlaylistViewMode(mode) ? null : parameter;
            hasActiveTreeViewFilterSnapshot = true;
            UpdateChartKeywordSearchContext();
        }
        if (previousOperationSection != MainChartList.CurrentOperationContext.OperationSection)
        {
            SyncMainChartListSortPresentation();
        }
        if (!hasActiveTreeViewFilterSnapshot)
        {
            GetTreeViewFilterSelection(out activeTreeViewFilterMode, out activeTreeViewFilterParameter);
        }
        ChartListRefreshRoute route = ChartListRefreshCoordinator.ResolveRoute(
            mode,
            requestedMode,
            activeTreeViewFilterMode,
            files != null);
        if (route.Kind == ChartListRefreshRouteKind.MissingFiles)
        {
            return Task.CompletedTask;
        }
        if (route.Kind == ChartListRefreshRouteKind.ApplyPlayHistoryView)
        {
            PlayHistoryViewRequest activeRequest = playHistoryWorkflowOwner.SnapshotActiveRequest();
            if (activeRequest == null || !playHistoryWorkflowOwner.IsCurrentRequest(activeRequest.RequestId))
            {
                playHistoryRuntimeEventReporter.ReportStaleViewRequest(
                    route.Mode,
                    route.RequestedMode,
                    parameter,
                    activeRequest?.PeriodRequest ?? parameter as PlayHistoryPeriodRequest,
                    activeRequest?.RequestId ?? 0L,
                    playHistoryWorkflowOwner.CurrentRequestId,
                    viewBuildStopwatch.ElapsedMilliseconds);
                return Task.CompletedTask;
            }
            LogPlayHistoryViewExecution(PlayHistory.ExecuteView(
                new PlayHistoryViewExecutionRequest(
                    route.Mode,
                    route.RequestedMode,
                    parameter,
                    viewBuildStopwatch,
                    activeRequest,
                    ChartFilters.CaptureSnapshot().KeywordFilter,
                    PlayHistory.SelectedDisplayTarget)));
            return Task.CompletedTask;
        }
        if (route.Kind == ChartListRefreshRouteKind.RegisterPlaylistSourceBuild)
        {
            UpdatePlaylistDetailActivation(route.IsPlaylistTreeActive);
            return PlaylistWorkspace.RequestDetailRefreshTask(
                route.Mode, route.RequestedMode, activeTreeViewFilterMode,
                ShouldUsePlaylistBuildCoalescingWindow(route.Mode, route.RequestedMode), CapturePlaylistOpenReadinessSnapshot());
        }
        Task regularRefresh = regularChartListOwner.ApplyMainLibraryViewAsync(CaptureRegularInput, navigation, result =>
        {
            // 一覧の所有者が、採用と必要な配送の後に同じTask内で呼ぶ。停止時はこの表示同期まで回収する。
            if (result.WasCommitted && result.SortWasReset && regularChartListOwner.IsCurrentNavigation(navigation)
                && MainChartList.CurrentOperationContext.OperationSection != MainViewOperationSection.PlayHistory
                && !IsPlaylistDetailWorkflowActive)
            { SyncMainChartListSortPresentation(); }
            regularCompletion?.Invoke(result);
        });
        regularRefresh.ObserveFault("refreshRegularChartRowsView");
        return regularRefresh;

        RegularChartListEntryRequest CaptureRegularInput()
        {
            if (!regularChartListOwner.IsCurrentNavigation(navigation)) { return null; }
            ChartListRefreshRoute currentRoute = route;
            object currentParameter = parameter;
            object currentTreeParameter = activeTreeViewFilterParameter;
            return new RegularChartListEntryRequest
            {
                DuplicateInput = duplicateInput,
                Library = files,
                Mode = currentRoute.Mode,
                RequestedMode = currentRoute.RequestedMode,
                CurrentTreeMode = currentRoute.CurrentTreeMode,
                Parameter = currentParameter,
                TreeParameter = currentTreeParameter,
                IncludeBmsonRows = currentRoute.IncludeBmsonRows,
                PreserveSummary = PlaylistWorkspace.IsPlaylistSummaryModeRequested,
                Filters = ChartFilters.CaptureSnapshot(),
                Stopwatch = viewBuildStopwatch,
                ConfirmedUnresolvedDuplicateSource = confirmedUnresolvedDuplicateSource
            };
        }
    }

    private void LogPlayHistoryViewExecution(PlayHistoryViewExecutionResult execution)
    {
        playHistoryRuntimeEventReporter.ReportViewExecution(
            execution,
            PlayHistory.SelectedDisplayTarget,
            playHistoryWorkflowOwner.CurrentRequestId);
    }

    private void ReportPlayHistoryReadWorkflowProgress(
        PlayHistoryPeriodRequest periodRequest,
        long requestId,
        PlayHistoryReadWorkflowProgress progress)
    {
        if (progress?.Stage == PlayHistoryReadWorkflowProgressStage.ReadCompleted
            && progress.Lr2SchemaStatusSnapshot != null)
        {
            PublishLr2PlayHistorySchemaStatusSnapshot(progress.Lr2SchemaStatusSnapshot);
        }
        playHistoryRuntimeEventReporter.ReportReadWorkflowProgress(periodRequest, requestId, progress);
    }

    private void PublishLr2PlayHistorySchemaStatusSnapshot(Lr2PlayHistorySchemaStatusSnapshot snapshot)
    {
        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        if (uiScheduler.CanExecuteInline)
        {
            lr2PlayHistorySchemaStatusChanged?.Invoke(snapshot);
            return;
        }
        if (!uiScheduler.IsAvailable)
        {
            return;
        }
        uiScheduler.Schedule(
            () => lr2PlayHistorySchemaStatusChanged?.Invoke(snapshot),
            UiSchedulePriority.Background);
    }

    private void PublishLatestLr2PlayHistorySchemaStatusSnapshotFromLibrary()
    {
        var stopwatch = Stopwatch.StartNew();
        Lr2PlayHistorySchemaStatusSnapshot snapshot = files?.GetLr2PlayHistorySchemaStatusSnapshot()
            ?? Lr2PlayHistorySchemaStatusSnapshot.Reset;
        PublishLr2PlayHistorySchemaStatusSnapshot(snapshot);
        LogSettingsPerformance(
            "settings_schema_status_publish",
            stopwatch,
            "result=" + (snapshot.IsReset ? "reset" : "published")
            + " status=" + snapshot.Status
            + " path=" + snapshot.ScoreDbPath);
    }

    private static void LogSettingsPerformance(string action, Stopwatch stopwatch, string detail = null)
    {
        try
        {
            stopwatch?.Stop();
            NLogWrapper.FileLogger?.Info(
                (action ?? "settings")
                + " elapsedMs=" + (stopwatch?.ElapsedMilliseconds ?? 0L)
                + (string.IsNullOrWhiteSpace(detail) ? string.Empty : " " + detail));
        }
        catch
        {
        }
    }

    private void GetTreeViewFilterSelection(out MainViewUpdateMode mode, out object parameter)
    {
        lock (playHistoryViewRequestLock)
        {
            mode = treeViewFilterTypeSelected;
            parameter = treeViewFilterParameterSelected;
        }
        // 同じ表示区分で表やフォルダが置換された場合は、プレイリスト所有者の現在選択から対象を解決する。
        if (parameter is PlaylistDetailSelection) { parameter = PlaylistWorkspace.CapturePlaylistDetailSelection(); }
    }

    private void SetTreeViewFilterSelection(MainViewUpdateMode mode, object parameter, RegularChartNavigationRequest navigation)
    {
        if (mode == MainViewUpdateMode.PlayHistorySelected)
        {
            throw new InvalidOperationException("Play-history selection must be activated through PlayHistory.ActivatePeriod.");
        }
        if (!IsPlaylistViewMode(mode))
        {
            PlaylistWorkspace.ClearPlaylistDetailSelection();
        }
        playHistoryWorkflowOwner.Deactivate(() =>
        {
            lock (playHistoryViewRequestLock)
            {
                treeViewFilterTypeSelected = mode;
                treeViewFilterParameterSelected = parameter;
                appliedNavigation = navigation;
                if (mode is MainViewUpdateMode.DuplicateFilterSelected or MainViewUpdateMode.SplitPlacementFilterSelected)
                {
                    displaysSplitPlacementCandidateList = mode == MainViewUpdateMode.SplitPlacementFilterSelected;
                }
            }
        });
        MainChartList.SetScoreViewerViewSelected(mode == MainViewUpdateMode.ScoreViewerUnregisteredFilterSelected);
        bool candidateListSelected = parameter is DuplicateViewContext { Kind: DuplicateViewContextKind.CandidateList };
        DuplicateMergeCandidateList.SetTreeSelected(mode == MainViewUpdateMode.DuplicateFilterSelected && candidateListSelected);
        SplitPlacementMergeCandidateList.SetTreeSelected(mode == MainViewUpdateMode.SplitPlacementFilterSelected && candidateListSelected);
        AudioDuplicateCandidateList.SetTreeSelected(mode == MainViewUpdateMode.AudioDuplicateFilterSelected && candidateListSelected);
        RaiseDisplayedCandidateListChanged();
        playHistoryWorkflowOwner.ClearSummaryFilters();
    }

    /// <summary>画面種別の変化で、共用の統合候補一覧の表と操作の行き先が切り替わることを通知します。</summary>
    private void RaiseDisplayedCandidateListChanged()
    {
        RaisePropertyChanged(nameof(DisplayedCandidateList));
        RaisePropertyChanged(nameof(DisplaysSplitPlacementCandidateList));
        RaisePropertyChanged(nameof(DisplaysAudioDuplicateCandidateList));
        RaisePropertyChanged(nameof(DisplayedCandidatePresentation));
    }

    /// <summary>公開済み成績と同じ取得組を捕捉します。表示時に設定・ファイル状態で取得元を変更しません。</summary>
    private PlayHistoryReadSourceContext ResolvePlayHistoryReadSourceContext()
        => PlayHistoryReadSourceContext.FromSnapshot(files?.CaptureScoreSnapshotForView());

    /// <summary>ランプの現在成績と同時に捕捉した履歴取得組を渡します。未準備では読取りを開始しません。</summary>
    internal PlaylistLampHistoricalScoreSourceContext ResolvePlaylistLampHistoricalScoreSourceContext(BMSLibrary.ScoreSnapshot snapshot)
        => PlaylistLampHistoricalScoreSourceContext.FromSnapshot(snapshot);

    private static PlayHistoryDiagnostic CreatePlayHistoryDiagnostic(
        PlayHistoryDiagnosticSeverity severity,
        string stage,
        string code,
        string message,
        string sourcePath)
    {
        return CreatePlayHistoryDiagnostic(PlayHistoryProvider.Lr2, severity, stage, code, message, sourcePath);
    }

    private static PlayHistoryDiagnostic CreatePlayHistoryDiagnostic(
        PlayHistoryProvider provider,
        PlayHistoryDiagnosticSeverity severity,
        string stage,
        string code,
        string message,
        string sourcePath)
    {
        return new PlayHistoryDiagnostic
        {
            Provider = provider,
            Stage = stage ?? string.Empty,
            Severity = severity,
            Code = code ?? string.Empty,
            Message = message ?? string.Empty,
            SourcePath = sourcePath ?? string.Empty
        };
    }

    private static bool ShouldIncludeBmsonLibraryRowsInMainView(MainViewUpdateMode mode, MainViewUpdateMode currentTreeMode)
    {
        return ChartListRefreshCoordinator.ShouldIncludeBmsonLibraryRows(mode, currentTreeMode);
    }

    private static object NormalizeDuplicateViewParameter(object parameter)
        => RegularChartListOwner.CaptureDuplicateContext(parameter);

    /// <summary>成功した保守の消失対象を新たな空表示として受理し、既存の一覧処理へ渡します。途中のサマリーも解除し、選択解除のための重複再検索は行いません。</summary>
    internal Task ApplyUnresolvedDuplicateSelectionAsync(DuplicateViewContext selection)
    {
        DuplicateViewContext context = selection?.Kind == DuplicateViewContextKind.GroupFolder ? selection : DuplicateViewContext.ForGroup(null);
        RegularChartNavigationRequest navigation = regularChartListOwner.AcceptNavigation(context);
        PlaylistWorkspace.RequestPlaylistSummaryMode(enabled: false);
        return RefreshChartRowsViewCaptured(MainViewUpdateMode.DuplicateFilterSelected, context, navigation: navigation,
            confirmedUnresolvedDuplicateSource: RegularChartListSubsetSource.ForCharts([], "duplicate_unresolved",
                ChartListSourceProjectionMode.DuplicateCurrent, applyResourceHealthProjection: true));
    }

    private static string ResolveBmsonSourceGenerationReason(BmsonLibraryRowCacheSyncResult result, string reasonPrefix)
    {
        string prefix = string.IsNullOrWhiteSpace(reasonPrefix) ? "bmson" : reasonPrefix;
        if (result.MembershipChanged)
        {
            return prefix + "_membership_changed";
        }
        if (result.SourceIdentityChanged)
        {
            return NormalLibraryBmsonSourceIdentityChangedReason;
        }
        return prefix + "_source_reference_changed";
    }

    private static void ReportMaintenanceRescanWorkflowNotificationFailure(Exception exception)
    {
        NLogWrapper.FileLogger?.Error(exception, "maintenance_rescan_workflow_notification_failed");
    }

    private static void ReportMaintenanceRescanWorkflowFailure(Exception exception)
    {
        NLogWrapper.FileLogger?.Error(exception, "maintenance_rescan workflow_failed");
    }

    private async void FolderAutoRenameWorkflowCompletionPublished(FolderAutoRenameCompletionReceipt receipt)
    {
        if (receipt?.RefreshRequired == true)
        {
            FileDbMutationReport.NotifyBestEffort(() =>
            {
                regularChartListOwner.QueueLatestNormalLibraryRefreshNotification("library_charts_changed");
            });
        }
        await FileDbMutationReport.ShowAsync(FileDbMutationDialogs,
            BeMusicSeeker.Properties.Resources.FileDbMutationReport_Rename, receipt?.SessionReceipt);
    }

    private async void FolderAutoRenameWorkflowFailurePublished(FolderAutoRenameFailure failure)
    {
        await FileDbMutationReport.ShowAsync(FileDbMutationDialogs,
            BeMusicSeeker.Properties.Resources.FileDbMutationReport_Rename,
            failure?.MutationResult?.SessionReceipt, failure?.Exception);
    }

    private static void ReportFolderAutoRenameWorkflowNotificationFailure(Exception exception)
    {
        NLogWrapper.FileLogger?.Error(exception, "folder_auto_rename_workflow_notification_failed");
    }

    private static void ReportFolderAutoRenameWorkflowFailure(Exception exception)
    {
        NLogWrapper.FileLogger?.Error(exception, "folder_auto_rename failed");
    }

    private void FolderAutoRenameWorkflowRefreshSuppressionChanged(
        object sender,
        FolderAutoRenameRefreshSuppressionChangedEventArgs e)
    {
        if (e?.IsSuppressed == true)
        {
            BeginUiUpdateSuppression(
                UiRefreshChannel.LibraryMainView
                | UiRefreshChannel.LibraryFolderTree
                | UiRefreshChannel.InstallTree
                | UiRefreshChannel.DuplicateTree);
        }
        else
        {
            EndUiUpdateSuppression();
        }
    }

    private void RegularChartListOwnerRefreshSuppressionChanged(
        object sender,
        RegularChartMutationRefreshSuppressionChangedEventArgs e)
    {
        if (e?.IsSuppressed == true)
        {
            BeginUiUpdateSuppression(
                UiRefreshChannel.LibraryMainView
                | UiRefreshChannel.LibraryFolderTree
                | UiRefreshChannel.InstallTree
                | UiRefreshChannel.DuplicateTree);
        }
        else
        {
            EndUiUpdateSuppression();
        }
    }

    private void RefreshNormalLibraryAfterWarningChanged(string reason)
    {
        if (TrySuppress(UiRefreshChannel.LibraryMainView))
        {
            return;
        }
        RefreshLibraryMainViewForDataDependency(MainViewDataDependency.Warning, reason);
    }

    private void RefreshDuplicatePresentationAfterGroupsChanged(string reason)
    {
        string refreshReason = string.IsNullOrWhiteSpace(reason) ? "bms_files_duplicated_changed" : reason;
        InvalidateNormalLibrarySortDependency(MainViewDataDependency.Warning, NormalLibraryWarningChangedReason);
        if (!TrySuppress(UiRefreshChannel.DuplicateTree))
        {
            MaintenanceTree.ApplyDuplicateGroupsPresentation();
        }
        if (treeViewFilterTypeSelected == MainViewUpdateMode.DuplicateFilterSelected)
        {
            if (TrySuppress(UiRefreshChannel.LibraryMainView)) { return; }
            // グループ変更通知はツリーを更新する。一覧は、データ準備と必要な配送を終えた完成通知から更新する。
        }
        else
        {
            RefreshNormalLibraryAfterWarningChanged(refreshReason);
        }
    }

    private void RefreshNormalLibraryAfterInstallDestinationChanged(string reason)
    {
        if (TrySuppress(UiRefreshChannel.LibraryMainView))
        {
            return;
        }
        RefreshLibraryMainViewForDataDependency(MainViewDataDependency.InstallDestination, reason);
    }

    private bool TryDispatchPackageInstallUi(Action action)
    {
        if (action == null)
        {
            throw new ArgumentNullException(nameof(action));
        }
        if (uiScheduler.CanExecuteInline)
        {
            action();
            return true;
        }
        if (!uiScheduler.IsAvailable)
        {
            return false;
        }
        IUiScheduledOperation operation = uiScheduler.Schedule(
            action,
            UiSchedulePriority.Normal);
        if (!operation.IsAccepted)
        {
            return false;
        }
        _ = operation.Completion.ContinueWith(
            task => ReportPackageInstallWorkflowNotificationFailure(
                task.Exception?.GetBaseException()
                    ?? new OperationCanceledException(
                        "Package-install UI publication was canceled.")),
            CancellationToken.None,
            TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return true;
    }

    private async void PackageInstallWorkflowCompletionPublished(PackageInstallCompletionReceipt receipt)
    {
        try
        {
            await FileDbMutationReport.ShowPackageInstallAsync(FileDbMutationDialogs,
                BeMusicSeeker.Properties.Resources.Install, receipt?.CommandResult);
        }
        catch (Exception exception) { ReportPackageInstallWorkflowNotificationFailure(exception); }
    }

    private async void PackageInstallWorkflowFailurePublished(PackageInstallFailure failure)
    {
        try
        {
            if (failure?.Exception == null) { return; }
            if (failure.CommandResult?.SessionReceipt != null)
            {
                await FileDbMutationReport.ShowPackageInstallAsync(FileDbMutationDialogs,
                    BeMusicSeeker.Properties.Resources.Install, failure.CommandResult, failure.Exception);
                return;
            }
            UiDialogResult result = await FileDbMutationDialogs.ShowMessageAsync(new UiMessageRequest(
                BeMusicSeeker.Properties.Resources.Msg_failed_installation + Environment.NewLine + failure.Exception.Message,
                BeMusicSeeker.Properties.Resources.Error, MessageBoxButton.OK, MessageBoxImage.Hand, MessageBoxResult.OK));
            UiDialogRoute.ThrowIfNotShown(result, "Package install failure notification");
        }
        catch (Exception exception)
        {
            // 非同期receiverの通知失敗はPublish側の同期catchへ戻らないため、この境界で報告します。
            ReportPackageInstallWorkflowNotificationFailure(exception);
        }
    }

    private static void ReportPackageInstallWorkflowNotificationFailure(Exception exception)
    {
        NLogWrapper.FileLogger?.Error(exception, "package_install_workflow_notification_failed");
    }



    private void UpdateInstallEstimationProgressStatus(InstallEstimationProgressSnapshot snapshot)
    {
        DispatchMainChartListAction(() => ProgressHub.UpdateInstallEstimationProgress(snapshot));
    }

    private static void ShowUiMessage(
        IUiDialogService dialogService,
        string messageBoxText,
        string caption,
        MessageBoxImage icon,
        string routeName = "UI message dialog",
        MessageBoxResult defaultResult = MessageBoxResult.OK)
    {
        UiDialogResult result = dialogService
            .ShowMessageAsync(new UiMessageRequest(messageBoxText, caption, MessageBoxButton.OK, icon, defaultResult))
            .GetAwaiter()
            .GetResult();
        ThrowIfUiDialogNotShown(result, routeName);
    }

    private sealed class DefaultStartupLibraryInitializationFailurePresenter(IUiDialogService dialogService)
        : IStartupLibraryInitializationFailurePresenter
    {
        public void Present(StartupLibraryInitializationFailurePresentation presentation)
        {
            if (presentation == null)
            {
                throw new ArgumentNullException(nameof(presentation));
            }
            ShowUiMessage(
                dialogService,
                BeMusicSeeker.Properties.Resources.Msg_error_unexpected
                    + Environment.NewLine
                    + presentation.Exception,
                BeMusicSeeker.Properties.Resources.Error,
                MessageBoxImage.Hand,
                "Startup library initialization failure notification");
        }
    }

    private static void ThrowIfUiDialogNotShown(UiDialogResult result, string routeName)
    {
        if (result.Status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser)
        {
            return;
        }

        if (result.Status == UiDialogStatus.Failed)
        {
            throw CreateUiDialogDisplayException(routeName, result);
        }

        throw CreateUiDialogDisplayException(routeName, result);
    }

    private static UiDialogDisplayException CreateUiDialogDisplayException(string routeName, UiDialogResult result)
    {
        string message = result.Status == UiDialogStatus.Failed
            ? routeName + " failed."
            : routeName + " was not shown: " + result.Status;
        return new UiDialogDisplayException(message, result.Exception);
    }

    private sealed class UiDialogDisplayException : InvalidOperationException
    {
        internal UiDialogDisplayException()
        {
        }

        internal UiDialogDisplayException(string message)
            : base(message)
        {
        }

        internal UiDialogDisplayException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }

}
