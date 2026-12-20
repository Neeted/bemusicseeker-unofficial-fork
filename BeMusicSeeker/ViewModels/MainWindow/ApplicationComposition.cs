using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Update;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.Runtime;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Logging;
using Ribbit.Media.Audio;
using Ribbit.Net;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// アプリケーション起動時に ViewModel へ渡す production composition を構築します。
/// </summary>
internal sealed class ApplicationComposition : ISettingsDialogPlayerFactoryPort, IStartupLibraryFactory
{
    /// <summary>同じ構成の機能へ渡す、起動時に確定した実行条件を取得します。</summary>
    internal ApplicationRuntimeOptions RuntimeOptions { get; }

    /// <summary>構成が作るすべての所有者へ渡す、アプリ共通のダイアログ窓口を取得します。専用引数で差し替えられた経路を除き、通知と確認はこの窓口へ届きます。</summary>
    internal IUiDialogService DialogService { get; }

    /// <summary>プレイリスト作業領域とそのダイアログが使う通知・確認の窓口を取得します。専用の指定がなければ共通の窓口と同じです。</summary>
    internal IUiDialogService PlaylistWorkspaceDialogService { get; }

    /// <summary>Shares optional FS/DB terminal reporting across feature and view consumers.</summary>
    internal IUiDialogService FileDbMutationDialogs { get; }

    /// <summary>Gets the App-owned terminal save warning callback, usable after ordinary dialog shutdown.</summary>
    internal Action<Exception> ReportTerminalSettingsSaveFailure { get; }

    /// <summary>終了時に再起動失敗を通知するダイアログサービスを取得します。</summary>
    internal IUiDialogService RestartFailureDialogs { get; }

    /// <summary>再起動失敗を通知できなかった場合の既存の失敗報告処理を取得します。</summary>
    internal Action<Exception> ReportRestartFailure { get; }

    /// <summary>設定画面が確認と通知に使用するダイアログサービスを取得します。</summary>
    internal IUiDialogService SettingsDialogService { get; }

    private readonly Func<BmsLibraryOptionsSnapshot> bmsLibraryOptionsProvider;

    private readonly Func<StartupSettingsSnapshot> startupSettingsProvider;

    private readonly Func<PlaylistUrlCompletionOptionsSnapshot> playlistUrlCompletionOptionsProvider;

    private readonly Func<PlaylistUrlAcquisitionOptionsSnapshot> playlistUrlAcquisitionOptionsProvider;

    private readonly Func<BeatorajaBmtOptionsSnapshot> beatorajaBmtOptionsProvider;

    private readonly Func<CustomFolderOutputSettingsSnapshot> customFolderOutputSettingsProvider;

    private CustomFolderOutputSettingsSnapshot appliedCustomFolderOutputPlacement;

    private readonly IMainChartColumnSettingsStore mainChartColumnSettingsStore;

    private readonly IMainWindowViewSettingsStore mainWindowViewSettingsStore;

    private readonly IKeywordSearchHistorySettingsStore keywordSearchHistorySettingsStore;

    private readonly IKeywordSearchFavoritesSettingsStore keywordSearchFavoritesSettingsStore;

    private readonly IPlayHistoryDisplaySettingsStore playHistoryDisplaySettingsStore;

    private readonly ISettingsEditSession settingsEditSession;

    private readonly IPlaybackSettingsStore playbackSettingsStore;

    private readonly IPlayerSettingsGateway playerSettingsGateway;

    private readonly IAudioSettingsGateway audioSettingsGateway;

    private readonly IAudioDeviceCatalog audioDeviceCatalog;

    private readonly Func<InstallDestinationWorkflowSettingsSnapshot> installDestinationSettingsProvider;

    private readonly Func<IBMSPlayer> defaultBmsPlayerFactory;

    private readonly Action<Exception> reportSettingsApplyFailure;

    private readonly IBmsLibraryDialogService bmsLibraryDialogService;

    private readonly IUiScheduler uiScheduler;

    private readonly IApplicationLifetimePort applicationLifetime;

    private readonly ICultureCatalog cultureCatalog;

    private readonly ApplicationPathSnapshot applicationPathSnapshot;

    private readonly IRootFileEnumerator rootFileEnumerator;

    private readonly IChartFileScanner chartFileScanner;

    private readonly IExternalShellGateway externalShellGateway;

    private readonly IExternalProgramLaunchGateway externalProgramLaunchGateway;

    private readonly IExternalPlayerProcessGateway externalPlayerProcessGateway;

    private readonly IUpdaterProcessGateway updaterProcessGateway;

    private readonly ScoreViewerRegistrationWorkflowOwner scoreViewerRegistration;

    /// <summary>全機能と必須背景入力更新へ同じ論理受付を渡します。</summary>
    internal ChartFileOperationSynchronizer OperationAdmission { get; } = new();

    /// <summary>再構築前後のplaylistへ接続するP受付だけを構成の寿命で所有します。L・DB・同期処理・終了状態とは分離します。</summary>
    internal ChartFileOperationSynchronizer PlaylistOperationAdmission { get; } = new();

    /// <summary>新旧モデル・読取り・バックアップ・終了処理が共有する構成寿命のDB所有者です。</summary>
    internal ApplicationDatabaseScope DatabaseScope { get; } = new();

    private readonly IPackageInstallMutationPort packageInstallMutationPort;

    private readonly bool enableGitHubStarPrompt;

    /// <summary>同じ共通受付と明示されたプロセス・音声・入力列挙境界で本番の機能を構成します。</summary>
    /// <param name="runtimeOptions">起動境界またはfixtureが明示的に所有する配置と実行条件。</param>
    /// <param name="rootFileEnumerator">モデルとLR2入力に共通の任意グループ列挙境界。nullは通常経路です。</param>
    /// <param name="chartFileScanner">モデルの譜面入力を捕捉する任意の走査境界。省略時は通常の走査サービスを使います。</param>
    /// <param name="scoreViewerRegistrationGateway">Score Viewer 登録の network boundary。未指定時は production gateway を使います。</param>
    /// <param name="keywordSearchFavoritesSettingsStore">Keyword search Favorites persistence boundary。</param>
    /// <param name="fileDbMutationDialogService">ファイル/DB変更の結果通知。省略時は共通のダイアログ窓口を使います。</param>
    /// <param name="playlistWorkspaceDialogService">プレイリスト作業領域の確認と通知。省略時は共通のダイアログ窓口を使います。</param>
    /// <param name="reportTerminalSettingsSaveFailure">Appが所有する、終了時の設定保存失敗の警告。終了時のUIを持たない構成では省略します。</param>
    /// <param name="restartFailureDialogs">終了時の再起動失敗通知。省略時は共通のダイアログ窓口を使います。</param>
    /// <param name="reportRestartFailure">再起動失敗を通知できない場合の報告処理。</param>
    /// <param name="settingsDialogService">設定画面の確認と通知。省略時は共通のダイアログ窓口を使います。</param>
    /// <param name="packageInstallMutationPort">パッケージの変更処理。省略時は既存のライブラリ変更処理を使います。</param>
    /// <param name="libraryDialogService">ライブラリ操作の通知と確認。省略時は共通のダイアログ窓口を使い、モデルへ注入する窓口の実装を作ります。</param>
    /// <param name="enableGitHubStarPrompt">GitHubのスター依頼を有効にするか。既定は無効で、本番の起動入口だけが検証起動でない場合に有効にします。テストの構成が隔離した設定へ起動の回数を書かないためです。</param>
    /// <param name="dialogService">アプリ共通のダイアログ窓口（必須）。本番は構成の根（App）が作る一つを渡し、専用引数を省略した経路と構成が作る他の所有者へ同じ窓口を届けます。省略時に実際のダイアログ調停処理を暗黙に作らないのは、通知・確認の宣言を持たないテストが実際のダイアログへ到達することを避けるためで、テストは未宣言の要求を失敗にする窓口か、宣言した記録用の窓口を明示して渡します。null は <see cref="ArgumentNullException"/> です。</param>
    internal ApplicationComposition(
        ApplicationRuntimeOptions runtimeOptions,
        Func<BmsLibraryOptionsSnapshot> bmsLibraryOptionsProvider = null,
        Func<StartupSettingsSnapshot> startupSettingsProvider = null,
        Func<PlaylistUrlCompletionOptionsSnapshot> playlistUrlCompletionOptionsProvider = null,
        Func<PlaylistUrlAcquisitionOptionsSnapshot> playlistUrlAcquisitionOptionsProvider = null,
        Func<BeatorajaBmtOptionsSnapshot> beatorajaBmtOptionsProvider = null,
        Func<CustomFolderOutputSettingsSnapshot> customFolderOutputSettingsProvider = null,
        IMainChartColumnSettingsStore mainChartColumnSettingsStore = null,
        IKeywordSearchHistorySettingsStore keywordSearchHistorySettingsStore = null,
        IPlayHistoryDisplaySettingsStore playHistoryDisplaySettingsStore = null,
        ISettingsEditSession settingsEditSession = null,
        Func<IBMSPlayer> defaultBmsPlayerFactory = null,
        Func<InstallDestinationWorkflowSettingsSnapshot> installDestinationSettingsProvider = null,
        Action<Exception> reportSettingsApplyFailure = null,
        IUiDialogService playlistWorkspaceDialogService = null,
        IUiScheduler uiScheduler = null,
        IApplicationLifetimePort applicationLifetime = null,
        ICultureCatalog cultureCatalog = null,
        IRootFileEnumerator rootFileEnumerator = null,
        IExternalShellGateway externalShellGateway = null,
        IExternalPlayerProcessGateway externalPlayerProcessGateway = null,
        IUpdaterProcessGateway updaterProcessGateway = null,
        IAudioDeviceCatalog audioDeviceCatalog = null,
        IScoreViewerRegistrationGateway scoreViewerRegistrationGateway = null,
        IExternalProgramLaunchGateway externalProgramLaunchGateway = null,
        IKeywordSearchFavoritesSettingsStore keywordSearchFavoritesSettingsStore = null,
        IUiDialogService fileDbMutationDialogService = null,
        Action<Exception> reportTerminalSettingsSaveFailure = null,
        IUiDialogService restartFailureDialogs = null,
        Action<Exception> reportRestartFailure = null,
        IUiDialogService settingsDialogService = null,
        IPackageInstallMutationPort packageInstallMutationPort = null,
        IChartFileScanner chartFileScanner = null,
        IUiDialogService libraryDialogService = null,
        IUiDialogService dialogService = null,
        bool enableGitHubStarPrompt = false)
    {
        RuntimeOptions = runtimeOptions ?? throw new ArgumentNullException(nameof(runtimeOptions));
        this.enableGitHubStarPrompt = enableGitHubStarPrompt;
        this.settingsEditSession = settingsEditSession
            ?? BeMusicSeeker.Models.SettingsEditSession.CreateDefault();
        this.applicationLifetime = applicationLifetime
            ?? throw new ArgumentNullException(nameof(applicationLifetime));
        this.cultureCatalog = cultureCatalog
            ?? throw new ArgumentNullException(nameof(cultureCatalog));
        this.rootFileEnumerator = rootFileEnumerator;
        this.chartFileScanner = chartFileScanner;
        applicationPathSnapshot = runtimeOptions.Paths;
        this.externalShellGateway = externalShellGateway ?? ExternalShellGatewayPolicy.Current;
        this.externalProgramLaunchGateway = externalProgramLaunchGateway ?? ExternalProgramLaunchGatewayPolicy.Current;
        this.externalPlayerProcessGateway = externalPlayerProcessGateway ?? ExternalPlayerProcessGatewayPolicy.Current;
        this.updaterProcessGateway = updaterProcessGateway ?? UpdaterProcessGatewayPolicy.Current;
        Settings registrationSettings = this.settingsEditSession.Values;
        Lr2ConfigSession registrationSession = Lr2ConfigSession;
        BmsRootRegistrations = new BmsRootRegistrationStore(registrationSettings,
            () => registrationSession.TryResolve(registrationSettings.LR2ConfigXmlPath, Lr2EffectiveRoot.Resolve(registrationSettings), out Lr2ConfigOwner owner) ? owner : null,
            () => Volatile.Read(ref appliedCustomFolderOutputPlacement),
            placement => Volatile.Write(ref appliedCustomFolderOutputPlacement, placement));
        playbackSettingsStore = new SettingsPlaybackSettingsStore(() => this.settingsEditSession.Values);
        playerSettingsGateway = new SettingsPlayerSettingsGateway(() => this.settingsEditSession.Values);
        audioSettingsGateway = new SettingsAudioGateway(() => this.settingsEditSession.Values);
        this.audioDeviceCatalog = audioDeviceCatalog ?? new BassAudioDeviceCatalog();
        this.defaultBmsPlayerFactory = defaultBmsPlayerFactory
            ?? (() => new InternalBMSAutoPlayerSoundOnly(playerSettingsGateway, runtimeOptions.TestSession?.NullOutputPlayback == true
                ? new NullOutputPlaybackRuntime() : new BassAudioPlaybackRuntime()));
        this.uiScheduler = uiScheduler
            ?? throw new ArgumentNullException(nameof(uiScheduler));
        this.reportSettingsApplyFailure = reportSettingsApplyFailure;
        ReportTerminalSettingsSaveFailure = reportTerminalSettingsSaveFailure;
        DialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        RestartFailureDialogs = restartFailureDialogs ?? DialogService;
        ReportRestartFailure = reportRestartFailure ?? reportSettingsApplyFailure;
        SettingsDialogService = settingsDialogService ?? DialogService;
        this.packageInstallMutationPort = packageInstallMutationPort;
        PlaylistWorkspaceDialogService = playlistWorkspaceDialogService ?? DialogService;
        scoreViewerRegistration = CreateScoreViewerRegistrationWorkflowOwner(scoreViewerRegistrationGateway ?? new AppScoreViewerRegistrationGateway());
        FileDbMutationDialogs = fileDbMutationDialogService ?? DialogService;
        bmsLibraryDialogService = new BmsLibraryDialogService(libraryDialogService ?? DialogService, this.uiScheduler);
        appliedCustomFolderOutputPlacement = CustomFolderOutputSettingsSnapshot.CreateCurrent(this.settingsEditSession.Values);
        this.bmsLibraryOptionsProvider = bmsLibraryOptionsProvider
            ?? (() => BmsLibraryOptionsSnapshot.CreateCurrent(this.settingsEditSession.Values, Volatile.Read(ref appliedCustomFolderOutputPlacement)));
        this.startupSettingsProvider = startupSettingsProvider
            ?? (() => StartupSettingsSnapshot.CreateCurrent(this.settingsEditSession.Values));
        this.playlistUrlCompletionOptionsProvider = playlistUrlCompletionOptionsProvider
            ?? (() => PlaylistUrlCompletionOptionsSnapshot.CreateCurrent(this.settingsEditSession.Values));
        this.playlistUrlAcquisitionOptionsProvider = playlistUrlAcquisitionOptionsProvider
            ?? (() => PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(this.settingsEditSession.Values));
        this.beatorajaBmtOptionsProvider = beatorajaBmtOptionsProvider
            ?? (() => BeatorajaBmtOptionsSnapshot.CreateCurrent(this.settingsEditSession.Values));
        this.customFolderOutputSettingsProvider = customFolderOutputSettingsProvider
            ?? (() => CustomFolderOutputSettingsSnapshot.CreateCurrent(this.settingsEditSession.Values, Volatile.Read(ref appliedCustomFolderOutputPlacement)));
        this.mainChartColumnSettingsStore = mainChartColumnSettingsStore
            ?? new SettingsMainChartColumnSettingsStore(() => this.settingsEditSession.Values);
        mainWindowViewSettingsStore = new SettingsMainWindowViewSettingsStore(() => this.settingsEditSession.Values);
        this.keywordSearchHistorySettingsStore = keywordSearchHistorySettingsStore
            ?? new SettingsKeywordSearchHistorySettingsStore(() => this.settingsEditSession.Values);
        this.keywordSearchFavoritesSettingsStore = keywordSearchFavoritesSettingsStore
            ?? new SettingsKeywordSearchHistorySettingsStore(() => this.settingsEditSession.Values);
        this.playHistoryDisplaySettingsStore = playHistoryDisplaySettingsStore
            ?? new SettingsPlayHistoryDisplaySettingsStore(() => this.settingsEditSession.Values);
        this.installDestinationSettingsProvider = installDestinationSettingsProvider
            ?? (() => InstallDestinationWorkflowSettingsSnapshot.CreateCurrent(this.settingsEditSession.Values));
    }

    internal Func<BmsLibraryOptionsSnapshot> BmsLibraryOptionsProvider => bmsLibraryOptionsProvider;

    internal Func<StartupSettingsSnapshot> StartupSettingsProvider => startupSettingsProvider;

    internal Func<PlaylistUrlCompletionOptionsSnapshot> PlaylistUrlCompletionOptionsProvider => playlistUrlCompletionOptionsProvider;

    internal Func<PlaylistUrlAcquisitionOptionsSnapshot> PlaylistUrlAcquisitionOptionsProvider => playlistUrlAcquisitionOptionsProvider;

    internal Func<BeatorajaBmtOptionsSnapshot> BeatorajaBmtOptionsProvider => beatorajaBmtOptionsProvider;

    internal Func<CustomFolderOutputSettingsSnapshot> CustomFolderOutputSettingsProvider => customFolderOutputSettingsProvider;

    internal IMainChartColumnSettingsStore MainChartColumnSettingsStore => mainChartColumnSettingsStore;

    internal IMainWindowViewSettingsStore MainWindowViewSettingsStore => mainWindowViewSettingsStore;

    internal IKeywordSearchHistorySettingsStore KeywordSearchHistorySettingsStore => keywordSearchHistorySettingsStore;

    /// <summary>
    /// Gets the settings boundary used to persist normal and summary Favorites.
    /// </summary>
    internal IKeywordSearchFavoritesSettingsStore KeywordSearchFavoritesSettingsStore => keywordSearchFavoritesSettingsStore;

    internal IPlayHistoryDisplaySettingsStore PlayHistoryDisplaySettingsStore => playHistoryDisplaySettingsStore;

    internal Func<InstallDestinationWorkflowSettingsSnapshot> InstallDestinationSettingsProvider =>
        installDestinationSettingsProvider;

    /// <summary>初回設定・ライブラリ・プレイヤー再生成をまたいで同じLR2正本を保持します。</summary>
    internal Lr2ConfigSession Lr2ConfigSession { get; } = new();

    /// <summary>構成で共有する確定登録の保存と読取りです。</summary>
    internal BmsRootRegistrationStore BmsRootRegistrations { get; }

    internal ISettingsEditSession SettingsEditSession => settingsEditSession;

    /// <summary>確認窓は確定した内蔵プレイヤーの時刻解釈・出力を、準備または試聴の開始時に捕捉します。</summary>
    internal PlayerSettingsSnapshot CapturePlayerSettings() => playerSettingsGateway.CaptureSnapshot();

    internal IUiScheduler UiScheduler => uiScheduler;

    internal IApplicationLifetimePort ApplicationLifetime => applicationLifetime;

    internal ICultureCatalog CultureCatalog => cultureCatalog;

    internal ApplicationPathSnapshot ApplicationPathSnapshot => applicationPathSnapshot;

    internal IExternalShellGateway ExternalShellGateway => externalShellGateway;

    internal IExternalProgramLaunchGateway ExternalProgramLaunchGateway => externalProgramLaunchGateway;


    internal MainChartListViewModel CreateMainChartListViewModel(
        Action<Action> dispatchPresentationAction,
        Action<string> log)
    {
        return new MainChartListViewModel(
            dispatchPresentationAction,
            log,
            mainChartColumnSettingsStore);
    }

    /// <summary>プレイリストの通信・表示と、所有入力付き要求の寿命を受け取る共通導入受付を接続します。</summary>
    internal PlaylistWorkspaceViewModel CreatePlaylistWorkspaceViewModel(
        Action<Action> dispatchPresentationAction,
        MainChartListViewModel mainChartList,
        Func<BMSPlaylist> tablesProvider,
        Func<IEnumerable<BMSTable>> tableSnapshotProvider,
        Action<string> detailViewLog,
        Action<string> detailRetentionLog,
        Func<DroppedInstallBatchRequest, bool> playlistUrlInstallSink,
        Action<Uri> playlistUrlBrowserOpenSink,
        Action<Exception, string> externalPlaylistImportWarningLog,
        Action<string> externalPlaylistImportInfoLog,
        Action<Exception, string> beatorajaTableUrlImportWarningLog,
        Action<string> beatorajaTableUrlImportInfoLog,
        Func<BMSLibrary> libraryProvider,
        Func<Lr2ConfigOwner> lr2ConfigProvider,
        Action<string> summaryBulkWarningLog,
        ObservableCollection<BMSTable> emptyPlaylistTreeSource,
        Func<string, Func<Task>, bool> playlistLibraryIndexPrewarmScheduler,
        Func<bool> playlistReloadCleanupStartupOperableProvider,
        Func<MainViewUpdateMode> playlistReloadCleanupCurrentTreeModeProvider,
        Func<Task> playlistReloadCleanupDispatcherIdleWaiter,
        Func<bool> playlistReloadCleanupShutdownRequestedProvider,
        Action playlistReloadCleanupGarbageCollector,
        Action<string> playlistReloadLog,
        Action<Exception, string> playlistSyncFailureLog,
        Func<string, Func<Task>, bool> playlistExternalSyncScheduler,
        Func<string, Func<Task>, bool> playlistReferenceApplyScheduler,
        Func<Action, Task> playlistRestoreUiApplyScheduler,
        Func<bool> playlistRestoreUiThreadCheck,
        Func<Task> playlistUrlInstallCompletionProvider,
        Func<BMSLibrary, bool, PlaylistCollectionAdmission> playlistCollectionAdmission = null,
        Func<BMSLibrary, IPlaylistManualInstallSession> playlistManualInstallSessionFactory = null)
    {
        var playlistPropertySaveService = new PlaylistPropertySaveService(
            tablesProvider,
            libraryProvider,
            lr2ConfigProvider,
            customFolderOutputSettingsProvider);
        var playlistWorkspace = new PlaylistWorkspaceViewModel(
            dispatchPresentationAction,
            mainChartList,
            new PlaylistDetailBuildState(),
            new PlaylistDetailViewState(),
            detailViewLog,
            detailRetentionLog,
            customFolderOutputSettingsProvider,
            new PlaylistUrlAcquisitionWorkflow(
                new AppPlaylistUrlDownloadGateway(),
                detailViewLog),
            PlaylistExternalPackageLookupService.CreateDefault(),
            playlistUrlAcquisitionOptionsProvider,
            playlistUrlInstallSink,
            playlistUrlBrowserOpenSink,
            externalPlaylistImportWarningLog,
            externalPlaylistImportInfoLog,
            beatorajaTableUrlImportWarningLog,
            beatorajaTableUrlImportInfoLog,
            mainChartColumnSettingsStore,
            new PlaylistSummaryBmtSortCoordinator(tablesProvider, tableSnapshotProvider),
            keywordSearchHistorySettingsStore,
            keywordSearchFavoritesSettingsStore,
            tablesProvider,
            playlistPropertySaveService,
            libraryProvider,
            lr2ConfigProvider,
            summaryBulkWarningLog,
            emptyPlaylistTreeSource,
            playlistLibraryIndexPrewarmScheduler,
            playlistReloadCleanupStartupOperableProvider,
            playlistReloadCleanupCurrentTreeModeProvider,
            playlistReloadCleanupDispatcherIdleWaiter,
            playlistReloadCleanupShutdownRequestedProvider,
            playlistReloadCleanupGarbageCollector,
            playlistReloadLog,
            playlistSyncFailureLog,
            playlistExternalSyncScheduler,
            playlistReferenceApplyScheduler,
            playlistRestoreUiApplyScheduler,
            playlistRestoreUiThreadCheck,
            PlaylistWorkspaceDialogService,
            PlaylistOperationAdmission,
            playlistUrlInstallCompletionProvider,
            playlistCollectionAdmission,
            playlistManualInstallSessionFactory);
        return playlistWorkspace;
    }

    internal IPlaylistDetailDataSource CreatePlaylistDetailDataSource(
        BMSLibrary library,
        BMSPlaylist playlists,
        MainChartListViewModel mainChartList)
    {
        if (mainChartList == null)
        {
            throw new ArgumentNullException(nameof(mainChartList));
        }
        return new PlaylistDetailDataSource(library, playlists, mainChartList.RowProjection);
    }

    internal SettingsDialogViewModel CreateSettingDialogViewModel(
        ISettingsDialogStatePort statePort,
        ISettingsDialogWorkspacePort workspacePort,
        ISettingsDialogCustomFolderOutputPort customFolderOutputPort,
        ISettingsDialogPlayHistoryPort playHistoryPort,
        ISettingsDialogSearchRootRuntimePort searchRootRuntimePort,
        ISettingsDialogPlayerFactoryPort playerFactoryPort,
        ISettingsDialogPlaybackRuntimePort playbackRuntimePort,
        Lr2SongDbSyncWorkflowOwner lr2SongDbSyncWorkflow,
        Func<OperationModeRestartRequest, Task<bool>> requestOperationModeRestart = null)
    {
        IUiDialogService schemaDialogs = SettingsDialogService;
        ILr2PlayHistorySchemaUninstallDialogPort schemaWindowDialogs = new Lr2PlayHistorySchemaUninstallDialogPort(schemaDialogs);
        return new SettingsDialogViewModel(
            DatabaseScope,
            statePort,
            workspacePort,
            customFolderOutputPort,
            playHistoryPort,
            searchRootRuntimePort,
            playerFactoryPort,
            playbackRuntimePort,
            lr2SongDbSyncWorkflow,
            settingsEditSession,
            new ApplicationDataUninstallWorkflowOwner(schemaDialogs, new Lr2ApplicationDataUninstallStore(DatabaseScope)),
            schemaDialogs,
            playHistoryDisplaySettingsStore: playHistoryDisplaySettingsStore,
            reportApplyFailure: reportSettingsApplyFailure,
            requestOperationModeRestart: requestOperationModeRestart,
            applicationLifetime: applicationLifetime,
            cultureCatalog: cultureCatalog,
            externalShellGateway: externalShellGateway,
            applicationPathSnapshot: applicationPathSnapshot,
            schemaWindowDialogs: schemaWindowDialogs,
            audioDeviceTestWorkflow: new AudioDeviceTestWorkflowOwner(
                playbackRuntimePort,
                new BassAudioDeviceTestRuntime(applicationPathSnapshot)),
            audioDeviceCatalog: audioDeviceCatalog,
            audioSettingsGateway: audioSettingsGateway,
            operationAdmission: OperationAdmission,
            lr2ConfigSession: Lr2ConfigSession,
            bmsRootRegistrations: BmsRootRegistrations,
            publishOutputPlacement: placement => Volatile.Write(ref appliedCustomFolderOutputPlacement, placement),
            uiScheduler: uiScheduler);
    }

    /// <summary>メイン画面の譜面操作・閲覧と起動処理の担当を、構成寿命で共有する依存へ接続します。</summary>
    internal MainWindowChildComposition CreateMainWindowChildComposition(
        MainChartListViewModel mainChartList,
        PlaylistWorkspaceViewModel playlistWorkspace,
        Func<IBMSPlayer> bmsPlayerFactory,
        ChartFileOperationSynchronizer chartFileOperations,
        Action<string> mainViewLog,
        Action<Action> dispatchMainChartListAction,
        Action<string> mainViewLogWarning,
        Func<Action, bool> dispatchPackageInstallUi,
        Func<BMSLibrary> installDestinationLibraryProvider,
        StartupProgressWorkflowOwner startupProgressWorkflowOwner,
        Action<Exception> reportPackageInstallWorkflowNotificationFailure = null,
        Func<BMSLibrary, Action<MaintenanceWorkflowProgress>, CancellationToken, LibraryFileMutationCapability, MaintenanceReadFailureCollector, MaintenanceWorkflowResult> maintenanceRescanExecutor = null,
        Func<Action, Task> maintenanceRescanScheduler = null,
        Action<string> maintenanceRescanLog = null,
        Action<Exception> reportMaintenanceRescanWorkflowNotificationFailure = null,
        Action<Exception> reportMaintenanceRescanWorkflowFailure = null,
        Func<Func<Task>, Task> folderAutoRenameScheduler = null,
        Action<string> folderAutoRenameLog = null,
        Action<Exception> reportFolderAutoRenameNotificationFailure = null,
        Action<Exception> reportFolderAutoRenameFailure = null,
        ScoreViewerRegistrationWorkflowOwner scoreViewerRegistrationWorkflow = null,
        Func<BMSLibrary> zeroNoteLibraryProvider = null,
        Func<BMSLibrary> packageCatalogLibraryProvider = null,
        Func<bool> showDuplicateFileCheckConfirmProvider = null,
        Func<BMSLibrary> duplicateMaintenanceLibraryProvider = null,
        Func<BMSLibrary> selectedChartMutationLibraryProvider = null,
        Func<BMSLibrary> selectedChartResourceHealthLibraryProvider = null,
        Func<BMSLibrary> chartInfoParseFailureRemovalLibraryProvider = null,
        Func<Action, Task> chartInfoParseFailureRemovalScheduler = null,
        Func<SelectedChartAudioConversionSettingsSnapshot> selectedChartAudioConversionSettingsProvider = null,
        Func<EncoderType, string, bool> selectedChartAudioConversionEncoderAvailability = null,
        ISelectedChartAudioConversionExecutor selectedChartAudioConversionExecutor = null,
        Lr2SongDbSyncWorkflowOwner lr2SongDbSyncWorkflow = null,
        Func<string, bool> selectedChartExternalActionFileExists = null,
        Action<string> libraryFolderTreeLog = null,
        Action<string> libraryFolderTreeLogWarning = null,
        IExternalShellGateway externalShellGateway = null,
        IPackageInstallMutationPort packageInstallMutationPort = null)
    {
        externalShellGateway ??= this.externalShellGateway;
        return new MainWindowChildComposition(
            RuntimeOptions.UpdateManifestUrl,
            RuntimeOptions.RestartArguments,
            selectedChartAudioConversionExecutor ?? new BassSelectedChartAudioConversionExecutor(),
            mainChartList,
            playlistWorkspace,
            bmsPlayerFactory,
            uiScheduler,
            DialogService,
            playbackSettingsStore,
            keywordSearchHistorySettingsStore,
            chartFileOperations,
            mainViewLog,
            dispatchMainChartListAction,
            mainViewLogWarning,
            dispatchPackageInstallUi,
            installDestinationLibraryProvider,
            installDestinationSettingsProvider,
            LongPathFileSystem.DirectoryExists,
            externalShellGateway.OpenDirectory,
            startupProgressWorkflowOwner,
            reportPackageInstallWorkflowNotificationFailure,
            maintenanceRescanExecutor,
            maintenanceRescanScheduler,
            maintenanceRescanLog,
            reportMaintenanceRescanWorkflowNotificationFailure,
            reportMaintenanceRescanWorkflowFailure,
            folderAutoRenameScheduler,
            folderAutoRenameLog,
            reportFolderAutoRenameNotificationFailure,
            reportFolderAutoRenameFailure,
            FileDbMutationDialogs,
            scoreViewerRegistrationWorkflow ?? scoreViewerRegistration,
            zeroNoteLibraryProvider,
            packageCatalogLibraryProvider,
            showDuplicateFileCheckConfirmProvider,
            // 衝突の説明は、統合の設定の捕捉と同じ現在の設定値を、読むたびに取得する。ツールチップの表示のたびに呼ばれるため、
            // ファイルを確認する全項目の捕捉（BmsLibraryOptionsSnapshot.CreateCurrent）は作らず、必要な二つの値だけを読む。
            () =>
            {
                Settings values = settingsEditSession.Values;
                return new DuplicateMergeOverwriteSettings(values.EnableSmartComponentOverwrite, values.KeepSmartOverwriteProtectedFilesByRenaming);
            },
            duplicateMaintenanceLibraryProvider,
            selectedChartMutationLibraryProvider,
            selectedChartResourceHealthLibraryProvider,
            chartInfoParseFailureRemovalLibraryProvider,
            chartInfoParseFailureRemovalScheduler,
            selectedChartAudioConversionSettingsProvider
                ?? (() => SelectedChartAudioConversionSettingsSnapshot.CreateCurrent(audioSettingsGateway.CaptureEncodingSettings())),
            selectedChartAudioConversionEncoderAvailability
                ?? audioDeviceCatalog.IsEncoderAvailable,
            lr2SongDbSyncWorkflow,
            selectedChartExternalActionFileExists,
            libraryFolderTreeLog,
            libraryFolderTreeLogWarning,
            externalShellGateway,
            applicationPathSnapshot,
            updaterProcessGateway,
            settingsProvider: () => settingsEditSession.Values,
            externalProgramLaunchGateway: externalProgramLaunchGateway,
            keywordSearchFavoritesSettingsStore: keywordSearchFavoritesSettingsStore,
            packageInstallMutationPort: packageInstallMutationPort ?? this.packageInstallMutationPort,
            exitForUnrestoredDestination: applicationLifetime.ExitForUnrestoredDestination,
            playlistOperationAdmission: PlaylistOperationAdmission,
            reportPlaybackSettingsSaveFailure: reportSettingsApplyFailure,
            enableGitHubStarPrompt: enableGitHubStarPrompt);
    }

    private ScoreViewerRegistrationWorkflowOwner CreateScoreViewerRegistrationWorkflowOwner(IScoreViewerRegistrationGateway gateway)
    {
        Action<Exception, string> warningLog = (exception, message) =>
        {
            if (exception == null)
            {
                NLogWrapper.FileLogger?.Warn(message);
            }
            else
            {
                NLogWrapper.FileLogger?.Warn(exception, message);
            }
        };
        return new ScoreViewerRegistrationWorkflowOwner(
            gateway,
            new WpfScoreViewerRegistrationInteraction(
                warningLog,
                externalShellGateway,
                PlaylistWorkspaceDialogService),
            () => settingsEditSession.Values.ShowScoreViewerRegisterConfirmMsg,
            warningLog,
            OperationAdmission,
            new ScoreViewerRegistrationCatalogue(applicationPathSnapshot.ScoreViewerExclusionsPath));
    }

    /// <summary>プレイヤーも構成が保持する採用済み正本を使います。</summary>
    /// <remarks>新しく読み込む場合の相対登録の基準は、確定設定の実効LR2ルートです。採用済みの所有者はそのまま返します。</remarks>
    internal Lr2ConfigOwner ResolveLr2Config(string path) => Lr2ConfigSession.Resolve(path, Lr2EffectiveRoot.Resolve(settingsEditSession.Values));

    internal IBMSPlayer CreateBmsPlayer(
        StartupSettingsSnapshot startupSettings,
        Func<Lr2ConfigOwner> createLr2PlayerConfig)
    {
        if (startupSettings == null)
        {
            throw new ArgumentNullException(nameof(startupSettings));
        }
        if (startupSettings.PlaybackPlayer == PlaybackPlayerKind.Ubmplay)
        {
            return new uBMplay(startupSettings.uBMplayPath, playerSettingsGateway, externalPlayerProcessGateway);
        }
        if (startupSettings.PlaybackPlayer == PlaybackPlayerKind.BmiIdxView)
        {
            return new BMIIDXView2015(startupSettings.BMIIDXViewPath, playerSettingsGateway, externalPlayerProcessGateway);
        }
        if (startupSettings.PlaybackPlayer == PlaybackPlayerKind.Lr2 && File.Exists(startupSettings.LR2bodyPath))
        {
            if (createLr2PlayerConfig == null)
            {
                throw new ArgumentNullException(nameof(createLr2PlayerConfig));
            }
            return new LR2body(startupSettings.LR2bodyPath, createLr2PlayerConfig(), playerSettingsGateway, externalPlayerProcessGateway);
        }
        return null;
    }

    internal IBMSPlayer CreateDefaultBmsPlayer()
    {
        return defaultBmsPlayerFactory()
            ?? throw new InvalidOperationException("Default playback player factory returned null.");
    }

    internal IBMSPlayer CreateBmsPlayerForSettings(StartupSettingsSnapshot settings)
    {
        if (settings == null)
        {
            throw new ArgumentNullException(nameof(settings));
        }
        IBMSPlayer player = CreateBmsPlayer(
            settings,
            () => ResolveLr2Config(settings.LR2ConfigXmlPath));
        if (player != null)
        {
            return player;
        }
        if (settings.PlaybackPlayer == PlaybackPlayerKind.Lr2)
        {
            throw new InvalidOperationException("Configured LR2 playback player could not be created.");
        }
        return CreateDefaultBmsPlayer();
    }

    IBMSPlayer ISettingsDialogPlayerFactoryPort.CreateDefaultBmsPlayer()
        => CreateDefaultBmsPlayer();

    IBMSPlayer ISettingsDialogPlayerFactoryPort.CreateBmsPlayerForSettings(StartupSettingsSnapshot settings)
        => CreateBmsPlayerForSettings(settings);

    /// <summary>個別のモデル・DB・終了状態を持つライブラリへ、構成の寿命のLとPを明示接続します。</summary>
    internal BMSLibrary CreateBmsLibrary(LibraryProfile libraryProfile)
    {
        if (libraryProfile == null)
        {
            throw new ArgumentNullException(nameof(libraryProfile));
        }
        return new BMSLibrary(
            DatabaseScope,
            RuntimeOptions.DatabaseLoadOptions,
            libraryProfile.SongDbPath,
            libraryProfile.Lr2ConfigOwner,
            libraryProfile.Lr2ScoreDbPath,
            fileMutationService: null,
            dialogService: bmsLibraryDialogService,
            libraryProfile.StartupRequiredFileScanReason,
            bmsLibraryOptionsProvider,
            uiScheduler,
            applicationPathSnapshot,
            BmsRootRegistrations,
            chartFileScanner: chartFileScanner,
            rootFileEnumerator: rootFileEnumerator,
            operationAdmission: OperationAdmission,
            playlistOperationAdmission: PlaylistOperationAdmission);
    }

    /// <summary>
    /// 同じprofileで作ったライブラリへplaylistを接続し、そのライブラリからP受付を借用します。
    /// </summary>
    /// <param name="libraryProfile">起動要求で捕捉した変更不能なprofile。</param>
    /// <param name="library">同じprofileから構築したライブラリ。対象・DB・終了状態はこの接続に属します。</param>
    /// <returns>個別storeのplaylist。再構築前後のP共有だけで旧対象を現行として扱いません。</returns>
    internal BMSPlaylist CreateBmsPlaylist(LibraryProfile libraryProfile, BMSLibrary library)
    {
        if (libraryProfile == null)
        {
            throw new ArgumentNullException(nameof(libraryProfile));
        }
        if (library == null)
        {
            throw new ArgumentNullException(nameof(library));
        }

        return new BMSPlaylist(
            new BmsPlaylistLibraryBindings(library),
            libraryProfile.SongDbPath,
            libraryProfile.Lr2ConfigOwner,
            libraryProfile.Lr2ScoreDbPath,
            playlistUrlCompletionOptionsProvider,
            beatorajaBmtOptionsProvider,
            customFolderOutputSettingsProvider,
            applicationPathSnapshot,
            uiScheduler,
            externalNetworkOptionsProvider: () => PlaylistExternalNetworkOptionsSnapshot.CreateCurrent(settingsEditSession.Values));
    }

    BMSLibrary IStartupLibraryFactory.CreateBmsLibrary(LibraryProfile libraryProfile)
        => CreateBmsLibrary(libraryProfile);

    BMSPlaylist IStartupLibraryFactory.CreateBmsPlaylist(LibraryProfile libraryProfile, BMSLibrary library)
        => CreateBmsPlaylist(libraryProfile, library);

    internal MainWindowViewModel CreateMainWindowViewModel()
    {
        return new MainWindowViewModel(this, this);
    }
}

/// <summary>
/// Constructs the child graph owned by one main-window ViewModel.
/// </summary>
internal sealed class MainWindowChildComposition
{
    /// <summary>
    /// 検索設定の保存境界と譜面操作・閲覧・起動処理の依存を明示して、画面寿命の担当を構成します。
    /// </summary>
    /// <param name="keywordSearchFavoritesSettingsStore">通常一覧・概要で共有するお気に入り設定の保存境界。</param>
    /// <param name="dialogService">再生・導入先・メンテナンス・選択譜面の操作など、画面寿命の担当が使う構成共通のダイアログ窓口。担当ごとの専用引数は持たず、すべてこの窓口へ接続します。例外として、フォルダ自動リネームは構成のファイル/DB変更の窓口（<paramref name="folderAutoRenameDialogService"/>）を使います。</param>
    /// <param name="duplicateMergeOverwriteSettingsProvider">統合が使う現在の上書きの設定を返します。統合候補一覧が衝突の説明を読むたびに呼びます。</param>
    /// <param name="exitForUnrestoredDestination">操作終端後に通常Closeを通さず最終終了する境界。</param>
    /// <param name="playlistOperationAdmission">構成寿命で共有するPの新規受付を閉じるための既存owner。</param>
    /// <param name="updateManifestUrl">起動時に捕捉済みの更新URL。妥当性の検査は更新確認処理へ委ねます。</param>
    /// <param name="restartArguments">起動時に捕捉済みの再起動引数。動作モード変更の再起動と同じ値を更新後の再起動へ引き継ぎます。</param>
    /// <param name="enableGitHubStarPrompt">GitHubのスター依頼を有効にするか。既定は無効で、検証起動でない通常起動だけが有効にします。有効にする場合は <paramref name="settingsProvider"/> と <paramref name="dispatchPackageInstallUi"/> が必要です。</param>
    internal MainWindowChildComposition(
        string updateManifestUrl,
        IReadOnlyList<string> restartArguments,
        ISelectedChartAudioConversionExecutor selectedChartAudioConversionExecutor,
        MainChartListViewModel mainChartList,
        PlaylistWorkspaceViewModel playlistWorkspace,
        Func<IBMSPlayer> bmsPlayerFactory,
        IUiScheduler uiScheduler,
        IUiDialogService dialogService,
        IPlaybackSettingsStore playbackSettingsStore,
        IKeywordSearchHistorySettingsStore keywordSearchHistorySettingsStore,
        ChartFileOperationSynchronizer chartFileOperations,
        Action<string> mainViewLog,
        Action<Action> dispatchMainChartListAction,
        Action<string> mainViewLogWarning,
        Func<Action, bool> dispatchPackageInstallUi,
        Func<BMSLibrary> installDestinationLibraryProvider,
        Func<InstallDestinationWorkflowSettingsSnapshot> installDestinationSettingsProvider,
        Func<string, bool> libraryFolderTreeDirectoryExists,
        Func<string, ExplorerOpenResult> libraryFolderTreeExplorerOpen,
        StartupProgressWorkflowOwner startupProgressWorkflowOwner,
        Action<Exception> reportPackageInstallWorkflowNotificationFailure = null,
        Func<BMSLibrary, Action<MaintenanceWorkflowProgress>, CancellationToken, LibraryFileMutationCapability, MaintenanceReadFailureCollector, MaintenanceWorkflowResult> maintenanceRescanExecutor = null,
        Func<Action, Task> maintenanceRescanScheduler = null,
        Action<string> maintenanceRescanLog = null,
        Action<Exception> reportMaintenanceRescanWorkflowNotificationFailure = null,
        Action<Exception> reportMaintenanceRescanWorkflowFailure = null,
        Func<Func<Task>, Task> folderAutoRenameScheduler = null,
        Action<string> folderAutoRenameLog = null,
        Action<Exception> reportFolderAutoRenameNotificationFailure = null,
        Action<Exception> reportFolderAutoRenameFailure = null,
        IUiDialogService folderAutoRenameDialogService = null,
        ScoreViewerRegistrationWorkflowOwner scoreViewerRegistrationWorkflow = null,
        Func<BMSLibrary> zeroNoteLibraryProvider = null,
        Func<BMSLibrary> packageCatalogLibraryProvider = null,
        Func<bool> showDuplicateFileCheckConfirmProvider = null,
        Func<DuplicateMergeOverwriteSettings> duplicateMergeOverwriteSettingsProvider = null,
        Func<BMSLibrary> duplicateMaintenanceLibraryProvider = null,
        Func<BMSLibrary> selectedChartMutationLibraryProvider = null,
        Func<BMSLibrary> selectedChartResourceHealthLibraryProvider = null,
        Func<BMSLibrary> chartInfoParseFailureRemovalLibraryProvider = null,
        Func<Action, Task> chartInfoParseFailureRemovalScheduler = null,
        Func<SelectedChartAudioConversionSettingsSnapshot> selectedChartAudioConversionSettingsProvider = null,
        Func<EncoderType, string, bool> selectedChartAudioConversionEncoderAvailability = null,
        Lr2SongDbSyncWorkflowOwner lr2SongDbSyncWorkflow = null,
        Func<string, bool> selectedChartExternalActionFileExists = null,
        Action<string> libraryFolderTreeLog = null,
        Action<string> libraryFolderTreeLogWarning = null,
        IExternalShellGateway externalShellGateway = null,
        ApplicationPathSnapshot applicationPathSnapshot = null,
        IUpdaterProcessGateway updaterProcessGateway = null,
        Func<BeMusicSeeker.Properties.Settings> settingsProvider = null,
        IExternalProgramLaunchGateway externalProgramLaunchGateway = null,
        IKeywordSearchFavoritesSettingsStore keywordSearchFavoritesSettingsStore = null,
        IPackageInstallMutationPort packageInstallMutationPort = null,
        Action<Exception> exitForUnrestoredDestination = null,
        ChartFileOperationSynchronizer playlistOperationAdmission = null,
        Action<Exception> reportPlaybackSettingsSaveFailure = null,
        bool enableGitHubStarPrompt = false)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        MainChartList = mainChartList ?? throw new ArgumentNullException(nameof(mainChartList));
        PlaylistWorkspace = playlistWorkspace ?? throw new ArgumentNullException(nameof(playlistWorkspace));
        externalShellGateway ??= ExternalShellGatewayPolicy.Current;
        ChartMutationActivity = new ChartMutationActivityOwner();
        ProgressHub = new OperationProgressHubViewModel(startupProgressWorkflowOwner);
        if (bmsPlayerFactory == null)
        {
            throw new ArgumentNullException(nameof(bmsPlayerFactory));
        }
        PlaybackPanel = new PlaybackPanelViewModel(
            bmsPlayerFactory() ?? throw new InvalidOperationException("Playback player factory returned null."),
            new WpfPlaybackUiDispatcher(uiScheduler),
            new MainChartListPlaybackQueue(MainChartList),
            playbackSettingsStore,
            new WpfPlaybackDialogService(dialogService),
            exception => NLogWrapper.TraceLogger?.Warn(exception),
            chartFileOperations,
            reportPlaybackSettingsSaveFailure,
            externalProgramLaunchGateway: externalProgramLaunchGateway);
        ChartFilters = new ChartListFilterViewModel(
            keywordSearchHistorySettingsStore,
            keywordSearchFavoritesSettingsStore);
        LibraryFolderTree = new LibraryFolderTreeViewModel(
            libraryFolderTreeDirectoryExists,
            libraryFolderTreeExplorerOpen,
            uiScheduler,
            libraryFolderTreeLog,
            libraryFolderTreeLogWarning);
        InstallTree = new InstallTreeViewModel();
        MaintenanceTree = new MaintenanceTreeViewModel(uiScheduler);
        ArgumentNullException.ThrowIfNull(duplicateMergeOverwriteSettingsProvider);
        DuplicateMergeCandidateList = new DuplicateMergeCandidateListOwner(
            LongPathFileSystem.DirectoryExists,
            path => externalShellGateway.OpenDirectory(path),
            duplicateMergeOverwriteSettingsProvider);
        // 分裂配置の統合候補一覧は、重複と同じクラスの別のインスタンスで、状態を独立に持つ。
        SplitPlacementMergeCandidateList = new DuplicateMergeCandidateListOwner(
            LongPathFileSystem.DirectoryExists,
            path => externalShellGateway.OpenDirectory(path),
            duplicateMergeOverwriteSettingsProvider);
        // 重複音源の整理候補一覧は、統合候補一覧とは別の型で、状態を独立に持つ。
        AudioDuplicateCandidateList = new AudioDuplicateCandidateListOwner(
            LongPathFileSystem.DirectoryExists,
            path => externalShellGateway.OpenDirectory(path));
        PlayHistory = new PlayHistoryWorkflowOwner();
        // 当該操作の所有権解放後にだけ呼び、通常Shell終端の保存・一時領域回収へは進めません。
        Task ExitForUnrestoredDestinationAsync(Exception failure) => uiScheduler.InvokeAsync(() =>
        {
            chartFileOperations.CloseAdmission();
            playlistOperationAdmission?.CloseAdmission();
            PlaybackPanel.BeginShutdown();
            (exitForUnrestoredDestination
                ?? throw new InvalidOperationException("Unrestored destination exit is not connected."))(failure);
        });
        PendingPackageWorkflow = new PendingPackageWorkflowOwner(
            installDestinationLibraryProvider ?? throw new ArgumentNullException(nameof(installDestinationLibraryProvider)),
            chartFileOperations,
            ChartMutationActivity,
            PlaybackPanel,
            dialogService,
            installDestinationSettingsProvider ?? throw new ArgumentNullException(nameof(installDestinationSettingsProvider)),
            externalShellGateway: externalShellGateway,
            exitForUnrestoredDestination: ExitForUnrestoredDestinationAsync);
        ScoreViewerRegistrationWorkflow = scoreViewerRegistrationWorkflow
            ?? throw new ArgumentNullException(nameof(scoreViewerRegistrationWorkflow));
        RegularChartListOwner = new RegularChartListOwner(
            MainChartList,
            PlaylistWorkspace,
            mainViewLog,
            dispatchMainChartListAction,
            mainViewLogWarning,
            PendingPackageWorkflow,
            chartFileOperations,
            ChartMutationActivity,
            (IChartMutationPlaybackPort)PlaybackPanel,
            uiScheduler,
            dialogService,
            ScoreViewerRegistrationWorkflow)
        {
            DuplicateCandidateList = DuplicateMergeCandidateList,
            SplitPlacementCandidateList = SplitPlacementMergeCandidateList,
            AudioDuplicateCandidateList = AudioDuplicateCandidateList
        };
        PackageInstallWorkflow = new PackageInstallWorkflowOwner(
            dialogService,
            chartFileOperations,
            ChartMutationActivity,
            packageInstallMutationPort ?? new BmsLibraryPackageInstallMutationPort(),
            PlaybackPanel,
            dispatchPackageInstallUi,
            reportPackageInstallWorkflowNotificationFailure);
        MaintenanceRescanWorkflow = new ChartMaintenanceWorkflowOwner(
            maintenanceRescanExecutor ?? MissingMaintenanceRescanExecutor,
            maintenanceRescanScheduler ?? (action => Task.Run(action)),
            dispatchMainChartListAction,
            maintenanceRescanLog,
            reportMaintenanceRescanWorkflowNotificationFailure,
            reportMaintenanceRescanWorkflowFailure,
            dialogs: dialogService,
            dispatchTerminalToUi: action => uiScheduler.InvokeAsync(action));
        FolderAutoRenameWorkflow = new FolderAutoRenameWorkflowOwner(
            chartFileOperations,
            ChartMutationActivity,
            new BmsLibraryFolderAutoRenameMutationPort(),
            (IChartMutationPlaybackPort)PlaybackPanel,
            folderAutoRenameScheduler ?? (action => Task.Run(action)),
            dispatchMainChartListAction,
            folderAutoRenameDialogService ?? throw new ArgumentNullException(nameof(folderAutoRenameDialogService)),
            folderAutoRenameLog,
            reportFolderAutoRenameNotificationFailure,
            reportFolderAutoRenameFailure);
        ProgressHub.AttachWorkflowProgressSources(
            PackageInstallWorkflow,
            MaintenanceRescanWorkflow,
            FolderAutoRenameWorkflow);
        UpdateDownloadService updateDownloadService = new(
            applicationPathSnapshot ?? throw new ArgumentNullException(nameof(applicationPathSnapshot)),
            updaterProcessGateway ?? throw new ArgumentNullException(nameof(updaterProcessGateway)),
            restartArguments ?? throw new ArgumentNullException(nameof(restartArguments)),
            new HttpClientHandler(),
            TimeProvider.System,
            path => LongPathFileSystem.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
        UpdateCheckService updateCheckService = new(AppHttpClient.Create(5000));
        StartupUpdateWorkflow = new StartupUpdateWorkflowOwner(
            () => updateCheckService.CheckAsync(updateManifestUrl),
            (asset, cancellationToken, progress) => updateDownloadService.DownloadAndVerifyAsync(asset, cancellationToken, progress),
            updateDownloadService.PrepareUpdaterLaunch,
            updateDownloadService.CleanupPreviousWorkDirectory,
            packagePath => updateDownloadService.TryDeleteDownloadedPackage(
                packagePath,
                exception => NLogWrapper.FileLogger?.Warn(exception, "startup_update package cleanup failed")),
            action => Task.Run(action),
            dispatchMainChartListAction,
            message => NLogWrapper.FileLogger?.Info(message),
            exception => NLogWrapper.FileLogger?.Warn(exception, "startup_update warning"),
            exception => NLogWrapper.FileLogger?.Error(exception, "startup_update error"));
        ProgressHub.AttachStartupUpdateProgressSource(StartupUpdateWorkflow);
        ElevatedProcessWarningWorkflow = new ElevatedProcessWarningWorkflowOwner(
            ProcessElevationProbe.IsCurrentProcessElevated,
            (exception, context) => NLogWrapper.FileLogger?.Warn(exception, context),
            message => NLogWrapper.FileLogger?.Warn(message));
        if (enableGitHubStarPrompt && (settingsProvider == null || dispatchPackageInstallUi == null))
        {
            throw new ArgumentException("The GitHub star prompt requires the settings provider and the UI dispatcher.", nameof(enableGitHubStarPrompt));
        }
        StartupUpdateWorkflowOwner startupUpdateWorkflow = StartupUpdateWorkflow;
        GitHubStarPromptWorkflow = new GitHubStarPromptWorkflowOwner(
            enableGitHubStarPrompt,
            new SettingsGitHubStarPromptStore(settingsProvider ?? (() => throw new InvalidOperationException("The GitHub star prompt is disabled."))),
            () => DateTimeOffset.UtcNow,
            async () =>
            {
                await startupUpdateWorkflow.WaitForTerminalAsync().ConfigureAwait(false);
                startupUpdateWorkflow.CaptureState(out StartupUpdateWorkflowCompletionReceipt receipt);
                return receipt?.Outcome;
            },
            dispatchPackageInstallUi ?? (_ => false),
            (exception, context) => NLogWrapper.FileLogger?.Warn(exception, context));
        ZeroNoteMaintenanceWorkflow = new ZeroNoteMaintenanceWorkflowOwner(
            zeroNoteLibraryProvider ?? (() => null),
            chartFileOperations,
            dialogService);
        PackageCatalogWorkflow = new PackageCatalogWorkflowOwner(
            packageCatalogLibraryProvider ?? (() => null),
            chartFileOperations,
            ChartMutationActivity,
            dialogService,
            PlaybackPanel,
            mutation => Task.Run(mutation));
        DuplicateMaintenanceWorkflow = new DuplicateMaintenanceWorkflowOwner(
            duplicateMaintenanceLibraryProvider ?? throw new ArgumentNullException(nameof(duplicateMaintenanceLibraryProvider)),
            chartFileOperations,
            ChartMutationActivity,
            PlaybackPanel,
            dialogService,
            showDuplicateFileCheckConfirmProvider ?? throw new ArgumentNullException(nameof(showDuplicateFileCheckConfirmProvider)),
            LongPathFileSystem.DirectoryExists,
            externalShellGateway.OpenDirectory,
            MaintenanceTree.CaptureNextDuplicateGroupSelection,
            exitForUnrestoredDestination: ExitForUnrestoredDestinationAsync,
            candidateList: DuplicateMergeCandidateList,
            splitPlacementCandidateList: SplitPlacementMergeCandidateList,
            splitPlacementCriteriaProvider: () => SplitPlacementSearch.AppliedCriteria);
        ProgressHub.AttachDuplicateMaintenanceProgressSource(DuplicateMaintenanceWorkflow);
        IDuplicateMergeSafetyInspector CreateMergeSafetyInspector()
            => new DuplicateMergeSafetyInspector(
                duplicateMaintenanceLibraryProvider() ?? throw new InvalidOperationException("The library is not available for duplicate merge verification."));
        DuplicateMergeVerification = new DuplicateMergeVerificationWorkflowOwner(
            DuplicateMergeCandidateList,
            CreateMergeSafetyInspector,
            chartFileOperations,
            dialogService);
        SplitPlacementMergeVerification = new DuplicateMergeVerificationWorkflowOwner(
            SplitPlacementMergeCandidateList,
            CreateMergeSafetyInspector,
            chartFileOperations,
            dialogService);
        SplitPlacementSearch = new SplitPlacementSearchWorkflowOwner(
            duplicateMaintenanceLibraryProvider,
            chartFileOperations,
            dialogService,
            context => RegularChartListOwner.NavigateMaintenanceAsync(MainViewUpdateMode.SplitPlacementFilterSelected, context));
        AudioDuplicateSearch = new AudioDuplicateSearchWorkflowOwner(
            duplicateMaintenanceLibraryProvider,
            chartFileOperations,
            dialogService,
            context => RegularChartListOwner.NavigateMaintenanceAsync(MainViewUpdateMode.AudioDuplicateFilterSelected, context));
        // 確認の開始時に、その時点の所持集合から、配下の別の対象フォルダの判定を一回だけ捕捉する（所持集合は、所持譜面を直下に持つフォルダの集合）。
        Func<string, bool> CaptureAudioDuplicateTargetFolderPredicate()
        {
            BMSLibrary library = duplicateMaintenanceLibraryProvider()
                ?? throw new InvalidOperationException("The library is not available for audio duplicate verification.");
            return AudioDuplicateInspectionRequest.CreateTargetFolderPredicate(
                library.CaptureAudioDuplicateTargetFolders());
        }
        AudioDuplicateVerification = new AudioDuplicateVerificationWorkflowOwner(
            AudioDuplicateCandidateList,
            () => new AudioDuplicateFolderInspector(),
            CaptureAudioDuplicateTargetFolderPredicate,
            chartFileOperations,
            dialogService);
        AudioDuplicateOrganize = new AudioDuplicateOrganizeWorkflowOwner(
            AudioDuplicateCandidateList,
            duplicateMaintenanceLibraryProvider,
            chartFileOperations,
            ChartMutationActivity,
            PlaybackPanel,
            dialogService);
        SelectedChartMutations = new SelectedChartMutationWorkflowOwner(
            selectedChartMutationLibraryProvider ?? throw new ArgumentNullException(nameof(selectedChartMutationLibraryProvider)),
            chartFileOperations,
            ChartMutationActivity,
            PlaybackPanel,
            dialogService,
            new PendingDeleteConfirmationDialogPort(dialogService));
        Func<string, bool> externalActionFileExists = selectedChartExternalActionFileExists ?? LongPathFileSystem.FileExists;
        SelectedChartExternalActions = new SelectedChartExternalActionWorkflowOwner(
            externalActionFileExists,
            externalShellGateway,
            settingsProvider: settingsProvider,
            externalProgramLaunchGateway: externalProgramLaunchGateway
                ?? new WindowsExternalProgramLaunchGateway(externalActionFileExists));
        SelectedChartResourceHealth = new SelectedChartResourceHealthWorkflowOwner(
            selectedChartResourceHealthLibraryProvider ?? throw new ArgumentNullException(nameof(selectedChartResourceHealthLibraryProvider)),
            dialogService);
        ChartInfoParseFailureRemoval = new ChartInfoParseFailureRemovalWorkflowOwner(
            chartInfoParseFailureRemovalLibraryProvider ?? throw new ArgumentNullException(nameof(chartInfoParseFailureRemovalLibraryProvider)),
            dialogService,
            chartInfoParseFailureRemovalScheduler ?? (action => Task.Run(action)));
        SelectedChartAudioConversion = new SelectedChartAudioConversionWorkflowOwner(
            selectedChartAudioConversionSettingsProvider ?? throw new ArgumentNullException(nameof(selectedChartAudioConversionSettingsProvider)),
            selectedChartAudioConversionEncoderAvailability ?? throw new ArgumentNullException(nameof(selectedChartAudioConversionEncoderAvailability)),
            PlaybackPanel,
            dialogService,
            selectedChartAudioConversionExecutor,
            chartFileOperations);
        Lr2SongDbSyncWorkflow = lr2SongDbSyncWorkflow
            ?? throw new ArgumentNullException(nameof(lr2SongDbSyncWorkflow));
    }

    internal MainChartListViewModel MainChartList { get; }

    internal PlaylistWorkspaceViewModel PlaylistWorkspace { get; }

    internal OperationProgressHubViewModel ProgressHub { get; }

    internal ChartMutationActivityOwner ChartMutationActivity { get; }

    internal PlaybackPanelViewModel PlaybackPanel { get; }

    internal ChartListFilterViewModel ChartFilters { get; }

    internal LibraryFolderTreeViewModel LibraryFolderTree { get; }

    internal InstallTreeViewModel InstallTree { get; }

    internal MaintenanceTreeViewModel MaintenanceTree { get; }

    /// <summary>統合候補一覧の状態と判断を持つ管理主体です。重複ツリーの先頭のノードで選ぶ画面が表示します。</summary>
    internal DuplicateMergeCandidateListOwner DuplicateMergeCandidateList { get; }

    /// <summary>分裂配置の統合候補一覧の状態と判断を持つ管理主体です。重複の一覧とは独立で、分裂配置ツリーの先頭のノードで選ぶ画面が表示します。</summary>
    internal DuplicateMergeCandidateListOwner SplitPlacementMergeCandidateList { get; }

    /// <summary>重複音源の整理候補一覧の状態と判断を持つ管理主体です。重複音源ツリーの先頭のノードで選ぶ画面が表示します。</summary>
    internal AudioDuplicateCandidateListOwner AudioDuplicateCandidateList { get; }

    internal PlayHistoryWorkflowOwner PlayHistory { get; }

    internal PendingPackageWorkflowOwner PendingPackageWorkflow { get; }

    internal RegularChartListOwner RegularChartListOwner { get; }

    internal PackageInstallWorkflowOwner PackageInstallWorkflow { get; }

    internal ChartMaintenanceWorkflowOwner MaintenanceRescanWorkflow { get; }

    internal FolderAutoRenameWorkflowOwner FolderAutoRenameWorkflow { get; }

    internal StartupUpdateWorkflowOwner StartupUpdateWorkflow { get; }

    internal ElevatedProcessWarningWorkflowOwner ElevatedProcessWarningWorkflow { get; }

    /// <summary>起動の完了後に一度だけ判断する、GitHubのスター依頼の所有者です。構成で無効なら保存値に触れません。</summary>
    internal GitHubStarPromptWorkflowOwner GitHubStarPromptWorkflow { get; }

    internal ScoreViewerRegistrationWorkflowOwner ScoreViewerRegistrationWorkflow { get; }

    internal ZeroNoteMaintenanceWorkflowOwner ZeroNoteMaintenanceWorkflow { get; }

    internal PackageCatalogWorkflowOwner PackageCatalogWorkflow { get; }

    internal DuplicateMaintenanceWorkflowOwner DuplicateMaintenanceWorkflow { get; }

    /// <summary>統合候補一覧の安全性確認の手順を管理します。</summary>
    internal DuplicateMergeVerificationWorkflowOwner DuplicateMergeVerification { get; }

    /// <summary>分裂配置の統合候補一覧の安全性確認の手順を管理します。</summary>
    internal DuplicateMergeVerificationWorkflowOwner SplitPlacementMergeVerification { get; }

    /// <summary>分裂配置のツリーを選んだときの探索の手順を管理します。</summary>
    internal SplitPlacementSearchWorkflowOwner SplitPlacementSearch { get; }

    /// <summary>重複音源のツリーを選んだときの探索の手順を管理します。</summary>
    internal AudioDuplicateSearchWorkflowOwner AudioDuplicateSearch { get; }

    /// <summary>整理候補一覧の確認の手順を管理します。</summary>
    internal AudioDuplicateVerificationWorkflowOwner AudioDuplicateVerification { get; }

    /// <summary>整理候補一覧からの整理の手順を管理します。</summary>
    internal AudioDuplicateOrganizeWorkflowOwner AudioDuplicateOrganize { get; }

    internal SelectedChartMutationWorkflowOwner SelectedChartMutations { get; }

    internal SelectedChartExternalActionWorkflowOwner SelectedChartExternalActions { get; }

    internal SelectedChartResourceHealthWorkflowOwner SelectedChartResourceHealth { get; }

    internal ChartInfoParseFailureRemovalWorkflowOwner ChartInfoParseFailureRemoval { get; }

    internal SelectedChartAudioConversionWorkflowOwner SelectedChartAudioConversion { get; }

    internal Lr2SongDbSyncWorkflowOwner Lr2SongDbSyncWorkflow { get; }

    private static MaintenanceWorkflowResult MissingMaintenanceRescanExecutor(
        BMSLibrary library,
        Action<MaintenanceWorkflowProgress> progress,
        CancellationToken cancellationToken, LibraryFileMutationCapability capability,
        MaintenanceReadFailureCollector readFailures)
    {
        throw new InvalidOperationException("Maintenance rescan executor is not configured.");
    }

}
