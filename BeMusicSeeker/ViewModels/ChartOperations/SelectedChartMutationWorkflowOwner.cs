using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Views.Dialogs;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;

namespace BeMusicSeeker.ViewModels;

internal enum SelectedChartMutationRefreshScope
{
    Pending,
    Library
}

internal abstract class SelectedChartMutationWorkflowChangedEventArgs : EventArgs
{
}

internal sealed class SelectedChartMutationRefreshSuppressionChangedEventArgs : SelectedChartMutationWorkflowChangedEventArgs
{
    internal SelectedChartMutationRefreshSuppressionChangedEventArgs(
        bool isSuppressed,
        SelectedChartMutationRefreshScope? scope)
    {
        IsSuppressed = isSuppressed;
        Scope = scope;
    }

    internal bool IsSuppressed { get; }

    internal SelectedChartMutationRefreshScope? Scope { get; }
}

internal sealed class SelectedChartMutationAppliedEventArgs : SelectedChartMutationWorkflowChangedEventArgs
{
    internal SelectedChartMutationAppliedEventArgs(bool libraryPathChanged = false)
    {
        LibraryPathChanged = libraryPathChanged;
    }

    internal bool LibraryPathChanged { get; }
}

internal interface ISelectedChartMutationStore
{
    /// <summary>受理済み権限を保持する変更不能な本番portを返します。独立代替portは自身を使えます。呼出元が実処理・後片付けまで元leaseを保持します。</summary>
    ISelectedChartMutationStore ForAcceptedOperation(LibraryFileMutationCapability capability) => this;

    /// <summary>固定した実変更範囲から、停止前に条件付きPを取得します。独立代替portでは管理出力を持ちません。</summary>
    bool TryBeginPhysicalMutation(BMSLibrary library, IEnumerable<string> paths, out LibraryFileMutationLease lease)
    { lease = null; return true; }

    /// <summary>最初の確認前に、モデルの現在値・安全属性・確認候補を固定します。</summary>
    LibraryChartRemovalPreflight PrepareLibraryChartRemoval(
        BMSLibrary library,
        IReadOnlyList<LibraryChartRef> charts);

    /// <summary>確認前の同じ固定対象を実行し、削除事実と今回root保留通知を返します。通知は例外時も実親L/P解放後finallyで公開します。案内は操作の収集先へ加えます。</summary>
    /// <param name="sendToRecycleBin">ごみ箱へ移動するか。falseは完全に削除します。失敗しても他方の方法へ切り替えません。</param>
    /// <param name="progressControl">対象間の取消と進捗の窓口です。</param>
    LibraryChartRemovalOutcome RemoveLibraryCharts(
        BMSLibrary library,
        LibraryChartRemovalPreflight prepared,
        bool sendToRecycleBin,
        IReadOnlyList<string> approvedWholeFolderDeletePaths,
        LibraryOperationNotices notices,
        ChartDeletionProgressControl progressControl, out Action publication);

    /// <summary>選択した保留譜面を指定の方法で削除し、成功した対象だけを保留一覧へ反映します。</summary>
    void RemovePendingCharts(
        BMSLibrary library,
        IReadOnlyList<ChartFile> charts,
        bool sendToRecycleBin,
        bool deleteContainingPackageFoldersWhenNoBms,
        LibraryOperationNotices notices,
        ChartDeletionProgressControl progressControl);

    /// <summary>最初の確認前に、通常拡張子変更の現在対象を固定します。</summary>
    LibraryFileExtensionRenameBatch PrepareLibraryFileExtensionRenameBatch(
        BMSLibrary library, IReadOnlyList<ChartFile> charts, string newExtension);

    /// <summary>選択した所持譜面の拡張子変更を一つのセッションで実行し、確定結果を返します。</summary>
    LibraryMutationSessionReceipt RenameLibraryChartsWithReceipt(
        BMSLibrary library,
        IReadOnlyList<LibraryFileExtensionRenameBatch> batches,
        LibraryOperationNotices notices);

    void RenamePendingCharts(
        BMSLibrary library,
        IReadOnlyList<ChartFile> charts,
        string newExtension,
        LibraryOperationNotices notices);

    /// <summary>同じLの内側で、確認前に現在の移動先を判定します。</summary>
    ChartMoveDestination CheckMoveDestination(BMSLibrary library, string destination)
        => library.CheckChartMoveDestination(destination);

    /// <summary>同じLの内側でモデルの物理移動計画を固定します。独立代替portは元の入力要求を使います。</summary>
    ChartLibraryMoveRequest PrepareLibraryMove(BMSLibrary library, ChartLibraryMoveRequest request) => request;

    /// <summary>選択した所持譜面の移動を実行し、確定結果を返します。</summary>
    LibraryMutationSessionReceipt MoveLibraryChartsWithReceipt(
        BMSLibrary library,
        ChartLibraryMoveRequest request,
        LibraryOperationNotices notices);
}

/// <summary>右クリックで選んだ譜面の削除要求です。</summary>
internal sealed class SelectedChartDeleteRequest
{
    /// <summary>選択と削除方法を固定します。</summary>
    /// <param name="sendToRecycleBin">ごみ箱へ移動するか。falseは元に戻せない完全な削除です。操作ごとに選び、前回の値は引き継ぎません。</param>
    internal SelectedChartDeleteRequest(
        IEnumerable<ChartOperationTarget> selectedTargets,
        ChartOperationTarget contextTarget,
        MainViewOperationSection section,
        bool sendToRecycleBin)
    {
        SendToRecycleBin = sendToRecycleBin;
        SelectedTargets = (selectedTargets ?? []).Where(target => target != null).ToArray();
        ContextTarget = contextTarget;
        Section = section;
    }

    /// <summary>ごみ箱へ移動するかどうかを取得します。</summary>
    internal bool SendToRecycleBin { get; }

    internal IReadOnlyList<ChartOperationTarget> SelectedTargets { get; }

    internal ChartOperationTarget ContextTarget { get; }

    internal MainViewOperationSection Section { get; }
}

internal sealed class SelectedInvalidExtensionRenameRequest
{
    internal SelectedInvalidExtensionRenameRequest(
        IEnumerable<ChartOperationTarget> targets,
        bool isPendingSelected)
    {
        Targets = (targets ?? []).Where(target => target != null).ToArray();
        IsPendingSelected = isPendingSelected;
    }

    internal IReadOnlyList<ChartOperationTarget> Targets { get; }

    internal bool IsPendingSelected { get; }
}

internal sealed class SelectedChartMoveRequest
{
    internal SelectedChartMoveRequest(
        IEnumerable<ChartOperationTarget> targets,
        string newParentDirectory)
    {
        Targets = (targets ?? []).Where(target => target != null).ToArray();
        NewParentDirectory = newParentDirectory;
    }

    internal IReadOnlyList<ChartOperationTarget> Targets { get; }

    internal string NewParentDirectory { get; }
}

internal sealed class SelectedChartMutationResult
{
    private SelectedChartMutationResult(
        bool succeeded,
        Exception failure,
        LibraryMutationSessionReceipt mutationReceipt = null,
        LibraryChartRemovalOutcome removalOutcome = null,
        bool busy = false)
    {
        RemovalOutcome = removalOutcome;
        Succeeded = succeeded;
        Failure = failure;
        MutationReceipt = mutationReceipt;
        Busy = busy;
    }

    /// <summary>
    /// 共通受付Lまたは対象別受付Pの使用中で、明示要求を副作用前に拒否したことを示します。
    /// 拒否の通知は所有者が一度だけ表示済みで、<see cref="Failure"/> を持たないため、呼出し側は一般の失敗として再通知しません。
    /// </summary>
    internal bool Busy { get; }

    /// <summary>受付使用中による未受理の結果です。成功・利用者の取消・失敗のいずれとも区別します。</summary>
    internal static SelectedChartMutationResult RejectedBusy { get; } = new(false, null, busy: true);

    /// <summary>変更を受理せずに終えた結果です。操作固有の案内が必要な場合は入口で依頼します。</summary>
    internal static SelectedChartMutationResult NotAccepted { get; } = new(false, null);

    /// <summary>Deletion facts retained independently of workflow cleanup failures.</summary>
    internal LibraryChartRemovalOutcome RemovalOutcome { get; }

    /// <summary>Catalog failure prevents success; filesystem-only partial failure preserves continuation.</summary>
    internal static SelectedChartMutationResult FromRemoval(LibraryChartRemovalOutcome outcome, Exception failure)
    {
        Exception primary = outcome?.RequiredFailure;
        Exception combined = primary == null ? failure : failure == null ? primary : new AggregateException(primary, failure);
        return new SelectedChartMutationResult(
            combined == null,
            combined,
            mutationReceipt: outcome?.SessionReceipt,
            removalOutcome: outcome);
    }

    internal bool Succeeded { get; }

    internal Exception Failure { get; }

    /// <summary>Gets operation-scoped terminal facts for the selected library mutation, when applicable.</summary>
    internal LibraryMutationSessionReceipt MutationReceipt { get; }

    /// <summary>Includes the catalog commit observed by library deletion.</summary>
    internal bool HasDurableCommit => RemovalOutcome?.CatalogDurable == true || MutationReceipt?.DurableCommit == true;

    /// <summary>Session-based selected library mutations do not expose executor compensation recovery.</summary>
    internal bool ManualRecoveryRequired => false;

    /// <summary>
    /// Gets whether selected-chart finalization failed after durable state.
    /// </summary>
    internal bool HasDurableFinalizationFailure => RemovalOutcome?.RequiredFinalizationFailed == true || MutationReceipt?.HasDurableFinalizationFailure == true;

    internal bool CompletedWithCleanupFailure => MutationReceipt?.CompletedWithCleanupFailure == true;

    /// <summary>Gets bounded manual-inspection candidates retained by the session.</summary>
    internal IReadOnlyList<string> RecoveryPaths => MutationReceipt?.CandidatePaths ?? [];

    internal static SelectedChartMutationResult Completed { get; } = new(true, null);

    /// <summary>Preserves operation-scoped mutation facts without synthesizing per-item receipts.</summary>
    internal static SelectedChartMutationResult FromReceipt(LibraryMutationSessionReceipt mutationReceipt)
    {
        Exception requiredFailure = mutationReceipt?.PhysicalFailure
            ?? mutationReceipt?.ApplyFailure
            ?? mutationReceipt?.FinalizationFailure;
        bool durableStateRequired = mutationReceipt?.ConfirmedChangeCount > 0;
        bool succeeded = requiredFailure == null
            && (!durableStateRequired || mutationReceipt.DurableCommit);
        if (!succeeded && requiredFailure == null)
        {
            requiredFailure = new InvalidOperationException(
                "Confirmed library mutation did not produce a durable session receipt.");
        }
        return new SelectedChartMutationResult(succeeded, requiredFailure, mutationReceipt);
    }

    /// <summary>Retains receipts when an additional workflow failure occurs after mutation.</summary>
    internal static SelectedChartMutationResult Failed(Exception failure, LibraryMutationSessionReceipt mutationReceipt = null)
    {
        return new SelectedChartMutationResult(
            false,
            failure ?? throw new ArgumentNullException(nameof(failure)), mutationReceipt);
    }
}

internal sealed class SelectedChartMutationWorkflowOwner
{
    private readonly Func<BMSLibrary> libraryProvider;
    private readonly ChartFileOperationSynchronizer chartFileOperations;
    private readonly ChartMutationActivityOwner chartMutationActivity;
    private readonly IChartMutationPlaybackPort playback;
    private readonly IUiDialogService dialogs;
    private readonly IChartDeleteConfirmationDialogPort deleteConfirmation;
    private readonly ISelectedChartMutationStore store;

    internal SelectedChartMutationWorkflowOwner(
        Func<BMSLibrary> libraryProvider,
        ChartFileOperationSynchronizer chartFileOperations,
        ChartMutationActivityOwner chartMutationActivity,
        IChartMutationPlaybackPort playback,
        IUiDialogService dialogs,
        IChartDeleteConfirmationDialogPort deleteConfirmation,
        ISelectedChartMutationStore store = null)
    {
        this.libraryProvider = libraryProvider ?? throw new ArgumentNullException(nameof(libraryProvider));
        this.chartFileOperations = chartFileOperations ?? throw new ArgumentNullException(nameof(chartFileOperations));
        this.chartMutationActivity = chartMutationActivity ?? throw new ArgumentNullException(nameof(chartMutationActivity));
        this.playback = playback ?? throw new ArgumentNullException(nameof(playback));
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        this.deleteConfirmation = deleteConfirmation ?? throw new ArgumentNullException(nameof(deleteConfirmation));
        this.store = store ?? new BmsLibrarySelectedChartMutationStore();
    }

    internal event EventHandler<SelectedChartMutationWorkflowChangedEventArgs> WorkflowChanged;

    /// <summary>実行中の削除の進捗と取消です。物理処理を始めてから反映の終端まで値を持ちます。</summary>
    internal ChartDeletionProgressOwner DeletionProgress { get; } = new();

    /// <summary>UIで選択を固定し、共通受付を保持して背景で準備した同じ削除要求を確認後に実行します。</summary>
    internal async Task<SelectedChartMutationResult> DeleteAsync(SelectedChartDeleteRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        if (!TryEnterOperation(
            request.Section == MainViewOperationSection.InstallPending,
            out IDisposable operationGate))
        {
            try
            {
                return await RejectAdmissionAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return SelectedChartMutationResult.Failed(ex);
            }
        }
        bool operationGateTransferred = false;
        try
        {
            ChartDeleteTargetResolution resolution = ChartDeleteTargetResolver.Resolve(
                request.SelectedTargets,
                request.ContextTarget,
                request.Section);
            if (resolution.Route == ChartDeleteRoute.None || resolution.Targets.Count == 0)
            {
                return SelectedChartMutationResult.Completed;
            }

            List<LibraryChartRef> libraryCharts = resolution.Route == ChartDeleteRoute.Library
                ? [.. resolution.Targets
                    .Where(target => target != null && target.HasCapability(ChartOperationCapabilities.RemoveFromLibrary))
                    .Select(target => target.ToLibraryChartRef())
                    .Where(chart => chart != null)]
                : [];
            List<ChartFile> pendingCharts = resolution.Route == ChartDeleteRoute.Pending
                ? [.. resolution.Targets
                    .Where(target => target != null && target.HasCapability(ChartOperationCapabilities.UpdateInstallDestination))
                    .Select(target => target.Chart)
                    .Where(chart => chart != null)]
                : [];
            LibraryChartRemovalPreflight prepared = null;
            IReadOnlyList<string> deletableFolders = [];
            IReadOnlyList<string> protectedFolders = [];
            if (resolution.Route == ChartDeleteRoute.Library)
            {
                BMSLibrary library = RequireLibrary();
                LibraryChartRef[] copiedCharts = libraryCharts.ToArray();
                (prepared, deletableFolders, protectedFolders) = await Task.Run(() =>
                {
                    LibraryChartRemovalPreflight preflight = store.PrepareLibraryChartRemoval(library, copiedCharts);
                    ILookup<bool, string> candidates = preflight.WholeFolderCandidatePaths.ToLookup(preflight.IsProtectedWholeFolder);
                    return (preflight, (IReadOnlyList<string>)[.. candidates[false]], (IReadOnlyList<string>)[.. candidates[true]]);
                });
            }
            UiInteractionResult<bool> confirmation = await deleteConfirmation.ShowAsync(new ChartDeleteConfirmationRequest(
                resolution.Route == ChartDeleteRoute.Pending,
                request.SendToRecycleBin,
                prepared?.Targets.Count ?? pendingCharts.Select(chart => chart.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                deletableFolders,
                protectedFolders));
            if (confirmation == null)
            {
                return SelectedChartMutationResult.Failed(
                    new InvalidOperationException("Chart deletion confirmation returned no result."));
            }
            if (!confirmation.IsAccepted)
            {
                return confirmation.Status is UiInteractionStatus.CancelledByUser or UiInteractionStatus.ClosedByUser
                    ? SelectedChartMutationResult.Completed
                    : SelectedChartMutationResult.Failed(
                        confirmation.Error ?? new InvalidOperationException(
                            "Chart deletion confirmation could not be displayed (" + confirmation.Status + ")."));
            }
            bool deletesWholeFolders = confirmation.Value;

            List<string> approvedWholeFolderDeletePaths = [];
            if (deletesWholeFolders && prepared != null)
            {
                // 保護フォルダへの承認も渡し、直下の譜面を未実行として報告する既存の判定に任せます。
                approvedWholeFolderDeletePaths.AddRange(protectedFolders);
                foreach (string folderPath in deletableFolders)
                {
                    if (prepared.ContainsRegisteredUserRoot(folderPath))
                    {
                        // 登録解除は一括の承認に含めず、対象のルートを示して個別に確認します。
                        MessageBoxResult decision = await ConfirmWholeFolderAsync(prepared.GetWholeFolderConfirmationMessage(folderPath),
                            request.SendToRecycleBin ? MessageBoxResult.Yes : MessageBoxResult.Cancel);
                        if (decision == MessageBoxResult.Cancel) { return SelectedChartMutationResult.Completed; }
                        if (decision == MessageBoxResult.No) { continue; }
                    }
                    approvedWholeFolderDeletePaths.Add(folderPath);
                }
            }

            LibraryChartRemovalOutcome removalOutcome = null;
            IReadOnlyList<string> approvedFolderPaths = prepared?.GetExecutableWholeFolderPaths(approvedWholeFolderDeletePaths) ?? [];
            prepared = prepared?.ExcludeProtectedWholeFolderApprovals(approvedWholeFolderDeletePaths);
            Action pendingPublication = null;
            SelectedChartMutationResult result;
            try
            {
                result = await Task.Run(() => ExecuteMutation(
                    resolution.Route == ChartDeleteRoute.Pending
                    ? SelectedChartMutationRefreshScope.Pending
                    : SelectedChartMutationRefreshScope.Library,
                    (library, operationStore, notices) =>
                    {
                        ChartDeletionProgressControl progressControl = DeletionProgress.Begin();
                        try
                        {
                            if (resolution.Route == ChartDeleteRoute.Pending)
                            {
                                operationStore.RemovePendingCharts(
                                    library,
                                    pendingCharts,
                                    request.SendToRecycleBin,
                                    deletesWholeFolders,
                                    notices,
                                    progressControl);
                                return;
                            }

                            removalOutcome = operationStore.RemoveLibraryCharts(
                                library,
                                prepared,
                                request.SendToRecycleBin,
                                approvedFolderPaths, notices, progressControl, out pendingPublication);
                        }
                        finally
                        {
                            // 共通受付の解放と結果の報告より前に閉じ、次の削除の行と重ねません。
                            DeletionProgress.End();
                        }
                    },
                    acquiredOperationGate: operationGate,
                    physicalPaths: resolution.Route == ChartDeleteRoute.Library
                        ? prepared.Targets.Select(chart => chart.Path).Concat(approvedFolderPaths)
                        : pendingCharts.Select(chart => deletesWholeFolders ? Path.GetDirectoryName(chart.Path) : chart.Path),
                    stopPlayback: resolution.Route == ChartDeleteRoute.Pending || prepared.Targets.Count > 0)).ConfigureAwait(false);
            }
            finally
            {
                if (pendingPublication != null) { FileDbMutationReport.NotifyBestEffort(pendingPublication); }
            }
            operationGateTransferred = true;
            if (result.Busy)
            {
                return await NotifyPhysicalAdmissionBusyAsync().ConfigureAwait(false);
            }
            if (removalOutcome != null)
            {
                result = SelectedChartMutationResult.FromRemoval(removalOutcome, result.Failure);
                await LibraryChartRemovalReport.ShowAsync(dialogs, removalOutcome, result.Failure).ConfigureAwait(false);
            }
            return result;
        }
        catch (Exception ex)
        {
            return SelectedChartMutationResult.Failed(ex);
        }
        finally
        {
            if (!operationGateTransferred)
            {
                operationGate.Dispose();
            }
        }
    }

    /// <summary>要求のnullを同期検査し、通常譜面の全形式を背景で準備してから非同期確認と実行へ進みます。</summary>
    internal Task<SelectedChartMutationResult> RenameInvalidExtensionsAsync(
        SelectedInvalidExtensionRenameRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        return RenameInvalidExtensionsCoreAsync(request);
    }

    /// <summary>UIで固定した入力を共通受付の内側で準備し、捕捉I/Oを背景処理で待ってから確認します。</summary>
    private async Task<SelectedChartMutationResult> RenameInvalidExtensionsCoreAsync(
        SelectedInvalidExtensionRenameRequest request)
    {
        try
        {
            List<ChartOperationTarget> targets = [.. request.Targets
                .Where(target => target?.HasCapability(ChartOperationCapabilities.RenameInvalidExtension) == true)
                .Where(target => ChartFileKindResolver.IsBmsChartFile(target.Chart))];
            if (targets.Count == 0)
            {
                return SelectedChartMutationResult.Completed;
            }
            if (targets.Any(target =>
                target.IsPending != request.IsPendingSelected
                || (target.SourceScope == ChartOperationSourceScope.PendingPackage)
                != request.IsPendingSelected))
            {
                return SelectedChartMutationResult.Failed(
                    new InvalidOperationException(
                        "Selected chart rename targets do not match the current operation section."));
            }

            List<ChartFile> charts = [.. targets.Select(target => target.Chart)];
            if (!TryEnterOperation(request.IsPendingSelected, out IDisposable operationGate))
            {
                return await RejectAdmissionAsync().ConfigureAwait(false);
            }
            bool operationGateTransferred = false;
            try
            {
                IReadOnlyList<ChartFile> bCharts = [.. charts.Where(chart =>
                (Path.GetExtension(chart.Path) ?? string.Empty).StartsWith(".b", StringComparison.OrdinalIgnoreCase))];
                IReadOnlyList<ChartFile> pCharts = [.. charts.Where(chart =>
                (Path.GetExtension(chart.Path) ?? string.Empty).StartsWith(".p", StringComparison.OrdinalIgnoreCase))];
                IReadOnlyList<LibraryFileExtensionRenameBatch> libraryRenameBatches = [];
                if (!request.IsPendingSelected)
                {
                    BMSLibrary library = RequireLibrary();
                    libraryRenameBatches = await Task.Run(() =>
                    {
                        var batches = new List<LibraryFileExtensionRenameBatch>(2);
                        if (bCharts.Count > 0)
                        {
                            batches.Add(store.PrepareLibraryFileExtensionRenameBatch(library, bCharts, ".bmx"));
                        }
                        if (pCharts.Count > 0)
                        {
                            batches.Add(store.PrepareLibraryFileExtensionRenameBatch(library, pCharts, ".pmx"));
                        }
                        return batches.ToArray();
                    });
                }
                if (!await ConfirmMessageAsync(
                    BeMusicSeeker.Properties.Resources.Msg_rename_to_invalid,
                    "Invalid chart extension rename confirmation"))
                {
                    return SelectedChartMutationResult.Completed;
                }

                Task<SelectedChartMutationResult> task;
                if (!request.IsPendingSelected)
                {
                    task = Task.Run(() => ExecuteMutation(
                        SelectedChartMutationRefreshScope.Library,
                        mutation: null,
                        mutationWithReceipt: (library, operationStore, notices) => operationStore.RenameLibraryChartsWithReceipt(
                            library,
                            libraryRenameBatches,
                            notices),
                        acquiredOperationGate: operationGate,
                        physicalPaths: libraryRenameBatches.SelectMany(batch => batch.Targets.SelectMany(chart => new[] { chart.Path, Path.ChangeExtension(chart.Path, batch.NewExtension) }))));
                }
                else
                {
                    task = Task.Run(() => ExecuteMutation(
                        SelectedChartMutationRefreshScope.Pending,
                        (library, operationStore, notices) =>
                        {
                            if (bCharts.Count > 0)
                            {
                                operationStore.RenamePendingCharts(library, bCharts, ".bmx", notices);
                            }
                            if (pCharts.Count > 0)
                            {
                                operationStore.RenamePendingCharts(library, pCharts, ".pmx", notices);
                            }
                        },
                        acquiredOperationGate: operationGate,
                        physicalPaths: bCharts.SelectMany(chart => new[] { chart.Path, Path.ChangeExtension(chart.Path, ".bmx") })
                            .Concat(pCharts.SelectMany(chart => new[] { chart.Path, Path.ChangeExtension(chart.Path, ".pmx") }))));
                }
                operationGateTransferred = true;
                SelectedChartMutationResult result = await task.ConfigureAwait(false);
                if (result.Busy)
                {
                    return await NotifyPhysicalAdmissionBusyAsync().ConfigureAwait(false);
                }
                return !request.IsPendingSelected
                    ? await ReportInvalidExtensionRenameAsync(result).ConfigureAwait(false)
                    : result;
            }
            finally
            {
                if (!operationGateTransferred)
                {
                    operationGate.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            return SelectedChartMutationResult.Failed(ex);
        }
    }

    private async Task<SelectedChartMutationResult> ReportInvalidExtensionRenameAsync(
        SelectedChartMutationResult result)
    {
        await FileDbMutationReport.ShowAsync(
            dialogs,
            BeMusicSeeker.Properties.Resources.Rename_invalid_ext,
            result.MutationReceipt,
            result.Failure).ConfigureAwait(false);
        return result;
    }

    /// <summary>表示中の宛先行の直下にある適格な候補を、モデルで一段だけ非同期に取得します。</summary>
    internal Task<IReadOnlyList<string>> GetMoveDestinationChildrenAsync(string parent, string root)
        => Task.Run(() => libraryProvider()?.GetChartMoveDestinationChildren(parent, root) ?? []);

    /// <summary>選択した移動先を受付後に判定し、確認の承認後に準備済みの譜面移動を開始します。</summary>
    internal async Task<SelectedChartMutationResult> MoveAsync(SelectedChartMoveRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        try
        {
            if (string.IsNullOrWhiteSpace(request.NewParentDirectory)
                || !ChartLibraryMoveRequest.TryCreate(
                    request.Targets,
                    request.NewParentDirectory,
                    out ChartLibraryMoveRequest moveRequest))
            {
                return SelectedChartMutationResult.Completed;
            }

            if (!TryEnterOperation(pending: false, out IDisposable operationGate))
            {
                return await RejectAdmissionAsync().ConfigureAwait(false);
            }
            bool operationGateTransferred = false;
            BMSLibrary library = null;
            ChartMoveDestination destination = default;
            try
            {
                library = RequireLibrary();
                (destination, moveRequest) = await Task.Run(() =>
                {
                    ChartMoveDestination checkedDestination = store.CheckMoveDestination(library, moveRequest.NewParentDirectory);
                    return checkedDestination.Failure == ChartMoveDestinationFailure.None
                        ? (checkedDestination, store.PrepareLibraryMove(library, moveRequest.WithDestination(checkedDestination.Path)))
                        : (checkedDestination, moveRequest);
                });
                if (destination.Failure != ChartMoveDestinationFailure.None)
                {
                    return SelectedChartMutationResult.NotAccepted;
                }
                if (!await ConfirmMessageAsync(
                    string.Format(BeMusicSeeker.Properties.Resources.MoveDestinationConfirm, destination.Path),
                    "Selected chart library move confirmation"))
                {
                    return SelectedChartMutationResult.Completed;
                }

                Task<SelectedChartMutationResult> task = Task.Run(() => ExecuteMutation(
                    SelectedChartMutationRefreshScope.Library,
                    mutation: null,
                    mutationWithReceipt: (library, operationStore, notices) => operationStore.MoveLibraryChartsWithReceipt(library, moveRequest, notices),
                    publishMutationApplied: true,
                    acquiredOperationGate: operationGate,
                    physicalPaths: moveRequest.PreparedBatch?.Moves.SelectMany(plan => new[] { plan.SourceDirectory, plan.DestinationDirectory }),
                    stopPlayback: moveRequest.PreparedBatch == null || moveRequest.PreparedBatch.Moves.Count > 0));
                operationGateTransferred = true;
                SelectedChartMutationResult result = await task.ConfigureAwait(false);
                if (result.Busy)
                {
                    return await NotifyPhysicalAdmissionBusyAsync().ConfigureAwait(false);
                }
                await FileDbMutationReport.ShowAsync(dialogs, BeMusicSeeker.Properties.Resources.FileDbMutationReport_Move,
                    result.MutationReceipt, result.Failure).ConfigureAwait(false);
                return result;
            }
            finally
            {
                if (!operationGateTransferred)
                {
                    operationGate.Dispose();
                }
                if (destination.Failure != ChartMoveDestinationFailure.None)
                {
                    await ReportMoveDestinationRejectionAsync(library, destination).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            return SelectedChartMutationResult.Failed(ex);
        }
    }

    private Task ReportMoveDestinationRejectionAsync(BMSLibrary library, ChartMoveDestination destination)
    {
        string template = destination.Failure switch
        {
            ChartMoveDestinationFailure.OutsideRoots => BeMusicSeeker.Properties.Resources.MoveDestinationOutside,
            ChartMoveDestinationFailure.OwnedCharts => BeMusicSeeker.Properties.Resources.MoveDestinationOwned,
            ChartMoveDestinationFailure.Link => BeMusicSeeker.Properties.Resources.MoveDestinationLink,
            ChartMoveDestinationFailure.Unavailable => BeMusicSeeker.Properties.Resources.MoveDestinationUnavailable,
            _ => throw new ArgumentOutOfRangeException(nameof(destination)),
        };
        var notices = new LibraryOperationNotices();
        notices.Add(new BMSLibrary.OperationDialogMessage(string.Format(template, destination.Path),
            BeMusicSeeker.Properties.Resources.Warning, MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK));
        return FileDbMutationReport.BeginRequestOperationNotices(dialogs, notices,
            () => library.IsShutdownRequested, "selectedChartMoveDestination");
    }

    private async Task<SelectedChartMutationResult> ExecuteMutation(
        SelectedChartMutationRefreshScope refreshScope,
        Action<BMSLibrary, ISelectedChartMutationStore, LibraryOperationNotices> mutation,
        Func<BMSLibrary, ISelectedChartMutationStore, LibraryOperationNotices, LibraryMutationSessionReceipt> mutationWithReceipt = null,
        bool publishMutationApplied = false,
        IDisposable acquiredOperationGate = null,
        IEnumerable<string> physicalPaths = null,
        bool stopPlayback = true)
    {
        IDisposable operationGate = acquiredOperationGate
            ?? throw new ArgumentNullException(nameof(acquiredOperationGate));
        BMSLibrary library;
        try
        {
            library = RequireLibrary();
        }
        catch (Exception ex)
        {
            operationGate.Dispose();
            return SelectedChartMutationResult.Failed(ex);
        }

        using LibraryFileMutationCapability capability = chartFileOperations.CreateMutationCapability(operationGate);
        ISelectedChartMutationStore operationStore = store.ForAcceptedOperation(capability);
        LibraryFileMutationLease playlistLease = null;
        LibraryFileMutationCapability playlistCapability = null;
        LibraryFileMutationCapability combinedCapability = null;
        var notices = new LibraryOperationNotices();
        IDisposable activityLease = null;
        bool suppressionStarted = false;
        LibraryMutationSessionReceipt mutationReceipt = null;
        bool mutationApplied = false;
        bool physicalAdmissionBusy = false;
        var failures = new List<ExceptionDispatchInfo>();
        try
        {
            if (physicalPaths != null)
            {
                // 対象別受付Pの使用中は、活動・再生停止・変更へ進まず、解放後に所有者が一度だけ警告します。
                physicalAdmissionBusy = !operationStore.TryBeginPhysicalMutation(
                    library, physicalPaths, out playlistLease);
                if (!physicalAdmissionBusy)
                {
                    playlistCapability = playlistLease?.CreateMutationCapability();
                    combinedCapability = capability.WithPlaylistCapability(playlistCapability);
                    operationStore = store.ForAcceptedOperation(combinedCapability);
                }
            }
            if (!physicalAdmissionBusy)
            {
                activityLease = chartMutationActivity.Enter();
                if (stopPlayback) { await playback.StopPlaybackForMutationAsync().ConfigureAwait(false); }
                suppressionStarted = true;
                PublishRefreshSuppressionChanged(isSuppressed: true, scope: refreshScope);
                if (mutationWithReceipt == null)
                {
                    mutation(library, operationStore, notices);
                }
                else
                {
                    mutationReceipt = mutationWithReceipt(library, operationStore, notices)
                        ?? throw new InvalidOperationException("Selected chart mutation returned no session receipt.");
                }
                if (publishMutationApplied
                    && (mutationReceipt == null
                        || (mutationReceipt.DurableCommit
                            && !mutationReceipt.HasDurableFinalizationFailure)))
                {
                    mutationApplied = true;
                }
            }
        }
        catch (Exception ex)
        {
            failures.Add(ExceptionDispatchInfo.Capture(ex));
        }
        finally
        {
            if (failures.Count == 0 && mutationApplied)
            {
                CaptureNotification(() => PublishMutationApplied(libraryPathChanged: true));
            }
            // 抑制解除で流れる失効ツリーの反映からの重複選択を準備へ合流させるため、解除の通知より前に登録する。
            Task acceptedPreparation = library.CompleteAcceptedDuplicateDataAsync(capability);
            if (suppressionStarted)
            {
                CaptureNotification(() => PublishRefreshSuppressionChanged(isSuppressed: false, scope: null));
            }
            if (activityLease != null)
            {
                CaptureNotification(activityLease.Dispose);
            }
            try { await acceptedPreparation.ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(ExceptionDispatchInfo.Capture(failure)); }
            CaptureCleanupFailure(() => combinedCapability?.Dispose(), failures);
            CaptureCleanupFailure(() => playlistCapability?.Dispose(), failures);
            CaptureCleanupFailure(() => playlistLease?.Dispose(), failures);
            CaptureCleanupFailure(operationGate.Dispose, failures);
        }
        // 論理Lと対象別Pの解放後に、集めた案内を例外・取消の経路でも依頼します。表示の完了は待たず、失敗は結果を変えません。
        await FileDbMutationReport.BeginRequestOperationNotices(
            dialogs, notices, () => library.IsShutdownRequested, "selectedChartMutation").ConfigureAwait(false);
        return failures.Count switch
        {
            0 when physicalAdmissionBusy => SelectedChartMutationResult.RejectedBusy,
            0 => mutationReceipt == null
                ? SelectedChartMutationResult.Completed
                : SelectedChartMutationResult.FromReceipt(mutationReceipt),
            1 => SelectedChartMutationResult.Failed(CombineReceiptFailure(failures[0].SourceException), mutationReceipt),
            _ => SelectedChartMutationResult.Failed(
                CombineReceiptFailure(new AggregateException(failures.Select(failure => failure.SourceException))), mutationReceipt),
        };

        void CaptureNotification(Action notification)
        {
            if (mutationWithReceipt != null)
            {
                FileDbMutationReport.NotifyBestEffort(notification);
            }
            else
            {
                CaptureCleanupFailure(notification, failures);
            }
        }

        Exception CombineReceiptFailure(Exception failure)
        {
            Exception primary = mutationReceipt == null ? null : SelectedChartMutationResult.FromReceipt(mutationReceipt).Failure;
            return primary == null ? failure : new AggregateException(primary, failure);
        }
    }

    private void PublishRefreshSuppressionChanged(
        bool isSuppressed,
        SelectedChartMutationRefreshScope? scope)
    {
        WorkflowChanged?.Invoke(
            this,
            new SelectedChartMutationRefreshSuppressionChangedEventArgs(isSuppressed, scope));
    }

    private void PublishMutationApplied(bool libraryPathChanged = false)
    {
        WorkflowChanged?.Invoke(
            this,
            new SelectedChartMutationAppliedEventArgs(libraryPathChanged));
    }

    /// <summary>明示Noだけを譜面のみへ進め、Cancelと既定Yesを持つ閉鎖も要求全体の取消として区別します。</summary>
    private async Task<MessageBoxResult> ConfirmWholeFolderAsync(string message, MessageBoxResult defaultResult)
    {
        UiDialogResult result = await dialogs.ConfirmAsync(new UiConfirmationRequest(message,
            BeMusicSeeker.Properties.Resources.MessageBoxTitle_Confirm, MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question, defaultResult));
        if (result == null) { throw new InvalidOperationException("Whole-folder deletion confirmation returned no result."); }
        return result.Status switch
        {
            UiDialogStatus.Accepted => MessageBoxResult.Yes,
            UiDialogStatus.Rejected => MessageBoxResult.No,
            UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser => MessageBoxResult.Cancel,
            _ => throw result.Exception ?? new InvalidOperationException(
                "Whole-folder deletion confirmation could not be displayed (" + result.Status + ").")
        };
    }

    private async Task<bool> ConfirmMessageAsync(
        string message,
        string routeName)
    {
        UiDialogResult result = await dialogs.ConfirmAsync(new UiConfirmationRequest(
            message,
            BeMusicSeeker.Properties.Resources.Confirm,
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Cancel));
        if (result == null)
        {
            throw new InvalidOperationException(routeName + " returned no result.");
        }
        return result.Status switch
        {
            UiDialogStatus.Accepted => true,
            UiDialogStatus.Rejected or UiDialogStatus.CancelledByUser => false,
            UiDialogStatus.ClosedByUser => result.IsPositive,
            _ => throw result.Exception ?? new InvalidOperationException(
                routeName + " could not be displayed (" + result.Status + ").")
        };
    }

    private BMSLibrary RequireLibrary()
    {
        return libraryProvider()
            ?? throw new InvalidOperationException("Selected chart mutation library is not available.");
    }

    private bool TryEnterOperation(bool pending, out IDisposable operationGate) =>
        chartFileOperations.TryEnter(out operationGate);

    /// <summary>
    /// 共通受付Lを取得できなかった明示要求を、副作用前に終えます。終了要求で受付が閉じた場合は通知せず未受理を返し、
    /// それ以外の使用中（同じ所有者の実行中を含む）は警告を一度だけ表示して <see cref="SelectedChartMutationResult.RejectedBusy"/> を返します。
    /// </summary>
    private async Task<SelectedChartMutationResult> RejectAdmissionAsync()
    {
        if (chartFileOperations.IsAdmissionClosed)
        {
            return SelectedChartMutationResult.NotAccepted;
        }
        await ShowBusyWarningAsync().ConfigureAwait(false);
        return SelectedChartMutationResult.RejectedBusy;
    }

    /// <summary>
    /// 確認後に対象別受付Pを取得できず、LとPを解放済みの実行結果を利用者へ一度だけ警告します。
    /// 終了要求後は通知せず、受付使用中の結果だけを返します。
    /// </summary>
    private async Task<SelectedChartMutationResult> NotifyPhysicalAdmissionBusyAsync()
    {
        if (libraryProvider()?.IsShutdownRequested != true && !chartFileOperations.IsAdmissionClosed)
        {
            await ShowBusyWarningAsync().ConfigureAwait(false);
        }
        return SelectedChartMutationResult.RejectedBusy;
    }

    private async Task ShowBusyWarningAsync()
    {
        UiDialogResult result = await dialogs.ShowMessageAsync(UiMessageRequest.CreateWarning(
            BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy,
            BeMusicSeeker.Properties.Resources.Warning)).ConfigureAwait(false);
        UiDialogRoute.ThrowIfNotShown(result, "Selected chart mutation Busy notification");
    }

    private static void CaptureCleanupFailure(Action action, ICollection<ExceptionDispatchInfo> failures)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            failures.Add(ExceptionDispatchInfo.Capture(ex));
        }
    }
}

internal sealed class BmsLibrarySelectedChartMutationStore : ISelectedChartMutationStore
{
    private readonly LibraryFileMutationCapability capability;

    /// <summary>受理済み操作の明示権限を物理変更へ渡す窓口を作ります。元leaseの所有と実終端は呼出元が担当します。</summary>
    internal BmsLibrarySelectedChartMutationStore(LibraryFileMutationCapability capability = null) { this.capability = capability; }

    /// <summary>取得済み共通権限を明示的に内部変更へ渡すportを構成します。呼出元が実処理・後片付けまで元leaseを保持します。</summary>
    public ISelectedChartMutationStore ForAcceptedOperation(LibraryFileMutationCapability capability) => new BmsLibrarySelectedChartMutationStore(capability);

    /// <summary>本番の保存済み管理範囲で条件付きPを判定し、外側が停止・変更・通知終端まで保持するleaseを返します。</summary>
    public bool TryBeginPhysicalMutation(BMSLibrary library, IEnumerable<string> paths, out LibraryFileMutationLease lease)
        => library.TryEnterManagedOutputMutation(paths, out lease, capability);

    /// <summary>モデルで確認前の固定削除要求を捕捉します。</summary>
    public LibraryChartRemovalPreflight PrepareLibraryChartRemoval(
        BMSLibrary library,
        IReadOnlyList<LibraryChartRef> charts)
    {
        return library.PrepareLibraryChartRemoval(charts);
    }

    /// <summary>確認前の固定要求と生存権限をモデルへ渡し、削除事実と親解放後の純root保留通知を返します。</summary>
    public LibraryChartRemovalOutcome RemoveLibraryCharts(
        BMSLibrary library,
        LibraryChartRemovalPreflight prepared,
        bool sendToRecycleBin,
        IReadOnlyList<string> approvedWholeFolderDeletePaths,
        LibraryOperationNotices notices,
        ChartDeletionProgressControl progressControl, out Action publication)
    {
        return library.RemoveLibraryCharts(
            prepared, sendToRecycleBin, approvedWholeFolderDeletePaths, notices, capability, out publication, progressControl);
    }

    public void RemovePendingCharts(
        BMSLibrary library,
        IReadOnlyList<ChartFile> charts,
        bool sendToRecycleBin,
        bool deleteContainingPackageFoldersWhenNoBms,
        LibraryOperationNotices notices,
        ChartDeletionProgressControl progressControl)
    {
        library.RemovePendingCharts(charts, notices, sendToRecycleBin, deleteContainingPackageFoldersWhenNoBms, capability, progressControl);
    }

    public void RenamePendingCharts(
        BMSLibrary library,
        IReadOnlyList<ChartFile> charts,
        string newExtension,
        LibraryOperationNotices notices)
    {
        library.RenamePendingBmsFormatChartFileExtensions(charts, newExtension, notices, capability);
    }

    /// <summary>モデルで確認前の固定拡張子変更要求を捕捉します。</summary>
    public LibraryFileExtensionRenameBatch PrepareLibraryFileExtensionRenameBatch(
        BMSLibrary library, IReadOnlyList<ChartFile> charts, string newExtension)
        => library.PrepareLibraryFileExtensionRenameBatch(charts, newExtension);

    /// <summary>拡張子の種類が異なる譜面も一つの変更セッションで扱います。</summary>
    public LibraryMutationSessionReceipt RenameLibraryChartsWithReceipt(
        BMSLibrary library,
        IReadOnlyList<LibraryFileExtensionRenameBatch> batches,
        LibraryOperationNotices notices)
    {
        return library.RenameBMSFilesExtensionsWithReceipt(batches, notices, unregister: true, capability: capability);
    }

    /// <summary>本番の移動計画を一回固定し、停止と物理実行が同じ対象を使う要求へ接続します。</summary>
    public ChartLibraryMoveRequest PrepareLibraryMove(BMSLibrary library, ChartLibraryMoveRequest request)
        => request.WithPreparedBatch(library.PrepareLibraryRootMoveBatch(request.Charts, request.NewParentDirectory));

    /// <summary>停止前と同じ固定計画・生存L/Pで移動し、確定事実を終端へ返します。</summary>
    public LibraryMutationSessionReceipt MoveLibraryChartsWithReceipt(
        BMSLibrary library,
        ChartLibraryMoveRequest request,
        LibraryOperationNotices notices)
    {
        return library.MoveLibraryRootFolderWithReceipt(
            request.Charts,
            request.NewParentDirectory,
            notices,
            false,
            reportAtTerminal: true, capability: capability, preparedBatch: request.PreparedBatch);
    }
}
