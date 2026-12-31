using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Views.Dialogs;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;

namespace BeMusicSeeker.ViewModels;

internal enum PendingPackageRefreshScope
{
    DestinationState,
    PackageMutation
}

internal abstract class PendingPackageWorkflowChangedEventArgs : EventArgs
{
}

internal sealed class PendingPackageRefreshSuppressionChangedEventArgs : PendingPackageWorkflowChangedEventArgs
{
    internal PendingPackageRefreshSuppressionChangedEventArgs(
        bool isSuppressed,
        PendingPackageRefreshScope? scope)
    {
        IsSuppressed = isSuppressed;
        Scope = scope;
    }

    internal bool IsSuppressed { get; }

    internal PendingPackageRefreshScope? Scope { get; }
}

internal sealed class PendingPackageMutationAppliedEventArgs : PendingPackageWorkflowChangedEventArgs
{
    /// <summary>
    /// 導入先操作の完了時に、単独譜面の投影と一覧への影響をまとめて渡します。
    /// パッケージ項目はそれ自身を正本とし、全変更項目を局所表示用のProjectionChartsだけへ渡します。
    /// </summary>
    internal PendingPackageMutationAppliedEventArgs(
        IEnumerable<ChartFile> changedCharts = null,
        bool installDestinationStateChanged = false,
        bool identitySortKeyChanged = false,
        bool displayStateChanged = false,
        IEnumerable<ChartFile> projectionCharts = null)
    {
        ChangedCharts = Array.AsReadOnly(changedCharts?.ToArray() ?? Array.Empty<ChartFile>());
        InstallDestinationStateChanged = installDestinationStateChanged;
        IdentitySortKeyChanged = identitySortKeyChanged;
        DisplayStateChanged = displayStateChanged;
        ProjectionCharts = projectionCharts == null ? ChangedCharts : Array.AsReadOnly(projectionCharts.ToArray());
        HasLocalDestinationProjection = projectionCharts != null;
    }

    /// <summary>一覧の一時状態へ反映する変更済みの単独譜面。</summary>
    internal IReadOnlyList<ChartFile> ChangedCharts { get; }

    internal bool InstallDestinationStateChanged { get; }

    internal bool IdentitySortKeyChanged { get; }

    internal bool DisplayStateChanged { get; }

    /// <summary>現在行を局所更新する対象です。正本を持つpackage行は一時状態辞書へ入れず、このキーだけを再評価します。</summary>
    internal IReadOnlyList<ChartFile> ProjectionCharts { get; }

    /// <summary>セル編集が確定対象を渡し、既存一覧の局所反映だけで表示を終える要求です。他の推定・消去操作の更新方針は維持します。</summary>
    internal bool HasLocalDestinationProjection { get; }

    /// <summary>受信側が接続する必要表示の実Task。送信側は論理受付を保持したままこの終端を回収します。</summary>
    internal Task Presentation { get; set; } = Task.CompletedTask;
}

internal sealed class PendingPackageMutationResult
{
    private PendingPackageMutationResult(
        bool succeeded,
        Exception failure,
        bool shouldApplyView,
        PackageCatalogSection? emptySection,
        LibraryMutationSessionReceipt sessionReceipt = null,
        bool hasInstallRefusal = false)
    {
        Succeeded = succeeded;
        Failure = failure;
        ShouldApplyView = shouldApplyView;
        EmptySection = emptySection;
        SessionReceipt = sessionReceipt;
        HasInstallRefusal = hasInstallRefusal;
    }

    internal bool Succeeded { get; }

    /// <summary>元packageの確定条件による非例外の導入拒否です。物理失敗や未設定DSTへ読み替えません。</summary>
    internal bool HasInstallRefusal { get; }

    /// <summary>確定済み成功と既存Failureを保持したまま、拒否を含む操作の結果を作ります。</summary>
    internal PendingPackageMutationResult WithInstallRefusal()
        => new(false, Failure, ShouldApplyView, EmptySection, SessionReceipt, hasInstallRefusal: true);

    internal Exception Failure { get; }

    internal bool ShouldApplyView { get; }

    internal PackageCatalogSection? EmptySection { get; }

    /// <summary>pending package mutation が install session を通った場合の canonical terminal facts。</summary>
    internal LibraryMutationSessionReceipt SessionReceipt { get; }

    /// <summary>保留項目の変更前に見つかった immutable な宛先型衝突を取得します。</summary>
    internal IReadOnlyList<FileDbMutationDestinationTypeConflict> DestinationTypeConflicts =>
        SessionReceipt?.DestinationTypeConflicts ?? [];

    internal bool HasDurableCommit => SessionReceipt?.DurableCommit == true;

    internal bool ManualRecoveryRequired => SessionReceipt?.ManualRecoveryRequired == true;

    /// <summary>Gets whether a durable pending-package finalizer failed.</summary>
    internal bool HasDurableFinalizationFailure => SessionReceipt?.HasDurableFinalizationFailure == true;

    internal bool CompletedWithCleanupFailure => SessionReceipt?.CompletedWithCleanupFailure == true;

    internal IReadOnlyList<string> RecoveryPaths => SessionReceipt?.CandidatePaths ?? [];

    internal static PendingPackageMutationResult Completed { get; } = new(true, null, true, null);

    internal static PendingPackageMutationResult Rejected { get; } = new(false, null, false, null);

    internal static PendingPackageMutationResult CompletedFor(
        PackageCatalogSection? emptySection,
        LibraryMutationSessionReceipt sessionReceipt = null)
    {
        return new PendingPackageMutationResult(true, null, true, emptySection, sessionReceipt);
    }

    internal static PendingPackageMutationResult FailedBeforeMutation(Exception failure)
    {
        return new PendingPackageMutationResult(
            false,
            failure ?? throw new ArgumentNullException(nameof(failure)),
            false,
            null);
    }

    internal static PendingPackageMutationResult FailedAfterMutation(
        Exception failure,
        PackageCatalogSection? emptySection = null,
        LibraryMutationSessionReceipt sessionReceipt = null)
    {
        return new PendingPackageMutationResult(
            false,
            failure ?? throw new ArgumentNullException(nameof(failure)),
            true,
            emptySection,
            sessionReceipt);
    }

    internal static PendingPackageMutationResult FromTerminal(
        LibraryMutationSessionReceipt sessionReceipt,
        PackageCatalogSection? emptySection = null)
    {
        if (sessionReceipt?.HasRequiredFailure == true)
        {
            return new PendingPackageMutationResult(
                false,
                sessionReceipt.PrimaryFailure,
                true,
                emptySection,
                sessionReceipt);
        }
        return CompletedFor(emptySection, sessionReceipt);
    }
}

internal interface IPendingPackageStore
{
    /// <summary>受理済み操作の明示権限を物理変更へ渡す窓口を返します。呼出元が実処理・後片付けまで元leaseを保持します。</summary>
    IPendingPackageStore ForAcceptedOperation(LibraryFileMutationCapability capability) => this;

    /// <summary>導入を実行するモデルの進捗通知先を返し、呼出元が準備から必須後処理まで所有します。</summary>
    BMSLibrary.ManualEstimatedInstallProgressWriter CreateManualInstallProgress(BMSLibrary library) => null;

    /// <summary>一操作の候補方針で保留パッケージを推定します。既所持だけの対象も含みます。</summary>
    void SearchPackages(
        BMSLibrary library,
        IReadOnlyList<ChartPackage> packages,
        InstallEstimationCandidatePolicy candidatePolicy);

    IReadOnlyList<ChartFile> SearchPending(
        BMSLibrary library,
        PendingInstallDestinationSearchRequest request);

    IReadOnlyList<ChartFile> ClearPackages(IReadOnlyList<ChartPackage> packages);

    IReadOnlyList<ChartFile> ClearPending(
        BMSLibrary library,
        PendingInstallDestinationClearRequest request);

    /// <summary>固定済み物理scopeの条件付きPを停止前に取得します。純portは独立した処理判定を維持します。</summary>
    bool TryBeginPhysicalMutation(BMSLibrary library, IEnumerable<string> paths, out LibraryFileMutationLease lease)
    { lease = null; return true; }

    /// <summary>
    /// 保留導入または資源上書きの実scopeと実行窓口を一回準備し、交差する対象別受付Pを取得します。取得Pは呼出元が実終端まで保持します。
    /// Pが使用中ならfalseを返し、停止も物理実行も行いません。純portは常に受理します。
    /// </summary>
    bool TryPreparePackagePhysicalMutation(BMSLibrary library, IReadOnlyList<ChartPackage> packages,
        bool forceInstall, bool overwriteResources, out IPendingPackageStore prepared, out LibraryFileMutationLease lease)
    { prepared = this; lease = null; return true; }

    IReadOnlyList<ChartFile> SearchCorrect(
        BMSLibrary library,
        RepairInstalledLocationRequest request);

    IReadOnlyList<ChartFile> ClearCorrect(
        BMSLibrary library,
        RepairInstalledLocationRequest request);

    /// <summary>検証・適用した全項目の現在値を返します。拒否はnullとし、所属全体への編集を一行へ縮めません。拒否の理由は操作の収集先へ加え、受付の解放後に表示します。</summary>
    IReadOnlyList<ChartFile> SetPending(
        BMSLibrary library,
        PendingInstallDestinationEditRequest request,
        string destinationDirectory,
        LibraryOperationNotices notices);

    /// <summary>保持済みの先頭候補を一括設定し、設定した全項目の現在値を返します。検証の拒否は一件の案内にまとめて収集先へ加えます。</summary>
    IReadOnlyList<ChartFile> SetFirstCandidates(
        BMSLibrary library,
        FirstInstallCandidateRequest request,
        LibraryOperationNotices notices);

    IReadOnlyList<ChartPackage> ResolvePendingPackages(
        BMSLibrary library,
        IReadOnlyList<ChartOperationTarget> targets);

    /// <summary>保留パッケージの強制導入を実行し、変更セッションの確定結果を返します。</summary>
    LibraryMutationSessionReceipt ForceInstallPackagesWithReceipt(
        BMSLibrary library,
        IReadOnlyList<ChartPackage> packages,
        ISet<ChartPackage> approvedNormalInstallOverridePackages,
        LibraryOperationNotices notices);

    /// <summary>保留パッケージの手動導入を実行し、変更セッションを含む集約結果を返します。</summary>
    /// <param name="progressWriter">受付から実終端までの同じ手動導入行へ工程を届けます。</param>
    PendingInstallBatchResult ManualInstallPackagesWithReceipt(
        BMSLibrary library,
        IReadOnlyList<ChartPackage> packages,
        LibraryOperationNotices notices,
        IPackageInstallProgressWriter progressWriter = null);

    bool IsPendingSectionEmpty(BMSLibrary library);

    IReadOnlyList<BMSLibrary.DuplicateInstallRepairConfirmation> GetDuplicateInstallRepairConfirmations(
        BMSLibrary library,
        IReadOnlyList<ChartFile> repairCharts);

    /// <summary>Returns repair movement and deletion facts to the operation terminal.</summary>
    /// <param name="approvedDuplicateRemovalChartPaths">利用者が判断した重複削除パス。削除しない判断は空の一覧です。</param>
    LibraryFixInstallationResult FixInstalledLocations(
        BMSLibrary library,
        IReadOnlyList<ChartFile> repairCharts,
        IReadOnlyList<string> approvedDuplicateRemovalChartPaths,
        LibraryOperationNotices notices);

    /// <summary>原本削除と資源上書きそれぞれの対象範囲で全譜面が所持済みの保留を取得します。</summary>
    IReadOnlyList<ChartPackage> GetInstalledOnlyPendingPackages(BMSLibrary library, bool forResourceOverwrite = false);

    IReadOnlyList<ChartFile> GetPendingBmsFormatCharts(BMSLibrary library);

    void DeletePendingPackageSources(
        BMSLibrary library,
        IReadOnlyList<ChartPackage> packages,
        LibraryOperationNotices notices,
        CancellationToken cancellationToken,
        Action onEachProcessed);

    void RenamePendingZeroNoteCharts(
        BMSLibrary library,
        IReadOnlyList<ChartFile> charts,
        LibraryOperationNotices notices,
        CancellationToken cancellationToken,
        Action onEachProcessed);

    PendingInstalledOnlyResourceOverwriteResult OverwriteInstalledOnlyPendingPackageResources(
        BMSLibrary library,
        IReadOnlyList<ChartPackage> packages,
        LibraryOperationNotices notices,
        CancellationToken cancellationToken,
        Action onEachProcessed);
}

internal sealed class PendingPackageWorkflowOwner
{
    private readonly Func<BMSLibrary> libraryProvider;
    private readonly ChartFileOperationSynchronizer chartFileOperations;
    private readonly ChartMutationActivityOwner chartMutationActivity;
    private readonly IChartMutationPlaybackPort playback;
    private readonly IUiDialogService dialogs;
    private readonly IPendingPackageStore store;
    private readonly Func<InstallDestinationWorkflowSettingsSnapshot> settingsProvider;
    private readonly IExternalShellGateway externalShellGateway;
    private readonly Func<Exception, Task> exitForUnrestoredDestination;

    internal event EventHandler<PendingPackageWorkflowChangedEventArgs> WorkflowChanged;

    /// <summary>導入操作を所有し、既存宛先の復元不能時だけ実終端後に明示的なアプリ終了へ接続します。</summary>
    internal PendingPackageWorkflowOwner(
        Func<BMSLibrary> libraryProvider,
        ChartFileOperationSynchronizer chartFileOperations,
        ChartMutationActivityOwner chartMutationActivity,
        IChartMutationPlaybackPort playback,
        IUiDialogService dialogs,
        Func<InstallDestinationWorkflowSettingsSnapshot> settingsProvider,
        IExternalShellGateway externalShellGateway,
        IPendingPackageStore store = null,
        Func<Exception, Task> exitForUnrestoredDestination = null)
    {
        this.exitForUnrestoredDestination = exitForUnrestoredDestination
            ?? (failure => Task.FromException(new InvalidOperationException("Unrestored destination exit is not connected.", failure)));
        this.libraryProvider = libraryProvider ?? throw new ArgumentNullException(nameof(libraryProvider));
        this.chartFileOperations = chartFileOperations ?? throw new ArgumentNullException(nameof(chartFileOperations));
        this.chartMutationActivity = chartMutationActivity ?? throw new ArgumentNullException(nameof(chartMutationActivity));
        this.playback = playback ?? throw new ArgumentNullException(nameof(playback));
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        this.settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
        this.store = store ?? new BmsLibraryPendingPackageStore();
        this.externalShellGateway = externalShellGateway
            ?? throw new ArgumentNullException(nameof(externalShellGateway));
    }

    internal bool CanOpenInstallDestination(
        ChartOperationTarget rowTarget,
        IEnumerable<ChartOperationTarget> selectedTargets,
        bool isPendingSection,
        bool isPlaylistRow)
    {
        if (!isPendingSection || isPlaylistRow || rowTarget?.IsPlaylistMissing == true)
        {
            return false;
        }

        IReadOnlyList<ChartOperationTarget> targets = [.. (selectedTargets ?? [])];
        if (targets.Count == 0 && rowTarget != null)
        {
            targets = [rowTarget];
        }
        return targets.Any(target => target?.HasCapability(ChartOperationCapabilities.UpdateInstallDestination) == true);
    }

    internal async Task OpenInstallDestinationForChartsAsync(
        IEnumerable<ChartOperationTarget> targets)
    {
        if (targets == null)
        {
            throw new ArgumentNullException(nameof(targets));
        }
        IReadOnlyList<ChartOperationTarget> targetSnapshot = [.. targets];
        if (targetSnapshot.Count == 0)
        {
            return;
        }
        if (targetSnapshot.Count > 1)
        {
            await ShowMessageAsync(
                BeMusicSeeker.Properties.Resources.Msg_open_install_destination_multiple_selected,
                BeMusicSeeker.Properties.Resources.Information,
                MessageBoxImage.Information,
                "Open install destination multiple selection notice");
        }
        if (!TryResolveInstallDestination(
            targetSnapshot[0]?.Chart,
            out string installDirectory,
            out string reason))
        {
            await ShowMessageAsync(
                reason,
                BeMusicSeeker.Properties.Resources.Warning,
                MessageBoxImage.Exclamation,
                "Open install destination warning");
            return;
        }
        OpenInstallDestination(installDirectory);
    }

    internal async Task OpenInstallDestinationForPackageAsync(ChartPackage package)
    {
        if (package == null)
        {
            throw new ArgumentNullException(nameof(package));
        }
        string reason = null;
        IReadOnlyList<PackageChartEntry> entrySnapshot = [.. package.ChartEntries ?? []];
        foreach (PackageChartEntry entry in entrySnapshot)
        {
            if (TryResolveInstallDestination(
                entry?.Chart,
                out string installDirectory,
                out reason))
            {
                OpenInstallDestination(installDirectory);
                return;
            }
        }
        await ShowMessageAsync(
            string.IsNullOrWhiteSpace(reason)
                ? BeMusicSeeker.Properties.Resources.Msg_open_install_destination_missing
                : reason,
            BeMusicSeeker.Properties.Resources.Warning,
            MessageBoxImage.Exclamation,
            "Open install destination warning");
    }

    internal void OpenPackageSourceInExplorer(ChartPackage package)
    {
        if (package == null)
        {
            return;
        }
        OpenPackageSourceInExplorerCore(package);
    }

    private void OpenPackageSourceInExplorerCore(ChartPackage package)
    {
        string packagePath = package.path;
        if (LongPathFileSystem.DirectoryExists(packagePath))
        {
            _ = externalShellGateway.OpenDirectory(packagePath);
            return;
        }
        if (!LongPathFileSystem.FileExists(packagePath))
        {
            return;
        }
        _ = externalShellGateway.OpenFileAndSelect(packagePath);
    }

    /// <summary>一操作の候補方針で保留パッケージを推定し、受付解放後に一覧への影響をまとめて通知します。</summary>
    internal Task SearchPackagesAsync(
        IEnumerable<ChartPackage> packages,
        InstallEstimationCandidatePolicy candidatePolicy = InstallEstimationCandidatePolicy.RelatedOnly)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        IReadOnlyList<ChartPackage> packageSnapshot = [.. packages.Where(package => package != null)];
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            return ShowPendingOperationAdmissionBusyAsync("Pending package destination search");
        }
        return RunSearchAsync(async () =>
        {
            await ExecuteInstallDestinationMutation((library, operationStore, _) =>
            {
                operationStore.SearchPackages(library, packageSnapshot, candidatePolicy);
                return [];
            }, operationGate, identitySortKeyChanged: true);
        }, operationGate);
    }

    /// <summary>保留の選択対象を推定し、単独譜面の変更状態と一覧への影響をまとめて通知します。</summary>
    internal Task SearchPendingAsync(PendingInstallDestinationSearchRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            return ShowPendingOperationAdmissionBusyAsync("Pending destination search");
        }
        return RunSearchAsync(async () =>
        {
            await ExecuteInstallDestinationMutation(
                (library, operationStore, _) => operationStore.SearchPending(library, request),
                operationGate,
                identitySortKeyChanged: true);
        }, operationGate);
    }

    /// <summary>パッケージ項目を正本として導入先を解除し、受付解放後に一覧の更新を通知します。</summary>
    internal Task ClearPackagesAsync(IEnumerable<ChartPackage> packages)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        IReadOnlyList<ChartPackage> packageSnapshot = [.. packages.Where(package => package != null)];
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            return ShowPendingOperationAdmissionBusyAsync("Pending package clear");
        }
        return Task.Run(async () =>
        {
            await ExecuteInstallDestinationMutation((_, operationStore, _) =>
            {
                operationStore.ClearPackages(packageSnapshot);
                return [];
            }, operationGate, requiresLibrary: false);
        });
    }

    /// <summary>保留の選択対象の導入先を解除し、明示的な空値を含む結果を一覧へ通知します。</summary>
    internal Task ClearPendingAsync(PendingInstallDestinationClearRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        request.MaterializeLooseEntries();
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            return ShowPendingOperationAdmissionBusyAsync("Pending destination clear");
        }
        return Task.Run(async () =>
        {
            await ExecuteInstallDestinationMutation(
                (library, operationStore, _) => operationStore.ClearPending(library, request),
                operationGate);
        });
    }

    /// <summary>選択した導入済み譜面の再導入先を推定し、共通の導入先変更結果として通知します。</summary>
    internal Task SearchCorrectAsync(RepairInstalledLocationRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        request.MaterializeRepairEntries();
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            return ShowPendingOperationAdmissionBusyAsync("Installed-location search");
        }
        return Task.Run(async () =>
        {
            await ExecuteInstallDestinationMutation(
                (library, operationStore, _) => SelectChangedChartsForTransientProjection(operationStore.SearchCorrect(library, request), request.Targets),
                operationGate);
        });
    }

    /// <summary>選択した譜面の再導入先を解除し、共通の導入先変更結果として通知します。</summary>
    internal Task ClearCorrectAsync(RepairInstalledLocationRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        request.MaterializeRepairEntries();
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            return ShowPendingOperationAdmissionBusyAsync("Installed-location clear");
        }
        return Task.Run(async () =>
        {
            await ExecuteInstallDestinationMutation(
                (library, operationStore, _) => SelectChangedChartsForTransientProjection(operationStore.ClearCorrect(library, request), request.Targets),
                operationGate);
        });
    }

    /// <summary>導入先セル編集を必要表示の実Taskまで同じLで保持し、短い抑制/activityの解除後も受付を先に解放しません。拒否時も確定済み表示へ戻します。</summary>
    internal Task SetPendingAsync(
        PendingInstallDestinationEditRequest request,
        string destinationDirectory)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            return ShowPendingOperationAdmissionBusyAsync("Pending destination edit");
        }
        return Task.Run(async () =>
        {
            IReadOnlyList<ChartFile> projection = null;
            await ExecuteInstallDestinationMutation((library, operationStore, notices) =>
            {
                projection = operationStore.SetPending(library, request, destinationDirectory, notices);
                return projection == null ? null : request.PackageEntry == null ? projection : [];
            }, operationGate, refreshRejectedEdit: true,
                projectionCharts: () => projection ?? [request.PackageEntry?.Chart ?? request.GetOrCreateChartEntry()?.Chart]);
        });
    }

    /// <summary>選択対象の先頭候補を一回の受付で導入先へ設定し、必要表示を一回反映するまで同じLを保持します。競合時は案内だけを行い、予約しません。</summary>
    internal Task SetFirstCandidatesAsync(FirstInstallCandidateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            return ShowPendingOperationAdmissionBusyAsync("Pending first destination candidate");
        }
        return Task.Run(async () =>
        {
            IReadOnlyList<ChartFile> projection = [];
            await ExecuteInstallDestinationMutation((library, operationStore, notices) =>
            {
                projection = operationStore.SetFirstCandidates(library, request, notices);
                return projection.Count == 0 ? null : request.IsOwnedChartEdit ? projection : [];
            }, operationGate, refreshRejectedEdit: true, projectionCharts: () => projection);
        });
    }

    internal Task<PendingPackageMutationResult> ForceInstallPackagesAsync(
        IEnumerable<ChartPackage> packages)
    {
        return InstallPackagesAsync(
            PendingInstallPackageOperationKind.ForceInstall,
            MaterializePackages(packages));
    }

    internal Task<PendingPackageMutationResult> ManualInstallPackagesAsync(
        IEnumerable<ChartPackage> packages)
    {
        return InstallPackagesAsync(
            PendingInstallPackageOperationKind.ManualInstall,
            MaterializePackages(packages));
    }

    internal async Task<PendingPackageMutationResult> InstallPendingAsync(
        PendingInstallPackageOperationRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            await ShowPendingOperationAdmissionBusyAsync("Pending package installation");
            return PendingPackageMutationResult.Rejected;
        }
        PendingPackageMutationResult result = null;
        var noticeContext = new NoticeContext();
        LibraryOperationNotices notices = noticeContext.Notices;
        try
        {
            if (request.IsManualInstall && !await ConfirmManualInstallAsync())
            {
                return PendingPackageMutationResult.Rejected;
            }
            IReadOnlyList<ChartPackage> packages = await Task.Run(() =>
                Read(
                    (library, operationStore) => operationStore.ResolvePendingPackages(library, request.Targets),
                    operationGate,
                    releaseAcquiredOperationGate: false)) ?? [];
            return result = await InstallResolvedPackagesAsync(request.Kind, packages, operationGate, noticeContext);
        }
        catch (Exception exception)
        {
            return PendingPackageMutationResult.FailedBeforeMutation(exception);
        }
        finally
        {
            operationGate.Dispose();
            await BeginShowOperationNotices(noticeContext);
            if (result?.SessionReceipt?.HasUnrestoredExistingDestination == true)
            {
                await exitForUnrestoredDestination(result.SessionReceipt.PrimaryFailure);
            }
            await PublishInstallRefusalAsync(result);
        }
    }

    internal async Task FixInstalledLocationsAsync(RepairInstalledLocationRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        if (!request.HasTargets)
        {
            return;
        }
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            await ShowPendingOperationAdmissionBusyAsync("Installed-location repair");
            return;
        }
        LibraryFixInstallationResult repairResult = null;
        var noticeContext = new NoticeContext();
        LibraryOperationNotices notices = noticeContext.Notices;
        try
        {
            if (!request.HasInstallDestination)
            {
                UiDialogResult warningResult = await dialogs.ShowMessageAsync(new UiMessageRequest(
                    BeMusicSeeker.Properties.Resources.Msg_fix_installation_warning,
                    BeMusicSeeker.Properties.Resources.Warning,
                    MessageBoxButton.OK,
                    MessageBoxImage.Exclamation,
                    MessageBoxResult.OK));
                EnsureMessageWasShown(warningResult, "Installed-location repair warning");
                return;
            }
            UiDialogResult repairConfirmation = await dialogs.ConfirmAsync(new UiConfirmationRequest(
                BeMusicSeeker.Properties.Resources.Msg_fix_installation,
                BeMusicSeeker.Properties.Resources.Confirm,
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question,
                MessageBoxResult.Cancel));
            if (!ToConfirmationDecision(repairConfirmation, "Installed-location repair confirmation"))
            {
                return;
            }

            request.MaterializeRepairEntries();
            IReadOnlyList<ChartFile> repairCharts = request.RepairCharts;
            IReadOnlyList<BMSLibrary.DuplicateInstallRepairConfirmation> duplicateConfirmations =
                await Task.Run(() => Read(
                    (library, operationStore) => operationStore.GetDuplicateInstallRepairConfirmations(library, repairCharts),
                    operationGate,
                    releaseAcquiredOperationGate: false)) ?? [];
            var approvedDuplicateRemovalChartPaths = new List<string>();
            foreach (BMSLibrary.DuplicateInstallRepairConfirmation duplicateConfirmation in duplicateConfirmations)
            {
                ChartFile chart = duplicateConfirmation.Chart;
                if (chart == null || string.IsNullOrWhiteSpace(chart.Path))
                {
                    continue;
                }
                UiDialogResult duplicateConfirmationResult = await dialogs.ConfirmAsync(new UiConfirmationRequest(
                    string.Format(
                        BeMusicSeeker.Properties.Resources.Confirm_DuplicateReinstallSkipped,
                        chart.Path,
                        string.Join(Environment.NewLine, duplicateConfirmation.DuplicatePaths)),
                    BeMusicSeeker.Properties.Resources.MessageBoxTitle_Confirm,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.Yes));
                if (ToConfirmationDecision(
                    duplicateConfirmationResult,
                    "Duplicate reinstall repair confirmation"))
                {
                    approvedDuplicateRemovalChartPaths.Add(chart.Path);
                }
            }

            await Task.Run(() => Execute(
                (library, operationStore) => repairResult = operationStore.FixInstalledLocations(
                    library,
                    repairCharts,
                    approvedDuplicateRemovalChartPaths,
                    noticeContext.Notices),
                noticeContext,
                PendingPackageRefreshScope.PackageMutation,
                changesFiles: true, physicalPaths: repairCharts.SelectMany(chart => new[] { chart.Path, chart.InstallDestination }).Concat(approvedDuplicateRemovalChartPaths),
                acquiredOperationGate: operationGate,
                releaseAcquiredOperationGate: false));
        }
        finally
        {
            operationGate.Dispose();
            await BeginShowOperationNotices(noticeContext);
        }
        await FileDbMutationReport.ShowAsync(
            dialogs,
            BeMusicSeeker.Properties.Resources.FileDbMutationReport_Move,
            repairResult?.SessionReceipt,
            repairResult?.Failure);
    }

    internal async Task DeleteInstalledOnlyPendingPackageSourcesAsync()
    {
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            await ShowPendingOperationAdmissionBusyAsync("Pending package source cleanup");
            return;
        }
        var noticeContext = new NoticeContext();
        LibraryOperationNotices notices = noticeContext.Notices;
        try
        {
            IReadOnlyList<ChartPackage> packages = await Task.Run(() => Read(
                (library, operationStore) => operationStore.GetInstalledOnlyPendingPackages(library),
                operationGate,
                releaseAcquiredOperationGate: false)) ?? [];
            if (packages.Count == 0)
            {
                await ShowMessageAsync(
                    BeMusicSeeker.Properties.Resources.Warn_no_pending_installed_only_packages,
                    BeMusicSeeker.Properties.Resources.Warning,
                    MessageBoxImage.Exclamation,
                    "Installed-only pending-package source warning");
                return;
            }
            UiDialogResult confirmation = await dialogs.ConfirmAsync(new UiConfirmationRequest(
                string.Format(
                    BeMusicSeeker.Properties.Resources.Msg_delete_pending_installed_only_packages_permanently,
                    packages.Count),
                BeMusicSeeker.Properties.Resources.Confirm,
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel));
            if (!ToConfirmationDecision(
                confirmation,
                "Installed-only pending-package source deletion confirmation"))
            {
                return;
            }

            await RunBulkOperationAsync(
                packages,
                BeMusicSeeker.Properties.Resources.Remove,
                package => package.path,
                (cancellationToken, onEachProcessed) => Execute(
                    (library, operationStore) => operationStore.DeletePendingPackageSources(
                        library,
                        packages,
                        notices,
                        cancellationToken,
                        onEachProcessed),
                    noticeContext,
                    changesFiles: true, physicalPaths: packages.SelectMany(package => package.delete_parent ? new[] { package.path, System.IO.Path.GetDirectoryName(package.path) } : new[] { package.path }),
                    acquiredOperationGate: operationGate,
                    releaseAcquiredOperationGate: false));
        }
        finally
        {
            operationGate.Dispose();
            await BeginShowOperationNotices(noticeContext);
        }
    }

    internal async Task RenamePendingZeroNoteChartsAsync()
    {
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            await ShowPendingOperationAdmissionBusyAsync("Pending zero-note chart rename");
            return;
        }
        var noticeContext = new NoticeContext();
        LibraryOperationNotices notices = noticeContext.Notices;
        try
        {
            IReadOnlyList<ChartFile> charts = await Task.Run(() => Read(
                (library, operationStore) => operationStore.GetPendingBmsFormatCharts(library),
                operationGate,
                releaseAcquiredOperationGate: false)) ?? [];
            if (charts.Count == 0)
            {
                await ShowMessageAsync(
                    BeMusicSeeker.Properties.Resources.Warn_no_pending_charts,
                    BeMusicSeeker.Properties.Resources.Warning,
                    MessageBoxImage.Exclamation,
                    "Pending chart rename warning");
                return;
            }
            UiDialogResult confirmation = await dialogs.ConfirmAsync(new UiConfirmationRequest(
                string.Format(
                    BeMusicSeeker.Properties.Resources.Msg_rename_pending_zero_note_to_invalid_ext,
                    charts.Count),
                BeMusicSeeker.Properties.Resources.Confirm,
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel));
            if (!ToConfirmationDecision(confirmation, "Pending zero-note chart rename confirmation"))
            {
                return;
            }

            await RunBulkOperationAsync(
                charts,
                BeMusicSeeker.Properties.Resources.Rename_invalid_ext,
                chart => chart.Path,
                (cancellationToken, onEachProcessed) => Execute(
                    (library, operationStore) => operationStore.RenamePendingZeroNoteCharts(
                        library,
                        charts,
                        notices,
                        cancellationToken,
                        onEachProcessed),
                    noticeContext,
                    changesFiles: true, physicalPaths: charts.SelectMany(chart => new[] { chart.Path, System.IO.Path.ChangeExtension(chart.Path, System.IO.Path.GetExtension(chart.Path).StartsWith(".p", StringComparison.OrdinalIgnoreCase) ? ".pmx" : ".bmx") }),
                    acquiredOperationGate: operationGate,
                    releaseAcquiredOperationGate: false));
        }
        finally
        {
            operationGate.Dispose();
            await BeginShowOperationNotices(noticeContext);
        }
    }

    /// <summary>
    /// installed-only resource overwrite を実行し、受付解放後に session の異常終端または通常集計を一度だけ通知します。
    /// </summary>
    internal async Task OverwriteInstalledOnlyPendingPackageResourcesAsync()
    {
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            await ShowPendingOperationAdmissionBusyAsync("Pending package resource overwrite");
            return;
        }
        PendingInstalledOnlyResourceOverwriteResult overwriteResult = null;
        var noticeContext = new NoticeContext();
        LibraryOperationNotices notices = noticeContext.Notices;
        try
        {
            IReadOnlyList<ChartPackage> packages = await Task.Run(() => Read(
                (library, operationStore) => operationStore.GetInstalledOnlyPendingPackages(library, forResourceOverwrite: true),
                operationGate,
                releaseAcquiredOperationGate: false)) ?? [];
            if (packages.Count == 0)
            {
                await ShowMessageAsync(
                    BeMusicSeeker.Properties.Resources.Warn_no_pending_installed_only_packages,
                    BeMusicSeeker.Properties.Resources.Warning,
                    MessageBoxImage.Exclamation,
                    "Installed-only pending-package overwrite warning");
                return;
            }
            UiDialogResult confirmation = await dialogs.ConfirmAsync(new UiConfirmationRequest(
                string.Format(
                    BeMusicSeeker.Properties.Resources.Msg_overwrite_pending_installed_only_packages_resources,
                    packages.Count),
                BeMusicSeeker.Properties.Resources.Confirm,
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel));
            if (!ToConfirmationDecision(
                confirmation,
                "Installed-only pending-package resource overwrite confirmation"))
            {
                return;
            }

            await RunBulkOperationAsync(
                packages,
                BeMusicSeeker.Properties.Resources.Install_to_estimation,
                package => package.path,
                (cancellationToken, onEachProcessed) => Execute(
                    (library, operationStore) => overwriteResult = operationStore.OverwriteInstalledOnlyPendingPackageResources(
                        library,
                        packages,
                        notices,
                        cancellationToken,
                        onEachProcessed),
                    noticeContext,
                    changesFiles: true, physicalPackages: packages, overwriteResources: true,
                    acquiredOperationGate: operationGate,
                    releaseAcquiredOperationGate: false));
        }
        finally
        {
            operationGate.Dispose();
            await BeginShowOperationNotices(noticeContext);
            if (overwriteResult?.SessionReceipt?.HasUnrestoredExistingDestination == true)
            {
                await exitForUnrestoredDestination(overwriteResult.SessionReceipt.PrimaryFailure);
            }
        }
        if (overwriteResult == null || overwriteResult.SessionReceipt?.HasUnrestoredExistingDestination == true)
        {
            return;
        }
        LibraryMutationSessionReceipt sessionReceipt = overwriteResult.SessionReceipt;
        if (sessionReceipt != null
            && (sessionReceipt.HasRequiredFailure
                || sessionReceipt.CleanupFailure != null
                || sessionReceipt.DestinationTypeConflicts.Count > 0))
        {
            // 異常終端は集計ダイアログへ丸めず、原因と確認候補を一度だけ通知する。
            await FileDbMutationReport.ShowAsync(
                dialogs,
                BeMusicSeeker.Properties.Resources.Install,
                sessionReceipt);
            return;
        }
        await ShowMessageAsync(
            string.Format(
                BeMusicSeeker.Properties.Resources.Warn_overwrite_pending_installed_only_packages_summary,
                overwriteResult.Requested,
                overwriteResult.Processed,
                overwriteResult.SucceededInstall,
                overwriteResult.SucceededCleanupOnly,
                overwriteResult.SkippedNotPending,
                overwriteResult.SkippedMissingInstlDst,
                overwriteResult.SkippedMultiDestination,
                overwriteResult.SkippedNoComponentTarget,
                overwriteResult.Failed,
                overwriteResult.Canceled),
            BeMusicSeeker.Properties.Resources.Warning,
            MessageBoxImage.Exclamation,
            "Installed-only pending-package resource overwrite summary");
    }

    private async Task<PendingPackageMutationResult> InstallPackagesAsync(
        PendingInstallPackageOperationKind kind,
        IReadOnlyList<ChartPackage> packages)
    {
        if (!TryEnterPendingOperation(out IDisposable operationGate))
        {
            await ShowPendingOperationAdmissionBusyAsync("Pending package installation");
            return PendingPackageMutationResult.Rejected;
        }
        PendingPackageMutationResult result = null;
        var noticeContext = new NoticeContext();
        LibraryOperationNotices notices = noticeContext.Notices;
        try
        {
            if (kind == PendingInstallPackageOperationKind.ManualInstall
                && !await ConfirmManualInstallAsync())
            {
                return PendingPackageMutationResult.Rejected;
            }
            return result = await InstallResolvedPackagesAsync(kind, packages, operationGate, noticeContext);
        }
        catch (Exception exception)
        {
            return PendingPackageMutationResult.FailedBeforeMutation(exception);
        }
        finally
        {
            operationGate.Dispose();
            await BeginShowOperationNotices(noticeContext);
            if (result?.SessionReceipt?.HasUnrestoredExistingDestination == true)
            {
                await exitForUnrestoredDestination(result.SessionReceipt.PrimaryFailure);
            }
            await PublishInstallRefusalAsync(result);
        }
    }

    private async Task<PendingPackageMutationResult> InstallResolvedPackagesAsync(
        PendingInstallPackageOperationKind kind,
        IReadOnlyList<ChartPackage> packages,
        IDisposable acquiredOperationGate,
        NoticeContext noticeContext)
    {
        LibraryOperationNotices notices = noticeContext.Notices;
        try
        {
            bool hasInstallRefusal = packages.Any(package => package.HasResourceBearingNestedCharts);
            switch (kind)
            {
                case PendingInstallPackageOperationKind.ForceInstall:
                    ISet<ChartPackage> approvedPackages = await ConfirmNormalInstallOverridesAsync(packages);
                    return await ExecuteInstallAsync(
                        (library, operationStore, _) => operationStore.ForceInstallPackagesWithReceipt(library, packages, approvedPackages, notices),
                        acquiredOperationGate, noticeContext, packages.Where(approvedPackages.Contains).ToArray(), forceInstall: true, hasInstallRefusal: hasInstallRefusal);
                case PendingInstallPackageOperationKind.ManualInstall:
                    return await ExecuteInstallAsync(
                        (library, operationStore, progress) => (operationStore.ManualInstallPackagesWithReceipt(library, packages, notices, progress)
                            ?? throw new InvalidOperationException("Pending manual install returned no batch result."))
                            .SessionReceipt ?? throw new InvalidOperationException("Pending manual install returned no session receipt."),
                        acquiredOperationGate, noticeContext, packages, forceInstall: false, hasInstallRefusal: hasInstallRefusal);
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported pending install package operation.");
            }
        }
        catch (Exception exception)
        {
            return PendingPackageMutationResult.FailedBeforeMutation(exception);
        }
    }

    private async Task<PendingPackageMutationResult> ExecuteInstallAsync(
        Func<BMSLibrary, IPendingPackageStore, IPackageInstallProgressWriter, LibraryMutationSessionReceipt> mutationWithReceipt,
        IDisposable acquiredOperationGate, NoticeContext noticeContext, IReadOnlyList<ChartPackage> packages, bool forceInstall, bool hasInstallRefusal)
    {
        bool pendingSectionEmpty = false;
        LibraryMutationSessionReceipt sessionReceipt = null;
        bool viewApplyRequired = false;
        IPackageInstallProgressWriter progressWriter = null;
        try
        {
            bool executed = await Task.Run(() => Execute(
                (library, operationStore) =>
                {
                    viewApplyRequired = true;
                    sessionReceipt = mutationWithReceipt(library, operationStore, progressWriter)
                        ?? throw new InvalidOperationException("Pending install returned no session receipt.");
                },
                noticeContext,
                PendingPackageRefreshScope.PackageMutation,
                changesFiles: true, physicalPackages: packages, forceInstall: forceInstall,
                captureMutationFacts: (library, operationStore) => pendingSectionEmpty = operationStore.IsPendingSectionEmpty(library),
                onRefreshSuppressionStarted: () => viewApplyRequired = true,
                acquiredOperationGate: acquiredOperationGate,
                releaseAcquiredOperationGate: false,
                captureManualInstallProgress: forceInstall || packages.Count == 0 ? null : progress => progressWriter = progress));
            if (!executed)
            {
                return PendingPackageMutationResult.Rejected;
            }
            var terminal = PendingPackageMutationResult.FromTerminal(
                sessionReceipt,
                pendingSectionEmpty ? PackageCatalogSection.Pending : null);
            return hasInstallRefusal ? terminal.WithInstallRefusal() : terminal;
        }
        catch (Exception exception)
        {
            PendingPackageMutationResult terminal = viewApplyRequired
                ? PendingPackageMutationResult.FailedAfterMutation(exception,
                    pendingSectionEmpty ? PackageCatalogSection.Pending : null, sessionReceipt)
                : PendingPackageMutationResult.FailedBeforeMutation(exception);
            return hasInstallRefusal && viewApplyRequired ? terminal.WithInstallRefusal() : terminal;
        }
    }

    /// <summary>受付と物理排他の終端後に導入拒否を一度案内します。表示の失敗で既存の操作結果・原因を置き換えません。</summary>
    private async Task PublishInstallRefusalAsync(PendingPackageMutationResult result)
    {
        if (result?.HasInstallRefusal != true) { return; }
        try
        {
            await ShowMessageAsync(BeMusicSeeker.Properties.Resources.Warning_ResourceBearingNestedCharts,
                BeMusicSeeker.Properties.Resources.Warning, MessageBoxImage.Exclamation, "Resource-bearing nested package installation refusal");
        }
        catch (Exception exception) { LogPendingPresentationFailure(exception); }
    }

    private async Task<ISet<ChartPackage>> ConfirmNormalInstallOverridesAsync(
        IReadOnlyList<ChartPackage> packages)
    {
        InstallDestinationWorkflowSettingsSnapshot settings = settingsProvider()
            ?? throw new InvalidOperationException("Install-destination workflow settings provider returned null.");
        var approvedPackages = new HashSet<ChartPackage>();
        foreach (ChartPackage package in packages)
        {
            if (package.HasResourceBearingNestedCharts) { continue; }
            bool hasInstallDestination = (package.ChartEntries ?? []).Any(entry =>
                !string.IsNullOrWhiteSpace(entry?.Chart?.InstallDestination));
            if (!hasInstallDestination && !settings.ShowNewPackageInstallConfirmation)
            {
                approvedPackages.Add(package);
                continue;
            }
            // 閉鎖結果も既定値を保持する共通ダイアログなので、新規導入の既定は拒否にします。
            UiDialogResult result = await dialogs.ConfirmAsync(new UiConfirmationRequest(
                hasInstallDestination
                    ? BeMusicSeeker.Properties.Resources.Confirm_NormalInstallOverride
                    : BeMusicSeeker.Properties.Resources.Confirm_NewPackageInstall,
                BeMusicSeeker.Properties.Resources.Confirm_NormalInstallTitle,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No));
            if (ToConfirmationDecision(result, "Pending package normal install override confirmation"))
            {
                approvedPackages.Add(package);
            }
        }
        return approvedPackages;
    }

    private async Task<bool> ConfirmManualInstallAsync()
    {
        InstallDestinationWorkflowSettingsSnapshot settings = settingsProvider()
            ?? throw new InvalidOperationException("Install-destination workflow settings provider returned null.");
        if (!settings.ShowManualInstallConfirmation)
        {
            return true;
        }
        string message = settings.DeletePendingPackageSourceAfterInstall
            ? BeMusicSeeker.Properties.Resources.Msg_manual_installation_delete_source
            : BeMusicSeeker.Properties.Resources.Msg_manual_installation;
        UiDialogResult result = await dialogs.ConfirmAsync(new UiConfirmationRequest(
            message,
            BeMusicSeeker.Properties.Resources.Confirm,
            MessageBoxButton.OKCancel,
            MessageBoxImage.Asterisk));
        return ToConfirmationDecision(result, "Manual pending-package installation confirmation");
    }

    private async Task RunBulkOperationAsync<T>(
        IReadOnlyList<T> items,
        string title,
        Func<T, string> itemLabel,
        Func<CancellationToken, Action, Task> operation)
    {
        if (items.Count == 1)
        {
            await Task.Run(() => operation(CancellationToken.None, null));
            return;
        }

        using var cancellationTokenSource = new CancellationTokenSource();
        int processedCount = 0;
        var operationTask = Task.Run(() =>
            operation(
                cancellationTokenSource.Token,
                () => Interlocked.Increment(ref processedCount)));
        UiProgressResult progressResult;
        try
        {
            progressResult = await dialogs.RunWithProgressAsync(
                new UiProgressRequest(
                    title,
                    string.Empty,
                    new Parago.Windows.ProgressDialogSettings(
                        showSubLabel: true,
                        showCancelButton: true,
                        showProgressBarIndeterminate: false)),
                async context =>
                {
                    while (!operationTask.IsCompleted)
                    {
                        int currentProcessedCount = Volatile.Read(ref processedCount);
                        try
                        {
                            int currentIndex = Math.Min(currentProcessedCount, items.Count - 1);
                            context.ReportWithCancellationCheck(
                                100 * currentProcessedCount / items.Count,
                                "[{0}/{1}] {2}",
                                Math.Min(currentProcessedCount + 1, items.Count),
                                items.Count,
                                itemLabel(items[currentIndex]) ?? "(null)");
                        }
                        catch (OperationCanceledException)
                        {
                            cancellationTokenSource.Cancel();
                            ExceptionDispatchInfo operationFailure = await CaptureOperationFailureAsync(
                                operationTask,
                                cancellationTokenSource.Token);
                            operationFailure?.Throw();
                            break;
                        }
                        catch
                        {
                            cancellationTokenSource.Cancel();
                            throw;
                        }
                        await Task.Delay(100);
                    }
                });
        }
        catch (Exception ex)
        {
            cancellationTokenSource.Cancel();
            ExceptionDispatchInfo operationFailure = await CaptureOperationFailureAsync(
                operationTask,
                cancellationTokenSource.Token);
            ThrowProgressFailures(ExceptionDispatchInfo.Capture(ex), operationFailure);
            return;
        }
        if (progressResult == null)
        {
            cancellationTokenSource.Cancel();
            ExceptionDispatchInfo operationFailure = await CaptureOperationFailureAsync(
                operationTask,
                cancellationTokenSource.Token);
            ThrowProgressFailures(
                ExceptionDispatchInfo.Capture(new InvalidOperationException(
                    "Pending-package progress dialog route returned no result.")),
                operationFailure);
            return;
        }
        if (progressResult.Status == UiDialogStatus.Accepted)
        {
            ExceptionDispatchInfo operationFailure = await CaptureOperationFailureAsync(
                operationTask,
                cancellationTokenSource.Token);
            operationFailure?.Throw();
            return;
        }
        cancellationTokenSource.Cancel();
        ExceptionDispatchInfo terminalOperationFailure = await CaptureOperationFailureAsync(
            operationTask,
            cancellationTokenSource.Token);
        if (progressResult.Status == UiDialogStatus.CancelledByUser)
        {
            terminalOperationFailure?.Throw();
            return;
        }
        ThrowProgressFailures(
            ExceptionDispatchInfo.Capture(new InvalidOperationException(
                "Pending-package progress dialog route failed: " + progressResult.Status,
                progressResult.Error)),
            terminalOperationFailure);
    }

    private async Task ShowMessageAsync(
        string message,
        string title,
        MessageBoxImage image,
        string routeName)
    {
        UiDialogResult result = await dialogs.ShowMessageAsync(new UiMessageRequest(
            message,
            title,
            MessageBoxButton.OK,
            image,
            MessageBoxResult.OK));
        EnsureMessageWasShown(result, routeName);
    }

    private Task ShowPendingOperationAdmissionBusyAsync(string routeName)
    {
        return ShowMessageAsync(
            BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy,
            BeMusicSeeker.Properties.Resources.Warning,
            MessageBoxImage.Exclamation,
            routeName + " admission warning");
    }

    private bool TryResolveInstallDestination(
        ChartFile chart,
        out string installDirectory,
        out string reason)
    {
        installDirectory = null;
        reason = null;
        if (chart == null)
        {
            reason = BeMusicSeeker.Properties.Resources.Msg_open_install_destination_missing;
            return false;
        }
        if (!string.IsNullOrWhiteSpace(chart.InstallDestination))
        {
            if (LongPathFileSystem.DirectoryExists(chart.InstallDestination))
            {
                installDirectory = chart.InstallDestination;
                return true;
            }
            reason = string.Format(
                BeMusicSeeker.Properties.Resources.Msg_open_install_destination_not_found,
                chart.InstallDestination);
            return false;
        }
        string lookupHash = ChartLookupKey.GetPrimaryHash(chart);
        if (!string.IsNullOrWhiteSpace(lookupHash)
            && TryGetInstalledDirectoryByHash(lookupHash, out string resolvedDirectory))
        {
            installDirectory = resolvedDirectory;
            return true;
        }
        reason = BeMusicSeeker.Properties.Resources.Msg_open_install_destination_missing;
        return false;
    }

    private bool TryEnterPendingOperation(out IDisposable operationGate) =>
        chartFileOperations.TryEnter(out operationGate);

    private bool TryGetInstalledDirectoryByHash(
        string hash,
        out string installDirectory)
    {
        installDirectory = null;
        BMSLibrary library = libraryProvider();
        if (library == null)
        {
            return false;
        }
        return library.TryGetInstalledDirectoryByHash(hash, out installDirectory);
    }

    private void OpenInstallDestination(string installDirectory)
    {
        if (string.IsNullOrWhiteSpace(installDirectory))
        {
            return;
        }
        _ = externalShellGateway.OpenDirectory(installDirectory);
    }

    private static async Task<ExceptionDispatchInfo> CaptureOperationFailureAsync(
        Task task,
        CancellationToken expectedCancellationToken)
    {
        try
        {
            await task;
            return null;
        }
        catch (OperationCanceledException) when (expectedCancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            return ExceptionDispatchInfo.Capture(ex);
        }
    }

    private static void ThrowProgressFailures(
        ExceptionDispatchInfo primaryFailure,
        ExceptionDispatchInfo operationFailure)
    {
        if (operationFailure == null)
        {
            primaryFailure.Throw();
        }
        throw new AggregateException(
            "Pending-package progress dialog and mutation both failed.",
            primaryFailure.SourceException,
            operationFailure.SourceException);
    }

    private static IReadOnlyList<ChartPackage> MaterializePackages(IEnumerable<ChartPackage> packages)
    {
        if (packages == null)
        {
            throw new ArgumentNullException(nameof(packages));
        }
        return [.. packages.Where(package => package != null)];
    }

    private Task RunSearchAsync(
        Func<Task> operation,
        IDisposable acquiredOperationGate = null)
    {
        try
        {
            return Task.Run(operation);
        }
        catch
        {
            acquiredOperationGate?.Dispose();
            throw;
        }
    }

    private static bool ToConfirmationDecision(UiDialogResult result, string routeName)
    {
        if (result == null)
        {
            throw new InvalidOperationException(routeName + " returned no result.");
        }
        return result.Status switch
        {
            UiDialogStatus.Accepted => true,
            UiDialogStatus.Rejected or UiDialogStatus.CancelledByUser => false,
            UiDialogStatus.ClosedByUser => result.IsPositive,
            _ => throw new InvalidOperationException(
                routeName + " could not be displayed (" + result.Status + ").",
                result.Exception),
        };
    }

    private static void EnsureMessageWasShown(UiDialogResult result, string routeName)
    {
        if (result == null)
        {
            throw new InvalidOperationException(routeName + " returned no result.");
        }
        if (result.Status is UiDialogStatus.Accepted
            or UiDialogStatus.CancelledByUser
            or UiDialogStatus.ClosedByUser)
        {
            return;
        }
        throw new InvalidOperationException(
            routeName + " could not be displayed (" + result.Status + ").",
            result.Exception);
    }

    /// <summary>
    /// 受付の下で変更を実行します。案内は <paramref name="noticeContext"/> の収集先へ集めるだけで、この中では表示しません。
    /// 呼出元の操作が、自分の受付（借用した外側の受付を含む）を解放した後に <see cref="FileDbMutationReport.RequestOperationNotices"/> で一度だけまとめて依頼します。
    /// </summary>
    /// <param name="noticeContext">この操作の案内の収集先と、操作が使ったライブラリの記録。</param>
    /// <param name="captureManualInstallProgress">手動導入の準備から必須後処理まで同じ通知先を使う場合に指定します。</param>
    private async Task<bool> Execute(
        Action<BMSLibrary, IPendingPackageStore> mutation,
        NoticeContext noticeContext,
        PendingPackageRefreshScope refreshScope = PendingPackageRefreshScope.DestinationState,
        bool changesFiles = false,
        bool requiresLibrary = true,
        Action<BMSLibrary, IPendingPackageStore> captureMutationFacts = null,
        IDisposable acquiredOperationGate = null,
        bool releaseAcquiredOperationGate = true, IEnumerable<string> physicalPaths = null,
        IReadOnlyList<ChartPackage> physicalPackages = null, bool forceInstall = false, bool overwriteResources = false,
        Action onRefreshSuppressionStarted = null,
        Action<IPackageInstallProgressWriter> captureManualInstallProgress = null)
    {
        IDisposable operationGate = acquiredOperationGate;
        if (operationGate == null
            && !TryEnterPendingOperation(out operationGate))
        {
            return false;
        }
        BMSLibrary library;
        try
        {
            library = libraryProvider();
        }
        catch
        {
            if (acquiredOperationGate == null || releaseAcquiredOperationGate)
            {
                operationGate.Dispose();
            }
            throw;
        }
        noticeContext.Library = library;
        if (requiresLibrary && library == null)
        {
            if (acquiredOperationGate == null || releaseAcquiredOperationGate)
            {
                operationGate.Dispose();
            }
            return false;
        }
        using LibraryFileMutationCapability capability = chartFileOperations.CreateMutationCapability(operationGate);
        IPendingPackageStore operationStore = store.ForAcceptedOperation(capability);
        using BMSLibrary.ManualEstimatedInstallProgressWriter manualProgress = captureManualInstallProgress == null
            ? null : operationStore.CreateManualInstallProgress(library);
        LibraryFileMutationLease playlistLease = null;
        LibraryFileMutationCapability playlistCapability = null;
        LibraryFileMutationCapability combinedCapability = null;
        IDisposable activityLease = null;
        bool suppressionStarted = false;
        bool mutationAttempted = false;
        bool physicalAdmissionBusy = false;
        var failures = new List<ExceptionDispatchInfo>();
        try
        {
            if (manualProgress != null)
            {
                captureManualInstallProgress(manualProgress);
                manualProgress.TryWrite(new(PackageInstallProgressKind.Prepare, string.Empty, 0, 0));
            }
            // 対象別受付Pの使用中は、活動・再生停止・変更へ進まず、受付の解放後に案内と同じ経路で一度だけ警告します。
            if (physicalPackages != null)
            {
                physicalAdmissionBusy = !operationStore.TryPreparePackagePhysicalMutation(library, physicalPackages,
                    forceInstall, overwriteResources, out IPendingPackageStore prepared, out playlistLease);
                if (!physicalAdmissionBusy) { operationStore = prepared; }
            }
            else if (physicalPaths != null)
            {
                physicalAdmissionBusy = !operationStore.TryBeginPhysicalMutation(library, physicalPaths, out playlistLease);
            }
            if (!physicalAdmissionBusy)
            {
                playlistCapability = playlistLease?.CreateMutationCapability();
                combinedCapability = capability.WithPlaylistCapability(playlistCapability);
                operationStore = operationStore.ForAcceptedOperation(combinedCapability);
                activityLease = chartMutationActivity.Enter();
                if (changesFiles) { await playback.StopPlaybackForMutationAsync().ConfigureAwait(false); }
                suppressionStarted = true;
                // 抑制の通知が失敗しても、開始済みの画面状態を復元する反映は必要です。
                // 変更核の開始とは分け、変更後の目録照会を未開始時に行いません。
                onRefreshSuppressionStarted?.Invoke();
                PublishRefreshSuppressionChanged(isSuppressed: true, refreshScope);
                mutationAttempted = true;
                mutation(library, operationStore);
            }
        }
        catch (Exception ex)
        {
            failures.Add(ExceptionDispatchInfo.Capture(ex));
        }
        finally
        {
            if (suppressionStarted)
            {
                manualProgress?.TryWrite(new(PackageInstallProgressKind.FinalizeInstall, string.Empty, 0, 0));
            }
            if (mutationAttempted && captureMutationFacts != null && library != null)
            {
                CaptureCleanupFailure(() => captureMutationFacts(library, operationStore), failures);
            }
            // 抑制解除で流れる失効ツリーの反映からの重複選択を準備へ合流させるため、解除の通知より前に登録する。
            Task acceptedPreparation = library != null
                ? library.CompleteAcceptedDuplicateDataAsync(capability)
                : Task.CompletedTask;
            if (suppressionStarted)
            {
                CaptureCleanupFailure(
                    () => PublishRefreshSuppressionChanged(isSuppressed: false, refreshScope: null),
                    failures);
            }
            if (activityLease != null)
            {
                CaptureCleanupFailure(activityLease.Dispose, failures);
            }
            try { await acceptedPreparation.ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(ExceptionDispatchInfo.Capture(failure)); }
            combinedCapability?.Dispose();
            playlistCapability?.Dispose();
            playlistLease?.Dispose();
            if (operationGate != null
                && (acquiredOperationGate == null || releaseAcquiredOperationGate))
            {
                CaptureCleanupFailure(operationGate.Dispose, failures);
            }
        }
        if (failures.Count > 1 && failures[0].SourceException is LibraryChartRemovalException removalFailure)
        {
            throw new LibraryChartRemovalException(removalFailure.Outcome,
                new AggregateException(failures.Select(failure => failure.SourceException)));
        }

        ThrowFailures(failures);
        if (physicalAdmissionBusy)
        {
            noticeContext.PhysicalAdmissionBusy = true;
            return false;
        }
        return true;
    }

    private void PublishRefreshSuppressionChanged(
        bool isSuppressed,
        PendingPackageRefreshScope? refreshScope)
    {
        WorkflowChanged?.Invoke(
            this,
            new PendingPackageRefreshSuppressionChangedEventArgs(isSuppressed, refreshScope));
    }

    /// <summary>
    /// 導入先変更の短い更新抑制を終え、必要表示の実Taskを回収するまで論理Lを保持します。
    /// null は編集拒否、空集合はパッケージ正本だけを変更した結果を表します。
    /// </summary>
    private async Task ExecuteInstallDestinationMutation(
        Func<BMSLibrary, IPendingPackageStore, LibraryOperationNotices, IReadOnlyList<ChartFile>> mutation,
        IDisposable operationGate,
        bool requiresLibrary = true,
        bool identitySortKeyChanged = false,
        bool refreshRejectedEdit = false,
        Func<IEnumerable<ChartFile>> projectionCharts = null)
    {
        IReadOnlyList<ChartFile> changedCharts = null;
        var noticeContext = new NoticeContext();
        LibraryOperationNotices notices = noticeContext.Notices;
        ExceptionDispatchInfo failure = null;
        // セル編集だけは必要表示までLを延ばします。他の推定・消去操作は既存の受付終端を維持します。
        using (refreshRejectedEdit ? operationGate : null)
        {
            bool mutationCompleted = false;
            try
            {
                await Execute((library, operationStore) =>
                {
                    changedCharts = mutation(library, operationStore, notices);
                    mutationCompleted = true;
                }, noticeContext, requiresLibrary: requiresLibrary, acquiredOperationGate: operationGate,
                    releaseAcquiredOperationGate: !refreshRejectedEdit).ConfigureAwait(false);
            }
            catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); }
            // 実行が受付を解放した場合は、一覧への反映より前に案内を依頼します。
            if (!refreshRejectedEdit) { ShowOperationNotices(noticeContext); }
            if (mutationCompleted && (failure == null || refreshRejectedEdit))
            {
                try
                {
                    await PublishMutationApplied(changedCharts,
                        installDestinationStateChanged: changedCharts != null,
                        identitySortKeyChanged: identitySortKeyChanged,
                        displayStateChanged: changedCharts == null && refreshRejectedEdit,
                        projectionCharts: projectionCharts?.Invoke()).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    if (failure == null) { failure = ExceptionDispatchInfo.Capture(exception); }
                    else { LogPendingPresentationFailure(exception); }
                }
            }
        }
        // セル編集は必要表示の後に受付を解放するので、解放後に案内を依頼します。
        if (refreshRejectedEdit) { ShowOperationNotices(noticeContext); }
        failure?.Throw();
    }

    /// <summary>一つの操作の案内の収集先と、その操作が使ったライブラリです。終了の判定を、表示の時点の現行ライブラリではなく操作が使ったライブラリで行うために保持します。</summary>
    private sealed class NoticeContext
    {
        internal LibraryOperationNotices Notices { get; } = new();

        internal BMSLibrary Library { get; set; }

        /// <summary>確認後に対象別受付Pが使用中で、変更へ進まなかったことを示します。受付の解放後に警告を一度だけ表示します。</summary>
        internal bool PhysicalAdmissionBusy { get; set; }
    }

    /// <summary>
    /// 操作の収集先の案内を、受付の解放後に UI の外から待たずに依頼します（<see cref="FileDbMutationReport.BeginRequestOperationNotices"/>）。操作が使ったライブラリが終了の要求済みなら表示せず、診断へ残します。
    /// 対象別受付Pの使用中で変更へ進まなかった場合は、その前に受付使用中の警告を一度だけ表示します。表示失敗は診断へ残し、一般の失敗へ置き換えません。
    /// </summary>
    private async Task BeginShowOperationNotices(NoticeContext noticeContext)
    {
        if (noticeContext.PhysicalAdmissionBusy && noticeContext.Library?.IsShutdownRequested != true)
        {
            try { await ShowPendingOperationAdmissionBusyAsync("Pending package physical"); }
            catch (Exception exception) { LogPendingPresentationFailure(exception); }
        }
        await FileDbMutationReport.BeginRequestOperationNotices(dialogs, noticeContext.Notices,
            () => noticeContext.Library?.IsShutdownRequested == true, "pending_package", "shutdown_requested");
    }

    /// <summary>呼出し元がすでに UI の外にいる場合に、同じ依頼を同期に行います（<see cref="FileDbMutationReport.RequestOperationNotices"/>）。</summary>
    private void ShowOperationNotices(NoticeContext noticeContext) =>
        FileDbMutationReport.RequestOperationNotices(dialogs, noticeContext.Notices,
            () => noticeContext.Library?.IsShutdownRequested == true, "pending_package", "shutdown_requested");

    private static IReadOnlyList<ChartFile> SelectChangedChartsForTransientProjection(
        IEnumerable<ChartFile> changedCharts,
        IReadOnlyList<ChartOperationTarget> targets)
    {
        var packageKeys = new HashSet<string>(targets
            .Where(target => target.PackageEntry != null)
            .Select(target => ChartFileRuntimeStateKey.Create(target.Chart)), StringComparer.Ordinal);
        return [.. (changedCharts ?? [])
            .Where(chart => chart != null
                && !packageKeys.Contains(ChartFileRuntimeStateKey.Create(chart)))];
    }

    private async Task PublishMutationApplied(
        IEnumerable<ChartFile> changedCharts = null,
        bool installDestinationStateChanged = false,
        bool identitySortKeyChanged = false,
        bool displayStateChanged = false,
        IEnumerable<ChartFile> projectionCharts = null)
    {
        var request = new PendingPackageMutationAppliedEventArgs(changedCharts,
            installDestinationStateChanged, identitySortKeyChanged, displayStateChanged, projectionCharts);
        ExceptionDispatchInfo failure = null;
        try { WorkflowChanged?.Invoke(this, request); }
        catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); }
        try { await request.Presentation.ConfigureAwait(false); }
        catch (Exception exception)
        {
            if (failure == null) { throw; }
            LogPendingPresentationFailure(exception);
        }
        failure?.Throw();
    }

    private static void LogPendingPresentationFailure(Exception exception)
    {
        try { Ribbit.Logging.NLogWrapper.FileLogger.Warn(exception, "pending_destination_projection_failed"); }
        catch { /* 診断先の故障で先行する保存・cleanupの原因を置換しません。 */ }
    }

    private T Read<T>(
        Func<BMSLibrary, IPendingPackageStore, T> operation,
        IDisposable acquiredOperationGate = null,
        bool releaseAcquiredOperationGate = true)
    {
        if (operation == null)
        {
            throw new ArgumentNullException(nameof(operation));
        }
        IDisposable operationGate = acquiredOperationGate;
        if (operationGate == null
            && !TryEnterPendingOperation(out operationGate))
        {
            return default;
        }
        BMSLibrary library;
        try
        {
            library = libraryProvider();
        }
        catch
        {
            if (acquiredOperationGate == null || releaseAcquiredOperationGate)
            {
                operationGate.Dispose();
            }
            throw;
        }
        if (library == null)
        {
            if (acquiredOperationGate == null || releaseAcquiredOperationGate)
            {
                operationGate.Dispose();
            }
            return default;
        }
        using LibraryFileMutationCapability capability = chartFileOperations.CreateMutationCapability(operationGate);
        IPendingPackageStore operationStore = store.ForAcceptedOperation(capability);
        try
        {
            return operation(library, operationStore);
        }
        finally
        {
            if (acquiredOperationGate == null || releaseAcquiredOperationGate)
            {
                operationGate.Dispose();
            }
        }
    }

    private static void CaptureCleanupFailure(Action cleanup, List<ExceptionDispatchInfo> failures)
    {
        try
        {
            cleanup();
        }
        catch (Exception ex)
        {
            failures.Add(ExceptionDispatchInfo.Capture(ex));
        }
    }

    private static void ThrowFailures(IReadOnlyList<ExceptionDispatchInfo> failures)
    {
        if (failures.Count == 1)
        {
            failures[0].Throw();
        }
        if (failures.Count > 1)
        {
            throw new AggregateException(failures.Select(failure => failure.SourceException));
        }
    }

}

internal sealed class BmsLibraryPendingPackageStore : IPendingPackageStore
{
    private readonly LibraryFileMutationCapability capability;
    private readonly IReadOnlyDictionary<ChartPackage, string> preparedDestinations;
    private readonly BmsLibraryOptionsSnapshot preparedOptions;
    private readonly PendingEstimatedInstallPreparation estimatedInstallPreparation;

    /// <summary>受理済み操作の明示権限と導入準備を物理変更へ渡す窓口を作ります。準備はこの操作内だけで共有し、元leaseの所有と実終端は呼出元が担当します。</summary>
    internal BmsLibraryPendingPackageStore(LibraryFileMutationCapability capability = null,
        IReadOnlyDictionary<ChartPackage, string> preparedDestinations = null, BmsLibraryOptionsSnapshot preparedOptions = null,
        PendingEstimatedInstallPreparation estimatedInstallPreparation = null)
    {
        this.capability = capability;
        this.preparedDestinations = preparedDestinations;
        this.preparedOptions = preparedOptions;
        this.estimatedInstallPreparation = estimatedInstallPreparation;
    }

    /// <summary>追加Pの権限へ切り替える場合も同じ導入準備を受け渡します。呼出元が実処理・後片付けまで元leaseを保持します。</summary>
    public IPendingPackageStore ForAcceptedOperation(LibraryFileMutationCapability capability)
        => new BmsLibraryPendingPackageStore(capability, preparedDestinations, preparedOptions, estimatedInstallPreparation);

    /// <summary>実ライブラリの手動導入行を、受理済みの外側操作へ貸し出します。</summary>
    public BMSLibrary.ManualEstimatedInstallProgressWriter CreateManualInstallProgress(BMSLibrary library)
        => library.CreateManualEstimatedInstallProgressWriter();

    /// <summary>固定した実scopeが管理領域と交差する場合だけPを取得し、外側へ所有を渡します。</summary>
    public bool TryBeginPhysicalMutation(BMSLibrary library, IEnumerable<string> paths, out LibraryFileMutationLease lease)
        => library.TryEnterManagedOutputMutation(paths, out lease, capability);

    /// <summary>同じLで実scope・宛先・設定を捕捉し、交差Pを停止前に取得します。Busyではfalseを返し、物理実行しません。</summary>
    public bool TryPreparePackagePhysicalMutation(BMSLibrary library, IReadOnlyList<ChartPackage> packages,
        bool forceInstall, bool overwriteResources, out IPendingPackageStore prepared, out LibraryFileMutationLease lease)
    {
        (IReadOnlyList<string> paths, IReadOnlyDictionary<ChartPackage, string> destinations, BmsLibraryOptionsSnapshot options,
            PendingEstimatedInstallPreparation preparation)
            = library.PreparePendingPackagePhysicalScope(packages, forceInstall, overwriteResources);
        if (!library.TryEnterManagedOutputMutation(paths, out lease, capability, optionsSnapshot: options))
        {
            prepared = null;
            return false;
        }
        prepared = new BmsLibraryPendingPackageStore(capability, destinations, options, preparation);
        return true;
    }

    /// <summary>パッケージ推定へ一操作の候補方針をそのまま渡します。</summary>
    public void SearchPackages(BMSLibrary library, IReadOnlyList<ChartPackage> packages, InstallEstimationCandidatePolicy candidatePolicy)
        => library.SearchEstimatedInstallationDirectory(packages, candidatePolicy);

    /// <summary>パッケージと独立譜面の選択を一回の推定入口へ渡し、一操作の設定スナップショットと候補方針を共有します。</summary>
    public IReadOnlyList<ChartFile> SearchPending(BMSLibrary library, PendingInstallDestinationSearchRequest request)
    {
        IReadOnlyList<ChartPackage> packages = ResolvePackages(library, request.PackageTargets);
        library.SearchEstimatedInstallationDirectory(packages, request.LooseEntries, request.CandidatePolicy);

        return [.. request.LooseEntries.Select(entry => entry?.Chart).Where(chart => chart != null)];
    }

    public IReadOnlyList<ChartFile> ClearPackages(IReadOnlyList<ChartPackage> packages)
    {
        IReadOnlyList<PackageChartEntry> entries = [.. packages
            .SelectMany(package => package?.ChartEntries ?? [])
            .Where(entry => entry?.Chart != null)];
        foreach (ChartPackage package in packages)
        {
            ClearPackage(package);
        }
        return [.. entries.Select(entry => entry.Chart)];
    }

    public IReadOnlyList<ChartFile> ClearPending(
        BMSLibrary library,
        PendingInstallDestinationClearRequest request)
    {
        foreach (ChartPackage package in ResolvePackages(library, request.PackageTargets))
        {
            ClearPackage(package);
        }
        library.RemoveInstallDestination(request.LooseEntries, null);
        return [.. request.LooseEntries.Select(entry => entry?.Chart).Where(chart => chart != null)];
    }

    public IReadOnlyList<ChartFile> SearchCorrect(
        BMSLibrary library,
        RepairInstalledLocationRequest request)
    {
        library.SearchCorrectInstallationDirectoryCharts(request.RepairEntries);
        return [.. request.RepairEntries.Select(entry => entry?.Chart).Where(chart => chart != null)];
    }

    public IReadOnlyList<ChartFile> ClearCorrect(
        BMSLibrary library,
        RepairInstalledLocationRequest request)
    {
        List<PackageChartEntry> remainingEntries = [.. request.RepairEntries.Where(entry => entry?.Chart != null)];
        foreach (ChartPackage package in ResolvePackages(library, ref remainingEntries))
        {
            ClearPackage(package);
        }
        library.RemoveInstallDestination(remainingEntries, null);
        return [.. remainingEntries.Select(entry => entry.Chart)];
    }

    /// <summary>要求の出自を維持してモデルへ渡し、検証・適用した全項目の現在値を表示へ返します。保留不在は拒否し、所持一譜面の要求を同pathの保留群へ広げません。</summary>
    public IReadOnlyList<ChartFile> SetPending(
        BMSLibrary library,
        PendingInstallDestinationEditRequest request,
        string destinationDirectory,
        LibraryOperationNotices notices)
    {
        PackageChartEntry entry = request.PackageEntry ?? request.GetOrCreateChartEntry();
        return entry != null && library.SetPendingInstallDestination(entry, destinationDirectory, request.PackageEntry == null, notices, out IReadOnlyList<PackageChartEntry> targets)
            ? targets.Select(target => target.Chart).ToArray()
            : null;
    }

    /// <summary>要求の出自を維持して一括設定し、設定した項目の現在値を返します。</summary>
    public IReadOnlyList<ChartFile> SetFirstCandidates(
        BMSLibrary library,
        FirstInstallCandidateRequest request,
        LibraryOperationNotices notices)
        => [.. library.SetFirstInstallCandidates(request.Entries, request.IsOwnedChartEdit, notices).Select(entry => entry.Chart)];

    public IReadOnlyList<ChartPackage> ResolvePendingPackages(
        BMSLibrary library,
        IReadOnlyList<ChartOperationTarget> targets)
    {
        return ResolvePackages(library, targets);
    }

    /// <summary>強制導入の確定結果を操作終端へ返します。</summary>
    public LibraryMutationSessionReceipt ForceInstallPackagesWithReceipt(
        BMSLibrary library,
        IReadOnlyList<ChartPackage> packages,
        ISet<ChartPackage> approvedNormalInstallOverridePackages,
        LibraryOperationNotices notices)
    {
        return library.ForceInstallPendingPackagesWithReceipt(
            packages,
            approveNormalInstallOverride: false,
            approvedNormalInstallOverridePackages: approvedNormalInstallOverridePackages,
            notices,
            reportAtTerminal: true, capability: capability, preparedDestinations: preparedDestinations, preparedOptions: preparedOptions);
    }

    /// <summary>P判定と共有した準備を再列挙せず実行し、推定導入の集約結果を操作終端へ返します。</summary>
    /// <param name="progressWriter">外側の手動導入が準備・後処理まで所有する進捗通知先です。</param>
    public PendingInstallBatchResult ManualInstallPackagesWithReceipt(
        BMSLibrary library,
        IReadOnlyList<ChartPackage> packages,
        LibraryOperationNotices notices,
        IPackageInstallProgressWriter progressWriter = null)
    {
        return library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(packages, notices, reportAtTerminal: true, capability: capability,
            preparedOptions: preparedOptions, preparation: estimatedInstallPreparation, progressWriter: progressWriter);
    }

    public bool IsPendingSectionEmpty(BMSLibrary library)
    {
        return library?.ChartPackagesPending?.Count == 0;
    }

    public IReadOnlyList<BMSLibrary.DuplicateInstallRepairConfirmation> GetDuplicateInstallRepairConfirmations(
        BMSLibrary library,
        IReadOnlyList<ChartFile> repairCharts)
    {
        return library.GetDuplicateInstallRepairConfirmations(repairCharts);
    }

    /// <summary>Preserves the model operation-scoped repair session for terminal reporting.</summary>
    public LibraryFixInstallationResult FixInstalledLocations(
        BMSLibrary library,
        IReadOnlyList<ChartFile> repairCharts,
        IReadOnlyList<string> approvedDuplicateRemovalChartPaths,
        LibraryOperationNotices notices)
    {
        return library.FixInstallationDirectoryCharts(
            repairCharts,
            approvedDuplicateRemovalChartPaths, notices, capability);
    }

    /// <summary>原本削除と資源上書きの本番の候補取得へそれぞれ接続します。</summary>
    public IReadOnlyList<ChartPackage> GetInstalledOnlyPendingPackages(BMSLibrary library, bool forResourceOverwrite = false)
    {
        return library.GetPendingPackagesContainingOnlyInstalledCharts(forResourceOverwrite);
    }

    public IReadOnlyList<ChartFile> GetPendingBmsFormatCharts(BMSLibrary library)
    {
        return library.GetPendingBmsFormatChartFilesSnapshot();
    }

    public void DeletePendingPackageSources(
        BMSLibrary library,
        IReadOnlyList<ChartPackage> packages,
        LibraryOperationNotices notices,
        CancellationToken cancellationToken,
        Action onEachProcessed)
    {
        library.DeletePendingPackageSources(
            packages,
            notices,
            sendToRecycleBin: false,
            cancellationToken,
            onEachProcessed, capability: capability);
    }

    public void RenamePendingZeroNoteCharts(
        BMSLibrary library,
        IReadOnlyList<ChartFile> charts,
        LibraryOperationNotices notices,
        CancellationToken cancellationToken,
        Action onEachProcessed)
    {
        library.RenamePendingZeroNoteBmsFormatChartsToInvalidExtensions(
            charts,
            notices,
            cancellationToken,
            onEachProcessed, capability: capability);
    }

    public PendingInstalledOnlyResourceOverwriteResult OverwriteInstalledOnlyPendingPackageResources(
        BMSLibrary library,
        IReadOnlyList<ChartPackage> packages,
        LibraryOperationNotices notices,
        CancellationToken cancellationToken,
        Action onEachProcessed)
    {
        return library.OverwritePendingInstalledOnlyPackagesResources(
            packages,
            notices,
            cancellationToken,
            onEachProcessed, capability: capability, preparedOptions: preparedOptions);
    }

    private static IReadOnlyList<ChartPackage> ResolvePackages(
        BMSLibrary library,
        IReadOnlyList<ChartOperationTarget> targets)
    {
        IEnumerable<ChartPackage> source = library.ChartPackagesPending;
        source ??= Enumerable.Empty<ChartPackage>();
        return [.. targets
            .Select(target => source.FirstOrDefault(package => ContainsTarget(package, target)))
            .Where(package => package != null)
            .Distinct()];
    }

    private static IReadOnlyList<ChartPackage> ResolvePackages(
        BMSLibrary library,
        ref List<PackageChartEntry> entries)
    {
        IEnumerable<ChartPackage> source = library.ChartPackagesPending;
        source ??= Enumerable.Empty<ChartPackage>();
        var remainingEntries = new List<PackageChartEntry>();
        var packages = new List<ChartPackage>();
        foreach (PackageChartEntry entry in entries)
        {
            ChartPackage package = source.FirstOrDefault(candidate => ContainsTarget(candidate, entry));
            if (package == null)
            {
                remainingEntries.Add(entry);
            }
            else
            {
                packages.Add(package);
            }
        }
        entries = remainingEntries;
        return [.. packages.Distinct()];
    }

    private static bool ContainsTarget(ChartPackage package, ChartOperationTarget target)
    {
        if (package == null || target?.Chart == null)
        {
            return false;
        }
        if (target.PackageEntry != null)
        {
            return (package.ChartEntries ?? []).Any(entry => entry?.IsSameChartTarget(target.PackageEntry) == true);
        }
        return (package.ChartEntries ?? []).Any(entry => entry?.IsSameChartTarget(target.Chart) == true);
    }

    private static bool ContainsTarget(ChartPackage package, PackageChartEntry target)
    {
        return package != null
            && target?.Chart != null
            && (package.ChartEntries ?? []).Any(entry => entry?.IsSameChartTarget(target) == true);
    }

    private static void ClearPackage(ChartPackage package)
    {
        foreach (PackageChartEntry entry in package?.ChartEntries ?? [])
        {
            if (entry != null) { BmsLibraryPackageInstallService.ClearPendingInstallDestination(entry); }
        }
    }
}
