using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// パッケージの所属、準備状態、推定進捗と変更通知の寿命を所有します。
/// 推定の受付と実行順は、共通受付を保持する機能Ownerが担当します。
/// </summary>
internal sealed partial class PackageLifecycleOwner
{
    /// <summary>
    /// Validates canonical source-path uniqueness without changing package state.
    /// </summary>
    /// <param name="pendingPackages">The complete pending collection candidate.</param>
    /// <param name="installRowsToUpsert">
    /// Optional detached install-row projections.  A projection must correspond
    /// to a candidate package path, but is not counted as another pending
    /// package when it is the same object as a candidate.
    /// </param>
    internal static void ValidatePendingPackagePathUniqueness(
        IEnumerable<ChartPackage> pendingPackages,
        IEnumerable<ChartPackage> installRowsToUpsert = null)
    {
        var canonicalPaths = new HashSet<string>(StringComparer.Ordinal);
        var seenPackages = new HashSet<ChartPackage>(ReferenceEqualityComparer.Instance);
        foreach (ChartPackage package in pendingPackages ?? [])
        {
            if (package == null)
            {
                continue;
            }
            if (!seenPackages.Add(package))
            {
                throw new InvalidOperationException(
                    "Pending package ingress was rejected because the same package instance appears more than once.");
            }

            if (!LongPathFileSystem.TryNormalizePhysicalScopePath(package.path, out string canonicalPath))
            {
                throw new InvalidOperationException(
                    "Pending package ingress was rejected because its source path could not be normalized.");
            }
            if (!canonicalPaths.Add(canonicalPath))
            {
                throw new InvalidOperationException(
                    "Pending package ingress was rejected because the source path is already owned.");
            }
        }

        var seenInstallRowPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (ChartPackage installRow in installRowsToUpsert ?? [])
        {
            if (installRow == null)
            {
                continue;
            }
            if (!LongPathFileSystem.TryNormalizePhysicalScopePath(installRow.path, out string canonicalPath))
            {
                throw new InvalidOperationException(
                    "Pending install-row projection was rejected because its source path could not be normalized.");
            }

            // Auto-install currently passes the pending object itself as the
            // install-row projection.  It was already validated above; do not
            // count that legitimate second view as another package.
            if (seenPackages.Contains(installRow))
            {
                continue;
            }
            if (!canonicalPaths.Contains(canonicalPath))
            {
                throw new InvalidOperationException(
                    "Pending install-row projection was rejected because it does not correspond to a candidate package.");
            }
            if (!seenInstallRowPaths.Add(canonicalPath))
            {
                throw new InvalidOperationException(
                    "Pending install-row projection was rejected because the source path is repeated.");
            }
        }
    }


    private readonly object installableMaintenanceLock = new();

    private readonly object estimationProgressLock = new();

    private readonly object packageCollectionStateLock = new();

    private readonly BmsLibraryDbGateway dbGateway;

    private readonly IUiScheduler uiScheduler;

    private readonly PackageStateMutationApplier stateMutationApplier;

    private readonly StartupInstallReadinessState startupReadiness = new();

    private readonly Func<IEnumerable<ChartPackage>, ObservableCollection<ChartPackage>> packageCollectionFactory;

    private readonly Action<string> raisePropertyChanged;

    private readonly Action<Exception> collectionPublicationFailed;

    private ObservableCollection<ChartPackage> pendingPackages;

    private ReadOnlyObservableCollection<ChartPackage> pendingPackagesView;

    private ObservableCollection<ChartPackage> installedPackages;


    private readonly AsyncLocal<CollectionMutationDeferral> collectionMutationDeferral = new();

    private InstallEstimationProgressSnapshot installEstimationProgress = new();


    private int installEstimationProgressVersion;
    private static readonly TimeSpan EstimationProgressInterval = TimeSpan.FromMilliseconds(150);
    private readonly TimeProvider estimationProgressClock;
    private long lastEstimationProgressNotification;
    private ITimer estimationProgressTimer;
    private long estimationProgressTimerVersion;
    private bool estimationProgressStopped;


    private int installableMaintenanceRequestedVersion;

    private int installableMaintenanceCompletedVersion;

    private bool installableMaintenanceRunning;

    private long installableMaintenanceCriticalElapsedMs;

    internal PackageLifecycleOwner(
        BmsLibraryDbGateway dbGateway,
        IUiScheduler uiScheduler,
        Action<string> raisePropertyChanged,
        Func<IEnumerable<ChartPackage>, ObservableCollection<ChartPackage>> packageCollectionFactory,
        Action raiseInstalledPackagesChanged,
        Action<Exception> collectionPublicationFailed,
        TimeProvider estimationProgressClock = null)
    {
        this.dbGateway = dbGateway ?? throw new ArgumentNullException(nameof(dbGateway));
        this.uiScheduler = uiScheduler ?? throw new ArgumentNullException(nameof(uiScheduler));
        this.raisePropertyChanged = raisePropertyChanged ?? throw new ArgumentNullException(nameof(raisePropertyChanged));
        this.collectionPublicationFailed = collectionPublicationFailed
            ?? throw new ArgumentNullException(nameof(collectionPublicationFailed));
        this.estimationProgressClock = estimationProgressClock ?? TimeProvider.System;
        this.packageCollectionFactory = packageCollectionFactory ?? throw new ArgumentNullException(nameof(packageCollectionFactory));
        pendingPackages = this.packageCollectionFactory([]);
        installedPackages = this.packageCollectionFactory([]);
        if (pendingPackages == null || installedPackages == null)
        {
            throw new InvalidOperationException("Package collection factory returned null.");
        }
        pendingPackagesView = new ReadOnlyObservableCollection<ChartPackage>(pendingPackages);
        installedPackages.CollectionChanged += OnInstalledPackageCollectionChanged;
        stateMutationApplier = new PackageStateMutationApplier(
            this.dbGateway,
            () => pendingPackages,
            SetPendingPackages,
            () => installedPackages,
            SetInstalledPackages,
            raiseInstalledPackagesChanged ?? throw new ArgumentNullException(nameof(raiseInstalledPackagesChanged)),
            packageCollectionFactory,
            this.uiScheduler,
            TryDeferCollectionMutation,
            RunPackageCollectionStateMutation);
    }

    internal ObservableCollection<ChartPackage> PendingPackages => pendingPackages;

    internal ReadOnlyObservableCollection<ChartPackage> PendingPackagesView => pendingPackagesView;



    internal ObservableCollection<ChartPackage> InstalledPackages => installedPackages;

    /// <summary>
    /// パッケージ集合状態の反映後の通知を延期します。非同期公開では通知・診断先の失敗を局所処理し、独立した後続通知を続けます。
    /// 同期公開と入れ子scopeの既存の通知・例外伝播は維持します。
    /// </summary>
    /// <param name="queuePublication">最外scopeの通知をUIキューへ投稿する場合は true。false はscope完了時の同期公開です。</param>
    /// <param name="deferPublication">最外scopeを同期区間で閉じた後の純通知を受け取ります。指定時はqueuePublicationより優先し、通知はscope・guard・ExecutionContextの寿命を保持しません。入れ子では従来どおり親scopeへ集約します。</param>
    /// <returns>作成元の実行contextで入れ子順に完了して延期した通知を引き渡すscope。</returns>
    internal IDisposable BeginCollectionMutationScope(bool queuePublication = false, Action<Action> deferPublication = null)
    {
        CollectionMutationDeferral previous = collectionMutationDeferral.Value;
        if (previous?.IsCompleted == true)
        {
            previous = null;
        }
        CollectionMutationDeferral current = new();
        collectionMutationDeferral.Value = current;
        return new CollectionMutationScopeLease(this, current, previous, queuePublication, deferPublication);
    }

    internal StartupInstallReadinessState StartupReadiness => startupReadiness;


    internal int InstallEstimationProgressVersion => installEstimationProgressVersion;


    /// <summary>受付時の表示識別を要求版と一緒に捕捉します。</summary>
    internal Func<string, long, OperationProgressRequest> ProgressRequestFactory { get; set; }

    /// <summary>受付時の実行通知先を捕捉します。</summary>
    internal Action<OperationProgressRequest, bool> RequestProgressReporter { get; set; }

    private OperationProgressRequest installableMaintenanceProgressRequest;
    private Action<OperationProgressRequest, bool> installableMaintenanceProgressReporter;

    /// <summary>直近の保守要求に捕捉した発生元です。</summary>
    internal OperationProgressRequest InstallableMaintenanceProgressRequest { get { lock (installableMaintenanceLock) { return installableMaintenanceProgressRequest; } } }

    internal bool IsInstallableMaintenanceRunning => installableMaintenanceRunning;

    internal int InstallableMaintenanceRequestedVersion => installableMaintenanceRequestedVersion;

    internal int InstallableMaintenanceCompletedVersion => installableMaintenanceCompletedVersion;

    internal (int Version, bool ShouldStartWorker) QueueInstallableMaintenanceRequest(long criticalElapsedMs)
    {
        lock (installableMaintenanceLock)
        {
            installableMaintenanceRequestedVersion++;
            installableMaintenanceProgressRequest = ProgressRequestFactory?.Invoke("installable_maintenance", installableMaintenanceRequestedVersion);
            installableMaintenanceProgressReporter = RequestProgressReporter;
            bool shouldStartWorker = !installableMaintenanceRunning;
            installableMaintenanceCriticalElapsedMs = criticalElapsedMs;
            QueuePropertyChanged("InstallableMaintenanceDeferredRequestedVersion");
            if (shouldStartWorker)
            {
                SetInstallableMaintenanceRunning(true);
            }
            return (installableMaintenanceRequestedVersion, shouldStartWorker);
        }
    }

    internal (int Version, long CriticalElapsedMs, OperationProgressRequest ProgressRequest, Action<OperationProgressRequest, bool> ProgressReporter) GetInstallableMaintenanceRequest()
    {
        lock (installableMaintenanceLock)
        {
            return (installableMaintenanceRequestedVersion, installableMaintenanceCriticalElapsedMs, installableMaintenanceProgressRequest, installableMaintenanceProgressReporter);
        }
    }

    internal int CompleteInstallableMaintenanceForShutdown()
    {
        lock (installableMaintenanceLock)
        {
            int requestVersion = installableMaintenanceRequestedVersion;
            SetInstallableMaintenanceRunning(false);
            SetInstallableMaintenanceCompletedVersion(requestVersion);
            return requestVersion;
        }
    }

    internal void MarkInstallableMaintenanceSkipped(int requestVersion)
    {
        lock (installableMaintenanceLock)
        {
            SetInstallableMaintenanceCompletedVersion(requestVersion);
            SetInstallableMaintenanceRunning(false);
        }
    }

    internal bool CompleteInstallableMaintenanceRequest(int requestVersion)
    {
        lock (installableMaintenanceLock)
        {
            SetInstallableMaintenanceCompletedVersion(requestVersion);
            if (requestVersion == installableMaintenanceRequestedVersion)
            {
                SetInstallableMaintenanceRunning(false);
                return true;
            }
        }
        return false;
    }

    internal void ApplyPendingPackageMutationDelta(PendingPackageMutationDelta delta)
    {
        stateMutationApplier.ApplyPendingPackageMutationDelta(delta);
    }

    internal void ApplyPendingPackageMutationDelta(
        PendingPackageMutationDelta delta,
        IEnumerable<ChartPackage> packagesToAdd,
        IEnumerable<ChartPackage> installRowsToUpsert)
    {
        stateMutationApplier.ApplyPendingPackageMutationDelta(delta, packagesToAdd, installRowsToUpsert);
    }

    internal (
        PendingEstimatedInstallCollectionApplyResult Pending,
        PendingEstimatedInstallCollectionApplyResult Installed,
        long PendingApplyMs,
        long InstalledApplyMs)
        ApplyEstimatedInstallCollections(
            PendingPackageMutationDelta pendingDelta,
            int pendingRemovedCount,
            IReadOnlyCollection<ChartPackage> deferredInstalledPackages)
    {
        var pendingStopwatch = System.Diagnostics.Stopwatch.StartNew();
        int pendingCountBeforeApply = pendingPackages.Count;
        if (pendingDelta?.HasChanges == true)
        {
            ApplyPendingPackageMutationDelta(pendingDelta);
        }
        var pendingResult = new PendingEstimatedInstallCollectionApplyResult
        {
            Before = pendingCountBeforeApply,
            Changed = pendingRemovedCount,
            After = pendingPackages.Count
        };
        pendingStopwatch.Stop();

        var installedStopwatch = System.Diagnostics.Stopwatch.StartNew();
        int installedCountBeforeApply = installedPackages.Count;
        int installedAddedCount = deferredInstalledPackages?.Count ?? 0;
        if (installedAddedCount > 0)
        {
            List<ChartPackage> mergedInstalled = [.. installedPackages.Where(package => package != null)];
            var installedSet = new HashSet<ChartPackage>(mergedInstalled);
            foreach (ChartPackage installedPackage in deferredInstalledPackages)
            {
                if (installedPackage != null && installedSet.Add(installedPackage))
                {
                    mergedInstalled.Add(installedPackage);
                }
            }
            ReplaceInstalledPackages(mergedInstalled);
        }
        installedStopwatch.Stop();

        return (
            pendingResult,
            new PendingEstimatedInstallCollectionApplyResult
            {
                Before = installedCountBeforeApply,
                Changed = installedAddedCount,
                After = installedPackages.Count
            },
            pendingStopwatch.ElapsedMilliseconds,
            installedStopwatch.ElapsedMilliseconds);
    }

    /// <summary>package参照factsをstate applierへ渡して適用します。</summary>
    /// <param name="facts">catalog commit後に適用するpackage参照facts。</param>
    /// <param name="committedRemovalFacts">durableにcommitされたcatalog削除facts。</param>
    /// <param name="protectedPathFacts">削除から保護する移動先path facts。</param>
    /// <returns>package更新結果。</returns>
    internal BmsLibraryStateApplyResult ApplyPackageReferenceFacts(
        LibraryPackageReferenceFacts facts,
        IEnumerable<CatalogChartMutationFact> committedRemovalFacts = null,
        IEnumerable<CatalogRelocationPathFact> protectedPathFacts = null)
    {
        return stateMutationApplier.ApplyPackageReferenceFacts(facts, committedRemovalFacts, protectedPathFacts);
    }

    internal void AddInstalledPackages(IEnumerable<ChartPackage> packages)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        List<ChartPackage> packageList = [.. packages.Where(package => package != null)];
        bool changed;
        lock (packageCollectionStateLock)
        {
            changed = ReplaceInstalledPackagesCore(CreatePackageCollection(installedPackages.Concat(packageList)));
        }
        if (changed)
        {
            RaiseInstalledPackagesChangedProperty();
        }
    }

    internal void RemoveInstalledPackages(IEnumerable<ChartPackage> packages)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        List<ChartPackage> packageList = [.. packages.Where(package => package != null)];
        bool changed;
        lock (packageCollectionStateLock)
        {
            changed = ReplaceInstalledPackagesCore(CreatePackageCollection(installedPackages.Where(package => !packageList.Contains(package))));
        }
        if (changed)
        {
            RaiseInstalledPackagesChangedProperty();
        }
    }

    internal void ClearInstalledPackages()
    {
        bool changed;
        lock (packageCollectionStateLock)
        {
            changed = ReplaceInstalledPackagesCore(CreatePackageCollection([]));
        }
        if (changed)
        {
            RaiseInstalledPackagesChangedProperty();
        }
    }

    internal void ReplacePendingPackages(IEnumerable<ChartPackage> packages)
    {
        SetPendingPackages(CreatePackageCollection(packages));
    }

    internal void ReplaceInstalledPackages(IEnumerable<ChartPackage> packages)
    {
        SetInstalledPackages(CreatePackageCollection(packages));
    }

    internal void SetPendingPackages(ObservableCollection<ChartPackage> value)
    {
        if (value == null)
        {
            throw new ArgumentNullException(nameof(value));
        }
        bool changed;
        lock (packageCollectionStateLock)
        {
            changed = ReplacePendingPackagesCore(value);
        }
        if (changed)
        {
            RaisePendingPackagesChanged();
        }
    }

    internal void SetInstalledPackages(ObservableCollection<ChartPackage> value)
    {
        if (value == null)
        {
            throw new ArgumentNullException(nameof(value));
        }
        bool changed;
        lock (packageCollectionStateLock)
        {
            changed = ReplaceInstalledPackagesCore(value);
        }
        if (changed)
        {
            RaiseInstalledPackagesChangedProperty();
        }
    }

    /// <summary>全保留をdetachedで取得・評価し、一transaction確定後に完成collectionへ一度だけ置き換えます。通知を実行せず、確定前失敗ではDBと既存一覧を保持します。</summary>
    /// <param name="initializationService">全復元を取得・評価する既存サービスです。</param>
    /// <param name="dbGateway">この確定に使う既存DB窓口です。</param>
    /// <param name="registeredBmsRoots">保留から除く登録済みルートです。</param>
    /// <param name="isInstalledChart">既所持警告の判定です。</param>
    /// <param name="publication">確定後に呼出元がUIへ渡す純通知です。scope・guard・transactionを保持しません。</param>
    /// <param name="excludeUnnecessaryInstallFiles">今回の復元で不要ファイルの除外を適用します。</param>
    internal InstallTableLoadResult ReloadInstallTableWithoutPublishing(
        BmsLibraryInitializationService initializationService,
        BmsLibraryDbGateway dbGateway,
        IEnumerable<string> registeredBmsRoots,
        Func<ChartFile, bool> isInstalledChart, out Action publication, bool excludeUnnecessaryInstallFiles = false)
    {
        ArgumentNullException.ThrowIfNull(initializationService);
        ArgumentNullException.ThrowIfNull(dbGateway);
        InstallTableLoadResult result;
        ObservableCollection<ChartPackage> pending;
        ObservableCollection<ChartPackage> installed;
        ReadOnlyObservableCollection<ChartPackage> pendingView;
        try
        {
            result = initializationService.LoadInstallTable(dbGateway, registeredBmsRoots, isInstalledChart, excludeUnnecessaryInstallFiles);
            ValidatePendingPackagePathUniqueness(result.PendingPackages, result.InstallRowsToUpsert);
            pending = CreatePackageCollection(result.PendingPackages);
            installed = CreatePackageCollection([]);
            pendingView = new ReadOnlyObservableCollection<ChartPackage>(pending);
            dbGateway.ApplyInstallTableMutation(result.InstallPathsToDelete, result.InstallRowsToUpsert);
        }
        catch (Exception failure) when (failure is not OperationCanceledException and not OutOfMemoryException)
        {
            throw new PendingPackageRestoreException(failure);
        }
        // DB確定後の同期・通知失敗は専用復元失敗へ包まず、既存の公開失敗として伝えます。
        bool pendingChanged;
        bool installedChanged;
        lock (packageCollectionStateLock)
        {
            pendingChanged = !ReferenceEquals(pendingPackages, pending);
            pendingPackages = pending;
            pendingPackagesView = pendingView;
            installedChanged = ReplaceInstalledPackagesCore(installed);
        }
        Action<string> notify = raisePropertyChanged;
        publication = () =>
        {
            if (pendingChanged) { notify("ChartPackagesPending"); }
            if (installedChanged) { notify("ChartPackagesInstalled"); }
        };
        return result;
    }

    /// <summary>明示選択された一覧初期化としてinstall全登録だけを一括削除し、成功時だけ保留を空にします。導入済み一覧と入力ファイルは変更しません。</summary>
    /// <returns>呼出元が確定後にUIへ渡す純通知です。schedulerやmodel保護へ戻りません。</returns>
    internal Action ResetPendingPackagesWithoutPublishing(BmsLibraryDbGateway dbGateway)
    {
        ArgumentNullException.ThrowIfNull(dbGateway);
        ObservableCollection<ChartPackage> pending;
        ReadOnlyObservableCollection<ChartPackage> pendingView;
        try
        {
            pending = CreatePackageCollection([]);
            pendingView = new ReadOnlyObservableCollection<ChartPackage>(pending);
            dbGateway.ResetInstallTable();
        }
        catch (Exception failure) when (failure is not OperationCanceledException and not OutOfMemoryException)
        {
            throw new PendingPackageRestoreException(failure);
        }
        lock (packageCollectionStateLock)
        {
            pendingPackages = pending;
            pendingPackagesView = pendingView;
        }
        Action<string> notify = raisePropertyChanged;
        return () => notify("ChartPackagesPending");
    }

    private void InvokeOnUi(Action mutation)
    {
        if (mutation == null)
        {
            throw new ArgumentNullException(nameof(mutation));
        }
        if (TryDeferCollectionMutation(mutation))
        {
            return;
        }
        uiScheduler.Invoke(mutation);
    }

    private bool ReplacePendingPackagesCore(ObservableCollection<ChartPackage> value)
    {
        if (ReferenceEquals(pendingPackages, value))
        {
            return false;
        }
        pendingPackages = value;
        pendingPackagesView = new ReadOnlyObservableCollection<ChartPackage>(pendingPackages);
        return true;
    }

    private bool ReplaceInstalledPackagesCore(ObservableCollection<ChartPackage> value)
    {
        if (ReferenceEquals(installedPackages, value))
        {
            return false;
        }
        installedPackages.CollectionChanged -= OnInstalledPackageCollectionChanged;
        ReconcileInstalledPackageMembership(value);
        installedPackages = value;
        installedPackages.CollectionChanged += OnInstalledPackageCollectionChanged;
        return true;
    }

    private void RaisePendingPackagesChanged()
    {
        InvokeOnUi(() => raisePropertyChanged("ChartPackagesPending"));
    }

    private void RaiseInstalledPackagesChangedProperty()
    {
        InvokeOnUi(() => raisePropertyChanged("ChartPackagesInstalled"));
    }

    private void RunPackageCollectionStateMutation(Action mutation)
    {
        if (mutation == null)
        {
            throw new ArgumentNullException(nameof(mutation));
        }
        lock (packageCollectionStateLock)
        {
            mutation();
        }
    }

    private bool TryDeferCollectionMutation(Action mutation)
    {
        CollectionMutationDeferral current = collectionMutationDeferral.Value;
        if (current == null)
        {
            return false;
        }
        return current.TryEnqueue(mutation);
    }

    private void CompleteCollectionMutationScope(
        CollectionMutationDeferral current,
        CollectionMutationDeferral previous,
        bool queuePublication,
        Action<Action> deferPublication)
    {
        if (!ReferenceEquals(collectionMutationDeferral.Value, current))
        {
            throw new InvalidOperationException("Package collection mutation scopes must complete in LIFO order.");
        }
        List<Action> mutations = current.Complete();
        collectionMutationDeferral.Value = previous;
        if (previous != null)
        {
            foreach (Action mutation in mutations)
            {
                if (!previous.TryEnqueue(mutation))
                {
                    InvokeOnUi(mutation);
                }
            }
            return;
        }
        if (deferPublication != null)
        {
            deferPublication(() =>
            {
                foreach (Action mutation in mutations) { InvokeOnUi(mutation); }
            });
            return;
        }
        if (!queuePublication)
        {
            foreach (Action mutation in mutations)
            {
                InvokeOnUi(mutation);
            }
            return;
        }

        try
        {
            IUiScheduledOperation operation = uiScheduler.Schedule(
                () =>
                {
                    foreach (Action mutation in mutations)
                    {
                        try
                        {
                            mutation();
                        }
                        catch (Exception exception)
                        {
                            ReportCollectionPublicationFailureBestEffort(exception);
                        }
                    }
                });
            if (!operation.IsAccepted)
            {
                ReportCollectionPublicationFailureBestEffort(new InvalidOperationException(
                    "Package collection publication was rejected: " + operation.RejectionReason));
                return;
            }
            _ = operation.Completion.ContinueWith(
                task =>
                {
                    if (task.IsFaulted)
                    {
                        ReportCollectionPublicationFailureBestEffort(task.Exception?.GetBaseException()
                            ?? new InvalidOperationException("Package collection publication failed."));
                    }
                    else if (task.IsCanceled || operation.IsAborted)
                    {
                        ReportCollectionPublicationFailureBestEffort(new OperationCanceledException(
                            "Package collection publication was canceled after scheduling."));
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch (Exception exception)
        {
            ReportCollectionPublicationFailureBestEffort(exception);
        }
    }

    /// <summary>任意公開の元原因を既存の診断先へ渡し、診断先の二次失敗を後続通知や公開Taskへ伝播させません。</summary>
    private void ReportCollectionPublicationFailureBestEffort(Exception exception)
    {
        try
        {
            collectionPublicationFailed(exception);
        }
        catch (Exception)
        {
            // 診断だけの失敗で、確定済み状態や独立した後続通知を変更しません。
        }
    }

    private void QueuePropertyChanged(string propertyName)
    {
        try
        {
            IUiScheduledOperation operation = uiScheduler.Schedule(
                () =>
                {
                    try
                    {
                        raisePropertyChanged(propertyName);
                    }
                    catch (Exception exception)
                    {
                        ReportCollectionPublicationFailureBestEffort(exception);
                    }
                });
            if (!operation.IsAccepted)
            {
                ReportCollectionPublicationFailureBestEffort(new InvalidOperationException(
                    "Package lifecycle property publication was rejected: "
                    + operation.RejectionReason));
                return;
            }
            _ = operation.Completion.ContinueWith(
                task =>
                {
                    if (task.IsFaulted)
                    {
                        ReportCollectionPublicationFailureBestEffort(task.Exception?.GetBaseException()
                            ?? new InvalidOperationException("Package lifecycle property publication failed."));
                    }
                    else if (task.IsCanceled || operation.IsAborted)
                    {
                        ReportCollectionPublicationFailureBestEffort(new OperationCanceledException(
                            "Package lifecycle property publication was canceled after scheduling."));
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch (Exception exception)
        {
            ReportCollectionPublicationFailureBestEffort(exception);
        }
    }

    private sealed class CollectionMutationDeferral
    {
        private readonly object syncRoot = new();

        private List<Action> mutations = [];

        private bool completed;

        internal bool IsCompleted
        {
            get
            {
                lock (syncRoot)
                {
                    return completed;
                }
            }
        }

        internal bool TryEnqueue(Action mutation)
        {
            if (mutation == null)
            {
                throw new ArgumentNullException(nameof(mutation));
            }
            lock (syncRoot)
            {
                if (completed)
                {
                    return false;
                }
                mutations.Add(mutation);
                return true;
            }
        }

        internal List<Action> Complete()
        {
            lock (syncRoot)
            {
                completed = true;
                List<Action> completedMutations = mutations;
                mutations = [];
                return completedMutations;
            }
        }
    }

    private sealed class CollectionMutationScopeLease : IDisposable
    {
        private readonly PackageLifecycleOwner owner;
        private readonly CollectionMutationDeferral current;
        private readonly CollectionMutationDeferral previous;

        private readonly bool queuePublication;
        private readonly Action<Action> deferPublication;
        private int disposed;

        internal CollectionMutationScopeLease(
            PackageLifecycleOwner owner,
            CollectionMutationDeferral current,
            CollectionMutationDeferral previous,
            bool queuePublication,
            Action<Action> deferPublication)
        {
            this.owner = owner;
            this.current = current;
            this.previous = previous;
            this.queuePublication = queuePublication;
            this.deferPublication = deferPublication;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.CompleteCollectionMutationScope(current, previous, queuePublication, deferPublication);
            }
        }
    }

    private ObservableCollection<ChartPackage> CreatePackageCollection(IEnumerable<ChartPackage> packages)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        ObservableCollection<ChartPackage> collection = packageCollectionFactory(packages);
        if (collection == null)
        {
            throw new InvalidOperationException("Package collection factory returned null.");
        }
        return collection;
    }







    internal InstallEstimationProgressSnapshot GetInstallEstimationProgressSnapshot()
    {
        lock (estimationProgressLock)
        {
            return installEstimationProgress?.Clone() ?? new InstallEstimationProgressSnapshot();
        }
    }

    /// <summary>独立した推定で処理した件数を保持し、対象パスは画面で末尾名と全文に使います。</summary>
    internal void SetInstallEstimationProgress(
        InstallEstimationProgressSource source,
        int totalWorkCount,
        int completedWorkCount,
        string currentPath)
    {
        UpdateInstallEstimationProgress(new InstallEstimationProgressSnapshot
        {
            IsActive = totalWorkCount > 0,
            Source = source,
            TotalWorkCount = Math.Max(totalWorkCount, 0),
            CompletedWorkCount = Math.Max(0, Math.Min(completedWorkCount, Math.Max(totalWorkCount, 0))),
            CurrentDisplayName = currentPath ?? string.Empty
        });
    }

    internal void ClearInstallEstimationProgress()
    {
        UpdateInstallEstimationProgress(new InstallEstimationProgressSnapshot());
    }

    /// <summary>モデル停止時は保留した進捗通知を破棄し、実行中の処理からも表示を再開しません。</summary>
    internal void StopInstallEstimationProgress()
    {
        lock (estimationProgressLock)
        {
            if (estimationProgressStopped) { return; }
            estimationProgressStopped = true;
            bool wasActive = installEstimationProgress.IsActive;
            installEstimationProgress = new InstallEstimationProgressSnapshot();
            CancelEstimationProgressTimer();
            if (wasActive) { PublishInstallEstimationProgress(); }
        }
    }

    /// <summary>手動の推定先導入を、既存の推定行の通知窓口で工程ごとに公開します。</summary>
    internal void SetManualEstimatedInstallStage(PackageInstallProgressUpdate stage)
    {
        UpdateInstallEstimationProgress(new InstallEstimationProgressSnapshot
        {
            IsActive = true,
            Source = InstallEstimationProgressSource.ManualReestimate,
            Stage = stage
        });
    }









    private void UpdateInstallEstimationProgress(InstallEstimationProgressSnapshot snapshot)
    {
        lock (estimationProgressLock)
        {
            if (estimationProgressStopped) { return; }
            InstallEstimationProgressSnapshot previous = installEstimationProgress;
            installEstimationProgress = snapshot;
            bool sameActiveStage = previous.IsActive && snapshot.IsActive && previous.Source == snapshot.Source
                && previous.Stage?.Kind == snapshot.Stage?.Kind && previous.Stage?.Total == snapshot.Stage?.Total
                && previous.TotalWorkCount == snapshot.TotalWorkCount;
            bool reachedStageTotal = snapshot.Stage is { Total: > 0 } stage
                ? stage.Index == stage.Total
                : snapshot.TotalWorkCount > 0 && snapshot.CompletedWorkCount == snapshot.TotalWorkCount;
            if (sameActiveStage && !reachedStageTotal)
            {
                TimeSpan delay = EstimationProgressInterval - estimationProgressClock.GetElapsedTime(lastEstimationProgressNotification);
                if (delay > TimeSpan.Zero)
                {
                    if (estimationProgressTimer == null)
                    {
                        long version = ++estimationProgressTimerVersion;
                        estimationProgressTimer = estimationProgressClock.CreateTimer(
                            _ => PublishDeferredInstallEstimationProgress(version), null, delay, Timeout.InfiniteTimeSpan);
                    }
                    return;
                }
            }
            CancelEstimationProgressTimer();
            PublishInstallEstimationProgress();
        }
    }

    private void PublishDeferredInstallEstimationProgress(long version)
    {
        lock (estimationProgressLock)
        {
            if (estimationProgressTimer == null || version != estimationProgressTimerVersion) { return; }
            CancelEstimationProgressTimer();
            PublishInstallEstimationProgress();
        }
    }

    private void CancelEstimationProgressTimer()
    {
        estimationProgressTimer?.Dispose();
        estimationProgressTimer = null;
    }

    private void PublishInstallEstimationProgress()
    {
        lastEstimationProgressNotification = estimationProgressClock.GetTimestamp();
        installEstimationProgressVersion++;
        QueuePropertyChanged("InstallEstimationProgressVersion");
    }

    private void SetInstallableMaintenanceRunning(bool value)
    {
        if (installableMaintenanceRunning == value)
        {
            return;
        }
        installableMaintenanceRunning = value;
        QueuePropertyChanged("InstallableMaintenanceDeferredRunning");
    }

    private void SetInstallableMaintenanceCompletedVersion(int value)
    {
        if (installableMaintenanceCompletedVersion == value)
        {
            return;
        }
        installableMaintenanceCompletedVersion = value;
        QueuePropertyChanged("InstallableMaintenanceDeferredCompletedVersion");
    }
}
