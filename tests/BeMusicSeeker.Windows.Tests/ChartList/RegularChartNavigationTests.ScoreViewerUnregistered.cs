using System.Collections.Frozen;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Wpf.RegularChartNavigationTestFixture;

namespace BeMusicSeeker.Tests;

public sealed partial class RegularChartNavigationTests
{
    /// <summary>
    /// 初回の公開一覧を保留しても実ツリーで他の画面に移れ、再入場は同じ取得に合流する。
    /// 全走査の全譜面と未登録画面を往復すると、実表に全走査の列設定と表示列が復元される。
    /// 取得完了の前に画面またはライブラリを替えると旧候補を採用せず、次の選択は成功済みの公開一覧を使う。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public void ScoreViewerUnregistered_PendingCatalogueJoinsAndAppliesOnlyToCurrentView(bool replaceLibrary)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string root = workspace.RootDirectory;
            ChartFile original = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "original");
            ChartFile published = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "published");
            ChartFile replacement = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "replacement");
            var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var response = new TaskCompletionSource<FrozenSet<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            FrozenSet<string> publicHashes = Hashes(published.Md5);
            var fixture = new ScoreViewerRegistrationShellTestFixture
            {
                PublicHashesRequest = _ =>
                {
                    requested.TrySetResult();
                    return response.Task;
                }
            };
            TestBmsLibrary? originalLibrary = null;
            Settings? settings = null;
            fixture.Run(scope, (vm, window, _) =>
            {
                var screen = new ScoreViewerScreen(vm, window);
                Task? first = null;
                Task? joined = null;
                bool adoptedOldRows = false;
                PropertyChangedEventHandler recordOldRows = (_, args) =>
                {
                    if (args.PropertyName == nameof(MainChartListViewModel.Rows)
                        && vm.MainChartList.Rows is ChartListVirtualView { NormalInput: not null } rows)
                    {
                        adoptedOldRows |= ReadDisplayedPaths(rows).Contains(original.Path);
                    }
                };
                try
                {
                    Await(screen.SelectAllCharts(), "取得前の全走査一覧の選択");
                    screen.AssertPaths(original, published);
                    Assert.AreEqual(CustomTableColumnSettings.ViewKind.FULLSCAN, screen.Table.ColumnsSettings.Kind);
                    string[] fullScanColumns = screen.Table.Columns.Select(column => column.Id).ToArray();

                    screen.SelectUnregisteredAndAwaitLoading(out first, requested.Task);
                    Assert.IsFalse(first.IsCompleted);
                    Assert.AreEqual(CustomTableColumnSettings.ViewKind.STANDARD, screen.Table.ColumnsSettings.Kind);
                    Assert.IsFalse(fullScanColumns.SequenceEqual(screen.Table.Columns.Select(column => column.Id)),
                        "取得保留中の空表には、全走査と異なる標準の表示列を適用します。");

                    Await(screen.SelectAllCharts(), "取得中の別画面への選択");
                    screen.AssertPaths(original, published);
                    Assert.AreEqual(CustomTableColumnSettings.ViewKind.FULLSCAN, screen.Table.ColumnsSettings.Kind);
                    CollectionAssert.AreEqual(fullScanColumns, screen.Table.Columns.Select(column => column.Id).ToArray(),
                        "取得中でも全走査に戻った実表には全走査の表示列が復元されます。");
                    Assert.IsFalse(screen.Register.IsVisible);
                    screen.SelectUnregisteredAndAwaitLoading(out joined);
                    Assert.AreEqual(1, fixture.PublicHashRequestCount);

                    if (replaceLibrary)
                    {
                        Assert.IsNotNull(settings);
                        vm.MainChartList.PropertyChanged += recordOldRows;
                        AttachScoreViewerLibrary(vm, settings, root, [replacement, published], "replacement-library",
                            awaitChanges: false);
                    }
                    else
                    {
                        Await(screen.SelectAllCharts(), "取得完了前の別画面");
                    }

                    response.SetResult(publicHashes);
                    Await(Task.WhenAll(first, joined), "取得と開始済み選択の終端");
                    if (replaceLibrary)
                    {
                        AwaitViewPreparationsOnDispatcher(vm.RegularChartList, "交換先ライブラリの候補採用");
                        Assert.IsTrue(screen.Unregistered.IsSelected);
                        Assert.IsFalse(adoptedOldRows, "ライブラリ交換後に旧候補の表示を採用しました。");
                        vm.MainChartList.PropertyChanged -= recordOldRows;
                        screen.AssertPaths(replacement);
                        Await(screen.SelectAllCharts(), "交換後の通常一覧");
                        screen.AssertPaths(replacement, published);
                    }
                    else
                    {
                        Assert.IsTrue(screen.AllCharts.IsSelected);
                        Assert.IsFalse(screen.Register.IsVisible);
                        screen.AssertPaths(original, published);
                    }

                    Await(screen.SelectUnregistered(), "成功後の未登録画面への再入場");
                    screen.AssertPaths(replaceLibrary ? replacement : original);
                    Assert.IsTrue(screen.Register.IsEnabled);
                    Assert.AreEqual(1, fixture.PublicHashRequestCount);
                    Assert.IsEmpty(fixture.QueriedHashes);
                    Assert.IsEmpty(fixture.Dialogs.MessageRequests);
                }
                finally
                {
                    response.TrySetResult(publicHashes);
                    vm.MainChartList.PropertyChanged -= recordOldRows;
                    try { Await(Task.WhenAll(first ?? Task.CompletedTask, joined ?? Task.CompletedTask), "公開一覧と選択の回収"); }
                    finally { if (replaceLibrary) { originalLibrary?.RequestShutdown("score-viewer-source-replacement-test"); } }
                }
            }, paths: ScoreViewerTestPaths(root), beforeShow: (vm, values) =>
            {
                settings = values;
                originalLibrary = AttachScoreViewerLibrary(vm, values, root, [original, published]);
            });
        });
    }

    /// <summary>
    /// 実プレイリストサマリーから未登録へ移ると、取得保留中から空の通常表と登録用の行を表示する。
    /// 公開一覧が失敗しても旧サマリー表に覆われず画面内に失敗を表示し、検索を変更しても通信を再開しない。
    /// 次の明示選択で取得が成功し、候補が0件なら失敗表示が消えて登録ボタンは無効のままになる。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void ScoreViewerUnregistered_FailedPreparationRetriesOnlyOnExplicitSelection()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string root = workspace.RootDirectory;
            ChartFile published = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "published");
            var summaryPlaylist = new BMSTable { playlist_id = 1, name = "summary before Score Viewer", is_bmt_output = false, entries = [] };
            var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failedResponse = new TaskCompletionSource<FrozenSet<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            int attempts = 0;
            var fixture = new ScoreViewerRegistrationShellTestFixture
            {
                PublicHashesRequest = _ =>
                {
                    if (Interlocked.Increment(ref attempts) != 1) { return Task.FromResult(Hashes(published.Md5)); }
                    requested.TrySetResult();
                    return failedResponse.Task;
                }
            };
            fixture.Run(scope, (vm, window, _) =>
            {
                var screen = new ScoreViewerScreen(vm, window);
                Task? first = null;
                try
                {
                    screen.ShowPlaylistSummary(summaryPlaylist.name);
                    screen.SelectUnregisteredAndAwaitLoading(out first, requested.Task);
                    Assert.IsFalse(first.IsCompleted);
                    screen.AssertEmptyUnregisteredTable();

                    failedResponse.SetException(new IOException("公開一覧の取得失敗"));
                    Await(first, "未登録画面の取得失敗");
                    screen.AssertEmptyUnregisteredTable();
                    Assert.IsTrue(screen.Failure.IsVisible);
                    Assert.AreEqual(Resources.Error_ScoreViewerCataloguePreparation, screen.Failure.Text);
                    Assert.IsFalse(screen.Loading.IsVisible);
                    Assert.IsEmpty(fixture.Dialogs.MessageRequests, "初回失敗は画面内で知らせます。");

                    Await(screen.Search("published"), "失敗後の検索変更");
                    Assert.AreEqual(1, fixture.PublicHashRequestCount);
                    Assert.IsTrue(screen.Failure.IsVisible);

                    Await(screen.SelectAllCharts(), "失敗後の別画面への選択");
                    Await(screen.SelectUnregistered(), "失敗後の未登録画面への明示選択");
                    screen.AssertEmptyUnregisteredTable();
                    Assert.AreEqual(2, fixture.PublicHashRequestCount);
                    Assert.IsFalse(screen.Failure.IsVisible);
                    Assert.IsFalse(screen.Loading.IsVisible);
                    Assert.IsEmpty(fixture.QueriedHashes);
                }
                finally
                {
                    failedResponse.TrySetResult(Hashes());
                    if (first != null) { Await(first, "公開一覧の失敗選択の回収"); }
                }
            }, paths: ScoreViewerTestPaths(root), beforeShow: (vm, settings) =>
                AttachScoreViewerLibrary(vm, settings, root, [published], summaryPlaylist: summaryPlaylist));
        });
    }

    /// <summary>
    /// 実候補画面は公開済み、永続除外、無効MD5、BMSONを除き、同じMD5の別パスを別行で表示する。
    /// 所持差分を表示中と再入場で反映し、実ボタンから登録が判明したMD5は絞り込みにかかわらず全行を候補から除く。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void ScoreViewerUnregistered_CatalogueAndLibraryChangesUpdateDisplayedCandidates()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string root = workspace.RootDirectory;
            ChartFile duplicate = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "duplicate");
            ChartFile otherPath = CopyScoreViewerChart(duplicate, root, "duplicate-copy");
            ChartFile removed = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "removed");
            ChartFile added = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "added");
            ChartFile latest = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "latest");
            ChartFile published = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "published");
            ChartFile excluded = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "permanent-exclusion");
            ChartFile invalid = ScoreViewerRegistrationShellTestFixture.CreateChart(root, "invalid-md5") with { Md5 = "invalid" };
            ChartFile bmson = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = Path.Combine(root, "bmson.bmson"),
                Md5 = new string('c', 32)
            };
            ApplicationPathSnapshot paths = ScoreViewerTestPaths(root);
            Directory.CreateDirectory(paths.DataDirectoryPath);
            File.WriteAllText(paths.ScoreViewerExclusionsPath, $"{excluded.Md5}\tInvalidBms\n");
            var fixture = new ScoreViewerRegistrationShellTestFixture
            {
                PublicHashesRequest = _ => Task.FromResult(Hashes(published.Md5))
            };
            TestBmsLibrary? library = null;
            fixture.Run(scope, (vm, window, _) =>
            {
                Assert.IsNotNull(library);
                var screen = new ScoreViewerScreen(vm, window);
                Await(screen.SelectUnregistered(), "候補画面の初回選択");
                screen.AssertPaths(duplicate, otherPath, removed);
                Assert.IsEmpty(fixture.QueriedHashes);

                library.BmsCharts = [duplicate, otherPath, added, published, excluded, invalid];
                AwaitScoreViewerLibraryChanges(vm, library);
                screen.AssertPaths(duplicate, otherPath, added);

                Await(screen.Search("path:duplicate-copy"), "同MD5の一方への絞り込み");
                screen.AssertPaths(otherPath);
                fixture.ReleaseUpload();
                Await(screen.ClickRegister(), "一行からの実登録");
                AwaitViewPreparationsOnDispatcher(vm.RegularChartList, "登録結果による表示更新");
                Assert.AreEqual(0, screen.Table.RowCount);
                Assert.IsFalse(screen.Register.IsEnabled);
                Assert.AreEqual(Path.GetFileName(otherPath.Path), Path.GetFileName(fixture.Uploads.Single().Path));

                Await(screen.Search(string.Empty), "登録結果の反映後に検索を解除");
                screen.AssertPaths(added);
                Await(screen.SelectAllCharts(), "非表示中の所持変更前の画面移動");
                library.BmsCharts = [duplicate, otherPath, latest, published, excluded, invalid];
                AwaitScoreViewerLibraryChanges(vm, library);
                Await(screen.SelectUnregistered(), "非表示中の所持変更後の再選択");
                screen.AssertPaths(latest);
                Assert.AreEqual(1, fixture.PublicHashRequestCount);
            }, paths: paths, beforeShow: (vm, settings) =>
                library = AttachScoreViewerLibrary(vm, settings, root, [duplicate, otherPath, removed, published, excluded, invalid], bmson: [bmson]));
        });
    }

    /// <summary>
    /// 後発の検索が未採用の間に実ボタンを押すと、採用済みの表から選択外とスクロール外を含む2つのMD5を固定する。
    /// 承諾を待つ間に表の検索が変わっても、同一MD5の送信元は押下時の表示順で最初のパスになり、未描画の行VMは生成しない。
    /// </summary>
    [TestMethod]
    [DataRow(2)]
    [DataRow(12)]
    [DoNotParallelize]
    public void ScoreViewerUnregistered_RegisterUsesAllAppliedRowsWithoutRealizingHiddenRows(int duplicatePathCount)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string root = workspace.RootDirectory;
            ChartFile hiddenAlias = WriteScoreViewerChart(root, "other-sv-alias", "Zulu", "18");
            ChartFile[] displayedAliases = [.. Enumerable.Range(1, duplicatePathCount)
                .Select(index => CopyScoreViewerChart(hiddenAlias, root, $"visible-sv-copy-{index:D2}"))];
            ChartFile offscreen = WriteScoreViewerChart(root, "visible-sv-00-offscreen", "Alpha", "18");
            ChartFile otherKeys = WriteScoreViewerChart(root, "visible-sv-other-keys", "Other keys", "11");
            var confirmationReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var confirmation = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var accept = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Yes);
            var fixture = new ScoreViewerRegistrationShellTestFixture
            {
                PublicHashesRequest = _ => Task.FromResult(Hashes())
            };
            fixture.Dialogs.ConfirmationRequestedHook = _ => confirmationReached.TrySetResult();
            fixture.Dialogs.ConfirmationTaskFactory = _ => confirmation.Task;
            fixture.Run(scope, (vm, window, _) =>
            {
                var screen = new ScoreViewerScreen(vm, window);
                Task? register = null;
                Task? searchB = null;
                Task? searchC = null;
                try
                {
                    screen.Table.Height = screen.Table.HeaderHeight + screen.Table.RowHeight;
                    Await(screen.SelectUnregistered(), "登録候補画面への選択");
                    Await(screen.Search("path:visible-sv-"), "検索A");
                    screen.AssertPaths([.. displayedAliases, offscreen, otherKeys]);
                    vm.ChartFilters.ModeFilter = ChartModeFilter._7KEYS;
                    AwaitViewPreparationsOnDispatcher(vm.RegularChartList, "7鍵フィルターの一覧採用");
                    screen.AssertPaths([.. displayedAliases, offscreen]);
                    vm.MainChartList.RequestSort(nameof(LibraryChartRow.path), ListSortDirection.Descending);
                    AwaitViewPreparationsOnDispatcher(vm.RegularChartList, "パス降順の一覧採用");
                    const int selectedAliasIndex = 1;
                    screen.Table.SetCurrentValue(CustomTableView.SelectedIndexProperty, selectedAliasIndex);
                    ScrollBar vertical = screen.Table.Children.OfType<ScrollBar>().Single(bar => bar.Orientation == Orientation.Vertical);
                    vertical.Value = 0;
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    ChartListVirtualView applied = screen.Applied;
                    Assert.AreSame(vm.MainChartList.Rows, applied);
                    string[] appliedPaths = ReadDisplayedPaths(applied);
                    var aliasPaths = displayedAliases.Select(chart => chart.Path).ToHashSet(StringComparer.Ordinal);
                    string expectedAliasPath = appliedPaths.First(aliasPaths.Contains);
                    Assert.AreNotEqual(expectedAliasPath, displayedAliases[0].Path, "元の入力順と表示順を変えます。");
                    Assert.AreNotEqual(expectedAliasPath, appliedPaths[selectedAliasIndex], "表示順の先頭とは別の同一MD5行を選択します。");
                    Assert.AreEqual(offscreen.Path, appliedPaths[^1]);
                    Assert.AreEqual(0, screen.Table.FirstVisibleRowIndex);
                    Assert.IsTrue(appliedPaths.Length - 1 >= screen.Table.CalculateDrawableRowCapacity(),
                        "別MD5の譜面はスクロール外に配置します。");
                    Assert.IsTrue(screen.Table.IsRowSelected(selectedAliasIndex));
                    Assert.IsFalse(screen.Table.IsRowSelected(appliedPaths.Length - 1));
                    int realizedBefore = applied.RealizedRowCount;
                    if (duplicatePathCount > 2)
                    {
                        Assert.IsLessThan(applied.Count, realizedBefore, "比較用に未実体化の候補を残します。");
                    }
                    Assert.IsTrue(screen.Register.IsEnabled);

                    // UIへ制御を返す前に押すため、検索Bの完成が速くてもBの表は採用されていません。
                    searchB = screen.Search("path:other-sv-alias");
                    Assert.AreSame(applied, screen.Table.ItemsSource);
                    register = screen.ClickRegister();
                    Assert.AreEqual(realizedBefore, applied.RealizedRowCount, "対象固定で未描画行を実体化しました。");

                    Await(searchB, "押下前に入力した検索Bの一覧採用");
                    screen.AssertPaths(hiddenAlias);
                    AwaitNotification(confirmationReached.Task, register, "表示譜面の登録確認");
                    Assert.AreEqual(string.Format(Resources.Msg_RegisterDisplayedScoreViewerCandidates, 2),
                        fixture.Dialogs.ConfirmationRequests.Single().MessageBoxText);
                    searchC = screen.Search("title:missing");
                    Await(searchC, "押下後に入力した検索Cの一覧採用");
                    Assert.AreEqual(0, screen.Table.RowCount);
                    fixture.ReleaseUpload();
                    confirmation.SetResult(accept);
                    Await(register, "登録ボタンの実終端");

                    CollectionAssert.AreEquivalent(new[] { hiddenAlias.Md5, offscreen.Md5 }, fixture.QueriedHashes.ToArray());
                    Assert.HasCount(2, fixture.Uploads);
                    var sent = fixture.Uploads.ToDictionary(upload => Convert.ToHexStringLower(MD5.HashData(upload.Bytes)));
                    ScoreViewerRegistrationShellTestFixture.UploadRequest sentAlias = sent[hiddenAlias.Md5];
                    Assert.AreEqual(Path.GetFileName(expectedAliasPath), Path.GetFileName(sentAlias.Path),
                        "採用済み一覧の表示順で同一MD5の最初のパスを使います。");
                    CollectionAssert.AreEqual(File.ReadAllBytes(expectedAliasPath), sentAlias.Bytes);
                    Assert.AreEqual(Path.GetFileName(offscreen.Path), Path.GetFileName(sent[offscreen.Md5].Path));
                    CollectionAssert.AreEqual(File.ReadAllBytes(offscreen.Path), sent[offscreen.Md5].Bytes);
                    CollectionAssert.AreEqual(new[] { Resources.Msg_success_register_chart },
                        fixture.Dialogs.MessageRequests.Select(request => request.MessageBoxText).ToArray());
                    Assert.IsEmpty(fixture.ShellRequests);
                }
                finally
                {
                    confirmation.TrySetResult(accept);
                    fixture.ReleaseUpload();
                    Await(Task.WhenAll(register ?? Task.CompletedTask, searchB ?? Task.CompletedTask, searchC ?? Task.CompletedTask),
                        "確認・登録・検索の回収");
                }
            }, paths: ScoreViewerTestPaths(root), beforeShow: (vm, settings) =>
                AttachScoreViewerLibrary(vm, settings, root, [hiddenAlias, .. displayedAliases, offscreen, otherKeys]));
        });
    }

    private static FrozenSet<string> Hashes(params string[] hashes) => hashes.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static ApplicationPathSnapshot ScoreViewerTestPaths(string root)
    {
        ApplicationPathSnapshot current = ApplicationPathPolicy.Current;
        return ApplicationPathSnapshot.FromLayout(current.ExecutablePath, current.AssetsDirectory, Path.Combine(root, "profile"),
            current.LanguageDirectory, current.TempDirectory, current.LegacySettingsDirectory);
    }

    private static TestBmsLibrary AttachScoreViewerLibrary(MainWindowViewModel vm, Settings settings, string root,
        ChartFile[] bms, string directory = "initial-library", ChartFile[]? bmson = null, bool awaitChanges = true,
        BMSTable? summaryPlaylist = null)
    {
        string libraryRoot = Path.Combine(root, directory);
        Directory.CreateDirectory(libraryRoot);
        ApplicationDatabaseScope databaseScope = MainWindowViewModelTestFactory.GetComposition(vm).DatabaseScope;
        string songDb = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, libraryRoot);
        TestBmsLibrary library = MainWindowViewModelTestFactory.CreateLibrary(databaseScope, songDb, settings, vm);
        library.BmsCharts = bms;
        library.BmsonCharts = bmson ?? [];
        TestBmsPlaylist playlist = MainWindowViewModelTestFactory.CreatePlaylist(databaseScope, songDb, settings, library: library);
        if (summaryPlaylist != null) { playlist.BMSTables = [summaryPlaylist]; }
        IStartupLibraryApplicationPort application = vm;
        application.AttachStartupLibrary(library);
        application.AttachStartupServices(new StartupLibraryServices(
            StartupLibraryConstructionTestSupport.CreateProfile(root, songDb), library, playlist));
        vm.MaintenanceTree.AttachLibrary(library);
        if (awaitChanges) { AwaitScoreViewerLibraryChanges(vm, library); }
        return library;
    }

    private static void AwaitScoreViewerLibraryChanges(MainWindowViewModel vm, TestBmsLibrary library)
    {
        Await(vm.RegularChartList.DeliverPendingLibraryChangesAsync(library, CancellationToken.None), "所持差分の配送");
        AwaitViewPreparationsOnDispatcher(vm.RegularChartList, "所持差分の画面採用");
    }

    private static ChartFile WriteScoreViewerChart(string root, string name, string title, string channel)
    {
        string path = Path.Combine(root, name + ".bms");
        File.WriteAllText(path, $"#PLAYER 1\n#TITLE {title}\n#BPM 120\n#001{channel}:01\n");
        return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
    }

    private static ChartFile CopyScoreViewerChart(ChartFile source, string root, string name)
    {
        string path = Path.Combine(root, name + ".bms");
        File.Copy(source.Path, path);
        return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
    }

    // 現在の表示順を所持tokenから読む。IListの要素取得は表明で行VMを生成してしまう。
    private static string[] ReadDisplayedPaths(ChartListVirtualView rows)
    {
        string[] paths = new string[rows.Count];
        for (int index = 0; index < paths.Length; index++)
        {
            Assert.IsTrue(rows.NormalInput.Snapshot.TryGetChart(rows.GetNormalTokenAt(index), out ChartFile chart, out _));
            paths[index] = chart.Path;
        }
        return paths;
    }

    private static void Await(Task task, string stage) => TestUiDispatcherHost.AwaitTaskOnDispatcher(task, stage);

    private static void AwaitNotification(Task notification, Task operation, string stage) =>
        Await(TestUiDispatcherHost.AwaitNotificationAsync(notification, operation, stage), stage);

    /// <summary>実XAMLの選択・押下と通常一覧への接続を使い、入力から開始した実Taskを回収します。</summary>
    private sealed class ScoreViewerScreen(MainWindowViewModel vm, MainWindow window)
    {
        internal TreeViewItem AllCharts { get; } = Named<TreeViewItem>(window, "treeViewItemFullScanCheckAllCharts");
        internal TreeViewItem Unregistered { get; } = Named<TreeViewItem>(window, "scoreViewerUnregisteredTreeItem");
        internal Button Register { get; } = Named<Button>(window, "registerDisplayedScoreViewerChartsButton");
        internal TextBlock Loading { get; } = Named<TextBlock>(window, "scoreViewerCatalogueLoadingText");
        internal TextBlock Failure { get; } = Named<TextBlock>(window, "scoreViewerCatalogueFailureText");
        internal CustomTableView Table { get; } = Named<CustomTableView>(window, "customTableView");
        private CustomTableView PlaylistSummary { get; } = Named<CustomTableView>(window, "customTablePlaylistSummary");
        internal ChartListVirtualView Applied => Assert.IsInstanceOfType<ChartListVirtualView>(Table.ItemsSource);

        internal Task SelectAllCharts()
        {
            Named<TreeViewItem>(window, "treeViewItemFullScanCheck").IsExpanded = true;
            TestUiDispatcherHost.ProcessQueuedPresentation();
            return MainWindowEventCompletion.CaptureAsyncEventCompletion(() => AllCharts.IsSelected = true);
        }
        internal Task SelectUnregistered() => MainWindowEventCompletion.CaptureAsyncEventCompletion(() => Unregistered.IsSelected = true);
        internal Task ClickRegister() => MainWindowEventCompletion.CaptureAsyncEventCompletion(
            () => Register.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, Register)));

        internal void ShowPlaylistSummary(string playlistName)
        {
            Task? build = null;
            void CaptureBuild(long generation, Task work) => build = work;
            vm.PlaylistWorkspace.PlaylistSummaryBuildStarted += CaptureBuild;
            try
            {
                Named<TreeViewItem>(window, "treeViewItemPlaylist").IsSelected = true;
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.IsNotNull(build, "実ツリーのプレイリスト選択からサマリー集計を開始します。");
                Await(build, "プレイリストサマリーの画面採用");
            }
            finally { vm.PlaylistWorkspace.PlaylistSummaryBuildStarted -= CaptureBuild; }
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.IsTrue(PlaylistSummary.IsVisible);
            Assert.IsFalse(Table.IsVisible);
            Assert.AreEqual(playlistName, vm.PlaylistWorkspace.PlaylistSummaryView.Single().Name);
            Assert.AreEqual(1, PlaylistSummary.RowCount);
        }

        internal Task Search(string keyword)
        {
            Task? started = null;
            void Observe(string value, Task<RegularChartListEntryResult> work)
            {
                if (value == keyword) { started = work; }
            }
            vm.RegularKeywordRefreshStarted += Observe;
            try
            {
                KeywordSearchEditor editor = Named<KeywordSearchEditor>(window, "KeywordSearchEditor");
                editor.SetCurrentValue(KeywordSearchEditor.TextProperty, keyword);
                editor.GetBindingExpression(KeywordSearchEditor.TextProperty)?.UpdateSource();
                return started ?? throw new AssertFailedException("検索欄から通常一覧の検索が開始しませんでした。");
            }
            finally { vm.RegularKeywordRefreshStarted -= Observe; }
        }

        internal void SelectUnregisteredAndAwaitLoading(out Task selection, Task? requestEntered = null)
        {
            var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            DependencyPropertyChangedEventHandler observe = (_, args) =>
            {
                if (args.NewValue is true) { visible.TrySetResult(); }
            };
            Loading.IsVisibleChanged += observe;
            try
            {
                selection = SelectUnregistered();
                if (Loading.IsVisible) { visible.TrySetResult(); }
                if (requestEntered != null) { AwaitNotification(requestEntered, selection, "公開一覧の初回取得"); }
                const string stage = "公開一覧の読み込み表示";
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                    TestUiDispatcherHost.AwaitNotificationAsync(visible.Task, selection, stage), stage);
            }
            finally { Loading.IsVisibleChanged -= observe; }
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.IsTrue(Unregistered.IsSelected);
            Assert.IsTrue(Loading.IsVisible);
            Assert.AreEqual(Resources.ScoreViewerCatalogueLoading, Loading.Text);
            Assert.IsFalse(Failure.IsVisible);
            Assert.IsTrue(Register.IsVisible);
            Assert.IsFalse(Register.IsEnabled);
        }

        internal void AssertEmptyUnregisteredTable()
        {
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.IsFalse(PlaylistSummary.IsVisible);
            Assert.IsTrue(Table.IsVisible);
            Assert.AreEqual(0, Table.RowCount);
            Assert.IsTrue(Register.IsVisible);
            Assert.IsFalse(Register.IsEnabled);
        }

        internal void AssertPaths(params ChartFile[] expected)
        {
            TestUiDispatcherHost.ProcessQueuedPresentation();
            CollectionAssert.AreEquivalent(expected.Select(chart => chart.Path).ToArray(), ReadDisplayedPaths(Applied));
        }

        private static T Named<T>(MainWindow window, string name) where T : FrameworkElement
            => Assert.IsInstanceOfType<T>(window.FindName(name));
    }
}
