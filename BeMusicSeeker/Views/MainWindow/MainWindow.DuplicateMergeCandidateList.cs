using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.Views;

/// <summary>
/// 統合候補一覧の表・ツールバー・優先統合先のウィンドウを、管理主体（<see cref="DuplicateMergeCandidateListOwner"/>）へ接続します。
/// 状態と判断は管理主体が持ち、この部分は画面固有の入力（クリック・キー・メニュー・ツリーの選択）の変換だけを行います。
/// </summary>
public partial class MainWindow
{
    private DuplicateMergeCandidateListOwner DuplicateCandidateList
        => (base.DataContext as MainWindowViewModel)?.DisplayedCandidateList;

    /// <summary>表の再描画を管理主体へ接続し、検索と除外の実入力欄に従来のUI Automation識別子を割り当てます。</summary>
    private void ConnectDuplicateMergeCandidateList(MainWindowViewModel viewModel)
    {
        customTableDuplicateCandidates.ConfigureDialogs(dialogService);
        AutomationProperties.SetAutomationId(duplicateCandidateSearchEditor.InputTextBoxControl, "DuplicateCandidateSearch");
        AutomationProperties.SetAutomationId(duplicateCandidateExcludeEditor.InputTextBoxControl, "DuplicateCandidateExclude");
        viewModel.DuplicateMergeCandidateList.DisplayInvalidated += DuplicateMergeCandidateListDisplayInvalidated;
        viewModel.SplitPlacementMergeCandidateList.DisplayInvalidated += DuplicateMergeCandidateListDisplayInvalidated;
        ConnectAudioDuplicateCandidateList(viewModel);
    }

    /// <summary>共用の表は、表示中の一覧の変更だけを再描画します。</summary>
    private void DuplicateMergeCandidateListDisplayInvalidated(object sender, EventArgs e)
    {
        if (ReferenceEquals(sender, DuplicateCandidateList)) { customTableDuplicateCandidates?.RefreshDisplay(); }
    }

    private void DuplicateCandidateSearchEditorDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        => ((KeywordSearchEditor)sender).Configure((e.NewValue as ICandidateListSearchSurface)?.SearchAssistance);

    private void DuplicateCandidateExcludeEditorDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        => ((KeywordSearchEditor)sender).Configure((e.NewValue as ICandidateListSearchSurface)?.ExcludeAssistance);

    private void DuplicateCandidateSearchClearMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        duplicateCandidateSearchEditor.ClearInput();
        e.Handled = true;
    }

    private void DuplicateCandidateExcludeClearMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        duplicateCandidateExcludeEditor.ClearInput();
        e.Handled = true;
    }

    private void customTableDuplicateCandidates_SortRequested(object sender, CustomTableSortRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_duplicate_candidates_sort")
            || DuplicateCandidateList == null || string.IsNullOrWhiteSpace(e.SortMemberPath))
        {
            return;
        }
        DuplicateCandidateList.RequestSort(e.SortMemberPath, e.Direction);
    }

    /// <summary>SELECT・KEEPのセルのクリックです。結合列では、先頭でない行のセルでも同じ行の値として扱います。</summary>
    private void customTableDuplicateCandidates_CellActionRequested(object sender, CustomTableCellActionRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_duplicate_candidates_cell_action")
            || DuplicateCandidateList == null || e.Row is not DuplicateMergeCandidateRow row)
        {
            return;
        }
        switch (e.Column?.Id)
        {
            case "Select":
                DuplicateCandidateList.ToggleSelect(row);
                break;
            case "Keep":
                DuplicateCandidateList.SetKeep(row);
                break;
        }
    }

    /// <summary>
    /// 有効なSELECT・KEEP以外のセルのダブルクリック（とEnter）です。重複ツリーの対応するグループを展開し、そのフォルダノードを選択して、既存のフォルダ表示へ移ります。
    /// </summary>
    private void customTableDuplicateCandidates_RowActivated(object sender, CustomTableRowRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_duplicate_candidates_row_activated")
            || base.DataContext is not MainWindowViewModel viewModel || e.Row is not DuplicateMergeCandidateRow row)
        {
            return;
        }
        SelectDuplicateFolderInTree(viewModel, row);
    }

    /// <summary>
    /// 行のフォルダに対応する重複ツリーのフォルダノードを、仮想化で未生成でも公開APIで生成して選択します。
    /// 現在の結果でグループやフォルダを解決できなければ何もしません。選択はツリーの通常の選択として、フォルダ表示への移動を起こします。
    /// </summary>
    private void SelectDuplicateFolderInTree(MainWindowViewModel viewModel, DuplicateMergeCandidateRow row)
    {
        // 表示中の一覧が分裂配置なら分裂配置のツリー、そうでなければ重複のツリーの対応するグループを選ぶ。
        bool splitPlacement = viewModel.DisplaysSplitPlacementCandidateList;
        DuplicateGroup group = row.State.Group;
        List<DuplicateGroup> currentGroups = splitPlacement
            ? viewModel.MaintenanceTree.SplitPlacementChartGroups : viewModel.MaintenanceTree.DuplicateChartGroups;
        if (currentGroups == null || !currentGroups.Contains(group)) { return; }
        int folderIndex = group.Folders.FindIndex(folder => string.Equals(folder, row.Path, StringComparison.OrdinalIgnoreCase));
        if (folderIndex < 0) { return; }
        if (splitPlacement) { viewModel.MaintenanceTree.SynchronizeSplitPlacementTreeItems(); }
        else { viewModel.MaintenanceTree.SynchronizeDuplicateTreeItems(); }
        TreeViewItem groupItem = RealizeGroupTreeItem(splitPlacement ? treeViewItemSearchSplitPlacement : treeViewItemSearchDuplicated, group);
        if (groupItem == null) { return; }
        groupItem.IsExpanded = true;
        groupItem.UpdateLayout();
        var folderItem = groupItem.ItemContainerGenerator.ContainerFromIndex(folderIndex) as TreeViewItem;
        if (folderItem == null)
        {
            TryGetTreeViewItemItemsHostPanel(groupItem)?.BringIndexIntoViewPublic(folderIndex);
            groupItem.UpdateLayout();
            folderItem = groupItem.ItemContainerGenerator.ContainerFromIndex(folderIndex) as TreeViewItem;
        }
        if (folderItem == null) { return; }
        folderItem.IsSelected = true;
        folderItem.BringIntoView();
    }

    private void customTableDuplicateCandidates_RowContextMenuRequested(object sender, CustomTableRowRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_duplicate_candidates_context_menu")
            || e.Row is not DuplicateMergeCandidateRow
            || TryFindResource("duplicateCandidateContextMenu") is not ContextMenu contextMenu)
        {
            return;
        }
        OpenCustomTableContextMenu(contextMenu, customTableDuplicateCandidates, e.OpenAtMousePosition,
            new CandidateRowsContextMenuContext<DuplicateMergeCandidateRow>(e.Row, e.RowIndex, [.. GetSelectedDuplicateCandidateRows()]));
    }

    /// <summary>
    /// 候補一覧の行メニューの対象です。メニューを開いた時点の選択行を持ち、メニューの項目はクリック時点の表の選択ではなくこれに作用します。
    /// 統合候補一覧と整理候補一覧が共用します。
    /// </summary>
    private sealed class CandidateRowsContextMenuContext<TRow>(object row, int rowIndex, TRow[] selectedRows)
        : CustomTableContextMenuContext(row, rowIndex)
    {
        internal IReadOnlyList<TRow> SelectedRows { get; } = Array.AsReadOnly(selectedRows);
    }

    /// <summary>メニューの項目から、そのメニューを開いた時点の選択行を返します。候補一覧の行メニュー以外の項目では空です。</summary>
    private static IReadOnlyList<TRow> GetContextMenuCandidateRows<TRow>(object menuItem)
        => GetOwningContextMenu(menuItem)?.Tag is CandidateRowsContextMenuContext<TRow> context ? context.SelectedRows : [];

    private IEnumerable<DuplicateMergeCandidateRow> GetSelectedDuplicateCandidateRows()
        => customTableDuplicateCandidates.GetSelectedRowsSnapshot().OfType<DuplicateMergeCandidateRow>();

    private static IReadOnlyList<DuplicateMergeCandidateRow> GetDuplicateCandidateMenuRows(object menuItem)
        => GetContextMenuCandidateRows<DuplicateMergeCandidateRow>(menuItem);

    private void duplicateCandidateContextMenuCheckOnClick(object sender, RoutedEventArgs e)
        => DuplicateCandidateList?.SetSelectOfRows(GetDuplicateCandidateMenuRows(sender), selected: true);

    private void duplicateCandidateContextMenuCheckOffClick(object sender, RoutedEventArgs e)
        => DuplicateCandidateList?.SetSelectOfRows(GetDuplicateCandidateMenuRows(sender), selected: false);

    private async void duplicateCandidateContextMenuOpenExplorerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            DuplicateCandidateList?.OpenInExplorer(GetDuplicateCandidateMenuRows(sender));
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "duplicateCandidateContextMenuOpenExplorerClick");
        }
    }

    /// <summary>右クリックメニューの「このグループを確認」です。選択行が属するグループを、SELECTの状態によらず、グループごとに一度確認します。</summary>
    private async void duplicateCandidateContextMenuVerifyClick(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("duplicate_candidate_verify_group")
            || (base.DataContext as MainWindowViewModel)?.DisplayedCandidateVerification is not { } workflow)
        {
            return;
        }
        try
        {
            await workflow.VerifyGroupsOfRowsAsync(GetDuplicateCandidateMenuRows(sender), this);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "duplicateCandidateContextMenuVerifyClick");
        }
    }

    /// <summary>
    /// 右クリックメニューの「検査結果の詳細をコピー」です。選択行が属するグループ（表示中の一覧が分裂配置なら、その一覧のグループ）の組の診断のTSVを、
    /// 管理主体が組み立てて返します。この部分は呼出しの接続と、コピーの入口の呼出し、想定外の例外の通知だけを担います。
    /// </summary>
    private async void duplicateCandidateContextMenuCopyDetailsClick(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("duplicate_candidate_copy_details") || DuplicateCandidateList is not { } list)
        {
            return;
        }
        try
        {
            await CopyInspectionDetailsAsync(list.BuildInspectionDetailsTsv(GetDuplicateCandidateMenuRows(sender)), customTableDuplicateCandidates);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "duplicateCandidateContextMenuCopyDetailsClick");
        }
    }

    /// <summary>
    /// 検査結果の詳細のTSVをクリップボードへコピーします。TSVがない（対象に組の診断が一件もない）ときは、クリップボードを変えず、
    /// 先に確認を実行する案内を一件、ダイアログ窓口経由で出します。両方の一覧が共用します。
    /// </summary>
    private async Task CopyInspectionDetailsAsync(string tsv, CustomTableView table)
    {
        if (tsv != null)
        {
            table.CopyTextToClipboard(tsv);
            return;
        }
        string caption = BeMusicSeeker.Properties.Resources.Warning;
        UiDialogResult notification = await dialogService.ShowMessageAsync(
            UiMessageRequest.CreateWarning(BeMusicSeeker.Properties.Resources.Duplicate_merge_candidate_copy_details_none, caption));
        UiDialogRoute.ThrowIfNotShown(notification, "Inspection details copy notification");
    }

    /// <summary>ツールバーの「選択グループを確認」です。表示中でSELECTがオンのグループを確認します。対象が0件なら何もしません。</summary>
    private async void duplicateCandidateVerifyClick(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("duplicate_candidate_verify_selected")
            || (base.DataContext as MainWindowViewModel)?.DisplayedCandidateVerification is not { } workflow)
        {
            return;
        }
        try
        {
            await workflow.VerifySelectedAsync(this);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "duplicateCandidateVerifyClick");
        }
    }

    /// <summary>
    /// ツールバーの「選択グループを整理」です。表示中でSELECTがオンのグループを、確認の後に一括で整理します。対象が0件なら何もしません。
    /// 受付・確認・進捗・結果の案内と失敗の報告はワークフローの管理主体が一度ずつ行い、この部分は呼出しの接続と、想定外の例外の通知だけを担います。
    /// </summary>
    private async void duplicateCandidateOrganizeClick(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("duplicate_candidate_organize_selected")
            || base.DataContext is not MainWindowViewModel { DuplicateMaintenanceWorkflow: { } workflow } viewModel)
        {
            return;
        }
        try
        {
            // 共用の表の操作は、表示中の一覧（重複または分裂配置）の整理へ行く。
            if (viewModel.DisplaysSplitPlacementCandidateList) { await workflow.OrganizeSelectedSplitPlacementGroupsAsync(this); }
            else { await workflow.OrganizeSelectedGroupsAsync(this); }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "duplicateCandidateOrganizeClick");
        }
    }

    /// <summary>
    /// 「高速化のための簡易チェック」（サイズと更新日時が同じファイルは読まずに同一とみなす）のチェックです。値の保持は管理主体が担い、オンにしたときの案内もそちらが一件出します。
    /// </summary>
    private async void duplicateCandidateQuickCompareClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox
            || (base.DataContext as MainWindowViewModel)?.DisplayedCandidateVerification is not { } workflow)
        {
            return;
        }
        try
        {
            await workflow.SetQuickCompareAsync(checkBox.IsChecked == true);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "duplicateCandidateQuickCompareClick");
        }
    }

    /// <summary>
    /// 分裂配置の探索条件の行の「再探索」です。入力中の探索条件での探索・適用・一覧の作り直しの手順は <see cref="SplitPlacementSearchWorkflowOwner"/> が持ち、
    /// ここでは呼出しの接続と、想定外の例外の通知だけを行います。
    /// </summary>
    private async void splitPlacementResearchClick(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("split_placement_research")
            || base.DataContext is not MainWindowViewModel { SplitPlacementSearch: { } workflow })
        {
            return;
        }
        try
        {
            await workflow.ResearchAsync(this);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "splitPlacementResearchClick");
        }
    }

    /// <summary>Spaceキーは、選択中の行が属するグループのSELECTを切り替えます。複数行選択ではグループごとに一度です。</summary>
    private void customTableDuplicateCandidates_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None || DuplicateCandidateList == null
            || ShouldBlockStartupUiInteraction("custom_table_duplicate_candidates_space"))
        {
            return;
        }
        e.Handled = true;
        DuplicateCandidateList.ToggleSelectOfRows(GetSelectedDuplicateCandidateRows());
    }

    private void duplicateCandidateSelectVisibleClick(object sender, RoutedEventArgs e)
        => DuplicateCandidateList?.SelectVisible();

    private void duplicateCandidateClearVisibleClick(object sender, RoutedEventArgs e)
        => DuplicateCandidateList?.ClearVisible();

    /// <summary>「優先統合先…」のウィンドウを開き、OKで確定した登録内容を一覧の全グループへ適用します。キャンセルは登録内容もKEEPも変えません。</summary>
    private async void duplicateCandidatePreferredDestinationsClick(object sender, RoutedEventArgs e)
    {
        DuplicateMergeCandidateListOwner owner = DuplicateCandidateList;
        if (owner == null || ShouldBlockStartupUiInteraction("duplicate_candidate_preferred_destinations")) { return; }
        try
        {
            var input = new DuplicatePreferredDestinationDialogViewModel(owner.PreferredDestinations);
            UiWindowDialogResult<IReadOnlyList<string>> result = await dialogService.ShowWindowAsync(
                new UiWindowDialogRequest<DuplicatePreferredDestinationDialog, IReadOnlyList<string>>(
                    () => new DuplicatePreferredDestinationDialog(input, dialogService),
                    _ => input.Capture(),
                    this));
            if (result?.Status is UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser) { return; }
            if (result?.Status != UiDialogStatus.Accepted || result.Value == null)
            {
                throw new InvalidOperationException("Preferred destination window failed: " + result?.Status, result?.Error);
            }
            owner.ApplyPreferredDestinations(result.Value);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "duplicateCandidatePreferredDestinationsClick");
        }
    }
}
