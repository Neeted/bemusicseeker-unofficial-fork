using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Diagnostics;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using NLog;
using Ribbit.Logging;
using Ribbit.Util.Extensions;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;

namespace BeMusicSeeker.Models;

[Flags]
internal enum LibraryChartRefreshEffects
{
    None = 0,
    SourceChanged = 1,
    WarningPresentationChanged = 2,
    MaintenancePresentationChanged = 4,
    InstallDestinationOverlayChanged = 8
}

/// <summary>共通現在値の変更と削除識別を、表示の局所更新へ渡す不変通知です。</summary>
internal sealed class NormalLibraryRefreshNotification
{
    internal static NormalLibraryRefreshNotification Empty { get; } = new(0, 0, LibraryChartRefreshEffects.None, [], false);
    internal NormalLibraryRefreshNotification(int version, int catalogRevision, LibraryChartRefreshEffects effects,
        IReadOnlyList<ChartFile> installDestinationChangedCharts, bool resetsPriorNotifications,
        IReadOnlyList<ChartFile> changedCharts = null, IReadOnlyList<OwnedChartToken> deletedTokens = null,
        IReadOnlyList<string> changedDetailMd5s = null, IReadOnlyList<string> changedDetailSha256s = null,
        IReadOnlyList<InstalledChartCurrentChange> installedChartChanges = null,
        IReadOnlyList<CatalogCommitReceipt> catalogCommits = null,
        IReadOnlyList<ScoreSnapshotChange> scoreChanges = null,
        IReadOnlyList<PlaylistReferenceCommitReceipt> referenceCommits = null,
        IReadOnlyList<LibraryInstallDestinationChange> folderChanges = null)
    {
        FolderChanges = folderChanges == null ? [] : [.. folderChanges];
        CatalogCommits = catalogCommits ?? [];
        ScoreChanges = scoreChanges ?? [];
        ReferenceCommits = referenceCommits == null ? [] : referenceCommits.ToImmutableArray();
        Version = version; CatalogRevision = catalogRevision; Effects = effects;
        InstallDestinationChangedCharts = installDestinationChangedCharts ?? [];
        ResetsPriorNotifications = resetsPriorNotifications;
        ChangedCharts = changedCharts ?? []; DeletedTokens = deletedTokens ?? [];
        ChangedDetailMd5s = changedDetailMd5s ?? []; ChangedDetailSha256s = changedDetailSha256s ?? [];
        InstalledChartChanges = installedChartChanges == null ? [] : [.. installedChartChanges];
    }
    internal int Version { get; }
    /// <summary>writer の確定順を保つ不変結果です。旧キーも配送後まで保持します。</summary>
    internal IReadOnlyList<CatalogCommitReceipt> CatalogCommits { get; }
    /// <summary>登録順を保つ独立scoreの確定範囲です。catalog resetで失いません。</summary>
    internal IReadOnlyList<ScoreSnapshotChange> ScoreChanges { get; }
    /// <summary>境界をまとめず登録順に保持する参照索引の確定範囲です。catalog resetで失いません。</summary>
    internal IReadOnlyList<PlaylistReferenceCommitReceipt> ReferenceCommits { get; }
    internal int CatalogRevision { get; }
    internal LibraryChartRefreshEffects Effects { get; }
    /// <summary>実directory操作の成功順を保つ短命な範囲です。個別譜面移動を含みません。</summary>
    internal IReadOnlyList<LibraryInstallDestinationChange> FolderChanges { get; }
    internal IReadOnlyList<ChartFile> InstallDestinationChangedCharts { get; }
    internal bool ResetsPriorNotifications { get; }
    internal IReadOnlyList<ChartFile> ChangedCharts { get; }
    internal IReadOnlyList<OwnedChartToken> DeletedTokens { get; }
    /// <summary>同tokenの先行変更を消さず、所属と旧新基本値を通知寿命内に保持します。</summary>
    internal IReadOnlyList<InstalledChartCurrentChange> InstalledChartChanges { get; }
    /// <summary>詳細索引の更新により表示を更新するキーです。</summary>
    internal IReadOnlyList<string> ChangedDetailMd5s { get; }
    internal IReadOnlyList<string> ChangedDetailSha256s { get; }
}

/// <summary>共通現在値の変更と削除識別を、表示の局所更新へ渡す不変通知です。</summary>
internal sealed class NormalLibraryRefreshNotificationBatch
{
    internal static NormalLibraryRefreshNotificationBatch Empty { get; } = new(0, 0, LibraryChartRefreshEffects.None, [], false);
    internal NormalLibraryRefreshNotificationBatch(int latestVersion, int catalogRevision, LibraryChartRefreshEffects effects,
        IReadOnlyList<ChartFile> installDestinationChangedCharts, bool resetsPriorNotifications,
        IReadOnlyList<ChartFile> changedCharts = null, IReadOnlyList<OwnedChartToken> deletedTokens = null,
        IReadOnlyList<string> changedDetailMd5s = null, IReadOnlyList<string> changedDetailSha256s = null,
        IReadOnlyList<InstalledChartCurrentChange> installedChartChanges = null,
        IReadOnlyList<CatalogCommitReceipt> catalogCommits = null,
        IReadOnlyList<ScoreSnapshotChange> scoreChanges = null,
        IReadOnlyList<PlaylistReferenceCommitReceipt> referenceCommits = null,
        IReadOnlyList<LibraryInstallDestinationChange> folderChanges = null)
    {
        FolderChanges = folderChanges == null ? [] : [.. folderChanges];
        CatalogCommits = catalogCommits ?? [];
        ScoreChanges = scoreChanges ?? [];
        ReferenceCommits = referenceCommits == null ? [] : referenceCommits.ToImmutableArray();
        LatestVersion = latestVersion; CatalogRevision = catalogRevision; Effects = effects;
        InstallDestinationChangedCharts = installDestinationChangedCharts ?? [];
        ResetsPriorNotifications = resetsPriorNotifications;
        ChangedCharts = changedCharts ?? []; DeletedTokens = deletedTokens ?? [];
        ChangedDetailMd5s = changedDetailMd5s ?? []; ChangedDetailSha256s = changedDetailSha256s ?? [];
        InstalledChartChanges = installedChartChanges == null ? [] : [.. installedChartChanges];
    }
    internal int LatestVersion { get; }
    /// <summary>writer の確定順を保つ不変結果です。旧キーも配送後まで保持します。</summary>
    internal IReadOnlyList<CatalogCommitReceipt> CatalogCommits { get; }
    /// <summary>登録順を保つ独立scoreの確定範囲です。catalog resetで失いません。</summary>
    internal IReadOnlyList<ScoreSnapshotChange> ScoreChanges { get; }
    /// <summary>境界をまとめず登録順に保持する参照索引の確定範囲です。catalog resetで失いません。</summary>
    internal IReadOnlyList<PlaylistReferenceCommitReceipt> ReferenceCommits { get; }
    internal int CatalogRevision { get; }
    internal LibraryChartRefreshEffects Effects { get; }
    /// <summary>実directory操作の成功順を保つ短命な範囲です。個別譜面移動を含みません。</summary>
    internal IReadOnlyList<LibraryInstallDestinationChange> FolderChanges { get; }
    internal IReadOnlyList<ChartFile> InstallDestinationChangedCharts { get; }
    internal bool ResetsPriorNotifications { get; }
    internal IReadOnlyList<ChartFile> ChangedCharts { get; }
    internal IReadOnlyList<OwnedChartToken> DeletedTokens { get; }
    /// <summary>同tokenの先行変更を消さず、所属と旧新基本値を通知寿命内に保持します。</summary>
    internal IReadOnlyList<InstalledChartCurrentChange> InstalledChartChanges { get; }
    /// <summary>詳細索引の更新により表示を更新するキーです。</summary>
    internal IReadOnlyList<string> ChangedDetailMd5s { get; }
    internal IReadOnlyList<string> ChangedDetailSha256s { get; }
    internal bool HasRefreshNotification => ResetsPriorNotifications || Effects != LibraryChartRefreshEffects.None
        || FolderChanges.Count > 0 || InstallDestinationChangedCharts.Count > 0 || ChangedCharts.Count > 0 || DeletedTokens.Count > 0 || ScoreChanges.Count > 0 || ReferenceCommits.Count > 0;
    internal bool HasEffect(LibraryChartRefreshEffects effect) => (Effects & effect) != 0;
}

/// <summary>
/// BMS ファイルのライブラリ管理を担う中核クラスです。
/// LR2 の song.db を読み込み、BMSファイルの走査・登録・インストール・保守（Missing/Garbled/ZeroNote/Duplicate 検出）、
/// プレイリスト (BMSTable) との参照解決、LR2IR キャッシュの取得、およびフォルダの移動・リネーム・削除といった
/// ファイルシステム操作を一手に引き受けます。
/// </summary>
public partial class BMSLibrary : ObservableObject
{
    internal sealed class DuplicateInstallRepairConfirmation
    {
        internal DuplicateInstallRepairConfirmation(ChartFile chart, IReadOnlyList<string> duplicatePaths)
        {
            Chart = chart;
            DuplicatePaths = duplicatePaths ?? [];
        }

        internal ChartFile Chart { get; }

        internal IReadOnlyList<string> DuplicatePaths { get; }
    }

    private Lr2SynchronizationRuntimeState lr2SynchronizationRuntimeState;

    internal Func<string, string, string, Func<Task>, bool> StartupBackgroundTaskScheduler
    {
        get => lr2SynchronizationRuntimeState?.StartupBackgroundTaskScheduler;
        set
        {
            if (lr2SynchronizationRuntimeState != null)
            {
                lr2SynchronizationRuntimeState.StartupBackgroundTaskScheduler = value;
            }
        }
    }

    internal Action<string, string, long, bool, string> StartupBackgroundTaskReporter
    {
        get => lr2SynchronizationRuntimeState?.StartupBackgroundTaskReporter;
        set
        {
            if (lr2SynchronizationRuntimeState != null)
            {
                lr2SynchronizationRuntimeState.StartupBackgroundTaskReporter = value;
            }
        }
    }

    internal Func<StartupBackgroundWorkSnapshot> StartupBackgroundWorkSnapshotProvider { get; set; }

    /// <summary>
    /// score/ranking要求の受付時に表示先を捕捉します。返るcallbackには各周で捕捉したモデル要求版と実行中かを渡します。
    /// 同じworkerが後続要求を処理しても、worker開始時の表示世代を流用しません。捕捉・通知の失敗は処理結果を変えません。
    /// </summary>
    internal Func<string, Action<int, bool>> StartupExecutionProgressReporterFactory { get; set; }

    /// <summary>受付時の表示識別を捕捉します。各要求主体は既存要求スロット内で使用します。</summary>
    internal Func<string, long, OperationProgressRequest> StartupProgressRequestFactory { get; set; }

    /// <summary>捕捉済みの機能要求の実行境界を表示先へ渡します。</summary>
    internal Action<OperationProgressRequest, bool> StartupRequestProgressReporter { get; set; }

    /// <summary>現在受け付けたスコア要求の表示識別です。</summary>
    internal OperationProgressRequest ScoreHydrationProgressRequest { get; private set; }

    /// <summary>現在受け付けた順位要求の表示識別です。</summary>
    internal OperationProgressRequest RankingRefreshProgressRequest { get; private set; }

    /// <summary>現在受け付けた保守読込み要求の表示識別です。</summary>
    internal OperationProgressRequest MaintenanceHydrationProgressRequest => catalogMaintenanceOwner.HydrationProgressRequest;

    /// <summary>現在受け付けた導入可能譜面保守要求の表示識別です。</summary>
    internal OperationProgressRequest InstallableMaintenanceProgressRequest => packageLifecycleOwner.InstallableMaintenanceProgressRequest;

    /// <summary>現在受け付けた譜面情報要求の表示識別です。</summary>
    internal OperationProgressRequest ChartInfoBackfillProgressRequest => catalogChartInfoOwner.BackfillProgressRequest;

    /// <summary>現在受け付けた譜面情報読込み要求の表示識別です。</summary>
    internal OperationProgressRequest ChartInfoHydrationProgressRequest => catalogChartInfoOwner.HydrationProgressRequest;

    /// <summary>既存の機能所有者へ、要求時に捕捉する表示窓口を接続します。</summary>
    internal void AttachStartupRequestProgressSources()
    {
        catalogChartInfoOwner.ProgressRequestFactory = StartupProgressRequestFactory;
        catalogChartInfoOwner.RequestProgressReporter = StartupRequestProgressReporter;
        catalogMaintenanceOwner.ProgressRequestFactory = StartupProgressRequestFactory;
        catalogMaintenanceOwner.RequestProgressReporter = StartupRequestProgressReporter;
        packageLifecycleOwner.ProgressRequestFactory = StartupProgressRequestFactory;
        packageLifecycleOwner.RequestProgressReporter = StartupRequestProgressReporter;
    }

    private int shutdownRequested;

    public enum LibraryInitializeMode
    {
        Startup,
        FullReinitialize,
        ScoreOnly
    }

    /// <summary>並行する初期化詳細の処理種別です。親段階の完了とは独立しています。</summary>
    public enum LibraryInitializationProgressStage
    {
        None = 0,
        DatabaseLoad = 1,
        FileEnumeration = 2,
        FileDiff = 3,
        Lr2FolderFileCheck = 4
    }

    /// <summary>送出時の操作識別と処理量を保持する変更不能な表示詳細です。</summary>
    public sealed class LibraryInitializationProgressSnapshot
    {
        /// <summary>一つの処理が送出した最新詳細を構築します。</summary>
        internal LibraryInitializationProgressSnapshot(
            long version,
            LibraryInitializationProgressStage stage,
            string scannerLabel,
            int totalCount,
            int processedCount,
            string currentPath,
            long operationToken = 0L)
        {
            OperationToken = operationToken;
            Version = version;
            Stage = stage;
            ScannerLabel = scannerLabel;
            TotalCount = totalCount;
            ProcessedCount = processedCount;
            CurrentPath = currentPath;
        }

        /// <summary>送出元の初期化・再読込み操作を識別します。</summary>
        public long OperationToken { get; }

        /// <summary>詳細が更新された公開集合の版です。</summary>
        public long Version { get; }

        /// <summary>詳細が属する処理です。</summary>
        public LibraryInitializationProgressStage Stage { get; }

        /// <summary>使用する探索方式の表示名です。</summary>
        public string ScannerLabel { get; }

        /// <summary>確定した対象数です。未確定の場合は0です。</summary>
        public int TotalCount { get; }

        /// <summary>確認・解析済みの件数です。保存成功は段階完了通知で判定します。</summary>
        public int ProcessedCount { get; }

        /// <summary>処理中または最後に処理した対象のパスです。</summary>
        public string CurrentPath { get; }
    }

    /// <summary>
    /// BMS 親フォルダ一覧キャッシュのスナップショットを格納するクラスです。
    /// バックグラウンドスレッドで構築し、UIスレッドで適用する2段階方式に利用されます。
    /// </summary>
    public sealed class ParentFolderListCacheSnapshot
    {
        public int Version { get; set; }

        public long RebuildMs { get; set; }

        public List<string> ParentFolders { get; set; }
    }

    /// <summary>
    /// 既存score lookupと、その入力を採用した基準版です。lookupの所属と索引を共有します。
    /// BMSScore実体は可変であり、全score値の不変snapshotや版ごとの履歴ではありません。
    /// </summary>
    internal sealed class ScoreSnapshot
    {
        internal int Version { get; set; }

        internal DateTime LoadedAtUtc { get; set; }

        internal long BuildElapsedMs { get; set; }

        internal List<BMSScore> Scores { get; set; } = [];

        internal Dictionary<string, BMSScore> ScoresByHash { get; set; } = new Dictionary<string, BMSScore>(StringComparer.OrdinalIgnoreCase);

        internal Dictionary<string, BMSScore> ScoresBySha256 { get; set; } = new Dictionary<string, BMSScore>(StringComparer.OrdinalIgnoreCase);

        internal ActiveScoreSource ActiveScoreSource { get; set; }

        /// <summary>今回採用した取得結果の読取りDBパスです。失敗時も今回の取得対象を記録します。</summary>
        internal string ScoreDbPath { get; set; } = string.Empty;

        /// <summary>score table のロード状態です。</summary>
        internal ScoreTableLoadStatus LoadStatus { get; set; } = ScoreTableLoadStatus.NotConfigured;

        /// <summary>score table のロード失敗理由です。</summary>
        internal string LoadFailureMessage { get; set; } = string.Empty;

        /// <summary>通常成績と履歴を一組として取得した世代です。表示版だけの更新では進めません。</summary>
        internal long SourceGeneration { get; set; }

        /// <summary>同じ成績取得操作の全履歴。表示版の更新では同じ参照を引き継ぎます。</summary>
        internal ScorePlayHistorySnapshot PlayHistorySnapshot { get; set; }
    }

    private sealed class RankingDownloadContext
    {
        internal long ScoreSourceGeneration { get; init; }

        internal int Lr2Id { get; init; }

        internal string ScoreDbPath { get; init; }
    }

    /// <summary>
    /// playlist detail resolve index の runtime cache 状態です。
    /// </summary>
    internal sealed class PlaylistLibraryResolveIndexRuntimeState
    {
        internal bool IsCached { get; set; }

        internal int SnapshotVersion { get; set; }

        internal long BuildElapsedMs { get; set; }

        internal int InvalidationVersion { get; set; }

        internal int CatalogRevision { get; set; }
    }

    /// <summary>
    /// installed primary md5 lookup の warmup 結果です。
    /// </summary>
    internal sealed class InstalledPrimaryHashWarmupResult
    {
        internal string IndexName { get; set; }

        internal string Status { get; set; }

        internal long ElapsedMs { get; set; }

        internal long BuildMs { get; set; }

        internal int PrimaryHashCount { get; set; }

        internal int BmsCount { get; set; }

        internal int BmsonCount { get; set; }

        internal bool FullDirectoryLookupInitialized { get; set; }
    }

    /// <summary>
    /// owned collection 隣接 index の warmup 結果です。
    /// startup readiness 外の best-effort warmup をログで追跡するために使います。
    /// </summary>
    internal sealed class OwnedAdjacentIndexWarmupResult
    {
        internal string IndexName { get; set; }

        internal string Status { get; set; }

        internal long ElapsedMs { get; set; }

        internal int ChartRefCount { get; set; }

        internal int DirectDirectoryCount { get; set; }

        internal int SubtreeDirectoryCount { get; set; }

        internal int DirectoryCount { get; set; }

        internal int CatalogRevision { get; set; }

        /// <summary>直前の BMS subtree count query の呼出し回数です。</summary>
        internal int BmsCountQueryCount { get; set; }

        /// <summary>直前の BMS range query の呼出し回数です。</summary>
        internal int BmsRangeQueryCount { get; set; }

        /// <summary>BMS range query が実際に訪問した chart ref 数です。</summary>
        internal int BmsRangeVisitedReferenceCount { get; set; }

        /// <summary>BMS range query が返した exact path 数です。</summary>
        internal int BmsRangeReturnedPathCount { get; set; }
    }

    /// <summary>
    /// score snapshot / hydration / ranking refresh の診断状態です。
    /// playlist open readiness の記録に利用します。
    /// </summary>
    internal struct ScoreRuntimeState
    {
        internal bool SnapshotReady;

        internal int SnapshotVersion;

        /// <summary>active score source です。</summary>
        internal ActiveScoreSource ActiveScoreSource;

        /// <summary>score table のロード状態です。</summary>
        internal ScoreTableLoadStatus LoadStatus;

        /// <summary>score table のロード失敗理由です。</summary>
        internal string LoadFailureMessage;

        /// <summary>通常成績と履歴を一組として取得した世代です。表示版だけの更新では進めません。</summary>
        internal long SourceGeneration;

        internal bool HydrationRunning;

        internal int HydrationCompletedVersion;

        internal bool RankingRefreshRunning;

        internal int RankingRefreshCompletedVersion;
    }

    private sealed class PendingInstallEstimatePreparationResult
    {
        internal List<ChartPackage> EstimablePackages { get; } = [];

        internal List<ChartPackage> DeferredPackages { get; } = [];


        internal PendingEstimateSourceBatchSnapshot BatchSourceSnapshot { get; set; }
    }

    private static readonly Logger installPerformanceLogger = NLogWrapper.GetLogger("InstallPerformance.BMSLibrary");

    private static readonly bool installPerformanceLoggingEnabled = CommandLineSwitches.IsInfoLoggingEnabled;

    private static readonly bool everythingScanLoggingEnabled = installPerformanceLoggingEnabled;

    private static readonly FileMutationOptions targetOnlyFileMutationOptions = new(ReadOnlyNormalizationScope.TargetOnly);

    private static readonly FileMutationOptions recursiveDirectoryTreeFileMutationOptions = new(ReadOnlyNormalizationScope.RecursiveDirectoryTree);


    /// <summary>
    /// インストール処理のパフォーマンスログを出力します。コマンドラインスイッチで有効化されている場合のみ動作します。
    /// </summary>
    private static void LogInstallPerformance(string message)
    {
        if (installPerformanceLoggingEnabled)
        {
            try { installPerformanceLogger.Info(message); }
            catch (OutOfMemoryException ex) { Environment.FailFast("性能診断中にメモリが不足しました。", ex); }
            catch { /* 任意の性能記録で本体の保存・終端を中断しません。 */ }
        }
    }

    private static void LogInstallPerformanceWarn(string message)
    {
        if (installPerformanceLoggingEnabled)
        {
            try { installPerformanceLogger.Warn(message); }
            catch (OutOfMemoryException ex) { Environment.FailFast("性能診断中にメモリが不足しました。", ex); }
            catch { /* 診断出力の失敗で元の操作失敗を置換しません。 */ }
        }
    }

    private static void LogStartupMemoryCheckpoint(string phase, string point)
    {
        StartupMemoryPressureService.LogCheckpoint(LogInstallPerformance, phase, point);
    }

    private void ReportStartupBackgroundTask(string name, string status, long elapsedMs, bool failed, string detail = null)
    {
        GetLr2SynchronizationRuntimeState().ReportStartupBackgroundTask(name, status, elapsedMs, failed, detail);
    }

    private Action<int, bool> CaptureStartupExecutionProgressReporter(string name)
    {
        try
        {
            return StartupExecutionProgressReporterFactory?.Invoke(name);
        }
        catch (Exception exception)
        {
            try
            {
                LogInstallPerformanceWarn("startup_execution_progress capture_failed name=" + name + " message=" + exception.Message);
            }
            catch (Exception) { }
            return null;
        }
    }

    private static void ReportStartupExecutionProgress(Action<int, bool> reporter, string name, int requestVersion, bool running)
    {
        try
        {
            reporter?.Invoke(requestVersion, running);
        }
        catch (Exception exception)
        {
            try
            {
                LogInstallPerformanceWarn("startup_execution_progress publication_failed name=" + name + " version=" + requestVersion + " message=" + exception.Message);
            }
            catch (Exception) { }
        }
    }

    internal bool IsShutdownRequested => GetLr2SynchronizationRuntimeState().IsShutdownRequested;

    /// <summary>新規処理の受付を止め、IR 本文受信を含む終了対象へキャンセルを通知します。</summary>
    internal void RequestShutdown(string reason)
    {
        OperationAdmission.CloseAdmission();
        lr2SynchronizationOwner.PlaylistOperationAdmission.CloseAdmission();
        RequestStop(reason);
    }

    /// <summary>このモデルの通信と変更継続を停止します。サービス置換では構成が所有するL/P受付を閉鎖しません。</summary>
    internal void RequestStop(string reason)
    {
        Interlocked.Exchange(ref shutdownRequested, 1);
        GetLr2SynchronizationRuntimeState().RequestShutdown();
        irScoreShutdownCancellation.Cancel();
        DetachScoreSubscriptions();
        bmsRootRegistrations.Published -= BmsRootRegistrationsPublished;
        string shutdownReason = "shutdown:" + (reason ?? "unknown");
        try
        {
            lr2SynchronizationOwner.RequestShutdownCancellation(shutdownReason);
        }
        catch (Exception ex)
        {
            LogInstallPerformance("shutdown cancel_lr2_song_db_sync_failed reason=" + shutdownReason + " message=" + ex.Message);
        }
    }

    /// <summary>prefetch 通信と既存 worker の実完了前には終了を許可しません。</summary>
    internal bool HasShutdownBlockingWork =>
        Lr2SongDbSyncRunning
        || ChartInfoHydrationRunning
        || ChartInfoBackfillRunning
        || ChartDigestBackfillRunning
        || MaintenanceHydrationRunning
        || InstallableMaintenanceDeferredRunning
        || ScoreHydrationRunning
        || RankingRefreshRunning;

    internal string GetShutdownBlockingWorkLogFields()
    {
        return "lr2SongDbSyncRunning=" + FormatBool(Lr2SongDbSyncRunning)
            + " chartInfoHydrationRunning=" + FormatBool(ChartInfoHydrationRunning)
            + " chartInfoBackfillRunning=" + FormatBool(ChartInfoBackfillRunning)
            + " chartDigestBackfillRunning=" + FormatBool(ChartDigestBackfillRunning)
            + " maintenanceHydrationRunning=" + FormatBool(MaintenanceHydrationRunning)
            + " installableMaintenanceDeferredRunning=" + FormatBool(InstallableMaintenanceDeferredRunning)
            + " scoreHydrationRunning=" + FormatBool(ScoreHydrationRunning)
            + " rankingRefreshRunning=" + FormatBool(RankingRefreshRunning)
;
    }

    private static string FormatBool(bool value)
    {
        return value.ToString().ToLowerInvariant();
    }

    private bool TrySkipForShutdown(string operation, string reason)
    {
        return GetLr2SynchronizationRuntimeState().TrySkipForShutdown(operation, reason);
    }

    private Lr2SynchronizationRuntimeState GetLr2SynchronizationRuntimeState()
    {
        return lr2SynchronizationRuntimeState ??= new(_ => { });
    }

    /// <summary>
    /// Everything 全件走査のログを出力します。パフォーマンスロギングが有効な場合のみ動作します。
    /// </summary>
    private static void LogEverythingScan(string message)
    {
        if (everythingScanLoggingEnabled)
        {
            installPerformanceLogger.Info(message);
        }
    }

    private readonly string lr2SongDBPath;

    private readonly IUiScheduler uiScheduler;

    private readonly object lr2PropertyPublicationGate = new();

    private readonly HashSet<string> pendingLr2PropertyNames = new(StringComparer.Ordinal);

    private long lr2PropertyPublicationVersion;

    private bool lr2PropertyPublicationScheduled;

    private readonly ApplicationPathSnapshot applicationPathSnapshot;

    private readonly EverythingNative everythingNative;

    private readonly string lr2ScoreDBPath;

    private Dictionary<string, BMSScore> beatorajaScoresBySha256 = new(StringComparer.OrdinalIgnoreCase);

    private ActiveScoreSource activeScoreSource;

    private long scoreSourceGeneration;

    private ScoreTableLoadStatus scoreTableLoadStatus = ScoreTableLoadStatus.NotConfigured;

    private string scoreTableLoadFailureMessage = string.Empty;

    private Lr2PlayHistorySchemaCheckResult lr2PlayHistorySchemaCheckResult;

    /// <summary>構成とPlaylist・試聴が共有するLR2全文所有者です。文書をconsumerへ渡しません。</summary>
    private readonly Lr2ConfigOwner lr2config;

    private readonly LibraryResourceIndexOwner libraryResourceIndexOwner = new(
        LibraryResourceIndex.CreateFromScanResult(new ChartScanResult()));



    private readonly object lockRankingScores = new();

    private readonly object lockParentFolderList = new();

    private bool bmsParentFolderListDirty = true;

    private int bmsParentFolderListDirtyVersion;

    private readonly CatalogOwnedCollectionOwner catalogOwnedCollectionOwner = new();

    private object lockOwnedChartCollection => catalogOwnedCollectionOwner.Gate;

    private int duplicateChartGroupsInvalidationVersion;

    private HashSet<OwnedChartToken> duplicateWarningTokens = [];

    private bool duplicateWarningFullClearPending = true;

    /// <summary>前回の重複検索の結果と、その検索が使った所持集合の捕捉です。再検索を前回結果からの差分にするために保持します。</summary>
    private sealed record DuplicateSearchBase(OwnedDuplicateChartRowSnapshot Snapshot, List<DuplicateGroup> Groups);

    /// <summary>結果の失効では捨てません。所持集合の全置換と、結果の外部設定で捨てて、次の検索を全体解析へ戻します。</summary>
    private DuplicateSearchBase duplicateSearchBase;

    /// <summary>
    /// 重複検索ごとの解析結果（経路と仕事量の計数）を受け取ります。本番では未設定で、テストが全体／差分の経路と仕事量を判定するために使います。
    /// </summary>
    internal Action<DuplicateAnalysisResult> DuplicateAnalysisObserver { get; set; }

    // 所持索引とリソース索引の短い捕捉・公開順を揃える。操作全体の受付はOperationAdmissionが所有する。
    private readonly object ownedInputSnapshotGate = new();

    /// <summary>推定入力の必須背景更新と利用者操作が共有する論理受付です。</summary>
    internal ChartFileOperationSynchronizer OperationAdmission { get; }

    private Func<BMSLibrary, LibraryFileMutationCapability, bool, Task> duplicateDataPreparation;

    /// <summary>接続中の一覧所有者が、受理済み変更の仕上げに必要な重複データを準備する窓口を接続します。</summary>
    internal void ConnectDuplicateDataPreparation(Func<BMSLibrary, LibraryFileMutationCapability, bool, Task> prepare)
        => Interlocked.Exchange(ref duplicateDataPreparation, prepare ?? throw new ArgumentNullException(nameof(prepare)));

    /// <summary>この所有者の接続だけを解除し、交換後の別所有者の接続は保持します。</summary>
    internal void DisconnectDuplicateDataPreparation(Func<BMSLibrary, LibraryFileMutationCapability, bool, Task> prepare)
    {
        Func<BMSLibrary, LibraryFileMutationCapability, bool, Task> current = Volatile.Read(ref duplicateDataPreparation);
        if (Equals(current, prepare)) { Interlocked.CompareExchange(ref duplicateDataPreparation, null, current); }
    }

    /// <summary>存続中の共通受付権限で必要な重複準備を開始し、その完了を返します。表示所有者が未接続なら何も開始しません。</summary>
    /// <remarks>
    /// 呼出し側は同期コミットの後、表示抑制の解除を通知する前に呼び、短いスコープを外してから親受付を解放する前に待機します。
    /// 抑制の解除で流れる保留中の画面反映（失効した重複ツリーでの親の自動選択を含む）からの重複選択を、
    /// 受付を保持したままの Busy ではなく、登録済みの準備への合流として受理させるためです。
    /// 権限の借用拒否や接続先の同期例外は投げず、失敗した Task として返します。呼出し側が抑制解除と後片付けを飛ばさないためです。
    /// </remarks>
    /// <param name="capability">親操作が完了処理まで保持する共通受付権限です。</param>
    /// <param name="requireGroups">明示した重複保守の成功後選択に備え、現在画面によらず最新グループを準備する場合にtrueです。</param>
    internal Task CompleteAcceptedDuplicateDataAsync(LibraryFileMutationCapability capability, bool requireGroups = false)
    {
        Func<BMSLibrary, LibraryFileMutationCapability, bool, Task> prepare = Volatile.Read(ref duplicateDataPreparation);
        if (prepare == null) { return Task.CompletedTask; }
        try
        {
            using LibraryFileMutationLease borrowed = OperationAdmission.Borrow(capability);
            return prepare(this, capability, requireGroups);
        }
        catch (Exception failure)
        {
            return Task.FromException(failure);
        }
    }


    // 本番では未設定。評価・適用・終端の診断を公開APIに追加せず観測する。
    private readonly IInstallEstimationExecutionObserver installEstimationExecutionObserver;



    // Lock acquisition order for facade orchestration:
    // rwlockBMSFilesInitializedAll / rwlockBMSFilesInitializedMin
    // -> rwlockPendingInstallCharts
    // -> rwlockBMSFiles
    // -> rwlockSongDBInstall / catalog maintenance write gate
    // -> rwlockBMSScores
    private readonly ReaderWriterLockSlimWrapper rwlockBMSFilesInitializedAll = new();

    private readonly ReaderWriterLockSlimWrapper rwlockBMSFilesInitializedMin = new();

    private readonly ReaderWriterLockSlimWrapper rwlockDuplicateChartGroups = new();

    private readonly ReaderWriterLockSlimWrapper rwlockPendingInstallCharts = new();

    private readonly ReaderWriterLockSlimWrapper rwlockLR2IrDir = new();

    private readonly ReaderWriterLockSlimWrapper rwlockBMSScores = new();

    private readonly CatalogMutationOwner catalogMutationOwner;

    private readonly CatalogMaintenanceOwner catalogMaintenanceOwner;

    private readonly CatalogChartInfoOwner catalogChartInfoOwner;
    private readonly CatalogWriteFailureSubscription catalogWriteFailureSubscription;

    private ReaderWriterLockSlimWrapper rwlockBMSFiles => catalogOwnedCollectionOwner.WriteGate;

    private readonly ReaderWriterLockSlimWrapper rwlockSongDBInstall = new();

    private object lockChartInfoBackfill => catalogChartInfoOwner.BackfillGate;

    private List<ChartInfoBackfillRequest> chartInfoBackfillRequests => catalogChartInfoOwner.BackfillRequests;

    private object lockChartInfoHydration => catalogChartInfoOwner.HydrationGate;

    private bool chartInfoHydrationRunning
    {
        get => catalogChartInfoOwner.HydrationRunningState;
        set => catalogChartInfoOwner.HydrationRunningState = value;
    }

    private bool chartInfoHydrationPending
    {
        get => catalogChartInfoOwner.HydrationPending;
        set => catalogChartInfoOwner.HydrationPending = value;
    }

    private string chartInfoHydrationPendingReason
    {
        get => catalogChartInfoOwner.HydrationPendingReason;
        set => catalogChartInfoOwner.HydrationPendingReason = value;
    }

    private bool chartInfoHydrationPendingQueueBackfill
    {
        get => catalogChartInfoOwner.HydrationPendingQueueBackfill;
        set => catalogChartInfoOwner.HydrationPendingQueueBackfill = value;
    }

    private object lockChartInfoIndex => catalogChartInfoOwner.IndexGate;

    private object lockChartInfoLazyDisplayIndexLoad => catalogChartInfoOwner.LazyDisplayIndexGate;

    private Dictionary<string, BeMusicSeeker.Models.ChartDetails> chartInfoIndexBySha256
    {
        get => catalogChartInfoOwner.IndexBySha256;
        set => catalogChartInfoOwner.IndexBySha256 = value;
    }

    private Dictionary<string, SortedDictionary<string, BeMusicSeeker.Models.ChartDetails>> chartInfoIndexByMd5
    {
        get => catalogChartInfoOwner.IndexByMd5;
        set => catalogChartInfoOwner.IndexByMd5 = value;
    }

    private bool chartInfoDisplayIndexLoaded
    {
        get => catalogChartInfoOwner.DisplayIndexLoaded;
        set => catalogChartInfoOwner.DisplayIndexLoaded = value;
    }

    private readonly object lockScoreSnapshot = new();

    private ScoreSnapshot scoreSnapshot;

    private int scoreSnapshotVersion;

    private int chartInfoBackfillRequestedVersion
    {
        get => catalogChartInfoOwner.ChartInfoBackfillRequestedVersionState;
        set => catalogChartInfoOwner.ChartInfoBackfillRequestedVersionState = value;
    }

    private int chartInfoBackfillCompletedVersion
    {
        get => catalogChartInfoOwner.ChartInfoBackfillCompletedVersionState;
        set => catalogChartInfoOwner.ChartInfoBackfillCompletedVersionState = value;
    }

    private readonly Lr2SynchronizationOwner lr2SynchronizationOwner;

    private readonly CatalogFileMutationReadinessOwner catalogFileMutationReadinessOwner = new();

    private readonly CatalogFileMutationAdmissionOwner catalogFileMutationAdmissionOwner;

    internal Lr2SynchronizationOwner Lr2Synchronization => lr2SynchronizationOwner;

    internal ILr2PlaylistFolderSynchronizationPort Lr2PlaylistFolderSynchronization => lr2SynchronizationOwner;

    private int chartInfoHydrationRequestedVersion
    {
        get => catalogChartInfoOwner.HydrationRequestedVersionState;
        set => catalogChartInfoOwner.HydrationRequestedVersionState = value;
    }

    private readonly object lockDeferredScoreHydration = new();

    private int deferredScoreHydrationRequestedVersion;

    private Action<int, bool> deferredScoreHydrationProgressReporter;

    private bool deferredScoreHydrationRunning;

    private int deferredScoreHydrationLastCompletedVersion;

    private readonly object lockDeferredRankingRefresh = new();

    private int deferredRankingRefreshRequestedVersion;

    private Action<int, bool> deferredRankingRefreshProgressReporter;

    private bool deferredRankingRefreshRunning;

    private int deferredRankingRefreshLastCompletedVersion;

    private readonly CancellationTokenSource irScoreShutdownCancellation = new();

    private readonly PropertyChangedSubscription listenerForRwlockBMSFilesInitializedAll;

    private readonly PropertyChangedSubscription listenerForRwlockBMSFilesInitializedMin;

    private readonly PropertyChangedSubscription listenerForRwlockDuplicateChartGroups;

    private readonly PropertyChangedSubscription listenerForRwlockPendingInstallCharts;

    private readonly PropertyChangedSubscription listenerForRwlockBMSFiles;

    private IReadOnlyList<ChartFile> _BMSFiles => catalogOwnedCollectionOwner.BmsRows;

    private IReadOnlyList<ChartFile> _BmsonSongs => catalogOwnedCollectionOwner.BmsonRows;

    private readonly NormalLibraryRefreshPublisher normalLibraryRefreshPublisher = new();

    private readonly ResourceHealthIndexOwner resourceHealthOwner;

    private List<DuplicateGroup> _DuplicateChartGroups;

    private List<string> bmsParentFolderListCache = [];

    private List<BMSScore> _BMSScores = [];

    private int _LR2ID;

    private bool _ScoreHydrationRunning;

    private int _ScoreHydrationRequestedVersion;

    private int _ScoreHydrationCompletedVersion;

    private bool _RankingRefreshRunning;

    private int _RankingRefreshRequestedVersion;

    private int _RankingRefreshCompletedVersion;

    private bool _ChartDigestBackfillRunning
    {
        get => catalogChartInfoOwner.ChartDigestBackfillRunning;
        set => catalogChartInfoOwner.ChartDigestBackfillRunning = value;
    }

    private int _ChartDigestBackfillRequestedVersion
    {
        get => catalogChartInfoOwner.ChartDigestBackfillRequestedVersion;
        set => catalogChartInfoOwner.ChartDigestBackfillRequestedVersion = value;
    }

    private int _ChartDigestBackfillCompletedVersion
    {
        get => catalogChartInfoOwner.ChartDigestBackfillCompletedVersion;
        set => catalogChartInfoOwner.ChartDigestBackfillCompletedVersion = value;
    }

    private int _ChartDigestBackfillTotalCount
    {
        get => catalogChartInfoOwner.ChartDigestBackfillTotalCount;
        set => catalogChartInfoOwner.ChartDigestBackfillTotalCount = value;
    }

    private int _ChartDigestBackfillProcessedCount
    {
        get => catalogChartInfoOwner.ChartDigestBackfillProcessedCount;
        set => catalogChartInfoOwner.ChartDigestBackfillProcessedCount = value;
    }

    private string _ChartDigestBackfillCurrentPath
    {
        get => catalogChartInfoOwner.ChartDigestBackfillCurrentPath;
        set => catalogChartInfoOwner.ChartDigestBackfillCurrentPath = value;
    }

    private bool _ChartInfoBackfillRunning
    {
        get => catalogChartInfoOwner.ChartInfoBackfillRunning;
        set => catalogChartInfoOwner.ChartInfoBackfillRunning = value;
    }

    private int _ChartInfoBackfillRequestedVersion
    {
        get => catalogChartInfoOwner.ChartInfoBackfillRequestedVersion;
        set => catalogChartInfoOwner.ChartInfoBackfillRequestedVersion = value;
    }

    private int _ChartInfoBackfillCompletedVersion
    {
        get => catalogChartInfoOwner.ChartInfoBackfillCompletedVersion;
        set => catalogChartInfoOwner.ChartInfoBackfillCompletedVersion = value;
    }

    private int _ChartInfoBackfillTotalCount
    {
        get => catalogChartInfoOwner.ChartInfoBackfillTotalCount;
        set => catalogChartInfoOwner.ChartInfoBackfillTotalCount = value;
    }

    private int _ChartInfoBackfillProcessedCount
    {
        get => catalogChartInfoOwner.ChartInfoBackfillProcessedCount;
        set => catalogChartInfoOwner.ChartInfoBackfillProcessedCount = value;
    }

    private int _ChartInfoBackfillDigestBackfilledCount
    {
        get => catalogChartInfoOwner.ChartInfoBackfillDigestBackfilledCount;
        set => catalogChartInfoOwner.ChartInfoBackfillDigestBackfilledCount = value;
    }

    private string _ChartInfoBackfillCurrentPath
    {
        get => catalogChartInfoOwner.ChartInfoBackfillCurrentPath;
        set => catalogChartInfoOwner.ChartInfoBackfillCurrentPath = value;
    }

    private ChartInfoHydrationAllCurrentSnapshot chartInfoHydrationAllCurrentSnapshot
    {
        get => catalogChartInfoOwner.HydrationAllCurrentSnapshot;
        set => catalogChartInfoOwner.HydrationAllCurrentSnapshot = value;
    }

    private bool _ChartInfoHydrationRunning
    {
        get => catalogChartInfoOwner.ChartInfoHydrationRunning;
        set => catalogChartInfoOwner.ChartInfoHydrationRunning = value;
    }

    private int _ChartInfoHydrationRequestedVersion
    {
        get => catalogChartInfoOwner.ChartInfoHydrationRequestedVersion;
        set => catalogChartInfoOwner.ChartInfoHydrationRequestedVersion = value;
    }

    private int _ChartInfoHydrationCompletedVersion
    {
        get => catalogChartInfoOwner.ChartInfoHydrationCompletedVersion;
        set => catalogChartInfoOwner.ChartInfoHydrationCompletedVersion = value;
    }

    private int _ChartInfoHydrationTotalCount
    {
        get => catalogChartInfoOwner.ChartInfoHydrationTotalCount;
        set => catalogChartInfoOwner.ChartInfoHydrationTotalCount = value;
    }

    private int _ChartInfoHydrationAppliedCount
    {
        get => catalogChartInfoOwner.ChartInfoHydrationAppliedCount;
        set => catalogChartInfoOwner.ChartInfoHydrationAppliedCount = value;
    }

    private LibraryInitializationProgressStage _LibraryInitializationProgressStage;

    private string _LibraryInitializationProgressScannerLabel = string.Empty;

    private int _LibraryInitializationProgressTotalCount;

    private int _LibraryInitializationProgressProcessedCount;

    private string _LibraryInitializationProgressCurrentPath = string.Empty;

    private LibraryInitializationProgressSnapshot publishedLibraryInitializationProgress =
        new(0L, LibraryInitializationProgressStage.None, string.Empty, 0, 0, string.Empty);

    private readonly Dictionary<LibraryInitializationProgressStage, LibraryInitializationProgressSnapshot> pendingLibraryInitializationProgress = [];

    private IReadOnlyList<LibraryInitializationProgressSnapshot> publishedLibraryInitializationProgressSnapshots =
        Array.AsReadOnly(Array.Empty<LibraryInitializationProgressSnapshot>());

    private long libraryInitializationProgressOperationToken;

    private long libraryInitializationProgressPendingVersion;

    private readonly Dictionary<LibraryInitializationProgressStage, long> libraryInitializationProgressReportTimestamps = [];

    private readonly AsyncLocal<long?> libraryInitializationProgressContext = new();

    // 操作入口で捕捉した識別を子Taskへ継承し、遅延通知へ現在の操作を付け直さない。
    private sealed class LibraryInitializationProgressScope : IDisposable
    {
        private readonly AsyncLocal<long?> context;
        private readonly long? previous;

        /// <summary>操作開始時の識別を、その実行と子Taskへ局所的に渡します。</summary>
        internal LibraryInitializationProgressScope(AsyncLocal<long?> context, long token)
        {
            this.context = context;
            previous = context.Value;
            context.Value = token;
        }

        public void Dispose() => context.Value = previous;
    }

    private bool libraryInitializationProgressPublicationScheduled;

    private int _LibraryDatabaseLoadCompletedVersion;

    private int _LibraryFileEnumerationCompletedVersion;

    private int _LibraryFileDiffCompletedVersion;

    private readonly object lockLibraryInitializationProgress = new();

    private int _ChartInfoIndexVersion
    {
        get => catalogChartInfoOwner.ChartInfoIndexVersion;
        set => catalogChartInfoOwner.ChartInfoIndexVersion = value;
    }

    private bool _ChartInfoIndexHydrated
    {
        get => catalogChartInfoOwner.ChartInfoIndexHydrated;
        set => catalogChartInfoOwner.ChartInfoIndexHydrated = value;
    }

    private bool _IsWriteLockHeldInitializeBMSFilesHealthStatus = true;

    private bool _IsWriteLockHeldInitializeBMSFilesEncodingInfo = true;

    private bool _IsWriteLockHeldInitializeBMSFilesZeroNote = true;

    private static readonly Regex lr2IRScoreRegex = new("\\t<score>\\r?\\n\\t\\t<hash>([a-f0-9]+)</hash>\\r?\\n\\t\\t<clear>(\\d+)</clear>\\r?\\n\\t\\t<notes>(\\d+)</notes>\\r?\\n\\t\\t<combo>(\\d+)</combo>\\r?\\n\\t\\t<pg>(\\d+)</pg>\\r?\\n\\t\\t<gr>(\\d+)</gr>\\r?\\n\\t\\t<gd>(\\d+)</gd>\\r?\\n\\t\\t<bd>(\\d+)</bd>\\r?\\n\\t\\t<pr>(\\d+)</pr>\\r?\\n\\t\\t<minbp>(\\d+)</minbp>\\r?\\n\\t\\t<option>(\\d+)</option>\\r?\\n\\t\\t<lastupdate>(\\d+)</lastupdate>\\r?\\n\\t</score>\\r?\\n", RegexOptions.Compiled);

    private static readonly Regex customTrimStartRegex1 = new("^(\\d+(S|D)P|midi|bms|music)[.:・\\s]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex customTrimEndRegex1 = new("(^|\\s+)[\\-!\"#$%&`'(,./:;<=>?@\\[^_~|]+$", RegexOptions.Compiled);

    private static readonly Regex customTrimEndRegex2 = new("\\s?[\\[(](\\d+|H|SP?|\\d+key[^\\s]*|hard])?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex customDeleteRegex1 = new("(^|[\\[［/(（<＜\\s]+)((.?obj|mov&obj|bga|midi|movie|object|mov|image|bgi|illust(ration|rated)?|差分|LYRICS|イラスト|絵|#include)([.:・\\s]+.*$|$)|(bms|layer|visual):.*$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex customMatchRegex1 = new("\\s+[\u3000！“”＃＄％＆‘’（）＊＋，－．／：；＜＝＞？＠［￥］\uff3e\uff3f\uffe3]+\\s+", RegexOptions.Compiled);

    private static readonly Regex customMatchRegex2 = new("〔(.*)〕", RegexOptions.Compiled);

    private static readonly Regex doubleSpacesRegex = new("\\s{2,}", RegexOptions.Compiled);

    private static readonly Regex endKakkoRegex = new("\\s*([-].*[-]|[`'].*[`']|[\"].*[\"]|[～].*[～]|[－].*[－]|[‘’].*[‘’]|[“”].*[“”]|[<].*[>]|[{].*[}]|[\\(].*[\\)]|[\\[].*[\\]]|[＜].*[＞]|[（].*[）]|[「].*[」]|[【].*[】]|[『].*[』]|[［].*[］]|[〈].*[〉]|[《].*[》]|[〔].*[〕]|[｛].*[｝])$", RegexOptions.Compiled);

    private static readonly Regex kakkoInnerRegex = new("(PMS|SP|ANOTHER|HYPER|NORMAL|EMPTY|DP|BGA|4[^\\d]|5[^\\d]|7[^\\d]|9[^\\d]|10[^\\d]|14[^\\d])[^\\w]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// ライブラリが管理する全 BMS ファイルの一覧です。
    /// セッターでは関連する snapshot / index / cache を自動的にリセットします。
    /// </summary>
    internal IReadOnlyList<ChartFile> BmsCharts
    {
        get
        {
            return catalogOwnedCollectionOwner.BmsRows;
        }
        set
        {
            using LibraryFileMutationLease mutationReservation = TryBeginLr2SongDbSyncBlockedMutation(
                "catalog_storage_rows");
            if (mutationReservation == null)
            {
                throw new InvalidOperationException(Resources.Warn_LibraryOperationBusy);
            }
            ApplyCatalogStorageRows(
                value,
                BmsonCharts,
                replaceBmsRows: true,
                replaceBmsonRows: false,
                notifyBmsRows: true,
                notifyBmsonRows: false);
        }
    }

    /// <summary>
    /// Replaces the selected raw catalog storage rows through the canonical storage-row owner.
    /// The mutation owner applies the raw rows and invalidates the derived owned collection;
    /// this facade composes cache, resource-health, and per-kind notification ordering.
    /// </summary>
    private void ApplyCatalogStorageRows(
        IEnumerable<ChartFile> bmsFiles,
        IEnumerable<ChartFile> bmsonSongs,
        bool replaceBmsRows,
        bool replaceBmsonRows,
        bool notifyBmsRows,
        bool notifyBmsonRows,
        Action<Action> postLeaseNotificationObserver = null)
    {
        libraryMutationOwner.ApplyCatalogStorageRows(
            bmsFiles,
            bmsonSongs,
            replaceBmsRows,
            replaceBmsonRows,
            notifyBmsRows,
            notifyBmsonRows,
            postLeaseNotificationObserver);
    }

    internal IEnumerable<ChartFile> ChartFilesUnregistered =>
        BmsCharts.Where(file => file?.Warnings?.Any(warning => warning.Category == ChartWarningCategory.Lr2Compatibility) == true);

    internal int NormalLibraryRefreshNotificationVersion => normalLibraryRefreshPublisher.Version;

    internal NormalLibraryRefreshNotificationBatch GetNormalLibraryRefreshNotificationsAfter(int handledVersion)
    {
        return normalLibraryRefreshPublisher.GetNotificationsAfter(handledVersion);
    }

    /// <summary>構築済みの所持MD5/SHA-256存在集合の内容版だけを取得します。索引を新規構築しません。</summary>
    /// <param name="version">warmなら既存内容版。coldなら0。</param>
    /// <returns>既存hash rootがwarmならtrue。同hashの別配置・Title・health・pathだけの更新では内容版を維持します。</returns>
    internal bool TryGetOwnedHashContentVersion(out int version)
        => catalogOwnedCollectionOwner.TryGetOwnedHashContentVersion(out version);

    internal int CatalogRevision => catalogOwnedCollectionOwner.CatalogRevision;

    internal OwnedChartCollectionVersionSnapshot CatalogStorageRowsVersion => catalogOwnedCollectionOwner.CaptureVersionSnapshot();

    internal IEnumerable<ChartFile> ChartFilesNeedResourceFix => GetChartsNeedResourceFix();

    internal IReadOnlyList<ChartFile> BmsonCharts
    {
        get
        {
            return catalogOwnedCollectionOwner.BmsonRows;
        }
        set
        {
            using LibraryFileMutationLease mutationReservation = TryBeginLr2SongDbSyncBlockedMutation(
                "catalog_storage_rows");
            if (mutationReservation == null)
            {
                throw new InvalidOperationException(Resources.Warn_LibraryOperationBusy);
            }
            ApplyCatalogStorageRows(
                BmsCharts,
                value,
                replaceBmsRows: false,
                replaceBmsonRows: true,
                notifyBmsRows: false,
                notifyBmsonRows: true);
        }
    }

    internal IEnumerable<ChartFile> ChartFilesNeedResourceFixIgnored => GetChartsNeedResourceFix(isInIgnoredList: true);

    /// <summary>WAVの健康度が100%未満で、資源警告を無視していない所持譜面です。</summary>
    internal IEnumerable<ChartFile> ChartFilesWavMissing => GetChartsWithWavMissing();

    /// <summary>
    /// 重複検出済みの chart group 一覧です。重複検出処理の結果が格納されます。
    /// </summary>
    /// <remarks>
    /// 値が変わった場合は、setterから戻る前に呼出しスレッドで変更を通知します。受け手は通知の中で一覧の構築を失効させるため、
    /// 通知を後から配送すると、その後に受理した表示要求を取り消します。通知先を同期に呼ぶので、ライブラリのロックを保持したまま呼びません。
    /// <see cref="SearchDuplicateChartGroups"/> はロック内でこのsetterを使わず、ロック解放後に同じ通知を配送します。
    /// </remarks>
    public List<DuplicateGroup> DuplicateChartGroups
    {
        get
        {
            return _DuplicateChartGroups;
        }
        set
        {
            if (_DuplicateChartGroups != value)
            {
                // 外部から設定された結果は、捕捉した所持集合から作られた保証がないため、次の検索を全体解析へ戻す。
                Volatile.Write(ref duplicateSearchBase, null);
                _DuplicateChartGroups = value;
                RaisePropertyChanged(nameof(DuplicateChartGroups));
            }
        }
    }

    internal int DuplicateChartGroupsInvalidationVersion => Volatile.Read(ref duplicateChartGroupsInvalidationVersion);

    private bool InvalidateDuplicateChartGroupsCache(bool publishNotification = true)
    {
        // 分裂配置の結果は、重複検索の結果の有無と通知の抑止に関係なく、同じ契機で失効させる。
        InvalidateSplitPlacementGroups();
        InvalidateAudioDuplicateFolders();
        if (_DuplicateChartGroups == null)
        {
            return false;
        }
        _DuplicateChartGroups = null;
        Interlocked.Increment(ref duplicateChartGroupsInvalidationVersion);
        if (publishNotification)
        {
            Task.Run(delegate
            {
                RaisePropertyChanged(() => DuplicateChartGroupsInvalidationVersion);
            }).ObserveFault("DuplicateChartGroupsInvalidationVersion");
        }
        return true;
    }

    private void MarkDuplicateWarningFullClearPending()
    {
        duplicateWarningTokens = [];
        duplicateWarningFullClearPending = true;
        Volatile.Write(ref duplicateSearchBase, null);
    }

    internal IEnumerable<ChartFile> ChartFilesGarbled => GetGarbledChartFiles(isInFixedList: false);

    internal IEnumerable<ChartFile> ChartFilesGarbledFixed => GetGarbledChartFiles(isInFixedList: true);

    internal IEnumerable<ChartFile> ChartFilesZeroNote => maintenanceService.GetZeroNoteCharts(
        CreateOwnedBmsChartFilesUnsafe(),
        ResolveChartInfoForChart);

    internal IEnumerable<ChartFile> ChartInfoParseFailedChartFiles => GetChartInfoParseFailedChartFiles();

    /// <summary>
    /// インストール待ち（Pending状態）の chart package を読み取り専用で公開します。
    /// コレクションの差し替えと変更通知は package lifecycle owner が行います。
    /// </summary>
    public IReadOnlyCollection<ChartPackage> ChartPackagesPending
    {
        get => packageLifecycleOwner.PendingPackagesView;
        set
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }
            packageLifecycleOwner.SetPendingPackages(
                value as ObservableCollection<ChartPackage>
                ?? new ObservableCollection<ChartPackage>(value));
        }
    }

    internal ReadOnlyObservableCollection<ChartPackage> PendingPackagesView
        => packageLifecycleOwner.PendingPackagesView;

    /// <summary>
    /// インストール済みの chart package のコレクションです。UIスレッドへのディスパッチに対応しています。
    /// </summary>
    public ObservableCollection<ChartPackage> ChartPackagesInstalled
    {
        get => packageLifecycleOwner.InstalledPackages;
        internal set => packageLifecycleOwner.SetInstalledPackages(value);
    }

    /// <summary>
    /// 親フォルダ一覧キャッシュの世代です。
    /// キャッシュ無効化のたびに増加し、UI 側はこの値の変化を契機に表示用ビューを再同期します。
    /// </summary>
    internal int BMSParentFolderListCacheVersion
    {
        get
        {
            lock (lockParentFolderList)
            {
                return bmsParentFolderListDirtyVersion;
            }
        }
    }

    /// <summary>
    /// 親フォルダ一覧キャッシュを無効化し、次回アクセス時に再構築が行われるようにマークします。
    /// </summary>
    private void InvalidateBMSParentFolderListCache()
    {
        lock (lockParentFolderList)
        {
            bmsParentFolderListDirty = true;
            bmsParentFolderListDirtyVersion++;
        }
    }

    /// <summary>
    /// BMS 検索ルートディレクトリの設定変更を親フォルダ一覧キャッシュへ反映するため、
    /// キャッシュを無効化して更新通知を発行します。
    /// </summary>
    internal void NotifyBMSDirectoriesChanged()
    {
        InvalidateBMSParentFolderListCacheAndNotify();
    }

    private void BmsRootRegistrationsPublished(object sender, EventArgs args)
    {
        if (IsShutdownRequested) { return; }
        InvalidateBMSParentFolderListCache();
        uiScheduler.Schedule(() =>
        {
            if (!IsShutdownRequested) { NotifyBMSParentFolderListCacheChanged(); }
        });
    }

    private void InvalidateBMSParentFolderListCacheAndNotify()
    {
        InvalidateBMSParentFolderListCache();
        NotifyBMSParentFolderListCacheChanged();
    }

    private void NotifyBMSParentFolderListCacheChanged()
    {
        RaisePropertyChanged(() => BMSParentFolderListCacheVersion);
    }

    /// <summary>
    /// 親フォルダ一覧キャッシュが無効化されており再構築が必要かどうかを返します。
    /// </summary>
    internal bool IsBMSParentFolderListCacheDirty()
    {
        lock (lockParentFolderList)
        {
            return bmsParentFolderListDirty;
        }
    }

    private List<string> CreateInstalledChartPathSnapshotForParentFolderCache(
        Action<string, string> stageMarker = null)
    {
        stageMarker?.Invoke("model_reader_wait_start", null);
        var readerWaitStopwatch = Stopwatch.StartNew();
        List<string> snapshot;
        using (rwlockBMSFiles.GetReaderGuard())
        {
            readerWaitStopwatch.Stop();
            snapshot = CreateOwnedChartPathSnapshotUnsafe();
        }
        stageMarker?.Invoke(
            "model_reader_wait_end",
            "elapsedMs=" + readerWaitStopwatch.ElapsedMilliseconds);
        return snapshot;
    }

    private List<string> CreateOwnedChartPathSnapshotUnsafe()
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreatePathSnapshot();
        }
    }

    /// <summary>
    /// 親フォルダ一覧のキャッシュスナップショットをバックグラウンドで構築します。
    /// キャッシュが有効な場合は null を返します。
    /// </summary>
    internal ParentFolderListCacheSnapshot BuildBMSParentFolderListCacheSnapshot(
        Action<string, string> stageMarker = null)
    {
        int version = 0;
        lock (lockParentFolderList)
        {
            if (!bmsParentFolderListDirty)
            {
                return null;
            }
            version = bmsParentFolderListDirtyVersion;
        }
        List<string> installedChartPaths = CreateInstalledChartPathSnapshotForParentFolderCache(stageMarker);
        stageMarker?.Invoke("path_snapshot_complete", null);
        BmsLibraryOptionsSnapshot options = CurrentOptionsSnapshot;
        ParentFolderListCacheSnapshot snapshot = parentFolderCacheService.BuildSnapshot(
            version,
            installedChartPaths,
            lr2SearchRootSnapshotOwner.Capture(options).Roots,
            options);
        stageMarker?.Invoke("cache_build_complete", null);
        return snapshot;
    }

    /// <summary>
    /// バックグラウンドで構築されたスナップショットを親フォルダ一覧キャッシュに適用します。
    /// バージョン不一致等でスキップされた場合は false を返します。
    /// </summary>
    internal bool TryApplyBMSParentFolderListCacheSnapshot(ParentFolderListCacheSnapshot snapshot)
    {
        if (snapshot == null)
        {
            return false;
        }
        lock (lockParentFolderList)
        {
            if (!bmsParentFolderListDirty)
            {
                return false;
            }
            if (snapshot.Version != bmsParentFolderListDirtyVersion)
            {
                return false;
            }
            IEnumerable<string> enumerable = snapshot.ParentFolders ?? Enumerable.Empty<string>();
            List<string> items = [.. enumerable.Except(bmsParentFolderListCache)];
            List<string> items2 = [.. bmsParentFolderListCache.Except(enumerable)];
            bmsParentFolderListCache = [.. enumerable];
            bmsParentFolderListDirty = false;
            LogInstallPerformance("parent_folder_cache rebuildMs=" + snapshot.RebuildMs + " added=" + items.Count + " removed=" + items2.Count + " total=" + bmsParentFolderListCache.Count);
            return true;
        }
    }

    /// <summary>
    /// 現在の親フォルダ候補スナップショットを返します。
    /// 必要に応じて同期的にキャッシュを再構築し、呼び出し側が UI 用ビューを独自に構築できるようにします。
    /// </summary>
    internal IReadOnlyList<string> GetBMSParentFolderListSnapshot()
    {
        while (true)
        {
            lock (lockParentFolderList)
            {
                if (!bmsParentFolderListDirty)
                {
                    return [.. bmsParentFolderListCache];
                }
            }

            ParentFolderListCacheSnapshot snapshot = BuildBMSParentFolderListCacheSnapshot();
            if (snapshot == null)
            {
                lock (lockParentFolderList)
                {
                    return [.. bmsParentFolderListCache];
                }
            }
            TryApplyBMSParentFolderListCacheSnapshot(snapshot);
        }
    }

    /// <summary>現在の移動先候補ルート・実在・所持から、選択した宛先を確認前に判定します。</summary>
    internal ChartMoveDestination CheckChartMoveDestination(string destination)
        => ChartMoveDestinations.Check(destination, GetBMSParentFolderListSnapshot(), FindDirectoriesWithDirectCharts);

    /// <summary>移動メニューで開いた枝の一段だけを、ファイルシステムと所持から求めます。</summary>
    internal IReadOnlyList<string> GetChartMoveDestinationChildren(string parent, string root)
        => ChartMoveDestinations.GetChildren(parent, root, FindDirectoriesWithDirectCharts);

    private HashSet<string> FindDirectoriesWithDirectCharts(IReadOnlyList<string> directories)
    {
        using (rwlockBMSFiles.GetReaderGuard())
        {
            lock (lockOwnedChartCollection)
            {
                return catalogOwnedCollectionOwner.Collection.CreateLibraryChartRefIndexSnapshot()
                    .FindDirectoriesWithDirectCharts(directories);
            }
        }
    }

    /// <summary>
    /// Returns the current parent-folder cache without rebuilding it.
    /// </summary>
    internal bool TryGetBMSParentFolderListCacheSnapshot(out IReadOnlyList<string> snapshot)
    {
        lock (lockParentFolderList)
        {
            if (bmsParentFolderListDirty)
            {
                snapshot = null;
                return false;
            }
            snapshot = [.. bmsParentFolderListCache];
            return true;
        }
    }

    private List<BMSScore> BMSScores
    {
        get
        {
            return _BMSScores;
        }
        set
        {
            if (_BMSScores != value)
            {
                DetachScoreSubscriptions();
                _BMSScores = value;
            }
        }
    }

    public int LR2ID
    {
        get
        {
            return _LR2ID;
        }
        private set
        {
            if (_LR2ID != value)
            {
                _LR2ID = value;
                RaisePropertyChanged("LR2ID");
            }
        }
    }

    /// <summary>
    /// score snapshot が利用可能かどうかを返します。
    /// score probe はこの状態が true であれば global hydration 完了を待たずに実行できます。
    /// </summary>
    public bool ScoreSnapshotReady
    {
        get
        {
            lock (lockScoreSnapshot)
            {
                return scoreSnapshot != null && scoreSnapshot.ActiveScoreSource != ActiveScoreSource.None
                    && scoreSnapshot.LoadStatus == ScoreTableLoadStatus.Loaded;
            }
        }
    }

    /// <summary>
    /// 現在公開中の score snapshot 版数です。
    /// playlist detail view の再反映判定に利用します。
    /// </summary>
    public int ScoreSnapshotVersion
    {
        get
        {
            lock (lockScoreSnapshot) { return scoreSnapshot?.Version ?? 0; }
        }
    }

    /// <summary>通信・DB確定・画面公開の実終端を一つのscheduler workとして追跡します。</summary>
    private void ScheduleDeferredRankingRefreshWorker(string reason)
    {
        Task Work() => Task.Run(ProcessDeferredRankingRefreshRequests);
        if (StartupBackgroundTaskScheduler == null)
        {
            Work().ObserveFault("ProcessDeferredRankingRefreshRequests");
            return;
        }
        if (!StartupBackgroundTaskScheduler("ranking_refresh_deferred", reason, null, Work))
        {
            lock (lockDeferredRankingRefresh)
            {
                deferredRankingRefreshLastCompletedVersion = deferredRankingRefreshRequestedVersion;
                deferredRankingRefreshRunning = false;
            }
            RankingRefreshCompletedVersion = deferredRankingRefreshLastCompletedVersion;
            RankingRefreshRunning = false;
        }
    }

    /// <summary>
    /// deferred score hydration worker が現在実行中かどうかを返します。
    /// </summary>
    public bool ScoreHydrationRunning
    {
        get
        {
            return _ScoreHydrationRunning;
        }
        private set
        {
            if (_ScoreHydrationRunning != value)
            {
                _ScoreHydrationRunning = value;
                RaisePropertyChanged(() => ScoreHydrationRunning);
            }
        }
    }

    /// <summary>
    /// 最後に要求された deferred score hydration の版数です。
    /// </summary>
    public int ScoreHydrationRequestedVersion
    {
        get
        {
            return _ScoreHydrationRequestedVersion;
        }
        private set
        {
            if (_ScoreHydrationRequestedVersion != value)
            {
                _ScoreHydrationRequestedVersion = value;
                RaisePropertyChanged(() => ScoreHydrationRequestedVersion);
            }
        }
    }

    /// <summary>
    /// 最後に完了した deferred score hydration の版数です。
    /// </summary>
    public int ScoreHydrationCompletedVersion
    {
        get
        {
            return _ScoreHydrationCompletedVersion;
        }
        private set
        {
            if (_ScoreHydrationCompletedVersion != value)
            {
                _ScoreHydrationCompletedVersion = value;
                RaisePropertyChanged(() => ScoreHydrationCompletedVersion);
            }
        }
    }

    /// <summary>
    /// deferred ranking refresh worker が現在実行中かどうかを返します。
    /// </summary>
    public bool RankingRefreshRunning
    {
        get
        {
            return _RankingRefreshRunning;
        }
        private set
        {
            if (_RankingRefreshRunning != value)
            {
                _RankingRefreshRunning = value;
                RaisePropertyChanged(() => RankingRefreshRunning);
            }
        }
    }

    /// <summary>
    /// 最後に要求された deferred ranking refresh の版数です。
    /// </summary>
    public int RankingRefreshRequestedVersion
    {
        get
        {
            return _RankingRefreshRequestedVersion;
        }
        private set
        {
            if (_RankingRefreshRequestedVersion != value)
            {
                _RankingRefreshRequestedVersion = value;
                RaisePropertyChanged(() => RankingRefreshRequestedVersion);
            }
        }
    }

    /// <summary>
    /// 最後に完了した deferred ranking refresh の版数です。
    /// </summary>
    public int RankingRefreshCompletedVersion
    {
        get
        {
            return _RankingRefreshCompletedVersion;
        }
        private set
        {
            if (_RankingRefreshCompletedVersion != value)
            {
                _RankingRefreshCompletedVersion = value;
                RaisePropertyChanged(() => RankingRefreshCompletedVersion);
            }
        }
    }

    public int InstallEstimationProgressVersion
    {
        get => packageLifecycleOwner.InstallEstimationProgressVersion;
    }

    /// <summary>
    /// installable maintenance deferred worker が現在実行中かどうかを返します。
    /// </summary>
    public bool InstallableMaintenanceDeferredRunning
    {
        get => packageLifecycleOwner?.IsInstallableMaintenanceRunning == true;
    }

    /// <summary>
    /// 最後に要求された installable maintenance deferred worker の版数です。
    /// </summary>
    public int InstallableMaintenanceDeferredRequestedVersion
    {
        get => packageLifecycleOwner?.InstallableMaintenanceRequestedVersion ?? 0;
    }

    /// <summary>
    /// 最後に完了した installable maintenance deferred worker の版数です。
    /// </summary>
    public int InstallableMaintenanceDeferredCompletedVersion
    {
        get => packageLifecycleOwner?.InstallableMaintenanceCompletedVersion ?? 0;
    }

    public bool MaintenanceHydrationRunning
    {
        get
        {
            return catalogMaintenanceOwner?.HydrationRunning == true;
        }
    }

    public int MaintenanceHydrationRequestedVersion
    {
        get
        {
            return catalogMaintenanceOwner?.HydrationRequestedVersion ?? 0;
        }
    }

    public int MaintenanceHydrationCompletedVersion
    {
        get
        {
            return catalogMaintenanceOwner?.HydrationCompletedVersion ?? 0;
        }
    }

    private void NotifyMaintenanceHydrationStateChanged()
    {
        RaisePropertyChanged(() => MaintenanceHydrationRunning);
        RaisePropertyChanged(() => MaintenanceHydrationRequestedVersion);
        RaisePropertyChanged(() => MaintenanceHydrationCompletedVersion);
    }

    public bool ChartDigestBackfillRunning
    {
        get
        {
            return _ChartDigestBackfillRunning;
        }
        private set
        {
            if (_ChartDigestBackfillRunning != value)
            {
                _ChartDigestBackfillRunning = value;
            }
        }
    }

    public int ChartDigestBackfillRequestedVersion
    {
        get
        {
            return _ChartDigestBackfillRequestedVersion;
        }
        private set
        {
            if (_ChartDigestBackfillRequestedVersion != value)
            {
                _ChartDigestBackfillRequestedVersion = value;
            }
        }
    }

    public int ChartDigestBackfillCompletedVersion
    {
        get
        {
            return _ChartDigestBackfillCompletedVersion;
        }
        private set
        {
            if (_ChartDigestBackfillCompletedVersion != value)
            {
                _ChartDigestBackfillCompletedVersion = value;
            }
        }
    }

    public int ChartDigestBackfillTotalCount
    {
        get
        {
            return _ChartDigestBackfillTotalCount;
        }
        private set
        {
            if (_ChartDigestBackfillTotalCount != value)
            {
                _ChartDigestBackfillTotalCount = value;
            }
        }
    }

    public int ChartDigestBackfillProcessedCount
    {
        get
        {
            return _ChartDigestBackfillProcessedCount;
        }
        private set
        {
            if (_ChartDigestBackfillProcessedCount != value)
            {
                _ChartDigestBackfillProcessedCount = value;
            }
        }
    }

    public string ChartDigestBackfillCurrentPath
    {
        get
        {
            return _ChartDigestBackfillCurrentPath;
        }
        private set
        {
            value ??= string.Empty;
            if (_ChartDigestBackfillCurrentPath != value)
            {
                _ChartDigestBackfillCurrentPath = value;
            }
        }
    }

    /// <summary>譜面情報補完の送出元要求版と件数を、同じ要求の変更不能な値として返します。</summary>
    internal ChartInfoWorkflowProgressSnapshot ChartInfoBackfillProgressSnapshot => catalogChartInfoOwner.BackfillProgressSnapshot;

    /// <summary>譜面情報読込みの送出元要求版と適用数を、同じ要求の変更不能な値として返します。</summary>
    internal ChartInfoWorkflowProgressSnapshot ChartInfoHydrationProgressSnapshot => catalogChartInfoOwner.HydrationProgressSnapshot;

    public bool ChartInfoBackfillRunning
    {
        get
        {
            return _ChartInfoBackfillRunning;
        }
        private set
        {
            if (_ChartInfoBackfillRunning != value)
            {
                _ChartInfoBackfillRunning = value;
            }
        }
    }

    /// <summary>
    /// chart_info 構築要求の版数です。
    /// </summary>
    public int ChartInfoBackfillRequestedVersion
    {
        get
        {
            return _ChartInfoBackfillRequestedVersion;
        }
        private set
        {
            if (_ChartInfoBackfillRequestedVersion != value)
            {
                _ChartInfoBackfillRequestedVersion = value;
            }
        }
    }

    /// <summary>
    /// 最後に完了した chart_info 構築要求の版数です。
    /// </summary>
    public int ChartInfoBackfillCompletedVersion
    {
        get
        {
            return _ChartInfoBackfillCompletedVersion;
        }
        private set
        {
            if (_ChartInfoBackfillCompletedVersion != value)
            {
                _ChartInfoBackfillCompletedVersion = value;
            }
        }
    }

    /// <summary>
    /// chart_info 構築対象の総件数です。
    /// </summary>
    public int ChartInfoBackfillTotalCount
    {
        get
        {
            return _ChartInfoBackfillTotalCount;
        }
        private set
        {
            if (_ChartInfoBackfillTotalCount != value)
            {
                _ChartInfoBackfillTotalCount = value;
            }
        }
    }

    /// <summary>
    /// chart_info 構築済み件数です。
    /// </summary>
    public int ChartInfoBackfillProcessedCount
    {
        get
        {
            return _ChartInfoBackfillProcessedCount;
        }
        private set
        {
            if (_ChartInfoBackfillProcessedCount != value)
            {
                _ChartInfoBackfillProcessedCount = value;
            }
        }
    }

    /// <summary>
    /// 最後に完了した chart_info 構築で SHA-256 digest を補完した BMS 譜面数です。
    /// </summary>
    public int ChartInfoBackfillDigestBackfilledCount
    {
        get
        {
            return _ChartInfoBackfillDigestBackfilledCount;
        }
        private set
        {
            if (_ChartInfoBackfillDigestBackfilledCount != value)
            {
                _ChartInfoBackfillDigestBackfilledCount = value;
            }
        }
    }

    /// <summary>
    /// chart_info 構築中の譜面パスです。
    /// </summary>
    public string ChartInfoBackfillCurrentPath
    {
        get
        {
            return _ChartInfoBackfillCurrentPath;
        }
        private set
        {
            value ??= string.Empty;
            if (_ChartInfoBackfillCurrentPath != value)
            {
                _ChartInfoBackfillCurrentPath = value;
            }
        }
    }

    public bool Lr2SongDbSyncRunning
    {
        get => lr2SynchronizationOwner.ObservableRunning;
    }

    public int Lr2SongDbSyncRequestedVersion
    {
        get => lr2SynchronizationOwner.ObservableRequestedVersion;
    }

    public int Lr2SongDbSyncCompletedVersion
    {
        get => lr2SynchronizationOwner.ObservableCompletedVersion;
    }

    public int Lr2SongDbSyncFailedVersion
    {
        get => lr2SynchronizationOwner.ObservableFailedVersion;
    }

    public int Lr2SongDbSyncTotalCount
    {
        get => lr2SynchronizationOwner.ObservableTotalCount;
    }

    public int Lr2SongDbSyncProcessedCount
    {
        get => lr2SynchronizationOwner.ObservableProcessedCount;
    }

    public string Lr2SongDbSyncStage
    {
        get => lr2SynchronizationOwner.ObservableStage;
    }

    public int Lr2SongDbSyncStageProcessedCount
    {
        get => lr2SynchronizationOwner.ObservableStageProcessedCount;
    }

    public int Lr2SongDbSyncStageTotalCount
    {
        get => lr2SynchronizationOwner.ObservableStageTotalCount;
    }

    public string Lr2SongDbSyncFailureMessage
    {
        get => lr2SynchronizationOwner.ObservableFailureMessage;
    }

    public int Lr2SongDbSyncStatusVersion
    {
        get => lr2SynchronizationOwner.ObservableStatusVersion;
    }

    internal Lr2SongDbSyncStatusSnapshot GetLr2SongDbSyncStatusSnapshot()
    {
        return lr2SynchronizationOwner.GetStatusSnapshot();
    }

    public LibraryInitializationProgressStage LibraryInitializationProgress
    {
        get
        {
            return _LibraryInitializationProgressStage;
        }
        private set
        {
            if (_LibraryInitializationProgressStage != value)
            {
                _LibraryInitializationProgressStage = value;
                RaisePropertyChanged(() => LibraryInitializationProgress);
            }
        }
    }

    public string LibraryInitializationProgressScannerLabel
    {
        get
        {
            return _LibraryInitializationProgressScannerLabel;
        }
        private set
        {
            value ??= string.Empty;
            if (_LibraryInitializationProgressScannerLabel != value)
            {
                _LibraryInitializationProgressScannerLabel = value;
                RaisePropertyChanged(() => LibraryInitializationProgressScannerLabel);
            }
        }
    }

    public int LibraryInitializationProgressTotalCount
    {
        get
        {
            return _LibraryInitializationProgressTotalCount;
        }
        private set
        {
            if (_LibraryInitializationProgressTotalCount != value)
            {
                _LibraryInitializationProgressTotalCount = value;
                RaisePropertyChanged(() => LibraryInitializationProgressTotalCount);
            }
        }
    }

    public int LibraryInitializationProgressProcessedCount
    {
        get
        {
            return _LibraryInitializationProgressProcessedCount;
        }
        private set
        {
            if (_LibraryInitializationProgressProcessedCount != value)
            {
                _LibraryInitializationProgressProcessedCount = value;
                RaisePropertyChanged(() => LibraryInitializationProgressProcessedCount);
            }
        }
    }

    public string LibraryInitializationProgressCurrentPath
    {
        get
        {
            return _LibraryInitializationProgressCurrentPath;
        }
        private set
        {
            value ??= string.Empty;
            if (_LibraryInitializationProgressCurrentPath != value)
            {
                _LibraryInitializationProgressCurrentPath = value;
                RaisePropertyChanged(() => LibraryInitializationProgressCurrentPath);
            }
        }
    }

    /// <summary>処理別最新詳細の公開集合の版です。</summary>
    public long LibraryInitializationProgressVersion =>
        Volatile.Read(ref publishedLibraryInitializationProgress).Version;

    /// <summary>互換参照用に、公開集合の最後に更新された詳細を返します。</summary>
    public LibraryInitializationProgressSnapshot GetLibraryInitializationProgressSnapshot()
    {
        return Volatile.Read(ref publishedLibraryInitializationProgress);
    }

    /// <summary>実行中の操作が送出した各処理の最新詳細を、変更不能な小さい集合で返します。</summary>
    public IReadOnlyList<LibraryInitializationProgressSnapshot> GetLibraryInitializationProgressSnapshots()
    {
        return Volatile.Read(ref publishedLibraryInitializationProgressSnapshots);
    }

    /// <summary>初期化・再読込みの表示識別を登録し、前の操作の未公開詳細を破棄します。</summary>
    /// <param name="operationToken">画面の操作開始時に捕捉した既存の識別です。</param>
    public void BeginLibraryInitializationProgressOperation(long operationToken)
    {
        lock (lockLibraryInitializationProgress)
        {
            libraryInitializationProgressOperationToken = operationToken;
            pendingLibraryInitializationProgress.Clear();
            libraryInitializationProgressReportTimestamps.Clear();
            libraryInitializationProgressPendingVersion++;
        }
    }

    public int LibraryDatabaseLoadCompletedVersion
    {
        get
        {
            return _LibraryDatabaseLoadCompletedVersion;
        }
        private set
        {
            if (_LibraryDatabaseLoadCompletedVersion != value)
            {
                _LibraryDatabaseLoadCompletedVersion = value;
                RaisePropertyChanged(() => LibraryDatabaseLoadCompletedVersion);
            }
        }
    }

    public int LibraryFileEnumerationCompletedVersion
    {
        get
        {
            return _LibraryFileEnumerationCompletedVersion;
        }
        private set
        {
            if (_LibraryFileEnumerationCompletedVersion != value)
            {
                _LibraryFileEnumerationCompletedVersion = value;
                RaisePropertyChanged(() => LibraryFileEnumerationCompletedVersion);
            }
        }
    }

    public int LibraryFileDiffCompletedVersion
    {
        get
        {
            return _LibraryFileDiffCompletedVersion;
        }
        private set
        {
            if (_LibraryFileDiffCompletedVersion != value)
            {
                _LibraryFileDiffCompletedVersion = value;
                RaisePropertyChanged(() => LibraryFileDiffCompletedVersion);
            }
        }
    }

    /// <summary>
    /// chart_info の既存行をメモリへ遅延適用中かどうかです。
    /// </summary>
    public bool ChartInfoHydrationRunning
    {
        get
        {
            return _ChartInfoHydrationRunning;
        }
        private set
        {
            if (_ChartInfoHydrationRunning != value)
            {
                _ChartInfoHydrationRunning = value;
            }
        }
    }

    /// <summary>
    /// chart_info 遅延適用要求の版数です。
    /// </summary>
    public int ChartInfoHydrationRequestedVersion
    {
        get
        {
            return _ChartInfoHydrationRequestedVersion;
        }
        private set
        {
            if (_ChartInfoHydrationRequestedVersion != value)
            {
                _ChartInfoHydrationRequestedVersion = value;
            }
        }
    }

    /// <summary>
    /// 最後に完了した chart_info 遅延適用要求の版数です。
    /// </summary>
    public int ChartInfoHydrationCompletedVersion
    {
        get
        {
            return _ChartInfoHydrationCompletedVersion;
        }
        private set
        {
            if (_ChartInfoHydrationCompletedVersion != value)
            {
                _ChartInfoHydrationCompletedVersion = value;
            }
        }
    }

    /// <summary>
    /// 読み込んだ chart_info 行数です。
    /// </summary>
    public int ChartInfoHydrationTotalCount
    {
        get
        {
            return _ChartInfoHydrationTotalCount;
        }
        private set
        {
            if (_ChartInfoHydrationTotalCount != value)
            {
                _ChartInfoHydrationTotalCount = value;
            }
        }
    }

    /// <summary>
    /// メモリ上の譜面へ適用した chart_info 件数です。
    /// </summary>
    public int ChartInfoHydrationAppliedCount
    {
        get
        {
            return _ChartInfoHydrationAppliedCount;
        }
        private set
        {
            if (_ChartInfoHydrationAppliedCount != value)
            {
                _ChartInfoHydrationAppliedCount = value;
            }
        }
    }

    /// <summary>
    /// このセッションで保持している chart_info index の版数です。
    /// hydration または backfill commit により、playlist 未所持行のメタデータ解決結果が変わるたびに進みます。
    /// </summary>
    public int ChartInfoIndexVersion
    {
        get
        {
            lock (lockChartInfoIndex)
            {
                return _ChartInfoIndexVersion;
            }
        }
    }

    /// <summary>
    /// chart_info index が DB snapshot で初期化済みかどうかです。
    /// </summary>
    public bool ChartInfoIndexHydrated
    {
        get
        {
            lock (lockChartInfoIndex)
            {
                return _ChartInfoIndexHydrated;
            }
        }
    }

    public bool IsWriteLockHeldInitializeAll
    {
        get
        {
            if (rwlockBMSFilesInitializedAll.LockingWriteCount == 0)
            {
                return rwlockBMSFilesInitializedAll.WaitingWriteCount > 0;
            }
            return true;
        }
    }

    public bool IsWriteLockHeldInitializeMin
    {
        get
        {
            if (rwlockBMSFilesInitializedMin.LockingWriteCount == 0)
            {
                return rwlockBMSFilesInitializedMin.WaitingWriteCount > 0;
            }
            return true;
        }
    }

    public bool IsWriteLockHeldInitializeBMSFiles
    {
        get
        {
            if (!IsWriteLockHeldInitializeMin && rwlockBMSFiles.LockingWriteCount == 0)
            {
                return rwlockBMSFiles.WaitingWriteCount > 0;
            }
            return true;
        }
    }

    public bool IsWriteLockHeldInitializdBMSFilesHealthStatus
    {
        get
        {
            return _IsWriteLockHeldInitializeBMSFilesHealthStatus;
        }
        set
        {
            if (_IsWriteLockHeldInitializeBMSFilesHealthStatus != value)
            {
                _IsWriteLockHeldInitializeBMSFilesHealthStatus = value;
                RaisePropertyChanged("IsWriteLockHeldInitializdBMSFilesHealthStatus");
            }
        }
    }

    public bool IsWriteLockHeldInitializeBMSFilesEncodingInfo
    {
        get
        {
            return _IsWriteLockHeldInitializeBMSFilesEncodingInfo;
        }
        set
        {
            if (_IsWriteLockHeldInitializeBMSFilesEncodingInfo != value)
            {
                _IsWriteLockHeldInitializeBMSFilesEncodingInfo = value;
                RaisePropertyChanged("IsWriteLockHeldInitializeBMSFilesEncodingInfo");
            }
        }
    }

    public bool IsWriteLockHeldInitializeBMSFilesZeroNote
    {
        get
        {
            return _IsWriteLockHeldInitializeBMSFilesZeroNote;
        }
        set
        {
            if (_IsWriteLockHeldInitializeBMSFilesZeroNote != value)
            {
                _IsWriteLockHeldInitializeBMSFilesZeroNote = value;
                RaisePropertyChanged("IsWriteLockHeldInitializeBMSFilesZeroNote");
            }
        }
    }

    public bool IsWriteLockHeldPendingInstallCharts
    {
        get
        {
            if (!IsWriteLockHeldInitializeAll && rwlockPendingInstallCharts.LockingWriteCount == 0)
            {
                return rwlockPendingInstallCharts.WaitingWriteCount > 0;
            }
            return true;
        }
    }

    public bool IsWriteLockHeldDuplicateChartGroups
    {
        get
        {
            if (rwlockDuplicateChartGroups.LockingWriteCount == 0)
            {
                return rwlockDuplicateChartGroups.WaitingWriteCount > 0;
            }
            return true;
        }
    }

    private bool UseLR2 => CurrentOptionsSnapshot.OperationModeLR2DB;

    private readonly Lr2SearchRootSnapshotOwner lr2SearchRootSnapshotOwner;

    private readonly IFileMutationService fileMutationService;

    private readonly IBmsLibraryDialogService dialogService;


    private readonly object everythingFallbackWarningGate = new();

    private long everythingFallbackWarningEpoch;

    private int everythingFallbackWarningQueued;
    private int fileScanSkippedIncompleteWarningQueued;
    private int emptyScanWithExistingDbWarningQueued;

    private readonly BmsLibraryDbGateway dbGateway;

    /// <summary>再構築前後のモデルと終了処理が共有する、構成寿命のDB所有者です。</summary>
    internal ApplicationDatabaseScope DatabaseScope => dbGateway.DatabaseScope;

    private readonly BmsLibraryDuplicateService duplicateService = new();

    private readonly BmsLibraryParentFolderCacheService parentFolderCacheService = new();

    private readonly BmsLibraryPlaylistReferenceOwner playlistReferenceOwner;

    private readonly BmsLibraryPackageInstallService packageInstallService = new();

    private readonly BmsLibraryLibraryFileOperationsService libraryFileOperationsService = new();

    private readonly LibraryFileOperationSynchronization libraryFileOperationSynchronization;

    private readonly LibraryMutationOwner libraryMutationOwner;

    private readonly BmsLibraryIrService irService = new();

    private readonly BmsLibraryInitializationService initializationService = new();

    private readonly LibraryFileScanPipelineOwner libraryFileScanPipelineOwner;

    private readonly LibraryDirectoryPreflightService directoryPreflightService;

    private readonly InstallDestinationStateOwner installDestinationStateOwner;

    private ChartInfoBuildService chartInfoBuildService => catalogChartInfoOwner.BuildService;

    private readonly IBmsLibraryIrClient irClient;

    private readonly BmsLibraryMaintenanceService maintenanceService = new();

    private readonly PackageLifecycleOwner packageLifecycleOwner;

    private readonly string startupRequiredFileScanReason;

    private readonly Func<BmsLibraryOptionsSnapshot> optionsSnapshotProvider;
    private readonly BmsRootRegistrationStore bmsRootRegistrations;

    /// <summary>登録を一回だけ捕捉して処理の不変入力へ揃えます。LR2では公開ownerを使い、standaloneでは共通readerを使います。</summary>
    private BmsLibraryOptionsSnapshot CurrentOptionsSnapshot
    {
        get
        {
            BmsLibraryOptionsSnapshot snapshot = (optionsSnapshotProvider()
                ?? throw new InvalidOperationException("BMS library options snapshot provider returned null.")).WithLr2Input(lr2config?.Capture());
            return snapshot.OperationModeLR2DB ? snapshot : snapshot with
            { StandaloneBmsRootPaths = bmsRootRegistrations.CaptureStandaloneRoots() };
        }
    }

    private BmsLibraryInstallEstimationService CreateInstallEstimationService()
    {
        return new BmsLibraryInstallEstimationService(CurrentOptionsSnapshot);
    }

    private BmsLibraryInstallEstimationService CreateInstallEstimationService(BmsLibraryOptionsSnapshot optionsSnapshot)
    {
        return new BmsLibraryInstallEstimationService(optionsSnapshot ?? CurrentOptionsSnapshot);
    }

    private const int PendingEstimateSourceBatchMaxRootsPerChunk = 256;

    private enum PendingInstallEstimateEvaluationOutcomeKind
    {
        NoOp,
        SourceSurfaceScanLimitExceeded,
        EstimatedResult,
        NotEvaluated
    }

    private sealed class PendingInstallEstimateEvaluationRequest
    {
        public int OrderIndex { get; set; }

        public ChartPackage Package { get; set; }

        public string DisplayName { get; set; } = string.Empty;

        public List<PackageChartEntry> AlreadyInstalledEntries { get; set; } = [];

        /// <summary>未所持群を優先し、全既所持の場合は全対象を評価します。</summary>
        public List<PackageChartEntry> TargetEntries { get; set; } = [];

        public ChartInstallationEstimateMode EstimateMode { get; set; }

        public InstallEstimationCandidatePolicy CandidatePolicy { get; set; }

        public bool WasPendingAtPreparation { get; set; }

        public PendingEstimateSourceBatchPackageState BatchState { get; set; }

        /// <summary>この要求が評価する譜面群を持つかを返します。</summary>
        public bool HasTargetEntries => TargetEntries.Count > 0;

        public bool AttemptInstalledResolve => AlreadyInstalledEntries.Count > 0 && HasTargetEntries;
    }

    private sealed class PendingPackageChartEntryPartition
    {
        public List<PackageChartEntry> PackageEntries { get; } = [];

        public List<PackageChartEntry> AlreadyInstalledEntries { get; } = [];

        public List<PackageChartEntry> MissingEntries { get; } = [];

        /// <summary>手動推定では未所持があればその群、なければ既所持を含む全群を評価します。</summary>
        public List<PackageChartEntry> ManualEstimationEntries => MissingEntries.Count > 0 ? MissingEntries : PackageEntries;
    }

    private sealed class PendingInstallEstimateEvaluationContext
    {
        public IInstalledChartLookupIndex InstalledChartLookupIndex { get; set; } = new InstalledChartLookupIndexSnapshot();

        public LibraryResourceIndexSnapshot ResourceIndexSnapshot { get; set; }

        public DirectoryResourceLookupCache DirectoryLookupCacheSnapshot => ResourceIndexSnapshot.DirectoryLookupCache;

        public BmsLibraryOptionsSnapshot OptionsSnapshot { get; set; } = new BmsLibraryOptionsSnapshot();
    }

    private sealed class InstallEstimationEvaluationData
    {
        public int ChartCount { get; set; }

        public InstallEstimationResult Result { get; set; }

        public long LazyHashBuildMsDelta { get; set; }

        public long LazyHashLookupCountDelta { get; set; }

        public int LazyHashEntriesAdded { get; set; }

        public string LazyHashBuildReason { get; set; } = "demand";

        public long SourceSurfaceScanMs { get; set; }

        public int SourceSurfaceChartFileCount { get; set; }

        public int SourceSurfaceResourceFileCount { get; set; }

        public int SourceSurfaceTrackedFileCount { get; set; }

        public long SourceSurfaceHashMaterializeMs { get; set; }

        public bool SourceSurfaceCacheHit { get; set; }

        public bool SourceSurfaceBatchHit { get; set; }

        public string SourceSurfaceScanBackend { get; set; } = string.Empty;

        public bool SourceSurfaceScanLimitExceeded { get; set; }

        public int SourceSurfaceVisitedFileSystemEntryCount { get; set; }

        public int SourceSurfaceMaxVisitedFileSystemEntryCount { get; set; }
    }

    private sealed class PendingInstallEstimateEvaluationResult
    {
        public PendingInstallEstimateEvaluationRequest Request { get; set; }

        public PendingInstallEstimateEvaluationOutcomeKind OutcomeKind { get; set; }

        public InstalledDirectoryLookupResult InstalledResolution { get; set; }

        public InstallEstimationEvaluationData EstimationData { get; set; }

    }

    private sealed class PendingInstallEstimateBatchCapture
    {
        public PendingInstallEstimateEvaluationContext Context { get; init; }

        public List<PendingInstallEstimateEvaluationRequest> Requests { get; init; } = [];
    }

    /// <summary>
    /// 通常構成のライブラリ窓口を作り、利用者操作と背景入力更新へ同じ受付を接続します。内部検証用の型付き推定診断は任意に接続できます。
    /// </summary>
    /// <param name="fileMutationService">ファイル変更の窓口。nullでは通常の耐障害実装を使います。</param>
    /// <param name="dialogService">ライブラリ操作の通知と確認の窓口。必須で、モデルは既定の実装を持たず構成が注入します。</param>
    /// <param name="installEstimationExecutionObserver">任意の診断観測。本番ではnullです。</param>
    /// <param name="chartFileScanner">固定入力を使う任意の譜面走査境界。本番ではnullです。</param>
    /// <param name="rootFileEnumerator">固定入力を使う任意のグループ列挙境界。本番ではnullです。</param>
    /// <param name="irClient">IR 通信境界。省略時は本文まで期限を適用する通常クライアント。</param>
    /// <param name="bmsRootRegistrations">構成の確定登録readerと保存主体。standaloneの別可変一覧を持ちません。</param>
    /// <param name="operationAdmission">構成で共有するL受付。独立した内部利用では専用受付を作ります。</param>
    /// <param name="playlistOperationAdmission">再構築前後で構成が共有するP受付。独立構成は専用受付を作り、DB・処理・終了状態はこのライブラリへ個別に所有します。</param>
    /// <param name="databaseScope">新旧モデル・読取り・終了処理が共有するDB所有者。</param>
    /// <param name="databaseLoadOptions">構成で捕捉済みのDB読取り方式。</param>
    internal BMSLibrary(
        ApplicationDatabaseScope databaseScope,
        BmsDatabaseLoadOptions databaseLoadOptions,
        string _lr2SongDB,
        Lr2ConfigOwner getLR2Config,
        string _lr2ScoreDB,
        IFileMutationService fileMutationService,
        IBmsLibraryDialogService dialogService,
        string startupRequiredFileScanReason,
        Func<BmsLibraryOptionsSnapshot> optionsSnapshotProvider,
        IUiScheduler uiScheduler,
        ApplicationPathSnapshot applicationPathSnapshot,
        BmsRootRegistrationStore bmsRootRegistrations,
        IInstallEstimationExecutionObserver installEstimationExecutionObserver = null,
        IChartFileScanner chartFileScanner = null,
        IRootFileEnumerator rootFileEnumerator = null,
        IBmsLibraryIrClient irClient = null,
        ChartFileOperationSynchronizer operationAdmission = null,
        ChartFileOperationSynchronizer playlistOperationAdmission = null)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        if (_lr2SongDB == null)
        {
            throw new ArgumentNullException("_LR2SongDB");
        }
        if (!LongPathFileSystem.FileExists(_lr2SongDB))
        {
            throw new ArgumentException(string.Format(Resources.Error_LR2SongDBNotFound, _lr2SongDB), "_LR2SongDB");
        }
        if (_lr2ScoreDB != null && !LongPathFileSystem.FileExists(_lr2ScoreDB))
        {
            throw new ArgumentException(string.Format(Resources.Error_LR2ScoreDBNotFound, _lr2ScoreDB), "_lr2ScoreDB");
        }
        catalogOwnedCollectionOwner.RefreshPublisher = normalLibraryRefreshPublisher;
        lr2SynchronizationRuntimeState = new(LogInstallPerformance);
        lr2config = getLR2Config;
        this.bmsRootRegistrations = bmsRootRegistrations ?? throw new ArgumentNullException(nameof(bmsRootRegistrations));
        playlistReferenceOwner = new(normalLibraryRefreshPublisher,
            () => TryInvokePostLeaseNotification(() => RaisePropertyChanged(nameof(NormalLibraryRefreshNotificationVersion)), "playlist_reference_change_notification_failed"));
        lr2SongDBPath = _lr2SongDB;
        lr2ScoreDBPath = _lr2ScoreDB;
        this.startupRequiredFileScanReason = startupRequiredFileScanReason;
        this.optionsSnapshotProvider = optionsSnapshotProvider
            ?? throw new ArgumentNullException(nameof(optionsSnapshotProvider));
        lr2config?.SetPlacement((this.optionsSnapshotProvider() ?? throw new InvalidOperationException("BMS library options snapshot provider returned null.")).CaptureOutputPlacement());
        this.uiScheduler = uiScheduler ?? throw new ArgumentNullException(nameof(uiScheduler));
        this.applicationPathSnapshot = applicationPathSnapshot
            ?? throw new ArgumentNullException(nameof(applicationPathSnapshot));
        this.installEstimationExecutionObserver = installEstimationExecutionObserver;
        this.irClient = irClient ?? new BmsLibraryIrClient();
        OperationAdmission = operationAdmission ?? new ChartFileOperationSynchronizer();
        everythingNative = new EverythingNative(this.applicationPathSnapshot);
        audioDuplicateRootFileEnumerator = rootFileEnumerator;
        this.fileMutationService = fileMutationService ?? new ResilientFileMutationService();
        this.dialogService = dialogService;
        dbGateway = new BmsLibraryDbGateway(databaseScope, databaseLoadOptions, lr2SongDBPath, lr2ScoreDBPath);
        catalogChartInfoOwner = new(
            RaisePropertyChanged,
            () => IsShutdownRequested,
            TrySkipForShutdown,
            () => StartupBackgroundTaskScheduler,
            LogInstallPerformance,
            OperationAdmission);
        Lr2ChartInfoCapability lr2ChartInfoCapability = new(catalogChartInfoOwner);
        catalogMutationOwner = new(
            catalogOwnedCollectionOwner,
            dbGateway);
        lr2SearchRootSnapshotOwner = new(
            lr2config,
            () => CurrentOptionsSnapshot);
        Lr2SynchronizationDataPort lr2SynchronizationDataPort = new(
            dbGateway,
            catalogMutationOwner,
            lr2ChartInfoCapability,
            catalogOwnedCollectionOwner,
            everythingNative,
            () => CurrentOptionsSnapshot,
            lr2SearchRootSnapshotOwner,
            lr2config);
        Lr2SynchronizationRuntimePort lr2SynchronizationRuntimePort = new(lr2SynchronizationRuntimeState);
        Lr2SynchronizationProjectionPort lr2SynchronizationProjectionPort = new(
            catalogOwnedCollectionOwner,
            lr2ChartInfoCapability,
            dbGateway,
            LogInstallPerformance);
        lr2SynchronizationOwner = new(
            lr2SynchronizationDataPort,
            lr2SynchronizationRuntimePort,
            lr2SynchronizationProjectionPort,
            QueueLr2ObservablePropertyChange,
            OperationAdmission,
            rootFileEnumerator,
            playlistOperationAdmission);
        catalogFileMutationAdmissionOwner = new(
            lr2SynchronizationOwner,
            catalogFileMutationReadinessOwner,
            CreateCatalogFileMutationRequiresFileDiffNotice);
        catalogWriteFailureSubscription = new(catalogMutationOwner, lr2SynchronizationOwner);
        resourceHealthOwner = new(
            maintenanceService,
            LogInstallPerformance,
            () => libraryMutationOwner.GetCurrentResourceHealthIndexVersion());
        installDestinationStateOwner = new(catalogOwnedCollectionOwner, CreateOwnedInstallDestinationRuntimeStateKeySnapshotUnsafe);
        directoryPreflightService = new LibraryDirectoryPreflightService();
        catalogMaintenanceOwner = new(
            initializationService,
            maintenanceService,
            catalogMutationOwner,
            dbGateway,
            resourceHealthOwner,
            catalogOwnedCollectionOwner,
            () => CurrentOptionsSnapshot,
            CreateOwnedChartCollectionViewUnsafe,
            CreateFullOwnedResourceMaintenanceTargetSet,
            catalogMutationOwner.EnterStorageRowsWriteGuard,
            libraryResourceIndexOwner,
            () => IsShutdownRequested,
            TrySkipForShutdown,
            () => StartupBackgroundTaskScheduler,
            ReportStartupBackgroundTask,
            GetDisplayedExceptionMessage,
            PublishMaintenanceHydrationReceipt,
            LogInstallPerformance,
            NotifyMaintenanceHydrationStateChanged,
            OperationAdmission);
        packageLifecycleOwner = new PackageLifecycleOwner(
            dbGateway,
            uiScheduler,
            propertyName => RaisePropertyChanged(propertyName),
            packages => new ObservableCollection<ChartPackage>(packages),
            () => RaisePropertyChanged(() => ChartPackagesInstalled),
            exception => NLogWrapper.FileLogger?.Warn(
                exception,
                "package_collection_post_guard_publication_failed"));
        libraryFileOperationSynchronization = new(
            new LibraryFileOperationMutationBoundary(lr2SynchronizationOwner),
            rwlockBMSFilesInitializedAll,
            rwlockBMSFilesInitializedMin,
            rwlockPendingInstallCharts,
            rwlockBMSFiles,
            rwlockSongDBInstall,
            new CatalogFileOperationMutationBoundary(catalogFileMutationAdmissionOwner));
        libraryMutationOwner = new(
            libraryFileOperationSynchronization,
            libraryFileOperationsService,
            packageInstallService,
            packageLifecycleOwner,
            libraryResourceIndexOwner,
            this.fileMutationService,
            installDestinationStateOwner,
            lr2SynchronizationOwner,
            catalogOwnedCollectionOwner,
            catalogMutationOwner,
            catalogMaintenanceOwner,
            resourceHealthOwner,
            ownedInputSnapshotGate,
            normalLibraryRefreshPublisher,
            CreateLr2NormalFolderCatalogMutationReceipt,
            CreateLr2NormalFolderCatalogMutationReceipt,
            InvalidateDuplicateChartGroupsCache,
            () => RaisePropertyChanged(() => DuplicateChartGroupsInvalidationVersion),
            MarkDuplicateWarningFullClearPending,
            InvalidateBMSParentFolderListCache,
            NotifyBMSParentFolderListCacheChanged,
            () => RaisePropertyChanged(() => CatalogRevision),
            () => RaisePropertyChanged(() => NormalLibraryRefreshNotificationVersion),
            CreateFullOwnedResourceMaintenanceTargetSet,
            LogStartupMemoryCheckpoint,
            CreateChartFolderPathFromCharts,
            GetDuplicateInstallRepairPaths,
            (charts, capability, postLeaseNotificationObserver, readFailures) => ApplyCatalogMaintenance(
                charts,
                kind: MaintenanceEvaluationKind.ResourceScan,
                resourceHealthIndexUpdateMode: ResourceHealthIndexUpdateMode.DeferOnUpdates,
                resourceHealthMutationReason: "merge_folder",
                capability: capability,
                postLeaseNotificationObserver: postLeaseNotificationObserver,
                readFailures: readFailures),
            LogReverseLookupMutationAndQueueWarmupIfNeeded,
            LogInstallPerformance,
            LogInstallPerformanceWarn,
            info => NLogWrapper.FileLogger?.Info(info),
            (exception, message) => NLogWrapper.FileLogger?.Warn(exception, message),
            targetOnlyFileMutationOptions,
            recursiveDirectoryTreeFileMutationOptions,
            bmsRootRegistrations,
            rootFileEnumerator);
        libraryFileScanPipelineOwner = new LibraryFileScanPipelineOwner(
            dbGateway,
            catalogOwnedCollectionOwner,
            () => everythingScanLoggingEnabled,
            ReportLibraryInitializationProgress,
            CompleteLibraryFileEnumerationProgress,
            CompleteLibraryFileDiffProgress,
            LogInstallPerformance,
            LogInstallPerformanceWarn,
            LogEverythingScan,
            LogStartupMemoryCheckpoint,
            GetDisplayedExceptionMessage,
            reason => { QueueEverythingFallbackWarning(reason); },
            reason => { QueueFileScanSkippedIncompleteWarning(reason); },
            reason => { QueueEmptyScanWithExistingDbWarning(reason); },
            Lr2Synchronization,
            catalogMutationOwner,
            catalogChartInfoOwner,
            resourceHealthOwner,
            libraryMutationOwner.ApplyFileScanCatalogReplacement,
            libraryMutationOwner.ApplyFileScanCatalogResidualForScan,
            initializationService,
            everythingNative,
            chartFileScanner,
            rootFileEnumerator,
            directoryPreflightService, this.bmsRootRegistrations);
        catalogChartInfoOwner.ConfigureWorkflow(
            dbGateway,
            catalogMutationOwner,
            catalogOwnedCollectionOwner,
            LogInstallPerformanceWarn,
            HandleCatalogChartInfoOwnerEvent,
            libraryMutationOwner.BeginOwnedDigestMutationWindow,
            libraryMutationOwner.PrepareOwnedChartDigestPublication,
            capability => CompleteAcceptedDuplicateDataAsync(capability));
        dbGateway.EnsureLibraryStartupSchema();
        listenerForRwlockBMSFilesInitializedAll = PropertyChangedSubscription.Create(rwlockBMSFilesInitializedAll);
        listenerForRwlockBMSFilesInitializedMin = PropertyChangedSubscription.Create(rwlockBMSFilesInitializedMin);
        listenerForRwlockDuplicateChartGroups = PropertyChangedSubscription.Create(rwlockDuplicateChartGroups);
        listenerForRwlockPendingInstallCharts = PropertyChangedSubscription.Create(rwlockPendingInstallCharts);
        listenerForRwlockBMSFiles = PropertyChangedSubscription.Create(rwlockBMSFiles);
        listenerForRwlockBMSFilesInitializedAll.RegisterHandler(() => rwlockBMSFilesInitializedAll.LockingWriteCount, delegate
        {
            RaisePropertyChanged(() => IsWriteLockHeldInitializeAll);
        });
        listenerForRwlockBMSFilesInitializedAll.RegisterHandler(() => rwlockBMSFilesInitializedAll.LockingWriteCount, delegate
        {
            RaisePropertyChanged(() => IsWriteLockHeldPendingInstallCharts);
        });
        listenerForRwlockBMSFilesInitializedMin.RegisterHandler(() => rwlockBMSFilesInitializedMin.LockingWriteCount, delegate
        {
            RaisePropertyChanged(() => IsWriteLockHeldInitializeMin);
        });
        listenerForRwlockBMSFilesInitializedMin.RegisterHandler(() => rwlockBMSFilesInitializedMin.LockingWriteCount, delegate
        {
            RaisePropertyChanged(() => IsWriteLockHeldInitializeBMSFiles);
        });
        listenerForRwlockDuplicateChartGroups.RegisterHandler(() => rwlockDuplicateChartGroups.LockingWriteCount, delegate
        {
            RaisePropertyChanged(() => IsWriteLockHeldDuplicateChartGroups);
        });
        listenerForRwlockPendingInstallCharts.RegisterHandler(() => rwlockPendingInstallCharts.LockingWriteCount, delegate
        {
            RaisePropertyChanged(() => IsWriteLockHeldPendingInstallCharts);
        });
        listenerForRwlockBMSFiles.RegisterHandler(() => rwlockBMSFiles.LockingWriteCount, delegate
        {
            RaisePropertyChanged(() => IsWriteLockHeldInitializeBMSFiles);
        });
        // 以後に構築処理を残さず、成功したモデルだけを共有storeの通知先へ接続します。
        this.bmsRootRegistrations.Published += BmsRootRegistrationsPublished;
    }

    /// <summary>
    /// 走査 producer が確定した residual facts を mutation owner へ渡します。
    /// </summary>
    /// <param name="residualEvent">走査で確定した residual facts。</param>
    /// <returns>lease 解放後に実行する公開 action。</returns>
    internal Action ApplyFileScanCatalogResidualForScan(FileScanCatalogResidualEvent residualEvent)
    {
        return libraryMutationOwner.ApplyFileScanCatalogResidualForScan(residualEvent);
    }

    /// <summary>
    /// 必要な状態採用後の純通知を発行します。leaseの解放時点は呼出元が所有します。
    /// 通知とその診断先の失敗は確定結果へ加えず、呼出元が残る独立した公開へ進めるようにします。
    /// </summary>
    private void TryInvokePostLeaseNotification(Action notification, string diagnostic)
    {
        if (notification == null)
        {
            return;
        }
        try
        {
            notification();
        }
        catch (OutOfMemoryException exception)
        {
            Environment.FailFast("通知中にメモリが不足しました。", exception);
        }
        catch (Exception exception)
        {
            try
            {
                NLogWrapper.FileLogger?.Warn(exception, diagnostic);
            }
            catch (OutOfMemoryException diagnosticFailure)
            {
                Environment.FailFast("通知失敗の診断中にメモリが不足しました。", diagnosticFailure);
            }
            catch (Exception)
            {
                // 診断先の二次失敗で、後続の独立した通知と延期scopeの完了を放棄しません。
            }
        }
    }

    private void QueueLr2ObservablePropertyChange(string propertyName)
    {
        long publicationVersion;
        lock (lr2PropertyPublicationGate)
        {
            pendingLr2PropertyNames.Add(propertyName);
            publicationVersion = ++lr2PropertyPublicationVersion;
            if (lr2PropertyPublicationScheduled)
            {
                return;
            }
            lr2PropertyPublicationScheduled = true;
        }

        ScheduleLr2PropertyChanges(publicationVersion);
    }

    private void ScheduleLr2PropertyChanges(long publicationVersion)
    {
        IUiScheduledOperation publication;
        try
        {
            publication = uiScheduler.Schedule(DrainLr2PropertyChanges);
        }
        catch (Exception ex)
        {
            DiscardPendingLr2PropertyChanges();
            LogInstallPerformanceWarn(
                "lr2_sync_property_publication_schedule_failed version="
                + publicationVersion
                + " exception="
                + ex.GetType().Name);
            return;
        }
        if (!publication.IsAccepted)
        {
            DiscardPendingLr2PropertyChanges();
            LogInstallPerformanceWarn(
                "lr2_sync_property_publication_rejected version="
                + publicationVersion
                + " reason="
                + publication.RejectionReason);
            return;
        }
        _ = publication.Completion.ContinueWith(
            task =>
            {
                if (task.IsCanceled || publication.IsAborted)
                {
                    DiscardPendingLr2PropertyChanges();
                    LogInstallPerformanceWarn(
                        "lr2_sync_property_publication_canceled version=" + publicationVersion);
                    return;
                }
                LogInstallPerformanceWarn(
                    "lr2_sync_property_publication_failed version="
                    + publicationVersion
                    + " exception="
                    + (task.Exception?.GetBaseException().GetType().Name ?? "unknown"));
            },
            CancellationToken.None,
            TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void DrainLr2PropertyChanges()
    {
        string[] propertyNames;
        lock (lr2PropertyPublicationGate)
        {
            propertyNames = [.. pendingLr2PropertyNames];
            pendingLr2PropertyNames.Clear();
        }

        foreach (string propertyName in propertyNames)
        {
            try
            {
                RaisePropertyChanged(propertyName);
            }
            catch (Exception ex)
            {
                LogInstallPerformanceWarn(
                    "lr2_sync_property_subscriber_failed property="
                    + (propertyName ?? string.Empty)
                    + " exception="
                    + ex.GetType().Name
                    + " message="
                    + GetDisplayedExceptionMessage(ex).Replace(Environment.NewLine, " | "));
            }
        }

        long nextPublicationVersion = 0;
        lock (lr2PropertyPublicationGate)
        {
            if (pendingLr2PropertyNames.Count == 0)
            {
                lr2PropertyPublicationScheduled = false;
            }
            else
            {
                nextPublicationVersion = lr2PropertyPublicationVersion;
            }
        }
        if (nextPublicationVersion != 0)
        {
            ScheduleLr2PropertyChanges(nextPublicationVersion);
        }
    }

    private void DiscardPendingLr2PropertyChanges()
    {
        lock (lr2PropertyPublicationGate)
        {
            pendingLr2PropertyNames.Clear();
            lr2PropertyPublicationScheduled = false;
        }
    }

    /// <summary>
    /// 現在有効な score source 由来の BMS スコア情報のコピーを取得します。
    /// </summary>
    public List<BMSScore> GetBMSScores()
    {
        ScoreSnapshot snapshot = GetScoreSnapshotForLookup(allowOnDemandBuild: true);
        if (snapshot != null)
        {
            if (snapshot.ActiveScoreSource == ActiveScoreSource.Beatoraja)
            {
                List<BMSScore> beatorajaScores = [];
                if (snapshot.ScoresBySha256 != null && snapshot.ScoresBySha256.Count > 0)
                {
                    List<ChartFile> charts = CreateOwnedChartInfoFullBackfillTargetSnapshot();
                    foreach (ChartFile chart in charts)
                    {
                        if (chart.Kind == ChartFileKind.Bms
                            && !string.IsNullOrWhiteSpace(chart.Md5)
                            && !string.IsNullOrWhiteSpace(chart.Sha256)
                            && snapshot.ScoresBySha256.TryGetValue(chart.Sha256, out BMSScore beatorajaScore))
                        {
                            beatorajaScores.Add(BmsLibraryIrService.CloneScoreForFileHash(beatorajaScore, chart.Md5));
                        }
                    }
                }
                return beatorajaScores;
            }
            if (snapshot.ActiveScoreSource == ActiveScoreSource.Lr2)
            {
                return [.. (snapshot.Scores ?? [])];
            }
            return [];
        }
        using (rwlockBMSScores.GetReaderGuard())
        {
            return BMSScores;
        }
    }

    /// <summary>
    /// 現在の score snapshot を playlist/diagnostics 向けに返します。
    /// 必要なら on-demand で構築します。
    /// </summary>
    /// <returns>現在の score snapshot。</returns>
    internal ScoreSnapshot GetScoreSnapshotForDiagnostics()
    {
        return GetScoreSnapshotForLookup(allowOnDemandBuild: true);
    }

    /// <summary>通常一覧の最初のscore投影前に既存lookupを捕捉します。未準備ならnullを返し、構築・確定・通知を開始しません。</summary>
    internal ScoreSnapshot CaptureScoreSnapshotForView()
    {
        return GetScoreSnapshotForLookup(allowOnDemandBuild: false);
    }

    internal ActiveScoreSource GetActiveScoreSourceForDiagnostics()
    {
        using (rwlockBMSScores.GetReaderGuard())
        {
            return activeScoreSource;
        }
    }

    /// <summary>
    /// 現在の score source のロード状態を返します。
    /// </summary>
    /// <returns>score source のロード状態。</returns>
    internal ScoreTableLoadStatus GetScoreTableLoadStatusForDiagnostics()
    {
        using (rwlockBMSScores.GetReaderGuard())
        {
            return scoreTableLoadStatus;
        }
    }

    /// <summary>
    /// score source のロード失敗理由を返します。
    /// </summary>
    /// <returns>失敗時の診断メッセージ。失敗していない場合は空文字列。</returns>
    internal string GetScoreTableLoadFailureMessageForDiagnostics()
    {
        using (rwlockBMSScores.GetReaderGuard())
        {
            return scoreTableLoadFailureMessage ?? string.Empty;
        }
    }

    internal Lr2PlayHistorySchemaStatusSnapshot GetLr2PlayHistorySchemaStatusSnapshot()
    {
        using (rwlockBMSScores.GetReaderGuard())
        {
            return Lr2PlayHistorySchemaStatusSnapshot.FromResult(lr2PlayHistorySchemaCheckResult);
        }
    }

    /// <summary>
    /// score snapshot と deferred worker の診断状態を返します。
    /// </summary>
    /// <returns>現在の score runtime state。</returns>
    internal ScoreRuntimeState GetScoreRuntimeStateForDiagnostics()
    {
        ScoreSnapshot snapshot;
        lock (lockScoreSnapshot)
        {
            snapshot = scoreSnapshot;
        }
        lock (lockDeferredScoreHydration)
        {
            lock (lockDeferredRankingRefresh)
            {
                return new ScoreRuntimeState
                {
                    SnapshotReady = snapshot != null && snapshot.ActiveScoreSource != ActiveScoreSource.None
                        && snapshot.LoadStatus == ScoreTableLoadStatus.Loaded,
                    SnapshotVersion = snapshot?.Version ?? 0,
                    ActiveScoreSource = snapshot?.ActiveScoreSource ?? ActiveScoreSource.None,
                    LoadStatus = snapshot?.LoadStatus ?? ScoreTableLoadStatus.NotConfigured,
                    LoadFailureMessage = snapshot?.LoadFailureMessage ?? string.Empty,
                    SourceGeneration = snapshot?.SourceGeneration ?? 0L,
                    HydrationRunning = deferredScoreHydrationRunning,
                    HydrationCompletedVersion = deferredScoreHydrationLastCompletedVersion,
                    RankingRefreshRunning = deferredRankingRefreshRunning,
                    RankingRefreshCompletedVersion = deferredRankingRefreshLastCompletedVersion
                };
            }
        }
    }

    internal InstallEstimationProgressSnapshot GetInstallEstimationProgressSnapshot()
    {
        return packageLifecycleOwner.GetInstallEstimationProgressSnapshot();
    }

    private void SetInstallEstimationProgress(InstallEstimationProgressSource source, int totalWorkCount, int completedWorkCount, string currentDisplayName)
    {
        packageLifecycleOwner.SetInstallEstimationProgress(source, totalWorkCount, completedWorkCount, currentDisplayName);
        if (installEstimationExecutionObserver != null)
        {
            installEstimationExecutionObserver.ObserveProgress(new InstallEstimationProgressObservation(
                totalWorkCount > 0,
                source,
                Math.Max(totalWorkCount, 0),
                Math.Max(0, Math.Min(completedWorkCount, Math.Max(totalWorkCount, 0))),
                currentDisplayName ?? string.Empty));
        }
    }

    private void ClearInstallEstimationProgress()
    {
        packageLifecycleOwner.ClearInstallEstimationProgress();
        if (installEstimationExecutionObserver != null)
        {
            installEstimationExecutionObserver.ObserveProgress(new InstallEstimationProgressObservation(
                IsActive: false,
                Source: InstallEstimationProgressSource.None,
                TotalWorkCount: 0,
                CompletedWorkCount: 0,
                CurrentDisplayName: string.Empty));
        }
    }

    /// <summary>全推定Taskの終端を待ち、今回実適用した有限の自動導入対象だけを正常時に返します。</summary>
    private IReadOnlyList<ChartPackage> ProcessPendingInstallEstimateBatch(PendingInstallEstimateBatchRequest request, CancellationToken token)
    {
        if (request == null)
        {
            return [];
        }
        if (request.PackageCount == 0)
        {
            token.ThrowIfCancellationRequested();
            return [];
        }
        AutomaticInstallEstimateTargets automaticTargets = request.Source == PendingInstallEstimateBatchSource.AutoInstall
            && request.OptionsSnapshot?.AutoInstallAfterAutomaticEstimation == true ? new() : null;
        var stopwatch = Stopwatch.StartNew();
        string source = ToPendingEstimateBatchSourceLogValue(request.Source);
        int lowConfidenceCount = 0;
        int completed = 0;
        var executionPolicy = InstallEstimationExecutionPolicy.ForPendingBatch(ResolvePendingInstallEstimateParallelPackageDegree(
            (request.OptionsSnapshot ?? CurrentOptionsSnapshot).PendingInstallEstimateMaxParallelPackages));
        PerformanceInteraction performanceInteraction = request.PerformanceInteraction;
        PerformanceInteraction? firstVisibleInteraction = performanceInteraction;
        if (Net10PerformanceLog.IsEnabled)
        {
            Net10PerformanceLog.Write(
                performanceInteraction,
                "owner_started",
                "source=" + source
                + " packages=" + request.PackageCount
                + " packageDegree=" + executionPolicy.WorkItemDegree);
        }
        LogInstallPerformance("pending_estimate_batch start source=" + source + " packages=" + request.PackageCount + " totalPackages=" + request.TotalPackageCount + " deferredPackages=" + request.DeferredPackageCount + " packageDegree=" + executionPolicy.WorkItemDegree + " display=" + (request.DisplayName ?? string.Empty));
        try
        {
            {
                SetInstallEstimationProgress(ToInstallEstimationProgressSource(request.Source), request.PackageCount, 0, request.DisplayName ?? string.Empty);
                PendingInstallEstimateBatchCapture evaluationCapture =
                    CapturePendingInstallEstimateBatch(request);
                ProcessPendingInstallEstimateEvaluationPipeline(
                    request,
                    source,
                    token,
                    evaluationCapture.Context,
                    evaluationCapture.Requests,
                    executionPolicy,
                    ref completed,
                    ref lowConfidenceCount,
                    ref firstVisibleInteraction, automaticTargets);
            }
            stopwatch.Stop();
            LogInstallPerformance("pending_estimate_batch done source=" + source + " packages=" + request.PackageCount + " totalPackages=" + request.TotalPackageCount + " deferredPackages=" + request.DeferredPackageCount + " packageDegree=" + executionPolicy.WorkItemDegree + " estimated=" + completed + " completed=" + (completed + request.DeferredPackageCount) + " elapsedMs=" + stopwatch.ElapsedMilliseconds + " lowConfidence=" + lowConfidenceCount);
            if (Net10PerformanceLog.IsEnabled)
            {
                Net10PerformanceLog.Write(
                    performanceInteraction,
                    "result_applied",
                    "estimated=" + completed
                    + " deferred=" + request.DeferredPackageCount
                    + " lowConfidence=" + lowConfidenceCount
                    + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
            }
        }
        finally
        {
            ClearInstallEstimationProgress();
        }
        token.ThrowIfCancellationRequested();
        if (automaticTargets == null) { return []; }
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        using (rwlockPendingInstallCharts.GetReaderGuard())
        using (rwlockBMSFiles.GetReaderGuard())
        {
            return automaticTargets.GetEligiblePackages(ChartPackagesPending, ContainsInstalledChartUnsafe);
        }
    }

    private PendingInstallEstimateEvaluationContext CreatePendingInstallEstimateEvaluationContextUnsafe(BmsLibraryOptionsSnapshot options = null)
    {
        lock (ownedInputSnapshotGate)
        {
            return CreatePendingInstallEstimateEvaluationContextUnderOwnedInputGateUnsafe(options);
        }
    }

    private PendingInstallEstimateEvaluationContext CreatePendingInstallEstimateEvaluationContextUnderOwnedInputGateUnsafe(BmsLibraryOptionsSnapshot options = null)
    {
        LibraryResourceIndexSnapshot resourceSnapshot = libraryResourceIndexOwner.CaptureSnapshot();
        (InstalledChartLookupIndexSnapshot Snapshot, long Generation) installedSnapshot =
            CreateInstalledChartLookupVersionedSnapshotUnderOwnedInputGateUnsafe();
        return new PendingInstallEstimateEvaluationContext
        {
            InstalledChartLookupIndex = installedSnapshot.Snapshot,
            ResourceIndexSnapshot = resourceSnapshot,
            OptionsSnapshot = options ?? CurrentOptionsSnapshot
        };
    }

    private PendingInstallEstimateBatchCapture CapturePendingInstallEstimateBatch(
        PendingInstallEstimateBatchRequest request)
    {
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockPendingInstallCharts.GetReaderGuard())
            {
                using (rwlockBMSFiles.GetReaderGuard())
                {
                    lock (ownedInputSnapshotGate)
                    {
                        PendingInstallEstimateEvaluationContext context =
                            CreatePendingInstallEstimateEvaluationContextUnderOwnedInputGateUnsafe(request?.OptionsSnapshot);
                        List<PendingInstallEstimateEvaluationRequest> requests = [];
                        if (request == null)
                        {
                            return new PendingInstallEstimateBatchCapture
                            {
                                Context = context,
                                Requests = requests
                            };
                        }

                        int orderIndex = 0;
                        bool canReusePreparedState = request.BatchSourceSnapshot?.PackageStates.Count > 0;
                        if (canReusePreparedState)
                        {
                            foreach (PendingEstimateSourceBatchPackageState state in request.BatchSourceSnapshot.PackageStates.Where(state => state?.Package != null))
                            {
                                requests.Add(new PendingInstallEstimateEvaluationRequest
                                {
                                    OrderIndex = orderIndex++,
                                    CandidatePolicy = request.CandidatePolicy,
                                    Package = state.Package,
                                    DisplayName = state.DisplayName,
                                    AlreadyInstalledEntries = [.. state.AlreadyInstalledEntries],
                                    TargetEntries = [.. state.TargetEntries],
                                    EstimateMode = state.EstimateMode,
                                    WasPendingAtPreparation = ChartPackagesPending.Contains(state.Package),
                                    BatchState = state
                                });
                            }
                        }
                        else
                        {
                            foreach (ChartPackage package in request.Packages)
                            {
                                PendingPackageChartEntryPartition partition = BuildPendingPackageChartEntryPartitionUnsafe(package);
                                List<PackageChartEntry> targetEntries = request.Source == PendingInstallEstimateBatchSource.AutoInstall
                                    ? partition.MissingEntries
                                    : partition.ManualEstimationEntries;
                                if (request.Source == PendingInstallEstimateBatchSource.AutoInstall && targetEntries.Count == 0)
                                {
                                    continue;
                                }
                                requests.Add(new PendingInstallEstimateEvaluationRequest
                                {
                                    OrderIndex = orderIndex++,
                                    CandidatePolicy = request.CandidatePolicy,
                                    Package = package,
                                    DisplayName = PendingInstallEstimateBatchRequest.GetDisplayName(package?.path),
                                    AlreadyInstalledEntries = partition.AlreadyInstalledEntries,
                                    TargetEntries = targetEntries,
                                    EstimateMode = ChartInstallationEstimateMode.Normal,
                                    WasPendingAtPreparation = package != null && ChartPackagesPending.Contains(package),
                                    BatchState = null
                                });
                            }
                        }
                        return new PendingInstallEstimateBatchCapture
                        {
                            Context = context,
                            Requests = requests
                        };
                    }
                }
            }
        }
    }

    private PendingPackageChartEntryPartition BuildPendingPackageChartEntryPartitionUnsafe(ChartPackage package)
    {
        var partition = new PendingPackageChartEntryPartition();
        foreach (PackageChartEntry entry in package?.ChartEntries ?? [])
        {
            if (entry?.Chart == null)
            {
                continue;
            }
            bool isInstalled = ContainsInstalledChartUnsafe(entry.Chart);
            partition.PackageEntries.Add(entry);
            if (isInstalled)
            {
                partition.AlreadyInstalledEntries.Add(entry);
            }
            else
            {
                partition.MissingEntries.Add(entry);
            }
        }
        return partition;
    }

    internal static int ResolveInstallEstimationDefaultDegree()
    {
        return BmsLibraryInstallEstimationService.ResolveDefaultCandidateEvaluationDegree();
    }

    internal static int ResolvePendingInstallEstimateParallelPackageDegree(int configured)
    {
        int resolved = configured == 0 ? ResolveInstallEstimationDefaultDegree() : configured;
        return Math.Max(1, resolved);
    }

    internal int ResolvePendingInstallEstimateParallelPackageDegree()
    {
        return ResolvePendingInstallEstimateParallelPackageDegree(CurrentOptionsSnapshot.PendingInstallEstimateMaxParallelPackages);
    }

    private sealed class InstallEstimationExecutionPolicy
    {
        private InstallEstimationExecutionPolicy(int workItemDegree, int candidateEvaluationDegree)
        {
            WorkItemDegree = Math.Max(1, workItemDegree);
            CandidateEvaluationDegree = BmsLibraryInstallEstimationService.NormalizeCandidateEvaluationDegree(candidateEvaluationDegree);
        }

        internal int WorkItemDegree { get; }

        internal int CandidateEvaluationDegree { get; }

        internal static InstallEstimationExecutionPolicy ForSingleWorkItem()
        {
            return new InstallEstimationExecutionPolicy(1, BmsLibraryInstallEstimationService.ResolveCandidateEvaluationDegree(asParallel: true));
        }

        internal static InstallEstimationExecutionPolicy ForManualBatch()
        {
            return new InstallEstimationExecutionPolicy(ResolveInstallEstimationDefaultDegree(), 1);
        }

        internal static InstallEstimationExecutionPolicy ForPendingBatch(int workItemDegree)
        {
            return new InstallEstimationExecutionPolicy(workItemDegree, 1);
        }
    }

    private void ProcessPendingInstallEstimateEvaluationPipeline(
        PendingInstallEstimateBatchRequest request,
        string source,
        CancellationToken token,
        PendingInstallEstimateEvaluationContext evaluationContext,
        List<PendingInstallEstimateEvaluationRequest> evaluationRequests,
        InstallEstimationExecutionPolicy executionPolicy,
        ref int completed,
        ref int lowConfidenceCount,
        ref PerformanceInteraction? firstVisibleInteraction,
        AutomaticInstallEstimateTargets automaticTargets = null)
    {
        executionPolicy ??= InstallEstimationExecutionPolicy.ForSingleWorkItem();
        List<(PendingInstallEstimateEvaluationRequest Request, Task<PendingInstallEstimateEvaluationResult> Task)> inFlight = [];
        List<PendingInstallEstimateEvaluationRequest> searchingRequests = [];
        int nextDispatchIndex = 0;
        int nextApplyIndex = 0;
        List<Exception> failures = [];
        var cancellationObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration cancellationRegistration = token.Register(() => cancellationObserved.TrySetResult(true));
        try
        {
            while (nextApplyIndex < evaluationRequests.Count)
            {
                if (token.IsCancellationRequested) { break; }
                Task<PendingInstallEstimateEvaluationResult> faulted = inFlight.Select(item => item.Task).FirstOrDefault(task => task.IsFaulted);
                if (faulted != null) { faulted.GetAwaiter().GetResult(); }
                while (!token.IsCancellationRequested && nextDispatchIndex < evaluationRequests.Count && inFlight.Count < executionPolicy.WorkItemDegree)
                {
                    if (inFlight.Any(item => item.Task.IsFaulted)) { break; }
                    PendingInstallEstimateEvaluationRequest dispatchRequest = evaluationRequests[nextDispatchIndex++];
                    SetPendingInstallEstimateSearchingState(dispatchRequest, isSearching: true);
                    searchingRequests.Add(dispatchRequest);
                    Task<PendingInstallEstimateEvaluationResult> evaluationTask = Task.Run(() => EvaluatePendingInstallEstimateRequest(
                        request.Source, dispatchRequest, evaluationContext, executionPolicy, token), token);
                    inFlight.Add((dispatchRequest, evaluationTask));
                }
                if (inFlight.Any(item => item.Task.IsFaulted)) { continue; }
                int slot = inFlight.FindIndex(item => item.Request.OrderIndex == nextApplyIndex);
                if (slot < 0) { break; }
                (PendingInstallEstimateEvaluationRequest Request, Task<PendingInstallEstimateEvaluationResult> Task) item = inFlight[slot];
                if (!item.Task.IsCompleted)
                {
                    // 先頭の未完判定と列挙の間に全評価が終わっても、そのTaskを必ず観測する。
                    Task.WhenAny(inFlight.Where(entry => !ReferenceEquals(entry.Task, item.Task) && !entry.Task.IsCompleted)
                        .Select(entry => (Task)entry.Task).Append(item.Task)
                        .Append(cancellationObserved.Task)).GetAwaiter().GetResult();
                    continue;
                }
                if (token.IsCancellationRequested) { break; }
                PendingInstallEstimateEvaluationResult result = item.Task.GetAwaiter().GetResult();
                inFlight.RemoveAt(slot);
                ApplyPendingInstallEstimateEvaluationResult(request, source, item.Request, result,
                    executionPolicy, token, ref completed, ref lowConfidenceCount, ref firstVisibleInteraction, automaticTargets);
                searchingRequests.Remove(item.Request);
                nextApplyIndex++;
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
        finally
        {
            // 受付は呼出元が保持する。開始済み兄弟を全て観測し、未適用結果を再利用・後から適用しない。
            if (token.IsCancellationRequested || failures.Count > 0)
            {
                try { installEstimationExecutionObserver?.ObserveDispatchStopped(); }
                catch (Exception exception) { failures.Add(exception); }
            }
            foreach ((PendingInstallEstimateEvaluationRequest Request, Task<PendingInstallEstimateEvaluationResult> Task) item in inFlight)
            {
                try { item.Task.GetAwaiter().GetResult(); }
                catch (Exception exception)
                {
                    if (!failures.Contains(exception)) { failures.Add(exception); }
                }
            }
            SetPendingInstallEstimateSearchingEntries(
                searchingRequests.SelectMany(searchingRequest => searchingRequest?.TargetEntries ?? []), isSearching: false);
        }
        if (failures.Count == 1) { ExceptionDispatchInfo.Capture(failures[0]).Throw(); }
        if (failures.Count > 1) { throw new AggregateException(failures); }
        token.ThrowIfCancellationRequested();
    }

    private PendingInstallEstimateEvaluationResult EvaluatePendingInstallEstimateRequest(
        PendingInstallEstimateBatchSource source,
        PendingInstallEstimateEvaluationRequest request,
        PendingInstallEstimateEvaluationContext evaluationContext,
        InstallEstimationExecutionPolicy executionPolicy,
        CancellationToken token)
    {
        if (installEstimationExecutionObserver == null)
        {
            return EvaluatePendingInstallEstimateRequestCore(request, evaluationContext, executionPolicy, token);
        }

        using IDisposable workItemScope = installEstimationExecutionObserver.BeginWorkItem(
            new InstallEstimationWorkItemObservation(
                source,
                request?.OrderIndex ?? -1,
                request?.DisplayName ?? string.Empty,
                executionPolicy?.WorkItemDegree ?? 1,
                executionPolicy?.CandidateEvaluationDegree ?? 1));
        PendingInstallEstimateEvaluationResult result = EvaluatePendingInstallEstimateRequestCore(request, evaluationContext, executionPolicy, token);
        installEstimationExecutionObserver.ObserveEvaluationCompleted(new(source, request.OrderIndex, request.DisplayName));
        return result;
    }

    private PendingInstallEstimateEvaluationResult EvaluatePendingInstallEstimateRequestCore(PendingInstallEstimateEvaluationRequest request, PendingInstallEstimateEvaluationContext evaluationContext, InstallEstimationExecutionPolicy executionPolicy, CancellationToken token, bool evaluateDetached = false)
    {
        var result = new PendingInstallEstimateEvaluationResult
        {
            Request = request,
            OutcomeKind = PendingInstallEstimateEvaluationOutcomeKind.NoOp
        };
        if (token.IsCancellationRequested || request == null || request.Package == null || (!request.WasPendingAtPreparation && !evaluateDetached))
        {
            result.OutcomeKind = PendingInstallEstimateEvaluationOutcomeKind.NotEvaluated;
            return result;
        }
        if (!request.HasTargetEntries)
        {
            return result;
        }
        if (HasConfirmedInstallDestination(request.TargetEntries))
        {
            return result;
        }
        foreach (PackageChartEntry entry in request.TargetEntries)
        {
            entry.AcquireResources();
        }

        if (request.AttemptInstalledResolve)
        {
            result.InstalledResolution = request.BatchState?.PreparationInstalledResolution?.Success == true
                ? request.BatchState.PreparationInstalledResolution
                : EvaluateInstalledDestinationFromPackage(request.Package, request.TargetEntries, evaluationContext);
            if (result.InstalledResolution.Success)
            {
                result.OutcomeKind = PendingInstallEstimateEvaluationOutcomeKind.EstimatedResult;
                result.EstimationData = EvaluateInstalledChartHashDestination(
                    result.InstalledResolution.InstallDirectory,
                    request.TargetEntries,
                    useThreadSafeResolver: true,
                    evaluationContext.OptionsSnapshot, package: request.Package, batchState: request.BatchState, directoryLookupCache: evaluationContext.DirectoryLookupCacheSnapshot, candidatePolicy: request.CandidatePolicy);
                if (result.EstimationData.SourceSurfaceScanLimitExceeded)
                {
                    result.OutcomeKind = PendingInstallEstimateEvaluationOutcomeKind.SourceSurfaceScanLimitExceeded;
                }
                return result;
            }
            if (result.InstalledResolution.Reason == InstalledDirectoryResolveReason.MultipleCandidateDirectories)
            {
                if (!HasUsableDirectoryLookupCache(evaluationContext?.DirectoryLookupCacheSnapshot))
                {
                    LogInstallPerformance("mixed_package_resolve failed reason=resource_index_unavailable missing=" + request.TargetEntries.Count + " candidateDirs=" + result.InstalledResolution.CandidateDirectoryCount);
                    result.OutcomeKind = PendingInstallEstimateEvaluationOutcomeKind.NoOp;
                    return result;
                }
                result.OutcomeKind = PendingInstallEstimateEvaluationOutcomeKind.EstimatedResult;
                result.EstimationData = EvaluateInstallEstimation(
                    request.Package,
                    request.TargetEntries,
                    executionPolicy.CandidateEvaluationDegree,
                    request.EstimateMode,
                    evaluationContext.OptionsSnapshot,
                    useThreadSafeResolvers: true,
                    useSharedLazyHashMetrics: true,
                    evaluationContext.DirectoryLookupCacheSnapshot,
                    request.BatchState,
                    result.InstalledResolution.CandidateDirectories,
                    result.InstalledResolution.GetCandidateDirectoryUniquePrimaryHashCount,
                    markInstalledDestinationAmbiguous: true, candidatePolicy: request.CandidatePolicy);
                if (result.EstimationData?.SourceSurfaceScanLimitExceeded == true)
                {
                    result.OutcomeKind = PendingInstallEstimateEvaluationOutcomeKind.SourceSurfaceScanLimitExceeded;
                }
                return result;
            }
            result.OutcomeKind = PendingInstallEstimateEvaluationOutcomeKind.NoOp;
            return result;
        }

        result.OutcomeKind = PendingInstallEstimateEvaluationOutcomeKind.EstimatedResult;
        result.EstimationData = EvaluateInstallEstimation(
            request.Package,
            request.TargetEntries,
            executionPolicy.CandidateEvaluationDegree,
            request.EstimateMode,
            evaluationContext.OptionsSnapshot,
            useThreadSafeResolvers: true,
            useSharedLazyHashMetrics: true,
            evaluationContext.DirectoryLookupCacheSnapshot,
            request.BatchState, candidatePolicy: request.CandidatePolicy);
        if (result.EstimationData?.SourceSurfaceScanLimitExceeded == true)
        {
            result.OutcomeKind = PendingInstallEstimateEvaluationOutcomeKind.SourceSurfaceScanLimitExceeded;
        }
        return result;
    }

    private static bool HasUsableDirectoryLookupCache(DirectoryResourceLookupCache directoryLookupCache)
    {
        return directoryLookupCache != null && directoryLookupCache.Count > 0;
    }

    private InstalledDirectoryLookupResult EvaluateInstalledDestinationFromPackage(ChartPackage package, IReadOnlyCollection<PackageChartEntry> missingEntries, PendingInstallEstimateEvaluationContext evaluationContext)
    {
        if (package == null || missingEntries == null || missingEntries.Count == 0)
        {
            return new InstalledDirectoryLookupResult
            {
                Reason = InstalledDirectoryResolveReason.NoInstalledDirectoryMatch
            };
        }
        BmsLibraryInstallEstimationService installEstimationService = CreateInstallEstimationService(evaluationContext?.OptionsSnapshot);
        return installEstimationService.TryResolveInstalledDestinationFromPackage(package, missingEntries, evaluationContext?.InstalledChartLookupIndex ?? new InstalledChartLookupIndexSnapshot());
    }

    private void ApplyPendingInstallEstimateEvaluationResult(
        PendingInstallEstimateBatchRequest batchRequest,
        string source,
        PendingInstallEstimateEvaluationRequest dispatchedRequest,
        PendingInstallEstimateEvaluationResult evaluationResult,
        InstallEstimationExecutionPolicy executionPolicy,
        CancellationToken token,
        ref int completed,
        ref int lowConfidenceCount,
        ref PerformanceInteraction? firstVisibleInteraction,
        AutomaticInstallEstimateTargets automaticTargets = null)
    {
        PendingInstallEstimateEvaluationRequest request = evaluationResult?.Request;
        List<PackageChartEntry> dispatchedSearchingEntries = [.. (dispatchedRequest?.TargetEntries ?? [])
            .Where(entry => entry != null)
            .Distinct()];
        string currentDisplayName = request?.DisplayName ?? string.Empty;
        SetInstallEstimationProgress(ToInstallEstimationProgressSource(batchRequest.Source), batchRequest.PackageCount, completed, currentDisplayName);
        bool isLowConfidence = false;
        List<Func<Action>> notificationDeferrals =
            DeferPackageEntryNotifications((request?.Package?.ChartEntries ?? []).Concat(dispatchedSearchingEntries));
        try
        {
            if (token.IsCancellationRequested) { return; }
            using (rwlockBMSFilesInitializedAll.GetReaderGuard())
            using (rwlockPendingInstallCharts.GetWriterGuard())
            using (rwlockBMSFiles.GetReaderGuard())
            using (rwlockSongDBInstall.GetWriterGuard())
            {
                isLowConfidence = ApplyPendingInstallEstimateEvaluationResultUnsafe(evaluationResult, automaticTargets);
            }
            installEstimationExecutionObserver?.ObserveResultApplied(new InstallEstimationAppliedObservation(
                batchRequest.Source, request?.OrderIndex ?? -1, currentDisplayName));
        }
        finally
        {
            using (rwlockBMSFilesInitializedAll.GetReaderGuard())
            {
                using (rwlockPendingInstallCharts.GetWriterGuard())
                {
                    using (rwlockBMSFiles.GetReaderGuard())
                    {
                        SetPendingInstallEstimateSearchingEntriesUnsafe(
                            dispatchedSearchingEntries,
                            isSearching: false);
                    }
                }
            }
            if (QueuePackageEntryNotificationPublication(
                notificationDeferrals,
                firstVisibleInteraction))
            {
                firstVisibleInteraction = null;
            }
        }
        completed++;
        if (isLowConfidence)
        {
            lowConfidenceCount++;
        }
        SetInstallEstimationProgress(ToInstallEstimationProgressSource(batchRequest.Source), batchRequest.PackageCount, completed, currentDisplayName);
        LogInstallPerformance("pending_estimate_batch progress source=" + source + " packageDegree=" + executionPolicy.WorkItemDegree + " completed=" + completed + "/" + batchRequest.PackageCount + " current=" + currentDisplayName);
    }

    private bool ApplyPendingInstallEstimateEvaluationResultUnsafe(PendingInstallEstimateEvaluationResult evaluationResult, AutomaticInstallEstimateTargets automaticTargets = null)
    {
        PendingInstallEstimateEvaluationRequest request = evaluationResult?.Request;
        if (request == null)
        {
            return false;
        }

        ChartPackage package = request.Package;
        if (package == null || !ChartPackagesPending.Contains(package))
        {
            return false;
        }

        package.DeferredEstimateReason = PendingEstimateDeferredReason.None;
        foreach (PackageChartEntry entry in request.TargetEntries.Concat(request.AlreadyInstalledEntries).Distinct())
        {
            if (entry?.Chart == null) { continue; }
            entry.ClearWarningsByCategory(ChartWarningCategory.InstalledState);
            if (ContainsInstalledChartUnsafe(entry.Chart))
            { entry.SetWarning(ChartWarningKind.AlreadyInstalled); }
        }

        var previouslyOwned = request.AlreadyInstalledEntries.ToHashSet();
        List<PackageChartEntry> currentTargetEntries = [.. request.TargetEntries.Where(entry => entry?.Chart != null
            && (previouslyOwned.Contains(entry) || !ContainsInstalledChartUnsafe(entry.Chart)))];
        if (currentTargetEntries.Count == 0)
        {
            return false;
        }
        if (HasConfirmedInstallDestination(currentTargetEntries))
        {
            return false;
        }

        if (request.AttemptInstalledResolve)
        {
            LogMixedPackageResolution(evaluationResult.InstalledResolution, package.path, request.TargetEntries.Count);
        }

        switch (evaluationResult.OutcomeKind)
        {
            case PendingInstallEstimateEvaluationOutcomeKind.SourceSurfaceScanLimitExceeded:
                LogSourceSurfaceScanLimitExceeded(evaluationResult.EstimationData, package?.path);
                ApplySourceSurfaceScanLimitExceededToPackageUnsafe(
                    package,
                    currentTargetEntries,
                    evaluationResult.EstimationData?.SourceSurfaceMaxVisitedFileSystemEntryCount ?? PackageInstallEstimationSnapshotBuilder.DefaultSourceSurfaceMaxVisitedFileSystemEntries);
                return false;
            case PendingInstallEstimateEvaluationOutcomeKind.EstimatedResult:
                {
                    LogInstallEstimationEvaluation(evaluationResult.EstimationData);
                    if (request.AttemptInstalledResolve && evaluationResult.EstimationData?.Result?.HasViableDestination != true)
                    {
                        ApplyInstalledDestinationResolveFailedToPackageUnsafe(package, currentTargetEntries);
                        return false;
                    }
                    ApplyInstallEstimationResultToEntries(currentTargetEntries, evaluationResult.EstimationData?.Result, package);
                    if (evaluationResult.EstimationData?.Result?.ShouldAutoApplyDestination == true)
                    {
                        automaticTargets?.Record(package, currentTargetEntries, evaluationResult.EstimationData.Result.DestinationDirectory);
                    }
                    return HasPendingLowConfidenceInstallDestination(currentTargetEntries);
                }
            case PendingInstallEstimateEvaluationOutcomeKind.NoOp:
                if (request.AttemptInstalledResolve)
                {
                    ApplyInstalledDestinationResolveFailedToPackageUnsafe(package, currentTargetEntries);
                }
                return false;
            default:
                return false;
        }
    }

    private void LogMixedPackageResolution(InstalledDirectoryLookupResult resolution, string packagePath, int missingFileCount)
    {
        if (resolution == null)
        {
            return;
        }
        if (resolution.Reason == InstalledDirectoryResolveReason.InstalledIndexEmpty && !resolution.Success)
        {
            LogInstallPerformance("mixed_package_resolve failed reason=installed_index_empty");
            return;
        }
        LogInstallPerformance("mixed_package_resolve start package=" + (packagePath ?? string.Empty) + " missing=" + missingFileCount + " installedMatched=" + resolution.MatchedHashCount + " candidateDirs=" + resolution.CandidateDirectoryCount);
        if (resolution.Success)
        {
            LogInstallPerformance("mixed_package_resolve selected dst=" + resolution.InstallDirectory + " matched=" + resolution.MatchedHashCount + " tieCandidates=" + resolution.CandidateDirectoryCount);
            return;
        }
        string reason = resolution.Reason switch
        {
            InstalledDirectoryResolveReason.InvalidInput => "invalid_input",
            InstalledDirectoryResolveReason.NoInstalledDirectoryMatch => "no_installed_dir_match",
            InstalledDirectoryResolveReason.MultipleCandidateDirectories => "multiple_candidate_directories",
            InstalledDirectoryResolveReason.MissingRepresentative => "missing_representative_not_found",
            InstalledDirectoryResolveReason.TieHealthBelowThreshold => "tie_health_below_threshold",
            InstalledDirectoryResolveReason.TieBreakUnresolved => "tie_break_unresolved",
            InstalledDirectoryResolveReason.InstalledIndexEmpty => "installed_index_empty",
            _ => "unknown"
        };
        LogInstallPerformance("mixed_package_resolve failed reason=" + reason + " tieCandidates=" + resolution.CandidateDirectoryCount);
    }

    private void SetPendingInstallEstimateSearchingState(PendingInstallEstimateEvaluationRequest request, bool isSearching)
    {
        SetPendingInstallEstimateSearchingEntries(request?.TargetEntries, isSearching);
    }

    private void SetPendingInstallEstimateSearchingEntries(
        IEnumerable<PackageChartEntry> entries,
        bool isSearching)
    {
        List<PackageChartEntry> distinctEntries = [.. (entries ?? [])
            .Where(entry => entry != null)
            .Distinct()];
        List<Func<Action>> notificationDeferrals =
            DeferPackageEntryNotifications(distinctEntries);
        try
        {
            using (rwlockBMSFilesInitializedAll.GetReaderGuard())
            {
                using (rwlockPendingInstallCharts.GetWriterGuard())
                {
                    using (rwlockBMSFiles.GetReaderGuard())
                    {
                        SetPendingInstallEstimateSearchingEntriesUnsafe(distinctEntries, isSearching);
                    }
                }
            }
        }
        finally
        {
            QueuePackageEntryNotificationPublication(notificationDeferrals);
        }
    }

    private static List<Func<Action>> DeferPackageEntryNotifications(
        IEnumerable<PackageChartEntry> entries)
    {
        return [.. (entries ?? [])
            .Where(entry => entry != null)
            .Distinct()
            .Select(entry => entry.DeferPropertyChangedNotificationPublication())];
    }

    private static void DiscardPackageEntryNotificationPublication(
        IEnumerable<Func<Action>> notificationDeferrals)
    {
        foreach (Func<Action> notificationDeferral in notificationDeferrals ?? [])
        {
            try
            {
                // Release the deferral scope, but intentionally discard the
                // publication because the command has a durable finalization
                // failure and must not emit ordinary success state.
                notificationDeferral?.Invoke();
            }
            catch (Exception exception)
            {
                NLogWrapper.FileLogger?.Warn(
                    exception,
                    "package_entry_notification_deferral_discard_failed");
            }
        }
    }

    private bool QueuePackageEntryNotificationPublication(
        IReadOnlyList<Func<Action>> notificationDeferrals,
        PerformanceInteraction? firstVisibleInteraction = null)
    {
        if (notificationDeferrals == null || notificationDeferrals.Count == 0)
        {
            return false;
        }
        List<Action> publications = [];
        for (int index = notificationDeferrals.Count - 1; index >= 0; index--)
        {
            Action entryPublication = notificationDeferrals[index]?.Invoke();
            if (entryPublication != null)
            {
                publications.Add(entryPublication);
            }
        }
        if (publications.Count == 0)
        {
            return false;
        }
        void Publish()
        {
            if (firstVisibleInteraction.HasValue && Net10PerformanceLog.IsEnabled)
            {
                Net10PerformanceLog.Write(
                    firstVisibleInteraction.Value,
                    "ui_started",
                    "surface=package_entries publications=" + publications.Count);
            }
            List<Exception> failures = [];
            foreach (Action entryPublication in publications)
            {
                try
                {
                    entryPublication();
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }
            if (failures.Count > 0)
            {
                throw new AggregateException(
                    "Package entry notification publication failed.",
                    failures);
            }
            if (firstVisibleInteraction.HasValue && Net10PerformanceLog.IsEnabled)
            {
                Net10PerformanceLog.Write(
                    firstVisibleInteraction.Value,
                    "ui_applied",
                    "surface=package_entries publications=" + publications.Count);
                Net10PerformanceLog.Write(
                    firstVisibleInteraction.Value,
                    "first_useful_visible",
                    "surface=package_entries");
            }
        }
        bool schedulesDispatcherWork = uiScheduler.IsAvailable;
        IUiScheduledOperation publication = uiScheduler.Schedule(Publish);
        if (!publication.IsAccepted)
        {
            LogInstallPerformanceWarn(
                "package_entry_notification_publication_rejected reason="
                + publication.RejectionReason);
            return false;
        }
        if (firstVisibleInteraction.HasValue
            && schedulesDispatcherWork
            && Net10PerformanceLog.IsEnabled)
        {
            Net10PerformanceLog.Write(
                firstVisibleInteraction.Value,
                "ui_queued",
                "surface=package_entries publications=" + publications.Count);
        }
        _ = publication.Completion.ContinueWith(
            task => LogInstallPerformanceWarn(
                task.IsCanceled || publication.IsAborted
                    ? "package_entry_notification_publication_canceled"
                    : "package_entry_notification_publication_failed exception="
                        + (task.Exception?.GetBaseException().GetType().Name ?? "unknown")),
            CancellationToken.None,
            TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return true;
    }

    private static void SetPendingInstallEstimateSearchingEntriesUnsafe(
        IEnumerable<PackageChartEntry> entries,
        bool isSearching)
    {
        foreach (PackageChartEntry entry in entries ?? [])
        {
            entry?.SetSearchingStatus(isSearching);
        }
    }

    private static string ToPendingEstimateBatchSourceLogValue(PendingInstallEstimateBatchSource source)
    {
        return source switch
        {
            PendingInstallEstimateBatchSource.AutoInstall => "auto_install",
            PendingInstallEstimateBatchSource.ManualReestimate => "manual_reestimate",
            _ => "unknown"
        };
    }

    private static InstallEstimationProgressSource ToInstallEstimationProgressSource(PendingInstallEstimateBatchSource source)
    {
        return source switch
        {
            PendingInstallEstimateBatchSource.AutoInstall => InstallEstimationProgressSource.AutoInstall,
            PendingInstallEstimateBatchSource.ManualReestimate => InstallEstimationProgressSource.ManualReestimate,
            _ => InstallEstimationProgressSource.None
        };
    }

    private void LogPendingEstimateSkippedPackage(string source, ChartPackage package)
    {
        PendingEstimateDeferredReason reason = package?.DeferredEstimateReason ?? PendingEstimateDeferredReason.None;
        string reasonLog = reason switch
        {
            PendingEstimateDeferredReason.CompleteSourceAudio => "complete_source_audio",
            PendingEstimateDeferredReason.InstalledDestinationResolveFailed => "installed_destination_resolve_failed",
            PendingEstimateDeferredReason.SourceSurfaceScanLimitExceeded => "source_surface_scan_limit_exceeded",
            _ => "unknown"
        };
        string message = "pending_estimate_batch skipped source=" + source + " package=" + (package?.path ?? string.Empty) + " reason=" + reasonLog;
        LogInstallPerformance(message);
    }

    /// <summary>同じ取り込み操作の非新規保留から、未所持を含む対象だけの分割・入力資源・保留理由を準備します。</summary>
    private PendingInstallEstimatePreparationResult PrepareAutomaticPendingEstimatePackagesUnsafe(IEnumerable<ChartPackage> packages, BmsLibraryOptionsSnapshot options)
    {
        List<ChartPackage> packageList = [.. (packages ?? []).Where(package => package != null).Distinct()];
        if (packageList.Count == 0)
        {
            return new PendingInstallEstimatePreparationResult();
        }

        const string sourceLogValue = "auto_install";
        {
            PendingEstimateSourceBatchSnapshot candidateSnapshot =
                PrepareAutomaticPendingEstimateSourcesUnsafe(packageList, options);

            PendingInstallEstimatePreparationResult result = CommitPendingEstimatePreparationUnsafe(candidateSnapshot);
            LogInstallPerformance("pending_estimate_source_batch_build source=" + sourceLogValue
                + " packages=" + packageList.Count
                + " roots=" + candidateSnapshot.RootCount
                + " chunks=" + candidateSnapshot.ChunkCount
                + " nativeBridgeMs=" + candidateSnapshot.NativeBridgeMs
                + " managedDecodeMs=" + candidateSnapshot.ManagedDecodeMs
                + " managedMaterializeMs=" + candidateSnapshot.ManagedMaterializeMs
                + " trackedFiles=" + candidateSnapshot.TrackedFileCount
                + " resourceFiles=" + candidateSnapshot.ResourceFileCount
                + " scanLimitExceeded=" + candidateSnapshot.ScanLimitExceeded.ToString().ToLowerInvariant()
                + " visitedEntries=" + candidateSnapshot.VisitedFileSystemEntryCount
                + " maxVisitedEntries=" + candidateSnapshot.MaxVisitedFileSystemEntryCount
                + " elapsedMs=" + candidateSnapshot.ElapsedMs);
            LogInstallPerformance("pending_estimate_source_batch_prefilter source=" + sourceLogValue
                + " packages=" + packageList.Count
                + " estimable=" + result.EstimablePackages.Count
                + " deferred=" + result.DeferredPackages.Count
                + " elapsedMs=" + result.BatchSourceSnapshot.PrefilterMs);
            return result;
        }
    }

    // 候補の段階では推定入力だけを捕捉し、保留の警告や導入先は確定処理まで変更しません。
    private PendingEstimateSourceBatchSnapshot PrepareAutomaticPendingEstimateSourcesUnsafe(List<ChartPackage> packages, BmsLibraryOptionsSnapshot options)
    {
        PendingEstimateSourceBatchSnapshot snapshot =
            BuildAutomaticPendingEstimateSourceBatchSnapshotUnsafe(packages, CreateInstallEstimationService(options), options);
        foreach (PendingEstimateSourceBatchPackageState state in snapshot.PackageStates)
        {
            if (!HasInstalledDestinationResolveFailed(state) && !HasSourceSurfaceScanLimitExceeded(state))
            {
                state.SkipAutomaticEstimation = ShouldDeferPendingEstimateBatchPackageUnsafe(state, options.AutoNewInstallMinAudioHealth);
            }
        }
        return snapshot;
    }

    private PendingInstallEstimatePreparationResult CommitPendingEstimatePreparationUnsafe(
        PendingEstimateSourceBatchSnapshot candidateSnapshot)
    {
        var committedResult = new PendingInstallEstimatePreparationResult();
        var estimableSnapshot = new PendingEstimateSourceBatchSnapshot
        {
            RootCount = candidateSnapshot.RootCount,
            ChunkCount = candidateSnapshot.ChunkCount,
            NativeBridgeMs = candidateSnapshot.NativeBridgeMs,
            ManagedDecodeMs = candidateSnapshot.ManagedDecodeMs,
            ManagedMaterializeMs = candidateSnapshot.ManagedMaterializeMs,
            TrackedFileCount = candidateSnapshot.TrackedFileCount,
            ResourceFileCount = candidateSnapshot.ResourceFileCount,
            ScanLimitExceeded = candidateSnapshot.ScanLimitExceeded,
            VisitedFileSystemEntryCount = candidateSnapshot.VisitedFileSystemEntryCount,
            MaxVisitedFileSystemEntryCount = candidateSnapshot.MaxVisitedFileSystemEntryCount,
            ElapsedMs = candidateSnapshot.ElapsedMs,
            ScanBackend = candidateSnapshot.ScanBackend
        };

        var prefilterStopwatch = Stopwatch.StartNew();
        lock (ownedInputSnapshotGate)
        {
            foreach (PendingEstimateSourceBatchPackageState state in candidateSnapshot.PackageStates)
            {

                if (HasInstalledDestinationResolveFailed(state))
                {
                    state.Package.DeferredEstimateReason = PendingEstimateDeferredReason.InstalledDestinationResolveFailed;
                    ApplyPackageMixedInstallWarningsToEntries(state.AlreadyInstalledEntries);
                    ApplyInstalledDestinationResolveFailedToPackageUnsafe(state.Package, state.TargetEntries);
                    committedResult.DeferredPackages.Add(state.Package);
                    continue;
                }

                if (HasSourceSurfaceScanLimitExceeded(state))
                {
                    ApplyPackageMixedInstallWarningsToEntries(state.AlreadyInstalledEntries);
                    ApplySourceSurfaceScanLimitExceededToPackageUnsafe(
                        state.Package,
                        state.TargetEntries,
                        state.SourceSurface?.MaxVisitedFileSystemEntryCount ?? PackageInstallEstimationSnapshotBuilder.DefaultSourceSurfaceMaxVisitedFileSystemEntries);
                    committedResult.DeferredPackages.Add(state.Package);
                    continue;
                }

                if (state.SkipAutomaticEstimation)
                {
                    state.Package.DeferredEstimateReason = PendingEstimateDeferredReason.CompleteSourceAudio;
                    ClearInstallEstimationStateUnsafe(state.PackageEntries, state.Package);
                    committedResult.DeferredPackages.Add(state.Package);
                    continue;
                }

                state.Package.DeferredEstimateReason = PendingEstimateDeferredReason.None;
                committedResult.EstimablePackages.Add(state.Package);
                estimableSnapshot.AddState(state);
            }
        }
        prefilterStopwatch.Stop();
        estimableSnapshot.PrefilterMs = prefilterStopwatch.ElapsedMilliseconds;
        committedResult.BatchSourceSnapshot = estimableSnapshot;
        return committedResult;
    }

    /// <summary>権威ある所持索引で未所持を確認してから、自動推定用の資源と入力元を捕捉します。</summary>
    private PendingEstimateSourceBatchSnapshot BuildAutomaticPendingEstimateSourceBatchSnapshotUnsafe(
        List<ChartPackage> packageList,
        BmsLibraryInstallEstimationService installEstimationService,
        BmsLibraryOptionsSnapshot options)
    {
        PendingInstallEstimateEvaluationContext preparationContext = null;
        var snapshot = new PendingEstimateSourceBatchSnapshot();
        var stopwatch = Stopwatch.StartNew();
        var sourceSurfaceByRoot = new Dictionary<string, SourceSurfaceEntryView>(StringComparer.OrdinalIgnoreCase);
        var rootsToScan = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (ChartPackage package in packageList ?? Enumerable.Empty<ChartPackage>())
        {
            PendingPackageChartEntryPartition partition = BuildPendingPackageChartEntryPartitionUnsafe(package);
            if (partition.MissingEntries.Count == 0)
            {
                continue;
            }
            installEstimationExecutionObserver?.ObservePreparation(new(PendingInstallEstimateBatchSource.AutoInstall, package.path));
            preparationContext ??= CreatePendingInstallEstimateEvaluationContextUnsafe(options);
            foreach (PackageChartEntry entry in partition.MissingEntries)
            {
                entry.AcquireResources();
            }
            (string sourceDirectory, bool isDirectoryPackage) = ResolvePendingEstimateSource(package?.path);
            IReadOnlyList<(ChartResourceSnapshot Resources, string RelativeDirectory)> targetChartResources =
                PackageInstallEstimationSnapshotBuilder.CaptureTargetChartResources(package?.path, partition.MissingEntries, isDirectoryPackage);
            var state = new PendingEstimateSourceBatchPackageState
            {
                Package = package,
                DisplayName = PendingInstallEstimateBatchRequest.GetDisplayName(package?.path),
                SourceDirectory = sourceDirectory,
                PackageEntries = partition.PackageEntries,
                AlreadyInstalledEntries = partition.AlreadyInstalledEntries,
                TargetEntries = partition.MissingEntries,
                TargetChartResources = targetChartResources,
                ChartResources = ChartResourceSnapshot.CreatePlacedAggregate(targetChartResources.Select(item => (item.Resources.ResourceReferences, item.RelativeDirectory))),
                EstimateMode = ChartInstallationEstimateMode.Normal
            };
            if (state.AttemptInstalledResolve)
            {
                state.PreparationInstalledResolution = installEstimationService.TryResolveInstalledDestinationFromPackage(
                    package,
                    state.TargetEntries,
                    preparationContext.InstalledChartLookupIndex);
            }

            if (state.HasTargetEntries
                && !HasInstalledDestinationResolveFailed(state)
                && LongPathFileSystem.DirectoryExists(state.Package?.path)
                && !string.IsNullOrWhiteSpace(state.SourceDirectory)
                && LongPathFileSystem.DirectoryExists(state.SourceDirectory))
            {
                rootsToScan.Add(state.SourceDirectory);
            }

            snapshot.PackageStates.Add(state);
        }

        TryPopulatePendingEstimateSourceSurfaceViewsUnsafe(rootsToScan, sourceSurfaceByRoot, snapshot);

        foreach (PendingEstimateSourceBatchPackageState state in snapshot.PackageStates)
        {
            if (HasInstalledDestinationResolveFailed(state))
            {
                continue;
            }

            if (!LongPathFileSystem.DirectoryExists(state.Package?.path))
            {
                continue;
            }

            if (!state.HasTargetEntries || string.IsNullOrWhiteSpace(state.SourceDirectory))
            {
                continue;
            }

            if (sourceSurfaceByRoot.TryGetValue(state.SourceDirectory, out SourceSurfaceEntryView sourceSurface))
            {
                state.SourceSurface = sourceSurface;
                state.UsesBatchSourceSurface = sourceSurface != null;
                continue;
            }

            PackageInstallSurfaceSnapshot fallbackSnapshot = PackageInstallEstimationSnapshotBuilder.BuildPackageInstallSurfaceSnapshot(state.Package?.path);
            state.SourceSurface = CreateSourceSurfaceEntryView(fallbackSnapshot, state.SourceDirectory);
            state.UsesBatchSourceSurface = state.SourceSurface != null;
        }

        stopwatch.Stop();
        snapshot.ElapsedMs = stopwatch.ElapsedMilliseconds;
        if (string.IsNullOrWhiteSpace(snapshot.ScanBackend))
        {
            snapshot.ScanBackend = sourceSurfaceByRoot.Values.Select(view => view?.ScanBackend).FirstOrDefault(backend => !string.IsNullOrWhiteSpace(backend))
                ?? string.Empty;
        }

        return snapshot;
    }

    private void TryPopulatePendingEstimateSourceSurfaceViewsUnsafe(IEnumerable<string> roots, IDictionary<string, SourceSurfaceEntryView> sourceSurfaceByRoot, PendingEstimateSourceBatchSnapshot snapshot)
    {
        if (sourceSurfaceByRoot == null || snapshot == null)
        {
            return;
        }

        List<string> distinctRoots = [.. (roots ?? [])
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        snapshot.RootCount = distinctRoots.Count;
        if (distinctRoots.Count == 0)
        {
            return;
        }

        snapshot.ScanBackend = "bounded_fast_source_surface";
        List<List<string>> chunks = [.. distinctRoots
            .Select((root, index) => new { Root = root, Index = index })
            .GroupBy(item => item.Index / PendingEstimateSourceBatchMaxRootsPerChunk)
            .Select(group => group.Select(item => item.Root).ToList())];
        snapshot.ChunkCount = chunks.Count;

        foreach (string root in distinctRoots)
        {
            PackageInstallSurfaceSnapshot fallbackSnapshot = PackageInstallEstimationSnapshotBuilder.BuildPackageInstallSurfaceSnapshot(root);
            SourceSurfaceEntryView view = CreateSourceSurfaceEntryView(fallbackSnapshot, root);
            sourceSurfaceByRoot[root] = view;
            snapshot.TrackedFileCount += view.TrackedFileCount;
            snapshot.ResourceFileCount += view.ResourceFileCount;
            snapshot.ManagedMaterializeMs += view.HashMaterializeMs;
            snapshot.VisitedFileSystemEntryCount += view.VisitedFileSystemEntryCount;
            snapshot.MaxVisitedFileSystemEntryCount = Math.Max(snapshot.MaxVisitedFileSystemEntryCount, view.MaxVisitedFileSystemEntryCount);
            snapshot.ScanLimitExceeded = snapshot.ScanLimitExceeded || view.ScanLimitExceeded;
        }
    }

    private static SourceSurfaceEntryView CreateSourceSurfaceEntryView(PackageInstallSurfaceSnapshot snapshot, string sourceDirectory)
    {
        return new SourceSurfaceEntryView
        {
            SourceDirectory = sourceDirectory ?? snapshot?.SourceDirectory ?? string.Empty,
            ResourceEntry = (snapshot?.SourceCandidateResources ?? new DirectoryResourceLookupCache.Entry()).Clone(),
            ChartFileCount = snapshot?.ChartFileCount ?? 0,
            ResourceFileCount = snapshot?.ResourceFileCount ?? 0,
            TrackedFileCount = snapshot?.TrackedFileCount ?? 0,
            ScanMs = snapshot?.ScanMs ?? 0L,
            HashMaterializeMs = snapshot?.HashMaterializeMs ?? 0L,
            ScanBackend = snapshot?.ScanBackend ?? "bounded_fast_source_surface",
            IsComplete = snapshot?.IsComplete == true,
            ScanLimitExceeded = snapshot?.ScanLimitExceeded ?? false,
            VisitedFileSystemEntryCount = snapshot?.VisitedFileSystemEntryCount ?? 0,
            MaxVisitedFileSystemEntryCount = snapshot?.MaxVisitedFileSystemEntryCount ?? 0
        };
    }

    private static bool HasSourceSurfaceScanLimitExceeded(PendingEstimateSourceBatchPackageState state)
    {
        return state?.SourceSurface?.ScanLimitExceeded == true;
    }

    private static bool HasInstalledDestinationResolveFailed(PendingEstimateSourceBatchPackageState state)
    {
        return state?.AttemptInstalledResolve == true
            && state.PreparationInstalledResolution != null
            && !state.PreparationInstalledResolution.Success
            && state.PreparationInstalledResolution.Reason != InstalledDirectoryResolveReason.MultipleCandidateDirectories;
    }

    /// <summary>
    /// 全譜面が同梱分の音源で自動新規インストールの最低充足率を満たす場合に、リソースから新たに候補を探す処理を省略します。
    /// 判定は音源の充足だけで行い、音源以外の不足など保留になった理由には依存しません。Keep設定で残した新規対象は、準備前に自動推定から除外されるためこの判定に届きません。
    /// </summary>
    private static bool ShouldDeferPendingEstimateBatchPackageUnsafe(PendingEstimateSourceBatchPackageState state, int autoNewInstallMinAudioHealth)
    {
        if (state?.Package == null || !state.HasTargetEntries)
        {
            return false;
        }

        // 既知のハッシュ候補は、最低音源充足率を満たす音源でもStrong評価を残し、新たなリソース探索だけを省略します。
        if (state.PreparationInstalledResolution?.Success == true
            || state.PreparationInstalledResolution?.Reason == InstalledDirectoryResolveReason.MultipleCandidateDirectories)
        {
            return false;
        }

        return BmsLibraryInstallEstimationService.AllChartsMeetAutoNewInstallAudioThreshold(
            state.TargetChartResources, state.SourceSurface?.ResourceEntry, state.SourceSurface?.IsComplete ?? true, autoNewInstallMinAudioHealth);
    }

    /// <summary>既存の入力型判定を相対配置の捕捉と共有し、存在確認を追加せず入力元を解決します。解決不能をdirectory型として補完しません。</summary>
    private static (string SourceDirectory, bool IsDirectoryPackage) ResolvePendingEstimateSource(string packagePath)
    {
        if (string.IsNullOrWhiteSpace(packagePath))
        {
            return (string.Empty, false);
        }

        try
        {
            string normalizedPath = LongPathFileSystem.NormalizePathForStorage(packagePath);
            if (LongPathFileSystem.DirectoryExists(normalizedPath))
            {
                return (LongPathFileSystem.TrimTrailingDirectorySeparators(normalizedPath), true);
            }

            return (Path.GetDirectoryName(normalizedPath) ?? string.Empty, false);
        }
        catch
        {
            return (string.Empty, false);
        }
    }

    private void ClearInstallEstimationStateUnsafe(IEnumerable<PackageChartEntry> entries, ChartPackage package)
    {
        foreach (PackageChartEntry entry in (entries ?? []).Where(entry => entry?.Chart != null))
        {
            BmsLibraryPackageInstallService.ClearPendingInstallDestination(entry);
        }
    }

    private void ClearDeferredEstimateReasonForEntriesUnsafe(IEnumerable<PackageChartEntry> entries)
    {
        var entryPaths = new HashSet<string>(
            (entries ?? []).Select(entry => entry?.Chart?.Path).Where(path => !string.IsNullOrWhiteSpace(path)),
            StringComparer.OrdinalIgnoreCase);
        if (entryPaths.Count == 0)
        {
            return;
        }

        IEnumerable<ChartPackage> pendingPackages = ChartPackagesPending ?? Enumerable.Empty<ChartPackage>();
        foreach (ChartPackage pendingPackage in pendingPackages.Where(package => package != null))
        {
            if ((pendingPackage.ChartEntries ?? []).Any(entry => !string.IsNullOrWhiteSpace(entry?.Chart?.Path) && entryPaths.Contains(entry.Chart.Path)))
            {
                pendingPackage.DeferredEstimateReason = PendingEstimateDeferredReason.None;
            }
        }
    }

    private static bool PackageTargetsContainChartEntry(IEnumerable<ChartPackage> packages, PackageChartEntry chartEntry)
    {
        if (chartEntry?.Chart == null)
        {
            return false;
        }
        return (packages ?? []).Any(package => PackageContainsChartTarget(package, chartEntry));
    }

    private static bool PackageContainsAnyChartTarget(ChartPackage package, IEnumerable<PackageChartEntry> targetEntries)
    {
        List<PackageChartEntry> targets = [.. (targetEntries ?? []).Where(entry => entry?.Chart != null)];
        if (targets.Count == 0)
        {
            return false;
        }
        return (package?.ChartEntries ?? []).Any(entry => targets.Any(target => IsSamePackageChartTarget(entry, target)));
    }

    private static bool PackageContainsChartTarget(ChartPackage package, PackageChartEntry targetEntry)
    {
        if (targetEntry?.Chart == null)
        {
            return false;
        }
        return (package?.ChartEntries ?? []).Any(entry => IsSamePackageChartTarget(entry, targetEntry));
    }

    private static bool IsSamePackageChartTarget(PackageChartEntry entry, PackageChartEntry targetEntry)
    {
        return entry?.IsSameChartTarget(targetEntry) == true;
    }

    /// <summary>
    /// 現在の正本からlookup snapshotと実体購読を採用し、採用済み状態の純通知を返します。
    /// 必要な採用を通知の失敗境界に含めず、通知の時点は呼出元が所有します。
    /// 読取り以外の更新では採用済みDBパスを引き継ぎます。
    /// </summary>
    /// <param name="reason">ログ出力用の更新理由。</param>
    /// <returns>採用済みsnapshotの純通知。通常の通知故障は確定状態と元の操作結果を変更しません。</returns>
    /// <param name="scoreDbPath">今回採用する読取りDBパス。未指定なら既存snapshotから引き継ぎます。</param>
    /// <param name="playHistorySnapshot">今回の取得組。表示値だけの更新では未指定として既存の同じ参照を引き継ぎます。</param>
    private Action RefreshScoreSnapshotFromCurrentScores(string reason, string scoreDbPath = null, ScorePlayHistorySnapshot playHistorySnapshot = null)
    {
        List<BMSScore> scoresSnapshot;
        Dictionary<string, BMSScore> beatorajaScoresSnapshot;
        ActiveScoreSource sourceSnapshot;
        ScoreTableLoadStatus loadStatusSnapshot;
        string loadFailureMessageSnapshot;
        long sourceGenerationSnapshot;
        using (rwlockBMSScores.GetReaderGuard())
        {
            scoresSnapshot = [];
            foreach (BMSScore score in BMSScores ?? [])
            {
                ScoreSnapshotWorkObserver?.Invoke("score_lookup_source_enumerated");
                if (score != null)
                {
                    scoresSnapshot.Add(score);
                    ScoreSnapshotWorkObserver?.Invoke("score_lookup_reference_copied");
                }
            }
            beatorajaScoresSnapshot = new(StringComparer.OrdinalIgnoreCase);
            foreach ((string key, BMSScore score) in beatorajaScoresBySha256 ?? [])
            {
                beatorajaScoresSnapshot.Add(key, score);
                ScoreSnapshotWorkObserver?.Invoke("score_lookup_source_enumerated");
                ScoreSnapshotWorkObserver?.Invoke("score_lookup_reference_copied");
            }
            sourceSnapshot = activeScoreSource;
            loadStatusSnapshot = scoreTableLoadStatus;
            loadFailureMessageSnapshot = scoreTableLoadFailureMessage ?? string.Empty;
            sourceGenerationSnapshot = scoreSourceGeneration;
        }
        var stopwatch = Stopwatch.StartNew();
        var scoresByHash = new Dictionary<string, BMSScore>(StringComparer.OrdinalIgnoreCase);
        foreach (BMSScore bmsScore in scoresSnapshot)
        {
            if (bmsScore != null && !string.IsNullOrWhiteSpace(bmsScore.hash))
            {
                scoresByHash[bmsScore.hash] = bmsScore;
                ScoreSnapshotWorkObserver?.Invoke("score_lookup_reference_copied");
            }
        }
        stopwatch.Stop();
        int version;
        ScoreSnapshot previous;
        bool readyChanged;
        lock (scoreSubscriptionGate)
            lock (lockScoreSnapshot)
            {
                previous = scoreSnapshot;
                version = ++scoreSnapshotVersion;
                var next = new ScoreSnapshot
                {
                    Version = version,
                    LoadedAtUtc = DateTime.UtcNow,
                    BuildElapsedMs = stopwatch.ElapsedMilliseconds,
                    Scores = scoresSnapshot,
                    ScoresByHash = scoresByHash,
                    ScoresBySha256 = beatorajaScoresSnapshot,
                    ActiveScoreSource = sourceSnapshot,
                    ScoreDbPath = scoreDbPath ?? previous?.ScoreDbPath ?? string.Empty,
                    LoadStatus = loadStatusSnapshot,
                    LoadFailureMessage = loadFailureMessageSnapshot,
                    PlayHistorySnapshot = playHistorySnapshot ?? previous?.PlayHistorySnapshot,
                    SourceGeneration = sourceGenerationSnapshot
                };
                // 公開前に購読を接続します。局所setterも同じgate順で版とqueue登録を確定します。
                ReplaceScoreSubscriptionsUnsafe(next);
                scoreSnapshot = next;
                normalLibraryRefreshPublisher.Register(new ScoreSnapshotChange(previous?.Version ?? 0, version,
                    [.. scoresByHash.Keys.Concat((IEnumerable<string>)previous?.ScoresByHash.Keys ?? []).Distinct(StringComparer.OrdinalIgnoreCase)],
                    [.. beatorajaScoresSnapshot.Keys.Concat((IEnumerable<string>)previous?.ScoresBySha256.Keys ?? []).Distinct(StringComparer.OrdinalIgnoreCase)]));
                bool wasReady = previous != null && previous.ActiveScoreSource != ActiveScoreSource.None
                    && previous.LoadStatus == ScoreTableLoadStatus.Loaded;
                readyChanged = wasReady != (next.ActiveScoreSource != ActiveScoreSource.None && next.LoadStatus == ScoreTableLoadStatus.Loaded);
            }
        LogInstallPerformance("score_snapshot_load completed reason=" + (reason ?? "unknown") + " version=" + version + " source=" + sourceSnapshot + " count=" + scoresSnapshot.Count + " beatorajaCount=" + beatorajaScoresSnapshot.Count + " buildMs=" + stopwatch.ElapsedMilliseconds);
        return () =>
        {
            if (readyChanged)
            {
                TryInvokePostLeaseNotification(() => RaisePropertyChanged(nameof(ScoreSnapshotReady)), "score_snapshot_ready_notification_failed");
            }
            TryInvokePostLeaseNotification(() => RaisePropertyChanged(nameof(ScoreSnapshotVersion)), "score_snapshot_version_notification_failed");
            TryInvokePostLeaseNotification(() => RaisePropertyChanged(nameof(NormalLibraryRefreshNotificationVersion)), "score_snapshot_change_notification_failed");
        };
    }

    /// <summary>
    /// score lookup 用 snapshot を返します。未構築時は必要に応じて on-demand で生成します。
    /// </summary>
    /// <param name="allowOnDemandBuild">未構築時に on-demand 生成を許可するかどうか。</param>
    /// <returns>score snapshot。未取得の場合は null。</returns>
    private ScoreSnapshot GetScoreSnapshotForLookup(bool allowOnDemandBuild)
    {
        ScoreSnapshot snapshot;
        lock (lockScoreSnapshot)
        {
            snapshot = scoreSnapshot;
        }
        if (snapshot != null || !allowOnDemandBuild)
        {
            return snapshot;
        }
        RefreshScoreSnapshotFromCurrentScores("on_demand")();
        lock (lockScoreSnapshot)
        {
            return scoreSnapshot;
        }
    }

    /// <summary>現在公開中のlookupからBMSのscoreを投影します。BMSONは既存どおりNoScoreです。</summary>
    internal ChartScoreSnapshot ResolveChartScoreSnapshot(ChartFileKind kind, string path, string md5, string sha256)
        => ResolveChartScoreSnapshot(kind, path, md5, sha256,
            kind == ChartFileKind.Bms ? GetScoreSnapshotForLookup(allowOnDemandBuild: false) : null);

    /// <summary>要求が最初の投影前に捕捉した同じlookupから値を投影し、後続lookupを取得し直しません。</summary>
    /// <param name="kind">譜面形式。scoreはBMSだけに適用します。</param>
    /// <param name="path">NoScoreを含む表示・操作用の譜面path。</param>
    /// <param name="md5">LR2の検索key。</param>
    /// <param name="sha256">beatorajaの検索key。</param>
    /// <param name="snapshot">同じ要求が共有する既存lookupと基準版。nullはNoScoreで、現在lookupへ救済しません。</param>
    internal ChartScoreSnapshot ResolveChartScoreSnapshot(ChartFileKind kind, string path, string md5, string sha256, ScoreSnapshot snapshot)
    {
        if (kind != ChartFileKind.Bms)
        {
            return ChartScoreSnapshot.NoScore(path);
        }

        if (snapshot == null)
        {
            return ChartScoreSnapshot.NoScore(path);
        }

        BMSScore score = null;
        if (snapshot.ActiveScoreSource == ActiveScoreSource.Beatoraja
            && !string.IsNullOrWhiteSpace(sha256) && snapshot.ScoresBySha256 != null)
        {
            ScoreSnapshotWorkObserver?.Invoke("score_projection_lookup");
            snapshot.ScoresBySha256.TryGetValue(sha256, out score);
        }
        else if (snapshot.ActiveScoreSource == ActiveScoreSource.Lr2
            && !string.IsNullOrWhiteSpace(md5) && snapshot.ScoresByHash != null)
        {
            ScoreSnapshotWorkObserver?.Invoke("score_projection_lookup");
            snapshot.ScoresByHash.TryGetValue(md5, out score);
        }
        ScoreSnapshotWorkObserver?.Invoke("score_projection_value_copied");
        return ChartScoreSnapshot.FromBmsScore(score, path);
    }

    private void ReportLibraryInitializationProgress(
        LibraryInitializationProgressStage stage,
        string scannerLabel = null,
        int totalCount = 0,
        int processedCount = 0,
        string currentPath = null,
        bool force = false)
    {
        bool schedulePublication;
        long publicationVersion;
        lock (lockLibraryInitializationProgress)
        {
            long token = libraryInitializationProgressContext.Value ?? libraryInitializationProgressOperationToken;
            if (token != libraryInitializationProgressOperationToken)
            {
                return;
            }
            pendingLibraryInitializationProgress.TryGetValue(stage, out LibraryInitializationProgressSnapshot previous);
            long now = Stopwatch.GetTimestamp();
            if (!force && processedCount > 1 && processedCount < totalCount
                && libraryInitializationProgressReportTimestamps.TryGetValue(stage, out long last)
                && (now - last) * 1000.0 / Stopwatch.Frequency < 150.0)
            {
                return;
            }
            libraryInitializationProgressReportTimestamps[stage] = now;
            string label = scannerLabel ?? string.Empty;
            string path = currentPath ?? string.Empty;
            int total = Math.Max(0, totalCount);
            int processed = Math.Max(0, processedCount);
            if (previous != null && previous.ScannerLabel == label
                && previous.TotalCount == total && previous.ProcessedCount == processed
                && previous.CurrentPath == path)
            {
                return;
            }
            publicationVersion = ++libraryInitializationProgressPendingVersion;
            pendingLibraryInitializationProgress[stage] = new(
                publicationVersion, stage, label, total, processed, path, token);
            schedulePublication = !libraryInitializationProgressPublicationScheduled;
            libraryInitializationProgressPublicationScheduled = true;
        }
        if (schedulePublication)
        {
            ScheduleLibraryInitializationProgressPublication(publicationVersion);
        }
    }

    private void ReportLr2FolderFileDiffProgress(int totalCount, int processedCount, string currentPath)
    {
        ReportLibraryInitializationProgress(
            LibraryInitializationProgressStage.Lr2FolderFileCheck,
            totalCount: totalCount,
            processedCount: processedCount,
            currentPath: currentPath);
    }

    private void ScheduleLibraryInitializationProgressPublication(long publicationVersion)
    {
        IUiScheduledOperation publication;
        try
        {
            publication = uiScheduler.Schedule(DrainLibraryInitializationProgressPublication);
        }
        catch (Exception ex)
        {
            ResetLibraryInitializationProgressPublicationSchedule();
            LogInstallPerformanceWarn("library_initialization_progress_publication_schedule_failed version="
                + publicationVersion + " exception=" + ex.GetType().Name);
            return;
        }
        if (!publication.IsAccepted)
        {
            ResetLibraryInitializationProgressPublicationSchedule();
            LogInstallPerformanceWarn("library_initialization_progress_publication_rejected reason=" + publication.RejectionReason);
            return;
        }
        _ = publication.Completion.ContinueWith(
            task =>
            {
                ResetLibraryInitializationProgressPublicationSchedule();
                LogInstallPerformanceWarn(task.IsCanceled || publication.IsAborted
                    ? "library_initialization_progress_publication_canceled"
                    : "library_initialization_progress_publication_failed exception="
                        + (task.Exception?.GetBaseException().GetType().Name ?? "unknown"));
            },
            CancellationToken.None,
            TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void ResetLibraryInitializationProgressPublicationSchedule()
    {
        lock (lockLibraryInitializationProgress)
        {
            libraryInitializationProgressPublicationScheduled = false;
        }
    }

    private void DrainLibraryInitializationProgressPublication()
    {
        long publicationVersion;
        lock (lockLibraryInitializationProgress)
        {
            publicationVersion = libraryInitializationProgressPendingVersion;
            if (publicationVersion == LibraryInitializationProgressVersion)
            {
                libraryInitializationProgressPublicationScheduled = false;
                return;
            }
            LibraryInitializationProgressSnapshot[] snapshots = [.. pendingLibraryInitializationProgress.Values.OrderBy(snapshot => snapshot.Stage)];
            Volatile.Write(ref publishedLibraryInitializationProgressSnapshots, Array.AsReadOnly(snapshots));
            LibraryInitializationProgressSnapshot snapshot = snapshots.MaxBy(value => value.Version)
                ?? new(publicationVersion, LibraryInitializationProgressStage.None, string.Empty, 0, 0, string.Empty,
                    libraryInitializationProgressOperationToken);
            Volatile.Write(ref publishedLibraryInitializationProgress, snapshot);
            _LibraryInitializationProgressStage = snapshot.Stage;
            _LibraryInitializationProgressScannerLabel = snapshot.ScannerLabel;
            _LibraryInitializationProgressTotalCount = snapshot.TotalCount;
            _LibraryInitializationProgressProcessedCount = snapshot.ProcessedCount;
            _LibraryInitializationProgressCurrentPath = snapshot.CurrentPath;
        }
        try
        {
            RaisePropertyChanged(nameof(LibraryInitializationProgressVersion));
        }
        catch (Exception ex)
        {
            // 表示購読者の失敗でDB反映と後続の最新値公開を妨げない。
            LogInstallPerformanceWarn("library_initialization_progress_publication_observer_failed exception=" + ex.GetType().Name);
        }
        long nextVersion;
        lock (lockLibraryInitializationProgress)
        {
            nextVersion = libraryInitializationProgressPendingVersion;
            if (nextVersion == publicationVersion)
            {
                libraryInitializationProgressPublicationScheduled = false;
                return;
            }
        }
        ScheduleLibraryInitializationProgressPublication(nextVersion);
    }

    private void CompleteLibraryDatabaseLoadProgress()
    {
        if (libraryInitializationProgressContext.Value is long token
            && token != Interlocked.Read(ref libraryInitializationProgressOperationToken))
        {
            return;
        }
        try
        {
            LibraryDatabaseLoadCompletedVersion++;
        }
        catch (Exception ex)
        {
            LogInstallPerformanceWarn("library_initialization_completion_observer_failed stage=DatabaseLoad exception=" + ex.GetType().Name);
        }
    }

    private void CompleteLibraryFileEnumerationProgress()
    {
        if (libraryInitializationProgressContext.Value is long token
            && token != Interlocked.Read(ref libraryInitializationProgressOperationToken))
        {
            return;
        }
        try
        {
            LibraryFileEnumerationCompletedVersion++;
        }
        catch (Exception ex)
        {
            LogInstallPerformanceWarn("library_initialization_completion_observer_failed stage=FileEnumeration exception=" + ex.GetType().Name);
        }
    }

    private void CompleteLibraryFileDiffProgress()
    {
        if (libraryInitializationProgressContext.Value is long token
            && token != Interlocked.Read(ref libraryInitializationProgressOperationToken))
        {
            return;
        }
        try
        {
            LibraryFileDiffCompletedVersion++;
        }
        catch (Exception ex)
        {
            LogInstallPerformanceWarn("library_initialization_completion_observer_failed stage=FileDiff exception=" + ex.GetType().Name);
        }
    }

    internal static bool ShouldIncludeLr2TextSurface(BmsLibraryOptionsSnapshot options)
    {
        return options?.OperationModeLR2DB == true;
    }

    internal static bool ShouldIncludeLr2DirectorySurface(BmsLibraryOptionsSnapshot options)
    {
        return options?.OperationModeLR2DB == true;
    }

    public void Initialize(List<Action> tasksContinuation, SemaphoreSlim semaphore = null, bool? reloadScoresOnly = null)
    {
        LibraryInitializeMode mode = reloadScoresOnly == true
            ? LibraryInitializeMode.ScoreOnly
            : (reloadScoresOnly == false ? LibraryInitializeMode.FullReinitialize : LibraryInitializeMode.Startup);
        Initialize(tasksContinuation, semaphore, mode);
    }

    public void InitializeStartup(List<Action> tasksContinuation, SemaphoreSlim semaphore = null)
    {
        Initialize(tasksContinuation, semaphore, LibraryInitializeMode.Startup);
    }

    /// <summary>起動の必須ファイル初期化を同じ受理済み権限で行います。独立した受理済み背景更新は先行操作の実終端後に実行します。</summary>
    /// <param name="originatingRequest">保存済みスコアの受付と実終端へ引き継ぐ親の表示識別。</param>
    /// <param name="leapYearRepairApproval">親受付前の限定読取・YesNo判断。借用経路では同じDBの要求を必須とします。</param>
    /// <param name="repairNotificationObserver">親受付解放後に提示する実修復結果の受渡し。借用中は画面を待たず、呼出元が終端後に通知します。</param>
    /// <param name="scoreNotificationObserver">借用時は必須。採用済み純通知を保存するだけの受渡し先で、実親L/P解放後に実行します。後段失敗時も受け渡します。</param>
    internal LibraryFileInitializationResult InitializeStartup(
        List<Action> tasksContinuation,
        SemaphoreSlim semaphore,
        in PerformanceInteraction performanceInteraction, LibraryFileMutationCapability capability = null, OperationProgressRequest originatingRequest = null,
        LeapYearFolderRepairApproval leapYearRepairApproval = null, Action<LeapYearFolderRepairNotification> repairNotificationObserver = null, Action<LibraryScanWarning> warningObserver = null, Action<ScoreAdoptionNotification> scoreNotificationObserver = null)
    {
        return InitializeCore(
            tasksContinuation,
            semaphore,
            LibraryInitializeMode.Startup,
            performanceInteraction, capability, originatingRequest, leapYearRepairApproval, repairNotificationObserver, warningObserver, scoreNotificationObserver);
    }

    /// <summary>受理済み共通権限の内部継続として再初期化のfiles段階を実行します。保留復元は外側が同じ権限で合成します。</summary>
    /// <param name="originatingRequest">保存済みスコアの受付と実終端へ引き継ぐ親の表示識別。</param>
    /// <param name="leapYearRepairApproval">親受付前の限定読取・YesNo判断。借用経路では同じDBの要求を必須とします。</param>
    /// <param name="repairNotificationObserver">親受付解放後に提示する実修復結果の受渡し。借用中は画面を待たず、呼出元が終端後に通知します。</param>
    /// <param name="scoreNotificationObserver">借用時は必須。採用済み純通知を保存するだけの受渡し先で、実親L/P解放後に実行します。後段失敗時も受け渡します。</param>
    internal LibraryFileInitializationResult ReinitializeUnderAdmission(LibraryFileMutationCapability capability, OperationProgressRequest originatingRequest = null,
        LeapYearFolderRepairApproval leapYearRepairApproval = null, Action<LeapYearFolderRepairNotification> repairNotificationObserver = null, Action<LibraryScanWarning> warningObserver = null, Action<ScoreAdoptionNotification> scoreNotificationObserver = null)
        => InitializeCore(null, null, LibraryInitializeMode.FullReinitialize, null, capability, originatingRequest, leapYearRepairApproval, repairNotificationObserver, warningObserver, scoreNotificationObserver);

    public void Reinitialize(List<Action> tasksContinuation = null, SemaphoreSlim semaphore = null)
    {
        Initialize(tasksContinuation, semaphore, LibraryInitializeMode.FullReinitialize);
    }

    /// <summary>受理済みの同owner生存権限を借用してスコアを採用し、純通知を親の局所結果へ渡して後片付けの終端後に戻ります。</summary>
    /// <param name="capability">呼出元が終端まで保持する共通受付の権限。nullは新規の非待機受付です。</param>
    /// <param name="scoreNotificationObserver">借用時は必須。採用済み純通知を保存するだけの受渡し先で、実親解放後に実行します。後段失敗時も受け渡します。</param>
    internal LibraryFileInitializationResult InitializeScoresOnlyUnderAdmission(LibraryFileMutationCapability capability, OperationProgressRequest originatingRequest = null, Action<ScoreAdoptionNotification> scoreNotificationObserver = null)
        => InitializeCore(null, null, LibraryInitializeMode.ScoreOnly, null, capability, originatingRequest, scoreNotificationObserver: scoreNotificationObserver);

    public void InitializeScoresOnly(List<Action> tasksContinuation, SemaphoreSlim semaphore = null)
    {
        Initialize(tasksContinuation, semaphore, LibraryInitializeMode.ScoreOnly);
    }

    /// <summary>
    /// BMS ライブラリの初期化を行います。song.db からの譜面データ読み込み、ファイルスキャン、
    /// スコア / メンテナンス情報の取得を統合的に実行します。閏年判断は受付前、終端通知は公開処理と受付の解放後です。
    /// 復元した保留は明示的な手動推定で扱います。
    /// </summary>
    /// <param name="tasksContinuation">初期化中に並行で実行する追加タスクのリスト。</param>
    /// <param name="semaphore">追加タスクの同期用セマフォ。</param>
    /// <param name="mode">初期化 mode。</param>
    public void Initialize(List<Action> tasksContinuation, SemaphoreSlim semaphore, LibraryInitializeMode mode)
    {
        InitializeCore(tasksContinuation, semaphore, mode, null);
    }

    /// <summary>公開初期化の閏年候補だけを受付前に読み、既存のNo既定YesNoで承認対象を捕捉します。</summary>
    internal LeapYearFolderRepairApproval PrepareLeapYearFolderRepair()
    {
        IReadOnlyList<LeapYearFolderRepairCandidate> candidates = initializationService.CaptureLeapYearFolderRepairCandidates(dbGateway, InitializationLr2TableNormalizationRoot, out IReadOnlyList<LeapYearFolderRepairCandidate> unreadable);
        List<LeapYearFolderRepairCandidate> approved = [];
        foreach (LeapYearFolderRepairCandidate candidate in candidates)
        {
            if (IsShutdownRequested) { break; }
            MessageBoxResult decision = dialogService.Confirm(candidate.ConfirmationMessage, Resources.MessageBoxTitle_Warning,
                MessageBoxButton.YesNo, MessageBoxImage.Exclamation, MessageBoxResult.No);
            if (IsShutdownRequested) { break; }
            if (decision == MessageBoxResult.Yes)
            {
                approved.Add(candidate);
            }
        }
        return new(dbGateway.SongDbPath, candidates.Count > 0, approved, unreadable);
    }

    /// <summary>再初期化の限定候補を読む、このライブラリが所有するDBの対象です。</summary>
    internal string InitializationSongDbPath => dbGateway.SongDbPath;

    /// <summary>次の全体初期化が <c>song</c>・<c>folder</c> 表の補正に使うルートです。受付前の閏年候補の読取りを、読込み側と同じ基準に揃えます。</summary>
    internal string InitializationLr2TableNormalizationRoot => BmsLibraryInitializationService.GetLr2TableNormalizationRoot(
        optionsSnapshotProvider() ?? throw new InvalidOperationException("BMS library options snapshot provider returned null."));

    /// <summary>
    /// 実終端の通知結果を、自有の公開初期化の受付解放後に待たずに投函します。元の対象・原因と既存警告を保ちます。
    /// 本番の借用経路は呼出し元が表示するため、この経路は自有の公開入口だけから到達します。
    /// </summary>
    private void PresentLeapYearFolderRepair(LeapYearFolderRepairNotification notification)
    {
        if (IsShutdownRequested) { throw new OperationCanceledException(); }
        List<OperationDialogMessage> notices = [];
        foreach ((string path, Exception exception) in notification.Failures)
        {
            notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Error_FailedToChangeDate + Environment.NewLine + "{1}",
                Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [DisplayedExceptionMessage.Format(exception), path], causeArgument: 0));
        }
        if (notification.ShowWarning)
        {
            notices.Add(new(Resources.Warn_LR2LeapYearBugDetected, Resources.MessageBoxTitle_Warning,
                MessageBoxButton.OK, MessageBoxImage.Exclamation, MessageBoxResult.OK));
        }
        PostOperationNotices(notices);
    }

    private LibraryFileInitializationResult InitializeCore(
        List<Action> tasksContinuation,
        SemaphoreSlim semaphore,
        LibraryInitializeMode mode,
        PerformanceInteraction? parentPerformanceInteraction, LibraryFileMutationCapability capability = null, OperationProgressRequest originatingRequest = null,
        LeapYearFolderRepairApproval leapYearRepairApproval = null, Action<LeapYearFolderRepairNotification> repairNotificationObserver = null, Action<LibraryScanWarning> warningObserver = null, Action<ScoreAdoptionNotification> scoreNotificationObserver = null)
    {
        if (capability != null) { ArgumentNullException.ThrowIfNull(scoreNotificationObserver); }
        using var progressScope = new LibraryInitializationProgressScope(
            libraryInitializationProgressContext, Interlocked.Read(ref libraryInitializationProgressOperationToken));
        PerformanceInteraction performanceInteraction =
            parentPerformanceInteraction?.ForRoute("startup_library")
            ?? PerformanceInteraction.Start("startup_library", (long)mode);
        if (Net10PerformanceLog.IsEnabled)
        {
            if (!parentPerformanceInteraction.HasValue)
            {
                Net10PerformanceLog.Write(
                    performanceInteraction,
                    "input_accepted",
                    "mode=" + mode);
            }
            Net10PerformanceLog.Write(
                performanceInteraction,
                "owner_started",
                "mode=" + mode);
        }
        BmsLibraryOptionsSnapshot options = CurrentOptionsSnapshot;
        string deferredMaintenanceReason = mode == LibraryInitializeMode.FullReinitialize ? "full_reinitialize" : "initialize";
        bool isScoreOnly = mode == LibraryInitializeMode.ScoreOnly;
        bool isStartup = mode == LibraryInitializeMode.Startup;
        if (mode == LibraryInitializeMode.FullReinitialize
            && capability == null && TryBlockLr2SongDbSyncMutation(nameof(Reinitialize)))
        {
            return new();
        }
        SongTableLoadResult initialSongTableLoadResult = null;
        LibraryFileInitializationResult synchronizationInput = new(options: options);

        if (!isScoreOnly)
        {
            if (capability == null)
            {
                if (IsShutdownRequested || OperationAdmission.IsAdmissionClosed || lr2SynchronizationOwner.PlaylistOperationAdmission.IsAdmissionClosed) { return new(); }
                if (!OperationAdmission.CanEnter || !lr2SynchronizationOwner.PlaylistOperationAdmission.CanEnter)
                {
                    PostLibraryOperationBusyNotice();
                    return new();
                }
                directoryPreflightService.EnsureAvailable(CaptureDirectoryPreflightRequest(options));
                leapYearRepairApproval ??= PrepareLeapYearFolderRepair();
                if (IsShutdownRequested) { return new(); }
            }
            ArgumentNullException.ThrowIfNull(leapYearRepairApproval);
            if (capability != null) { ArgumentNullException.ThrowIfNull(repairNotificationObserver); }
            if (!string.Equals(leapYearRepairApproval.SongDbPath, dbGateway.SongDbPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Leap-year repair approval belongs to a different song database.");
            }
        }

        LibraryFileMutationLease mutationReservation = TryBeginLr2SongDbSyncBlockedMutation(
            nameof(Initialize), capability: capability);
        if (mutationReservation == null)
        {
            return new();
        }
        LibraryFileMutationLease publicPlaylistReservation = null;
        LibraryFileMutationCapability publicPlaylistCapability = null;
        if (capability == null && !isScoreOnly)
        {
            if (!lr2SynchronizationOwner.PlaylistOperationAdmission.TryEnter(out IDisposable playlistAdmission))
            {
                mutationReservation.Dispose();
                PostLibraryOperationBusyNotice();
                return new();
            }
            publicPlaylistReservation = (LibraryFileMutationLease)playlistAdmission;
            publicPlaylistCapability = publicPlaylistReservation.CreateMutationCapability();
        }
        LibraryFileMutationCapability mutationCapability;
        LibraryFileMutationCapability primaryCapability = null;
        try
        {
            primaryCapability = mutationReservation.CreateMutationCapability();
            mutationCapability = publicPlaylistCapability == null ? primaryCapability : primaryCapability.WithPlaylistCapability(publicPlaylistCapability);
            mutationCapability.Validate(OperationAdmission);
        }
        catch
        {
            mutationReservation.Dispose();
            primaryCapability?.Dispose();
            publicPlaylistCapability?.Dispose();
            publicPlaylistReservation?.Dispose();
            throw;
        }
        ResetEverythingFallbackWarningQueue();
        bool songTblLoad = !isScoreOnly;
        bool startupFileScanRequired = isStartup && !string.IsNullOrWhiteSpace(startupRequiredFileScanReason);
        bool songTblFileCheck = mode == LibraryInitializeMode.FullReinitialize || (isStartup && (options.ScanBmsFilesOnStartup || startupFileScanRequired));
        if (!isScoreOnly)
        {
            ResetCatalogPathConvergence(
                isStartup && !songTblFileCheck && !options.ScanBmsFilesOnStartup
                    ? CatalogPathConvergenceBlockReason.StartupFileScanDisabled
                    : CatalogPathConvergenceBlockReason.Other);
        }
        bool flag = !isScoreOnly;
        bool fileScanLifecycleStarted = false;
        long fileScanGeneration = 0L;
        LibraryDirectoryPreflightRequest directoryPreflightRequest = null;
        if (startupFileScanRequired)
        {
            LogInstallPerformance("startup_file_scan_required reason=" + startupRequiredFileScanReason + " scanSetting=" + options.ScanBmsFilesOnStartup.ToString().ToLowerInvariant());
        }
        DateTime now;
        InitializationExecutionResult initializeResult;
        List<Action> initializationPostLeaseEffects = [];
        Action pendingPublication = null;
        ScoreAdoptionNotification scoreNotification = null;
        LeapYearFolderRepairResult leapYearRepairResult = new();
        LeapYearFolderRepairNotification repairNotification = null;
        bool initializationFailed = false;
        try
        {
            if (!isScoreOnly)
            {
                directoryPreflightRequest = CaptureDirectoryPreflightRequest(options);
                directoryPreflightService.EnsureAvailable(
                    directoryPreflightRequest);
                leapYearRepairResult = initializationService.RepairLeapYearFolderTimestamps(dbGateway, leapYearRepairApproval.ApprovedCandidates,
                    fileMutationService, targetOnlyFileMutationOptions, GetDisplayedExceptionMessage);
            }
            if (songTblFileCheck)
            {
                List<string> fileCheckPrefetchDirectories =
                    [.. directoryPreflightRequest.ScanRootDirectories];
                fileScanGeneration = libraryFileScanPipelineOwner.BeginFileScanRequest(
                    options,
                    fileCheckPrefetchDirectories,
                    isStartup ? "initialize" : "full_reinitialize",
                    scannerLabel => ReportLibraryInitializationProgress(
                        LibraryInitializationProgressStage.FileEnumeration,
                        scannerLabel,
                        force: true),
                    directoryPreflightRequest, warningObserver);
                fileScanLifecycleStarted = true;
            }
            // 外部DBの取得を局所結果へ集めてから、既存の確定区間で一組を採用します。
            ScoreTableLoadResult scoreAttempt = isStartup || isScoreOnly
                ? initializationService.LoadScoreTable(dbGateway, options) : null;
            {
                NLogWrapper.DebuggerLogger?.Trace("hazimari: " + GC.GetTotalMemory(forceFullCollection: false));
                LogInstallPerformance("init_library_enter mode=" + mode + " songTblLoad=" + songTblLoad.ToString().ToLowerInvariant() + " songTblFileCheck=" + songTblFileCheck.ToString().ToLowerInvariant() + " installTblCheck=" + flag.ToString().ToLowerInvariant() + " rwlockInitAll currentRead=" + rwlockBMSFilesInitializedAll.CurrentReadCount + " lockingRead=" + rwlockBMSFilesInitializedAll.LockingReadCount + " lockingWrite=" + rwlockBMSFilesInitializedAll.LockingWriteCount + " waitingWrite=" + rwlockBMSFilesInitializedAll.WaitingWriteCount);
                if (isStartup)
                {
                    TryImportChartInfoMetadataBundleAtStartup();
                }
                if (!isScoreOnly) { packageLifecycleOwner.StartupReadiness.Reset(); }
                using (rwlockBMSFilesInitializedAll.GetWriterGuard())
                {
                    LogInstallPerformance("init_library_lock_acquired rwlockInitAll currentRead=" + rwlockBMSFilesInitializedAll.CurrentReadCount + " lockingRead=" + rwlockBMSFilesInitializedAll.LockingReadCount + " lockingWrite=" + rwlockBMSFilesInitializedAll.LockingWriteCount + " waitingWrite=" + rwlockBMSFilesInitializedAll.WaitingWriteCount);
                    now = DateTime.UtcNow;
                    initializeResult = initializationService.RunInitialization(
                        tasksContinuation,
                        semaphore,
                        delegate
                        {
                            using (rwlockBMSFilesInitializedMin.GetWriterGuard())
                            {
                                if (songTblLoad) { LoadSavedCatalog(options, leapYearRepairApproval, result => initialSongTableLoadResult = result, initializationPostLeaseEffects.Add, now); }
                                if (scoreAttempt != null) { scoreNotification = AdoptSavedScores(options, scoreAttempt); }
                                if (songTblLoad)
                                {
                                    packageLifecycleOwner.StartupReadiness.MarkCatalogLoaded();
                                }
                            }
                        },
                        delegate
                        {
                            Lr2FolderFileDiffPreparationResult scanPreparation = ApplyInitializationFilesAndScores(
                                songTblFileCheck, fileScanGeneration, isStartup ? "initialize" : "full_reinitialize",
                                mutationCapability, originatingRequest, initializationPostLeaseEffects.Add,
                                initialSongTableLoadResult?.FolderTableSnapshot, now, captureLr2SongDbSyncInput: isStartup);
                            synchronizationInput = scanPreparation?.SynchronizationInput ?? new(options: options);
                            if (scanPreparation?.Request != null)
                            {
                                libraryFileScanPipelineOwner.ApplyPreparedLr2FolderFileDiffForFileMutation(
                                    options,
                                    isStartup ? "initialize" : "full_reinitialize",
                                    scanPreparation,
                                    mutationCapability,
                                    ReportLr2FolderFileDiffProgress);
                                CompleteLibraryFileDiffProgress();
                            }
                            if (!isScoreOnly)
                            {
                                packageLifecycleOwner.StartupReadiness.MarkDestinationResourceIndexReady();
                            }
                        });
                    TimeSpan timeSpan = DateTime.UtcNow - now;
                    NLogWrapper.DebuggerLogger?.Trace(timeSpan.ToString());

                }
            }
            // 同期公開入口は自有L/Pの中で同じ復元stageを合成します。
            // 借用入口はfiles段階だけ返し、外側がheaders成功後に同じstageを呼びます。
            if (flag && capability == null)
            { pendingPublication = RestorePendingPackagesCore(mutationCapability, options); }

        }
        catch
        {
            initializationFailed = true;
            if (fileScanLifecycleStarted)
            {
                libraryFileScanPipelineOwner.AbortActiveFileScan(fileScanGeneration);
            }
            ResetEverythingFallbackWarningQueue();
            throw;
        }
        finally
        {
            mutationCapability.Dispose();
            primaryCapability.Dispose();
            publicPlaylistCapability?.Dispose();
            publicPlaylistReservation?.Dispose();
            mutationReservation?.Dispose();
            if (capability != null) { scoreNotificationObserver(scoreNotification); }
            else { PublishScoreAdoptionAfterRelease(scoreNotification); }
            if (!isScoreOnly)
            {
                repairNotification = LeapYearFolderRepairNotification.Capture(leapYearRepairApproval, leapYearRepairResult,
                    initialSongTableLoadResult?.LeapYearDetected == true);
                if (repairNotificationObserver != null) { repairNotificationObserver(repairNotification); }
                else if (initializationFailed)
                {
                    TryInvokePostLeaseNotification(() => PresentLeapYearFolderRepair(repairNotification), "initialization_failure_notification_failed");
                }
            }
        }
        // 必須通知は自有L/P解放後に実行し、失敗を任意通知のbest-effortへ落としません。
        if (pendingPublication != null)
        {
            uiScheduler.Invoke(pendingPublication);
            CompletePendingRestorationReadiness(now);
        }
        // 公開入口は既存の公開効果を排出してから通知し、後続の独立背景処理をまだ開始しない。
        try { FlushPostLeaseEffects(initializationPostLeaseEffects, diagnosticEffects: null); }
        finally
        {
            if (repairNotificationObserver == null && repairNotification != null) { PresentLeapYearFolderRepair(repairNotification); }
        }
        long installableElapsedMs = (long)(DateTime.UtcNow - now).TotalMilliseconds;
        TimeSpan timeSpan2 = DateTime.UtcNow - now;
        NLogWrapper.DebuggerLogger?.Trace(timeSpan2.ToString());
        synchronizationInput = synchronizationInput with { FollowUp = new(deferredMaintenanceReason, !isScoreOnly, installableElapsedMs) };
        if (capability == null)
        {
            if (synchronizationInput.CatalogFullyApplied) { MarkCatalogPathConvergenceCompleted(); }
            ScheduleInitializationFollowUp(synchronizationInput.FollowUp);
        }
        LogInstallPerformance("init_library saved_data_ms=" + initializeResult.SavedDataMs
            + " files_projection_ms=" + initializeResult.FilesAndProjectionMs + " wait_continuation_ms=" + initializeResult.WaitContinuationMs
            + " total_ms=" + initializeResult.TotalMs);
        if (Net10PerformanceLog.IsEnabled)
        {
            int catalogRowCount;
            int bmsonRowCount;
            using (rwlockBMSFiles.GetReaderGuard())
            {
                catalogRowCount = BmsCharts?.Count ?? 0;
                bmsonRowCount = BmsonCharts?.Count ?? 0;
            }
            Net10PerformanceLog.Write(
                performanceInteraction,
                "data_ready",
                "mode=" + mode
                + " catalogRows=" + catalogRowCount
                + " bmsonRows=" + bmsonRowCount
                + " totalMs=" + initializeResult.TotalMs);
        }
        return synchronizationInput;
    }

    /// <summary>同L/Pで保留全復元だけをworker上でfresh実行し、model保護を解放した後の必須UI通知を非同期に待ちます。files・headersは再実行しません。</summary>
    /// <param name="capability">呼出元が保持する同libraryの生存L/P権限です。</param>
    /// <param name="options">同じ初期化要求で捕捉した設定です。</param>
    /// <exception cref="PendingPackageRestoreException">DB確定前の復元失敗です。確定後のswap・公開・準備完了の失敗はこの型へ包みません。</exception>
    /// <remarks>
    /// 本体の <c>Task.Run</c> と通知の待機はこのメソッドが一回だけ行います。呼出し側（必須初期化の段階）はこのTaskを直接awaitし、
    /// 外側で <c>Task.Run</c> を重ねたり、同期的に待ったり、任意通知と同じ失敗の扱いへ置き換えたりしません。
    /// 同期的な公開の初期化は同じ本体を自分のL・P内で合成し、通知は自分のL・Pの解放後に実行してから準備完了へ進みます。
    /// </remarks>
    internal async Task RestorePendingPackagesUnderAdmissionAsync(LibraryFileMutationCapability capability, BmsLibraryOptionsSnapshot options)
    {
        DateTime started = DateTime.UtcNow;
        Action publication = await Task.Run(() => RestorePendingPackagesCore(capability, options)).ConfigureAwait(false);
        await uiScheduler.InvokeAsync(publication).ConfigureAwait(false);
        CompletePendingRestorationReadiness(started);
    }

    /// <summary>明示承認されたinstall全登録の初期化をworker上で実行し、成功後の必須UI通知を非同期に待ちます。再実行は外側の新たな明示選択でだけ行います。</summary>
    /// <param name="capability">呼出元が保持する同libraryの生存L/P権限です。</param>
    /// <exception cref="PendingPackageRestoreException">全行削除が確定せず旧登録・一覧を保持した失敗です。確定後の公開失敗は通常の失敗として返します。</exception>
    /// <remarks>
    /// 本体の <c>Task.Run</c> と通知の待機はこのメソッドが一回だけ行います。呼出し側はこのTaskを直接awaitし、
    /// 外側で <c>Task.Run</c> を重ねたり、同期的に待ったり、任意通知と同じ失敗の扱いへ置き換えたりしません。
    /// </remarks>
    internal async Task ResetPendingPackagesUnderAdmissionAsync(LibraryFileMutationCapability capability)
    {
        DateTime started = DateTime.UtcNow;
        Action publication = await Task.Run(() => ResetPendingPackagesCore(capability)).ConfigureAwait(false);
        await uiScheduler.InvokeAsync(publication).ConfigureAwait(false);
        CompletePendingRestorationReadiness(started);
    }

    /// <summary>同期公開入口とasync入口が共用する全復元coreです。DB・model保護を解放し、実行していない純通知だけを返します。</summary>
    private Action RestorePendingPackagesCore(LibraryFileMutationCapability capability, BmsLibraryOptionsSnapshot options)
    {
        ValidatePendingRestorationAdmission(capability);
        ArgumentNullException.ThrowIfNull(options);
        IReadOnlyList<string> roots = lr2SearchRootSnapshotOwner.CaptureForUpdate(options).RequestedRoots;
        using (rwlockPendingInstallCharts.GetWriterGuard())
        using (rwlockBMSFiles.GetReaderGuard())
        {
            packageLifecycleOwner.ReloadInstallTableWithoutPublishing(initializationService, dbGateway, roots, ContainsInstalledChartUnsafe, out Action publication);
            return publication;
        }
    }

    /// <summary>明示Resetの同期coreです。install以外のDB行・入力・導入済曲を変更せず、純通知だけを返します。</summary>
    private Action ResetPendingPackagesCore(LibraryFileMutationCapability capability)
    {
        ValidatePendingRestorationAdmission(capability);
        using (rwlockPendingInstallCharts.GetWriterGuard())
        { return packageLifecycleOwner.ResetPendingPackagesWithoutPublishing(dbGateway); }
    }

    /// <summary>復元専用失敗へ包む前に、既存の権限と終了取消を判定します。</summary>
    private void ValidatePendingRestorationAdmission(LibraryFileMutationCapability capability)
    {
        ArgumentNullException.ThrowIfNull(capability);
        capability.Validate(OperationAdmission);
        ArgumentNullException.ThrowIfNull(capability.PlaylistCapability);
        capability.PlaylistCapability.Validate(lr2SynchronizationOwner.PlaylistOperationAdmission);
        if (IsShutdownRequested) { throw new OperationCanceledException(); }
    }

    /// <summary>復元・一覧初期化の成功だけを同じ保留準備完了へ合流させます。既存集合通知はmodel保護の解放後に完了しています。</summary>
    private void CompletePendingRestorationReadiness(DateTime started)
    {
        packageLifecycleOwner.StartupReadiness.MarkPendingPackagesRestored();
        DirectoryResourceLookupCache installableLookupCacheSnapshot = null;
        int catalogRowCount = 0;
        int bmsonRowCount = 0;
        int resourceIndexDirectoryCount = 0;
        int pendingPackageCount = 0;
        using (rwlockBMSFiles.GetReaderGuard())
        {
            installableLookupCacheSnapshot = libraryResourceIndexOwner.CaptureSnapshot().DirectoryLookupCache;
            catalogRowCount = BmsCharts?.Count ?? 0;
            bmsonRowCount = BmsonCharts?.Count ?? 0;
            resourceIndexDirectoryCount = installableLookupCacheSnapshot?.Count ?? 0;
        }
        using (rwlockPendingInstallCharts.GetReaderGuard())
        {
            pendingPackageCount = ChartPackagesPending.Count;
        }
        long installableElapsedMs = (long)(DateTime.UtcNow - started).TotalMilliseconds;
        if (packageLifecycleOwner.StartupReadiness.TryMarkInstallEstimationReady())
        {
            LogInstallPerformance("startup_install_estimation_ready elapsedMs=" + installableElapsedMs
                + " catalogRows=" + catalogRowCount
                + " bmsonRows=" + bmsonRowCount
                + " resourceIndexReady=" + packageLifecycleOwner.StartupReadiness.DestinationResourceIndexReady.ToString().ToLowerInvariant()
                + " resourceIndexDirectories=" + resourceIndexDirectoryCount
                + " pendingPackages=" + pendingPackageCount
                + " lazy_hash_cache_entries=" + (installableLookupCacheSnapshot?.LazyHashCacheEntryCount ?? 0)
                + " lazy_hash_build_ms=" + (installableLookupCacheSnapshot?.LazyHashBuildMs ?? 0L)
                + " lazy_hash_lookup_count=" + (installableLookupCacheSnapshot?.LazyHashLookupCount ?? 0L));
        }
        if (packageLifecycleOwner.StartupReadiness.TryMarkInstallReady())
        {
            LogInstallPerformance("startup_install_ready elapsedMs=" + installableElapsedMs
                + " pendingPackages=" + pendingPackageCount);
        }
    }

    /// <summary>必須UIの成功後に捕捉済み後続を明示登録します。公開モデル入口も同じ手順を使います。</summary>
    internal void ScheduleInitializationFollowUp(LibraryInitializationFollowUp followUp, RequiredChartInfoHydrationResult chartInfo = null)
    {
        if (followUp == null || IsShutdownRequested) { return; }
        string chartDependency = null;
        if (followUp.IncludeMaintenance)
        {
            if (chartInfo != null) { catalogChartInfoOwner.ScheduleRequiredHydrationBackfill(followUp.Reason, chartInfo); chartDependency = "chart_info_backfill"; }
            else { QueueDeferredChartInfoHydration(followUp.Reason, true); chartDependency = "chart_info_hydration"; }
            QueueDeferredMaintenanceHydration(followUp.Reason);
            QueueDeferredInstallableMaintenance(followUp.Reason, followUp.CriticalElapsedMs, chartDependency + ",maintenance_hydration");
        }
        StartupRankingRefreshWorkPlan plan = StartupRankingRefreshPolicy.CreateWorkPlan(CurrentOptionsSnapshot);
        if (StartupRankingRefreshPolicy.ShouldQueue(true, activeScoreSource, lr2ScoreDBPath != null, plan))
        {
            QueueDeferredRankingRefresh(followUp.Reason);
        }
        QueuePostInitializeGarbageCollection(followUp.Reason);
    }

    private long postInitializeGcGeneration;

    private void QueuePostInitializeGarbageCollection(string reason)
    {
        if (TrySkipForShutdown("post_initialize_gc", reason))
        {
            return;
        }
        long generation = Interlocked.Increment(ref postInitializeGcGeneration);
        var performanceInteraction =
            PerformanceInteraction.Existing("post_initialize_gc", generation, generation);
        if (Net10PerformanceLog.IsEnabled)
        {
            Net10PerformanceLog.Write(
                performanceInteraction,
                "owner_queued",
                "reason=" + (reason ?? "unknown")
                + " owner=required_scheduler_idle"
                + FormatStartupBackgroundWorkSnapshot());
        }

        Task Work()
        {
            string terminalStage = null;
            string terminalFields = null;
            try
            {
                if (IsShutdownRequested)
                {
                    LogInstallPerformance("post_initialize_gc skipped reason=shutdown_requested requestReason=" + (reason ?? "unknown"));
                    terminalStage = "terminal_skipped";
                    terminalFields = "reason=shutdown_requested";
                    return Task.CompletedTask;
                }
                long managedBytesBefore = GC.GetTotalMemory(forceFullCollection: false);
                int gen0Before = GC.CollectionCount(0);
                int gen1Before = GC.CollectionCount(1);
                int gen2Before = GC.CollectionCount(2);
                if (Net10PerformanceLog.IsEnabled)
                {
                    Net10PerformanceLog.Write(
                        performanceInteraction,
                        "owner_started",
                        "owner=required_scheduler_idle"
                        + FormatStartupBackgroundWorkSnapshot()
                        + " managedBytesBefore=" + managedBytesBefore
                        + " gen0Before=" + gen0Before
                        + " gen1Before=" + gen1Before
                        + " gen2Before=" + gen2Before);
                }
                var stopwatch = Stopwatch.StartNew();
                GC.Collect();
                stopwatch.Stop();
                long managedBytesAfter = GC.GetTotalMemory(forceFullCollection: false);
                NLogWrapper.DebuggerLogger?.Trace("owari: " + managedBytesAfter);
                LogInstallPerformance("post_initialize_gc done"
                    + " reason=" + (reason ?? "unknown")
                    + " elapsedMs=" + stopwatch.ElapsedMilliseconds
                    + " managedBytes=" + managedBytesAfter);
                terminalStage = "terminal_applied";
                terminalFields = "elapsedMs=" + stopwatch.ElapsedMilliseconds
                    + " managedBytesBefore=" + managedBytesBefore
                    + " managedBytesAfter=" + managedBytesAfter
                    + " reclaimedManagedBytes=" + Math.Max(0L, managedBytesBefore - managedBytesAfter)
                    + " gen0Delta=" + (GC.CollectionCount(0) - gen0Before)
                    + " gen1Delta=" + (GC.CollectionCount(1) - gen1Before)
                    + " gen2Delta=" + (GC.CollectionCount(2) - gen2Before);
            }
            catch (Exception ex)
            {
                LogInstallPerformanceWarn("post_initialize_gc failed"
                    + " reason=" + (reason ?? "unknown")
                    + " message=" + GetDisplayedExceptionMessage(ex).Replace(Environment.NewLine, " | "));
                terminalStage = "terminal_failed";
                terminalFields = "exception=" + ex.GetType().Name;
            }
            finally
            {
                if (Net10PerformanceLog.IsEnabled && terminalStage != null)
                {
                    Net10PerformanceLog.Write(
                        performanceInteraction,
                        terminalStage,
                        terminalFields
                        + FormatStartupBackgroundWorkSnapshot());
                }
            }
            return Task.CompletedTask;
        }

        if (StartupBackgroundTaskScheduler != null)
        {
            if (!StartupBackgroundTaskScheduler("post_initialize_gc", reason ?? "queue", null, Work))
            {
                LogInstallPerformance("post_initialize_gc skipped reason=scheduler_rejected requestReason=" + (reason ?? "unknown"));
            }
            return;
        }
        LogInstallPerformance("post_initialize_gc skipped reason=no_scheduler requestReason=" + (reason ?? "unknown"));
    }

    private string FormatStartupBackgroundWorkSnapshot()
    {
        Func<StartupBackgroundWorkSnapshot> provider = StartupBackgroundWorkSnapshotProvider;
        if (provider == null)
        {
            return " startupBacklogState=unavailable";
        }
        StartupBackgroundWorkSnapshot snapshot = provider();
        return " startupQueued=" + snapshot.QueuedCount
            + " startupRunning=" + snapshot.RunningCount
            + " startupBacklog=" + snapshot.BacklogCount;
    }

    private void TryImportChartInfoMetadataBundleAtStartup()
    {
        catalogChartInfoOwner.TryImportMetadataBundle(applicationPathSnapshot.ProfileDirectory, dbGateway);
    }

    /// <summary>保存目録を一度読込み、親操作の公開効果へ接続します。通信や補完は開始しません。</summary>
    private void LoadSavedCatalog(BmsLibraryOptionsSnapshot options, LeapYearFolderRepairApproval leapYearRepairApproval,
        Action<SongTableLoadResult> songTableLoadResultObserver, Action<Action> postLeaseEffectObserver, DateTime generatedAtUtc)
    {
        ReportLibraryInitializationProgress(LibraryInitializationProgressStage.DatabaseLoad, force: true);
        SongTableLoadResult songTableLoadResult = initializationService.LoadSongTable(
            dbGateway,
            options,
            fileMutationService,
            targetOnlyFileMutationOptions,
            GetDisplayedExceptionMessage,
            LogInstallPerformance,
            message => NLogWrapper.DebuggerLogger?.Trace(message), leapYearRepairApproval, generatedAtUtc);
        songTableLoadResultObserver?.Invoke(songTableLoadResult);
        var stopwatchBmsFilesAssign = Stopwatch.StartNew();
        ApplyCatalogStorageRows(
            songTableLoadResult.LoadedFiles,
            songTableLoadResult.LoadedBmsonSongs,
            replaceBmsRows: true,
            replaceBmsonRows: true,
            notifyBmsRows: true,
            notifyBmsonRows: true,
            postLeaseNotificationObserver: postLeaseEffectObserver);
        stopwatchBmsFilesAssign.Stop();
        songTableLoadResult.BmsFilesAssignMs = stopwatchBmsFilesAssign.ElapsedMilliseconds;
        LogInstallPerformance("song_tbl_load_breakdown song_table_load_ms=" + songTableLoadResult.SongTableLoadMs + " song_normalize_loop_ms=" + songTableLoadResult.SongNormalizeLoopMs + " folder_table_load_ms=" + songTableLoadResult.FolderTableLoadMs + " folder_normalize_loop_ms=" + songTableLoadResult.FolderNormalizeLoopMs + " fix_apply_ms=" + songTableLoadResult.FixApplyMs + " storage_rows_assign_ms=" + songTableLoadResult.BmsFilesAssignMs + " commit_ms=" + songTableLoadResult.CommitMs);
        if (Net10PerformanceLog.IsEnabled)
        {
            var songTableInteraction =
                PerformanceInteraction.Start("song_table", libraryInitializationProgressContext.Value ?? Interlocked.Read(ref libraryInitializationProgressOperationToken));
            Net10PerformanceLog.Write(
                songTableInteraction,
                "snapshot_query_projection",
                "songs=" + songTableLoadResult.LoadedFiles.Count
                + " bmson=" + songTableLoadResult.LoadedBmsonSongs.Count
                + " queryMs=" + songTableLoadResult.SongTableLoadMs
                + " normalizeMs=" + songTableLoadResult.SongNormalizeLoopMs
                + " publishMs=" + songTableLoadResult.BmsFilesAssignMs);
        }
        CompleteLibraryDatabaseLoadProgress();
    }

    /// <summary>
    /// 同じ取得操作で用意した通常成績とraw全履歴・player時系列を一組として採用し、取得世代を進めます。
    /// 通常成績と履歴の失敗は独立に公開し、一方が失敗しても他方の取得結果を破棄しません。
    /// 旧結果へ戻さず、IRは後続の明示要求とします。この確定区間では外部DBを読みません。
    /// </summary>
    /// <param name="options">今回の取得と共通の確定設定。</param>
    /// <param name="attempt">外部DBの接続を解放済みの通常成績・全履歴の局所取得結果。</param>
    /// <returns>実親解放後に実行するスコアの純通知と、今回の取得が失敗した場合の案内の事実。案内はここでは表示しません。</returns>
    private ScoreAdoptionNotification AdoptSavedScores(BmsLibraryOptionsSnapshot options, ScoreTableLoadResult attempt)
    {
        using (rwlockBMSScores.GetWriterGuard())
        {
            LogInstallPerformance("score_tbl_load readOnly=" + attempt.ReadOnly.ToString().ToLowerInvariant()
                + " dbLockWaitMs=" + attempt.DbLockWaitMs
                + " source=" + attempt.ActiveScoreSource
                + " status=" + attempt.Status
                + " rows=" + attempt.Scores.Count
                + " beatorajaRows=" + attempt.BeatorajaScoresBySha256.Count
                + " lr2Id=" + attempt.LR2Id
                + " failure=" + (attempt.FailureMessage ?? string.Empty)
                + " lr2PlayHistorySchemaStatus=" + (attempt.Lr2PlayHistorySchemaCheckResult?.Status.ToString() ?? "Unknown"));
            lr2PlayHistorySchemaCheckResult = attempt.Lr2PlayHistorySchemaCheckResult;
            activeScoreSource = attempt.ActiveScoreSource;
            scoreTableLoadStatus = attempt.Status;
            scoreTableLoadFailureMessage = attempt.FailureMessage ?? string.Empty;
            if (attempt.ActiveScoreSource == ActiveScoreSource.Beatoraja)
            {
                LR2ID = 0;
                BMSScores = [];
                beatorajaScoresBySha256 = new Dictionary<string, BMSScore>(attempt.BeatorajaScoresBySha256, StringComparer.OrdinalIgnoreCase);
            }
            else if (attempt.ActiveScoreSource == ActiveScoreSource.Lr2)
            {
                LR2ID = attempt.Scores.Count > 0 ? attempt.LR2Id : 0;
                beatorajaScoresBySha256 = new Dictionary<string, BMSScore>(StringComparer.OrdinalIgnoreCase);
                BMSScores = attempt.Scores;
            }
            else
            {
                LR2ID = 0;
                BMSScores = [];
                beatorajaScoresBySha256 = new Dictionary<string, BMSScore>(StringComparer.OrdinalIgnoreCase);
            }
            // 先行したIR処理の世代を失効させ、今回の明示要求を終端します。
            scoreSourceGeneration++;
        }
        if (!options.EnableDownloadLr2IrScoreAndDetectUnsent) { ClearScoreUnsentStatus(); }
        Action notification = RefreshScoreSnapshotFromCurrentScores("score_tbl_load", attempt.ScoreDbPath, attempt.PlayHistorySnapshot);
        if (attempt.Status != ScoreTableLoadStatus.Failed) { return new(notification, null); }
        return new(notification, new OperationDialogMessage(Resources.Error_RecommendationScoreReadFailed,
            Resources.MessageBoxTitle_Warning, MessageBoxButton.OK, MessageBoxImage.Exclamation, MessageBoxResult.None));
    }

    /// <summary>
    /// 自有の受付を解放した後に、スコアの公開を実行し、取得失敗の案内を待たずに投函します。
    /// 借用経路は同じ事実を呼出し元へ渡し、親の受付の解放後に呼出し元が表示します。
    /// </summary>
    private void PublishScoreAdoptionAfterRelease(ScoreAdoptionNotification notification)
    {
        if (notification == null) { return; }
        notification.Publication?.Invoke();
        if (notification.ReadFailure != null) { PostOperationNotices([notification.ReadFailure]); }
    }

    /// <summary>先行走査の実結果を確定し、保存済み譜面情報に必要なdigestとスコア投影を直接完了します。</summary>
    private Lr2FolderFileDiffPreparationResult ApplyInitializationFilesAndScores(bool scanRequired, long fileScanGeneration,
        string reason, LibraryFileMutationCapability capability, OperationProgressRequest originatingRequest, Action<Action> postLeaseEffectObserver,
        Lr2FolderTableSnapshot folderTableSnapshot, DateTime generatedAtUtc, bool captureLr2SongDbSyncInput)
    {
        Lr2FolderFileDiffPreparationResult preparation = null;
        if (scanRequired)
        {
            preparation = libraryFileScanPipelineOwner.ApplyActiveFileScan(fileScanGeneration, true,
                installDestinationStateOwner.CreateCleanupSnapshot(), postLeaseEffectObserver, capability, folderTableSnapshot, generatedAtUtc, captureLr2SongDbSyncInput);
        }
        else
        {
            CompleteLibraryFileEnumerationProgress();
            CompleteLibraryFileDiffProgress();
        }
        RunChartDigestBackfill();
        if (activeScoreSource != ActiveScoreSource.None)
        {
            QueueDeferredScoreHydration(reason, deferToScheduler: false, originatingRequest: originatingRequest);
            ProcessDeferredScoreHydrationRequests(propagateFailure: true);
        }
        return preparation;
    }

    /// <summary>新しい差分要求として共通受付を取得します。Busyは変更前に拒否し、受理時はDB確定とcleanupまで保持します。</summary>
    public void ReloadFileDiff() => ReloadFileDiff(null);

    /// <summary>受理済み差分の共通権限を借用し、ファイル検査・DB確定・cleanupを完了します。完全反映の事実を外側の必要LR2・表示終端へ返します。</summary>
    /// <param name="searchRoots">設定確定後に捕捉した最終実検索範囲。通常再読込みは現在の確定登録から捕捉します。</param>
    internal LibraryFileInitializationResult ReloadFileDiff(LibraryFileMutationCapability capability, Action<LibraryScanWarning> warningObserver = null, Lr2SearchRootSnapshot searchRoots = null)
    {
        using var progressScope = new LibraryInitializationProgressScope(
            libraryInitializationProgressContext, Interlocked.Read(ref libraryInitializationProgressOperationToken));
        if (capability == null && TryBlockLr2SongDbSyncMutation(nameof(ReloadFileDiff)))
        {
            return new();
        }
        LibraryFileMutationLease mutationReservation = TryBeginLr2SongDbSyncBlockedMutation(
            nameof(ReloadFileDiff), capability: capability);
        if (mutationReservation == null)
        {
            return new();
        }
        BmsLibraryOptionsSnapshot options = null;
        LibraryDirectoryPreflightRequest directoryPreflightRequest = null;
        List<string> bmsDirectories = null;
        BmsSearchRootNormalizationSnapshot rootNormalization = null;
        ResetEverythingFallbackWarningQueue();
        long fileScanGeneration = 0L;
        var stopwatch = Stopwatch.StartNew();
        var performanceInteraction =
            PerformanceInteraction.Start("managed_file_diff");
        List<Action> postLeaseEffects = [];
        LibraryFileInitializationResult synchronizationInput = new(options: options);
        try
        {
            using (mutationReservation)
            using (LibraryFileMutationCapability mutationCapability = mutationReservation.CreateMutationCapability())
            {
                mutationCapability.Validate(OperationAdmission);
                ResetCatalogPathConvergence();
                options = CurrentOptionsSnapshot;
                directoryPreflightRequest = searchRoots == null ? CaptureDirectoryPreflightRequest(options)
                    : directoryPreflightService.CreateRequest(searchRoots.RequestedRoots,
                        searchRoots.Roots, options);
                directoryPreflightService.EnsureAvailable(
                    directoryPreflightRequest);
                bmsDirectories = [.. directoryPreflightRequest.ScanRootDirectories];
                rootNormalization = CreateUpdateRootNormalizationSnapshot(
                    directoryPreflightRequest,
                    options);
                if (Net10PerformanceLog.IsEnabled)
                {
                    Net10PerformanceLog.Write(
                        performanceInteraction,
                        "input_accepted",
                        "directories=" + bmsDirectories.Count);
                    Net10PerformanceLog.Write(
                        performanceInteraction,
                        "owner_started",
                        "directories=" + bmsDirectories.Count);
                }
                LogBmsSearchRootNormalization("reload_file_diff", options, rootNormalization, bmsDirectories);
                LogInstallPerformance("library_file_diff_reload start directories=" + bmsDirectories.Count);
                using (rwlockBMSFilesInitializedAll.GetWriterGuard())
                {
                    fileScanGeneration = libraryFileScanPipelineOwner.BeginFileScanRequest(
                        options,
                        bmsDirectories,
                        "reload_file_diff",
                        scannerLabel => ReportLibraryInitializationProgress(
                            LibraryInitializationProgressStage.FileEnumeration,
                            scannerLabel,
                            force: true),
                        directoryPreflightRequest, warningObserver, searchRoots);
                    Lr2FolderTableSnapshot folderTableSnapshot = bmsDirectories.Count > 0
                        ? initializationService.LoadFolderTableSnapshot(dbGateway, options) : null;
                    Lr2FolderFileDiffPreparationResult scanPreparation = libraryFileScanPipelineOwner.ApplyActiveFileScan(
                        fileScanGeneration,
                        trackLibraryFileCheckProgress: true,
                        installDestinationCleanupSnapshot: installDestinationStateOwner.CreateCleanupSnapshot(),
                        postLeaseEffectObserver: action => postLeaseEffects.Add(action), capability: mutationCapability,
                        folderTableSnapshot: folderTableSnapshot);
                    synchronizationInput = scanPreparation?.SynchronizationInput ?? new(options: options);
                    SongTableFileCheckResult result = scanPreparation?.FileCheckResult;
                    if (scanPreparation?.Request != null)
                    {
                        libraryFileScanPipelineOwner.ApplyPreparedLr2FolderFileDiffForFileMutation(
                            options,
                            "reload_file_diff",
                            scanPreparation,
                            mutationCapability,
                            ReportLr2FolderFileDiffProgress);
                        CompleteLibraryFileDiffProgress();
                    }
                    stopwatch.Stop();
                    LogInstallPerformance("library_file_diff_reload done added=" + result.BmsAddedTargetCount
                        + " deleted=" + result.BmsDeletedTargetCount
                        + " bmsonUpserted=" + result.BmsonUpsertTargetCount
                        + " bmsonDeleted=" + result.BmsonDeletedTargetCount
                        + " dbCommitChunks=" + result.DbCommitChunks
                        + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                    if (Net10PerformanceLog.IsEnabled)
                    {
                        Net10PerformanceLog.Write(
                            performanceInteraction,
                            "db_applied",
                            "added=" + result.BmsAddedTargetCount
                            + " deleted=" + result.BmsDeletedTargetCount
                            + " bmsonUpserted=" + result.BmsonUpsertTargetCount
                            + " commitChunks=" + result.DbCommitChunks
                            + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            libraryFileScanPipelineOwner.AbortActiveFileScan(fileScanGeneration);
            ResetEverythingFallbackWarningQueue();
            stopwatch.Stop();
            LogInstallPerformance("library_file_diff_reload failed elapsedMs=" + stopwatch.ElapsedMilliseconds + " message=" + ex.Message);
            MarkLr2SongDbSyncIncompleteAfterFileDiffSongDbWriteFailure(options, ex, "reload_file_diff");
            throw;
        }
        InvokePostLeaseNotificationsBestEffort(postLeaseEffects);
        if (capability == null && synchronizationInput.CatalogFullyApplied) { MarkCatalogPathConvergenceCompleted(); }
        return synchronizationInput;
    }

    /// <summary>
    /// Everything の代替走査を使った警告を、待たずに投函します。同じ初期化・差分の世代では、最初の理由で一件にまとめます。
    /// 世代が失効した後や終了中の警告は、表示の開始の時点で止めます。
    /// </summary>
    /// <returns>この要求を投函した場合は真。同じ世代で投函済みなら偽。</returns>
    internal bool QueueEverythingFallbackWarning(string fallbackReason)
    {
        long epoch;
        bool alreadyQueued;
        lock (everythingFallbackWarningGate)
        {
            epoch = everythingFallbackWarningEpoch;
            alreadyQueued = everythingFallbackWarningQueued != 0;
            if (!alreadyQueued)
            {
                everythingFallbackWarningQueued = 1;
            }
        }
        if (alreadyQueued)
        {
            LogEverythingScan("everything fallback warning skipped reason=already_queued fallbackReason=" + (fallbackReason ?? string.Empty));
            return false;
        }

        string reason = string.IsNullOrWhiteSpace(fallbackReason) ? "unknown" : fallbackReason;
        LogEverythingScan("everything fallback warning posted fallbackReason=" + (fallbackReason ?? string.Empty));
        PostOperationNotices(
            [CreateWarningNotice(string.Format(Resources.Warn_EverythingFallbackScanUsed, reason))],
            () => IsEverythingFallbackWarningStale(epoch));
        return true;
    }

    /// <summary>
    /// カタログ依存の変更が、権威ある差分の収束まで使えないことの案内を作ります。
    /// 呼出元の操作の収集先へ加え、所有者が受付の解放後に表示します。
    /// </summary>
    internal static OperationDialogMessage CreateCatalogFileMutationRequiresFileDiffNotice(
        CatalogPathConvergenceBlockReason reason)
        => CreateWarningNotice(reason == CatalogPathConvergenceBlockReason.StartupFileScanDisabled
            ? Resources.Warn_CatalogFileMutationRequiresStartupScan
            : Resources.Warn_CatalogFileMutationRequiresFileDiff);

    /// <summary>走査が不完全で更新を見送った警告を、待たずに一度だけ投函します。</summary>
    /// <returns>この要求を投函した場合は真。投函済みなら偽。</returns>
    internal bool QueueFileScanSkippedIncompleteWarning(string failureReason)
    {
        if (Interlocked.Exchange(ref fileScanSkippedIncompleteWarningQueued, 1) != 0)
        {
            LogEverythingScan("file scan incomplete warning skipped reason=already_queued failureReason=" + (failureReason ?? string.Empty));
            return false;
        }

        string reason = string.IsNullOrWhiteSpace(failureReason) ? "unknown" : failureReason;
        LogEverythingScan("file scan incomplete warning posted failureReason=" + (failureReason ?? string.Empty));
        PostOperationNotices([CreateWarningNotice(string.Format(Resources.Warn_FileScanSkippedIncomplete, reason))]);
        return true;
    }

    /// <summary>既存DBがあるのに走査結果が空で更新を見送った警告を、待たずに一度だけ投函します。</summary>
    /// <returns>この要求を投函した場合は真。投函済みなら偽。</returns>
    internal bool QueueEmptyScanWithExistingDbWarning(string failureReason)
    {
        if (Interlocked.Exchange(ref emptyScanWithExistingDbWarningQueued, 1) != 0)
        {
            LogEverythingScan("empty scan with existing db warning skipped reason=already_queued failureReason=" + (failureReason ?? string.Empty));
            return false;
        }

        string reason = string.IsNullOrWhiteSpace(failureReason) ? "unknown" : failureReason;
        LogEverythingScan("empty scan with existing db warning posted failureReason=" + (failureReason ?? string.Empty));
        PostOperationNotices([CreateWarningNotice(string.Format(Resources.Warn_EmptyScanWithExistingDbSkipped, reason))]);
        return true;
    }

    private void ResetEverythingFallbackWarningQueue()
    {
        lock (everythingFallbackWarningGate)
        {
            everythingFallbackWarningEpoch++;
            everythingFallbackWarningQueued = 0;
        }
        Interlocked.Exchange(ref fileScanSkippedIncompleteWarningQueued, 0);
        Interlocked.Exchange(ref emptyScanWithExistingDbWarningQueued, 0);
    }

    private bool IsEverythingFallbackWarningStale(long epoch)
    {
        lock (everythingFallbackWarningGate)
        {
            return epoch != everythingFallbackWarningEpoch;
        }
    }

    private void RunChartDigestBackfill()
    {
        ChartDigestBackfillTotalCount = 0;
        ChartDigestBackfillProcessedCount = 0;
        ChartDigestBackfillCurrentPath = string.Empty;
        ChartDigestBackfillRunning = false;
        LogInstallPerformance("chart_digest_backfill skipped reason=combined_chart_info_pipeline");
    }

    /// <summary>LR2準備から実同期・終端状態保存・後片付けまで共通受付を保持します。</summary>
    /// <param name="capability">受理済み必須継続の生存権限。nullは新規受付です。</param>
    /// <param name="prepareGeneratedData">生存leaseと同じ操作で捕捉した設定入力から準備面を返す処理。生成ファイルの確定後もworker終端まで受付を保持します。</param>
    /// <param name="capturePreparationInputs">共通受付内で非同期準備の開始前に生成設定入力を捕捉する処理。</param>
    /// <param name="optionsSnapshot">受理済み継続で既に捕捉した設定入力。nullは受付取得後に一度捕捉します。</param>
    /// <param name="acceptedBackground">独立した受理済み背景更新だけが先行操作の実終端を非同期で待ちます。</param>
    /// <returns>実終端後の同期状態。Busyは副作用前に現在状態を返し、実失敗・取消は元例外で伝播します。</returns>
    internal Task<Lr2SongDbSyncStatusSnapshot> QueueLr2SongDbSyncAsync(
        string reason,
        bool force = false,
        Func<LibraryFileMutationLease, BmsLibraryOptionsSnapshot, Lr2SongDbSyncPreparedDataSurface> prepareGeneratedData = null,
        LibraryFileInitializationResult initializationResult = null,
        LibraryFileMutationCapability capability = null, bool acceptedBackground = false,
        BmsLibraryOptionsSnapshot optionsSnapshot = null, Action<LibraryFileMutationCapability> capturePreparationInputs = null, LibraryFileMutationCapability playlistCapability = null, Action<bool> admissionResult = null, Lr2SongDbSyncPreparedDataSurface preparedSurface = null, OperationProgressRequest originatingRequest = null)
    {
        return Lr2SongDbSyncRequestCoordinator.QueueAsync(
            lr2SynchronizationOwner,
            reason,
            force,
            prepareGeneratedData,
            initializationResult, capability, acceptedBackground, optionsSnapshot, capturePreparationInputs, playlistCapability, admissionResult, preparedSurface, originatingRequest);
    }



    internal void PublishLr2SongDbSyncExternalStageProgress(string stage, int processedCount, int totalCount, string detail = null)
    {
        Lr2SongDbSyncRequestCoordinator.PublishExternalStageProgress(lr2SynchronizationOwner, stage, processedCount, totalCount, detail);
    }

    private static Lr2SongDbSyncStatusSnapshot CreateRuntimeLr2SongDbSyncStatus(
        Lr2SongDbSyncStatusKind status,
        string stage,
        int? processedCursor,
        int? totalCount,
        string lastError,
        int? stageProcessedCount = null,
        int? stageTotalCount = null)
    {
        return new Lr2SongDbSyncStatusSnapshot
        {
            Status = status,
            StoredStatus = status,
            Stage = stage ?? string.Empty,
            ProcessedCursor = processedCursor,
            TotalCount = totalCount,
            StageProcessedCount = stageProcessedCount,
            StageTotalCount = stageTotalCount,
            LastError = lastError ?? string.Empty,
            UpdatedAt = DateTime.UtcNow
        };
    }

    private bool TryBlockLr2SongDbSyncMutation(string operation)
    {
        return lr2SynchronizationOwner.TryBlockMutation(operation);
    }

    private LibraryFileMutationLease TryBeginLr2SongDbSyncBlockedMutation(string operation, LibraryFileMutationCapability capability = null)
    {
        return lr2SynchronizationOwner.TryBeginMutation(operation, capability);
    }

    private bool TryBlockCatalogFileMutation(string operation, LibraryOperationNotices notices, LibraryFileMutationCapability capability = null)
    {
        return catalogFileMutationAdmissionOwner.TryBlockMutation(operation, notices, capability);
    }

    private LibraryFileMutationLease TryBeginCatalogFileMutationPreservingBusyFailure(
        string operation,
        LibraryOperationNotices notices, LibraryFileMutationCapability capability = null)
    {
        return catalogFileMutationAdmissionOwner.TryBeginFileOperationMutation(
            operation,
            notices,
            capability: capability);
    }

    /// <summary>
    /// Invalidates the current catalog-path convergence fact before catalog
    /// reload or file-diff work starts.
    /// </summary>
    internal void ResetCatalogPathConvergence(
        CatalogPathConvergenceBlockReason reason = CatalogPathConvergenceBlockReason.Other)
    {
        catalogFileMutationReadinessOwner.Reset(reason);
    }

    /// <summary>
    /// 完全走査の正本・索引と、この入口が所有する必要LR2・参照・公開の終端成功後に収束を公開します。
    /// 借用入口は必須UIも含む外側の終端まで結果を返し、部分解除・非反映・失敗では呼びません。
    /// </summary>
    internal void MarkCatalogPathConvergenceCompleted()
    {
        catalogFileMutationReadinessOwner.MarkConverged();
    }

    private static bool ArePathSetsEqual(IEnumerable<string> first, IEnumerable<string> second)
    {
        return new HashSet<string>(
            (first ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).Select(SafeFullPathOrOriginal),
            StringComparer.OrdinalIgnoreCase)
            .SetEquals((second ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).Select(SafeFullPathOrOriginal));
    }

    private static bool AreLr2BuiltinCustomFolderConfigurationEqual(
        Lr2BuiltinCustomFolderSettings first,
        Lr2BuiltinCustomFolderSettings second)
    {
        return (first?.CustomFolderMask ?? 0) == (second?.CustomFolderMask ?? 0)
            && (first?.TitleFlashHours ?? 24) == (second?.TitleFlashHours ?? 24);
    }

    private static string SafeFullPathOrOriginal(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        try
        {
            return LongPathFileSystem.NormalizePathForStorage(path);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            return path;
        }
    }

    private sealed class Lr2NormalFolderCurrentBmsCapture(
        int catalogRevision,
        Lr2NormalFolderCurrentBmsLookup currentBmsFacts)
    {
        internal int CatalogRevision { get; } = catalogRevision;

        internal Lr2NormalFolderCurrentBmsLookup CurrentBmsFacts { get; } = currentBmsFacts;
    }

    private Lr2NormalFolderCatalogMutationReceipt CreateLr2NormalFolderCatalogMutationReceipt(
        CatalogInstalledTargetUpsertReceipt receipt,
        int catalogRevision = 0)
    {
        if (receipt == null || CurrentOptionsSnapshot?.OperationModeLR2DB != true)
        {
            return null;
        }

        int expectedVersion = catalogRevision > 0
            ? catalogRevision
            : receipt?.CatalogRevision ?? 0;
        return new Lr2NormalFolderCatalogMutationReceipt(
            expectedVersion,
            receipt.AddedCharts?
                .Where(chart => chart?.Kind == ChartFileKind.Bms)
                .Select(chart => chart.Path),
            [],
            [],
            null);
    }

    private Lr2NormalFolderCatalogMutationReceipt CreateLr2NormalFolderCatalogMutationReceipt(
        CatalogMutationReceipt receipt,
        int catalogRevision = 0)
    {
        if (receipt == null || CurrentOptionsSnapshot?.OperationModeLR2DB != true)
        {
            return null;
        }

        int expectedVersion = catalogRevision > 0
            ? catalogRevision
            : receipt?.CatalogRevision ?? 0;
        List<string> addedBmsChartPaths = [.. receipt.AddedCharts?
            .Where(chart => chart?.Kind == ChartFileKind.Bms)
            .Select(chart => chart.Path) ?? []];
        List<string> removedBmsChartPaths = [.. receipt.RemovedCharts?
            .Where(chart => chart?.Kind == ChartFileKind.Bms)
            .Select(chart => chart.Path) ?? []];
        List<Lr2NormalFolderPathChange> pathChanges = [.. receipt.PathFacts?
            .Where(pathFact => pathFact?.Kind == ChartFileKind.Bms)
            .Select(pathFact => new Lr2NormalFolderPathChange(pathFact.OldPath, pathFact.NewPath)) ?? []];
        bool requiresSnapshot = removedBmsChartPaths.Count > 0 || pathChanges.Count > 0 || receipt.FolderPathChanges.Any(change => change.IncludesDescendants || change.IsCustomFile);
        Lr2NormalFolderCatalogMutationReceipt factsReceipt = requiresSnapshot
            ? new Lr2NormalFolderCatalogMutationReceipt(
                expectedVersion,
                addedBmsChartPaths,
                removedBmsChartPaths,
                pathChanges,
                null, receipt.FolderPathChanges)
            : null;
        Lr2NormalFolderCurrentBmsCapture currentCapture = requiresSnapshot
            ? TryCaptureLr2NormalFolderCurrentBmsFacts(
                getBMSDirectories(),
                factsReceipt,
                receipt.BmsPathMembershipIdentity)
            : null;
        return new Lr2NormalFolderCatalogMutationReceipt(
            expectedVersion > 0 ? expectedVersion : currentCapture?.CatalogRevision ?? 0,
            addedBmsChartPaths,
            removedBmsChartPaths,
            pathChanges,
            requiresSnapshot ? currentCapture?.CurrentBmsFacts : null, receipt.FolderPathChanges);
    }

    private Lr2NormalFolderCurrentBmsCapture TryCaptureLr2NormalFolderCurrentBmsFacts(
        IEnumerable<string> rootDirectories,
        Lr2NormalFolderCatalogMutationReceipt receipt,
        IReadOnlyDictionary<string, OwnedChartToken> expectedBmsMembership)
    {
        try
        {
            return CaptureLr2NormalFolderCurrentBmsFactsUnsafe(rootDirectories, receipt, expectedBmsMembership);
        }
        catch (Exception ex)
        {
            LogInstallPerformanceWarn("lr2_normal_folder_catalog_snapshot failed"
                + " exception=" + ex.GetType().Name
                + " message=" + GetDisplayedExceptionMessage(ex).Replace(Environment.NewLine, " | "));
            return null;
        }
    }

    private Lr2NormalFolderCurrentBmsCapture CaptureLr2NormalFolderCurrentBmsFactsUnsafe(
        IEnumerable<string> rootDirectories,
        Lr2NormalFolderCatalogMutationReceipt receipt,
        IReadOnlyDictionary<string, OwnedChartToken> expectedBmsMembership = null)
    {

        Lr2NormalFolderBmsQueryScope queryScope =
            Lr2NormalFolderSyncScopeBuilder.CreateCatalogMutationBmsQueryScope(rootDirectories, receipt);
        return CaptureLr2NormalFolderCurrentBmsFactsUnsafe(queryScope, expectedBmsMembership);
    }

    private Lr2NormalFolderCurrentBmsCapture CaptureLr2NormalFolderCurrentBmsFactsUnsafe(
        Lr2NormalFolderBmsQueryScope queryScope,
        IReadOnlyDictionary<string, OwnedChartToken> expectedBmsMembership = null)
    {
        lock (lockOwnedChartCollection)
        {
            int catalogRevision = CatalogRevision;
            if (expectedBmsMembership != null
                && !ReferenceEquals(expectedBmsMembership, catalogOwnedCollectionOwner.Collection.CapturePathMembershipIndex()))
            {
                return null;
            }
            if (queryScope.CountQueryDirectories.Count == 0
                && queryScope.PathQueryDirectories.Count == 0)
            {
                return new Lr2NormalFolderCurrentBmsCapture(
                    catalogRevision,
                    Lr2NormalFolderCurrentBmsLookup.Empty);
            }

            LibraryChartRefIndexSnapshot index =
                catalogOwnedCollectionOwner.Collection.CreateLibraryChartRefIndexSnapshot();
            LibraryChartRefIndexBmsQueryDiagnostics before = index.CaptureBmsQueryDiagnostics();
            var countFacts = new List<KeyValuePair<string, int>>(queryScope.CountQueryDirectories.Count);
            foreach (string directory in queryScope.CountQueryDirectories)
            {
                countFacts.Add(new KeyValuePair<string, int>(
                    directory,
                    index.CountBmsChartRefsUnderRealPath(directory)));
            }

            var pathFacts = new List<KeyValuePair<string, IReadOnlyList<string>>>(queryScope.PathQueryDirectories.Count);
            foreach (string directory in queryScope.PathQueryDirectories)
            {
                pathFacts.Add(new KeyValuePair<string, IReadOnlyList<string>>(
                    directory,
                    index.GetBmsChartPathsUnderRealPath(directory)));
            }

            LibraryChartRefIndexBmsQueryDiagnostics after = index.CaptureBmsQueryDiagnostics();
            return new Lr2NormalFolderCurrentBmsCapture(
                catalogRevision,
                Lr2NormalFolderCurrentBmsLookup.CreateFromScopedFacts(
                    countFacts,
                    pathFacts,
                    CreateBmsQueryDiagnosticsDelta(before, after)));
        }
    }

    private static LibraryChartRefIndexBmsQueryDiagnostics CreateBmsQueryDiagnosticsDelta(
        LibraryChartRefIndexBmsQueryDiagnostics before,
        LibraryChartRefIndexBmsQueryDiagnostics after)
    {
        return new LibraryChartRefIndexBmsQueryDiagnostics(
            Math.Max(0, (after?.SubtreeCountQueryCount ?? 0) - (before?.SubtreeCountQueryCount ?? 0)),
            Math.Max(0, (after?.RangeQueryCount ?? 0) - (before?.RangeQueryCount ?? 0)),
            Math.Max(0, (after?.RangeVisitedReferenceCount ?? 0) - (before?.RangeVisitedReferenceCount ?? 0)),
            Math.Max(0, (after?.RangeReturnedPathCount ?? 0) - (before?.RangeReturnedPathCount ?? 0)));
    }

    private void MarkLr2SongDbSyncIncompleteAfterFileDiffSongDbWriteFailure(
        BmsLibraryOptionsSnapshot options,
        Exception ex,
        string reason)
    {
        string displayedMessage = GetDisplayedExceptionMessage(ex).Replace(Environment.NewLine, " | ");
        lr2SynchronizationOwner.MarkLr2SongDbSyncIncompleteAfterSongDbWriteFailure(
            options,
            stage: "lr2_song_db_file_diff_write_failed",
            detail: "lr2_song_db_file_diff_write_failed: " + displayedMessage,
            logReason: string.IsNullOrWhiteSpace(reason) ? "file_diff" : reason);
    }

    private List<string> CreateLr2SongDbSyncLr2FolderDiscoveryDirectories(
        IEnumerable<string> rootDirectories,
        BmsLibraryOptionsSnapshot options = null)
    {
        options ??= CurrentOptionsSnapshot;
        return Lr2FolderFileDiscoveryService.CreateDiscoveryDirectories(
            rootDirectories,
            CreateNormalCustomFolderOutputBaseDirectories(options),
            options.LR2CustomFolderOutputBaseDirRootType,
            CreateLr2SongDbSyncBuiltinFolderSourceDirectories(options));
    }

    private static Lr2FolderFileCandidateSnapshot MergeLr2FolderFileCandidateSurface(
        Lr2FolderFileCandidateSnapshot baseCandidates,
        Lr2SongDbSyncPreparedDataSurface preparedSurface)
    {
        return Lr2FolderFileDiscoveryService.MergeCandidateSurface(baseCandidates, preparedSurface);
    }

    private static Lr2FolderFileCandidateSnapshot CreateIncompleteLr2FolderCandidateSnapshot()
    {
        return new Lr2FolderFileCandidateSnapshot(
            [],
            new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase),
            discoveryComplete: false);
    }

    private IReadOnlyList<string> CreateNormalCustomFolderOutputBaseDirectories(BmsLibraryOptionsSnapshot options = null)
    {
        options ??= CurrentOptionsSnapshot;
        return [.. new[] { options.LR2CustomFolderOutputBaseDir }
            .Concat(options.LR2CustomFolderAdditionalOutputBaseDirs)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static List<string> CreateLr2BuiltinCustomFolderPruneDirectories()
    {
        return Lr2FolderFileDiscoveryService.CreateBuiltinCustomFolderPruneDirectories();
    }

    private List<string> CreateLr2SongDbSyncBuiltinFolderSourceDirectories(BmsLibraryOptionsSnapshot options = null)
    {
        options ??= CurrentOptionsSnapshot;
        return Lr2FolderFileDiscoveryService.CreateBuiltinFolderSourceDirectories(options.LR2RootPath);
    }

    /// <summary>必要出力へ渡す譜面情報・保存済みスコアを親受付内で直接準備します。停止中schedulerの実行を待ちません。</summary>
    internal RequiredChartInfoHydrationResult EnsureRequiredStartupData(LibraryFileMutationCapability capability, OperationProgressRequest originatingRequest = null)
    {
        capability.Validate(OperationAdmission);
        RequiredChartInfoHydrationResult result = catalogChartInfoOwner.HydrateRequiredForStartup("required_startup_output", originatingRequest);
        if (ScoreHydrationRunning) { ProcessDeferredScoreHydrationRequests(propagateFailure: true); }
        return result;
    }

    private void QueueDeferredChartInfoHydration(string reason, bool queueFullBackfillAfterHydration)
    {
        catalogChartInfoOwner.QueueDeferredHydration(reason, queueFullBackfillAfterHydration);
    }

    internal BeMusicSeeker.Models.ChartDetails ResolveChartInfo(string sha256, string md5)
    {
        return catalogChartInfoOwner.ResolveChartInfo(sha256, md5);
    }

    private static bool IsCurrentChartInfoRow(BeMusicSeeker.Models.ChartDetails row)
    {
        return row != null && row.parser_version >= BmsLibraryDbGateway.CurrentChartInfoParserVersion;
    }

    /// <summary>
    /// 取得開始時に選択設定を捕捉し、UI 外で既存 reader を一回呼びます。
    /// 接続解放後にモデル対象へ射影し、全譜面の表示スコアや IR の状態を変更しません。
    /// </summary>
    internal Task<WalkureScoreInput> ReadRecommendationScoresAsync(CancellationToken cancellationToken)
    {
        BmsLibraryOptionsSnapshot options = CurrentOptionsSnapshot;
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScoreTableLoadResult loaded = BmsLibraryInitializationService.LoadCurrentScoreTable(dbGateway, options);
            cancellationToken.ThrowIfCancellationRequested();
            ImmutableDictionary<string, WalkureLamp>.Builder scores = ImmutableDictionary.CreateBuilder<string, WalkureLamp>(StringComparer.OrdinalIgnoreCase);
            WalkureRecommendationModel model = WalkureRecommendationModel.Bundled;
            if (loaded.Status == ScoreTableLoadStatus.Loaded)
            {
                if (loaded.ActiveScoreSource == ActiveScoreSource.Lr2)
                {
                    foreach (BMSScore score in loaded.Scores)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (model.EntriesByMd5.ContainsKey(score.hash) && NormalizeRecommendationLamp(score.clear) is WalkureLamp lamp)
                        {
                            scores[score.hash] = lamp;
                        }
                    }
                }
                else if (loaded.ActiveScoreSource == ActiveScoreSource.Beatoraja)
                {
                    PlaylistLibraryResolveIndexSnapshot index = GetPlaylistLibraryResolveIndexSnapshot(cancellationToken, out _, out _);
                    var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (WalkureModelEntry entry in model.Entries.Where(entry => !entry.IsCourse))
                    {
                        string sha256 = index?.ResolveChartForPlaylistHash(entry.Md5, null)?.Sha256;
                        if (!string.IsNullOrWhiteSpace(sha256))
                        {
                            hashes[entry.Md5] = sha256;
                        }
                    }
                    string[] missing = model.Entries.Where(entry => !entry.IsCourse && !hashes.ContainsKey(entry.Md5))
                        .Select(entry => entry.Md5).ToArray();
                    foreach ((string md5, BeMusicSeeker.Models.ChartDetails info) in LoadChartInfosByMd5(missing))
                    {
                        if (!string.IsNullOrWhiteSpace(info.sha256))
                        {
                            hashes[md5] = info.sha256;
                        }
                    }

                    foreach (WalkureModelEntry entry in model.Entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (entry.IsCourse)
                        {
                            continue;
                        }

                        if (hashes.TryGetValue(entry.Md5, out string sha256)
                            && loaded.BeatorajaScoresBySha256.TryGetValue(sha256, out BMSScore score)
                            && NormalizeRecommendationLamp(score.clear) is WalkureLamp lamp)
                        {
                            scores[entry.Md5] = lamp;
                        }
                    }
                }
            }
            return new WalkureScoreInput(loaded.Status, scores.ToImmutable(), loaded.FailureMessage);
        }, cancellationToken);
    }

    /// <summary>NO PLAY は観測せず、無効・ASSIST は FAILED として、既存ランプの意味を正規化します。</summary>
    internal static WalkureLamp? NormalizeRecommendationLamp(ClearType clear)
    {
        int lamp = ClearTypeStorageConverter.ToLr2Value(clear);
        return lamp is >= 1 and <= 5 ? (WalkureLamp)lamp : null;
    }

    internal Func<BmtSongHashResolveRequest, Tuple<string, string>> CreateBeatorajaBmtSongHashResolver()
    {
        PlaylistLibraryResolveIndexSnapshot resolveIndex = GetPlaylistLibraryResolveIndexSnapshot(
            CancellationToken.None,
            out _,
            out _);
        var resolver = new BeatorajaBmtSongHashResolver(this, resolveIndex);
        return resolver.Resolve;
    }

    private sealed class BeatorajaBmtSongHashResolver(
        BMSLibrary library,
        PlaylistLibraryResolveIndexSnapshot resolveIndex)
    {
        public Tuple<string, string> Resolve(BmtSongHashResolveRequest request)
        {
            if (request == null)
            {
                return null;
            }
            string md5 = null;
            string sha256 = null;
            LibraryChartRef resolvedChart = resolveIndex?.ResolveChartForPlaylistHash(request.Md5, request.Sha256);
            if (IsResolvedChartCompatible(request, resolvedChart))
            {
                md5 = resolvedChart.Md5;
                sha256 = resolvedChart.Sha256;
            }
            BeMusicSeeker.Models.ChartDetails chartInfo = ResolveChartInfoForRequest(library, request);
            if (chartInfo != null)
            {
                if (string.IsNullOrWhiteSpace(md5) && TryGetChartInfoMd5(chartInfo, out string chartInfoMd5))
                {
                    md5 = chartInfoMd5;
                }
                if (string.IsNullOrWhiteSpace(sha256) && TryGetChartInfoSha256(chartInfo, out string chartInfoSha256))
                {
                    sha256 = chartInfoSha256;
                }
            }
            return string.IsNullOrWhiteSpace(md5) && string.IsNullOrWhiteSpace(sha256)
                ? null
                : Tuple.Create(md5, sha256);
        }

        private static BeMusicSeeker.Models.ChartDetails ResolveChartInfoForRequest(BMSLibrary library, BmtSongHashResolveRequest request)
        {
            if (library == null || request == null)
            {
                return null;
            }
            return string.IsNullOrWhiteSpace(request.Md5)
                ? library.ResolveChartInfo(request.Sha256, null)
                : library.ResolveChartInfo(null, request.Md5);
        }

        private static bool IsResolvedChartCompatible(BmtSongHashResolveRequest request, LibraryChartRef resolvedChart)
        {
            if (request == null || resolvedChart == null)
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(request.Md5))
            {
                return string.Equals(request.Md5, resolvedChart.Md5, StringComparison.OrdinalIgnoreCase);
            }
            return !string.IsNullOrWhiteSpace(request.Sha256)
                && string.Equals(request.Sha256, resolvedChart.Sha256, StringComparison.OrdinalIgnoreCase);
        }
    }

    private BeMusicSeeker.Models.ChartDetails ResolveChartInfoForChart(ChartFile chart)
    {
        return chart == null ? null : ResolveChartInfo(chart.Sha256, chart.Md5);
    }

    private static bool TryGetChartInfoSha256(BeMusicSeeker.Models.ChartDetails row, out string sha256)
    {
        sha256 = row?.sha256;
        if (string.IsNullOrWhiteSpace(sha256))
        {
            sha256 = null;
            return false;
        }
        sha256 = sha256.Trim();
        return true;
    }

    private static bool TryGetChartInfoMd5(BeMusicSeeker.Models.ChartDetails row, out string md5)
    {
        md5 = row?.md5;
        if (string.IsNullOrWhiteSpace(md5))
        {
            md5 = null;
            return false;
        }
        md5 = md5.Trim();
        return true;
    }

    internal Dictionary<string, BeMusicSeeker.Models.ChartDetails> LoadChartInfoMapSnapshot()
    {
        return catalogChartInfoOwner.LoadChartInfoMap(dbGateway);
    }

    private Dictionary<string, BeMusicSeeker.Models.ChartDetails> CreateHydratedChartInfoIndexSha256Snapshot()
    {
        return catalogChartInfoOwner.CreateSha256Snapshot();
    }

    internal Dictionary<string, BeMusicSeeker.Models.ChartDetails> LoadChartInfosBySha256(IEnumerable<string> sha256s)
    {
        return catalogChartInfoOwner.LoadChartInfosBySha256(dbGateway, sha256s);
    }

    internal Dictionary<string, BeMusicSeeker.Models.ChartDetails> LoadChartInfosByMd5(IEnumerable<string> md5s)
    {
        return catalogChartInfoOwner.LoadChartInfosByMd5(dbGateway, md5s);
    }

    /// <summary>
    /// 導入した譜面の chart_info と派生索引を反映し、入力変更区間の解放後に通知します。
    /// 外側の変更予約がある場合は、その解放後の通知先へ公開処理を渡します。
    /// </summary>
    /// <param name="reason">ログと通知の理由。</param>
    /// <param name="charts">導入した譜面。</param>
    /// <param name="postLeaseNotificationObserver">外側の変更予約の解放後に実行する通知の受取先。</param>
    /// <returns>構築結果と確定した digest facts。</returns>
    internal ChartInfoInlineBuildResult BuildAndPersistInlineChartInfoForInstalledCharts(
        string reason,
        IEnumerable<ChartFile> charts,
        Action<Action> postLeaseNotificationObserver = null)
    {
        ChartInfoInlineBuildResult result = null;
        List<Action> publicationEffects = [];
        try
        {
            using (libraryMutationOwner.BeginOwnedDigestMutationWindow())
            {
                result = catalogChartInfoOwner.BuildInline(reason, charts, publicationEffects.Add);
            }
            foreach (Action publicationEffect in publicationEffects)
            {
                if (postLeaseNotificationObserver != null)
                {
                    postLeaseNotificationObserver(publicationEffect);
                }
                else
                {
                    publicationEffect?.Invoke();
                }
            }
            return result;
        }
        catch (Exception exception)
        {
            string displayedMessage = GetDisplayedExceptionMessage(exception).Replace(Environment.NewLine, " | ");
            lr2SynchronizationOwner.MarkLr2SongDbSyncIncompleteAfterSongDbWriteFailure(
                CurrentOptionsSnapshot,
                stage: "lr2_song_db_chart_info_inline_upsert_failed",
                detail: "lr2_song_db_chart_info_inline_upsert_failed: " + displayedMessage,
                logReason: reason ?? "chart_info_inline_install");
            LogInstallPerformanceWarn("lr2_song_db_chart_info_inline_upsert failed"
                + " reason=" + (reason ?? "chart_info_inline_install")
                + " exception=" + exception.GetType().Name
                + " message=" + displayedMessage);
            throw;
        }
    }

    /// <summary>
    /// 最新の chart_info 構築要求を処理します。
    /// 譜面削除時も chart_info は残すため、この worker は upsert のみ行います。
    /// </summary>

    private void QueueDeferredMaintenanceHydration(string reason)
    {
        catalogMaintenanceOwner.QueueHydration(reason);
    }

    private long PublishMaintenanceHydrationReceipt(CatalogMaintenanceHydrationReceipt receipt)
    {
        return libraryMutationOwner.PublishMaintenanceHydrationReceipt(receipt);
    }

    private void QueueDeferredInstallableMaintenance(string reason, long criticalElapsedMs, string dependency = null)
    {
        QueueInstallableMaintenanceWorker(reason, criticalElapsedMs, dependency);
    }

    private void LogReverseLookupMutationAndQueueWarmupIfNeeded(string reason, DirectoryResourceLookupCache.ReverseLookupMutationResult mutationResult)
    {
        if (!mutationResult.Changed)
        {
            return;
        }

        string sourceReason = string.IsNullOrWhiteSpace(reason) ? "unknown" : reason;
        LogInstallPerformance("reverse_lookup_incremental_update reason=" + sourceReason
            + " addedDirs=" + mutationResult.AddedDirectoryCount
            + " removedDirs=" + mutationResult.RemovedDirectoryCount
            + " replacedDirs=" + mutationResult.ReplacedDirectoryCount
            + " updatedHashes=" + mutationResult.UpdatedHashCount
            + " cancelledWarmup=" + mutationResult.CancelledWarmup
            + " fullMaintained=" + mutationResult.MaintainedFullReverseLookup
            + " requiresWarmup=" + mutationResult.RequiresDeferredWarmup);
    }

    /// <summary>
    /// deferred score hydration を要求します。
    /// 必須継続では要求だけを捕捉して直接実行し、それ以外は後続schedulerで反映します。
    /// </summary>
    /// <param name="reason">要求理由。</param>
    /// <param name="deferToScheduler">通常の後続要求だけschedulerへ登録します。必須継続は直接消化します。</param>
    /// <param name="originatingRequest">必須継続の受付時に捕捉した親要求。後から現在の親へ付け直しません。</param>
    private void QueueDeferredScoreHydration(string reason, bool deferToScheduler = true, OperationProgressRequest originatingRequest = null)
    {
        if (TrySkipForShutdown("score_hydration_deferred", reason))
        {
            return;
        }
        Action<int, bool> progressReporter = CaptureStartupExecutionProgressReporter("score_hydration_deferred");
        int version;
        bool shouldStartWorker = false;
        bool markRunning = false;
        lock (lockDeferredScoreHydration)
        {
            deferredScoreHydrationRequestedVersion++;
            version = deferredScoreHydrationRequestedVersion;
            OperationProgressRequest request = originatingRequest == null
                ? StartupProgressRequestFactory?.Invoke("score_hydration_deferred", version)
                : new(originatingRequest.Generation, originatingRequest.OperationToken, "score_hydration_deferred", version);
            ScoreHydrationProgressRequest = request;
            deferredScoreHydrationProgressReporter = originatingRequest == null ? progressReporter
                : (requestVersion, running) => StartupRequestProgressReporter?.Invoke(request with { Version = requestVersion }, running);
            if (!deferredScoreHydrationRunning)
            {
                deferredScoreHydrationRunning = true;
                shouldStartWorker = true;
                markRunning = true;
            }
        }
        if (markRunning)
        {
            ScoreHydrationRunning = true;
        }
        ScoreHydrationRequestedVersion = version;
        LogInstallPerformance("score_hydration_deferred queue reason=" + (reason ?? "unknown") + " version=" + version);
        ReportStartupBackgroundTask("score_hydration_deferred", "queued", 0L, failed: false, detail: reason ?? string.Empty);
        if (shouldStartWorker && deferToScheduler)
        {
            ScheduleDeferredScoreHydrationWorker(reason);
        }
    }

    private void ScheduleDeferredScoreHydrationWorker(string reason)
    {
        if (StartupBackgroundTaskScheduler != null)
        {
            if (StartupBackgroundTaskScheduler(
                    "score_hydration_deferred",
                    reason ?? "queue",
                    null,
                    () =>
                    {
                        ProcessDeferredScoreHydrationRequests();
                        return Task.CompletedTask;
                    }))
            {
                return;
            }

            ProcessDeferredScoreHydrationRequests();
            return;
        }

        Task.Run(() => ProcessDeferredScoreHydrationRequests()).ObserveFault("ProcessDeferredScoreHydrationRequests");
    }

    /// <summary>
    /// deferred ranking refresh を要求します。
    /// score hydration 完了後に worker が実行されます。
    /// </summary>
    /// <param name="reason">要求理由。</param>
    private void QueueDeferredRankingRefresh(string reason)
    {
        if (TrySkipForShutdown("ranking_refresh_deferred", reason))
        {
            return;
        }
        Action<int, bool> progressReporter = CaptureStartupExecutionProgressReporter("ranking_refresh_deferred");
        int version;
        bool shouldStartWorker = false;
        bool markRunning = false;
        lock (lockDeferredRankingRefresh)
        {
            deferredRankingRefreshRequestedVersion++;
            version = deferredRankingRefreshRequestedVersion;
            RankingRefreshProgressRequest = StartupProgressRequestFactory?.Invoke("ranking_refresh_deferred", version);
            deferredRankingRefreshProgressReporter = progressReporter;
            if (!deferredRankingRefreshRunning && !ScoreHydrationRunning)
            {
                deferredRankingRefreshRunning = true;
                shouldStartWorker = true;
                markRunning = true;
            }
        }
        if (markRunning)
        {
            RankingRefreshRunning = true;
        }
        RankingRefreshRequestedVersion = version;
        LogInstallPerformance("ranking_refresh_deferred queue reason=" + (reason ?? "unknown") + " version=" + version);
        ReportStartupBackgroundTask("ranking_refresh_deferred", "queued", 0L, failed: false, detail: reason ?? string.Empty);
        if (shouldStartWorker)
        {
            ScheduleDeferredRankingRefreshWorker(reason);
        }
    }

    /// <summary>
    /// 必要であれば deferred ranking refresh worker を開始します。
    /// </summary>
    private void TryStartDeferredRankingRefreshWorker()
    {
        if (TrySkipForShutdown("ranking_refresh_deferred_start", "score_hydration_done"))
        {
            return;
        }
        bool shouldStartWorker = false;
        int version = 0;
        bool markRunning = false;
        lock (lockDeferredRankingRefresh)
        {
            if (!deferredRankingRefreshRunning && deferredRankingRefreshRequestedVersion > deferredRankingRefreshLastCompletedVersion)
            {
                deferredRankingRefreshRunning = true;
                shouldStartWorker = true;
                version = deferredRankingRefreshRequestedVersion;
                markRunning = true;
            }
        }
        if (markRunning)
        {
            RankingRefreshRunning = true;
        }
        if (shouldStartWorker)
        {
            LogInstallPerformance("ranking_refresh_deferred start version=" + version);
            ScheduleDeferredRankingRefreshWorker("score_hydration_done");
        }
    }

    /// <summary>
    /// deferred score hydration worker です。
    /// 最新要求だけを最後まで処理し、中間要求は chunk 境界で打ち切ります。
    /// </summary>
    private void ProcessDeferredScoreHydrationRequests(bool propagateFailure = false)
    {
        while (true)
        {
            int requestVersion;
            Action<int, bool> progressReporter;
            lock (lockDeferredScoreHydration)
            {
                requestVersion = deferredScoreHydrationRequestedVersion;
                progressReporter = deferredScoreHydrationProgressReporter;
            }
            var stopwatch = Stopwatch.StartNew();
            if (IsShutdownRequested)
            {
                deferredScoreHydrationLastCompletedVersion = requestVersion;
                deferredScoreHydrationRunning = false;
                ScoreHydrationCompletedVersion = requestVersion;
                ScoreHydrationRunning = false;
                LogInstallPerformance("score_hydration_deferred skipped version=" + requestVersion + " reason=shutdown_requested");
                ReportStartupBackgroundTask("score_hydration_deferred", "skipped", stopwatch.ElapsedMilliseconds, failed: false, detail: "shutdown_requested");
                ReportStartupExecutionProgress(progressReporter, "score_hydration_deferred", requestVersion, running: false);
                lock (lockDeferredScoreHydration)
                {
                    if (requestVersion == deferredScoreHydrationRequestedVersion)
                    {
                        deferredScoreHydrationProgressReporter = null;
                    }
                }
                TryStartDeferredRankingRefreshWorker();
                if (propagateFailure) { throw new OperationCanceledException(); }
                return;
            }
            ReportStartupBackgroundTask("score_hydration_deferred", "start", 0L, failed: false, detail: "version=" + requestVersion);
            ReportStartupExecutionProgress(progressReporter, "score_hydration_deferred", requestVersion, running: true);
            Exception failure = null;
            try
            {
                LogInstallPerformance("score_hydration_deferred run version=" + requestVersion);
                RunDeferredScoreHydration(requestVersion);
                stopwatch.Stop();
                LogInstallPerformance("score_hydration_deferred done version=" + requestVersion + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                ReportStartupBackgroundTask("score_hydration_deferred", "done", stopwatch.ElapsedMilliseconds, failed: false);
            }
            catch (OperationCanceledException exception)
            {
                if (propagateFailure) { failure = exception; }
                stopwatch.Stop();
                LogInstallPerformance("score_hydration_deferred cancelled version=" + requestVersion + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                ReportStartupBackgroundTask("score_hydration_deferred", "cancelled", stopwatch.ElapsedMilliseconds, failed: false);
            }
            catch (Exception ex)
            {
                failure = ex;
                stopwatch.Stop();
                LogInstallPerformance("score_hydration_deferred failed version=" + requestVersion + " elapsedMs=" + stopwatch.ElapsedMilliseconds + " message=" + ex.Message);
                ReportStartupBackgroundTask("score_hydration_deferred", "failed", stopwatch.ElapsedMilliseconds, failed: true, detail: ex.Message);
            }
            finally
            {
                ReportStartupExecutionProgress(progressReporter, "score_hydration_deferred", requestVersion, running: false);
            }
            bool shouldStop = false;
            bool markRunningFalse = false;
            lock (lockDeferredScoreHydration)
            {
                deferredScoreHydrationLastCompletedVersion = requestVersion;
                if (requestVersion == deferredScoreHydrationRequestedVersion)
                {
                    deferredScoreHydrationProgressReporter = null;
                    deferredScoreHydrationRunning = false;
                    shouldStop = true;
                    markRunningFalse = true;
                }
            }
            ScoreHydrationCompletedVersion = requestVersion;
            if (markRunningFalse)
            {
                ScoreHydrationRunning = false;
            }
            if (propagateFailure && failure != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw(); }
            if (shouldStop)
            {
                TryStartDeferredRankingRefreshWorker();
                return;
            }
        }
    }

    /// <summary>
    /// deferred ranking refresh worker です。
    /// score hydration 完了後に最新要求だけを処理します。
    /// </summary>
    private void ProcessDeferredRankingRefreshRequests()
    {
        while (true)
        {
            int requestVersion;
            Action<int, bool> progressReporter;
            lock (lockDeferredRankingRefresh)
            {
                requestVersion = deferredRankingRefreshRequestedVersion;
                progressReporter = deferredRankingRefreshProgressReporter;
            }
            var stopwatch = Stopwatch.StartNew();
            if (IsShutdownRequested)
            {
                deferredRankingRefreshLastCompletedVersion = requestVersion;
                deferredRankingRefreshRunning = false;
                RankingRefreshCompletedVersion = requestVersion;
                RankingRefreshRunning = false;
                LogInstallPerformance("ranking_refresh_deferred skipped version=" + requestVersion + " reason=shutdown_requested");
                ReportStartupBackgroundTask("ranking_refresh_deferred", "skipped", stopwatch.ElapsedMilliseconds, failed: false, detail: "shutdown_requested");
                ReportStartupExecutionProgress(progressReporter, "ranking_refresh_deferred", requestVersion, running: false);
                lock (lockDeferredRankingRefresh)
                {
                    if (requestVersion == deferredRankingRefreshRequestedVersion)
                    {
                        deferredRankingRefreshProgressReporter = null;
                    }
                }
                return;
            }
            ReportStartupBackgroundTask("ranking_refresh_deferred", "start", 0L, failed: false, detail: "version=" + requestVersion);
            ReportStartupExecutionProgress(progressReporter, "ranking_refresh_deferred", requestVersion, running: true);
            try
            {
                LogInstallPerformance("ranking_refresh_deferred run version=" + requestVersion);
                RankingRefreshRunResult result = RunDeferredRankingRefresh(requestVersion);
                stopwatch.Stop();
                LogInstallPerformance("ranking_refresh_deferred done version=" + requestVersion
                    + " irScoreMs=" + result.IrScoreMs
                    + " irScoreSkipped=" + result.IrScoreSkipped
                    + " irScoreSkipReason=" + result.IrScoreSkipReason
                    + " irScoreXmlFetchMs=" + result.IrScoreXmlFetchMs
                    + " irScoreXmlParseMs=" + result.IrScoreXmlParseMs
                    + " irScoreDigestMs=" + result.IrScoreDigestMs
                    + " irScoreDbLoadMs=" + result.IrScoreDbLoadMs
                    + " irScoreDbLockWaitMs=" + result.IrScoreDbLockWaitMs
                    + " irScoreDbReplaceMs=" + result.IrScoreDbReplaceMs
                    + " irScoreMergeMs=" + result.IrScoreMergeMs
                    + " irScoreParsedRows=" + result.IrScoreParsedRows
                    + " irScoreLoadedRows=" + result.IrScoreLoadedRows
                    + " irScoreMetadataUpdated=" + result.IrScoreMetadataUpdated
                    + " cacheMs=" + result.CacheMs
                    + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                ReportStartupBackgroundTask("ranking_refresh_deferred", result.IrScoreFailed ? "unavailable" : "done", stopwatch.ElapsedMilliseconds, failed: result.IrScoreFailed, detail: result.IrScoreFailed ? result.IrScoreSkipReason : null);
            }
            catch (OperationCanceledException)
            {
                stopwatch.Stop();
                LogInstallPerformance("ranking_refresh_deferred cancelled version=" + requestVersion + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                ReportStartupBackgroundTask("ranking_refresh_deferred", "cancelled", stopwatch.ElapsedMilliseconds, failed: false);
            }
            catch (OutOfMemoryException ex)
            {
                Environment.FailFast("順位更新中にメモリが不足しました。", ex);
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                LogInstallPerformance("ranking_refresh_deferred failed version=" + requestVersion + " elapsedMs=" + stopwatch.ElapsedMilliseconds + " message=" + ex.Message);
                ReportStartupBackgroundTask("ranking_refresh_deferred", "failed", stopwatch.ElapsedMilliseconds, failed: true, detail: ex.Message);
            }
            finally
            {
                ReportStartupExecutionProgress(progressReporter, "ranking_refresh_deferred", requestVersion, running: false);
            }
            bool shouldStop = false;
            bool markRunningFalse = false;
            lock (lockDeferredRankingRefresh)
            {
                deferredRankingRefreshLastCompletedVersion = requestVersion;
                if (requestVersion == deferredRankingRefreshRequestedVersion)
                {
                    deferredRankingRefreshProgressReporter = null;
                    deferredRankingRefreshRunning = false;
                    shouldStop = true;
                    markRunningFalse = true;
                }
            }
            RankingRefreshCompletedVersion = requestVersion;
            if (markRunningFalse)
            {
                RankingRefreshRunning = false;
            }
            if (shouldStop)
            {
                return;
            }
        }
    }

    /// <summary>
    /// スコア索引の準備を完了します。表示時に現在のハッシュで解決するため、譜面ごとの付着は不要です。
    /// </summary>
    /// <param name="requestVersion">処理対象の要求版数。</param>
    private void RunDeferredScoreHydration(int requestVersion)
    {
        if (IsDeferredScoreHydrationRequestSuperseded(requestVersion))
        {
            throw new OperationCanceledException();
        }
        GetScoreSnapshotForLookup(allowOnDemandBuild: true);
    }

    /// <summary>
    /// 現在の deferred score hydration 要求が新しい要求で上書きされたかどうかを返します。
    /// </summary>
    /// <param name="requestVersion">確認対象の版数。</param>
    /// <returns>新しい要求が存在する場合は <see langword="true"/>。</returns>
    private bool IsDeferredScoreHydrationRequestSuperseded(int requestVersion)
    {
        if (IsShutdownRequested)
        {
            return true;
        }
        lock (lockDeferredScoreHydration)
        {
            return requestVersion != deferredScoreHydrationRequestedVersion;
        }
    }

    /// <summary>
    /// 最新の ranking refresh 要求を実行し、score snapshot を更新します。
    /// </summary>
    private sealed class RankingRefreshRunResult
    {
        public long IrScoreMs { get; set; }

        public long IrScoreXmlFetchMs { get; set; }

        public long IrScoreXmlParseMs { get; set; }

        public long IrScoreDigestMs { get; set; }

        public long IrScoreDbLoadMs { get; set; }

        public long IrScoreDbLockWaitMs { get; set; }

        public long IrScoreDbReplaceMs { get; set; }

        public long IrScoreMergeMs { get; set; }

        public int IrScoreParsedRows { get; set; }

        public int IrScoreLoadedRows { get; set; }

        public bool IrScoreSkipped { get; set; }

        public bool IrScoreFailed { get; set; }

        public string IrScoreSkipReason { get; set; } = "unavailable";

        public bool IrScoreMetadataUpdated { get; set; }

        public long CacheMs { get; set; }
    }

    /// <summary>本人IRの取得・DB読取り失敗は採用せず報告し、独立した順位キャッシュ更新は継続します。</summary>
    private RankingRefreshRunResult RunDeferredRankingRefresh(int requestVersion)
    {
        var result = new RankingRefreshRunResult();
        if (activeScoreSource != ActiveScoreSource.Lr2 || lr2ScoreDBPath == null || LR2ID == 0)
        {
            return result;
        }
        RankingDownloadContext rankingContext = CaptureRankingDownloadContext();
        var irScoreStopwatch = Stopwatch.StartNew();
        BmsLibraryOptionsSnapshot optionsSnapshot = CurrentOptionsSnapshot;
        StartupRankingRefreshWorkPlan workPlan = StartupRankingRefreshPolicy.CreateWorkPlan(optionsSnapshot);
        if (workPlan.RefreshIrScore)
        {
            IrScorePrefetchResult fetched = irService.PrefetchIrScoreTableWithMetrics(
                rankingContext.Lr2Id, irClient, lr2IRScoreRegex, irScoreShutdownCancellation.Token);
            irScoreShutdownCancellation.Token.ThrowIfCancellationRequested();
            IrScoreTableUpdateResult irScoreUpdateResult;
            Action publishScores = null;
            using (IDisposable lease = OperationAdmission.EnterAcceptedBackgroundAsync(irScoreShutdownCancellation.Token).GetAwaiter().GetResult())
            {
                irScoreShutdownCancellation.Token.ThrowIfCancellationRequested();
                EnsureCurrentRankingDownloadContext(rankingContext);
                if (IsDeferredRankingRefreshRequestSuperseded(requestVersion)) { throw new OperationCanceledException(); }
                irScoreUpdateResult = irService.CommitPreparedIrScoreTableWithMetrics(rankingContext.Lr2Id, dbGateway, fetched, irScoreShutdownCancellation.Token);
                if (irScoreUpdateResult.Succeeded)
                {
                    publishScores = ApplyIrScoresUnderAdmission(irScoreUpdateResult.ScoreTable, true, rankingContext);
                }
            }
            if (publishScores != null)
            {
                uiScheduler.Invoke(publishScores);
            }
            result.IrScoreXmlFetchMs = irScoreUpdateResult.XmlFetchMs;
            result.IrScoreXmlParseMs = irScoreUpdateResult.XmlParseMs;
            result.IrScoreDigestMs = irScoreUpdateResult.DigestMs;
            result.IrScoreDbLoadMs = irScoreUpdateResult.DbLoadMs;
            result.IrScoreDbLockWaitMs = irScoreUpdateResult.DbLockWaitMs;
            result.IrScoreDbReplaceMs = irScoreUpdateResult.DbReplaceMs;
            result.IrScoreParsedRows = irScoreUpdateResult.ParsedRows;
            result.IrScoreLoadedRows = irScoreUpdateResult.LoadedRows;
            result.IrScoreSkipped = irScoreUpdateResult.Skipped;
            result.IrScoreSkipReason = irScoreUpdateResult.SkipReason ?? "unavailable";
            result.IrScoreMetadataUpdated = irScoreUpdateResult.MetadataUpdated;
            result.IrScoreFailed = !irScoreUpdateResult.Succeeded;
            irScoreShutdownCancellation.Token.ThrowIfCancellationRequested();
            if (IsDeferredRankingRefreshRequestSuperseded(requestVersion))
            {
                throw new OperationCanceledException();
            }
        }
        else
        {
            result.IrScoreSkipped = true;
            result.IrScoreSkipReason = "disabled";
        }
        irScoreStopwatch.Stop();
        result.IrScoreMs = irScoreStopwatch.ElapsedMilliseconds;
        if (IsDeferredRankingRefreshRequestSuperseded(requestVersion))
        {
            throw new OperationCanceledException();
        }
        if (workPlan.RefreshRankingCache)
        {
            var cacheStopwatch = Stopwatch.StartNew();
            setRankingScore(rankingContext);
            cacheStopwatch.Stop();
            result.CacheMs = cacheStopwatch.ElapsedMilliseconds;
        }
        else
        {
            LogInstallPerformance("ranking_cache_refresh skipped reason=disabled");
        }
        return result;
    }

    /// <summary>
    /// 現在の deferred ranking refresh 要求が新しい要求で上書きされたかどうかを返します。
    /// </summary>
    /// <param name="requestVersion">確認対象の版数。</param>
    /// <returns>新しい要求が存在する場合は <see langword="true"/>。</returns>
    private bool IsDeferredRankingRefreshRequestSuperseded(int requestVersion)
    {
        if (IsShutdownRequested)
        {
            return true;
        }
        lock (lockDeferredRankingRefresh)
        {
            return requestVersion != deferredRankingRefreshRequestedVersion;
        }
    }

    private IReadOnlyList<string> GetAvailableSearchRoots(BmsLibraryOptionsSnapshot options)
        => options.OperationModeLR2DB
            ? (options.Lr2Input ?? throw new InvalidOperationException("LR2 root registration owner is unavailable.")).CaptureExistingSearchRoots()
            : options.StandaloneBmsRootPaths;

    private List<string> getBMSDirectories()
    {
        return getBMSDirectories(out _);
    }

    private LibraryDirectoryPreflightRequest CaptureDirectoryPreflightRequest(
        BmsLibraryOptionsSnapshot options)
    {
        Lr2SearchRootSnapshot snapshot = lr2SearchRootSnapshotOwner.CaptureForUpdate(options);
        return directoryPreflightService.CreateRequest(
            snapshot.RequestedRoots,
            snapshot.Roots,
            options);
    }

    private static BmsSearchRootNormalizationSnapshot CreateUpdateRootNormalizationSnapshot(
        LibraryDirectoryPreflightRequest request,
        BmsLibraryOptionsSnapshot options)
    {
        HashSet<string> configuredOutputBases = new(StringComparer.OrdinalIgnoreCase);
        if (options?.OperationModeLR2DB == true)
        {
            if (!string.IsNullOrWhiteSpace(options.LR2CustomFolderOutputBaseDir))
            {
                configuredOutputBases.Add(options.LR2CustomFolderOutputBaseDir);
            }
            foreach (string path in options.LR2CustomFolderAdditionalOutputBaseDirs ?? [])
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    configuredOutputBases.Add(path);
                }
            }
            if (!string.IsNullOrWhiteSpace(options.LR2CustomFolderOutputBaseDirRootType))
            {
                configuredOutputBases.Add(options.LR2CustomFolderOutputBaseDirRootType);
            }
        }
        return new BmsSearchRootNormalizationSnapshot
        {
            RequestedRootCount = request?.BmsRootDirectories.Count ?? 0,
            ExistingRootCount = request?.BmsRootDirectories.Count ?? 0,
            ExcludedCustomOutputRootCount = Math.Max(
                0,
                (request?.BmsRootDirectories.Count ?? 0) - (request?.ScanRootDirectories.Count ?? 0)),
            RootCount = request?.ScanRootDirectories.Count ?? 0,
            ConfiguredCustomOutputRootCount = configuredOutputBases.Count
        };
    }

    private List<string> getBMSDirectories(out BmsSearchRootNormalizationSnapshot normalizationSnapshot)
    {
        Lr2SearchRootSnapshot snapshot = lr2SynchronizationOwner.CaptureBmsDirectories();
        normalizationSnapshot = new BmsSearchRootNormalizationSnapshot
        {
            RequestedRootCount = snapshot.RequestedRootCount,
            ExistingRootCount = snapshot.ExistingRootCount,
            ExcludedCustomOutputRootCount = snapshot.ExcludedCustomOutputRootCount,
            RootCount = snapshot.Roots.Count,
            ConfiguredCustomOutputRootCount = snapshot.ConfiguredCustomOutputRootCount
        };
        return [.. snapshot.Roots];
    }

    private void LogBmsSearchRootNormalization(
        string reason,
        BmsLibraryOptionsSnapshot options,
        BmsSearchRootNormalizationSnapshot normalization,
        IReadOnlyCollection<string> roots)
    {
        normalization ??= new BmsSearchRootNormalizationSnapshot
        {
            RootCount = roots?.Count ?? 0
        };
        int lr2FolderDiscoveryRootCount = options?.OperationModeLR2DB == true
                ? CreateLr2SongDbSyncLr2FolderDiscoveryDirectories(roots ?? [], options).Count
                : 0;
        LogInstallPerformance("bms_search_root_normalization"
            + " reason=" + (reason ?? "unknown")
            + " requestedRoots=" + normalization.RequestedRootCount
            + " existingRoots=" + normalization.ExistingRootCount
            + " chartResourceRoots=" + normalization.RootCount
            + " rootPaths=" + string.Join(" | ", roots ?? [])
            + " extensions=" + string.Join(",", ChartDirectoryScanBuilder.ChartExtensions)
            + " exclusionKind=configured_custom_output_root exclusionCount=" + normalization.ExcludedCustomOutputRootCount
            + " configuredCustomOutputRoots=" + normalization.ConfiguredCustomOutputRootCount
            + " excludedCustomOutputRoots=" + normalization.ExcludedCustomOutputRootCount
            + " lr2FolderDiscoveryRoots=" + lr2FolderDiscoveryRootCount);
    }

    private sealed class BmsSearchRootNormalizationSnapshot
    {
        public int RequestedRootCount { get; set; }

        public int ExistingRootCount { get; set; }

        public int RootCount { get; set; }

        public int ConfiguredCustomOutputRootCount { get; set; }

        public int ExcludedCustomOutputRootCount { get; set; }
    }

    internal OwnedChartHashIndexVersionedSnapshot GetOwnedChartHashIndexSnapshot()
    {
        return GetOwnedChartHashIndexSnapshot(CancellationToken.None);
    }

    internal OwnedChartHashIndexVersionedSnapshot GetOwnedChartHashIndexSnapshot(CancellationToken cancellationToken)
    {
        return catalogOwnedCollectionOwner.GetHashIndexSnapshot(
            cancellationToken,
            out _,
            out _);
    }

    /// <summary>
    /// owned hash root の実格納処理を観測する内部 hook を設定します。
    /// 通常運用では未設定で、テストが cold build と局所更新の仕事量を確認する場合だけ使用します。
    /// </summary>
    internal Action<string> OwnedChartHashIndexStoreWorkObserver
    {
        get => catalogOwnedCollectionOwner.StoreWorkObserver;
        set => catalogOwnedCollectionOwner.StoreWorkObserver = value;
    }

    /// <summary>
    /// playlist resolve root の実格納処理を観測する内部 hook です。
    /// 通常運用では未設定で、cold build と局所差分更新の列挙範囲をテストで確認する場合だけ使用します。
    /// </summary>
    internal Action<string> PlaylistLibraryResolveIndexStoreWorkObserver
    {
        get => catalogOwnedCollectionOwner.PlaylistLibraryResolveIndexStoreWorkObserver;
        set => catalogOwnedCollectionOwner.PlaylistLibraryResolveIndexStoreWorkObserver = value;
    }

    /// <summary>
    /// installed lookup root の実格納処理を観測する内部 hook です。
    /// 通常運用では未設定で、cold build と局所差分更新の列挙範囲をテストで確認する場合だけ使用します。
    /// </summary>
    internal Action<string> InstalledChartLookupStoreWorkObserver
    {
        get => catalogOwnedCollectionOwner.InstalledChartLookupStoreWorkObserver;
        set => catalogOwnedCollectionOwner.InstalledChartLookupStoreWorkObserver = value;
    }

    internal OwnedHashIndexWarmupResult WarmOwnedChartHashIndexSnapshot(string reason)
    {
        var stopwatch = Stopwatch.StartNew();
        OwnedChartHashIndexVersionedSnapshot snapshot = catalogOwnedCollectionOwner.GetHashIndexSnapshot(
            CancellationToken.None,
            out bool cacheHit,
            out int staleRetryCount);
        stopwatch.Stop();
        var result = new OwnedHashIndexWarmupResult
        {
            IndexName = "catalog_owned_hash",
            Status = cacheHit ? "cached" : "built",
            ElapsedMs = stopwatch.ElapsedMilliseconds,
            Md5Count = snapshot?.Md5Count ?? 0,
            Sha256Count = snapshot?.Sha256Count ?? 0,
            SnapshotVersion = snapshot?.Version ?? 0,
            InvalidationVersion = snapshot?.InvalidationVersion ?? 0,
            CatalogRevision = snapshot?.CatalogRevision ?? 0,
            StaleRetryCount = staleRetryCount
        };
        LogInstallPerformance("owned_adjacent_index_warmup index=" + result.IndexName
            + " reason=" + (reason ?? string.Empty)
            + " status=" + result.Status
            + " elapsedMs=" + result.ElapsedMs
            + " md5Hashes=" + result.Md5Count
            + " sha256Hashes=" + result.Sha256Count
            + " snapshotVersion=" + result.SnapshotVersion
            + " invalidationVersion=" + result.InvalidationVersion
            + " catalogRevision=" + result.CatalogRevision
            + " staleRetries=" + result.StaleRetryCount);
        return result;
    }

    /// <summary>
    /// playlist detail の entry hash 解決に使う owned collection 隣接 index を返します。
    /// 初回要求時に構築し、所持譜面や digest / path の差分を適用済みなら同じrootを再利用します。
    /// full replacementまたはfacts不足の場合だけ次回要求時に再構築します。
    /// 構築と currentness 判定は catalog owner が保持する source version 境界で行います。
    /// </summary>
    /// <param name="cancellationToken">構築中の cancellation token。</param>
    /// <param name="cacheHit">既存 snapshot を再利用した場合は true。</param>
    /// <param name="staleRetryCount">build 中の mutation により作り直した回数。</param>
    /// <returns>playlist detail 用 resolve index。</returns>
    internal PlaylistLibraryResolveIndexSnapshot GetPlaylistLibraryResolveIndexSnapshot(
        CancellationToken cancellationToken,
        out bool cacheHit,
        out int staleRetryCount)
    {
        return catalogOwnedCollectionOwner.GetPlaylistLibraryResolveIndexSnapshot(
            cancellationToken,
            out cacheHit,
            out staleRetryCount);
    }

    internal PlayHistoryProjectionIndex CreatePlayHistoryProjectionIndex(
        IEnumerable<Lr2PlayHistoryRecord> records,
        CancellationToken cancellationToken,
        out bool cacheHit,
        out int staleRetryCount)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<string> md5s = [.. (records ?? [])
            .Select(record => record?.hash)
            .Where(hash => !string.IsNullOrWhiteSpace(hash))
            .Select(hash => hash.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        return CreatePlayHistoryProjectionIndex(md5s, [], cancellationToken, out cacheHit, out staleRetryCount);
    }

    internal PlayHistoryProjectionIndex CreateBeatorajaPlayHistoryProjectionIndex(
        IEnumerable<BeatorajaPlayHistoryRecord> records,
        CancellationToken cancellationToken,
        out bool cacheHit,
        out int staleRetryCount)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<string> sha256s = [.. (records ?? [])
            .Select(record => record?.sha256)
            .Where(hash => !string.IsNullOrWhiteSpace(hash))
            .Select(hash => hash.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        return CreatePlayHistoryProjectionIndex([], sha256s, cancellationToken, out cacheHit, out staleRetryCount);
    }

    private PlayHistoryProjectionIndex CreatePlayHistoryProjectionIndex(
        IReadOnlyList<string> md5s,
        IReadOnlyList<string> sha256s,
        CancellationToken cancellationToken,
        out bool cacheHit,
        out int staleRetryCount)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PlaylistLibraryResolveIndexSnapshot resolveIndex = GetPlaylistLibraryResolveIndexSnapshot(
            cancellationToken,
            out cacheHit,
            out staleRetryCount);
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyDictionary<string, string> sha256ByMd5 = dbGateway.LoadChartDigestMapByMd5(md5s);
        cancellationToken.ThrowIfCancellationRequested();
        Func<string, string, BeMusicSeeker.Models.ChartDetails> chartInfoResolver = CreatePlayHistoryChartInfoResolver(
            md5s,
            sha256s,
            sha256ByMd5,
            resolveIndex,
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return PlayHistoryProjectionIndex.Create(
            resolveIndex,
            sha256ByMd5,
            GetPlaylistReferenceDisplay,
            chartInfoResolver,
            CapturePlaylistCatalogReadSnapshot((md5s ?? []).Select(hash => new PlaylistEntryLookupKey(PlaylistEntryLookupKeyKind.Md5, hash))
                .Concat((sha256s ?? []).Select(hash => new PlaylistEntryLookupKey(PlaylistEntryLookupKeyKind.Sha256, hash))), cancellationToken));
    }

    private Func<string, string, BeMusicSeeker.Models.ChartDetails> CreatePlayHistoryChartInfoResolver(
        IReadOnlyList<string> md5s,
        IReadOnlyList<string> sourceSha256s,
        IReadOnlyDictionary<string, string> sha256ByMd5,
        PlaylistLibraryResolveIndexSnapshot resolveIndex,
        CancellationToken cancellationToken)
    {
        List<string> sha256s = [.. (sha256ByMd5?.Values ?? Enumerable.Empty<string>())
            .Where(sha256 => !string.IsNullOrWhiteSpace(sha256))
            .Select(sha256 => sha256.Trim())];
        sha256s.AddRange((sourceSha256s ?? [])
            .Where(sha256 => !string.IsNullOrWhiteSpace(sha256))
            .Select(sha256 => sha256.Trim()));
        foreach (string md5 in md5s ?? Array.Empty<string>())
        {
            LibraryChartRef chartRef = resolveIndex?.ResolveChartForPlaylistHash(md5, null);
            if (!string.IsNullOrWhiteSpace(chartRef?.Sha256))
            {
                sha256s.Add(chartRef.Sha256.Trim());
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<string, BeMusicSeeker.Models.ChartDetails> chartInfoBySha256 = LoadChartInfosBySha256(sha256s);
        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<string, BeMusicSeeker.Models.ChartDetails> chartInfoByMd5 = LoadChartInfosByMd5(md5s);
        return (sha256, md5) =>
        {
            if (!string.IsNullOrWhiteSpace(sha256)
                && chartInfoBySha256.TryGetValue(sha256.Trim(), out BeMusicSeeker.Models.ChartDetails bySha256))
            {
                return bySha256;
            }
            if (!string.IsNullOrWhiteSpace(md5)
                && chartInfoByMd5.TryGetValue(md5.Trim(), out BeMusicSeeker.Models.ChartDetails byMd5))
            {
                return byMd5;
            }
            return null;
        };
    }

    internal PlaylistLibraryResolveIndexRuntimeState GetPlaylistLibraryResolveIndexRuntimeState()
    {
        (
            bool isCached,
            int snapshotVersion,
            long buildElapsedMs,
            int invalidationVersion,
            int catalogRevision) state =
            catalogOwnedCollectionOwner.GetPlaylistLibraryResolveIndexRuntimeState();
        return new PlaylistLibraryResolveIndexRuntimeState
        {
            IsCached = state.isCached,
            SnapshotVersion = state.snapshotVersion,
            BuildElapsedMs = state.buildElapsedMs,
            InvalidationVersion = state.invalidationVersion,
            CatalogRevision = state.catalogRevision
        };
    }

    /// <summary>
    /// 所持譜面の現在値から、プレイリスト未所持行の本体候補を引く派生索引を、構築済みでなければ一度だけ構築して設置します。
    /// 取消されたら未構築のまま例外で終わります。通常の局所確定では構築せず、構築済みの索引へ差分だけを反映します。
    /// </summary>
    internal BaseCandidateIndexPrepareResult PrepareBaseCandidateIndex(CancellationToken cancellationToken, int? maxDegreeOfParallelism = null)
        => catalogOwnedCollectionOwner.PrepareBaseCandidateIndex(cancellationToken, maxDegreeOfParallelism);

    /// <summary>
    /// 現在の本体候補の索引への参照です。未構築（全置換の直後を含む）では null で、読取りは構築を起こさず排他も取りません。
    /// 索引は不変なので、取得した参照は後の更新の影響を受けません。
    /// </summary>
    internal CatalogBaseCandidateIndex BaseCandidateIndex => catalogOwnedCollectionOwner.BaseCandidateIndex;

    /// <summary>
    /// 項目の題名・作者の比較キーから、その曲の本体を持つと推定できる所持フォルダを最大5件返します。
    /// 排他を取らず、未構築なら空です。
    /// </summary>
    internal IReadOnlyList<BaseCandidate> FindBaseCandidates(string titleKey, string artistKey)
        => catalogOwnedCollectionOwner.FindBaseCandidates(titleKey, artistKey);

    private List<ChartFile> CreateOwnedChartInfoFullBackfillTargetSnapshot()
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreateSnapshot(
                includeWarningSnapshot: false,
                includeScoreSnapshot: false);
        }
    }

    /// <summary>
    /// Creates a read-only owned chart snapshot for diagnostics and tests that need the same surface as chart-info backfill.
    /// </summary>
    /// <returns>The owned chart snapshot.</returns>
    internal List<ChartFile> CreateOwnedChartInfoFullBackfillTargetSnapshotForDiagnostics()
    {
        return CreateOwnedChartInfoFullBackfillTargetSnapshot();
    }

    /// <summary>
    /// Creates a read-only owned chart snapshot after applying install-destination runtime overlays.
    /// </summary>
    /// <returns>The overlaid owned chart snapshot.</returns>
    internal List<ChartFile> CreateOwnedChartInfoFullBackfillTargetSnapshotWithInstallDestinationOverlayForDiagnostics()
    {
        return installDestinationStateOwner.OverlayRuntimeStates(CreateOwnedChartInfoFullBackfillTargetSnapshot());
    }

    private ILibraryChartCanonicalLookup CreateOwnedCanonicalChartLookupUnsafe()
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreateCanonicalChartLookupSnapshot();
        }
    }

    private List<LibraryChartRef> CreateOwnedRealPathChartRefsUnsafe(string directoryPath)
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreateLibraryChartRefsUnderRealPath(directoryPath);
        }
    }

    /// <summary>
    /// folder / merge 操作で使う real path directory view を readiness 外で温めます。
    /// </summary>
    /// <param name="reason">warmup を要求した理由。</param>
    /// <returns>warmup 結果。</returns>
    internal OwnedAdjacentIndexWarmupResult WarmOwnedRealPathDirectoryView(string reason)
    {
        var stopwatch = Stopwatch.StartNew();
        string status;
        LibraryChartRefIndexSnapshot snapshot;
        int ownedVersion;
        using (rwlockBMSFiles.GetReaderGuard())
        {

            lock (lockOwnedChartCollection)
            {
                status = catalogOwnedCollectionOwner.Collection.IsLibraryChartRefIndexSnapshotInitialized ? "cached" : "built";
                snapshot = catalogOwnedCollectionOwner.Collection.CreateLibraryChartRefIndexSnapshot();
                ownedVersion = CatalogRevision;
            }
        }
        stopwatch.Stop();
        LibraryChartRefIndexBmsQueryDiagnostics queryDiagnostics =
            snapshot?.CaptureBmsQueryDiagnostics() ?? LibraryChartRefIndexBmsQueryDiagnostics.Empty;
        var result = new OwnedAdjacentIndexWarmupResult
        {
            IndexName = "real_path",
            Status = status,
            ElapsedMs = stopwatch.ElapsedMilliseconds,
            ChartRefCount = snapshot?.ChartRefCount ?? 0,
            DirectDirectoryCount = snapshot?.DirectDirectoryCount ?? 0,
            SubtreeDirectoryCount = snapshot?.SubtreeDirectoryCount ?? 0,
            CatalogRevision = ownedVersion,
            BmsCountQueryCount = queryDiagnostics.SubtreeCountQueryCount,
            BmsRangeQueryCount = queryDiagnostics.RangeQueryCount,
            BmsRangeVisitedReferenceCount = queryDiagnostics.RangeVisitedReferenceCount,
            BmsRangeReturnedPathCount = queryDiagnostics.RangeReturnedPathCount
        };
        LogInstallPerformance("owned_adjacent_index_warmup index=" + result.IndexName
            + " reason=" + (reason ?? string.Empty)
            + " status=" + result.Status
            + " elapsedMs=" + result.ElapsedMs
            + " chartRefs=" + result.ChartRefCount
            + " directDirs=" + result.DirectDirectoryCount
            + " subtreeDirs=" + result.SubtreeDirectoryCount
            + " catalogRevision=" + result.CatalogRevision);
        return result;
    }

    /// <summary>
    /// folder / merge 操作で使う install destination overlay view を readiness 外で温めます。
    /// </summary>
    /// <param name="reason">warmup を要求した理由。</param>
    /// <returns>warmup 結果。</returns>
    internal OwnedAdjacentIndexWarmupResult WarmInstallDestinationOverlaySnapshot(string reason)
    {
        var stopwatch = Stopwatch.StartNew();
        InstallDestinationOverlayChartRefSnapshot snapshot = installDestinationStateOwner.CreateOverlaySnapshot(out bool wasCached);
        string status = wasCached ? "cached" : "built";
        stopwatch.Stop();
        var result = new OwnedAdjacentIndexWarmupResult
        {
            IndexName = "install_destination_overlay",
            Status = status,
            ElapsedMs = stopwatch.ElapsedMilliseconds,
            ChartRefCount = snapshot?.ChartCount ?? 0,
            DirectoryCount = snapshot?.DirectoryCount ?? 0
        };
        LogInstallPerformance("owned_adjacent_index_warmup index=" + result.IndexName
            + " reason=" + (reason ?? string.Empty)
            + " status=" + result.Status
            + " elapsedMs=" + result.ElapsedMs
            + " chartRefs=" + result.ChartRefCount
            + " directories=" + result.DirectoryCount);
        return result;
    }

    /// <summary>
    /// duplicate merge / install state 判定用の primary md5 lookup を readiness 外で温めます。
    /// full directory lookup は構築しません。
    /// </summary>
    /// <param name="reason">warmup を要求した理由。</param>
    /// <returns>warmup 結果。</returns>
    internal InstalledPrimaryHashWarmupResult WarmInstalledPrimaryHashLookup(string reason)
    {
        var stopwatch = Stopwatch.StartNew();
        bool built = EnsureInstalledPrimaryHashLookupBuiltUnsafe(
            out long buildMs,
            out int bmsCount,
            out int bmsonCount);
        int primaryHashCount = catalogOwnedCollectionOwner.GetInstalledPrimaryHashCount();
        bool fullDirectoryLookupInitialized = libraryMutationOwner.IsInstalledChartLookupIndexInitializedForDiagnostics();
        stopwatch.Stop();
        var result = new InstalledPrimaryHashWarmupResult
        {
            IndexName = "installed_primary_hash",
            Status = built ? "built" : "cached",
            ElapsedMs = stopwatch.ElapsedMilliseconds,
            BuildMs = buildMs,
            PrimaryHashCount = primaryHashCount,
            BmsCount = bmsCount,
            BmsonCount = bmsonCount,
            FullDirectoryLookupInitialized = fullDirectoryLookupInitialized
        };
        LogInstallPerformance("owned_adjacent_index_warmup index=" + result.IndexName
            + " reason=" + (reason ?? string.Empty)
            + " status=" + result.Status
            + " elapsedMs=" + result.ElapsedMs
            + " buildMs=" + result.BuildMs
            + " primaryHashes=" + result.PrimaryHashCount
            + " files=" + result.BmsCount
            + " bmson=" + result.BmsonCount
            + " rows=" + (result.BmsCount + result.BmsonCount)
            + " fullDirectoryLookupInitialized=" + result.FullDirectoryLookupInitialized);
        return result;
    }

    /// <summary>必要な所持参照の現在値とカタログ版を一括捕捉します。退役tokenを別項目へ救済しません。</summary>
    internal CatalogReadSnapshot CaptureCatalogReadSnapshot(IEnumerable<LibraryChartRef> references)
        => catalogOwnedCollectionOwner.CaptureReadSnapshot(references);

    /// <summary>候補解決と必要項目の現在値を同じ読取り区間で捕捉します。</summary>
    internal CatalogReadSnapshot CapturePlaylistCatalogReadSnapshot(IEnumerable<PlaylistEntryLookupKey> keys, CancellationToken cancellationToken = default)
        => catalogOwnedCollectionOwner.CapturePlaylistReadSnapshot(keys, cancellationToken);

    internal bool HasOwnedChartUnderRealPath(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        using (rwlockBMSFiles.GetReaderGuard())
        {

            lock (lockOwnedChartCollection)
            {
                return catalogOwnedCollectionOwner.Collection.CountLibraryChartRefsUnderRealPath(directoryPath) > 0;
            }
        }
    }

    private List<string> CreateOwnedRealPathChartDirectoriesUnsafe(string directoryPath)
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreateChartDirectoriesUnderRealPath(directoryPath);
        }
    }

    /// <summary>
    /// optional ref indexを構築せず、owned collectionのexact path索引からcanonical順の既存refを取得します。
    /// </summary>
    /// <param name="paths">照合するexact path。</param>
    /// <param name="chartRefs">一致した現在owner ref。</param>
    /// <returns>owned collectionが初期化済みで取得できた場合はtrue。</returns>
    private bool TryCreateOwnedCanonicalChartRefsForPathsUnsafe(
        IEnumerable<string> paths,
        out List<LibraryChartRef> chartRefs)
    {
        lock (lockOwnedChartCollection)
        {
            chartRefs = catalogOwnedCollectionOwner.Collection.CreateLibraryChartRefsForCanonicalPaths(paths);
            return true;
        }
    }

    private List<ChartFile> CreateOwnedDirectChildChartFilesUnsafe(
        IEnumerable<string> directoryPaths,
        bool includeWarningSnapshot,
        bool includeResourceReferences)
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreateSnapshotForDirectChildDirectories(
                directoryPaths,
                includeWarningSnapshot: includeWarningSnapshot,
                includeResourceReferences: includeResourceReferences,
                includeScoreSnapshot: false);
        }
    }

    private List<ChartFile> CreateOwnedChartFilesForMd5HashesUnsafe(
        ISet<string> md5Hashes,
        bool includeWarningSnapshot)
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreateSnapshotForMd5Hashes(
                md5Hashes,
                includeWarningSnapshot: includeWarningSnapshot,
                includeScoreSnapshot: false);
        }
    }

    /// <summary>既存の読取り排他内でBMS現在値を捕捉し、再検査に必要な場合だけ現在の警告も含めます。</summary>
    private List<ChartFile> CreateOwnedBmsChartFilesUnsafe(bool includeWarningSnapshot = false)
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreateBmsSnapshot(
                includeWarningSnapshot: includeWarningSnapshot,
                includeScoreSnapshot: false);
        }
    }

    private OwnedDuplicateChartRowSnapshot CreateOwnedDuplicateChartRowSnapshotUnsafe()
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreateDuplicateChartRowSnapshot();
        }
    }

    private OwnedChartCollectionView CreateOwnedChartCollectionViewUnsafe()
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreateCollectionView();
        }
    }

    /// <summary>通常一覧の所属・基本値・版を同じ読取り排他で捕捉します。全件複製や表示専用の事前整列を行いません。</summary>
    /// <param name="includeBmsonRows">BMSONを含めるか。不要な場合はBMSONを列挙しません。</param>
    internal CatalogChartCollectionSnapshot CaptureNormalLibraryChartSnapshot(bool includeBmsonRows = true)
    {
        using (rwlockBMSFiles.GetReaderGuard())
        {

            return catalogOwnedCollectionOwner.CaptureSnapshot(includeBmsonRows);
        }
    }

    private HashSet<string> CreateOwnedInstallDestinationRuntimeStateKeySnapshotUnsafe()
    {

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.CreateInstallDestinationRuntimeStateKeySnapshot();
        }
    }

    internal HashSet<string> CreateOwnedChartRuntimeStatePrimaryKeySnapshot()
    {
        using (rwlockBMSFiles.GetReaderGuard())
        {

            lock (lockOwnedChartCollection)
            {
                return catalogOwnedCollectionOwner.Collection.CreateChartRuntimeStatePrimaryKeySnapshot();
            }
        }
    }

    private void DispatchWarningPresentationChanged(string reason)
    {
        libraryMutationOwner.DispatchWarningPresentationChanged(reason);
    }

    private void HandleCatalogChartInfoOwnerEvent(CatalogChartInfoOwnerEvent ownerEvent)
    {
        if (ownerEvent == null)
        {
            return;
        }
        switch (ownerEvent.Kind)
        {
            case CatalogChartInfoOwnerEventKind.WarningPresentationChanged:
                libraryMutationOwner.DispatchWarningPresentationChanged(ownerEvent.Reason, ownerEvent.ChangedMd5s, ownerEvent.ChangedSha256s, ownerEvent.ChangedCharts);
                break;
            case CatalogChartInfoOwnerEventKind.StartupMemoryCheckpoint:
                LogStartupMemoryCheckpoint(ownerEvent.CheckpointStage, ownerEvent.CheckpointStatus);
                break;
            case CatalogChartInfoOwnerEventKind.IndexChanged:
                libraryMutationOwner.DispatchWarningPresentationChanged(ownerEvent.Reason, ownerEvent.ChangedMd5s, ownerEvent.ChangedSha256s, ownerEvent.ChangedCharts, basicValuesChanged: ownerEvent.ChangedCharts.Count > 0);
                break;
        }
    }

    private bool EnsureInstalledPrimaryHashLookupBuiltUnsafe(
        out long buildMs,
        out int bmsCount,
        out int bmsonCount,
        Action<string> logOverride = null)
    {
        return catalogOwnedCollectionOwner.EnsureInstalledPrimaryHashLookupBuilt(
            catalogOwnedCollectionOwner,
            out buildMs,
            out bmsCount,
            out bmsonCount,
            logOverride ?? LogInstallPerformance);
    }

    /// <summary>
    /// 現在のインストール済み chart lookup index のスナップショットを取得します。
    /// </summary>
    private InstalledChartLookupIndexSnapshot CreateInstalledChartLookupSnapshotUnsafe()
    {
        return CreateInstalledChartLookupVersionedSnapshotUnsafe().Snapshot;
    }

    private (InstalledChartLookupIndexSnapshot Snapshot, long Generation)
        CreateInstalledChartLookupVersionedSnapshotUnsafe()
    {
        lock (ownedInputSnapshotGate)
        {
            return CreateInstalledChartLookupVersionedSnapshotUnderOwnedInputGateUnsafe();
        }
    }

    private (InstalledChartLookupIndexSnapshot Snapshot, long Generation)
        CreateInstalledChartLookupVersionedSnapshotUnderOwnedInputGateUnsafe()
    {
        return catalogOwnedCollectionOwner.CreateInstalledChartLookupVersionedSnapshot(
            catalogOwnedCollectionOwner,
            LogInstallPerformance);
    }

    /// <summary>
    /// Creates a read-only installed chart lookup snapshot for diagnostics and tests.
    /// </summary>
    /// <returns>The installed chart lookup snapshot.</returns>
    internal InstalledChartLookupIndexSnapshot CreateInstalledChartLookupSnapshotForDiagnostics()
    {
        return CreateInstalledChartLookupSnapshotUnsafe();
    }

    private bool ContainsInstalledChartUnsafe(ChartFile chart)
    {
        return catalogOwnedCollectionOwner.ContainsInstalledChart(
            chart,
            catalogOwnedCollectionOwner,
            LogInstallPerformance);
    }

    private HashSet<string> CreateKnownChartDirectorySnapshotUnsafe()
    {
        LibraryResourceIndexSnapshot resourceIndexSnapshot = libraryResourceIndexOwner.CaptureSnapshot();
        var knownChartDirectories = new HashSet<string>((resourceIndexSnapshot.DirectoryLookupCache?.Keys ?? []).Where(path => !string.IsNullOrWhiteSpace(path)), StringComparer.OrdinalIgnoreCase);
        foreach (string directory in CreateInstalledChartKnownDirectorySnapshotUnsafe())
        {
            if (!string.IsNullOrWhiteSpace(directory))
            {
                knownChartDirectories.Add(directory);
            }
        }
        return knownChartDirectories;
    }

    private IReadOnlyCollection<string> CreateInstalledChartKnownDirectorySnapshotUnsafe()
    {
        return catalogOwnedCollectionOwner.CreateInstalledChartKnownDirectorySnapshot(
            catalogOwnedCollectionOwner,
            LogInstallPerformance);
    }

    private List<string> GetDistinctInstalledDirectoriesForChartUnsafe(ChartFile chart)
    {
        return GetDistinctInstalledDirectoriesByPrimaryHashUnsafe(ChartLookupKey.GetPrimaryHash(chart));
    }

    private List<string> GetDistinctInstalledDirectoriesByPrimaryHashUnsafe(string lookupHash)
    {
        return catalogOwnedCollectionOwner.GetDistinctInstalledDirectoriesByPrimaryHash(
            lookupHash,
            catalogOwnedCollectionOwner,
            LogInstallPerformance);
    }

    private IPrimaryHashLookup CreateInstalledChartKeySnapshotExcludingChartsUnsafe(IEnumerable<ChartFile> excluded)
    {
        return CreateInstalledChartKeySnapshotExcludingChartsUnsafe(excluded, null, 0L);
    }

    /// <summary>
    /// Creates a read-only installed primary hash lookup snapshot while excluding the supplied charts.
    /// </summary>
    /// <param name="excluded">Charts to exclude from the returned lookup.</param>
    /// <returns>The primary hash lookup snapshot.</returns>
    internal IPrimaryHashLookup CreateInstalledChartKeySnapshotExcludingChartsForDiagnostics(IEnumerable<ChartFile> excluded)
    {
        return CreateInstalledChartKeySnapshotExcludingChartsUnsafe(excluded);
    }

    private IPrimaryHashLookup CreateInstalledChartKeySnapshotExcludingChartsUnsafe(
        IEnumerable<ChartFile> excluded,
        string reason,
        long operationId)
    {
        return CreateInstalledChartKeySnapshotExcludingChartsUnsafe(
            excluded,
            reason,
            operationId,
            null);
    }

    private IPrimaryHashLookup CreateInstalledChartKeySnapshotExcludingChartsUnsafe(
        IEnumerable<ChartFile> excluded,
        string reason,
        long operationId,
        Action<string> logOverride)
    {
        return catalogOwnedCollectionOwner.CreateInstalledChartKeySnapshotExcludingCharts(
            excluded,
            catalogOwnedCollectionOwner,
            reason,
            operationId,
            logOverride ?? LogInstallPerformance);
    }

    /// <summary>既存writer内でスコアを確定し、受付解放後に実行する表示公開を局所で返します。</summary>
    private Action ApplyIrScoresUnderAdmission(List<LR2IRScore> scoreTable, bool detectUnsentScores, RankingDownloadContext context)
    {
        if (scoreTable == null)
        {
            return () => { };
        }
        PlaylistLibraryResolveIndexSnapshot ownedIndex = GetPlaylistLibraryResolveIndexSnapshot(
            CancellationToken.None, out _, out _);
        using (rwlockBMSScores.GetWriterGuard())
        {
            EnsureCurrentRankingDownloadContext(context);
            using (BMSScore.SuppressPropertyChangedScope())
            {
                BMSScores = irService.UpdateBmsScores(
                    scoreTable, BMSScores, ownedIndex.ContainsBmsMd5, detectUnsentScores);
            }
        }
        return () => RefreshScoreSnapshotFromCurrentScores("update_ir_score_table")();
    }

    /// <summary>未送信状態だけを解除し、実変更の有無を返します。AdoptSavedScoresの最終snapshotへまとめて公開します。</summary>
    private bool ClearScoreUnsentStatus()
    {
        bool changed = false;
        using (rwlockBMSScores.GetWriterGuard())
        using (BMSScore.SuppressPropertyChangedScope())
        {
            foreach (BMSScore score in BMSScores ?? [])
            {
                if (score?.IsLr2IrScoreUnsent == true)
                {
                    score.IsLr2IrScoreUnsent = false;
                    changed = true;
                }
            }
        }
        return changed;
    }

    private IrCacheRefreshResult setRankingScore(RankingDownloadContext context)
    {
        BmsLibraryOptionsSnapshot options = CurrentOptionsSnapshot;
        if (context == null)
        {
            throw new ArgumentNullException(nameof(context));
        }
        LogInstallPerformance("ranking_cache_refresh start lr2Id=" + context.Lr2Id);
        var stopwatch = Stopwatch.StartNew();
        BmsLibraryIrService.IrCacheRefreshPlan preparedPlan =
            irService.PrepareRankingScoresRefreshPlanForLibrary(
                context.Lr2Id,
                context.ScoreDbPath,
                dbGateway,
                options.EstimateOfflineScoreRanking);
        IrCacheRefreshResult result;
        using (IDisposable lease = OperationAdmission.EnterAcceptedBackgroundAsync(irScoreShutdownCancellation.Token).GetAwaiter().GetResult())
        using (rwlockLR2IrDir.GetWriterGuard())
        {
            using (rwlockBMSScores.GetWriterGuard())
            {
                EnsureCurrentRankingDownloadContext(context);
                irScoreShutdownCancellation.Token.ThrowIfCancellationRequested();
                irService.CommitPreparedRankingScoresRefreshPlan(preparedPlan, context.Lr2Id, dbGateway);


                using (BMSScore.SuppressPropertyChangedScope())
                {
                    result = irService.ApplyPreparedRankingScoresRefreshPlanForLibrary(
                        preparedPlan,
                        context.ScoreDbPath,
                        BMSScores,
                        options.EstimateOfflineScoreRanking);
                }

            }
        }
        stopwatch.Stop();
        result.ElapsedMs = stopwatch.ElapsedMilliseconds;
        LogInstallPerformance("ranking_cache_refresh done elapsedMs=" + result.ElapsedMs
            + " dbReadMs=" + result.DbReadMs
            + " irDataDbReadMs=" + result.IrDataDbReadMs
            + " irDataMaterializeMs=" + result.IrDataMaterializeMs
            + " irDataDbLockWaitMs=" + result.IrDataDbLockWaitMs
            + " dbRows=" + result.DbRows
            + " indexBuildMs=" + result.IndexBuildMs
            + " cacheFiles=" + result.CacheFilesScanned
            + " xmlCheckMs=" + result.XmlCheckMs
            + " reloadTargets=" + result.CacheFilesReloaded
            + " xmlReloadMs=" + result.XmlReloadMs
            + " xmlReloadDegree=" + result.XmlReloadDegree
            + " xmlScoresParsed=" + result.XmlScoresParsed
            + " xmlParseFailed=" + result.XmlParseFailedCount
            + " xmlFallbackLoads=" + result.XmlFallbackLoadCount
            + " dbApplyCount=" + result.DbFallbackAppliedCount
            + " xmlApplyCount=" + result.XmlAppliedCount
            + " upsertRows=" + result.IrDataUpsertCount
            + " upsertMs=" + result.UpsertMs
            + " bulkInsertUsed=" + result.BulkInsertUsed
            + " offlineEstimateXmlLoads=" + result.OfflineEstimateXmlLoadCount);
        uiScheduler.Invoke(() => RefreshScoreSnapshotFromCurrentScores("refresh_ranking_cache")());
        return result;
    }

    private RankingDownloadContext CaptureRankingDownloadContext()
    {
        using (rwlockBMSScores.GetReaderGuard())
        {
            if (activeScoreSource != ActiveScoreSource.Lr2
                || lr2ScoreDBPath == null
                || LR2ID == 0)
            {
                throw new InvalidOperationException(Resources.Error_LR2ScoreDBNotConnected);
            }
            return new RankingDownloadContext
            {
                ScoreSourceGeneration = scoreSourceGeneration,
                Lr2Id = LR2ID,
                ScoreDbPath = lr2ScoreDBPath
            };
        }
    }

    private void EnsureCurrentRankingDownloadContext(RankingDownloadContext context)
    {
        if (context == null
            || activeScoreSource != ActiveScoreSource.Lr2
            || scoreSourceGeneration != context.ScoreSourceGeneration
            || LR2ID != context.Lr2Id
            || !string.Equals(
                lr2ScoreDBPath,
                context.ScoreDbPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The LR2 score source changed while ranking cache data was being downloaded.");
        }
    }

    private static List<ChartFile> CreateBmsChartSubsetSnapshot(IEnumerable<ChartFile> charts) =>
        [.. (charts ?? []).Where(chart => chart?.Kind == ChartFileKind.Bms)];

    private static List<ChartFile> NormalizeResourceMaintenanceTargetCharts(IEnumerable<ChartFile> charts)
    {
        return [.. (charts ?? []).Where(chart => chart != null)];
    }

    private static ResourceMaintenanceTargetSet CreateResourceMaintenanceTargetSet(IEnumerable<ChartFile> charts)
    {
        return ResourceMaintenanceTargetSet.ForSubset(NormalizeResourceMaintenanceTargetCharts(charts));
    }

    private ResourceMaintenanceTargetSet CreateFullOwnedResourceMaintenanceTargetSet(string reason)
    {
        var stopwatch = Stopwatch.StartNew();
        int resourceHealthInputVersion = resourceHealthOwner.CurrentInputVersion;

        List<ChartFile> targets;
        OwnedChartCollectionVersionSnapshot storageRowsVersion;
        int catalogRevision;
        lock (lockOwnedChartCollection)
        {
            targets = catalogOwnedCollectionOwner.Collection.CreateFullResourceMaintenanceTargetSnapshot();
            storageRowsVersion = new OwnedChartCollectionVersionSnapshot(catalogOwnedCollectionOwner.CatalogRevision);
            catalogRevision = CatalogRevision;
        }
        LogInstallPerformance("resource_maintenance_target build mode=full"
            + " reason=" + (reason ?? "unknown")
            + " targetCount=" + targets.Count
            + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
        return ResourceMaintenanceTargetSet.ForFullOwned(
            targets,
            resourceHealthInputVersion);
    }

    internal ResourceHealthWarningProjection TryGetCurrentResourceHealthWarningProjection(ChartFile chart)
    {
        return resourceHealthOwner.TryGetCurrentProjection(chart);
    }

    internal ResourceHealthWarningProjection TryGetCurrentResourceHealthWarningProjection(ChartFileKind kind, string path, string md5)
    {
        return resourceHealthOwner.TryGetCurrentProjection(kind, path, md5);
    }

    internal ResourceHealthIndexSnapshot GetResourceHealthIndexSnapshotForView(string reason)
    {
        return libraryMutationOwner.GetResourceHealthIndexSnapshot(reason);
    }

    /// <summary>
    /// installed chart directory lookup が構築済みかを、構築を発生させずに取得します。
    /// </summary>
    internal bool IsInstalledChartLookupIndexInitializedForDiagnostics()
    {
        return libraryMutationOwner.IsInstalledChartLookupIndexInitializedForDiagnostics();
    }

    /// <summary>
    /// installed primary hash lookup が構築済みかを、構築を発生させずに取得します。
    /// </summary>
    internal bool IsInstalledPrimaryHashLookupInitializedForDiagnostics()
    {
        return libraryMutationOwner.IsInstalledPrimaryHashLookupInitializedForDiagnostics();
    }

    internal ResourceHealthIndexSnapshot TryGetCurrentResourceHealthIndexSnapshotForView()
    {
        return resourceHealthOwner.TryGetCurrentSnapshot();
    }

    /// <summary>推定導入に伴う保守を実行し、読込み失敗の案内を延期先へ渡します。テストが成功・失敗の両経路を直接確かめるため内部公開です。</summary>
    internal PendingEstimatedInstallPostGuardResult ApplyEstimatedInstallMaintenanceForDeferredDispatch(
        IEnumerable<ChartFile> charts,
        EstimatedInstallDeferredFeedback deferredFeedback,
        out Action publishAfterGuard,
        IReadOnlySet<string> resourceScanPaths = null)
    {
        return libraryMutationOwner.ApplyEstimatedInstallMaintenanceForDeferredDispatch(
            BuildEstimatedInstallMaintenanceTargets(charts),
            deferredFeedback,
            out publishAfterGuard,
            resourceScanPaths);
    }

    private PendingEstimatedInstallPostGuardResult BuildEstimatedInstallInlineChartInfoForDeferredDispatch(
        string reason,
        IEnumerable<ChartFile> charts,
        EstimatedInstallDeferredFeedback deferredFeedback,
        out Action publishAfterGuard)
    {
        List<ChartFile> targets = [.. (charts ?? []).Where(chart => chart != null)];
        List<Action> ownerPublicationEffects = [];
        ChartInfoInlineBuildResult result = null;
        ExceptionDispatchInfo failure = null;
        using (libraryMutationOwner.BeginOwnedDigestMutationWindow())
        {
            try
            {
                result = catalogChartInfoOwner.BuildInline(
                    reason,
                    targets,
                    ownerPublicationEffects.Add,
                    deferredFeedback.LogInstallPerformance,
                    message => deferredFeedback.LogInstallWarning(null, message));
            }
            catch (Exception exception)
            {
                string displayedMessage = GetDisplayedExceptionMessage(exception).Replace(Environment.NewLine, " | ");
                BmsLibraryOptionsSnapshot options = CurrentOptionsSnapshot;
                ownerPublicationEffects.Add(() =>
                    lr2SynchronizationOwner.MarkLr2SongDbSyncIncompleteAfterSongDbWriteFailure(
                        options,
                        stage: "lr2_song_db_chart_info_inline_upsert_failed",
                        detail: "lr2_song_db_chart_info_inline_upsert_failed: " + displayedMessage,
                        logReason: reason ?? "chart_info_inline_install"));
                deferredFeedback.LogInstallWarning(exception, "lr2_song_db_chart_info_inline_upsert failed"
                    + " reason=" + (reason ?? "chart_info_inline_install")
                    + " exception=" + exception.GetType().Name
                    + " message=" + displayedMessage);
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        }

        publishAfterGuard = () =>
        {
            foreach (Action publishOwnerEffect in ownerPublicationEffects)
            {
                publishOwnerEffect();
            }
        };
        return new PendingEstimatedInstallPostGuardResult(targets.Count, failure);
    }

    private MaintenanceWorkflowResult ApplyCatalogMaintenance(
        IEnumerable<ChartFile> charts,
        MaintenanceEvaluationKind kind = MaintenanceEvaluationKind.MissingInformation,
        Action<MaintenanceWorkflowProgress> progressReporter = null,
        CancellationToken cancellationToken = default,
        ResourceHealthIndexUpdateMode resourceHealthIndexUpdateMode = ResourceHealthIndexUpdateMode.DeltaOnUpdates,
        string resourceHealthMutationReason = null,
        LibraryFileMutationCapability capability = null,
        Action<Action> postLeaseNotificationObserver = null,
        IReadOnlyList<PackageChartEntry> pendingEntries = null,
        MaintenanceReadFailureCollector readFailures = null,
        string assignedEncoding = null)
    {
        if (charts == null)
        {
            return new MaintenanceWorkflowResult();
        }
        LibraryFileMutationLease mutationReservation = TryBeginLr2SongDbSyncBlockedMutation(
            "catalog_maintenance",
            capability: capability);
        if (mutationReservation == null)
        {
            return new MaintenanceWorkflowResult { Canceled = true };
        }
        Action postCommitEffect = null;
        MaintenanceWorkflowResult workflowResult;
        try
        {
            using (mutationReservation)
            {
                ResourceMaintenanceTargetSet maintenanceTargets;
                using (rwlockBMSFiles.GetWriterGuard())
                {
                    maintenanceTargets = CreateResourceMaintenanceTargetSet(charts);
                }
                workflowResult = libraryMutationOwner.ApplyCatalogMaintenanceCore(
                    maintenanceTargets,
                    kind,
                    progressReporter,
                    cancellationToken,
                    resourceHealthIndexUpdateMode,
                    resourceHealthMutationReason,
                    out _,
                    out postCommitEffect,
                    pendingEntries: pendingEntries,
                    readFailures: readFailures,
                    assignedEncoding: assignedEncoding);
            }
        }
        catch
        {
            mutationReservation.Dispose();
            throw;
        }
        if (postLeaseNotificationObserver == null)
        {
            TryInvokePostLeaseNotification(postCommitEffect, "catalog_maintenance_publication_failed");
        }
        else
        {
            postLeaseNotificationObserver(postCommitEffect);
        }
        return workflowResult;
    }

    /// <summary>
    /// Applies install/repair maintenance while the caller owns the file-mutation
    /// lease.  Database work remains inside that lease, but projection,
    /// failure-fact publication, and collection dispatch are deferred until
    /// release so no external callback observes the lease as active.
    /// </summary>
    private MaintenanceWorkflowResult ApplyCatalogMaintenanceUnderExistingReservation(
        IEnumerable<ChartFile> charts,
        MaintenanceEvaluationKind kind,
        string resourceHealthMutationReason,
        Action<Action> postLeaseNotificationObserver,
        MaintenanceReadFailureCollector readFailures = null,
        IReadOnlySet<string> resourceScanPaths = null)
    {
        return libraryMutationOwner.ApplyCatalogMaintenanceUnderExistingReservation(
            charts,
            kind,
            resourceHealthMutationReason,
            postLeaseNotificationObserver,
            readFailures,
            resourceScanPaths);
    }

    private MaintenanceWorkflowResult ApplyOwnedCatalogMaintenance(
        string reason,
        MaintenanceEvaluationKind kind = MaintenanceEvaluationKind.MissingInformation,
        Action<MaintenanceWorkflowProgress> progressReporter = null,
        CancellationToken cancellationToken = default,
        ResourceHealthIndexUpdateMode resourceHealthIndexUpdateMode = ResourceHealthIndexUpdateMode.FullOnUpdates,
        string resourceHealthMutationReason = null, LibraryFileMutationCapability capability = null,
        MaintenanceReadFailureCollector readFailures = null)
    {
        LibraryFileMutationLease mutationReservation = TryBeginLr2SongDbSyncBlockedMutation(
            "owned_catalog_maintenance", capability: capability);
        if (mutationReservation == null)
        {
            return new MaintenanceWorkflowResult { Canceled = true };
        }
        Action postCommitEffect = null;
        MaintenanceWorkflowResult workflowResult;
        using (mutationReservation)
        {
            ResourceMaintenanceTargetSet maintenanceTargets;
            using (rwlockBMSFiles.GetWriterGuard())
            {
                maintenanceTargets = CreateFullOwnedResourceMaintenanceTargetSet(reason);
            }
            workflowResult = libraryMutationOwner.ApplyCatalogMaintenanceCore(
                maintenanceTargets,
                kind,
                progressReporter,
                cancellationToken,
                resourceHealthIndexUpdateMode,
                resourceHealthMutationReason ?? reason,
                out _,
                out postCommitEffect,
                readFailures: readFailures);
        }
        TryInvokePostLeaseNotification(postCommitEffect, "owned_catalog_maintenance_publication_failed");
        return workflowResult;
    }

    private MaintenanceWorkflowResult ApplyOwnedCatalogMaintenanceUnderExistingReservation(
        string reason,
        Action<Action> postLeaseEffectObserver,
        MaintenanceEvaluationKind kind = MaintenanceEvaluationKind.MissingInformation,
        Action<MaintenanceWorkflowProgress> progressReporter = null,
        CancellationToken cancellationToken = default,
        ResourceHealthIndexUpdateMode resourceHealthIndexUpdateMode = ResourceHealthIndexUpdateMode.FullOnUpdates,
        string resourceHealthMutationReason = null,
        MaintenanceReadFailureCollector readFailures = null)
    {
        ArgumentNullException.ThrowIfNull(postLeaseEffectObserver);
        ResourceMaintenanceTargetSet maintenanceTargets;
        using (rwlockBMSFiles.GetWriterGuard())
        {
            maintenanceTargets = CreateFullOwnedResourceMaintenanceTargetSet(reason);
        }
        MaintenanceWorkflowResult workflowResult = libraryMutationOwner.ApplyCatalogMaintenanceCore(
            maintenanceTargets,
            kind,
            progressReporter,
            cancellationToken,
            resourceHealthIndexUpdateMode,
            resourceHealthMutationReason ?? reason,
            out _,
            out Action postCommitEffect,
            readFailures: readFailures);
        postLeaseEffectObserver(postCommitEffect);
        return workflowResult;
    }

    private MaintenanceWorkflowResult ApplyInstallableCatalogMaintenance(
        string reason,
        Action<Action> postLeaseEffectObserver,
        Action<MaintenanceWorkflowProgress> progressReporter = null,
        CancellationToken cancellationToken = default, LibraryFileMutationCapability capability = null,
        MaintenanceReadFailureCollector readFailures = null)
    {
        capability?.Validate(OperationAdmission);
        if (!CanUseHydratedMaintenanceSnapshotForInstallableMaintenance())
        {
            return ApplyOwnedCatalogMaintenanceUnderExistingReservation(
                reason,
                kind: MaintenanceEvaluationKind.MissingInformation,
                progressReporter: progressReporter,
                cancellationToken: cancellationToken,
                resourceHealthIndexUpdateMode: ResourceHealthIndexUpdateMode.FullOnUpdates,
                resourceHealthMutationReason: reason,
                postLeaseEffectObserver: postLeaseEffectObserver,
                readFailures: readFailures);
        }
        ArgumentNullException.ThrowIfNull(postLeaseEffectObserver);
        ResourceMaintenanceTargetSet maintenanceTargets;
        using (rwlockBMSFiles.GetWriterGuard())
        {
            maintenanceTargets = CreatePendingInstallableMaintenanceTargetSetUnsafe(reason);
        }
        MaintenanceWorkflowResult workflowResult = libraryMutationOwner.ApplyCatalogMaintenanceCore(
                maintenanceTargets,
                MaintenanceEvaluationKind.MissingInformation,
                progressReporter,
                cancellationToken,
                ResourceHealthIndexUpdateMode.DeltaOnUpdates,
                reason,
                out _,
                out Action postCommitEffect,
                readFailures: readFailures);
        postLeaseEffectObserver(postCommitEffect);
        return workflowResult;
    }

    private bool CanUseHydratedMaintenanceSnapshotForInstallableMaintenance()
    {
        return catalogMaintenanceOwner?.HydrationReadyForInstallableMaintenance == true;
    }

    private ResourceMaintenanceTargetSet CreatePendingInstallableMaintenanceTargetSetUnsafe(string reason)
    {
        var stopwatch = Stopwatch.StartNew();
        OwnedChartCollectionView ownerView = CreateOwnedChartCollectionViewUnsafe();
        List<ChartFile> targets = [];
        int bmsMissingInfo = 0;
        int bmsMissingEncoding = 0;
        int bmsonMissingInfo = 0;
        foreach (ChartFile chart in ownerView.BmsCharts.Concat(ownerView.BmsonCharts))
        {
            ResourceHealthMaintenanceSnapshot maintenance = chart.ResourceHealthMaintenanceSnapshot;
            bool missingInfo = maintenance?.IsInformationChecked != true;
            bool missingEncoding = chart.Kind == ChartFileKind.Bms && string.IsNullOrWhiteSpace(maintenance?.Encoding);
            if (!missingInfo && !missingEncoding)
            {
                continue;
            }
            targets.Add(chart);
            if (chart.Kind == ChartFileKind.Bms)
            {
                bmsMissingInfo += missingInfo ? 1 : 0;
                bmsMissingEncoding += missingEncoding ? 1 : 0;
            }
            else
            {
                bmsonMissingInfo++;
            }
        }
        stopwatch.Stop();
        LogInstallPerformance("installable_maintenance_target build mode=hydrated_missing"
            + " reason=" + (reason ?? "unknown")
            + " ownerCount=" + ownerView.Count
            + " targetCount=" + targets.Count
            + " bmsMissingInfo=" + bmsMissingInfo
            + " bmsMissingEncoding=" + bmsMissingEncoding
            + " bmsonMissingInfo=" + bmsonMissingInfo
            + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
        return CreateResourceMaintenanceTargetSet(targets);
    }

    /// <summary>
    /// 現在の健全性索引から、リソース不足のある譜面を読取りだけで返します。
    /// 索引が未構築なら、カタログ保存の書込みの終了を待ってから、捕捉済みの所持の値で索引を構築・公開して使います。
    /// </summary>
    /// <param name="isInIgnoredList">trueなら警告無視済みの対象、falseなら有効な対象を返します。</param>
    /// <returns>索引の対象に対応する譜面。保守・DB書込み・ファイル読取りは行いません。</returns>
    internal List<ChartFile> GetChartsNeedResourceFix(bool isInIgnoredList = false)
    {
        ResourceHealthIndexSnapshot currentSnapshot = libraryMutationOwner.GetResourceHealthIndexSnapshot("resource_health_filter");
        return [.. CaptureCatalogReadSnapshot(isInIgnoredList ? currentSnapshot.IgnoredTargets : currentSnapshot.ActiveTargets).Charts.Values];
    }

    /// <summary>
    /// 現在の健全性索引から、WAVの健康度が100%未満で警告を無視していない譜面を読取りだけで返します。
    /// <see cref="GetChartsNeedResourceFix"/> と同じ索引・同じ捕捉済みの保守値を使い、未計算の譜面を評価し直しません。
    /// 索引の有効なwarning対象だけを一度列挙し、所持全体は走査しません。BMSとBMSONの両方を含みます。
    /// </summary>
    /// <returns>索引の対象に対応する譜面。保守・DB書込み・ファイル読取りは行いません。</returns>
    internal List<ChartFile> GetChartsWithWavMissing()
    {
        ResourceHealthIndexSnapshot currentSnapshot = libraryMutationOwner.GetResourceHealthIndexSnapshot("resource_health_filter");
        return [.. CaptureCatalogReadSnapshot(currentSnapshot.GetActiveTargetsWithWarning(ChartWarningKind.ResourceWavMissing)).Charts.Values];
    }

    /// <summary>
    /// 指定された譜面の構成ファイル health を明示的に再計算します。
    /// リソーススキャンとして実ファイルを読み直します。文字コード・修正済み状態・文字メタデータ・無視指定は保持し、文字コードが未判定の所持BMSだけを補完します。
    /// 所持分の必要なDB保存が成功してから結果を反映します。保留だけならDB保存は不要です。
    /// </summary>
    /// <param name="charts">再スキャン対象。</param>
    /// <param name="progressReporter">section 単位の進捗通知。</param>
    /// <param name="cancellationToken">section 境界で確認するキャンセル token。</param>
    /// <param name="pendingEntries">選択した保留項目。現在値を計算入力にし、所持分の必要な保存が成功してから同じ項目へ反映します。保留だけならDB確定を必要としません。</param>
    /// <param name="readFailures">読込み失敗の収集先。保守が例外で終わる場合も、呼出元が集まった失敗を受け取れるように渡します。モデルは表示せず、受付を保持した呼出元が解放後に表示します。</param>
    /// <returns>再スキャン結果。</returns>
    internal MaintenanceWorkflowResult RescanResourceHealthCharts(
        IEnumerable<ChartFile> charts,
        Action<MaintenanceWorkflowProgress> progressReporter = null,
        CancellationToken cancellationToken = default, LibraryFileMutationCapability capability = null,
        IReadOnlyList<PackageChartEntry> pendingEntries = null,
        MaintenanceReadFailureCollector readFailures = null)
    {
        IEnumerable<ChartFile> targets = pendingEntries == null ? charts
            : (charts ?? []).Where(chart => chart?.Token != null)
                .Concat(pendingEntries.Select(entry => entry.Chart).Where(chart => chart.Token == null));
        MaintenanceWorkflowResult result = ApplyCatalogMaintenance(
            targets,
            kind: MaintenanceEvaluationKind.ResourceScan,
            progressReporter: progressReporter,
            cancellationToken: cancellationToken,
            resourceHealthMutationReason: "resource_health_rescan", capability: capability, pendingEntries: pendingEntries,
            readFailures: readFailures);
        return result;
    }

    /// <summary>
    /// 全所持譜面をリソーススキャンとして明示的に再計算します。
    /// 後から追加した BGA などを反映するための重い手動操作です。文字コード・無視指定は保持します。
    /// </summary>
    /// <param name="progressReporter">section 単位の進捗通知。</param>
    /// <param name="cancellationToken">section 境界で確認するキャンセル token。</param>
    /// <param name="capability">親操作が保持する生存L権限。nullは新規非待機受付です。</param>
    /// <param name="readFailures">読込み失敗の収集先。保守が例外で終わる場合も、呼出元が集まった失敗を受け取れるように渡します。モデルは表示しません。</param>
    /// <returns>再スキャン結果。</returns>
    internal MaintenanceWorkflowResult RescanAllOwnedChartMaintenance(
        Action<MaintenanceWorkflowProgress> progressReporter = null,
        CancellationToken cancellationToken = default, LibraryFileMutationCapability capability = null,
        MaintenanceReadFailureCollector readFailures = null)
    {
        MaintenanceWorkflowResult result = ApplyOwnedCatalogMaintenance(
            "manual_rescan_all_owned",
            kind: MaintenanceEvaluationKind.ResourceScan,
            progressReporter: progressReporter,
            cancellationToken: cancellationToken, capability: capability,
            readFailures: readFailures);
        return result;
    }

    /// <summary>Lを保持して警告無視を保存し、参照公開まで同じ権限で処理します。</summary>
    /// <param name="capability">同じ受理済みL権限。nullは新規非待機受付です。</param>
    internal void SetChartResourceWarningsIgnored(IEnumerable<ChartFile> charts, bool unset = false, LibraryFileMutationCapability capability = null)
    {
        string reason = unset ? "resource_health_unignore" : "resource_health_ignore";
        using LibraryFileMutationLease mutationReservation = TryBeginLr2SongDbSyncBlockedMutation(
            reason, capability: capability);
        if (mutationReservation == null)
        {
            return;
        }
        List<ChartFile> targets;
        using (rwlockBMSFilesInitializedMin.GetReaderGuard())
        {
            using (rwlockBMSFiles.GetReaderGuard())
            {
                targets = NormalizeResourceMaintenanceTargetCharts(charts);
            }
        }
        if (targets.Count == 0)
        {
            return;
        }

        // The BMS-file lock is only a snapshot boundary.  The catalog
        // owner performs the DB transaction under its own narrow guard.
        CatalogMaintenanceOperationReceipt receipt = catalogMaintenanceOwner.ApplyWarningIgnore(targets, unset, reason);
        libraryMutationOwner.ApplyCatalogMaintenanceWarningIgnore(receipt, reason);
    }

    /// <summary>
    /// エンコーディングが Shift_JIS 以外と推定された（文字化けの可能性がある）BMS ファイル群を取得します。
    /// </summary>
    private List<ChartFile> GetGarbledChartFiles(bool isInFixedList)
    {
        using (rwlockBMSFilesInitializedMin.GetReaderGuard())
        using (rwlockBMSFiles.GetReaderGuard())
        {
            return maintenanceService.GetGarbledFiles(CreateOwnedBmsChartFilesUnsafe(), isInFixedList);
        }
    }

    /// <summary>
    /// 選択した所持譜面と保留項目の文字コードを、保守のパイプラインで一括して指定・マーク・再判定します。
    /// 譜面ファイルの読取りと評価は並列で行います。書込みロックは対象の捕捉の間だけ保持し、読取り・評価・保存の間は保持しません。取消時は、評価済みの対象だけを最後の一回の保存の対象にして確定し、残りは変更しません。
    /// 保存は評価の途中の書込みを蓄積して一回のトランザクションで行い、所持分の保存が成功してから現在値と選択した保留項目へ反映します。保留はDBへ保存しません。
    /// 保存に失敗した場合は、所持・保留とも新しい値を反映せず例外にします（再スキャンと同じです）。
    /// </summary>
    /// <param name="charts">対象の所持譜面。BMSONは対象にしません。</param>
    /// <param name="redetect">真なら保存済みの指定を捨てて自動判定で決め直す文字コード再判定、偽なら <paramref name="encoding"/> の指定・マークです。</param>
    /// <param name="encoding">指定する文字コード名。空ならマークです。<paramref name="redetect"/> が真のときは使いません。</param>
    /// <param name="progressReporter">進捗通知。</param>
    /// <param name="cancellationToken">読取りの前に確認する取消 token。</param>
    /// <param name="capability">親操作が保持する生存L権限。nullは新規非待機受付です。</param>
    /// <param name="pendingEntries">選択した保留項目。同じ項目の寿命内へ結果を反映します。</param>
    /// <param name="readFailures">読込み失敗の収集先。モデルは表示せず、受付を保持した呼出元が解放後に表示します。</param>
    internal MaintenanceWorkflowResult ApplyEncodingOperation(
        IEnumerable<ChartFile> charts,
        bool redetect,
        string encoding,
        Action<MaintenanceWorkflowProgress> progressReporter = null,
        CancellationToken cancellationToken = default,
        LibraryFileMutationCapability capability = null,
        IReadOnlyList<PackageChartEntry> pendingEntries = null,
        MaintenanceReadFailureCollector readFailures = null)
    {
        ArgumentNullException.ThrowIfNull(charts);
        // 従来どおり、所持の対象は所持識別を持つ譜面だけにし、保留は明示した項目からだけ取ります。
        // 項目参照のない未所持の譜面を所持と同じ保存へ入れません。
        IEnumerable<ChartFile> targets = charts.Where(chart => chart?.Token != null)
            .Concat((pendingEntries ?? []).Select(entry => entry.Chart).Where(chart => chart?.Token == null));
        return ApplyCatalogMaintenance(
            targets,
            kind: redetect ? MaintenanceEvaluationKind.EncodingRedetection : MaintenanceEvaluationKind.EncodingAssignment,
            progressReporter: progressReporter,
            cancellationToken: cancellationToken,
            resourceHealthMutationReason: "encoding_changed",
            capability: capability,
            pendingEntries: pendingEntries,
            readFailures: readFailures,
            assignedEncoding: redetect ? null : encoding ?? string.Empty);
    }

    /// <summary>
    /// chart_info 上のノート数が 0 のファイルについて、実際のファイルを再確認して可視ノート風記述がないか検出します。
    /// </summary>
    public void RecheckZeroNoteWarnings() => RecheckZeroNoteWarnings(null);

    /// <summary>受理済みLの下でノート警告を再確認し、確定値の公開まで保持します。</summary>
    /// <param name="capability">親操作の生存L権限。nullは新規非待機受付です。</param>
    internal void RecheckZeroNoteWarnings(LibraryFileMutationCapability capability)
    {
        using LibraryFileMutationLease accepted = TryBeginLr2SongDbSyncBlockedMutation("zero_note_recheck", capability: capability);
        if (accepted == null) { return; }
        List<ChartFile> allCharts;
        using (rwlockBMSFiles.GetReaderGuard())
        {
            allCharts = CreateOwnedBmsChartFilesUnsafe(includeWarningSnapshot: true);
        }
        ZeroNoteRecheckResult result = maintenanceService.RecheckZeroNoteWarnings(
            allCharts,
            (ex, message) => NLogWrapper.FileLogger?.Warn(ex, message),
            ResolveChartInfoForChart);
        if (result.ChangedCount > 0)
        {
            catalogOwnedCollectionOwner.CommitCurrentValues(result.ChangedCharts, (current, value) => current with
            {
                Warnings = [.. current.Warnings.Where(warning => warning.Kind != ChartWarningKind.ZeroNoteMismatch)
                    .Concat(value.Warnings.Where(warning => warning.Kind == ChartWarningKind.ZeroNoteMismatch))]
            });
            libraryMutationOwner.DispatchWarningPresentationChanged("zero_note_recheck", changedCharts: result.ChangedCharts);
        }
        NLogWrapper.FileLogger?.Info(string.Format("zero_note_recheck total={0} mismatch={1} cleared={2} skipped={3} changed={4}", result.Total, result.MismatchCount, result.ClearedCount, result.SkippedCount, result.ChangedCount));
    }

    internal List<ChartFile> GetChartInfoParseFailedChartFiles()
    {
        Dictionary<string, BeMusicSeeker.Models.ChartParseFailure> failures = catalogChartInfoOwner.LoadCurrentParseFailureMap(dbGateway, chartInfoBuildService.CurrentParseTimeout);
        if (failures.Count == 0)
        {
            return [];
        }
        HashSet<string> failedMd5s = new(failures.Keys.Where(hash => !string.IsNullOrWhiteSpace(hash)), StringComparer.OrdinalIgnoreCase);
        List<ChartFile> failedCharts;
        using (rwlockBMSFiles.GetReaderGuard())
        {
            failedCharts = CreateOwnedChartFilesForMd5HashesUnsafe(
                failedMd5s,
                includeWarningSnapshot: false);
        }
        List<ChartFile> result = [];
        foreach (ChartFile chart in failedCharts)
        {
            if (string.IsNullOrWhiteSpace(chart?.Md5) || !failures.TryGetValue(chart.Md5, out BeMusicSeeker.Models.ChartParseFailure failure))
            {
                continue;
            }
            result.Add(ApplyChartInfoParseFailureWarning(chart, failure));
        }
        return [.. result
            .Where(chart => chart != null)
            .OrderBy(chart => chart.Path ?? string.Empty, StringComparer.OrdinalIgnoreCase)];
    }

    private static ChartFile ApplyChartInfoParseFailureWarning(ChartFile chart, BeMusicSeeker.Models.ChartParseFailure failure)
    {
        if (chart == null || failure == null)
        {
            return chart;
        }
        return ChartFileProjection.WithWarnings(
            chart,
            [ChartWarning.CreateChartInfoParseFailure(failure.exception_type, failure.failure_kind, failure.message)]);
    }

    /// <summary>解析失敗記録をLの非待機受付で削除します。</summary>
    public void RemoveChartInfoParseFailuresByMd5(IEnumerable<string> md5s) => RemoveChartInfoParseFailuresByMd5(md5s, null);

    /// <summary>同じ解析失敗削除の生存L権限を借用してDB削除の実終端まで保持します。</summary>
    internal void RemoveChartInfoParseFailuresByMd5(IEnumerable<string> md5s, LibraryFileMutationCapability capability)
    {
        using LibraryFileMutationLease accepted = TryBeginLr2SongDbSyncBlockedMutation("chart_info_parse_failure_removal", capability: capability);
        if (accepted == null) { return; }
        catalogChartInfoOwner.RemoveParseFailuresByMd5(md5s);
    }

    internal static string[] NormalizeChartInfoParseFailureMd5s(IEnumerable<string> md5s)
    {
        return CatalogChartInfoOwner.NormalizeParseFailureMd5s(md5s);
    }

    /// <summary>
    /// BMS ファイル群のモード（SP/DP等）を検出し、song.db にコミットします。
    /// </summary>
    private int setModeAndCommitToDB(
        IEnumerable<ChartFile> bmsFiles,
        bool forceUpdate = false, Action<Action> postLeaseEffectObserver = null)
    {
        // The caller supplies either the startup-owned file snapshot or the
        // active initialization collection.  Do not hold the BMS-file lock
        // across mode parsing or the catalog DB write.
        List<ChartFile> list = maintenanceService.DetectModeChanges(bmsFiles, forceUpdate);
        if (list.Count <= 0)
        {
            return 0;
        }
        IReadOnlyList<ChartFile> changed = catalogMutationOwner.ApplyModeChangeSongRows(list);
        Action publish = () => libraryMutationOwner.DispatchWarningPresentationChanged("mode_changed", changedCharts: changed, basicValuesChanged: true);
        if (postLeaseEffectObserver != null)
        {
            postLeaseEffectObserver(publish);
        }
        else
        {
            publish();
        }
        return changed.Count;
    }

    /// <summary>
    /// ライブラリ内の重複 chart を検出し、Union-Find でディレクトリグループ化した結果を <see cref="DuplicateChartGroups"/> に格納します。
    /// 警告の実変更はcurrent・版・不変結果へ確定し、全排他解放後に既存の一覧通知を起動します。
    /// </summary>
    /// <remarks>
    /// 新しい結果を格納した場合は、全排他の解放後、このメソッドから戻る前に、呼出しスレッドで <see cref="DuplicateChartGroups"/> の変更を通知します。
    /// 受け手は通知の中で一覧の構築を失効させるため、データ準備の完成通知と保守結果より先に配送し、その後に受理した表示要求を取り消させません。
    /// グループの通知は警告の一覧通知より先に配送し、同じ解析の警告差分を受け取る側が、グループ変更による失効とツリーの更新を反映済みの状態を観測できるようにします。キャッシュ命中では通知しません。
    /// </remarks>
    public void SearchDuplicateChartGroups()
    {
        var totalStopwatch = Stopwatch.StartNew();
        bool committedWarningChange = false;
        bool groupsChanged = false;
        try
        {
            using (rwlockBMSFilesInitializedMin.GetReaderGuard())
            {
                using (rwlockBMSFiles.GetWriterGuard())
                {
                    using (rwlockDuplicateChartGroups.GetWriterGuard())
                    {
                        if (DuplicateChartGroups != null)
                        {
                            LogInstallPerformance("SearchDuplicateChartGroups: cacheHit=true totalMs=" + totalStopwatch.ElapsedMilliseconds
                                + " Groups=" + DuplicateChartGroups.Count);
                            return;
                        }
                        long stageStartMs = totalStopwatch.ElapsedMilliseconds;
                        DuplicateSearchBase baseline = Volatile.Read(ref duplicateSearchBase);
                        OwnedDuplicateChartRowSnapshot duplicateSnapshot;
                        DuplicateAnalysisResult analysis = null;
                        long ownedSnapshotMs;
                        long analyzeMs;
                        if (baseline != null)
                        {
                            // 差分解析は現在の所持集合のフォルダ別索引を引くため、捕捉と同じゲートの保持中に行う。範囲は変更の影響に限られる。
                            lock (lockOwnedChartCollection)
                            {
                                OwnedChartCollectionState collection = catalogOwnedCollectionOwner.Collection;
                                duplicateSnapshot = collection.CreateDuplicateChartRowSnapshot();
                                ownedSnapshotMs = totalStopwatch.ElapsedMilliseconds - stageStartMs;
                                stageStartMs = totalStopwatch.ElapsedMilliseconds;
                                analysis = duplicateService.AnalyzeIncremental(
                                    baseline.Snapshot, baseline.Groups, duplicateSnapshot, collection.CreateDuplicateRowsInDirectory);
                            }
                        }
                        else
                        {
                            duplicateSnapshot = CreateOwnedDuplicateChartRowSnapshotUnsafe();
                            ownedSnapshotMs = totalStopwatch.ElapsedMilliseconds - stageStartMs;
                            stageStartMs = totalStopwatch.ElapsedMilliseconds;
                            analysis = duplicateService.Analyze(duplicateSnapshot);
                        }
                        IReadOnlyList<DuplicateChartRow> snapshot = duplicateSnapshot.Rows;
                        long clearDuplicateStateMs = 0;
                        analyzeMs = totalStopwatch.ElapsedMilliseconds - stageStartMs;
                        stageStartMs = totalStopwatch.ElapsedMilliseconds;
                        DuplicateAnalysisObserver?.Invoke(analysis);
                        int beforeRevision = catalogOwnedCollectionOwner.CatalogRevision;
                        bool warningsApplied = false;
                        OwnedDuplicateChartRowSnapshot baseSnapshot = null;
                        try
                        {
                            catalogOwnedCollectionOwner.Commit(state =>
                            {
                                if (analysis.IsIncremental)
                                {
                                    ApplyIncrementalDuplicateWarnings(state, analysis);
                                }
                                else
                                {
                                    state.ClearDuplicateWarnings(duplicateWarningFullClearPending
                                        ? duplicateSnapshot.BmsCharts.Select(chart => chart.Token) : duplicateWarningTokens);
                                    duplicateWarningFullClearPending = false;
                                    duplicateWarningTokens = [];
                                    foreach (ChartFile value in duplicateService.ApplyDuplicateWarnings(analysis.DuplicateCharts))
                                    {
                                        ChartFile current = state.ResolveCurrentChart(LibraryChartRef.FromChartFile(value));
                                        if (current?.Token != value.Token || current == null)
                                        {
                                            continue;
                                        }

                                        state.ApplyCurrentChartValue(current with
                                        {
                                            Warnings = [.. current.Warnings.Where(warning => warning.Kind != ChartWarningKind.DuplicateChart)
                                                .Concat(value.Warnings.Where(warning => warning.Kind == ChartWarningKind.DuplicateChart))]
                                        });
                                        duplicateWarningTokens.Add(value.Token);
                                    }
                                }
                            });
                            warningsApplied = true;
                            // 警告の確定で書き換えたバケットの参照が基底と変わらないよう、確定後の捕捉を基底にする（捕捉済みの派生索引の取得で、全件走査はしない）。
                            // 警告だけの反映は所属を変えないため、結果のグループとの対応は保たれる。
                            baseSnapshot = CreateOwnedDuplicateChartRowSnapshotUnsafe();
                        }
                        finally
                        {
                            // Commitが確定後に例外を再送出した場合も、同じwriter内で登録済み結果の存在を記録します。
                            committedWarningChange = catalogOwnedCollectionOwner.CatalogRevision != beforeRevision;
                            if (!warningsApplied)
                            {
                                // 警告の反映が確定せずに終わると、確定されなかった付与・解除と追跡集合が食い違う。
                                // 基底を捨てて全体解析へ戻し、追跡集合も初期化して、次の検索が未追跡の警告も全体解除するようにする。
                                MarkDuplicateWarningFullClearPending();
                            }
                        }
                        long applyWarningsMs = totalStopwatch.ElapsedMilliseconds - stageStartMs;
                        stageStartMs = totalStopwatch.ElapsedMilliseconds;
                        // setterはロック内で通知先を同期に呼ぶため使わず、通知は全排他の解放後に配送する。キャッシュ命中は上で戻るため、ここでは常に新しい結果になる。
                        _DuplicateChartGroups = analysis.DuplicateGroups;
                        Volatile.Write(ref duplicateSearchBase, new DuplicateSearchBase(baseSnapshot ?? duplicateSnapshot, analysis.DuplicateGroups));
                        groupsChanged = true;
                        long propertySetMs = totalStopwatch.ElapsedMilliseconds - stageStartMs;
                        totalStopwatch.Stop();
                        LogInstallPerformance("SearchDuplicateChartGroups: cacheHit=false"
                            + " path=" + (analysis.IsIncremental ? "incremental" : "full")
                            + " changedHashCount=" + analysis.ChangedHashCount
                            + " recheckedDirCount=" + analysis.RecheckedDirectoryCount
                            + " recheckedGroupCount=" + analysis.RecheckedGroupCount
                            + " totalMs=" + totalStopwatch.ElapsedMilliseconds
                            + " ownedSnapshotMs=" + ownedSnapshotMs
                            + " clearDuplicateStateMs=" + clearDuplicateStateMs
                            + " analyzeMs=" + analyzeMs
                            + " applyWarningsMs=" + applyWarningsMs
                            + " propertySetMs=" + propertySetMs
                            + " chartCount=" + snapshot.Count
                            + " rowCount=" + snapshot.Count
                            + (analysis.IsIncremental
                                // 差分経路では全重複ハッシュの列を生成しない（遅延生成は全ハッシュの走査と整列を起こす）。
                                ? " contentComparedBucketCount=" + analysis.ContentComparedBucketCount
                                : " duplicateHashCount=" + duplicateSnapshot.DuplicateHashCount
                                    + " duplicateHashRowCount=" + duplicateSnapshot.DuplicateHashRowCount)
                            + " connectedDirCount=" + analysis.ConnectedDirectoryCount
                            + " materializedChartCount=" + analysis.MaterializedChartCount
                            + " duplicateChartCount=" + analysis.DuplicateCharts.Count
                            + " Groups=" + analysis.DuplicateGroups.Count);
                    }
                }
            }
        }
        finally
        {
            if (groupsChanged)
            {
                TryInvokePostLeaseNotification(
                    () => RaisePropertyChanged(nameof(DuplicateChartGroups)),
                    "duplicate_chart_groups_notification_failed");
            }
            if (committedWarningChange)
            {
                TryInvokePostLeaseNotification(
                    () => RaisePropertyChanged(nameof(NormalLibraryRefreshNotificationVersion)),
                    "duplicate_warning_catalog_notification_failed");
            }
        }
    }

    /// <summary>
    /// 差分解析の結果から、変化したハッシュの所属譜面だけの現在値の重複警告を付与・解除し、追跡集合を更新します。
    /// すでに警告がある譜面と、警告のない解除対象は現在値を書き換えません。
    /// </summary>
    private void ApplyIncrementalDuplicateWarnings(OwnedChartCollectionState state, DuplicateAnalysisResult analysis)
    {
        state.ClearDuplicateWarnings(analysis.WarningClearTokens);
        foreach (OwnedChartToken token in analysis.WarningClearTokens)
        {
            duplicateWarningTokens.Remove(token);
        }
        foreach (ChartFile value in duplicateService.ApplyDuplicateWarnings(analysis.DuplicateCharts))
        {
            ChartFile current = state.ResolveCurrentChart(LibraryChartRef.FromChartFile(value));
            if (current == null || current.Token != value.Token)
            {
                continue;
            }
            if (!current.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart))
            {
                state.ApplyCurrentChartValue(current with
                {
                    Warnings = [.. current.Warnings, .. value.Warnings.Where(warning => warning.Kind == ChartWarningKind.DuplicateChart)]
                });
            }
            duplicateWarningTokens.Add(value.Token);
        }
    }

    /// <summary>既存の実パス索引から、原題とBMSの元作者・bmsonの現在の作者を取得し、対象側と同じ集計入力にします。</summary>
    private IEnumerable<(string Title, string Artist, string Path)> EnumerateInstalledChartMetadataRecordsUnsafe(string normalizedDestinationDirectory)
    {
        return CreateOwnedRealPathChartRefsUnsafe(normalizedDestinationDirectory)
            .Select(chartRef => catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(chartRef))
            .Where(chart => chart != null)
            .Select(PackageInstallEstimationSnapshotBuilder.ProjectMetadataRecord);
    }
    private static string NormalizeInstallDestinationDirectoryForLookup(string destinationDirectory)
    {
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            return null;
        }

        string normalizedPath;
        try
        {
            normalizedPath = LongPathFileSystem.NormalizePathForStorage(destinationDirectory.Trim());
        }
        catch
        {
            normalizedPath = destinationDirectory.Trim();
        }

        return LongPathFileSystem.TrimTrailingDirectorySeparators(normalizedPath);
    }

    /// <summary>導入先の比較キーと同じ最頻ペアの表示を、既存の失効境界を持つキャッシュから解決します。</summary>
    private InstallEstimationMetadataProfile ResolveInstallDestinationMetadataProfileUnsafe(string destinationDirectory)
    {
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            return InstallEstimationMetadataProfile.Empty;
        }

        string normalizedDestinationDirectory = NormalizeInstallDestinationDirectoryForLookup(destinationDirectory);
        Lazy<InstallEstimationMetadataProfile> shared;
        bool reused;
        lock (catalogOwnedCollectionOwner.MetadataProfileGate)
        {
            reused = catalogOwnedCollectionOwner.MetadataProfiles.TryGetValue(normalizedDestinationDirectory, out shared);
            if (!reused)
            {
                // カタログ読取り権を持つ呼出元で評価する。プロフィールロックからカタログロックへ逆取得しない。
                shared = new Lazy<InstallEstimationMetadataProfile>(() =>
                {
                    (string Title, string Artist, string Path)[] records = EnumerateInstalledChartMetadataRecordsUnsafe(normalizedDestinationDirectory).ToArray();
                    InstallEstimationMetadataProfile built = InstallEstimationMetadataNormalizer.BuildProfile(records);
                    Interlocked.Increment(ref catalogOwnedCollectionOwner.MetadataProfileBuildCount);
                    Interlocked.Add(ref catalogOwnedCollectionOwner.MetadataProfileRecordCount, records.Length);
                    return built;
                }, LazyThreadSafetyMode.ExecutionAndPublication);
                catalogOwnedCollectionOwner.MetadataProfiles.Add(normalizedDestinationDirectory, shared);
            }
        }
        try
        {
            InstallEstimationMetadataProfile profile = shared.Value;
            if (reused) { Interlocked.Increment(ref catalogOwnedCollectionOwner.MetadataProfileReuseCount); }
            return profile;
        }
        catch
        {
            // 失敗をEmptyや次回も残る失敗プロフィールへ置き換えない。
            lock (catalogOwnedCollectionOwner.MetadataProfileGate)
            {
                if (catalogOwnedCollectionOwner.MetadataProfiles.TryGetValue(normalizedDestinationDirectory, out Lazy<InstallEstimationMetadataProfile> current) && ReferenceEquals(current, shared))
                { catalogOwnedCollectionOwner.MetadataProfiles.Remove(normalizedDestinationDirectory); }
            }
            throw;
        }
    }

    /// <summary>所持現在値の読取り境界内で、比較と表示に共通のプロファイルを解決します。</summary>
    private InstallEstimationMetadataProfile ResolveInstallDestinationMetadataProfileThreadSafe(string destinationDirectory)
    {
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockBMSFiles.GetReaderGuard())
            {
                return ResolveInstallDestinationMetadataProfileUnsafe(destinationDirectory);
            }
        }
    }

    /// <summary>ハッシュ候補をサービスで評価し、通常の推定結果と同じ反映単位へ渡します。同じ入力資源と候補索引で各譜面の音源許可条件を確認し、入力元走査の上限超過を既存の保留・警告へ渡します。</summary>
    private InstallEstimationEvaluationData EvaluateInstalledChartHashDestination(string destinationDirectory, IReadOnlyCollection<PackageChartEntry> entries, bool useThreadSafeResolver = false, BmsLibraryOptionsSnapshot optionsSnapshot = null, ChartPackage package = null, PendingEstimateSourceBatchPackageState batchState = null, DirectoryResourceLookupCache directoryLookupCache = null, InstallEstimationCandidatePolicy candidatePolicy = InstallEstimationCandidatePolicy.RelatedOnly)
    {
        foreach (PackageChartEntry entry in entries)
        {
            entry.AcquireResources();
        }

        PendingEstimateSourceBatchPackageState precomputedResources = ResolvePrecomputedChartResources(package, batchState, entries);
        PackageInstallEstimationSnapshot resources = package == null
            ? PackageInstallEstimationSnapshotBuilder.BuildForLooseEntries(entries)
            : batchState?.SourceSurface == null ? package.GetOrBuildInstallEstimationSnapshotFromEntries(entries,
                precomputedResources?.ChartResources, precomputedResources?.TargetChartResources)
                : package.BuildInstallEstimationSnapshotFromEntries(entries, PackageInstallEstimationSnapshotBuilder.BuildSharedInstallSurfaceSnapshot(
                    package.path, batchState.SourceDirectory, batchState.SourceSurface, includeBundledResources: true), false, true,
                    precomputedResources?.ChartResources, precomputedResources?.TargetChartResources);
        return new InstallEstimationEvaluationData
        {
            ChartCount = entries.Count,
            SourceSurfaceScanLimitExceeded = resources.SourceSurfaceScanLimitExceeded,
            SourceSurfaceVisitedFileSystemEntryCount = resources.SourceSurfaceVisitedFileSystemEntryCount,
            SourceSurfaceMaxVisitedFileSystemEntryCount = resources.SourceSurfaceMaxVisitedFileSystemEntryCount,
            Result = CreateInstallEstimationService(optionsSnapshot).EvaluateInstalledChartHashDestination(
                destinationDirectory,
                entries,
                useThreadSafeResolver ? ResolveInstallDestinationMetadataProfileThreadSafe : ResolveInstallDestinationMetadataProfileUnsafe,
                resources, directoryLookupCache ?? libraryResourceIndexOwner.CaptureSnapshot().DirectoryLookupCache, candidatePolicy)
        };
    }

    /// <summary>パスの適用先全体へ同じ根拠を投影します。比較対象は推定と同じ未所持群を優先し、全既所持の場合だけ全群を使います。</summary>
    private (DirectoryResourceLookupCache.Entry Bundled, bool Complete) ApplyResolvedInstallDestinationPathAndMetadataToEntries(IEnumerable<PackageChartEntry> entries, string destinationDirectory, ChartPackage package,
        IReadOnlyDictionary<PackageChartEntry, string> relativeDirectories)
    {
        List<PackageChartEntry> targets = [.. (entries ?? []).Where(entry => entry?.Chart != null)];
        InstallEstimationMetadataProfile profile = ResolveInstallDestinationMetadataProfileUnsafe(destinationDirectory);
        List<PackageChartEntry> comparisonEntries = [.. package == null ? targets : BuildPendingPackageChartEntryPartitionUnsafe(package).ManualEstimationEntries];
        InstallEstimationMetadataProfile target = PackageInstallEstimationSnapshotBuilder.BuildTargetMetadataProfile(comparisonEntries);
        PackageInstallSurfaceSnapshot surface = package?.CaptureInstallEstimationSurfaceSnapshot();
        DirectoryResourceLookupCache.Entry bundled = surface?.BundledResources;
        bool complete = surface?.IsComplete == true;
        if (surface == null && comparisonEntries.Count > 0)
        {
            ChartResourcePlacement first = comparisonEntries[0].ResourcePlacement;
            if (first?.BundledResources != null && comparisonEntries.All(entry =>
                ReferenceEquals(entry.ResourcePlacement?.BundledResources, first.BundledResources)
                && entry.ResourcePlacement.BundledResourcesComplete == first.BundledResourcesComplete))
            { bundled = first.BundledResources; complete = first.BundledResourcesComplete; }
        }
        ChartResourceSnapshot resources = comparisonEntries.All(entry => entry.Chart.Resources != null)
            ? ChartResourceSnapshot.CreatePlacedAggregate(comparisonEntries.Select(entry => ((IReadOnlyList<ChartResourceReference>)entry.Chart.Resources, relativeDirectories[entry]))) : null;
        var sourceAudio = InstallEstimationSourceAudio.Evaluate(resources, bundled, complete, surface?.ScanLimitExceeded == true);
        InstallEstimationMetadataMatch match = new InstallEstimationMetadataMatcher(target, sourceAudio.RelatedRule).Evaluate(profile);
        foreach (PackageChartEntry entry in targets)
        {
            entry.ApplyInstallDestinationMetadata(destinationDirectory, match.DisplayTitle, match.DisplayArtist);
        }
        return (bundled, complete);
    }

    private void ApplyInstallEstimationResultToEntries(IEnumerable<PackageChartEntry> entries, InstallEstimationResult result, ChartPackage package = null)
    {
        foreach (PackageChartEntry entry in (entries ?? []).Where(entry => entry?.Chart != null))
        {
            entry.ApplyInstallEstimationResult(result);
        }
        if (package != null)
        {
            // 未取得も含め、推定時の候補入力を行とプロパティの配置文脈へそのまま渡します。
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth(entries, package, result?.PendingDirectoryLookupCache,
                result?.PendingBundledResources, result?.PendingBundledResourcesComplete ?? true);
        }
    }

    /// <summary>編集・クリア等の操作では対象パッケージの配置を、その操作で捕捉した候補索引で再評価します。推定結果の反映は評価時の入力を直接渡します。</summary>
    private void RefreshPendingResourceHealth(IEnumerable<PackageChartEntry> entries, ChartPackage package,
        DirectoryResourceLookupCache.Entry capturedBundled = null, bool capturedBundledComplete = true,
        IReadOnlyDictionary<PackageChartEntry, string> relativeDirectories = null)
    {
        if (package == null) { return; }
        DirectoryResourceLookupCache cache = libraryResourceIndexOwner.CaptureSnapshot().DirectoryLookupCache;
        BmsLibraryPackageInstallService.RefreshPendingResourceHealth(entries, package, cache, capturedBundled, capturedBundledComplete, relativeDirectories);
    }

    private static bool HasPendingLowConfidenceInstallDestination(IEnumerable<PackageChartEntry> entries)
    {
        return (entries ?? []).Any(entry => entry?.Chart != null
            && string.IsNullOrWhiteSpace(entry.Chart.InstallDestination)
            && (entry.Chart.InstallDestinationSuggestions.Count > 0
                || entry.Chart.Warnings.Any(warning => warning.Kind is ChartWarningKind.InstallEstimationAmbiguous
                    or ChartWarningKind.InstallEstimationMetadataMismatch
                    or ChartWarningKind.InstallEstimationUnrelated
                    or ChartWarningKind.InstallEstimationMetadataUnavailable
                    or ChartWarningKind.InstallEstimationReinstallNotImproved
                    or ChartWarningKind.InstalledDestinationAmbiguous
                    or ChartWarningKind.InstalledDestinationAutoAppliedAmbiguous
                    or ChartWarningKind.InstallEstimationLowConfidence)));
    }

    private InstallEstimationEvaluationData EvaluateInstallEstimation(ChartPackage package, List<PackageChartEntry> targetEntries, int candidateEvaluationDegree, ChartInstallationEstimateMode estimateMode, BmsLibraryOptionsSnapshot optionsSnapshot = null, bool useThreadSafeResolvers = false, bool useSharedLazyHashMetrics = false, DirectoryResourceLookupCache directoryLookupCacheSnapshot = null, PendingEstimateSourceBatchPackageState batchState = null, IReadOnlyCollection<string> candidateDirectoryOverride = null, Func<string, int> candidateDirectoryUniquePrimaryHashCountResolver = null, bool markInstalledDestinationAmbiguous = false, InstallEstimationCandidatePolicy candidatePolicy = InstallEstimationCandidatePolicy.RelatedOnly)
    {
        List<PackageChartEntry> targetEntryList = [.. (targetEntries ?? []).Where(entry => entry?.Chart != null)];
        if (targetEntryList.Count == 0)
        {
            return new InstallEstimationEvaluationData
            {
                ChartCount = 0
            };
        }
        Func<string, InstallEstimationMetadataProfile> metadataProfileResolver = useThreadSafeResolvers
            ? new Func<string, InstallEstimationMetadataProfile>(ResolveInstallDestinationMetadataProfileThreadSafe)
            : new Func<string, InstallEstimationMetadataProfile>(ResolveInstallDestinationMetadataProfileUnsafe);
        DirectoryResourceLookupCache effectiveDirectoryLookupCache = directoryLookupCacheSnapshot
            ?? libraryResourceIndexOwner.CaptureSnapshot().DirectoryLookupCache;
        long lazyHashBuildMsBefore = useSharedLazyHashMetrics ? 0L : (effectiveDirectoryLookupCache?.LazyHashBuildMs ?? 0L);
        long lazyHashLookupCountBefore = useSharedLazyHashMetrics ? 0L : (effectiveDirectoryLookupCache?.LazyHashLookupCount ?? 0L);
        int lazyHashCacheEntriesBefore = useSharedLazyHashMetrics ? 0 : (effectiveDirectoryLookupCache?.LazyHashCacheEntryCount ?? 0);
        bool sourceSurfaceBatchHit = package != null
            && LongPathFileSystem.DirectoryExists(package.path)
            && batchState?.UsesBatchSourceSurface == true
            && batchState.SourceSurface != null;
        PendingEstimateSourceBatchPackageState precomputedResources = ResolvePrecomputedChartResources(package, batchState, targetEntryList);
        PackageInstallEstimationSnapshot estimationSnapshot;
        if (package != null && sourceSurfaceBatchHit)
        {
            bool includeBundledResources = LongPathFileSystem.DirectoryExists(package.path);
            PackageInstallSurfaceSnapshot sharedInstallSurface = PackageInstallEstimationSnapshotBuilder.BuildSharedInstallSurfaceSnapshot(
                package.path,
                batchState.SourceDirectory,
                batchState.SourceSurface,
                includeBundledResources);
            estimationSnapshot = package.BuildInstallEstimationSnapshotFromEntries(
                targetEntryList,
                sharedInstallSurface,
                sourceSurfaceCacheHit: false,
                sourceSurfaceBatchHit: true,
                precomputedResources?.ChartResources,
                precomputedResources?.TargetChartResources);
        }
        else
        {
            estimationSnapshot = package != null
                ? package.GetOrBuildInstallEstimationSnapshotFromEntries(targetEntryList, precomputedResources?.ChartResources, precomputedResources?.TargetChartResources)
                : PackageInstallEstimationSnapshotBuilder.BuildForLooseEntries(targetEntryList);
        }
        if (estimationSnapshot?.SourceSurfaceScanLimitExceeded == true)
        {
            return new InstallEstimationEvaluationData
            {
                ChartCount = targetEntryList.Count,
                Result = null,
                SourceSurfaceScanMs = estimationSnapshot.SourceSurfaceScanMs,
                SourceSurfaceChartFileCount = estimationSnapshot.SourceSurfaceChartFileCount,
                SourceSurfaceResourceFileCount = estimationSnapshot.SourceSurfaceResourceFileCount,
                SourceSurfaceTrackedFileCount = estimationSnapshot.SourceSurfaceTrackedFileCount,
                SourceSurfaceHashMaterializeMs = estimationSnapshot.SourceSurfaceHashMaterializeMs,
                SourceSurfaceCacheHit = estimationSnapshot.SourceSurfaceCacheHit,
                SourceSurfaceBatchHit = estimationSnapshot.SourceSurfaceBatchHit,
                SourceSurfaceScanBackend = estimationSnapshot.SourceSurfaceScanBackend,
                SourceSurfaceScanLimitExceeded = true,
                SourceSurfaceVisitedFileSystemEntryCount = estimationSnapshot.SourceSurfaceVisitedFileSystemEntryCount,
                SourceSurfaceMaxVisitedFileSystemEntryCount = estimationSnapshot.SourceSurfaceMaxVisitedFileSystemEntryCount
            };
        }
        InstallEstimationResult result = candidateDirectoryOverride == null
            ? CreateInstallEstimationService(optionsSnapshot).EstimateInstallationDirectory(
                estimationSnapshot,
                effectiveDirectoryLookupCache,
                candidateEvaluationDegree,
                estimateMode,
                metadataProfileResolver,
                candidateDirectoryUniquePrimaryHashCountResolver, candidatePolicy)
            : CreateInstallEstimationService(optionsSnapshot).EstimateInstallationDirectoryForCandidateDirectories(
                estimationSnapshot,
                candidateDirectoryOverride,
                effectiveDirectoryLookupCache,
                candidateEvaluationDegree,
                estimateMode,
                metadataProfileResolver,
                candidateDirectoryUniquePrimaryHashCountResolver, candidatePolicy);
        if (markInstalledDestinationAmbiguous && result?.LowConfidenceKind == InstallEstimationLowConfidenceKind.AmbiguousCandidates)
        {
            ApplyMixedInstalledDestinationAmbiguityPolicy(result);
        }
        long lazyHashBuildMsAfter = useSharedLazyHashMetrics ? lazyHashBuildMsBefore : (effectiveDirectoryLookupCache?.LazyHashBuildMs ?? lazyHashBuildMsBefore);
        long lazyHashLookupCountAfter = useSharedLazyHashMetrics ? lazyHashLookupCountBefore : (effectiveDirectoryLookupCache?.LazyHashLookupCount ?? lazyHashLookupCountBefore);
        int lazyHashCacheEntriesAfter = useSharedLazyHashMetrics ? lazyHashCacheEntriesBefore : (effectiveDirectoryLookupCache?.LazyHashCacheEntryCount ?? lazyHashCacheEntriesBefore);
        return new InstallEstimationEvaluationData
        {
            ChartCount = targetEntryList.Count,
            Result = result,
            LazyHashBuildMsDelta = useSharedLazyHashMetrics ? 0L : (lazyHashBuildMsAfter - lazyHashBuildMsBefore),
            LazyHashLookupCountDelta = useSharedLazyHashMetrics ? 0L : (lazyHashLookupCountAfter - lazyHashLookupCountBefore),
            LazyHashEntriesAdded = useSharedLazyHashMetrics ? 0 : (lazyHashCacheEntriesAfter - lazyHashCacheEntriesBefore),
            LazyHashBuildReason = useSharedLazyHashMetrics ? "parallel_shared" : "demand",
            SourceSurfaceScanMs = estimationSnapshot?.SourceSurfaceScanMs ?? 0L,
            SourceSurfaceChartFileCount = estimationSnapshot?.SourceSurfaceChartFileCount ?? 0,
            SourceSurfaceResourceFileCount = estimationSnapshot?.SourceSurfaceResourceFileCount ?? 0,
            SourceSurfaceTrackedFileCount = estimationSnapshot?.SourceSurfaceTrackedFileCount ?? 0,
            SourceSurfaceHashMaterializeMs = estimationSnapshot?.SourceSurfaceHashMaterializeMs ?? 0L,
            SourceSurfaceCacheHit = estimationSnapshot?.SourceSurfaceCacheHit ?? false,
            SourceSurfaceBatchHit = estimationSnapshot?.SourceSurfaceBatchHit ?? false,
            SourceSurfaceScanBackend = estimationSnapshot?.SourceSurfaceScanBackend ?? string.Empty,
            SourceSurfaceScanLimitExceeded = estimationSnapshot?.SourceSurfaceScanLimitExceeded ?? false,
            SourceSurfaceVisitedFileSystemEntryCount = estimationSnapshot?.SourceSurfaceVisitedFileSystemEntryCount ?? 0,
            SourceSurfaceMaxVisitedFileSystemEntryCount = estimationSnapshot?.SourceSurfaceMaxVisitedFileSystemEntryCount ?? 0
        };
    }

    private static void ApplyMixedInstalledDestinationAmbiguityPolicy(InstallEstimationResult result)
    {
        if (result == null || result.LowConfidenceKind != InstallEstimationLowConfidenceKind.AmbiguousCandidates)
        {
            return;
        }
        result.Confidence = InstallEstimationConfidence.Low;
        if (result.ShouldAutoApplyDestination
            && result.SelectedCandidateMetadataEvidenceStrong
            && !string.IsNullOrWhiteSpace(result.DestinationDirectory))
        {
            result.LowConfidenceKind = InstallEstimationLowConfidenceKind.InstalledDestinationAutoAppliedAmbiguous;
            result.ConfidenceReason = "installed_destination_multiple_viable_candidates_auto_apply_enabled";
            return;
        }

        result.LowConfidenceKind = InstallEstimationLowConfidenceKind.InstalledDestinationAmbiguous;
        result.ConfidenceReason = "installed_destination_multiple_viable_candidates";
        result.DestinationDirectory = null;
        result.ShouldAutoApplyDestination = false;
    }

    /// <summary>同一packageの捕捉対象とentryの順序が一致する要求だけへ、root集約と元の譜面別入力を一緒に渡します。</summary>
    private static PendingEstimateSourceBatchPackageState ResolvePrecomputedChartResources(ChartPackage package, PendingEstimateSourceBatchPackageState batchState, IReadOnlyCollection<PackageChartEntry> targetEntries)
    {
        if (batchState?.ChartResources == null
            || !ReferenceEquals(batchState.Package, package)
            || batchState.TargetEntries == null
            || targetEntries == null
            || batchState.TargetEntries.Count != targetEntries.Count)
        {
            return null;
        }

        int index = 0;
        foreach (PackageChartEntry entry in targetEntries)
        {
            if (!ReferenceEquals(batchState.TargetEntries[index++], entry))
            {
                return null;
            }
        }

        return batchState;
    }

    private void LogInstallEstimationEvaluation(InstallEstimationEvaluationData estimationData)
    {
        InstallEstimationResult result = estimationData?.Result;
        if (result == null)
        {
            return;
        }
        if (result.FinalEvaluationMode == InstallEstimationFinalEvaluationMode.InstalledChartHash)
        {
            // ハッシュ経路の未評価の資源数・健康度を、資源評価の診断へ混ぜません。
            LogInstallPerformance("estimate_install evalMode=installed_chart_hash chartCount=" + estimationData.ChartCount
                + " selected=" + (result.SelectedCandidate?.DirectoryPath ?? string.Empty)
                + " dst=" + (result.DestinationDirectory ?? "(none)")
                + " confidence=" + result.Confidence + " autoApplied=" + result.ShouldAutoApplyDestination
                + " " + result.SourceAudio.ToSummary()
                + " candidatePolicy=" + result.CandidatePolicy + " audioThreshold=" + result.AudioAutoApplyThreshold + " audioPermission=" + result.AudioAutoApplyReason + " confidenceReason=" + result.ConfidenceReason + " audioCompleteness=" + result.AudioCompleteness + " metadata_validation=" + result.MetadataValidationSummary);
            return;
        }
        if (!estimationData.SourceSurfaceCacheHit && !estimationData.SourceSurfaceBatchHit && estimationData.SourceSurfaceTrackedFileCount > 0)
        {
            LogInstallPerformance("package_surface_build backend=" + (estimationData.SourceSurfaceScanBackend ?? string.Empty) + " trackedFileCount=" + estimationData.SourceSurfaceTrackedFileCount + " chartFileCount=" + estimationData.SourceSurfaceChartFileCount + " resourceFileCount=" + estimationData.SourceSurfaceResourceFileCount + " scanMs=" + estimationData.SourceSurfaceScanMs + " hashMaterializeMs=" + estimationData.SourceSurfaceHashMaterializeMs);
        }
        LogInstallPerformance("estimate_install start chartCount=" + estimationData.ChartCount + " targetHashes=" + result.TargetResourceHashCount + " targetResources=" + result.TargetResourceCount + " pathAwareRefs=" + result.TargetPathAwareHashCount + " pathAwareAudioRefs=" + result.TargetPathAwareAudioHashCount + " pathAwareVisualRefs=" + result.TargetPathAwareVisualHashCount + " pathAwareMovieRefs=" + result.TargetPathAwareMovieHashCount + " pathAwareOptionalRefs=" + result.TargetPathAwareOptionalImageHashCount + " bundledAudioCount=" + result.BundledAudioCount + " bundledImageCount=" + result.BundledImageCount + " bundledMovieCount=" + result.BundledMovieCount + " evalMode=relative_strict candidateMode=" + (result.CandidateMode ?? string.Empty) + " coarseFilterMode=" + (result.CoarseFilterMode ?? string.Empty) + " candidateDegree=" + result.CandidateEvaluationDegree + " audioRefs=" + result.AudioReferenceCount + " visualRefs=" + result.VisualReferenceCount + " movieRefs=" + result.MovieReferenceCount + " optionalRefs=" + result.OptionalImageReferenceCount + " audioMinMatchRequired=" + result.AudioMinimumMatchRequired + " candidateDirsBefore=" + result.CandidateDirectoryCountBeforeHashFilter + " candidateDirsAfterBroadFilter=" + result.CandidateDirectoryCountAfterBroadFilter + " candidateDirsAfterAudioGate=" + result.CandidateDirectoryCountAfterAudioGate + " candidateDirsInHierarchy=" + result.HierarchyCandidateDirectoryCount + " shadowSuppressed=" + result.AncestorShadowSuppressedCount + " lazySelfOwnedCandidates=" + result.LazySelfOwnedEvaluationCount + " shadowMs=" + result.AncestorShadowEvaluationMs + " sourceSurfaceScanMs=" + estimationData.SourceSurfaceScanMs + " sourceSurfaceChartFileCount=" + estimationData.SourceSurfaceChartFileCount + " sourceSurfaceResourceFileCount=" + estimationData.SourceSurfaceResourceFileCount + " sourceSurfaceTrackedFileCount=" + estimationData.SourceSurfaceTrackedFileCount + " sourceSurfaceHashMaterializeMs=" + estimationData.SourceSurfaceHashMaterializeMs + " sourceSurfaceCacheHit=" + estimationData.SourceSurfaceCacheHit.ToString().ToLowerInvariant() + " sourceSurfaceBatchHit=" + estimationData.SourceSurfaceBatchHit.ToString().ToLowerInvariant() + " sourceSurfaceScanBackend=" + (estimationData.SourceSurfaceScanBackend ?? string.Empty) + " candidateDirsAfter=" + result.CandidateDirectoryCountAfterHashFilter + " candidateDirs=" + result.CandidateDirectoryCount + " metadataProfileBuildsTotal=" + Interlocked.Read(ref catalogOwnedCollectionOwner.MetadataProfileBuildCount) + " metadataProfileReuseTotal=" + Interlocked.Read(ref catalogOwnedCollectionOwner.MetadataProfileReuseCount) + " metadataProfileRecordsTotal=" + Interlocked.Read(ref catalogOwnedCollectionOwner.MetadataProfileRecordCount) + " inverseVisits=" + result.ReverseLookupVisits + " " + result.SourceAudio.ToSummary() + " metadataClassifications=" + result.MetadataClassificationSummary + " metadataPairs=" + result.MetadataPairComparisonCount + " metadataMs=" + result.MetadataEvaluationMs + " audioThreshold=" + result.AudioAutoApplyThreshold + " audioPermission=" + result.AudioAutoApplyReason + " evaluationMs=" + result.EvaluationMs + " confidence=" + result.Confidence + " autoApplied=" + result.ShouldAutoApplyDestination + " confidenceReason=" + (result.ConfidenceReason ?? string.Empty) + " audioCompleteness=" + result.AudioCompleteness + " lazyHashBuildMsDelta=" + estimationData.LazyHashBuildMsDelta + " lazyHashEntriesAdded=" + estimationData.LazyHashEntriesAdded + " lazyHashLookupCountDelta=" + estimationData.LazyHashLookupCountDelta + " lazyHashBuildReason=" + (estimationData.LazyHashBuildReason ?? string.Empty) + " summary=" + (result.ResourceSummary ?? string.Empty));
        if (!string.IsNullOrWhiteSpace(result.TopCandidateSummary))
        {
            LogInstallPerformance("estimate_install candidates " + result.TopCandidateSummary);
        }
        if (!string.IsNullOrWhiteSpace(result.SelectedCandidateSummary))
        {
            LogInstallPerformance("estimate_install selected " + result.SelectedCandidateSummary + " dst=" + (result.DestinationDirectory ?? "(none)") + " second=" + (result.SecondCandidate?.DirectoryPath ?? "(none)"));
        }
        if (!string.IsNullOrWhiteSpace(result.MetadataValidationSummary))
        {
            LogInstallPerformance("estimate_install metadata_validation " + result.MetadataValidationSummary);
        }
        if (!string.IsNullOrWhiteSpace(result.DirectoryHashCountTieBreakSummary))
        {
            LogInstallPerformance("estimate_install directory_hash_count_tiebreak " + result.DirectoryHashCountTieBreakSummary);
        }
    }

    private void LogSourceSurfaceScanLimitExceeded(InstallEstimationEvaluationData estimationData, string packagePath)
    {
        if (estimationData == null)
        {
            return;
        }

        LogInstallPerformance("package_surface_scan_limit_exceeded package=" + (packagePath ?? string.Empty)
            + " backend=" + (estimationData.SourceSurfaceScanBackend ?? string.Empty)
            + " visitedEntries=" + estimationData.SourceSurfaceVisitedFileSystemEntryCount
            + " maxVisitedEntries=" + estimationData.SourceSurfaceMaxVisitedFileSystemEntryCount
            + " trackedFileCount=" + estimationData.SourceSurfaceTrackedFileCount
            + " chartFileCount=" + estimationData.SourceSurfaceChartFileCount
            + " resourceFileCount=" + estimationData.SourceSurfaceResourceFileCount
            + " scanMs=" + estimationData.SourceSurfaceScanMs);
    }

    /// <summary>
    /// 指定された chart file 群について、インストール先ディレクトリを再探索し、正しいパスを設定します。
    /// 一操作の開始時に捕捉した設定を全譜面の再評価へ渡し、途中の設定変更を取り込みません。
    /// </summary>
    internal void SearchCorrectInstallationDirectoryCharts(IEnumerable<PackageChartEntry> chartEntries)
    {
        if (chartEntries == null)
        {
            throw new ArgumentNullException(nameof(chartEntries));
        }
        BmsLibraryOptionsSnapshot optionsSnapshot = CurrentOptionsSnapshot;
        List<PackageChartEntry> entries = [.. chartEntries.Where(entry => entry?.Chart != null)];
        CreateInstallEstimationService(optionsSnapshot).CorrectChartInstallationDirectory(entries, delegate (PackageChartEntry chartEntry)
        {
            SearchEstimatedInstallationDirectoryForChartsCore(null, [chartEntry], asParallel: false, ChartInstallationEstimateMode.ReinstallCorrection, optionsSnapshot: optionsSnapshot);
        });
    }

    /// <summary>対象の導入先を明示クリアし、呼出元が解決済みの保留パッケージだけ現在配置へ戻します。</summary>
    /// <param name="chartEntries">呼出元が解決した対象項目。</param>
    /// <param name="package">保留の所属パッケージ。独立した所持譜面ではnullを渡します。</param>
    internal void RemoveInstallDestination(IEnumerable<PackageChartEntry> chartEntries, ChartPackage package)
    {
        if (chartEntries == null)
        {
            throw new ArgumentNullException(nameof(chartEntries));
        }
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockBMSFiles.GetReaderGuard())
            {
                List<PackageChartEntry> entries = [.. chartEntries.Where(entry => entry?.Chart != null)];
                if (package != null)
                {
                    foreach (PackageChartEntry entry in entries)
                    {
                        BmsLibraryPackageInstallService.ClearPendingInstallDestination(entry);
                    }
                }
                else
                {
                    CreateInstallEstimationService().ClearInstallDestinations(entries);
                    RefreshPendingResourceHealth(entries, package);
                }
            }
        }
    }

    /// <summary>
    /// 検証した編集値を要求出自の所持一譜面または保留群の導入先と代表情報へ反映し、候補と推定警告を保持します。
    /// 空値は導入先と代表情報だけを消去し、検証拒否時は対象の状態を変更しません。
    /// </summary>
    /// <param name="targetEntry">編集対象の保留項目、または全件確認で扱う所持譜面。</param>
    /// <param name="destinationDirectory">入力された導入先。空値も受け付けます。</param>
    /// <param name="isOwnedChartEdit">所持一譜面の要求ならtrue。同pathの保留群とは分離し、保留要求の失効を所持へ読み替えません。</param>
    /// <param name="notices">この操作の案内を集める入れ物。検証の拒否の理由を加え、呼出元が受付の解放後に表示します。モデルの書込み保護の内側では表示しません。</param>
    /// <returns>導入先を検証し、対象へ適用した場合は <see langword="true"/>。</returns>
    internal bool SetPendingInstallDestination(PackageChartEntry targetEntry, string destinationDirectory, bool isOwnedChartEdit, LibraryOperationNotices notices)
        => SetPendingInstallDestination(targetEntry, destinationDirectory, isOwnedChartEdit, notices, out _);

    /// <summary>検証・適用した全項目を返し、同じ操作の表示更新がパッケージ内の兄弟を落とさないようにします。拒否時は空集合です。</summary>
    internal bool SetPendingInstallDestination(PackageChartEntry targetEntry, string destinationDirectory, bool isOwnedChartEdit,
        LibraryOperationNotices notices, out IReadOnlyList<PackageChartEntry> targetEntries)
    {
        targetEntries = [];
        if (targetEntry == null)
        {
            throw new ArgumentNullException("targetEntry");
        }
        ArgumentNullException.ThrowIfNull(notices);
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockPendingInstallCharts.GetWriterGuard())
            {
                bool allowStandaloneLibraryChart;
                using (rwlockBMSFiles.GetReaderGuard())
                {
                    allowStandaloneLibraryChart = isOwnedChartEdit && IsKnownLibraryChartUnsafe(targetEntry.Chart);
                }
                PendingInstallDestinationSelectionResult selection = CreateInstallEstimationService().ValidateInstallDestination(targetEntry,
                    isOwnedChartEdit ? [] : ChartPackagesPending, CreateKnownChartDirectorySnapshotUnsafe(), destinationDirectory, allowStandaloneLibraryChart, GetDistinctInstalledDirectoriesByPrimaryHashUnsafe);
                if (!selection.Success)
                {
                    notices.Add(CreateWarningNotice(selection.WarningMessage));
                    return false;
                }
                IReadOnlyDictionary<PackageChartEntry, string> relativeDirectories = BmsLibraryPackageInstallService.CapturePendingRelativeDirectories(selection.TargetEntries, selection.Package);
                (DirectoryResourceLookupCache.Entry Bundled, bool Complete) source = ApplyResolvedInstallDestinationPathAndMetadataToEntries(selection.TargetEntries, selection.ValidatedDestinationDirectory, selection.Package, relativeDirectories);
                RefreshPendingResourceHealth(selection.TargetEntries, selection.Package, source.Bundled, source.Complete, relativeDirectories);
                if (!isOwnedChartEdit) { ClearDeferredEstimateReasonForEntriesUnsafe(selection.TargetEntries); }
                targetEntries = selection.TargetEntries;
                return true;
            }
        }
    }

    private bool IsKnownLibraryChartUnsafe(ChartFile chart)
    {
        if (chart == null)
        {
            return false;
        }

        lock (lockOwnedChartCollection)
        {
            return catalogOwnedCollectionOwner.Collection.ContainsKnownChart(chart);
        }
    }

    public bool TryGetInstalledDirectoryByHash(string hash, out string installDir)
    {
        installDir = null;
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockBMSFiles.GetReaderGuard())
            {
                List<string> installedDirectories = [.. GetDistinctInstalledDirectoriesByPrimaryHashUnsafe(hash)
                    .Where(dir => !string.IsNullOrWhiteSpace(dir) && LongPathFileSystem.DirectoryExists(dir))
                    .OrderBy(dir => dir, StringComparer.OrdinalIgnoreCase)];
                if (installedDirectories.Count == 0)
                {
                    return false;
                }
                installDir = installedDirectories[0];
                return true;
            }
        }
    }

    internal PlaylistReferenceDisplay GetPlaylistReferenceDisplay(string md5, string sha256)
    {
        return playlistReferenceOwner.Find(md5, sha256);
    }

    internal PlaylistReferenceDisplay GetPlaylistReferenceDisplay(ChartFile chart)
    {
        return playlistReferenceOwner.Find(chart);
    }

    internal PlaylistReferenceDisplay GetPlaylistReferenceDisplay(LibraryChartRef chart)
    {
        return playlistReferenceOwner.Find(chart);
    }

    /// <summary>索引の排他を待たず、最後に変更と通知登録を終えた参照版だけを取得します。</summary>
    internal long PlaylistReferenceRevision => playlistReferenceOwner.ReferenceRevision;

    /// <summary>必要なMD5/SHA両キーの参照表示を同じ索引版で捕捉します。空bucketを除外しません。</summary>
    internal PlaylistReferenceReadSnapshot CapturePlaylistReferenceReadSnapshot(IEnumerable<PlaylistEntryLookupKey> keys, CancellationToken cancellationToken = default)
        => playlistReferenceOwner.Capture(keys, cancellationToken);

    /// <summary>実参照処理だけを観測する任意callback。集計状態は呼出側が所有します。</summary>
    internal Action<string> PlaylistReferenceWorkObserver { get => playlistReferenceOwner.WorkObserver; set => playlistReferenceOwner.WorkObserver = value; }

    /// <summary>全guard解放後の一groupを既存の参照確定境界へ渡します。</summary>
    internal void ApplyPlaylistReferenceEntryCommits(IReadOnlyList<PlaylistEntryCommitReceipt> receipts, IEnumerable<PlaylistReferenceTableHeader> headers = null)
        => playlistReferenceOwner.Apply(receipts, headers);

    /// <summary>初回・実全置換に必要な参照選択集合を確定します。</summary>
    internal void SynchronizeReferenceBMSTables(IEnumerable<BMSTable> tables)
        => playlistReferenceOwner.SynchronizeReferenceBMSTables(SnapshotPlaylistReferenceTables(tables));

    /// <summary>全体参照入力の捕捉前の索引位置と不変入力を結びます。</summary>
    internal BmsLibraryPlaylistReferenceOwner.PlaylistReferenceSynchronizationPlan PrepareReferenceBMSTableSynchronization(IEnumerable<BMSTable> tables)
    {
        long revision = playlistReferenceOwner.CaptureReferenceIndexRevision();
        return playlistReferenceOwner.PrepareReferenceBMSTableSynchronization(revision, SnapshotPlaylistReferenceTables(tables));
    }
    /// <summary>捕捉後に参照索引が進んだ全体準備は採用しません。</summary>
    internal bool TryCommitReferenceBMSTableSynchronization(BmsLibraryPlaylistReferenceOwner.PlaylistReferenceSynchronizationPlan plan)
        => playlistReferenceOwner.TryCommitReferenceBMSTableSynchronization(plan);

    /// <summary>新規登録・実表置換で必要な表だけを捕捉します。</summary>
    internal void PublishPlaylistReferenceTables(IReadOnlyList<PlaylistReferenceTableSnapshot> tables, IReadOnlyList<PlaylistReferenceTableHeader> headers,
        IEnumerable<BMSTable> removals = null) => playlistReferenceOwner.ReplaceTables(tables, headers, removals);

    /// <summary>退役した表を既存参照索引から除去します。</summary>
    internal void RemovePlaylistReferenceTables(IEnumerable<BMSTable> tables) => playlistReferenceOwner.RemoveTables(tables);

    internal List<string> GetPlaylistOrgMd5sForChart(ChartFile chart)
    {
        if (chart == null || string.IsNullOrWhiteSpace(chart.Path))
        {
            return [];
        }
        return GetPlaylistPackageMd5sByDirectory(DirectoryExt.GetDirectoryNameSimple(chart.Path));
    }

    internal List<string> GetPlaylistFolderOrgMd5sForCharts(IEnumerable<ChartFile> charts)
    {
        string directoryPath = (charts ?? [])
            .Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.Path))
            .Select(chart => DirectoryExt.GetDirectoryNameSimple(chart.Path))
            .FirstOrDefault(directory => !string.IsNullOrWhiteSpace(directory));
        return string.IsNullOrWhiteSpace(directoryPath)
            ? []
            : GetPlaylistPackageMd5sByDirectory(directoryPath);
    }

    private List<string> GetPlaylistPackageMd5sByDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return [];
        }
        var md5s = new List<string>();
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockBMSFiles.GetReaderGuard())
            {
                foreach (ChartFile file in (BmsCharts ?? []).Concat(BmsonCharts ?? []))
                {
                    if (!string.IsNullOrWhiteSpace(file?.Path)
                        && string.Equals(DirectoryExt.GetDirectoryNameSimple(file.Path), directoryPath, StringComparison.OrdinalIgnoreCase)
                        && file.Md5 != null && LR2SongDB.md5HashRegex.IsMatch(file.Md5))
                    {
                        md5s.Add(file.Md5);
                    }
                }
            }
        }
        return [.. md5s.Distinct(StringComparer.OrdinalIgnoreCase).Select(md5 => md5.ToLowerInvariant())];
    }

    public static string GetLongestCommonChartInfo(IEnumerable<string> strings)
    {
        List<string> list = [.. (from s in strings.Where(s => !string.IsNullOrWhiteSpace(s)).SelectMany((s1, i) => from input in strings.Skip(i + 1)
                                                                                                                                   select new string[2]
                                                                                                                                   {
                    s1.NaturalNormalizationForFileName(),
                    input.NaturalNormalizationForFileName()
                                                                                                                                   }).Select(delegate (string[] c)
                                                                                                                               {
                                                                                                                                   Match match = endKakkoRegex.Match(c[0]);
                                                                                                                                   if (match.Success && kakkoInnerRegex.IsMatch(match.Groups[0].Value))
                                                                                                                                   {
                                                                                                                                       c[0] = c[0].ReplaceFromEnd(match.Groups[0].Value, string.Empty);
                                                                                                                                   }
                                                                                                                                   return c[0].LongestCommonSubstringHeadFixed(c[1]).Trim();
                                                                                                                               })
                             where !string.IsNullOrWhiteSpace(s) && s.Length > 1
                             select s)];
        if (list.Count == 0)
        {
            list = [.. strings.Select(delegate (string s)
            {
                s = s.NaturalNormalizationForFileName().Trim();
                Match match = endKakkoRegex.Match(s);
                if (match.Success && kakkoInnerRegex.IsMatch(match.Groups[0].Value))
                {
                    s = s.ReplaceFromEnd(match.Groups[0].Value, string.Empty);
                }
                return s;
            })];
        }
        list = [.. list.Select(delegate (string s)
        {
            s = customTrimStartRegex1.Replace(s, string.Empty);
            s = customDeleteRegex1.Replace(s.Trim(), string.Empty);
            s = customTrimEndRegex1.Replace(s, string.Empty);
            s = customTrimEndRegex2.Replace(s, string.Empty);
            s = s.ReplaceInvalidFileNameCharsByWide();
            s = customMatchRegex1.Replace(s, m => m.Value.Trim());
            s = customMatchRegex2.Replace(s, m => "[" + m.Groups[1].Value.Trim() + "]");
            s = doubleSpacesRegex.Replace(s, string.Empty).Trim();
            return s;
        })];
        return (from s in list
                group s by s into g
                orderby Math.Pow(g.Key.Length, 0.65) * (double)g.Count() descending
                select g.Key).FirstOrDefault();
    }

    private string CreateChartFolderPathFromCharts(IEnumerable<ChartFile> chartFiles, string parentDir)
        => CreateChartFolderPathFromCharts(chartFiles, parentDir, CurrentOptionsSnapshot);

    /// <summary>同一操作で捕捉した設定を使ってフォルダ名を計算し、準備後のUI編集値を再読しません。</summary>
    private string CreateChartFolderPathFromCharts(IEnumerable<ChartFile> chartFiles, string parentDir, BmsLibraryOptionsSnapshot options)
    {
        int maxFolderNameBytes = 128;
        var encoding = Encoding.GetEncoding("Shift_JIS");
        string commonTitle = GetLongestCommonChartInfo((chartFiles ?? []).Select(f => f?.Title ?? string.Empty));
        string commonArtist = GetLongestCommonChartInfo((chartFiles ?? []).Select(f => f?.Artist ?? string.Empty));
        string s = options.FolderNameFormat.Replace("%ARTIST%", commonArtist).Replace("%TITLE%", commonTitle).Trim();
        if (options.UseOnlyShiftJISChars)
        {
            s = s.ToSjisSchemeString();
        }
        s = s.RemoveInvalidFileNameChars();
        if (string.IsNullOrWhiteSpace(s))
        {
            s = Resources.NewFolderName;
        }
        while (encoding.GetByteCount(s) > maxFolderNameBytes && s.Length > 1)
        {
            s = s.Substring(0, s.Length - 1);
        }
        return Path.Combine(parentDir, s).Trim();
    }

    /// <summary>
    /// 譜面ファイル群を指定された別のディレクトリへマージ（統合移動）します。
    /// </summary>
    internal void MergeChartDirectory(string src, string dst, LibraryOperationNotices notices)
    {
        _ = MergeChartDirectory(src, dst, operationId: 0, notices);
    }

    /// <summary>
    /// 統合と必須保守を同じ生存権限で実行し、確定事実と保守の元失敗・取消を返します。
    /// </summary>
    /// <param name="src">統合元ディレクトリ。</param>
    /// <param name="dst">統合先ディレクトリ。</param>
    /// <param name="operationId">統合操作の診断識別子。</param>
    /// <param name="notices">この操作の案内を集める入れ物。拒否・失敗の案内を加え、呼出元が受付の解放後に表示します。</param>
    /// <param name="reportAtTerminal">結果に基づく失敗通知を呼出元の操作終端へ委ねるか。</param>
    /// <param name="capability">同じL受付の生存権限。省略時は新規受付を取得し、必須保守・後片付けまで保持します。借用時は外側が通知・cleanup終端まで保持します。</param>
    /// <returns>統合の永続確定とリソース保守の結果。保守失敗で確定済み統合を戻しません。</returns>
    internal DuplicateMergeMaintenanceReceipt MergeChartDirectory(string src, string dst, long operationId,
        LibraryOperationNotices notices, bool reportAtTerminal = false, LibraryFileMutationCapability capability = null)
    {
        return libraryMutationOwner.MergeChartDirectory(src, dst, operationId, notices, reportAtTerminal, capability);
    }

    /// <summary>
    /// 重複グループを、一つの受付と変更セッションでまとめて整理します。
    /// 二フォルダ以上のグループは移動元を順に KEEP へ統合して KEEP 直下の重複を整理し、一フォルダのグループはそのフォルダ直下の重複を整理します。
    /// カタログ・DB・索引・LR2同期・通知への反映と必須保守は、全グループの物理処理の後に一回だけ行います。
    /// </summary>
    /// <param name="request">処理するグループ。順序が処理順です。</param>
    /// <param name="operationId">診断識別子。</param>
    /// <param name="notices">この操作の案内を集める入れ物。操作全体の拒否の案内だけを加えます。</param>
    /// <param name="progress">グループの開始ごとと、全グループの物理処理の後・確定の前の反映段階への移行（<see cref="DuplicateBatchOrganizeProgressKind.Applying"/>。受理した操作は取消・停止の後も一回）の進捗の受け手。省略できます。</param>
    /// <param name="cancellationToken">取消の合図。グループの開始前にだけ効きます。</param>
    /// <param name="capability">同じ受付の生存権限。省略時は新規受付を取得し、必須保守・後片付けまで保持します。</param>
    /// <returns>操作全体の受取り、要求と同じ順のグループ結果、取消されたかどうか。</returns>
    internal DuplicateBatchOrganizeResult OrganizeDuplicateGroups(
        DuplicateBatchOrganizeRequest request,
        long operationId,
        LibraryOperationNotices notices,
        Action<DuplicateBatchOrganizeProgress> progress,
        CancellationToken cancellationToken,
        LibraryFileMutationCapability capability = null)
    {
        return libraryMutationOwner.OrganizeDuplicateGroups(request, operationId, notices, progress, cancellationToken, capability);
    }

    private IEnumerable<string> GetDuplicateInstallRepairPaths(ChartFile chart)
    {
        return catalogOwnedCollectionOwner.GetDuplicateInstallRepairPaths(
            chart,
            catalogOwnedCollectionOwner,
            LogInstallPerformance);
    }

    internal List<DuplicateInstallRepairConfirmation> GetDuplicateInstallRepairConfirmations(IEnumerable<ChartFile> charts)
    {
        if (charts == null)
        {
            throw new ArgumentNullException("charts");
        }
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockBMSFiles.GetReaderGuard())
            {
                List<DuplicateInstallRepairConfirmation> confirmations = [];
                foreach (ChartFile chart in charts.Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.InstallDestination)))
                {
                    string[] duplicatePaths = [.. GetDuplicateInstallRepairPaths(chart)];
                    if (duplicatePaths.Length > 0)
                    {
                        confirmations.Add(new DuplicateInstallRepairConfirmation(chart, duplicatePaths));
                    }
                }
                return confirmations;
            }
        }
    }

    /// <summary>同じ共通権限で修復を実行し、実移転・削除・終端の事実を返します。再実行やファイル状態からの成功推測は行いません。</summary>
    /// <param name="charts">修復対象の譜面。</param>
    /// <param name="approvedDuplicateRemovalChartPaths">利用者が判断した重複削除パス。削除しない判断は空の一覧です。重複の修復がある要求でnullを渡すと、物理処理の前に失敗します。</param>
    /// <param name="notices">この操作の案内を集める入れ物。拒否・失敗の案内を加え、呼出元が受付の解放後に表示します。</param>
    /// <param name="capability">受理済み操作の同じ生存権限。省略時は新規受付を判定します。</param>
    internal LibraryFixInstallationResult FixInstallationDirectoryCharts(IEnumerable<ChartFile> charts, IEnumerable<string> approvedDuplicateRemovalChartPaths, LibraryOperationNotices notices, LibraryFileMutationCapability capability = null)
    {
        return libraryMutationOwner.FixInstallationDirectoryCharts(charts, approvedDuplicateRemovalChartPaths, notices, capability);
    }

    internal bool HasAutoRenameAllChartFolderTargets(string parentDir = null)
    {
        bool hasTargets = false;
        libraryMutationOwner.RunWithFolderMoveReadLocks(
            () => hasTargets = HasActionableAutoRenamePlan(CreateAutoRenameAllChartFolderPlansUnsafe(parentDir)));
        return hasTargets;
    }

    private List<FolderAutoRenamePlan> CreateAutoRenameAllChartFolderPlansUnsafe(string parentDir)
    {
        return libraryMutationOwner.BuildAutoRenamePlansForSourceFolders(parentDir);
    }

    private static bool HasActionableAutoRenamePlan(IEnumerable<FolderAutoRenamePlan> plans)
    {
        return (plans ?? []).Any(plan => !string.IsNullOrWhiteSpace(plan?.SourceDirectory)
            && !string.IsNullOrWhiteSpace(plan.DestinationDirectory));
    }

    private void FlushAutoRenamePostCommitEffects(
        AutoRenameBatchResult result,
        ExceptionDispatchInfo primaryFailure,
        IEnumerable<Action> postLeaseNotifications,
        LibraryOperationNotices notices,
        bool reportAtTerminal = false)
    {
        ExceptionDispatchInfo firstFailure = primaryFailure ?? result?.PrimaryFailure;
        // required apply の失敗時は session が通常通知を公開リストへ入れません。
        // ここでは成否を再判定せず、失敗診断・集約 marker も含めて解放後に処理します。
        InvokePostLeaseNotificationsBestEffort(postLeaseNotifications);
        FlushAutoRenameDiagnostics(result, notices, reportAtTerminal);
        if (firstFailure != null && result == null)
        {
            firstFailure.Throw();
        }
    }

    private void FlushAutoRenameDiagnostics(AutoRenameBatchResult result, LibraryOperationNotices notices, bool reportAtTerminal)
    {
        foreach (AutoRenameBatchDiagnostic diagnostic in result?.Diagnostics ?? [])
        {
            if (diagnostic == null)
            {
                continue;
            }
            try
            {
                PublishAutoRenameDiagnostic(diagnostic, notices, reportAtTerminal);
            }
            catch (Exception exception)
            {
                LogAutoRenameDiagnosticFailure(
                    exception,
                    "auto_rename_diagnostic_publish_failed kind=" + diagnostic.Kind);
            }
        }
    }

    private static void LogAutoRenameDiagnosticFailure(Exception exception, string message)
    {
        try
        {
            NLogWrapper.FileLogger?.Warn(exception, message);
        }
        catch
        {
            // Diagnostic publication must never replace an operation result or
            // its primary exception.
        }
    }

    private void PublishAutoRenameDiagnostic(AutoRenameBatchDiagnostic diagnostic, LibraryOperationNotices notices, bool reportAtTerminal)
    {
        switch (diagnostic.Kind)
        {
            case AutoRenameBatchDiagnosticKind.PerformanceLog:
                if (!string.IsNullOrWhiteSpace(diagnostic.Message))
                {
                    libraryMutationOwner.LogInstallPerformance(diagnostic.Message);
                }
                break;
            case AutoRenameBatchDiagnosticKind.DriveRootSkipped:
                LibraryMutationOwner.AddDriveRootBmsSkippedNotice(notices);
                break;
            case AutoRenameBatchDiagnosticKind.RenamePlanFailed:
                if (!string.IsNullOrWhiteSpace(diagnostic.SourceDirectory)
                    && diagnostic.Failure != null)
                {
                    LibraryMutationOwner.AddRenameFailedNotice(notices, new FolderAutoRenamePlan
                    {
                        SourceDirectory = diagnostic.SourceDirectory,
                        FailureException = diagnostic.Failure
                    });
                }
                break;
            case AutoRenameBatchDiagnosticKind.SourceMissing:
                if (!string.IsNullOrWhiteSpace(diagnostic.SourceDirectory))
                {
                    LibraryMutationOwner.AddRenameFolderNotExistsNotice(notices, diagnostic.SourceDirectory);
                }
                break;
            case AutoRenameBatchDiagnosticKind.DestinationAlreadyExists:
                if (!string.IsNullOrWhiteSpace(diagnostic.SourceDirectory)
                    && !string.IsNullOrWhiteSpace(diagnostic.DestinationDirectory))
                {
                    LibraryMutationOwner.AddMoveDestinationAlreadyExistsNotice(
                        notices,
                        diagnostic.SourceDirectory,
                        diagnostic.DestinationDirectory);
                }
                break;
            case AutoRenameBatchDiagnosticKind.MoveFailed:
                if (!reportAtTerminal && !string.IsNullOrWhiteSpace(diagnostic.SourceDirectory)
                    && !string.IsNullOrWhiteSpace(diagnostic.DestinationDirectory))
                {
                    LibraryMutationOwner.AddFolderMoveFailedNotice(
                        notices,
                        diagnostic.SourceDirectory,
                        diagnostic.DestinationDirectory,
                        diagnostic.Failure ?? new IOException("Folder move failed."));
                }
                break;
            case AutoRenameBatchDiagnosticKind.ProgressReportFailed:
                NLogWrapper.FileLogger?.Warn(
                    diagnostic.Failure,
                    "auto_rename_progress_report_failed processed=" + diagnostic.Processed
                    + " total=" + diagnostic.Total);
                break;
        }
    }

    /// <summary>受付前の変更不要判定にも使う、既存設定に基づく純粋なフォルダ名正規化です。</summary>
    internal string NormalizeAutoRenameFolderName(string folderName)
        => libraryMutationOwner.NormalizeAutoRenameFolderName(folderName);

    private List<ChartFile> CreateDirectLibraryChartSnapshotsInFolders(IReadOnlyCollection<string> folderPaths)
    {
        return CreateOwnedDirectChildChartFilesUnsafe(
            folderPaths,
            includeWarningSnapshot: true,
            includeResourceReferences: false);
    }

    /// <summary>実変更範囲が保存済みLR2管理出力へ交差する場合だけPを非待機取得します。呼出元は停止・物理変更前に呼び、公開・通知・cleanup終端まで保持します。</summary>
    /// <param name="paths">固定した実sourceとdestination。全件譜面の走査は行いません。</param>
    /// <param name="recursive">祖先フォルダ全体の移動・削除も交差に含めるか。</param>
    /// <param name="lease">交差時のP所有lease。非交差はnull、Busyは未取得です。</param>
    /// <param name="capability">外側の生存L権限。既存P権限があれば借用し、外側の権限を解放しません。</param>
    /// <param name="optionsSnapshot">同一取り込み操作で固定した設定。省略時は現在設定を捕捉します。</param>
    /// <returns>非交差または取得/借用成功ならtrue。Busyはfalseで返し、外側が結果を通知します。</returns>
    internal bool TryEnterManagedOutputMutation(IEnumerable<string> paths, bool recursive,
        out LibraryFileMutationLease lease, LibraryFileMutationCapability capability, BmsLibraryOptionsSnapshot optionsSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(capability);
        capability.Validate(OperationAdmission);
        return lr2SynchronizationOwner.TryEnterManagedOutputMutation(paths, recursive, out lease, capability, optionsSnapshot: optionsSnapshot);
    }

    /// <summary>
    /// 譜面フォルダを新しい名前にリネームし、song.db のパス情報を更新します。
    /// </summary>
    internal void RenameChartFolder(string srcDir, string newName, LibraryOperationNotices notices, bool? unregister = false, bool renameRootFolder = false)
    {
        RenameChartFolderWithReceipt(srcDir, newName, notices, unregister, renameRootFolder);
    }

    /// <summary>受理済みLの内側で手動改名の正規化済み宛先と実移動を確定します。呼出元が同じ実移動からPと停止の必要性を判定します。</summary>
    internal FolderMoveBatch PrepareChartFolderRename(string srcDir, string newName, bool renameRootFolder = false)
        => LibraryFolderMoveCoordinator.PrepareChartFolderRename(libraryMutationOwner, srcDir, newName, renameRootFolder);

    /// <summary>
    /// 同じ受付の生存権限でフォルダ名を変更し、確定事実を返します。
    /// 結果に基づく失敗通知は明示した終端担当へ委ね、事前検査と従来入口の通知を維持します。
    /// 準備済み結果がある場合は正規化と実対象の確定を繰り返しません。
    /// </summary>
    /// <param name="preparedBatch">同じ受理操作で停止前に確定した診断計画と実移動。</param>
    internal LibraryMutationSessionReceipt RenameChartFolderWithReceipt(
        string srcDir,
        string newName,
        LibraryOperationNotices notices,
        bool? unregister = false,
        bool renameRootFolder = false,
        bool reportAtTerminal = false, LibraryFileMutationCapability capability = null, FolderMoveBatch preparedBatch = null)
    {
        ArgumentNullException.ThrowIfNull(notices);
        if (srcDir == null)
        {
            throw new ArgumentNullException(nameof(srcDir));
        }
        if (newName == null)
        {
            throw new ArgumentNullException(nameof(newName));
        }
        if (TryBlockCatalogFileMutation(nameof(RenameChartFolder), notices, capability: capability))
        {
            return null;
        }
        return LibraryFolderMoveCoordinator.RenameChartFolderWithReceipt(
            libraryMutationOwner,
            srcDir,
            newName,
            unregister,
            renameRootFolder,
            notices,
            reportAtTerminal, capability, preparedBatch);
    }

    internal void MoveLibraryRootFolder(IEnumerable<LibraryChartRef> charts, string dstDir, LibraryOperationNotices notices, bool? unregister = false)
    {
        MoveLibraryRootFolderWithReceipt(charts, dstDir, notices, unregister);
    }

    /// <summary>取得済みLの内側で実移動計画を一回固定します。短いモデル保護を解放してから条件付きP・停止へ進みます。</summary>
    internal FolderMoveBatch PrepareLibraryRootMoveBatch(IEnumerable<LibraryChartRef> charts, string destination)
    {
        List<FolderAutoRenamePlan> plans = null;
        libraryMutationOwner.RunWithFolderMoveSnapshotLocks(() => plans = libraryMutationOwner.BuildRootFolderMovePlans(
            charts.Select(chart => chart.ToChartFileIdentity()), destination));
        return new FolderMoveBatch(plans);
    }

    /// <summary>同じ受付の生存権限で確定済みの実移動を適用し、操作単位の確定事実を返します。失敗通知を終端担当へ委ねられます。</summary>
    /// <param name="preparedBatch">同じ受理操作で停止前に確定した診断計画と実移動。直接入口ではこの受付内で捕捉します。</param>
    internal LibraryMutationSessionReceipt MoveLibraryRootFolderWithReceipt(
        IEnumerable<LibraryChartRef> charts,
        string dstDir,
        LibraryOperationNotices notices,
        bool? unregister = false,
        bool reportAtTerminal = false, LibraryFileMutationCapability capability = null, FolderMoveBatch preparedBatch = null)
    {
        ArgumentNullException.ThrowIfNull(notices);
        if (charts == null)
        {
            throw new ArgumentNullException(nameof(charts));
        }
        if (dstDir == null)
        {
            throw new ArgumentNullException(nameof(dstDir));
        }
        if (TryBlockCatalogFileMutation(nameof(MoveLibraryRootFolder), notices, capability: capability))
        {
            return LibraryMutationSessionReceipt.Empty;
        }
        return LibraryFolderMoveCoordinator.MoveLibraryRootFolderWithReceipt(
            libraryMutationOwner,
            charts,
            dstDir,
            unregister,
            notices,
            reportAtTerminal, capability, preparedBatch);
    }

    /// <summary>
    /// Creates a read-only install-destination overlay chart reference snapshot for diagnostics and tests.
    /// </summary>
    /// <returns>The install-destination overlay chart reference snapshot.</returns>
    internal InstallDestinationOverlayChartRefSnapshot CreateInstallDestinationOverlayChartRefSnapshotForDiagnostics()
    {
        return installDestinationStateOwner.CreateOverlaySnapshot(out _);
    }

    private RenameInvalidExtensionOutcome ProcessInvalidExtensionRename(ChartFile sourceFile, string requestedPath, bool removeFromLibraryOnSuccess)
    {
        _ = removeFromLibraryOnSuccess;
        return libraryFileOperationsService.ProcessInvalidExtensionRename(
            sourceFile,
            requestedPath,
            fileMutationService,
            targetOnlyFileMutationOptions,
            info => NLogWrapper.FileLogger?.Info(info),
            (ex, message) => NLogWrapper.FileLogger?.Warn(ex, message));
    }

    private string GetNonConflictingPathWithSuffix(string requestedPath)
    {
        return libraryFileOperationsService.GetNonConflictingPathWithSuffix(requestedPath);
    }

    private string TryComputeFileMd5ForPath(string filePath, string logCategory = null)
    {
        return libraryFileOperationsService.TryComputeFileMd5ForPath(filePath, logCategory, info => NLogWrapper.FileLogger?.Info(info));
    }

    internal void RenameBMSFilesExtensions(IEnumerable<ChartFile> charts, string newExt, LibraryOperationNotices notices, bool? unregister = false)
    {
        ArgumentNullException.ThrowIfNull(notices);
        if (TryBlockCatalogFileMutation(nameof(RenameBMSFilesExtensions), notices))
        {
            return;
        }
        InvalidExtensionRenameCoordinator.RenameBMSFilesExtensions(
            libraryMutationOwner,
            charts,
            newExt,
            unregister,
            notices);
    }

    /// <summary>確認前に固定した拡張子別の対象を、一つの所持変更セッションで実行します。</summary>
    /// <param name="batches">最初の確認前にprepareした固定対象と変更先拡張子。</param>
    /// <param name="notices">この操作の案内を集める入れ物。拒否・失敗の案内を加え、呼出元が受付の解放後に表示します。</param>
    /// <param name="unregister">成功した対象を所持カタログから登録解除するか。</param>
    /// <returns>一回のセッションの確定結果。未受理の場合は空の結果。</returns>
    internal LibraryMutationSessionReceipt RenameBMSFilesExtensionsWithReceipt(
        IEnumerable<LibraryFileExtensionRenameBatch> batches,
        LibraryOperationNotices notices,
        bool? unregister = false, LibraryFileMutationCapability capability = null)
    {
        ArgumentNullException.ThrowIfNull(notices);
        if (TryBlockCatalogFileMutation(nameof(RenameBMSFilesExtensionsWithReceipt), notices, capability: capability))
        {
            return LibraryMutationSessionReceipt.Empty;
        }
        return InvalidExtensionRenameCoordinator.RenameBMSFilesExtensionsWithReceipt(
            libraryMutationOwner,
            batches,
            unregister, notices, capability);
    }

    /// <summary>保留譜面の拡張子を同じ受理済み権限で変更し、実変更を一つのセッションへ反映します。</summary>
    internal void RenamePendingBmsFormatChartFileExtensions(IEnumerable<ChartFile> charts, string newExt, LibraryOperationNotices notices, LibraryFileMutationCapability capability = null)
    {
        InvalidExtensionRenameCoordinator.RenamePendingBmsFormatChartFileExtensions(
            libraryMutationOwner,
            charts,
            newExt, notices, capability);
    }

    /// <summary>削除の最初の確認前に、現在hash・安全属性と確認候補を固定します。</summary>
    internal LibraryChartRemovalPreflight PrepareLibraryChartRemoval(IEnumerable<LibraryChartRef> charts)
        => libraryMutationOwner.PrepareLibraryChartRemoval(charts);

    /// <summary>確認前に固定した同じ要求を自己受付で削除し、自己所有L/Pの解放後に今回root保留通知を公開します。</summary>
    internal LibraryChartRemovalOutcome RemoveLibraryCharts(LibraryChartRemovalPreflight prepared,
        bool sendToRecycleBin, IEnumerable<string> approvedWholeFolderDeletePaths, LibraryOperationNotices notices)
    {
        Action publication = null;
        try { return libraryMutationOwner.RemoveLibraryCharts(prepared, sendToRecycleBin, approvedWholeFolderDeletePaths, notices, null, out publication); }
        finally { publication?.Invoke(); }
    }

    /// <summary>実親受付を借用して削除し、今回root再評価の純保留通知だけを親終端へ返します。例外時も捕捉済み通知を親が回収します。</summary>
    /// <param name="prepared">確認前に固定した削除要求。</param>
    /// <param name="sendToRecycleBin">ごみ箱へ送る場合はtrue。</param>
    /// <param name="approvedWholeFolderDeletePaths">承認済みのwhole削除scope。</param>
    /// <param name="notices">この操作の案内を集める入れ物。拒否の案内を加え、呼出元が受付の解放後に表示します。</param>
    /// <param name="capability">解放まで親が所有する生存権限。</param>
    /// <param name="publication">親L/P解放後に実行する今回の純通知。scope・guard・DB更新を保持しません。</param>
    internal LibraryChartRemovalOutcome RemoveLibraryCharts(LibraryChartRemovalPreflight prepared,
        bool sendToRecycleBin, IEnumerable<string> approvedWholeFolderDeletePaths, LibraryOperationNotices notices, LibraryFileMutationCapability capability, out Action publication)
    {
        ArgumentNullException.ThrowIfNull(capability);
        return libraryMutationOwner.RemoveLibraryCharts(prepared, sendToRecycleBin, approvedWholeFolderDeletePaths, notices, capability, out publication);
    }

    /// <summary>拡張子変更の確認前に生存tokenの現在値と安全属性を固定します。</summary>
    internal LibraryFileExtensionRenameBatch PrepareLibraryFileExtensionRenameBatch(IEnumerable<ChartFile> charts, string newExtension)
        => libraryMutationOwner.PrepareLibraryFileExtensionRenameBatch(charts, newExtension);

    /// <summary>保留譜面の物理削除と一括確定を実行します。受理済み権限は借用し、外側が後片付け終端まで保持します。</summary>
    internal void RemovePendingCharts(IEnumerable<ChartFile> charts, LibraryOperationNotices notices, bool sendToRecycleBin = true, bool deleteContainingPackageFoldersWhenNoBms = false, LibraryFileMutationCapability capability = null)
    {
        libraryMutationOwner.RemovePendingCharts(
            charts,
            sendToRecycleBin,
            deleteContainingPackageFoldersWhenNoBms, notices, capability);
    }

    private void InvokePostLeaseNotificationsBestEffort(IEnumerable<Action> notifications)
    {
        foreach (Action notification in notifications ?? [])
        {
            TryInvokePostLeaseNotification(notification, "library_mutation_post_lease_notification_failed");
        }
    }

    /// <summary>
    /// playlist entry が持つ level を LR2 song row へ反映します。
    /// これは LR2 互換の BMS-only writeback であり、bmson storage row は更新しません。
    /// </summary>
    /// <param name="bmsTable">参照元 playlist。</param>
    internal BmsFileLevelOverwriteOutcome ReplaceBmsFileLevelByTableEntryLevel(BMSTable bmsTable)
    {
        if (bmsTable == null)
        {
            return BmsFileLevelOverwriteOutcome.NotStarted;
        }
        if (TryBlockLr2SongDbSyncMutation(nameof(ReplaceBmsFileLevelByTableEntryLevel)))
        {
            return BmsFileLevelOverwriteOutcome.BlockedByLr2Synchronization;
        }
        using LibraryFileMutationLease mutationReservation = TryBeginLr2SongDbSyncBlockedMutation(
            nameof(ReplaceBmsFileLevelByTableEntryLevel));
        if (mutationReservation == null)
        {
            return BmsFileLevelOverwriteOutcome.BlockedByLr2Synchronization;
        }
        using LibraryFileMutationCapability mutationCapability = mutationReservation.CreateMutationCapability();
        IReadOnlyList<ChartFile> changed;
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockBMSFiles.GetWriterGuard())
            {
                List<ChartFile> bmsFiles = [.. from file in _BMSFiles ?? []
                                             where file != null && !string.IsNullOrWhiteSpace(file.Md5) && !string.IsNullOrWhiteSpace(file.Path)
                                             join entry in from entry in bmsTable.GetEntriesExceptDummy()
                                                           where !entry.is_removed && entry.level.HasValue
                                                           select entry on file.Md5 equals entry.md5
                                             select ApplyPlaylistEntryLevel(file, entry.level) into file
                                             where file != null
                                             select file];
                changed = catalogMutationOwner.ApplyPlaylistLevelRows(bmsFiles);
            }
        }
        mutationCapability.Dispose();
        mutationReservation.Dispose();
        libraryMutationOwner.DispatchWarningPresentationChanged("playlist_level_changed", changedCharts: changed, basicValuesChanged: true);
        return BmsFileLevelOverwriteOutcome.Completed;
    }

    /// <summary>
    /// playlist entry の level を LR2 song row の level 値へ正規化して書き込みます。
    /// </summary>
    /// <param name="file">更新対象の LR2 song row。</param>
    /// <param name="entryLevel">playlist entry 側の level。</param>
    /// <returns>更新後の BMS storage row。入力が不完全、または元のLEVELがInt32の上限を超える場合は null。</returns>
    private static ChartFile ApplyPlaylistEntryLevel(ChartFile file, double? entryLevel)
    {
        if (file == null || !entryLevel.HasValue || entryLevel.Value > int.MaxValue)
        {
            return null;
        }
        int level = entryLevel.Value < 0.0 ? 0 : (int)entryLevel.Value;
        return file with { Level = level, LevelText = level.ToString(CultureInfo.InvariantCulture) };
    }

}
