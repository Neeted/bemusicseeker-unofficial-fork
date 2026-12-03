using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using static BeMusicSeeker.Models.BmsLibraryInternal.Lr2SongDbSyncInputSurfaceHelper;

namespace BeMusicSeeker.Models;

public partial class BMSLibrary
{
    /// <summary>
    /// Owns the LR2 synchronization request lifecycle and its cross-route state.
    /// The facade exposes only the application-facing observable projection.
    /// </summary>
    internal sealed class Lr2SynchronizationOwner :
        ILr2PlaylistFolderSynchronizationPort,
        ICatalogWriteFailureSink
    {
        private readonly ILr2SynchronizationDataPort data;

        private readonly ILr2SynchronizationRuntimePort runtime;

        private readonly ILr2SynchronizationProjectionPort projection;

        private readonly Action<string> queueObservablePropertyChange;

        private readonly ChartFileOperationSynchronizer operationAdmission;

        private readonly IRootFileEnumerator rootFileEnumerator;




        /// <summary>LR2準備・同期を生存する共通受付の権限で実行し、独立した同期版と状態を管理します。</summary>
        /// <param name="operationAdmission">準備から状態保存・後片付けまで保持する共通受付。</param>
        /// <param name="rootFileEnumerator">入力更新とLR2が共用するグループ列挙境界。nullは通常の列挙経路です。</param>
        /// <param name="playlistOperationAdmission">構成の寿命で共有するP受付。省略時は独立構成の専用受付を作ります。同期状態や終了状態はこのownerだけが所有します。</param>
        internal Lr2SynchronizationOwner(
            ILr2SynchronizationDataPort data,
            ILr2SynchronizationRuntimePort runtime,
            ILr2SynchronizationProjectionPort projection,
            Action<string> queueObservablePropertyChange,
            ChartFileOperationSynchronizer operationAdmission,
            IRootFileEnumerator rootFileEnumerator = null,
            ChartFileOperationSynchronizer playlistOperationAdmission = null)
        {
            PlaylistOperationAdmission = playlistOperationAdmission ?? new ChartFileOperationSynchronizer();
            this.rootFileEnumerator = rootFileEnumerator;
            this.operationAdmission = operationAdmission ?? throw new ArgumentNullException(nameof(operationAdmission));
            this.data = data ?? throw new ArgumentNullException(nameof(data));
            this.runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            this.projection = projection ?? throw new ArgumentNullException(nameof(projection));
            this.queueObservablePropertyChange = queueObservablePropertyChange
                ?? throw new ArgumentNullException(nameof(queueObservablePropertyChange));
        }

        /// <summary>モデルの変更権限を発行する共通受付。</summary>
        internal ChartFileOperationSynchronizer OperationAdmission => operationAdmission;

        /// <summary>構成から接続されたP受付。再構築前後で生存権限を借用できますが、個別のstore・対象・終了状態の有効性は変えません。</summary>
        internal ChartFileOperationSynchronizer PlaylistOperationAdmission { get; }

        /// <summary>実変更scopeが現行管理領域へ交差する場合だけPを非待機取得します。非交差ではleaseはnullです。</summary>
        /// <param name="paths">最初の副作用前に固定した実変更先と変更元。</param>
        /// <param name="recursive">祖先フォルダの移動・再帰削除も交差として扱うか。</param>
        /// <param name="lease">交差時に後片付けまで保持するP。競合時は取得せずfalseを返します。</param>
        internal bool TryEnterManagedOutputMutation(IEnumerable<string> paths, bool recursive, out LibraryFileMutationLease lease, LibraryFileMutationCapability capability = null, IEnumerable<string> recursivePaths = null, BmsLibraryOptionsSnapshot optionsSnapshot = null)
        {
            lease = null;
            BmsLibraryOptionsSnapshot options = optionsSnapshot ?? CurrentOptionsSnapshot;
            if (!options.OperationModeLR2DB) { return true; }
            if (capability?.PlaylistCapability != null)
            {
                lease = PlaylistOperationAdmission.Borrow(capability.PlaylistCapability);
                return true;
            }
            if (!IntersectsManagedOutput(paths, recursive, recursivePaths, options)) { return true; }
            if (!PlaylistOperationAdmission.TryEnter(out IDisposable accepted)) { return false; }
            lease = (LibraryFileMutationLease)accepted;
            return true;
        }

        /// <summary>
        /// パスが現行の管理領域（出力基点そのものと表の出力ディレクトリ）と同一・配下か、再帰対象が管理領域を含むかを判定します。Pは取得しません。
        /// </summary>
        /// <param name="paths">判定する物理パス。</param>
        /// <param name="recursive">すべてのパスについて、祖先側の移動・再帰削除も交差として扱うか。</param>
        /// <param name="recursivePaths">個別に再帰として扱う物理パス。</param>
        /// <param name="options">同じ操作で捕捉した設定。</param>
        private bool IntersectsManagedOutput(IEnumerable<string> paths, bool recursive, IEnumerable<string> recursivePaths, BmsLibraryOptionsSnapshot options)
        {
            var regions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string directory in new[] { options.LR2CustomFolderOutputBaseDir, options.LR2CustomFolderOutputBaseDirRootType }
                .Concat(options.LR2CustomFolderAdditionalOutputBaseDirs))
            {
                if (!string.IsNullOrWhiteSpace(directory)) { regions.Add(directory); }
            }
            // 正本の対象数だけを読み、全所持譜面を列挙しません。読取不能は元例外で止めます。
            regions.UnionWith(data.CaptureLr2SongDbSyncAppManagedOutputScope(options, throwOnFailure: true).Directories);
            var recursiveTargets = new HashSet<string>(recursivePaths ?? [], StringComparer.OrdinalIgnoreCase);
            return (paths ?? []).Concat(recursiveTargets).Where(path => !string.IsNullOrWhiteSpace(path)).Any(path => regions.Any(region =>
                CustomFolderOutputBaseSearchRootSyncService.IsSameOrNestedDirectory(path, region)
                || ((recursive || recursiveTargets.Contains(path)) && CustomFolderOutputBaseSearchRootSyncService.IsSameOrNestedDirectory(region, path))));
        }

        internal object RequestGate { get; } = new();

        internal object StatusGate { get; } = new();

        internal object ScanSurfaceGate { get; } = new();


        internal int RequestedVersion { get; set; }

        internal int CompletedVersion { get; set; }

        internal int FailedVersion { get; set; }

        internal bool Running { get; set; }



        internal CancellationTokenSource Cancellation { get; set; }

        internal Lr2SongDbSyncStatusSnapshot Status { get; set; } = new()
        {
            Status = Lr2SongDbSyncStatusKind.NotNeeded
        };


        internal CustomFolderOutputPhysicalSurface AppManagedCustomFolderOutputPhysicalSurface { get; set; } = new(
            new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase),
            discoveryComplete: false);





        internal bool ObservableRunning { get; set; }

        internal int ObservableRequestedVersion { get; set; }

        internal int ObservableCompletedVersion { get; set; }

        internal int ObservableFailedVersion { get; set; }

        internal int ObservableTotalCount { get; set; }

        internal int ObservableProcessedCount { get; set; }

        internal string ObservableStage { get; set; } = string.Empty;

        internal int ObservableStageProcessedCount { get; set; }

        internal int ObservableStageTotalCount { get; set; }

        internal string ObservableFailureMessage { get; set; } = string.Empty;

        internal int ObservableStatusVersion { get; set; }

        internal BmsLibraryOptionsSnapshot CurrentOptionsSnapshot =>
            data.CurrentOptionsSnapshot;

        CustomFolderOutputPhysicalSurface ILr2PlaylistFolderSynchronizationPort.GetCurrentAppManagedCustomFolderOutputPhysicalSurface() =>
            GetCurrentAppManagedCustomFolderOutputPhysicalSurface();

        Lr2FolderFileDbSyncResult ILr2PlaylistFolderSynchronizationPort.SyncPlaylistLr2FolderFileRows(
            string operation,
            Lr2FolderFileDbSyncRequest request,
            LibraryFileMutationCapability mutationCapability) =>
            SyncPlaylistLr2FolderFileRows(operation, request, mutationCapability);

        /// <summary>同じ操作で捕捉した設定から生成管理領域を構成します。最新性確認での省略時は現設定を使います。</summary>
        /// <param name="options">受理済み操作の変更不能設定。nullは現設定を捕捉します。</param>
        internal Lr2SongDbSyncAppManagedOutputScope CreateLr2SongDbSyncAppManagedOutputScope(BmsLibraryOptionsSnapshot options = null)
        {
            Lr2SongDbSyncAppManagedOutputScope scope =
                data.CaptureLr2SongDbSyncAppManagedOutputScope(options ?? data.CurrentOptionsSnapshot);
            if (!scope.IsComplete)
            {
                BMSLibrary.LogInstallPerformanceWarn(
                    "lr2folder_app_managed_output_scope failed");
            }
            return scope;
        }

        /// <summary>生存する共通権限と捕捉した設定入力で組込folder行を同期し、後続全体同期へ準備入力を返します。</summary>
        internal Lr2SongDbSyncPreparedDataSurface SyncLr2BuiltinCustomFolderRows(
            string reason,
            LibraryFileMutationCapability mutationCapability,
            BmsLibraryOptionsSnapshot options = null)
        {
            RequireMutationCapability(mutationCapability);
            options ??= CurrentOptionsSnapshot;
            if (options?.OperationModeLR2DB != true)
            {
                return Lr2SongDbSyncPreparedDataSurface.Empty;
            }

            List<string> builtinSourceDirectories = CreateLr2SongDbSyncBuiltinFolderSourceDirectories(options);
            Lr2FolderFileCandidateSnapshot candidates = builtinSourceDirectories.Count > 0
                ? CreateLr2SongDbSyncLr2FolderFileCandidates(
                    builtinSourceDirectories,
                    options.LR2RootPath,
                    CreateCurrentLr2BuiltinCustomFolderSettings(DateTime.UtcNow))
                : new Lr2FolderFileCandidateSnapshot(
                    [],
                    new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase),
                    discoveryComplete: true);
            var request = new Lr2SongDbSyncRequest
            {
                RootDirectories = [],
                Lr2FolderDiscoveryDirectories = builtinSourceDirectories,
                Lr2FolderPruneDirectories = CreateLr2BuiltinCustomFolderPruneDirectories(),
                Lr2FolderFilePaths = candidates.Paths,
                Lr2FolderFileEntries = candidates.EntriesByPath,
                Lr2FolderFileDiscoveryComplete = candidates.DiscoveryComplete,
                Lr2RootPath = options.LR2RootPath,
                Lr2NormalCustomFolderOutputBaseDir = options.LR2CustomFolderOutputBaseDir,
                Lr2AdditionalNormalCustomFolderOutputBaseDirs = options.LR2CustomFolderAdditionalOutputBaseDirs,
                Lr2RootCustomFolderOutputBaseDir = options.LR2CustomFolderOutputBaseDirRootType,
                Lr2BuiltinFolderSourceDirectories = builtinSourceDirectories
            };
            PrepareLr2FolderParentDirectoryEntrySurface(request);
            Lr2TextMetadataCandidateSnapshot textMetadataSnapshot = CreateLr2PreparedTextMetadataCandidates(
                builtinSourceDirectories,
                request.DirectoryEntries.Keys);
            ApplyLr2TextMetadataCandidatesToRequest(request, textMetadataSnapshot, builtinSourceDirectories);
            return new Lr2SongDbSyncPreparedDataSurface(
                builtinSourceDirectories,
                candidates.Paths,
                candidates.EntriesByPath,
                request.DirectoryEntries,
                textMetadataSnapshot.FolderInfoCandidates.Paths,
                textMetadataSnapshot.FolderInfoCandidates.EntriesByPath,
                textMetadataSnapshot.TextFileDirectories,
                candidates.DiscoveryComplete);
        }

        /// <summary>受理済み設定後更新を、共通受付と物理変更権限を揃えて実終端まで実行します。</summary>
        /// <param name="reason">設定変更の既存受付理由。</param>
        /// <param name="capability">設定側が保持する共通権限。nullは新しい非待機受付です。</param>
        /// <param name="playlistCapability">同じ設定保存の局所権限。管理外探索も両受付を保持し、開始競合を元Busy失敗として返します。</param>
        /// <returns>実行した外部LR2行更新・cleanupの終端Task。元失敗・取消を伝播します。</returns>
        internal Task SyncExternalLr2FolderRowsForCustomFolderOutputBaseChangeAsync(string reason, LibraryFileMutationCapability capability = null, LibraryFileMutationCapability playlistCapability = null)
        {
            if (CurrentOptionsSnapshot?.OperationModeLR2DB != true)
            {
                return Task.CompletedTask;
            }

            using LibraryFileMutationLease mutationLease = capability == null
                ? TryBeginMutation("lr2folder_settings_output_base_sync")
                : operationAdmission.Borrow(capability);
            if (mutationLease == null) { throw new InvalidOperationException(Resources.Warn_LibraryOperationBusy); }
            playlistCapability ??= capability?.PlaylistCapability;
            LibraryFileMutationLease playlistLease;
            if (playlistCapability != null) { playlistLease = PlaylistOperationAdmission.Borrow(playlistCapability); }
            else if (PlaylistOperationAdmission.TryEnter(out IDisposable acquired)) { playlistLease = (LibraryFileMutationLease)acquired; }
            else { throw new InvalidOperationException(Resources.Warn_LibraryOperationBusy); }
            using LibraryFileMutationLease playlistOperation = playlistLease;
            using LibraryFileMutationCapability playlistAuthority = playlistLease.CreateMutationCapability();
            playlistCapability = playlistAuthority;
            BmsLibraryOptionsSnapshot options = CurrentOptionsSnapshot;
            using (LibraryFileMutationCapability mutationCapability = mutationLease.CreateMutationCapability())
            {
                if (options?.OperationModeLR2DB != true)
                {
                    return Task.CompletedTask;
                }

                var stopwatch = Stopwatch.StartNew();
                Lr2SearchRootSnapshot rootSnapshot = data.CaptureBmsDirectories(options);
                List<string> roots = [.. rootSnapshot.Roots];
                List<string> builtinSourceDirectories = CreateLr2SongDbSyncBuiltinFolderSourceDirectories(options);
                List<string> discoveryDirectories = NormalizeDistinctDirectories(CreateLr2SongDbSyncLr2FolderDiscoveryDirectories(roots, options));
                Lr2SongDbSyncAppManagedOutputScope appManagedOutputScope = CreateLr2SongDbSyncAppManagedOutputScope(options);
                if (!appManagedOutputScope.IsComplete)
                {
                    BMSLibrary.LogInstallPerformance("lr2folder_settings_output_base_sync skipped"
                        + " reason=" + (reason ?? "unknown")
                        + " detail=app_managed_scope_incomplete"
                        + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                    return Task.CompletedTask;
                }

                Lr2FolderFileCandidateSnapshot candidates = discoveryDirectories.Count > 0
                    ? CreateLr2SongDbSyncLr2FolderFileCandidates(
                        discoveryDirectories,
                        options.LR2RootPath,
                        CreateCurrentLr2BuiltinCustomFolderSettings(DateTime.UtcNow),
                        appManagedOutputScope.Directories)
                    : new Lr2FolderFileCandidateSnapshot(
                        [],
                        new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase),
                        discoveryComplete: true);
                candidates = Lr2FolderFileDiscoveryService.ExcludeAppManagedOutputCandidates(
                    candidates.Paths,
                    candidates.EntriesByPath,
                    appManagedOutputScope.FilePaths,
                    candidates.DiscoveryComplete,
                    out int appManagedCandidateCount,
                    appManagedOutputScope.Directories);

                List<string> pruneDirectories = NormalizeDistinctDirectories(
                    CreateLr2SongDbSyncLr2FolderPruneDirectories(roots, builtinSourceDirectories, options: options));
                var request = new Lr2SongDbSyncRequest
                {
                    RootDirectories = roots,
                    Lr2FolderDiscoveryDirectories = discoveryDirectories,
                    Lr2FolderPruneDirectories = pruneDirectories,
                    Lr2FolderFilePaths = candidates.Paths,
                    Lr2FolderFileEntries = candidates.EntriesByPath,
                    Lr2FolderFileDiscoveryComplete = candidates.DiscoveryComplete,
                    Lr2RootPath = options.LR2RootPath,
                    Lr2NormalCustomFolderOutputBaseDir = options.LR2CustomFolderOutputBaseDir,
                    Lr2AdditionalNormalCustomFolderOutputBaseDirs = options.LR2CustomFolderAdditionalOutputBaseDirs,
                    Lr2RootCustomFolderOutputBaseDir = options.LR2CustomFolderOutputBaseDirRootType,
                    Lr2BuiltinFolderSourceDirectories = builtinSourceDirectories
                };
                PrepareLr2FolderParentDirectoryEntrySurface(request);
                Lr2TextMetadataCandidateSnapshot textMetadataSnapshot = CreateLr2PreparedTextMetadataCandidates(
                    request.Lr2FolderDiscoveryDirectories,
                    request.DirectoryEntries.Keys);
                ApplyLr2TextMetadataCandidatesToRequest(request, textMetadataSnapshot, request.Lr2FolderDiscoveryDirectories);
                Lr2FolderFileDbSyncResult syncResult = SyncLr2FolderFileRows(
                    options,
                    request,
                    reason,
                    "lr2folder_settings_output_base_sync",
                    allowPrune: true,
                    pruneExcludedDirectories: appManagedOutputScope.Directories,
                    pruneExcludedPaths: appManagedOutputScope.PruneExcludedPaths,
                    scopeReadLr2FolderRowsOnly: true,
                    mutationCapability: mutationCapability);
                BMSLibrary.LogInstallPerformance("lr2folder_settings_output_base_sync summary"
                    + " reason=" + (reason ?? "unknown")
                    + " roots=" + roots.Count
                    + " discoveryDirs=" + discoveryDirectories.Count
                    + " candidates=" + candidates.Paths.Count
                    + " appManagedFiltered=" + appManagedCandidateCount
                    + " pruneDirs=" + pruneDirectories.Count
                    + " existingRows=" + (syncResult?.ExistingReadCount ?? 0)
                    + " upserted=" + (syncResult?.UpsertedCount ?? 0)
                    + " deleted=" + (syncResult?.DeletedCount ?? 0)
                    + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
            }

            return Task.CompletedTask;
        }

        internal Lr2BuiltinCustomFolderSettings CreateCurrentLr2BuiltinCustomFolderSettings(DateTime nowUtc, BmsLibraryOptionsSnapshot options = null)
        {
            Lr2ConfigSnapshot config = options?.Lr2Input ?? data.CaptureLr2Config();
            return Lr2BuiltinCustomFolderSettings.CreateFromAddDates(
                config,
                data.CaptureBmsFilesSnapshot()
                    .Where(file => !string.IsNullOrWhiteSpace(file.Path))
                    .Select(file => file.AddDate),
                nowUtc);
        }

        internal List<string> CreateLr2SongDbSyncBuiltinFolderSourceDirectories(BmsLibraryOptionsSnapshot options = null)
        {
            options ??= data.CurrentOptionsSnapshot;
            return Lr2FolderFileDiscoveryService.CreateBuiltinFolderSourceDirectories(options.LR2RootPath);
        }

        internal List<string> CreateLr2SongDbSyncLr2FolderPruneDirectories(
            IEnumerable<string> rootDirectories,
            IEnumerable<string> builtinSourceDirectories,
            bool includeAppManagedOutputDirectories = true,
            BmsLibraryOptionsSnapshot options = null)
        {
            options ??= data.CurrentOptionsSnapshot;
            return Lr2FolderFileDiscoveryService.CreatePruneDirectories(
                rootDirectories,
                CreateNormalCustomFolderOutputBaseDirectories(options),
                options.LR2CustomFolderOutputBaseDirRootType,
                builtinSourceDirectories,
                includeAppManagedOutputDirectories);
        }

        private List<string> CreateNormalCustomFolderOutputBaseDirectories(BmsLibraryOptionsSnapshot options = null)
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

        private Lr2FolderFileCandidateSnapshot CreateLr2SongDbSyncLr2FolderFileCandidates(
            IEnumerable<string> rootDirectories,
            string lr2RootPath,
            Lr2BuiltinCustomFolderSettings builtinCustomFolderSettings,
            IEnumerable<string> excludedDirectories = null)
        {
            return Lr2FolderFileDiscoveryService.CreateFileCandidates(
                rootDirectories,
                lr2RootPath,
                builtinCustomFolderSettings,
                BMSLibrary.LogEverythingScan,
                data.EverythingNative,
                excludedDirectories,
                rootFileEnumerator);
        }

        private static List<string> NormalizeDistinctDirectories(IEnumerable<string> directories)
        {
            return [.. (directories ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(BMSLibrary.SafeFullPathOrOriginal)
                .Select(path => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
        }

        private static long RestartElapsed(Stopwatch stopwatch)
        {
            long elapsedMs = stopwatch.ElapsedMilliseconds;
            stopwatch.Restart();
            return elapsedMs;
        }

        private void PrepareLr2FolderParentDirectoryEntrySurface(Lr2SongDbSyncRequest request)
        {
            if (request == null)
            {
                return;
            }

            var stopwatch = Stopwatch.StartNew();
            var stopwatchStage = Stopwatch.StartNew();
            IReadOnlyCollection<string> parentDirectoryTargets = Lr2FolderPhysicalParentDirectoryTargetHelper.CreateTargets(
                (request.Lr2FolderFilePaths ?? []).Concat(request.Lr2FolderFileEntries?.Keys ?? []),
                request.RootDirectories,
                request.Lr2NormalCustomFolderOutputBaseDir,
                request.Lr2AdditionalNormalCustomFolderOutputBaseDirs,
                request.Lr2RootCustomFolderOutputBaseDir,
                request.Lr2BuiltinFolderSourceDirectories);
            long targetMs = RestartElapsed(stopwatchStage);
            if (parentDirectoryTargets.Count == 0)
            {
                BMSLibrary.LogInstallPerformance("lr2folder_parent_directory_surface targets=0 targetMs=" + targetMs + " totalMs=" + stopwatch.ElapsedMilliseconds);
                return;
            }

            IReadOnlyDictionary<string, RootFileEnumerationEntry> parentDirectoryEntries = CreateLr2DirectoryEntriesFromSurfaceOrGroupedScan(
                request.DirectoryEntries,
                request.Lr2FolderDiscoveryDirectories,
                parentDirectoryTargets,
                data.EverythingNative,
                rootFileEnumerator);
            long entryMs = RestartElapsed(stopwatchStage);
            request.DirectoryEntries = MergeMissingLr2DirectoryEntrySurface(
                request.DirectoryEntries,
                parentDirectoryEntries);
            long overlayMs = RestartElapsed(stopwatchStage);
            BMSLibrary.LogInstallPerformance("lr2folder_parent_directory_surface"
                + " targets=" + parentDirectoryTargets.Count
                + " entries=" + (parentDirectoryEntries?.Count ?? 0)
                + " targetMs=" + targetMs
                + " entryMs=" + entryMs
                + " overlayMs=" + overlayMs
                + " totalMs=" + stopwatch.ElapsedMilliseconds);
        }

        private Lr2TextMetadataCandidateSnapshot CreateLr2PreparedTextMetadataCandidates(
            IEnumerable<string> rootDirectories,
            IEnumerable<string> targetDirectories)
        {
            if (!(rootDirectories ?? []).Any(path => !string.IsNullOrWhiteSpace(path))
                || !(targetDirectories ?? []).Any(path => !string.IsNullOrWhiteSpace(path)))
            {
                return new Lr2TextMetadataCandidateSnapshot(
                    new Lr2FolderInfoCandidateSnapshot([], new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase), discoveryComplete: true),
                    []);
            }

            return CreateLr2SongDbSyncTextMetadataCandidates(rootDirectories, targetDirectories, data.EverythingNative, rootFileEnumerator);
        }

        private static void ApplyLr2TextMetadataCandidatesToRequest(
            Lr2SongDbSyncRequest request,
            Lr2TextMetadataCandidateSnapshot textMetadataSnapshot,
            IEnumerable<string> metadataScopeDirectories)
        {
            if (request == null || textMetadataSnapshot == null)
            {
                return;
            }

            IReadOnlyList<string> folderInfoPaths = MergePreparedFileSurface(
                request.FolderInfoFilePaths,
                request.FolderInfoFileEntries,
                textMetadataSnapshot.FolderInfoCandidates.Paths,
                textMetadataSnapshot.FolderInfoCandidates.EntriesByPath,
                metadataScopeDirectories,
                out IReadOnlyDictionary<string, RootFileEnumerationEntry> folderInfoEntries);
            request.FolderInfoFilePaths = folderInfoPaths;
            request.FolderInfoFileEntries = folderInfoEntries;
            request.TextFileDirectories = MergePreparedDirectoryList(
                request.TextFileDirectories,
                textMetadataSnapshot.TextFileDirectories,
                metadataScopeDirectories);
        }

        /// <summary>
        /// Synchronizes the prepared LR2 folder-file rows through the caller-owned mutation lease.
        /// </summary>
        /// <param name="progressReporter">Optional best-effort per-file preparation progress reporter.</param>
        internal Lr2FolderFileDbSyncResult SyncLr2FolderFileRows(
            BmsLibraryOptionsSnapshot options,
            Lr2SongDbSyncRequest request,
            string reason,
            string logName,
            LibraryFileMutationCapability mutationCapability,
            bool allowPrune = true,
            IReadOnlyCollection<string> pruneExcludedDirectories = null,
            IReadOnlyCollection<string> pruneExcludedPaths = null,
            bool scopeReadLr2FolderRowsOnly = false,
            bool updateParentDirectoryRowsForPreservedItems = true,
            Action<int, int, string> progressReporter = null)
        {
            RequireMutationCapability(mutationCapability);
            var stopwatch = Stopwatch.StartNew();
            try
            {
                PrepareLr2FolderParentDirectoryEntrySurface(request);
                Lr2FolderExistingRowsSnapshot existingRows =
                    data.CaptureLr2FolderExistingRows(request);
                Lr2SongDbSyncService.Lr2FolderFileSyncItemsResult syncItems =
                    Lr2SongDbSyncService.CreateLr2FolderFileSyncItems(
                        request.Lr2FolderFilePaths,
                        request,
                        request.Lr2FolderFileEntries,
                        path => existingRows.RowsByPath.TryGetValue(path, out LR2SongDB.folder row) ? row : null,
                        progressReporter);
                IReadOnlyCollection<Lr2FolderFileSyncItem> parentDirectorySyncItems = updateParentDirectoryRowsForPreservedItems
                    ? syncItems.Items
                    : [.. syncItems.Items.Where(item => item != null && !item.PreserveExistingRowOnly)];
                Lr2FolderDirectoryMetadataSnapshot parentDirectoryMetadata =
                    Lr2SongDbSyncService.CreateLr2FolderParentDirectoryMetadataSnapshot(parentDirectorySyncItems, request);
                bool effectiveAllowPrune = allowPrune
                    && request.Lr2FolderFileDiscoveryComplete
                    && !syncItems.HasReadFailures;
                Lr2FolderFileDbSyncResult syncResult = data.ApplyLr2FolderFileSync(
                    new Lr2FolderFileDbSyncRequest
                    {
                        Items = syncItems.Items,
                        ScopeDirectories = request.Lr2FolderPruneDirectories,
                        AdditionalReadDirectories = request.Lr2FolderAdditionalReadDirectories,
                        DirectoryRowScopeDirectories = Lr2SongDbSyncService.CreateLr2FolderDirectoryRowScopeDirectories(request),
                        DirectoryRowGenerationScopeDirectories = Lr2SongDbSyncService.CreateLr2FolderDirectoryRowGenerationScopeDirectories(request),
                        DirectoryRowRootDirectories = Lr2FolderPhysicalParentDirectoryTargetHelper.CreateRoots(request.RootDirectories, request.Lr2NormalCustomFolderOutputBaseDir, request.Lr2AdditionalNormalCustomFolderOutputBaseDirs),
                        ScopePaths = request.Lr2FolderFilePaths,
                        PruneExcludedDirectories = pruneExcludedDirectories ?? [],
                        PruneExcludedPaths = pruneExcludedPaths ?? [],
                        DirectoryMetadataResolver = parentDirectoryMetadata.Resolve,
                        GeneratedAtUtc = DateTime.UtcNow,
                        AllowPrune = effectiveAllowPrune,
                        ScopeReadLr2FolderRowsOnly = scopeReadLr2FolderRowsOnly,
                        UpdateParentDirectoryRowsForPreservedItems = updateParentDirectoryRowsForPreservedItems
                    });

                stopwatch.Stop();
                BMSLibrary.LogInstallPerformance(logName + " result=applied"
                    + " checkedFiles=" + syncItems.Items.Count
                    + " parseTargets=" + syncItems.ParseTargetCount
                    + " parsedFiles=" + syncItems.ParsedCount
                    + " unchangedFiles=" + syncItems.UnchangedCount
                    + " rowScope=folder_file_and_parent_directory"
                    + " changedFolderRows=" + (syncResult.UpsertedCount + syncResult.DeletedCount)
                    + " upsertedFolderRows=" + syncResult.UpsertedCount
                    + " deletedFolderRows=" + syncResult.DeletedCount
                    + " readFailures=" + syncItems.HasReadFailures.ToString().ToLowerInvariant()
                    + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                BMSLibrary.LogInstallPerformance(logName + " done"
                    + " reason=" + (reason ?? "unknown")
                    + " roots=" + request.Lr2FolderDiscoveryDirectories.Count
                    + " candidates=" + request.Lr2FolderFilePaths.Count
                    + " discoveryComplete=" + request.Lr2FolderFileDiscoveryComplete.ToString().ToLowerInvariant()
                    + " readFailures=" + syncItems.HasReadFailures.ToString().ToLowerInvariant()
                    + " allowPrune=" + effectiveAllowPrune.ToString().ToLowerInvariant()
                    + " pruneDeferred=" + (!effectiveAllowPrune && allowPrune == false).ToString().ToLowerInvariant()
                    + " pruneExcludedDirs=" + (pruneExcludedDirectories?.Count ?? 0)
                    + " pruneExcludedPaths=" + (pruneExcludedPaths?.Count ?? 0)
                    + " existingRows=" + syncResult.ExistingReadCount
                    + " existingExactRows=" + syncResult.ExistingExactReadCount
                    + " existingScopeRows=" + syncResult.ExistingScopeReadCount
                    + " generated=" + syncResult.GeneratedCount
                    + " preserved=" + syncResult.PreservedCount
                    + " upserted=" + syncResult.UpsertedCount
                    + " deleted=" + syncResult.DeletedCount
                    + " skippedUnsupported=" + syncResult.SkippedUnsupportedPathCount
                    + " skippedMissingMetadata=" + syncResult.SkippedMissingMetadataCount
                    + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                return syncResult;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                try
                {
                    MarkLr2SongDbSyncIncomplete(
                        options,
                        runId: logName,
                        stage: logName + "_failed",
                        detail: logName + "_failed: " + BMSLibrary.GetDisplayedExceptionMessage(ex).Replace(Environment.NewLine, " | "),
                        logReason: logName + "_failed");
                    BMSLibrary.LogInstallPerformanceWarn(logName + " failed"
                        + " reason=" + (reason ?? "unknown")
                        + " elapsedMs=" + stopwatch.ElapsedMilliseconds
                        + " exception=" + ex.GetType().Name
                        + " message=" + BMSLibrary.GetDisplayedExceptionMessage(ex).Replace(Environment.NewLine, " | "));
                }
                catch
                {
                    // Diagnostics must never replace the authoritative DB exception.
                }
                throw;
            }
        }

        internal bool ShouldProtectExistingBmsRowsFromLr2SongDbSyncMigration(BmsLibraryOptionsSnapshot options)
        {
            if (options?.OperationModeLR2DB != true)
            {
                return false;
            }

            Lr2SongDbSyncStatusSnapshot status = data.EvaluateLr2SongDbSyncStatus(
                enabled: true,
                DateTime.UtcNow);
            return status == null || status.Status != Lr2SongDbSyncStatusKind.Completed;
        }

        internal void MarkLr2SongDbSyncIncompleteAfterFileDiffNormalFolderSyncFailure(
            BmsLibraryOptionsSnapshot options,
            SongTableFileCheckResult result)
        {
            if (result?.Lr2NormalFolderSyncFailed != true)
            {
                return;
            }

            string failureReason = string.IsNullOrWhiteSpace(result.Lr2NormalFolderSyncFailureReason)
                ? "unknown"
                : result.Lr2NormalFolderSyncFailureReason;
            MarkLr2SongDbSyncIncompleteAfterNormalFolderSyncFailure(
                options,
                stage: "lr2_normal_folder_file_diff_sync_failed",
                detail: "lr2_normal_folder_file_diff_sync_failed: " + failureReason,
                logReason: "lr2_normal_folder_file_diff_sync_failed");
        }

        internal void MarkLr2SongDbSyncIncompleteAfterNormalFolderSyncFailure(
            BmsLibraryOptionsSnapshot options,
            string stage,
            string detail,
            string logReason)
        {
            MarkLr2SongDbSyncIncomplete(
                options,
                runId: "normal_folder_sync",
                stage: stage,
                detail: detail,
                logReason: logReason);
        }

        internal void MarkLr2SongDbSyncIncompleteAfterSongDbWriteFailure(
            BmsLibraryOptionsSnapshot options,
            string stage,
            string detail,
            string logReason)
        {
            MarkLr2SongDbSyncIncomplete(
                options,
                runId: "song_db_write",
                stage: stage,
                detail: detail,
                logReason: logReason);
        }

        internal void MarkLr2SongDbSyncIncompleteAfterPlaylistLr2FolderSyncFailure(
            Exception exception,
            string reason)
        {
            try
            {
                string displayedMessage = BMSLibrary.GetDisplayedExceptionMessage(exception)
                    .Replace(Environment.NewLine, " | ");
                MarkLr2SongDbSyncIncomplete(
                    data.CurrentOptionsSnapshot,
                    runId: "playlist_lr2folder_sync",
                    stage: "lr2_playlist_lr2folder_sync_failed",
                    detail: "lr2_playlist_lr2folder_sync_failed: " + displayedMessage,
                    logReason: string.IsNullOrWhiteSpace(reason) ? "playlist_lr2folder_sync" : reason);
            }
            catch (Exception publishException)
            {
                try
                {
                    BMSLibrary.LogInstallPerformanceWarn(
                        "lr2_playlist_lr2folder_sync_failure_publish_failed"
                        + " exception=" + publishException.GetType().Name
                        + " message=" + BMSLibrary.GetDisplayedExceptionMessage(publishException).Replace(Environment.NewLine, " | "));
                }
                catch
                {
                    // Failure publication must never replace the original playlist exception.
                }
            }
        }

        internal void MarkLr2SongDbSyncIncomplete(
            BmsLibraryOptionsSnapshot options,
            string runId,
            string stage,
            string detail,
            string logReason)
        {
            if (options?.OperationModeLR2DB != true)
            {
                return;
            }

            try
            {
                Lr2SongDbSyncStatusSnapshot status = data.ApplyLr2SongDbSyncStatusMutation(
                    new Lr2SongDbSyncStatusMutationRequest(
                        Lr2SongDbSyncStatusMutationKind.MarkIncomplete,
                        string.IsNullOrWhiteSpace(runId) ? "runtime_write" : runId,
                        processedCursor: null,
                        totalCount: null,
                        stage,
                        detail,
                        DateTime.UtcNow));
                PublishStatus(status);
            }
            catch (Exception ex)
            {
                BMSLibrary.LogInstallPerformanceWarn("lr2_song_db_sync_status mark_incomplete_failed"
                    + " reason=" + (logReason ?? "unknown")
                    + " exception=" + ex.GetType().Name
                    + " message=" + BMSLibrary.GetDisplayedExceptionMessage(ex).Replace(Environment.NewLine, " | "));
            }
        }

        void ICatalogWriteFailureSink.PublishCatalogWriteFailureFact(CatalogWriteFailureFact failureFact)
        {
            if (failureFact == null)
            {
                return;
            }

            try
            {
                BMSLibrary.LogInstallPerformanceWarn(
                    "lr2_song_db_write failed"
                    + " reason=" + (failureFact.LogReason ?? "unknown")
                    + " stage=" + (failureFact.Stage ?? "lr2_song_db_write_failed")
                    + " exception=" + (failureFact.ExceptionTypeName ?? "unknown")
                    + " message=" + (failureFact.DisplayedMessage ?? string.Empty));
            }
            catch
            {
                // Failure logging must never replace the original catalog exception.
            }

            try
            {
                MarkLr2SongDbSyncIncomplete(
                    data.CurrentOptionsSnapshot,
                    failureFact.RunId,
                    failureFact.Stage,
                    failureFact.Detail,
                    failureFact.LogReason);
            }
            catch (Exception publishException)
            {
                try
                {
                    BMSLibrary.LogInstallPerformanceWarn(
                        "lr2_catalog_write_failure_fact_publish_failed"
                        + " reason=" + (failureFact.LogReason ?? "unknown")
                        + " exception=" + publishException.GetType().Name
                        + " message=" + BMSLibrary.GetDisplayedExceptionMessage(publishException).Replace(Environment.NewLine, " | "));
                }
                catch
                {
                    // Failure publication must never replace the original catalog exception.
                }
            }
        }

        /// <summary>同じ共通ownerに属する生存権限でplaylistのfolder行を保存し、元の部分成功・失敗結果を返します。</summary>
        internal Lr2FolderFileDbSyncResult SyncPlaylistLr2FolderFileRows(
            string operation,
            Lr2FolderFileDbSyncRequest request,
            LibraryFileMutationCapability mutationCapability)
        {
            mutationCapability.Validate(PlaylistOperationAdmission);
            if (request == null)
            {
                return null;
            }

            string resolvedOperation = string.IsNullOrWhiteSpace(operation)
                ? "playlist_lr2folder_sync"
                : operation;

            try
            {
                return data.ApplyLr2FolderFileSync(request);
            }
            catch (Exception ex)
            {
                MarkLr2SongDbSyncIncompleteAfterPlaylistLr2FolderSyncFailure(ex, resolvedOperation);
                try
                {
                    BMSLibrary.LogInstallPerformanceWarn(
                        resolvedOperation + " failed"
                        + " exception=" + ex.GetType().Name
                        + " message=" + BMSLibrary.GetDisplayedExceptionMessage(ex).Replace(Environment.NewLine, " | "));
                }
                catch
                {
                    // Failure diagnostics must never replace the original playlist exception.
                }
                throw;
            }
        }

        /// <summary>
        /// 確定済みの譜面変更receiptを同じ生存権限でLR2へ反映します。確定済み変更を巻き戻さず必須反映失敗を伝播します。
        /// 通常行の生成・日時取り直しは変更の根拠となるdirectoryから登録rootまでの範囲Tに限り、変更と無関係な登録rootの行は生成も更新もしません。
        /// Tと整理範囲が管理領域と交差する場合は呼出し元のPを借用し、Pを新たに取得しません。正常終了後は組込みの新曲フォルダ行の不足を補います。
        /// </summary>
        internal void SyncLr2NormalFoldersForCatalogMutation(
            Lr2NormalFolderCatalogMutationReceipt receipt,
            string reason,
            LibraryFileMutationCapability mutationCapability)
        {
            if (receipt?.HasMutation != true)
            {
                return;
            }

            BmsLibraryOptionsSnapshot options = data.CurrentOptionsSnapshot;
            if (options?.OperationModeLR2DB != true)
            {
                return;
            }

            RequireMutationCapability(mutationCapability);
            Exception failure = null;
            // 失敗ログで、通常行の同期と組込みの新曲フォルダの作成のどちらで失敗したかを区別します。
            string failurePhase = "normal_folder";
            var stopwatch = Stopwatch.StartNew();
            List<string> roots = [];
            Lr2NormalFolderSyncScope syncInput = Lr2NormalFolderSyncScope.Empty;
            try
            {
                if (failure == null)
                {
                    if (receipt.RequiresCurrentBmsChartSnapshot && !receipt.SnapshotAvailable)
                    {
                        throw new InvalidOperationException("LR2 normal-folder catalog snapshot is unavailable.");
                    }

                    roots = [.. data.CaptureBmsDirectories(options).Roots];
                    if (roots.Count > 0)
                    {
                        syncInput = Lr2NormalFolderSyncScopeBuilder.CreateForCatalogMutation(roots, receipt);
                        // 登録root直下の譜面だけを削除してrootにBMSが残る場合など、整理を伴わず日時だけを取り直す変更もあるため、
                        // 書込み範囲（DirectoryPaths）だけの場合も同期します。整理がなければAllowPruneはfalseのままです。
                        if (syncInput.ChartPaths.Count > 0
                            || syncInput.DirectoryPaths.Count > 0
                            || syncInput.PruneScopeDirectories.Count > 0
                            || syncInput.PruneExactDirectories.Count > 0)
                        {
                            IReadOnlyList<string> candidateCustomPaths = data.CaptureLr2NormalFolderCustomDependencyCandidates(
                                roots, syncInput.PruneScopeDirectories, syncInput.PruneExactDirectories);
                            Lr2SongDbSyncAppManagedOutputScope managedScope =
                                data.CaptureLr2SongDbSyncAppManagedOutputScope(options, throwOnFailure: true);
                            var removedCustomPaths = new List<string>();
                            var remainingCustomParents = new List<string>();
                            foreach (string path in candidateCustomPaths)
                            {
                                try
                                {
                                    if ((LongPathFileSystem.GetAttributes(path) & FileAttributes.Directory) == 0)
                                    { remainingCustomParents.Add(Lr2FolderPath.SafeGetDirectoryName(path)); }
                                }
                                catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
                                {
                                    // 祖先の依存検索で見つかった無関係な消失行は整理しません。
                                    if (syncInput.PruneScopeDirectories.Any(directory => Lr2FolderPath.IsSameOrDescendant(path, directory))
                                        && !managedScope.Directories.Any(directory => Lr2FolderPath.IsSameOrDescendant(path, directory))
                                        && !managedScope.PruneExcludedPaths.Contains(path, StringComparer.Ordinal))
                                    {
                                        removedCustomPaths.Add(path);
                                    }
                                }
                            }
                            Lr2LocalFolderDependencies dependencies = data.CaptureLr2FolderInfoDependencyDirectories(
                                syncInput.PruneScopeDirectories, syncInput.PruneExactDirectories);
                            // 非CP932で通常行が省略された子階層も、成功した移転先だけを走査して再発見します。
                            // 旧scopeと削除scopeは再列挙せず、登録root全体や管理出力へ候補を広げません。
                            var movedSubtrees = new List<string>();
                            foreach (string directory in receipt.FolderPathChanges.Where(change => change.IncludesDescendants)
                                .Select(change => Lr2FolderPath.NormalizeDirectoryPath(change.NewFolderPath))
                                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path.Length))
                            {
                                if (roots.Any(root => Lr2FolderPath.IsSameOrDescendant(directory, root))
                                    && !managedScope.Directories.Any(excluded => Lr2FolderPath.IsSameOrDescendant(directory, excluded))
                                    && !movedSubtrees.Any(parent => Lr2FolderPath.IsSameOrDescendant(directory, parent)))
                                {
                                    movedSubtrees.Add(directory);
                                }
                            }
                            Lr2FolderInfoCandidateSnapshot movedFolderInfo = Lr2FolderInfoCandidateEnumerationService.CreateTextMetadataSnapshot(
                                movedSubtrees, [], data.EverythingNative, rootFileEnumerator: new FastRootFileEnumerator(), includeAllFolderInfo: true,
                                excludedDirectories: managedScope.Directories).FolderInfoCandidates;
                            Lr2FolderInfoCandidateSnapshot remainingFolderInfo =
                                Lr2FolderInfoCandidateEnumerationService.CreateSnapshotFromOwnedDirectories(
                                    dependencies.FolderInfoCandidateDirectories.Concat(movedFolderInfo.Paths
                                        .Where(path => !managedScope.Directories.Any(excluded => Lr2FolderPath.IsSameOrDescendant(path, excluded))
                                            && !managedScope.PruneExcludedPaths.Contains(path, StringComparer.Ordinal))
                                        .Select(Lr2FolderPath.SafeGetDirectoryName)));
                            // 書込み範囲T: 変更と無関係な登録rootを含めず、変更の根拠となるdirectoryから登録rootまでの祖先だけにします。
                            // P判定はこのTと整理範囲から同じ変数で作ります。
                            IReadOnlyCollection<string> directoryMetadataTargets = [..
                                syncInput.DirectoryPaths
                                .Concat(Lr2NormalFolderDbSyncService.CreateAncestorDirectoryTargetsWithinRoots(roots,
                                    syncInput.ChartPaths.Select(Lr2FolderPath.SafeGetDirectoryName)))
                                .Concat(Lr2NormalFolderDbSyncService.CreateAncestorDirectoryTargetsWithinRoots(roots, remainingCustomParents))
                                .Concat(Lr2NormalFolderDbSyncService.CreateAncestorDirectoryTargetsWithinRoots(roots,
                                    remainingFolderInfo.Paths.Select(Lr2FolderPath.SafeGetDirectoryName)))
                                .Concat((dependencies.RetainedAncestorDirectories ?? [])
                                    .Where(directory => roots.Any(root => Lr2FolderPath.IsSameOrDescendant(directory, root))))
                                .Select(Lr2FolderPath.NormalizeDirectoryPath)
                                .Where(path => !string.IsNullOrWhiteSpace(path))
                                .Distinct(StringComparer.Ordinal)];
                            using LibraryFileMutationLease playlistOperation = BorrowPlaylistAuthorityForCatalogMutationSync(
                                directoryMetadataTargets.Concat(syncInput.PruneExactDirectories),
                                syncInput.PruneScopeDirectories,
                                mutationCapability,
                                options);
                            Lr2OwnedMutationDirectoryMetadataSurface metadataSurface =
                                CreateLr2OwnedMutationDirectoryMetadataSurface(directoryMetadataTargets);
                            Lr2NormalFolderDbSyncResult syncResult = data.ApplyLr2NormalFolderSync(
                                new Lr2NormalFolderDbSyncRequest
                                {
                                    RootDirectories = roots,
                                    ChartPaths = syncInput.ChartPaths,
                                    DirectoryPathsAreComplete = true,
                                    RequiredCustomParentDirectories = remainingCustomParents,
                                    RemovedCustomPaths = removedCustomPaths,
                                    PruneExcludedDirectories = managedScope.Directories,
                                    DirectoryPaths = directoryMetadataTargets,
                                    FolderInfoFilePaths = metadataSurface.FolderInfoCandidates.Paths,
                                    FolderInfoFileEntries = metadataSurface.FolderInfoCandidates.EntriesByPath,
                                    DirectoryLastWriteTimeUtcResolver = CreateLastWriteTimeResolver(metadataSurface.DirectoryEntries),
                                    PruneScopeDirectories = syncInput.PruneScopeDirectories,
                                    PruneExactDirectories = syncInput.PruneExactDirectories,
                                    GeneratedAtUtc = DateTime.UtcNow,
                                    AllowPrune = syncInput.PruneScopeDirectories.Count > 0
                                        || syncInput.PruneExactDirectories.Count > 0,
                                    UseScopedExistingRows = true
                                });
                            stopwatch.Stop();
                            string successLog = "lr2_normal_folder_catalog_sync done"
                                + " reason=" + (reason ?? "unknown")
                                + " ownedVersion=" + receipt.CatalogRevision
                                + " paths=" + syncInput.ChartPaths.Count
                                + " directoryPaths=" + directoryMetadataTargets.Count
                                + " pruneScopes=" + syncInput.PruneScopeDirectories.Count
                                + " exactPrunes=" + syncInput.PruneExactDirectories.Count
                                + " roots=" + roots.Count
                                + " bmsCountQueries=" + (receipt.CurrentBmsFacts?.QueryDiagnostics?.SubtreeCountQueryCount ?? 0)
                                + " bmsRangeQueries=" + (receipt.CurrentBmsFacts?.QueryDiagnostics?.RangeQueryCount ?? 0)
                                + " bmsRangeVisitedRefs=" + (receipt.CurrentBmsFacts?.QueryDiagnostics?.RangeVisitedReferenceCount ?? 0)
                                + " bmsRangeReturnedPaths=" + (receipt.CurrentBmsFacts?.QueryDiagnostics?.RangeReturnedPathCount ?? 0)
                                + " generated=" + syncResult.GeneratedCount
                                + " upserted=" + syncResult.UpsertedCount
                                + " deleted=" + syncResult.DeletedCount
                                + " elapsedMs=" + stopwatch.ElapsedMilliseconds;
                            BMSLibrary.LogInstallPerformance(successLog);
                            failurePhase = "builtin_new_song";
                            SyncLr2BuiltinNewSongFolderRowForCatalogMutation(options, receipt, reason);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            if (failure == null)
            {
                return;
            }

            stopwatch.Stop();
            string failureDetail = BMSLibrary.GetDisplayedExceptionMessage(failure);
            try
            {
                MarkLr2SongDbSyncIncompleteAfterNormalFolderSyncFailure(
                    options,
                    stage: "lr2_normal_folder_mutation_sync_failed",
                    detail: "lr2_normal_folder_mutation_sync_failed: " + failureDetail,
                    logReason: "lr2_normal_folder_mutation_sync_failed");
                BMSLibrary.LogInstallPerformanceWarn("lr2_normal_folder_catalog_sync failed"
                    + " reason=" + (reason ?? "unknown")
                    + " phase=" + failurePhase
                    + " paths=" + syncInput.ChartPaths.Count
                    + " pruneScopes=" + syncInput.PruneScopeDirectories.Count
                    + " exactPrunes=" + syncInput.PruneExactDirectories.Count
                    + " roots=" + roots.Count
                    + " bmsCountQueries=" + (receipt.CurrentBmsFacts?.QueryDiagnostics?.SubtreeCountQueryCount ?? 0)
                    + " bmsRangeQueries=" + (receipt.CurrentBmsFacts?.QueryDiagnostics?.RangeQueryCount ?? 0)
                    + " bmsRangeVisitedRefs=" + (receipt.CurrentBmsFacts?.QueryDiagnostics?.RangeVisitedReferenceCount ?? 0)
                    + " bmsRangeReturnedPaths=" + (receipt.CurrentBmsFacts?.QueryDiagnostics?.RangeReturnedPathCount ?? 0)
                    + " elapsedMs=" + stopwatch.ElapsedMilliseconds
                    + " exception=" + failure.GetType().Name
                    + " message=" + failureDetail.Replace(Environment.NewLine, " | "));
            }
            catch
            {
                // Failure diagnostics must never replace the authoritative catalog exception.
            }
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>
        /// 確定後の局所同期が書き換える範囲Tと整理範囲について、呼出し元が物理変更の前に取得したPを借用します。Pを新たに取得しません。
        /// 出力基点は登録rootの子に置けないため、範囲が管理領域と交差するのは物理変更の対象が交差する場合に限られ、
        /// その場合は呼出し元がPを保持しています。保持していない交差は物理変更前の判定漏れを示す内部の不変条件違反として失敗させます。
        /// </summary>
        /// <param name="exactPaths">子孫を含めず判定する書込み範囲Tと完全一致の整理対象。</param>
        /// <param name="recursivePaths">子孫を含めて整理する範囲。</param>
        /// <param name="capability">呼出し元の変更権限。Pを保持していればその権限を借用します。</param>
        /// <param name="options">同じ操作で捕捉した設定。</param>
        /// <returns>借用したPのlease。呼出し元がPを持たず非交差の場合はnull。</returns>
        private LibraryFileMutationLease BorrowPlaylistAuthorityForCatalogMutationSync(
            IEnumerable<string> exactPaths,
            IEnumerable<string> recursivePaths,
            LibraryFileMutationCapability capability,
            BmsLibraryOptionsSnapshot options)
        {
            if (capability?.PlaylistCapability != null)
            {
                return PlaylistOperationAdmission.Borrow(capability.PlaylistCapability);
            }
            if (IntersectsManagedOutput(exactPaths, recursive: false, recursivePaths, options))
            {
                throw new InvalidOperationException(
                    "LR2 normal-folder catalog sync scope intersects the managed custom-folder output, "
                    + "but the caller did not reserve the playlist operation before the physical mutation.");
            }
            return null;
        }

        /// <summary>
        /// 局所同期の正常終了後、今回追加したBMSのsong.adddateがtitleflashの期間内で、folder表に組込みの新曲フォルダの行がなければ、
        /// 組込みfolderの生成と同じ規則でその行を一件作ります。LR2rootに組込みのファイルがなければ作りません。
        /// 期間と既存行（相対キー・旧版の絶対キーの完全一致）はファイルの列挙・読取りより先にDBだけで判定し、作成が不要ならファイルに触れません。
        /// 判定は追加したBMSと新曲フォルダの行だけで行い、全譜面を走査しません。期限切れの行の撤去は起動時・差分読込み・全体同期に任せます。
        /// 組込みのファイルの読取り失敗を含む失敗は、例外として呼出し元へ返し、局所同期の失敗と同じくIncompleteを記録して再送出させます。
        /// </summary>
        /// <exception cref="IOException">新曲フォルダのファイルを読み取れなかった場合。</exception>
        /// <param name="options">操作で捕捉した設定。titleflashは<see cref="BmsLibraryOptionsSnapshot.Lr2Input"/>から取ります。</param>
        /// <param name="receipt">確定済みの変更receipt。移動・改名は追加に含みません。</param>
        /// <param name="reason">ログ用の操作理由。</param>
        private void SyncLr2BuiltinNewSongFolderRowForCatalogMutation(
            BmsLibraryOptionsSnapshot options,
            Lr2NormalFolderCatalogMutationReceipt receipt,
            string reason)
        {
            if (receipt.AddedBmsChartPaths.Count == 0)
            {
                return;
            }

            var stopwatch = Stopwatch.StartNew();
            DateTime nowUtc = DateTime.UtcNow;
            Lr2ConfigSnapshot config = options.Lr2Input ?? data.CaptureLr2Config();
            if (Lr2BuiltinCustomFolderSettings.CreateFromAddDates(config, [], nowUtc).TitleFlashHours <= 0)
            {
                return;
            }

            // 作成が不要な場合（期間外・相対キーか旧版の絶対キーの行が既にある）はファイルを列挙・読取りせず、その失敗で局所同期を失敗させません。
            var creationCondition = new Lr2BuiltinNewSongFolderCreationCondition(
                receipt.AddedBmsChartPaths, config, nowUtc, options.LR2RootPath);
            if (!data.RequiresLr2BuiltinNewSongFolderRowCreation(creationCondition))
            {
                return;
            }

            List<string> builtinSourceDirectories = CreateLr2SongDbSyncBuiltinFolderSourceDirectories(options);
            string newSongFolderPath = builtinSourceDirectories
                .SelectMany(directory => LongPathFileSystem.EnumerateFiles(directory, Lr2BuiltinNewSongFolderFileName, SearchOption.TopDirectoryOnly))
                .FirstOrDefault(path => string.Equals(Path.GetFileName(path), Lr2BuiltinNewSongFolderFileName, StringComparison.OrdinalIgnoreCase));
            if (newSongFolderPath == null)
            {
                return;
            }

            var request = new Lr2SongDbSyncRequest
            {
                RootDirectories = [],
                Lr2FolderFilePaths = [newSongFolderPath],
                Lr2RootPath = options.LR2RootPath,
                Lr2NormalCustomFolderOutputBaseDir = options.LR2CustomFolderOutputBaseDir,
                Lr2AdditionalNormalCustomFolderOutputBaseDirs = options.LR2CustomFolderAdditionalOutputBaseDirs,
                Lr2RootCustomFolderOutputBaseDir = options.LR2CustomFolderOutputBaseDirRootType,
                Lr2BuiltinFolderSourceDirectories = builtinSourceDirectories
            };
            var entries = new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [newSongFolderPath] = new RootFileEnumerationEntry(
                    newSongFolderPath, LongPathFileSystem.GetLastWriteTimeUtc(newSongFolderPath, isDirectory: false))
            };
            Lr2SongDbSyncService.Lr2FolderFileSyncItemsResult syncItems = Lr2SongDbSyncService.CreateLr2FolderFileSyncItems([newSongFolderPath], request, entries);
            if (syncItems.HasReadFailures)
            {
                // 項目化は読取り失敗を例外にせず空の項目へ変えるため、ここで失敗へ戻します。
                // 呼出し元の局所同期と同じ失敗経路（Incomplete記録・再送出）へ渡し、作成を黙って飛ばしません。
                throw new IOException("Failed to read the LR2 built-in new-song folder file: " + newSongFolderPath);
            }

            List<Lr2FolderFileSyncItem> items = [.. syncItems.Items
                .Where(item => item?.FolderType == Lr2BuiltinNewSongFolderType)];
            if (items.Count == 0)
            {
                return;
            }

            Lr2FolderFileDbSyncResult result = data.ApplyLr2FolderFileSync(new Lr2FolderFileDbSyncRequest
            {
                Items = items,
                DirectoryRowScopeDirectories = Lr2SongDbSyncService.CreateLr2FolderDirectoryRowScopeDirectories(request),
                DirectoryRowGenerationScopeDirectories = Lr2SongDbSyncService.CreateLr2FolderDirectoryRowGenerationScopeDirectories(request),
                DirectoryRowRootDirectories = Lr2FolderPhysicalParentDirectoryTargetHelper.CreateRoots(
                    request.RootDirectories, request.Lr2NormalCustomFolderOutputBaseDir, request.Lr2AdditionalNormalCustomFolderOutputBaseDirs),
                GeneratedAtUtc = nowUtc,
                AllowPrune = false,
                CreateOnlyWhenMissingForRecentSongs = creationCondition
            });
            stopwatch.Stop();
            BMSLibrary.LogInstallPerformance("lr2_builtin_new_song_folder_catalog_sync done"
                + " reason=" + (reason ?? "unknown")
                + " addedPaths=" + receipt.AddedBmsChartPaths.Count
                + " existingRows=" + result.ExistingReadCount
                + " generated=" + result.GeneratedCount
                + " upserted=" + result.UpsertedCount
                + " skippedUnsupported=" + result.SkippedUnsupportedPathCount
                + " skippedMissingMetadata=" + result.SkippedMissingMetadataCount
                + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
        }

        private const string Lr2BuiltinNewSongFolderFileName = "newsong.lr2folder";

        private const int Lr2BuiltinNewSongFolderType = 3;

        private static Lr2OwnedMutationDirectoryMetadataSurface CreateLr2OwnedMutationDirectoryMetadataSurface(
            IEnumerable<string> targetDirectories)
        {
            return new Lr2OwnedMutationDirectoryMetadataSurface(
                Lr2FolderInfoCandidateEnumerationService.CreateSnapshotFromOwnedDirectories(targetDirectories),
                CreateLr2OwnedMutationDirectoryEntries(targetDirectories));
        }

        private static IReadOnlyDictionary<string, RootFileEnumerationEntry> CreateLr2OwnedMutationDirectoryEntries(
            IEnumerable<string> targetDirectories)
        {
            IReadOnlyList<string> targets = NormalizeLr2DirectoryMetadataTargets(targetDirectories);
            var targetSet = new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase);
            var entries = new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (string targetDirectory in targets)
            {
                var entry = RootFileEnumerationEntry.FromDirectoryInfo(targetDirectory);
                string key = Lr2FolderPath.NormalizeDirectoryPath(entry?.Path);
                if (!string.IsNullOrWhiteSpace(key) && targetSet.Contains(key))
                {
                    entries[key] = new RootFileEnumerationEntry(key, entry.LastWriteTimeUtc, entry.FileSize);
                }
            }

            return entries;
        }

        private sealed class Lr2OwnedMutationDirectoryMetadataSurface(
            Lr2FolderInfoCandidateSnapshot folderInfoCandidates,
            IReadOnlyDictionary<string, RootFileEnumerationEntry> directoryEntries)
        {
            public Lr2FolderInfoCandidateSnapshot FolderInfoCandidates { get; } =
                folderInfoCandidates ?? new Lr2FolderInfoCandidateSnapshot([], new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase), discoveryComplete: true);

            public IReadOnlyDictionary<string, RootFileEnumerationEntry> DirectoryEntries { get; } =
                directoryEntries ?? new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase);
        }

        private static Func<string, DateTime?> CreateLastWriteTimeResolver(
            IReadOnlyDictionary<string, RootFileEnumerationEntry> entriesByPath)
        {
            if (entriesByPath == null || entriesByPath.Count == 0)
            {
                return null;
            }

            return path =>
            {
                string key = Lr2FolderPath.NormalizeDirectoryPath(path);
                return !string.IsNullOrWhiteSpace(key)
                    && entriesByPath.TryGetValue(key, out RootFileEnumerationEntry entry)
                        ? entry.LastWriteTimeUtc
                        : null;
            };
        }

        /// <summary>起動時の全体同期へ、この操作で捕捉した走査面を渡します。</summary>
        internal Lr2SongDbSyncScanSurfaceSnapshot CreateLr2SongDbSyncScanSurface(
            BmsLibraryOptionsSnapshot options, IEnumerable<string> rootDirectories, SongTableFileCheckResult result)
        {
            if (options?.OperationModeLR2DB != true || result?.Lr2ScanSurfaceAvailable != true) { return null; }
            IReadOnlyList<string> roots = [.. (rootDirectories ?? []).Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(BMSLibrary.SafeFullPathOrOriginal).Distinct(StringComparer.OrdinalIgnoreCase)];
            Lr2FolderFileCandidateSnapshot candidates;
            if (result.Lr2ScanLr2FolderCandidatesAlreadyFiltered)
            {
                candidates = new(result.Lr2ScanLr2FolderFilePaths, result.Lr2ScanLr2FolderFileEntries, result.Lr2ScanLr2FolderFileDiscoveryComplete);
            }
            else
            {
                Lr2SongDbSyncAppManagedOutputScope scope = CreateLr2SongDbSyncAppManagedOutputScope(options);
                candidates = scope.IsComplete ? Lr2FolderFileDiscoveryService.ExcludeAppManagedOutputCandidates(
                    result.Lr2ScanLr2FolderFilePaths, result.Lr2ScanLr2FolderFileEntries, scope.FilePaths,
                    result.Lr2ScanLr2FolderFileDiscoveryComplete, out _, scope.Directories)
                    : BMSLibrary.CreateIncompleteLr2FolderCandidateSnapshot();
            }
            return new(roots, result.Lr2ScanNormalFolderDirectoryPaths, result.Lr2ScanDirectoryEntries,
                result.Lr2ScanNormalFolderDirectoryEntries, result.Lr2ScanFolderInfoFilePaths, result.Lr2ScanFolderInfoFileEntries,
                result.Lr2ScanTextFileDirectories, result.Lr2ScanLr2FolderDiscoveryDirectories, candidates.Paths,
                candidates.EntriesByPath, candidates.DiscoveryComplete);
        }

        /// <summary>全体同期の有無にかかわらず、完全適用した走査による管理出力の物理面を保持します。</summary>
        internal void UpdateAppManagedCustomFolderOutputPhysicalSurface(BmsLibraryOptionsSnapshot options, SongTableFileCheckResult result)
        {
            if (options?.OperationModeLR2DB != true || result?.Lr2ScanSurfaceAvailable != true) { return; }
            lock (ScanSurfaceGate)
            {
                AppManagedCustomFolderOutputPhysicalSurface = new(result.Lr2ScanAppManagedCustomFolderOutputFileEntries,
                    result.Lr2ScanAppManagedCustomFolderOutputDiscoveryComplete);
            }
        }

        internal bool IsShutdownRequested => runtime.IsShutdownRequested;

        internal Func<string, string, string, Func<Task>, bool> StartupBackgroundTaskScheduler =>
            runtime.StartupBackgroundTaskScheduler;

        internal Lr2SongDbSyncRuntimeSnapshot GetLr2SongDbSyncRuntimeSnapshot()
        {
            lock (RequestGate)
            {
                return CreateRuntimeSnapshotUnsafe();
            }
        }

        internal Lr2SongDbSyncStatusSnapshot GetLr2SongDbSyncStatusSnapshot()
        {
            return GetStatusSnapshot();
        }

        internal Lr2SearchRootSnapshot CaptureBmsDirectories() =>
            data.CaptureBmsDirectories();

        /// <summary>保存済みCompletedと連携モードから全体同期の要否を判定し、旧署名を読み替えません。</summary>
        internal Lr2SongDbSyncStatusSnapshot EvaluateLr2SongDbSyncStatus(
            bool enabled,
            DateTime nowUtc) =>
            data.EvaluateLr2SongDbSyncStatus(enabled, nowUtc);

        internal Lr2SongDbSyncResult ApplyLr2SongDbSync(Lr2SongDbSyncRequest request) =>
            data.ApplyLr2SongDbSync(request);







        internal void PublishLr2SongDbSyncStatus(Lr2SongDbSyncStatusSnapshot status)
        {
            PublishStatus(status);
        }

        internal bool TrySkipForShutdown(string operation, string reason) =>
            runtime.TrySkipForShutdown(operation, reason);


        /// <summary>専用進捗へ渡す同一実行の識別。因果判定や結果再利用には使用しません。</summary>
        internal OperationProgressRequest ProgressRequest { get; private set; }

        /// <summary>取得済み共通権限で開始します。同じ要求識別とRunning状態を要求版通知より先に公開し、準備中の競合要求にも実状態を返します。</summary>
        internal int BeginRequest(LibraryFileMutationCapability capability, OperationProgressRequest originatingRequest = null, Lr2SongDbSyncStatusSnapshot initialStatus = null)
        {
            capability.Validate(operationAdmission);
            lock (RequestGate)
            {
                int version = RequestedVersion + 1;
                ProgressRequest = originatingRequest == null ? new(0, 0, "lr2_song_db_sync", version)
                    : new(originatingRequest.Generation, originatingRequest.OperationToken, "lr2_song_db_sync", version);
                if (initialStatus != null) { PublishStatus(initialStatus); }
                return BeginLr2SongDbSyncRequestUnsafe();
            }
        }

        internal void CompleteLr2SongDbSyncRequest(int requestVersion, string stage)
        {
            CompleteRequest(requestVersion, stage);
        }

        internal void FailLr2SongDbSyncRequest(
            int requestVersion,
            Lr2SongDbSyncStatusKind status,
            string stage,
            string message)
        {
            FailRequest(requestVersion, status, stage, message);
        }

        /// <summary>生存共通権限で受理済み同期の実処理と後片付けを実行します。自己受付を取り直しません。</summary>
        /// <param name="capability">同じ受付の生存中の所有者に属する権限。</param>
        /// <param name="options">生成準備から継続して渡す受理済み操作の変更不能設定。</param>
        /// <returns>実処理と後片付けの終端。失敗と取消は呼出し元へ伝播します。</returns>
        internal Task RunLr2SongDbSyncAsync(string reason, int requestVersion,
            LibraryFileInitializationResult initializationResult, Lr2SongDbSyncPreparedDataSurface preparedSurface, LibraryFileMutationCapability capability, BmsLibraryOptionsSnapshot options)
        {
            capability.Validate(operationAdmission);
            Lr2SongDbSyncRequestCoordinator.Run(this, reason, requestVersion, initializationResult, preparedSurface, options);
            return Task.CompletedTask;
        }

        internal CancellationToken GetLr2SongDbSyncCancellationToken()
        {
            lock (RequestGate)
            {
                return Cancellation?.Token ?? CancellationToken.None;
            }
        }

        /// <summary>親受付内で捕捉した設定・走査・生成結果から最終入力を構成します。過去の共有結果や全体版で因果を推測しません。</summary>
        /// <param name="options">受付後に捕捉した変更不能設定。省略時は呼出し時の設定を捕捉します。</param>
        /// <returns>所持集合、探索面、生成準備と設定が一致した同期入力。</returns>
        internal Lr2SongDbSyncInput CreateLr2SongDbSyncInput(BmsLibraryOptionsSnapshot options = null,
            LibraryFileInitializationResult initializationResult = null, Lr2SongDbSyncPreparedDataSurface preparedSurface = null)
        {
            options ??= CurrentOptionsSnapshot;
            var inputStopwatch = Stopwatch.StartNew();
            var rowSnapshotStopwatch = Stopwatch.StartNew();
            Lr2SongDbSyncInputRowSnapshot rowSnapshot = CreateLr2SongDbSyncInputRowSnapshot();
            rowSnapshotStopwatch.Stop();

            var rootsStopwatch = Stopwatch.StartNew();
            Lr2SongDbSyncInputRootSnapshot rootSnapshot = CreateLr2SongDbSyncInputRootSnapshot(options);
            rootsStopwatch.Stop();

            var builtinSettingsStopwatch = Stopwatch.StartNew();
            Lr2SongDbSyncInputSettingsSnapshot settingsSnapshot = CreateLr2SongDbSyncInputSettingsSnapshot(
                rowSnapshot.SongRows,
                rootSnapshot.CapturedAtUtc,
                rootSnapshot.RootDirectories, options);
            builtinSettingsStopwatch.Stop();

            var scanSurfaceStopwatch = Stopwatch.StartNew();
            Lr2SongDbSyncScanSurfaceSelection scanSurfaceSelection =
                new(initializationResult?.ScanSurface, initializationResult?.ScanSurface == null ? "new_request" : string.Empty);
            scanSurfaceStopwatch.Stop();

            Lr2SongDbSyncPreparedSurfaceSelection preparedSurfaceSelection =
                new(preparedSurface ?? Lr2SongDbSyncPreparedDataSurface.Empty);
            var inputBuilder = new Lr2SongDbSyncInputBuilder(
                BMSLibrary.LogEverythingScan,
                BMSLibrary.LogInstallPerformance,
                data.EverythingNative,
                rootFileEnumerator);

            var lr2FolderCandidatesStopwatch = Stopwatch.StartNew();
            Lr2SongDbSyncAppManagedOutputScope appManagedOutputScope = CreateLr2SongDbSyncAppManagedOutputScope(options);

            return inputBuilder.Create(
                rowSnapshot,
                rootSnapshot,
                settingsSnapshot,
                scanSurfaceSelection,
                preparedSurfaceSelection,
                appManagedOutputScope,
                inputStopwatch,
                rowSnapshotStopwatch,
                rootsStopwatch,
                builtinSettingsStopwatch,
                scanSurfaceStopwatch,
                lr2FolderCandidatesStopwatch);
        }



        private Lr2SongDbSyncInputRowSnapshot CreateLr2SongDbSyncInputRowSnapshot()
        {
            return data.CaptureLr2SynchronizationInputRowSnapshot();
        }

        private Lr2SongDbSyncInputRootSnapshot CreateLr2SongDbSyncInputRootSnapshot(BmsLibraryOptionsSnapshot options)
        {
            DateTime capturedAtUtc = DateTime.UtcNow;
            List<string> rootDirectories = [.. data.CaptureBmsDirectories(options).Roots];
            return new Lr2SongDbSyncInputRootSnapshot(
                capturedAtUtc,
                rootDirectories,
                CreateLr2SongDbSyncLr2FolderDiscoveryDirectories(rootDirectories, options),
                options.LR2RootPath);
        }

        private Lr2SongDbSyncInputSettingsSnapshot CreateLr2SongDbSyncInputSettingsSnapshot(
            IEnumerable<ChartFile> songRows,
            DateTime nowUtc,
            IEnumerable<string> rootDirectories, BmsLibraryOptionsSnapshot options)
        {
            List<string> lr2BuiltinFolderSourceDirectories = CreateLr2SongDbSyncBuiltinFolderSourceDirectories(options);
            return new Lr2SongDbSyncInputSettingsSnapshot(
                Lr2BuiltinCustomFolderSettings.CreateFromAddDates(
                    data.CaptureLr2Config(),
                    (songRows ?? []).Select(chart => chart?.AddDate),
                    nowUtc),
                lr2BuiltinFolderSourceDirectories,
                options.LR2CustomFolderOutputBaseDir,
                options.LR2CustomFolderAdditionalOutputBaseDirs,
                options.LR2CustomFolderOutputBaseDirRootType,
                CreateLr2SongDbSyncLr2FolderPruneDirectories(
                    rootDirectories,
                    lr2BuiltinFolderSourceDirectories,
                    options: options));
        }



        internal TimeSpan CurrentChartInfoParseTimeout =>
            data.CurrentChartInfoParseTimeout;

        /// <summary>任意の背景報告を公開します。報告失敗は同期の保存・実要求終端へ影響させません。</summary>
        internal void ReportStartupBackgroundTask(
            string name,
            string status,
            long elapsedMs,
            bool failed,
            string detail)
        {
            try { runtime.ReportStartupBackgroundTask(name, status, elapsedMs, failed, detail); }
            catch (Exception reportFailure)
            {
                BMSLibrary.LogInstallPerformanceWarn("lr2_song_db_sync background_report_failed " + reportFailure);
            }
        }

        internal void PublishLr2SongDbSyncPreflightStage(string stage, string reason, string runId)
        {
            UpdateProgress(new Lr2SongDbSyncProgress
            {
                Stage = stage ?? string.Empty,
                StageProcessedCount = 0,
                StageTotalCount = 0
            });
        }

        internal void LogLr2SongDbSyncPreflightStageDone(string stage, string reason, string runId, long elapsedMs)
        {
            BMSLibrary.LogInstallPerformance("lr2_song_db_sync preflight_stage_done"
                + " stage=" + (stage ?? string.Empty)
                + " reason=" + (reason ?? string.Empty)
                + " runId=" + (runId ?? string.Empty)
                + " elapsedMs=" + elapsedMs);
        }

        internal void EnsureLr2SongDbSyncChartInfoIndexHydrated(string reason) =>
            projection.EnsureLr2SongDbSyncChartInfoIndexHydrated(reason);


        internal Func<ChartFile, BeMusicSeeker.Models.ChartDetails> CreateLr2SongDbSyncChartInfoResolverSnapshot() =>
            projection.CreateLr2SongDbSyncChartInfoResolverSnapshot();

        internal HashSet<string> CreateLr2SongDbSyncCurrentChartInfoParseFailureMd5Snapshot(string reason) =>
            projection.CreateLr2SongDbSyncCurrentChartInfoParseFailureMd5Snapshot(reason);

        internal void UpsertLr2SongDbSyncChartInfoIndexRows(IReadOnlyList<BeMusicSeeker.Models.ChartDetails> rows) =>
            projection.UpsertLr2SongDbSyncChartInfoIndexRows(rows);

        internal void UpdateLr2SongDbSyncProgress(Lr2SongDbSyncProgress progress) =>
            UpdateProgress(progress);

        internal int ApplyLr2SongDbSyncCurrentProjection(
            IReadOnlyList<Lr2SongDbSyncCurrentFact> currentFacts,
            string reason,
            bool logSummary,
            bool dispatchPresentation) =>
            projection.ApplyLr2SongDbSyncCurrentProjection(
                currentFacts,
                reason,
                logSummary,
                dispatchPresentation);

        /// <summary>任意の画面通知を依頼します。必須索引・互換性投影の完了条件にはしません。</summary>
        internal void DispatchWarningPresentationChanged(string reason, IReadOnlyList<string> md5s = null)
        {
            try { projection.DispatchWarningPresentationChanged(reason, md5s); }
            catch (Exception notificationFailure)
            {
                BMSLibrary.LogInstallPerformanceWarn("lr2_song_db_sync warning_notification_failed " + notificationFailure);
            }
        }

        /// <summary>必須終端投影と所有token確認を終えた要求のCompletedを既存状態保存窓口へ渡します。実要求版と進捗の公開は保存成功後に呼出し元が行います。</summary>
        internal void MarkLr2SongDbSyncCompletedStatus(string runId, int totalCount)
        {
            data.ApplyLr2SongDbSyncStatusMutation(
                new Lr2SongDbSyncStatusMutationRequest(
                    Lr2SongDbSyncStatusMutationKind.MarkCompleted,
                    runId,
                    processedCursor: totalCount,
                    totalCount,
                    stage: Lr2SongDbSyncService.CompletedStage,
                    detail: null,
                    DateTime.UtcNow));
        }

        /// <summary>同じrun IDの確定済み進捗を保持して失敗を保存します。</summary>
        internal void MarkLr2SongDbSyncFailedStatus(string runId, Exception ex)
        {
            data.ApplyLr2SongDbSyncStatusMutation(
                new Lr2SongDbSyncStatusMutationRequest(
                    Lr2SongDbSyncStatusMutationKind.MarkFailed,
                    runId,
                    processedCursor: null,
                    totalCount: null,
                    stage: "failed",
                    detail: ex?.Message,
                    DateTime.UtcNow));
        }

        /// <summary>LR2失敗の保存と公開を一箇所で終結します。同じ要求で既に確定したFailed/Incompleteを再通知・上書きしません。</summary>
        /// <param name="runId">下位実行の識別。実行開始前の失敗では空です。</param>
        /// <param name="requestVersion">今回の実要求版。開始前なら現在の要求版です。</param>
        /// <param name="failure">元の同期失敗または終了取消。</param>
        /// <param name="stage">失敗を観測した実段階。</param>
        /// <param name="interruptedByShutdown">終了による中断は既存Incompleteとして保存します。</param>
        internal void RecordLr2SongDbSyncFailure(string runId, int requestVersion,
            Exception failure, string stage, bool interruptedByShutdown = false)
        {
            Lr2SongDbSyncStatusSnapshot current = GetStatusSnapshot();
            if (current.Status is Lr2SongDbSyncStatusKind.Failed or Lr2SongDbSyncStatusKind.Incomplete) { return; }
            if (interruptedByShutdown)
            {
                MarkLr2SongDbSyncInterruptedStatus(runId, ObservableProcessedCount, ObservableTotalCount, stage);
                FailRequest(requestVersion, Lr2SongDbSyncStatusKind.Incomplete, stage, "shutdown_interrupted");
                return;
            }
            try { MarkLr2SongDbSyncFailedStatus(runId, failure); }
            catch (Exception statusFailure)
            {
                BMSLibrary.LogInstallPerformanceWarn("lr2_song_db_sync failure_status_write_failed "
                    + statusFailure + " original=" + failure);
            }
            FailRequest(requestVersion, Lr2SongDbSyncStatusKind.Failed, stage, failure.Message);
        }

        internal void LogInstallPerformance(string message) =>
            BMSLibrary.LogInstallPerformance(message);

        internal void MarkLr2SongDbSyncInterruptedStatus(

            string runId,
            int processedCursor,
            int totalCount,
            string stage)
        {
            try
            {
                data.ApplyLr2SongDbSyncStatusMutation(
                    new Lr2SongDbSyncStatusMutationRequest(
                        Lr2SongDbSyncStatusMutationKind.MarkIncomplete,
                        runId,
                        processedCursor: Math.Max(0, processedCursor),
                        totalCount: Math.Max(0, totalCount),
                        stage,
                        detail: "shutdown_interrupted",
                        DateTime.UtcNow));
            }
            catch (Exception statusFailure)
            {
                BMSLibrary.LogInstallPerformanceWarn("lr2_song_db_sync interrupted_status_write_failed " + statusFailure);
            }
        }

        internal Lr2SongDbSyncStatusSnapshot GetStatusSnapshot()
        {
            lock (StatusGate)
            {
                return Status?.Clone() ?? new Lr2SongDbSyncStatusSnapshot
                {
                    Status = Lr2SongDbSyncStatusKind.NotNeeded
                };
            }
        }

        internal void PublishStatus(Lr2SongDbSyncStatusSnapshot status)
        {
            lock (StatusGate)
            {
                Lr2SongDbSyncStatusSnapshot next = status?.Clone() ?? new Lr2SongDbSyncStatusSnapshot
                {
                    Status = Lr2SongDbSyncStatusKind.NotNeeded
                };
                Status = next;
            }
            SetObservableStatusVersion(ObservableStatusVersion + 1);
        }

        private void OnPropertyChanged(string propertyName)
        {
            try
            {
                queueObservablePropertyChange(propertyName);
            }
            catch (Exception ex)
            {
                BMSLibrary.LogInstallPerformanceWarn(
                    "lr2_sync_property_publication_queue_failed property="
                    + (propertyName ?? string.Empty)
                    + " exception="
                    + ex.GetType().Name
                    + " message="
                    + BMSLibrary.GetDisplayedExceptionMessage(ex).Replace(Environment.NewLine, " | "));
            }
        }

        private void SetObservableRunning(bool value)
        {
            if (ObservableRunning != value)
            {
                ObservableRunning = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncRunning));
            }
        }

        private void SetObservableRequestedVersion(int value)
        {
            if (ObservableRequestedVersion != value)
            {
                ObservableRequestedVersion = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncRequestedVersion));
            }
        }

        private void SetObservableCompletedVersion(int value)
        {
            if (ObservableCompletedVersion != value)
            {
                ObservableCompletedVersion = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncCompletedVersion));
            }
        }

        private void SetObservableFailedVersion(int value)
        {
            if (ObservableFailedVersion != value)
            {
                ObservableFailedVersion = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncFailedVersion));
            }
        }

        private void SetObservableTotalCount(int value)
        {
            if (ObservableTotalCount != value)
            {
                ObservableTotalCount = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncTotalCount));
            }
        }

        private void SetObservableProcessedCount(int value)
        {
            if (ObservableProcessedCount != value)
            {
                ObservableProcessedCount = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncProcessedCount));
            }
        }

        private void SetObservableStage(string value)
        {
            value ??= string.Empty;
            if (!string.Equals(ObservableStage, value, StringComparison.Ordinal))
            {
                ObservableStage = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncStage));
            }
        }

        private void SetObservableStageProcessedCount(int value)
        {
            if (ObservableStageProcessedCount != value)
            {
                ObservableStageProcessedCount = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncStageProcessedCount));
            }
        }

        private void SetObservableStageTotalCount(int value)
        {
            if (ObservableStageTotalCount != value)
            {
                ObservableStageTotalCount = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncStageTotalCount));
            }
        }

        private void SetObservableFailureMessage(string value)
        {
            value ??= string.Empty;
            if (!string.Equals(ObservableFailureMessage, value, StringComparison.Ordinal))
            {
                ObservableFailureMessage = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncFailureMessage));
            }
        }

        private void SetObservableStatusVersion(int value)
        {
            if (ObservableStatusVersion != value)
            {
                ObservableStatusVersion = value;
                OnPropertyChanged(nameof(BMSLibrary.Lr2SongDbSyncStatusVersion));
            }
        }



        /// <summary>同じ受付中に生成準備結果を探索面へ反映し、受理済み設定と対応させます。</summary>
        /// <param name="options">生成準備とworkerへ共通に渡す変更不能設定。省略時は現設定を捕捉します。</param>






        internal CustomFolderOutputPhysicalSurface GetCurrentAppManagedCustomFolderOutputPhysicalSurface()
        {
            lock (ScanSurfaceGate)
            {
                return AppManagedCustomFolderOutputPhysicalSurface ?? CustomFolderOutputPhysicalSurface.Empty;
            }
        }





        private List<string> CreateLr2SongDbSyncLr2FolderDiscoveryDirectories(
            IEnumerable<string> rootDirectories,
            BmsLibraryOptionsSnapshot options = null)
        {
            options ??= data.CurrentOptionsSnapshot;
            return Lr2FolderFileDiscoveryService.CreateDiscoveryDirectories(
                rootDirectories,
                CreateNormalCustomFolderOutputBaseDirectories(options),
                options.LR2CustomFolderOutputBaseDirRootType,
                CreateLr2SongDbSyncBuiltinFolderSourceDirectories(options));
        }



        internal void CompleteRequest(int requestVersion, string stage)
        {
            lock (RequestGate)
            {
                CompletedVersion = Math.Max(CompletedVersion, requestVersion);
                SetObservableCompletedVersion(CompletedVersion);
                SetObservableStage(stage ?? string.Empty);
                SetObservableStageProcessedCount(ObservableStageTotalCount > 0
                    ? ObservableStageTotalCount
                    : ObservableProcessedCount);
                SetObservableStageTotalCount(ObservableStageTotalCount > 0
                    ? ObservableStageTotalCount
                    : ObservableTotalCount);
                Running = false;
                SetObservableRunning(false);
                DisposeCancellationUnsafe();
            }
            PublishStatus(BMSLibrary.CreateRuntimeLr2SongDbSyncStatus(
                Lr2SongDbSyncStatusKind.Completed,
                ObservableStage,
                ObservableProcessedCount,
                ObservableTotalCount,
                lastError: null,
                ObservableStageProcessedCount,
                ObservableStageTotalCount));
        }

        internal void FailRequest(
            int requestVersion,
            Lr2SongDbSyncStatusKind status,
            string stage,
            string message)
        {
            lock (RequestGate)
            {
                FailedVersion = Math.Max(FailedVersion, requestVersion);
                SetObservableFailedVersion(FailedVersion);
                SetObservableFailureMessage(message ?? string.Empty);
                SetObservableStage(stage ?? string.Empty);
                Running = false;
                SetObservableRunning(false);
                DisposeCancellationUnsafe();
            }
            PublishStatus(BMSLibrary.CreateRuntimeLr2SongDbSyncStatus(
                status,
                ObservableStage,
                ObservableProcessedCount,
                ObservableTotalCount,
                ObservableFailureMessage,
                ObservableStageProcessedCount,
                ObservableStageTotalCount));
        }

        /// <summary>
        /// 一回の進捗通知の値から公開状態を構成し、既存の観測プロパティも更新します。
        /// 楽曲処理と保存の通知が並行しても、公開状態の段階名と件数を別通知の値から読み戻しません。
        /// </summary>
        internal void UpdateProgress(Lr2SongDbSyncProgress progress)
        {
            if (progress == null)
            {
                return;
            }
            Lr2SongDbSyncStatusSnapshot status = BMSLibrary.CreateRuntimeLr2SongDbSyncStatus(
                Lr2SongDbSyncStatusKind.Running,
                progress.Stage ?? string.Empty,
                Math.Max(0, progress.ProcessedCursor),
                Math.Max(0, progress.TotalCount),
                lastError: null,
                Math.Max(0, progress.StageProcessedCount),
                Math.Max(0, progress.StageTotalCount));
            SetObservableTotalCount(status.TotalCount.GetValueOrDefault());
            SetObservableProcessedCount(status.ProcessedCursor.GetValueOrDefault());
            SetObservableStage(status.Stage);
            SetObservableStageProcessedCount(status.StageProcessedCount.GetValueOrDefault());
            SetObservableStageTotalCount(status.StageTotalCount.GetValueOrDefault());
            PublishStatus(status);
        }

        internal void DisposeCancellation()
        {
            lock (RequestGate)
            {
                DisposeCancellationUnsafe();
            }
        }

        private void DisposeCancellationUnsafe()
        {
            Cancellation?.Dispose();
            Cancellation = null;
        }

        internal bool RequestShutdownCancellation(string reason)
        {
            lock (RequestGate)
            {
                if (!Running || Cancellation == null)
                {
                    return false;
                }
                LogInstallPerformance("lr2_song_db_sync shutdown_cancellation_requested"
                    + " reason=" + (reason ?? "unknown")
                    + " stage=" + (ObservableStage ?? string.Empty)
                    + " processed=" + ObservableProcessedCount
                    + " total=" + ObservableTotalCount);
                Cancellation.Cancel();
                return true;
            }
        }

        /// <summary>共通受付の保持だけで新しい変更のBusyを判定します。Busyは戻り値だけで返し、ダイアログを要求しません。</summary>
        internal bool TryBlockMutation(string operation, LibraryFileMutationCapability capability = null)
        {
            if (capability != null) { capability.Validate(operationAdmission); return false; }
            return operationAdmission.IsActive;
        }

        /// <summary>新要求は非待機で共通受付を取得し、受理済み継続は明示権限を検査して借用します。Busyはnullで返し、ダイアログを要求しません。</summary>
        internal LibraryFileMutationLease TryBeginMutation(string operation,
            LibraryFileMutationCapability capability = null)
        {
            if (capability != null) { return operationAdmission.Borrow(capability); }
            if (operationAdmission.TryEnter(out IDisposable lease)) { return (LibraryFileMutationLease)lease; }
            return null;
        }

        /// <summary>受理済み背景処理が先行操作の実終端後に共通受付を取得します。</summary>
        internal async Task<LibraryFileMutationLease> AcquireAcceptedBackgroundMutationAsync(string operation)
            => (LibraryFileMutationLease)await operationAdmission.EnterAcceptedBackgroundAsync().ConfigureAwait(false);

        /// <summary>本モデルの共通受付から発行した生存権限だけを検査します。</summary>
        internal void ThrowIfLr2SongDbSyncMutationBlocked(string operation, LibraryFileMutationCapability mutationCapability)
            => RequireMutationCapability(mutationCapability);

        private int BeginLr2SongDbSyncRequestUnsafe()
        {
            RequestedVersion++;
            int requestVersion = RequestedVersion;
            Cancellation?.Dispose();
            Cancellation = new CancellationTokenSource();
            SetObservableRequestedVersion(requestVersion);
            SetObservableTotalCount(0);
            SetObservableProcessedCount(0);
            SetObservableStage("queued");
            SetObservableStageProcessedCount(0);
            SetObservableStageTotalCount(0);
            SetObservableFailureMessage(string.Empty);
            Running = true;
            SetObservableRunning(true);
            return requestVersion;
        }

        private void RequireMutationCapability(LibraryFileMutationCapability mutationCapability)
        {
            if (mutationCapability == null)
            {
                throw new ArgumentNullException(nameof(mutationCapability));
            }
            mutationCapability.Validate(operationAdmission);
        }


        private Lr2SongDbSyncRuntimeSnapshot CreateRuntimeSnapshotUnsafe()
        {
            return new Lr2SongDbSyncRuntimeSnapshot
            {
                Running = Running,
                RequestedVersion = ObservableRequestedVersion,
                Stage = ObservableStage ?? string.Empty,
                ProcessedCount = ObservableProcessedCount,
                TotalCount = ObservableTotalCount,
                StageProcessedCount = ObservableStageProcessedCount,
                StageTotalCount = ObservableStageTotalCount
            };
        }
    }
}
