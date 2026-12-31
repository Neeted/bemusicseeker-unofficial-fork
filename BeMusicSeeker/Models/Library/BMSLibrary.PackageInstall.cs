using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Diagnostics;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.Runtime;
using Ribbit.Logging;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;

namespace BeMusicSeeker.Models;

public partial class BMSLibrary
{
    /// <summary>
    /// 受理済みL内で自動改名の実src/dstを一回固定します。モデルの排他は所持目録の捕捉だけに使い、名前の計算・ファイルシステムの確認・進捗通知では保持しません。
    /// 呼出元が必要なPを取得して停止します。
    /// </summary>
    /// <param name="charts">選択した譜面。全件では使いません。</param>
    /// <param name="parentDirectory">全件の対象を絞る親ディレクトリ。</param>
    /// <param name="allFolders">範囲内の全フォルダを対象にする場合は true。</param>
    /// <param name="progressWriter">確認段階の進捗の通知先。計画の件数の後、実移動の事前条件を調べる前に総数なしの確認中へ戻します。</param>
    /// <param name="renameRootFolder">選択でライブラリのルートフォルダも対象に含める場合は true。</param>
    internal FolderMoveBatch PrepareAutoRenameBatch(
        IEnumerable<ChartFile> charts, string parentDirectory, bool allFolders,
        IFolderAutoRenameProgressWriter progressWriter, bool renameRootFolder = false)
    {
        ArgumentNullException.ThrowIfNull(progressWriter);
        void ReportChecked(int total, int processed, string currentPath) => progressWriter.TryWrite(
            new FolderAutoRenameProgressUpdate(total, processed, currentPath, FolderAutoRenameProgressPhase.Checking));
        List<FolderAutoRenamePlan> plans = allFolders
            ? libraryMutationOwner.BuildAutoRenamePlansForSourceFolders(parentDirectory, ReportChecked)
            : libraryMutationOwner.BuildAutoRenamePlans(charts.Where(chart => chart != null), getBMSDirectories(), renameRootFolder, ReportChecked);
        progressWriter.TryWrite(FolderAutoRenameProgressUpdate.CheckingWithoutTotal);
        return new FolderMoveBatch(plans);
    }

    /// <summary>
    /// 選択した譜面のフォルダ名変更を一つの変更セッションで実行します。
    /// 進捗は処理中に通知し、変更結果はセッションの確定結果として返します。
    /// </summary>
    /// <param name="chartFiles">変更対象の譜面。</param>
    /// <param name="renameRootFolder">ライブラリのルートフォルダも変更対象に含める場合は true。</param>
    /// <param name="progressWriter">進捗の通知先。</param>
    /// <param name="notices">この操作の案内を集める入れ物。拒否・失敗の案内を加え、呼出元が受付の解放後に表示します。</param>
    /// <param name="reportAtTerminal">呼出元が終端で失敗を報告する場合は true。</param>
    /// <param name="capability">同ownerの生存L/P権限。外側は必要通知・回収まで所有します。</param>
    /// <param name="preparedBatch">停止前に一回捕捉した診断計画と実移動。直接入口ではこの受付内で捕捉します。</param>
    /// <returns>変更セッションの確定結果。</returns>
    internal AutoRenameBatchResult AutoRenameChartFoldersWithProgress(
        IEnumerable<ChartFile> chartFiles,
        bool renameRootFolder,
        IFolderAutoRenameProgressWriter progressWriter,
        LibraryOperationNotices notices,
        bool reportAtTerminal = false, LibraryFileMutationCapability capability = null, FolderMoveBatch preparedBatch = null)
    {
        if (chartFiles == null)
        {
            throw new ArgumentNullException(nameof(chartFiles));
        }
        ArgumentNullException.ThrowIfNull(progressWriter);
        ArgumentNullException.ThrowIfNull(notices);
        if (TryBlockCatalogFileMutation(nameof(AutoRenameChartFoldersWithProgress), notices, capability: capability))
        {
            return new AutoRenameBatchResult(false, 0, LibraryMutationSessionReceipt.Empty);
        }

        AutoRenameBatchResult result = null;
        ExceptionDispatchInfo primaryFailure = null;
        List<Action> postLeaseNotifications = [];
        try
        {
            libraryMutationOwner.RunWithFolderMoveWriteLocks(
                mutationCapability =>
                {
                    FolderMoveBatch batch = preparedBatch
                        ?? PrepareAutoRenameBatch(chartFiles, null, allFolders: false, progressWriter, renameRootFolder);
                    result = libraryMutationOwner.ApplyAutoRenamePlansWithSessionReceipt(
                        batch,
                        mutationCapability,
                        progressWriter.TryWrite,
                        postLeaseNotifications,
                        notices);
                }, notices, capability);
        }
        catch (Exception exception)
        {
            primaryFailure = ExceptionDispatchInfo.Capture(exception);
            if (result?.HasDurableCommit == true)
            {
                result = result.WithDurableFinalizationFailure(primaryFailure);
            }
        }
        FlushAutoRenamePostCommitEffects(result, primaryFailure, postLeaseNotifications, notices, reportAtTerminal);
        return result ?? new AutoRenameBatchResult(false, 0, LibraryMutationSessionReceipt.Empty);
    }

    /// <summary>
    /// 対象範囲の全フォルダ名変更を一つの変更セッションで実行します。
    /// 進捗は処理中に通知し、変更結果はセッションの確定結果として返します。
    /// </summary>
    /// <param name="parentDir">変更対象を絞る親ディレクトリ。</param>
    /// <param name="progressWriter">進捗の通知先。</param>
    /// <param name="notices">この操作の案内を集める入れ物。拒否・失敗の案内を加え、呼出元が受付の解放後に表示します。</param>
    /// <param name="reportAtTerminal">呼出元が終端で失敗を報告する場合は true。</param>
    /// <param name="capability">同ownerの生存L/P権限。外側は必要通知・回収まで所有します。</param>
    /// <param name="preparedBatch">停止前に一回捕捉した診断計画と実移動。直接入口ではこの受付内で捕捉します。</param>
    /// <returns>変更セッションの確定結果。</returns>
    internal AutoRenameBatchResult AutoRenameAllChartFoldersWithProgress(
        string parentDir,
        IFolderAutoRenameProgressWriter progressWriter,
        LibraryOperationNotices notices,
        bool reportAtTerminal = false, LibraryFileMutationCapability capability = null, FolderMoveBatch preparedBatch = null)
    {
        ArgumentNullException.ThrowIfNull(progressWriter);
        ArgumentNullException.ThrowIfNull(notices);
        if (TryBlockCatalogFileMutation(nameof(AutoRenameAllChartFoldersWithProgress), notices, capability: capability))
        {
            return new AutoRenameBatchResult(false, 0, LibraryMutationSessionReceipt.Empty);
        }

        AutoRenameBatchResult result = null;
        ExceptionDispatchInfo primaryFailure = null;
        List<Action> postLeaseNotifications = [];
        try
        {
            libraryMutationOwner.RunWithFolderMoveWriteLocks(
                mutationCapability =>
                {
                    FolderMoveBatch batch = preparedBatch
                        ?? PrepareAutoRenameBatch([], parentDir, allFolders: true, progressWriter);
                    if (batch.Plans.Count > 0)
                    {
                        result = libraryMutationOwner.ApplyAutoRenamePlansWithSessionReceipt(
                            batch,
                            mutationCapability,
                            progressWriter.TryWrite,
                            postLeaseNotifications,
                            notices);
                    }
                }, notices, capability);
        }
        catch (Exception exception)
        {
            primaryFailure = ExceptionDispatchInfo.Capture(exception);
            if (result?.HasDurableCommit == true)
            {
                result = result.WithDurableFinalizationFailure(primaryFailure);
            }
        }
        FlushAutoRenamePostCommitEffects(result, primaryFailure, postLeaseNotifications, notices, reportAtTerminal);
        return result ?? new AutoRenameBatchResult(false, 0, LibraryMutationSessionReceipt.Empty);
    }

    /// <summary>
    /// 呼出元が共通論理受付を保持したまま取り込みを確定し、同じ操作の直接推定の終端を待ちます。
    /// 推定の取消・失敗でも確定済み登録・導入は保持し、実失敗を結果に含めます。
    /// 準備途中から管理入力と診断を所有し、適用へ渡さない入力を受付内で回収して準備診断を終端結果へ保持します。
    /// 進捗通知の配送結果は永続的な変更結果に影響しません。
    /// 終端を呼出元が所有する場合、確定結果に含む失敗の個別ダイアログは抑止します。
    /// </summary>
    /// <param name="installPaths">導入元のファイルまたはディレクトリ。</param>
    /// <param name="token">取消要求。</param>
    /// <param name="progressWriter">進捗の通知先。</param>
    /// <param name="notices">この操作の案内を集める入れ物。段階・スレッドによらず一つへ集め、呼出元が操作の終了後に取得して受付の解放後に表示します。</param>
    /// <param name="reportAtTerminal">確定結果を呼出元の終端で報告する場合は true。</param>
    /// <param name="capability">受理済みLと既保有Pの生存権限。内部継続は借用し自己再取得しません。</param>
    /// <param name="beforePhysicalMutation">実scopeのP取得後に待つ再生停止。交差Busyだけでは開始しません。</param>
    /// <param name="retainPlaylistLease">追加Pを全worker・入力回収終端まで所有する外側。省略時は本Taskが所有します。</param>
    /// <param name="fullySelectedDirectories">コピー前の全項目選択事実。nullの場合だけ元入力から捕捉します。</param>
    /// <param name="collection">自動収集がLと連携時のPを保持して渡す照合済み入力。段階の進捗は収集元が表示します。</param>
    /// <returns>確定済み登録・導入と実失敗、Busy未処理の部分結果。取消も全開始Taskと回収終端を待って返します。</returns>
    internal async Task<PackageInstallCommandResult> InstallChartPackagesAutoWithProgressAsync(
        IEnumerable<string> installPaths,
        CancellationToken token,
        IPackageInstallProgressWriter progressWriter,
        LibraryOperationNotices notices,
        bool reportAtTerminal = false, LibraryFileMutationCapability capability = null,
        Func<Task> beforePhysicalMutation = null, Action<LibraryFileMutationLease> retainPlaylistLease = null,
        IReadOnlySet<string> fullySelectedDirectories = null, PlaylistCollectionInstallBatch collection = null)
    {
        ArgumentNullException.ThrowIfNull(notices);
        using LibraryFileMutationLease admission = lr2SynchronizationOwner.TryBeginMutation(nameof(InstallChartPackagesAutoWithProgressAsync), capability: capability);
        if (admission == null) { throw new InvalidOperationException(Resources.Warn_LibraryOperationBusy); }
        using LibraryFileMutationCapability authority = admission.CreateMutationCapability();
        BmsLibraryOptionsSnapshot options = CurrentOptionsSnapshot;
        if (collection != null)
        {
            if (options.OperationModeLR2DB)
            {
                (authority.PlaylistCapability ?? throw new InvalidOperationException("Playlist collection requires playlist admission."))
                    .Validate(Lr2Synchronization.PlaylistOperationAdmission);
            }
            progressWriter ??= CollectionInspectionProgress.Instance;
            options = options with
            {
                DisableZeroNoteNestedCharts = collection.Policy.DisableZeroNoteNestedCharts,
                MoveNestedChartsWithMissingAudio = collection.Policy.MoveNestedChartsWithMissingAudio,
                ExcludeUnnecessaryInstallFiles = collection.Policy.ExcludeUnnecessaryInstallFiles,
                RequireCompleteUsedResourcesForAutoInstall = collection.Policy.RequireCompleteUsedResourcesForAutoInstall,
                AutoNewInstallMinAudioHealth = collection.Policy.AutoNewInstallMinAudioHealth,
                InstallDestinationAutoApplyMinAudioHealth = collection.Policy.InstallDestinationAutoApplyMinAudioHealth,
                AutoApplyAmbiguousInstallDestination = collection.Policy.AutoApplyAmbiguousInstallDestination,
                KeepInstallablePackagesPending = false,
                AutoInstallAfterAutomaticEstimation = true
            };
        }
        string[] paths = installPaths == null ? null : [.. installPaths];
        IPackageInstallProgressWriter installProgress = collection == null ? progressWriter : null;
        HashSet<ChartPackage> committedPendingPackages = collection == null ? [] : null;
        AutoInstallWorkflowResult workflow = null;
        List<string> ownedInputPaths = paths == null || collection != null ? [] : [.. paths];
        bool inputsTransferred = false;
        LibraryFileMutationLease playlistLease = null;
        LibraryFileMutationCapability playlistCapability = null;
        LibraryFileMutationCapability combinedAuthority = null;
        bool callerOwnsPlaylistLease = false;
        PackageInstallCommandResult operationResult = new([], null);
        List<Exception> workflowFailures = [];
        List<PackageInstallInputCleanupFailure> inputCleanupFailures = [];
        List<ChartPackage> unprocessedPackages = [];
        bool playbackStopped = false;
        bool collectionPendingResolved = false;

        bool TryAdmitPhysicalPaths(IEnumerable<string> physicalPaths)
        {
            if (!TryEnterManagedOutputMutation(physicalPaths, out LibraryFileMutationLease acquired,
                combinedAuthority ?? authority, options)) { return false; }
            if (acquired == null) { return true; }
            if (playlistLease != null) { acquired.Dispose(); return true; }
            playlistLease = acquired;
            playlistCapability = acquired.CreateMutationCapability();
            combinedAuthority = authority.WithPlaylistCapability(playlistCapability);
            if (retainPlaylistLease != null)
            {
                retainPlaylistLease(acquired);
                callerOwnsPlaylistLease = true;
            }
            return true;
        }

        async Task StopPlaybackOnceAsync()
        {
            if (playbackStopped || beforePhysicalMutation == null) { return; }
            await beforePhysicalMutation().ConfigureAwait(false);
            playbackStopped = true;
        }
        async Task<PackageInstallCommandResult> ExecuteWorkflowAsync()
        {
            ArgumentNullException.ThrowIfNull(progressWriter);
            if (paths == null || (collection == null && paths.Any(path => !LongPathFileSystem.EntryExists(path))))
            {
                notices.Add(new OperationDialogMessage(Resources.Warn_InstallAbortedFilesNotFound, Resources.MessageBoxTitle_Warning, MessageBoxButton.OK, MessageBoxImage.Hand, MessageBoxResult.OK));
                return new PackageInstallCommandResult([], null);
            }
            token.ThrowIfCancellationRequested();
            if (paths.Length == 0) { return new PackageInstallCommandResult([], null); }
            {
                (AutoInstallWorkflowResult prepared, Exception preparationFailure) = await Task.Run(() =>
                {
                    AutoInstallWorkflowResult preparation = null;
                    Exception failure = null;
                    try
                    {
                        preparation = collection == null
                            ? PrepareAutoInstallWorkflow(paths, token, progressWriter, notices, options, ownedInputPaths.Add, fullySelectedDirectories)
                            : PrepareCollectionInstallWorkflow(collection, options, token);
                    }
                    catch (Exception exception) { failure = exception; }
                    return (preparation, failure);
                }).ConfigureAwait(false);
                if (preparationFailure != null)
                {
                    workflowFailures.Add(preparationFailure);
                    return new PackageInstallCommandResult([], null);
                }
                workflow = prepared;
                workflowFailures.AddRange(workflow.DiscoveryFailures);
                if (collection != null && workflow.DiscoveredPackages.Count == 0) { return new([], null); }
                token.ThrowIfCancellationRequested();
                if (workflow.NestedChartAdjustments.Count > 0)
                {
                    installProgress?.TryWrite(new(PackageInstallProgressKind.Prepare, string.Empty, 0, 0));
                    foreach ((ChartPackage package, List<NestedChartAdjustment> adjustments) in workflow.NestedChartAdjustments)
                    {
                        if (TryAdmitPhysicalPaths(adjustments.SelectMany(change => new[] { change.SourcePath, change.DestinationPath })))
                        { continue; }
                        workflow.BusyPackages.Add(package);
                        workflow.RegistrationOnlyPackages.Add(package);
                        unprocessedPackages.Add(package);
                    }
                    if (workflow.NestedChartAdjustments.Keys.Any(package => !workflow.BusyPackages.Contains(package)))
                    { await StopPlaybackOnceAsync().ConfigureAwait(false); }
                    await Task.Run(() =>
                    {
                        foreach ((ChartPackage package, List<NestedChartAdjustment> adjustments) in workflow.NestedChartAdjustments)
                        {
                            token.ThrowIfCancellationRequested();
                            if (workflow.BusyPackages.Contains(package)) { continue; }
                            BmsLibraryPackageInstallService.ApplyNestedChartAdjustments(package, adjustments, libraryFileOperationsService,
                                fileMutationService, targetOnlyFileMutationOptions, token, workflowFailures.Add);
                        }
                        BmsLibraryPackageInstallService.ClassifyInstallPackages(workflow, workflow.DiscoveredPackages, null, workflow.InstalledChartLookup,
                            options.RequireCompleteUsedResourcesForAutoInstall, options.AutoNewInstallMinAudioHealth, progressWriter: installProgress);
                        workflow.TotalMs += workflow.ClassificationMs;
                    }).ConfigureAwait(false);
                }
                // 確認の件数は、宛先決定・物理範囲の確認・再生停止待ちには引き継ぎません。
                installProgress?.TryWrite(new(PackageInstallProgressKind.Prepare, string.Empty, 0, 0));
                IReadOnlyList<string> searchRoots = GetAvailableSearchRoots(options);
                bool canInstall = !options.KeepInstallablePackagesPending && searchRoots.Count > 0
                    && LongPathFileSystem.DirectoryExists(searchRoots[0]) && catalogFileMutationAdmissionOwner.IsConverged;
                bool hasPermittedPhysicalMutation = false;
                if (canInstall && !token.IsCancellationRequested)
                {
                    HashSet<string> reservedDestinations = new(StringComparer.OrdinalIgnoreCase);
                    foreach (ChartPackage package in workflow.AutoInstallCandidates)
                    {
                        string destination = packageInstallService.PrepareInstallDestination(package, null, options,
                            (charts, root) => CreateChartFolderPathFromCharts(charts, root, options), reservedDestinations);
                        workflow.PreparedDestinations[package] = destination;
                        string[] scope = package.delete_parent
                            ? [package.path, destination, System.IO.Path.GetDirectoryName(package.path)] : [package.path, destination];
                        if (!TryAdmitPhysicalPaths(scope))
                        {
                            workflow.BusyPackages.Add(package);
                            continue;
                        }
                        hasPermittedPhysicalMutation = true;
                    }
                }
                if (hasPermittedPhysicalMutation && !token.IsCancellationRequested) { await StopPlaybackOnceAsync().ConfigureAwait(false); }
            }
            PendingInstallEstimateBatchRequest estimateRequest = null;
            Task<PackageInstallCommandResult> ApplyRegistrationAsync(AutoInstallWorkflowResult stage) => Task.Run(() =>
            {
                PackageInstallCommandResult committedResult = null;
                try
                {
                    PackageInstallCommandResult command = InstallChartPackagesAutoCore(stage, token, installProgress, notices,
                        out estimateRequest, reportAtTerminal, combinedAuthority ?? authority,
                        committed => committedResult = committed, () => inputsTransferred = true, committedPendingPackages);
                    return new PackageInstallCommandResult(command.RegisteredPackages, command.SessionReceipt,
                        command.EstimationFailure);
                }
                catch (Exception exception)
                {
                    estimateRequest = null;
                    workflowFailures.Add(exception);
                    return new PackageInstallCommandResult(committedResult?.RegisteredPackages ?? [],
                        committedResult?.SessionReceipt);
                }
            });
            operationResult = await ApplyRegistrationAsync(workflow).ConfigureAwait(false);
            if (workflow.CollectionPendingAfterPlacement is { } competing && !operationResult.HasRequiredFailure
                && workflowFailures.Count == 0 && !token.IsCancellationRequested)
            {
                AutoInstallWorkflowResult registration = await Task.Run(() => PrepareCollectionPendingBatch(competing, options, token)).ConfigureAwait(false);
                // 比較が完了し、所持または先行保留で全譜面をカバーできた場合は追加登録が不要です。
                collectionPendingResolved = registration.PendingPackagesToAdd.Count == 0;
                if (registration.DiscoveredPackages.Count > 0)
                {
                    PackageInstallCommandResult command = await ApplyRegistrationAsync(registration).ConfigureAwait(false);
                    LibraryMutationSessionReceipt pendingReceipt = ReferenceEquals(command.SessionReceipt, LibraryMutationSessionReceipt.Empty)
                        ? null : command.SessionReceipt;
                    // この段には新規配置がなく、予定した保留の一括保存と必須反映が済んだ場合だけ回収できます。
                    collectionPendingResolved |= pendingReceipt is { DurableCommit: true, HasRequiredFailure: false };
                    operationResult = new PackageInstallCommandResult(operationResult.RegisteredPackages.Concat(command.RegisteredPackages),
                        operationResult.SessionReceipt, command.EstimationFailure, collectionPendingReceipt: pendingReceipt);
                }
            }
            if (estimateRequest != null && !operationResult.HasRequiredFailure)
            {
                IReadOnlyList<ChartPackage> candidates = [];
                (candidates, Exception estimationFailure) = await Task.Run(() =>
                {
                    IReadOnlyList<ChartPackage> targets = [];
                    Exception failure = null;
                    try { targets = ProcessPendingInstallEstimateBatch(estimateRequest, token, installProgress ?? CollectionInspectionProgress.Instance); }
                    catch (Exception exception) { failure = exception; }
                    return (targets, failure);
                }).ConfigureAwait(false);
                operationResult = new PackageInstallCommandResult(operationResult.RegisteredPackages, operationResult.SessionReceipt,
                    estimationFailure, collectionPendingReceipt: operationResult.CollectionPendingReceipt);
                if (options.AutoInstallAfterAutomaticEstimation && estimationFailure == null && token.IsCancellationRequested)
                { unprocessedPackages.AddRange(candidates); }
                if (options.AutoInstallAfterAutomaticEstimation && estimationFailure == null && !token.IsCancellationRequested)
                {
                    PendingEstimatedInstallPreparation preparation = await Task.Run(() => PreparePendingEstimatedInstall(candidates, options)).ConfigureAwait(false);
                    List<ChartPackage> permitted = [];
                    bool hasPhysicalChanges = false;
                    int selectedCount = preparation.Plan.SelectedPendingPackages.Count;
                    OperationPhaseTimings<EstimatedInstallPreparationPhase>.Scope admission =
                        preparation.Timings.Measure(EstimatedInstallPreparationPhase.Admission);
                    foreach (ChartPackage package in preparation.Plan.SelectedPendingPackages)
                    {
                        if (!preparation.PhysicalScopes.TryGetValue(package, out IReadOnlyList<string> physicalPaths))
                        { permitted.Add(package); continue; }
                        if (!TryAdmitPhysicalPaths(physicalPaths))
                        {
                            unprocessedPackages.Add(package);
                            continue;
                        }
                        permitted.Add(package);
                        hasPhysicalChanges = true;
                    }
                    admission.Dispose();
                    LogInstallPerformance("estimated_install_admission selected=" + selectedCount
                        + " permitted=" + permitted.Count
                        + " unprocessed=" + (selectedCount - permitted.Count)
                        + " planMs=" + preparation.Timings.Format(EstimatedInstallPreparationPhase.Plan)
                        + " componentCaptureMs=" + preparation.Timings.Format(EstimatedInstallPreparationPhase.ComponentCapture)
                        + " physicalScopeMs=" + preparation.Timings.Format(EstimatedInstallPreparationPhase.PhysicalScope)
                        + " admissionMs=" + preparation.Timings.Format(EstimatedInstallPreparationPhase.Admission));
                    HashSet<ChartPackage> permittedPackages = [.. permitted];
                    preparation.Plan.SelectedPendingPackages.RemoveAll(package => !permittedPackages.Contains(package));
                    preparation.Plan.SelectedPendingCount = preparation.Plan.SelectedPendingPackages.Count;
                    if (permitted.Count > 0)
                    {
                        // 初段が保留だけでも、同じLと対象別Pの内側で停止完了を待ちます。
                        if (hasPhysicalChanges && !token.IsCancellationRequested)
                        {
                            try { await StopPlaybackOnceAsync().ConfigureAwait(false); }
                            catch (OperationCanceledException) { unprocessedPackages.AddRange(permitted); throw; }
                        }
                        PendingInstallBatchResult installed = await Task.Run(() =>
                        {
                            return InstallPendingPackagesToEstimatedDestinationsWithReceipt(permitted, notices,
                                reportAtTerminal: true, capability: combinedAuthority ?? authority, preparedOptions: options, token: token,
                                preparation: preparation, committedResultObserver: committed =>
                                {
                                    bool completedInstall = committed.HasDurableCommit && !committed.SessionReceipt.HasDurableFinalizationFailure;
                                    if (completedInstall)
                                    {
                                        committedPendingPackages?.ExceptWith(committed.PendingPackagesToRemove);
                                    }
                                    operationResult = new PackageInstallCommandResult(operationResult.RegisteredPackages.Concat(
                                        completedInstall ? committed.DeferredInstalledPackages : []), operationResult.SessionReceipt,
                                        operationResult.EstimationFailure, committed.SessionReceipt, collectionPendingReceipt: operationResult.CollectionPendingReceipt);
                                }, progressWriter: installProgress ?? CollectionInspectionProgress.Instance);
                        }).ConfigureAwait(false);
                        unprocessedPackages.AddRange(installed.UnprocessedPackages);
                        if (installed.Cancelled) { workflowFailures.Add(new OperationCanceledException(token)); }
                    }
                }
            }
            if (token.IsCancellationRequested && operationResult.EstimationFailure == null
                && !workflowFailures.OfType<OperationCanceledException>().Any())
            { workflowFailures.Add(new OperationCanceledException(token)); }
            return operationResult;
        }
        try
        {
            operationResult = await ExecuteWorkflowAsync().ConfigureAwait(false);
        }
        catch (Exception exception) { workflowFailures.Add(exception); }
        finally
        {
            // 後段の配置がないときも、管理入力の回収から受付解放まで推定の満了表示を残しません。
            installProgress?.TryWrite(new(PackageInstallProgressKind.FinalizeInstall, string.Empty, 0, 0));
            if (!collectionPendingResolved && collection != null && workflow?.CollectionPendingAfterPlacement is { } overlooked)
            {
                collection.DeferredPendingRecoveryPaths = [.. overlooked.Candidates.Select(package => package.path)];
            }
            try
            {
                List<string> untransferredPaths = [.. ownedInputPaths.Where(path => TempDirectoryPublisher.IsManagedPath(path)
                    && LongPathFileSystem.EntryExists(path)
                    && (!inputsTransferred || !workflow.DiscoveredPackages.Any(package =>
                        LongPathFileSystem.IsSameOrDescendantDirectoryPath(package.path, path)
                        || LongPathFileSystem.IsSameOrDescendantDirectoryPath(path, package.path))))];
                CleanupManagedInstallSources(SelectUnreferencedManagedInputs(untransferredPaths, options, []), "auto_install_untransferred",
                    (path, failure) => inputCleanupFailures.Add(new PackageInstallInputCleanupFailure(path, failure)));
            }
            catch (Exception cleanupFailure) { workflowFailures.Add(cleanupFailure); }
            combinedAuthority?.Dispose();
            playlistCapability?.Dispose();
            if (!callerOwnsPlaylistLease) { playlistLease?.Dispose(); }
        }
        bool completedNormally = workflow is { HasInputFailure: false }
            && !token.IsCancellationRequested && !operationResult.HasRequiredFailure
            && !operationResult.CompletedWithCleanupFailure && operationResult.DestinationTypeConflicts.Count == 0
            && unprocessedPackages.Count == 0 && workflowFailures.Count == 0 && inputCleanupFailures.Count == 0;
        return new PackageInstallCommandResult(operationResult.RegisteredPackages, operationResult.SessionReceipt,
            operationResult.EstimationFailure,
            operationResult.EstimatedInstallReceipt, unprocessedPackages, workflowFailures, inputCleanupFailures,
            operationResult.CollectionPendingReceipt, pendingCount: completedNormally ? committedPendingPackages?.Count : null);
    }

    /// <summary>元の全項目選択を親directory入力へまとめてから、同じ受理Lで書庫展開と候補・索引の一回準備を行います。正常展開した管理元書庫だけを消費し、導入・停止は行わず短いモデル保護を解放して返します。</summary>
    /// <param name="observeCreatedInput">展開開始前に作成済み管理入力を外側へ渡します。準備途中の失敗でも外側が回収を所有します。</param>
    private AutoInstallWorkflowResult PrepareAutoInstallWorkflow(IEnumerable<string> installPaths, CancellationToken token,
        IPackageInstallProgressWriter progressWriter, LibraryOperationNotices notices, BmsLibraryOptionsSnapshot options, Action<string> observeCreatedInput, IReadOnlySet<string> fullySelectedDirectories)
    {
        IReadOnlyList<string> registeredBmsRoots = lr2SearchRootSnapshotOwner.CaptureForUpdate(options).RequestedRoots;
        fullySelectedDirectories ??= PackageInstallInputSelection.Capture(installPaths);
        IReadOnlyList<string> sourcePaths = PackageInstallInputSelection.NormalizeForExpansion(installPaths, fullySelectedDirectories);
        HashSet<string> excludedInstallEntries = null;
        if (options.ExcludeUnnecessaryInstallFiles)
        {
            excludedInstallEntries = new(StringComparer.OrdinalIgnoreCase);
            // 不要ファイルを、拡張子が対応しているという理由で書庫として開かないようにします。
            sourcePaths = [.. sourcePaths.Where(path => !string.IsNullOrWhiteSpace(path)
                && !BmsLibraryPackageInstallService.ExcludeInstallInput(path, excludedInstallEntries))];
        }
        if (sourcePaths.Count > 0)
        {
            progressWriter.TryWrite(PackageInstallProgressUpdate.SourceProcessed(sourcePaths[0], 0, sourcePaths.Count));
        }
        List<string> expandedPaths = packageInstallService.ExpandInstallSourcesWithProgress(sourcePaths,
            fileMutationService, targetOnlyFileMutationOptions, info => NLogWrapper.FileLogger?.Info(info),
            notices, progressWriter, token, observeCreatedInput);
        if (expandedPaths.Count > 0 && !token.IsCancellationRequested)
        {
            progressWriter.TryWrite(new(PackageInstallProgressKind.Discover, expandedPaths[0], 0, 0));
        }
        List<ChartPackage> pending;
        InstalledChartLookupIndexSnapshot installed;
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        using (rwlockPendingInstallCharts.GetReaderGuard())
        using (rwlockBMSFiles.GetReaderGuard())
        {
            pending = [.. ChartPackagesPending.Where(package => package != null)];
            installed = CreateInstalledChartLookupSnapshotUnsafe();
        }
        bool IsInstalled(ChartFile chart)
        {
            string hash = ChartLookupKey.GetPrimaryHash(chart);
            return !string.IsNullOrWhiteSpace(hash) && installed.ContainsPrimaryHash(hash);
        }
        AutoInstallWorkflowResult workflow = packageInstallService.PrepareAutoInstallWorkflow(expandedPaths, pending,
            registeredBmsRoots, IsInstalled, installed, token, options.RequireCompleteUsedResourcesForAutoInstall, fullySelectedDirectories,
            options.AutoNewInstallMinAudioHealth, options, progressWriter, excludedInstallEntries);
        if (options.ExcludeUnnecessaryInstallFiles)
        {
            LogInstallPerformance("auto_install discovery excludedInstallEntries=" + workflow.ExcludedInstallEntryCount);
        }
        workflow.PendingPackageSnapshot = pending;
        workflow.InstalledChartLookup = installed;
        workflow.ExpandedInstallPaths = expandedPaths;
        // 通常導入では、投入元1件につき展開後の入力が1件残ります。書庫拒否は既存の個別案内へ届けます。
        workflow.HasInputFailure = expandedPaths.Count != sourcePaths.Count;
        return workflow;
    }

    /// <summary>物理処理と一括確定を終え、呼出元の同じ共通受付内で後続推定に使う準備済み入力を返します。</summary>
    /// <param name="workflow">同じ受理操作で一回準備した展開済み入力・設定・実宛先。元アーカイブの正常消費後もその準備を使います。</param>
    /// <param name="token">取り込みと推定準備の取消要求。</param>
    /// <param name="progressWriter">取り込み進捗の通知先。</param>
    /// <param name="notices">この操作の案内の収集先。物理処理・保守・延期先の公開で生じる案内を加えます。</param>
    /// <param name="estimateRequest">直接実行する推定入力。対象なし、または準備失敗ではnullです。</param>
    /// <param name="reportAtTerminal">失敗通知を外側の操作終端へ集約する場合はtrue。</param>
    /// <param name="capability">同ownerの生存L/P権限。省略時は本入口が取得します。</param>
    /// <param name="committedResultObserver">確定直後の登録・receiptを受け取る外側。後続公開や回収の例外でも確定事実を終端結果へ保持します。</param>
    /// <param name="transferInputs">適用開始時に入力保全の責任を既存の変更セッションへ渡します。以後外側は未引渡し入力として回収しません。</param>
    /// <param name="committedPendingPackages">今回の登録で増えた保留パッケージだけを、確定後に呼出元へ返す操作内集合です。</param>
    /// <returns>登録対象と確定receipt。確定後の準備失敗も元例外を含め、確定済み変更を保持します。</returns>
    /// <remarks>この境界では推定を開始しません。唯一の呼出元が準備・停止から推定・cleanupの実終端まで論理受付を保持します。</remarks>
    private PackageInstallCommandResult InstallChartPackagesAutoCore(
        AutoInstallWorkflowResult workflow,
        CancellationToken token,
        IPackageInstallProgressWriter progressWriter,
        LibraryOperationNotices notices,
        out PendingInstallEstimateBatchRequest estimateRequest,
        bool reportAtTerminal = false, LibraryFileMutationCapability capability = null,
        Action<PackageInstallCommandResult> committedResultObserver = null,
        Action transferInputs = null,
        HashSet<ChartPackage> committedPendingPackages = null)
    {
        estimateRequest = null;
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(workflow);
        BmsLibraryOptionsSnapshot options = workflow.OptionsSnapshot;
        List<ChartPackage> pendingPackagesToEstimate = [];
        List<ChartPackage> deferredPendingEstimatePackages = [];
        List<ChartPackage> registeredPackages = [];
        PendingEstimateSourceBatchSnapshot pendingBatchSourceSnapshot = null;
        List<Action> postLeaseEffects = [];
        List<Action> diagnosticEffects = [];
        LibraryMutationSessionReceipt autoInstallSessionReceipt = null;
        if (workflow.ExpandedInstallPaths.Any(path => !LongPathFileSystem.EntryExists(path))
            || workflow.DiscoveredPackages.Any(package => !LongPathFileSystem.EntryExists(package.path)))
        {
            workflow.HasInputFailure = true;
            notices.Add(new OperationDialogMessage(Resources.Warn_InstallAbortedFilesNotFound, Resources.MessageBoxTitle_Warning, MessageBoxButton.OK, MessageBoxImage.Hand, MessageBoxResult.OK));
            return CreatePackageInstallCommandResult(registeredPackages, null);
        }
        if (token.IsCancellationRequested)
        {
            return CreatePackageInstallCommandResult(registeredPackages, null);
        }
        LibraryFileMutationLease lr2SongDbSyncMutation = TryBeginLr2SongDbSyncBlockedMutation(
            nameof(InstallChartPackagesAutoCore), capability: capability);
        if (lr2SongDbSyncMutation == null)
        {
            throw new InvalidOperationException(Resources.Warn_LibraryOperationBusy);
        }
        Exception primaryFailure = null;
        try
        {
            try
            {
                using LibraryFileMutationCapability mutationCapability =
                    lr2SongDbSyncMutation.CreateMutationCapability();
                List<ChartPackage> pendingPackageSnapshot = workflow.PendingPackageSnapshot;
                InstalledChartLookupIndexSnapshot installedChartLookup = workflow.InstalledChartLookup;
                List<ChartPackage> discoveredPackages = [.. workflow.DiscoveredPackages];
                LogInstallPerformance("auto_install_prepare discovered=" + discoveredPackages.Count + " autoInstall=" + workflow.AutoInstallCandidates.Count + " pendingAdd=" + workflow.PendingPackagesToAdd.Count + " pendingRemove=" + workflow.PendingPackagesToRemove.Count + " discoveryMs=" + workflow.DiscoveryMs + " installedCheckMs=" + workflow.InstalledCheckMs + " warningClassifyMs=" + workflow.WarningClassificationMs + " classificationMs=" + workflow.ClassificationMs + " totalMs=" + workflow.TotalMs);
                if ((discoveredPackages.Count == 0 && !workflow.PendingPackageNormalizations.Any(group => group.IsComplete))
                    || token.IsCancellationRequested)
                {
                    return CreatePackageInstallCommandResult(registeredPackages, null);
                }

                // Package state finalization raises entry PropertyChanged.  Keep
                // those notifications deferred for the whole command so the
                // durable finalizer cannot call a public subscriber while the
                // outer mutation lease is still held.
                IReadOnlyList<Func<Action>> packageEntryNotificationDeferrals =
                    DeferPackageEntryNotifications(discoveredPackages.SelectMany(package => package.ChartEntries));
                postLeaseEffects.Add(() =>
                {
                    if (autoInstallSessionReceipt != null
                        && (!autoInstallSessionReceipt.DurableCommit
                            || autoInstallSessionReceipt.HasDurableFinalizationFailure))
                    {
                        DiscardPackageEntryNotificationPublication(packageEntryNotificationDeferrals);
                        return;
                    }
                    QueuePackageEntryNotificationPublication(packageEntryNotificationDeferrals);
                });

                IReadOnlyList<string> searchRoots = GetAvailableSearchRoots(options);
                bool canAutoInstallToLibrary = searchRoots.Count > 0
                    && LongPathFileSystem.DirectoryExists(searchRoots[0]);
                bool catalogPathConverged = catalogFileMutationAdmissionOwner.IsConverged;
                if (!catalogPathConverged
                    && !options.KeepInstallablePackagesPending
                    && canAutoInstallToLibrary
                    && workflow.AutoInstallCandidates.Count > 0)
                {
                    CatalogPathConvergenceBlockReason blockReason = catalogFileMutationAdmissionOwner.BlockReason;
                    diagnosticEffects.Add(() => notices.Add(CreateCatalogFileMutationRequiresFileDiffNotice(blockReason)));
                }
                using LibraryMutationOwner.LibraryMutationSession mutationSession =
                    libraryMutationOwner.BeginLibraryMutationSession(
                        mutationCapability,
                        "install_package",
                        postLeaseEffects,
                        notices);
                List<ChartFile> deferredMaintenanceCharts = [];
                List<ChartPackage> deferredInstalledPackages = [];
                IInstalledChartLookupIndex sessionSuccessLookup =
                    packageInstallService.CreateSessionSuccessOwnershipOverlay(
                        installedChartLookup,
                        installedChartLookup);
                SetStandardInstallMaintenanceFinalizer(
                    mutationSession,
                    deferredMaintenanceCharts,
                    postLeaseEffects,
                    notices,
                    progressWriter);
                transferInputs?.Invoke();
                IReadOnlyList<PendingInstallInputReference> installInputReferences = options.ExcludeUnnecessaryInstallFiles
                    && !options.KeepInstallablePackagesPending && canAutoInstallToLibrary && catalogPathConverged
                    && (options.DeletePendingPackageSourceAfterInstall || workflow.AutoInstallCandidates.Any(package => TempDirectoryPublisher.IsManagedPath(package.path)))
                    ? PendingInstallInputProtection.CaptureReferences(pendingPackageSnapshot)
                    : null;
                AutoInstallApplyResult applyResult = packageInstallService.ApplyAutoInstallWorkflowForMutationSession(
                    workflow,
                    options.KeepInstallablePackagesPending,
                    canAutoInstallToLibrary && catalogPathConverged,
                    packagesToInstall =>
                    {
                        PackageInstallExecutionResult installExecutionResult =
                            PrepareInstallPackagesForMutationSession(
                                packagesToInstall,
                                mutationSession,
                                notices,
                                sourceCleanupPolicy: options.DeletePendingPackageSourceAfterInstall
                                    ? PackageSourceCleanupPolicy.DeleteVerifiedResidualContents
                                    : PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                                deferredMaintenanceCharts: deferredMaintenanceCharts,
                                deferredInstalledPackages: deferredInstalledPackages,
                                diagnosticEffectObserver: diagnosticEffects.Add,
                                reportAtTerminal: reportAtTerminal,
                                existingHashes: sessionSuccessLookup,
                                independentOwnershipLookup: sessionSuccessLookup,
                                optionsSnapshot: options, preparedDestinations: workflow.PreparedDestinations,
                                busyPackages: workflow.BusyPackages,
                                installInputReferences: installInputReferences);
                        return new AutoInstallCandidateApplyResult(
                            installExecutionResult.FailedPackages,
                            installExecutionResult.StoppedByPhysicalFailure,
                            installExecutionResult.PhysicalFailureReceipt,
                            installExecutionResult.AddedCharts);
                    },
                    mutationSession,
                    token,
                    progressWriter);
                progressWriter?.TryWrite(new(PackageInstallProgressKind.Apply, string.Empty, 0, 0));
                mutationSession.AppendInstallPathsToDelete(applyResult.InstallRowsToDelete);
                mutationSession.AppendInstallRowsToUpsert(applyResult.InstallRowsToUpsert);

                bool hasPendingMutation = applyResult.PendingPackagesToRemove.Count > 0
                    || applyResult.PendingPackagesToAdd.Count > 0;
                PendingPackageMutationDelta pendingMutationDelta = null;
                if (hasPendingMutation)
                {
                    pendingMutationDelta = packageInstallService.BuildPendingPackageMutationDelta(
                        pendingPackageSnapshot,
                        packagesToRemove: applyResult.PendingPackagesToRemove);
                    // install row delete/upsert belongs to the session's canonical transaction.
                    pendingMutationDelta.InstallPathsToDelete.Clear();
                    PackageLifecycleOwner.ValidatePendingPackagePathUniqueness(
                        pendingMutationDelta.RemainingPackages.Concat(applyResult.PendingPackagesToAdd),
                        applyResult.InstallRowsToUpsert);
                }
                if (hasPendingMutation || deferredInstalledPackages.Count > 0)
                {
                    AppendInstallCollectionSessionFinalizer(
                        mutationSession,
                        scope => postLeaseEffects.Add(scope.Dispose),
                        () =>
                        {
                            progressWriter?.TryWrite(new(PackageInstallProgressKind.FinalizeInstall, string.Empty, 0, 0));
                            if (hasPendingMutation)
                            {
                                packageLifecycleOwner.ApplyPendingPackageMutationDelta(
                                    pendingMutationDelta,
                                    applyResult.PendingPackagesToAdd,
                                    installRowsToUpsert: null);
                            }
                            if (deferredInstalledPackages.Count > 0)
                            {
                                packageLifecycleOwner.AddInstalledPackages(deferredInstalledPackages);
                            }
                        });
                }

                // 本体のDB保存が失敗すると、同じ受付での物理成功を前提にした重複除外も成立しません。
                // 重複を選別する前の入力から保留候補と未配置の作品を回収し、実際に配置した作品は物理変更側の回収先に従います。
                IEnumerable<string> pendingInputs = workflow.CollectionStage != CollectionInstallStage.None && deferredInstalledPackages.Count > 0
                    ? workflow.PendingPackagesToAdd.Concat(workflow.AutoInstallCandidates.Except(deferredInstalledPackages))
                        .Select(package => package.path)
                    : null;
                LibraryMutationSessionReceipt sessionReceipt = mutationSession.Commit(pendingInputs);
                applyResult.SessionReceipt = sessionReceipt;
                autoInstallSessionReceipt = sessionReceipt;
                LogInstallPerformance("auto_install_apply pendingAdd=" + applyResult.PendingPackagesToAdd.Count + " pendingRemove=" + applyResult.PendingPackagesToRemove.Count + " autoInstalled=" + applyResult.AutoInstalledPackages.Count + " autoFailed=" + applyResult.AutoInstallFailures.Count + " installMs=" + applyResult.InstallMs + " applyMs=" + applyResult.ApplyMs + " totalMs=" + applyResult.TotalMs);

                bool publishInstalledSuccess = sessionReceipt.DurableCommit
                    && !sessionReceipt.HasDurableFinalizationFailure;
                registeredPackages = publishInstalledSuccess
                    ? [.. deferredInstalledPackages]
                    : [];
                if (publishInstalledSuccess && committedPendingPackages != null && applyResult.PendingPackagesToAdd.Count > 0)
                {
                    committedPendingPackages.UnionWith(applyResult.PendingPackagesToAdd.Where(package =>
                        !workflow.RegistrationOnlyPackages.Contains(package) && !workflow.PreviouslyPendingPackages.Contains(package)));
                }
                if (sessionReceipt.DurableCommit)
                {
                    committedResultObserver?.Invoke(new PackageInstallCommandResult(registeredPackages, sessionReceipt));
                }

                if (sessionReceipt.HasRequiredFailure)
                {
                    return CreatePackageInstallCommandResult(
                        registeredPackages,
                        sessionReceipt);
                }

                PendingInstallEstimatePreparationResult estimatePreparation = workflow.PreparedEstimateSources is { } prepared
                    ? CommitPendingEstimatePreparationUnsafe(prepared, options.ExcludeUnnecessaryInstallFiles)
                    : PrepareAutomaticPendingEstimatePackagesUnsafe(applyResult.EstimateTargets, options);
                pendingPackagesToEstimate = estimatePreparation.EstimablePackages;
                deferredPendingEstimatePackages = estimatePreparation.DeferredPackages;
                pendingBatchSourceSnapshot = estimatePreparation.BatchSourceSnapshot;
                foreach (ChartPackage deferredPackage in deferredPendingEstimatePackages)
                {
                    LogPendingEstimateSkippedPackage("auto_install", deferredPackage);
                }
                if (!token.IsCancellationRequested
                    && pendingPackagesToEstimate.Count > 0)
                {
                    string displayName = PendingInstallEstimateBatchRequest.GetDisplayName(pendingPackagesToEstimate.FirstOrDefault()?.path);
                    estimateRequest = new(
                            PendingInstallEstimateBatchSource.AutoInstall,
                            pendingPackagesToEstimate,
                            displayName,
                            deferredPendingEstimatePackages.Count,
                            pendingBatchSourceSnapshot,
                            optionsSnapshot: options);
                }
                return CreatePackageInstallCommandResult(
                    registeredPackages,
                    sessionReceipt);
            }
            catch (Exception exception)
            {
                primaryFailure = exception;
                if (autoInstallSessionReceipt?.DurableCommit == true)
                {
                    // 確定後の推定準備失敗でも、成功した登録・導入と元の失敗を終端へ渡す。
                    estimateRequest = null;
                    return new PackageInstallCommandResult(registeredPackages, autoInstallSessionReceipt, exception);
                }
            }
        }
        finally
        {
            // Capability invalidation and the owner release happen before any
            // command-owned post-lease catalog/package publication or ordinary feedback.
            lr2SongDbSyncMutation.Dispose();
            Exception terminalFailure = null;
            try
            {
                FlushPostLeaseEffects(postLeaseEffects, diagnosticEffects);
            }
            catch (Exception exception)
            {
                terminalFailure = exception;
            }
            if (primaryFailure != null && terminalFailure != null)
            {
                throw new AggregateException(primaryFailure, terminalFailure);
            }
            else if (primaryFailure == null && terminalFailure != null)
            {
                ExceptionDispatchInfo.Capture(terminalFailure).Throw();
            }
        }
        if (primaryFailure != null)
        {
            ExceptionDispatchInfo.Capture(primaryFailure).Throw();
        }
        return CreatePackageInstallCommandResult(registeredPackages, null);
    }

    private static PackageInstallCommandResult CreatePackageInstallCommandResult(
        IEnumerable<ChartPackage> registeredPackages,
        LibraryMutationSessionReceipt sessionReceipt)
    {
        return new PackageInstallCommandResult(registeredPackages, sessionReceipt);
    }

    /// <summary>
    /// 排他解放後の任意通知と診断を順に公開します。
    /// 通知・診断先の失敗は確定済み結果へ加えず、残る独立した公開を続けます。
    /// </summary>
    private static void FlushPostLeaseEffects(
        IEnumerable<Action> authoritativeEffects,
        IEnumerable<Action> diagnosticEffects)
    {
        foreach (Action effect in authoritativeEffects ?? [])
        {
            try
            {
                effect?.Invoke();
            }
            catch (Exception exception)
            {
                try
                {
                    NLogWrapper.FileLogger?.Warn(exception, "package_install_post_lease_notification_failed");
                }
                catch (Exception)
                {
                    // 診断先の失敗でも残る任意通知を放棄しません。
                }
            }
        }
        foreach (Action diagnostic in diagnosticEffects ?? [])
        {
            try
            {
                diagnostic?.Invoke();
            }
            catch (Exception exception)
            {
                try
                {
                    NLogWrapper.FileLogger?.Warn(exception, "package_install_diagnostic_failed");
                }
                catch (Exception)
                {
                    // 診断の二次失敗は確定済みの操作結果へ加えません。
                }
            }
        }
    }

    /// <summary>
    /// 一時領域に実在する入力のうち、保留・導入済み・登録ルート・<paramref name="recoveryPaths"/> のどれとも重ならないものを返します。
    /// 入力の自身・配下・上位のどれかが参照されていれば、子譜面が参照する兄弟の音源なども残すため、入力全体を除きます。
    /// </summary>
    private List<string> SelectUnreferencedManagedInputs(IEnumerable<string> paths, BmsLibraryOptionsSnapshot options, IReadOnlyCollection<string> recoveryPaths)
    {
        List<string> candidates = [.. paths.Where(path => TempDirectoryPublisher.IsManagedPath(path) && LongPathFileSystem.EntryExists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        if (candidates.Count == 0) { return candidates; }
        List<string> references = [.. recoveryPaths, .. lr2SearchRootSnapshotOwner.CaptureForUpdate(options).RequestedRoots];
        using (rwlockPendingInstallCharts.GetReaderGuard())
        {
            references.AddRange(ChartPackagesPending.Concat(ChartPackagesInstalled).Where(package => package != null).Select(package => package.path));
        }
        // 入力と参照の総当たりを避けるため、参照とその全上位を集合にして照合する。
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedOrAncestor = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string reference in references)
        {
            if (!LongPathFileSystem.TryNormalizePhysicalScopePath(reference, out string normalized)) { continue; }
            referenced.Add(normalized);
            for (string parent = normalized; !string.IsNullOrEmpty(parent) && referencedOrAncestor.Add(parent); parent = Path.GetDirectoryName(parent)) { }
        }
        candidates.RemoveAll(path =>
        {
            string normalized = LongPathFileSystem.NormalizePhysicalScopePath(path);
            if (referencedOrAncestor.Contains(normalized)) { return true; }
            string parent = Path.GetDirectoryName(normalized);
            while (!string.IsNullOrEmpty(parent) && !referenced.Contains(parent)) { parent = Path.GetDirectoryName(parent); }
            return !string.IsNullOrEmpty(parent);
        });
        return candidates;
    }

    /// <summary>管理入力を一度だけ回収します。今回の未引渡し入力だけが明示捕捉先を指定し、既存の任意回収の方針は維持します。</summary>
    private void CleanupManagedInstallSources(IEnumerable<string> paths, string reason, Action<string, Exception> captureFailure = null)
    {
        foreach (string path in (paths ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (captureFailure == null)
            {
                TempDirectoryPublisher.TryDeleteManagedPath(path,
                    info => NLogWrapper.FileLogger?.Info(info + " reason=" + (reason ?? string.Empty)),
                    (cleanupPath, exception) => NLogWrapper.FileLogger?.Warn(exception, "temp_cleanup_failed reason=" + (reason ?? string.Empty) + " path=" + cleanupPath));
                continue;
            }
            Exception cleanupFailure = null;
            string cleanupInfo = null;
            bool removed = TempDirectoryPublisher.TryDeleteManagedPath(path,
                info => cleanupInfo = info, (_, exception) => cleanupFailure = exception);
            if (!removed && (cleanupFailure != null || LongPathFileSystem.EntryExists(path)))
            {
                cleanupFailure ??= new IOException(string.Format(Resources.PackageInstallReport_InputCleanupFailure, path));
                captureFailure(path, cleanupFailure);
            }
            try
            {
                if (cleanupFailure != null) { NLogWrapper.FileLogger?.Warn(cleanupFailure, "temp_cleanup_failed reason=" + (reason ?? string.Empty) + " path=" + path); }
                else if (cleanupInfo != null) { NLogWrapper.FileLogger?.Info(cleanupInfo + " reason=" + (reason ?? string.Empty)); }
            }
            catch { /* 任意診断の失敗で、捕捉済みの回収結果を置き換えません。 */ }
        }
    }

    private static ComponentMovePlanBuildResult BuildComponentMovePlan(IEnumerable<string> installComponentFiles, string destinationDirectory,
        ISet<string> excludedComponentPaths, bool excludeUnnecessaryInstallFiles)
    {
        return new BmsLibraryPackageInstallService().BuildComponentMovePlan(
            installComponentFiles, destinationDirectory, excludedComponentPaths, excludeUnnecessaryInstallFiles);
    }


    private void TryDeleteEmptyDirectoryTree(string rootDirectoryPath)
    {
        try
        {
            if (!LongPathFileSystem.DirectoryExists(rootDirectoryPath))
            {
                return;
            }

            foreach (string childDirectoryPath in LongPathFileSystem.EnumerateDirectories(rootDirectoryPath).ToList())
            {
                TryDeleteEmptyDirectoryTree(childDirectoryPath);
            }

            if (!LongPathFileSystem.EnumerateFileSystemEntries(rootDirectoryPath).Any())
            {
                fileMutationService.DeleteDirectoryDirect(rootDirectoryPath, recursive: false, targetOnlyFileMutationOptions);
            }
        }
        catch
        {
        }
    }


    /// <summary>
    /// cleanup-only package source を physical prepare し、install row delete と source cleanup を session commit へ委譲します。
    /// </summary>
    private PackageInstallSessionMoveResult PreparePendingPackageSourceCleanupForMutationSession(
        ChartPackage package, BmsLibraryOptionsSnapshot options, IInstalledChartLookupIndex independentOwnershipLookup,
        IReadOnlyList<PendingInstallInputReference> inputReferences, Action<string> logInfo)
    {
        string sourcePath = package?.path;
        bool sourceDirectoryExists = !string.IsNullOrWhiteSpace(sourcePath)
            && LongPathFileSystem.DirectoryExists(sourcePath);
        bool sourceFileExists = !sourceDirectoryExists
            && !string.IsNullOrWhiteSpace(sourcePath)
            && LongPathFileSystem.FileExists(sourcePath);
        FileDbMutationPlan plan = options.ExcludeUnnecessaryInstallFiles && (sourceDirectoryExists || sourceFileExists)
            ? BmsLibraryPackageInstallService.TryBuildExcludedInstallCleanupPlan(sourcePath, sourceDirectoryExists,
                independentOwnershipLookup, new PendingInstallInputProtection(package, inputReferences), logInfo)
            : null;
        plan ??= new FileDbMutationPlan(
            Guid.NewGuid(),
            [],
            sourceFileExists ? [sourcePath] : [],
            sourceDirectoryExists
                ? [new FileDbMutationCleanupPathPlan(sourcePath, recursive: true)]
                : [],
            recursiveSourceCleanup: false);
        var installResult = new PackageInstallExecutionResult
        {
            InstallPathToDelete = sourcePath
        };
        FileDbMutationPreparedCommit preparedCommit = new FileDbMutationExecutor(
            plan,
            fileMutationService,
            targetOnlyFileMutationOptions,
            recursiveDirectoryTreeFileMutationOptions)
            .Prepare();
        if (!preparedCommit.Prepared)
        {
            return new PackageInstallSessionMoveResult(
                executionResult: null,
                physicalMutation: null,
                preparedCommit.FailureReceipt);
        }
        return new PackageInstallSessionMoveResult(
            installResult,
            new PackageInstallSessionPhysicalMutation(
                preparedCommit,
                applyLiveState: null,
                destinationDirectory: null,
                plan),
            failureReceipt: null);
    }

    /// <summary>
    /// package の filesystem prepare だけを実行し、storage apply / source cleanup / resource scan を一つの install session へ集約します。
    /// maintenance と package collection publication は caller が operation 単位で finalizer 登録します。
    /// </summary>
    private PackageInstallExecutionResult PrepareInstallPackagesForMutationSession(
        IEnumerable<ChartPackage> chartPackagesInstall,
        LibraryMutationOwner.LibraryMutationSession mutationSession,
        LibraryOperationNotices notices,
        PackageSourceCleanupPolicy sourceCleanupPolicy,
        string installationDirectory = null,
        List<ChartFile> deferredMaintenanceCharts = null,
        List<ChartPackage> deferredInstalledPackages = null,
        Dictionary<ChartPackage, HashSet<string>> excludedComponentPathsByPackage = null,
        IPrimaryHashLookup existingHashes = null,
        IInstalledChartLookupIndex independentOwnershipLookup = null,
        bool skipInstalledPackageWhenNoBms = false,
        EstimatedInstallBatchApplyContext estimatedInstallBatchApplyContext = null,
        EstimatedInstallDeferredFeedback estimatedInstallDeferredFeedback = null,
        Action<Action> diagnosticEffectObserver = null,
        bool reportAtTerminal = false,
        BmsLibraryOptionsSnapshot optionsSnapshot = null,
        IReadOnlyDictionary<ChartPackage, string> preparedDestinations = null,
        ISet<ChartPackage> busyPackages = null,
        PendingInstallInputProtection pendingInputProtection = null,
        IReadOnlyList<PendingInstallInputReference> installInputReferences = null)
    {
        ArgumentNullException.ThrowIfNull(mutationSession);
        ArgumentNullException.ThrowIfNull(notices);
        List<ChartPackage> installPackageList = [.. (chartPackagesInstall ?? []).Where(package => package != null)];
        optionsSnapshot ??= CurrentOptionsSnapshot;
        Action<string> installPerformanceLogger = estimatedInstallDeferredFeedback == null
            ? LogInstallPerformance
            : estimatedInstallDeferredFeedback.LogInstallPerformance;
        if (diagnosticEffectObserver == null && estimatedInstallDeferredFeedback != null)
        {
            diagnosticEffectObserver = effect => estimatedInstallDeferredFeedback.DeferDiagnosticEffect(effect);
        }

        PackageInstallExecutionResult result = packageInstallService.InstallPackagesForMutationSession(
            installPackageList,
            installationDirectory,
            (package, destinationDirectory, cleanupPolicy, hashSnapshot, ownershipLookup, excludedComponentPaths) =>
            {
                if (busyPackages?.Contains(package) == true)
                {
                    preparedDestinations.TryGetValue(package, out string rejectedDestination);
                    return new PackageInstallSessionMoveResult(null, null,
                        new FileDbMutationReceipt(Guid.NewGuid(), FileDbMutationTerminalState.Failed, false, 0, 0,
                            [package.path], [rejectedDestination], [], [], [],
                            new InvalidOperationException(Resources.Warn_LibraryOperationBusy)), isPreflightRefusal: true);
                }
                string preparedDestination = null;
                preparedDestinations?.TryGetValue(package, out preparedDestination);
                OperationPhaseTimings<EstimatedInstallMovePhase> moveTimings = estimatedInstallBatchApplyContext?.MoveTimings;
                using OperationPhaseTimings<EstimatedInstallMovePhase>.Scope? moveTotal = moveTimings?.Measure(EstimatedInstallMovePhase.Total);
                return packageInstallService.MovePackageFilesForInstallSession(
                    package,
                    destinationDirectory,
                    optionsSnapshot,
                    (charts, root) => CreateChartFolderPathFromCharts(charts, root, optionsSnapshot),
                    GetDisplayedExceptionMessage,
                    fileMutationService,
                    notices,
                    targetOnlyFileMutationOptions,
                    recursiveDirectoryTreeFileMutationOptions,
                    installPerformanceLogger,
                    cleanupPolicy,
                    showMessageBoxOnInstallFail: !reportAtTerminal,
                    existingHashes: hashSnapshot,
                    independentOwnershipLookup: ownershipLookup,
                    excludedComponentPaths: excludedComponentPaths,
                    enqueueDiagnosticEffect: diagnosticEffectObserver,
                    onMutationScopePrepared: (source, destination) =>
                    {
                        using OperationPhaseTimings<EstimatedInstallMovePhase>.Scope? admission = moveTimings?.Measure(EstimatedInstallMovePhase.Admission);
                        return mutationSession.TryProtectManagedOutput(
                            package.delete_parent ? [source, destination, System.IO.Path.GetDirectoryName(source)] : [source, destination],
                            optionsSnapshot);
                    },
                    preparedDestinationDirectory: preparedDestination,
                    pendingInputProtection: pendingInputProtection,
                    moveTimings: moveTimings,
                    installInputReferences: installInputReferences);
            },
            mutationSession,
            sourceCleanupPolicy,
            excludedComponentPathsByPackage,
            existingHashes,
            skipInstalledPackageWhenNoBms,
            independentOwnershipLookup);

        ChartStorageTargetSet addedTargets = LibraryMutationOwner.CreateAddedStorageTargets(result);
        if (deferredMaintenanceCharts != null && addedTargets.Charts.Count > 0)
        {
            deferredMaintenanceCharts.AddRange(addedTargets.Charts);
        }
        if (deferredInstalledPackages != null && result.InstalledPackagesToRegister.Count > 0)
        {
            deferredInstalledPackages.AddRange(result.InstalledPackagesToRegister);
        }
        estimatedInstallBatchApplyContext?.AddInstalledTargets(addedTargets, installationDirectory);
        installPerformanceLogger(
            "install_chart_packages_session_prepare dst="
            + (installationDirectory ?? "(auto)")
            + " packages="
            + installPackageList.Count
            + " addedFiles="
            + result.AddedEntries.Count
            + " failedPackages="
            + result.FailedPackages.Count
            + " sourceCleanupPolicy="
            + sourceCleanupPolicy
            + " moveMs="
            + result.MoveMs
            + " totalMs="
            + result.TotalMs);
        return result;
    }

    /// <summary>
    /// 導入の保守を、変更セッションの導入保守の終端処理として登録します。追加した譜面は新規解析、導入先の既存譜面は
    /// リソーススキャンで、一回の保守適用（一つの保存・反映・公開）にまとめます。詳細情報の生成は追加した譜面だけに行います。
    /// 追加した譜面がなく資源だけを置く入口（既所持資源の上書き）は、空の <paramref name="deferredMaintenanceCharts"/> を渡します。
    /// </summary>
    private void SetStandardInstallMaintenanceFinalizer(
        LibraryMutationOwner.LibraryMutationSession mutationSession,
        List<ChartFile> deferredMaintenanceCharts,
        ICollection<Action> postLeaseEffects,
        LibraryOperationNotices notices,
        IPackageInstallProgressWriter progressWriter = null)
    {
        ArgumentNullException.ThrowIfNull(mutationSession);
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(deferredMaintenanceCharts);
        ArgumentNullException.ThrowIfNull(postLeaseEffects);
        mutationSession.SetInstallMaintenanceFinalizer(existingCharts =>
        {
            var installedTargets = ChartStorageTargetSet.FromInstalledCharts(
                BuildEstimatedInstallMaintenanceTargets(deferredMaintenanceCharts));
            if (installedTargets.Charts.Count == 0 && existingCharts.Count == 0)
            {
                return;
            }
            var readFailures = new MaintenanceReadFailureCollector();
            try
            {
                ApplyCatalogMaintenanceUnderExistingReservation(
                    [.. installedTargets.Charts, .. existingCharts],
                    kind: MaintenanceEvaluationKind.NewAnalysis,
                    resourceHealthMutationReason: "install_package",
                    postLeaseNotificationObserver: postLeaseEffects.Add,
                    readFailures: readFailures,
                    resourceScanPaths: CreatePathSet(existingCharts),
                    progressWriter: progressWriter);
            }
            finally
            {
                // 保守の書込み保護の外で、成功でも例外でも集めた読込み失敗を操作の収集先へ加えます。
                AddMaintenanceReadFailures(readFailures, notices);
            }
            if (installedTargets.Charts.Count > 0)
            {
                BuildAndPersistInlineChartInfoForInstalledCharts(
                    "install_package_inline",
                    installedTargets.Charts,
                    postLeaseEffects.Add,
                    progressWriter: progressWriter);
            }
        });
    }

    /// <summary>保守の区分を切り替える対象の経路集合を作ります。</summary>
    private static HashSet<string> CreatePathSet(IEnumerable<ChartFile> charts)
        => [.. (charts ?? []).Where(chart => !string.IsNullOrWhiteSpace(chart?.Path)).Select(chart => chart.Path)];

    /// <summary>
    /// 資源のみ導入が成功した事実から、保守後の現在値で「新規」に加える表示パッケージを作ります。
    /// 入力パッケージの各譜面の相対ディレクトリを導入先へ写し、そのディレクトリの直下にある所持譜面を主ハッシュで解決します。
    /// 元のファイル名からは所持パスを推測せず、別ディレクトリの同じハッシュと無関係な所持譜面は含めません。
    /// 同じ所持譜面は一件にまとめ、解決結果が0件の導入では表示パッケージを作りません。
    /// </summary>
    private List<ChartPackage> CreateInstalledDisplayPackagesForResourceOnlyInstalls(IEnumerable<ResourceOnlyInstallDisplayFact> facts)
    {
        List<ResourceOnlyInstallDisplayFact> items = [.. (facts ?? []).Where(fact => fact != null)];
        if (items.Count == 0)
        {
            return [];
        }
        string[] directories = [.. items.SelectMany(fact => fact.Placements.Select(placement => placement.Directory))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        List<ChartFile> ownedCharts;
        lock (lockOwnedChartCollection)
        {
            ownedCharts = catalogOwnedCollectionOwner.Collection.CreateSnapshotForDirectChildDirectories(
                directories,
                includeWarningSnapshot: true,
                includeResourceReferences: false,
                includeScoreSnapshot: false);
        }
        var chartsByDirectory = new Dictionary<string, List<ChartFile>>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartFile chart in ownedCharts.Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.Path)))
        {
            string directory = Lr2FolderPath.NormalizeDirectoryPath(Path.GetDirectoryName(chart.Path));
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }
            if (!chartsByDirectory.TryGetValue(directory, out List<ChartFile> directoryCharts))
            {
                chartsByDirectory[directory] = directoryCharts = [];
            }
            directoryCharts.Add(chart);
        }

        List<ChartPackage> packages = [];
        foreach (ResourceOnlyInstallDisplayFact fact in items)
        {
            var matched = new Dictionary<string, ChartFile>(StringComparer.OrdinalIgnoreCase);
            foreach (ResourceOnlyInstallPlacement placement in fact.Placements)
            {
                string directory = Lr2FolderPath.NormalizeDirectoryPath(placement.Directory);
                if (string.IsNullOrWhiteSpace(directory) || !chartsByDirectory.TryGetValue(directory, out List<ChartFile> directoryCharts))
                {
                    continue;
                }
                foreach (ChartFile chart in directoryCharts.Where(chart =>
                    string.Equals(ChartLookupKey.GetPrimaryHash(chart), placement.PrimaryHash, StringComparison.OrdinalIgnoreCase)))
                {
                    matched.TryAdd(chart.Path, chart);
                }
            }
            if (matched.Count == 0)
            {
                continue;
            }
            List<PackageChartEntry> entries = [.. installDestinationStateOwner
                .OverlayRuntimeStates(matched.Values.OrderBy(chart => chart.Path, StringComparer.OrdinalIgnoreCase))
                .Select(PackageChartEntry.FromChart)
                .Where(entry => entry?.Chart != null)];
            if (entries.Count == 0)
            {
                continue;
            }
            foreach (PackageChartEntry entry in entries)
            {
                // 保守後の保存値から警告の投影を作ります。ファイルを読み直して再計算しません。
                ResourceHealthMaintenanceSnapshot health = entry.Chart.ResourceHealthMaintenanceSnapshot;
                entry.ReplaceResourceHealthProjection(health, BmsLibraryMaintenanceService.BuildResourceHealthWarnings(health));
            }
            var displayPackage = ChartPackage.FromChartEntries(entries);
            displayPackage.path = fact.DestinationDirectory;
            displayPackage.delete_parent = false;
            packages.Add(displayPackage);
        }
        return packages;
    }

    /// <summary>
    /// 導入セッションのパッケージ集合状態を必須後処理として一度だけ反映し、通知の延期scopeを呼出元へ渡します。
    /// 状態反映の失敗は必須反映失敗であり、排他解放後の延期scopeの完了と通知先の成否は別に扱います。
    /// </summary>
    private void AppendInstallCollectionSessionFinalizer(
        LibraryMutationOwner.LibraryMutationSession mutationSession,
        Action<IDisposable> publicationScopeObserver,
        Action applyCollectionState)
    {
        ArgumentNullException.ThrowIfNull(mutationSession);
        ArgumentNullException.ThrowIfNull(publicationScopeObserver);
        ArgumentNullException.ThrowIfNull(applyCollectionState);
        mutationSession.AppendRequiredDurableFinalizer(() =>
        {
            IDisposable publicationScope =
                packageLifecycleOwner.BeginCollectionMutationScope(queuePublication: true);
            publicationScopeObserver(publicationScope);
            applyCollectionState();
        });
    }

    /// <summary>sessionで成功した項目の導入前状態を解除します。保留用の明示クリアで親参照警告を再生成せず、失敗・未処理の項目は渡しません。</summary>
    private static void ClearPostInstallStateAfterSessionCommit(IEnumerable<ChartPackage> packages)
    {
        foreach (ChartPackage package in (packages ?? []).Where(package => package != null).Distinct())
        {
            foreach (PackageChartEntry entry in package.ChartEntries ?? [])
            {
                entry?.ClearPostInstallState();
            }
        }
    }


    /// <summary>
    /// 導入確定後の保守・解析対象を現在の所持正本から捕捉し、確定前のTxt等を再保存しません。
    /// 同一対象は一件へ集約し、物理成功分が正本から解決できなければ必須後処理の失敗として扱います。
    /// </summary>
    private List<ChartFile> BuildEstimatedInstallMaintenanceTargets(IEnumerable<ChartFile> charts)
    {
        var targetsByKey = new Dictionary<string, ChartFile>(StringComparer.OrdinalIgnoreCase);
        lock (lockOwnedChartCollection)
        {
            foreach (ChartFile target in NormalizeResourceMaintenanceTargetCharts(charts))
            {
                string key = target.Kind + "|" + target.Path;
                if (!string.IsNullOrWhiteSpace(target.Path))
                {
                    targetsByKey[key] = catalogOwnedCollectionOwner.Collection.ResolveCurrentChart(
                        LibraryChartRef.FromChartFile(target)) ?? throw new KeyNotFoundException();
                }
            }
        }
        return [.. targetsByKey.Values];
    }

    private static List<ChartFile> CreateAddedBmsonChartProjections(IEnumerable<ChartFile> addedCharts)
    {
        var chartsByPath = new Dictionary<string, ChartFile>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartFile chart in addedCharts ?? [])
        {
            if (chart?.Kind != ChartFileKind.Bmson)
            {
                continue;
            }
            ChartFile projected = ChartFileProjection.CaptureBasicSnapshot(
                chart,
                includeWarningSnapshot: false,
                includeScoreSnapshot: false);
            if (projected?.Kind != ChartFileKind.Bmson || string.IsNullOrWhiteSpace(projected.Path))
            {
                continue;
            }
            chartsByPath[projected.Path] = projected;
        }
        return [.. chartsByPath.Values];
    }

    /// <summary>
    /// chart file の導入先（インストール先ディレクトリ）を推定します。
    /// </summary>
    /// <param name="package">推定対象 package。loose chart の場合は null。</param>
    /// <param name="targetEntries">インストール対象の chart entry リスト（通常は同一パッケージ内の譜面群）</param>
    /// <param name="asParallel">既存フォルダの走査（各フォルダとのマッチング評価）を並列実行するかどうか</param>
    /// <param name="estimateMode">同梱を含む通常推定、または候補先だけを評価する再導入先修正</param>
    /// <remarks>
    /// 【設計意図・背景】
    /// 差分 chart package（追加の譜面データや難易度変更ファイル等）は、音源（WAV/OGGやBGA等）の実体を含まないことが多いため、
    /// そのまま独立してインストールしてもゲームプレイ時に音が鳴らないなどの不具合が生じます。
    /// ユーザーが手動で適切なベースとなる楽曲フォルダを探して統合する手間を省くべく、本ロジックでは
    /// 対象 chart file が必要とする依存ファイルのハッシュ群をキーとして、既存の全楽曲フォルダを事前フィルタリングし、
    /// 関連性が疑われるフォルダに対してのみ「仮想的に chart を配置したシミュレーション」を行います。
    /// 全てのフォルダを計算すると重すぎるため、事前のハッシュマッチで候補を絞り込むことで劇的な高速化を図りつつ、
    /// 根本的には旧来と同じく、最もファイルの依存関係が解決される（健康度/Health が高まる）フォルダを自動算出して提案します。
    /// </remarks>
    private void SearchEstimatedInstallationDirectoryForChartsCore(ChartPackage package, IEnumerable<PackageChartEntry> targetEntries, bool asParallel, ChartInstallationEstimateMode estimateMode, InstallEstimationCandidatePolicy candidatePolicy = InstallEstimationCandidatePolicy.RelatedOnly, BmsLibraryOptionsSnapshot optionsSnapshot = null)
    {
        optionsSnapshot ??= CurrentOptionsSnapshot;
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockBMSFiles.GetReaderGuard())
            {
                List<PackageChartEntry> targetEntryList = null;
                try
                {
                    targetEntryList = [.. (targetEntries ?? []).Where(entry => entry?.Chart != null)];
                    if (targetEntryList.Count == 0
                        || targetEntryList.Any(entry => !string.IsNullOrWhiteSpace(entry.Chart.InstallDestination)))
                    {
                        return;
                    }
                    foreach (PackageChartEntry entry in targetEntryList)
                    {
                        entry.AcquireResources();
                    }
                    foreach (PackageChartEntry entry in targetEntryList)
                    {
                        entry.SetSearchingStatus(isSearching: true);
                    }
                    InstallEstimationEvaluationData estimationData = EvaluateInstallEstimation(
                        package,
                        targetEntryList,
                        BmsLibraryInstallEstimationService.ResolveCandidateEvaluationDegree(asParallel),
                        estimateMode, optionsSnapshot, candidatePolicy: candidatePolicy);
                    if (estimationData.SourceSurfaceScanLimitExceeded)
                    {
                        LogSourceSurfaceScanLimitExceeded(estimationData, package?.path);
                        ApplySourceSurfaceScanLimitExceededToPackageUnsafe(package, targetEntryList, estimationData.SourceSurfaceMaxVisitedFileSystemEntryCount,
                            optionsSnapshot.ExcludeUnnecessaryInstallFiles);
                        return;
                    }
                    LogInstallEstimationEvaluation(estimationData);
                    ApplyInstallEstimationResultToEntries(targetEntryList, estimationData.Result, package,
                        optionsSnapshot.ExcludeUnnecessaryInstallFiles);
                }
                finally
                {
                    foreach (PackageChartEntry entry in targetEntryList ?? [])
                    {
                        entry?.SetSearchingStatus(isSearching: false);
                    }
                }
            }
        }
    }

    private static void ApplyPackageMixedInstallWarningsToEntries(IEnumerable<PackageChartEntry> installedEntries)
    {
        foreach (PackageChartEntry entry in (installedEntries ?? []).Where(entry => entry?.Chart != null))
        {
            entry.ClearWarningsByCategory(ChartWarningCategory.InstalledState);
            entry.SetWarning(ChartWarningKind.AlreadyInstalled);
        }
    }

    private void ApplyInstalledDestinationResolveFailedToPackageUnsafe(ChartPackage package, IEnumerable<PackageChartEntry> missingEntries,
        bool excludeUnnecessaryInstallFiles)
    {
        if (package != null)
        {
            package.DeferredEstimateReason = PendingEstimateDeferredReason.InstalledDestinationResolveFailed;
        }
        foreach (PackageChartEntry entry in (missingEntries ?? []).Where(entry => entry?.Chart != null))
        {
            entry.ApplyInstalledDestinationResolveFailed();
        }
        RefreshPendingResourceHealth(missingEntries, package, excludeUnnecessaryInstallFiles);
    }

    private void ApplySourceSurfaceScanLimitExceededToPackageUnsafe(ChartPackage package, IEnumerable<PackageChartEntry> missingEntries,
        int maxVisitedFileSystemEntryCount, bool excludeUnnecessaryInstallFiles)
    {
        if (package != null)
        {
            package.DeferredEstimateReason = PendingEstimateDeferredReason.SourceSurfaceScanLimitExceeded;
        }
        int normalizedMax = maxVisitedFileSystemEntryCount > 0
            ? maxVisitedFileSystemEntryCount
            : PackageInstallEstimationSnapshotBuilder.DefaultSourceSurfaceMaxVisitedFileSystemEntries;
        foreach (PackageChartEntry entry in (missingEntries ?? []).Where(entry => entry?.Chart != null))
        {
            entry.ApplySourceSurfaceScanLimitExceededWarning(normalizedMax);
        }
        RefreshPendingResourceHealth(missingEntries, package, excludeUnnecessaryInstallFiles);
    }

    private InstalledDirectoryLookupResult ResolveInstalledDestinationFromPackage(ChartPackage package, IReadOnlyCollection<PackageChartEntry> missingEntries,
        BmsLibraryOptionsSnapshot optionsSnapshot)
    {
        if (package == null || missingEntries == null || missingEntries.Count == 0)
        {
            return new InstalledDirectoryLookupResult
            {
                Reason = InstalledDirectoryResolveReason.InvalidInput
            };
        }
        IInstalledChartLookupIndex installedDirectoryIndex = CreateInstalledChartLookupSnapshotUnsafe();
        if (installedDirectoryIndex.HashCount == 0)
        {
            return new InstalledDirectoryLookupResult
            {
                Reason = InstalledDirectoryResolveReason.InstalledIndexEmpty
            };
        }
        BmsLibraryInstallEstimationService installEstimationService = CreateInstallEstimationService(optionsSnapshot);
        return installEstimationService.TryResolveInstalledDestinationFromPackage(package, missingEntries, installedDirectoryIndex);
    }

    /// <summary>
    /// 指定されたBMSパッケージに対して、最適な導入先ディレクトリへの推論処理をキューイングします。
    /// 既所持の混合警告は更新し、確定DSTを持つ対象群は宛先候補の再評価を省略します。
    /// （UIからのドラッグ＆ドロップ登録時などに呼び出されます）
    /// </summary>
    /// <param name="package">推定を行う chart package オブジェクト</param>
    private void SearchEstimatedInstallationDirectoryCore(ChartPackage package, InstallEstimationCandidatePolicy candidatePolicy = InstallEstimationCandidatePolicy.RelatedOnly, BmsLibraryOptionsSnapshot optionsSnapshot = null)
    {
        if (package == null)
        {
            throw new ArgumentNullException("package");
        }
        optionsSnapshot ??= CurrentOptionsSnapshot;
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockPendingInstallCharts.GetWriterGuard())
            {
                using (rwlockBMSFiles.GetReaderGuard())
                {
                    using (rwlockSongDBInstall.GetWriterGuard())
                    {
                        if (!ChartPackagesPending.Contains(package))
                        {
                            return;
                        }
                        package.DeferredEstimateReason = PendingEstimateDeferredReason.None;
                        PendingPackageChartEntryPartition partition = BuildPendingPackageChartEntryPartitionUnsafe(package);
                        if (partition.PackageEntries.Count == 0)
                        {
                            return;
                        }
                        List<PackageChartEntry> alreadyInstalledEntries = partition.AlreadyInstalledEntries;
                        List<PackageChartEntry> targetEntries = partition.ManualEstimationEntries;
                        foreach (PackageChartEntry entry in partition.MissingEntries)
                        { entry.ClearWarningsByCategory(ChartWarningCategory.InstalledState); }
                        ApplyPackageMixedInstallWarningsToEntries(alreadyInstalledEntries);
                        // 分類後の混合警告は更新し、確定済みDSTによる省略はhash照合・資源評価だけに適用します。
                        if (HasConfirmedInstallDestination(targetEntries)) { return; }

                        foreach (PackageChartEntry entry in targetEntries)
                        {
                            entry.AcquireResources();
                        }
                        // 部分既所持パッケージでは、既存譜面の実配置先を優先利用して未所持譜面の導入先を補完する。
                        if (alreadyInstalledEntries.Count > 0)
                        {
                            InstalledDirectoryLookupResult resolution = ResolveInstalledDestinationFromPackage(package, targetEntries, optionsSnapshot);
                            LogMixedPackageResolution(resolution, package.path, targetEntries.Count);
                            if (resolution.Success)
                            {
                                InstallEstimationEvaluationData hashEstimation = EvaluateInstalledChartHashDestination(resolution.InstallDirectory, targetEntries, optionsSnapshot: optionsSnapshot, package: package, candidatePolicy: candidatePolicy);
                                if (hashEstimation.SourceSurfaceScanLimitExceeded)
                                {
                                    LogSourceSurfaceScanLimitExceeded(hashEstimation, package.path);
                                    ApplySourceSurfaceScanLimitExceededToPackageUnsafe(package, targetEntries, hashEstimation.SourceSurfaceMaxVisitedFileSystemEntryCount,
                                        optionsSnapshot.ExcludeUnnecessaryInstallFiles);
                                    return;
                                }
                                LogInstallEstimationEvaluation(hashEstimation);
                                ApplyInstallEstimationResultToEntries(targetEntries, hashEstimation.Result, package,
                                    optionsSnapshot.ExcludeUnnecessaryInstallFiles);
                                return;
                            }
                            if (resolution.Reason == InstalledDirectoryResolveReason.MultipleCandidateDirectories)
                            {
                                if (!HasUsableDirectoryLookupCache(
                                    libraryResourceIndexOwner.CaptureSnapshot().DirectoryLookupCache))
                                {
                                    LogInstallPerformance("mixed_package_resolve failed reason=resource_index_unavailable missing=" + targetEntries.Count + " candidateDirs=" + resolution.CandidateDirectoryCount);
                                    ApplyInstalledDestinationResolveFailedToPackageUnsafe(package, targetEntries, optionsSnapshot.ExcludeUnnecessaryInstallFiles);
                                    return;
                                }
                                InstallEstimationEvaluationData estimationData = EvaluateInstallEstimation(
                                    package,
                                    targetEntries,
                                    BmsLibraryInstallEstimationService.ResolveCandidateEvaluationDegree(asParallel: true),
                                    ChartInstallationEstimateMode.Normal,
                                    optionsSnapshot: optionsSnapshot,
                                    candidateDirectoryOverride: resolution.CandidateDirectories,
                                    candidateDirectoryUniquePrimaryHashCountResolver: resolution.GetCandidateDirectoryUniquePrimaryHashCount,
                                    markInstalledDestinationAmbiguous: true, candidatePolicy: candidatePolicy);
                                if (estimationData.SourceSurfaceScanLimitExceeded)
                                {
                                    LogSourceSurfaceScanLimitExceeded(estimationData, package?.path);
                                    ApplySourceSurfaceScanLimitExceededToPackageUnsafe(package, targetEntries, estimationData.SourceSurfaceMaxVisitedFileSystemEntryCount,
                                        optionsSnapshot.ExcludeUnnecessaryInstallFiles);
                                    return;
                                }
                                LogInstallEstimationEvaluation(estimationData);
                                if (estimationData.Result?.HasViableDestination == true)
                                {
                                    ApplyInstallEstimationResultToEntries(targetEntries, estimationData.Result, package,
                                        optionsSnapshot.ExcludeUnnecessaryInstallFiles);
                                }
                                else
                                {
                                    ApplyInstalledDestinationResolveFailedToPackageUnsafe(package, targetEntries, optionsSnapshot.ExcludeUnnecessaryInstallFiles);
                                }
                                return;
                            }
                            LogInstallPerformance("mixed_package_resolve failed reason=installed_destination_unresolved missing=" + targetEntries.Count);
                            ApplyInstalledDestinationResolveFailedToPackageUnsafe(package, targetEntries, optionsSnapshot.ExcludeUnnecessaryInstallFiles);
                            return;
                        }
                        if (targetEntries.Count > 0)
                        {
                            SearchEstimatedInstallationDirectoryForChartsCore(package, targetEntries, asParallel: true, ChartInstallationEstimateMode.Normal, candidatePolicy, optionsSnapshot);
                        }
                    }
                }
            }
        }
    }

    /// <summary>一つの保留パッケージの導入先を推定して反映し、進捗の終端まで実行します。</summary>
    /// <param name="package">推定対象の保留パッケージ。</param>
    /// <exception cref="ArgumentNullException"><paramref name="package"/>がnullです。</exception>
    /// <remarks>
    /// 呼出元は共通論理受付を取得し、既存試聴の停止終端を確認してから、復帰または例外終端まで受付を保持します。
    /// このAPIは受付を取り直さず、取消トークンも受け取りません。評価失敗は元例外で伝播し、適用済み結果を巻き戻しません。
    /// </remarks>
    public void SearchEstimatedInstallationDirectory(ChartPackage package)
        => SearchEstimatedInstallationDirectory(package, InstallEstimationCandidatePolicy.RelatedOnly);

    /// <summary>一操作の候補表示方針を指定して単一パッケージを推定します。</summary>
    internal void SearchEstimatedInstallationDirectory(ChartPackage package, InstallEstimationCandidatePolicy candidatePolicy)
    {
        if (package == null)
        {
            throw new ArgumentNullException("package");
        }
        BmsLibraryOptionsSnapshot optionsSnapshot = CurrentOptionsSnapshot;
        var stopwatch = Stopwatch.StartNew();
        string displayName = PendingInstallEstimateBatchRequest.GetDisplayName(package.path);
        LogInstallPerformance("manual_estimate_progress start kind=package total=1 current=" + displayName);
        SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, 1, 0, package.path);
        try
        {
            {
                SearchEstimatedInstallationDirectoryCore(package, candidatePolicy, optionsSnapshot);
            }
            SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, 1, 1, package.path);
        }
        finally
        {
            stopwatch.Stop();
            ClearInstallEstimationProgress();
            LogInstallPerformance("manual_estimate_progress done kind=package total=1 elapsedMs=" + stopwatch.ElapsedMilliseconds);
        }
    }

    /// <summary>指定した保留パッケージの導入先を推定して反映し、開始済み評価と進捗の終端まで待ちます。</summary>
    /// <param name="packages">推定対象。null要素は除外し、空の場合は変更しません。</param>
    /// <exception cref="ArgumentNullException"><paramref name="packages"/>がnullです。</exception>
    /// <remarks>
    /// 呼出元は共通論理受付と既存試聴の停止を所有し、復帰または例外終端まで受付を保持します。
    /// 単一対象は候補内並列、複数対象はパッケージ外側並列で処理します。取消トークンは受け取りません。
    /// 最初の評価例外を観測すると追加評価と未適用結果の反映を停止し、開始済み評価を全て待って例外を伝播します。
    /// 適用済み結果は保持し、未適用結果は次の明示推定対象として残します。
    /// </remarks>
    public void SearchEstimatedInstallationDirectory(IEnumerable<ChartPackage> packages)
        => SearchEstimatedInstallationDirectory(packages, InstallEstimationCandidatePolicy.RelatedOnly);

    /// <summary>同じ操作方針と設定スナップショットで複数パッケージを推定します。</summary>
    internal void SearchEstimatedInstallationDirectory(IEnumerable<ChartPackage> packages, InstallEstimationCandidatePolicy candidatePolicy)
        => SearchEstimatedInstallationDirectoryPackagesCore(packages, candidatePolicy, CurrentOptionsSnapshot);

    /// <summary>一回捕捉した設定と候補方針で、パッケージ群の後に独立譜面群を推定します。各群の既存の評価・反映・進捗終端を保ちます。</summary>
    /// <param name="packages">推定するパッケージ群。null要素は除外します。</param>
    /// <param name="looseEntries">所属パッケージの再評価を行わない独立譜面群。</param>
    /// <param name="candidatePolicy">この操作だけに適用する候補表示方針。</param>
    /// <remarks>呼出元が共通論理受付と既存試聴の停止を所有します。群の途中で設定が変更されても後続評価へ取り込みません。</remarks>
    internal void SearchEstimatedInstallationDirectory(IEnumerable<ChartPackage> packages, IEnumerable<PackageChartEntry> looseEntries, InstallEstimationCandidatePolicy candidatePolicy)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(looseEntries);
        BmsLibraryOptionsSnapshot optionsSnapshot = CurrentOptionsSnapshot;
        SearchEstimatedInstallationDirectoryPackagesCore(packages, candidatePolicy, optionsSnapshot);
        SearchEstimatedInstallationDirectoryForLooseChartsCore(looseEntries, candidatePolicy, true, optionsSnapshot);
    }

    /// <summary>入口が捕捉した設定を再取得せず、パッケージ群の既存pipelineへ渡します。</summary>
    private void SearchEstimatedInstallationDirectoryPackagesCore(IEnumerable<ChartPackage> packages, InstallEstimationCandidatePolicy candidatePolicy, BmsLibraryOptionsSnapshot optionsSnapshot)
    {
        if (packages == null)
        {
            throw new ArgumentNullException("packages");
        }
        List<ChartPackage> packageList = [.. packages.Where(package => package != null)];
        if (packageList.Count == 0)
        {
            return;
        }
        var stopwatch = Stopwatch.StartNew();
        LogInstallPerformance("manual_estimate_progress start kind=packages total=" + packageList.Count);
        try
        {
            if (packageList.Count == 1)
            {
                SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, 1, 0, packageList[0].path);
                {
                    SearchEstimatedInstallationDirectoryCore(packageList[0], candidatePolicy, optionsSnapshot);
                }
                SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, 1, 1, packageList[0].path);
            }
            else
            {
                ProcessManualPackageEstimateBatch(packageList, candidatePolicy, optionsSnapshot);
            }
        }
        finally
        {
            stopwatch.Stop();
            ClearInstallEstimationProgress();
            LogInstallPerformance("manual_estimate_progress done kind=packages total=" + packageList.Count + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
        }
    }

    /// <summary>既存の推定対象群に確定DSTが残る間は、hash照合・資源取得を含む宛先候補評価と適用を省略します。既所持分類・警告更新は別に行います。</summary>
    private static bool HasConfirmedInstallDestination(IEnumerable<PackageChartEntry> targetEntries)
        => targetEntries.Any(entry => !string.IsNullOrWhiteSpace(entry.Chart.InstallDestination));

    private void ProcessManualPackageEstimateBatch(IReadOnlyList<ChartPackage> packageList, InstallEstimationCandidatePolicy candidatePolicy, BmsLibraryOptionsSnapshot optionsSnapshot)
    {
        if (packageList == null || packageList.Count == 0)
        {
            return;
        }
        var request = new PendingInstallEstimateBatchRequest(
            PendingInstallEstimateBatchSource.ManualReestimate,
            packageList,
            PendingInstallEstimateBatchRequest.GetDisplayName(packageList.FirstOrDefault()?.path), optionsSnapshot: optionsSnapshot, candidatePolicy: candidatePolicy);
        string source = ToPendingEstimateBatchSourceLogValue(request.Source);
        int lowConfidenceCount = 0;
        int completed = 0;
        PerformanceInteraction? firstVisibleInteraction = null;
        var executionPolicy = InstallEstimationExecutionPolicy.ForManualBatch();
        var stopwatch = Stopwatch.StartNew();
        LogInstallPerformance("pending_estimate_batch start source=" + source + " packages=" + request.PackageCount + " totalPackages=" + request.TotalPackageCount + " deferredPackages=" + request.DeferredPackageCount + " packageDegree=" + executionPolicy.WorkItemDegree + " display=" + (request.DisplayName ?? string.Empty));
        {
            SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, request.PackageCount, 0, request.Packages[0].path);
            PendingInstallEstimateBatchCapture evaluationCapture =
                CapturePendingInstallEstimateBatch(request);
            ProcessPendingInstallEstimateEvaluationPipeline(
                request,
                source,
                CancellationToken.None,
                evaluationCapture.Context,
                evaluationCapture.Requests,
                executionPolicy,
                ref completed,
                ref lowConfidenceCount,
                ref firstVisibleInteraction);
        }
        stopwatch.Stop();
        LogInstallPerformance("pending_estimate_batch done source=" + source + " packages=" + request.PackageCount + " totalPackages=" + request.TotalPackageCount + " deferredPackages=" + request.DeferredPackageCount + " packageDegree=" + executionPolicy.WorkItemDegree + " estimated=" + completed + " completed=" + completed + " elapsedMs=" + stopwatch.ElapsedMilliseconds + " lowConfidence=" + lowConfidenceCount);
    }

    private void SearchEstimatedInstallationDirectoryCore(PackageChartEntry chartEntry, bool asParallel = true, bool fixMode = false, InstallEstimationCandidatePolicy candidatePolicy = InstallEstimationCandidatePolicy.RelatedOnly, BmsLibraryOptionsSnapshot optionsSnapshot = null)
    {
        if (chartEntry?.Chart == null)
        {
            throw new ArgumentNullException("chartEntry");
        }
        optionsSnapshot ??= CurrentOptionsSnapshot;
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockPendingInstallCharts.GetWriterGuard())
            {
                ClearDeferredEstimateReasonForEntriesUnsafe([chartEntry]);
            }
        }
        if (!fixMode && !string.IsNullOrWhiteSpace(chartEntry.Chart.InstallDestination)) { return; }
        bool resolvedInstalledDirectory = false;
        if (!fixMode && chartEntry.Chart.Kind == ChartFileKind.Bmson)
        {
            using (rwlockBMSFilesInitializedAll.GetReaderGuard())
            {
                using (rwlockPendingInstallCharts.GetReaderGuard())
                {
                    if (ContainsInstalledChartUnsafe(chartEntry.Chart))
                    {
                        List<string> installedDirectories = GetDistinctInstalledDirectoriesForChartUnsafe(chartEntry.Chart);
                        if (installedDirectories.Count == 1)
                        {
                            InstallEstimationEvaluationData hashEstimation = EvaluateInstalledChartHashDestination(installedDirectories[0], [chartEntry], optionsSnapshot: optionsSnapshot, candidatePolicy: candidatePolicy);
                            LogInstallEstimationEvaluation(hashEstimation);
                            ApplyInstallEstimationResultToEntries([chartEntry], hashEstimation.Result, package: null,
                                optionsSnapshot.ExcludeUnnecessaryInstallFiles);
                            resolvedInstalledDirectory = true;
                        }
                    }
                }
            }
            if (resolvedInstalledDirectory)
            {
                return;
            }
        }
        SearchEstimatedInstallationDirectoryForChartsCore(null, [chartEntry], asParallel, fixMode ? ChartInstallationEstimateMode.ReinstallCorrection : ChartInstallationEstimateMode.Normal, candidatePolicy, optionsSnapshot);
    }

    /// <summary>一つの保留譜面の導入先を推定して反映し、評価と進捗の終端まで実行します。</summary>
    /// <param name="chartEntry">推定対象の保留譜面。</param>
    /// <param name="asParallel">候補評価の並列化を許可する場合はtrue。</param>
    /// <param name="fixMode">再導入補正の候補規則を使う場合はtrue。</param>
    /// <exception cref="ArgumentNullException">対象または対象譜面がnullです。</exception>
    /// <remarks>
    /// 呼出元は共通論理受付を取得し、既存試聴の停止終端を確認してから、復帰または例外終端まで受付を保持します。
    /// このAPIは受付を取り直さず、取消トークンも受け取りません。評価失敗は元例外で伝播し、適用済み結果を巻き戻しません。
    /// </remarks>
    internal void SearchEstimatedInstallationDirectory(PackageChartEntry chartEntry, bool asParallel = true, bool fixMode = false)
    {
        if (chartEntry?.Chart == null)
        {
            throw new ArgumentNullException(nameof(chartEntry));
        }
        BmsLibraryOptionsSnapshot optionsSnapshot = CurrentOptionsSnapshot;
        var stopwatch = Stopwatch.StartNew();
        string displayName = PendingInstallEstimateBatchRequest.GetDisplayName(chartEntry.Chart.Path);
        LogInstallPerformance("manual_estimate_progress start kind=chart total=1 current=" + displayName);
        SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, 1, 0, chartEntry.Chart.Path);
        try
        {
            {
                SearchEstimatedInstallationDirectoryCore(chartEntry, asParallel, fixMode, optionsSnapshot: optionsSnapshot);
            }
            SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, 1, 1, chartEntry.Chart.Path);
        }
        finally
        {
            stopwatch.Stop();
            ClearInstallEstimationProgress();
            LogInstallPerformance("manual_estimate_progress done kind=chart total=1 elapsedMs=" + stopwatch.ElapsedMilliseconds);
        }
    }

    /// <summary>保留譜面を所属パッケージと独立譜面へまとめ、推定結果の反映と全評価終端まで実行します。</summary>
    /// <param name="chartEntries">推定対象。null譜面は除外し、空の場合は変更しません。</param>
    /// <param name="asParallel">独立譜面の候補評価の並列化を許可する場合はtrue。</param>
    /// <param name="fixMode">再導入補正の候補規則を使う場合はtrue。</param>
    /// <exception cref="ArgumentNullException"><paramref name="chartEntries"/>がnullです。</exception>
    /// <remarks>
    /// 呼出元は共通論理受付を取得し、既存試聴の停止終端を確認してから、復帰または例外終端まで受付を保持します。
    /// このAPIは受付を取り直さず、取消トークンも受け取りません。評価失敗は元例外で伝播し、適用済み結果を巻き戻しません。
    /// </remarks>
    internal void SearchEstimatedInstallationDirectory(IEnumerable<PackageChartEntry> chartEntries, bool asParallel = true, bool fixMode = false)
    {
        if (chartEntries == null)
        {
            throw new ArgumentNullException(nameof(chartEntries));
        }
        List<PackageChartEntry> targetEntries = [.. chartEntries.Where(entry => entry?.Chart != null)];
        if (targetEntries.Count == 0)
        {
            return;
        }
        BmsLibraryOptionsSnapshot optionsSnapshot = CurrentOptionsSnapshot;
        var stopwatch = Stopwatch.StartNew();
        LogInstallPerformance("manual_estimate_progress start kind=charts total=" + targetEntries.Count);
        try
        {
            List<ChartPackage> packageTargets;
            using (rwlockPendingInstallCharts.GetReaderGuard())
            {
                packageTargets = [.. ChartPackagesPending.Where(package => package != null && PackageContainsAnyChartTarget(package, targetEntries))];
            }
            List<PackageChartEntry> looseEntries = [.. targetEntries
                .Where(entry => !PackageTargetsContainChartEntry(packageTargets, entry))];
            if (!fixMode && looseEntries.Count == 0 && packageTargets.Count > 1)
            {
                ProcessManualPackageEstimateBatch(packageTargets, InstallEstimationCandidatePolicy.RelatedOnly, optionsSnapshot);
            }
            else
            {
                List<object> workItems = [.. packageTargets.Cast<object>()
, .. looseEntries.Cast<object>()];
                int totalWorkCount = workItems.Count;
                {
                    for (int i = 0; i < totalWorkCount; i++)
                    {
                        object workItem = workItems[i];
                        string path = workItem is ChartPackage package ? package.path : ((PackageChartEntry)workItem).Chart.Path;
                        SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, totalWorkCount, i, path);
                        if (workItem is ChartPackage targetPackage)
                        {
                            SearchEstimatedInstallationDirectoryCore(targetPackage, optionsSnapshot: optionsSnapshot);
                        }
                        else
                        {
                            SearchEstimatedInstallationDirectoryCore((PackageChartEntry)workItem, asParallel, fixMode, optionsSnapshot: optionsSnapshot);
                        }
                        SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, totalWorkCount, i + 1, path);
                    }
                }
            }
        }
        finally
        {
            stopwatch.Stop();
            ClearInstallEstimationProgress();
            LogInstallPerformance("manual_estimate_progress done kind=charts total=" + targetEntries.Count + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
        }
    }

    /// <summary>パッケージ再評価を行わず、指定した独立保留譜面の導入先を順に推定して反映します。</summary>
    /// <param name="chartEntries">推定対象。null譜面は除外し、空の場合は変更しません。</param>
    /// <param name="asParallel">各譜面の候補評価の並列化を許可する場合はtrue。</param>
    /// <exception cref="ArgumentNullException"><paramref name="chartEntries"/>がnullです。</exception>
    /// <remarks>
    /// 呼出元は共通論理受付を取得し、既存試聴の停止終端を確認してから、復帰または例外終端まで受付を保持します。
    /// このAPIは受付を取り直さず、取消トークンも受け取りません。評価失敗は元例外で伝播し、適用済み結果を巻き戻しません。
    /// </remarks>
    internal void SearchEstimatedInstallationDirectoryForLooseCharts(IEnumerable<PackageChartEntry> chartEntries, bool asParallel = true)
        => SearchEstimatedInstallationDirectoryForLooseChartsCore(chartEntries, InstallEstimationCandidatePolicy.RelatedOnly, asParallel, CurrentOptionsSnapshot);

    /// <summary>同じ操作方針で独立保留譜面を推定します。設定は群の開始時に捕捉します。</summary>
    internal void SearchEstimatedInstallationDirectoryForLooseCharts(IEnumerable<PackageChartEntry> chartEntries, InstallEstimationCandidatePolicy candidatePolicy)
        => SearchEstimatedInstallationDirectoryForLooseChartsCore(chartEntries, candidatePolicy, true, CurrentOptionsSnapshot);

    /// <summary>単独入口または複合入口で捕捉した設定を独立譜面群全体へ渡します。</summary>
    private void SearchEstimatedInstallationDirectoryForLooseChartsCore(IEnumerable<PackageChartEntry> chartEntries, InstallEstimationCandidatePolicy candidatePolicy, bool asParallel, BmsLibraryOptionsSnapshot optionsSnapshot)
    {
        if (chartEntries == null)
        {
            throw new ArgumentNullException("chartEntries");
        }
        List<PackageChartEntry> targetEntries = [.. chartEntries.Where(entry => entry?.Chart != null)];
        if (targetEntries.Count == 0)
        {
            return;
        }
        var stopwatch = Stopwatch.StartNew();
        LogInstallPerformance("manual_estimate_progress start kind=loose_files total=" + targetEntries.Count);
        try
        {
            {
                int totalWorkCount = targetEntries.Count;
                for (int i = 0; i < totalWorkCount; i++)
                {
                    PackageChartEntry targetEntry = targetEntries[i];
                    SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, totalWorkCount, i, targetEntry.Chart.Path);
                    SearchEstimatedInstallationDirectoryCore(targetEntry, asParallel, candidatePolicy: candidatePolicy, optionsSnapshot: optionsSnapshot);
                    SetInstallEstimationProgress(InstallEstimationProgressSource.ManualReestimate, totalWorkCount, i + 1, targetEntry.Chart.Path);
                }
            }
        }
        finally
        {
            stopwatch.Stop();
            ClearInstallEstimationProgress();
            LogInstallPerformance("manual_estimate_progress done kind=loose_files total=" + targetEntries.Count + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// 指定された pending package 群を、インストール先ディレクトリへ強制インストールします。
    /// 承認が必要な対象の判断を <paramref name="approveNormalInstallOverride"/> で全体に与えます。判断を渡さない要求は
    /// <see cref="ForceInstallPendingPackagesWithReceipt"/> と同じく、承認が必要な対象があれば変更前に失敗します。
    /// </summary>
    /// <param name="notices">この操作の案内の収集先。呼出元が操作の終了後に取得して表示します。</param>
    internal void ForceInstallPendingPackages(IEnumerable<ChartPackage> packages, bool? approveNormalInstallOverride,
        LibraryOperationNotices notices)
    {
        ISet<ChartPackage> approvedNormalInstallOverridePackages = null;
        if (approveNormalInstallOverride == true)
        {
            approvedNormalInstallOverridePackages = new HashSet<ChartPackage>((packages ?? []).Where(package => package != null));
        }
        _ = ForceInstallPendingPackagesWithReceipt(
            packages,
            approveNormalInstallOverride,
            approvedNormalInstallOverridePackages,
            notices);
    }

    /// <summary>保留導入の固定対象から実物理scopeを準備します。推定先導入では同梱物を一回列挙した準備も返し、呼出元が同じ操作のP取得から実行まで受け渡します。</summary>
    internal (IReadOnlyList<string> Paths, IReadOnlyDictionary<ChartPackage, string> Destinations, BmsLibraryOptionsSnapshot Options, PendingEstimatedInstallPreparation EstimatedInstallPreparation)
        PreparePendingPackagePhysicalScope(IReadOnlyList<ChartPackage> packages, bool forceInstall, bool overwriteResources, BmsLibraryOptionsSnapshot preparedOptions = null)
    {
        BmsLibraryOptionsSnapshot options = preparedOptions ?? CurrentOptionsSnapshot;
        if (!forceInstall && !overwriteResources)
        {
            PendingEstimatedInstallPreparation prepared = PreparePendingEstimatedInstall(packages, options);
            return (prepared.PhysicalScopes.Values.SelectMany(scope => scope).ToArray(), new Dictionary<ChartPackage, string>(), options, prepared);
        }
        Dictionary<ChartPackage, string> destinations = [];
        List<string> paths = [];
        InstalledChartLookupIndexSnapshot installed = null;
        if (overwriteResources)
        {
            using (rwlockBMSFiles.GetReaderGuard()) { installed = CreateInstalledChartLookupSnapshotUnsafe(); }
        }
        HashSet<string> reserved = new(StringComparer.OrdinalIgnoreCase);
        foreach (ChartPackage package in packages)
        {
            if (BmsLibraryPackageInstallService.IsInstallBlockedByResourceBearingNestedCharts(package)
                || (options.ExcludeUnnecessaryInstallFiles && !BmsLibraryPackageInstallService.EnumeratePendingInstallEntries(package, true).Any())) { continue; }
            paths.Add(package.path);
            if (package.delete_parent) { paths.Add(System.IO.Path.GetDirectoryName(package.path)); }
            if (forceInstall)
            {
                string destination = packageInstallService.PrepareInstallDestination(package, null, options,
                    (charts, root) => CreateChartFolderPathFromCharts(charts, root, options), reserved);
                destinations[package] = destination;
                paths.Add(destination);
            }
            else if (overwriteResources)
            {
                InstalledOnlyPackageResolutionResult resolution = CreateInstallEstimationService(options).TryPrepareInstalledOnlyPackageDestination(package, installed);
                if (resolution.Success) { paths.Add(resolution.DestinationDirectory); }
            }
            else { paths.AddRange(package.ChartEntries.Select(entry => entry.Chart?.InstallDestination)); }
        }
        return (paths.ToArray(), destinations, options, null);
    }

    /// <summary>
    /// 保留パッケージを新規として導入し、変更結果と必要に応じて呼出元で通知する情報を返します。
    /// true は全対象の事前承認、false は承認集合だけの導入を表し、null は設定に従って確認します。
    /// 導入先設定済みの対象は確認設定によらず承認が必要です。外側の受理済み操作は同じL/Pと準備宛先を借用します。
    /// 承認が必要な対象を含むのに、true/false も承認の集合も渡されない要求は、必要な判断が欠けた要求として、
    /// 確認を表示せず物理処理の前に <see cref="InvalidOperationException"/> で全体を失敗させます。
    /// 判断を渡す責任は呼出元（確認を表示する所有者）にあり、未選択で閉じた確認は呼出元が不承認として渡します。
    /// 準備済み設定・宛先は同じ操作で消費し、確定済み成功を後続失敗で戻しません。
    /// </summary>
    /// <param name="notices">この操作の案内の収集先。呼出元が操作の終了後に取得して、受付の解放後に表示します。</param>
    internal LibraryMutationSessionReceipt ForceInstallPendingPackagesWithReceipt(
        IEnumerable<ChartPackage> packages,
        bool? approveNormalInstallOverride,
        ISet<ChartPackage> approvedNormalInstallOverridePackages,
        LibraryOperationNotices notices,
        bool reportAtTerminal = false, LibraryFileMutationCapability capability = null,
        IReadOnlyDictionary<ChartPackage, string> preparedDestinations = null, BmsLibraryOptionsSnapshot preparedOptions = null)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        ArgumentNullException.ThrowIfNull(notices);
        if (TryBlockCatalogFileMutation(nameof(ForceInstallPendingPackages), notices, capability: capability))
        {
            return LibraryMutationSessionReceipt.Empty;
        }
        BmsLibraryOptionsSnapshot options = preparedOptions ?? CurrentOptionsSnapshot;
        bool hasInitializedBmsFiles;
        List<ChartPackage> pendingPackageSnapshot;
        List<ChartPackage> installedPackageSnapshot;
        InstalledChartLookupIndexSnapshot installedChartHashSnapshot;
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        using (rwlockPendingInstallCharts.GetReaderGuard())
        using (rwlockBMSFiles.GetReaderGuard())
        {
            hasInitializedBmsFiles = BmsCharts != null;
            pendingPackageSnapshot = [.. ChartPackagesPending.Where(package => package != null)];
            installedPackageSnapshot = [.. ChartPackagesInstalled.Where(package => package != null)];
            installedChartHashSnapshot = CreateInstalledChartLookupSnapshotUnsafe();
        }
        if (!hasInitializedBmsFiles)
        {
            return LibraryMutationSessionReceipt.Empty;
        }

        // 通常導入の承認は利用者の判断であり、変更の作業ではありません。受付前の不変な保留の写しから
        // 呼出元が渡した判断だけで決め、モデルは確認を表示しません。
        var approvedNormalInstallPackages = new HashSet<ChartPackage>();
        foreach (ChartPackage requestedPackage in packageInstallService.DeduplicatePackagesByPathOrReference(packages))
        {
            ChartPackage pendingPackage = pendingPackageSnapshot.FirstOrDefault(package =>
                ReferenceEquals(package, requestedPackage)
                || (!string.IsNullOrWhiteSpace(package?.path)
                    && !string.IsNullOrWhiteSpace(requestedPackage?.path)
                    && string.Equals(package.path, requestedPackage.path, StringComparison.OrdinalIgnoreCase)));
            if (pendingPackage == null || BmsLibraryPackageInstallService.IsInstallBlockedByResourceBearingNestedCharts(pendingPackage))
            {
                continue;
            }
            List<PackageChartEntry> entries = [.. BmsLibraryPackageInstallService.EnumeratePendingInstallEntries(
                pendingPackage, options.ExcludeUnnecessaryInstallFiles)];
            if (options.ExcludeUnnecessaryInstallFiles && entries.Count == 0) { continue; }
            bool hasInstallDestination = entries.Any(entry => !string.IsNullOrWhiteSpace(entry.Chart.InstallDestination));
            bool approvalRequired = hasInstallDestination || options.ShowNewPackageInstallConfirmMsg;
            if (approvalRequired && approveNormalInstallOverride == null && approvedNormalInstallOverridePackages == null)
            {
                throw new InvalidOperationException(
                    "Normal-install override approval is required but no decision was supplied: " + pendingPackage.path);
            }
            bool approved = (approveNormalInstallOverride != false && !approvalRequired)
                || approvedNormalInstallOverridePackages?.Contains(pendingPackage) == true
                || approvedNormalInstallOverridePackages?.Any(package =>
                    package != null
                    && !string.IsNullOrWhiteSpace(package.path)
                    && string.Equals(package.path, pendingPackage.path, StringComparison.OrdinalIgnoreCase)) == true
                || approveNormalInstallOverride == true;
            if (approved)
            {
                approvedNormalInstallPackages.Add(pendingPackage);
            }
        }
        LibraryFileMutationLease mutationReservation = TryBeginCatalogFileMutationPreservingBusyFailure(
            nameof(ForceInstallPendingPackages),
            notices, capability: capability);
        if (mutationReservation == null)
        {
            return LibraryMutationSessionReceipt.Empty;
        }
        List<Action> postLeaseEffects = [];
        List<Action> diagnosticEffects = [];
        ForceInstallBatchResult result = null;
        IReadOnlyList<Func<Action>> packageEntryNotificationDeferrals =
            DeferPackageEntryNotifications(approvedNormalInstallPackages.SelectMany(package => package.ChartEntries));
        postLeaseEffects.Add(() =>
        {
            if (result?.SessionReceipt is LibraryMutationSessionReceipt terminal
                && (!terminal.DurableCommit || terminal.HasDurableFinalizationFailure))
            {
                DiscardPackageEntryNotificationPublication(packageEntryNotificationDeferrals);
                return;
            }
            QueuePackageEntryNotificationPublication(packageEntryNotificationDeferrals);
        });
        Exception primaryFailure = null;
        try
        {
            try
            {
                using LibraryFileMutationCapability mutationCapability =
                    mutationReservation.CreateMutationCapability();
                using LibraryMutationOwner.LibraryMutationSession mutationSession =
                    libraryMutationOwner.BeginLibraryMutationSession(
                        mutationCapability,
                        "install_package",
                        postLeaseEffects,
                        notices);
                List<ChartFile> deferredMaintenanceCharts = [];
                SetStandardInstallMaintenanceFinalizer(
                    mutationSession,
                    deferredMaintenanceCharts,
                    postLeaseEffects,
                    notices);
                IReadOnlyList<PendingInstallInputReference> installInputReferences = options.ExcludeUnnecessaryInstallFiles
                    && (options.DeletePendingPackageSourceAfterInstall || approvedNormalInstallPackages.Any(package => TempDirectoryPublisher.IsManagedPath(package.path)))
                    ? PendingInstallInputProtection.CaptureReferences(pendingPackageSnapshot)
                    : null;
                result = packageInstallService.ForceInstallPackagesForMutationSession(
                    packages,
                    pendingPackageSnapshot,
                    pendingPackage => approvedNormalInstallPackages.Contains(pendingPackage),
                    (packagesToInstall, sessionSuccessLookup) => PrepareInstallPackagesForMutationSession(
                        packagesToInstall,
                        mutationSession,
                        notices,
                        sourceCleanupPolicy: options.DeletePendingPackageSourceAfterInstall
                            ? PackageSourceCleanupPolicy.DeleteVerifiedResidualContents
                            : PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                        deferredMaintenanceCharts: deferredMaintenanceCharts,
                        diagnosticEffectObserver: diagnosticEffects.Add,
                        reportAtTerminal: reportAtTerminal,
                        existingHashes: sessionSuccessLookup,
                        independentOwnershipLookup: sessionSuccessLookup,
                        optionsSnapshot: options, preparedDestinations: preparedDestinations,
                        installInputReferences: installInputReferences),
                    mutationSession,
                    installedChartHashSnapshot,
                    installedChartHashSnapshot,
                    info => NLogWrapper.FileLogger?.Info(info), options.ExcludeUnnecessaryInstallFiles);

                PendingPackageMutationDelta pendingMutationDelta = null;
                if (result.PendingPackagesToRemove.Count > 0)
                {
                    pendingMutationDelta = packageInstallService.BuildPendingPackageMutationDelta(
                        pendingPackageSnapshot,
                        packagesToRemove: result.PendingPackagesToRemove);
                    pendingMutationDelta.InstallPathsToDelete.Clear();
                }
                List<ChartPackage> installedPackages = [.. installedPackageSnapshot];
                var installedSet = new HashSet<ChartPackage>(installedPackages);
                int installedAdded = 0;
                foreach (ChartPackage deferredInstalledPackage in result.DeferredInstalledPackages)
                {
                    if (deferredInstalledPackage != null && installedSet.Add(deferredInstalledPackage))
                    {
                        installedPackages.Add(deferredInstalledPackage);
                        installedAdded++;
                    }
                }
                if (result.PendingPackagesToRemove.Count > 0
                    || installedAdded > 0
                    || result.PackagesToClearInstallDestinations.Count > 0)
                {
                    AppendInstallCollectionSessionFinalizer(
                        mutationSession,
                        scope => postLeaseEffects.Add(scope.Dispose),
                        () =>
                        {
                            if (result.PendingPackagesToRemove.Count > 0)
                            {
                                packageLifecycleOwner.ApplyPendingPackageMutationDelta(pendingMutationDelta);
                            }
                            if (installedAdded > 0)
                            {
                                packageLifecycleOwner.ReplaceInstalledPackages(installedPackages);
                            }
                            ClearPostInstallStateAfterSessionCommit(
                                result.PackagesToClearInstallDestinations);
                        });
                }

                LibraryMutationSessionReceipt sessionReceipt = mutationSession.Commit();
                result.SessionReceipt = sessionReceipt;
                if (result.Requested == 0)
                {
                    return sessionReceipt;
                }

                diagnosticEffects.Add(
                    () => NLogWrapper.FileLogger?.Info("force_install_batch start requested=" + result.Requested));
                diagnosticEffects.Add(
                    () => NLogWrapper.FileLogger?.Info("force_install_batch summary requested=" + result.Requested + " processed=" + result.Processed + " succeeded=" + result.Succeeded + " failed=" + result.Failed + " skipped=" + result.Skipped + " pendingRemoved=" + (sessionReceipt.DurableCommit && !sessionReceipt.HasDurableFinalizationFailure ? result.PendingPackagesToRemove.Count : 0) + " installedAdded=" + (sessionReceipt.DurableCommit && !sessionReceipt.HasDurableFinalizationFailure ? installedAdded : 0)));
                return sessionReceipt;
            }
            catch (Exception exception)
            {
                primaryFailure = exception;
            }
        }
        finally
        {
            mutationReservation.Dispose();
            Exception terminalFailure = null;
            try
            {
                FlushPostLeaseEffects(postLeaseEffects, diagnosticEffects);
            }
            catch (Exception exception)
            {
                terminalFailure = exception;
            }
            if (primaryFailure != null && terminalFailure != null)
            {
                NLogWrapper.FileLogger?.Warn(
                    terminalFailure,
                    "force_install_post_lease_terminalization_failed_after_primary_failure");
            }
            else if (primaryFailure == null && terminalFailure != null)
            {
                ExceptionDispatchInfo.Capture(terminalFailure).Throw();
            }
        }
        if (primaryFailure != null)
        {
            ExceptionDispatchInfo.Capture(primaryFailure).Throw();
        }
        return LibraryMutationSessionReceipt.Empty;
    }

    private int CountComponentMoveTargetsForPackage(ChartPackage package, string destinationDirectory, ISet<string> excludedComponentPaths,
        bool excludeUnnecessaryInstallFiles)
    {
        if (package == null || string.IsNullOrWhiteSpace(destinationDirectory))
        {
            return 0;
        }
        try
        {
            string path = package.path;
            List<string> list = null;
            if (LongPathFileSystem.FileExists(path))
            {
                list = [path];
            }
            else
            {
                if (!LongPathFileSystem.DirectoryExists(path))
                {
                    return 0;
                }
                list = [.. LongPathFileSystem.EnumerateFileSystemEntries(path)];
            }
            List<ChartFile> charts = [.. (package.ChartEntries ?? [])
                .Select(entry => entry?.Chart)
                .Where(chart => chart != null)];
            var hashSet = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
            var hashSet2 = new HashSet<string>(charts.Where(chart => hashSet.Contains(chart.Path)).Select(chart => chart.Path), StringComparer.OrdinalIgnoreCase);
            List<string> installComponentFiles = [.. list.Where(p => !hashSet2.Contains(p))];
            var excludedPathSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (excludedComponentPaths != null)
            {
                foreach (string excludedPath in excludedComponentPaths)
                {
                    if (!string.IsNullOrWhiteSpace(excludedPath))
                    {
                        excludedPathSet.Add(excludedPath);
                    }
                }
            }
            foreach (ChartFile chart in charts)
            {
                if (!string.IsNullOrWhiteSpace(chart.Path))
                {
                    excludedPathSet.Add(chart.Path);
                }
            }
            installComponentFiles = [.. installComponentFiles.Where(p => !excludedPathSet.Contains(p))];
            return BuildComponentMovePlan(installComponentFiles, destinationDirectory, excludedPathSet, excludeUnnecessaryInstallFiles).PlanItems.Count;
        }
        catch
        {
            return 0;
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> CapturePackageComponentFiles(
        IEnumerable<ChartPackage> packages, bool excludeUnnecessaryInstallFiles)
    {
        var snapshots = new Dictionary<string, IReadOnlyList<string>>(
            StringComparer.OrdinalIgnoreCase);
        foreach (ChartPackage package in (packages ?? []).Where(package => package != null).Distinct())
        {
            try
            {
                string path = package.path;
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }
                if (LongPathFileSystem.FileExists(path))
                {
                    snapshots[path] = excludeUnnecessaryInstallFiles ? BmsLibraryPackageInstallService.CaptureInstallPlacementFiles(path, isDirectory: false) : [path];
                }
                else if (LongPathFileSystem.DirectoryExists(path))
                {
                    snapshots[path] = excludeUnnecessaryInstallFiles
                        ? BmsLibraryPackageInstallService.CaptureInstallPlacementFiles(path, isDirectory: true)
                        : [.. LongPathFileSystem.EnumerateFiles(path, "*", SearchOption.AllDirectories)];
                }
                else
                {
                    snapshots[path] = [];
                }
            }
            catch
            {
                if (!string.IsNullOrWhiteSpace(package.path))
                {
                    snapshots[package.path] = [];
                }
            }
        }
        return snapshots;
    }

    private static int CountComponentMoveTargetsFromSnapshot(
        ChartPackage package,
        string destinationDirectory,
        ISet<string> excludedComponentPaths,
        IReadOnlyDictionary<string, IReadOnlyList<string>> componentFilesByPackage)
    {
        if (package == null
            || string.IsNullOrWhiteSpace(destinationDirectory)
            || componentFilesByPackage == null
            || string.IsNullOrWhiteSpace(package.path)
            || !componentFilesByPackage.TryGetValue(
                package.path,
                out IReadOnlyList<string> componentFiles))
        {
            return 0;
        }
        var excludedPathSet = new HashSet<string>(
            excludedComponentPaths ?? Enumerable.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);
        foreach (PackageChartEntry entry in package.ChartEntries ?? [])
        {
            if (!string.IsNullOrWhiteSpace(entry?.Chart?.Path))
            {
                excludedPathSet.Add(entry.Chart.Path);
            }
        }
        return componentFiles.Count(path =>
            !string.IsNullOrWhiteSpace(path)
            && !excludedPathSet.Contains(path));
    }

    /// <summary>捕捉済み設定で既存の推定先導入を準備し、同じ対象・同梱物をP判定と実行へ渡します。guard内で停止や外部通知を待ちません。</summary>
    private PendingEstimatedInstallPreparation PreparePendingEstimatedInstall(IEnumerable<ChartPackage> packages, BmsLibraryOptionsSnapshot options)
    {
        var timings = new OperationPhaseTimings<EstimatedInstallPreparationPhase>();
        PendingInstallBatchPlan plan;
        using (timings.Measure(EstimatedInstallPreparationPhase.Plan))
        using (PendingEstimatedInstallMutationLease.Acquire(
            rwlockBMSFilesInitializedAll.GetReaderGuard, rwlockPendingInstallCharts.GetReaderGuard, rwlockBMSFiles.GetReaderGuard))
        {
            plan = packageInstallService.BuildEstimatedInstallBatchPlan(packages,
                ChartPackagesPending, CreateInstalledChartLookupSnapshotUnsafe(), options.ExcludeUnnecessaryInstallFiles);
        }
        IReadOnlyDictionary<string, IReadOnlyList<string>> components;
        using (timings.Measure(EstimatedInstallPreparationPhase.ComponentCapture))
        {
            components = CapturePackageComponentFiles(plan.SelectedPendingPackages, options.ExcludeUnnecessaryInstallFiles);
        }
        IReadOnlyDictionary<ChartPackage, IReadOnlyList<string>> physicalScopes;
        using (timings.Measure(EstimatedInstallPreparationPhase.PhysicalScope))
        {
            physicalScopes = packageInstallService.PrepareEstimatedInstallPhysicalScopes(plan,
                options.DeletePendingPackageSourceAfterInstall,
                (package, destination, excluded) => CountComponentMoveTargetsFromSnapshot(
                    package, destination, excluded, components));
        }
        return new PendingEstimatedInstallPreparation
        {
            Options = options,
            Plan = plan,
            ComponentFiles = components,
            PhysicalScopes = physicalScopes,
            Timings = timings
        };
    }

    private PendingEstimatedInstallExecutionReceipt ExecutePendingEstimatedInstall(
        PendingEstimatedInstallPreparation preparation,
        PendingEstimatedInstallExecutionContext executionContext,
        LibraryMutationOwner.LibraryMutationSession mutationSession,
        LibraryOperationNotices notices,
        bool reportAtTerminal = false, CancellationToken token = default,
        Action<PendingInstallBatchResult> committedResultObserver = null,
        IPackageInstallProgressWriter progressWriter = null)
    {
        ArgumentNullException.ThrowIfNull(preparation);
        ArgumentNullException.ThrowIfNull(notices);
        if (executionContext == null)
        {
            throw new ArgumentNullException(nameof(executionContext));
        }
        ArgumentNullException.ThrowIfNull(mutationSession);

        var totalStopwatch = Stopwatch.StartNew();
        EstimatedInstallDeferredFeedback deferredFeedback = executionContext.DeferredFeedback;
        BmsLibraryOptionsSnapshot options = preparation.Options;
        PendingInstallBatchPlan installPlan = preparation.Plan;

        bool deletePendingPackageSourceAfterInstall = options.DeletePendingPackageSourceAfterInstall;
        if (installPlan.SelectedPendingPackages.Count == 0)
        {
            totalStopwatch.Stop();
            deferredFeedback.LogInstallPerformance(
                "install_pending_packages_to_estimated_destinations skipped reason=no_pending_target filterMs="
                + installPlan.FilterMs
                + " totalMs="
                + totalStopwatch.ElapsedMilliseconds);
            return CreateSkippedPendingEstimatedInstallReceipt(
                totalStopwatch,
                installPlan,
                deletePendingPackageSourceAfterInstall);
        }
        // model guard 外で一度列挙した同梱物をP判定と共有し、ここでは再列挙しません。
        // filter 済み候補だけを保持し、未確定hashは予約しません。
        IReadOnlyDictionary<string, IReadOnlyList<string>> componentFilesByPackage =
            preparation.ComponentFiles;

        deferredFeedback.LogInstallPerformance(
            "install_pending_packages_to_estimated_destinations start selected="
            + installPlan.SelectedPendingCount
            + " deferredManualHold="
            + installPlan.DeferredManualHoldCount
            + " deleteSourceContents="
            + deletePendingPackageSourceAfterInstall
            + " filterMs="
            + installPlan.FilterMs
            + " planBuildMs="
            + installPlan.PlanBuildMs);

        var batchApplyContext = new EstimatedInstallBatchApplyContext();
        List<ChartFile> deferredMaintenanceCharts = [];
        List<ChartPackage> deferredInstalledPackages = [];
        PendingEstimatedInstallPostGuardResult maintenanceReceipt = null;
        PendingEstimatedInstallPostGuardResult inlineChartInfoReceipt = null;
        Action maintenancePublication = null;
        Action inlineChartInfoPublication = null;
        long maintenanceMs = 0;
        mutationSession.SetInstallMaintenanceFinalizer(existingCharts =>
        {
            var maintenanceStopwatch = Stopwatch.StartNew();
            try
            {
                // 追加した譜面は新規解析、導入先の既存譜面はリソーススキャンで、一回の保守適用にまとめます。
                maintenanceReceipt = ApplyEstimatedInstallMaintenanceForDeferredDispatch(
                    [.. deferredMaintenanceCharts, .. existingCharts],
                    deferredFeedback,
                    out maintenancePublication,
                    CreatePathSet(existingCharts),
                    progressWriter: progressWriter);
                maintenanceReceipt.ThrowIfFailed();
                List<ChartFile> targets =
                    BuildEstimatedInstallMaintenanceTargets(deferredMaintenanceCharts);
                List<ChartFile> inlineTargets = BuildEstimatedInstallMaintenanceTargets(
                    targets.Concat(CreateAddedBmsonChartProjections(batchApplyContext.AddedCharts)));
                inlineChartInfoReceipt = BuildEstimatedInstallInlineChartInfoForDeferredDispatch(
                    "install_package_estimated_inline",
                    inlineTargets,
                    deferredFeedback,
                    out inlineChartInfoPublication,
                    progressWriter: progressWriter);
                inlineChartInfoReceipt.ThrowIfFailed();
            }
            finally
            {
                maintenanceStopwatch.Stop();
                maintenanceMs = maintenanceStopwatch.ElapsedMilliseconds;
            }
        });

        PendingInstallBatchResult batchResult = packageInstallService.ExecuteEstimatedInstallBatchPlanForMutationSession(
            installPlan,
            deletePendingPackageSourceAfterInstall,
            item =>
            {
                Dictionary<ChartPackage, HashSet<string>> excludedComponentPathsByPackage = null;
                if (item?.ExcludedComponentPaths != null && item.InstallWorkPackage != null)
                {
                    excludedComponentPathsByPackage = new()
                    {
                        [item.InstallWorkPackage] = item.ExcludedComponentPaths
                    };
                }
                return PrepareInstallPackagesForMutationSession(
                    [item.InstallWorkPackage],
                    mutationSession,
                    notices,
                    sourceCleanupPolicy: deletePendingPackageSourceAfterInstall
                        ? PackageSourceCleanupPolicy.DeleteVerifiedResidualContents
                        : PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                    installationDirectory: item.DestinationDirectory,
                    deferredMaintenanceCharts: deferredMaintenanceCharts,
                    deferredInstalledPackages: deferredInstalledPackages,
                    excludedComponentPathsByPackage: excludedComponentPathsByPackage,
                    existingHashes: installPlan.MoveGuardLookup,
                    independentOwnershipLookup: installPlan.IndependentOwnershipLookup,
                    skipInstalledPackageWhenNoBms: true,
                    estimatedInstallBatchApplyContext: batchApplyContext,
                    estimatedInstallDeferredFeedback: deferredFeedback,
                    reportAtTerminal: reportAtTerminal,
                    optionsSnapshot: options,
                    pendingInputProtection: new PendingInstallInputProtection(item.OriginalPackage, installPlan.InputReferences));
            },
            package => PreparePendingPackageSourceCleanupForMutationSession(package, options,
                installPlan.IndependentOwnershipLookup, installPlan.InputReferences, deferredFeedback.LogInstallPerformance),
            mutationSession,
            logInfo: deferredFeedback.LogInstallPerformance,
            countComponentMoveTargets: (package, destinationDirectory, excludedComponentPaths) =>
                CountComponentMoveTargetsFromSnapshot(
                    package,
                    destinationDirectory,
                    excludedComponentPaths,
                    componentFilesByPackage), token: token, progressWriter: progressWriter);
        batchResult.DeferredMaintenanceCharts.AddRange(deferredMaintenanceCharts);
        batchResult.DeferredInstalledPackages.AddRange(deferredInstalledPackages);

        long pendingApplyMs = 0;
        long installedApplyMs = 0;
        var pendingApplyResult = new PendingEstimatedInstallCollectionApplyResult();
        var installedApplyResult = new PendingEstimatedInstallCollectionApplyResult();
        IDisposable collectionPublicationScope = null;
        if (batchResult.PendingPackagesToRemove.Count > 0
            || batchResult.DeferredInstalledPackages.Count > 0
            || batchResult.PackagesToClearInstallDestinations.Count > 0)
        {
            progressWriter?.TryWrite(new(PackageInstallProgressKind.Apply, string.Empty, 0, 0));
            List<ChartPackage> currentPendingPackages;
            using (PendingEstimatedInstallMutationLease.Acquire(
                rwlockBMSFilesInitializedAll.GetReaderGuard,
                rwlockPendingInstallCharts.GetReaderGuard))
            {
                currentPendingPackages = [.. packageLifecycleOwner.PendingPackages.Where(package => package != null)];
            }
            PendingPackageMutationDelta pendingDelta = packageInstallService.BuildPendingPackageMutationDelta(
                currentPendingPackages,
                packagesToRemove: batchResult.PendingPackagesToRemove);
            pendingDelta.InstallPathsToDelete.Clear();
            pendingDelta.HasChanges = pendingDelta.HasChanges
                || batchResult.PendingPackagesToRemove.Count > 0;
            AppendInstallCollectionSessionFinalizer(
                mutationSession,
                scope => collectionPublicationScope = scope,
                () =>
                {
                    progressWriter?.TryWrite(new(PackageInstallProgressKind.FinalizeInstall, string.Empty, 0, 0));
                    // 資源のみ導入の表示は、保守後の現在値から集合反映の直前に作ります。
                    batchResult.DeferredInstalledPackages.AddRange(
                        CreateInstalledDisplayPackagesForResourceOnlyInstalls(batchResult.ResourceOnlyInstalls));
                    (
                        pendingApplyResult,
                        installedApplyResult,
                        pendingApplyMs,
                        installedApplyMs) = packageLifecycleOwner.ApplyEstimatedInstallCollections(
                            pendingDelta,
                            batchResult.PendingPackagesToRemove.Count,
                            batchResult.DeferredInstalledPackages);
                    ClearPostInstallStateAfterSessionCommit(
                        batchResult.PackagesToClearInstallDestinations);
                });
        }

        var libraryStateApplyStopwatch = Stopwatch.StartNew();
        LibraryMutationSessionReceipt sessionReceipt = mutationSession.Commit();
        libraryStateApplyStopwatch.Stop();
        batchResult.SessionReceipt = sessionReceipt;
        committedResultObserver?.Invoke(batchResult);

        return new PendingEstimatedInstallExecutionReceipt
        {
            TotalStopwatch = totalStopwatch,
            InstallPlan = installPlan,
            BatchResult = batchResult,
            BatchApplyContext = batchApplyContext,
            PendingApplyResult = pendingApplyResult,
            InstalledApplyResult = installedApplyResult,
            CollectionPublicationScope = collectionPublicationScope,
            MaintenanceReceipt = maintenanceReceipt,
            MaintenancePublication = maintenancePublication,
            InlineChartInfoReceipt = inlineChartInfoReceipt,
            InlineChartInfoPublication = inlineChartInfoPublication,
            LibraryStateApplyMs = libraryStateApplyStopwatch.ElapsedMilliseconds,
            PendingApplyMs = pendingApplyMs,
            InstalledApplyMs = installedApplyMs,
            MaintenanceMs = maintenanceMs,
            DeletePendingPackageSourceAfterInstall = deletePendingPackageSourceAfterInstall
        };
    }

    private void CompletePendingEstimatedInstallUnderGuard(
        PendingEstimatedInstallExecutionReceipt receipt,
        EstimatedInstallDeferredFeedback deferredFeedback)
    {
        if (receipt == null)
        {
            throw new ArgumentNullException(nameof(receipt));
        }
        if (receipt.IsSkipped)
        {
            return;
        }
        receipt.MaintenanceReceipt ??= new PendingEstimatedInstallPostGuardResult(0);
        receipt.InlineChartInfoReceipt ??= new PendingEstimatedInstallPostGuardResult(0);

        if (receipt.DeletePendingPackageSourceAfterInstall
            && receipt.BatchResult.CleanupOnlySucceeded > 0
            && receipt.BatchResult.SessionReceipt?.DurableCommit == true
            && receipt.BatchResult.SessionReceipt.HasRequiredFailure == false
            && receipt.BatchResult.SessionReceipt.DestinationTypeConflicts.Count == 0)
        {
            deferredFeedback.ShowEstimatedCleanupOnlyCompletedWarning(
                receipt.BatchResult.CleanupOnlySucceeded);
        }

        receipt.TotalStopwatch.Stop();
        OperationPhaseTimings<EstimatedInstallMovePhase> moveTimings = receipt.BatchApplyContext.MoveTimings;
        // 三つの段階は重なりません。計画は全体から他の二つを除いた残りです。
        long? movePlanMs = moveTimings.GetMilliseconds(EstimatedInstallMovePhase.Total)
            - (moveTimings.GetMilliseconds(EstimatedInstallMovePhase.Admission) ?? 0)
            - (moveTimings.GetMilliseconds(EstimatedInstallMovePhase.Prepare) ?? 0);
        deferredFeedback.LogInstallPerformance(
            "estimated_install_move_phases packages=" + receipt.InstallPlan.SelectedPendingCount
            + " planMs=" + OperationPhaseTimings<EstimatedInstallMovePhase>.Format(movePlanMs)
            + " admissionMs=" + moveTimings.Format(EstimatedInstallMovePhase.Admission)
            + " prepareMs=" + moveTimings.Format(EstimatedInstallMovePhase.Prepare));
        deferredFeedback.LogInstallPerformance(
            "install_pending_packages_to_estimated_destinations end libraryStateApplyMs="
            + receipt.LibraryStateApplyMs
            + " pendingApplyMs="
            + receipt.PendingApplyMs
            + " pendingBeforeApply="
            + receipt.PendingApplyResult.Before
            + " pendingRemovedTotal="
            + receipt.PendingApplyResult.Changed
            + " pendingAfterApply="
            + receipt.PendingApplyResult.After
            + " installedApplyMs="
            + receipt.InstalledApplyMs
            + " installedBeforeApply="
            + receipt.InstalledApplyResult.Before
            + " installedAddedTotal="
            + receipt.InstalledApplyResult.Changed
            + " installedAfterApply="
            + receipt.InstalledApplyResult.After
            + " maintenanceTargets="
            + receipt.MaintenanceReceipt.AffectedCount
            + " maintenanceMs="
            + receipt.MaintenanceMs
            + " cleanupOnlyCandidates="
            + receipt.InstallPlan.CleanupOnlyCandidates.Count
            + " cleanupOnlySucceeded="
            + receipt.BatchResult.CleanupOnlySucceeded
            + " cleanupOnlyFailed="
            + receipt.BatchResult.CleanupOnlyFailed
            + " cleanupOnlyMissingSource="
            + receipt.BatchResult.CleanupOnlyMissingSource
            + " deferredManualHold="
            + receipt.InstallPlan.DeferredManualHoldCount
            + " totalMs="
            + receipt.TotalStopwatch.ElapsedMilliseconds);
    }

    private static PendingEstimatedInstallExecutionReceipt CreateSkippedPendingEstimatedInstallReceipt(
        Stopwatch totalStopwatch,
        PendingInstallBatchPlan installPlan,
        bool deletePendingPackageSourceAfterInstall)
    {
        return new PendingEstimatedInstallExecutionReceipt
        {
            TotalStopwatch = totalStopwatch,
            InstallPlan = installPlan,
            DeletePendingPackageSourceAfterInstall = deletePendingPackageSourceAfterInstall
        };
    }

    /// <summary>
    /// 推定導入の必須状態反映後の任意通知を公開し、パッケージ集合通知の延期scopeを完了します。
    /// 通知先とその診断先の失敗で、残る独立した通知や延期scopeの完了を放棄しません。
    /// </summary>
    private static void PublishPendingEstimatedInstallPostGuardEffects(
        PendingEstimatedInstallExecutionReceipt receipt,
        PendingEstimatedInstallExecutionContext executionContext)
    {
        void PublishBestEffort(Action publish, string diagnostic)
        {
            try
            {
                publish?.Invoke();
            }
            catch (Exception exception)
            {
                try
                {
                    NLogWrapper.FileLogger?.Warn(exception, diagnostic);
                }
                catch (Exception)
                {
                    // 診断先が失敗しても、集合通知の延期寿命は最後まで完了させます。
                }
            }
        }

        PublishBestEffort(
            () => receipt?.MaintenancePublication?.Invoke(),
            "estimated_install_maintenance_publication_failed");
        PublishBestEffort(
            () => receipt?.InlineChartInfoPublication?.Invoke(),
            "estimated_install_inline_publication_failed");
        // Package-entry property notifications are ordinary diagnostics.  A
        // subscriber must not be able to turn an already durable install into
        // a failed/manual-recovery result.
        PublishBestEffort(
            () => executionContext?.PublishDeferredPackageEntryNotifications(),
            "estimated_install_package_entry_notification_failed");
        PublishBestEffort(
            () => receipt?.CollectionPublicationScope?.Dispose(),
            "estimated_install_collection_publication_failed");
    }

    /// <summary>
    /// 推定導入の任意案内を取り出して公開します。画面へ出す案内は <paramref name="notices"/> へ加え、表示は操作の所有者が受付の解放後に行います。
    /// 案内と診断先の失敗は確定結果を変更せず、残る案内へ進みます。
    /// </summary>
    private void PublishPendingEstimatedInstallFeedback(
        EstimatedInstallDeferredFeedback deferredFeedback,
        LibraryOperationNotices notices,
        bool suppressCleanupOnlyWarning = false)
    {
        while (true)
        {
            IReadOnlyList<EstimatedInstallFeedbackNotification> notifications =
                deferredFeedback?.DrainNotifications() ?? [];
            if (notifications.Count == 0)
            {
                break;
            }
            foreach (EstimatedInstallFeedbackNotification notification in notifications)
            {
                try
                {
                    switch (notification.Kind)
                    {
                        case EstimatedInstallFeedbackKind.Notice:
                            notices.Add(notification.Notice);
                            break;
                        case EstimatedInstallFeedbackKind.CleanupOnlyWarning:
                            // A mixed abnormal batch is summarized once by its canonical
                            // terminal; normal-only and legacy cleanup advice is retained.
                            if (suppressCleanupOnlyWarning)
                            {
                                break;
                            }
                            notices.Add(CreateWarningNotice(
                                string.Format(
                                    Resources.Warn_estimated_install_cleanup_only_completed,
                                    notification.CleanupOnlySucceeded)));
                            break;
                        case EstimatedInstallFeedbackKind.PerformanceLog:
                            LogInstallPerformance(notification.Message);
                            break;
                        case EstimatedInstallFeedbackKind.WarningLog:
                            NLogWrapper.FileLogger?.Warn(notification.Exception, notification.Message);
                            break;
                        case EstimatedInstallFeedbackKind.DeferredAction:
                            notification.Action?.Invoke();
                            break;
                        default:
                            throw new InvalidOperationException(
                                "Unsupported estimated-install feedback kind: " + notification.Kind);
                    }
                }
                catch (Exception exception)
                {
                    try
                    {
                        NLogWrapper.FileLogger?.Warn(
                            exception,
                            "estimated_install_feedback_notification_failed kind=" + notification.Kind);
                    }
                    catch (Exception)
                    {
                        // 一つの案内の二次診断失敗で、後続案内を止めません。
                    }
                }
            }
        }
    }

    /// <summary>
    /// 指定された pending package 群を推定されたインストール先ディレクトリへインストールします。
    /// SmartOverwrite ロジックによるコンポーネント移動計画を構築して実行し、対象がない場合は正常にスキップします。
    /// </summary>
    /// <param name="notices">この操作の案内の収集先。呼出元が操作の終了後に取得して、受付の解放後に表示します。</param>
    internal void InstallPendingPackagesToEstimatedDestinations(IEnumerable<ChartPackage> packages, LibraryOperationNotices notices)
    {
        InstallPendingPackagesToEstimatedDestinationsWithReceipt(packages, notices);
    }

    /// <summary>
    /// 推定導入の確定結果を返します。受付拒否または推定先のない正常スキップでは、変更なしのセッション結果を返します。
    /// 呼出元は通常の拒否やスキップを実行失敗として扱わずに済みます。
    /// DB確定後の必須反映失敗は永続確定を保持した結果で返し、排他解放後の任意通知・診断の失敗は結果へ加えません。
    /// P判定済みの準備があれば同梱物を再列挙せず使用し、直接入口だけが受付内で一度準備します。
    /// 延期先の案内の公開は、この呼出しの戻りまでに <paramref name="notices"/> へ加え終えます。
    /// </summary>
    /// <param name="notices">この操作の案内の収集先。呼出元が戻りの後に取得して、受付の解放後に表示します。</param>
    /// <param name="progressWriter">自動継続の一行へ工程を届ける通知先。省略時は手動導入の進捗行を公開します。</param>
    internal PendingInstallBatchResult InstallPendingPackagesToEstimatedDestinationsWithReceipt(IEnumerable<ChartPackage> packages, LibraryOperationNotices notices, bool reportAtTerminal = false, LibraryFileMutationCapability capability = null, BmsLibraryOptionsSnapshot preparedOptions = null, CancellationToken token = default,
        PendingEstimatedInstallPreparation preparation = null, Action<PendingInstallBatchResult> committedResultObserver = null,
        IPackageInstallProgressWriter progressWriter = null)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        ArgumentNullException.ThrowIfNull(notices);
        if (TryBlockCatalogFileMutation(nameof(InstallPendingPackagesToEstimatedDestinations), notices, capability: capability))
        {
            return new PendingInstallBatchResult { SessionReceipt = LibraryMutationSessionReceipt.Empty };
        }

        BmsLibraryOptionsSnapshot options = preparedOptions ?? preparation?.Options ?? CurrentOptionsSnapshot;
        PendingInstallBatchResult result = null;
        List<Action> postLeaseNotifications = [];
        Exception primaryFailure = null;
        try
        {
            using (LibraryFileMutationLease mutationReservation =
                TryBeginCatalogFileMutationPreservingBusyFailure(
                    nameof(InstallPendingPackagesToEstimatedDestinations),
                    notices, capability: capability))
            {
                if (mutationReservation == null)
                {
                    return new PendingInstallBatchResult { SessionReceipt = LibraryMutationSessionReceipt.Empty };
                }
                using LibraryFileMutationCapability mutationCapability =
                    mutationReservation.CreateMutationCapability();
                using ManualEstimatedInstallProgressWriter manualProgress = progressWriter == null ? new ManualEstimatedInstallProgressWriter(packageLifecycleOwner) : null;
                result = ExecutePendingPackagesToEstimatedDestinations(
                    packages,
                    mutationCapability,
                    postLeaseNotifications,
                    notices,
                    preparation ?? PreparePendingEstimatedInstall(packages, options),
                    reportAtTerminal, token, committedResultObserver, progressWriter ?? manualProgress);
            }
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
        }

        InvokePostLeaseNotificationsBestEffort(postLeaseNotifications);
        if (primaryFailure != null)
        {
            ExceptionDispatchInfo.Capture(primaryFailure).Throw();
        }
        return result;
    }

    /// <summary>
    /// 呼出し側が保持する有効な変更権限の下で推定導入を実行し、公開用の集約結果を生成します。
    /// 内部の正常スキップは BatchResult の欠落で表し、公開結果の生成時だけ空のセッション結果を設定します。
    /// 捕捉済み設定と準備結果を再利用し、取消はパッケージ境界だけで観測します。確定直後observerは後続例外から結果を保全します。
    /// </summary>
    private PendingInstallBatchResult ExecutePendingPackagesToEstimatedDestinations(
        IEnumerable<ChartPackage> packages,
        LibraryFileMutationCapability mutationCapability,
        ICollection<Action> postLeaseNotifications,
        LibraryOperationNotices notices,
        PendingEstimatedInstallPreparation preparation,
        bool reportAtTerminal = false, CancellationToken token = default,
        Action<PendingInstallBatchResult> committedResultObserver = null,
        IPackageInstallProgressWriter progressWriter = null)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        ArgumentNullException.ThrowIfNull(mutationCapability);
        ArgumentNullException.ThrowIfNull(postLeaseNotifications);
        ArgumentNullException.ThrowIfNull(notices);
        ArgumentNullException.ThrowIfNull(preparation);
        List<ChartPackage> requestedPackages =
            [.. packages.Where(package => package != null)];
        var executionContext = new PendingEstimatedInstallExecutionContext();
        executionContext.DeferPackageEntryNotifications(requestedPackages);
        PendingEstimatedInstallExecutionReceipt receipt = null;
        Exception operationFailure = null;

        try
        {
            using LibraryMutationOwner.LibraryMutationSession mutationSession =
                libraryMutationOwner.BeginLibraryMutationSession(
                    mutationCapability,
                    "install_package",
                    postLeaseNotifications,
                    notices);
            receipt = ExecutePendingEstimatedInstall(
                preparation,
                executionContext,
                mutationSession,
                notices,
                reportAtTerminal, token, committedResultObserver, progressWriter);
            CompletePendingEstimatedInstallUnderGuard(
                receipt,
                executionContext.DeferredFeedback);
        }
        catch (Exception exception)
        {
            operationFailure = exception;
        }
        PendingInstallBatchResult result = receipt?.BatchResult ?? new PendingInstallBatchResult();
        if (operationFailure == null && receipt?.IsSkipped == true)
        {
            result.SessionReceipt = LibraryMutationSessionReceipt.Empty;
        }
        postLeaseNotifications?.Add(() =>
        {
            PublishPendingEstimatedInstallPostGuardEffects(receipt, executionContext);
            try
            {
                PublishPendingEstimatedInstallFeedback(executionContext?.DeferredFeedback, notices,
                    suppressCleanupOnlyWarning: reportAtTerminal
                        && (result.CompletedWithCleanupFailure
                            || result.SessionReceipt?.HasRequiredFailure == true
                            || result.DestinationTypeConflicts.Count > 0));
            }
            catch (Exception exception)
            {
                try
                {
                    NLogWrapper.FileLogger?.Warn(
                        exception,
                        "estimated_install_deferred_feedback_publication_failed");
                }
                catch (Exception)
                {
                    // 任意案内の診断失敗を操作の必須反映失敗として伝播させません。
                }
            }
        });
        if (operationFailure != null)
        {
            ExceptionDispatchInfo.Capture(operationFailure).Throw();
        }
        return result;
    }

    /// <summary>受理済みの手動導入に、受付の解放まで保持できる進捗通知先を作ります。</summary>
    internal ManualEstimatedInstallProgressWriter CreateManualEstimatedInstallProgressWriter() => new(packageLifecycleOwner);

    /// <summary>手動導入の工程を既存の表示窓口へ渡し、受付の解放前に消去します。</summary>
    internal sealed class ManualEstimatedInstallProgressWriter(PackageLifecycleOwner owner) : IPackageInstallProgressWriter, IDisposable
    {
        private bool started;

        public void TryWrite(PackageInstallProgressUpdate update)
        {
            started = true;
            owner.SetManualEstimatedInstallStage(update);
        }

        public void Dispose()
        {
            if (started) { owner.ClearInstallEstimationProgress(); }
        }
    }

    /// <summary>
    /// 指定された installed package record 群をリストから削除します。
    /// </summary>
    public void RemoveInstalledPackageRecords(IEnumerable<ChartPackage> packages)
    {
        using (packageLifecycleOwner.BeginCollectionMutationScope())
        {
            using (rwlockBMSFilesInitializedAll.GetReaderGuard())
            {
                using (rwlockPendingInstallCharts.GetWriterGuard())
                {
                    using (rwlockSongDBInstall.GetWriterGuard())
                    {
                        packageLifecycleOwner.RemoveInstalledPackages(packages);
                    }
                }
            }
        }
    }

    private PendingPackageMutationDelta BuildPendingPackageMutationDelta(IEnumerable<ChartPackage> packagesToRemove = null, IEnumerable<string> chartPathsToRemove = null, bool clearAll = false)
    {
        return packageInstallService.BuildPendingPackageMutationDelta(ChartPackagesPending, packagesToRemove, chartPathsToRemove, clearAll);
    }

    /// <summary>指定した保留を解除し、管理入力の回収があれば再生停止と開始済み読込みの終端後に回収します。</summary>
    /// <param name="packages">解除する保留です。現在の保留に一致する対象だけを扱います。</param>
    /// <param name="stopPlaybackForCleanup">管理入力を回収する直前に、再生と先読みの停止完了を返す処理です。</param>
    public Task RemovePendingPackagesAsync(IEnumerable<ChartPackage> packages, Func<Task> stopPlaybackForCleanup)
        => RemovePendingPackagesAsync(packages, stopPlaybackForCleanup, capability: null);

    /// <summary>受理済み権限を借用し、管理入力の停止・解除・回収の実終端まで同じ操作を保持します。</summary>
    internal Task RemovePendingPackagesAsync(IEnumerable<ChartPackage> packages, Func<Task> stopPlaybackForCleanup, LibraryFileMutationCapability capability)
        => RemovePendingPackagesCoreAsync(packages, clearAll: false, stopPlaybackForCleanup, capability);

    /// <summary>
    /// 解除差分と回収パスをguard内で固定し、guardを解放して停止を待ってから同じ差分を適用します。
    /// 自動整理がOFFなら再生の停止も回収も行わず、残した入力を手動削除の対象として記録します。
    /// </summary>
    private async Task RemovePendingPackagesCoreAsync(IEnumerable<ChartPackage> packages, bool clearAll, Func<Task> stopPlaybackForCleanup, LibraryFileMutationCapability capability)
    {
        ArgumentNullException.ThrowIfNull(stopPlaybackForCleanup);
        using LibraryFileMutationLease mutationReservation = TryBeginLr2SongDbSyncBlockedMutation(
            nameof(RemovePendingPackagesAsync), capability: capability);
        if (mutationReservation == null) { return; }
        bool autoClean = CurrentOptionsSnapshot.AutoCleanTempDirectory;
        PendingPackageMutationDelta delta;
        string[] managedPaths;
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        using (rwlockPendingInstallCharts.GetWriterGuard())
        using (rwlockSongDBInstall.GetWriterGuard())
        {
            delta = BuildPendingPackageMutationDelta(packagesToRemove: packages, clearAll: clearAll);
            managedPaths = [.. delta.InstallPathsToDelete.Where(TempDirectoryPublisher.IsManagedPath)];
        }
        if (autoClean && managedPaths.Length > 0)
        {
            await stopPlaybackForCleanup().ConfigureAwait(false);
        }
        Action pendingEffect;
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        using (rwlockPendingInstallCharts.GetWriterGuard())
        using (rwlockSongDBInstall.GetWriterGuard())
        {
            pendingEffect = ApplyPendingPackageRemoval(delta);
        }
        InvokePostLeaseNotificationsBestEffort([pendingEffect]);
        if (autoClean) { CleanupManagedInstallSources(managedPaths, clearAll ? "pending_remove_all" : "pending_remove_selected"); }
        else { foreach (string path in managedPaths) { TempDirectoryPublisher.ReleaseWorkFolder(path); } }
    }

    /// <summary>保留の復元が終わり、一時領域のどの入力が使われているかを保留一覧から判定できるかを示します。</summary>
    internal bool ArePendingPackagesRestored => packageLifecycleOwner.StartupReadiness.PendingPackagesRestored;

    /// <summary>保留が参照しない一時領域の作業フォルダを完全に削除します。対象がある場合だけ、再生と先読みの停止を待ってから削除します。</summary>
    /// <param name="stopPlaybackForCleanup">再生と先読みの停止完了を返す処理です。失敗した場合は何も削除せず、その失敗を伝播します。</param>
    /// <param name="capability">呼出元が終端まで保持する受理済み権限です。保留への追加と導入を防ぎ、判定した参照を削除まで有効に保ちます。</param>
    /// <returns>削除した作業フォルダの数と、削除できなかったものの原因。</returns>
    internal async Task<TemporaryFolderCleanupResult> CleanUpTemporaryFilesAsync(Func<Task> stopPlaybackForCleanup, LibraryFileMutationCapability capability)
    {
        ArgumentNullException.ThrowIfNull(stopPlaybackForCleanup);
        ArgumentNullException.ThrowIfNull(capability);
        capability.Validate(OperationAdmission);
        string[] pendingPaths;
        using (rwlockPendingInstallCharts.GetReaderGuard())
        {
            pendingPaths = [.. ChartPackagesPending.Select(package => package?.path).Where(path => !string.IsNullOrWhiteSpace(path))];
        }
        IReadOnlyList<string> folders = TempDirectoryPublisher.FindUnreferencedWorkFolders(pendingPaths);
        if (folders.Count > 0) { await stopPlaybackForCleanup().ConfigureAwait(false); }
        TemporaryFolderCleanupResult result = TempDirectoryPublisher.DeleteWorkFolders(folders,
            (path, failure) => NLogWrapper.FileLogger?.Warn(failure, "temp_manual_cleanup_failed path=" + path));
        NLogWrapper.FileLogger?.Info("temp_manual_cleanup deleted=" + result.DeletedCount + " failed=" + result.Failures.Count);
        return result;
    }

    /// <summary>
    /// 全ての installed package record をリストからクリアします。
    /// </summary>
    public void RemoveInstalledPackageRecordsAll()
    {
        using (packageLifecycleOwner.BeginCollectionMutationScope())
        {
            using (rwlockBMSFilesInitializedAll.GetReaderGuard())
            {
                using (rwlockPendingInstallCharts.GetWriterGuard())
                {
                    using (rwlockSongDBInstall.GetWriterGuard())
                    {
                        packageLifecycleOwner.ClearInstalledPackages();
                    }
                }
            }
        }
    }

    /// <summary>全保留を解除し、管理入力の回収前に再生と開始済み読込みの停止を待ちます。</summary>
    /// <param name="stopPlaybackForCleanup">再生と先読みの停止完了を返す処理です。借用入力だけの場合は呼びません。</param>
    public Task RemovePendingPackagesAllAsync(Func<Task> stopPlaybackForCleanup)
        => RemovePendingPackagesAllAsync(stopPlaybackForCleanup, capability: null);

    /// <summary>全解除でも受理済み権限を借用し、管理入力の回収まで受付を保持します。</summary>
    internal Task RemovePendingPackagesAllAsync(Func<Task> stopPlaybackForCleanup, LibraryFileMutationCapability capability)
        => RemovePendingPackagesCoreAsync(null, clearAll: true, stopPlaybackForCleanup, capability);

    public List<ChartPackage> GetPendingPackagesContainingOnlyInstalledCharts()
        => GetPendingPackagesContainingOnlyInstalledCharts(forResourceOverwrite: false);

    /// <summary>資源上書きの場合は配置対象となる譜面の所持を、原本削除の場合は元にある全譜面の所持を確認します。</summary>
    internal List<ChartPackage> GetPendingPackagesContainingOnlyInstalledCharts(bool forResourceOverwrite)
    {
        bool excludeUnnecessaryInstallFiles = forResourceOverwrite && CurrentOptionsSnapshot.ExcludeUnnecessaryInstallFiles;
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        {
            using (rwlockPendingInstallCharts.GetReaderGuard())
            {
                List<ChartPackage> list = packageInstallService.GetPendingPackagesContainingOnlyInstalledCharts(
                    ChartPackagesPending, ContainsInstalledChartUnsafe, excludeUnnecessaryInstallFiles);
                NLogWrapper.FileLogger?.Info("advanced_pending_cleanup scan pendingTotal=" + ChartPackagesPending.Count + " eligible=" + list.Count);
                return list;
            }
        }
    }

    private bool HasResourceOverwriteTargetsForInstalledOnlyPackage(ChartPackage package, string destinationDir, bool excludeUnnecessaryInstallFiles)
    {
        if (package == null || string.IsNullOrWhiteSpace(destinationDir))
        {
            return false;
        }
        List<ChartFile> charts = [.. (package.ChartEntries ?? [])
            .Select(entry => entry?.Chart)
            .Where(chart => chart != null)];
        if (charts.Count == 0)
        {
            return false;
        }
        var excludedPaths = new HashSet<string>(charts.Where(chart => !string.IsNullOrWhiteSpace(chart.Path)).Select(chart => chart.Path), StringComparer.OrdinalIgnoreCase);
        return CountComponentMoveTargetsForPackage(package, destinationDir, excludedPaths, excludeUnnecessaryInstallFiles) > 0;
    }


    /// <summary>
    /// 導入済み譜面だけを含む保留 package の resource overwrite / cleanup を一つの session で確定します。
    /// 成功件数は required apply の完了を基準とし、DST の公開通知は file mutation lease 解放後に行います。
    /// </summary>
    /// <param name="packages">処理対象の保留 package。</param>
    /// <param name="token">未処理 package の取消要求。</param>
    /// <param name="notices">この操作の案内の収集先。呼出元が操作の終了後に取得して、受付の解放後に表示します。</param>
    /// <param name="onEachProcessed">lease 解放後に発行する処理済み package の進捗通知。</param>
    /// <returns>確定済み成功件数と、失敗・確認候補を保持する session terminal を含む結果。</returns>
    internal PendingInstalledOnlyResourceOverwriteResult OverwritePendingInstalledOnlyPackagesResources(IEnumerable<ChartPackage> packages, LibraryOperationNotices notices, CancellationToken token = default, Action onEachProcessed = null)
    { return OverwritePendingInstalledOnlyPackagesResources(packages, notices, token, onEachProcessed, capability: null); }

    /// <summary>受理済み共通権限を借用し、確定・後片付けまで同じ操作で実行します。</summary>
    internal PendingInstalledOnlyResourceOverwriteResult OverwritePendingInstalledOnlyPackagesResources(IEnumerable<ChartPackage> packages, LibraryOperationNotices notices,
        CancellationToken token, Action onEachProcessed, LibraryFileMutationCapability capability, BmsLibraryOptionsSnapshot preparedOptions = null)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        ArgumentNullException.ThrowIfNull(notices);
        if (TryBlockCatalogFileMutation(nameof(OverwritePendingInstalledOnlyPackagesResources), notices, capability: capability))
        {
            return new PendingInstalledOnlyResourceOverwriteResult();
        }
        BmsLibraryOptionsSnapshot options = preparedOptions ?? CurrentOptionsSnapshot;
        int deferredProcessedCount = 0;
        List<Action> terminalEffects = [];
        List<string> deferredLogs = [];
        PendingInstalledOnlyResourceOverwriteResult publicResult = null;
        Exception primaryFailure = null;
        Action<string> logInfo = info =>
        {
            if (!string.IsNullOrWhiteSpace(info))
            {
                deferredLogs.Add(info);
            }
        };
        try
        {
            using (LibraryFileMutationLease mutationReservation = TryBeginCatalogFileMutationPreservingBusyFailure(
                nameof(OverwritePendingInstalledOnlyPackagesResources),
                notices, capability: capability))
            {
                if (mutationReservation == null)
                {
                    return new PendingInstalledOnlyResourceOverwriteResult();
                }
                using LibraryFileMutationCapability mutationCapability =
                    mutationReservation.CreateMutationCapability();
                InstalledChartLookupIndexSnapshot installedDirectoryIndexSnapshot;
                List<ChartPackage> pendingPackageSnapshot;
                using (rwlockBMSFilesInitializedAll.GetReaderGuard())
                using (rwlockPendingInstallCharts.GetReaderGuard())
                using (rwlockBMSFiles.GetReaderGuard())
                {
                    installedDirectoryIndexSnapshot = CreateInstalledChartLookupSnapshotUnsafe();
                    pendingPackageSnapshot = [.. ChartPackagesPending.Where(package => package != null)];
                }
                bool deletePendingPackageSourceAfterInstall = options.DeletePendingPackageSourceAfterInstall;
                IReadOnlyList<PendingInstallInputReference> installInputReferences = options.ExcludeUnnecessaryInstallFiles
                    ? PendingInstallInputProtection.CaptureReferences(pendingPackageSnapshot)
                    : null;
                string DescribeSkipDetail(InstalledOnlyPackageResolutionResult resolution, ChartPackage pendingPackage)
                {
                    if (pendingPackage == null)
                    {
                        return null;
                    }
                    switch (resolution.Reason)
                    {
                        case InstalledDirectoryResolveReason.ChartHasMultipleInstalledDirectories:
                            ChartFile multipleDirectoryChart = BmsLibraryInstallEstimationService.FindChartWithMultipleInstalledDirectories(pendingPackage, installedDirectoryIndexSnapshot);
                            return "advanced_pending_resource_overwrite skip_chart_multi_dst path=" + pendingPackage.path + " chartPath=" + (multipleDirectoryChart?.Path ?? "(null)") + " hash=" + (ChartLookupKey.GetPrimaryHash(multipleDirectoryChart) ?? "(null)") + " dirCount=" + (multipleDirectoryChart == null ? 0 : BmsLibraryInstallEstimationService.GetDistinctInstalledDirectoriesForChart(installedDirectoryIndexSnapshot, multipleDirectoryChart).Count);
                        case InstalledDirectoryResolveReason.PackageHasSplitInstalledDirectories:
                            return "advanced_pending_resource_overwrite skip_package_split_dst path=" + pendingPackage.path + " dirCount=" + BmsLibraryInstallEstimationService.CountDistinctInstalledDirectoriesForPackage(pendingPackage, installedDirectoryIndexSnapshot);
                        default:
                            ChartFile missingDirectoryChart = BmsLibraryInstallEstimationService.FindChartWithMissingInstalledDirectory(pendingPackage, installedDirectoryIndexSnapshot);
                            return "advanced_pending_resource_overwrite skip_missing_instl_dst path=" + pendingPackage.path + " chartPath=" + (missingDirectoryChart?.Path ?? "(null)") + " hash=" + (ChartLookupKey.GetPrimaryHash(missingDirectoryChart) ?? "(null)");
                    }
                }
                logInfo("advanced_pending_resource_overwrite scan pendingTotal=" + pendingPackageSnapshot.Count + " eligible=" + packageInstallService.DeduplicatePackagesByPathOrReference(packages).Count);
                logInfo("advanced_pending_resource_overwrite index_ready hashes=" + installedDirectoryIndexSnapshot.HashCount);
                using LibraryMutationOwner.LibraryMutationSession mutationSession =
                    libraryMutationOwner.BeginLibraryMutationSession(
                        mutationCapability,
                        "install_package",
                        terminalEffects,
                        notices);
                IInstalledChartLookupIndex sessionSuccessLookup =
                    packageInstallService.CreateSessionSuccessOwnershipOverlay(
                        installedDirectoryIndexSnapshot,
                        installedDirectoryIndexSnapshot);
                // 追加する譜面はなく、資源を置いた導入先の既存譜面をリソーススキャンで再評価します。
                SetStandardInstallMaintenanceFinalizer(mutationSession, [], terminalEffects, notices);
                PendingResourceOverwriteExecutionResult executionResult = packageInstallService.ExecuteInstalledOnlyResourceOverwriteForMutationSession(
                    packages,
                    pendingPackageSnapshot,
                    deletePendingPackageSourceAfterInstall,
                    pendingPackage => CreateInstallEstimationService(options).TryPrepareInstalledOnlyPackageDestination(
                        pendingPackage,
                        installedDirectoryIndexSnapshot),
                    DescribeSkipDetail,
                    (package, destination) => HasResourceOverwriteTargetsForInstalledOnlyPackage(
                        package, destination, options.ExcludeUnnecessaryInstallFiles),
                    (pendingPackage, destinationDirectory) =>
                    {
                        var excludedChartPaths = new HashSet<string>(
                            (pendingPackage.ChartEntries ?? [])
                                .Select(entry => entry?.Chart?.Path)
                                .Where(path => !string.IsNullOrWhiteSpace(path)),
                            StringComparer.OrdinalIgnoreCase);
                        Dictionary<ChartPackage, HashSet<string>> excludedComponentPathsByPackage =
                            excludedChartPaths.Count == 0
                                ? null
                                : new Dictionary<ChartPackage, HashSet<string>>
                                {
                                    [pendingPackage] = excludedChartPaths
                                };
                        return PrepareInstallPackagesForMutationSession(
                            [pendingPackage],
                            mutationSession,
                            notices,
                            sourceCleanupPolicy: deletePendingPackageSourceAfterInstall
                                ? PackageSourceCleanupPolicy.DeleteVerifiedResidualContents
                                : PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                            installationDirectory: destinationDirectory,
                            excludedComponentPathsByPackage: excludedComponentPathsByPackage,
                            existingHashes: sessionSuccessLookup,
                            independentOwnershipLookup: sessionSuccessLookup,
                            skipInstalledPackageWhenNoBms: true,
                            diagnosticEffectObserver: terminalEffects.Add,
                            reportAtTerminal: true,
                            optionsSnapshot: options, installInputReferences: installInputReferences);
                    },
                    package => PreparePendingPackageSourceCleanupForMutationSession(package, options,
                        sessionSuccessLookup, installInputReferences, logInfo),
                    mutationSession,
                    token,
                    () => deferredProcessedCount++,
                    logInfo, options.ExcludeUnnecessaryInstallFiles);
                if (executionResult.PendingPackagesToRemove.Count > 0
                    || executionResult.DeferredInstalledPackages.Count > 0
                    || executionResult.PackagesToClearInstallDestinations.Count > 0)
                {
                    // DST clear は required state apply だが、購読者の呼出しは optional notification。
                    // 成功した対象だけを遅延し、lease 解放後に個別発行して購読者の例外を terminal へ混入させない。
                    foreach (Func<Action> completeNotificationDeferral in DeferPackageEntryNotifications(
                        executionResult.PackagesToClearInstallDestinations.SelectMany(package => package.ChartEntries)))
                    {
                        terminalEffects.Add(() =>
                        {
                            Action publication = completeNotificationDeferral();
                            if (publicResult?.SessionReceipt?.DurableCommit == true
                                && !publicResult.SessionReceipt.HasDurableFinalizationFailure)
                            {
                                publication?.Invoke();
                            }
                        });
                    }
                    PendingPackageMutationDelta pendingDelta = packageInstallService.BuildPendingPackageMutationDelta(
                        pendingPackageSnapshot,
                        packagesToRemove: executionResult.PendingPackagesToRemove);
                    pendingDelta.InstallPathsToDelete.Clear();
                    pendingDelta.HasChanges = pendingDelta.HasChanges
                        || executionResult.PendingPackagesToRemove.Count > 0;
                    AppendInstallCollectionSessionFinalizer(
                        mutationSession,
                        scope => terminalEffects.Add(scope.Dispose),
                        () =>
                        {
                            // 資源の上書きの表示は、保守後の現在値から集合反映の直前に作ります。
                            executionResult.DeferredInstalledPackages.AddRange(
                                CreateInstalledDisplayPackagesForResourceOnlyInstalls(executionResult.ResourceOnlyInstalls));
                            packageLifecycleOwner.ApplyEstimatedInstallCollections(
                                pendingDelta,
                                executionResult.PendingPackagesToRemove.Count,
                                executionResult.DeferredInstalledPackages);
                            ClearPostInstallStateAfterSessionCommit(
                                executionResult.PackagesToClearInstallDestinations);
                        });
                }

                LibraryMutationSessionReceipt sessionReceipt = mutationSession.Commit();
                executionResult.SessionReceipt = sessionReceipt;
                // prepare の成功件数をそのまま公開しない。physical failure の先行成功分と
                // cleanup だけが失敗した durable success は残し、canonical / required apply failure を除く。
                if (!sessionReceipt.DurableCommit || sessionReceipt.HasDurableFinalizationFailure)
                {
                    executionResult.SucceededInstall = 0;
                    executionResult.SucceededCleanupOnly = 0;
                }
                publicResult = executionResult.ToPublicResult();
                logInfo("advanced_pending_resource_overwrite summary requested=" + publicResult.Requested + " processed=" + publicResult.Processed + " succeededInstall=" + publicResult.SucceededInstall + " succeededCleanupOnly=" + publicResult.SucceededCleanupOnly + " skippedNotPending=" + publicResult.SkippedNotPending + " skippedMissingInstlDst=" + publicResult.SkippedMissingInstlDst + " skippedMultiDst=" + publicResult.SkippedMultiDestination + " skippedNoComponentTarget=" + publicResult.SkippedNoComponentTarget + " failed=" + publicResult.Failed + " canceled=" + publicResult.Canceled);

            }
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
        }

        foreach (Action effect in terminalEffects)
        {
            TryInvokePostLeaseNotification(effect, "advanced_pending_resource_overwrite_notification_failed");
        }
        foreach (string message in deferredLogs)
        {
            TryInvokePostLeaseNotification(
                () => NLogWrapper.FileLogger?.Info(message),
                "advanced_pending_resource_overwrite_log_failed");
        }
        if (onEachProcessed != null)
        {
            for (int index = 0; index < deferredProcessedCount; index++)
            {
                TryInvokePostLeaseNotification(onEachProcessed, "advanced_pending_resource_overwrite_progress_failed");
            }
        }
        if (primaryFailure != null)
        {
            ExceptionDispatchInfo.Capture(primaryFailure).Throw();
        }
        return publicResult ?? new PendingInstalledOnlyResourceOverwriteResult();
    }

    internal List<ChartFile> GetPendingBmsFormatChartFilesSnapshot()
    {
        using (rwlockBMSFilesInitializedMin.GetReaderGuard())
        {
            using (rwlockPendingInstallCharts.GetReaderGuard())
            {
                return packageInstallService.GetPendingBmsFormatChartFilesSnapshot(ChartPackagesPending);
            }
        }
    }

    /// <summary>対象保留の拡張子変更を生存権限で実行します。取消後も開始済み処理・後片付けの終端を呼出元が所有します。</summary>
    /// <param name="notices">この操作の案内の収集先。呼出元が操作の終了後に取得して、受付の解放後に表示します。</param>
    internal void RenamePendingZeroNoteBmsFormatChartsToInvalidExtensions(IEnumerable<ChartFile> targetCharts, LibraryOperationNotices notices, CancellationToken token = default, Action onEachProcessed = null, LibraryFileMutationCapability capability = null)
    {
        ArgumentNullException.ThrowIfNull(notices);
        Action<string> logInfo = info => NLogWrapper.FileLogger?.Info(info);
        List<ChartFile> chartSnapshot = targetCharts == null
            ? GetPendingBmsFormatChartFilesSnapshot()
            : [.. targetCharts.Where(chart => chart != null)];
        List<Action> postLeaseEffects = [];
        List<Action> diagnosticEffects = [];
        int deferredProcessedCount = 0;
        Exception primaryFailure = null;
        LibraryFileMutationLease playlistLease = null;
        try
        {
            using (LibraryFileMutationLease mutationScope = TryBeginLr2SongDbSyncBlockedMutation(
                nameof(RenamePendingZeroNoteBmsFormatChartsToInvalidExtensions), capability: capability))
            {
                if (mutationScope == null)
                {
                    return;
                }
                using LibraryFileMutationCapability mutationCapability =
                    mutationScope.CreateMutationCapability();
                BmsLibraryOptionsSnapshot optionsSnapshot = CurrentOptionsSnapshot;
                PendingZeroNoteRenameResult result = libraryMutationOwner.RenamePendingZeroNoteBmsFormatChartsAfterAdmission(
                    chartSnapshot,
                    (file, requestedPath) =>
                    {
                        if (playlistLease == null && !libraryMutationOwner.TryEnterManagedOutputMutation(
                            [file.Path, requestedPath], notices, out playlistLease, mutationCapability, optionsSnapshot))
                        { throw new InvalidOperationException(Resources.Warn_LibraryOperationBusy); }
                        return ProcessInvalidExtensionRename(file, requestedPath, removeFromLibraryOnSuccess: false);
                    },
                    token,
                    () => deferredProcessedCount++,
                    info => diagnosticEffects.Add(() => logInfo(info)));
                foreach (PendingZeroNoteRenameFailure failure in result.Failures)
                {
                    if (failure?.Outcome?.FailureException == null || failure.File == null)
                    {
                        continue;
                    }
                    if (failure.Outcome.FailedDuringDelete)
                    {
                        diagnosticEffects.Add(() => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Error_BmsFileDeleteFailed,
                            Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [failure.File.Path, GetDisplayedExceptionMessage(failure.Outcome.FailureException)], causeArgument: 1)));
                    }
                    else
                    {
                        diagnosticEffects.Add(() => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Error_BmsFileMoveFailed,
                            Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [failure.File.Path, failure.Outcome.FinalPath, GetDisplayedExceptionMessage(failure.Outcome.FailureException)], causeArgument: 2)));
                    }
                }
                libraryMutationOwner.RemovePendingChartsFromPendingPackagesAndInstallRows(
                    result.ChartPathsToRemove,
                    mutationCapability,
                    postLeaseNotifications: postLeaseEffects);
                diagnosticEffects.Add(() => logInfo("advanced_pending_zero_note_rename summary total=" + result.Total + " processed=" + result.Processed + " zeroNote=" + result.ZeroNote + " renamed=" + result.Renamed + " duplicateDeleted=" + result.DuplicateDeleted + " skipped=" + result.Skipped + " failed=" + result.Failed + " canceled=" + result.Canceled));
                for (int index = 0; index < deferredProcessedCount; index++)
                {
                    diagnosticEffects.Add(onEachProcessed);
                }
            }
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
        }
        try { FlushPostLeaseEffects(postLeaseEffects, diagnosticEffects); }
        finally { playlistLease?.Dispose(); }
        if (primaryFailure != null)
        {
            ExceptionDispatchInfo.Capture(primaryFailure).Throw();
        }
    }

    /// <summary>
    /// Pending パッケージのソースファイル群を削除（またはゴミ箱へ移動）します。
    /// </summary>
    /// <param name="notices">この操作の案内の収集先。呼出元が操作の終了後に取得して、受付の解放後に表示します。</param>
    internal void DeletePendingPackageSources(IEnumerable<ChartPackage> packages, LibraryOperationNotices notices, bool sendToRecycleBin = true, CancellationToken token = default, Action onEachProcessed = null)
    { DeletePendingPackageSources(packages, notices, sendToRecycleBin, token, onEachProcessed, capability: null); }

    /// <summary>受理済み共通権限を借用し、確定・後片付けまで同じ操作で実行します。</summary>
    internal void DeletePendingPackageSources(IEnumerable<ChartPackage> packages, LibraryOperationNotices notices, bool sendToRecycleBin, CancellationToken token, Action onEachProcessed, LibraryFileMutationCapability capability)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        ArgumentNullException.ThrowIfNull(notices);
        Action<string> logInfo = info => NLogWrapper.FileLogger?.Info(info);
        List<ChartPackage> requestedPackageSnapshot =
            [.. packageInstallService.DeduplicatePackagesByPathOrReference(packages)];
        List<PendingPackageSourceDeletionTarget> requestedTargets;
        using (rwlockPendingInstallCharts.GetReaderGuard())
        {
            // Capture only requested package identities and authorized source paths.
            requestedTargets = [.. requestedPackageSnapshot
                .Select(package => new PendingPackageSourceDeletionTarget(package))];
        }
        List<Action> postLeaseEffects = [];
        List<Action> diagnosticEffects = [];
        int deferredProcessedCount = 0;
        Exception primaryFailure = null;
        LibraryFileMutationLease playlistLease = null;
        try
        {
            using (LibraryFileMutationLease mutationScope = TryBeginLr2SongDbSyncBlockedMutation(
                nameof(DeletePendingPackageSources), capability: capability))
            {
                if (mutationScope == null)
                {
                    return;
                }
                using LibraryFileMutationCapability mutationCapability = mutationScope.CreateMutationCapability();
                if (!libraryMutationOwner.TryEnterManagedOutputMutation(requestedTargets.Select(target => target.Path),
                    notices, out playlistLease, mutationCapability)) { return; }
                diagnosticEffects.Add(() => logInfo("advanced_pending_cleanup start requested=" + requestedTargets.Count + " permanent=" + !sendToRecycleBin));

                PendingPackageSourceDeletionResult result = new()
                {
                    Requested = requestedTargets.Count
                };
                PendingPackageSourceDeletionResult execution = packageInstallService.DeletePendingPackageSources(
                    requestedTargets,
                    sendToRecycleBin,
                    fileMutationService,
                    targetOnlyFileMutationOptions,
                    recursiveDirectoryTreeFileMutationOptions,
                    token,
                    () => deferredProcessedCount++,
                    info => diagnosticEffects.Add(() => logInfo(info)));
                result.Processed += execution.Processed;
                result.Removed += execution.Removed;
                result.Failed += execution.Failed;
                result.Skipped += execution.Skipped;
                result.Canceled = execution.Canceled;
                result.PackagesToRemove.AddRange(execution.PackagesToRemove);
                result.Failures.AddRange(execution.Failures);
                foreach (PendingPackageSourceDeletionFailure failure in result.Failures)
                {
                    if (failure?.Package == null)
                    {
                        continue;
                    }
                    diagnosticEffects.Add(() => NLogWrapper.FileLogger?.Warn(failure.Exception, "advanced_pending_cleanup failed path=" + failure.Package.path + " kind=" + (failure.IsDirectory ? "directory" : "file") + " error=" + GetDisplayedExceptionMessage(failure.Exception)));
                    if (failure.IsDirectory)
                    {
                        diagnosticEffects.Add(() => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Error_FolderOrTrashDeleteFailed,
                            Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [failure.Package.path, GetDisplayedExceptionMessage(failure.Exception)], causeArgument: 1)));
                    }
                    else
                    {
                        diagnosticEffects.Add(() => notices.Add(OperationNoticeGrouping.CreatePathNotice(Resources.Error_BmsFileDeleteFailed,
                            Resources.MessageBoxTitle_Error, MessageBoxImage.Hand, [failure.Package.path, GetDisplayedExceptionMessage(failure.Exception)], causeArgument: 1)));
                    }
                }
                Action pendingEffect = RemovePendingPackagesFromPendingListAndInstallRows(
                    result.PackagesToRemove);
                if (pendingEffect != null)
                {
                    postLeaseEffects.Add(pendingEffect);
                }
                diagnosticEffects.Add(() => logInfo("advanced_pending_cleanup summary requested=" + result.Requested + " processed=" + result.Processed + " removed=" + result.Removed + " failed=" + result.Failed + " skipped=" + result.Skipped + " canceled=" + result.Canceled));
                for (int index = 0; index < deferredProcessedCount; index++)
                {
                    diagnosticEffects.Add(onEachProcessed);
                }
            }
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
        }
        try { FlushPostLeaseEffects(postLeaseEffects, diagnosticEffects); }
        finally { playlistLease?.Dispose(); }
        if (primaryFailure != null)
        {
            ExceptionDispatchInfo.Capture(primaryFailure).Throw();
        }
    }

    /// <summary>受理済み設定操作で確定後の実走査rootへ保留一覧を揃え、実ファイルは維持します。</summary>
    internal void ReevaluatePendingPackagesForSearchRoots(LibraryFileMutationCapability capability, out Action publication)
    {
        List<Action> notifications = [];
        publication = () => FlushPostLeaseEffects(notifications, []);
        libraryMutationOwner.ReevaluatePendingPackagesForSearchRoots(capability, notifications);
    }

    private Action RemovePendingPackagesFromPendingListAndInstallRows(
        IEnumerable<ChartPackage> packages,
        IEnumerable<ChartPackage> currentPendingPackages = null)
    {
        PendingPackageMutationDelta delta = packageInstallService.BuildPendingPackageMutationDelta(
            currentPendingPackages ?? ChartPackagesPending,
            packagesToRemove: packages);
        return ApplyPendingPackageRemoval(delta);
    }

    /// <summary>確定済みの保留解除差分を適用し、guard解放後に公開する処理を返します。</summary>
    private Action ApplyPendingPackageRemoval(PendingPackageMutationDelta delta)
    {
        IDisposable collectionPublicationScope = packageLifecycleOwner.BeginCollectionMutationScope();
        try
        {
            packageLifecycleOwner.ApplyPendingPackageMutationDelta(delta);
        }
        catch
        {
            collectionPublicationScope.Dispose();
            throw;
        }
        return collectionPublicationScope.Dispose;
    }

}
