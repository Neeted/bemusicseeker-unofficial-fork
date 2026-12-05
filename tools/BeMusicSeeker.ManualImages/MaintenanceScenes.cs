using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using static BeMusicSeeker.ManualImages.ManualCapture;

namespace BeMusicSeeker.ManualImages;

/// <summary>実メイン画面で導入結果・保留・メンテナンスの見本を撮影します。</summary>
internal static partial class MaintenanceScenes
{
    /// <summary>見本の譜面を用意し、一つのメイン画面で各一覧を順に表示します。</summary>
    internal static void Run(ManualCapture capture)
    {
        DuplicateGroup[] groups = CreateDuplicateGroups();
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
        {
            values.Lang = capture.Culture.Name;
            values.StartupSelectInstallPending = false;
            values.TreeViewWidth = 280;
            capture.ConfigureMainWindowPlacement(values, 1320, 620);
        });
        TestBmsLibrary library = ManualCapture.CreateReadyLibrary(workspace, settings);
        library.ChartPackagesInstalled = new ObservableCollection<ChartPackage>(CreateInstalledPackages());
        library.ChartPackagesPending = CreatePendingPackages();
        library.DuplicateChartGroups = [.. groups];
        DuplicateMergeCandidateListPreparation merge = DuplicateMergeCandidateListOwner.Prepare(
            library, groups, new CandidateSource(groups), CancellationToken.None);
        try
        {
            MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(settings,
                (scope, viewModel, window) => CaptureScenes(capture, scope, viewModel, window, groups, merge, library),
                maintenanceTreeTerminal: new MainWindowMaintenanceTreeTerminal((_, _) => Task.FromResult(true)),
                installTreeTerminal: new MainWindowInstallTreeTerminal((_, _) => Task.FromResult(true)),
                mainChartCellEditTerminal: new MainWindowMainChartCellEditTerminal(
                    (row, property) => row is LibraryChartRow && property == "instl_dst",
                    (_, _) => { }, (_, _, _, _, _) => { }));
        }
        finally { library.RequestShutdown("manual_images"); }
    }

    private static void CaptureScenes(ManualCapture capture, TestWindowPresentationScope scope,
        MainWindowViewModel viewModel, MainWindow window, DuplicateGroup[] groups,
        DuplicateMergeCandidateListPreparation merge, TestBmsLibrary library)
    {
        TreeViewItem installedRoot = Find<TreeViewItem>(window, "newlyInstalledTreeViewItem");
        TreeViewItem pendingRoot = Find<TreeViewItem>(window, "treeViewItemInstallPending");
        TreeViewItem duplicateRoot = Find<TreeViewItem>(window, "treeViewItemSearchDuplicated");
        // 仕切りを上へ寄せ、保留とメンテナンスの項目を同じ撮影範囲に収めます。
        Find<Grid>(window, "gridTreePane").RowDefinitions[0].Height = new GridLength(84);
        ManualCapture.AttachLibraryTrees(viewModel, library);
        capture.ShowMainWindow(scope, window);
        TestUiDispatcherHost.ProcessQueuedPresentation();

        CustomTableView table = Find<CustomTableView>(window, "customTableView");
        ShowRows(viewModel, table, installedRoot, MainViewUpdateMode.NewlyInstalledFolderSelected,
            CustomTableColumnSettings.ViewKind.FULLSCAN, PackageRows(installedRoot, pending: false));
        capture.Save("install-new", window);

        LibraryChartRow[] pendingRows = PackageRows(pendingRoot, pending: true);
        ShowRows(viewModel, table, pendingRoot, MainViewUpdateMode.PendingInstallFolderSelected,
            CustomTableColumnSettings.ViewKind.INSTALL, pendingRows);
        table.SetCurrentValue(CustomTableView.SelectedIndexProperty, 0);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        Require(Find<Border>(window, "pendingInstallOperationBar").IsVisible
            && Find<Button>(window, "pendingInstallEstimateButton").IsEnabled
            && Find<Button>(window, "pendingInstallExecuteButton").IsEnabled
            && Find<Button>(window, "pendingInstallClearButton").IsEnabled
            && table.GetSelectedRowsSnapshot().SingleOrDefault() == pendingRows[0], "保留の行選択と操作バーを表示できません。");
        CapturePending(capture, window, table, pendingRows[0]);
        CaptureAdvancedMenu(capture, scope, window, pendingRoot);

        installedRoot.IsExpanded = false;
        pendingRoot.IsExpanded = false;
        TestUiDispatcherHost.ProcessQueuedPresentation();
        TreeViewItem maintenanceRoot = ItemsControl.ItemsControlFromItemContainer(duplicateRoot) as TreeViewItem
            ?? throw new InvalidOperationException("メンテナンスのツリールートが見つかりません。");
        ShowRows(viewModel, table, ChildWithHeader(maintenanceRoot, Resources.Unregistered_in_lr2_db),
            MainViewUpdateMode.UnregisteredFilterSelected, CustomTableColumnSettings.ViewKind.UNREGISTERED,
            CreateLr2Charts().Select(chart => LibraryChartRow.FromChartFile(chart)).ToArray());
        capture.Save("maintenance-lr2", window);
        ShowRows(viewModel, table, ChildWithHeader(maintenanceRoot, Resources.Search_zero_note),
            MainViewUpdateMode.ZeroNoteFilterSelected, CustomTableColumnSettings.ViewKind.ZERO_NOTE,
            CreateZeroNoteCharts().Select(chart => LibraryChartRow.FromChartFile(chart)).ToArray());
        capture.Save("maintenance-zero", window);
        ShowRows(viewModel, table, Find<TreeViewItem>(window, "treeViewItemChartInfoParseError"),
            MainViewUpdateMode.ChartInfoParseErrorFilterSelected, CustomTableColumnSettings.ViewKind.CHART_INFO_PARSE_ERROR,
            CreateParseErrorCharts(capture.Culture).Select(chart => LibraryChartRow.FromChartFile(chart)).ToArray());
        CaptureWarning(capture, scope, window, table, "maintenance-errors");
        ShowRows(viewModel, table, ChildWithHeader(maintenanceRoot, Resources.Search_garbled),
            MainViewUpdateMode.GarbledFilterSelected, CustomTableColumnSettings.ViewKind.ENCODING,
            CreateEncodingCharts().Select(chart => LibraryChartRow.FromChartFile(chart)).ToArray());
        capture.Save("maintenance-encoding", window);

        duplicateRoot.IsExpanded = true;
        ShowRows(viewModel, table, duplicateRoot, MainViewUpdateMode.DuplicateFilterSelected,
            CustomTableColumnSettings.ViewKind.DUPLICATE,
            groups.SelectMany(group => group.ChartFiles)
                .Where(chart => chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart))
                .Select(chart => LibraryChartRow.FromChartFile(chart)).ToArray());
        TreeViewItem firstGroup = duplicateRoot.ItemContainerGenerator.ContainerFromItem(groups[0]) as TreeViewItem
            ?? throw new InvalidOperationException("重複グループのツリー項目を表示できません。");
        firstGroup.IsExpanded = true;
        TestUiDispatcherHost.ProcessQueuedPresentation();
        capture.Save("maintenance-duplicates", window);
        CaptureMergeCandidates(capture, viewModel, window, duplicateRoot,
            viewModel.MaintenanceTree.DuplicateMergeCandidateListNodeItem, merge, library, groups);

        ShowRows(viewModel, table, Find<TreeViewItem>(window, "treeViewItemFullScanCheck"),
            MainViewUpdateMode.FileMissingFilterSelected, CustomTableColumnSettings.ViewKind.FULLSCAN,
            CreateResourceCharts().Select(chart => LibraryChartRow.FromChartFile(chart)).ToArray());
        CaptureWarning(capture, scope, window, table, "maintenance-resources");
    }

    private static LibraryChartRow[] PackageRows(TreeViewItem root, bool pending)
        => root.Items.OfType<ChartPackage>().SelectMany(package => package.ChartEntries)
            .Select(entry => pending ? LibraryChartRow.FromPackageChartEntry(entry) : LibraryChartRow.FromChartFile(entry.Chart))
            .ToArray();

    private static void ShowRows(MainWindowViewModel viewModel, CustomTableView table, TreeViewItem node,
        MainViewUpdateMode mode, CustomTableColumnSettings.ViewKind kind, LibraryChartRow[] rows)
    {
        node.IsSelected = true;
        node.BringIntoView();
        var columns = new CustomTableColumnSettings(kind);
        // 撮影範囲内に、各画面の判断に使う列を並べます。
        columns.PlaylistSymbols.Visibility = Visibility.Collapsed;
        columns.Title.Width = 150;
        columns.Artist.Width = 105;
        columns.Warning.Width = 221;
        columns.Folder.Width = 120;
        columns.Path.Width = 322;
        columns.Notes.Width = 54;
        columns.MovieHealth.Width = 50;
        columns.Hash.Visibility = Visibility.Collapsed;
        if (kind == CustomTableColumnSettings.ViewKind.INSTALL)
        {
            columns.Warning.Width = 227;
            columns.InstallDst.Width = 197;
            columns.InstallDstTitle.Width = 108;
            columns.Title.Width = 144;
            columns.InstallDstArtist.Width = 112;
            columns.Artist.Width = 104;
            columns.Mode.Visibility = Visibility.Collapsed;
            columns.Folder.Visibility = Visibility.Collapsed;
            columns.Path.Visibility = Visibility.Collapsed;
        }
        else if (kind is CustomTableColumnSettings.ViewKind.FULLSCAN or CustomTableColumnSettings.ViewKind.CHART_INFO_PARSE_ERROR)
        {
            columns.Warning.Width = 159;
            columns.Path.Width = 317;
            columns.InstallDst.Visibility = Visibility.Collapsed;
            columns.InstallDstTitle.Visibility = Visibility.Collapsed;
            columns.InstallDstArtist.Visibility = Visibility.Collapsed;
        }
        else if (kind == CustomTableColumnSettings.ViewKind.DUPLICATE)
        {
            columns.Warning.Width = 140;
            columns.Hash.Width = 232;
            columns.Hash.Visibility = Visibility.Visible;
            columns.BgaHealth.Visibility = Visibility.Collapsed;
            columns.MovieHealth.Visibility = Visibility.Collapsed;
            columns.Mode.Visibility = Visibility.Collapsed;
            columns.Folder.Visibility = Visibility.Collapsed;
        }
        viewModel.MainChartList.ApplyRows(new MainChartListRowsApplyRequest
        {
            Rows = rows,
            ColumnsSettings = columns,
            SelectionPolicy = MainChartListSelectionPolicy.Reset,
            Summary = MainChartListSummaryUpdate.NormalRows(rows),
            Stopwatch = Stopwatch.StartNew(),
            OperationContextMode = mode
        });
        TestUiDispatcherHost.ProcessQueuedPresentation();
        table.UpdateLayout();
        Require(node.IsSelected && node.IsVisible && table.IsVisible && rows.Length > 0
            && ReferenceEquals(table.ItemsSource, rows) && table.RowCount == rows.Length,
            $"{mode} のツリー選択と一覧を表示できません。");
        Require(Find<Border>(Window.GetWindow(table), "pendingInstallOperationBar").IsVisible
            == (mode == MainViewUpdateMode.PendingInstallFolderSelected), $"{mode} の保留操作バーの表示が一致しません。");
    }

    private static void CaptureWarning(ManualCapture capture, TestWindowPresentationScope scope, MainWindow window,
        CustomTableView table, string id)
    {
        double x = 0;
        foreach (CustomTableColumn column in table.VisibleColumns.Where(column => column.IsVisible))
        {
            if (column.Id == "Warning") { break; }
            x += column.Width;
        }
        CustomTableRowGeometry geometry = table.RowGeometry;
        CustomTableHitTestResult hit = table.HitTestTable(new Point(x + 4, geometry.RowTop(0) + geometry.RowHeight / 2));
        Require(hit.Column?.Id == "Warning" && !string.IsNullOrWhiteSpace(table.ResolveCellToolTip(hit)),
            "警告セルに診断内容を表示できません。");
        ToolTip tooltip = table.CellToolTip;
        scope.TrackToolTip(tooltip);
        try
        {
            table.UpdateCellToolTip(hit);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Require(tooltip.IsOpen && tooltip.IsVisible, "警告のツールチップを表示できません。");
            var background = (FrameworkElement)window.Content;
            Point anchor = table.TranslatePoint(new Point(x, geometry.RowTop(table.RowCount) + 6), background);
            capture.SaveWithPopup(id, window, tooltip, anchor);
        }
        finally { table.UpdateCellToolTip(null); }
    }

    private static void CapturePending(ManualCapture capture, MainWindow window, CustomTableView table, LibraryChartRow row)
    {
        var background = (FrameworkElement)window.Content;
        IReadOnlyList<string> candidates = row.Chart.InstallDestinationSuggestions;
        Require(candidates.Count == 2, "見本の導入先候補が揃いません。");
        for (int column = 0; column < table.VisibleColumns.Count; column++)
        {
            if (table.GetCurrentCellColumn(0)?.Id == "InstallDst") { break; }
            Require(table.HandleKeyDown(Key.Right, ModifierKeys.None), "導入先セルへ移動できません。");
        }
        Require(table.GetCurrentCellColumn(0)?.Id == "InstallDst"
            && table.HandleKeyDown(Key.F2, ModifierKeys.None), "導入先セルを編集できません。");
        try
        {
            TestUiDispatcherHost.ProcessQueuedPresentation();
            TextBox editor = VisualChildren<TextBox>(table).Single(control => control.IsVisible);
            // WPF の実候補は編集中の表と別の表示ツリーに置かれます。
            Border popup = PresentationSource.CurrentSources.Cast<PresentationSource>()
                .Where(source => source.RootVisual is not null)
                .SelectMany(source => VisualChildren<Border>(source.RootVisual))
                .Single(border => border.IsVisible && border.Child is ListBox list
                    && list.Items.OfType<string>().SequenceEqual(candidates));
            Point anchor = editor.TranslatePoint(new Point(0, editor.ActualHeight), background);
            capture.SaveWithPopup("install-pending", window, popup, anchor);
        }
        finally
        {
            table.HandleKeyDown(Key.Escape, ModifierKeys.None);
            table.HandleKeyDown(Key.Escape, ModifierKeys.None);
        }
    }

    private static void CaptureAdvancedMenu(ManualCapture capture, TestWindowPresentationScope scope, MainWindow window, TreeViewItem node)
    {
        ContextMenu menu = node.ContextMenu;
        MenuItem advanced = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Resources.Advanced_features));
        try
        {
            menu.PlacementTarget = node;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            TestUiDispatcherHost.ProcessQueuedPresentation();
            menu.UpdateLayout();
            advanced.ApplyTemplate();
            Popup popup = VisualChildren<Popup>(advanced).Single();
            scope.TrackPopup(popup);
            popup.SetCurrentValue(Popup.PopupAnimationProperty, PopupAnimation.None);
            advanced.IsSubmenuOpen = true;
            TestUiDispatcherHost.ProcessQueuedPresentation();
            var submenu = (FrameworkElement)popup.Child;
            submenu.UpdateLayout();
            Require(menu.IsOpen && popup.IsOpen && advanced.Items.OfType<MenuItem>().Count(item => item.IsVisible) == 3,
                "高度な機能の項目を表示できません。");

            var background = (FrameworkElement)window.Content;
            Point menuAnchor = node.TranslatePoint(new Point(35, 17), background);
            Point submenuAnchor = advanced.TranslatePoint(new Point(0, 0), menu);
            capture.SaveWithPopups("install-advanced", window,
                (menu, menuAnchor), (submenu, new Point(menuAnchor.X + menu.ActualWidth - 1, menuAnchor.Y + submenuAnchor.Y)));
        }
        finally
        {
            advanced.IsSubmenuOpen = false;
            menu.IsOpen = false;
            menu.PlacementTarget = null;
        }
    }

    private static void CaptureMergeCandidates(ManualCapture capture, MainWindowViewModel viewModel, MainWindow window,
        TreeViewItem duplicateRoot, DuplicateMergeCandidateListNode node, DuplicateMergeCandidateListPreparation prepared,
        object library, DuplicateGroup[] groups)
    {
        TreeViewItem item = duplicateRoot.ItemContainerGenerator.ContainerFromItem(node) as TreeViewItem
            ?? throw new InvalidOperationException("統合候補一覧のツリー項目が見つかりません。");
        item.IsSelected = true;
        item.BringIntoView();
        DuplicateMergeCandidateListOwner list = viewModel.DuplicateMergeCandidateList;
        list.ColumnsSettings.Status.Width = 241;
        list.ColumnsSettings.Path.Width = 267;
        list.ColumnsSettings.Folder.Width = 169;
        list.ColumnsSettings.Title.Width = 135;
        list.ColumnsSettings.Artist.Width = 102;
        list.AttachLibrary(library);
        list.SetTreeSelected(true);
        try
        {
            Require(list.Adopt(prepared), "統合候補を表示用の一覧に採用できません。");
            list.WriteVerifications([
                new(groups[0], new DuplicateMergeVerificationResult(DuplicateMergeVerificationStage.Safe, [],
                    Comparisons: new DuplicateMergeComparisonSummary(0, 16, 0))),
                new(groups[1], new DuplicateMergeVerificationResult(DuplicateMergeVerificationStage.Caution,
                    [new(DuplicateMergeVerificationReasonKind.ContentConflict, [new(groups[1].Folders[1], "lead.wav")])]))
            ]);
            Require(list.ToggleSelect(list.RowSet.GetFirstRowOfGroup(0)), "統合候補の選択を設定できません。");
            TestUiDispatcherHost.ProcessQueuedPresentation();
            CustomTableView table = Find<CustomTableView>(window, "customTableDuplicateCandidates");
            Require(item.IsSelected && table.IsVisible && table.RowCount == groups.Sum(group => group.Folders.Count)
                && list.VisibleGroupCount == groups.Length && list.SelectedGroupCount == 1
                && !Find<Border>(window, "pendingInstallOperationBar").IsVisible,
                "統合候補のグループとフォルダを表示できません。");
            capture.Save("maintenance-merge", window);
        }
        finally
        {
            list.SetTreeSelected(false);
            list.AttachLibrary(null);
        }
    }

    private static TreeViewItem ChildWithHeader(TreeViewItem parent, string header)
        => parent.Items.OfType<TreeViewItem>().Single(item => Equals(item.Header, header));

}
