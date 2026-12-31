using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using Ribbit.Logging;

namespace BeMusicSeeker.Models;

internal sealed partial class LibraryMutationOwner
{
    /// <summary>
    /// 取得済みの file mutation capability の下で操作単位の session を開始します。
    /// append は canonical state を変更せず、<see cref="LibraryMutationSession.Commit"/> が
    /// catalog/state/index、LR2 同期、通常通知の準備を操作単位で一度だけ行います。
    /// </summary>
    /// <param name="mutationCapability">The live capability issued by the owning outer mutation lease.</param>
    /// <param name="reason">Stable diagnostic reason for the operation-scoped apply.</param>
    /// <param name="postLeaseNotifications">Command-owned publication list released after the lease.</param>
    /// <param name="notices">この操作の案内を集める入れ物。実scopeのPが取得できないBusyの案内を加えます。</param>
    /// <returns>An open session that accepts only confirmed mutation facts.</returns>
    internal LibraryMutationSession BeginLibraryMutationSession(
        LibraryFileMutationCapability mutationCapability,
        string reason,
        ICollection<Action> postLeaseNotifications,
        LibraryOperationNotices notices)
    {
        ArgumentNullException.ThrowIfNull(mutationCapability);
        ArgumentNullException.ThrowIfNull(postLeaseNotifications);
        ArgumentNullException.ThrowIfNull(notices);
        return new LibraryMutationSession(
            this,
            mutationCapability,
            reason,
            postLeaseNotifications,
            notices);
    }

    /// <summary>
    /// Performs only the physical folder move. Canonical state is intentionally left unchanged
    /// until the owning mutation session commits all confirmed move facts together.
    /// </summary>
    /// <param name="sourceDirectory">Exact source directory accepted by the operation preflight.</param>
    /// <param name="destinationDirectory">Exact destination directory accepted by the operation preflight.</param>
    internal void MoveFolderPhysical(string sourceDirectory, string destinationDirectory)
    {
        libraryFileOperationsService.MoveFolder(
            sourceDirectory,
            destinationDirectory,
            fileMutationService,
            recursiveDirectoryTreeFileMutationOptions);
    }

    /// <summary>
    /// 一つの受理操作の変更事実を集約して一回反映します。管理出力と交差する物理処理では局所受付も取得し、後片付け後のDisposeまで保持します。
    /// </summary>
    internal sealed class LibraryMutationSession : IDisposable
    {
        private readonly LibraryMutationOwner owner;
        private LibraryFileMutationCapability mutationCapability;
        private LibraryFileMutationLease managedOutputLease;
        private LibraryFileMutationCapability managedOutputCapability;
        private LibraryFileMutationCapability combinedCapability;
        private readonly string reason;
        private readonly ICollection<Action> postLeaseNotifications;
        private readonly LibraryOperationNotices notices;
        private readonly List<LibraryCatalogMutationFacts> catalogFacts = [];
        private readonly List<LibraryInstallDestinationChange> successfulFolderChanges = [];
        private readonly List<LibraryPackageReferenceFacts> packageReferenceFacts = [];
        private readonly List<LibraryMutationSessionTarget> confirmedTargets = [];
        private readonly List<LibraryMutationSessionItemFailure> itemFailures = [];
        private readonly List<string> recoveryCandidatePaths = [];
        private readonly HashSet<string> recoveryCandidatePathSet = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<LibraryFolderPathChange> movedFolders = [];
        private readonly List<LibraryFolderPathChange> mergedFolders = [];
        private readonly HashSet<string> resourceDirectoryRemovals = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<ChartFile> installedPackageCharts = [];
        private readonly HashSet<string> installPathsToDelete = new(StringComparer.Ordinal);
        private readonly List<ChartPackage> installRowsToUpsert = [];
        private readonly List<PackageInstallSessionPhysicalMutation> preparedPackageMutations = [];
        private readonly HashSet<string> installedResourceDirectories = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>導入先のうち、音声・画像・動画を置いた可能性があるものです。既存譜面の再評価の対象をここから決めます。</summary>
        private readonly HashSet<string> resourcePlacedInstallDirectories = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Action> requiredDurableFinalizers = [];
        private Action<IReadOnlyList<ChartFile>> installMaintenanceFinalizer;
        private readonly List<FileDbMutationDestinationTypeConflict> destinationTypeConflicts = [];
        private readonly HashSet<string> destinationTypeConflictKeys = new(StringComparer.OrdinalIgnoreCase);
        private LibraryStorageRowPathNotificationPolicy storageRowPathNotificationPolicy =
            LibraryStorageRowPathNotificationPolicy.Suppressed;
        private Exception physicalFailure;
        private Exception cleanupFailure;
        private bool manualRecoveryRequired;
        private bool hasUnrestoredExistingDestination;
        private LibraryMutationSessionTarget failedTarget;
        private IReadOnlyList<LibraryMutationSessionTarget> unprocessedTargets = [];
        private bool committed;
        private LibraryMutationSessionApplyCounts applyCounts;
        private readonly OperationPhaseTimings<LibraryMutationCommitPhase> commitPhases = new();
        private int? scannedResourceKeyCount;
        private int? existingMaintenanceChartCount;

        /// <summary>Creates an open operation-scoped mutation session owned by one outer lease.</summary>
        /// <param name="owner">Library mutation owner that performs the canonical apply.</param>
        /// <param name="mutationCapability">Live capability from the owning outer lease.</param>
        /// <param name="reason">Stable operation diagnostic reason.</param>
        /// <param name="postLeaseNotifications">Command-owned publication collection.</param>
        /// <param name="notices">この操作の案内を集める入れ物。</param>
        internal LibraryMutationSession(
            LibraryMutationOwner owner,
            LibraryFileMutationCapability mutationCapability,
            string reason,
            ICollection<Action> postLeaseNotifications,
            LibraryOperationNotices notices)
        {
            this.notices = notices ?? throw new ArgumentNullException(nameof(notices));
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
            this.mutationCapability = mutationCapability ?? throw new ArgumentNullException(nameof(mutationCapability));
            this.reason = reason ?? string.Empty;
            this.postLeaseNotifications = postLeaseNotifications ?? throw new ArgumentNullException(nameof(postLeaseNotifications));
        }

        /// <summary>実対象が保存済み管理領域と交差する場合だけPを追加取得し、セッションの物理処理・反映・cleanup終端まで保持します。</summary>
        /// <param name="paths">変更計画が実際に触る移動元・先とcleanup対象。</param>
        internal void ProtectManagedOutput(IEnumerable<string> paths)
        {
            if (!TryProtectManagedOutput(paths))
            { throw new InvalidOperationException(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy); }
        }

        /// <summary>実scopeのPを非待機取得します。Busyはfalseで返し、物理未処理の部分結果に集約できます。</summary>
        /// <param name="paths">変更計画が実際に触る移動元・先とcleanup対象。</param>
        /// <param name="optionsSnapshot">同じ操作で捕捉した設定。省略時は現在の設定を捕捉します。対象ごとに呼ぶ操作は必ず渡します。</param>
        internal bool TryProtectManagedOutput(IEnumerable<string> paths, BmsLibraryOptionsSnapshot optionsSnapshot = null)
        {
            EnsureOpen();
            if (managedOutputLease != null) { return true; }
            if (!owner.TryEnterManagedOutputMutation(paths, notices, out LibraryFileMutationLease lease, mutationCapability, optionsSnapshot))
            { return false; }
            if (lease == null) { return true; }
            managedOutputLease = lease;
            managedOutputCapability = lease.CreateMutationCapability();
            combinedCapability = mutationCapability.WithPlaylistCapability(managedOutputCapability);
            mutationCapability = combinedCapability;
            return true;
        }

        /// <summary>追加取得したPと借用用権限を失効させます。外側のLは解放しません。</summary>
        public void Dispose()
        {
            combinedCapability?.Dispose();
            managedOutputCapability?.Dispose();
            managedOutputLease?.Dispose();
        }

        /// <summary>
        /// Appends a folder move only after its physical move is confirmed successful.
        /// </summary>
        /// <param name="sourceDirectory">The exact source path used by the successful physical move.</param>
        /// <param name="destinationDirectory">The exact destination path produced by the successful physical move.</param>
        /// <param name="facts">Immutable catalog/package facts captured before the physical move.</param>
        internal void AppendFolderMove(
            string sourceDirectory,
            string destinationDirectory,
            LibraryFolderMoveFacts facts)
        {
            EnsureOpen();
            ArgumentNullException.ThrowIfNull(facts);
            AppendCatalogChange(
                facts.CatalogFacts,
                facts.PackageReferenceFacts,
                [new LibraryMutationSessionTarget(sourceDirectory, destinationDirectory)],
                facts.StorageRowPathNotificationPolicy);
            successfulFolderChanges.Add(new LibraryInstallDestinationChange { SourceFolderPath = sourceDirectory, DestinationFolderPath = destinationDirectory });
            movedFolders.Add(new LibraryFolderPathChange
            {
                OldFolderPath = sourceDirectory,
                NewFolderPath = destinationDirectory
            });
        }

        /// <summary>
        /// 確認済みのフォルダ統合を一つの change として受け入れます。
        /// source cleanup と統合先の逆引き反映は canonical durable apply 後に行います。
        /// </summary>
        /// <param name="sourceDirectory">統合元の確定 directory。</param>
        /// <param name="destinationDirectory">統合先の確定 directory。</param>
        /// <param name="catalogMutationFacts">実 destination から作った catalog facts。</param>
        /// <param name="packageMutationFacts">同じ統合に伴う package reference facts。</param>
        /// <param name="physicalMutation">promotion 済みで source cleanup を保留した physical mutation。</param>
        internal void AppendFolderMerge(
            string sourceDirectory,
            string destinationDirectory,
            LibraryCatalogMutationFacts catalogMutationFacts,
            LibraryPackageReferenceFacts packageMutationFacts,
            PackageInstallSessionPhysicalMutation physicalMutation)
        {
            EnsureOpen();
            ArgumentNullException.ThrowIfNull(physicalMutation);
            // promotionに成功したcustomだけを、採番後の実宛先でcanonical transactionへ渡します。
            LibraryFolderPathChange[] customMoves = [.. physicalMutation.ConfirmedTargets
                .Where(target => string.Equals(System.IO.Path.GetExtension(target.SourcePath), ".lr2folder", StringComparison.OrdinalIgnoreCase)
                    && LongPathFileSystem.FileExists(target.DestinationPath))
                .Select(target => new LibraryFolderPathChange
                {
                    OldFolderPath = target.SourcePath,
                    NewFolderPath = target.DestinationPath,
                    IsCustomFile = true
                })];
            catalogMutationFacts = new LibraryCatalogMutationFacts(
                catalogMutationFacts.ChartRemoveRequests, catalogMutationFacts.ChartPathChanges,
                catalogMutationFacts.FolderPathChanges.Concat(customMoves));
            AppendCatalogChange(
                catalogMutationFacts,
                packageMutationFacts,
                [new LibraryMutationSessionTarget(sourceDirectory, destinationDirectory)],
                LibraryStorageRowPathNotificationPolicy.Suppressed);
            preparedPackageMutations.Add(physicalMutation);
            successfulFolderChanges.Add(new LibraryInstallDestinationChange { SourceFolderPath = sourceDirectory, DestinationFolderPath = destinationDirectory, InvalidateCandidates = true });
            mergedFolders.Add(new LibraryFolderPathChange
            {
                OldFolderPath = sourceDirectory,
                NewFolderPath = destinationDirectory
            });
        }

        /// <summary>
        /// Appends already-confirmed catalog/package facts without applying canonical state.
        /// This is the shared path for non-folder filesystem batches such as chart deletion
        /// and invalid-extension rename.
        /// </summary>
        /// <param name="catalogMutationFacts">Confirmed catalog changes for the batch.</param>
        /// <param name="packageMutationFacts">Confirmed package-reference changes for the batch.</param>
        /// <param name="targets">Filesystem changes confirmed before this append.</param>
        /// <param name="notificationPolicy">Storage-row path publication policy for these facts.</param>
        internal void AppendCatalogChange(
            LibraryCatalogMutationFacts catalogMutationFacts,
            LibraryPackageReferenceFacts packageMutationFacts,
            IEnumerable<LibraryMutationSessionTarget> targets,
            LibraryStorageRowPathNotificationPolicy notificationPolicy = LibraryStorageRowPathNotificationPolicy.Notify)
        {
            EnsureOpen();
            catalogFacts.Add(catalogMutationFacts ?? LibraryCatalogMutationFacts.Empty);
            packageReferenceFacts.Add(packageMutationFacts ?? LibraryPackageReferenceFacts.Empty);
            confirmedTargets.AddRange((targets ?? []).Where(target => target != null));
            if (notificationPolicy == LibraryStorageRowPathNotificationPolicy.Notify)
            {
                storageRowPathNotificationPolicy = LibraryStorageRowPathNotificationPolicy.Notify;
            }
        }

        /// <summary>
        /// Retains attempted item failures for one operation-scoped terminal report. These failures
        /// do not change the success facts already appended and do not force otherwise-safe suffix
        /// targets to stop.
        /// </summary>
        /// <param name="failures">Failed source/destination candidates observed by the item executor.</param>
        internal void AppendItemFailures(IEnumerable<LibraryMutationSessionItemFailure> failures)
        {
            EnsureOpen();
            itemFailures.AddRange((failures ?? []).Where(failure => failure != null));
        }

        /// <summary>
        /// Registers successfully deleted directory subtrees for resource-index removal after
        /// the session's catalog and required internal apply succeed. Planned or failed directories
        /// must not be added.
        /// </summary>
        /// <param name="sourceDirectories">Confirmed deleted directory roots.</param>
        internal void AppendResourceDirectoryRemovals(IEnumerable<string> sourceDirectories)
        {
            EnsureOpen();
            foreach (string path in sourceDirectories ?? [])
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    resourceDirectoryRemovals.Add(path);
                    successfulFolderChanges.Add(new LibraryInstallDestinationChange { SourceFolderPath = path, InvalidateCandidates = true });
                }
            }
        }

        /// <summary>
        /// Retains executor-local recovery candidates that must survive aggregation into the
        /// operation-scoped terminal receipt. These paths are diagnostics only and do not add
        /// confirmed mutation facts.
        /// </summary>
        /// <param name="paths">Physical paths that may require manual confirmation or recovery.</param>
        internal void AppendRecoveryCandidatePaths(IEnumerable<string> paths)
        {
            EnsureOpen();
            AppendRecoveryCandidatePathsCore(paths);
        }

        /// <summary>
        /// Appends one physically prepared package change to the operation-scoped install session.
        /// Exact chart identity normalization is intentionally delegated to <see cref="ChartStorageTargetSet"/> at commit.
        /// cleanup-only の zero-file change は install-row fact で session change を表し、physical confirmed target を捏造しません。
        /// </summary>
        internal void AppendInstalledPackageChange(
            PackageInstallExecutionResult installResult,
            PackageInstallSessionPhysicalMutation physicalMutation)
        {
            EnsureOpen();
            ArgumentNullException.ThrowIfNull(installResult);
            ArgumentNullException.ThrowIfNull(physicalMutation);

            IReadOnlyList<ChartFile> charts = installResult.AddedCharts.Count > 0
                ? installResult.AddedCharts
                : [.. installResult.AddedEntries
                    .Select(entry => entry?.Chart)
                    .Where(chart => chart != null)];
            installedPackageCharts.AddRange(charts);
            if (!string.IsNullOrWhiteSpace(installResult.InstallPathToDelete))
            {
                installPathsToDelete.Add(installResult.InstallPathToDelete);
            }
            preparedPackageMutations.Add(physicalMutation);
            confirmedTargets.AddRange(physicalMutation.ConfirmedTargets);
            if (!string.IsNullOrWhiteSpace(physicalMutation.DestinationDirectory))
            {
                installedResourceDirectories.Add(physicalMutation.DestinationDirectory);
                if (physicalMutation.MayHavePlacedResources) { resourcePlacedInstallDirectories.Add(physicalMutation.DestinationDirectory); }
            }
        }

        /// <summary>同じ install session の canonical transaction で削除する pending install row path を追加します。</summary>
        internal void AppendInstallPathsToDelete(IEnumerable<string> paths)
        {
            EnsureOpen();
            foreach (string path in paths ?? [])
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    installPathsToDelete.Add(path);
                }
            }
        }

        /// <summary>同じ install session の canonical transaction で upsert する pending install row を追加します。</summary>
        internal void AppendInstallRowsToUpsert(IEnumerable<ChartPackage> packages)
        {
            EnsureOpen();
            installRowsToUpsert.AddRange((packages ?? [])
                .Where(package => package != null && !string.IsNullOrWhiteSpace(package.path)));
        }

        /// <summary>
        /// canonical durable apply 後に一度だけ実行する required finalizer を追加します。
        /// merge の対象捕捉は source cleanup 前、install の lifecycle 反映は resource scan 後に行います。
        /// 導入後の保守はここへ登録せず、<see cref="SetInstallMaintenanceFinalizer"/> の専用の口で、
        /// ここで登録した終端処理より前に一度だけ実行します。
        /// </summary>
        internal void AppendRequiredDurableFinalizer(Action finalizer)
        {
            EnsureOpen();
            if (finalizer != null)
            {
                requiredDurableFinalizers.Add(finalizer);
            }
        }

        /// <summary>
        /// 導入後の保守を実行する唯一の終端処理を登録します。<see cref="Commit"/> は、導入先の逆引き反映が成功した後、
        /// 他の必須の終端処理より前に一度だけ呼び、変更セッションが音声・画像・動画を置いた可能性のある導入先の既存譜面を渡します。
        /// 保守・表示・集合反映の順序を、登録順への暗黙の依存にしないための専用の口です。
        /// </summary>
        /// <param name="finalizer">
        /// 導入先の既存譜面を受け取る保守の終端処理。既存譜面は、今回追加した譜面を除き、資源を置いた可能性のある導入先の配下と、
        /// その祖先（変更前の資源索引に Entry があるか、走査した別の導入先に含まれるもの）の直下の所持譜面を、種別とパスで重複なく集めたものです。
        /// 例外は必須反映失敗として保持され、後続の必須の終端処理と完全成功の公開を止めます。
        /// </param>
        /// <exception cref="InvalidOperationException">二回目の登録です。</exception>
        internal void SetInstallMaintenanceFinalizer(Action<IReadOnlyList<ChartFile>> finalizer)
        {
            EnsureOpen();
            ArgumentNullException.ThrowIfNull(finalizer);
            if (installMaintenanceFinalizer != null)
            {
                throw new InvalidOperationException("The install maintenance finalizer can be registered only once per session.");
            }
            installMaintenanceFinalizer = finalizer;
        }

        /// <summary>一 package の事前拒否または physical prepare failure を session terminal facts に集約します。</summary>
        /// <param name="receipt">拒否または physical prepare failure の receipt。</param>
        /// <param name="isPreflightRefusal">変更開始前に確定した、後続を停止しない拒否かどうか。</param>
        internal void AppendPackagePhysicalFailure(FileDbMutationReceipt receipt, bool isPreflightRefusal = false)
        {
            EnsureOpen();
            AppendPackagePhysicalFailureCore(receipt, isPreflightRefusal);
        }

        /// <summary>
        /// Retains a best-effort physical cleanup failure without changing the confirmed
        /// mutation facts or stopping otherwise-safe suffix processing.
        /// </summary>
        /// <param name="failure">The cleanup failure observed after a physical move became durable.</param>
        internal void RecordCleanupFailure(Exception failure)
        {
            EnsureOpen();
            if (failure == null)
            {
                return;
            }
            cleanupFailure = cleanupFailure == null
                ? failure
                : new AggregateException(cleanupFailure, failure);
        }

        /// <summary>
        /// Records the first unexpected item failure and the suffix that must remain unprocessed.
        /// </summary>
        /// <param name="sourceDirectory">The source path whose processing failed.</param>
        /// <param name="destinationDirectory">The destination path whose processing failed.</param>
        /// <param name="failure">The unexpected failure that stops unsafe suffix processing.</param>
        /// <param name="remainingTargets">Targets intentionally left unprocessed after the failure.</param>
        internal void RecordStoppedSuffix(
            string sourceDirectory,
            string destinationDirectory,
            Exception failure,
            IEnumerable<LibraryMutationSessionTarget> remainingTargets)
        {
            EnsureOpen();
            LibraryMutationSessionTarget[] remaining = [.. (remainingTargets ?? [])
                .Where(target => target != null)];
            if (physicalFailure != null)
            {
                if (unprocessedTargets.Count == 0 && remaining.Length > 0)
                {
                    unprocessedTargets = Array.AsReadOnly(remaining);
                }
                return;
            }
            physicalFailure = failure;
            failedTarget = new LibraryMutationSessionTarget(sourceDirectory, destinationDirectory);
            unprocessedTargets = Array.AsReadOnly(remaining);
        }

        /// <summary>
        /// 確定事実を一回適用し、導入の必須後処理が全て成功した場合だけ、今回の現在値を加入済み項目へ渡します。
        /// 導入するBMSのTxtは、全成功パッケージの物理配置後に保存時点の親フォルダ直下から確定します。
        /// DB確定後の失敗は証票に保持し、物理処理の巻戻しや再実行は行いません。公開通知は排他解放後へ延期します。
        /// 導入先の走査・逆引き反映の例外も必須反映失敗として保持し、依存する後処理と完全成功の公開を止めます。
        /// 成功した物理変更に必要な既存祖先は後片付け後に取得し、不完全取得でも索引全体を未公開のまま必須反映失敗にします。
        /// 必須祖先を要しない従来の任意走査はスキップ方針を維持し、その性能診断の失敗は確定結果へ加えません。
        /// 最後に、確定したフォルダ変更へサウンドセットディレクトリの登録を追従させます。その保存の失敗は証票へ加えません。
        /// </summary>
        /// <param name="pendingInputPathsOnDbFailure">DB保存に失敗したときに、未登録のまま回収できるよう確認候補の先頭に残す入力パス。</param>
        /// <returns>この変更セッションの変更不能な終端事実。</returns>
        internal LibraryMutationSessionReceipt Commit(IEnumerable<string> pendingInputPathsOnDbFailure = null)
        {
            LibraryMutationSessionReceipt receipt = CommitCore(pendingInputPathsOnDbFailure);
            RelocateSoundSetDirectories(receipt.DurableCommit);
            return receipt;
        }

        /// <summary>
        /// 確定したフォルダ変更へサウンドセットディレクトリの登録を追従させます。改名・移動はカタログ保存の成否によらずファイルが移動先に残るため常に、
        /// 統合は統合元が残らない永続確定後だけ適用します。保存の失敗は案内とログに留め、確定済みの変更結果を変えません。
        /// </summary>
        private void RelocateSoundSetDirectories(bool durableCommit)
        {
            LibraryInstallDestinationChange[] changes = [.. successfulFolderChanges.Where(change =>
                !string.IsNullOrWhiteSpace(change.DestinationFolderPath) && (durableCommit || !change.InvalidateCandidates))];
            if (changes.Length == 0) { return; }
            try { owner.bmsRootRegistrations.RelocateSoundSetDirectories(changes); }
            catch (Exception exception)
            {
                NLogWrapper.FileLogger?.Warn(exception, "sound_set_directory_relocation_failed reason=" + reason);
                foreach (string directory in owner.bmsRootRegistrations.CaptureSoundSetDirectories().Where(path =>
                    Array.Exists(changes, change => LibraryInstallDestinationChange.IsUnderFolder(path, change.SourceFolderPath))))
                {
                    notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Warn_SoundSetDirectoryRelocationFailed,
                        Resources.MessageBoxTitle_Warning, UiDialogIcon.Exclamation, [directory]));
                }
            }
        }

        private LibraryMutationSessionReceipt CommitCore(IEnumerable<string> pendingInputPathsOnDbFailure)
        {
            EnsureOpen();
            committed = true;

            bool hasInstallChanges = installedResourceDirectories.Count > 0
                || installPathsToDelete.Count > 0
                || installRowsToUpsert.Count > 0
                || installedPackageCharts.Count > 0;
            bool hasGeneralChanges = catalogFacts.Any(item => item?.HasChanges == true)
                || packageReferenceFacts.Any(item => item?.HasChanges == true)
                || movedFolders.Count > 0
                || mergedFolders.Count > 0
                || resourceDirectoryRemovals.Count > 0;
            if (!hasInstallChanges && !hasGeneralChanges)
            {
                return CreateReceipt(durableCommit: false);
            }
            if (hasInstallChanges && hasGeneralChanges)
            {
                Exception invalidMix = new InvalidOperationException(
                    "Install storage changes and general library mutation facts must not share one session commit.");
                foreach (PackageInstallSessionPhysicalMutation physicalMutation in preparedPackageMutations)
                {
                    AppendRecoveryCandidatePathsCore(physicalMutation.RecoveryCandidatePaths);
                }
                return CreateReceipt(durableCommit: false, applyFailure: invalidMix);
            }

            LibraryCatalogMutationFacts combinedCatalogFacts = CombineCatalogFacts(catalogFacts);
            OperationPhaseTimings<LibraryMutationCommitPhase>.Scope storageApply = commitPhases.Measure(LibraryMutationCommitPhase.StorageApply);
            IReadOnlyList<ChartFile> resolvedTextCharts;
            List<ChartFile> textChanges;
            try
            {
                string[] textDirectories = [.. preparedPackageMutations.SelectMany(mutation => mutation.SuccessfulTextDirectories).Distinct(StringComparer.OrdinalIgnoreCase)];
                List<ChartFile> textTargets;
                lock (owner.catalogOwnedCollectionOwner.Gate)
                {
                    textTargets = textDirectories.Length == 0 ? [] : owner.catalogOwnedCollectionOwner.Collection.CreateSnapshotForDirectChildDirectories(textDirectories);
                }
                var consumedTokens = new HashSet<OwnedChartToken>(combinedCatalogFacts.ChartRemoveRequests.Select(request => request.Token)
                    .Concat(combinedCatalogFacts.ChartPathChanges.Select(change => change.Chart?.Token)));
                var consumedPaths = new HashSet<string>(installedPackageCharts.Select(chart => chart.Path)
                    .Concat(combinedCatalogFacts.ChartPathChanges.SelectMany(change => new[] { change.OldPath, change.NewPath }))
                    .Concat(combinedCatalogFacts.ChartRemoveRequests.Select(request => request.Path)), StringComparer.Ordinal);
                textTargets.RemoveAll(chart => chart.Kind != ChartFileKind.Bms || consumedTokens.Contains(chart.Token) || consumedPaths.Contains(chart.Path));
                ChartFile[] relocatedTextTargets = [.. combinedCatalogFacts.ChartPathChanges
                    .Where(change => change.Chart?.Kind == ChartFileKind.Bms)
                    .Select(change => change.Chart with { Path = change.NewPath })];
                resolvedTextCharts = Lr2TextGroupResolver.ResolveCurrentChartFlags(
                    installedPackageCharts.Concat(textTargets).Concat(relocatedTextTargets));
                var relocatedTextFlags = resolvedTextCharts.Skip(installedPackageCharts.Count + textTargets.Count)
                    .ToDictionary(chart => chart.Path, chart => chart.Txt.GetValueOrDefault(), StringComparer.Ordinal);
                textChanges = new List<ChartFile>();
                for (int index = 0; index < textTargets.Count; index++)
                {
                    ChartFile resolved = resolvedTextCharts[installedPackageCharts.Count + index];
                    if (resolved.Txt != textTargets[index].Txt) { textChanges.Add(resolved); }
                }
                BmsLibraryOptionsSnapshot options = owner.lr2SynchronizationOwner.CurrentOptionsSnapshot;
                IReadOnlyList<string> projectionExclusions = options.OperationModeLR2DB && combinedCatalogFacts.FolderPathChanges.Count > 0
                    ? owner.catalogMutationOwner.CaptureLr2SongDbSyncAppManagedOutputScope(options, throwOnFailure: true).Directories
                    : [];
                combinedCatalogFacts = new LibraryCatalogMutationFacts(combinedCatalogFacts.ChartRemoveRequests,
                    combinedCatalogFacts.ChartPathChanges, combinedCatalogFacts.FolderPathChanges, textChanges, relocatedTextFlags,
                    projectionExclusions);
            }
            catch (Exception exception)
            {
                foreach (PackageInstallSessionPhysicalMutation mutation in preparedPackageMutations)
                {
                    AppendRecoveryCandidatePathsCore(mutation.RecoveryCandidatePaths);
                }
                storageApply.Dispose();
                return CreateReceipt(durableCommit: false, applyFailure: exception);
            }
            var sessionNotifications = new List<Action>();
            FileDbMutationCommitResult applyResult;
            if (hasInstallChanges)
            {
                var installedTargets = ChartStorageTargetSet.FromInstalledCharts(
                    resolvedTextCharts.Take(installedPackageCharts.Count));
                applyResult = owner.CommitInstalledSessionChanges(
                    installedTargets,
                    installPathsToDelete,
                    installRowsToUpsert,
                    reason,
                    mutationCapability,
                    sessionNotifications.Add,
                    ref applyCounts, textChanges);
            }
            else
            {
                LibraryPackageReferenceFacts combinedPackageFacts = CombinePackageReferenceFacts(packageReferenceFacts);
                applyResult = owner.CommitCatalogSessionChanges(
                    combinedCatalogFacts,
                    combinedPackageFacts,
                    reason,
                    mutationCapability,
                    sessionNotifications.Add,
                    ref applyCounts,
                    storageRowPathNotificationPolicy,
                    successfulFolderChanges.ToArray());
            }

            storageApply.Dispose();
            if (!applyResult.DurableCommit)
            {
                foreach (Action notification in sessionNotifications)
                {
                    postLeaseNotifications.Add(notification);
                }
                foreach (PackageInstallSessionPhysicalMutation physicalMutation in preparedPackageMutations)
                {
                    AppendRecoveryCandidatePathsCore(physicalMutation.RecoveryCandidatePaths);
                }
                return CreateReceipt(durableCommit: false, applyFailure: applyResult.Failure,
                    pendingInputPaths: pendingInputPathsOnDbFailure);
            }

            Exception finalizationFailure = applyResult.Failure;
            if (finalizationFailure == null)
            {
                try
                {
                    applyResult.DurableFinalizer?.Invoke();
                }
                catch (Exception exception)
                {
                    finalizationFailure = exception;
                }
            }

            if (!hasInstallChanges && finalizationFailure == null)
            {
                // merge の maintenance input は canonical owner が移転した直後に固定し、
                // source cleanup の副作用や lease 解放後の変更から切り離します。
                finalizationFailure = RunRequiredDurableFinalizers();
            }

            var committedInstallCharts = new Dictionary<(ChartFileKind Kind, string Path), ChartFile>();
            if (hasInstallChanges && finalizationFailure == null)
            {
                try
                {
                    lock (owner.catalogOwnedCollectionOwner.Gate)
                    {
                        foreach (ChartFile preparedChart in installedPackageCharts)
                        {
                            ChartFile current = owner.catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(
                                LibraryChartRef.FromPath(preparedChart.Kind,
                                    preparedChart.Path, preparedChart.Md5, preparedChart.Sha256)) ?? throw new KeyNotFoundException();
                            committedInstallCharts[(current.Kind, current.Path)] = current;
                        }
                    }
                }
                catch (Exception exception)
                {
                    finalizationFailure = exception;
                }
            }

            DirectoryResourceLookupCache.ReverseLookupMutationResult reverseLookupMutation =
                DirectoryResourceLookupCache.ReverseLookupMutationResult.Empty;
            foreach (PackageInstallSessionPhysicalMutation physicalMutation in preparedPackageMutations)
            {
                // 統合は短命なdetached packageを使い、現在値は確定済みの所持カタログへ適用済みです。
                bool applyLiveState = hasInstallChanges && finalizationFailure == null;
                FileDbMutationReceipt receipt;
                using (commitPhases.Measure(LibraryMutationCommitPhase.SourceCleanup))
                {
                    receipt = physicalMutation.CompleteAfterDurableCommit(
                        applyLiveState,
                        finalizationFailure,
                        committedInstallCharts);
                }
                AppendRecoveryCandidatePathsCore(receipt?.RecoveryPaths);
                if (receipt?.CleanupFailure != null)
                {
                    cleanupFailure = CombineFailure(cleanupFailure, receipt.CleanupFailure);
                }
                if (finalizationFailure == null && receipt?.FinalizationFailure != null)
                {
                    finalizationFailure = CombineFailure(finalizationFailure, receipt.FinalizationFailure);
                }
                if (receipt?.TerminalState == FileDbMutationTerminalState.ManualRecoveryRequired)
                {
                    manualRecoveryRequired = true;
                }
            }

            FolderResourceApplyResult folderResourceResult = FolderResourceApplyResult.Empty;
            if (finalizationFailure == null)
            {
                try
                {
                    folderResourceResult = ApplyFolderResourceChanges();
                    reverseLookupMutation = folderResourceResult.ReverseLookupMutation;
                }
                catch (Exception exception) { finalizationFailure = exception; }
            }

            if (hasInstallChanges && finalizationFailure == null && installMaintenanceFinalizer != null)
            {
                // 全パッケージの物理処理と資源索引の更新が済んだ後に、導入先の既存譜面を一度だけ集めて保守を実行します。
                try
                {
                    IReadOnlyList<ChartFile> existingCharts;
                    using (commitPhases.Measure(LibraryMutationCommitPhase.ExistingChartCollection))
                    {
                        existingCharts = CollectExistingInstallMaintenanceCharts(folderResourceResult);
                    }
                    existingMaintenanceChartCount = existingCharts.Count;
                    using (commitPhases.Measure(LibraryMutationCommitPhase.InstallMaintenance))
                    {
                        installMaintenanceFinalizer(existingCharts);
                    }
                }
                catch (Exception exception) { finalizationFailure = exception; }
            }

            if (hasInstallChanges && finalizationFailure == null)
            {
                finalizationFailure = RunRequiredDurableFinalizers();
                if (finalizationFailure == null && (committedInstallCharts.Count > 0 || textChanges.Count > 0))
                {
                    try
                    {
                        // 物理完了時のpath/state反映は維持し、保守と所属登録が全て成功してから
                        // 今回の所持項目だけを再捕捉して、加入済みentryへ計算済み値を渡します。
                        var currentInstallCharts = new List<ChartFile>(committedInstallCharts.Count);
                        lock (owner.catalogOwnedCollectionOwner.Gate)
                        {
                            foreach (ChartFile committedChart in committedInstallCharts.Values.Concat(textChanges))
                            {
                                ChartFile current = owner.catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(
                                    LibraryChartRef.FromChartFile(committedChart)) ?? throw new KeyNotFoundException();
                                currentInstallCharts.Add(current);
                            }
                        }
                        sessionNotifications.Add(owner.packageLifecycleOwner.PrepareCommittedChartApplication(
                            currentInstallCharts));
                    }
                    catch (Exception exception)
                    {
                        finalizationFailure = exception;
                    }
                }
            }

            if (!hasInstallChanges && finalizationFailure == null && textChanges.Count > 0)
            {
                try
                {
                    var currentTextCharts = new List<ChartFile>();
                    lock (owner.catalogOwnedCollectionOwner.Gate)
                    {
                        foreach (ChartFile chart in textChanges)
                        {
                            currentTextCharts.Add(owner.catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(chart))
                                ?? throw new KeyNotFoundException());
                        }
                    }
                    sessionNotifications.Add(owner.packageLifecycleOwner.PrepareCommittedChartApplication(currentTextCharts));
                }
                catch (Exception exception) { finalizationFailure = exception; }
            }
            if (finalizationFailure == null)
            {
                foreach (Action notification in sessionNotifications)
                {
                    postLeaseNotifications.Add(notification);
                }
                postLeaseNotifications.Add(() => owner.LogReverseLookupMutationAndQueueWarmupIfNeeded(
                    reason,
                    reverseLookupMutation));
            }
            return CreateReceipt(
                durableCommit: true,
                applyFailure: applyResult.Failure,
                finalizationFailure: ReferenceEquals(finalizationFailure, applyResult.Failure)
                    ? null
                    : finalizationFailure);
        }

        /// <summary>
        /// 成功scope外の既存祖先だけを最終FSへ揃え、成功subtreeと同時に一度だけ公開します。
        /// 導入後の既存譜面の保守が使う、必要祖先と走査に成功した導入先も返します。
        /// </summary>
        private FolderResourceApplyResult ApplyFolderResourceChanges()
        {
            HashSet<string> changedScopes = new(StringComparer.OrdinalIgnoreCase);
            foreach (LibraryFolderPathChange change in movedFolders.Concat(mergedFolders))
            {
                changedScopes.Add(Lr2FolderPath.NormalizeDirectoryPath(change.OldFolderPath));
                changedScopes.Add(Lr2FolderPath.NormalizeDirectoryPath(change.NewFolderPath));
            }
            foreach (string removed in resourceDirectoryRemovals)
            {
                changedScopes.Add(Lr2FolderPath.NormalizeDirectoryPath(removed));
            }
            var chartDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LibraryCatalogMutationFacts facts in catalogFacts)
            {
                foreach (string path in facts.ChartRemoveRequests.Select(request => request.Path)
                    .Concat(facts.ChartPathChanges.SelectMany(change => new[] { change.OldPath, change.NewPath })))
                {
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        chartDirectories.Add(Lr2FolderPath.NormalizeDirectoryPath(Path.GetDirectoryName(path)));
                    }
                }
            }
            chartDirectories.Remove(null);
            // 物理scopeの削除と譜面所有境界の消滅を区別し、後者では子Entryを保持します。
            var consumedScopes = new HashSet<string>(resourceDirectoryRemovals
                .Concat(movedFolders.Select(change => change.OldFolderPath))
                .Concat(mergedFolders.Select(change => change.OldFolderPath))
                .Select(Lr2FolderPath.NormalizeDirectoryPath), StringComparer.OrdinalIgnoreCase);
            chartDirectories.RemoveWhere(path => IsWithinScopes(path, consumedScopes));
            changedScopes.UnionWith(chartDirectories);
            changedScopes.UnionWith(installedResourceDirectories.Select(Lr2FolderPath.NormalizeDirectoryPath));
            changedScopes.Remove(null);
            if (changedScopes.Count == 0)
            {
                return FolderResourceApplyResult.Empty;
            }

            DirectoryResourceLookupCache previousCache = owner.resourceIndexOwner.CaptureSnapshot().DirectoryLookupCache;
            var requiredAncestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visitedAncestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string scope in changedScopes)
            {
                for (string ancestor = Lr2FolderPath.SafeGetParentNormalizedDirectory(scope);
                    !string.IsNullOrWhiteSpace(ancestor) && visitedAncestors.Add(ancestor);
                    ancestor = Lr2FolderPath.SafeGetParentNormalizedDirectory(ancestor))
                {
                    // 全Entry・全譜面は読まず、成功scopeの厳密な祖先を既存snapshotへpoint lookupします。
                    if (!IsWithinScopes(ancestor, changedScopes) && previousCache.GetEntryOrNull(ancestor) != null)
                    {
                        requiredAncestors.Add(ancestor);
                    }
                }
            }

            HashSet<string> scanRoots = DirectoryResourceLookupCache.NormalizeSourceRoots(requiredAncestors.Concat(chartDirectories));
            ChartScanResult ancestorScan = null;
            if (scanRoots.Count > 0 && !TryScan(scanRoots, out ancestorScan, out string failureReason))
            {
                var failure = new InvalidOperationException(Resources.FileDbMutationReport_TerminalFailure);
                failure.Data["ResourceScanFailureReason"] = failureReason;
                throw failure;
            }

            var replacements = new Dictionary<string, ChartScanResult>(StringComparer.OrdinalIgnoreCase);
            // 走査rootを包含縮約しても、置換が必要な下位祖先Entryは捨てません。
            foreach (string ancestor in requiredAncestors.Concat(chartDirectories).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                replacements.Add(ancestor, ancestorScan.ChartDirectories.Contains(ancestor) ? ancestorScan : null);
            }
            HashSet<string> installedScopes = new(installedResourceDirectories.Select(Lr2FolderPath.NormalizeDirectoryPath), StringComparer.OrdinalIgnoreCase);
            HashSet<string> optionalInstallRoots = DirectoryResourceLookupCache.NormalizeSourceRoots(
                installedScopes.Where(path => !IsWithinScopes(path, scanRoots)));
            ChartScanResult installScan = null;
            if (optionalInstallRoots.Count > 0)
            {
                TryScanOptional(optionalInstallRoots, out installScan);
            }
            AddInstalledReplacements(ancestorScan);
            AddInstalledReplacements(installScan);
            // 必須祖先の走査に含まれる導入先は成功済みです。任意の導入先走査は一括で成否が決まり、失敗時は対象の全導入先が外れます。
            string[] scannedInstallDirectories = [.. installedScopes.Where(scope =>
                IsWithinScopes(scope, scanRoots) || (installScan != null && IsWithinScopes(scope, optionalInstallRoots)))];

            var removedScopes = new List<string>(resourceDirectoryRemovals);
            // 同じ成功先へ統合した旧scopeを一度だけまとめ、対象ごとの全merge再検索を避けます。
            foreach (IGrouping<string, LibraryFolderPathChange> merges in mergedFolders.GroupBy(
                change => Lr2FolderPath.NormalizeDirectoryPath(change.NewFolderPath), StringComparer.OrdinalIgnoreCase))
            {
                string destination = merges.Key;
                ChartScanResult scan;
                if (IsWithinScopes(destination, scanRoots))
                {
                    scan = ancestorScan;
                }
                else if (installScan != null && IsWithinScopes(destination, optionalInstallRoots))
                {
                    scan = installScan;
                }
                else if (!TryScanOptional([destination], out scan))
                {
                    continue;
                }
                // 任意scanの失敗時には従来どおり旧scopeも保持します。
                removedScopes.AddRange(merges.Select(change => change.OldFolderPath));
                foreach (string directory in scan.ChartDirectories)
                {
                    if (Lr2FolderPath.IsSameOrDescendant(directory, destination))
                    {
                        replacements[directory] = scan;
                    }
                }
            }

            void AddInstalledReplacements(ChartScanResult scan)
            {
                if (scan == null || installedScopes.Count == 0) { return; }
                foreach (string directory in scan.ChartDirectories)
                {
                    if (IsWithinScopes(Lr2FolderPath.NormalizeDirectoryPath(directory), installedScopes))
                    { replacements[directory] = scan; }
                }
            }

            bool TryScan(IEnumerable<string> roots, out ChartScanResult scan, out string scanFailureReason)
            {
                using (commitPhases.Measure(LibraryMutationCommitPhase.ResourceScan))
                {
                    if (!ChartDirectoryScanBuilder.TryBuildFromRoots(roots, out scan, out scanFailureReason, owner.rootFileEnumerator)) { return false; }
                }
                scannedResourceKeyCount = (scannedResourceKeyCount ?? 0)
                    + scan.SelfOwnedAudioRelativePathHashesByChartDirectory.Values.Sum(hashes => hashes.Length)
                    + scan.SelfOwnedImageRelativePathHashesByChartDirectory.Values.Sum(hashes => hashes.Length)
                    + scan.SelfOwnedMovieRelativePathHashesByChartDirectory.Values.Sum(hashes => hashes.Length);
                return true;
            }

            bool TryScanOptional(IEnumerable<string> roots, out ChartScanResult scan)
            {
                if (TryScan(roots, out scan, out string optionalFailureReason)) { return true; }
                scan = null;
                try { owner.LogInstallPerformanceWarning(reason + " resource_cache_update skipped reason=incomplete_scan detail=" + optionalFailureReason); }
                catch (Exception)
                {
                    // 従来の任意scanは、診断失敗でも必須失敗へ昇格させません。
                }
                return false;
            }
            if (movedFolders.Count == 0 && removedScopes.Count == 0 && replacements.Count == 0)
            {
                return new FolderResourceApplyResult(
                    DirectoryResourceLookupCache.ReverseLookupMutationResult.Empty, requiredAncestors, scannedInstallDirectories);
            }
            applyCounts = applyCounts with { ReverseLookupApplyCount = applyCounts.ReverseLookupApplyCount + 1 };
            using OperationPhaseTimings<LibraryMutationCommitPhase>.Scope indexApply = commitPhases.Measure(LibraryMutationCommitPhase.ResourceIndexApply);
            return new FolderResourceApplyResult(
                owner.resourceIndexOwner.ApplyFolderChanges(movedFolders, removedScopes, replacements).Receipt.MutationResult,
                requiredAncestors,
                scannedInstallDirectories);
        }

        /// <summary>
        /// 導入後の保守で再評価する既存譜面を集めます。資源を置いた可能性のある導入先のうち走査に成功したものの配下と、その祖先の直下の
        /// 所持譜面から、今回追加した譜面を除き、種別とパスで重複を除きます。全所持の走査・複製はしません。
        /// </summary>
        /// <remarks>
        /// 資源を置いていない導入先は既存譜面の充足率を変えないため、対象の根拠にしません。ただし、その直下の譜面が子階層の別の導入先に置いた資源を
        /// 参照する場合があるため、走査した導入先に含まれる祖先は、必須祖先と同じく直下を対象にします。
        /// </remarks>
        private IReadOnlyList<ChartFile> CollectExistingInstallMaintenanceCharts(FolderResourceApplyResult folderResources)
        {
            HashSet<string> placedScopes = new(resourcePlacedInstallDirectories.Select(Lr2FolderPath.NormalizeDirectoryPath), StringComparer.OrdinalIgnoreCase);
            var requiredAncestors = new HashSet<string>(folderResources.RequiredAncestors, StringComparer.OrdinalIgnoreCase);
            var scannedScopes = new HashSet<string>(folderResources.ScannedInstallDirectories, StringComparer.OrdinalIgnoreCase);
            HashSet<string> subtreeRoots = DirectoryResourceLookupCache.NormalizeSourceRoots(scannedScopes.Where(placedScopes.Contains));
            var directParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visitedAncestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string scope in placedScopes)
            {
                for (string ancestor = Lr2FolderPath.SafeGetParentNormalizedDirectory(scope);
                    !string.IsNullOrWhiteSpace(ancestor) && visitedAncestors.Add(ancestor);
                    ancestor = Lr2FolderPath.SafeGetParentNormalizedDirectory(ancestor))
                {
                    if (requiredAncestors.Contains(ancestor) || IsWithinScopes(ancestor, scannedScopes)) { directParents.Add(ancestor); }
                }
            }
            if (subtreeRoots.Count == 0 && directParents.Count == 0)
            {
                return [];
            }
            var added = new HashSet<string>(installedPackageCharts.Select(CreateExistingChartKey), StringComparer.OrdinalIgnoreCase);
            var existing = new Dictionary<string, ChartFile>(StringComparer.OrdinalIgnoreCase);
            lock (owner.catalogOwnedCollectionOwner.Gate)
            {
                OwnedChartCollectionState collection = owner.catalogOwnedCollectionOwner.Collection;
                foreach (string root in subtreeRoots)
                {
                    AddExisting(collection.CreateSnapshotForSubtreeDirectory(
                        root, includeWarningSnapshot: false, includeResourceReferences: false, includeScoreSnapshot: false));
                }
                if (directParents.Count > 0)
                {
                    AddExisting(collection.CreateSnapshotForDirectChildDirectories(
                        directParents, includeWarningSnapshot: false, includeResourceReferences: false, includeScoreSnapshot: false));
                }
            }
            return [.. existing.Values];

            void AddExisting(IEnumerable<ChartFile> charts)
            {
                foreach (ChartFile chart in charts)
                {
                    string key = CreateExistingChartKey(chart);
                    if (chart.Token != null && !added.Contains(key))
                    {
                        existing.TryAdd(key, chart);
                    }
                }
            }
        }

        private static string CreateExistingChartKey(ChartFile chart) => chart.Kind + "|" + chart.Path;

        /// <summary>導入先の逆引き反映の結果と、導入後の既存譜面の保守が使う範囲です。</summary>
        /// <param name="ReverseLookupMutation">逆引きの変更結果。</param>
        /// <param name="RequiredAncestors">変更前の資源索引に Entry がある、変更範囲の外の厳密な祖先。</param>
        /// <param name="ScannedInstallDirectories">最終ファイル取得に成功し、資源索引を更新できた導入先。</param>
        private readonly record struct FolderResourceApplyResult(
            DirectoryResourceLookupCache.ReverseLookupMutationResult ReverseLookupMutation,
            IReadOnlyCollection<string> RequiredAncestors,
            IReadOnlyCollection<string> ScannedInstallDirectories)
        {
            internal static FolderResourceApplyResult Empty { get; } = new(
                DirectoryResourceLookupCache.ReverseLookupMutationResult.Empty, [], []);
        }

        /// <summary>正規化済みpathを親方向へ辿り、小さい成功scope集合への包含を確認します。</summary>
        private static bool IsWithinScopes(string path, IReadOnlySet<string> scopes)
        {
            for (string current = path; !string.IsNullOrWhiteSpace(current); current = Lr2FolderPath.SafeGetParentNormalizedDirectory(current))
            {
                if (scopes.Contains(current)) { return true; }
            }
            return false;
        }

        private Exception RunRequiredDurableFinalizers()
        {
            foreach (Action finalizer in requiredDurableFinalizers)
            {
                try
                {
                    finalizer();
                }
                catch (Exception exception)
                {
                    return exception;
                }
            }
            return null;
        }

        private void AppendPackagePhysicalFailureCore(FileDbMutationReceipt receipt, bool isPreflightRefusal)
        {
            if (receipt == null)
            {
                return;
            }
            AppendRecoveryCandidatePathsCore(receipt.RecoveryPaths);
            hasUnrestoredExistingDestination |= receipt.HasUnrestoredExistingDestination;
            manualRecoveryRequired |= receipt.TerminalState == FileDbMutationTerminalState.ManualRecoveryRequired;
            foreach (FileDbMutationDestinationTypeConflict conflict in receipt.DestinationTypeConflicts ?? [])
            {
                string key = string.Join("\u001f",
                    conflict.SourcePath,
                    conflict.DestinationPath,
                    conflict.ExpectedIsDirectory,
                    conflict.ExistingIsDirectory);
                if (destinationTypeConflictKeys.Add(key))
                {
                    destinationTypeConflicts.Add(conflict);
                }
            }
            // 継続可能な item-level refusal だけを ItemFailures に保持します。
            // suffix を停止する failure は RecordStoppedSuffix が PhysicalFailure/FailedTarget として
            // 同じ terminal に保持するため、ここでも追加すると terminal count と failure 選択が二重になります。
            if (receipt.Failure != null && (isPreflightRefusal || receipt.DestinationTypeConflicts.Count > 0))
            {
                string sourcePath = receipt.SourcePaths.FirstOrDefault() ?? string.Empty;
                string destinationPath = receipt.DestinationPaths.FirstOrDefault() ?? string.Empty;
                itemFailures.Add(new LibraryMutationSessionItemFailure(
                    new LibraryMutationSessionTarget(sourcePath, destinationPath),
                    receipt.Failure,
                    receipt.DestinationTypeConflicts));
            }
        }

        private void AppendRecoveryCandidatePathsCore(IEnumerable<string> paths)
        {
            foreach (string path in paths ?? [])
            {
                if (!string.IsNullOrWhiteSpace(path) && recoveryCandidatePathSet.Add(path))
                {
                    recoveryCandidatePaths.Add(path);
                }
            }
        }

        private static Exception CombineFailure(Exception current, Exception next)
        {
            if (next == null)
            {
                return current;
            }
            return current == null ? next : new AggregateException(current, next);
        }

        private LibraryMutationSessionReceipt CreateReceipt(
            bool durableCommit,
            Exception applyFailure = null,
            Exception finalizationFailure = null,
            IEnumerable<string> pendingInputPaths = null)
        {
            var receipt = new LibraryMutationSessionReceipt(
                confirmedTargets,
                durableCommit,
                catalogChartRemovalCount: catalogFacts.Sum(item => item?.ChartRemoveRequests?.Count ?? 0),
                catalogChartPathChangeCount: catalogFacts.Sum(item => item?.ChartPathChanges?.Count ?? 0),
                catalogFolderPathChangeCount: catalogFacts.Sum(item => item?.FolderPathChanges?.Count ?? 0),
                packageInstallDestinationChangeCount: packageReferenceFacts.Sum(
                    item => item?.InstallDestinationChanges?.Count ?? 0),
                packageInstalledPathChangeCount: packageReferenceFacts.Sum(
                    item => item?.InstalledPackagePathChanges?.Count ?? 0),
                folderReferenceMoveCount: movedFolders.Count,
                physicalFailure: physicalFailure,
                failedTarget: failedTarget,
                unprocessedTargets: unprocessedTargets,
                applyFailure: applyFailure,
                finalizationFailure: finalizationFailure,
                cleanupFailure: cleanupFailure,
                resourceDirectoryRemovalCount: resourceDirectoryRemovals.Count,
                recoveryCandidatePaths: pendingInputPaths?.Concat(recoveryCandidatePaths) ?? recoveryCandidatePaths,
                itemFailures: itemFailures,
                manualRecoveryRequired: manualRecoveryRequired,
                destinationTypeConflicts: destinationTypeConflicts,
                applyCounts: applyCounts,
                hasUnrestoredExistingDestination: hasUnrestoredExistingDestination);
            // Commit の反映範囲を一度だけ診断します。merge 等の lease 解放後 maintenance や
            // subscriber の完了時間とは別で、診断自体は既存の lease 解放後通知へ渡します。
            postLeaseNotifications.Add(() => owner.LogInstallPerformance(
                "library_mutation_session_apply_done reason=" + reason
                + " changeCount=" + receipt.ConfirmedChangeCount
                + " durableCommit=" + receipt.DurableCommit.ToString().ToLowerInvariant()
                + " requiredFailure=" + receipt.HasRequiredFailure.ToString().ToLowerInvariant()
                + " catalogApplyCount=" + receipt.ApplyCounts.CatalogApplyCount
                + " installedTargetApplyCount=" + receipt.ApplyCounts.InstalledTargetApplyCount
                + " packageReferenceApplyCount=" + receipt.ApplyCounts.PackageReferenceApplyCount
                + " reverseLookupApplyCount=" + receipt.ApplyCounts.ReverseLookupApplyCount
                + " lr2SyncCount=" + receipt.ApplyCounts.Lr2SyncCount
                + " requiredPublicationCount=" + receipt.ApplyCounts.RequiredPublicationCount
                + " folderDbTargetRows=" + receipt.ApplyCounts.FolderDbTargetRows
                + " folderDbFullScanCount=" + receipt.ApplyCounts.FolderDbFullScanCount));
            // 時間は環境で変わる診断値なので、等値比較に使う反映回数・receiptへは含めません。
            postLeaseNotifications.Add(() => owner.LogInstallPerformance(
                "library_mutation_session_commit_phases reason=" + reason
                + " packages=" + preparedPackageMutations.Count
                + " storageApplyMs=" + commitPhases.Format(LibraryMutationCommitPhase.StorageApply)
                + " sourceCleanupMs=" + commitPhases.Format(LibraryMutationCommitPhase.SourceCleanup)
                + " resourceScanMs=" + commitPhases.Format(LibraryMutationCommitPhase.ResourceScan)
                + " scannedResourceKeys=" + OperationPhaseTimings<LibraryMutationCommitPhase>.Format(scannedResourceKeyCount)
                + " resourceIndexApplyMs=" + commitPhases.Format(LibraryMutationCommitPhase.ResourceIndexApply)
                + " existingChartCollectionMs=" + commitPhases.Format(LibraryMutationCommitPhase.ExistingChartCollection)
                + " existingCharts=" + OperationPhaseTimings<LibraryMutationCommitPhase>.Format(existingMaintenanceChartCount)
                + " installMaintenanceMs=" + commitPhases.Format(LibraryMutationCommitPhase.InstallMaintenance)));
            return receipt;
        }

        private void EnsureOpen()
        {
            if (committed)
            {
                throw new InvalidOperationException("Library mutation session has already been committed.");
            }
        }

        private static LibraryCatalogMutationFacts CombineCatalogFacts(
            IEnumerable<LibraryCatalogMutationFacts> facts)
        {
            List<LibraryCatalogMutationFacts> items = [.. (facts ?? []).Where(item => item != null)];
            return new LibraryCatalogMutationFacts(
                items.SelectMany(item => item.ChartRemoveRequests),
                items.SelectMany(item => item.ChartPathChanges),
                items.SelectMany(item => item.FolderPathChanges));
        }

        private static LibraryPackageReferenceFacts CombinePackageReferenceFacts(
            IEnumerable<LibraryPackageReferenceFacts> facts)
        {
            List<LibraryPackageReferenceFacts> items = [.. (facts ?? []).Where(item => item != null)];
            return new LibraryPackageReferenceFacts(
                items.SelectMany(item => item.InstallDestinationChanges),
                items.SelectMany(item => item.InstalledPackagePathChanges));
        }
    }
}
