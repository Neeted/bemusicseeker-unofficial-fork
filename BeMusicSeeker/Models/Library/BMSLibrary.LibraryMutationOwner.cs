using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using Ribbit.Logging;
using Ribbit.Util.Extensions;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;

namespace BeMusicSeeker.Models;

/// <summary>
/// file mutation、導入、走査、metadataの確定事実から、catalog・索引・参照の共通反映と公開順序を管理します。
/// 各専門ownerを明示依存として使い、集約facadeや反映代行用のoperation portは保持しません。
/// </summary>
internal sealed partial class LibraryMutationOwner
{
    private readonly LibraryFileOperationSynchronization synchronization;
    private readonly BmsRootRegistrationStore bmsRootRegistrations;

    private readonly BmsLibraryLibraryFileOperationsService libraryFileOperationsService;

    private readonly BmsLibraryPackageInstallService packageInstallService;

    private readonly PackageLifecycleOwner packageLifecycleOwner;

    private readonly LibraryResourceIndexOwner resourceIndexOwner;

    private readonly IRootFileEnumerator rootFileEnumerator;

    private readonly IFileMutationService fileMutationService;

    private readonly InstallDestinationStateOwner installDestinationStateOwner;

    private readonly BMSLibrary.Lr2SynchronizationOwner lr2SynchronizationOwner;

    private readonly CatalogOwnedCollectionOwner catalogOwnedCollectionOwner;


    private readonly CatalogMutationOwner catalogMutationOwner;

    private readonly CatalogMaintenanceOwner catalogMaintenanceOwner;

    private readonly ResourceHealthIndexOwner resourceHealthOwner;


    private readonly object ownedInputSnapshotGate;

    private readonly NormalLibraryRefreshPublisher normalLibraryRefreshPublisher;

    private readonly Func<CatalogInstalledTargetUpsertReceipt, int, Lr2NormalFolderCatalogMutationReceipt> createInstalledTargetLr2NormalFolderMutationReceipt;

    private readonly Func<CatalogMutationReceipt, int, Lr2NormalFolderCatalogMutationReceipt> createCatalogLr2NormalFolderMutationReceipt;

    private readonly Func<bool, bool> invalidateDuplicateChartGroupsCache;

    private readonly Action raiseDuplicateChartGroupsChanged;

    private readonly Action markDuplicateWarningFullClearPending;

    private readonly Action invalidateParentFolderListCache;

    private readonly Action notifyParentFolderListCacheChanged;

    private readonly Action raiseCatalogRevisionChanged;

    private readonly Action raiseNormalLibraryRefreshVersionChanged;



    private readonly Func<string, ResourceMaintenanceTargetSet> createFullOwnedResourceMaintenanceTargetSet;

    private readonly Action<string, string> logStartupMemoryCheckpoint;

    private readonly Func<IEnumerable<ChartFile>, string, string> createChartFolderPathFromCharts;

    private readonly Func<ChartFile, IEnumerable<string>> getDuplicateInstallRepairPaths;

    private readonly Func<IEnumerable<ChartFile>, LibraryFileMutationCapability, Action<Action>, MaintenanceReadFailureCollector, MaintenanceWorkflowResult> applyMergeFolderMaintenance;

    private readonly Action<string, DirectoryResourceLookupCache.ReverseLookupMutationResult> logReverseLookupMutationAndQueueWarmupIfNeeded;

    private readonly Action<string> logInstallPerformance;

    private readonly Action<string> logInstallPerformanceWarning;

    private readonly Action<string> logFileInfo;

    private readonly Action<Exception, string> logFileWarning;

    private readonly FileMutationOptions targetOnlyFileMutationOptions;

    private readonly FileMutationOptions recursiveDirectoryTreeFileMutationOptions;

    private readonly AutoRenameBatchCoordinator autoRenameBatchCoordinator;

    /// <summary>
    /// 計画の導入先対象と現在の項目を結ぶ、形式・完全一致パス・ハッシュの照合キーです。
    /// 承認フォルダと保留項目の積で増える比較を避けるため、索引のキーとして使います。
    /// </summary>
    private readonly record struct InstallDestinationTargetKey(ChartFileKind Kind, string Path, string Md5, string Sha256)
    {
        internal static InstallDestinationTargetKey Create(ChartFileKind kind, string path, string md5, string sha256)
            => new(kind, path, (md5 ?? string.Empty).ToUpperInvariant(), (sha256 ?? string.Empty).ToUpperInvariant());

        internal static InstallDestinationTargetKey Create(ChartFile chart) => Create(chart.Kind, chart.Path, chart.Md5, chart.Sha256);

        internal static InstallDestinationTargetKey Create(LibraryChartRemovalInstallDestinationTarget target)
            => Create(target.Kind, target.Path, target.Md5, target.Sha256);
    }

    private sealed class DetachedFixTarget
    {
        internal LibraryFileOperationTargetSnapshot Original { get; init; }

        internal ChartFile DetachedChart { get; init; }
    }

    /// <summary>
    /// canonical owner と file/package service を結び、library mutation owner を構築します。
    /// file mutation は外側の lease から受けた capability を使って LR2 bridge と
    /// catalog apply の所有範囲を共有します。導入先修正・統合の必須保守も同じ生存権限を借用し、
    /// 実反映・後片付けの終端まで受付を保持します。公開通知は既存の延期先へまとめます。
    /// </summary>
    /// <remarks>
    /// CatalogOwnedCollectionOwner、CatalogOwnedCollectionOwner、CatalogMutationOwner、
    /// CatalogMaintenanceOwner、ResourceHealthIndexOwner、PlaylistReferenceOwner、
    /// InstallDestinationStateOwner、PackageLifecycleOwner、ResourceIndexOwner、
    /// LR2 synchronization owner への依存をここで明示します。lookup state の構築、
    /// mutation facts の判定、適用順序、currentness gate の境界はこの owner が所有し、
    /// 外部へは確定 receipt と lease 解放後の action だけを返します。
    /// </remarks>
    /// <param name="bmsRootRegistrations">物理成功と承認からLibraryが求めた最終利用者一覧を保存・公開する主体。</param>
    /// <param name="applyMergeFolderMaintenance">統合と同じ生存権限で必須保守を行い、公開通知を既存の延期先へ渡す処理。</param>
    /// <param name="rootFileEnumerator">資源索引へ反映するフォルダのファイルを読む列挙境界。</param>
    internal LibraryMutationOwner(
        LibraryFileOperationSynchronization synchronization,
        BmsLibraryLibraryFileOperationsService libraryFileOperationsService,
        BmsLibraryPackageInstallService packageInstallService,
        PackageLifecycleOwner packageLifecycleOwner,
        LibraryResourceIndexOwner resourceIndexOwner,
        IFileMutationService fileMutationService,
        InstallDestinationStateOwner installDestinationStateOwner,
        BMSLibrary.Lr2SynchronizationOwner lr2SynchronizationOwner,
        CatalogOwnedCollectionOwner catalogOwnedCollectionOwner,
        CatalogMutationOwner catalogMutationOwner,
        CatalogMaintenanceOwner catalogMaintenanceOwner,
        ResourceHealthIndexOwner resourceHealthOwner,
        object ownedInputSnapshotGate,
        NormalLibraryRefreshPublisher normalLibraryRefreshPublisher,
        Func<CatalogInstalledTargetUpsertReceipt, int, Lr2NormalFolderCatalogMutationReceipt> createInstalledTargetLr2NormalFolderMutationReceipt,
        Func<CatalogMutationReceipt, int, Lr2NormalFolderCatalogMutationReceipt> createCatalogLr2NormalFolderMutationReceipt,
        Func<bool, bool> invalidateDuplicateChartGroupsCache,
        Action raiseDuplicateChartGroupsChanged,
        Action markDuplicateWarningFullClearPending,
        Action invalidateParentFolderListCache,
        Action notifyParentFolderListCacheChanged,
        Action raiseCatalogRevisionChanged,
        Action raiseNormalLibraryRefreshVersionChanged,
        Func<string, ResourceMaintenanceTargetSet> createFullOwnedResourceMaintenanceTargetSet,
        Action<string, string> logStartupMemoryCheckpoint,
        Func<IEnumerable<ChartFile>, string, string> createChartFolderPathFromCharts,
        Func<ChartFile, IEnumerable<string>> getDuplicateInstallRepairPaths,
        Func<IEnumerable<ChartFile>, LibraryFileMutationCapability, Action<Action>, MaintenanceReadFailureCollector, MaintenanceWorkflowResult> applyMergeFolderMaintenance,
        Action<string, DirectoryResourceLookupCache.ReverseLookupMutationResult> logReverseLookupMutationAndQueueWarmupIfNeeded,
        Action<string> logInstallPerformance,
        Action<string> logInstallPerformanceWarning,
        Action<string> logFileInfo,
        Action<Exception, string> logFileWarning,
        FileMutationOptions targetOnlyFileMutationOptions,
        FileMutationOptions recursiveDirectoryTreeFileMutationOptions,
        BmsRootRegistrationStore bmsRootRegistrations,
        IRootFileEnumerator rootFileEnumerator)
    {
        this.bmsRootRegistrations = bmsRootRegistrations ?? throw new ArgumentNullException(nameof(bmsRootRegistrations));
        this.synchronization = synchronization ?? throw new ArgumentNullException(nameof(synchronization));
        this.libraryFileOperationsService = libraryFileOperationsService ?? throw new ArgumentNullException(nameof(libraryFileOperationsService));
        this.packageInstallService = packageInstallService ?? throw new ArgumentNullException(nameof(packageInstallService));
        this.packageLifecycleOwner = packageLifecycleOwner ?? throw new ArgumentNullException(nameof(packageLifecycleOwner));
        this.resourceIndexOwner = resourceIndexOwner ?? throw new ArgumentNullException(nameof(resourceIndexOwner));
        this.rootFileEnumerator = rootFileEnumerator;
        this.fileMutationService = fileMutationService ?? throw new ArgumentNullException(nameof(fileMutationService));
        this.installDestinationStateOwner = installDestinationStateOwner ?? throw new ArgumentNullException(nameof(installDestinationStateOwner));
        this.lr2SynchronizationOwner = lr2SynchronizationOwner ?? throw new ArgumentNullException(nameof(lr2SynchronizationOwner));
        this.catalogOwnedCollectionOwner = catalogOwnedCollectionOwner ?? throw new ArgumentNullException(nameof(catalogOwnedCollectionOwner));
        this.catalogMutationOwner = catalogMutationOwner ?? throw new ArgumentNullException(nameof(catalogMutationOwner));
        this.catalogMaintenanceOwner = catalogMaintenanceOwner ?? throw new ArgumentNullException(nameof(catalogMaintenanceOwner));
        this.resourceHealthOwner = resourceHealthOwner ?? throw new ArgumentNullException(nameof(resourceHealthOwner));
        this.ownedInputSnapshotGate = ownedInputSnapshotGate ?? throw new ArgumentNullException(nameof(ownedInputSnapshotGate));
        this.normalLibraryRefreshPublisher = normalLibraryRefreshPublisher ?? throw new ArgumentNullException(nameof(normalLibraryRefreshPublisher));
        this.createInstalledTargetLr2NormalFolderMutationReceipt = createInstalledTargetLr2NormalFolderMutationReceipt ?? throw new ArgumentNullException(nameof(createInstalledTargetLr2NormalFolderMutationReceipt));
        this.createCatalogLr2NormalFolderMutationReceipt = createCatalogLr2NormalFolderMutationReceipt ?? throw new ArgumentNullException(nameof(createCatalogLr2NormalFolderMutationReceipt));
        this.invalidateDuplicateChartGroupsCache = invalidateDuplicateChartGroupsCache ?? throw new ArgumentNullException(nameof(invalidateDuplicateChartGroupsCache));
        this.raiseDuplicateChartGroupsChanged = raiseDuplicateChartGroupsChanged ?? throw new ArgumentNullException(nameof(raiseDuplicateChartGroupsChanged));
        this.markDuplicateWarningFullClearPending = markDuplicateWarningFullClearPending ?? throw new ArgumentNullException(nameof(markDuplicateWarningFullClearPending));
        this.invalidateParentFolderListCache = invalidateParentFolderListCache ?? throw new ArgumentNullException(nameof(invalidateParentFolderListCache));
        this.notifyParentFolderListCacheChanged = notifyParentFolderListCacheChanged ?? throw new ArgumentNullException(nameof(notifyParentFolderListCacheChanged));
        this.raiseCatalogRevisionChanged = raiseCatalogRevisionChanged ?? throw new ArgumentNullException(nameof(raiseCatalogRevisionChanged));
        this.raiseNormalLibraryRefreshVersionChanged = raiseNormalLibraryRefreshVersionChanged ?? throw new ArgumentNullException(nameof(raiseNormalLibraryRefreshVersionChanged));
        this.createFullOwnedResourceMaintenanceTargetSet = createFullOwnedResourceMaintenanceTargetSet ?? throw new ArgumentNullException(nameof(createFullOwnedResourceMaintenanceTargetSet));
        this.logStartupMemoryCheckpoint = logStartupMemoryCheckpoint ?? throw new ArgumentNullException(nameof(logStartupMemoryCheckpoint));
        this.createChartFolderPathFromCharts = createChartFolderPathFromCharts ?? throw new ArgumentNullException(nameof(createChartFolderPathFromCharts));
        this.getDuplicateInstallRepairPaths = getDuplicateInstallRepairPaths ?? throw new ArgumentNullException(nameof(getDuplicateInstallRepairPaths));
        this.applyMergeFolderMaintenance = applyMergeFolderMaintenance
            ?? throw new ArgumentNullException(nameof(applyMergeFolderMaintenance));
        this.logReverseLookupMutationAndQueueWarmupIfNeeded = logReverseLookupMutationAndQueueWarmupIfNeeded ?? throw new ArgumentNullException(nameof(logReverseLookupMutationAndQueueWarmupIfNeeded));
        this.logInstallPerformance = logInstallPerformance ?? throw new ArgumentNullException(nameof(logInstallPerformance));
        this.logInstallPerformanceWarning = logInstallPerformanceWarning ?? throw new ArgumentNullException(nameof(logInstallPerformanceWarning));
        this.logFileInfo = logFileInfo ?? throw new ArgumentNullException(nameof(logFileInfo));
        this.logFileWarning = logFileWarning ?? throw new ArgumentNullException(nameof(logFileWarning));
        this.targetOnlyFileMutationOptions = targetOnlyFileMutationOptions ?? throw new ArgumentNullException(nameof(targetOnlyFileMutationOptions));
        this.recursiveDirectoryTreeFileMutationOptions = recursiveDirectoryTreeFileMutationOptions ?? throw new ArgumentNullException(nameof(recursiveDirectoryTreeFileMutationOptions));
        autoRenameBatchCoordinator = new(this);
    }

    /// <summary>管理出力と交差する実変更だけPを取得します。Busyは副作用前に、この操作の収集先へ既存の警告を加えます。</summary>
    /// <param name="paths">最初の副作用前に固定した実変更先と変更元。</param>
    /// <param name="notices">Busyの警告を加える、この操作の収集先。</param>
    /// <param name="lease">交差時に後片付けまで保持するP。非交差ではnullです。</param>
    /// <param name="capability">外側の変更権限。</param>
    /// <param name="optionsSnapshot">同じ操作で捕捉した設定。省略時は現在の設定を捕捉します。</param>
    internal bool TryEnterManagedOutputMutation(IEnumerable<string> paths, LibraryOperationNotices notices, out LibraryFileMutationLease lease, LibraryFileMutationCapability capability = null, BmsLibraryOptionsSnapshot optionsSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(notices);
        if (lr2SynchronizationOwner.TryEnterManagedOutputMutation(paths, out lease, capability, optionsSnapshot)) { return true; }
        AddNotice(notices, Resources.Warn_LibraryOperationBusy, Resources.MessageBoxTitle_Warning, MessageBoxImage.Exclamation);
        return false;
    }

    /// <summary>従来の走査root同値保護を判断します。有効な現在導入先も確定登録に含まれます。</summary>
    internal bool IsLibraryRootFolder(string folderPath)
    {
        return GetLibraryDirectories().Contains(folderPath, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>公開済みの確定登録から、空の登録子を含めた移動元の保護を判断します。登録配下にあるだけの通常作品は除きません。</summary>
    internal bool ContainsRegisteredBmsRoot(string sourceDirectory)
        => BmsLibraryLibraryFileOperationsService.ContainsRegisteredBmsRoot(sourceDirectory,
            BmsRootRegistrationStore.CaptureUserRoots(lr2SynchronizationOwner.CurrentOptionsSnapshot));

    /// <summary>
    /// 呼出し時点の確定登録を一度だけ捕捉し、<see cref="ContainsRegisteredBmsRoot(string)"/> と同じ判定を行う述語を返します。
    /// 多数のフォルダを判定する呼出し側が、フォルダごとに登録を取り直さず、同じ登録の組で判定するために使います。
    /// </summary>
    internal Func<string, bool> CaptureRegisteredBmsRootPredicate()
    {
        IReadOnlyList<string> roots = BmsRootRegistrationStore.CaptureUserRoots(lr2SynchronizationOwner.CurrentOptionsSnapshot);
        return directory => BmsLibraryLibraryFileOperationsService.ContainsRegisteredBmsRoot(directory, roots);
    }

    /// <summary>登録範囲を消費する要求の拒否理由を、この操作の収集先へ加えます。</summary>
    internal static void AddCannotMoveRegisteredBmsRootNotice(LibraryOperationNotices notices, string sourceDirectory)
        => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Warn_CannotMoveRegisteredBmsRoot,
            Resources.MessageBoxTitle_Warning, MessageBoxImage.Exclamation, [sourceDirectory]));

    /// <summary>手動・自動改名と受付前判定が共有する名前の正規化です。ファイルシステムへアクセスしません。</summary>
    internal string NormalizeAutoRenameFolderName(string folderName)
    {
        folderName ??= string.Empty;
        BmsLibraryOptionsSnapshot options = lr2SynchronizationOwner.CurrentOptionsSnapshot;
        if (options.UseOnlyShiftJISChars)
        {
            folderName = folderName.ToSjisSchemeString();
        }
        return folderName.RemoveInvalidFileNameChars();
    }

    internal bool DirectoryExists(string folderPath)
    {
        return LongPathFileSystem.DirectoryExists(folderPath);
    }

    internal bool EntryExists(string path)
    {
        return LongPathFileSystem.EntryExists(path);
    }

    private IDisposable EnterFolderMoveReadScope()
    {
        return synchronization.EnterFolderMoveReadScope();
    }

    private IDisposable EnterNormalInvalidExtensionRenameSnapshotScope()
    {
        return synchronization.EnterNormalInvalidExtensionRenameSnapshotScope();
    }

    private IDisposable EnterPendingInvalidExtensionRenameSnapshotScope()
    {
        return synchronization.EnterPendingInvalidExtensionRenameSnapshotScope();
    }

    private IDisposable EnterLibraryChartRemovalSnapshotScope()
    {
        return synchronization.EnterLibraryChartRemovalSnapshotScope();
    }

    private IDisposable EnterFixInstallationDirectorySnapshotScope()
    {
        return synchronization.EnterFixInstallationDirectorySnapshotScope();
    }

    internal void RunWithMergeSnapshotLocks(Action action)
    {
        using IDisposable snapshotScope = synchronization.EnterMergeSnapshotScope();
        action();
    }

    private bool TryBlockCatalogMutation(string operation, LibraryOperationNotices notices, LibraryFileMutationCapability capability = null)
    {
        return synchronization.TryBlockCatalogMutation(operation, notices, capability);
    }

    /// <summary>
    /// installed lookup と導入見積もり metadata を同じ currentness 境界で失効させます。
    /// </summary>
    internal void InvalidateInstalledDirectoryIndex()
    {
        lock (ownedInputSnapshotGate)
        {
            catalogOwnedCollectionOwner.InvalidateInstalledChartLookup();
        }
    }

    /// <summary>
    /// Runs a folder mutation with an explicit capability issued by its outer
    /// lease.  Nested catalog/file apply must use this overload; no ambient
    /// authorization is available.
    /// </summary>
    internal void RunWithFolderMoveWriteLocks(
        Action<LibraryFileMutationCapability> action, LibraryOperationNotices notices, LibraryFileMutationCapability existingCapability = null)
    {
        ArgumentNullException.ThrowIfNull(notices);
        using LibraryFileMutationLease mutationLease = synchronization.EnterFolderMoveWriteScope(notices, existingCapability);
        if (mutationLease == null)
        {
            return;
        }
        using LibraryFileMutationCapability capability = mutationLease.CreateMutationCapability();
        capability.Validate(lr2SynchronizationOwner.OperationAdmission);
        action(capability);
    }

    /// <summary>
    /// Captures the minimum chart/package model snapshot needed to build a
    /// filesystem mutation plan.  The scope is deliberately short-lived and
    /// must be disposed before executing the plan.
    /// </summary>
    internal void RunWithFolderMoveSnapshotLocks(Action action)
    {
        using IDisposable snapshotScope = synchronization.EnterFolderMoveSnapshotScope();
        action();
    }

    /// <summary>通常譜面の拡張子変更を受理済み権限で実行します。モデルの短期snapshot排他は物理処理へ持ち越しません。</summary>
    internal void RunWithNormalInvalidExtensionRenameWriteLocks(
        Action<LibraryFileMutationCapability> action, LibraryOperationNotices notices, LibraryFileMutationCapability existingCapability = null)
    {
        ArgumentNullException.ThrowIfNull(notices);
        using (LibraryFileMutationLease mutationLease = synchronization.EnterNormalInvalidExtensionRenameWriteScope(notices, existingCapability))
        {
            if (mutationLease == null)
            {
                return;
            }
            using LibraryFileMutationCapability capability = mutationLease.CreateMutationCapability();
            capability.Validate(lr2SynchronizationOwner.OperationAdmission);
            action(capability);
        }
    }

    /// <summary>確認前に、生存tokenの現在配置を不変共通値として固定します。ファイル存在・属性は読みません。</summary>
    internal LibraryFileExtensionRenameBatch PrepareLibraryFileExtensionRenameBatch(
        IEnumerable<ChartFile> charts, string newExtension)
    {
        List<ChartFile> inputs = [.. (charts ?? []).Where(chart => chart?.Kind == ChartFileKind.Bms)];
        using IDisposable snapshotScope = EnterNormalInvalidExtensionRenameSnapshotScope();
        lock (catalogOwnedCollectionOwner.Gate)
        {
            return new LibraryFileExtensionRenameBatch(inputs
                .Select(chart => catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(chart)))
                .Where(chart => chart != null), newExtension, inputs.Count);
        }
    }

    /// <summary>保留譜面の拡張子変更を受理済み権限で実行し、既存の一括変更セッションへ集約します。</summary>
    internal void RunWithPendingInvalidExtensionRenameWriteLocks(
        Action<LibraryFileMutationCapability> action, LibraryFileMutationCapability existingCapability = null)
    {
        using (LibraryFileMutationLease mutationLease = synchronization.EnterPendingInvalidExtensionRenameWriteScope(existingCapability))
        {
            if (mutationLease == null)
            {
                throw new InvalidOperationException(Resources.Warn_LibraryOperationBusy);
            }
            using LibraryFileMutationCapability capability = mutationLease.CreateMutationCapability();
            capability.Validate(lr2SynchronizationOwner.OperationAdmission);
            action(capability);
        }
    }

    private void RunWithLibraryChartRemovalWriteLocks(
        Action<LibraryFileMutationCapability> action, LibraryOperationNotices notices, LibraryFileMutationCapability existingCapability = null)
    {
        using (LibraryFileMutationLease mutationLease = synchronization.EnterLibraryChartRemovalWriteScope(notices, existingCapability))
        {
            if (mutationLease == null)
            {
                return;
            }
            using LibraryFileMutationCapability capability = mutationLease.CreateMutationCapability();
            capability.Validate(lr2SynchronizationOwner.OperationAdmission);
            action(capability);
        }
    }

    internal List<LibraryChartRef> CreateNonNullChartRefList(IEnumerable<LibraryChartRef> charts)
    {
        return [.. (charts ?? []).Where(chart => chart != null)];
    }

    /// <summary>確定登録と同時公開された管理配置を一回捕捉し、利用者root本体を保護する移動計画を作成します。</summary>
    internal List<FolderAutoRenamePlan> BuildRootFolderMovePlans(
        IEnumerable<ChartFile> charts,
        string destinationDirectory)
    {
        BmsLibraryOptionsSnapshot options = lr2SynchronizationOwner.CurrentOptionsSnapshot;
        IReadOnlyList<string> registeredRoots = BmsRootRegistrationStore.CaptureUserRoots(options);
        return libraryFileOperationsService.BuildRootFolderMovePlans(
            ToLibraryChartRefs(charts),
            destinationDirectory,
            registeredRoots);
    }

    /// <summary>現在のownerとpackage参照からfolder移動factsを捕捉します。</summary>
    /// <param name="sourceDirectory">移動元folder。</param>
    /// <param name="destinationDirectory">移動先folder。</param>
    /// <param name="unregister">catalogから登録解除するかどうか。</param>
    /// <param name="notifyStorageRowPathChanges">storage row path通知を要求するかどうか。</param>
    /// <returns>catalog/package factsと通知方針。</returns>
    internal LibraryFolderMoveFacts BuildFolderMoveFacts(
        string sourceDirectory,
        string destinationDirectory,
        bool unregister,
        bool notifyStorageRowPathChanges)
    {
        return libraryFileOperationsService.BuildFolderMoveFacts(
            sourceDirectory,
            destinationDirectory,
            ToLibraryChartRefs(CreateOwnedRealPathChartSnapshotsUnsafe(sourceDirectory)),
            CreateInstallDestinationOverlayChartRefSnapshot(),
            packageLifecycleOwner.PendingPackages,
            packageLifecycleOwner.InstalledPackages,
            unregister,
            notifyStorageRowPathChanges);
    }

    /// <summary>削除の最初の確認前に、要求の形式・DB完全一致パスを検証して対象を固定します。</summary>
    /// <param name="charts">選択時の所持識別と捕捉した要求値。入力列は捕捉時にコピーします。</param>
    /// <returns>現在の共通値、同じ境界で得た確認候補・未解決結果。</returns>
    internal LibraryChartRemovalPreflight PrepareLibraryChartRemoval(IEnumerable<LibraryChartRef> charts)
    {
        List<LibraryChartRef> inputs = CreateNonNullChartRefList(charts);
        using IDisposable snapshotScope = EnterLibraryChartRemovalSnapshotScope();
        ILibraryChartCanonicalLookup lookup = CreateOwnedCanonicalChartLookupUnsafe();
        var targets = new List<ChartFile>();
        var canonicalCharts = new List<LibraryChartRef>();
        var unresolvedPaths = new List<string>();
        var added = new HashSet<OwnedChartToken>();
        int inputCount = 0;
        int pathOnlyInputCount = 0;
        foreach (LibraryChartRef input in inputs.Where(chart => !string.IsNullOrWhiteSpace(chart.Path)))
        {
            inputCount++;
            if (input.Token == null) { pathOnlyInputCount++; }
            LibraryChartRef current = lookup.ResolveCanonicalCharts([input]).CanonicalCharts.FirstOrDefault();
            if (current == null || current.Kind != input.Kind
                || !string.Equals(current.Path, input.Path, StringComparison.Ordinal))
            {
                unresolvedPaths.Add(input.Path);
                continue;
            }
            if (!added.Add(current.Token)) { continue; }
            canonicalCharts.Add(current);
            lock (catalogOwnedCollectionOwner.Gate)
            {
                targets.Add(catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(current));
            }
        }
        BmsLibraryOptionsSnapshot options = lr2SynchronizationOwner.CurrentOptionsSnapshot;
        var selection = new LibraryChartRemovalSelection(canonicalCharts);
        return new LibraryChartRemovalPreflight(targets,
            libraryFileOperationsService.GetWholeFolderDeleteCandidatePaths(selection, lookup),
            unresolvedPaths, inputCount, pathOnlyInputCount,
            BmsRootRegistrationStore.CaptureUserRoots(options), options.BMSInstallDir, selection: selection);
    }

    private LibraryCatalogMutationFacts ExecuteLibraryChartRemovalAfterAdmission(
        LibraryChartRemovalPreflight prepared,
        bool sendToRecycleBin,
        IReadOnlyList<string> approvedWholeFolderDeletePaths,
        LibraryFileMutationCapability mutationCapability,
        out LibraryPackageReferenceFacts packageReferenceFacts,
        out List<LibraryDeleteFailure> failures,
        out LibraryChartRemovalOutcome filesystemOutcome,
        out int inputChartCount,
        out int canonicalChartCount,
        out int unresolvedChartCount,
        out int pathOnlyInputCount,
        out int removedChartCount,
        out int folderDeleteCount,
        out int fileDeleteCount,
        out IReadOnlyList<DeletedResourceFolder> deletedFolders,
        ChartDeletionProgressControl progressControl = null)
    {
        ArgumentNullException.ThrowIfNull(mutationCapability);
        var validCanonicalCharts = new List<LibraryChartRef>();
        IReadOnlyList<ChartFile> validTargets;
        var unresolved = new List<LibraryDeleteFailure>();
        var targetFacts = new List<LibraryChartRemovalTarget>();
        LibraryChartRemovalPlan plan;
        Dictionary<InstallDestinationTargetKey, (PackageChartEntry Entry, ChartFile Chart)> installDestinationBindings;
        using (EnterLibraryChartRemovalSnapshotScope())
        {
            ILibraryChartCanonicalLookup lookup = CreateOwnedCanonicalChartLookupUnsafe();
            inputChartCount = prepared.InputCount;
            pathOnlyInputCount = prepared.PathOnlyInputCount;
            canonicalChartCount = prepared.Targets.Count;
            unresolvedChartCount = prepared.UnresolvedPaths.Count;
            validTargets = ResolvePreparedLibraryCharts(prepared.Targets, StringComparison.Ordinal);
            validCanonicalCharts.AddRange(validTargets.Select(chart => LibraryChartRef.FromChartFile(chart)));
            unresolved.AddRange(prepared.UnresolvedPaths.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => new LibraryDeleteFailure
                {
                    Path = path,
                    Exception = new InvalidOperationException("Library chart could not be resolved from the current catalog."),
                    IsDirectory = false,
                    Reason = "resolve_failed"
                }));

            // 導入先の状態は、フォルダ全体の削除を承認した場合にだけ計画へ使います。承認がなければ、
            // 保留パッケージの複製と導入先の重ね合わせを捕捉せず、削除ごとに数へ比例する処理を避けます。
            bool needsInstallDestinationContext = approvedWholeFolderDeletePaths.Count > 0;
            List<ChartPackage> pendingPackageSnapshots = needsInstallDestinationContext
                ? ClonePendingPackageSnapshots(packageLifecycleOwner.PendingPackages)
                : [];
            InstallDestinationOverlayChartRefSnapshot installDestinationOverlay = needsInstallDestinationContext
                ? CreateInstallDestinationOverlayChartRefSnapshot()
                : InstallDestinationOverlayChartRefSnapshot.Empty;
            plan = libraryFileOperationsService.BuildLibraryChartRemovalPlan(
                prepared.Selection,
                validCanonicalCharts,
                lookup,
                installDestinationOverlay,
                pendingPackageSnapshots,
                approvedWholeFolderDeletePaths);
            installDestinationBindings = CaptureInstallDestinationBindings(
                plan.InstallDestinationTargets,
                packageLifecycleOwner.PendingPackages,
                installDestinationOverlay,
                validTargets);
        }

        DirectoryResourceLookupCache resourceIndex = resourceIndexOwner.CaptureSnapshot().DirectoryLookupCache;
        var folderResources = new Dictionary<string, DeletedResourceFolder>(StringComparer.OrdinalIgnoreCase);
        LibraryChartRemovalExecutionResult execution = libraryFileOperationsService.ExecuteLibraryChartRemovalPlan(
            plan,
            sendToRecycleBin,
            fileMutationService,
            targetOnlyFileMutationOptions,
            recursiveDirectoryTreeFileMutationOptions,
            progressControl,
            folderPath => folderResources[folderPath] = DeletedResourceFolder.CaptureBeforeDelete(folderPath, resourceIndex, rootFileEnumerator));
        targetFacts.AddRange(execution.Targets);
        targetFacts.AddRange(prepared.RejectedTargets);
        targetFacts.AddRange(unresolved.Select(failure => new LibraryChartRemovalTarget(
            failure.Path, LibraryChartRemovalState.Unresolved, failure.Exception)));
        filesystemOutcome = new LibraryChartRemovalOutcome(targetFacts) { IsCanceled = execution.IsCanceled };
        var removalRequests = new List<OwnedChartRemoveRequest>();
        foreach (int targetIndex in execution.RemovedTargetIndexes.Distinct())
        {
            if (targetIndex < 0 || targetIndex >= validTargets.Count)
            {
                continue;
            }
            AddOwnerRemovalRequest(removalRequests, validTargets[targetIndex]);
        }
        List<LibraryDeleteFailure> operationFailures = [.. unresolved, .. execution.Failures];
        var installDestinationChanges = new List<LibraryInstallDestinationChange>();
        HashSet<string> deletedFolderPaths = new(execution.DeletedFolderPaths, StringComparer.OrdinalIgnoreCase);
        // Deleted folders use filesystem identity; the follow-up state targets are exact catalog rows.
        var clearedInstallTargets = new HashSet<string>(StringComparer.Ordinal);
        foreach (LibraryChartRemovalInstallDestinationTarget target in plan.InstallDestinationTargets ?? [])
        {
            if (target == null || !deletedFolderPaths.Contains(target.FolderPath))
            {
                continue;
            }
            if (!installDestinationBindings.TryGetValue(
                InstallDestinationTargetKey.Create(target), out (PackageChartEntry Entry, ChartFile Chart) binding))
            {
                continue;
            }
            string targetKey = (target.IsPendingPackageEntry ? "pending:" : "library:")
                + target.Kind + ":" + target.Path
                + (target.IsPendingPackageEntry ? ":" + target.FolderPath : string.Empty);
            if (!clearedInstallTargets.Add(targetKey))
            {
                continue;
            }
            if (binding.Entry != null)
            {
                installDestinationChanges.Add(new LibraryInstallDestinationChange
                {
                    Entry = binding.Entry,
                    Chart = binding.Entry.Chart,
                    SourceFolderPath = target.FolderPath,
                    InvalidateCandidates = true,
                    ClearInstallDestinationState = true
                });
            }
            else if (binding.Chart != null)
            {
                installDestinationChanges.Add(new LibraryInstallDestinationChange
                {
                    Chart = binding.Chart,
                    ClearInstallDestinationState = true
                });
            }
        }
        // Only successful filesystem subtrees are forwarded to the operation session.
        // The resource index itself must not change before the catalog durable point.
        deletedFolders = Array.AsReadOnly(deletedFolderPaths.Select(path => folderResources[path]).ToArray());
        failures = operationFailures;
        packageReferenceFacts = new LibraryPackageReferenceFacts(installDestinationChanges, []);
        removedChartCount = execution.RemovedTargetIndexes.Distinct().Count();
        folderDeleteCount = execution.FolderDeleteCount;
        fileDeleteCount = execution.FileDeleteCount;
        return new LibraryCatalogMutationFacts(removalRequests, [], []);
    }

    /// <summary>
    /// 物理削除で確定した事実を、与えられた変更セッションへ追加します。単体の削除は自分のセッションへ、
    /// 重複グループの一括整理は操作全体のセッションへ、同じ処理で追加します。
    /// 削除に成功しなかった対象と、物理変更を試みなかった対象は確定事実に含めません。
    /// </summary>
    /// <param name="notificationPolicy">保存行パス通知の方針。一括整理は、セッション全体の方針を変えないよう抑止を渡します。</param>
    private static void AppendLibraryChartRemovalToSession(
        LibraryMutationSession session,
        LibraryCatalogMutationFacts catalogFacts,
        LibraryPackageReferenceFacts packageReferenceFacts,
        LibraryChartRemovalOutcome filesystemOutcome,
        IReadOnlyList<DeletedResourceFolder> deletedFolders,
        LibraryStorageRowPathNotificationPolicy notificationPolicy)
    {
        session.AppendCatalogChange(catalogFacts, packageReferenceFacts, filesystemOutcome.Targets
            .Where(target => target.State == LibraryChartRemovalState.Confirmed)
            .Select(target => new LibraryMutationSessionTarget(target.Path, string.Empty)), notificationPolicy);
        session.AppendResourceDirectoryRemovals(deletedFolders);
    }

    private LibraryChartRemovalOutcome RemoveLibraryChartsCore(
        LibraryChartRemovalPreflight prepared,
        bool sendToRecycleBin,
        IEnumerable<string> approvedWholeFolderDeletePaths,
        LibraryFileMutationCapability mutationCapability,
        ICollection<Action> postLeaseNotifications,
        ICollection<Action> rootPendingPublications,
        LibraryOperationNotices notices,
        ChartDeletionProgressControl progressControl)
    {
        LibraryCatalogMutationFacts catalogFacts = ExecuteLibraryChartRemovalAfterAdmission(
            prepared,
            sendToRecycleBin,
            [.. (approvedWholeFolderDeletePaths ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)],
            mutationCapability,
            out LibraryPackageReferenceFacts packageReferenceFacts,
            out List<LibraryDeleteFailure> failures,
            out LibraryChartRemovalOutcome filesystemOutcome,
            out int inputChartCount,
            out int canonicalChartCount,
            out int unresolvedChartCount,
            out int pathOnlyInputCount,
            out int removedChartCount,
            out int folderDeleteCount,
            out int fileDeleteCount,
            out IReadOnlyList<DeletedResourceFolder> deletedFolders,
            progressControl);
        string[] deletedFolderPaths = [.. deletedFolders.Select(folder => folder.Path)];
        progressControl?.EnterApplying();
        string resultLog = "delete_library_result input=" + inputChartCount
            + " canonical=" + canonicalChartCount
            + " unresolved=" + unresolvedChartCount
            + " pathOnly=" + pathOnlyInputCount
            + " removed=" + removedChartCount
            + " failures=" + failures.Count
            + " folderDeletes=" + folderDeleteCount
            + " fileDeletes=" + fileDeleteCount
            + " canceled=" + filesystemOutcome.IsCanceled;
        ArgumentNullException.ThrowIfNull(postLeaseNotifications);
        LibraryMutationSessionReceipt sessionReceipt = null;
        Exception catalogFailure = null;
        try
        {
            using LibraryMutationSession session = BeginLibraryMutationSession(mutationCapability, "delete_library", postLeaseNotifications, notices);
            AppendLibraryChartRemovalToSession(
                session, catalogFacts, packageReferenceFacts, filesystemOutcome, deletedFolders,
                LibraryStorageRowPathNotificationPolicy.Notify);
            sessionReceipt = session.Commit();
        }
        catch (Exception failure) { catalogFailure = failure; }
        Exception registrationFailure = null;
        string[] deletedRegisteredScopes = [.. prepared.GetExecutableWholeFolderPaths(deletedFolderPaths).Where(prepared.ContainsRegisteredUserRoot)];
        string[] unregistered = prepared.RegisteredUserRoots.Where(root => deletedRegisteredScopes.Any(scope =>
            LongPathFileSystem.IsSameOrDescendantDirectoryPath(root, scope))).ToArray();
        if (unregistered.Length > 0)
        {
            try
            {
                IReadOnlyList<string> remaining = bmsRootRegistrations.CaptureUserRoots()
                    .Where(root => !unregistered.Contains(root, StringComparer.OrdinalIgnoreCase)).ToArray();
                bmsRootRegistrations.SaveUserRoots(remaining);
                ReevaluatePendingPackagesForSearchRoots(mutationCapability, rootPendingPublications);
                invalidateParentFolderListCache();
                postLeaseNotifications.Add(notifyParentFolderListCacheChanged);
            }
            catch (Exception failure) { registrationFailure = failure; }
        }
        postLeaseNotifications.Add(() => LogInstallPerformance(resultLog));
        // Commitも同じ変更事実がすべて空なら反映を行わないため、保護だけの要求を反映未確認として報告しません。
        return new LibraryChartRemovalOutcome(filesystemOutcome.Targets, sessionReceipt,
            catalogApplyAttempted: catalogFacts.HasChanges || packageReferenceFacts.HasChanges || deletedFolderPaths.Length > 0,
            registrationFailure: registrationFailure, catalogFailure: catalogFailure, deletedFolderPaths: deletedFolderPaths)
        { IsCanceled = filesystemOutcome.IsCanceled };
    }


    internal void LogReverseLookupMutationAndQueueWarmupIfNeeded(
        string reason,
        DirectoryResourceLookupCache.ReverseLookupMutationResult mutationResult)
    {
        logReverseLookupMutationAndQueueWarmupIfNeeded(reason, mutationResult);
    }

    internal static void AddCannotRenameRootFolderNotice(LibraryOperationNotices notices, string sourceDirectory)
        => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Warn_CannotRenameRootFolder,
            Resources.MessageBoxTitle_Warning, MessageBoxImage.Exclamation, [sourceDirectory]));

    internal static void AddRenameFolderNotExistsNotice(LibraryOperationNotices notices, string sourceDirectory)
        => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Warn_RenameFolderNotExists,
            Resources.MessageBoxTitle_Warning, MessageBoxImage.Exclamation, [sourceDirectory]));

    internal static void AddMoveDestinationAlreadyExistsNotice(LibraryOperationNotices notices, string sourceDirectory, string destinationDirectory)
        => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Warn_MoveDestAlreadyExists,
            Resources.MessageBoxTitle_Warning, MessageBoxImage.Exclamation, [sourceDirectory, destinationDirectory]));

    internal static void AddMoveDestinationRootNotFoundNotice(LibraryOperationNotices notices, string destinationDirectory)
        => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Error_MoveDestRootNotFound,
            Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [destinationDirectory]));

    internal static void AddDriveRootCannotChangeRootNotice(LibraryOperationNotices notices)
        => AddNotice(notices, Resources.Warn_DriveRootCannotChangeRoot,
            Resources.MessageBoxTitle_Confirm, MessageBoxImage.Exclamation);

    internal static void AddFolderMoveFailedNotice(LibraryOperationNotices notices, string sourceDirectory, string destinationDirectory, Exception exception)
        => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Error_FolderMoveFailed,
            Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [sourceDirectory, destinationDirectory, DisplayedExceptionMessage.Format(exception)], causeArgument: 2));

    /// <summary>
    /// 確定登録を一回捕捉し、選択自動改名の集約前保護へ渡します。モデルの排他は譜面の値の捕捉だけに使い、名前の計算とファイルシステムの確認へ持ち越しません。
    /// </summary>
    internal List<FolderAutoRenamePlan> BuildAutoRenamePlans(
        IEnumerable<ChartFile> selectedCharts,
        IEnumerable<string> rootFolders,
        bool renameRootFolder,
        Action<int, int, string> reportChecked)
    {
        BmsLibraryOptionsSnapshot options = lr2SynchronizationOwner.CurrentOptionsSnapshot;
        return libraryFileOperationsService.BuildAutoRenamePlans(
            selectedCharts,
            rootFolders,
            BmsRootRegistrationStore.CaptureUserRoots(options),
            renameRootFolder,
            folders => CaptureWithFolderMoveSnapshotLocks(() => CreateDirectLibraryChartSnapshotsInFolders(folders)),
            createChartFolderPathFromCharts,
            NormalizeAutoRenameFolderName,
            reportChecked);
    }

    /// <summary>
    /// 全件自動改名にも選択改名と同じ確定登録の保護と短い排他を適用します。
    /// 対象フォルダと譜面の値は別々に捕捉しますが、呼出元が共通受付を保持するため、その間に所持目録は変わりません。
    /// </summary>
    internal List<FolderAutoRenamePlan> BuildAutoRenamePlansForSourceFolders(
        string parentDirectory,
        Action<int, int, string> reportChecked)
    {
        BmsLibraryOptionsSnapshot options = lr2SynchronizationOwner.CurrentOptionsSnapshot;
        return libraryFileOperationsService.BuildAutoRenamePlansForSourceFolders(
            CaptureWithFolderMoveSnapshotLocks(() => CreateOwnedRealPathChartDirectoriesUnsafe(parentDirectory)),
            GetLibraryDirectories(),
            BmsRootRegistrationStore.CaptureUserRoots(options),
            renameRootFolder: false,
            folders => CaptureWithFolderMoveSnapshotLocks(() => CreateDirectLibraryChartSnapshotsInFolders(folders)),
            createChartFolderPathFromCharts,
            NormalizeAutoRenameFolderName,
            reportChecked);
    }

    private T CaptureWithFolderMoveSnapshotLocks<T>(Func<T> capture)
    {
        using IDisposable snapshotScope = synchronization.EnterFolderMoveSnapshotScope();
        return capture();
    }

    /// <summary>
    /// 確定した実移動だけを一つの変更セッションへ集約し、診断を含む終端事実を返します。
    /// LR2同期は呼出元が同じ外側の受付内で一回だけ完了します。
    /// </summary>
    /// <param name="batch">診断計画と停止前に確定した実移動。</param>
    /// <param name="mutationCapability">外側のfolder mutation leaseが保持するlive capability。</param>
    /// <param name="progressReporter">計画ごとの件数と反映段階の進捗の受け手。省略できます。</param>
    /// <param name="postLeaseNotifications">lease 解放後に一回公開する command-owned notifications。</param>
    /// <param name="notices">この操作の案内を集める入れ物。</param>
    /// <returns>session receipt、LR2 finalization inputs、診断を保持する immutable result。</returns>
    internal AutoRenameBatchResult ApplyAutoRenamePlansWithSessionReceipt(
        FolderMoveBatch batch,
        LibraryFileMutationCapability mutationCapability,
        Action<FolderAutoRenameProgressUpdate> progressReporter,
        ICollection<Action> postLeaseNotifications,
        LibraryOperationNotices notices)
    {
        ArgumentNullException.ThrowIfNull(mutationCapability);
        ArgumentNullException.ThrowIfNull(postLeaseNotifications);
        ArgumentNullException.ThrowIfNull(notices);
        return autoRenameBatchCoordinator.ApplyWithSessionReceipt(
            batch,
            mutationCapability,
            postLeaseNotifications,
            notices,
            progressReporter);
    }

    internal InstallDestinationOverlayChartRefSnapshot CreateInstallDestinationOverlayChartRefSnapshot()
    {
        return installDestinationStateOwner.CreateOverlaySnapshot(out _);
    }

    /// <summary>指定済みoverlayを使ってfolder移動factsを捕捉します。</summary>
    /// <param name="sourceDirectory">移動元folder。</param>
    /// <param name="destinationDirectory">移動先folder。</param>
    /// <param name="installDestinationOverlayCharts">snapshot済みinstall destination overlay。</param>
    /// <returns>catalog/package factsと通知方針。</returns>
    internal LibraryFolderMoveFacts BuildFolderMoveFacts(
        string sourceDirectory,
        string destinationDirectory,
        InstallDestinationOverlayChartRefSnapshot installDestinationOverlayCharts)
    {
        return libraryFileOperationsService.BuildFolderMoveFacts(
            sourceDirectory,
            destinationDirectory,
            ToLibraryChartRefs(CreateOwnedRealPathChartSnapshotsUnsafe(sourceDirectory)),
            installDestinationOverlayCharts,
            packageLifecycleOwner.PendingPackages,
            packageLifecycleOwner.InstalledPackages,
            unregister: false,
            notifyStorageRowPathChanges: false);
    }

    private List<ChartFile> CreateOwnedRealPathChartSnapshotsUnsafe(string directoryPath)
    {
        EnsureOwnedChartCollectionReady();
        lock (catalogOwnedCollectionOwner.Gate)
        {
            return [.. catalogOwnedCollectionOwner.Collection.CreateLibraryChartRefsUnderRealPath(directoryPath)
            .Select(catalogOwnedCollectionOwner.Collection.ResolveCurrentChart)
            .Where(chart => chart != null)];
        }
    }

    private List<string> CreateOwnedRealPathChartDirectoriesUnsafe(string directoryPath)
    {
        EnsureOwnedChartCollectionReady();
        lock (catalogOwnedCollectionOwner.Gate)
        {
            return catalogOwnedCollectionOwner.Collection.CreateChartDirectoriesUnderRealPath(directoryPath);
        }
    }

    private List<ChartFile> CreateOwnedStorageTargetChartSnapshotsForSubtreeDirectoryUnsafe(string directoryPath)
    {
        EnsureOwnedChartCollectionReady();
        ChartStorageTargetSet targets;
        lock (catalogOwnedCollectionOwner.Gate)
        {
            targets = catalogOwnedCollectionOwner.Collection.CreateStorageTargetsForSubtreeDirectory(directoryPath);
        }
        return [.. targets.Charts];
    }

    private List<ChartFile> CreateDirectLibraryChartSnapshotsInFolders(IEnumerable<string> folderPaths)
    {
        EnsureOwnedChartCollectionReady();
        lock (catalogOwnedCollectionOwner.Gate)
        {
            return catalogOwnedCollectionOwner.Collection.CreateSnapshotForDirectChildDirectories(
                folderPaths ?? [],
                includeWarningSnapshot: true,
                includeResourceReferences: false,
                includeScoreSnapshot: false);
        }
    }

    private ILibraryChartCanonicalLookup CreateOwnedCanonicalChartLookupUnsafe()
    {
        EnsureOwnedChartCollectionReady();
        lock (catalogOwnedCollectionOwner.Gate)
        {
            return catalogOwnedCollectionOwner.Collection.CreateCanonicalChartLookupSnapshot();
        }
    }

    private List<string> GetLibraryDirectories()
    {
        return [.. lr2SynchronizationOwner.CaptureBmsDirectories().Roots];
    }

    private void EnsureOwnedChartCollectionReady()
    {

    }

    private IPrimaryHashLookup CreateInstalledChartKeySnapshotExcludingChartsUnsafe(
        IEnumerable<ChartFile> excluded,
        string reason = null,
        long operationId = 0L)
    {
        return catalogOwnedCollectionOwner.CreateInstalledChartKeySnapshotExcludingCharts(
            excluded,
            catalogOwnedCollectionOwner,
            reason,
            operationId,
            LogInstallPerformance);
    }

    private IInstalledChartLookupIndex CreateInstalledChartLookupSnapshotUnsafe()
    {
        lock (ownedInputSnapshotGate)
        {
            return catalogOwnedCollectionOwner
                .CreateInstalledChartLookupVersionedSnapshot(
                    catalogOwnedCollectionOwner,
                    LogInstallPerformance)
                .Snapshot;
        }
    }

    private PendingFileDeletionResult DeletePendingCharts(
        IEnumerable<ChartFile> charts,
        bool sendToRecycleBin,
        bool deleteContainingPackageFoldersWhenNoBms, ChartDeletionProgressControl progressControl)
    {
        return packageInstallService.DeletePendingCharts(
            charts,
            packageLifecycleOwner.PendingPackages,
            sendToRecycleBin,
            deleteContainingPackageFoldersWhenNoBms,
            fileMutationService,
            targetOnlyFileMutationOptions,
            recursiveDirectoryTreeFileMutationOptions,
            progressControl);
    }

    private List<LibraryFileOperationTargetSnapshot> CaptureFixInstallationTargets(
        IEnumerable<ChartFile> charts)
    {
        using IDisposable snapshotScope = EnterFixInstallationDirectorySnapshotScope();
        return CaptureChartOperationTargetSnapshots(
            charts,
            chart => chart != null && !string.IsNullOrWhiteSpace(chart.InstallDestination),
            captureSourceFileExistence: true);
    }

    /// <summary>固定した確認対象から、導入準備だけに使う未所持の共通値を作ります。</summary>
    private static ChartFile CreateDetachedFixChart(LibraryFileOperationTargetSnapshot target) =>
        target == null ? null : target.ChartSnapshot with { Token = null };

    private LibraryFixInstallationResult FixInstallationDirectoryAfterAdmission(
        IReadOnlyList<ChartFile> requestedCharts,
        IReadOnlyList<LibraryFileOperationTargetSnapshot> preflightTargets,
        IReadOnlyList<string> approvedDuplicateRemovalChartPaths,
        LibraryFileMutationCapability mutationCapability,
        ICollection<Action> postLeaseNotifications,
        LibraryOperationNotices notices)
    {
        ArgumentNullException.ThrowIfNull(mutationCapability);
        ArgumentNullException.ThrowIfNull(postLeaseNotifications);
        ArgumentNullException.ThrowIfNull(notices);
        var approvedDuplicateRemovalSet = new HashSet<string>(approvedDuplicateRemovalChartPaths ?? [], StringComparer.OrdinalIgnoreCase);
        var result = new LibraryFixInstallationResult
        {
            RequestedCount = requestedCharts?.Count ?? 0
        };
        var mappings = new List<DetachedFixTarget>();
        List<ChartFile> detachedCharts;
        IPrimaryHashLookup existingHashes;
        using (EnterFixInstallationDirectorySnapshotScope())
        {
            for (int index = 0; index < (requestedCharts?.Count ?? 0); index++)
            {
                ChartFile requestedChart = requestedCharts[index];
                LibraryFileOperationTargetSnapshot expectedTarget = index < (preflightTargets?.Count ?? 0)
                    ? preflightTargets[index]
                    : null;
                ChartFile current = catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(requestedChart));
                bool identityChanged = expectedTarget == null
                    || !expectedTarget.HasSameLiveIdentity(current)
                    || !expectedTarget.SourceFileExisted
                    || !expectedTarget.SourceFileSafetyFactsAvailable
                    || expectedTarget.SourceFileIsReparsePoint
                    || !string.Equals(
                        expectedTarget.ChartSnapshot?.InstallDestination ?? string.Empty,
                        requestedChart?.InstallDestination ?? string.Empty,
                        StringComparison.OrdinalIgnoreCase);
                Exception sourceFailure = null;
                if (identityChanged || !expectedTarget.TryValidateCurrentSource(out sourceFailure))
                {
                    result.Failures.Add(new LibraryDeleteFailure
                    {
                        Path = expectedTarget?.SourcePath ?? requestedChart?.Path,
                        Exception = sourceFailure ?? new InvalidOperationException("Installation repair target became stale."),
                        IsDirectory = false,
                        Reason = "stale_target"
                    });
                    continue;
                }
                ChartFile detachedChart = CreateDetachedFixChart(expectedTarget);
                if (detachedChart == null)
                {
                    result.Failures.Add(new LibraryDeleteFailure
                    {
                        Path = expectedTarget.SourcePath,
                        Exception = new InvalidOperationException("Installation repair target could not be detached."),
                        IsDirectory = false,
                        Reason = "stale_target"
                    });
                    continue;
                }
                mappings.Add(new DetachedFixTarget
                {
                    Original = expectedTarget,
                    DetachedChart = detachedChart
                });
            }
            for (int index = requestedCharts?.Count ?? 0; index < (preflightTargets?.Count ?? 0); index++)
            {
                LibraryFileOperationTargetSnapshot staleTarget = preflightTargets[index];
                result.Failures.Add(new LibraryDeleteFailure
                {
                    Path = staleTarget?.SourcePath,
                    Exception = new InvalidOperationException("Installation repair target became stale."),
                    IsDirectory = false,
                    Reason = "stale_target"
                });
            }
            detachedCharts = [.. mappings.Select(mapping => mapping.DetachedChart)];
            existingHashes = CreateInstalledChartKeySnapshotExcludingChartsUnsafe(
                detachedCharts,
                "fix_installation_directory",
                0L);
        }

        using LibraryMutationSession session = BeginLibraryMutationSession(
            mutationCapability,
            "fix_installation_directory",
            postLeaseNotifications,
            notices);
        session.ProtectManagedOutput(mappings.SelectMany(mapping => new[] { mapping.Original.SourcePath, mapping.DetachedChart.InstallDestination }).Concat(approvedDuplicateRemovalChartPaths ?? []));
        session.AppendItemFailures(result.Failures
            .Where(failure => failure?.Exception != null)
            .Select(failure => new LibraryMutationSessionItemFailure(
                new LibraryMutationSessionTarget(failure.Path, string.Empty),
                failure.Exception)));

        var operationHashes = new PrimaryHashGuardLookup(existingHashes);
        var successfulRepairTargets = new List<LibraryFileOperationTargetSnapshot>();
        var approvedDuplicateRemovals = new List<LibraryFileOperationTargetSnapshot>();
        IReadOnlyList<LibraryMutationSessionTarget> CaptureUnprocessedTargets(int nextMappingIndex)
        {
            return
            [
                .. approvedDuplicateRemovals.Select(removal =>
                    new LibraryMutationSessionTarget(removal.SourcePath, string.Empty)),
                .. mappings.Skip(nextMappingIndex).Select(remaining =>
                    new LibraryMutationSessionTarget(
                        remaining.Original?.SourcePath,
                        remaining.DetachedChart?.InstallDestination))
            ];
        }
        bool physicalStopped = false;
        var stopwatch = Stopwatch.StartNew();
        for (int mappingIndex = 0; mappingIndex < mappings.Count; mappingIndex++)
        {
            DetachedFixTarget mapping = mappings[mappingIndex];
            LibraryFileOperationTargetSnapshot originalTarget = mapping.Original;
            ChartFile ownerChart = CreateOwnerChartSnapshot(originalTarget);
            var entry = PackageChartEntry.FromChart(mapping.DetachedChart);
            if (ownerChart == null || entry == null)
            {
                Exception invalidTargetFailure = new InvalidOperationException(
                    "Installation repair target could not be materialized for physical processing.");
                result.Failures.Add(new LibraryDeleteFailure
                {
                    Path = originalTarget?.SourcePath,
                    Exception = invalidTargetFailure,
                    IsDirectory = false,
                    Reason = "stale_target"
                });
                session.AppendItemFailures([
                    new LibraryMutationSessionItemFailure(
                        new LibraryMutationSessionTarget(originalTarget?.SourcePath, mapping.DetachedChart?.InstallDestination),
                        invalidTargetFailure)
                ]);
                continue;
            }

            var package = ChartPackage.FromChartEntries([entry]);
            package.path = originalTarget.SourcePath;
            package.delete_parent = false;
            string lookupKey = ChartLookupKey.GetPrimaryHash(mapping.DetachedChart);
            bool duplicateBeforeMove = !string.IsNullOrWhiteSpace(lookupKey)
                && operationHashes.ContainsPrimaryHash(lookupKey);
            PackagePhysicalMoveResult physicalMove = packageInstallService.MovePackageFilesPhysicalWithReceipt(
                package,
                mapping.DetachedChart.InstallDestination,
                lr2SynchronizationOwner.CurrentOptionsSnapshot,
                createChartFolderPathFromCharts,
                DisplayedExceptionMessage.Format,
                fileMutationService,
                notices,
                targetOnlyFileMutationOptions,
                recursiveDirectoryTreeFileMutationOptions,
                LogInstallPerformance,
                sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                showMessageBoxOnInstallFail: false,
                existingHashes: operationHashes,
                independentOwnershipLookup: null,
                validatePhysicalResult: installResult =>
                {
                    if (duplicateBeforeMove || installResult?.AddedCharts?.SingleOrDefault() != null)
                    {
                        return null;
                    }
                    return new InvalidOperationException(
                        "Installation repair did not produce a moved chart projection.");
                },
                enqueueDiagnosticEffect: postLeaseNotifications.Add);
            FileDbMutationReceipt physicalReceipt = physicalMove.PhysicalReceipt;
            session.AppendRecoveryCandidatePaths(physicalReceipt.RecoveryPaths);
            if (physicalReceipt.CleanupFailure != null)
            {
                session.RecordCleanupFailure(physicalReceipt.CleanupFailure);
            }
            if (!physicalReceipt.DurableCommit
                || physicalReceipt.TerminalState == FileDbMutationTerminalState.ManualRecoveryRequired
                || physicalReceipt.TerminalState == FileDbMutationTerminalState.DurableFinalizationFailed)
            {
                Exception physicalFailure = physicalReceipt.FinalizationFailure
                    ?? physicalReceipt.Failure
                    ?? new InvalidOperationException("Installation repair physical phase did not complete.");
                IReadOnlyList<LibraryMutationSessionTarget> remainingTargets =
                    CaptureUnprocessedTargets(mappingIndex + 1);
                string failedDestination = physicalReceipt.DestinationPaths.FirstOrDefault()
                    ?? mapping.DetachedChart.InstallDestination;
                session.RecordStoppedSuffix(
                    originalTarget.SourcePath,
                    failedDestination,
                    physicalFailure,
                    remainingTargets);
                physicalStopped = true;
                break;
            }

            if (duplicateBeforeMove)
            {
                result.DuplicateSkippedCount++;
                if (!string.IsNullOrWhiteSpace(ownerChart?.Path) && approvedDuplicateRemovalSet.Contains(ownerChart.Path))
                {
                    approvedDuplicateRemovals.Add(originalTarget);
                }
                continue;
            }

            ChartFile movedChart = physicalMove.ExecutionResult?.AddedCharts?.SingleOrDefault();
            if (movedChart == null)
            {
                Exception missingProjectionFailure = new InvalidOperationException(
                    "Installation repair physical phase lost its moved chart projection.");
                session.RecordStoppedSuffix(
                    originalTarget.SourcePath,
                    mapping.DetachedChart.InstallDestination,
                    missingProjectionFailure,
                    CaptureUnprocessedTargets(mappingIndex + 1));
                physicalStopped = true;
                break;
            }

            (LibraryCatalogMutationFacts CatalogFacts, LibraryPackageReferenceFacts PackageReferenceFacts) mutationFacts =
                CreateFixMutationFacts(ownerChart, originalTarget.SourcePath, movedChart.Path);
            session.AppendCatalogChange(
                mutationFacts.CatalogFacts,
                mutationFacts.PackageReferenceFacts,
                [new LibraryMutationSessionTarget(originalTarget.SourcePath, movedChart.Path)]);
            operationHashes.AddPrimaryHash(lookupKey);
            successfulRepairTargets.Add(originalTarget);
            result.MovedCount++;
        }

        if (!physicalStopped && approvedDuplicateRemovals.Count > 0)
        {
            LibraryCatalogMutationFacts removalFacts = ExecuteLibraryChartRemovalAfterAdmission(
                new LibraryChartRemovalPreflight(approvedDuplicateRemovals.Select(target => target.ChartSnapshot), [], [], approvedDuplicateRemovals.Count, 0),
                sendToRecycleBin: true,
                approvedWholeFolderDeletePaths: [],
                mutationCapability: mutationCapability,
                out LibraryPackageReferenceFacts removalPackageFacts,
                out List<LibraryDeleteFailure> removalFailures,
                out LibraryChartRemovalOutcome filesystemOutcome,
                out int inputChartCount,
                out int canonicalChartCount,
                out int unresolvedChartCount,
                out int pathOnlyInputCount,
                out int removedChartCount,
                out int folderDeleteCount,
                out int fileDeleteCount,
                out IReadOnlyList<DeletedResourceFolder> deletedFolders);
            result.Failures.AddRange(removalFailures);
            result.ApprovedRemovedCount = filesystemOutcome.ConfirmedChartCount;
            session.AppendCatalogChange(
                removalFacts,
                removalPackageFacts,
                filesystemOutcome.Targets
                    .Where(target => target.State == LibraryChartRemovalState.Confirmed)
                    .Select(target => new LibraryMutationSessionTarget(target.Path, string.Empty)));
            session.AppendResourceDirectoryRemovals(deletedFolders);
            session.AppendItemFailures(filesystemOutcome.Targets
                .Where(target => target.State != LibraryChartRemovalState.Confirmed)
                .Select(target => new LibraryMutationSessionItemFailure(
                    new LibraryMutationSessionTarget(target.Path, string.Empty),
                    target.Failure ?? new InvalidOperationException(
                        "Approved duplicate removal was not confirmed: " + target.State))));
            string removalResultLog = "fix_installation_directory_delete_result input=" + inputChartCount
                + " canonical=" + canonicalChartCount
                + " unresolved=" + unresolvedChartCount
                + " pathOnly=" + pathOnlyInputCount
                + " removed=" + removedChartCount
                + " failures=" + removalFailures.Count
                + " folderDeletes=" + folderDeleteCount
                + " fileDeletes=" + fileDeleteCount;
            postLeaseNotifications.Add(() => LogInstallPerformance(removalResultLog));
        }

        result.SessionReceipt = session.Commit();
        if (result.SessionReceipt.DurableCommit
            && result.SessionReceipt.ApplyFailure == null
            && result.SessionReceipt.FinalizationFailure == null
            && successfulRepairTargets.Count > 0)
        {
            var seenMaintenanceOwners = new HashSet<object>();
            List<ChartFile> maintenanceTargets = [];
            foreach (LibraryFileOperationTargetSnapshot target in successfulRepairTargets)
            {
                ChartFile maintenanceChart = CreateOwnerChartSnapshot(target);
                object owner = maintenanceChart?.Token ?? (object)maintenanceChart;
                if (maintenanceChart != null && seenMaintenanceOwners.Add(owner))
                {
                    maintenanceTargets.Add(maintenanceChart);
                }
            }
            maintenanceTargets = NormalizeResourceMaintenanceTargetCharts(maintenanceTargets);
            if (maintenanceTargets.Count > 0)
            {
                Exception maintenanceFailure = null;
                var readFailures = new MaintenanceReadFailureCollector();
                try
                {
                    MaintenanceWorkflowResult maintenanceResult = ApplyCatalogMaintenanceUnderExistingReservation(
                        maintenanceTargets,
                        MaintenanceEvaluationKind.ResourceScan,
                        "fix_installation_directory",
                        postLeaseNotifications.Add,
                        readFailures);
                    if (maintenanceResult.Canceled)
                    {
                        maintenanceFailure = new OperationCanceledException();
                    }
                }
                catch (Exception exception)
                {
                    maintenanceFailure = exception;
                }
                NotifyMaintenanceReadFailures(readFailures, notices);
                if (maintenanceFailure != null)
                {
                    result.SessionReceipt = result.SessionReceipt.WithFinalizationFailure(maintenanceFailure);
                }
            }
        }
        stopwatch.Stop();
        result.TotalMs = stopwatch.ElapsedMilliseconds;
        result.Failure = result.SessionReceipt?.PrimaryFailure;
        return result;
    }

    private static (LibraryCatalogMutationFacts CatalogFacts, LibraryPackageReferenceFacts PackageReferenceFacts) CreateFixMutationFacts(
        ChartFile ownerChart,
        string oldPath,
        string newPath)
    {
        LibraryChartPathChange pathChange = new()
        {
            Chart = ownerChart,
            OldPath = oldPath,
            NewPath = newPath
        };
        LibraryInstallDestinationChange installDestinationChange = new()
        {
            Chart = ownerChart,
            NewInstallDestination = null
        };
        return (
            new LibraryCatalogMutationFacts(chartPathChanges: [pathChange]),
            new LibraryPackageReferenceFacts([installDestinationChange], []));
    }

    private LibraryPackageReferenceFacts PrepareMergeDirectory(
        string sourceDirectory,
        string destinationDirectory,
        IEnumerable<ChartFile> sourceCharts,
        InstallDestinationOverlayChartRefSnapshot installDestinationOverlayCharts,
        string hashSnapshotReason,
        long operationId,
        out bool success,
        out List<ChartFile> preparedSourceCharts,
        out IPrimaryHashLookup existingHashes)
    {
        return PrepareMergeDirectory(
            sourceDirectory,
            destinationDirectory,
            sourceCharts,
            installDestinationOverlayCharts,
            packageLifecycleOwner.PendingPackages,
            packageLifecycleOwner.InstalledPackages,
            excluded => (excluded ?? []).Any()
                ? CreateInstalledChartKeySnapshotExcludingChartsUnsafe(excluded, hashSnapshotReason, operationId)
                : EmptyPrimaryHashLookup.Instance,
            out success,
            out preparedSourceCharts,
            out existingHashes);
    }

    /// <summary>
    /// 統合元一件の準備を行います。保留・導入済みのパッケージと導入先の重ね合わせは、呼出元が捕捉した値を使います。
    /// 一括整理は、移動元ごとに全件を捕捉し直さないよう、操作内で一度捕捉した値を渡します。
    /// </summary>
    /// <param name="createHashSnapshotExcluding">統合元の譜面を除いた所持ハッシュの判定を作る処理。呼出元が別に判定を持つ場合は空の判定を返します。</param>
    private LibraryPackageReferenceFacts PrepareMergeDirectory(
        string sourceDirectory,
        string destinationDirectory,
        IEnumerable<ChartFile> sourceCharts,
        InstallDestinationOverlayChartRefSnapshot installDestinationOverlayCharts,
        IEnumerable<ChartPackage> pendingPackages,
        IEnumerable<ChartPackage> installedPackages,
        Func<IEnumerable<ChartFile>, IPrimaryHashLookup> createHashSnapshotExcluding,
        out bool success,
        out List<ChartFile> preparedSourceCharts,
        out IPrimaryHashLookup existingHashes)
    {
        LibraryMergeResult sourceResult = libraryFileOperationsService.PrepareMergeDirectory(
            sourceDirectory,
            destinationDirectory,
            ToLibraryChartRefs(sourceCharts),
            installDestinationOverlayCharts,
            pendingPackages,
            installedPackages,
            createHashSnapshotExcluding);
        success = sourceResult.Success;
        lock (catalogOwnedCollectionOwner.Gate)
        {
            preparedSourceCharts = [.. (sourceResult.SourceCharts ?? [])
                .Select(catalogOwnedCollectionOwner.Collection.ResolveCurrentChart)
                .Where(chart => chart != null)];
        }
        existingHashes = sourceResult.ExistingHashes ?? EmptyPrimaryHashLookup.Instance;
        return sourceResult.ReferenceFacts;
    }

    private List<ChartFile> NormalizeResourceMaintenanceTargetCharts(IEnumerable<ChartFile> charts)
    {
        return [.. (charts ?? []).Where(chart => chart != null)];
    }

    /// <summary>
    /// 指定された chart だけを対象にする resource maintenance target を作成します。
    /// </summary>
    private ResourceMaintenanceTargetSet CreateResourceMaintenanceTargetSet(IEnumerable<ChartFile> charts)
    {
        return ResourceMaintenanceTargetSet.ForSubset(NormalizeResourceMaintenanceTargetCharts(charts));
    }

    private string CreateChartFolderPathFromCharts(IEnumerable<ChartFile> chartFiles, string parentDirectory)
    {
        return createChartFolderPathFromCharts(chartFiles, parentDirectory);
    }

    private IEnumerable<string> GetDuplicateInstallRepairPaths(ChartFile chart)
    {
        return getDuplicateInstallRepairPaths(chart);
    }


    private void LogInstallPerformanceWarning(string message)
    {
        logInstallPerformanceWarning(message);
    }

    /// <summary>OKだけの案内を、本文・見出し・アイコンを指定してこの操作の収集先へ加えます。既定値は OK です。表示は所有者が受付の解放後に行います。</summary>
    private static void AddNotice(LibraryOperationNotices notices, string text, string caption, MessageBoxImage icon)
    {
        ArgumentNullException.ThrowIfNull(notices);
        notices.Add(new BMSLibrary.OperationDialogMessage(text, caption, MessageBoxButton.OK, icon, MessageBoxResult.OK));
    }

    /// <summary>
    /// 保守が集めた読込み失敗を、保守の書込み保護を出た後に、成功と例外のどちらの経路でも操作の収集先へ加えます。
    /// 案内の失敗は保守の結果へ混ぜず診断だけに残します。
    /// </summary>
    private static void NotifyMaintenanceReadFailures(MaintenanceReadFailureCollector failures, LibraryOperationNotices notices)
    {
        ArgumentNullException.ThrowIfNull(notices);
        try
        {
            BMSLibrary.OperationDialogMessage notice = MaintenanceReadFailureNotice.Create(failures);
            if (notice != null)
            {
                notices.Add(notice);
            }
        }
        catch (Exception exception)
        {
            try { NLogWrapper.FileLogger?.Warn(exception, "maintenance_read_failure_notice_failed"); }
            catch (Exception) { /* 任意診断の失敗で、保守の結果を変えません。 */ }
        }
    }

    /// <summary>推定導入の保守が集めた読込み失敗を、導入の延期先へ成功と例外のどちらの経路でも渡します。案内の失敗は保守の結果へ混ぜず診断だけに残します。</summary>
    private static void DeferMaintenanceReadFailures(MaintenanceReadFailureCollector failures, EstimatedInstallDeferredFeedback deferredFeedback)
    {
        ArgumentNullException.ThrowIfNull(deferredFeedback);
        try
        {
            deferredFeedback.DeferNotice(MaintenanceReadFailureNotice.Create(failures));
        }
        catch (Exception exception)
        {
            try { NLogWrapper.FileLogger?.Warn(exception, "maintenance_read_failure_notice_failed"); }
            catch (Exception) { /* 任意診断の失敗で、保守の結果を変えません。 */ }
        }
    }

    private static List<LibraryChartRef> ToLibraryChartRefs(IEnumerable<ChartFile> charts)
    {
        return [.. (charts ?? [])
            .Select(chart => LibraryChartRef.FromChartFile(chart))
            .Where(chart => chart != null)];
    }

    /// <summary>全固定対象の所持token・形式・固定配置を先に照合し、現在hashを持つ共通値を返します。</summary>
    /// <param name="targets">確認した不変共通値。hashやFS属性の履歴は照合しません。</param>
    /// <param name="pathComparison">削除はDB完全一致、拡張子変更は従来の物理パス比較。</param>
    private IReadOnlyList<ChartFile> ResolvePreparedLibraryCharts(
        IEnumerable<ChartFile> targets, StringComparison pathComparison)
    {
        var resolved = new List<ChartFile>();
        lock (catalogOwnedCollectionOwner.Gate)
        {
            foreach (ChartFile expected in targets)
            {
                ChartFile current = expected?.Token == null ? null
                    : catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(expected));
                if (current == null || !ReferenceEquals(expected.Token, current.Token)
                    || expected.Kind != current.Kind || !string.Equals(expected.Path, current.Path, pathComparison))
                {
                    throw new ArgumentException(Resources.Error_PreparedChartTargetMismatch + Environment.NewLine + expected?.Path, nameof(targets));
                }
                resolved.Add(string.Equals(expected.Path, current.Path, StringComparison.Ordinal)
                    ? current : current with { Path = expected.Path });
            }
        }
        return resolved.AsReadOnly();
    }

    /// <summary>通常拡張子変更の全batchを最初のFS/DB変更より前に照合し、現在hashだけを実行へ渡します。</summary>
    internal IReadOnlyList<LibraryFileExtensionRenameBatch> ResolvePreparedLibraryFileExtensionRenameBatches(
        IReadOnlyList<LibraryFileExtensionRenameBatch> batches)
    {
        using IDisposable snapshotScope = EnterNormalInvalidExtensionRenameSnapshotScope();
        var resolved = new List<LibraryFileExtensionRenameBatch>(batches.Count);
        foreach (LibraryFileExtensionRenameBatch batch in batches)
        {
            if (batch.InputCount != batch.Targets.Count)
            {
                throw new ArgumentException(Resources.Error_PreparedChartTargetMismatch, nameof(batches));
            }
            resolved.Add(new LibraryFileExtensionRenameBatch(
                ResolvePreparedLibraryCharts(batch.Targets, StringComparison.OrdinalIgnoreCase), batch.NewExtension, batch.InputCount));
        }
        return resolved.AsReadOnly();
    }

    /// <summary>照合済み共通現在値から所持項目の厳密削除を作ります。</summary>
    private static void AddOwnerRemovalRequest(ICollection<OwnedChartRemoveRequest> requests, ChartFile chart)
    {
        var request = OwnedChartRemoveRequest.FromChart(chart);
        if (request != null) { requests.Add(request); }
    }

    /// <summary>固定物理パスの共通値から、DBと索引へ反映する同tokenの現在値を取得します。</summary>
    private ChartFile CreateOwnerChartSnapshot(ChartFile target)
    {
        lock (catalogOwnedCollectionOwner.Gate)
        {
            return catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(target))
                ?? throw new ArgumentException(Resources.Error_PreparedChartTargetMismatch + Environment.NewLine + target?.Path, nameof(target));
        }
    }

    private static void AddOwnerRemovalRequest(
        ICollection<OwnedChartRemoveRequest> removalRequests,
        LibraryFileOperationTargetSnapshot target)
    {
        if (removalRequests == null || target == null)
        {
            return;
        }
        var request = OwnedChartRemoveRequest.FromChart(target.ChartSnapshot);
        if (request != null)
        {
            removalRequests.Add(request);
        }
    }

    /// <summary>確認時点の項目を同じ所持識別で照合し、確定後の共通現在値を捕捉します。</summary>
    private ChartFile CreateOwnerChartSnapshot(LibraryFileOperationTargetSnapshot target)
    {
        if (target?.Token == null)
        {
            return target?.ChartSnapshot;
        }
        lock (catalogOwnedCollectionOwner.Gate)
        {
            ChartFile current = catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(
                LibraryChartRef.FromChartFile(target.ChartSnapshot));
            if (current == null || !ReferenceEquals(current.Token, target.Token))
            {
                throw new InvalidOperationException("The confirmed chart item is no longer owned.");
            }
            return current;
        }
    }

    private List<LibraryFileOperationTargetSnapshot> CaptureChartOperationTargetSnapshots(
        IEnumerable<ChartFile> charts,
        Func<ChartFile, bool> predicate,
        bool captureSourceFileExistence)
    {
        lock (catalogOwnedCollectionOwner.Gate)
        {
            return [.. (charts ?? [])
                .Where(chart => predicate?.Invoke(chart) != false)
                .Select(chart =>
                {
                    ChartFile current = catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(chart));
                    // 導入先は選択・推定で捕捉した操作入力です。識別と基本値だけを所持の現在値へ解決します。
                    return current == null ? null : current with { InstallDestination = chart.InstallDestination };
                })
                .Where(chart => chart != null)
                .Select(chart => LibraryFileOperationTargetSnapshot.FromChart(chart, captureSourceFileExistence))
                .Where(target => target != null)];
        }
    }


    private static List<ChartPackage> ClonePendingPackageSnapshots(IEnumerable<ChartPackage> packages)
    {
        List<ChartPackage> snapshots = [];
        foreach (ChartPackage package in packages ?? [])
        {
            if (package == null)
            {
                continue;
            }
            List<PackageChartEntry> entries = [.. package.ChartEntries
                .Select(entry => entry?.Chart)
                .Select(ChartFileProjection.ToImmutableSnapshot)
                .Select(PackageChartEntry.FromChart)
                .Where(entry => entry?.Chart != null)];
            var snapshot = ChartPackage.FromChartEntries(entries);
            snapshot.path = package.path;
            snapshot.delete_parent = package.delete_parent;
            snapshots.Add(snapshot);
        }
        return snapshots;
    }

    /// <summary>計画の導入先対象ごとに、現在の保留項目または所持譜面を固定します。同じキーは計画順の最初の項目を使います。</summary>
    private Dictionary<InstallDestinationTargetKey, (PackageChartEntry Entry, ChartFile Chart)> CaptureInstallDestinationBindings(
        IReadOnlyList<LibraryChartRemovalInstallDestinationTarget> targets,
        IEnumerable<ChartPackage> pendingPackages,
        InstallDestinationOverlayChartRefSnapshot installDestinationOverlay,
        IReadOnlyList<ChartFile> liveLibraryTargets)
    {
        var bindings = new Dictionary<InstallDestinationTargetKey, (PackageChartEntry Entry, ChartFile Chart)>();
        if ((targets?.Count ?? 0) == 0)
        {
            return bindings;
        }
        var pendingEntries = new Dictionary<InstallDestinationTargetKey, PackageChartEntry>();
        foreach (PackageChartEntry entry in (pendingPackages ?? [])
            .Where(package => package != null)
            .SelectMany(package => package.ChartEntries ?? [])
            .Where(entry => entry?.Chart != null))
        {
            pendingEntries.TryAdd(InstallDestinationTargetKey.Create(entry.Chart), entry);
        }
        var liveCharts = new Dictionary<InstallDestinationTargetKey, ChartFile>();
        foreach (ChartFile chart in (liveLibraryTargets ?? []).Where(chart => chart != null))
        {
            liveCharts.TryAdd(InstallDestinationTargetKey.Create(chart), chart);
        }
        // 計画の対象はフォルダ単位に連続するため、直前のフォルダの投影だけを保持します。
        string overlayFolder = null;
        Dictionary<InstallDestinationTargetKey, ChartFile> overlayCharts = null;
        foreach (LibraryChartRemovalInstallDestinationTarget target in targets.Where(target => target != null))
        {
            var key = InstallDestinationTargetKey.Create(target);
            if (target.IsPendingPackageEntry)
            {
                if (pendingEntries.TryGetValue(key, out PackageChartEntry entry))
                {
                    bindings.TryAdd(key, (entry, entry.Chart));
                }
                continue;
            }
            if (overlayCharts == null || !string.Equals(overlayFolder, target.FolderPath, StringComparison.Ordinal))
            {
                overlayFolder = target.FolderPath;
                overlayCharts = [];
                foreach (ChartFile chart in (installDestinationOverlay ?? InstallDestinationOverlayChartRefSnapshot.Empty)
                    .GetChartRefsUnderInstallDestination(target.FolderPath)
                    .Select(chart => chart?.ToChartFileIdentity())
                    .Where(chart => chart != null))
                {
                    overlayCharts.TryAdd(InstallDestinationTargetKey.Create(chart), chart);
                }
            }
            if (overlayCharts.TryGetValue(key, out ChartFile overlayChart))
            {
                bindings.TryAdd(key, (null, liveCharts.GetValueOrDefault(key) ?? overlayChart));
            }
        }
        return bindings;
    }

    /// <summary>全batchの結び付き照合後、現在hashを持つ固定共通値だけで通常拡張子変更を処理します。</summary>
    internal LibraryFileExtensionRenameResult RenameLibraryFileExtensionsAfterAdmission(
        LibraryFileExtensionRenameBatch batch, bool unregister)
    {
        IReadOnlyList<ChartFile> validTargets = batch.Targets;
        string newExt = batch.NewExtension;

        LegacyInvalidExtensionRenamePlan plan = libraryFileOperationsService.BuildInvalidExtensionRenamePlan(validTargets, newExt);
        LegacyInvalidExtensionRenameExecutionResult execution = libraryFileOperationsService.ExecuteInvalidExtensionRenamePlan(
            plan,
            fileMutationService,
            targetOnlyFileMutationOptions,
            logFileInfo,
            logFileWarning);
        var removalRequests = new List<OwnedChartRemoveRequest>();
        var pathChanges = new List<LibraryChartPathChange>();
        var failures = new List<LibraryDeleteFailure>();
        var confirmedTargets = new List<LibraryMutationSessionTarget>();
        int executionIndex = 0;
        foreach (ChartFile target in validTargets)
        {
            LegacyInvalidExtensionRenameExecutionItem executionItem = executionIndex < execution.Items.Count
                ? execution.Items[executionIndex++]
                : null;
            if (executionItem?.Outcome == null)
            {
                continue;
            }
            RenameInvalidExtensionOutcome outcome = executionItem.Outcome;
            switch (outcome.Action)
            {
                case RenameInvalidExtensionAction.Renamed:
                    confirmedTargets.Add(new LibraryMutationSessionTarget(
                        target.Path,
                        outcome.FinalPath));
                    if (unregister)
                    {
                        AddOwnerRemovalRequest(removalRequests, CreateOwnerChartSnapshot(target));
                    }
                    else
                    {
                        ChartFile ownerChart = CreateOwnerChartSnapshot(target);
                        if (ownerChart != null)
                        {
                            pathChanges.Add(new LibraryChartPathChange
                            {
                                Chart = ownerChart,
                                OldPath = ownerChart.Path,
                                NewPath = outcome.FinalPath
                            });
                        }
                    }
                    break;
                case RenameInvalidExtensionAction.DeletedAsDuplicate:
                    confirmedTargets.Add(new LibraryMutationSessionTarget(target.Path, string.Empty));
                    AddOwnerRemovalRequest(removalRequests, CreateOwnerChartSnapshot(target));
                    break;
                default:
                    if (outcome.FailureException != null)
                    {
                        failures.Add(new LibraryDeleteFailure
                        {
                            Path = target.Path,
                            Exception = outcome.FailureException,
                            IsDirectory = false
                        });
                    }
                    break;
            }
        }
        LibraryCatalogMutationFacts catalogFacts = new(removalRequests, pathChanges, []);
        LibraryFileExtensionRenameReport report = new(
            failures,
            execution.RenamedCount,
            execution.DuplicateDeletedCount,
            execution.SkippedCount,
            execution.TotalMs);
        return new LibraryFileExtensionRenameResult(catalogFacts, report, confirmedTargets);
    }

    /// <summary>
    /// Executes the pending legacy extension-rename plan after exclusive
    /// admission.  The selected chart references are authoritative for this
    /// operation; only target filesystem facts are rechecked by the executor.
    /// </summary>
    internal PendingExtensionRenameReport RenamePendingBmsFormatChartFileExtensionsAfterAdmission(
        IEnumerable<ChartFile> targetCharts,
        string newExt)
    {
        List<ChartFile> charts = [.. (targetCharts ?? []).Where(chart => chart?.Kind == ChartFileKind.Bms)];
        var result = new PendingExtensionRenameReport
        {
            Total = charts.Count
        };
        List<LibraryFileOperationTargetSnapshot> validTargets =
            [.. charts.Select(chart => LibraryFileOperationTargetSnapshot.FromChart(chart, captureSourceFileExistence: true))
                .Where(target => target != null)];

        LegacyInvalidExtensionRenameExecutionResult execution = libraryFileOperationsService.ExecuteInvalidExtensionRenamePlan(
            libraryFileOperationsService.BuildInvalidExtensionRenamePlan(validTargets, newExt, rejectUnsafeSource: true),
            fileMutationService,
            targetOnlyFileMutationOptions,
            logFileInfo,
            logFileWarning);
        result.Renamed += execution.RenamedCount;
        result.DuplicateDeleted += execution.DuplicateDeletedCount;
        result.Skipped += execution.SkippedCount;
        result.Failed += execution.FailedCount;
        result.TotalMs = execution.TotalMs;
        foreach (LegacyInvalidExtensionRenameExecutionItem item in execution.Items)
        {
            if (item?.Outcome == null)
            {
                continue;
            }
            if (item.Outcome.Action is RenameInvalidExtensionAction.Renamed or RenameInvalidExtensionAction.DeletedAsDuplicate)
            {
                result.ChartPathsToRemove.Add(item.PlanItem.SourcePath);
            }
            else if (item.Outcome.FailureException != null)
            {
                result.Failures.Add(new PendingExtensionRenameFailureReport
                {
                    FilePath = item.PlanItem.SourcePath,
                    Outcome = item.Outcome
                });
            }
        }
        return result;
    }

    /// <summary>
    /// Executes the zero-note rename for the selected pending chart references
    /// after operation admission.  Filesystem target facts are checked at the
    /// point of mutation; package membership is owned by the admitted route.
    /// </summary>
    internal PendingZeroNoteRenameResult RenamePendingZeroNoteBmsFormatChartsAfterAdmission(
        IEnumerable<ChartFile> targetCharts,
        Func<ChartFile, string, RenameInvalidExtensionOutcome> processRename,
        CancellationToken token = default,
        Action onEachProcessed = null,
        Action<string> logInfo = null)
    {
        List<ChartFile> charts = [.. (targetCharts ?? []).Where(chart => chart?.Kind == ChartFileKind.Bms)];
        PendingZeroNoteRenameResult execution = packageInstallService.RenamePendingZeroNoteBmsFormatChartsToInvalidExtensions(
            charts,
            processRename,
            token,
            onEachProcessed,
            logInfo);
        execution.Total = charts.Count;
        return execution;
    }

    /// <summary>確認前の固定対象を再確定せず、既存の本受付・変更セッションで削除して解放後に結果を返します。</summary>
    /// <param name="prepared">最初の確認前に作成した不変要求。</param>
    /// <param name="sendToRecycleBin">ごみ箱へ送るか。</param>
    /// <param name="approvedWholeFolderDeletePaths">UIで判断済みの候補。全体削除を承認しない場合も空列を明示します。</param>
    /// <param name="notices">この操作の案内を集める入れ物。拒否・失敗の案内を加え、呼出元が受付の解放後に表示します。</param>
    /// <param name="capability">実親受付の生存権限。direct自己受付の場合だけnullです。</param>
    /// <param name="publication">今回のroot再評価による純保留通知。変更前に捕捉し、実親L/P解放後に必ず呼び出します。scopeやDB更新を保持しません。</param>
    /// <param name="progressControl">対象間の取消と進捗の窓口。nullなら進捗を出さず最後まで処理します。</param>
    internal LibraryChartRemovalOutcome RemoveLibraryCharts(
        LibraryChartRemovalPreflight prepared, bool sendToRecycleBin, IEnumerable<string> approvedWholeFolderDeletePaths,
        LibraryOperationNotices notices, LibraryFileMutationCapability capability, out Action publication,
        ChartDeletionProgressControl progressControl = null)
    {
        List<Action> rootPendingPublications = [];
        publication = () => InvokePostLeaseNotificationsBestEffort(rootPendingPublications);
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(approvedWholeFolderDeletePaths);
        ArgumentNullException.ThrowIfNull(notices);
        if (TryBlockCatalogMutation(nameof(BMSLibrary.RemoveLibraryCharts), notices, capability: capability)) { return null; }
        List<string> approvedPaths = [.. approvedWholeFolderDeletePaths.Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        LibraryChartRemovalPreflight initial = prepared;
        prepared = initial.ExcludeProtectedWholeFolderApprovals(approvedPaths);
        approvedPaths = initial.GetExecutableWholeFolderPaths(approvedPaths).ToList();
        List<Action> postLeaseNotifications = [];
        LibraryChartRemovalOutcome outcome = null;
        RunWithLibraryChartRemovalWriteLocks(mutationCapability =>
        {
            if (!TryEnterManagedOutputMutation(prepared.Targets.Select(target => target.Path).Concat(approvedPaths),
                notices, out LibraryFileMutationLease playlistLease, mutationCapability)) { return; }
            using (playlistLease)
            using (LibraryFileMutationCapability playlistCapability = playlistLease?.CreateMutationCapability())
            using (LibraryFileMutationCapability combinedCapability = mutationCapability.WithPlaylistCapability(playlistCapability))
            {
                outcome = RemoveLibraryChartsCore(prepared, sendToRecycleBin, approvedPaths, combinedCapability, postLeaseNotifications, rootPendingPublications, notices, progressControl);
            }
        }, notices, capability);
        InvokePostLeaseNotificationsBestEffort(postLeaseNotifications);
        return outcome;
    }

    /// <summary>保留譜面の物理削除と一括確定を実行します。受理済み権限は借用し、外側が後片付け終端まで保持します。</summary>
    /// <param name="progressControl">対象間の取消と進捗の窓口。取消後は成功した対象だけを保留一覧へ反映します。</param>
    internal void RemovePendingCharts(
        IEnumerable<ChartFile> charts,
        bool sendToRecycleBin,
        bool deleteContainingPackageFoldersWhenNoBms, LibraryOperationNotices notices, LibraryFileMutationCapability capability = null,
        ChartDeletionProgressControl progressControl = null)
    {
        if (charts == null)
        {
            throw new ArgumentNullException(nameof(charts));
        }
        ArgumentNullException.ThrowIfNull(notices);
        List<ChartFile> requestedCharts = [.. charts.Where(chart => chart != null)];
        List<Action> postLeaseNotifications = [];
        RunWithPendingInvalidExtensionRenameWriteLocks(mutationCapability =>
        {
            if (!TryEnterManagedOutputMutation(requestedCharts.Select(chart => deleteContainingPackageFoldersWhenNoBms ? System.IO.Path.GetDirectoryName(chart.Path) : chart.Path),
                notices, out LibraryFileMutationLease playlistLease, mutationCapability)) { return; }
            using LibraryFileMutationLease playlistOperation = playlistLease;
            PendingFileDeletionResult result = DeletePendingCharts(
                requestedCharts,
                sendToRecycleBin,
                deleteContainingPackageFoldersWhenNoBms,
                progressControl);
            progressControl?.EnterApplying();
            foreach (PendingFileDeletionFailure failure in result.Failures)
            {
                if (failure?.Exception == null)
                {
                    continue;
                }
                string format = failure.IsDirectory ? Resources.Error_FolderOrTrashDeleteFailed : Resources.Error_BmsFileDeleteFailed;
                notices.Add(OperationNoticeGrouping.CreatePathNotice(format, Resources.MessageBoxTitle_Error, MessageBoxImage.Hand,
                    [failure.Path, DisplayedExceptionMessage.Format(failure.Exception)], causeArgument: 1));
            }
            RemovePendingChartsFromPendingPackagesAndInstallRows(
                result.ChartPathsToRemove,
                mutationCapability,
                postLeaseNotifications);
        }, capability);
        InvokePostLeaseNotificationsBestEffort(postLeaseNotifications);
    }

    /// <summary>
    /// Repairs selected chart locations through one operation-scoped mutation session and
    /// retains movement, approved deletion, and terminal facts for the caller after the
    /// mutation lease is released.
    /// </summary>
    internal LibraryFixInstallationResult FixInstallationDirectoryCharts(
        IEnumerable<ChartFile> charts,
        IEnumerable<string> approvedDuplicateRemovalChartPaths, LibraryOperationNotices notices, LibraryFileMutationCapability capability = null)
    {
        if (charts == null)
        {
            throw new ArgumentNullException(nameof(charts));
        }
        ArgumentNullException.ThrowIfNull(notices);
        if (TryBlockCatalogMutation(nameof(BMSLibrary.FixInstallationDirectoryCharts), notices, capability: capability))
        {
            return null;
        }

        List<ChartFile> chartList = [.. charts.Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.InstallDestination))];
        List<LibraryFileOperationTargetSnapshot> preflightTargets = CaptureFixInstallationTargets(chartList);
        // 重複した導入先がある修復は、利用者の判断（承認の一覧。削除しない場合は空の一覧）を要求が持っている必要があります。
        // 判断が欠けた要求は、物理処理の前に失敗させ、確認を新たに表示しません。
        if (approvedDuplicateRemovalChartPaths == null
            && preflightTargets.Any(target => GetDuplicateInstallRepairPaths(target.ChartSnapshot)
                .Any(path => !string.IsNullOrWhiteSpace(path))))
        {
            throw new InvalidOperationException(
                "Installation repair of duplicated destinations requires an explicit approval decision.");
        }
        List<string> approvedDuplicateRemovalPaths = approvedDuplicateRemovalChartPaths == null
            ? []
            : [.. approvedDuplicateRemovalChartPaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)];

        LibraryFixInstallationResult result = null;
        List<Action> postLeaseNotifications = [];
        try
        {
            using (LibraryFileMutationLease mutationLease = synchronization.EnterFixInstallationDirectoryWriteScope(notices, capability))
            {
                if (mutationLease == null)
                {
                    return null;
                }
                using LibraryFileMutationCapability mutationCapability = mutationLease.CreateMutationCapability();
                mutationCapability.Validate(lr2SynchronizationOwner.OperationAdmission);
                result = FixInstallationDirectoryAfterAdmission(
                    chartList,
                    preflightTargets,
                    approvedDuplicateRemovalPaths,
                    mutationCapability,
                    postLeaseNotifications,
                    notices);
            }
        }
        finally
        {
            InvokePostLeaseNotificationsBestEffort(postLeaseNotifications);
        }
        return result;
    }

    /// <summary>確定後の実走査root配下を保留参照とinstall記録から解除します。元の実体や管理入力は削除しません。</summary>
    internal void ReevaluatePendingPackagesForSearchRoots(LibraryFileMutationCapability capability, ICollection<Action> postLeaseNotifications)
    {
        capability.Validate(lr2SynchronizationOwner.OperationAdmission);
        BmsLibraryOptionsSnapshot options = lr2SynchronizationOwner.CurrentOptionsSnapshot;
        IReadOnlyList<string> roots = new Lr2SearchRootSnapshotOwner(null, () => options).CaptureForUpdate(options).Roots;
        using (synchronization.EnterPendingPackageMutationScope())
        {
            List<ChartPackage> removed = [.. packageLifecycleOwner.PendingPackages.Where(package => roots.Any(root =>
                LongPathFileSystem.IsSameOrDescendantDirectoryPath(package.path, root)))];
            if (removed.Count == 0) { return; }
            PendingPackageMutationDelta delta = packageInstallService.BuildPendingPackageMutationDelta(
                packageLifecycleOwner.PendingPackages, packagesToRemove: removed);
            // AsyncLocalのscopeは同じ同期区間で閉じ、親受付の終端へはcontextに依存しない純通知だけを渡します。
            using (packageLifecycleOwner.BeginCollectionMutationScope(deferPublication: postLeaseNotifications.Add))
            {
                packageLifecycleOwner.ApplyPendingPackageMutationDelta(delta);
            }
        }
    }

    /// <summary>
    /// active な file mutation lease 内で pending package と install row の削除を適用し、
    /// collection 公開を caller の lease 解放後 effect list へ積みます。
    /// </summary>
    /// <param name="chartPaths">Chart source paths removed by the filesystem command.</param>
    /// <param name="mutationCapability">Capability issued by the active mutation lease.</param>
    /// <param name="postLeaseNotifications">Command-owned effects flushed after lease release.</param>
    internal void RemovePendingChartsFromPendingPackagesAndInstallRows(
        IEnumerable<string> chartPaths,
        LibraryFileMutationCapability mutationCapability,
        ICollection<Action> postLeaseNotifications)
    {
        if (mutationCapability == null)
        {
            throw new ArgumentNullException(nameof(mutationCapability));
        }
        if (postLeaseNotifications == null)
        {
            throw new ArgumentNullException(nameof(postLeaseNotifications));
        }
        List<string> paths = [.. (chartPaths ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase)];
        if (paths.Count == 0)
        {
            return;
        }
        PendingPackageMutationDelta delta = packageInstallService.BuildPendingPackageMutationDelta(
            packageLifecycleOwner.PendingPackages,
            chartPathsToRemove: paths);

        // The install-row mutation is durable work owned by the active file
        // lease. Collection notifications are held in the package owner's
        // existing deferral scope and flushed after release, including when
        // the durable mutation fails.
        IDisposable collectionPublicationScope = packageLifecycleOwner.BeginCollectionMutationScope();
        postLeaseNotifications.Add(collectionPublicationScope.Dispose);
        packageLifecycleOwner.ApplyPendingPackageMutationDelta(delta);
    }

    internal static void AddNormalRenameFailureNotice(LibraryOperationNotices notices, LibraryDeleteFailure failure, string newExt)
    {
        if (failure?.Exception == null)
        {
            return;
        }
        notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Error_BmsFileMoveFailed,
            Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [failure.Path, newExt, DisplayedExceptionMessage.Format(failure.Exception)], causeArgument: 2));
    }

    internal static void AddPendingRenameFailureNotice(LibraryOperationNotices notices, PendingExtensionRenameFailureReport failure)
    {
        if (failure?.Outcome?.FailureException == null || string.IsNullOrWhiteSpace(failure.FilePath))
        {
            return;
        }
        string cause = DisplayedExceptionMessage.Format(failure.Outcome.FailureException);
        notices.Add(failure.Outcome.FailedDuringDelete
            ? OperationNoticeGrouping.CreatePathNotice(Resources.Error_BmsFileDeleteFailed,
                Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [failure.FilePath, cause], causeArgument: 1)
            : OperationNoticeGrouping.CreatePathNotice(Resources.Error_BmsFileMoveFailed,
                Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [failure.FilePath, failure.Outcome.FinalPath, cause], causeArgument: 2));
    }

    internal void LogInfo(string info)
    {
        NLogWrapper.FileLogger?.Info(info);
    }

    internal void LogInstallPerformance(string message)
    {
        logInstallPerformance(message);
    }

    internal static void AddDriveRootBmsSkippedNotice(LibraryOperationNotices notices)
        => AddNotice(notices, Resources.Warn_DriveRootBmsSkipped,
            Resources.MessageBoxTitle_Confirm, MessageBoxImage.Exclamation);

    internal static void AddRenameFailedNotice(LibraryOperationNotices notices, FolderAutoRenamePlan plan)
        => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Error_RenameFailed,
            Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [plan.SourceDirectory, plan.FailureException.Message], causeArgument: 1));

    /// <summary>排他解放後の任意通知を順に公開し、各通知と診断先の失敗後も残る独立した通知を続けます。</summary>
    private void InvokePostLeaseNotificationsBestEffort(IEnumerable<Action> notifications)
    {
        foreach (Action notification in notifications ?? [])
        {
            if (notification == null)
            {
                continue;
            }
            try
            {
                notification();
            }
            catch (Exception exception)
            {
                try
                {
                    NLogWrapper.FileLogger?.Warn(
                        exception,
                        "library_file_operation_post_lease_notification_failed");
                }
                catch (Exception)
                {
                    // 一つの通知の二次診断失敗で、後続通知を放棄しません。
                }
            }
        }
    }
}
