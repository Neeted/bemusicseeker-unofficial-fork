using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Logging;

namespace BeMusicSeeker.Views;

/// <summary>
/// Owns the two library-folder menu commands without exposing the shell as a callback host.
/// </summary>
internal sealed class MainWindowLibraryReloadMenuTerminal
{
    private readonly Func<Task> reloadFileDiff;
    private readonly Func<Task> reinitializeLibrary;

    internal MainWindowLibraryReloadMenuTerminal(
        Func<Task> reloadFileDiff,
        Func<Task> reinitializeLibrary)
    {
        this.reloadFileDiff = reloadFileDiff ?? throw new ArgumentNullException(nameof(reloadFileDiff));
        this.reinitializeLibrary = reinitializeLibrary ?? throw new ArgumentNullException(nameof(reinitializeLibrary));
    }

    internal Task ReloadFileDiffAsync() => reloadFileDiff();

    internal Task ReinitializeLibraryAsync() => reinitializeLibrary();

    internal static MainWindowLibraryReloadMenuTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowLibraryReloadMenuTerminal(
            viewModel.ReloadFileDiffAsync,
            viewModel.ReinitializeLibraryAsync);
    }
}

/// <summary>
/// Owns regular-library tree navigation for the compiled MainWindow selection route.
/// </summary>
internal sealed class MainWindowRegularLibraryTreeTerminal
{
    private readonly Func<RegularChartFolderFilterKind?, string, bool> navigateTree;

    internal MainWindowRegularLibraryTreeTerminal(
        Func<RegularChartFolderFilterKind?, string, bool> navigateTree)
    {
        this.navigateTree = navigateTree ?? throw new ArgumentNullException(nameof(navigateTree));
    }

    internal bool NavigateTree(RegularChartFolderFilterKind? filterKind, string filterKey)
        => navigateTree(filterKind, filterKey);

    internal static MainWindowRegularLibraryTreeTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowRegularLibraryTreeTerminal(viewModel.RegularChartList.NavigateTree);
    }
}

/// <summary>
/// Owns maintenance-tree navigation while preserving the asynchronous owner contract.
/// </summary>
internal sealed class MainWindowMaintenanceTreeTerminal
{
    private readonly Func<MainViewUpdateMode, object, Task<bool>> navigate;

    internal MainWindowMaintenanceTreeTerminal(
        Func<MainViewUpdateMode, object, Task<bool>> navigate)
    {
        this.navigate = navigate ?? throw new ArgumentNullException(nameof(navigate));
    }

    internal Task<bool> NavigateAsync(MainViewUpdateMode mode, object parameter = null)
        => navigate(mode, parameter);

    internal static MainWindowMaintenanceTreeTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowMaintenanceTreeTerminal(
            (mode, parameter) => viewModel.RegularChartList.NavigateMaintenanceAsync(mode, parameter));
    }
}

/// <summary>
/// Owns install-tree navigation while preserving the asynchronous owner contract.
/// </summary>
internal sealed class MainWindowInstallTreeTerminal
{
    private readonly Func<MainViewUpdateMode, object, Task<bool>> navigate;

    internal MainWindowInstallTreeTerminal(
        Func<MainViewUpdateMode, object, Task<bool>> navigate)
    {
        this.navigate = navigate ?? throw new ArgumentNullException(nameof(navigate));
    }

    internal Task<bool> NavigateAsync(MainViewUpdateMode mode, object parameter = null)
        => navigate(mode, parameter);

    internal static MainWindowInstallTreeTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowInstallTreeTerminal(
            (mode, parameter) => viewModel.RegularChartList.NavigateInstallAsync(mode, parameter));
    }
}

/// <summary>
/// Owns the zero-note recheck terminal and keeps its task result visible to the caller.
/// </summary>
internal sealed class MainWindowZeroNoteRecheckTerminal
{
    private readonly Func<Task<ZeroNoteRecheckStatus>> recheck;

    internal MainWindowZeroNoteRecheckTerminal(Func<Task<ZeroNoteRecheckStatus>> recheck)
    {
        this.recheck = recheck ?? throw new ArgumentNullException(nameof(recheck));
    }

    /// <summary>再確認の結果を返します。受付使用中の警告は所有者が表示済みのため、呼出し側は結果だけで再通知しません。</summary>
    internal Task<ZeroNoteRecheckStatus> RecheckAsync() => recheck();

    internal static MainWindowZeroNoteRecheckTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowZeroNoteRecheckTerminal(viewModel.ZeroNoteMaintenance.RecheckAsync);
    }
}

/// <summary>
/// Owns the column-reset command, including its existing confirmation terminal.
/// </summary>
internal sealed class MainWindowColumnResetTerminal
{
    private readonly Func<Window, Task> reset;

    internal MainWindowColumnResetTerminal(Func<Window, Task> reset)
    {
        this.reset = reset ?? throw new ArgumentNullException(nameof(reset));
    }

    /// <summary>
    /// 確認を表示し、明示的な OK のときだけ列の表示を初期化します。確認を表示できなかった場合は例外で失敗し、初期化しません。
    /// </summary>
    internal Task ResetAsync(Window owner) => reset(owner);

    internal static MainWindowColumnResetTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowColumnResetTerminal(async owner =>
        {
            string caption = BeMusicSeeker.Properties.Resources.Confirm;
            UiDialogResult confirmation = await viewModel.DialogService.ConfirmAsync(new UiConfirmationRequest(
                BeMusicSeeker.Properties.Resources.Msg_init_column_settings,
                caption,
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question,
                MessageBoxResult.Cancel,
                owner: owner));
            UiDialogRoute.ThrowIfNotShown(confirmation, caption);
            if (confirmation.MessageBoxResult == MessageBoxResult.OK)
            {
                viewModel.RegularChartList.ResetCurrentColumnPresentation();
            }
        });
    }
}

/// <summary>
/// Owns chart-target and library-folder auto-rename requests from the compiled shell menus.
/// </summary>
internal sealed class MainWindowFolderAutoRenameTerminal
{
    private readonly Func<IReadOnlyList<ChartOperationTarget>, Task> startSelected;
    private readonly Func<string, Task> startAll;

    internal MainWindowFolderAutoRenameTerminal(
        Func<IReadOnlyList<ChartOperationTarget>, Task> startSelected,
        Func<string, Task> startAll)
    {
        this.startSelected = startSelected ?? throw new ArgumentNullException(nameof(startSelected));
        this.startAll = startAll ?? throw new ArgumentNullException(nameof(startAll));
    }

    /// <summary>選択譜面の自動改名を要求します。受付使用中の警告は所有者が表示するため、呼出し側は完了を待つだけです。</summary>
    internal Task StartSelectedAsync(IReadOnlyList<ChartOperationTarget> targets)
        => startSelected(targets ?? throw new ArgumentNullException(nameof(targets)));

    internal Task StartAllAsync(string parentDirectory)
        => startAll(parentDirectory ?? throw new ArgumentNullException(nameof(parentDirectory)));

    internal static MainWindowFolderAutoRenameTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowFolderAutoRenameTerminal(
            viewModel.FolderAutoRenameWorkflow.RequestStartSelectedAsync,
            viewModel.FolderAutoRenameWorkflow.RequestStartAllAsync);
    }
}

/// <summary>
/// Owns one duplicate-folder merge request after the compiled menu resolves its source and target.
/// </summary>
internal sealed class MainWindowDuplicateMaintenanceTerminal
{
    private readonly Func<string, string, DuplicateGroup, Task<DuplicateMaintenanceMutationResult>> mergeFolder;
    private readonly Func<DuplicateGroup, string, Task<DuplicateMaintenanceMutationResult>> cleanupHash;
    private readonly Func<bool> isExecuteShortcut;

    internal MainWindowDuplicateMaintenanceTerminal(
        Func<string, string, DuplicateGroup, Task<DuplicateMaintenanceMutationResult>> mergeFolder,
        Func<DuplicateGroup, string, Task<DuplicateMaintenanceMutationResult>> cleanupHash,
        Func<bool> isExecuteShortcut)
    {
        this.mergeFolder = mergeFolder ?? throw new ArgumentNullException(nameof(mergeFolder));
        this.cleanupHash = cleanupHash ?? throw new ArgumentNullException(nameof(cleanupHash));
        this.isExecuteShortcut = isExecuteShortcut ?? throw new ArgumentNullException(nameof(isExecuteShortcut));
    }

    internal bool IsExecuteShortcut => isExecuteShortcut();

    internal Task<DuplicateMaintenanceMutationResult> MergeFolderAsync(
        string sourcePath,
        string destinationPath,
        DuplicateGroup group)
        => mergeFolder(
            sourcePath ?? throw new ArgumentNullException(nameof(sourcePath)),
            destinationPath ?? throw new ArgumentNullException(nameof(destinationPath)),
            group ?? throw new ArgumentNullException(nameof(group)));

    internal Task<DuplicateMaintenanceMutationResult> CleanupHashAsync(
        DuplicateGroup group,
        string folderPath)
        => cleanupHash(
            group ?? throw new ArgumentNullException(nameof(group)),
            folderPath ?? throw new ArgumentNullException(nameof(folderPath)));

    internal static MainWindowDuplicateMaintenanceTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowDuplicateMaintenanceTerminal(
            viewModel.DuplicateMaintenanceWorkflow.RunFolderMergeAsync,
            viewModel.DuplicateMaintenanceWorkflow.RunHashCleanupAsync,
            () => Keyboard.Modifiers == ModifierKeys.Control);
    }
}

/// <summary>
/// Owns the full-resource-health start request used by the table context menu, and exposes whether a rescan
/// (selected or all charts) is running so both rescan items can be disabled while it runs.
/// </summary>
internal sealed class MainWindowMaintenanceRescanTerminal
{
    private readonly Func<Task<MaintenanceRescanStartResult>> requestStart;
    private readonly Func<bool> isActive;

    internal MainWindowMaintenanceRescanTerminal(
        Func<Task<MaintenanceRescanStartResult>> requestStart,
        Func<bool> isActive = null)
    {
        this.requestStart = requestStart ?? throw new ArgumentNullException(nameof(requestStart));
        this.isActive = isActive ?? (() => false);
    }

    internal Task<MaintenanceRescanStartResult> RequestStartAsync() => requestStart();

    /// <summary>選択・全譜面のどちらかの再スキャンが実行中なら真です。受付の前の入力の抑止に使い、要求の入口の拒否と警告は所有者が保ちます。</summary>
    internal bool IsActive => isActive();

    internal static MainWindowMaintenanceRescanTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowMaintenanceRescanTerminal(
            viewModel.MaintenanceRescanWorkflow.RequestStartAsync,
            () => viewModel.MaintenanceRescanWorkflow.IsActive);
    }
}

/// <summary>
/// Owns package-catalog section and package removal requests from compiled tree/table menus.
/// </summary>
internal sealed class MainWindowPackageCatalogTerminal
{
    private readonly Func<PackageCatalogSection, Task<PackageCatalogMutationResult>> clearAll;
    private readonly Func<PackageCatalogSection, ChartPackage, Task<PackageCatalogMutationResult>> removePackage;
    private readonly Func<PackageCatalogRemovalRequest, Task<PackageCatalogMutationResult>> removeSelection;

    internal MainWindowPackageCatalogTerminal(
        Func<PackageCatalogSection, Task<PackageCatalogMutationResult>> clearAll,
        Func<PackageCatalogSection, ChartPackage, Task<PackageCatalogMutationResult>> removePackage,
        Func<PackageCatalogRemovalRequest, Task<PackageCatalogMutationResult>> removeSelection)
    {
        this.clearAll = clearAll ?? throw new ArgumentNullException(nameof(clearAll));
        this.removePackage = removePackage ?? throw new ArgumentNullException(nameof(removePackage));
        this.removeSelection = removeSelection ?? throw new ArgumentNullException(nameof(removeSelection));
    }

    internal Task<PackageCatalogMutationResult> ClearAllAsync(PackageCatalogSection section)
        => clearAll(section);

    internal Task<PackageCatalogMutationResult> RemovePackageAsync(
        PackageCatalogSection section,
        ChartPackage package)
        => removePackage(section, package ?? throw new ArgumentNullException(nameof(package)));

    internal Task<PackageCatalogMutationResult> RemoveSelectionAsync(PackageCatalogRemovalRequest request)
        => removeSelection(request ?? throw new ArgumentNullException(nameof(request)));

    internal static MainWindowPackageCatalogTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowPackageCatalogTerminal(
            viewModel.PackageCatalog.ClearAllAsync,
            viewModel.PackageCatalog.RemovePackageAsync,
            viewModel.PackageCatalog.RemoveSelectionAsync);
    }
}

/// <summary>
/// 実メニューから保留パッケージと選択譜面の導入先推定を受け渡します。
/// </summary>
internal sealed class MainWindowPendingInstallEstimationTerminal
{
    private readonly Func<IEnumerable<ChartPackage>, InstallEstimationCandidatePolicy, Task> searchPackages;
    private readonly Func<PendingInstallDestinationSearchRequest, Task> searchPending;
    private readonly Func<PendingInstallDestinationClearRequest, Task> clearPending;
    private readonly Func<IEnumerable<ChartPackage>, Task> clearPackages;
    private readonly Func<FirstInstallCandidateRequest, Task> setFirstCandidates;

    /// <summary>候補方針付き推定、第一候補の設定、解除の非同期終端を実画面へ接続します。</summary>
    internal MainWindowPendingInstallEstimationTerminal(
        Func<IEnumerable<ChartPackage>, InstallEstimationCandidatePolicy, Task> searchPackages,
        Func<PendingInstallDestinationSearchRequest, Task> searchPending,
        Func<PendingInstallDestinationClearRequest, Task> clearPending,
        Func<IEnumerable<ChartPackage>, Task> clearPackages,
        Func<FirstInstallCandidateRequest, Task> setFirstCandidates)
    {
        this.searchPackages = searchPackages ?? throw new ArgumentNullException(nameof(searchPackages));
        this.searchPending = searchPending ?? throw new ArgumentNullException(nameof(searchPending));
        this.clearPending = clearPending ?? throw new ArgumentNullException(nameof(clearPending));
        this.clearPackages = clearPackages ?? throw new ArgumentNullException(nameof(clearPackages));
        this.setFirstCandidates = setFirstCandidates ?? throw new ArgumentNullException(nameof(setFirstCandidates));
    }

    /// <summary>保留の選択対象へ保持済みの先頭候補を設定します。</summary>
    internal Task SetFirstCandidatesAsync(FirstInstallCandidateRequest request)
        => setFirstCandidates(request ?? throw new ArgumentNullException(nameof(request)));

    /// <summary>既所持だけの場合も含め、候補方針を同じ保留パッケージ推定へ渡します。</summary>
    internal Task SearchPackagesAsync(IEnumerable<ChartPackage> packages, InstallEstimationCandidatePolicy candidatePolicy = InstallEstimationCandidatePolicy.RelatedOnly)
        => searchPackages(packages ?? throw new ArgumentNullException(nameof(packages)), candidatePolicy);

    internal Task SearchPendingAsync(PendingInstallDestinationSearchRequest request)
        => searchPending(request ?? throw new ArgumentNullException(nameof(request)));

    internal Task ClearPendingAsync(PendingInstallDestinationClearRequest request)
        => clearPending(request ?? throw new ArgumentNullException(nameof(request)));

    internal Task ClearPackagesAsync(IEnumerable<ChartPackage> packages)
        => clearPackages(packages ?? throw new ArgumentNullException(nameof(packages)));

    internal static MainWindowPendingInstallEstimationTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowPendingInstallEstimationTerminal(
            viewModel.PendingPackages.SearchPackagesAsync,
            viewModel.PendingPackages.SearchPendingAsync,
            viewModel.PendingPackages.ClearPendingAsync,
            viewModel.PendingPackages.ClearPackagesAsync,
            viewModel.PendingPackages.SetFirstCandidatesAsync);
    }
}

/// <summary>
/// Owns package installation requests from compiled package and pending-chart menus.
/// </summary>
internal sealed class MainWindowPendingInstallationTerminal
{
    private readonly Func<IEnumerable<ChartPackage>, Task<PendingPackageMutationResult>> forceInstallPackages;
    private readonly Func<IEnumerable<ChartPackage>, Task<PendingPackageMutationResult>> manualInstallPackages;
    private readonly Func<PendingInstallPackageOperationRequest, Task<PendingPackageMutationResult>> installPending;

    internal MainWindowPendingInstallationTerminal(
        Func<IEnumerable<ChartPackage>, Task<PendingPackageMutationResult>> forceInstallPackages,
        Func<IEnumerable<ChartPackage>, Task<PendingPackageMutationResult>> manualInstallPackages,
        Func<PendingInstallPackageOperationRequest, Task<PendingPackageMutationResult>> installPending)
    {
        this.forceInstallPackages = forceInstallPackages ?? throw new ArgumentNullException(nameof(forceInstallPackages));
        this.manualInstallPackages = manualInstallPackages ?? throw new ArgumentNullException(nameof(manualInstallPackages));
        this.installPending = installPending ?? throw new ArgumentNullException(nameof(installPending));
    }

    internal Task<PendingPackageMutationResult> ForceInstallPackagesAsync(IEnumerable<ChartPackage> packages)
        => forceInstallPackages(packages ?? throw new ArgumentNullException(nameof(packages)));

    internal Task<PendingPackageMutationResult> ManualInstallPackagesAsync(IEnumerable<ChartPackage> packages)
        => manualInstallPackages(packages ?? throw new ArgumentNullException(nameof(packages)));

    internal Task<PendingPackageMutationResult> InstallPendingAsync(PendingInstallPackageOperationRequest request)
        => installPending(request ?? throw new ArgumentNullException(nameof(request)));

    internal static MainWindowPendingInstallationTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowPendingInstallationTerminal(
            viewModel.PendingPackages.ForceInstallPackagesAsync,
            viewModel.PendingPackages.ManualInstallPackagesAsync,
            viewModel.PendingPackages.InstallPendingAsync);
    }
}

/// <summary>
/// Captures the immutable tree state observed after a pending-package view mutation.
/// </summary>
internal sealed class MainWindowPendingPackageMutationAppliedViewState
{
    /// <summary>
    /// Initializes a post-apply tree state snapshot.
    /// </summary>
    /// <param name="initiallySelected">Whether the section root was selected before applying the view.</param>
    /// <param name="remainsSelected">Whether the section root remains selected after applying the view.</param>
    /// <param name="remainingItemCount">The section-root item count observed after applying the view.</param>
    internal MainWindowPendingPackageMutationAppliedViewState(
        bool initiallySelected,
        bool remainsSelected,
        int remainingItemCount)
    {
        InitiallySelected = initiallySelected;
        RemainsSelected = remainsSelected;
        RemainingItemCount = remainingItemCount;
    }

    /// <summary>
    /// Gets whether the section root was selected before the view mutation.
    /// </summary>
    internal bool InitiallySelected { get; }

    /// <summary>
    /// Gets whether the section root remained selected after the view mutation.
    /// </summary>
    internal bool RemainsSelected { get; }

    /// <summary>
    /// Gets the number of items remaining in the section root after the view mutation.
    /// </summary>
    internal int RemainingItemCount { get; }

    /// <summary>
    /// Determines whether an empty-section navigation is allowed for the captured state.
    /// </summary>
    /// <param name="emptySection">The section reported empty by the mutation owner.</param>
    /// <param name="section">The section represented by the current compiled route.</param>
    /// <returns><see langword="true"/> only when the matching section was initially and finally selected and is empty.</returns>
    internal bool ShouldNavigateToEmptySection(
        PackageCatalogSection? emptySection,
        PackageCatalogSection section)
        => emptySection == section
            && InitiallySelected
            && RemainsSelected
            && RemainingItemCount == 0;
}

/// <summary>
/// Applies pending-package mutation presentation and preserves its failure contract.
/// </summary>
internal sealed class MainWindowPendingPackageMutationViewTerminal
{
    private readonly IUiDialogService dialogs;
    private readonly Func<bool> isSectionRootSelected;
    private readonly Func<int> getSectionRootItemCount;
    private readonly Func<MainViewUpdateMode, Task<bool>> navigateInstallAsync;

    /// <summary>
    /// Initializes the pending-package mutation view terminal.
    /// </summary>
    /// <param name="isSectionRootSelected">Reads the current UI selection state of the pending-package section root.</param>
    /// <param name="getSectionRootItemCount">Reads the current UI item count of the pending-package section root.</param>
    /// <param name="navigateInstallAsync">Navigates to the requested install view when the applied state is empty.</param>
    /// <param name="dialogs">変更結果と失敗の通知に使う窓口。構成が選んだ窓口を渡し、null は許されません。</param>
    internal MainWindowPendingPackageMutationViewTerminal(
        Func<bool> isSectionRootSelected,
        Func<int> getSectionRootItemCount,
        Func<MainViewUpdateMode, Task<bool>> navigateInstallAsync,
        IUiDialogService dialogs)
    {
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        this.isSectionRootSelected = isSectionRootSelected
            ?? throw new ArgumentNullException(nameof(isSectionRootSelected));
        this.getSectionRootItemCount = getSectionRootItemCount
            ?? throw new ArgumentNullException(nameof(getSectionRootItemCount));
        this.navigateInstallAsync = navigateInstallAsync
            ?? throw new ArgumentNullException(nameof(navigateInstallAsync));
    }

    /// <summary>
    /// 変更receiptを一度通知し、必須表示・navigationの実故障と未報告の本体故障を所有入口へ伝えます。
    /// </summary>
    /// <param name="result">変更結果。nullなら何もしません。</param>
    /// <param name="section">この入口が表すパッケージ区画。</param>
    /// <param name="emptySectionMode">反映後の区画が空の場合のnavigation先。</param>
    /// <param name="routeName">所有入口を識別する診断名。</param>
    /// <param name="applyView">呼出元が所有する必須一覧・選択反映。</param>
    /// <returns>必須表示反映・navigation・任意の結果通知を終えたTask。処理済みの変更失敗は表示目的で再送出しません。</returns>
    internal async Task ApplyAsync(
        PendingPackageMutationResult result,
        PackageCatalogSection section,
        MainViewUpdateMode emptySectionMode,
        string routeName,
        Action applyView = null)
    {
        if (result == null)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(routeName);

        MainWindowPendingPackageMutationAppliedViewState appliedViewState = null;
        Exception applyFailure = null;
        if (result.ShouldApplyView)
        {
            try
            {
                bool initiallySelected = isSectionRootSelected();
                applyView?.Invoke();
                appliedViewState = new MainWindowPendingPackageMutationAppliedViewState(
                    initiallySelected,
                    isSectionRootSelected(),
                    getSectionRootItemCount());
            }
            catch (Exception exception)
            {
                applyFailure = exception;
            }
        }

        Exception navigationFailure = null;
        if (applyFailure == null
            && result.ShouldApplyView
            && appliedViewState?.ShouldNavigateToEmptySection(result.EmptySection, section) == true)
        {
            try
            {
                await navigateInstallAsync(emptySectionMode);
            }
            catch (Exception exception)
            {
                navigationFailure = exception;
            }
        }

        await FileDbMutationReport.ShowAsync(dialogs,
            BeMusicSeeker.Properties.Resources.Install, result.SessionReceipt, result.Failure);

        if (result.SessionReceipt == null && result.Failure != null
            && applyFailure == null && navigationFailure == null)
        {
            try { NLogWrapper.FileLogger?.Warn(result.Failure, routeName); }
            catch { /* 診断先の失敗を元結果へ合成しません。 */ }
            try
            {
                UiDialogResult notification = await dialogs.ShowMessageAsync(
                    new UiMessageRequest(
                        BeMusicSeeker.Properties.Resources.Msg_error_unexpected + Environment.NewLine + result.Failure.Message,
                        BeMusicSeeker.Properties.Resources.Error,
                        MessageBoxButton.OK,
                        MessageBoxImage.Hand,
                        MessageBoxResult.OK));
                UiDialogRoute.ThrowIfNotShown(notification, routeName + " failure notification");
            }
            catch (Exception notificationFailure)
            {
                try { NLogWrapper.FileLogger?.Warn(notificationFailure, routeName + " failure notification"); }
                catch { /* 通知の診断を再通知しません。 */ }
            }
        }

        var failures = new List<Exception>(capacity: 3);
        // receipt未報告の本体失敗と必須表示故障は、一つのowning通知へまとめて渡します。
        if (result.SessionReceipt == null && result.Failure != null
            && (applyFailure != null || navigationFailure != null))
        {
            failures.Add(result.Failure);
        }
        if (applyFailure != null)
        {
            failures.Add(applyFailure);
        }
        if (navigationFailure != null)
        {
            failures.Add(navigationFailure);
        }
        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }
        if (failures.Count > 1)
        {
            throw new AggregateException(failures);
        }
    }
}

/// <summary>
/// Owns repair and clearing requests for installed chart locations.
/// </summary>
internal sealed class MainWindowInstalledLocationRepairTerminal
{
    private readonly Func<RepairInstalledLocationRequest, Task> searchCorrect;
    private readonly Func<RepairInstalledLocationRequest, Task> clearCorrect;
    private readonly Func<RepairInstalledLocationRequest, Task> fixInstalledLocations;
    private readonly Func<FirstInstallCandidateRequest, Task> setFirstCandidates;

    internal MainWindowInstalledLocationRepairTerminal(
        Func<RepairInstalledLocationRequest, Task> searchCorrect,
        Func<RepairInstalledLocationRequest, Task> clearCorrect,
        Func<RepairInstalledLocationRequest, Task> fixInstalledLocations,
        Func<FirstInstallCandidateRequest, Task> setFirstCandidates)
    {
        this.searchCorrect = searchCorrect ?? throw new ArgumentNullException(nameof(searchCorrect));
        this.clearCorrect = clearCorrect ?? throw new ArgumentNullException(nameof(clearCorrect));
        this.fixInstalledLocations = fixInstalledLocations ?? throw new ArgumentNullException(nameof(fixInstalledLocations));
        this.setFirstCandidates = setFirstCandidates ?? throw new ArgumentNullException(nameof(setFirstCandidates));
    }

    /// <summary>選択した所持譜面だけへ保持済みの先頭候補を設定します。</summary>
    internal Task SetFirstCandidatesAsync(FirstInstallCandidateRequest request)
        => setFirstCandidates(request ?? throw new ArgumentNullException(nameof(request)));

    internal Task SearchCorrectAsync(RepairInstalledLocationRequest request)
        => searchCorrect(request ?? throw new ArgumentNullException(nameof(request)));

    internal Task ClearCorrectAsync(RepairInstalledLocationRequest request)
        => clearCorrect(request ?? throw new ArgumentNullException(nameof(request)));

    internal Task FixInstalledLocationsAsync(RepairInstalledLocationRequest request)
        => fixInstalledLocations(request ?? throw new ArgumentNullException(nameof(request)));

    internal static MainWindowInstalledLocationRepairTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowInstalledLocationRepairTerminal(
            viewModel.PendingPackages.SearchCorrectAsync,
            viewModel.PendingPackages.ClearCorrectAsync,
            viewModel.PendingPackages.FixInstalledLocationsAsync,
            viewModel.PendingPackages.SetFirstCandidatesAsync);
    }
}

/// <summary>
/// Owns the three pending-package maintenance commands shown under the pending tree.
/// </summary>
internal sealed class MainWindowPendingBulkMaintenanceTerminal
{
    private readonly Func<Task> deleteInstalledOnlySources;
    private readonly Func<Task> renameZeroNoteCharts;
    private readonly Func<Task> overwriteInstalledOnlyResources;

    internal MainWindowPendingBulkMaintenanceTerminal(
        Func<Task> deleteInstalledOnlySources,
        Func<Task> renameZeroNoteCharts,
        Func<Task> overwriteInstalledOnlyResources)
    {
        this.deleteInstalledOnlySources = deleteInstalledOnlySources ?? throw new ArgumentNullException(nameof(deleteInstalledOnlySources));
        this.renameZeroNoteCharts = renameZeroNoteCharts ?? throw new ArgumentNullException(nameof(renameZeroNoteCharts));
        this.overwriteInstalledOnlyResources = overwriteInstalledOnlyResources ?? throw new ArgumentNullException(nameof(overwriteInstalledOnlyResources));
    }

    internal Task DeleteInstalledOnlySourcesAsync() => deleteInstalledOnlySources();

    internal Task RenameZeroNoteChartsAsync() => renameZeroNoteCharts();

    internal Task OverwriteInstalledOnlyResourcesAsync() => overwriteInstalledOnlyResources();

    internal static MainWindowPendingBulkMaintenanceTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowPendingBulkMaintenanceTerminal(
            viewModel.PendingPackages.DeleteInstalledOnlyPendingPackageSourcesAsync,
            viewModel.PendingPackages.RenamePendingZeroNoteChartsAsync,
            viewModel.PendingPackages.OverwriteInstalledOnlyPendingPackageResourcesAsync);
    }
}

/// <summary>
/// Owns the main chart table edit lifecycle without exposing the shell as a callback host.
/// </summary>
internal sealed class MainWindowMainChartCellEditTerminal
{
    private readonly Func<object, string, bool> tryBegin;
    private readonly Action<object, string> notifyStarted;
    private readonly Action<object, string, string, bool, string> complete;

    internal MainWindowMainChartCellEditTerminal(
        Func<object, string, bool> tryBegin,
        Action<object, string> notifyStarted,
        Action<object, string, string, bool, string> complete)
    {
        this.tryBegin = tryBegin ?? throw new ArgumentNullException(nameof(tryBegin));
        this.notifyStarted = notifyStarted ?? throw new ArgumentNullException(nameof(notifyStarted));
        this.complete = complete ?? throw new ArgumentNullException(nameof(complete));
    }

    internal bool TryBegin(object row, string propertyName)
        => tryBegin(row, propertyName);

    internal void NotifyStarted(object row, string propertyName)
        => notifyStarted(row, propertyName);

    /// <summary>開始原文と確定入力を、同じ編集要求の終端へ渡します。</summary>
    internal void Complete(object row, string propertyName, string text, bool commit, string originalText)
        => complete(row, propertyName, text, commit, originalText);

    internal static MainWindowMainChartCellEditTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowMainChartCellEditTerminal(
            viewModel.MainChartList.TryBeginCellEdit,
            viewModel.MainChartList.NotifyCellEditStarted,
            viewModel.MainChartList.RequestCellEditEnded);
    }
}
