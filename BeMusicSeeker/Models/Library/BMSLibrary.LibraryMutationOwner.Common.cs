using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using Ribbit.Logging;

namespace BeMusicSeeker.Models;

internal sealed partial class LibraryMutationOwner
{

    /// <summary>digest mutation 中の所持lookup・ResourceHealth入力保護を開始します。</summary>
    internal IDisposable BeginOwnedDigestMutationWindow()
    {
        lock (ownedInputSnapshotGate)
        {
            catalogOwnedCollectionOwner.BeginDigestMutationWindow();
        }
        try
        {
            return new OwnedDigestMutationWindowScope(this, resourceHealthOwner.BeginInputMutation());
        }
        catch
        {
            lock (ownedInputSnapshotGate)
            {
                catalogOwnedCollectionOwner.EndDigestMutationWindow();
            }
            throw;
        }
    }

    private void EndOwnedDigestMutationWindow(ResourceHealthIndexOwner.ResourceHealthInputMutation resourceHealthMutation)
    {
        try
        {
            resourceHealthMutation.Dispose();
            resourceHealthOwner.RebaseAfterInputMutation(
                resourceHealthMutation,
                GetCurrentResourceHealthIndexVersion());
        }
        finally
        {
            lock (ownedInputSnapshotGate)
            {
                catalogOwnedCollectionOwner.EndDigestMutationWindow();
            }
        }
    }

    private sealed class OwnedDigestMutationWindowScope(
        LibraryMutationOwner owner,
        ResourceHealthIndexOwner.ResourceHealthInputMutation resourceHealthMutation) : IDisposable
    {
        private LibraryMutationOwner owner = owner;

        private ResourceHealthIndexOwner.ResourceHealthInputMutation resourceHealthMutation = resourceHealthMutation;

        public void Dispose()
        {
            LibraryMutationOwner currentOwner = Interlocked.Exchange(ref owner, null);
            ResourceHealthIndexOwner.ResourceHealthInputMutation currentResourceHealthMutation = Interlocked.Exchange(ref resourceHealthMutation, null);
            if (currentOwner != null && currentResourceHealthMutation != null)
            {
                currentOwner.EndOwnedDigestMutationWindow(currentResourceHealthMutation);
            }
        }
    }

    /// <summary>所持譜面の派生 collection を失効させます。</summary>
    internal void InvalidateOwnedChartCollection()
    {
        catalogOwnedCollectionOwner.Invalidate();
    }

    /// <summary>
    /// scan/property producer が確定した storage rows の置換を、所持状態と派生索引へ反映します。
    /// DB writer、resource input、collection version、公開通知の順序をこの owner が管理します。
    /// </summary>
    internal void ApplyCatalogStorageRows(
        IEnumerable<ChartFile> bmsFiles,
        IEnumerable<ChartFile> bmsonSongs,
        bool replaceBmsRows,
        bool replaceBmsonRows,
        bool notifyBmsRows,
        bool notifyBmsonRows,
        Action<Action> postLeaseNotificationObserver = null)
    {
        List<ChartFile> normalizedBmsRows = replaceBmsRows
            ? NormalizeBmsStorageRows(bmsFiles)
            : [];
        List<ChartFile> normalizedBmsonRows = replaceBmsonRows
            ? NormalizeBmsonStorageRows(bmsonSongs)
            : [];
        CatalogStorageRowsReplacementRequest request = catalogMutationOwner.CreateStorageRowsReplacementRequest(
            normalizedBmsRows,
            normalizedBmsonRows,
            replaceBmsRows,
            replaceBmsonRows);
        bool bmsRowsChanged = request.BmsRowsChanged;
        bool bmsonRowsChanged = request.BmsonRowsChanged;
        if (!bmsRowsChanged && !bmsonRowsChanged)
        {
            return;
        }

        CatalogStorageRowsReplacementReceipt replacementReceipt;
        Action publishReplacementEffects;
        using (resourceHealthOwner.BeginInputMutation())
        {
            catalogOwnedCollectionOwner.InvalidateHashIndexSnapshot();
            catalogOwnedCollectionOwner.InvalidatePlaylistLibraryResolveIndexSnapshot();
            replacementReceipt = catalogMutationOwner.ApplyStorageRowsReplacement(request);
            bmsRowsChanged = replacementReceipt.BmsRowsChanged;
            bmsonRowsChanged = replacementReceipt.BmsonRowsChanged;
            if (bmsRowsChanged)
            {
                markDuplicateWarningFullClearPending();
            }
            catalogOwnedCollectionOwner.InvalidateHashIndexSnapshot();
            catalogOwnedCollectionOwner.InvalidatePlaylistLibraryResolveIndexSnapshot();
            InvalidateInstalledDirectoryIndex();
            InvalidateParentFolderListCache();
            if (bmsonRowsChanged)
            {

            }
            InvalidateDuplicateChartGroupsCache();
            resourceHealthOwner.Invalidate(bmsRowsChanged && bmsonRowsChanged
                ? "catalog_storage_rows_changed"
                : (bmsRowsChanged ? "bmsfiles_changed" : "bmsons_changed"));
            installDestinationStateOwner.PruneToCurrentOwnedCharts();

            bool notifiesBmsFiles = notifyBmsRows && bmsRowsChanged;
            bool notifiesBmsonSongs = notifyBmsonRows && bmsonRowsChanged;
            publishReplacementEffects = () =>
            {
                raiseCatalogRevisionChanged();
                if (notifiesBmsFiles || notifiesBmsonSongs)
                {
                    PublishExternalReplacementNormalLibraryRefreshNotification(
                        notifiesBmsFiles,
                        notifiesBmsonSongs);
                }
                NotifyParentFolderListCacheChanged();
            };
        }
        if (postLeaseNotificationObserver != null)
        {
            postLeaseNotificationObserver(publishReplacementEffects);
        }
        else
        {
            TryInvokePostLeaseNotification(
                publishReplacementEffects,
                "catalog_storage_rows_publication_failed");
        }
    }

    private sealed class OwnedChartCollectionMutationResult
    {
        public OwnedChartCollectionMutationResult()
            : this(new ResourceHealthIndexMutation())
        {
        }

        public OwnedChartCollectionMutationResult(ResourceHealthIndexMutation resourceHealthMutation)
        {
            ResourceHealthMutation = resourceHealthMutation ?? throw new ArgumentNullException(nameof(resourceHealthMutation));
        }

        public OwnedChartCollectionStorageMutation StorageMutation { get; } = new();

        public List<LibraryChartDigestChange> DigestChanges { get; } = [];

        public List<OwnedChartToken> DeletedTokens { get; } = [];
        public List<InstalledChartCurrentChange> InstalledChartChanges { get; } = [];
        public Action PackagePathsPublication { get; set; }

        public CatalogDigestMutationRequest DigestMutationRequest { get; set; }

        public bool DigestMutationApplied { get; set; }

        public InstalledChartLookupMutation InstalledLookupMutation { get; set; } = new();

        public bool OwnedHashIndexMutationApplied { get; set; }

        public bool PlaylistResolveIndexInvalidated { get; set; }

        public InstallDestinationRuntimeStateMutation InstallDestinationRuntimeStateMutation { get; } = new();

        public IReadOnlyList<ChartFile> InstallDestinationChangedCharts => InstallDestinationRuntimeStateMutation.AppliedCharts;

        public bool InstallEstimationMetadataProfileCacheInvalidated { get; set; }

        public int AddedCount { get; set; }

        public int RemovedCount { get; set; }

        public int MovedCount { get; set; }

        public int DigestChangedCount => DigestChanges.Count;

        public int InstallDestinationChangedCount { get; set; }

        public int InstalledPackagePathChangedCount { get; set; }

        public bool ParentFolderInvalidated { get; set; }

        public bool DuplicateCacheInvalidated { get; set; }

        public bool OwnedCollectionChanged { get; set; }

        public bool OwnedCollectionChangeNotified { get; set; }


        public int CatalogRevision { get; set; }

        public int NormalLibraryRefreshNotificationVersion { get; set; }

        /// <summary>同じ成功操作の通常通知へ含めるdirectory移動・統合・削除の順序付き事実です。</summary>
        public IReadOnlyList<LibraryInstallDestinationChange> FolderChanges { get; set; } = [];

        public ResourceHealthIndexMutation ResourceHealthMutation { get; }

        public ResourceHealthIndexDispatchResult ResourceHealthDispatchResult { get; set; }

        public bool ResourceHealthIndexInvalidated
        {
            get => ResourceHealthMutation.Invalidate;
            set => ResourceHealthMutation.Invalidate = value;
        }

        internal List<ChartFile> PresentationChangedCharts { get; } = [];
        internal IReadOnlyList<string> ChangedDetailMd5s { get; set; } = [];
        internal IReadOnlyList<string> ChangedDetailSha256s { get; set; } = [];

        public bool WarningPresentationChanged { get; set; }

        public bool MaintenancePresentationChanged { get; set; }

        public bool BmsFilesStorageRowsChanged { get; set; }

        public bool BmsonSongsStorageRowsChanged { get; set; }

        public bool StorageRowsChanged => BmsFilesStorageRowsChanged || BmsonSongsStorageRowsChanged;

        public bool ShouldDispatchInstalledLookup => InstalledLookupMutation?.HasChanges == true;

        public bool HasLoggableChanges => AddedCount > 0
            || RemovedCount > 0
            || MovedCount > 0
            || DigestChangedCount > 0
            || InstallDestinationChangedCount > 0
            || InstalledPackagePathChangedCount > 0
            || ParentFolderInvalidated
            || DuplicateCacheInvalidated
            || OwnedCollectionChanged
            || ResourceHealthMutation.HasChanges
            || InstallEstimationMetadataProfileCacheInvalidated
            || WarningPresentationChanged
            || MaintenancePresentationChanged
            || StorageRowsChanged
            || InstalledLookupMutation?.HasChanges == true;
    }

    private sealed class OwnedChartCollectionStorageMutation
    {
        public List<ChartFile> AddedBmsFiles { get; } = [];

        public List<ChartFile> AddedBmsonSongs { get; } = [];

        public List<ChartFile> AddedCharts { get; } = [];

        public List<OwnedChartRemoveRequest> RemoveRequests { get; } = [];

        public List<LibraryChartPathChange> PathChanges { get; } = [];

        public int AddedCount => AddedCharts.Count;

        public int RemovedCount => RemoveRequests.Count;

        public int MovedCount => PathChanges.Count;

        public bool HasChanges => AddedCount > 0 || RemovedCount > 0 || MovedCount > 0;

        public void AddAddedTargets(ChartStorageTargetSet addedTargets)
        {
            if (addedTargets == null)
            {
                return;
            }

            AddedBmsFiles.AddRange(addedTargets.BmsCharts);
            AddedBmsonSongs.AddRange(addedTargets.BmsonCharts);
            AddedCharts.AddRange(addedTargets.Charts.Where(chart => chart != null));
        }
    }

    private static bool HasOwnedHashSetChanges(OwnedChartCollectionMutationResult result)
    {
        return result != null
            && (result.StorageRowsChanged
                || result.DigestChangedCount > 0
                || result.AddedCount > 0
                || result.RemovedCount > 0
                || result.DuplicateCacheInvalidated);
    }

    /// <summary>
    /// 完全な file scan replacement receipt を正本・resource・派生索引へ反映します。
    /// </summary>
    /// <param name="replacementEvent">scan が確定した置換結果。</param>
    /// <returns>lease 解放後に実行する公開処理。</returns>
    internal Action ApplyFileScanCatalogReplacement(FileScanCatalogReplacementEvent replacementEvent)
    {
        if (replacementEvent == null)
        {
            return null;
        }

        CatalogFileScanStorageReplacementReceipt receipt = replacementEvent.Receipt;
        if (replacementEvent.Request.HasDbDiff)
        {
            markDuplicateWarningFullClearPending();
        }
        if (replacementEvent.ProtectedSearchRoots.Count > 0)
        {
            // directory keyだけを一度選別します。親entryの解除で残存する子rootを失わないようexact除去します。
            KeyValuePair<string, ChartScanResult>[] removals = resourceIndexOwner.CaptureSnapshot().DirectoryLookupCache.Keys
                .Where(path => !replacementEvent.ProtectedSearchRoots.Any(root =>
                    LongPathFileSystem.IsSameOrDescendantDirectoryPath(path, root)))
                .Select(path => new KeyValuePair<string, ChartScanResult>(path, null)).ToArray();
            resourceIndexOwner.ApplyFolderChanges([], [], removals);
        }
        else
        {
            resourceIndexOwner.Replace(
                replacementEvent.NextResourceIndex
                    ?? LibraryResourceIndex.CreateFromScanResult(new ChartScanResult()));
        }
        if (receipt.OwnedCollectionApplied)
        {
            LogOwnedChartCollectionSkippedRows("replace", receipt.FilterSummary);
        }

        OwnedChartCollectionMutationResult mutationResult = CreateFileScanMutationProjection(
            replacementEvent.Request,
            replacementEvent.ResourceHealthIndexCurrentAtBase);
        mutationResult.CatalogRevision = receipt.CatalogRevision;
        if (receipt.OwnedCollectionApplied)
        {
            // 走査で退役が確定したtokenだけを剪定し、通知は通常変更と同じ解放後へ渡します。
            Action publishCollections = null;
            BmsLibraryStateApplyResult packageResult;
            using (packageLifecycleOwner.BeginCollectionMutationScope(deferPublication: publication => publishCollections = publication))
            {
                packageResult = packageLifecycleOwner.ApplyPackageReferenceFacts(LibraryPackageReferenceFacts.Empty, receipt.RemovedCharts);
            }
            mutationResult.PackagePathsPublication = () =>
            {
                publishCollections?.Invoke();
                packageResult.PublishPackagePaths?.Invoke();
            };
        }
        string dispatchReason = string.IsNullOrWhiteSpace(replacementEvent.Reason)
            ? "file_scan"
            : "file_scan_" + replacementEvent.Reason;
        Action duplicateChartGroupsPostLeaseNotification = ApplyOwnedChartCollectionMutation(
            mutationResult,
            dispatchReason);
        return () => PublishOwnedChartCollectionMutation(
            mutationResult,
            duplicateChartGroupsPostLeaseNotification);
    }

    /// <summary>
    /// scan residual facts を common mutation effects へ反映し、lease 解放後の
    /// duplicate・refresh 通知だけを返します。
    /// </summary>
    /// <param name="residualEvent">走査で確定した residual facts。</param>
    /// <returns>lease 解放後に実行する通知、または変更がない場合は <see langword="null"/>。</returns>
    internal Action ApplyFileScanCatalogResidualForScan(FileScanCatalogResidualEvent residualEvent)
    {
        if (residualEvent?.InstallDestinationChangedCharts?.Count > 0 != true)
        {
            return null;
        }

        IReadOnlyList<ChartFile> installDestinationChangedCharts =
            installDestinationStateOwner.ReattachFileScanResidualInstallDestinationCharts(
                residualEvent.InstallDestinationChangedCharts);
        if (installDestinationChangedCharts.Count == 0)
        {
            return null;
        }

        var mutationResult = new OwnedChartCollectionMutationResult
        {
            InstallDestinationChangedCount = installDestinationChangedCharts.Count,
            InstallEstimationMetadataProfileCacheInvalidated = true,
            DuplicateCacheInvalidated = true,
            WarningPresentationChanged = true
        };
        mutationResult.InstallDestinationRuntimeStateMutation.AppliedCharts.AddRange(
            installDestinationChangedCharts);
        string dispatchReason = string.IsNullOrWhiteSpace(residualEvent.Reason)
            ? "file_scan_residual"
            : "file_scan_residual_" + residualEvent.Reason;
        Action duplicateChartGroupsPostLeaseNotification;
        try
        {
            duplicateChartGroupsPostLeaseNotification = ApplyOwnedChartCollectionMutation(
                mutationResult,
                dispatchReason);
        }
        catch
        {
            InvalidateDuplicateChartGroupsCache();

            if (mutationResult.InstallDestinationRuntimeStateMutation.HasChanges)
            {
                installDestinationStateOwner.PruneToCurrentOwnedCharts();
            }
            InvalidateOwnedChartCollection();
            ClearNormalLibraryRefreshNotification(mutationResult);
            throw;
        }
        return () => PublishOwnedChartCollectionMutation(
            mutationResult,
            duplicateChartGroupsPostLeaseNotification);
    }

    /// <summary>
    /// owned collection が storage row の入力規約で除外した行を、既存の性能ログへ記録します。
    /// </summary>
    /// <param name="reason">collection を構築した理由。</param>
    /// <param name="filterSummary">構築時の除外件数。</param>
    internal void LogOwnedChartCollectionSkippedRows(string reason, OwnedChartStorageRowFilterSummary filterSummary)
    {
        if (!filterSummary.HasSkippedRows)
        {
            return;
        }
        LogInstallPerformance("owned_chart_collection_storage_rows_skipped reason=" + (reason ?? "(null)")
            + " pathlessBms=" + filterSummary.PathlessBmsCount
            + " pathlessBmson=" + filterSummary.PathlessBmsonCount
            + " md5lessBms=" + filterSummary.Md5lessBmsCount
            + " md5lessBmson=" + filterSummary.Md5lessBmsonCount
            + " duplicatePathBms=" + filterSummary.DuplicatePathBmsCount
            + " duplicatePathBmson=" + filterSummary.DuplicatePathBmsonCount);
    }

    private InstalledChartStorageTargetsApplyReceipt ApplyInstalledChartStorageTargetsForDeferredDispatch(
        ChartStorageTargetSet addedTargets,
        string lookupReason,
        LibraryFileMutationCapability mutationCapability,
        ref LibraryMutationSessionApplyCounts applyCounts,
        IEnumerable<string> installPathsToDelete = null,
        IEnumerable<ChartPackage> installRowsToUpsert = null, IReadOnlyList<ChartFile> textChanges = null)
    {
        if (addedTargets == null)
        {
            return InstalledChartStorageTargetsApplyReceipt.Empty;
        }

        OwnedChartCollectionMutationResult mutationResult = null;
        CatalogInstalledTargetUpsertReceipt installedTargetReceipt = null;
        CatalogWriteFailureFact deferredFailureFact = null;
        ResourceHealthIndexOwner.ResourceHealthInputMutation resourceHealthMutation = null;
        OwnedChartCollectionVersionSnapshot storageRowsBefore = catalogOwnedCollectionOwner.CaptureVersionSnapshot();
        bool catalogValidationPassed = false;
        try
        {
            resourceHealthMutation = resourceHealthOwner.BeginInputMutation();
            try
            {
                mutationResult = BuildOwnedChartCollectionUpsertMutationResult(
                    addedTargets,
                    resourceHealthMutation.BaseInputVersion,
                    resourceHealthIndexCurrentAtBase: resourceHealthMutation.BaseIndexCurrent);
                lock (catalogOwnedCollectionOwner.Gate)
                {
                    foreach (ChartFile added in addedTargets.Charts)
                    {
                        ChartFile replaced = catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(
                            LibraryChartRef.FromPath(added.Kind,
                                added.Path, added.Md5, added.Sha256));
                        if (replaced?.Token != null)
                        {
                            mutationResult.DeletedTokens.Add(replaced.Token);
                        }
                    }
                }
                using (mutationResult.ResourceHealthIndexInvalidated
                    ? resourceHealthOwner.SuppressInvalidation()
                    : null)
                {
                    applyCounts = applyCounts with { InstalledTargetApplyCount = applyCounts.InstalledTargetApplyCount + 1 };
                    installedTargetReceipt = catalogMutationOwner.ApplyInstalledTargetUpsertWithDeferredFailurePublication(
                        addedTargets,
                        out deferredFailureFact,
                        () => catalogValidationPassed = true,
                        installPathsToDelete,
                        installRowsToUpsert, textChanges);
                    mutationResult.CatalogRevision = installedTargetReceipt.CatalogRevision;
                }
            }
            finally
            {
                resourceHealthMutation.Dispose();
            }

            mutationResult.ResourceHealthMutation.DeltaTargetResourceHealthInputVersion ??= resourceHealthMutation.TargetInputVersion;
            if (mutationResult.ResourceHealthMutation.DeltaTargetResourceHealthInputVersion.Value < 0)
            {
                mutationResult.ResourceHealthMutation.Invalidate = true;
            }
            else if (!mutationResult.ResourceHealthMutation.HasChanges && !mutationResult.ResourceHealthIndexInvalidated)
            {
                // 所持行を追加・削除・移動しない確定（資源のみ・後片付けのみの導入）でも入力保護で版が進むため、
                // 構築済みの健全性索引を次の版へ接続します。接続しないと、続く導入後の保守が同値でも索引を無効化し、
                // 警告・保守の表示通知と次の表示での全件再構築を増やします。
                resourceHealthOwner.RebaseAfterInputMutation(resourceHealthMutation, GetCurrentResourceHealthIndexVersion());
            }
            return new InstalledChartStorageTargetsApplyReceipt(
                mutationResult,
                installedTargetReceipt,
                deferredFailureFact,
                lookupReason,
                failureFallbackRequired: false,
                failure: null);
        }
        catch (Exception exception)
        {
            OwnedChartCollectionVersionSnapshot storageRowsAfter = catalogOwnedCollectionOwner.CaptureVersionSnapshot();
            bool failureFallbackRequired = !catalogValidationPassed
                || storageRowsBefore.CatalogRevision != storageRowsAfter.CatalogRevision;
            return new InstalledChartStorageTargetsApplyReceipt(
                mutationResult,
                installedTargetReceipt,
                deferredFailureFact,
                lookupReason,
                failureFallbackRequired,
                ExceptionDispatchInfo.Capture(exception));
        }
    }

    /// <summary>
    /// Completes installed-target LR2 and semantic state while the caller's
    /// original file-mutation reservation is still active.  This route never
    /// acquires a second reservation; only publication is deferred to the
    /// lease's post-commit effect queue.
    /// </summary>
    private void CompleteInstalledChartStorageTargetsUnderExistingReservation(
        InstalledChartStorageTargetsApplyReceipt receipt,
        LibraryFileMutationCapability mutationCapability,
        ref LibraryMutationSessionApplyCounts applyCounts)
    {
        if (receipt == null || ReferenceEquals(receipt, InstalledChartStorageTargetsApplyReceipt.Empty))
        {
            return;
        }
        if (receipt.Failure != null)
        {
            receipt.Failure.Throw();
        }

        try
        {
            applyCounts = applyCounts with { Lr2SyncCount = applyCounts.Lr2SyncCount + 1 };
            lr2SynchronizationOwner.SyncLr2NormalFoldersForCatalogMutation(
                CreateLr2NormalFolderCatalogMutationReceipt(
                    receipt.InstalledTargetReceipt,
                    receipt.MutationResult.CatalogRevision),
                receipt.LookupReason ?? "install_package",
                mutationCapability);
            receipt.PostLeaseDuplicateChartGroupsNotification = ApplyOwnedChartCollectionMutation(
                receipt.MutationResult,
                receipt.LookupReason);
        }
        catch (Exception exception)
        {
            receipt.RecordCompletionFailure(exception);
            throw;
        }
    }

    private void PublishInstalledChartStorageTargetsAfterGuard(
        InstalledChartStorageTargetsApplyReceipt receipt)
    {
        if (receipt == null || ReferenceEquals(receipt, InstalledChartStorageTargetsApplyReceipt.Empty))
        {
            return;
        }
        catalogMutationOwner.PublishCatalogWriteFailureFactBestEffort(receipt.DeferredFailureFact);
        if (receipt.Failure != null)
        {
            if (receipt.FailureFallbackRequired)
            {
                try
                {
                    ApplyInstalledChartStorageTargetsFailureFallback(receipt.MutationResult);
                }
                catch (Exception exception)
                {
                    // Failure-side invalidation is diagnostic once the
                    // primary catalog/DB failure has been recorded.
                    NLogWrapper.FileLogger?.Warn(
                        exception,
                        "installed_chart_storage_target_failure_fallback_failed");
                }
            }
            // Failure-side publication must not replace the primary catalog or
            // filesystem failure already carried by the durable receipt.
            return;
        }
        PublishOwnedChartCollectionMutation(
            receipt.MutationResult,
            receipt.PostLeaseDuplicateChartGroupsNotification);
    }

    private sealed class InstalledChartStorageTargetsApplyReceipt(
        OwnedChartCollectionMutationResult mutationResult,
        CatalogInstalledTargetUpsertReceipt installedTargetReceipt,
        CatalogWriteFailureFact deferredFailureFact,
        string lookupReason,
        bool failureFallbackRequired,
        ExceptionDispatchInfo failure)
    {
        internal static InstalledChartStorageTargetsApplyReceipt Empty { get; } = new(
            null,
            null,
            null,
            null,
            failureFallbackRequired: false,
            failure: null);

        internal OwnedChartCollectionMutationResult MutationResult { get; } = mutationResult;

        internal CatalogInstalledTargetUpsertReceipt InstalledTargetReceipt { get; } = installedTargetReceipt;

        internal CatalogWriteFailureFact DeferredFailureFact { get; } = deferredFailureFact;

        internal string LookupReason { get; } = lookupReason;

        internal bool FailureFallbackRequired { get; private set; } = failureFallbackRequired;

        internal ExceptionDispatchInfo Failure { get; private set; } = failure;

        internal Action PostLeaseDuplicateChartGroupsNotification { get; set; }

        internal void RecordCompletionFailure(Exception exception)
        {
            FailureFallbackRequired = true;
            Failure ??= ExceptionDispatchInfo.Capture(exception);
        }
    }

    private void ApplyInstalledChartStorageTargetsFailureFallback(OwnedChartCollectionMutationResult mutationResult)
    {
        if (mutationResult?.ShouldDispatchInstalledLookup != false)
        {
            InvalidateInstalledDirectoryIndex();
        }
        if (HasOwnedHashSetChanges(mutationResult))
        {
            catalogOwnedCollectionOwner.InvalidateHashIndexSnapshot();
        }
        if (mutationResult?.OwnedCollectionChanged == true)
        {
            catalogOwnedCollectionOwner.InvalidatePlaylistLibraryResolveIndexSnapshot();
        }
        if (mutationResult?.ParentFolderInvalidated == true)
        {
            InvalidateParentFolderListCacheAndNotify();
        }
        if (mutationResult?.DuplicateCacheInvalidated == true)
        {
            InvalidateDuplicateChartGroupsCache();
        }
        if (mutationResult?.InstallDestinationRuntimeStateMutation.HasChanges == true
            || mutationResult?.InstallDestinationRuntimeStateMutation.PruneToCurrentOwnedCharts == true)
        {
            installDestinationStateOwner.PruneToCurrentOwnedCharts();
        }
        if (mutationResult?.OwnedCollectionChanged == true)
        {
            PublishOwnedCollectionChangeNotification(mutationResult);
        }
        if (mutationResult?.ResourceHealthMutation.HasChanges == true)
        {
            resourceHealthOwner.ForceInvalidate("install_package_failed");
        }
        InvalidateOwnedChartCollection();
        if (mutationResult != null)
        {
            ClearNormalLibraryRefreshNotification(mutationResult);
        }
    }

    private OwnedChartCollectionMutationResult CreateFileScanMutationProjection(
        CatalogFileScanStorageReplacementRequest request,
        bool? resourceHealthIndexCurrentAtBase = null)
    {
        var storageMutation = new OwnedChartCollectionStorageMutation();
        if (request.RemovedPayloadAvailable)
        {
            storageMutation.RemoveRequests.AddRange((request.RemovedCharts ?? [])
                .Select(OwnedChartRemoveRequest.FromChart)
                .Where(request => request != null));
        }
        storageMutation.AddAddedTargets(
            ChartStorageTargetSet.FromCharts(request.AddedBmsFiles.Concat(request.AddedBmsonSongs)));
        bool bmsRowsChanged = request.DeletedBmsPaths.Count > 0 || request.AddedBmsFiles.Count > 0;
        bool bmsonRowsChanged = request.DeletedBmsonPaths.Count > 0 || request.AddedBmsonSongs.Count > 0;
        bool storageRowsChanged = bmsRowsChanged || bmsonRowsChanged || request.HasDbDiff;
        bool resourceHealthShouldInvalidate = request.HasDbDiff || (resourceHealthIndexCurrentAtBase ?? resourceHealthOwner.IsCurrent());
        bool fileScanPresentationChanged = request.HasDbDiff || resourceHealthShouldInvalidate;

        var result = new OwnedChartCollectionMutationResult
        {
            InstalledLookupMutation = BuildInstalledChartLookupFileScanMutation(storageMutation, request.RemovedPayloadAvailable, request.HasDbDiff),
            InstallEstimationMetadataProfileCacheInvalidated = request.HasDbDiff,
            AddedCount = storageMutation.AddedCount,
            RemovedCount = request.RemovedPayloadAvailable
                ? storageMutation.RemovedCount
                : request.DeletedBmsPaths.Count + request.DeletedBmsonPaths.Count,
            MovedCount = storageMutation.MovedCount,
            ParentFolderInvalidated = request.HasDbDiff,
            DuplicateCacheInvalidated = request.HasDbDiff,
            OwnedCollectionChanged = storageRowsChanged,
            PlaylistResolveIndexInvalidated = request.HasDbDiff,
            ResourceHealthIndexInvalidated = resourceHealthShouldInvalidate,
            WarningPresentationChanged = fileScanPresentationChanged,
            MaintenancePresentationChanged = fileScanPresentationChanged,
            BmsFilesStorageRowsChanged = bmsRowsChanged,
            BmsonSongsStorageRowsChanged = bmsonRowsChanged
        };
        result.StorageMutation.AddedBmsFiles.AddRange(storageMutation.AddedBmsFiles);
        result.StorageMutation.AddedBmsonSongs.AddRange(storageMutation.AddedBmsonSongs);
        result.StorageMutation.AddedCharts.AddRange(storageMutation.AddedCharts);
        result.StorageMutation.RemoveRequests.AddRange(storageMutation.RemoveRequests);
        result.InstallDestinationRuntimeStateMutation.PruneToCurrentOwnedCharts = storageRowsChanged;
        return result;
    }

    private InstalledChartLookupMutation BuildInstalledChartLookupFileScanMutation(
        OwnedChartCollectionStorageMutation storageMutation,
        bool removedPayloadAvailable,
        bool hasDbDiff)
    {
        InstalledChartLookupMutation mutation = BuildInstalledChartLookupMutation(storageMutation, null);
        if (!removedPayloadAvailable && hasDbDiff)
        {
            mutation.RequiresFullInvalidate = true;
            return mutation;
        }
        foreach (ChartFile chart in storageMutation?.AddedCharts ?? [])
        {
            mutation.Added.Add(CreateInstalledChartLookupMutationEntry(chart));
        }
        return mutation;
    }


    internal static List<ChartFile> NormalizeBmsStorageRows(IEnumerable<ChartFile> files)
    {
        return files == null ? [] : [.. files];
    }

    internal static List<ChartFile> NormalizeBmsonStorageRows(
        IEnumerable<ChartFile> songs)
    {
        return songs == null ? [] : [.. songs];
    }


    private OwnedChartCollectionMutationResult BuildOwnedChartCollectionMutationResult(
        LibraryCatalogMutationFacts catalogFacts,
        LibraryPackageReferenceFacts packageReferenceFacts,
        LibraryStorageRowPathNotificationPolicy storageRowPathNotificationPolicy = LibraryStorageRowPathNotificationPolicy.Notify,
        int? deltaBaseResourceHealthInputVersion = null,
        int? deltaTargetResourceHealthInputVersion = null,
        bool? resourceHealthIndexCurrentAtBase = null)
    {
        OwnedChartCollectionStorageMutation storageMutation = BuildOwnedChartCollectionStorageMutation(catalogFacts);
        OwnedChartCollectionMutationResult result = CreateOwnedChartCollectionMutationResult(
            storageMutation,
            BuildInstalledChartLookupMutation(storageMutation, catalogFacts?.FolderPathChanges),
            deltaBaseResourceHealthInputVersion,
            deltaTargetResourceHealthInputVersion,
            resourceHealthIndexCurrentAtBase);
        ApplyNormalMutationFacts(result, catalogFacts, packageReferenceFacts, storageRowPathNotificationPolicy);
        result.InstallDestinationRuntimeStateMutation.PathChanges.AddRange(storageMutation.PathChanges);
        result.InstallDestinationRuntimeStateMutation.AppliedCharts.AddRange(
            installDestinationStateOwner.CreateChangedChartSnapshots(
                // 保留scopeはentry自身の投影へ適用する。捕捉時のDSTを所持overlayへ重ねない。
                packageReferenceFacts?.InstallDestinationChanges
                    .Where(change => change.Entry == null || string.IsNullOrWhiteSpace(change.SourceFolderPath)).ToArray(),
                storageMutation.PathChanges));
        return result;
    }

    /// <summary>
    /// 通常のcatalog factsにだけ含まれるfolder、install overlay、package pathの事実を、
    /// storage mutationから導出した共通結果へ補足します。
    /// </summary>
    private static void ApplyNormalMutationFacts(
        OwnedChartCollectionMutationResult result,
        LibraryCatalogMutationFacts catalogFacts,
        LibraryPackageReferenceFacts packageReferenceFacts,
        LibraryStorageRowPathNotificationPolicy storageRowPathNotificationPolicy)
    {
        if (result == null)
        {
            return;
        }

        bool hasInstallDestinationChanges = packageReferenceFacts?.InstallDestinationChanges.Count > 0;
        bool hasFolderPathChanges = catalogFacts?.FolderPathChanges.Count > 0;
        bool hasInstalledPackagePathChanges = packageReferenceFacts?.InstalledPackagePathChanges.Count > 0;
        result.InstallEstimationMetadataProfileCacheInvalidated |= hasInstallDestinationChanges
            || hasInstalledPackagePathChanges;
        result.InstallDestinationChangedCount = packageReferenceFacts?.InstallDestinationChanges.Count ?? 0;
        result.InstalledPackagePathChangedCount = packageReferenceFacts?.InstalledPackagePathChanges.Count ?? 0;
        result.ParentFolderInvalidated |= hasFolderPathChanges;
        result.DuplicateCacheInvalidated |= hasInstallDestinationChanges
            || hasInstalledPackagePathChanges;
        result.WarningPresentationChanged |= hasInstallDestinationChanges
            || hasInstalledPackagePathChanges;
        if (storageRowPathNotificationPolicy == LibraryStorageRowPathNotificationPolicy.Notify)
        {
            result.BmsFilesStorageRowsChanged |= HasBmsStorageRowPathChange(result.StorageMutation);
            result.BmsonSongsStorageRowsChanged |= HasBmsonStorageRowPathChange(result.StorageMutation);
        }
    }

    private OwnedChartCollectionStorageMutation BuildOwnedChartCollectionStorageMutation(LibraryCatalogMutationFacts catalogFacts)
    {
        var mutation = new OwnedChartCollectionStorageMutation();
        if (catalogFacts == null)
        {
            return mutation;
        }

        mutation.RemoveRequests.AddRange(catalogFacts.ChartRemoveRequests);
        ResolveCurrentOwnedRemoveRequests(mutation.RemoveRequests);
        mutation.PathChanges.AddRange(catalogFacts.ChartPathChanges.Where(change => change?.Chart != null));
        return mutation;
    }

    private void ResolveCurrentOwnedRemoveRequests(List<OwnedChartRemoveRequest> removeRequests)
    {
        if (removeRequests == null || removeRequests.Count == 0)
        {
            return;
        }

        List<OwnedChartRemoveRequest> resolvedRequests;
        lock (catalogOwnedCollectionOwner.Gate)
        {
            resolvedRequests = catalogOwnedCollectionOwner.Collection.ResolveCurrentRemoveRequests(removeRequests);
        }

        removeRequests.Clear();
        removeRequests.AddRange(resolvedRequests);
    }

    private static string CreateKindPathRemoveKey(ChartFileKind kind, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        return kind + ":" + path;
    }

    private static bool HasBmsStorageRowCollectionChange(OwnedChartCollectionStorageMutation mutation)
    {
        return mutation != null
            && (mutation.AddedBmsFiles.Count > 0
                || mutation.RemoveRequests.Any(request => request?.Kind == ChartFileKind.Bms
                    || (request?.Mode == OwnedChartRemoveMode.PathCleanup && request.Kind == ChartFileKind.Bms)));
    }

    private static bool HasBmsonStorageRowCollectionChange(OwnedChartCollectionStorageMutation mutation)
    {
        return mutation != null
            && (mutation.AddedBmsonSongs.Count > 0
                || mutation.RemoveRequests.Any(request => request?.Kind == ChartFileKind.Bmson
                    || (request?.Mode == OwnedChartRemoveMode.PathCleanup && request.Kind == ChartFileKind.Bmson)));
    }

    private static bool HasBmsStorageRowPathChange(OwnedChartCollectionStorageMutation mutation)
    {
        return mutation?.PathChanges.Any(change => change?.Chart?.Kind == ChartFileKind.Bms) == true;
    }

    private static bool HasBmsonStorageRowPathChange(OwnedChartCollectionStorageMutation mutation)
    {
        return mutation?.PathChanges.Any(change => change?.Chart?.Kind == ChartFileKind.Bmson) == true;
    }

    private OwnedChartCollectionMutationResult BuildOwnedChartCollectionUpsertMutationResult(
        ChartStorageTargetSet addedTargets,
        int? deltaBaseResourceHealthInputVersion = null,
        int? deltaTargetResourceHealthInputVersion = null,
        bool? resourceHealthIndexCurrentAtBase = null)
    {
        var storageMutation = new OwnedChartCollectionStorageMutation();
        storageMutation.AddAddedTargets(addedTargets);
        OwnedChartCollectionMutationResult result = CreateOwnedChartCollectionMutationResult(
            storageMutation,
            BuildInstalledChartLookupUpsertMutation(storageMutation),
            deltaBaseResourceHealthInputVersion,
            deltaTargetResourceHealthInputVersion,
            resourceHealthIndexCurrentAtBase);
        // upsertは既存exact行のreplacementを含むため、通常deltaの除去起点とは
        // 異なり、追加対象を反映したinstall destination stateだけをpruneします。
        result.InstallDestinationRuntimeStateMutation.PruneToCurrentOwnedCharts = storageMutation.AddedCount > 0;
        return result;
    }

    private OwnedChartCollectionMutationResult CreateOwnedChartCollectionMutationResult(
        OwnedChartCollectionStorageMutation storageMutation,
        InstalledChartLookupMutation installedLookupMutation,
        int? deltaBaseResourceHealthInputVersion = null,
        int? deltaTargetResourceHealthInputVersion = null,
        bool? resourceHealthIndexCurrentAtBase = null)
    {
        storageMutation ??= new OwnedChartCollectionStorageMutation();
        installedLookupMutation ??= new InstalledChartLookupMutation();
        bool hasStorageMutation = storageMutation.HasChanges;
        var result = new OwnedChartCollectionMutationResult
        {
            InstalledLookupMutation = installedLookupMutation,
            InstallEstimationMetadataProfileCacheInvalidated = hasStorageMutation
                || installedLookupMutation.HasChanges,
            AddedCount = storageMutation.AddedCount,
            RemovedCount = storageMutation.RemovedCount,
            MovedCount = storageMutation.MovedCount,
            ParentFolderInvalidated = hasStorageMutation,
            DuplicateCacheInvalidated = hasStorageMutation,
            OwnedCollectionChanged = hasStorageMutation,
            WarningPresentationChanged = hasStorageMutation,
            BmsFilesStorageRowsChanged = HasBmsStorageRowCollectionChange(storageMutation),
            BmsonSongsStorageRowsChanged = HasBmsonStorageRowCollectionChange(storageMutation),

        };
        result.StorageMutation.AddedBmsFiles.AddRange(storageMutation.AddedBmsFiles);
        result.StorageMutation.AddedBmsonSongs.AddRange(storageMutation.AddedBmsonSongs);
        result.StorageMutation.AddedCharts.AddRange(storageMutation.AddedCharts);
        result.StorageMutation.RemoveRequests.AddRange(storageMutation.RemoveRequests);
        result.StorageMutation.PathChanges.AddRange(storageMutation.PathChanges);
        result.InstallDestinationRuntimeStateMutation.PruneToCurrentOwnedCharts = storageMutation.RemovedCount > 0;
        ConfigureResourceHealthMutationForStorageMutation(
            result,
            storageMutation,
            deltaBaseResourceHealthInputVersion,
            deltaTargetResourceHealthInputVersion,
            resourceHealthIndexCurrentAtBase);
        return result;
    }

    private void ConfigureResourceHealthMutationForStorageMutation(
        OwnedChartCollectionMutationResult result,
        OwnedChartCollectionStorageMutation storageMutation,
        int? deltaBaseResourceHealthInputVersion = null,
        int? deltaTargetResourceHealthInputVersion = null,
        bool? resourceHealthIndexCurrentAtBase = null)
    {
        if (result == null || storageMutation?.HasChanges != true)
        {
            return;
        }
        bool resourceHealthIndexCurrent = resourceHealthIndexCurrentAtBase ?? resourceHealthOwner.IsCurrent();
        if (!resourceHealthIndexCurrent || storageMutation.PathChanges.Count > 0)
        {
            result.ResourceHealthIndexInvalidated = true;
            return;
        }

        if (storageMutation.RemoveRequests.Any(request => request?.Mode == OwnedChartRemoveMode.PathCleanup))
        {
            result.ResourceHealthIndexInvalidated = true;
            return;
        }

        result.ResourceHealthMutation.RemovedTargets.AddRange(CreateRemovedChartSnapshots(storageMutation));
        result.ResourceHealthMutation.UpdatedTargets.AddRange(storageMutation.AddedCharts.Where(chart => chart != null));
        result.ResourceHealthMutation.DeltaBaseResourceHealthInputVersion = deltaBaseResourceHealthInputVersion ?? resourceHealthOwner.CurrentInputVersion;
        result.ResourceHealthMutation.DeltaTargetResourceHealthInputVersion = deltaTargetResourceHealthInputVersion;
        result.ResourceHealthMutation.InvalidateIfDeltaFails = true;
    }

    private static List<ChartFile> CreateRemovedChartSnapshots(OwnedChartCollectionStorageMutation storageMutation)
    {
        var charts = new List<ChartFile>();
        if (storageMutation == null)
        {
            return charts;
        }
        var bmsOwners = new HashSet<OwnedChartToken>();
        var bmsonOwners = new HashSet<OwnedChartToken>();
        var pathKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (ChartFile chart in storageMutation.RemoveRequests
            .Select(request => request?.CreateChartSnapshot())
            .Where(chart => chart != null))
        {
            if (TryAddRemovedChartIdentity(chart, bmsOwners, bmsonOwners, pathKeys))
            {
                charts.Add(chart);
            }
        }
        return charts;
    }

    private static bool TryAddRemovedChartIdentity(
        ChartFile chart,
        ISet<OwnedChartToken> bmsOwners,
        ISet<OwnedChartToken> bmsonOwners,
        ISet<string> pathKeys)
    {
        if (chart == null)
        {
            return false;
        }
        if (chart.Token != null)
        {
            return (chart.Kind == ChartFileKind.Bms ? bmsOwners : bmsonOwners).Add(chart.Token);
        }

        string pathKey = CreateKindPathRemoveKey(chart.Kind, chart.Path);
        return !string.IsNullOrWhiteSpace(pathKey) && pathKeys.Add(pathKey);
    }

    private OwnedChartCollectionMutationResult CreateOwnedChartCollectionDigestMutationResult(
        IEnumerable<LibraryChartDigestChange> digestChanges,
        bool resourceHealthIndexInvalidated = true)
    {
        List<LibraryChartDigestChange> changes = [.. (digestChanges ?? [])
            .Where(change => change?.HasDigestChange == true)];
        bool anyChanges = changes.Count > 0;
        bool primaryHashChanged = changes.Any(change => change.PrimaryHashChanged);
        bool md5Changed = changes.Any(change => change.Md5Changed);
        var result = new OwnedChartCollectionMutationResult
        {
            InstalledLookupMutation = BuildInstalledChartLookupDigestMutation(changes),
            InstallEstimationMetadataProfileCacheInvalidated = anyChanges,
            DuplicateCacheInvalidated = primaryHashChanged,
            OwnedCollectionChanged = anyChanges,
            ResourceHealthIndexInvalidated = resourceHealthIndexInvalidated && md5Changed,
            WarningPresentationChanged = primaryHashChanged || (resourceHealthIndexInvalidated && md5Changed),
            BmsFilesStorageRowsChanged = changes.Any(change => change.Kind == ChartFileKind.Bms),
            BmsonSongsStorageRowsChanged = changes.Any(change => change.Kind == ChartFileKind.Bmson)
        };
        result.DigestChanges.AddRange(changes);
        return result;
    }

    private OwnedChartCollectionMutationResult BuildOwnedChartCollectionMaintenanceMutationResult(
        ResourceHealthIndexMutation resourceHealthMutation,
        bool workflowHasUpdates)
    {
        var result = new OwnedChartCollectionMutationResult();
        CopyResourceHealthIndexMutation(resourceHealthMutation, result.ResourceHealthMutation);
        bool resourceHealthChanged = result.ResourceHealthMutation.HasChanges;
        result.WarningPresentationChanged |= resourceHealthChanged;
        result.MaintenancePresentationChanged = workflowHasUpdates || resourceHealthChanged;
        result.PresentationChangedCharts.AddRange(resourceHealthMutation?.UpdatedTargets ?? []);
        return result;
    }

    private OwnedChartCollectionMutationResult ApplyCatalogMaintenanceMutation(
        CatalogMaintenanceOperationReceipt receipt,
        out MaintenanceWorkflowResult workflowResult,
        out ResourceHealthIndexMutation resourceHealthMutation,
        out Action duplicateChartGroupsPostLeaseNotification,
        bool warningPresentationChanged = false)
    {
        duplicateChartGroupsPostLeaseNotification = null;
        workflowResult = receipt?.WorkflowResult?.ToMutable() ?? new MaintenanceWorkflowResult();
        resourceHealthMutation = receipt?.ResourceHealthMutation?.ToMutation()
            ?? new ResourceHealthIndexMutation();
        OwnedChartCollectionMutationResult mutationResult = BuildOwnedChartCollectionMaintenanceMutationResult(
            resourceHealthMutation,
            workflowResult.HasUpdates);
        mutationResult.PresentationChangedCharts.AddRange(workflowResult.ChangedCharts);
        // 文字コード操作は修正済み状態だけが変わる場合も、文字化けチェックの一覧へ反映します。変更がなければ通知を増やしません。
        mutationResult.WarningPresentationChanged |= warningPresentationChanged && workflowResult.HasUpdates;
        mutationResult.OwnedCollectionChanged = receipt?.BasicValuesChanged == true;
        duplicateChartGroupsPostLeaseNotification = ApplyOwnedChartCollectionMutation(
            mutationResult,
            receipt?.Reason ?? "maintenance");
        return mutationResult;
    }

    private static void CopyResourceHealthIndexMutation(
        ResourceHealthIndexMutation source,
        ResourceHealthIndexMutation destination)
    {
        if (source == null || destination == null)
        {
            return;
        }
        destination.UpdatedTargets.AddRange(source.UpdatedTargets);
        destination.RemovedTargets.AddRange(source.RemovedTargets);
        destination.FullOwnedTargetSet = source.FullOwnedTargetSet;
        destination.DeltaBaseResourceHealthInputVersion = source.DeltaBaseResourceHealthInputVersion;
        destination.DeltaTargetResourceHealthInputVersion = source.DeltaTargetResourceHealthInputVersion;
        destination.Invalidate = source.Invalidate;
        destination.RebuildFull = source.RebuildFull;
        destination.Defer = source.Defer;
        destination.InvalidateIfDeltaFails = source.InvalidateIfDeltaFails;
    }

    /// <summary>
    /// 所持集合 mutation の内部状態と派生索引を反映します。
    /// このメソッドは parent/duplicate/collection/refresh の公開通知を実行せず、
    /// 呼び出し側が排他権を解放した後に返却 action を公開処理へ渡します。
    /// </summary>
    /// <param name="result">確定済み mutation facts。</param>
    /// <param name="reason">反映・診断理由。</param>
    /// <returns>導入済み項目とduplicate群を、解放後に公開する処理。</returns>
    private Action ApplyOwnedChartCollectionMutation(
        OwnedChartCollectionMutationResult result,
        string reason)
    {
        if (result == null)
        {
            return null;
        }

        var stopwatch = Stopwatch.StartNew();
        bool collectDispatchDetails = result.HasLoggableChanges;
        long digestMs = 0;
        long parentFolderMs = 0;
        long duplicateMs = 0;
        long resourceHealthMs = 0;
        bool duplicateChartGroupsInvalidated = false;
        if (result.DigestChangedCount > 0 && !result.DigestMutationApplied)
        {
            Stopwatch stepStopwatch = StartPerformanceStepStopwatch(collectDispatchDetails);
            if (result.DigestMutationRequest != null)
            {
                CatalogDigestMutationReceipt digestReceipt = catalogMutationOwner.ApplyDigestMutation(
                    result.DigestMutationRequest);
                result.OwnedHashIndexMutationApplied = digestReceipt.Applied;
            }
            result.DigestMutationApplied = true;
            digestMs += StopPerformanceStepStopwatch(stepStopwatch);
        }
        Stopwatch semanticLookupStopwatch = StartPerformanceStepStopwatch(collectDispatchDetails);
        if (result.InstallDestinationRuntimeStateMutation.HasStateChanges)
        {
            installDestinationStateOwner.Apply(result.InstallDestinationRuntimeStateMutation);
        }
        if (result.InstallDestinationRuntimeStateMutation.PruneToCurrentOwnedCharts)
        {
            installDestinationStateOwner.PruneToCurrentOwnedCharts();
        }
        if (result.ShouldDispatchInstalledLookup)
        {
            ApplyInstalledChartLookupMutation(result.InstalledLookupMutation, reason);
        }
        long semanticLookupMs = StopPerformanceStepStopwatch(semanticLookupStopwatch);
        if (result.ParentFolderInvalidated)
        {
            Stopwatch stepStopwatch = StartPerformanceStepStopwatch(collectDispatchDetails);
            InvalidateParentFolderListCache();
            parentFolderMs += StopPerformanceStepStopwatch(stepStopwatch);
        }
        if (result.DuplicateCacheInvalidated)
        {
            Stopwatch stepStopwatch = StartPerformanceStepStopwatch(collectDispatchDetails);
            duplicateChartGroupsInvalidated = InvalidateDuplicateChartGroupsCache(
                publishNotification: false);
            duplicateMs += StopPerformanceStepStopwatch(stepStopwatch);
        }
        bool installMetadataProfileCacheInvalidated = result.InstallEstimationMetadataProfileCacheInvalidated
            || result.ShouldDispatchInstalledLookup;
        {
            Stopwatch stepStopwatch = StartPerformanceStepStopwatch(collectDispatchDetails);
            if (result.ResourceHealthMutation.RebuildFull && result.OwnedCollectionChanged)
            {
                // collection 更新前の入力は再利用せず、実際に full rebuild する場合だけ取得し直す。
                result.ResourceHealthMutation.FullOwnedTargetSet = default;
            }
            result.ResourceHealthDispatchResult = DispatchResourceHealthIndexMutation(result.ResourceHealthMutation, reason);
            resourceHealthMs += StopPerformanceStepStopwatch(stepStopwatch);
        }
        stopwatch.Stop();

        if (result.HasLoggableChanges)
        {
            LogInstallPerformance("owned_collection_mutation_dispatch reason=" + (reason ?? "unknown")
                + " added=" + result.AddedCount
                + " removed=" + result.RemovedCount
                + " moved=" + result.MovedCount
                + " digestChanged=" + result.DigestChangedCount
                + " installDestinations=" + result.InstallDestinationChangedCount
                + " installedPackagePaths=" + result.InstalledPackagePathChangedCount
                + " installedLookup=" + ToMutationDispatchLogValue(result.InstalledLookupMutation)
                + " parentFolder=" + ToInvalidateLogValue(result.ParentFolderInvalidated)
                + " duplicate=" + ToInvalidateLogValue(result.DuplicateCacheInvalidated)
                + " catalogHashSet=" + ToInvalidateLogValue(HasOwnedHashSetChanges(result))
                + " playlistResolve=" + ToInvalidateLogValue(result.PlaylistResolveIndexInvalidated)
                + " ownedCollection=" + ToInvalidateLogValue(result.OwnedCollectionChanged)
                + " resourceHealth=" + ToResourceHealthMutationDispatchLogValue(result.ResourceHealthMutation)
                + " installMetadata=" + ToInvalidateLogValue(installMetadataProfileCacheInvalidated)
                + " warningPresentation=" + ToInvalidateLogValue(result.WarningPresentationChanged)
                + " maintenancePresentation=" + ToInvalidateLogValue(result.MaintenancePresentationChanged)
                + " bmsStorageRows=" + ToInvalidateLogValue(result.BmsFilesStorageRowsChanged)
                + " bmsonStorageRows=" + ToInvalidateLogValue(result.BmsonSongsStorageRowsChanged)
                + " semanticLookupMs=" + semanticLookupMs
                + " digestMs=" + digestMs
                + " parentFolderMs=" + parentFolderMs
                + " duplicateMs=" + duplicateMs
                + " resourceHealthMs=" + resourceHealthMs
                + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
        }
        Action entryPublication = packageLifecycleOwner.PrepareCommittedChartApplication(CaptureChangedCurrentCharts(result), result.InstalledChartChanges);
        return () =>
        {
            entryPublication();
            result.PackagePathsPublication?.Invoke();
            if (duplicateChartGroupsInvalidated)
            {
                raiseDuplicateChartGroupsChanged();
            }
        };
    }

    /// <summary>
    /// 内部反映が完了し、呼び出し側の排他権が解放された後に公開通知を行います。
    /// </summary>
    /// <param name="result">内部反映済み mutation facts。</param>
    /// <param name="duplicateChartGroupsPostLeaseNotification">duplicate 群の公開 action。</param>
    private void PublishOwnedChartCollectionMutation(
        OwnedChartCollectionMutationResult result,
        Action duplicateChartGroupsPostLeaseNotification)
    {
        if (result == null)
        {
            return;
        }
        TryInvokePostLeaseNotification(
            duplicateChartGroupsPostLeaseNotification,
            "owned_collection_duplicate_chart_groups_notification_failed");
        if (result.ParentFolderInvalidated)
        {
            TryInvokePostLeaseNotification(
                NotifyParentFolderListCacheChanged,
                "owned_collection_parent_folder_notification_failed");
        }
        if (result.OwnedCollectionChanged)
        {
            TryInvokePostLeaseNotification(
                () => PublishOwnedCollectionChangeNotification(result),
                "owned_collection_collection_notification_failed");
        }
        TryInvokePostLeaseNotification(
            () => PublishNormalLibraryRefreshNotification(result),
            "owned_collection_refresh_publication_failed");
        TryInvokePostLeaseNotification(
            () => RaiseNormalLibraryRefreshNotificationVersionChanged(result),
            "owned_collection_refresh_version_notification_failed");
    }

    private static Stopwatch StartPerformanceStepStopwatch(bool enabled)
    {
        return enabled ? Stopwatch.StartNew() : null;
    }

    private static long StopPerformanceStepStopwatch(Stopwatch stopwatch)
    {
        if (stopwatch == null)
        {
            return 0;
        }
        stopwatch.Stop();
        return stopwatch.ElapsedMilliseconds;
    }

    /// <summary>
    /// durable 済み digest facts を入力変更区間内で全ての派生索引へ反映し、
    /// 入力変更区間と外側の変更予約の解放後に実行する公開 action を返します。
    /// </summary>
    /// <param name="digestChanges">catalog writer が確定した digest 変更。</param>
    /// <param name="reason">反映・診断理由。</param>
    /// <returns>呼び出し側が入力変更区間と変更予約の解放後に実行する公開 action。</returns>
    internal Action PrepareOwnedChartDigestPublication(
        IReadOnlyList<LibraryChartDigestChange> digestChanges,
        string reason, CatalogCommitReceipt commit)
    {
        OwnedChartCollectionMutationResult mutationResult = CreateOwnedChartCollectionDigestMutationResult(digestChanges);
        mutationResult.PresentationChangedCharts.AddRange(commit?.Changes.Where(change => change.After != null).Select(change => change.After) ?? []);
        mutationResult.CatalogRevision = commit?.Revision ?? catalogOwnedCollectionOwner.CatalogRevision;
        // CatalogMutationOwner.ApplyDigestMutation が先に正本へ適用している。
        mutationResult.DigestMutationApplied = true;
        mutationResult.OwnedHashIndexMutationApplied = true;
        Action duplicateChartGroupsPostLeaseNotification;
        try
        {
            duplicateChartGroupsPostLeaseNotification = ApplyOwnedChartCollectionMutation(
                mutationResult,
                reason);
        }
        catch
        {
            resourceHealthOwner.ForceInvalidate((reason ?? "owned_chart_mutation") + "_failed");
            throw;
        }
        return () => PublishOwnedChartCollectionMutation(
            mutationResult,
            duplicateChartGroupsPostLeaseNotification);
    }

    private void PublishOwnedCollectionChangeNotification(OwnedChartCollectionMutationResult result)
    {
        if (result == null)
        {
            return;
        }
        if (!result.OwnedCollectionChanged)
        {
            result.CatalogRevision = catalogOwnedCollectionOwner.CatalogRevision;
            return;
        }
        if (result.OwnedCollectionChangeNotified)
        {
            return;
        }
        result.CatalogRevision = result.CatalogRevision > 0
            ? result.CatalogRevision
            : catalogOwnedCollectionOwner.CatalogRevision;
        // 内部反映で確定した世代を、lease 解放後に購読者へ公開する。
        raiseCatalogRevisionChanged();
        result.OwnedCollectionChangeNotified = true;
    }

    private static string ToMutationDispatchLogValue(InstalledChartLookupMutation mutation)
    {
        if (mutation == null || !mutation.HasChanges)
        {
            return "none";
        }
        return mutation.RequiresFullInvalidate ? "invalidate" : "delta";
    }

    private static string ToResourceHealthMutationDispatchLogValue(ResourceHealthIndexMutation mutation)
    {
        if (mutation == null || !mutation.HasChanges)
        {
            return "none";
        }
        if (mutation.Invalidate)
        {
            return "invalidate";
        }
        if (mutation.Defer)
        {
            return "defer";
        }
        if (mutation.RebuildFull)
        {
            return "full";
        }
        return mutation.HasDeltaTargets ? "delta" : "none";
    }

    private static string ToInvalidateLogValue(bool invalidated)
    {
        return invalidated ? "invalidate" : "none";
    }

    private InstalledChartLookupMutation BuildInstalledChartLookupMutation(
        OwnedChartCollectionStorageMutation storageMutation,
        IReadOnlyCollection<LibraryFolderPathChange> folderPathChanges)
    {
        var mutation = new InstalledChartLookupMutation();
        if (storageMutation == null)
        {
            return mutation;
        }
        foreach (ChartFile chart in CreateRemovedChartSnapshots(storageMutation))
        {
            if (string.IsNullOrWhiteSpace(chart.Md5))
            {
                mutation.RequiresFullInvalidate = true;
                continue;
            }
            mutation.Removed.Add(CreateInstalledChartLookupMutationEntry(chart));
        }
        foreach (LibraryChartPathChange pathChange in storageMutation.PathChanges)
        {
            ChartFile chart = pathChange.Chart;
            string oldPath = string.IsNullOrWhiteSpace(pathChange.OldPath) ? chart.Path : pathChange.OldPath;
            string newPath = pathChange.NewPath;
            if (string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath))
            {
                mutation.RequiresFullInvalidate = true;
                continue;
            }
            mutation.Moved.Add(new InstalledChartLookupPathMutationEntry(
                oldPath,
                newPath,
                chart.Md5,
                chart.Sha256,
                chart.Kind));
        }
        if ((folderPathChanges?.Count ?? 0) > 0 && storageMutation.PathChanges.Count == 0)
        {
            mutation.RequiresFullInvalidate = true;
        }
        return mutation;
    }

    private InstalledChartLookupMutation BuildInstalledChartLookupUpsertMutation(OwnedChartCollectionStorageMutation storageMutation)
    {
        var mutation = new InstalledChartLookupMutation();
        bool fullLookupInitialized = IsInstalledChartLookupIndexInitializedUnsafe();
        bool primaryLookupInitialized = IsInstalledPrimaryHashLookupInitializedUnsafe();
        bool ownedHashLookupInitialized = catalogOwnedCollectionOwner.IsHashIndexWarm();
        bool playlistResolveLookupInitialized = IsPlaylistLibraryResolveIndexWarmUnsafe();
        if (storageMutation?.AddedCount > 0 != true
            || (!fullLookupInitialized
                && !primaryLookupInitialized
                && !ownedHashLookupInitialized
                && !playlistResolveLookupInitialized))
        {
            return mutation;
        }

        List<ChartFile> addedChartList = [.. storageMutation.AddedCharts.Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.Path))];
        // catalogで実際に置換するexact行だけを旧hashの除去対象にする。
        // FS正規化すると、別表記の追加でも残存ownerの所持数を減らしてしまう。
        var addedBmsPaths = new HashSet<string>(
            addedChartList.Where(chart => chart.Kind == ChartFileKind.Bms).Select(chart => chart.Path),
            StringComparer.Ordinal);
        var addedBmsonPaths = new HashSet<string>(
            addedChartList.Where(chart => chart.Kind == ChartFileKind.Bmson).Select(chart => chart.Path),
            StringComparer.Ordinal);
        var addedPaths = new HashSet<string>(addedBmsPaths, StringComparer.Ordinal);
        addedPaths.UnionWith(addedBmsonPaths);
        if (addedPaths.Count > 0)
        {
            bool existingRefsAvailable = TryCreateOwnedCanonicalChartRefsForPathsUnsafe(
                addedPaths,
                out List<LibraryChartRef> existingRefs);
            if (!existingRefsAvailable)
            {
                mutation.RequiresFullInvalidate = true;
                return mutation;
            }
            foreach (LibraryChartRef existingRef in existingRefs)
            {
                if (existingRef == null || string.IsNullOrWhiteSpace(existingRef.Path))
                {
                    continue;
                }
                string existingPathKey = existingRef.Path;
                if (existingRef.Kind == ChartFileKind.Bms && addedBmsPaths.Contains(existingPathKey)
                    || existingRef.Kind == ChartFileKind.Bmson && addedBmsonPaths.Contains(existingPathKey))
                {
                    mutation.Removed.Add(new InstalledChartLookupMutationEntry(
                        existingRef.Path,
                        existingRef.Md5,
                        existingRef.Sha256,
                        existingRef.Kind == ChartFileKind.Bmson
                            ? ChartFileKind.Bmson
                            : ChartFileKind.Bms));
                }
            }
        }
        foreach (ChartFile chart in addedChartList)
        {
            mutation.Added.Add(new InstalledChartLookupMutationEntry(
                chart.Path,
                chart.Md5,
                chart.Sha256,
                chart.Kind));
        }
        return mutation;
    }

    private bool IsInstalledChartLookupIndexInitializedUnsafe()
    {
        return catalogOwnedCollectionOwner.IsInstalledChartLookupIndexInitialized();
    }

    private bool IsInstalledPrimaryHashLookupInitializedUnsafe()
    {
        return catalogOwnedCollectionOwner.IsInstalledPrimaryHashLookupInitialized();
    }

    private bool IsPlaylistLibraryResolveIndexWarmUnsafe()
    {
        return catalogOwnedCollectionOwner.IsPlaylistLibraryResolveIndexWarm();
    }

    /// <summary>
    /// installed chart directory lookup が build を強制せず初期化済みかを返します。
    /// </summary>
    internal bool IsInstalledChartLookupIndexInitializedForDiagnostics()
    {
        return IsInstalledChartLookupIndexInitializedUnsafe();
    }

    /// <summary>
    /// installed primary hash lookup が build を強制せず初期化済みかを返します。
    /// </summary>
    internal bool IsInstalledPrimaryHashLookupInitializedForDiagnostics()
    {
        return IsInstalledPrimaryHashLookupInitializedUnsafe();
    }

    private static InstalledChartLookupMutationEntry CreateInstalledChartLookupMutationEntry(ChartFile chart)
    {
        return new InstalledChartLookupMutationEntry(
            chart?.Path,
            chart?.Md5,
            chart?.Sha256,
            chart?.Kind ?? ChartFileKind.Bms);
    }

    private static InstalledChartLookupMutation BuildInstalledChartLookupDigestMutation(IEnumerable<LibraryChartDigestChange> digestChanges)
    {
        var mutation = new InstalledChartLookupMutation();
        foreach (LibraryChartDigestChange digestChange in digestChanges ?? [])
        {
            if (digestChange?.HasDigestChange != true)
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(digestChange.Path))
            {
                throw new InvalidOperationException("Owned chart digest changes require a current owner path.");
            }
            ChartFileKind kind = digestChange.Kind == ChartFileKind.Bmson
                ? ChartFileKind.Bmson
                : ChartFileKind.Bms;
            mutation.Removed.Add(new InstalledChartLookupMutationEntry(
                digestChange.Path,
                digestChange.OldMd5,
                digestChange.OldSha256,
                kind));
            mutation.Added.Add(new InstalledChartLookupMutationEntry(
                digestChange.Path,
                digestChange.NewMd5,
                digestChange.NewSha256,
                kind));
        }
        return mutation;
    }

    private void ApplyInstalledChartLookupMutation(
        InstalledChartLookupMutation mutation,
        string reason,
        Action<string> logOverride = null)
    {
        if (mutation == null || !mutation.HasChanges)
        {
            return;
        }
        IReadOnlyList<string> logMessages;
        lock (ownedInputSnapshotGate)
        {
            logMessages = catalogOwnedCollectionOwner.ApplyInstalledChartLookupMutation(
                mutation,
                reason);
        }
        foreach (string logMessage in logMessages)
        {
            (logOverride ?? LogInstallPerformance)(logMessage);
        }
    }

    /// <summary>
    /// storage rows、owned collection、resource input の現在 version を一つの freshness token として取得します。
    /// </summary>
    internal ResourceHealthIndexCurrentVersion GetCurrentResourceHealthIndexVersion()
    {
        return new ResourceHealthIndexCurrentVersion(
            resourceHealthOwner.CurrentInputVersion);
    }

    /// <summary>
    /// resource health snapshot を取得します。cold 時は initialized-min と storage の reader 境界で構築し、
    /// catalog writer と並行して未確定の空 health view を公開しないようにします。
    /// </summary>
    /// <param name="reason">snapshot を構築する理由。</param>
    internal ResourceHealthIndexSnapshot GetResourceHealthIndexSnapshot(string reason)
    {
        ResourceHealthIndexSnapshot currentSnapshot = resourceHealthOwner.TryGetCurrentSnapshot();
        if (currentSnapshot != ResourceHealthIndexSnapshot.Empty)
        {
            return currentSnapshot;
        }
        using IDisposable readScope = EnterFolderMoveReadScope();
        return resourceHealthOwner.EnsureCurrent(
            reason,
            createFullOwnedResourceMaintenanceTargetSet(reason),
            GetCurrentResourceHealthIndexVersion());
    }

    private ResourceHealthIndexDispatchResult DispatchResourceHealthIndexMutation(
        ResourceHealthIndexMutation mutation,
        string reason)
    {
        return resourceHealthOwner.Apply(
            mutation?.ToFacts(),
            reason,
            GetCurrentResourceHealthIndexVersion(),
            createFullOwnedResourceMaintenanceTargetSet);
    }

    /// <summary>
    /// 確定済み maintenance target を canonical writer と共通 semantic 反映へ渡し、
    /// lease 解放後に実行する公開 action を組み立てます。
    /// 明示された保留項目は所持分の必要なDB保存が成功してから同じentryへ反映します。保留だけならDB確定を必要とせず、所持全体のdispatchへ追加しません。
    /// 文字コード操作の区分は、保留へ文字コード変更として反映し（元配置の健康度も置き換える）、保存の失敗では例外を返す前に失敗記録を一回公開します。他の区分の失敗時の扱いは変えません。
    /// </summary>
    internal MaintenanceWorkflowResult ApplyCatalogMaintenanceCore(
        ResourceMaintenanceTargetSet maintenanceTargets,
        MaintenanceEvaluationKind kind,
        Action<MaintenanceWorkflowProgress> progressReporter,
        CancellationToken cancellationToken,
        ResourceHealthIndexUpdateMode resourceHealthIndexUpdateMode,
        string resourceHealthMutationReason,
        out List<ChartFile> currentMaintenanceTargetCharts,
        out Action postCommitEffect,
        Action<Action> postLeaseNotificationObserver = null,
        IReadOnlyList<PackageChartEntry> pendingEntries = null,
        MaintenanceReadFailureCollector readFailures = null,
        IReadOnlySet<string> resourceScanPaths = null,
        string assignedEncoding = null)
    {
        postCommitEffect = null;
        CatalogWriteFailureFact deferredFailureFact = null;
        Action catalogPostCommitEffects = null;
        bool encodingOperation = kind is MaintenanceEvaluationKind.EncodingAssignment or MaintenanceEvaluationKind.EncodingRedetection;
        CatalogMaintenanceOperationReceipt receipt;
        try
        {
            receipt = catalogMaintenanceOwner.ApplyMaintenance(
                maintenanceTargets,
                kind,
                progressReporter,
                cancellationToken,
                resourceHealthIndexUpdateMode,
                resourceHealthMutationReason,
                captureFailureFact: fact => deferredFailureFact = fact,
                postCommitEffectsObserver: action => catalogPostCommitEffects = action,
                selectedPendingPaths: (pendingEntries ?? []).Where(entry => entry.Chart.Token == null)
                    .Select(entry => entry.Chart.Path).ToHashSet(StringComparer.Ordinal),
                readFailures: readFailures,
                resourceScanPaths: resourceScanPaths,
                assignedEncoding: assignedEncoding);
        }
        catch when (encodingOperation)
        {
            // 文字コード操作の保存失敗は、LR2同期の状態の段階表示とログへ届くよう、例外を返す前に失敗記録を一回公開します。
            // 正常終了時の公開へは到達しないため、ここで公開しても二重になりません。他の区分の失敗時の扱いは変えません。
            catalogMutationOwner.PublishCatalogWriteFailureFactBestEffort(deferredFailureFact);
            throw;
        }
        MaintenanceWorkflowResult workflowResult;
        currentMaintenanceTargetCharts = [.. maintenanceTargets.Charts];
        // 所持分の保存が成功した後に、評価済みの保留項目だけを反映します。文字コード操作は元配置の健康度も新しい値へ置き換えます。
        if (encodingOperation)
        {
            ApplyPendingEncoding(pendingEntries, receipt.WorkflowResult.EvaluatedPendingCharts);
        }
        else
        {
            ApplyPendingResourceHealth(pendingEntries, receipt.WorkflowResult.EvaluatedPendingCharts);
        }
        resourceHealthMutationReason = receipt.Reason;
        ResourceHealthIndexMutation resourceHealthMutation;
        Action duplicateChartGroupsPostLeaseNotification;
        OwnedChartCollectionMutationResult mutationResult = ApplyCatalogMaintenanceMutation(
            receipt,
            out workflowResult,
            out resourceHealthMutation,
            out duplicateChartGroupsPostLeaseNotification,
            warningPresentationChanged: encodingOperation);
        postCommitEffect = () =>
        {
            TryInvokePostLeaseNotification(
                () => catalogMutationOwner.PublishCatalogWriteFailureFactBestEffort(deferredFailureFact),
                "catalog_maintenance_failure_fact_publication_failed");
            TryInvokePostLeaseNotification(
                catalogPostCommitEffects,
                "catalog_maintenance_property_notification_failed");
            TryInvokePostLeaseNotification(
                () =>
                {
                    PublishOwnedChartCollectionMutation(
                        mutationResult,
                        duplicateChartGroupsPostLeaseNotification);
                },
                "catalog_maintenance_publication_failed");
            ResourceHealthIndexDispatchResult resourceHealthDispatch =
                mutationResult.ResourceHealthDispatchResult ?? new ResourceHealthIndexDispatchResult();
            bool resourceHealthIndexDeferred = resourceHealthDispatch.Deferred;
            workflowResult.ResourceHealthIndexMs = resourceHealthMutation.HasChanges
                && !resourceHealthIndexDeferred
                ? resourceHealthDispatch.IndexMs
                : 0L;
            workflowResult.WarningReapplyTargets = 0;
            workflowResult.WarningChangedCount = 0;
            LogAndReturnMaintenanceWorkflowResult(
                workflowResult,
                resourceHealthDispatch.Snapshot ?? ResourceHealthIndexSnapshot.Empty,
                resourceHealthDispatch.DeltaApplied,
                resourceHealthIndexDeferred,
                resourceHealthDispatch.FullRebuilt);
        };
        postLeaseNotificationObserver?.Invoke(postCommitEffect);
        return workflowResult;
    }

    /// <summary>
    /// 呼び出し側が保持する file-mutation reservation 内で subset maintenance を適用し、
    /// 外部公開だけを lease 解放後の observer へ遅延します。
    /// </summary>
    /// <param name="resourceScanPaths"><paramref name="charts"/> のうち <paramref name="kind"/> に関わらずリソーススキャンで評価する所持譜面の経路。導入で追加した譜面（新規解析）と導入先の既存譜面（リソーススキャン）を、一回の保存・反映・公開で扱う場合に渡します。</param>
    /// <param name="progressWriter">実際の評価対象数と完了数を導入操作へ渡す任意の通知先。</param>
    internal MaintenanceWorkflowResult ApplyCatalogMaintenanceUnderExistingReservation(
        IEnumerable<ChartFile> charts,
        MaintenanceEvaluationKind kind,
        string resourceHealthMutationReason,
        Action<Action> postLeaseNotificationObserver,
        MaintenanceReadFailureCollector readFailures = null,
        IReadOnlySet<string> resourceScanPaths = null,
        IPackageInstallProgressWriter progressWriter = null)
    {
        if (charts == null)
        {
            return new MaintenanceWorkflowResult();
        }
        ResourceMaintenanceTargetSet maintenanceTargets = CreateResourceMaintenanceTargetSet(charts);
        return ApplyCatalogMaintenanceCore(
            maintenanceTargets,
            kind,
            progressReporter: CreateInstallMaintenanceProgressReporter(progressWriter),
            cancellationToken: CancellationToken.None,
            resourceHealthIndexUpdateMode: ResourceHealthIndexUpdateMode.DeltaOnUpdates,
            resourceHealthMutationReason,
            out _,
            out Action postCommitEffect,
            postLeaseNotificationObserver,
            readFailures: readFailures,
            resourceScanPaths: resourceScanPaths);
    }

    /// <summary>並列評価の通知を評価済み件数順に渡し、評価後の保存を同じ導入行の反映工程に切り替えます。</summary>
    private static Action<MaintenanceWorkflowProgress> CreateInstallMaintenanceProgressReporter(
        IPackageInstallProgressWriter progressWriter)
    {
        if (progressWriter == null)
        {
            return null;
        }

        object gate = new object();
        int publishedCount = -1;
        return progress =>
        {
            // 保存後の完了通知は予約解放後に届き、別の工程が既に進んでいます。
            if (progress.IsCompleted || progress.IsCanceled)
            {
                return;
            }
            lock (gate)
            {
                if (progress.ProcessedCount <= publishedCount)
                {
                    return;
                }
                publishedCount = progress.ProcessedCount;
                progressWriter.TryWrite(new(
                    PackageInstallProgressKind.Rescan,
                    progress.CurrentPath ?? string.Empty,
                    publishedCount,
                    progress.TotalCount));
                if (publishedCount == progress.TotalCount)
                {
                    progressWriter.TryWrite(new(PackageInstallProgressKind.Apply, string.Empty, 0, 0));
                }
            }
        };
    }

    /// <summary>排他解放後の任意通知を公開し、通知・診断先の失敗を確定結果や残る公開へ伝播させません。</summary>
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
        catch (Exception exception)
        {
            try
            {
                NLogWrapper.FileLogger?.Warn(exception, diagnostic);
            }
            catch (Exception)
            {
                // 診断先の失敗で、既存の通知列の後続を止めません。
            }
        }
    }

    /// <summary>
    /// maintenance の確定結果へ resource index の反映状態を記録し、診断ログを出力します。
    /// 結果の意味付けと公開用 deferred action はこの owner 内で完了させます。
    /// </summary>
    private MaintenanceWorkflowResult LogAndReturnMaintenanceWorkflowResult(
        MaintenanceWorkflowResult workflowResult,
        ResourceHealthIndexSnapshot resourceHealthSnapshot,
        bool resourceHealthDeltaApplied,
        bool resourceHealthIndexDeferred,
        bool resourceHealthIndexFullRebuilt)
    {
        workflowResult.ResourceHealthIndexDeltaApplied = resourceHealthDeltaApplied;
        workflowResult.ResourceHealthIndexDeferred = resourceHealthIndexDeferred;
        workflowResult.ResourceHealthIndexFullRebuilt = resourceHealthIndexFullRebuilt;
        if (workflowResult.CheckedFileCount > 0
            || workflowResult.BmsonReparsedCount > 0
            || workflowResult.BmsonReparseFailedCount > 0
            || workflowResult.BmsonResourceReferenceReusedCount > 0
            || resourceHealthSnapshot.TargetCount > 0)
        {
            logInstallPerformance("maintenance_update checked=" + workflowResult.CheckedFileCount
                + " bmsResourceTargets=" + workflowResult.BmsResourceTargetCount
                + " bmsonResourceTargets=" + workflowResult.BmsonResourceTargetCount
                + " healthTargetCount=" + workflowResult.HealthTargetCount
                + " healthDegree=" + workflowResult.HealthDegree
                + " readerDegree=" + workflowResult.ReaderDegree
                + " readQueueCapacity=" + workflowResult.ReadQueueCapacity
                + " computedQueueCapacity=" + workflowResult.ComputedQueueCapacity
                + " forceTargets=" + workflowResult.ForceTargetCount
                + " missingInfoTargets=" + workflowResult.MissingInfoTargetCount
                + " missingEncodingTargets=" + workflowResult.MissingEncodingTargetCount
                + " bmsonMissingFreshRefs=" + workflowResult.BmsonMissingFreshResourceReferenceCount
                + " healthMs=" + workflowResult.HealthMs
                + " encodingMs=" + workflowResult.EncodingMs
                + " bmsonRefreshMs=" + workflowResult.BmsonRefreshMs
                + " healthCacheHit=" + workflowResult.HealthCacheHitCount
                + " healthFileExistsFallback=" + workflowResult.HealthFileExistsFallbackCount
                + " healthFileExistsFallbackAudio=" + workflowResult.HealthAudioFileExistsFallbackCount
                + " healthFileExistsFallbackImage=" + workflowResult.HealthImageFileExistsFallbackCount
                + " healthFileExistsFallbackMovie=" + workflowResult.HealthMovieFileExistsFallbackCount
                + " healthFileExistsFallbackOptionalImage=" + workflowResult.HealthOptionalImageFileExistsFallbackCount
                + " maintenanceUpserted=" + workflowResult.MaintenanceInfoUpsertCount
                + " maintenanceUnchanged=" + workflowResult.MaintenanceInfoUnchangedCount
                + " bmsonReparsed=" + workflowResult.BmsonReparsedCount
                + " bmsonReparseFailed=" + workflowResult.BmsonReparseFailedCount
                + " bmsonResourceRefsReused=" + workflowResult.BmsonResourceReferenceReusedCount
                + " songReloaded=" + workflowResult.ReloadedSongCount
                + " readMs=" + workflowResult.ReadMs
                + " digestMs=" + workflowResult.DigestMs
                + " computeMs=" + workflowResult.ComputeMs
                + " commitMs=" + workflowResult.CommitMs
                + " resourceHealthIndexMs=" + workflowResult.ResourceHealthIndexMs
                + " resourceHealthIndexMode=" + (resourceHealthIndexDeferred
                    ? "deferred"
                    : (resourceHealthDeltaApplied
                        ? "delta"
                        : (resourceHealthIndexFullRebuilt ? "full" : "current")))
                + " warningReapplyTargets=" + workflowResult.WarningReapplyTargets
                + " warningChanged=" + workflowResult.WarningChangedCount
                + " canceled=" + workflowResult.Canceled.ToString().ToLowerInvariant()
                + " elapsedMs=" + workflowResult.TotalMs);
        }
        return workflowResult;
    }

    /// <summary>
    /// 取得済みのfile mutation lease内でcatalog/package factsを適用します。
    /// 呼出元はそのleaseが発行したcapabilityを渡す必要があります。
    /// </summary>
    private FileDbMutationCommitResult CommitCatalogSessionChanges(
        LibraryCatalogMutationFacts catalogFacts,
        LibraryPackageReferenceFacts packageReferenceFacts,
        string reason,
        LibraryFileMutationCapability mutationCapability,
        Action<Action> postLeaseNotificationObserver,
        ref LibraryMutationSessionApplyCounts applyCounts,
        LibraryStorageRowPathNotificationPolicy storageRowPathNotificationPolicy = LibraryStorageRowPathNotificationPolicy.Notify,
        IReadOnlyList<LibraryInstallDestinationChange> folderChanges = null)
    {
        ArgumentNullException.ThrowIfNull(mutationCapability);
        ArgumentNullException.ThrowIfNull(postLeaseNotificationObserver);

        bool durableCommit = false;
        try
        {
            packageReferenceFacts = packageLifecycleOwner.CaptureCommittedPackagePaths(
                packageReferenceFacts, catalogFacts?.ChartPathChanges);
            ApplyLibraryMutationFactsCore(
                catalogFacts,
                packageReferenceFacts,
                reason,
                onDurableCommit: () => durableCommit = true,
                mutationCapability: mutationCapability,
                postLeaseNotificationObserver: postLeaseNotificationObserver,
                applyCounts: ref applyCounts,
                storageRowPathNotificationPolicy: storageRowPathNotificationPolicy,
                folderChanges: folderChanges);
            return FileDbMutationCommitResult.Durable();
        }
        catch (Exception exception)
        {
            return durableCommit
                ? FileDbMutationCommitResult.Durable(durableFailure: exception)
                : FileDbMutationCommitResult.Failed(exception);
        }
    }

    private void ApplyLibraryMutationFactsCore(
        LibraryCatalogMutationFacts catalogFacts,
        LibraryPackageReferenceFacts packageReferenceFacts,
        string performanceLogContext,
        Action onDurableCommit,
        LibraryFileMutationCapability mutationCapability,
        Action<Action> postLeaseNotificationObserver,
        ref LibraryMutationSessionApplyCounts applyCounts,
        LibraryStorageRowPathNotificationPolicy storageRowPathNotificationPolicy,
        IReadOnlyList<LibraryInstallDestinationChange> folderChanges)
    {
        const string defaultReason = "library_delta";
        bool collectPerformanceLog = !string.IsNullOrWhiteSpace(performanceLogContext);
        Stopwatch totalStopwatch = collectPerformanceLog ? Stopwatch.StartNew() : null;
        var timings = new LibraryMutationApplyTimings();
        ResourceHealthIndexOwner.ResourceHealthInputMutation resourceHealthMutation = null;
        OwnedChartCollectionMutationResult mutationResult = null;
        CatalogMutationReceipt catalogReceipt = null;
        bool catalogMutationExpected = false;
        bool catalogMutationCommitted = false;
        ArgumentNullException.ThrowIfNull(postLeaseNotificationObserver);
        ArgumentNullException.ThrowIfNull(mutationCapability);
        try
        {
            Stopwatch resourceHealthBeginStopwatch = collectPerformanceLog ? Stopwatch.StartNew() : null;
            resourceHealthMutation = resourceHealthOwner.BeginInputMutation();
            timings.ResourceHealthBeginMs = StopPerformanceStepStopwatch(resourceHealthBeginStopwatch);
            try
            {
                Stopwatch buildMutationStopwatch = collectPerformanceLog ? Stopwatch.StartNew() : null;
                mutationResult = BuildOwnedChartCollectionMutationResult(
                    catalogFacts,
                    packageReferenceFacts,
                    storageRowPathNotificationPolicy,
                    resourceHealthMutation.BaseInputVersion,
                    resourceHealthIndexCurrentAtBase: resourceHealthMutation.BaseIndexCurrent);
                mutationResult.FolderChanges = folderChanges ?? [];
                timings.BuildMutationMs = StopPerformanceStepStopwatch(buildMutationStopwatch);
                lock (catalogOwnedCollectionOwner.Gate)
                {
                    foreach (OwnedChartRemoveRequest request in mutationResult.StorageMutation.RemoveRequests)
                    {
                        ChartFile current = catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(request.CreateChartSnapshot()));
                        if (current?.Token != null)
                        {
                            mutationResult.DeletedTokens.Add(current.Token);
                        }
                    }
                }


                using (mutationResult?.ResourceHealthIndexInvalidated == true
                    ? resourceHealthOwner.SuppressInvalidation()
                    : null)
                {
                    Stopwatch stateApplyStopwatch = collectPerformanceLog ? Stopwatch.StartNew() : null;
                    catalogMutationExpected = catalogFacts?.HasChanges == true
                        || mutationResult?.StorageMutation?.RemoveRequests?.Count > 0;
                    applyCounts = applyCounts with { CatalogApplyCount = applyCounts.CatalogApplyCount + 1 };
                    catalogReceipt = catalogMutationOwner.ApplyCatalogMutation(
                        catalogFacts,
                        () =>
                        {
                            catalogMutationCommitted = true;
                            onDurableCommit?.Invoke();
                        });
                    applyCounts = applyCounts with
                    {
                        FolderDbTargetRows = applyCounts.FolderDbTargetRows + (catalogReceipt?.FolderDbTargetRows ?? 0),
                        FolderDbFullScanCount = applyCounts.FolderDbFullScanCount + (catalogReceipt?.FolderDbFullScanCount ?? 0)
                    };
                    ApplyCatalogMutationReceiptProjection(mutationResult, catalogReceipt);
                    timings.StateApplyMs = StopPerformanceStepStopwatch(stateApplyStopwatch);
                    if (catalogReceipt?.Applied == true)
                    {
                        timings.StateFolderDbMs = catalogReceipt.FolderDbMs;
                        timings.StatePathMemoryApplyMs = catalogReceipt.LiveApplyMs;
                        timings.StateBmsPathDbMs = catalogReceipt.BmsPathDbMs;
                        timings.StateBmsonPathDbMs = catalogReceipt.BmsonPathDbMs;
                        timings.StateBmsRemovalDbMs = catalogReceipt.BmsRemovalDbMs;
                        timings.StateBmsonRemovalDbMs = catalogReceipt.BmsonRemovalDbMs;
                    }
                }

                Stopwatch residualApplyStopwatch = collectPerformanceLog ? Stopwatch.StartNew() : null;
                applyCounts = applyCounts with { PackageReferenceApplyCount = applyCounts.PackageReferenceApplyCount + 1 };
                BmsLibraryStateApplyResult residualStateApplyResult = packageLifecycleOwner.ApplyPackageReferenceFacts(
                    packageReferenceFacts,
                    catalogReceipt?.RemovedCharts,
                    catalogReceipt?.PathFacts);
                timings.StateApplyMs += StopPerformanceStepStopwatch(residualApplyStopwatch);
                timings.StatePackageApplyMs = residualStateApplyResult?.PackageApplyMs ?? 0;
                mutationResult.PackagePathsPublication = residualStateApplyResult?.PublishPackagePaths;
            }
            finally
            {
                Stopwatch resourceHealthDisposeStopwatch = collectPerformanceLog ? Stopwatch.StartNew() : null;
                resourceHealthMutation.Dispose();
                timings.ResourceHealthDisposeMs = StopPerformanceStepStopwatch(resourceHealthDisposeStopwatch);
            }

            mutationResult.ResourceHealthMutation.DeltaTargetResourceHealthInputVersion ??= resourceHealthMutation.TargetInputVersion;
            if (mutationResult.ResourceHealthMutation.DeltaTargetResourceHealthInputVersion.Value < 0)
            {
                mutationResult.ResourceHealthMutation.Invalidate = true;
            }
            Stopwatch lr2NormalFolderSyncStopwatch = collectPerformanceLog ? Stopwatch.StartNew() : null;
            applyCounts = applyCounts with { Lr2SyncCount = applyCounts.Lr2SyncCount + 1 };
            lr2SynchronizationOwner.SyncLr2NormalFoldersForCatalogMutation(
                CreateLr2NormalFolderCatalogMutationReceipt(
                    catalogReceipt,
                    mutationResult.CatalogRevision),
                performanceLogContext ?? defaultReason,
                mutationCapability);
            timings.Lr2NormalFolderSyncMs = StopPerformanceStepStopwatch(lr2NormalFolderSyncStopwatch);
            Stopwatch dispatchStopwatch = collectPerformanceLog ? Stopwatch.StartNew() : null;
            Action duplicateChartGroupsPostLeaseNotification = ApplyOwnedChartCollectionMutation(
                mutationResult,
                defaultReason);
            timings.DispatchMs = StopPerformanceStepStopwatch(dispatchStopwatch);

            Action publishNotifications = () =>
            {
                Stopwatch publishNotificationStopwatch = collectPerformanceLog ? Stopwatch.StartNew() : null;
                TryInvokePostLeaseNotification(() =>
                {
                    PublishOwnedChartCollectionMutation(
                        mutationResult,
                        duplicateChartGroupsPostLeaseNotification);
                }, "library_mutation_parent_folder_notification_failed");
                timings.PublishNotificationMs = StopPerformanceStepStopwatch(publishNotificationStopwatch);
                if (collectPerformanceLog)
                {
                    timings.ElapsedMs = StopPerformanceStepStopwatch(totalStopwatch);
                    TryInvokePostLeaseNotification(
                        () => LogInstallPerformance("library_mutation_facts_apply context=" + performanceLogContext
                            + " unregisterCharts=" + (catalogFacts?.ChartRemoveRequests?.Count ?? 0)
                            + " pathChanges=" + (catalogFacts?.ChartPathChanges?.Count ?? 0)
                            + " folderPathChanges=" + (catalogFacts?.FolderPathChanges?.Count ?? 0)
                            + " installDestinations=" + (packageReferenceFacts?.InstallDestinationChanges?.Count ?? 0)
                            + " installedPackagePaths=" + (packageReferenceFacts?.InstalledPackagePathChanges?.Count ?? 0)
                            + " resourceHealthBeginMs=" + timings.ResourceHealthBeginMs
                            + " buildMutationMs=" + timings.BuildMutationMs
                            + " publishNotificationMs=" + timings.PublishNotificationMs
                            + " stateApplyMs=" + timings.StateApplyMs
                            + " stateFolderDbMs=" + timings.StateFolderDbMs
                            + " statePathMemoryApplyMs=" + timings.StatePathMemoryApplyMs
                            + " stateBmsPathDbMs=" + timings.StateBmsPathDbMs
                            + " stateBmsonPathDbMs=" + timings.StateBmsonPathDbMs
                            + " stateBmsRemovalDbMs=" + timings.StateBmsRemovalDbMs
                            + " stateBmsonRemovalDbMs=" + timings.StateBmsonRemovalDbMs
                            + " statePackageApplyMs=" + timings.StatePackageApplyMs
                            + " resourceHealthDisposeMs=" + timings.ResourceHealthDisposeMs
                            + " lr2NormalFolderSyncMs=" + timings.Lr2NormalFolderSyncMs
                            + " dispatchMs=" + timings.DispatchMs
                            + " elapsedMs=" + timings.ElapsedMs),
                        "library_mutation_performance_log_failed");
                }
            };
            postLeaseNotificationObserver(publishNotifications);
            applyCounts = applyCounts with { RequiredPublicationCount = applyCounts.RequiredPublicationCount + 1 };
        }
        catch
        {
            if (catalogMutationExpected && !catalogMutationCommitted)
            {
                resourceHealthOwner.RebaseAfterInputMutation(
                    resourceHealthMutation,
                    GetCurrentResourceHealthIndexVersion());
            }
            if (mutationResult?.ShouldDispatchInstalledLookup == true)
            {
                InvalidateInstalledDirectoryIndex();
            }
            if (mutationResult?.ParentFolderInvalidated == true)
            {
                InvalidateParentFolderListCache();
            }
            if (mutationResult?.DuplicateCacheInvalidated == true)
            {
                InvalidateDuplicateChartGroupsCache();
            }
            if (HasOwnedHashSetChanges(mutationResult))
            {
                catalogOwnedCollectionOwner.InvalidateHashIndexSnapshot();
            }
            if (mutationResult?.OwnedCollectionChanged == true)
            {
                catalogOwnedCollectionOwner.InvalidatePlaylistLibraryResolveIndexSnapshot();
            }
            if (mutationResult?.ResourceHealthMutation.HasChanges == true
                && !(catalogMutationExpected && !catalogMutationCommitted))
            {
                resourceHealthOwner.ForceInvalidate("library_delta_failed");
            }
            if (mutationResult?.InstallDestinationRuntimeStateMutation.HasChanges == true)
            {
                installDestinationStateOwner.PruneToCurrentOwnedCharts();
            }
            InvalidateOwnedChartCollection();
            if (mutationResult != null)
            {
                ClearNormalLibraryRefreshNotification(mutationResult);
            }
            throw;
        }
    }

    private void ApplyCatalogMutationReceiptProjection(
        OwnedChartCollectionMutationResult mutationResult,
        CatalogMutationReceipt receipt)
    {
        if (mutationResult == null || receipt?.Applied != true)
        {
            return;
        }

        mutationResult.PresentationChangedCharts.AddRange(receipt.Commit?.Changes.Where(change => change.After != null).Select(change => change.After) ?? []);
        mutationResult.AddedCount = receipt.AddedCharts.Count;
        mutationResult.RemovedCount = receipt.RemovedCharts.Count;
        mutationResult.MovedCount = receipt.MovedCharts.Count;
        bool hasCatalogFacts = receipt.AddedCharts.Count > 0
            || receipt.RemovedCharts.Count > 0
            || receipt.MovedCharts.Count > 0;
        mutationResult.CatalogRevision = receipt.CatalogRevision;
        mutationResult.OwnedCollectionChanged |= hasCatalogFacts;
        mutationResult.DuplicateCacheInvalidated |= receipt.AddedCharts.Count > 0
            || receipt.RemovedCharts.Count > 0;
        mutationResult.WarningPresentationChanged |= mutationResult.OwnedCollectionChanged;
    }


    private void PublishNormalLibraryRefreshNotification(OwnedChartCollectionMutationResult result)
    {
        if (result == null)
        {
            return;
        }
        IReadOnlyList<ChartFile> installDestinationChangedCharts = result.InstallDestinationChangedCharts ?? [];
        LibraryChartRefreshEffects effects = CreateLibraryChartRefreshEffects(result, installDestinationChangedCharts);
        if (effects == LibraryChartRefreshEffects.None && result.FolderChanges.Count == 0)
        {
            return;
        }
        int catalogRevision = result.CatalogRevision > 0 ? result.CatalogRevision : catalogOwnedCollectionOwner.CatalogRevision;
        int version = normalLibraryRefreshPublisher.Publish(new NormalLibraryRefreshPublishRequest
        {
            CatalogRevision = catalogRevision,
            Effects = effects,
            FolderChanges = result.FolderChanges,
            InstallDestinationChangedCharts = installDestinationChangedCharts,

            ResetsPriorNotifications = false,

            ChangedCharts = [],
            InstalledChartChanges = result.InstalledChartChanges,
            DeletedTokens = result.DeletedTokens,
            ChangedDetailMd5s = result.ChangedDetailMd5s,
            ChangedDetailSha256s = result.ChangedDetailSha256s
        });
        result.NormalLibraryRefreshNotificationVersion = version;
    }

    private IReadOnlyList<ChartFile> CaptureChangedCurrentCharts(OwnedChartCollectionMutationResult result)
    {
        IEnumerable<ChartFile> captured = result.StorageMutation.AddedCharts
            .Concat(result.ResourceHealthMutation.UpdatedTargets)
            .Concat(result.InstallDestinationChangedCharts).Concat(result.PresentationChangedCharts);
        return [.. captured.Where(chart => chart?.Token != null).GroupBy(chart => chart.Token).Select(group => group.Last())];
    }

    private static LibraryChartRefreshEffects CreateLibraryChartRefreshEffects(
        OwnedChartCollectionMutationResult result,
        IReadOnlyList<ChartFile> installDestinationChangedCharts)
    {
        LibraryChartRefreshEffects effects = LibraryChartRefreshEffects.None;
        if (result?.OwnedCollectionChanged == true)
        {
            effects |= LibraryChartRefreshEffects.SourceChanged;
        }
        if ((installDestinationChangedCharts?.Count ?? 0) > 0
            || result?.InstallDestinationRuntimeStateMutation?.PruneToCurrentOwnedCharts == true)
        {
            effects |= LibraryChartRefreshEffects.InstallDestinationOverlayChanged;
        }
        if (result?.WarningPresentationChanged == true)
        {
            effects |= LibraryChartRefreshEffects.WarningPresentationChanged;
        }
        if (result?.MaintenancePresentationChanged == true)
        {
            effects |= LibraryChartRefreshEffects.MaintenancePresentationChanged;
        }
        return effects;
    }

    private void PublishNormalLibraryRefreshResetNotification(bool notifiesBmsFiles, bool notifiesBmsonSongs)
    {
        raiseNormalLibraryRefreshVersionChanged();
    }

    /// <summary>
    /// 外部 replacement が確定した storage rows を facade の refresh 通知へ反映します。
    /// </summary>
    /// <param name="notifiesBmsFiles">BMS rows の変更を通知する場合は true。</param>
    /// <param name="notifiesBmsonSongs">BMSON rows の変更を通知する場合は true。</param>
    internal void PublishExternalReplacementNormalLibraryRefreshNotification(bool notifiesBmsFiles, bool notifiesBmsonSongs)
    {
        PublishNormalLibraryRefreshResetNotification(notifiesBmsFiles, notifiesBmsonSongs);
    }

    private void ClearNormalLibraryRefreshNotification(OwnedChartCollectionMutationResult result)
    {
        if (result == null || result.NormalLibraryRefreshNotificationVersion <= 0)
        {
            return;
        }
        normalLibraryRefreshPublisher.ClearLegacyNotification(result.NormalLibraryRefreshNotificationVersion);
    }

    private void RaiseNormalLibraryRefreshNotificationVersionChanged(OwnedChartCollectionMutationResult result)
    {
        if (result?.NormalLibraryRefreshNotificationVersion > 0)
        {
            raiseNormalLibraryRefreshVersionChanged();
        }
    }

    private bool InvalidateDuplicateChartGroupsCache(bool publishNotification = true)
    {
        return invalidateDuplicateChartGroupsCache(publishNotification);
    }

    private void InvalidateParentFolderListCache()
    {
        invalidateParentFolderListCache();
    }

    private void NotifyParentFolderListCacheChanged()
    {
        notifyParentFolderListCacheChanged();
    }

    private void InvalidateParentFolderListCacheAndNotify()
    {
        InvalidateParentFolderListCache();
        NotifyParentFolderListCacheChanged();
    }

    private Lr2NormalFolderCatalogMutationReceipt CreateLr2NormalFolderCatalogMutationReceipt(
        CatalogInstalledTargetUpsertReceipt receipt,
        int catalogRevision)
    {
        return createInstalledTargetLr2NormalFolderMutationReceipt(receipt, catalogRevision);
    }

    private Lr2NormalFolderCatalogMutationReceipt CreateLr2NormalFolderCatalogMutationReceipt(
        CatalogMutationReceipt receipt,
        int catalogRevision)
    {
        return createCatalogLr2NormalFolderMutationReceipt(receipt, catalogRevision);
    }

    private bool TryCreateOwnedCanonicalChartRefsForPathsUnsafe(
        IEnumerable<string> paths,
        out List<LibraryChartRef> chartRefs)
    {
        lock (catalogOwnedCollectionOwner.Gate)
        {
            chartRefs = catalogOwnedCollectionOwner.Collection.CreateLibraryChartRefsForCanonicalPaths(paths);
            return true;
        }
    }

    /// <summary>
    /// operation-scoped install session が集約した storage target と pending install row mutation を
    /// 一つの durable apply として適用します。
    /// </summary>
    /// <param name="addedTargets">全成功 package の exact identity 規則で正規化済み target。</param>
    /// <param name="installPathsToDelete">同じ transaction で削除する pending install row path。</param>
    /// <param name="installRowsToUpsert">同じ transaction で upsert する pending install row。</param>
    /// <param name="lookupReason">reverse lookup / publication の診断理由。</param>
    /// <param name="mutationCapability">outer file mutation lease の capability。</param>
    /// <param name="postLeaseNotificationObserver">lease 解放後に行う公開 action の collector。</param>
    /// <param name="applyCounts">実際に試行した owner 反映回数の集約先。</param>
    /// <returns>durable point と required internal apply failure を表す commit result。</returns>
    private FileDbMutationCommitResult CommitInstalledSessionChanges(
        ChartStorageTargetSet addedTargets,
        IEnumerable<string> installPathsToDelete,
        IEnumerable<ChartPackage> installRowsToUpsert,
        string lookupReason,
        LibraryFileMutationCapability mutationCapability,
        Action<Action> postLeaseNotificationObserver,
        ref LibraryMutationSessionApplyCounts applyCounts, IReadOnlyList<ChartFile> textChanges = null)
    {
        ArgumentNullException.ThrowIfNull(mutationCapability);
        ArgumentNullException.ThrowIfNull(postLeaseNotificationObserver);
        mutationCapability.Validate(lr2SynchronizationOwner.OperationAdmission);
        addedTargets ??= ChartStorageTargetSet.FromInstalledCharts([]);
        List<string> installPaths = [.. (installPathsToDelete ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.Ordinal)];
        List<ChartPackage> installRows = [.. (installRowsToUpsert ?? [])
            .Where(package => package != null && !string.IsNullOrWhiteSpace(package.path))
            .GroupBy(package => package.path, StringComparer.Ordinal)
            .Select(group => group.Last())];
        if (addedTargets.Charts.Count == 0 && installPaths.Count == 0 && installRows.Count == 0 && (textChanges?.Count ?? 0) == 0)
        {
            return FileDbMutationCommitResult.Durable();
        }

        InstalledChartStorageTargetsApplyReceipt storageReceipt =
            ApplyInstalledChartStorageTargetsForDeferredDispatch(
                addedTargets,
                lookupReason,
                mutationCapability,
                ref applyCounts,
                installPathsToDelete: installPaths,
                installRowsToUpsert: installRows, textChanges: textChanges);
        if (storageReceipt.Failure != null)
        {
            postLeaseNotificationObserver(
                () => PublishInstalledChartStorageTargetsAfterGuard(storageReceipt));
            return FileDbMutationCommitResult.Failed(storageReceipt.Failure.SourceException);
        }

        Exception completionFailure = null;
        try
        {
            CompleteInstalledChartStorageTargetsUnderExistingReservation(
                storageReceipt,
                mutationCapability,
                ref applyCounts);
        }
        catch (Exception exception)
        {
            completionFailure = exception;
        }
        if (completionFailure == null)
        {
            postLeaseNotificationObserver(() => PublishInstalledChartStorageTargetsAfterGuard(storageReceipt));
            applyCounts = applyCounts with { RequiredPublicationCount = applyCounts.RequiredPublicationCount + 1 };
        }
        return FileDbMutationCommitResult.Durable(durableFailure: completionFailure);
    }

    /// <summary>
    /// package install result から、確定済みの追加譜面を不変 target set へ変換します。
    /// </summary>
    /// <param name="installResult">package executor が返した確定結果。</param>
    /// <returns>追加譜面の target set。</returns>
    internal static ChartStorageTargetSet CreateAddedStorageTargets(PackageInstallExecutionResult installResult)
    {
        List<ChartFile> charts = [.. (installResult?.AddedCharts ?? [])
            .Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.Path))];
        if (installResult?.InstalledTargetSet is ChartStorageTargetSet existingTargets
            && existingTargets.Charts.Count == charts.Count
            && existingTargets.Charts
                .Select((chart, index) => ReferenceEquals(chart, charts[index]))
                .All(isSameChart => isSameChart))
        {
            return existingTargets;
        }

        var targets = ChartStorageTargetSet.FromInstalledCharts(charts);
        if (installResult != null)
        {
            installResult.InstalledTargetSet = targets;
        }
        return targets;
    }

    /// <summary>所持分の必要なDB保存を終えた入力元の再調査結果を、保留の現在値が同値でも選択保留へ反映します。導入先・候補がある項目は新しい参照で配置を再評価します。</summary>
    private void ApplyPendingResourceHealth(IReadOnlyList<PackageChartEntry> entries, IReadOnlyList<ChartFile> values)
    {
        if (entries == null || entries.Count == 0) { return; }
        var pendingByPath = new Dictionary<string, ChartFile>(StringComparer.Ordinal);
        foreach (ChartFile value in values ?? [])
        {
            if (value.Token == null) { pendingByPath[value.Path] = value; }
        }
        DirectoryResourceLookupCache cache = resourceIndexOwner.CaptureSnapshot().DirectoryLookupCache;
        foreach (PackageChartEntry entry in entries)
        {
            ChartFile current = entry.Chart;
            if (current.Token != null || !pendingByPath.TryGetValue(current.Path, out ChartFile value)) { continue; }
            ChartResourcePlacement placement = entry.ResourcePlacement;
            using IDisposable deferred = entry.DeferPropertyChangedNotifications();
            entry.ApplyCalculatedResourceHealth(value, placement);
            if (!string.IsNullOrWhiteSpace(current.InstallDestination) || current.InstallDestinationSuggestions.Count > 0)
            {
                BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], null, cache,
                    placement?.BundledResources, placement?.BundledResourcesComplete ?? true);
            }
        }
    }

    /// <summary>所持分の必要なDB保存が成功した文字コード変更を、要求で指定された保留項目の寿命内へ接続します。所持識別への逆照合は行いません。</summary>
    internal void ApplyPendingEncoding(IReadOnlyList<PackageChartEntry> entries, IReadOnlyList<ChartFile> values)
    {
        var pendingByPath = new Dictionary<string, ChartFile>(StringComparer.Ordinal);
        foreach (ChartFile value in values ?? [])
        {
            if (value.Token == null) { pendingByPath[value.Path] = value; }
        }
        foreach (PackageChartEntry entry in entries ?? [])
        {
            ChartFile current = entry.Chart;
            if (current.Token == null && pendingByPath.TryGetValue(current.Path, out ChartFile value))
            {
                using IDisposable deferred = entry.DeferPropertyChangedNotifications();
                entry.ApplyCommittedEncoding(value);
                BmsLibraryPackageInstallService.ApplyPendingResourceHealthProjection(entry);
            }
        }
    }

    /// <summary>
    /// warning presentation の変更を common mutation dispatch へ渡します。
    /// </summary>
    /// <param name="reason">dispatch 理由。</param>
    internal void DispatchWarningPresentationChanged(string reason, IReadOnlyList<string> detailMd5s = null, IReadOnlyList<string> detailSha256s = null, IReadOnlyList<ChartFile> changedCharts = null, bool basicValuesChanged = false, ResourceHealthIndexMutation resourceHealthMutation = null)
    {
        var mutationResult = new OwnedChartCollectionMutationResult
        {
            WarningPresentationChanged = true,
            ChangedDetailMd5s = detailMd5s ?? [],
            ChangedDetailSha256s = detailSha256s ?? []
        };
        if (resourceHealthMutation != null)
        {
            CopyResourceHealthIndexMutation(resourceHealthMutation, mutationResult.ResourceHealthMutation);
            mutationResult.MaintenancePresentationChanged = resourceHealthMutation.HasChanges;
        }
        mutationResult.PresentationChangedCharts.AddRange(changedCharts ?? []);
        mutationResult.OwnedCollectionChanged = basicValuesChanged && changedCharts?.Count > 0;
        Action duplicateChartGroupsPostLeaseNotification = ApplyOwnedChartCollectionMutation(
            mutationResult,
            reason);
        PublishOwnedChartCollectionMutation(
            mutationResult,
            duplicateChartGroupsPostLeaseNotification);
    }

    /// <summary>
    /// hydration receipt を resource/maintenance presentation の mutation として公開します。
    /// </summary>
    /// <param name="receipt">hydration が確定した receipt。</param>
    /// <returns>resource index dispatch の処理時間。</returns>
    internal long PublishMaintenanceHydrationReceipt(CatalogMaintenanceHydrationReceipt receipt)
    {
        if (receipt == null)
        {
            return 0L;
        }
        ResourceHealthIndexMutation resourceHealthMutation = receipt.ResourceHealthMutation.ToMutation();
        var mutationResult = new OwnedChartCollectionMutationResult
        {
            WarningPresentationChanged = resourceHealthMutation.HasChanges,
            MaintenancePresentationChanged = receipt.ViewRefreshQueued
                || resourceHealthMutation.HasChanges
        };
        CopyResourceHealthIndexMutation(resourceHealthMutation, mutationResult.ResourceHealthMutation);
        Action duplicateChartGroupsPostLeaseNotification = ApplyOwnedChartCollectionMutation(
            mutationResult,
            "maintenance_hydration");
        PublishOwnedChartCollectionMutation(
            mutationResult,
            duplicateChartGroupsPostLeaseNotification);
        return mutationResult.ResourceHealthDispatchResult?.IndexMs ?? 0L;
    }

    /// <summary>
    /// warning ignore の確定 receipt を common maintenance dispatch へ反映します。
    /// </summary>
    /// <param name="receipt">maintenance writer の確定 receipt。</param>
    /// <param name="reason">dispatch 理由。</param>
    internal void ApplyCatalogMaintenanceWarningIgnore(
        CatalogMaintenanceOperationReceipt receipt,
        string reason)
    {
        OwnedChartCollectionMutationResult mutationResult = BuildOwnedChartCollectionMaintenanceMutationResult(
            receipt?.ResourceHealthMutation?.ToMutation(),
            receipt?.WorkflowResult?.HasUpdates == true);
        mutationResult.MaintenancePresentationChanged = false;
        Action duplicateChartGroupsPostLeaseNotification = ApplyOwnedChartCollectionMutation(
            mutationResult,
            reason);
        PublishOwnedChartCollectionMutation(
            mutationResult,
            duplicateChartGroupsPostLeaseNotification);
    }

    /// <summary>
    /// estimated install に伴う maintenance を実行し、lease 解放後の公開 action を返します。
    /// </summary>
    /// <param name="charts">今回の導入で確定した対象。</param>
    /// <param name="deferredFeedback">導入側の診断・dialog 接続。</param>
    /// <param name="publishAfterGuard">解放後に実行する公開 action。</param>
    /// <param name="resourceScanPaths"><paramref name="charts"/> のうち、新規解析ではなくリソーススキャンで評価する導入先の既存譜面の経路。</param>
    /// <param name="progressWriter">実際の評価対象数と完了数を導入操作へ渡す任意の通知先。</param>
    /// <returns>対象件数と確定 failure。</returns>
    internal PendingEstimatedInstallPostGuardResult ApplyEstimatedInstallMaintenanceForDeferredDispatch(
        IEnumerable<ChartFile> charts,
        EstimatedInstallDeferredFeedback deferredFeedback,
        out Action publishAfterGuard,
        IReadOnlySet<string> resourceScanPaths = null,
        IPackageInstallProgressWriter progressWriter = null)
    {
        ArgumentNullException.ThrowIfNull(deferredFeedback);
        List<ChartFile> targets = [.. (charts ?? [])
            .Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.Path))];
        if (targets.Count == 0)
        {
            publishAfterGuard = null;
            return new PendingEstimatedInstallPostGuardResult(0);
        }

        CatalogWriteFailureFact deferredFailureFact = null;
        Action catalogPostCommitEffects = null;
        var readFailures = new MaintenanceReadFailureCollector();
        try
        {
            CatalogMaintenanceOperationReceipt ownerReceipt = catalogMaintenanceOwner.ApplyMaintenance(
                CreateResourceMaintenanceTargetSet(targets),
                kind: MaintenanceEvaluationKind.NewAnalysis,
                progressReporter: CreateInstallMaintenanceProgressReporter(progressWriter),
                cancellationToken: CancellationToken.None,
                resourceHealthIndexUpdateMode: ResourceHealthIndexUpdateMode.DeltaOnUpdates,
                reason: "install_package_estimated",
                logPerformanceOverride: deferredFeedback == null
                    ? null
                    : deferredFeedback.LogInstallPerformance,
                captureFailureFact: fact => deferredFailureFact = fact,
                postCommitEffectsObserver: action => catalogPostCommitEffects = action,
                readFailures: readFailures,
                resourceScanPaths: resourceScanPaths);
            MaintenanceWorkflowResult workflowResult;
            ResourceHealthIndexMutation resourceHealthMutation;
            Action duplicateChartGroupsPostLeaseNotification;
            OwnedChartCollectionMutationResult mutationResult;
            try
            {
                mutationResult = ApplyCatalogMaintenanceMutation(
                    ownerReceipt,
                    out workflowResult,
                    out resourceHealthMutation,
                    out duplicateChartGroupsPostLeaseNotification);
            }
            catch
            {
                InvalidateOwnedChartCollection();
                InvalidateInstalledDirectoryIndex();
                resourceHealthOwner.ForceInvalidate("maintenance_dispatch_failed");
                throw;
            }

            ResourceHealthIndexDispatchResult resourceHealthDispatch =
                mutationResult.ResourceHealthDispatchResult ?? new ResourceHealthIndexDispatchResult();
            workflowResult.ResourceHealthIndexMs = resourceHealthMutation.HasChanges
                && !resourceHealthDispatch.Deferred
                ? resourceHealthDispatch.IndexMs
                : 0L;
            workflowResult.WarningReapplyTargets = 0;
            workflowResult.WarningChangedCount = 0;
            publishAfterGuard = () =>
            {
                catalogMutationOwner.PublishCatalogWriteFailureFactBestEffort(deferredFailureFact);
                TryInvokePostLeaseNotification(
                    catalogPostCommitEffects,
                    "estimated_install_catalog_property_notification_failed");
                TryInvokePostLeaseNotification(
                    () => PublishOwnedChartCollectionMutation(
                        mutationResult,
                        duplicateChartGroupsPostLeaseNotification),
                    "estimated_install_refresh_notification_failed");
                LogAndReturnMaintenanceWorkflowResult(
                    workflowResult,
                    resourceHealthDispatch.Snapshot ?? ResourceHealthIndexSnapshot.Empty,
                    resourceHealthDispatch.DeltaApplied,
                    resourceHealthDispatch.Deferred,
                    resourceHealthDispatch.FullRebuilt);
            };
            return new PendingEstimatedInstallPostGuardResult(targets.Count);
        }
        catch (Exception exception)
        {
            publishAfterGuard = () =>
            {
                catalogMutationOwner.PublishCatalogWriteFailureFactBestEffort(deferredFailureFact);
                InvalidateOwnedChartCollection();
                InvalidateInstalledDirectoryIndex();
                resourceHealthOwner.ForceInvalidate("maintenance_apply_failed");
            };
            return new PendingEstimatedInstallPostGuardResult(
                targets.Count,
                ExceptionDispatchInfo.Capture(exception));
        }
        finally
        {
            // 読取りスレッドでは表示せず、保守の書込み保護の外で、成功でも失敗でも集めた失敗を導入の延期先へ渡します。
            DeferMaintenanceReadFailures(readFailures, deferredFeedback);
        }
    }
}
