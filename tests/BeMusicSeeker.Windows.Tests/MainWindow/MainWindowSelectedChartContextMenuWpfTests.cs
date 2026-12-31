using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using NLog;
using NLog.Config;
using NLog.Targets;
using Ribbit.Logging;

namespace BeMusicSeeker.Tests;


/// <remarks>行能力の条件網羅はPlaylistViewPipelineTestsへ分担し、この境界はcompiledメニューの実イベント配送・右クリックと選択の区別・実ファイル存在・受付時刻を検査します。関連文書のasync void入口の非適用分岐だけは既存のconsumer Taskを直接回収します。</remarks>
[TestClass]
[TestCategory("Windows.Shell")]
// 実MainWindowはApplication.ResourcesのVMとcompiledメニューを共有するため、所有Windowの解放まで並列化しません。
[DoNotParallelize]
public sealed class MainWindowSelectedChartContextMenuWpfTests
{
    /// <summary>実Bindingの副選択移動と同じ元集合の行差替え後もcompiled削除・移動へ元の二譜面だけを渡し、明示Reset・別区分・別元集合では旧添字の選択を解除します。</summary>
    [TestMethod]
    public void ChartReorderAndRowsReplacement_CompiledMutationRequestsKeepSelectedCharts()
    {
        SelectedChartDeleteRequest? deleted = null;
        SelectedChartMoveRequest? moved = null;
        var mutation = new MainWindowSelectedChartMutationTerminal(
            request => { deleted = request; return Task.FromResult(SelectedChartMutationResult.Completed); },
            _ => Task.FromResult(SelectedChartMutationResult.Completed),
            request => { moved = request; return Task.FromResult(SelectedChartMutationResult.Completed); });
        RegularChartListOwnerTestSupport.WithTemporarySongDb(path =>
        {
            MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
                TestSettingsFactory.CreateIsolatedSettings(),
                (scope, viewModel, window) =>
                {
                    using var fixture = new RegularScoreDeliveryTestFixture(path);
                    Assert.IsTrue(fixture.Build());
                    ChartFile[] charts = fixture.Library.CaptureNormalLibraryChartSnapshot().BmsRows.ToArray();
                    foreach (ChartFile chart in charts) { File.WriteAllText(chart.Path, "#TITLE selection\n"); }
                    window.Width = 1000d;
                    window.Height = 700d;
                    MainWindowPresentationTestHarness.ShowCompiledContent(scope, viewModel, window);
                    var table = (CustomTableView)window.FindName("customTableView");
                    var columns = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD);
                    void ApplyRows(MainChartListSelectionPolicy policy = MainChartListSelectionPolicy.Preserve)
                        => viewModel.MainChartList.ApplyRows(new()
                        {
                            Rows = fixture.View,
                            ColumnsSettings = columns,
                            SelectionPolicy = policy,
                            Summary = MainChartListSummaryUpdate.NormalCounts(3, 1),
                            Stopwatch = System.Diagnostics.Stopwatch.StartNew(),
                            OperationContextMode = MainViewUpdateMode.FolderFilterSelected
                        });
                    ApplyRows();
                    Assert.AreSame(fixture.View, table.ItemsSource, "compiled ItemsSource Bindingで同じ仮想一覧を表示します。");
                    table.SelectedIndex = 1;
                    table.HandleKeyDown(System.Windows.Input.Key.Up, System.Windows.Input.ModifierKeys.Shift);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(fixture.ChangeRankingsAsync((2, 40)), "compiled selection ranking worker");
                    Task delivery = fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
                    Task<ScheduledScoreOperation> next = fixture.Scheduler.NextAsync();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(next, "compiled selection callback");
                    ScheduledScoreOperation operation = next.GetAwaiter().GetResult();
                    operation.Run();
                    operation.Complete();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(delivery, "compiled selection completion");
                    Assert.AreEqual(0, table.SelectedIndex);
                    CollectionAssert.AreEqual(new[] { charts[0].Token, charts[2].Token },
                        table.GetSelectedRowsSnapshot().Cast<LibraryChartRow>().Select(row => row.Chart.Token).ToArray());

                    // 専用一覧の詳細依存更新などに必要な再構築と同じ、選択維持policyの差替えを通します。
                    Assert.IsTrue(fixture.Build());
                    ApplyRows();
                    Assert.AreEqual(0, viewModel.MainChartList.SelectedIndex);
                    var menu = (ContextMenu)window.FindResource("tableContextMenu");
                    menu.PlacementTarget = table;
                    MenuItem delete = FindMenuItem(menu, "tableContextMenuItemMoveToRecycleBin");
                    Assert.IsTrue(RaiseMenuClick(delete).Handled);
                    Assert.IsNotNull(deleted);
                    CollectionAssert.AreEqual(new[] { charts[0].Token, charts[2].Token }, deleted.SelectedTargets.Select(target => target.Chart.Token).ToArray());
                    MenuItem moveGroup = FindMenuItem(menu, "tableContextMenuItemMoveFile");
                    const string destination = @"C:\selection-destination";
                    viewModel.LibraryFolderTree.BMSParentFolderList.Add(destination);
                    moveGroup.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, moveGroup));
                    MenuItem moveItem = moveGroup.Items.OfType<MenuItem>().Single(item => Equals(item.Header, destination));
                    Assert.IsTrue(RaiseMoveMouseEvent(moveItem, UIElement.PreviewMouseLeftButtonUpEvent).Handled);
                    Assert.IsNotNull(moved);
                    Assert.AreEqual(destination, moved.NewParentDirectory);
                    CollectionAssert.AreEqual(new[] { charts[0].Token, charts[2].Token }, moved.Targets.Select(target => target.Chart.Token).ToArray());
                    table.HandleKeyDown(System.Windows.Input.Key.Down, System.Windows.Input.ModifierKeys.Shift);
                    CollectionAssert.AreEqual(new[] { charts[1].Token, charts[2].Token },
                        table.GetSelectedRowsSnapshot().Cast<LibraryChartRow>().Select(row => row.Chart.Token).ToArray());

                    Assert.IsTrue(fixture.Build());
                    ApplyRows(MainChartListSelectionPolicy.Reset);
                    Assert.AreEqual(-1, table.SelectedIndex);
                    Assert.AreEqual(0, table.GetSelectedRowsSnapshot().Count);

                    void SelectFirstTwoRows()
                    {
                        table.SelectedIndex = 1;
                        table.HandleKeyDown(System.Windows.Input.Key.Up, System.Windows.Input.ModifierKeys.Shift);
                        Assert.AreEqual(2, table.GetSelectedRowsSnapshot().Count);
                        Assert.AreEqual(0, table.SelectedIndex);
                    }
                    void AssertSelectionCleared()
                    {
                        Assert.AreEqual(0, table.GetSelectedRowsSnapshot().Count, "別元集合の同じ添字を新しい選択として採用しません。");
                        Assert.AreEqual(-1, table.SelectedIndex);
                        Assert.AreEqual(-1, viewModel.MainChartList.SelectedIndex);
                    }
                    SelectFirstTwoRows();
                    Assert.IsTrue(fixture.Build(subset: true));
                    ApplyRows();
                    AssertSelectionCleared();

                    void BuildSubsetContext(string context)
                    {
                        Assert.IsTrue(fixture.Owner.TryApplyVirtualChartSubset(new()
                        {
                            Library = fixture.Library,
                            SourceCharts = charts,
                            SourceProjectionMode = ChartListSourceProjectionMode.OwnerBacked,
                            SubsetName = "selection_context",
                            SelectionContext = context,
                            TreeMode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                            ModeFilter = ChartModeFilter.All,
                            SortColumnName = nameof(LibraryChartRow.Title),
                            SortDirection = ListSortDirection.Ascending,
                            ColumnSelection = new(columns, false, 0, MainViewUpdateMode.FullScanAllChartsFilterSelected,
                                Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                            Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                            Stopwatch = System.Diagnostics.Stopwatch.StartNew()
                        }).WasCommitted);
                    }
                    BuildSubsetContext("group A");
                    ApplyRows();
                    SelectFirstTwoRows();
                    BuildSubsetContext("group B");
                    ApplyRows();
                    AssertSelectionCleared();
                    // Reset後の復元を誤って有効化しない保証も、専用一覧側のBindingで確認します。
                    SelectFirstTwoRows();
                    BuildSubsetContext("group B");
                    ApplyRows(MainChartListSelectionPolicy.Reset);
                    AssertSelectionCleared();
                },
                selectedChartContextMenuTerminals: CreateTerminals(mutation: mutation));
        });
    }

    /// <summary>選択がないと右クリック行のBMS操作を表示し、bmson選択があると右クリックBMS行で選択を置き換えずBMS専用操作を隠します。</summary>
    [TestMethod]
    public void CompiledTableContextMenuState_UsesRowFallbackAndPreservesSelectedBmson()
    {
        MainWindowSelectedChartContextMenuTerminals terminals = CreateTerminals();
        LibraryChartRow bmsRow = CreateChartRow(ChartFileKind.Bms, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", @"C:\wave6e-state\row.bms");
        LibraryChartRow bmsonRow = CreateChartRow(ChartFileKind.Bmson, "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB", @"C:\wave6e-state\row.bmson");

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { bmsRow, bmsonRow };
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                FrameworkElement placementTarget = new() { DataContext = bmsRow };
                menu.PlacementTarget = placementTarget;

                table.SelectRowsByPredicate(_ => false);
                OpenContextMenu(menu);

                MenuItem fixEncoding = FindMenuItem(menu, "tableContextMenuItemFixEncoding");
                Assert.AreEqual(Visibility.Visible, fixEncoding.Visibility);
                Assert.AreEqual(Visibility.Visible, FindMenuItem(menu, "tableContextMenuItemFullScanCheck").Visibility);
                Assert.AreEqual(Visibility.Visible, FindMenuItem(menu, "tableContextMenuItemRegisterScore").Visibility, "選択がなければ右クリックしたBMS行1件で開く。");

                table.SelectRowsByPredicate(row => ReferenceEquals(row, bmsonRow));
                OpenContextMenu(menu);

                Assert.AreEqual(Visibility.Collapsed, fixEncoding.Visibility);
                Assert.AreEqual(Visibility.Collapsed, FindMenuItem(menu, "tableContextMenuItemRegisterScore").Visibility);
            },
            selectedChartContextMenuTerminals: terminals);
    }

    /// <summary>compiled音声変換Clickはbmsonと混在選択を行順・同じ譜面で配送し、保留行と実ファイル欠損では表示または実行を抑止します。</summary>
    [TestMethod]
    public void CompiledAudioConversionMenu_AllowsBmsonAndMixedOrderButRejectsPendingAndMissingFiles()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(migrationWorkspace.RootDirectory, nameof(MainWindowSelectedChartContextMenuWpfTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string bmsonPath = Path.Combine(root, "first.bmson");
            string bmsPath = Path.Combine(root, "second.bms");
            File.WriteAllText(bmsonPath, "{\"info\":{\"title\":\"First\",\"init_bpm\":120},\"sound_channels\":[]}");
            File.WriteAllText(bmsPath, "#TITLE Second\n#BPM 120\n");
            LibraryChartRow bmsonRow = CreateChartRow(ChartFileKind.Bmson, new string('b', 32), bmsonPath);
            LibraryChartRow bmsRow = CreateChartRow(ChartFileKind.Bms, new string('c', 32), bmsPath);
            var pendingBmsonRow = LibraryChartRow.FromPackageChartEntry(PackageChartEntry.FromChart(bmsonRow.Chart));
            var pendingBmsRow = LibraryChartRow.FromPackageChartEntry(PackageChartEntry.FromChart(bmsRow.Chart));
            LibraryChartRow missingRow = CreateChartRow(ChartFileKind.Bmson, new string('d', 32), Path.Combine(root, "missing.bmson"));
            var calls = new List<SelectedChartAudioConversionRequest>();
            MainWindowSelectedChartAudioConversionTerminal audio = new(
                (request, _) =>
                {
                    calls.Add(request);
                    return Task.FromResult(SelectedChartAudioConversionResult.Empty);
                });

            MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
                TestSettingsFactory.CreateIsolatedSettings(),
                (viewModel, window) =>
                {
                    var table = (CustomTableView)window.FindName("customTableView");
                    var menu = (ContextMenu)window.FindResource("tableContextMenu");
                    MenuItem convert = FindMenuItem(menu, "tableContextMenuItemConvertToAudioFile");
                    Separator convertSeparator = menu.Items.OfType<Separator>()
                        .Single(item => item.Name == "tableContextMenuSeparatorForConvert");
                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                    table.ItemsSource = new List<object> { bmsonRow, bmsRow };
                    table.SelectRowsByPredicate(row => ReferenceEquals(row, bmsonRow));
                    menu.PlacementTarget = new FrameworkElement { DataContext = bmsonRow };

                    OpenContextMenu(menu);

                    Assert.AreEqual(Visibility.Visible, convert.Visibility);
                    Assert.IsTrue(convert.IsEnabled);
                    Assert.AreEqual(Visibility.Visible, convertSeparator.Visibility);
                    Assert.IsTrue(convertSeparator.IsEnabled);
                    foreach (string name in new[]
                    {
                        "tableContextMenuItemFixEncoding",
                        "tableContextMenuItemRegisterScore",
                        "tableContextMenuItemRenameInvalidExt"
                    })
                    {
                        MenuItem bmsOnly = FindMenuItem(menu, name);
                        Assert.AreEqual(Visibility.Collapsed, bmsOnly.Visibility, name);
                        Assert.IsFalse(bmsOnly.IsEnabled, name);
                    }
                    Assert.IsTrue(RaiseMenuClick(convert).Handled);
                    Assert.AreEqual(1, calls.Count);
                    Assert.AreEqual(1, calls[0].Targets.Count);
                    Assert.AreSame(bmsonRow.Chart, calls[0].Targets[0].Chart);
                    Assert.AreSame(bmsonRow.Chart.Token, calls[0].Targets[0].Chart.Token);

                    table.SelectRowsByPredicate(_ => true);
                    OpenContextMenu(menu);

                    Assert.AreEqual(Visibility.Visible, convert.Visibility);
                    Assert.IsTrue(convert.IsEnabled);
                    Assert.IsTrue(RaiseMenuClick(convert).Handled);
                    Assert.AreEqual(2, calls.Count);
                    CollectionAssert.AreEqual(new[] { bmsonRow.Chart, bmsRow.Chart }, calls[1].Targets.Select(target => target.Chart).ToArray());

                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.PendingInstallFolderSelected);
                    table.ItemsSource = new List<object> { pendingBmsonRow, pendingBmsRow };
                    table.SelectRowsByPredicate(_ => true);
                    menu.PlacementTarget = new FrameworkElement { DataContext = pendingBmsonRow };
                    OpenContextMenu(menu);

                    Assert.AreEqual(Visibility.Collapsed, convert.Visibility);
                    Assert.IsFalse(convert.IsEnabled);
                    Assert.AreEqual(Visibility.Collapsed, convertSeparator.Visibility);
                    Assert.IsFalse(RaiseMenuClick(convert).Handled);
                    Assert.AreEqual(2, calls.Count);

                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                    table.ItemsSource = new List<object> { missingRow };
                    table.SelectRowsByPredicate(_ => true);
                    menu.PlacementTarget = new FrameworkElement { DataContext = missingRow };
                    OpenContextMenu(menu);

                    Assert.IsFalse(convert.IsEnabled);
                    Assert.IsFalse(convertSeparator.IsEnabled);
                    Assert.IsFalse(RaiseMenuClick(convert).Handled);
                    Assert.AreEqual(2, calls.Count);
                },
                selectedChartContextMenuTerminals: CreateTerminals(audio: audio));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>compiled変更・文字コード・資源検査・除外切替・音声変換のClickを対応端末へ対象譜面とscopeを保って配送し、受付後の未完了TaskにもHandledを設定します。</summary>
    [TestMethod]
    public void CompiledChartContextMenuRoutesMutationAndResourceTerminalsWithExactTargets()
    {
        TaskCompletionSource<SelectedChartMutationResult> renameCompletion = NewCompletion<SelectedChartMutationResult>();
        TaskCompletionSource<SelectedChartMutationResult> deleteCompletion = NewCompletion<SelectedChartMutationResult>();
        TaskCompletionSource<SelectedChartResourceHealthWorkflowResult> encodingCompletion = NewCompletion<SelectedChartResourceHealthWorkflowResult>();
        Task encodingTerminal = Task.CompletedTask;
        TaskCompletionSource<SelectedChartResourceHealthWorkflowResult> rescanCompletion = NewCompletion<SelectedChartResourceHealthWorkflowResult>();
        TaskCompletionSource<SelectedChartAudioConversionResult> audioCompletion = NewCompletion<SelectedChartAudioConversionResult>();
        SelectedInvalidExtensionRenameRequest? renameRequest = null;
        SelectedChartDeleteRequest? deleteRequest = null;
        SelectedChartEncodingRequest? encodingRequest = null;
        ChartResourceHealthRequest? rescanRequest = null;
        ChartResourceHealthRequest? ignoredRequest = null;
        ChartResourceHealthRequest? unignoredRequest = null;
        SelectedChartAudioConversionRequest? audioRequest = null;
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC", typeof(MainWindow).Assembly.Location);

        MainWindowSelectedChartMutationTerminal mutation = new(
            request =>
            {
                deleteRequest = request;
                return deleteCompletion.Task;
            },
            request =>
            {
                renameRequest = request;
                return renameCompletion.Task;
            },
            _ => Task.FromResult(SelectedChartMutationResult.Completed));
        MainWindowSelectedChartEncodingTerminal encodingTerminalSink = new(
            request =>
            {
                encodingRequest = request;
                return encodingCompletion.Task;
            });
        MainWindowSelectedChartResourceHealthTerminal resourceHealth = new(
            request =>
            {
                rescanRequest = request;
                return rescanCompletion.Task;
            },
            (request, unset) =>
            {
                if (unset)
                {
                    unignoredRequest = request;
                }
                else
                {
                    ignoredRequest = request;
                }
                return SelectedChartResourceHealthWorkflowResult.Completed;
            });
        MainWindowSelectedChartAudioConversionTerminal audio = new(
            (request, _) =>
            {
                audioRequest = request;
                return audioCompletion.Task;
            });

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                try
                {

                    var table = (CustomTableView)window.FindName("customTableView");
                    table.ItemsSource = new List<object> { row };
                    table.SelectRowsByPredicate(_ => true);
                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                    var menu = (ContextMenu)window.FindResource("tableContextMenu");
                    menu.PlacementTarget = new FrameworkElement { DataContext = row };

                    MenuItem rename = FindMenuItem(menu, "tableContextMenuItemRenameInvalidExt");
                    RoutedEventArgs renameArgs = RaiseMenuClick(rename);
                    Assert.IsTrue(renameArgs.Handled);
                    Assert.IsFalse(renameCompletion.Task.IsCompleted);
                    Assert.AreEqual(1, renameRequest!.Targets.Count);
                    Assert.AreSame(row.Chart, renameRequest!.Targets[0].Chart);
                    Assert.IsFalse(renameRequest!.IsPendingSelected);
                    renameCompletion.SetResult(SelectedChartMutationResult.Completed);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(renameCompletion.Task, "selected-chart-terminal-delegate");

                    MenuItem recycle = FindMenuItem(menu, "tableContextMenuItemMoveToRecycleBin");
                    Assert.AreEqual(Resources.Move_to_recycle, recycle.Header);
                    RoutedEventArgs deleteArgs = RaiseMenuClick(recycle);
                    Assert.IsTrue(deleteArgs.Handled);
                    Assert.IsFalse(deleteCompletion.Task.IsCompleted);
                    Assert.AreEqual(MainViewOperationSection.Library, deleteRequest!.Section);
                    Assert.IsTrue(deleteRequest!.SendToRecycleBin);
                    Assert.AreEqual(1, deleteRequest!.SelectedTargets.Count);
                    Assert.AreSame(row.Chart, deleteRequest!.SelectedTargets[0].Chart);
                    Assert.AreSame(row.Chart, deleteRequest!.ContextTarget.Chart);
                    deleteCompletion.SetResult(SelectedChartMutationResult.Completed);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(deleteCompletion.Task, "selected-chart-terminal-delegate");

                    MenuItem encoding = FindMenuItem(menu, "tableContextMenuItemFixEncoding").Items.OfType<MenuItem>().First();
                    RoutedEventArgs? encodingArgs = null;
                    encodingTerminal = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => encodingArgs = RaiseMenuClick(encoding));
                    Assert.IsFalse(encodingTerminal.IsCompleted);
                    Assert.AreEqual("shift_jis", encodingRequest!.Encoding);
                    Assert.IsFalse(encodingRequest!.Redetect);
                    Assert.AreEqual(1, encodingRequest!.Charts.Count);
                    Assert.AreSame(row.Chart.Token, encodingRequest!.Charts[0].Token);
                    encodingCompletion.SetResult(SelectedChartResourceHealthWorkflowResult.Completed);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(encodingTerminal, "encoding event terminal");
                    Assert.IsTrue(encodingArgs!.Handled);

                    // 末尾の文字コード再判定の項目は、文字コード操作の端末へ再判定の要求を一回だけ届ける。
                    MenuItem redetect = FindMenuItem(menu, "tableContextMenuItemFixEncoding").Items.OfType<MenuItem>().Last();
                    Assert.AreEqual(Resources.Redetect_encoding, redetect.Header);
                    encodingRequest = null;
                    TaskCompletionSource<SelectedChartResourceHealthWorkflowResult> redetectCompletion = NewCompletion<SelectedChartResourceHealthWorkflowResult>();
                    encodingCompletion = redetectCompletion;
                    RoutedEventArgs? redetectArgs = null;
                    Task redetectTerminal = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => redetectArgs = RaiseMenuClick(redetect));
                    Assert.IsFalse(redetectTerminal.IsCompleted);
                    Assert.IsTrue(encodingRequest!.Redetect);
                    Assert.AreEqual(string.Empty, encodingRequest!.Encoding);
                    Assert.AreEqual(1, encodingRequest!.Charts.Count);
                    Assert.AreSame(row.Chart.Token, encodingRequest!.Charts[0].Token);
                    redetectCompletion.SetResult(SelectedChartResourceHealthWorkflowResult.Completed);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(redetectTerminal, "redetect event terminal");
                    Assert.IsTrue(redetectArgs!.Handled);

                    MenuItem rescan = FindMenuItem(menu, "tableContextMenuItemFullScanCheck").Items
                        .OfType<MenuItem>()
                        .First(item => item.Name == "tableContextMenuItemFullScanCheckSelectedCharts");
                    RoutedEventArgs rescanArgs = RaiseMenuClick(rescan);
                    Assert.IsTrue(rescanArgs.Handled);
                    Assert.IsFalse(rescanCompletion.Task.IsCompleted);
                    Assert.AreEqual(1, rescanRequest!.Charts.Count);
                    Assert.AreSame(row.Chart, rescanRequest!.Charts[0]);
                    rescanCompletion.SetResult(SelectedChartResourceHealthWorkflowResult.Completed);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(rescanCompletion.Task, "selected-chart-terminal-delegate");

                    RoutedEventArgs ignoreArgs = RaiseMenuClick(FindMenuItem(menu, "tableContextMenuItemIgnoreFileScanCheck"));
                    Assert.IsTrue(ignoreArgs.Handled);
                    Assert.AreEqual(1, ignoredRequest!.Charts.Count);
                    Assert.AreSame(row.Chart, ignoredRequest!.Charts[0]);

                    RoutedEventArgs unignoreArgs = RaiseMenuClick(FindMenuItem(menu, "tableContextMenuItemNotIgnoreFileScanCheck"));
                    Assert.IsTrue(unignoreArgs.Handled);
                    Assert.AreEqual(1, unignoredRequest!.Charts.Count);
                    Assert.AreSame(row.Chart, unignoredRequest!.Charts[0]);

                    RoutedEventArgs audioArgs = RaiseMenuClick(FindMenuItem(menu, "tableContextMenuItemConvertToAudioFile"));
                    Assert.IsTrue(audioArgs.Handled);
                    Assert.IsFalse(audioCompletion.Task.IsCompleted);
                    Assert.AreEqual(1, audioRequest!.Targets.Count);
                    Assert.AreSame(row.Chart, audioRequest!.Targets[0].Chart);
                    audioCompletion.SetResult(SelectedChartAudioConversionResult.Empty);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(audioCompletion.Task, "selected-chart-terminal-delegate");
                }
                finally
                {
                    renameCompletion.TrySetResult(SelectedChartMutationResult.Completed);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(renameCompletion.Task, "compiled-finally-delegate");
                    deleteCompletion.TrySetResult(SelectedChartMutationResult.Completed);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(deleteCompletion.Task, "compiled-finally-delegate");
                    encodingCompletion.TrySetResult(SelectedChartResourceHealthWorkflowResult.Completed);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(encodingTerminal, "encoding finally terminal");
                    rescanCompletion.TrySetResult(SelectedChartResourceHealthWorkflowResult.Completed);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(rescanCompletion.Task, "compiled-finally-delegate");
                    audioCompletion.TrySetResult(SelectedChartAudioConversionResult.Empty);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(audioCompletion.Task, "compiled-finally-delegate");
                }

            },
            selectedChartContextMenuTerminals: CreateTerminals(
                mutation: mutation,
                resourceHealth: resourceHealth,
                encoding: encodingTerminalSink,
                audio: audio));
    }

    /// <summary>解析失敗のcompiled削除ClickはMD5を正規化して渡し、受付成立時点でHandledを設定して処理結果の完了を待たず受付を確定します。処理結果が失敗の場合は、MainWindowの操作失敗の通知をプレイリストの窓口へ、予期しない失敗の本文・Error見出し・Handアイコン・MainWindowのOwnerで一度だけ渡します。</summary>
    [TestMethod]
    public void CompiledParseFailureContextMenuNormalizesRequestAndHandlesOnlyAfterAcceptance()
    {
        Task<ChartInfoParseFailureRemovalAcceptance> acceptance = Task.FromResult(new ChartInfoParseFailureRemovalAcceptance(accepted: true));
        TaskCompletionSource<ChartInfoParseFailureRemovalResult> completion = NewCompletion<ChartInfoParseFailureRemovalResult>();
        ChartInfoParseFailureRemovalRequest? request = null;
        var playlistDialogs = new RecordingRootDialogService();
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, "DDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDD", @"C:\wave6e-parse\chart.bms");
        MainWindowChartInfoParseFailureRemovalTerminal parseTerminal = new(
            capturedRequest =>
            {
                request = capturedRequest;
                return new ChartInfoParseFailureRemovalOperation(acceptance, completion.Task);
            });

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                try
                {

                    var table = (CustomTableView)window.FindName("customTableView");
                    table.ItemsSource = new List<object> { row };
                    table.SelectRowsByPredicate(_ => true);
                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.ChartInfoParseErrorFilterSelected);
                    var menu = (ContextMenu)window.FindResource("tableContextMenu");
                    menu.PlacementTarget = new FrameworkElement { DataContext = row };
                    RoutedEventArgs args = RaiseMenuClick(FindMenuItem(menu, "tableContextMenuItemRemoveChartInfoParseFailure"));

                    Assert.IsTrue(args.Handled);
                    CollectionAssert.AreEqual(
                        new[] { "dddddddddddddddddddddddddddddddd" },
                        request!.Md5s.ToArray());
                    Assert.IsFalse(completion.Task.IsCompleted);

                    completion.SetResult(ChartInfoParseFailureRemovalResult.Failed(
                        new InvalidOperationException("parse failure"),
                        accepted: true));
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(completion.Task, "parse-failure-terminal-delegate");
                    TestUiDispatcherHost.ProcessQueuedBackground();

                    Assert.AreEqual(1, playlistDialogs.MessageRequests.Count);
                    Assert.AreEqual(0, playlistDialogs.ConfirmationCount);
                    UiMessageRequest notification = playlistDialogs.MessageRequests[0];
                    Assert.AreEqual(Resources.Msg_error_unexpected, notification.MessageBoxText);
                    Assert.AreEqual(Resources.Error, notification.Caption);
                    Assert.AreEqual(MessageBoxImage.Hand, notification.Icon);
                    Assert.AreSame(window, notification.Owner);
                }
                finally
                {
                    completion.TrySetResult(ChartInfoParseFailureRemovalResult.Rejected);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(completion.Task, "parse-failure-finally-delegate");
                }

            },
            selectedChartContextMenuTerminals: CreateTerminals(chartInfoParseFailureRemoval: parseTerminal),
            playlistWorkspaceDialogService: playlistDialogs);
    }

    /// <summary>
    /// 右クリックの選択の再スキャンは、受付後に未完了でHandledを立て、端末の結果を待つ。処理の失敗だけを操作失敗として一回報告し、
    /// 使用中・取消・未開始・完了では報告しない。使用中を汎用の失敗として二重に表示する、失敗を握りつぶす、取消を失敗として表示する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void CompiledSelectedRescanReportsOnlyProcessingFailure()
    {
        var playlistDialogs = new RecordingRootDialogService();
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF", typeof(MainWindow).Assembly.Location);
        var completions = new Queue<TaskCompletionSource<SelectedChartResourceHealthWorkflowResult>>();
        MainWindowSelectedChartResourceHealthTerminal resourceHealth = new(
            _ => completions.Peek().Task,
            (_, _) => SelectedChartResourceHealthWorkflowResult.Completed);

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { row };
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };
                MenuItem rescan = FindMenuItem(menu, "tableContextMenuItemFullScanCheck").Items
                    .OfType<MenuItem>()
                    .First(item => item.Name == "tableContextMenuItemFullScanCheckSelectedCharts");
                var failure = new InvalidOperationException("selected rescan failed");
                (SelectedChartResourceHealthWorkflowResult Result, int ExpectedMessages)[] cases =
                [
                    (SelectedChartResourceHealthWorkflowResult.RejectedBusy, 0),
                    (SelectedChartResourceHealthWorkflowResult.CanceledByLibrary, 0),
                    (SelectedChartResourceHealthWorkflowResult.Completed, 0),
                    (SelectedChartResourceHealthWorkflowResult.Failed(failure), 1)
                ];
                foreach ((SelectedChartResourceHealthWorkflowResult result, int expected) in cases)
                {
                    int before = playlistDialogs.MessageRequests.Count;
                    TaskCompletionSource<SelectedChartResourceHealthWorkflowResult> completion = NewCompletion<SelectedChartResourceHealthWorkflowResult>();
                    completions.Clear();
                    completions.Enqueue(completion);
                    RoutedEventArgs args = RaiseMenuClick(rescan);
                    Assert.IsTrue(args.Handled, "受付後は未完了でもHandledを立てる。");
                    Assert.IsFalse(completion.Task.IsCompleted);
                    Assert.AreEqual(before, playlistDialogs.MessageRequests.Count, "実行の終端までは報告しない。");
                    completion.SetResult(result);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(completion.Task, "selected-rescan-terminal");
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    Assert.AreEqual(expected, playlistDialogs.MessageRequests.Count - before, result.Failure?.Message ?? result.Busy.ToString());
                }
                Assert.AreEqual(Resources.Msg_error_unexpected, playlistDialogs.MessageRequests[^1].MessageBoxText);
            },
            selectedChartContextMenuTerminals: CreateTerminals(resourceHealth: resourceHealth),
            playlistWorkspaceDialogService: playlistDialogs);
    }

    /// <summary>
    /// <c>音源不足</c> を選んだ右クリックメニューは、<c>リソース不足チェック</c> の根を選んだときと同じ表示・有効の状態になる
    /// （リソーススキャンの群、再スキャン、全譜面を再スキャン、無視リストに追加は表示して有効、無視リストから削除は隠す、導入済み場所の修正の可否）。
    /// 追加の押下は選択行を無視要求として届ける。再スキャン（選択・全譜面のどちらでも）の実行中は、再スキャンと全譜面を再スキャンの両方を無効にし、
    /// 無視リストに追加の有効状態は変えない。<c>音源不足</c> だけ無視リストの項目が出ない、導入済み場所の修正の可否が異なる、
    /// 実行中に選択の再スキャンだけ有効のまま残る誤りを検出する。
    /// </summary>
    [TestMethod]
    public void CompiledResourceMenuMatchesResourceMissingRootInWavMissingTree()
    {
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, "ABABABABABABABABABABABABABABABAB", typeof(MainWindow).Assembly.Location);
        ChartResourceHealthRequest? ignoredRequest = null;
        bool rescanRunning = false;
        MainWindowSelectedChartResourceHealthTerminal resourceHealth = new(
            _ => Task.FromResult(SelectedChartResourceHealthWorkflowResult.Completed),
            (request, unset) =>
            {
                if (!unset) { ignoredRequest = request; }
                return SelectedChartResourceHealthWorkflowResult.Completed;
            });
        var maintenanceTree = new MainWindowMaintenanceTreeTerminal((_, _) => Task.FromResult(true));
        var rescanTerminal = new MainWindowMaintenanceRescanTerminal(
            () => Task.FromResult(MaintenanceRescanStartResult.NotStarted),
            () => rescanRunning);

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { row };
                table.SelectRowsByPredicate(_ => true);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };
                string[] names =
                [
                    "tableContextMenuItemFullScanCheck",
                    "tableContextMenuItemFullScanCheckSelectedCharts",
                    "tableContextMenuItemFullScanCheckAllCharts",
                    "tableContextMenuItemIgnoreFileScanCheck",
                    "tableContextMenuItemNotIgnoreFileScanCheck",
                    "tableContextMenuItemFixInstall"
                ];
                Dictionary<string, (Visibility Visibility, bool Enabled)> Capture()
                {
                    OpenContextMenu(menu);
                    return names.ToDictionary(name => name, name =>
                    {
                        MenuItem item = FindMenuItem(menu, name);
                        return (item.Visibility, item.IsEnabled);
                    });
                }
                var root = (TreeViewItem)window.FindName("treeViewItemFullScanCheck");
                var wavMissing = (TreeViewItem)window.FindName("treeViewItemFullScanCheckWavMissing");

                root.IsSelected = true;
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FileMissingFilterSelected);
                Dictionary<string, (Visibility Visibility, bool Enabled)> rootState = Capture();
                root.IsSelected = false;
                wavMissing.IsSelected = true;
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.WavMissingFilterSelected);
                Dictionary<string, (Visibility Visibility, bool Enabled)> wavState = Capture();

                foreach (string name in names)
                {
                    Assert.AreEqual(rootState[name], wavState[name], name + " の状態は根と音源不足で一致する。");
                }
                Assert.AreEqual((Visibility.Visible, true), wavState["tableContextMenuItemFullScanCheck"]);
                Assert.AreEqual((Visibility.Visible, true), wavState["tableContextMenuItemFullScanCheckSelectedCharts"]);
                Assert.AreEqual((Visibility.Visible, true), wavState["tableContextMenuItemFullScanCheckAllCharts"]);
                Assert.AreEqual((Visibility.Visible, true), wavState["tableContextMenuItemIgnoreFileScanCheck"]);
                Assert.AreEqual(Visibility.Collapsed, wavState["tableContextMenuItemNotIgnoreFileScanCheck"].Visibility);
                Assert.IsFalse(wavState["tableContextMenuItemNotIgnoreFileScanCheck"].Enabled);

                Assert.IsTrue(RaiseMenuClick(FindMenuItem(menu, "tableContextMenuItemIgnoreFileScanCheck")).Handled);
                Assert.AreEqual(1, ignoredRequest!.Charts.Count);
                Assert.AreSame(row.Chart, ignoredRequest.Charts[0]);

                rescanRunning = true;
                Dictionary<string, (Visibility Visibility, bool Enabled)> running = Capture();
                Assert.IsFalse(running["tableContextMenuItemFullScanCheckSelectedCharts"].Enabled, "実行中は選択の再スキャンも無効。");
                Assert.IsFalse(running["tableContextMenuItemFullScanCheckAllCharts"].Enabled, "実行中は全譜面の再スキャンも無効。");
                Assert.AreEqual(wavState["tableContextMenuItemIgnoreFileScanCheck"], running["tableContextMenuItemIgnoreFileScanCheck"], "無視の追加は実行中の影響を受けない。");
                rescanRunning = false;
                Dictionary<string, (Visibility Visibility, bool Enabled)> idle = Capture();
                Assert.IsTrue(idle["tableContextMenuItemFullScanCheckSelectedCharts"].Enabled);
                Assert.IsTrue(idle["tableContextMenuItemFullScanCheckAllCharts"].Enabled);
            },
            maintenanceRescanTerminal: rescanTerminal,
            maintenanceTreeTerminal: maintenanceTree,
            selectedChartContextMenuTerminals: CreateTerminals(resourceHealth: resourceHealth));
    }

    /// <summary>解析失敗削除の受付拒否と受付未完了ではClickをHandledへ変更せず、処理Taskの存在だけで受付成功へ転換しません。</summary>
    [TestMethod]
    public void CompiledParseFailureContextMenuRejectsWithoutHandling()
    {
        Task<ChartInfoParseFailureRemovalAcceptance> acceptance = Task.FromResult(new ChartInfoParseFailureRemovalAcceptance(accepted: false));
        TaskCompletionSource<ChartInfoParseFailureRemovalResult> completion = NewCompletion<ChartInfoParseFailureRemovalResult>();
        TaskCompletionSource<ChartInfoParseFailureRemovalAcceptance> pendingAcceptance = NewCompletion<ChartInfoParseFailureRemovalAcceptance>();
        bool holdAcceptance = false;
        int beginCount = 0;
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, "EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE", @"C:\wave6e-parse-reject\chart.bms");
        MainWindowChartInfoParseFailureRemovalTerminal parseTerminal = new(
            _ =>
            {
                beginCount++;
                return new ChartInfoParseFailureRemovalOperation(holdAcceptance ? pendingAcceptance.Task : acceptance, completion.Task);
            });

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                try
                {

                    var table = (CustomTableView)window.FindName("customTableView");
                    table.ItemsSource = new List<object> { row };
                    table.SelectRowsByPredicate(_ => true);
                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.ChartInfoParseErrorFilterSelected);
                    var menu = (ContextMenu)window.FindResource("tableContextMenu");
                    menu.PlacementTarget = new FrameworkElement { DataContext = row };
                    RoutedEventArgs args = RaiseMenuClick(FindMenuItem(menu, "tableContextMenuItemRemoveChartInfoParseFailure"));

                    Assert.IsFalse(args.Handled);
                    Assert.IsFalse(completion.Task.IsCompleted);

                    completion.SetResult(ChartInfoParseFailureRemovalResult.Rejected);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(completion.Task, "parse-failure-terminal-delegate");
                    holdAcceptance = true;
                    RoutedEventArgs pendingArgs = RaiseMenuClick(FindMenuItem(menu, "tableContextMenuItemRemoveChartInfoParseFailure"));
                    Assert.AreEqual(2, beginCount);
                    Assert.IsFalse(pendingAcceptance.Task.IsCompleted);
                    Assert.IsFalse(pendingArgs.Handled, "受付gateを保持中はcompiled handlerもHandledを変更しません。");
                }
                finally
                {
                    pendingAcceptance.TrySetResult(new ChartInfoParseFailureRemovalAcceptance(accepted: false));
                    completion.TrySetResult(ChartInfoParseFailureRemovalResult.Rejected);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(pendingAcceptance.Task, "parse-failure-finally-acceptance");
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(completion.Task, "parse-failure-finally-delegate");
                }

            },
            selectedChartContextMenuTerminals: CreateTerminals(chartInfoParseFailureRemoval: parseTerminal));
    }

    /// <summary>所持・保留・未所持のcompiledメニューは手動順位取得を含まず、閲覧項目の表示・非表示に応じても表示直下の区切りを連続・末尾へ残しません。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void CompiledChartContextMenus_HaveNoManualRankingAndRedundantVisibleSeparators(bool showViewer)
    {
        MainWindowScoreViewerTerminal scoreViewer = new(
            (_, _) => throw new AssertFailedException("メニュー表示の確認では譜面ビューアを起動しません。"));
        // 譜面ビューアの項目は共通判定で決まるため、表示する場合はBMS、表示しない場合はBMSONの行で作る。
        LibraryChartRow owned = CreateChartRow(showViewer ? ChartFileKind.Bms : ChartFileKind.Bmson, "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF", @"C:\context-menu\chart.bms");
        var pending = LibraryChartRow.FromPackageChartEntry(PackageChartEntry.FromChart(owned.Chart));
        PlaylistDetailRow missing = showViewer
            ? CreateMissingPlaylistRow("EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE")
            : CreatePlaylistRow("EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE", ChartFileKind.Bmson, null);
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                foreach ((object? row, MainViewUpdateMode mode, string? resource, bool viewerVisible) in new (object, MainViewUpdateMode, string, bool)[]
                {
                    (owned, MainViewUpdateMode.FolderFilterSelected, "tableContextMenu", showViewer),
                    (pending, MainViewUpdateMode.PendingInstallFolderSelected, "tableContextMenu", showViewer),
                    (missing, MainViewUpdateMode.PlaylistNotOwnedFilterSelected, "tableContextMenuPlaylistMissing", showViewer),
                    (missing, MainViewUpdateMode.PlaylistNotOwnedFilterSelected, "tableContextMenu", false)
                })
                {
                    table.ItemsSource = new List<object> { row };
                    table.SelectRowsByPredicate(_ => true);
                    viewModel.MainChartList.SetOperationContext(mode);
                    var menu = (ContextMenu)window.FindResource(resource);
                    menu.PlacementTarget = new FrameworkElement { DataContext = row };
                    OpenContextMenu(menu);

                    Assert.IsFalse(menu.Items.OfType<MenuItem>().Any(item => item.Name == "tableContextMenuItemUpdateRankingData"));
                    Assert.AreEqual(viewerVisible ? Visibility.Visible : Visibility.Collapsed,
                        FindMenuItem(menu, "tableContextMenuItemRegisterScore").Visibility, resource);
                    Control[] visibleItems = menu.Items.OfType<Control>().Where(item => item.Visibility == Visibility.Visible).ToArray();
                    Assert.IsTrue(visibleItems.Length > 0);
                    Assert.IsFalse(visibleItems[^1] is Separator, resource);
                    for (int index = 1; index < visibleItems.Length; index++)
                    {
                        Assert.IsFalse(visibleItems[index - 1] is Separator && visibleItems[index] is Separator, resource);
                    }
                }
            },
            selectedChartContextMenuTerminals: CreateTerminals(scoreViewer: scoreViewer));
    }

    /// <summary>
    /// 通常譜面と未所持詳細のcompiled閲覧Clickが、それぞれ選択行1件の判定（開く・MD5・パス）を端末へ渡してHandledを設定し、
    /// 通常側では未完了Task中にもHandledが成立することを確認します。判定は本番の実装で、実行部分だけを記録用に差し替えています。
    /// </summary>
    [TestMethod]
    public void CompiledScoreViewerContextMenusDelegateNormalAndMissingSelectionWithHandledTiming()
    {
        TaskCompletionSource<ScoreViewerRegistrationResult> completion = NewCompletion<ScoreViewerRegistrationResult>();
        TaskCompletionSource<object?> called = NewCompletion<object?>();
        var calls = new List<ScoreViewerMenuDecision>();
        MainWindowScoreViewerTerminal scoreViewer = new(
            (decision, _) =>
            {
                calls.Add(decision);
                called.TrySetResult(null);
                return completion.Task;
            });
        LibraryChartRow normalRow = CreateChartRow(ChartFileKind.Bms, "11111111111111111111111111111111", @"C:\wave6e-score\chart.bms");
        PlaylistDetailRow missingRow = CreateMissingPlaylistRow("22222222222222222222222222222222");

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                try
                {

                    var table = (CustomTableView)window.FindName("customTableView");
                    var normalMenu = (ContextMenu)window.FindResource("tableContextMenu");
                    table.ItemsSource = new List<object> { normalRow };
                    table.SelectRowsByPredicate(_ => true);
                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                    normalMenu.PlacementTarget = new FrameworkElement { DataContext = normalRow };
                    OpenContextMenu(normalMenu);

                    MenuItem normalRegister = FindMenuItem(normalMenu, "tableContextMenuItemRegisterScore");
                    Assert.AreEqual(Resources.Open_chart_viewer, normalRegister.Header);
                    Assert.AreEqual(Visibility.Visible, normalRegister.Visibility);
                    Assert.IsTrue(normalRegister.IsEnabled);
                    RoutedEventArgs normalArgs = RaiseMenuClick(normalRegister);
                    Assert.IsTrue(normalArgs.Handled);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(called.Task, "selected-chart-terminal-called");
                    Assert.IsFalse(completion.Task.IsCompleted);
                    Assert.AreEqual(1, calls.Count);
                    Assert.AreEqual(ScoreViewerMenuMode.Open, calls[0].Mode);
                    Assert.AreEqual(normalRow.Chart.Md5, calls[0].Targets.Single().Hash);
                    Assert.AreEqual(normalRow.Chart.Path, calls[0].Targets.Single().Path);
                    completion.SetResult(null!);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(completion.Task, "selected-chart-terminal-delegate");

                    called = NewCompletion<object?>();
                    table.ItemsSource = new List<object> { missingRow };
                    table.SelectRowsByPredicate(_ => true);
                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.PlaylistNotOwnedFilterSelected);
                    var missingMenu = (ContextMenu)window.FindResource("tableContextMenuPlaylistMissing");
                    missingMenu.PlacementTarget = new FrameworkElement { DataContext = missingRow };
                    OpenContextMenu(missingMenu);

                    MenuItem missingRegister = FindMenuItem(missingMenu, "tableContextMenuItemRegisterScore");
                    Assert.AreEqual(Visibility.Visible, missingRegister.Visibility);
                    Assert.IsTrue(missingRegister.IsEnabled);
                    RoutedEventArgs missingArgs = RaiseMenuClick(missingRegister);
                    Assert.IsTrue(missingArgs.Handled);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(called.Task, "selected-chart-terminal-called-missing");
                    Assert.AreEqual(2, calls.Count);
                    Assert.AreEqual(ScoreViewerMenuMode.Open, calls[1].Mode);
                    Assert.AreEqual(missingRow.Chart.Md5, calls[1].Targets.Single().Hash);
                }
                finally
                {
                    completion.TrySetResult(null!);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(completion.Task, "compiled-finally-delegate");
                }

            },
            selectedChartContextMenuTerminals: CreateTerminals(scoreViewer: scoreViewer));
    }

    /// <summary>
    /// 通常の譜面一覧と未所持のプレイリスト項目の実メニューが、本番の共通判定に従って見出し・表示・可否を決め、クリックで判定した対象を端末へ渡すことを確認します。
    /// 代表は、1件ファイルなしは「譜面ビューアで開く」で有効、2件所持は「譜面ビューアに登録する」で有効（登録対象は所持の2件）、2件ファイルなしは非表示です。
    /// 所持と実体のないパスの混在は両行を渡し、パスのない未所持行との混在はパスのある行を渡します。さらに表示後、選択を1件へ変えてからクリックすると、
    /// 表示時の判定を使い回さず、その時点の選択から判定し直した開く操作を渡します。
    /// 件数だけで見出しを決める誤り、実体がないパスを依頼前に除く誤り、表示時の判定をクリックへ使い回す誤りを検出します。
    /// </summary>
    [TestMethod]
    public void ScoreViewerMenu_FollowsTheSharedDecisionAndRedecidesOnClick()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string ownedPathA = Path.Combine(workspace.RootDirectory, "owned-a.bms");
        string ownedPathB = Path.Combine(workspace.RootDirectory, "owned-b.bms");
        File.WriteAllText(ownedPathA, "#TITLE owned a");
        File.WriteAllText(ownedPathB, "#TITLE owned b");
        string missingPath = Path.Combine(workspace.RootDirectory, "missing.bms");
        var clicked = new List<ScoreViewerMenuDecision>();
        TaskCompletionSource<object?> reached = NewCompletion<object?>();
        MainWindowScoreViewerTerminal scoreViewer = new((decision, _) =>
        {
            clicked.Add(decision);
            reached.TrySetResult(null);
            return Task.FromResult<ScoreViewerRegistrationResult>(null!);
        });
        LibraryChartRow normalOwnedA = CreateChartRow(ChartFileKind.Bms, new string('a', 32), ownedPathA);
        LibraryChartRow normalOwnedB = CreateChartRow(ChartFileKind.Bms, new string('b', 32), ownedPathB);
        LibraryChartRow normalMissingA = CreateChartRow(ChartFileKind.Bms, new string('c', 32), missingPath);
        LibraryChartRow normalMissingB = CreateChartRow(ChartFileKind.Bms, new string('d', 32), missingPath);
        PlaylistDetailRow missingA = CreateMissingPlaylistRow(new string('e', 32));
        PlaylistDetailRow missingB = CreateMissingPlaylistRow(new string('f', 32));
        PlaylistDetailRow playlistOwned = CreatePlaylistRow(new string('1', 32), ChartFileKind.Bms, ownedPathA);

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                void Check(
                    string name,
                    string menuResource,
                    MainViewUpdateMode mode,
                    object[] rows,
                    object[] selected,
                    string? expectedHeader,
                    string[] expectedTargetHashes)
                {
                    table.ItemsSource = new List<object>(rows);
                    table.SelectRowsByPredicate(row => selected.Any(candidate => ReferenceEquals(candidate, row)));
                    viewModel.MainChartList.SetOperationContext(mode);
                    var menu = (ContextMenu)window.FindResource(menuResource);
                    menu.PlacementTarget = new FrameworkElement { DataContext = selected[0] };
                    OpenContextMenu(menu);
                    MenuItem item = FindMenuItem(menu, "tableContextMenuItemRegisterScore");
                    bool visible = expectedHeader != null;
                    Assert.AreEqual(visible ? Visibility.Visible : Visibility.Collapsed, item.Visibility, name + "：表示");
                    Assert.AreEqual(visible, item.IsEnabled, name + "：可否（表示するときは常に有効）");
                    if (!visible)
                    {
                        return;
                    }
                    Assert.AreEqual(expectedHeader, item.Header, name + "：見出し");
                    clicked.Clear();
                    reached = NewCompletion<object?>();
                    Assert.IsTrue(RaiseMenuClick(item).Handled);
                    AwaitClicked(name);
                    ScoreViewerMenuDecision decision = clicked.Single();
                    Assert.AreEqual(
                        expectedHeader == Resources.Register_chart_with_viewer ? ScoreViewerMenuMode.Register : ScoreViewerMenuMode.Open,
                        decision.Mode,
                        name + "：クリックで渡す判定");
                    CollectionAssert.AreEqual(expectedTargetHashes, decision.Targets.Select(target => target.Hash).ToArray(), name + "：クリックで渡す対象");
                }

                void AwaitClicked(string name)
                {
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(reached.Task, "score-viewer-click-" + name);
                    Assert.AreEqual(1, clicked.Count, name + "：クリックが端末へ1回渡る。");
                }

                const string normal = "tableContextMenu";
                const string notOwned = "tableContextMenuPlaylistMissing";
                MainViewUpdateMode library = MainViewUpdateMode.FolderFilterSelected;
                MainViewUpdateMode playlistNotOwned = MainViewUpdateMode.PlaylistNotOwnedFilterSelected;
                object[] normalRows = [normalOwnedA, normalOwnedB, normalMissingA, normalMissingB];
                object[] notOwnedRows = [missingA, missingB, playlistOwned];
                Check("通常・1件ファイルなし", normal, library, normalRows, [normalMissingA], Resources.Open_chart_viewer, [new string('c', 32)]);
                Check("通常・2件所持", normal, library, normalRows, [normalOwnedA, normalOwnedB], Resources.Register_chart_with_viewer, [new string('a', 32), new string('b', 32)]);
                Check("通常・2件ファイルなし", normal, library, normalRows, [normalMissingA, normalMissingB], null, []);
                Check("通常・所持とファイルなしの混在", normal, library, normalRows, [normalMissingA, normalOwnedA], Resources.Register_chart_with_viewer, [new string('a', 32), new string('c', 32)]);
                Check("未所持・1件ファイルなし", notOwned, playlistNotOwned, notOwnedRows, [missingA], Resources.Open_chart_viewer, [new string('e', 32)]);
                Check("未所持・2件ファイルなし", notOwned, playlistNotOwned, notOwnedRows, [missingA, missingB], null, []);
                Check("未所持・未所持と所持の混在", notOwned, playlistNotOwned, notOwnedRows, [missingA, playlistOwned], Resources.Register_chart_with_viewer, [new string('1', 32)]);

                // 表示後に選択を1件へ変えてからクリックすると、その時点の選択から判定し直す。
                table.ItemsSource = new List<object>(normalRows);
                table.SelectRowsByPredicate(row => ReferenceEquals(row, normalOwnedA) || ReferenceEquals(row, normalOwnedB));
                viewModel.MainChartList.SetOperationContext(library);
                var staleMenu = (ContextMenu)window.FindResource(normal);
                staleMenu.PlacementTarget = new FrameworkElement { DataContext = normalOwnedA };
                OpenContextMenu(staleMenu);
                MenuItem staleItem = FindMenuItem(staleMenu, "tableContextMenuItemRegisterScore");
                Assert.AreEqual(Resources.Register_chart_with_viewer, staleItem.Header, "前提: 表示時は2件所持の登録。");
                table.SelectRowsByPredicate(row => ReferenceEquals(row, normalMissingA));
                clicked.Clear();
                reached = NewCompletion<object?>();
                Assert.IsTrue(RaiseMenuClick(staleItem).Handled);
                AwaitClicked("選択変更後のクリック");
                Assert.AreEqual(ScoreViewerMenuMode.Open, clicked.Single().Mode, "選択が1件へ変わったので開く操作へ判定し直す。");
                CollectionAssert.AreEqual(new[] { new string('c', 32) }, clicked.Single().Targets.Select(target => target.Hash).ToArray());
            },
            selectedChartContextMenuTerminals: CreateTerminals(scoreViewer: scoreViewer));
    }

    /// <summary>
    /// 利用者由来の文字列を見出しにするメニュー項目（カスタム右クリック操作・関連文書のファイル名・移動先）が、名前の「_」（先頭・途中・連続・末尾）を
    /// アクセスキーとして扱わず、描画された文字列としてそのまま表示することを確認します。
    /// 先頭の「_」が消える・連続が一つになるなど、操作名や宛先の表示が実際と食い違う誤りを検出します。
    /// </summary>
    [TestMethod]
    public void UserDerivedMenuHeaders_ShowUnderscoresLiterally()
    {
        string[] names = ["_lead", "mid_dle", "a__b", "trail_", "__"];
        Settings settings = TestSettingsFactory.CreateIsolatedSettings();
        settings.RightClickActionsJson = RightClickActionSettingsSerializer.Serialize(new RightClickActionSettings(
            [.. names.Select((name, index) => new RightClickWebActionDefinition("web" + index, name, "https://example.test/" + index + "/{sha256}", true, ExternalChartKind.All))], []));
        var owner = new SelectedChartExternalActionWorkflowOwner(_ => false, ExternalShellGatewayPolicy.Current, settingsProvider: () => settings);
        var external = new MainWindowSelectedChartExternalActionsTerminal(owner.CanExecute, owner.Execute,
            _ => false, (_, _) => Task.FromResult(RelatedDocumentQueryReceipt.Unavailable), _ => { },
            owner.CreateResolutionInput, owner.ResolveConfiguredActions, owner.ExecuteConfiguredAction);
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, new string('f', 32), @"C:\Owned\chart.bms");

        MenuHeaderRenderProbe.WithApplicationStyles(() => MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(settings, (scope, viewModel, window) =>
        {
            var table = (CustomTableView)window.FindName("customTableView");
            table.ItemsSource = new List<object> { row };
            table.SelectRowsByPredicate(_ => true);
            viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
            var menu = (ContextMenu)window.FindResource("tableContextMenu");
            menu.PlacementTarget = new FrameworkElement { DataContext = row };
            OpenContextMenu(menu);

            // カスタム右クリック操作：名前と実行対象のTagは元のまま、表示だけが文字列どおりになる。
            MenuItem[] actions = [.. EnumerateMenuItems(menu).Where(item => item.Name.StartsWith("configuredWebAction_", StringComparison.Ordinal))];
            CollectionAssert.AreEqual(names, actions.Select(item => (string)item.Header).ToArray(), "見出しの値は操作名のまま。");
            AssertRendered("カスタム操作", scope, window, [.. actions.Select(item => new MenuItem { Header = item.Header, HeaderTemplate = item.HeaderTemplate })], names);

            // 関連文書：見出しはファイル名。
            MenuItem documents = FindMenuItem(menu, "tableContextMenuItemOpenDocument");
            documents.ItemsSource = names.Select(name => @"C:\docs\" + name + ".txt").ToArray();
            AssertRendered("関連文書", scope, window,
                [.. names.Select((_, index) => MenuHeaderRenderProbe.GenerateContainer(documents, index))],
                [.. names.Select(name => name + ".txt")]);

            // 移動先：compiledメニューの開閉イベントから作る行もパスを文字どおりに描画する。
            MenuItem move = FindMenuItem(menu, "tableContextMenuItemMoveFile");
            string[] destinations = [.. names.Select(name => @"C:\songs\" + name)];
            foreach (string destination in destinations) { viewModel.LibraryFolderTree.BMSParentFolderList.Add(destination); }
            move.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, move));
            MenuItem[] moveItems = [.. move.Items.OfType<MenuItem>().Skip(1)];
            CollectionAssert.AreEqual(destinations, moveItems.Select(item => (string)item.Header).ToArray());
            AssertRendered("移動先", scope, window,
                [.. moveItems.Select(item => new MenuItem { Header = item.Header, HeaderTemplate = item.HeaderTemplate })], destinations);
        }, selectedChartContextMenuTerminals: CreateTerminals(selectedChartExternalActions: external)));
    }

    /// <summary>実メニューを一段ずつ展開し、枝と子のクリック・Enterを一件の宛先として渡します。ピッカーの取消と確定も同じ入口で検査します。</summary>
    [TestMethod]
    public void CompiledMoveMenu_ExpandsOneLevelAndSelectsExactFolderOrPicker()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Directory.CreateDirectory(Path.Combine(workspace.RootDirectory, "songs")).FullName;
        string parent = Directory.CreateDirectory(Path.Combine(root, "_group")).FullName;
        string child = Directory.CreateDirectory(Path.Combine(parent, "a__b")).FullName;
        string chartPath = Path.Combine(root, "source", "chart.bms");
        Directory.CreateDirectory(Path.GetDirectoryName(chartPath) ?? throw new InvalidOperationException());
        File.WriteAllText(chartPath, "#TITLE selected");
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, new string('e', 32), chartPath);
        var dialogs = new RecordingRootDialogService();
        List<SelectedChartMoveRequest> moves = [];
        var terminal = new MainWindowSelectedChartMutationTerminal(
            _ => Task.FromResult(SelectedChartMutationResult.Completed),
            _ => Task.FromResult(SelectedChartMutationResult.Completed),
            request => { moves.Add(request); return Task.FromResult(SelectedChartMutationResult.Completed); });
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
        {
            values.OperationModeLR2DB = false;
            values.StartupSelectInstallPending = false;
        });
        TestBmsFactory.CreateRootSettings([root], settings);
        MenuHeaderRenderProbe.WithApplicationStyles(() => MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(settings, (scope, viewModel, window) =>
        {
            ApplicationDatabaseScope databaseScope = MainWindowViewModelTestFactory.GetComposition(viewModel).DatabaseScope;
            string songDb = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, workspace.RootDirectory);
            TestBmsLibrary library = MainWindowViewModelTestFactory.CreateLibrary(databaseScope, songDb, settings, viewModel);
            library.BmsCharts = [row.Chart];
            _ = library.GetBMSParentFolderListSnapshot();
            ((IStartupLibraryApplicationPort)viewModel).AttachStartupLibrary(library);
            viewModel.LibraryFolderTree.AttachLibrary(library);
            MainWindowPresentationTestHarness.ShowCompiledContent(scope, viewModel, window);
            var table = (CustomTableView)window.FindName("customTableView");
            viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
            table.ItemsSource = new List<object> { row };
            table.SelectedIndex = 0;
            var menu = (ContextMenu)window.FindResource("tableContextMenu");
            menu.PlacementTarget = table;
            menu.Placement = PlacementMode.Bottom;
            menu.Tag = new CustomTableContextMenuContext(row, 0);
            MenuItem moveGroup = FindMenuItem(menu, "tableContextMenuItemMoveFile");
            List<Task> openings = [];
            try
            {
                MenuItem rootItem = OpenMoveMenu();
                Assert.AreEqual(Resources.MoveDestinationPick, ((MenuItem)moveGroup.Items[0]).Header);
                Assert.AreEqual(root, rootItem.Header);
                Assert.IsFalse(rootItem.IsSubmenuOpen);

                AssertMoveSubmenuArrow(rootItem, Visibility.Visible);
                OpenMoveDestinationWithRightKey(rootItem, openings);
                MenuItem parentItem = rootItem.Items.OfType<MenuItem>().Single();
                Assert.AreEqual("_group", parentItem.Header);
                Assert.AreSame(LiteralMenuHeader.Template, parentItem.HeaderTemplate);
                Assert.IsFalse(parentItem.IsSubmenuOpen);
                AssertMoveSubmenuArrow(parentItem, Visibility.Visible);
                Assert.AreEqual(0, moves.Count);
                Assert.IsTrue(parentItem.IsLoaded);

                OpenMoveDestinationWithRightKey(parentItem, openings);
                MenuItem childItem = parentItem.Items.OfType<MenuItem>().Single();
                Assert.AreEqual("a__b", childItem.Header);
                Assert.AreSame(LiteralMenuHeader.Template, childItem.HeaderTemplate);
                AssertMoveSubmenuArrow(childItem, Visibility.Collapsed);
                Assert.IsFalse(SendMoveMenuKey(childItem, Key.Right).Handled);
                Assert.IsFalse(childItem.IsSubmenuOpen, "候補のない行から空の枝を開きません。");
                Assert.AreEqual(0, moves.Count);
                Assert.IsTrue(childItem.IsLoaded);
                Assert.AreSame(row, table.GetSelectedRowsSnapshot().SingleOrDefault(), "選択済み譜面を表示した状態で子をクリックします。");
                Assert.IsTrue(GridRowResolver.TryGetChartOperationTarget(row, viewModel.MainChartList.CurrentOperationContext.SourceScope, out ChartOperationTarget? rowTarget));
                Assert.IsTrue(rowTarget.HasCapability(ChartOperationCapabilities.MoveInLibrary), $"{rowTarget.SourceScope} {rowTarget.Chart.Path}");

                Assert.IsTrue(RaiseMoveMouseEvent(childItem, UIElement.PreviewMouseLeftButtonDownEvent).Handled);
                Assert.IsFalse(childItem.IsSubmenuOpen, "左ボタンの押下は枝を展開しません。");
                MouseButtonEventArgs? released = null;
                Task click = MainWindowEventCompletion.CaptureAsyncEventCompletion(
                    () => released = RaiseMoveMouseEvent(childItem, UIElement.PreviewMouseLeftButtonUpEvent));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(click, "move child click");
                Assert.IsTrue(released?.Handled);
                Assert.AreEqual(1, moves.Count, $"クリック後のメニュー表示={menu.IsOpen}、案内={dialogs.LastMessageText}");
                CollectionAssert.AreEqual(new[] { child }, moves.Select(move => move.NewParentDirectory).ToArray(), "子のクリックで親を実行しません。");
                Assert.IsFalse(menu.IsOpen);

                rootItem = OpenMoveMenu();
                Assert.IsTrue(SendMoveMenuKey(rootItem, Key.Enter).Handled);
                Assert.IsFalse(menu.IsOpen);
                CollectionAssert.AreEqual(new[] { child, root }, moves.Select(move => move.NewParentDirectory).ToArray());

                _ = OpenMoveMenu();
                dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.CancelledByUser));
                Assert.IsTrue(RaiseMenuClick((MenuItem)moveGroup.Items[0]).Handled);
                Assert.AreEqual(2, moves.Count);
                Assert.IsFalse(menu.IsOpen);

                _ = OpenMoveMenu();
                dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.Accepted, [parent]));
                Assert.IsTrue(RaiseMenuClick((MenuItem)moveGroup.Items[0]).Handled);
                CollectionAssert.AreEqual(new[] { child, root, parent }, moves.Select(move => move.NewParentDirectory).ToArray());
                Assert.AreEqual(2, dialogs.FolderRequests.Count);
                Assert.IsTrue(moves.All(move => move.Targets.Single().Chart.Path == chartPath));
            }
            finally
            {
                menu.IsOpen = false;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(Task.WhenAll(openings), "move menu lookahead cleanup");
                TestUiDispatcherHost.ProcessQueuedBackground();
            }

            MenuItem OpenMoveMenu()
            {
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                menu.IsOpen = true;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(moveGroup.IsEnabled);
                Task opened = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => moveGroup.IsSubmenuOpen = true);
                openings.Add(opened);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(opened, "move root rows lookahead");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                return (MenuItem)moveGroup.Items[1];
            }
        }, dialogService: dialogs, playlistWorkspaceDialogService: dialogs,
            selectedChartContextMenuTerminals: CreateTerminals(mutation: terminal)));
    }

    private static void OpenMoveDestinationWithRightKey(MenuItem item, List<Task> openings)
    {
        bool opened = false;
        item.SubmenuOpened += RecordOpening;
        try
        {
            Task completion = MainWindowEventCompletion.CaptureAsyncEventCompletion(() =>
                Assert.IsTrue(SendMoveMenuKey(item, Key.Right).Handled));
            openings.Add(completion);
            TestUiDispatcherHost.AwaitTaskOnDispatcher(completion, "move right expansion");
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.IsTrue(opened, "右キーで対象行の SubmenuOpened が発生します。");
            Assert.IsTrue(item.IsSubmenuOpen);
        }
        finally
        {
            item.SubmenuOpened -= RecordOpening;
        }

        void RecordOpening(object sender, RoutedEventArgs args) => opened |= ReferenceEquals(args.OriginalSource, item);
    }

    private static void AssertMoveSubmenuArrow(MenuItem item, Visibility expected)
    {
        Assert.IsTrue(item.IsLoaded, $"メニュー行を表示します。{item.Header}");
        var arrow = item.Template.FindName("ArrowPanel", item) as FrameworkElement;
        Assert.IsNotNull(arrow, "表示中のテーマの矢印を確認します。");
        Assert.AreEqual(expected, arrow.Visibility, $"メニュー行の矢印状態。{item.Header}");
    }

    /// <summary>ホバーを続けた場合だけ適格な枝の展開・失敗案内が起こり、未判明・空の行は空ポップアップを開かないことを確認します。</summary>
    [TestMethod]
    [DataRow("branch", false, true)]
    [DataRow("branch", false, false)]
    [DataRow("failure", false, false)]
    [DataRow("empty", false, false)]
    [DataRow("branch", true, false)]
    [DataRow("failure", true, false)]
    public void CompiledMoveMenu_HoverRespectsEligibilityAndCurrentIntent(string result, bool leave, bool alreadyKnown)
    {
        const string root = @"C:\songs\root";
        var rootRead = new MoveMenuRead(root);
        var childRead = new MoveMenuRead(Path.Combine(root, "child"));
        var dialogs = new RecordingRootDialogService();
        if (alreadyKnown)
        {
            rootRead.Complete(childRead.Path);
        }
        childRead.Complete();
        WithCompiledMoveMenuLookahead([root], [rootRead, childRead], (menu, opening, calls) =>
        {
            opening.Open();
            rootRead.AssertStarted(root);
            MenuItem item = Destination(menu, root);
            AssertMoveSubmenuArrow(item, alreadyKnown ? Visibility.Visible : Visibility.Collapsed);
            Assert.IsFalse(childRead.Started.Task.IsCompleted);
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int openedCount = 0;
            RoutedEventHandler recordOpening = (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, item))
                {
                    openedCount++;
                    opened.TrySetResult();
                }
            };
            item.SubmenuOpened += recordOpening;
            try
            {
                item.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
                if (!alreadyKnown)
                {
                    WaitForMenuHoverDelay(item);
                    Assert.IsFalse(rootRead.Result.Task.IsCompleted);
                    Assert.AreEqual(0, openedCount, "未判明のままホバーの待ち時間を過ぎても空ポップアップを開きません。");
                    if (leave)
                    {
                        item.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
                    }
                    switch (result)
                    {
                        case "branch": rootRead.Complete(childRead.Path); break;
                        case "failure": rootRead.Fail(); break;
                        case "empty": rootRead.Complete(); break;
                        default: Assert.Fail($"未対応の列挙結果です。{result}"); break;
                    }
                }

                bool shouldOpen = result == "branch" && !leave;
                if (shouldOpen)
                {
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(opened.Task, "ホバーによる移動先の展開");
                }
                opening.AwaitAll();
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.AreEqual(shouldOpen ? 1 : 0, openedCount);
                Assert.AreEqual(shouldOpen, item.IsSubmenuOpen);
                AssertMoveSubmenuArrow(item, result == "branch" ? Visibility.Visible : Visibility.Collapsed);
                if (shouldOpen)
                {
                    AssertMoveSubmenuArrow(Destination(item, "child"), Visibility.Collapsed);
                }
                CollectionAssert.AreEqual(shouldOpen ? new[] { root, childRead.Path } : new[] { root }, calls.ToArray());
                CollectionAssert.AreEqual(result == "failure" && !leave
                    ? new[] { string.Format(Resources.MoveDestinationUnavailable, root) } : Array.Empty<string>(),
                    dialogs.MessageRequests.Select(request => request.MessageBoxText).ToArray());
            }
            finally
            {
                item.SubmenuOpened -= recordOpening;
                item.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
            }
        }, dialogs);
    }

    private static void WaitForMenuHoverDelay(MenuItem item)
    {
        // WPFの通常の展開タイマーより後に、列挙のゲートを解放できる時点を作ります。
        // 空の展開の有無は、入力前に購読した実メニューのイベントで判定します。
        var elapsed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new DispatcherTimer(DispatcherPriority.Background, item.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(SystemParameters.MenuShowDelay)
        };
        timer.Tick += (_, _) => elapsed.TrySetResult();
        timer.Start();
        try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(elapsed.Task, "列挙を止めたままホバーの待ち時間を経過"); }
        finally { timer.Stop(); }
    }

    /// <summary>候補の取得を待つ行も、クリックと Enter で行自身と選択譜面を渡し、取得完了より先にメニューを閉じることを確認します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CompiledMoveMenu_SelectsDestinationWhileLookaheadIsPending(bool useEnter)
    {
        const string root = @"C:\songs\pending_destination";
        var read = new MoveMenuRead(root);
        var moved = new TaskCompletionSource<(SelectedChartMoveRequest Request, string ChartPath)>(TaskCreationOptions.RunContinuationsAsynchronously);
        WithCompiledMoveMenuLookahead([root], [read], (menu, opening, calls) =>
        {
            opening.Open();
            read.AssertStarted(root);
            MenuItem item = Destination(menu, root);
            AssertMoveSubmenuArrow(item, Visibility.Collapsed);
            Assert.IsTrue(item.IsEnabled);
            if (useEnter)
            {
                FocusMoveDestination(item);
                opening.Capture(() => Assert.IsTrue(SendMoveMenuKey(item, Key.Enter).Handled));
            }
            else
            {
                Assert.IsTrue(RaiseMoveMouseEvent(item, UIElement.PreviewMouseLeftButtonDownEvent).Handled);
                Assert.IsFalse(item.IsSubmenuOpen);
                opening.Capture(() => Assert.IsTrue(RaiseMoveMouseEvent(item, UIElement.PreviewMouseLeftButtonUpEvent).Handled));
            }
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(moved.Task, "先読みの完了前に移動要求を受け付ける");
            (SelectedChartMoveRequest? request, string? chartPath) = moved.Task.GetAwaiter().GetResult();
            Assert.AreEqual(root, request.NewParentDirectory);
            Assert.AreEqual(chartPath, request.Targets.Single().Chart.Path);
            Assert.IsFalse(opening.IsOpen);
            Assert.IsFalse(read.Result.Task.IsCompleted);
            CollectionAssert.AreEqual(new[] { root }, calls.ToArray());
        }, moveObserved: (request, chartPath) => moved.TrySetResult((request, chartPath)));
    }

    /// <summary>兄弟を待たず矢印を表示し、開いていない枝には先読みを進めず、待機中の右キーで先頭の実子へ移ることを確認します。</summary>
    [TestMethod]
    public void CompiledMoveMenu_LooksAheadOnlyForVisibleRowsAndHonorsPendingRight()
    {
        string[] roots = [@"C:\songs\first", @"C:\songs\second"];
        MoveMenuRead[] rootReads = roots.Select(path => new MoveMenuRead(path)).ToArray();
        MoveMenuRead[] groupReads = roots.Select(path => new MoveMenuRead(Path.Combine(path, "group"))).ToArray();
        MoveMenuRead[] childReads = groupReads.Select(read => new MoveMenuRead(Path.Combine(read.Path, "child"))).ToArray();
        WithCompiledMoveMenuLookahead(roots, [.. rootReads, .. groupReads, .. childReads], (menu, opening, calls) =>
        {
            opening.Open();
            int branchIndex = FirstMoveMenuRead(rootReads);
            MoveMenuRead branchRead = rootReads[branchIndex];
            MoveMenuRead leafRead = rootReads[1 - branchIndex];
            MoveMenuRead groupRead = groupReads[branchIndex];
            MoveMenuRead childRead = childReads[branchIndex];
            string otherGroup = Path.Combine(branchRead.Path, "other");
            string otherChild = Path.Combine(groupRead.Path, "other");
            MenuItem branchItem = Destination(menu, branchRead.Path);
            MenuItem leafItem = Destination(menu, leafRead.Path);
            branchRead.AssertStarted(branchRead.Path);
            Assert.IsTrue(branchItem.IsEnabled);
            AssertMoveSubmenuArrow(branchItem, Visibility.Collapsed);
            AssertMoveSubmenuArrow(leafItem, Visibility.Collapsed);

            ObserveMoveMenuChange(branchItem, () => branchRead.Complete(groupRead.Path, otherGroup));
            AssertMoveSubmenuArrow(branchItem, Visibility.Visible);
            AssertMoveSubmenuArrow(leafItem, Visibility.Collapsed);
            Assert.IsFalse(branchItem.IsSubmenuOpen);
            Assert.IsFalse(groupRead.Started.Task.IsCompleted, "まだ表示していない孫は調べません。");

            leafRead.Complete();
            opening.AwaitAll();
            FocusMoveDestination(branchItem);
            IInputElement? focusTarget = null;
            KeyboardFocusChangedEventHandler focusRequested = (_, args) => focusTarget = args.NewFocus;
            branchItem.PreviewGotKeyboardFocus += focusRequested;
            try
            {
                opening.Capture(() => Assert.IsTrue(SendMoveMenuKey(branchItem, Key.Right).Handled));
                TestUiDispatcherHost.ProcessQueuedBackground();
            }
            finally
            {
                branchItem.PreviewGotKeyboardFocus -= focusRequested;
            }
            groupRead.AssertStarted(branchRead.Path);
            MenuItem groupItem = Destination(branchItem, "group");
            AssertMoveSubmenuArrow(groupItem, Visibility.Collapsed);
            Assert.AreSame(groupItem, focusTarget, "既知の子へ右キーでフォーカスを要求します。");
            FocusMoveDestination(groupItem);
            Assert.IsTrue(SendMoveMenuKey(groupItem, Key.Right).Handled);
            Assert.IsFalse(groupItem.IsSubmenuOpen);
            Assert.IsFalse(childRead.Started.Task.IsCompleted);

            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            RoutedEventHandler recordOpening = (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, groupItem)) { opened.TrySetResult(); }
            };
            groupItem.SubmenuOpened += recordOpening;
            focusTarget = null;
            groupItem.PreviewGotKeyboardFocus += focusRequested;
            try
            {
                groupRead.Complete(childRead.Path, otherChild);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(opened.Task, "待機中の右キーから枝を展開");
                childRead.AssertStarted(branchRead.Path);
                childRead.Complete();
                opening.AwaitAll();
                TestUiDispatcherHost.ProcessQueuedBackground();
            }
            finally
            {
                groupItem.SubmenuOpened -= recordOpening;
                groupItem.PreviewGotKeyboardFocus -= focusRequested;
            }
            MenuItem childItem = Destination(groupItem, "child");
            Assert.AreSame(childItem, focusTarget, "待機中の右キーから先頭の実子へフォーカスを要求します。");
            AssertMoveSubmenuArrow(childItem, Visibility.Collapsed);
            AssertMoveSubmenuArrow(leafItem, Visibility.Collapsed);
            CollectionAssert.AreEquivalent(
                new[] { branchRead.Path, leafRead.Path, groupRead.Path, childRead.Path, otherGroup, otherChild }, calls.ToArray());
        });
    }

    /// <summary>別行や開き直し後へ古い展開を持ち越さず、継続中の右キーによる列挙失敗だけを一度案内します。</summary>
    [TestMethod]
    public void CompiledMoveMenu_DiscardsOldIntentAndReportsOnlyCurrentExpansionFailure()
    {
        string[] roots = [@"C:\songs\first", @"C:\songs\second"];
        MoveMenuRead[] initialReads = roots.Select(path => new MoveMenuRead(path)).ToArray();
        var closedRead = new MoveMenuRead(roots[0]);
        var closedFailure = new MoveMenuRead(roots[1]);
        var reopenedRead = new MoveMenuRead(roots[0]);
        var passiveFailure = new MoveMenuRead(roots[1]);
        var dialogs = new RecordingRootDialogService();
        WithCompiledMoveMenuLookahead(roots, [.. initialReads, closedRead, closedFailure, reopenedRead, passiveFailure],
            (menu, opening, calls) =>
        {
            opening.Open();
            int branchIndex = FirstMoveMenuRead(initialReads);
            MoveMenuRead branchRead = initialReads[branchIndex];
            MoveMenuRead activeFailure = initialReads[1 - branchIndex];
            string branch = branchRead.Path;
            string failed = activeFailure.Path;
            MenuItem branchItem = Destination(menu, branch);
            MenuItem failedItem = Destination(menu, failed);
            FocusMoveDestination(branchItem);
            Assert.IsTrue(SendMoveMenuKey(branchItem, Key.Right).Handled);
            FocusMoveDestination(failedItem);
            ObserveMoveMenuChange(branchItem, () => branchRead.Complete(Path.Combine(branch, "child")));
            Assert.IsFalse(branchItem.IsSubmenuOpen, "他の行への移動で展開入力が失効します。");
            Assert.AreEqual(0, dialogs.MessageRequests.Count);

            Assert.IsTrue(SendMoveMenuKey(failedItem, Key.Right).Handled);
            activeFailure.Fail();
            opening.AwaitAll();
            AssertMoveSubmenuArrow(failedItem, Visibility.Collapsed);
            Assert.AreEqual(string.Format(Resources.MoveDestinationUnavailable, failed), dialogs.MessageRequests.Single().MessageBoxText);

            opening.Close();
            AssertReopening(closedRead, () => closedRead.Complete(Path.Combine(closedRead.Path, "child")),
                () => reopenedRead.Complete(), Key.Left);
            AssertReopening(closedFailure, closedFailure.Fail, passiveFailure.Fail, Key.Escape);
            Assert.AreEqual(1, dialogs.MessageRequests.Count);
            CollectionAssert.AreEquivalent(new[] { roots[0], roots[1], roots[0], roots[0], roots[1], roots[1] }, calls.ToArray());

            void AssertReopening(MoveMenuRead oldRead, Action finishOld, Action finishNew, Key back)
            {
                opening.Open(oldRead.Path);
                MenuItem oldItem = Destination(menu, oldRead.Path);
                oldRead.AssertStarted(oldRead.Path);
                FocusMoveDestination(oldItem);
                Assert.IsTrue(SendMoveMenuKey(oldItem, Key.Right).Handled);
                Assert.IsTrue(SendMoveMenuKey(oldItem, back).Handled);
                Assert.IsFalse(menu.IsSubmenuOpen, "左キーまたは Escape で開いていたメニューを閉じます。");
                opening.Close();
                opening.Open(oldRead.Path);
                MenuItem newItem = Destination(menu, oldRead.Path);
                Assert.AreNotSame(oldItem, newItem);
                finishOld();
                finishNew();
                opening.AwaitAll();
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.IsFalse(oldItem.HasItems, "閉じた枝へ遅延した候補を表示しません。");
                Assert.IsFalse(oldItem.IsSubmenuOpen);
                AssertMoveSubmenuArrow(newItem, Visibility.Collapsed);
                opening.Close();
            }
        }, dialogs);
    }

    private static int FirstMoveMenuRead(MoveMenuRead[] reads)
    {
        Task<Task<string>> beginning = Task.WhenAny(reads.Select(read => read.Started.Task));
        TestUiDispatcherHost.AwaitPresentationOnDispatcher(beginning, "表示行の先読み開始");
        return Array.FindIndex(reads, read => ReferenceEquals(read.Started.Task, beginning.GetAwaiter().GetResult()));
    }

    private static MenuItem Destination(MenuItem parent, string name)
        => parent.Items.OfType<MenuItem>().Single(item => Equals(item.Header, name));

    private static void FocusMoveDestination(MenuItem item)
    {
        // 非アクティブのテストウィンドウでは、メニュー内の論理フォーカスで入力先を決めます。
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(item), item);
        Assert.IsTrue(item.IsFocused);
    }

    private static void ObserveMoveMenuChange(MenuItem item, Action completeRead)
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        INotifyCollectionChanged items = item.Items;
        NotifyCollectionChangedEventHandler observe = (_, _) => changed.TrySetResult();
        items.CollectionChanged += observe;
        try
        {
            completeRead();
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(changed.Task, "移動先の行に取得結果を反映");
            TestUiDispatcherHost.ProcessQueuedPresentation();
        }
        finally
        {
            items.CollectionChanged -= observe;
        }
    }

    private static void WithCompiledMoveMenuLookahead(
        string[] roots, MoveMenuRead[] reads, Action<MenuItem, MoveMenuOpenings, List<string>> test,
        RecordingRootDialogService? dialogs = null, Action<SelectedChartMoveRequest, string>? moveObserved = null)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chart.bms");
        File.WriteAllText(chartPath, "#TITLE selected");
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, new string('d', 32), chartPath);
        List<string> calls = [];
        var byPath = reads.GroupBy(read => read.Path).ToDictionary(group => group.Key, group => new Queue<MoveMenuRead>(group));
        var terminal = new MainWindowSelectedChartMutationTerminal(
            _ => Task.FromResult(SelectedChartMutationResult.Completed),
            _ => Task.FromResult(SelectedChartMutationResult.Completed),
            request =>
            {
                moveObserved?.Invoke(request, chartPath);
                return Task.FromResult(SelectedChartMutationResult.Completed);
            },
            (path, root) =>
            {
                calls.Add(path);
                if (byPath.TryGetValue(path, out Queue<MoveMenuRead>? queue) && queue.TryDequeue(out MoveMenuRead? read))
                {
                    read.Started.SetResult(root);
                    return read.Result.Task;
                }
                return Task.FromResult<IReadOnlyList<string>>([]);
            });
        MenuHeaderRenderProbe.WithApplicationStyles(() => MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(), (scope, viewModel, window) =>
            {
                foreach (string root in roots) { viewModel.LibraryFolderTree.BMSParentFolderList.Add(root); }
                MainWindowPresentationTestHarness.ShowCompiledContent(scope, viewModel, window);
                var table = (CustomTableView)window.FindName("customTableView");
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                table.ItemsSource = new[] { row };
                table.SelectedIndex = 0;
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = table;
                menu.Placement = PlacementMode.Bottom;
                menu.Tag = new CustomTableContextMenuContext(row, 0);
                MenuItem move = FindMenuItem(menu, "tableContextMenuItemMoveFile");
                var openings = new MoveMenuOpenings(menu, move, viewModel.LibraryFolderTree.BMSParentFolderList);
                try { test(move, openings, calls); }
                finally
                {
                    openings.Close();
                    foreach (MoveMenuRead read in reads) { read.Complete(); }
                    openings.AwaitAll();
                    TestUiDispatcherHost.ProcessQueuedBackground();
                }
            }, playlistWorkspaceDialogService: dialogs, selectedChartContextMenuTerminals: CreateTerminals(mutation: terminal)));
    }

    private sealed class MoveMenuRead(string path)
    {
        public string Path { get; } = path;
        public TaskCompletionSource<string> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IReadOnlyList<string>> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Complete(params string[] children) => Result.TrySetResult(children);
        public void Fail() => Result.SetException(new IOException(Path));

        public void AssertStarted(string root)
        {
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(Started.Task, $"移動先の先読み開始 {Path}");
            Assert.AreEqual(root, Started.Task.GetAwaiter().GetResult());
        }
    }

    private sealed class MoveMenuOpenings(ContextMenu menu, MenuItem move, ICollection<string> roots)
    {
        private readonly List<Task> openings = [];

        public bool IsOpen => menu.IsOpen;

        public void Open(string? onlyRoot = null)
        {
            if (onlyRoot != null)
            {
                roots.Clear();
                roots.Add(onlyRoot);
            }
            menu.IsOpen = true;
            TestUiDispatcherHost.ProcessQueuedBackground();
            Capture(() => move.IsSubmenuOpen = true);
            TestUiDispatcherHost.ProcessQueuedBackground();
        }

        public void Close()
        {
            move.IsSubmenuOpen = false;
            menu.IsOpen = false;
            TestUiDispatcherHost.ProcessQueuedBackground();
        }

        public void Capture(Action open) => openings.Add(MainWindowEventCompletion.CaptureAsyncEventCompletion(open));
        public void AwaitAll() => TestUiDispatcherHost.AwaitTaskOnDispatcher(Task.WhenAll(openings), "移動メニューの開始済み先読みを回収");
    }

    private static KeyEventArgs SendMoveMenuKey(MenuItem item, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(item) ?? throw new AssertFailedException("メニュー行を表示できませんでした。");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        item.RaiseEvent(args);
        if (!args.Handled)
        {
            args.RoutedEvent = Keyboard.KeyDownEvent;
            item.RaiseEvent(args);
        }
        return args;
    }

    private static MouseButtonEventArgs RaiseMoveMouseEvent(MenuItem item, RoutedEvent routedEvent)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = routedEvent };
        item.RaiseEvent(args);
        return args;
    }

    /// <summary>
    /// 既定のメニュー項目スタイルは「_」をアクセスキーとして扱い続けることを確認します。
    /// 利用者由来の文字列だけを文字どおりに表示するための変更が、固定の見出し（「_Q」のようなアクセスキー指定）まで変える誤りを検出します。
    /// </summary>
    [TestMethod]
    public void DefaultMenuItemStyle_KeepsAccessKey()
    {
        MenuHeaderRenderProbe.WithApplicationStyles(() => MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(TestSettingsFactory.CreateIsolatedSettings(), (scope, _, window) =>
        {
            Assert.AreEqual((char?)'Q', MenuHeaderRenderProbe.FindAccessKey(scope, window, new MenuItem { Header = "_Q" }),
                "既定のスタイルでは文字列の見出しの最初の「_」はアクセスキーとして扱われる。");
            Assert.IsNull(MenuHeaderRenderProbe.FindAccessKey(scope, window, new MenuItem { Header = "_Q", HeaderTemplate = LiteralMenuHeader.Template }),
                "文字どおりに表示する見出しはアクセスキーを持たない。");
        }));
    }

    private static void AssertRendered(string label, TestWindowPresentationScope scope, Window window, IReadOnlyList<MenuItem> items, IReadOnlyList<string> expected)
    {
        CollectionAssert.AreEqual(expected.ToArray(), MenuHeaderRenderProbe.RenderHeaderTexts(scope, window, items).ToArray(), label + "：描画された文字列は「_」を含めて元のまま。");
    }

    private static PlaylistDetailRow CreatePlaylistRow(string md5, ChartFileKind kind, string? path)
    {
        var entry = BMSTableEntry.CreateHydratedPlaylistEntry(
            playlistId: 1,
            md5Value: md5,
            sha256Value: new string('b', 64),
            levelValue: null,
            titleValue: "Playlist chart",
            artistValue: "Artist",
            folderValue: string.Empty,
            lr2BmsIdValue: string.Empty,
            urlValue: string.Empty,
            urlDiffValue: string.Empty,
            nameDiffValue: string.Empty,
            orgMd5Value: string.Empty,
            addDateValue: null,
            commentValue: string.Empty,
            memoValue: string.Empty,
            isRemovedValue: false);
        ChartFile chart = new(
            kind,
            path: path!,
            md5,
            new string('b', 64),
            "Playlist chart",
            "Playlist chart",
            "Artist",
            string.Empty,
            "Charts",
            string.Empty,
            "7",
            7,
            1,
            null,
            null,
            null);
        return new PlaylistDetailSourceRow(entry, chart).CreateViewRow();
    }

    /// <summary>外部操作端末が全操作を不可としたメニューでは区切り線も隠し、操作のない空groupだけを表示しません。</summary>
    [TestMethod]
    public void CompiledTableContextMenuHidesExternalSeparatorWithoutVisibleExternalActions()
    {
        LibraryChartRow row = CreateChartRow(
            ChartFileKind.Bms,
            "33333333333333333333333333333333",
            @"C:\wave6e-external-separator\chart.bms");

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { row };
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };

                OpenContextMenu(menu);

                Separator separator = menu.Items
                    .OfType<Separator>()
                    .Single(item => item.Name == "tableContextMenuSeparatorExternalActions");
                Assert.AreEqual(Visibility.Collapsed, separator.Visibility);
            },
            selectedChartContextMenuTerminals: CreateTerminals());
    }

    /// <summary>実未所持行のメニューは三形式を表示し、所持化では実形式へ絞ります。クリックは選択差替えに追従せず元行と最新の有効設定を使います。</summary>
    [TestMethod]
    public void MissingPlaylistWebMenuRechecksSettingsAndKeepsOriginalTarget()
    {
        Settings settings = TestSettingsFactory.CreateIsolatedSettings();
        RightClickWebActionDefinition[] definitions = new[] { ExternalChartKind.BmsOnly, ExternalChartKind.BmsonOnly, ExternalChartKind.All }
            .Select((kind, index) => new RightClickWebActionDefinition("web" + index, "Web " + index, "https://example.test/" + index + "/{sha256}", true, kind)).ToArray();
        settings.RightClickActionsJson = RightClickActionSettingsSerializer.Serialize(new RightClickActionSettings(definitions, []));
        var owner = new SelectedChartExternalActionWorkflowOwner(_ => false, ExternalShellGatewayPolicy.Current, settingsProvider: () => settings);
        var calls = new List<RightClickActionResolutionInput>();
        var external = new MainWindowSelectedChartExternalActionsTerminal(owner.CanExecute, owner.Execute,
            _ => false, (_, _) => Task.FromResult(RelatedDocumentQueryReceipt.Unavailable), _ => { },
            owner.CreateResolutionInput, owner.ResolveConfiguredActions,
            (input, _, id) =>
            {
                if (!owner.ResolveConfiguredActions(input).WebActions.Any(action => action.Id == id))
                { return owner.ExecuteConfiguredAction(input, ConfiguredExternalActionKind.Web, id); }
                calls.Add(input);
                return ExternalConfiguredActionResult.Success;
            });
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(settings, (viewModel, window) =>
        {
            var table = (CustomTableView)window.FindName("customTableView");
            PlaylistDetailRow missing = CreateMissingPlaylistRow(new string('d', 32));
            LibraryChartRow other = CreateChartRow(ChartFileKind.Bms, new string('e', 32), @"C:\Other\chart.bms");
            table.ItemsSource = new List<object> { missing, other };
            table.SelectRowsByPredicate(row => ReferenceEquals(row, missing));
            viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.PlaylistNotOwnedFilterSelected);
            var menu = (ContextMenu)window.FindResource("tableContextMenuPlaylistMissing");
            menu.PlacementTarget = new FrameworkElement { DataContext = missing };
            OpenContextMenu(menu);
            CollectionAssert.AreEqual(new[] { "configuredWebAction_web0", "configuredWebAction_web1", "configuredWebAction_web2" },
                EnumerateMenuItems(menu).Where(item => item.Name.StartsWith("configuredWebAction_", StringComparison.Ordinal)).Select(item => item.Name).ToArray());
            table.SelectRowsByPredicate(row => ReferenceEquals(row, other));
            foreach (string id in new[] { "web0", "web1", "web2" })
            { Assert.IsTrue(RaiseMenuClick(FindMenuItem(menu, "configuredWebAction_" + id)).Handled); }
            Assert.AreEqual(3, calls.Count);
            Assert.IsTrue(calls.All(input => input.Md5 == new string('d', 32) && input.Sha256 == new string('b', 64) && input.ChartKind == null && input.LocalFilePath == null));
            settings.RightClickActionsJson = RightClickActionSettingsSerializer.Serialize(new RightClickActionSettings(
                [new RightClickWebActionDefinition("web0", "Disabled", "https://example.test/{sha256}", false, ExternalChartKind.BmsOnly)], []));
            Assert.IsTrue(RaiseMenuClick(FindMenuItem(menu, "configuredWebAction_web0")).Handled);
            Assert.IsTrue(RaiseMenuClick(FindMenuItem(menu, "configuredWebAction_web1")).Handled);
            Assert.AreEqual(3, calls.Count);
            settings.RightClickActionsJson = RightClickActionSettingsSerializer.Serialize(new RightClickActionSettings(definitions, []));
            foreach (ChartFileKind kind in new[] { ChartFileKind.Bms, ChartFileKind.Bmson })
            {
                LibraryChartRow owned = CreateChartRow(kind, new string('d', 32), @"C:\Owned\chart.bms");
                table.ItemsSource = new List<object> { owned };
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var ownedMenu = (ContextMenu)window.FindResource("tableContextMenu");
                ownedMenu.PlacementTarget = new FrameworkElement { DataContext = owned };
                OpenContextMenu(ownedMenu);
                CollectionAssert.AreEqual(new[] { kind == ChartFileKind.Bms ? "configuredWebAction_web0" : "configuredWebAction_web1", "configuredWebAction_web2" },
                    EnumerateMenuItems(ownedMenu).Where(item => item.Name.StartsWith("configuredWebAction_", StringComparison.Ordinal)).Select(item => item.Name).ToArray());
            }
            table.ItemsSource = new List<object> { missing };
            table.SelectRowsByPredicate(_ => true);
            viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.PlaylistNotOwnedFilterSelected);
            menu.PlacementTarget = new FrameworkElement { DataContext = missing };
            OpenContextMenu(menu);
            Assert.AreEqual(3, EnumerateMenuItems(menu).Count(item => item.Name.StartsWith("configuredWebAction_", StringComparison.Ordinal)));
        }, selectedChartContextMenuTerminals: CreateTerminals(selectedChartExternalActions: external));
    }

    /// <summary>BMS・bmson保留の複数選択でも設定プログラムClickは右クリック行を使い、メニューを開いた後の導入path変更を捕捉して現pathを一回起動します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CompiledPendingProgramMenuLaunchesCurrentRightClickedChartWithMultipleSelection(bool bmson)
    {
        ChartFileKind kind = bmson ? ChartFileKind.Bmson : ChartFileKind.Bms;
        string extension = kind == ChartFileKind.Bmson ? ".bmson" : ".bms";
        string chartPath = @"C:\Pending\right clicked" + extension;
        string updatedPath = @"C:\Pending\current chart" + extension;
        string otherPath = @"C:\Pending\first selected" + extension;
        Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("--chart \"{filePath}\"", out ExternalProgramArgumentTemplate? template, out string error), error);
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.RightClickActionsJson = RightClickActionSettingsSerializer.Serialize(
                new RightClickActionSettings([], [new RightClickProgramActionDefinition(
                    "player", "Player", @"C:\Tools\player.exe", template, enabled: true)]));
            });
        var requests = new List<ExternalProgramLaunchRequest>();
        SelectedChartExternalActionWorkflowOwner owner = new(
            path => path == chartPath || path == updatedPath || path == otherPath,
            ExternalShellGatewayPolicy.Current,
            settingsProvider: () => settings,
            externalProgramLaunchGateway: new CapturingProgramLaunchGateway(requests));
        MainWindowSelectedChartExternalActionsTerminal external = new(
            owner.CanExecute,
            owner.Execute,
            _ => false,
            (_, _) => Task.FromResult(RelatedDocumentQueryReceipt.Unavailable),
            owner.OpenRelatedDocument,
            owner.CreateResolutionInput,
            owner.ResolveConfiguredActions,
            owner.ExecuteConfiguredAction);
        var row = LibraryChartRow.FromPackageChartEntry(PackageChartEntry.FromChart(
            CreateChartRow(kind, new string('c', 32), chartPath).Chart));
        var otherRow = LibraryChartRow.FromPackageChartEntry(PackageChartEntry.FromChart(
            CreateChartRow(kind, new string('d', 32), otherPath).Chart));

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            settings,
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { otherRow, row };
                table.SelectRowsByPredicate(_ => true);
                CollectionAssert.AreEqual(new object[] { otherRow, row }, table.GetSelectedRowsSnapshot().ToArray());
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.PendingInstallFolderSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };
                OpenContextMenu(menu);

                MenuItem parent = FindMenuItem(menu, "tableContextMenuItemOpenProgramActions");
                Assert.AreEqual(Visibility.Visible, parent.Visibility);
                Assert.IsTrue(parent.IsEnabled);
                Assert.AreEqual(Resources.RightClick_open_with_program, parent.Header);
                MenuItem child = FindMenuItem(parent, "configuredProgramAction_player");
                Assert.AreEqual(Visibility.Visible, child.Visibility);
                Assert.IsTrue(child.IsEnabled);
                Assert.AreEqual("Player", child.Header);
                Assert.AreEqual(0, requests.Count);

                row.PackageEntry.ApplyCurrentChart(ChartFileProjection.WithPath(row.PackageEntry.Chart, updatedPath));
                Assert.IsTrue(RaiseMenuClick(child).Handled);

                Assert.AreEqual(1, requests.Count);
                Assert.AreEqual("player", requests[0].ActionId);
                Assert.AreEqual(updatedPath, requests[0].ChartFilePath);
                CollectionAssert.AreEqual(new[] { "--chart", updatedPath }, requests[0].Arguments.ToArray());
            },
            selectedChartContextMenuTerminals: CreateTerminals(selectedChartExternalActions: external));
    }

    /// <summary>compiledローカル・設定web・設定program操作へ対象譜面と利用者順を配送し、表示後に可否が変わると古い可否で実行しません。</summary>
    [TestMethod]
    public void CompiledSelectedChartExternalActionsUseEligibilityAndExactRowTargets()
    {
        var localActionCalls = new List<(ChartOperationTarget Target, SelectedChartExternalActionKind Action)>();
        var configuredCalls = new List<(string Md5, ConfiguredExternalActionKind Kind, string Id)>();
        var createdTargets = new List<ChartOperationTarget>();
        bool eligible = true;
        string md5 = "33333333333333333333333333333333";
        string chartPath = @"C:\wave6e-external\chart.bms";
        string[] configuredIds = ["first-web", "second-web", "third-web"];
        Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("{filePath}", out ExternalProgramArgumentTemplate? template, out string error), error);
        RightClickActionResolution configuredResolution = new(
            configuredIds.Select(id => new ResolvedRightClickWebAction(
                new RightClickWebActionDefinition(
                    id,
                    id,
                    "https://example.test/" + id + "/{md5}",
                    enabled: true,
                    ExternalChartKind.BmsOnly),
                "https://example.test/" + id + "/" + md5)),
            [new ResolvedRightClickProgramAction(
                new RightClickProgramActionDefinition(
                    "program",
                    "Player",
                    @"C:\Tools\player.exe",
                    template,
                    enabled: true),
                [chartPath])]);
        MainWindowSelectedChartExternalActionsTerminal external = new(
            (_, action) => eligible
                && (action is SelectedChartExternalActionKind.OpenExplorer or SelectedChartExternalActionKind.OpenFile),
            (target, action) => localActionCalls.Add((target, action)),
            _ => false,
            (_, _) => Task.FromResult(RelatedDocumentQueryReceipt.Unavailable),
            _ => { },
            createResolutionInput: target =>
            {
                createdTargets.Add(target);
                return new RightClickActionResolutionInput(
                    target.Chart.Md5,
                    null,
                    target.Chart.Path,
                    ExternalChartKind.BmsOnly);
            },
            resolveConfiguredActions: _ => configuredResolution,
            executeConfiguredAction: (input, actionKind, actionId) =>
            {
                if (!eligible)
                {
                    return ExternalConfiguredActionResult.Failure(
                        ExternalConfiguredActionFailureKind.ActionUnavailable,
                        Resources.RightClick_external_action_unavailable);
                }
                configuredCalls.Add((input.Md5, actionKind, actionId));
                return ExternalConfiguredActionResult.Success;
            });
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, md5, chartPath);

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { row };
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };
                OpenContextMenu(menu);

                Separator externalActionsSeparator = menu.Items
                    .OfType<Separator>()
                    .Single(item => item.Name == "tableContextMenuSeparatorExternalActions");
                Assert.AreEqual(Visibility.Visible, externalActionsSeparator.Visibility);

                (string, SelectedChartExternalActionKind)[] expected = new[]
                {
                    ("tableContextMenuItemOpenExplorer", SelectedChartExternalActionKind.OpenExplorer),
                    ("tableContextMenuItemOpenBMSFile", SelectedChartExternalActionKind.OpenFile)
                };
                foreach ((string name, SelectedChartExternalActionKind action) in expected)
                {
                    RoutedEventArgs args = RaiseMenuClick(FindMenuItem(menu, name));
                    Assert.IsTrue(args.Handled);
                }

                Assert.AreEqual(expected.Length, localActionCalls.Count);
                for (int index = 0; index < expected.Length; index++)
                {
                    Assert.AreSame(row.Chart, localActionCalls[index].Target.Chart);
                    Assert.AreEqual(expected[index].Item2, localActionCalls[index].Action);
                }

                foreach (string id in configuredIds)
                {
                    RoutedEventArgs args = RaiseMenuClick(FindMenuItem(menu, "configuredWebAction_" + id.Replace("-", "_", StringComparison.Ordinal)));
                    Assert.IsTrue(args.Handled);
                }
                MenuItem programParent = FindMenuItem(menu, "tableContextMenuItemOpenProgramActions");
                Assert.AreEqual(Resources.RightClick_open_with_program, programParent.Header);
                RoutedEventArgs programArgs = RaiseMenuClick(FindMenuItem(programParent, "configuredProgramAction_program"));
                Assert.IsTrue(programArgs.Handled);

                Assert.AreEqual(configuredIds.Length + 1, configuredCalls.Count);
                CollectionAssert.AreEqual(
                    configuredIds,
                    configuredCalls.Where(call => call.Kind == ConfiguredExternalActionKind.Web).Select(call => call.Id).ToArray());
                Assert.IsTrue(configuredCalls.All(call => call.Md5 == md5));
                Assert.AreEqual(ConfiguredExternalActionKind.Program, configuredCalls[^1].Kind);
                Assert.AreEqual("program", configuredCalls[^1].Id);
                Assert.IsTrue(createdTargets.All(target => ReferenceEquals(target.Chart, row.Chart)));

                eligible = false;
                int callCountBeforeRejected = configuredCalls.Count;
                RoutedEventArgs rejectedArgs = RaiseMenuClick(FindMenuItem(menu, "configuredWebAction_first_web"));
                Assert.IsTrue(rejectedArgs.Handled);
                Assert.AreEqual(callCountBeforeRejected, configuredCalls.Count);
            },
            selectedChartContextMenuTerminals: CreateTerminals(selectedChartExternalActions: external));
    }

    /// <summary>関連文書の再照会は旧tokenを取消して最新結果だけを生成Clickへ接続し、取消・利用不可・失敗の終端では古い文書へ差し替えません。</summary>
    [TestMethod]
    public void CompiledRelatedDocumentMenuSuppressesStaleResultsAndOpensGeneratedPath()
    {
        var queryCompletions = new List<TaskCompletionSource<RelatedDocumentQueryReceipt>>();
        var queryTargets = new List<ChartOperationTarget>();
        var queryTokens = new List<CancellationToken>();
        var openedPaths = new List<string>();
        MainWindowSelectedChartExternalActionsTerminal external = new(
            (_, _) => false,
            (_, _) => { },
            _ => true,
            (target, token) =>
            {
                queryTargets.Add(target);
                queryTokens.Add(token);
                TaskCompletionSource<RelatedDocumentQueryReceipt> completion = NewCompletion<RelatedDocumentQueryReceipt>();
                queryCompletions.Add(completion);
                return completion.Task;
            },
            path => openedPaths.Add(path),
            _ => null,
            _ => new RightClickActionResolution([], []),
            (_, _, _) => ExternalConfiguredActionResult.Failure(
                ExternalConfiguredActionFailureKind.ActionUnavailable,
                string.Empty));
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, "44444444444444444444444444444444", @"C:\wave6e-related\chart.bms");

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                try
                {
                    var table = (CustomTableView)window.FindName("customTableView");
                    table.ItemsSource = new List<object> { row };
                    table.SelectRowsByPredicate(_ => true);
                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                    var menu = (ContextMenu)window.FindResource("tableContextMenu");
                    menu.PlacementTarget = new FrameworkElement { DataContext = row };

                    OpenContextMenu(menu);
                    Assert.AreEqual(1, queryCompletions.Count);
                    OpenContextMenu(menu);
                    Assert.AreEqual(2, queryCompletions.Count);
                    Assert.IsTrue(queryTokens[0].IsCancellationRequested);

                    queryCompletions[0].SetResult(RelatedDocumentQueryReceipt.Available(["stale.txt"]));
                    MenuItem document = FindMenuItem(menu, "tableContextMenuItemOpenDocument");
                    Assert.IsNull(document.ItemsSource);
                    Assert.IsFalse(document.IsEnabled);

                    var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var enabled = DependencyPropertyDescriptor.FromProperty(UIElement.IsEnabledProperty, typeof(MenuItem));
                    EventHandler enabledChanged = (_, _) => { if (document.IsEnabled) { applied.TrySetResult(); } };
                    enabled.AddValueChanged(document, enabledChanged);
                    try
                    {
                        queryCompletions[1].SetResult(RelatedDocumentQueryReceipt.Available(["current.txt"]));
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(applied.Task, "compiled-related-document-applied");
                    }
                    finally { enabled.RemoveValueChanged(document, enabledChanged); }
                    Assert.AreEqual(Visibility.Visible, document.Visibility);
                    Assert.IsTrue(document.IsEnabled);
                    Assert.AreEqual("current.txt", document.Items.Cast<object>().Single());

                    document.ApplyTemplate();
                    document.Measure(new Size(400d, 200d));
                    document.Arrange(new Rect(0d, 0d, 400d, 200d));
                    document.UpdateLayout();
                    var generated = document.ItemContainerGenerator.ContainerFromIndex(0) as MenuItem;
                    if (generated == null)
                    {
                        IItemContainerGenerator generator = document.ItemContainerGenerator;
                        using (generator.StartAt(
                            generator.GeneratorPositionFromIndex(0),
                            GeneratorDirection.Forward,
                            allowStartAtRealizedItem: true))
                        {
                            DependencyObject candidate = generator.GenerateNext(out bool newlyRealized);
                            if (newlyRealized)
                            {
                                generator.PrepareItemContainer(candidate);
                            }
                        }
                        generated = document.ItemContainerGenerator.ContainerFromIndex(0) as MenuItem;
                    }
                    Assert.IsNotNull(
                        generated,
                        $"The related-document item must be generated by the compiled ItemsSource route (items={document.Items.Count}, status={document.ItemContainerGenerator.Status}, style={document.ItemContainerStyle != null}, parent={document.Parent?.GetType().Name ?? "none"}).");
                    RoutedEventArgs generatedArgs = RaiseMenuClick(generated!);
                    Assert.IsTrue(generatedArgs.Handled);
                    CollectionAssert.AreEqual(new[] { "current.txt" }, openedPaths);

                    // 非適用分類は本番consumerの実Taskへ分担。compiled入口のprovider/対象/tokenは上で確認する。
                    MethodInfo consumer = typeof(MainWindow).GetMethod("PopulateRelatedDocumentsMenuAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?? throw new AssertFailedException("The related-document consumer was not found.");
                    foreach ((RelatedDocumentQueryReceipt receipt, bool cancelled) in new[]
                    {
                        (RelatedDocumentQueryReceipt.Available(["stale.txt"]), true), // 取消tokenでは成功結果も適用しません。
                        (RelatedDocumentQueryReceipt.Unavailable, false), // 利用不可は文書menuを隠します。
                        (RelatedDocumentQueryReceipt.Failed, false), // 取得失敗も文書menuを隠します。
                        (RelatedDocumentQueryReceipt.Canceled, false) // 取消結果は既存表示を変更しません。
                    })
                    {
                        string[] baseline = ["baseline.txt"];
                        document.ItemsSource = baseline;
                        document.IsEnabled = false;
                        document.Visibility = Visibility.Visible;
                        var task = (Task)(consumer.Invoke(window, [external, document, queryTargets[1], new CancellationToken(cancelled)])
                            ?? throw new AssertFailedException("The consumer did not return its Task."));
                        TaskCompletionSource<RelatedDocumentQueryReceipt> result = queryCompletions[^1];
                        try
                        {
                            result.SetResult(receipt);
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(task, "related-document-nonapply-consumer");
                            Assert.AreSame(baseline, document.ItemsSource);
                            Assert.IsFalse(document.IsEnabled);
                            Assert.AreEqual(!cancelled && (receipt.Status is RelatedDocumentQueryStatus.Unavailable or RelatedDocumentQueryStatus.Failed)
                                ? Visibility.Collapsed : Visibility.Visible, document.Visibility);
                        }
                        finally
                        {
                            result.TrySetResult(RelatedDocumentQueryReceipt.Canceled);
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(task, "related-document-finally-consumer");
                        }
                    }
                }
                finally
                {
                    foreach (TaskCompletionSource<RelatedDocumentQueryReceipt> query in queryCompletions)
                    {
                        query.TrySetResult(RelatedDocumentQueryReceipt.Canceled);
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(query.Task, "related-document-finally-provider");
                    }
                }
            },
            selectedChartContextMenuTerminals: CreateTerminals(selectedChartExternalActions: external));
    }

    /// <summary>改名の実メニューから同期例外・待機後の失敗・型付き失敗を受け、正確な選択パスと一回の一般通知・イベント終端を保ちます。</summary>
    [TestMethod]
    [DataRow(0)] // renameのTask取得前に同期throw。
    [DataRow(1)] // renameの実Taskがgate後にfault。
    [DataRow(3)] // 所有要求がないOCEも失敗として一度通知（renameの型付き失敗）。
    public void CompiledSelectedMutationFailuresReachOneOwningNotice(int failureKind)
    {
        Exception failure = failureKind == 3
            ? new OperationCanceledException("unowned cancellation marker")
            : new IOException("selected mutation terminal marker");
        TaskCompletionSource<SelectedChartMutationResult> releaseOperation = NewCompletion<SelectedChartMutationResult>();
        TaskCompletionSource<bool> noticeStarted = NewCompletion<bool>();
        TaskCompletionSource<UiDialogResult> releaseNotice = NewCompletion<UiDialogResult>();
        var paths = new List<string>();
        var dialogs = new FileDbReportRecordingDialogs
        {
            MessageHandler = _ =>
            {
                noticeStarted.TrySetResult(true);
                return releaseNotice.Task;
            }
        };
        var mutation = new MainWindowSelectedChartMutationTerminal(
            _ => Task.FromResult(SelectedChartMutationResult.Completed),
            request =>
            {
                paths.AddRange(request.Targets.Select(target => target.Chart.Path));
                if (failureKind == 0) { throw failure; }
                return failureKind == 3
                    ? Task.FromResult(SelectedChartMutationResult.Failed(failure))
                    : releaseOperation.Task;
            },
            _ => Task.FromResult(SelectedChartMutationResult.Completed));
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, new string('a', 32), @"C:\selected-terminal\chart.bms");
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { row };
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };
                MenuItem item = FindMenuItem(menu, "tableContextMenuItemRenameInvalidExt");
                Task terminal = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => RaiseMenuClick(item));
                try
                {
                    CollectionAssert.AreEqual(new[] { row.Chart.Path }, paths);
                    if (failureKind == 1)
                    {
                        Assert.IsFalse(terminal.IsCompleted);
                        Assert.AreEqual(0, dialogs.Messages.Count);
                        releaseOperation.TrySetException(failure);
                    }
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(
                        TestUiDispatcherHost.AwaitNotificationAsync(noticeStarted.Task, terminal, "selected mutation notice"),
                        "selected mutation notice-or-terminal");
                    Assert.AreEqual(1, dialogs.Messages.Count);
                    Assert.AreEqual(Resources.Msg_error_unexpected, dialogs.Messages[0].MessageBoxText);
                    Assert.AreEqual(MessageBoxImage.Hand, dialogs.Messages[0].Icon);
                    Assert.AreSame(window, dialogs.Messages[0].Owner);
                    Assert.IsFalse(terminal.IsCompleted);
                    releaseNotice.TrySetException(new IOException("optional notice fault"));
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "selected mutation event terminal");
                    CollectionAssert.AreEqual(new[] { row.Chart.Path }, paths);
                    Assert.AreEqual(1, dialogs.Messages.Count);
                }
                finally
                {
                    releaseOperation.TrySetResult(SelectedChartMutationResult.Completed);
                    releaseNotice.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "selected mutation finally terminal");
                }
            },
            selectedChartContextMenuTerminals: CreateTerminals(mutation: mutation),
            playlistWorkspaceDialogService: dialogs);
    }

    /// <summary>「ファイル削除」の二項目が、所持・保留のどちらの一覧でも、選んだ項目の削除方法だけを要求へ渡すことを確認します。表示文言と方法の取り違え、方法の保持を検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CompiledDeleteItems_PassOnlyTheChosenMethod(bool pending)
    {
        var requests = new List<SelectedChartDeleteRequest>();
        var mutation = new MainWindowSelectedChartMutationTerminal(
            request => { requests.Add(request); return Task.FromResult(SelectedChartMutationResult.Completed); },
            _ => Task.FromResult(SelectedChartMutationResult.Completed),
            _ => Task.FromResult(SelectedChartMutationResult.Completed));
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, new string('e', 32), @"C:\selected-delete\chart.bms");
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { row };
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(pending
                    ? MainViewUpdateMode.PendingInstallFolderSelected : MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };
                foreach ((string name, string header) in new[]
                {
                    ("tableContextMenuItemMoveToRecycleBin", Resources.Move_to_recycle),
                    ("tableContextMenuItemDeletePermanently", Resources.Delete_permanently),
                    ("tableContextMenuItemMoveToRecycleBin", Resources.Move_to_recycle)
                })
                {
                    MenuItem item = FindMenuItem(menu, name);
                    Assert.AreEqual(header, item.Header);
                    Task terminal = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => RaiseMenuClick(item));
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "selected delete item terminal");
                }
                CollectionAssert.AreEqual(new[] { true, false, true }, requests.Select(request => request.SendToRecycleBin).ToArray());
                Assert.IsTrue(requests.All(request => request.Section == (pending ? MainViewOperationSection.InstallPending : MainViewOperationSection.Library)));
                Assert.IsTrue(requests.All(request => ReferenceEquals(row.Chart, request.SelectedTargets.Single().Chart)));
            },
            selectedChartContextMenuTerminals: CreateTerminals(mutation: mutation));
    }

    /// <summary>
    /// compiledメニューの削除・改名を実の選択譜面変更ownerへ接続し、テストがLを保持した状態で操作したとき、
    /// ownerと画面の通知先に共有した記録用ダイアログへ受付使用中の警告（本文・題名・Exclamation・OK・画面所有）だけが一度届き、汎用エラーを重ねないことを確認します。
    /// 結果は成功・失敗と区別した使用中で、確認ダイアログを出さず、拒否後にLが解放済みであることも確認します。移動は親フォルダ一覧の束縛が必要なためownerテストへ分担します。
    /// </summary>
    [TestMethod]
    [DataRow("delete")]
    [DataRow("rename")]
    public void CompiledSelectedMutationBusyShowsOneOwningWarning(string entry)
    {
        var dialogs = new FileDbReportRecordingDialogs();
        var admission = new ChartFileOperationSynchronizer();
        var owner = new SelectedChartMutationWorkflowOwner(() => UninitializedBmsLibrary.Create(), admission, new ChartMutationActivityOwner(),
            new NoOpChartMutationPlaybackPort(), dialogs, new PlaybackPanelTestSupport.AcceptedChartDeletionDialog());
        var results = new List<Task<SelectedChartMutationResult>>();
        Task<SelectedChartMutationResult> Record(Task<SelectedChartMutationResult> operation) { results.Add(operation); return operation; }
        var mutation = new MainWindowSelectedChartMutationTerminal(
            request => Record(owner.DeleteAsync(request)),
            request => Record(owner.RenameInvalidExtensionsAsync(request)),
            request => Record(owner.MoveAsync(request)));
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, new string('d', 32), @"C:\selected-busy\chart.bms");
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { row };
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };
                MenuItem item = entry switch
                {
                    "delete" => FindMenuItem(menu, "tableContextMenuItemMoveToRecycleBin"),
                    _ => FindMenuItem(menu, "tableContextMenuItemRenameInvalidExt")
                };
                Assert.IsTrue(admission.TryEnter(out IDisposable held));
                using (held)
                {
                    Task terminal = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => RaiseMenuClick(item));
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "selected busy event terminal");
                    Task<SelectedChartMutationResult> operation = results.Single();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "selected busy owner result");
                    SelectedChartMutationResult result = operation.Result;
                    Assert.IsFalse(result.Succeeded);
                    Assert.IsTrue(result.Busy, "使用中は成功・取消・失敗と区別します。");
                    Assert.IsNull(result.Failure, "使用中を汎用の失敗にしません。");
                    UiMessageRequest warning = dialogs.Messages.Single();
                    Assert.AreEqual(Resources.Warn_LibraryOperationBusy, warning.MessageBoxText);
                    Assert.AreEqual(Resources.Warning, warning.Caption);
                    Assert.AreEqual(MessageBoxImage.Exclamation, warning.Icon);
                    Assert.AreEqual(MessageBoxButton.OK, warning.Button);
                    Assert.AreEqual(0, dialogs.Messages.Count(message => message.MessageBoxText == Resources.Msg_error_unexpected));
                }
                Assert.IsTrue(admission.TryEnter(out IDisposable next), "拒否はLを保持し続けません。");
                next.Dispose();
                Assert.AreEqual(1, dialogs.Messages.Count, "解放だけでは再警告しません。");
            },
            selectedChartContextMenuTerminals: CreateTerminals(mutation: mutation),
            playlistWorkspaceDialogService: dialogs);
    }

    /// <summary>物理・DB反映・確定後反映・後片付けの四種のreceiptを実reportへ一度渡し、compiled rename入口が汎用通知を重ねないことを確認します。確定factsと実解放は下位ownerテストが分担します。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void CompiledSelectedRenameKeepsOneHandledReceiptNotice(int failureStage)
    {
        var failure = new IOException("receipt stage " + failureStage);
        var receipt = new LibraryMutationSessionReceipt(
            [new LibraryMutationSessionTarget(@"C:\receipt\chart.bms", @"C:\receipt\chart.bmx")],
            durableCommit: failureStage >= 2,
            physicalFailure: failureStage == 0 ? failure : null,
            applyFailure: failureStage == 1 ? failure : null,
            finalizationFailure: failureStage == 2 ? failure : null,
            cleanupFailure: failureStage == 3 ? failure : null);
        var result = SelectedChartMutationResult.FromReceipt(receipt);
        var dialogs = new FileDbReportRecordingDialogs();
        async Task<SelectedChartMutationResult> ReportReceiptAsync(SelectedInvalidExtensionRenameRequest request)
        {
            await FileDbMutationReport.ShowAsync(dialogs, Resources.Rename_invalid_ext, receipt, result.Failure);
            return result;
        }
        var mutation = new MainWindowSelectedChartMutationTerminal(
            _ => Task.FromResult(SelectedChartMutationResult.Completed),
            ReportReceiptAsync,
            _ => Task.FromResult(SelectedChartMutationResult.Completed));
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, new string('b', 32), @"C:\receipt\chart.bms");
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { row };
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };
                Task terminal = MainWindowEventCompletion.CaptureAsyncEventCompletion(
                    () => RaiseMenuClick(FindMenuItem(menu, "tableContextMenuItemRenameInvalidExt")));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "selected receipt event terminal");
                Assert.AreEqual(1, dialogs.Messages.Count);
                StringAssert.Contains(dialogs.Messages[0].MessageBoxText, failure.Message);
                Assert.AreEqual(failureStage >= 2, result.HasDurableCommit);
                Assert.AreEqual(failureStage == 3, result.CompletedWithCleanupFailure);
            },
            selectedChartContextMenuTerminals: CreateTerminals(mutation: mutation),
            playlistWorkspaceDialogService: dialogs);
    }

    /// <summary>compiledメニューから同じAを二度、個別Close後にBを独立表示します。メニュー表示では読まず、読取中もメイン操作を許可し、選択変更と元ファイル削除で既結果を差し替えません。対象条件表はVMへ分担します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChartPropertiesMenu_OpensFreshIndependentWindowsAndKeepsCapturedResults(bool pending)
    {
        var ownedWorkspace = TestWorkspace.Create(Path.GetTempPath());
        string path = ownedWorkspace.GetPath("input.tmp");
        File.WriteAllBytes(path, []);
        string otherPath = ownedWorkspace.GetPath("other.tmp");
        File.WriteAllBytes(otherPath, []);
        using var release = new ManualResetEventSlim();
        var windows = new List<ChartPropertiesWindow>();
        TaskCompletionSource<bool>[] entered = new[] { NewCompletion<bool>(), NewCompletion<bool>(), NewCompletion<bool>() };
        int calls = 0;
        try
        {
            LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, new string('a', 32), path);
            LibraryChartRow second = CreateChartRow(ChartFileKind.Bms, new string('b', 32), otherPath);
            if (pending)
            {
                var firstEntry = PackageChartEntry.FromChart(row.Chart);
                firstEntry.ApplyInstallDestinationMetadata(@"C:\PendingDestination", "", "");
                row = LibraryChartRow.FromPackageChartEntry(firstEntry);
                second = LibraryChartRow.FromPackageChartEntry(PackageChartEntry.FromChart(second.Chart));
            }
            MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
                TestSettingsFactory.CreateIsolatedSettings(),
                (scope, viewModel, window) =>
                {
                    MainWindowViewHostTests.ShowMainWindow(scope, window);
                    try
                    {
                        var table = (CustomTableView)window.FindName("customTableView");
                        table.ItemsSource = new List<object> { row, second };
                        viewModel.MainChartList.SetOperationContext(pending ? MainViewUpdateMode.PendingInstallFolderSelected : MainViewUpdateMode.FolderFilterSelected);
                        var menu = (ContextMenu)window.FindResource("tableContextMenu");
                        var placement = new FrameworkElement { DataContext = row };
                        menu.PlacementTarget = placement;
                        table.SelectRowsByPredicate(_ => false);
                        OpenContextMenu(menu);
                        MenuItem item = FindMenuItem(menu, "tableContextMenuItemChartProperties");
                        Assert.IsTrue(item.IsEnabled);
                        Assert.AreEqual(0, calls);
                        for (int i = 0; i < 2; i++)
                        {
                            Task terminal = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => RaiseMenuClick(item));
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "chart-properties-menu");
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(TestUiDispatcherHost.AwaitNotificationAsync(
                                entered[i].Task, window.ChartPropertiesWindows.ReadCompletion, "chart-properties-reader"), "chart-properties-reader");
                        }
                        Assert.AreEqual(2, windows.Count);
                        Assert.IsTrue(windows.All(w => w.IsVisible && w.Owner == null));
                        Assert.IsTrue(window.IsEnabled, "独立窓の読取り中もメインを操作できます。");
                        string closedTitle = ((ChartPropertiesViewModel)windows[0].DataContext).Title;
                        windows[0].Close();
                        Assert.IsTrue(windows[1].IsVisible);
                        placement.DataContext = second;
                        table.SelectRowsByPredicate(candidate => ReferenceEquals(candidate, second));
                        OpenContextMenu(menu);
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(
                            MainWindowEventCompletion.CaptureAsyncEventCompletion(() => RaiseMenuClick(item)), "chart-properties-menu-b");
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(TestUiDispatcherHost.AwaitNotificationAsync(
                            entered[2].Task, window.ChartPropertiesWindows.ReadCompletion, "chart-properties-reader-b"), "chart-properties-reader-b");
                        release.Set();
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(window.ChartPropertiesWindows.ReadCompletion, "chart-properties-all-results");
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        Assert.AreEqual(path, ((ChartPropertiesViewModel)windows[1].DataContext).Path);
                        Assert.AreEqual(path, ((ChartPropertiesViewModel)windows[1].DataContext).Title);
                        Assert.AreEqual(otherPath, ((ChartPropertiesViewModel)windows[2].DataContext).Title);
                        Assert.AreEqual(closedTitle, ((ChartPropertiesViewModel)windows[0].DataContext).Title);
                        File.Delete(path);
                        table.SelectRowsByPredicate(candidate => ReferenceEquals(candidate, row));
                        OpenContextMenu(menu);
                        Assert.IsFalse(item.IsEnabled);
                        Assert.AreEqual(path, ((ChartPropertiesViewModel)windows[1].DataContext).Title);
                        Assert.AreEqual(3, calls);
                    }
                    finally
                    {
                        release.Set();
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(window.ChartPropertiesWindows.CompleteShutdownAsync(), "chart-properties-menu-finally");
                    }
                },
                chartPropertiesManagerFactory: (scope, owner) => new ChartPropertiesWindowManager(owner,
                    (chart, placement) =>
                    {
                        int index = windows.Count;
                        if (pending && index < 2)
                        {
                            Assert.IsNotNull(placement);
                            Assert.AreEqual(ChartResourcePlacementBasis.Destination, placement.Basis);
                            Assert.AreEqual(@"C:\PendingDestination", placement.Directory);
                        }
                        else if (!pending) { Assert.IsNull(placement); }
                        var model = new ChartPropertiesViewModel(chart, () =>
                        {
                            Interlocked.Increment(ref calls);
                            entered[index].TrySetResult(true);
                            release.Wait();
                            return new ChartResourceDiagnostics(chart.Path, "Artist", [], [], []);
                        }, placement);
                        var child = new ChartPropertiesWindow(model);
                        windows.Add(child);
                        return child;
                    }, child =>
                    {
                        Assert.IsTrue(child.ShowInTaskbar, "scope介入前の本番設定を観測します。");
                        scope.PrepareForOwnedPresentation(child);
                    }));
        }
        finally
        {
            release.Set();
        }
        ownedWorkspace.Dispose();
    }

    /// <summary>実Show内部の失敗をCloseで回収し、compiledイベントが終了前はshellへ一度通知し、Show中にメイン終了が再入した後は遅い通知を抑止して終端します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChartPropertiesMenu_ShowFailureClosesWindowAndHonorsShutdownNotificationBoundary(bool closeDuringShow)
    {
        var ownedWorkspace = TestWorkspace.Create(Path.GetTempPath());
        string path = ownedWorkspace.GetPath("input.tmp");
        File.WriteAllBytes(path, []);
        var messages = new FileDbReportRecordingDialogs();
        ChartPropertiesShowFaultWindow? child = null;
        MainWindow? shell = null;
        int calls = 0;
        DirectoryInfo logDirectory = Directory.CreateDirectory(ownedWorkspace.GetPath("chart-properties-show-failure"));
        // 共有ホストの起動時に検査の基準を取るため、ログ構成を差し替える前に起動します。
        _ = TestUiDispatcherHost.Dispatcher;
        LoggingConfiguration? previousConfiguration = LogManager.Configuration;
        var capture = new MemoryTarget { Layout = "${message}|${exception:format=tostring}" };
        try
        {
            LogManager.Configuration = new LoggingConfiguration();
            NLogWrapper.ConfigureApplicationFileLogging(Path.Combine(logDirectory.FullName, "log"), LogLevel.Info, enableInstallPerformanceLogging: false);
            var configuration = new LoggingConfiguration();
            configuration.AddRule(LogLevel.Warn, LogLevel.Fatal, capture);
            LogManager.Configuration = configuration;
            LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, new string('a', 32), path);
            MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
                TestSettingsFactory.CreateIsolatedSettings(),
                (scope, viewModel, window) =>
                {
                    shell = window;
                    MainWindowViewHostTests.ShowMainWindow(scope, window);
                    var table = (CustomTableView)window.FindName("customTableView");
                    table.ItemsSource = new[] { row };
                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                    var menu = (ContextMenu)window.FindResource("tableContextMenu");
                    menu.PlacementTarget = new FrameworkElement { DataContext = row };
                    OpenContextMenu(menu);
                    MenuItem item = FindMenuItem(menu, "tableContextMenuItemChartProperties");
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(
                        MainWindowEventCompletion.CaptureAsyncEventCompletion(() => RaiseMenuClick(item)), "chart-properties-show-failure");
                    Assert.IsNotNull(child);
                    Assert.IsTrue(child.ThemeCloseCompleted);
                    Assert.IsFalse(child.IsVisible);
                    Assert.AreEqual(0, calls);
                    Assert.AreEqual(closeDuringShow ? 0 : 1, messages.Messages.Count);
                    string[] failures = capture.Logs.Where(log => log.Contains(path, StringComparison.Ordinal)).ToArray();
                    Assert.AreEqual(1, failures.Length);
                    StringAssert.Contains(failures[0], "chart properties real Show failure");
                    StringAssert.Contains(failures[0], nameof(InvalidOperationException));
                },
                playlistWorkspaceDialogService: messages,
                chartPropertiesManagerFactory: (scope, owner) => new ChartPropertiesWindowManager(owner,
                    (chart, placement) =>
                    {
                        child = new ChartPropertiesShowFaultWindow(new ChartPropertiesViewModel(chart, () =>
                    {
                        Interlocked.Increment(ref calls);
                        return new ChartResourceDiagnostics("", "", [], [], []);
                    }), () => { if (closeDuringShow) { shell?.Close(); } });
                        return child;
                    }, scope.PrepareForOwnedPresentation));
        }
        finally
        {
            LogManager.Flush();
            LogManager.Configuration = previousConfiguration;
        }
        ownedWorkspace.Dispose();
    }

    /// <summary>
    /// 保守の所有者が実行中（再スキャンまたは文字コード操作）のとき、BMSを選択した右クリックメニューの再スキャン・全譜面を再スキャンと、文字化けを修正の7項目
    /// （指定5種・修正済みとしてマーク・文字コード再判定）がすべて操作できず、待機に戻れば同じ選択で再び有効になる。末尾の項目の見出しは文字コード再判定である。
    /// 文字コード操作の実行中に再スキャンの項目が有効のまま、または再スキャンの実行中に文字化けの項目が有効のまま残る誤りと、終了後も無効のまま残る誤りを検出する。
    /// </summary>
    [TestMethod]
    public void CompiledEncodingAndRescanItemsDisabledWhileMaintenanceOwnerIsActive()
    {
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, "CDCDCDCDCDCDCDCDCDCDCDCDCDCDCDCD", typeof(MainWindow).Assembly.Location);
        bool running = false;
        var rescanTerminal = new MainWindowMaintenanceRescanTerminal(
            () => Task.FromResult(MaintenanceRescanStartResult.NotStarted),
            () => running);
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { row };
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };
                void AssertState(bool active)
                {
                    OpenContextMenu(menu);
                    MenuItem parent = FindMenuItem(menu, "tableContextMenuItemFixEncoding");
                    Assert.AreEqual(Visibility.Visible, parent.Visibility);
                    MenuItem[] children = [.. parent.Items.OfType<MenuItem>()];
                    Assert.AreEqual(7, children.Length, "指定5種・修正済みとしてマーク・文字コード再判定の7項目。");
                    Assert.AreEqual(Resources.Mark_fixed, children[5].Header);
                    Assert.AreEqual(Resources.Redetect_encoding, children[6].Header, "文字コード再判定は修正済みとしてマークの後の末尾。");
                    foreach (MenuItem child in children)
                    {
                        Assert.AreEqual(!active, child.IsEnabled && parent.IsEnabled, "文字化けを修正の項目: " + child.Header);
                    }
                    MenuItem scan = FindMenuItem(menu, "tableContextMenuItemFullScanCheck");
                    foreach (string name in new[] { "tableContextMenuItemFullScanCheckSelectedCharts", "tableContextMenuItemFullScanCheckAllCharts" })
                    {
                        MenuItem item = scan.Items.OfType<MenuItem>().First(candidate => candidate.Name == name);
                        Assert.AreEqual(Visibility.Visible, item.Visibility);
                        Assert.AreEqual(!active, item.IsEnabled && scan.IsEnabled, name);
                    }
                }
                AssertState(active: false);
                running = true;
                AssertState(active: true);
                running = false;
                AssertState(active: false);
            },
            maintenanceRescanTerminal: rescanTerminal,
            selectedChartContextMenuTerminals: CreateTerminals());
    }

    /// <summary>
    /// 右クリックの文字化けを修正（指定の先頭・修正済みとしてマーク・文字コード再判定）は、受付後に未完了でHandledを立て、端末の結果を待つ。
    /// 処理の失敗だけを操作失敗として一回報告し、使用中・取消・未開始・完了では報告しない。使用中を汎用の失敗として二重に表示する、失敗を握りつぶす、取消を失敗として表示する、
    /// 終端より前に報告する誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(5)]
    [DataRow(6)]
    public void CompiledEncodingOperationsReportOnlyProcessingFailure(int itemIndex)
    {
        var playlistDialogs = new RecordingRootDialogService();
        LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, "FEFEFEFEFEFEFEFEFEFEFEFEFEFEFEFE", typeof(MainWindow).Assembly.Location);
        var completions = new Queue<TaskCompletionSource<SelectedChartResourceHealthWorkflowResult>>();
        var requests = new List<SelectedChartEncodingRequest>();
        MainWindowSelectedChartEncodingTerminal encoding = new(
            request =>
            {
                requests.Add(request);
                return completions.Peek().Task;
            });

        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
            TestSettingsFactory.CreateIsolatedSettings(),
            (viewModel, window) =>
            {
                var table = (CustomTableView)window.FindName("customTableView");
                table.ItemsSource = new List<object> { row };
                table.SelectRowsByPredicate(_ => true);
                viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                var menu = (ContextMenu)window.FindResource("tableContextMenu");
                menu.PlacementTarget = new FrameworkElement { DataContext = row };
                MenuItem item = FindMenuItem(menu, "tableContextMenuItemFixEncoding").Items.OfType<MenuItem>().ElementAt(itemIndex);
                var failure = new InvalidOperationException("encoding operation failed");
                (SelectedChartResourceHealthWorkflowResult Result, int ExpectedMessages)[] cases =
                [
                    (SelectedChartResourceHealthWorkflowResult.RejectedBusy, 0),
                    (SelectedChartResourceHealthWorkflowResult.CanceledByLibrary, 0),
                    (SelectedChartResourceHealthWorkflowResult.Completed, 0),
                    (SelectedChartResourceHealthWorkflowResult.Failed(failure), 1)
                ];
                foreach ((SelectedChartResourceHealthWorkflowResult result, int expected) in cases)
                {
                    int before = playlistDialogs.MessageRequests.Count;
                    TaskCompletionSource<SelectedChartResourceHealthWorkflowResult> completion = NewCompletion<SelectedChartResourceHealthWorkflowResult>();
                    completions.Clear();
                    completions.Enqueue(completion);
                    RoutedEventArgs args = RaiseMenuClick(item);
                    Assert.IsTrue(args.Handled, "受付後は未完了でもHandledを立てる。");
                    Assert.IsFalse(completion.Task.IsCompleted);
                    Assert.AreEqual(before, playlistDialogs.MessageRequests.Count, "実行の終端までは報告しない。");
                    completion.SetResult(result);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(completion.Task, "encoding-operation-terminal");
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    Assert.AreEqual(expected, playlistDialogs.MessageRequests.Count - before, result.Failure?.Message ?? result.Busy.ToString());
                }
                Assert.AreEqual(Resources.Msg_error_unexpected, playlistDialogs.MessageRequests[^1].MessageBoxText);
                Assert.AreEqual(4, requests.Count);
                Assert.IsTrue(requests.All(request => request.Redetect == (itemIndex == 6)));
                Assert.IsTrue(requests.All(request => request.Encoding == (itemIndex == 0 ? "shift_jis" : string.Empty)));
            },
            selectedChartContextMenuTerminals: CreateTerminals(encoding: encoding),
            playlistWorkspaceDialogService: playlistDialogs);
    }

    /// <summary>
    /// compiledメニューの文字コード再判定を実の保守所有者へ接続し、テストがLを保持した状態で操作したとき、
    /// ownerと画面の通知先に共有した記録用ダイアログへ受付使用中の警告（本文・題名・Exclamation・OK）だけが一度届き、汎用エラーを重ねないことを確認します。
    /// 結果は成功・失敗と区別した使用中で、実行を始めず、拒否後にLが解放済みで、解放だけでは再警告しないことも確認します。
    /// 使用中の黙った拒否、警告の二重表示、使用中を汎用の失敗にする誤り、Lの保持の残存を検出します。
    /// </summary>
    [TestMethod]
    public void CompiledEncodingOperationBusyShowsOneOwningWarning()
    {
        var dialogs = new FileDbReportRecordingDialogs();
        int executions = 0;
        RegularChartListOwnerTestSupport.WithTemporarySongDb(songDbPath =>
        {
            var databaseScope = new ApplicationDatabaseScope();
            BMSLibrary library = new TestBmsLibrary(databaseScope, songDbPath);
            var owner = new ChartMaintenanceWorkflowOwner(
                (_, _, _, _, _) => throw new AssertFailedException("全譜面の実行は使わない。"),
                action => Task.Run(action),
                action => action(),
                dialogs: dialogs,
                executeEncoding: (_, _, _, _, _, _) =>
                {
                    Interlocked.Increment(ref executions);
                    return new MaintenanceWorkflowResult();
                });
            owner.AttachLibrary(library);
            var results = new List<Task<SelectedChartResourceHealthWorkflowResult>>();
            var encoding = new MainWindowSelectedChartEncodingTerminal(request =>
            {
                Task<SelectedChartResourceHealthWorkflowResult> operation = owner.RequestEncodingAsync(request);
                results.Add(operation);
                return operation;
            });
            LibraryChartRow row = CreateChartRow(ChartFileKind.Bms, new string('e', 32), @"C:\selected-busy\encoding.bms");
            MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(
                TestSettingsFactory.CreateIsolatedSettings(),
                (viewModel, window) =>
                {
                    var table = (CustomTableView)window.FindName("customTableView");
                    table.ItemsSource = new List<object> { row };
                    table.SelectRowsByPredicate(_ => true);
                    viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.FolderFilterSelected);
                    var menu = (ContextMenu)window.FindResource("tableContextMenu");
                    menu.PlacementTarget = new FrameworkElement { DataContext = row };
                    MenuItem item = FindMenuItem(menu, "tableContextMenuItemFixEncoding").Items.OfType<MenuItem>().Last();
                    Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable held));
                    using (held)
                    {
                        Task terminal = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => RaiseMenuClick(item));
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "encoding busy event terminal");
                        Task<SelectedChartResourceHealthWorkflowResult> operation = results.Single();
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "encoding busy owner result");
                        SelectedChartResourceHealthWorkflowResult result = operation.Result;
                        Assert.IsFalse(result.Succeeded);
                        Assert.IsTrue(result.Busy, "使用中は成功・取消・失敗と区別します。");
                        Assert.IsNull(result.Failure, "使用中を汎用の失敗にしません。");
                        UiMessageRequest warning = dialogs.Messages.Single();
                        Assert.AreEqual(Resources.Warn_LibraryOperationBusy, warning.MessageBoxText);
                        Assert.AreEqual(Resources.Warning, warning.Caption);
                        Assert.AreEqual(MessageBoxImage.Exclamation, warning.Icon);
                        Assert.AreEqual(MessageBoxButton.OK, warning.Button);
                        Assert.AreEqual(0, dialogs.Messages.Count(message => message.MessageBoxText == Resources.Msg_error_unexpected));
                        Assert.AreEqual(0, Volatile.Read(ref executions), "使用中の要求は実行しない。");
                    }
                    Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable next), "拒否はLを保持し続けません。");
                    next.Dispose();
                    Assert.AreEqual(1, dialogs.Messages.Count, "解放だけでは再警告しません。");
                    Assert.AreEqual(0, Volatile.Read(ref executions), "解放だけでは実行しません。");
                },
                selectedChartContextMenuTerminals: CreateTerminals(encoding: encoding),
                playlistWorkspaceDialogService: dialogs);
            library.RequestShutdown("encoding-busy-menu-test");
        });
    }

    private static MainWindowSelectedChartContextMenuTerminals CreateTerminals(
        MainWindowSelectedChartMutationTerminal? mutation = null,
        MainWindowSelectedChartResourceHealthTerminal? resourceHealth = null,
        MainWindowSelectedChartEncodingTerminal? encoding = null,
        MainWindowSelectedChartAudioConversionTerminal? audio = null,
        MainWindowChartInfoParseFailureRemovalTerminal? chartInfoParseFailureRemoval = null,
        MainWindowScoreViewerTerminal? scoreViewer = null,
        MainWindowSelectedChartExternalActionsTerminal? selectedChartExternalActions = null)
    {
        return new MainWindowSelectedChartContextMenuTerminals(
            mutation ?? new MainWindowSelectedChartMutationTerminal(
                _ => Task.FromResult(SelectedChartMutationResult.Completed),
                _ => Task.FromResult(SelectedChartMutationResult.Completed),
                _ => Task.FromResult(SelectedChartMutationResult.Completed)),
            resourceHealth ?? new MainWindowSelectedChartResourceHealthTerminal(
                _ => Task.FromResult(SelectedChartResourceHealthWorkflowResult.Completed),
                (_, _) => SelectedChartResourceHealthWorkflowResult.Completed),
            encoding ?? new MainWindowSelectedChartEncodingTerminal(
                _ => Task.FromResult(SelectedChartResourceHealthWorkflowResult.Completed)),
            audio ?? new MainWindowSelectedChartAudioConversionTerminal(
                (_, _) => Task.FromResult(SelectedChartAudioConversionResult.Empty)),
            chartInfoParseFailureRemoval ?? new MainWindowChartInfoParseFailureRemovalTerminal(
                _ => new ChartInfoParseFailureRemovalOperation(
                    Task.FromResult(new ChartInfoParseFailureRemovalAcceptance(accepted: false)),
                    Task.FromResult(ChartInfoParseFailureRemovalResult.NotStarted))),
            scoreViewer ?? new MainWindowScoreViewerTerminal(
                (_, _) => Task.FromResult<ScoreViewerRegistrationResult>(null!)),
            selectedChartExternalActions ?? new MainWindowSelectedChartExternalActionsTerminal(
                (_, _) => false,
                (_, _) => { },
                _ => false,
                (_, _) => Task.FromResult(RelatedDocumentQueryReceipt.Unavailable),
                _ => { },
                _ => null,
                _ => new RightClickActionResolution([], []),
                (_, _, _) => ExternalConfiguredActionResult.Failure(
                    ExternalConfiguredActionFailureKind.ActionUnavailable,
                    string.Empty)));
    }

    private sealed class CapturingProgramLaunchGateway(List<ExternalProgramLaunchRequest> requests) : IExternalProgramLaunchGateway
    {
        public ExternalProgramLaunchResult Launch(ExternalProgramLaunchRequest request)
        {
            requests.Add(request);
            return ExternalProgramLaunchResult.Success;
        }
    }

    /// <summary>
    /// 未所持行の右クリックメニューは、メニューを開いた行（選択中の別の行ではない）の本体候補を、フォルダのフルパスの見出しで並べる。
    /// 見出しの「_」はアクセスキーにせずそのまま表示し、選んだ項目は注入された起動の関数へそのパスのまま渡して一度だけ開く。
    /// </summary>
    [TestMethod]
    public void MissingPlaylistBaseCandidateSubmenu_ListsCandidatesAndOpensClickedFolder()
    {
        BaseCandidate[] candidates = [new(@"C:\Lib\a_b", 2), new(@"C:\Lib\Song", 1)];
        var captured = new List<object?>();
        var opened = new List<string>();
        var terminal = new MainWindowPlaylistBaseCandidateTerminal(
            row => { captured.Add(row); return candidates; },
            _ => true,
            path =>
            {
                opened.Add(path);
                return new ExplorerOpenResult { Kind = ExplorerOpenResultKind.OpenedDirectory, RequestedPath = path, OpenedPath = path };
            });
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(TestSettingsFactory.CreateIsolatedSettings(), (viewModel, window) =>
        {
            var table = (CustomTableView)window.FindName("customTableView");
            PlaylistDetailRow missing = CreateMissingPlaylistRow(new string('d', 32));
            LibraryChartRow other = CreateChartRow(ChartFileKind.Bms, new string('e', 32), @"C:\Other\chart.bms");
            table.ItemsSource = new List<object> { missing, other };
            table.SelectRowsByPredicate(row => ReferenceEquals(row, other));
            viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.PlaylistNotOwnedFilterSelected);
            var menu = (ContextMenu)window.FindResource("tableContextMenuPlaylistMissing");
            menu.PlacementTarget = new FrameworkElement { DataContext = missing };
            OpenContextMenu(menu);

            MenuItem submenu = FindMenuItem(menu, "tableContextMenuItemBaseCandidates");
            Assert.AreEqual(Visibility.Visible, submenu.Visibility);
            Assert.AreSame(missing, captured.Single(), "メニューを開いた行の候補を求める。");
            Assert.AreEqual(Resources.Playlist_base_candidates, submenu.Header);
            MenuItem[] items = [.. submenu.Items.OfType<MenuItem>()];
            CollectionAssert.AreEqual(new[] { @"C:\Lib\a_b", @"C:\Lib\Song" }, items.Select(item => item.Header).ToArray());
            Assert.IsTrue(items.All(item => ReferenceEquals(item.HeaderTemplate, LiteralMenuHeader.Template)), "「_」をアクセスキーにしない。");

            Assert.IsTrue(RaiseMenuClick(items[0]).Handled);
            CollectionAssert.AreEqual(new[] { @"C:\Lib\a_b" }, opened);
            Assert.IsTrue(RaiseMenuClick(items[1]).Handled);
            CollectionAssert.AreEqual(new[] { @"C:\Lib\a_b", @"C:\Lib\Song" }, opened);
        }, playlistBaseCandidateTerminal: terminal, selectedChartContextMenuTerminals: CreateTerminals());
    }

    /// <summary>候補が0件（索引が未構築の場合を含む）なら、未所持行のメニューに「本体候補」を表示しない。</summary>
    [TestMethod]
    public void MissingPlaylistBaseCandidateSubmenu_HiddenWithoutCandidates()
    {
        var terminal = new MainWindowPlaylistBaseCandidateTerminal(
            _ => [],
            _ => throw new AssertFailedException("候補がなければフォルダを確認しない。"),
            _ => throw new AssertFailedException("候補がなければフォルダを開かない。"));
        MainWindowPackageMaintenanceTestHarness.RunConstructorOnly(TestSettingsFactory.CreateIsolatedSettings(), (viewModel, window) =>
        {
            var table = (CustomTableView)window.FindName("customTableView");
            PlaylistDetailRow missing = CreateMissingPlaylistRow(new string('d', 32));
            table.ItemsSource = new List<object> { missing };
            table.SelectRowsByPredicate(_ => true);
            viewModel.MainChartList.SetOperationContext(MainViewUpdateMode.PlaylistNotOwnedFilterSelected);
            var menu = (ContextMenu)window.FindResource("tableContextMenuPlaylistMissing");
            menu.PlacementTarget = new FrameworkElement { DataContext = missing };
            OpenContextMenu(menu);

            MenuItem submenu = FindMenuItem(menu, "tableContextMenuItemBaseCandidates");
            Assert.AreEqual(Visibility.Collapsed, submenu.Visibility);
            Assert.AreEqual(0, submenu.Items.Count);
        }, playlistBaseCandidateTerminal: terminal, selectedChartContextMenuTerminals: CreateTerminals());
    }

    private static TaskCompletionSource<T> NewCompletion<T>()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void OpenContextMenu(ContextMenu menu)
    {
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
        TestUiDispatcherHost.ProcessQueuedPresentation();
    }

    private static RoutedEventArgs RaiseMenuClick(MenuItem item)
    {
        var args = new RoutedEventArgs(MenuItem.ClickEvent, item);
        item.RaiseEvent(args);
        return args;
    }

    private static MenuItem FindMenuItem(ItemsControl root, string name)
    {
        MenuItem? item = EnumerateMenuItems(root).FirstOrDefault(candidate => candidate.Name == name);
        if (item != null)
        {
            return item;
        }
        string availableNames = string.Join(", ", EnumerateMenuItems(root).Select(candidate => candidate.Name ?? "<null>"));
        throw new AssertFailedException($"Menu item '{name}' was not found. Menu items: {availableNames}");
    }

    private static IEnumerable<MenuItem> EnumerateMenuItems(ItemsControl root)
    {
        foreach (MenuItem item in root.Items.OfType<MenuItem>())
        {
            yield return item;
            foreach (MenuItem nested in EnumerateMenuItems(item))
            {
                yield return nested;
            }
        }
    }

    private static LibraryChartRow CreateChartRow(ChartFileKind kind, string md5, string path)
    {
        ChartFile chart = new(
            kind,
            path,
            md5,
            new string('a', 64),
            "Context chart",
            "Context chart",
            "Artist",
            string.Empty,
            "Charts",
            string.Empty,
            "7",
            7,
            1,
            null)
        { Token = new OwnedChartToken() };
        return LibraryChartRow.FromChartFile(chart);
    }

    private static PlaylistDetailRow CreateMissingPlaylistRow(string md5)
    {
        var entry = BMSTableEntry.CreateHydratedPlaylistEntry(
            playlistId: 1,
            md5Value: md5,
            sha256Value: new string('b', 64),
            levelValue: null,
            titleValue: "Missing chart",
            artistValue: "Artist",
            folderValue: string.Empty,
            lr2BmsIdValue: string.Empty,
            urlValue: string.Empty,
            urlDiffValue: string.Empty,
            nameDiffValue: string.Empty,
            orgMd5Value: string.Empty,
            addDateValue: null,
            commentValue: string.Empty,
            memoValue: string.Empty,
            isRemovedValue: false);
        ChartFile chart = new(
            ChartFileKind.Bms,
            path: null,
            md5,
            new string('b', 64),
            "Missing chart",
            "Missing chart",
            "Artist",
            string.Empty,
            "Charts",
            string.Empty,
            "7",
            7,
            1,
            null,
            null,
            null);
        return new PlaylistDetailSourceRow(entry, chart).CreateViewRow();
    }

}
