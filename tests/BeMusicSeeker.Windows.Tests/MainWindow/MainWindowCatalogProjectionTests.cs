using System.Collections;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Tests;


/// <summary>標準構成の初期化・実走査保存・通知・通常一覧とプレイリスト表示の接続を検証します。</summary>
[TestClass]
[TestCategory("Windows.Shell")]
[DoNotParallelize] // 標準構成の共有通知購読をshutdownで解放するまで所有します。
public sealed class MainWindowCatalogProjectionTests
{
    /// <summary>確定済みBMZ設定で通常一覧と履歴を表示し、同秒プレイの選択が同じ取得組の再投影でだけ保持されることを確認します。</summary>
    [TestMethod]
    public void InitializeAsync_ProjectsBmzScoresAndPlayHistoryFromSavedSettings()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string music = Directory.CreateDirectory(workspace.GetPath("music")).FullName;
        string chartPath = Path.Combine(music, "owned.bms");
        File.WriteAllText(chartPath, "#PLAYER 1\n#TITLE Owned BMZ chart\n#ARTIST Fixture\n#BPM 120\n#00111:01\n");
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(chartPath)));
        var fixture = new BmzPlayHistoryTestFixture(workspace, sha256);
        var scanner = new ReloadScanner(music);
        scanner.Capture(chartPath);
        var paths = ApplicationPathSnapshot.FromExecutablePath(workspace.GetPath("BeMusicSeeker.exe"));
        Directory.CreateDirectory(paths.DataDirectoryPath);
        string settingsPath = workspace.GetPath("user.config");
        Settings saved = TestSettingsFactory.OpenSettings(settingsPath);
        saved.OperationModeLR2DB = false;
        saved.StartupSelectInstallPending = false;
        saved.BMSRootPath = music;
        saved.StandaloneBmsRootPaths = music;
        saved.BMSInstallDir = music;
        saved.ScanBmsFilesOnStartup = true;
        saved.SkipInitPlaylistLoad = true;
        saved.EnablePlaylistUrlCompletion = false;
        saved.EnableBeatorajaBmtOutput = false;
        saved.ScoreSource = ActiveScoreSource.Bmz;
        saved.BmzDataDirectory = fixture.DataDirectory;
        saved.BmzProfileId = BmzPlayHistoryTestFixture.ProfileId;
        saved.UsePlayeruBMplay = false;
        saved.UsePlayerLR2body = false;
        saved.UsePlayerBMIIDXView = false;
        saved.IsLR2BackupEnabled = false;
        saved.TableListURL = UnreachableHttpEndpoint.TableListUrl;
        saved.Save();

        TestUiDispatcherHost.Invoke(() =>
        {
            var dialogs = new StartupCompletionTestFixture.CompletionDialogs();
            Settings settings = TestSettingsFactory.OpenSettings(settingsPath);
            var composition = new ApplicationComposition(settingsEditSession: new NoOpSettingsEditSession(settings),
                uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: new TestApplicationLifetime(firstStartup: false),
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(), runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(paths),
                chartFileScanner: scanner, rootFileEnumerator: new FastRootFileEnumerator(),
                fileDbMutationDialogService: dialogs, settingsDialogService: dialogs, playlistWorkspaceDialogService: dialogs,
                dialogService: UndeclaredDialogs.Create());
            StartupLibraryConstructionTestSupport.CreateSongDatabase(composition.DatabaseScope, paths.StandaloneSongDbPath);
            PlaylistPersistenceRepository.EnsureSchema(composition.DatabaseScope, paths.StandaloneSongDbPath);
            var owner = new MainWindowViewModel(composition, composition);
            try
            {
                Task<bool> initialization = owner.InitializeAsync();
                Await(initialization, "bmz-play-history-startup");
                Assert.IsTrue(initialization.GetAwaiter().GetResult());
                Await(StartupCompletionTestFixture.WaitForStartupBackgroundTerminalAsync(owner), "bmz-play-history-startup-background");

                RegularChartListOwner regular = Field<RegularChartListOwner>(owner, "regularChartListOwner");
                var arrived = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler<RegularChartTreeNavigationPresentationRequestedEventArgs> requested = (_, args) => arrived.TrySetResult(args.Presentation);
                regular.TreeNavigationPresentationRequested += requested;
                try
                {
                    Assert.IsTrue(regular.NavigateTree(null));
                    Await(arrived.Task, "bmz-play-history-normal-request");
                    Await(arrived.Task.GetAwaiter().GetResult(), "bmz-play-history-normal-presentation");
                }
                finally { regular.TreeNavigationPresentationRequested -= requested; }
                LibraryChartRow normal = owner.MainChartList.Rows.Cast<LibraryChartRow>().Single();
                Assert.AreEqual(chartPath, normal.path);
                Assert.AreEqual(ClearType.HARD, normal.Chart.Score.Clear);
                Assert.AreEqual(180, normal.Chart.Score.Score);
                Assert.AreEqual(RankType.A, normal.Chart.Score.Rank);

                var period = PlayHistoryPeriodRequest.CreateDay(2026, 11, 26, BmzPlayHistoryTestFixture.Zone);
                PlayHistoryVirtualView historyView = ApplyHistoryRows(
                    () => owner.PlayHistory.ActivatePeriod(period, string.Empty), "bmz-play-history-presentation");
                PlayHistoryRow[] rows = historyView.Cast<PlayHistoryRow>().ToArray();
                Assert.AreEqual(4, rows.Length);
                Assert.AreEqual(chartPath, rows.Single(row => row.HistoryId == 11).Path);
                Assert.AreEqual(chartPath, rows.Single(row => row.HistoryId == 12).Path);
                Assert.IsNull(rows.Single(row => row.HistoryId == 14).ResolvedChart);
                Assert.AreEqual("8", Card(Resources.Play_history_summary_play_count));
                Assert.AreEqual("163", Card(Resources.Play_history_summary_judge_count));
                Assert.AreEqual("2:28", Card(Resources.Play_history_summary_playtime));

                ScorePlayHistorySnapshot acquisition = owner.PlayHistory.SnapshotActiveRequest().SourceSnapshot;
                BmzPlayHistoryReadResult? history = acquisition.Bmz;
                Assert.IsNotNull(history);
                BmzPlayHistoryRecord first = history.Rows.Single(row => row.HistoryId == 11);
                BmzPlayHistoryRecord selected = history.Rows.Single(row => row.HistoryId == 12);
                Assert.AreEqual(first.PlayedAt, selected.PlayedAt);
                Assert.AreEqual(first.Sha256, selected.Sha256);
                Assert.AreSame(first, historyView.GetSelectionIdentity(Array.FindIndex(rows, row => row.HistoryId == 11)));
                int selectedIndex = Array.FindIndex(rows, row => row.HistoryId == 12);
                Assert.AreSame(selected, historyView.GetSelectionIdentity(selectedIndex));
                owner.MainChartList.SelectedIndex = selectedIndex;

                bool restorationWithinAcquisition = false;
                void ObserveRestoration(object? sender, MainChartListSelectionRestoration args)
                {
                    restorationWithinAcquisition |= args.Rows is PlayHistoryVirtualView candidate
                        && historyView.SharesSelectionIdentityScope(candidate);
                }
                string movedChartPath = Path.Combine(music, "moved.bms");
                File.Move(chartPath, movedChartPath);
                scanner.Capture(movedChartPath);
                owner.MainChartList.RowsSelectionPreserving += ObserveRestoration;
                PlayHistoryVirtualView reprojected;
                try
                {
                    reprojected = ApplyHistoryRows(
                        () => Await(owner.ReloadFileDiffAsync(), "bmz-selection-file-reload"), "bmz-selection-reprojection");
                }
                finally { owner.MainChartList.RowsSelectionPreserving -= ObserveRestoration; }

                Assert.IsTrue(restorationWithinAcquisition);
                Assert.AreSame(acquisition, owner.PlayHistory.SnapshotActiveRequest().SourceSnapshot);
                int restoredIndex = reprojected.IndexOfSelectionIdentity(selected);
                Assert.IsTrue(restoredIndex >= 0);
                Assert.AreSame(selected, reprojected.GetSelectionIdentity(restoredIndex));
                var restored = (PlayHistoryRow)reprojected[restoredIndex];
                Assert.AreEqual(12L, restored.HistoryId);
                Assert.AreEqual(movedChartPath, restored.Path);
                Assert.AreEqual(restoredIndex, owner.MainChartList.SelectedIndex);

                PlayHistoryVirtualView reacquired = ApplyHistoryRows(
                    () => Await(owner.ReloadScoresOnlyAsync(), "bmz-selection-score-reload"), "bmz-selection-new-acquisition");
                ScorePlayHistorySnapshot newAcquisition = owner.PlayHistory.SnapshotActiveRequest().SourceSnapshot;
                Assert.AreNotSame(acquisition, newAcquisition);
                Assert.AreEqual(4, reacquired.Count);
                int newIndex = Array.FindIndex(reacquired.Cast<PlayHistoryRow>().ToArray(), row => row.HistoryId == 12);
                Assert.IsTrue(newIndex >= 0);
                var newRecord = (BmzPlayHistoryRecord)reacquired.GetSelectionIdentity(newIndex);
                Assert.AreEqual(selected, newRecord);
                Assert.AreNotSame(selected, newRecord);
                Assert.AreEqual(-1, reacquired.IndexOfSelectionIdentity(selected));
                Assert.AreEqual(-1, owner.MainChartList.SelectedIndex);

                PlayHistoryVirtualView ApplyHistoryRows(Action update, string reason)
                {
                    var adopted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    IList previous = owner.MainChartList.Rows;
                    void RowsAdopted(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (args.PropertyName == nameof(MainChartListViewModel.Rows)
                            && owner.MainChartList.Rows is PlayHistoryVirtualView candidate && !ReferenceEquals(previous, candidate))
                        {
                            adopted.TrySetResult();
                        }
                    }
                    owner.MainChartList.PropertyChanged += RowsAdopted;
                    try
                    {
                        update();
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(adopted.Task, reason);
                        return (PlayHistoryVirtualView)owner.MainChartList.Rows;
                    }
                    finally { owner.MainChartList.PropertyChanged -= RowsAdopted; }
                }

                string Card(string label) => owner.PlayHistory.SummaryCards.Single(card => card.Label == label).Value;
            }
            finally
            {
                try { Await(owner.ShellShutdownWorkflow.RequestWindowCloseAsync(), "bmz-play-history-shutdown"); }
                finally { owner.SettingDialog.Dispose(); }
            }
        });
    }

    /// <summary>二配置の削除・最後の配置の削除・再加入が実手動リロードから全表示へ収束し、エントリー保存値を変えないことを確認します。譜面の確定と通知の配送が済んだ後に参照の反映が失敗した再読込みでも、元の例外を返す時点で一覧が確定後の譜面を示し、次の再読込みも通ることを確認します。</summary>
    /// <remarks>失敗の段階は、未配送の通知が残るときだけ再表示する誤りを検出します。通知欠落と画面接続の誤りを観測するため、Windowなしの実Dispatcherで標準構成とDBを動かします。通常ルートの表示完了は要求が返すTaskから確認し、外部の譜面発見だけを完全な捕捉入力へ代替します。</remarks>
    [TestMethod]
    public void ManualReload_StandardCompositionConvergesNormalDetailAndSummary()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var databaseScope = new ApplicationDatabaseScope();
        TestUiDispatcherHost.Invoke(() =>
        {
            string root = Path.Combine(migrationWorkspace.RootDirectory, "CatalogProjection-" + Guid.NewGuid().ToString("N"));
            string music = Path.Combine(root, "Music");
            Directory.CreateDirectory(music);
            string first = Path.Combine(music, "first.bms");
            string second = Path.Combine(music, "second.bms");
            string keep = Path.Combine(music, "keep.bms");
            const string ownedContents = "#PLAYER 1\n#TITLE Owned chart\n#ARTIST Fixture\n#BPM 120\n#00111:01\n";
            File.WriteAllText(first, ownedContents);
            File.WriteAllText(second, ownedContents);
            File.WriteAllText(keep, "#PLAYER 1\n#TITLE Keep\n#ARTIST Fixture\n#BPM 120\n#00111:0101\n");
            var scanner = new ReloadScanner(music);
            scanner.Capture(first, second, keep);
            string beatoraja = Directory.CreateDirectory(Path.Combine(root, "beatoraja")).FullName;
            File.WriteAllText(Path.Combine(beatoraja, "beatoraja.jar"), string.Empty);
            File.WriteAllText(Path.Combine(beatoraja, BeatorajaConfigService.ConfigFileName), "{}");
            string player = Directory.CreateDirectory(Path.Combine(beatoraja, "player", "fixture")).FullName;
            string scorePath = Path.Combine(player, "score.db");
            string historyHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(first)));
            using (SQLiteConnectionEx score = databaseScope.OpenProviderConnection(scorePath))
            {
                score.Execute("CREATE TABLE score (sha256 TEXT, mode INTEGER, clear INTEGER, epg INTEGER, lpg INTEGER, egr INTEGER, lgr INTEGER, notes INTEGER, combo INTEGER, minbp INTEGER, playcount INTEGER, clearcount INTEGER)");
                score.Execute("CREATE TABLE player (date INTEGER PRIMARY KEY, playcount INTEGER, epg INTEGER, lpg INTEGER, egr INTEGER, lgr INTEGER, egd INTEGER, lgd INTEGER, ebd INTEGER, lbd INTEGER, epr INTEGER, lpr INTEGER, ems INTEGER, lms INTEGER, playtime INTEGER)");
                score.Execute("INSERT INTO player VALUES (1000, 1, 100, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 60)");
            }
            using (SQLiteConnectionEx log = databaseScope.OpenProviderConnection(Path.Combine(player, "scorelog.db")))
            {
                log.Execute("CREATE TABLE scorelog (sha256 TEXT, mode INTEGER, clear INTEGER, oldclear INTEGER, score INTEGER, oldscore INTEGER, combo INTEGER, oldcombo INTEGER, minbp INTEGER, oldminbp INTEGER, date INTEGER)");
                log.Execute("INSERT INTO scorelog VALUES (?, 0, 4, 0, 100, 0, 50, 0, 10, 20, 1000)", historyHash);
            }
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = music;
                values.StandaloneBmsRootPaths = music;
                values.BMSInstallDir = music;
                values.ScanBmsFilesOnStartup = true;
                values.SkipInitPlaylistLoad = true;
                values.EnablePlaylistUrlCompletion = false;
                values.EnableBeatorajaBmtOutput = false;
                values.ScoreSource = ActiveScoreSource.Lr2;
                values.BeatorajaRootPath = beatoraja;
                values.BeatorajaPlayerId = "fixture";
                values.BeatorajaScoreDbPath = scorePath;
                values.UsePlayeruBMplay = false;
                values.UsePlayerLR2body = false;
                values.UsePlayerBMIIDXView = false;
                values.IsLR2BackupEnabled = false;
                values.TableListURL = UnreachableHttpEndpoint.TableListUrl;
            });
            var paths = ApplicationPathSnapshot.FromExecutablePath(Path.Combine(root, "BeMusicSeeker.exe"));
            Directory.CreateDirectory(paths.DataDirectoryPath);
            string hash = Convert.ToHexStringLower(MD5.HashData(File.ReadAllBytes(first)));
            var entry = new BMSTableEntry { playlist_id = 1, md5 = hash, title = "Saved entry", artist = "Saved artist", level = 12, folder = "Local", memo = "Saved memo" };
            var savedTable = new BMSTable
            {
                playlist_id = 1,
                name = "Local table",
                symbol = "L",
                is_external_sync = false,
                ignore_folder_output = LR2SongDBExtended.playlist.CustomFolderType.AllFolders,
                entries = [entry]
            };
            var dialogs = new StartupCompletionTestFixture.CompletionDialogs();
            var delayedUi = new DelayedDrainUiScheduler(new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher));
            var composition = new ApplicationComposition(settingsEditSession: new NoOpSettingsEditSession(settings),
                uiScheduler: delayedUi,
                applicationLifetime: new TestApplicationLifetime(firstStartup: false),
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(), runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(paths),
                chartFileScanner: scanner, rootFileEnumerator: new FastRootFileEnumerator(),
                fileDbMutationDialogService: dialogs, settingsDialogService: dialogs, playlistWorkspaceDialogService: dialogs,
                dialogService: UndeclaredDialogs.Create());
            StartupLibraryConstructionTestSupport.CreateSongDatabase(composition.DatabaseScope, paths.StandaloneSongDbPath);
            PlaylistPersistenceRepository.EnsureSchema(composition.DatabaseScope, paths.StandaloneSongDbPath);
            new PlaylistPersistenceRepository(composition.DatabaseScope, paths.StandaloneSongDbPath).ReplaceTablesWithEntries([savedTable]);
            MainWindowViewModel? created = null;
            Exception? nextReferenceFailure = null;
            int referenceFailuresAfterDelivery = 0;
            // 差分と出力は標準構成と同じ実処理へ渡し、参照の反映だけを指定した一回に限り失敗させる。
            var reloadWorkflow = new FileDiffReloadWorkflowOwner(
                request => Task.Run(() => Files().ReloadFileDiff(request.Capability, request.WarningObserver, request.SearchRoots)),
                (request, pathChange) => Task.Run(() => Tables().SynchronizeNormalOutputBasePathChangeAsync(pathChange, request.Reason, request.Capability.PlaylistCapability)),
                ApplyReferencesAsync);
            var owner = new MainWindowViewModel(composition, composition, fileDiffReloadWorkflow: reloadWorkflow);
            created = owner;
            BMSLibrary Files() => Field<BMSLibrary>(created ?? throw new AssertFailedException(), "files");
            BMSPlaylist Tables() => Field<BMSPlaylist>(created ?? throw new AssertFailedException(), "tables");
            async Task ApplyReferencesAsync()
            {
                if (Interlocked.Exchange(ref nextReferenceFailure, null) is not { } failure)
                {
                    await Tables().ApplyRequiredLibraryReferencesAsync();
                    return;
                }
                await Field<RegularChartListOwner>(created ?? throw new AssertFailedException(), "regularChartListOwner")
                    .DeliverPendingLibraryChangesAsync(Files(), CancellationToken.None);
                referenceFailuresAfterDelivery++;
                throw failure;
            }
            try
            {
                Task<bool> initialization = owner.InitializeAsync();
                Await(initialization, "catalog-projection-startup");
                Assert.IsTrue(initialization.GetAwaiter().GetResult());
                Await(StartupCompletionTestFixture.WaitForStartupBackgroundTerminalAsync(owner), "catalog-projection-startup-background");
                BMSPlaylist store = Field<BMSPlaylist>(owner, "tables");
                RegularChartListOwner regular = Field<RegularChartListOwner>(owner, "regularChartListOwner");
                ShowNormal();
                AssertNormal(first, second, keep);
                BMSTable table = store.BMSTables.Single(item => item.playlist_id == savedTable.playlist_id);
                string[] saved = ReadSavedEntries();
                ShowDetail();
                Assert.IsTrue(Detail().IsOwned);
                AssertSummary(1);
                ShowNormal();

                File.Delete(first);
                scanner.Capture(second, keep);
                Reload();
                AssertNormal(second, keep);
                ShowDetail();
                Assert.IsTrue(Detail().IsOwned);
                Assert.AreEqual(second, Detail().path);

                File.Delete(second);
                scanner.Capture(keep);
                Reload();
                Assert.IsFalse(Detail().IsOwned);
                Assert.AreEqual(string.Empty, Detail().path);
                Assert.AreEqual("Saved entry", Detail().Title);
                Assert.AreEqual("12", Detail().Level);
                Assert.IsTrue(GridRowResolver.TryGetChartOperationTarget(Detail(), out ChartOperationTarget missing));
                Assert.IsFalse(missing.HasCapability(ChartOperationCapabilities.OpenFile));
                owner.PlaylistWorkspace.RequestDetailSelection(table, PlaylistFolderNode.CreateSpecial(PlaylistFolderNodeSpecialKind.NotOwned));
                Await(owner.PlaylistWorkspace.WaitForDetailBuildIdleAsync(), "catalog-projection-missing");
                Assert.AreEqual(1, owner.MainChartList.Rows.Count);
                AssertSummary(0);
                ShowNormal();
                AssertNormal(keep);

                string retained = Path.Combine(music, "retained.bms");
                File.WriteAllText(retained, "#PLAYER 1\n#TITLE Retained\n#ARTIST Fixture\n#BPM 120\n#00111:010101\n");
                scanner.Capture(keep, retained);
                var referenceFailure = new IOException("catalog projection reference failure");
                nextReferenceFailure = referenceFailure;
                Assert.AreSame(referenceFailure, Assert.ThrowsExactly<IOException>(Reload));
                Assert.AreEqual(1, referenceFailuresAfterDelivery);
                Assert.IsTrue(owner.ProgressHub.StartupProgress.IsFailed);
                AssertNormal(keep, retained);
                File.Delete(retained);

                string added = Path.Combine(music, "added.bms");
                File.WriteAllText(added, ownedContents);
                scanner.Capture(keep, added);
                // 実通常drainだけを遅らせ、外側の再読込みTaskが同操作の通知と必要表示を終えるまで返らないことを確認する。
                delayedUi.Arm();
                Task reload = owner.ReloadFileDiffAsync();
                Task drain = Task.CompletedTask;
                Exception? reloadFailure = null;
                try
                {
                    Await(TestUiDispatcherHost.AwaitNotificationAsync(delayedUi.Reserved, reload, "catalog-projection-drain-reserved"), "catalog-projection-drain-reserved");
                    Assert.IsFalse(reload.IsCompleted, "通常通知が未配送の間は再読込みの必要表示が完了しません。");
                    drain = delayedUi.Release();
                    Await(reload, "catalog-projection-delayed-reload");
                    Await(drain, "catalog-projection-delayed-drain");
                }
                catch (Exception failure) { reloadFailure = failure; throw; }
                finally
                {
                    drain = delayedUi.Release();
                    try { Await(Task.WhenAll(reload, drain), "catalog-projection-delayed-cleanup"); }
                    catch (Exception cleanupFailure) when (reloadFailure != null) { reloadFailure.Data["CatalogProjectionReloadCleanupFailure"] = cleanupFailure; }
                }
                AssertNormal(keep, added);
                owner.PlaylistWorkspace.RequestDetailSelection(table, PlaylistFolderNode.CreateSpecial(PlaylistFolderNodeSpecialKind.NotOwned));
                Await(owner.PlaylistWorkspace.WaitForDetailBuildIdleAsync(), "catalog-projection-missing-after-add");
                Assert.AreEqual(0, owner.MainChartList.Rows.Count);
                ShowDetail();
                Assert.IsTrue(Detail().IsOwned);
                Assert.AreEqual(added, Detail().path);
                AssertSummary(1);
                CollectionAssert.AreEqual(saved, ReadSavedEntries());

                // 実設定の保存→通常成績とraw取得→同じdrain→現在要求の置換→履歴終端を通す。
                // 明示的なBeginRequestで、製品の取得後接続をテスト側から補わない。
                var historySelected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void HistorySelectionAdopted(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == nameof(MainChartListViewModel.Rows)) { historySelected.TrySetResult(); }
                }
                owner.MainChartList.PropertyChanged += HistorySelectionAdopted;
                try
                {
                    owner.PlayHistory.ActivatePeriod(PlayHistoryPeriodRequest.All(), string.Empty);
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(historySelected.Task, "catalog-projection-history-selection-adopted");
                }
                finally { owner.MainChartList.PropertyChanged -= HistorySelectionAdopted; }
                PlayHistoryViewRequest beforeScore = owner.PlayHistory.SnapshotActiveRequest();
                owner.SettingDialog.SetPresentationActive(true);
                owner.SettingDialog.ScoreSource = ActiveScoreSource.Beatoraja;
                Await(owner.SettingDialog.CommitScoreSettingsAsync(), "catalog-projection-history-source-settings");
                Assert.AreEqual(ActiveScoreSource.Beatoraja, settings.ScoreSource);
                Assert.IsTrue(owner.PlayHistory.IsViewActive);
                Assert.AreNotEqual(beforeScore.RequestId, owner.PlayHistory.SnapshotActiveRequest().RequestId);
                PlayHistoryRow history = owner.MainChartList.Rows.Cast<PlayHistoryRow>().Single();
                Assert.IsNotNull(history.ResolvedChart);
                Assert.AreEqual(added, history.Path);
                string[] historyCards = owner.PlayHistory.SummaryCards.Select(card => card.Value).ToArray();
                Assert.AreEqual("1", owner.PlayHistory.SummaryCards.Single(card => card.FilterKey == "score").Value);
                BMSLibrary library = Field<BMSLibrary>(owner, "files");
                ScorePlayHistorySnapshot acquisition = library.CaptureScoreSnapshotForView().PlayHistorySnapshot;
                File.Delete(added);
                scanner.Capture(keep);
                Reload();
                PlayHistoryRow missingHistory = owner.MainChartList.Rows.Cast<PlayHistoryRow>().Single();
                Assert.IsNull(missingHistory.ResolvedChart);
                CollectionAssert.AreEqual(historyCards, owner.PlayHistory.SummaryCards.Select(card => card.Value).ToArray());
                Assert.AreSame(history.BeatorajaRaw, missingHistory.BeatorajaRaw);
                Assert.AreSame(acquisition, library.CaptureScoreSnapshotForView().PlayHistorySnapshot);

                File.WriteAllText(added, ownedContents);
                scanner.Capture(keep, added);
                Reload();
                PlayHistoryRow restoredHistory = owner.MainChartList.Rows.Cast<PlayHistoryRow>().Single();
                Assert.IsNotNull(restoredHistory.ResolvedChart);
                CollectionAssert.AreEqual(historyCards, owner.PlayHistory.SummaryCards.Select(card => card.Value).ToArray());
                Assert.AreSame(history.BeatorajaRaw, restoredHistory.BeatorajaRaw);
                Assert.AreSame(acquisition, library.CaptureScoreSnapshotForView().PlayHistorySnapshot);

                // 実header保存が確定した参照を同じdrainから再投影し、検索も現在の所属表示へ追従する。
                // 再初期化後は、初期表示で捕捉した旧tableではなく現在の正本の同じIDへ保存する。
                BMSPlaylist currentStore = Field<BMSPlaylist>(owner, "tables");
                BMSTable currentTable = currentStore.BMSTables.Single(item => item.playlist_id == savedTable.playlist_id);
                var historyAdopted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void HistoryRowsAdopted(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == nameof(MainChartListViewModel.Rows)) { historyAdopted.TrySetResult(); }
                }
                owner.MainChartList.PropertyChanged += HistoryRowsAdopted;
                try
                {
                    currentTable.name = "Renamed table";
                    currentTable.symbol = "N";
                    currentStore.CommitBMSTableWithEntriesToDB(currentTable);
                    Await(regular.DeliverPendingLibraryChangesAsync(library, CancellationToken.None), "catalog-projection-history-reference-header");
                    // drainとは別に配送された既存の表示workerによる実採用まで待つ。
                    // worker自体の寿命・失敗と回収は通常一覧のviewPreparationTasksとfinallyの実shutdownが担う。
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(historyAdopted.Task, "catalog-projection-history-reference-adopted");
                }
                finally { owner.MainChartList.PropertyChanged -= HistoryRowsAdopted; }
                PlayHistoryRow renamedHistory = owner.MainChartList.Rows.Cast<PlayHistoryRow>().Single();
                StringAssert.Contains(renamedHistory.PlaylistNames, "Renamed table");
                Assert.IsTrue(GridKeywordSearchQuery.Parse("playlist:Renamed ref:Renamed table:Renamed folder:N").MatchesPlayHistoryRow(renamedHistory));
                Assert.IsFalse(GridKeywordSearchQuery.Parse("playlist:\"Local table\"").MatchesPlayHistoryRow(renamedHistory));
                Assert.AreSame(history.BeatorajaRaw, renamedHistory.BeatorajaRaw);
                Assert.AreSame(acquisition, library.CaptureScoreSnapshotForView().PlayHistorySnapshot);

                void Reload() => Await(owner.ReloadFileDiffAsync(), "catalog-projection-manual-reload");
                void ShowNormal() => ShowNormalList(regular);
                void ShowDetail()
                {
                    owner.PlaylistWorkspace.RequestDetailSelection(table);
                    Await(owner.PlaylistWorkspace.WaitForDetailBuildIdleAsync(), "catalog-projection-detail");
                    Assert.AreEqual(1, owner.MainChartList.Rows.Count);
                }
                PlaylistDetailRow Detail() => owner.MainChartList.Rows[0] as PlaylistDetailRow ?? throw new AssertFailedException("詳細行がありません。");
                void AssertSummary(int owned)
                {
                    var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void Applied(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (args.PropertyName is nameof(PlaylistWorkspaceViewModel.PlaylistSummaryView) or nameof(PlaylistWorkspaceViewModel.IsPlaylistSummaryMode)
                            && owner.PlaylistWorkspace.IsPlaylistSummaryMode) { applied.TrySetResult(); }
                    }
                    owner.PlaylistWorkspace.PropertyChanged += Applied;
                    try
                    {
                        owner.PlaylistWorkspace.RequestSummarySelection();
                        Await(owner.PlaylistWorkspace.WaitForPlaylistSummaryDataBuildIdleAsync(), "catalog-projection-summary-data");
                        // データworkerの終了後にもDispatcherへの実採用が残るため、採用済みmode/Rowsの通知まで観測します。
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(applied.Task, "catalog-projection-summary-applied");
                        PlaylistSummaryRow row = owner.PlaylistWorkspace.PlaylistSummaryView.Single(candidate => candidate.PlaylistId == table.playlist_id);
                        Assert.AreEqual(1, row.TotalCharts);
                        Assert.AreEqual(owned, row.OwnedCharts);
                        Assert.AreEqual(1 - owned, row.MissingCharts);
                    }
                    finally { owner.PlaylistWorkspace.PropertyChanged -= Applied; }
                }
                void AssertNormal(params string[] expected)
                {
                    CollectionAssert.AreEquivalent(expected, owner.MainChartList.Rows.Cast<LibraryChartRow>().Select(row => row.path).ToArray());
                    using LR2SongDBExtended read = composition.DatabaseScope.OpenSongReadOnly(paths.StandaloneSongDbPath);
                    CollectionAssert.AreEquivalent(expected, read.Table<LR2SongDB.song>().Select(song => song.path).ToArray());
                }
                string[] ReadSavedEntries()
                {
                    using LR2SongDBExtended read = composition.DatabaseScope.OpenSongReadOnly(paths.StandaloneSongDbPath);
                    return read.Table<LR2SongDBExtended.playlist_entry>().Select(item => $"{item.playlist_id}|{item.md5}|{item.title}|{item.artist}|{item.level}|{item.folder}|{item.memo}").ToArray();
                }
            }
            finally
            {
                try { Await(owner.ShellShutdownWorkflow.RequestWindowCloseAsync(), "catalog-projection-shutdown"); }
                finally { owner.SettingDialog.Dispose(); Directory.Delete(root, recursive: true); }
            }
        });
    }

    /// <summary>差分再読込みが譜面を確定した後、LR2フォルダー定義の保存で失敗しても、元のSQL例外を返す時点で通常一覧が確定後の譜面を示すことを確認します。原因を除いた次の再読込みと画面移動も通ることを確認します。</summary>
    /// <remarks>
    /// 確定した変更の通知が公開されないまま失敗する経路です。通知の到着だけを再表示の契機にする誤り、失敗時に確定前の一覧を残す誤りを検出します。
    /// 実SQLiteの保存の失敗と、画面の配送・再表示との接続を判定するため、標準構成とDBを実Dispatcherで動かします。保存のロールバックそのものは Core のケースが分担します。
    /// </remarks>
    [TestMethod]
    public void ReloadFileDiff_Lr2FolderSaveFailure_ShowsCommittedCatalogAndPreservesFailure()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        SettingsChartFileScanner? scanner = null;
        const string failureMessage = "forced folder definition save failure";
        Lr2SettingsOwnerTestFixture.WithInitializedLr2Owner(workspace,
            (_, values) => WriteChart(Path.Combine(values.BMSInstallDir, "keep.bms"), "Keep", "01"),
            (_, values, composition, shell, _, _, _) =>
            {
                string songs = values.BMSInstallDir;
                string keep = Path.Combine(songs, "keep.bms");
                string added = Path.Combine(songs, "added.bms");
                string definition = Path.Combine(songs, "fail.lr2folder");
                RegularChartListOwner regular = Field<RegularChartListOwner>(shell, "regularChartListOwner");
                ShowNormalList(regular);
                AssertRows(keep);
                AssertSaved([keep], definitionSaved: false);
                AssertIdle();

                Execute("CREATE TRIGGER fail_folder_definition BEFORE INSERT ON folder WHEN NEW.path LIKE '%fail.lr2folder' "
                    + "BEGIN SELECT RAISE(ABORT, '" + failureMessage + "'); END;");
                WriteChart(added, "Added", "0101");
                File.WriteAllText(definition, "#TITLE Folder\r\n");
                (scanner ?? throw new AssertFailedException()).Current = Capture(songs, keep, added);
                SQLite.SQLiteException failure = Assert.ThrowsExactly<SQLite.SQLiteException>(
                    () => Await(shell.ReloadFileDiffAsync(), "folder-definition-failed-reload"));
                AssertRows(keep, added);
                Assert.AreEqual(failureMessage, failure.Message);
                AssertSaved([keep, added], definitionSaved: false);
                Assert.IsTrue(shell.ProgressHub.StartupProgress.IsFailed);
                AssertIdle();

                Execute("DROP TRIGGER fail_folder_definition");
                Await(shell.ReloadFileDiffAsync(), "folder-definition-next-reload");
                Assert.IsFalse(shell.ProgressHub.StartupProgress.IsFailed);
                AssertSaved([keep, added], definitionSaved: true);
                ShowNormalList(regular);
                AssertRows(keep, added);

                void Execute(string sql)
                {
                    using LR2SongDBExtended db = composition.DatabaseScope.OpenSongWrite(values.LR2SongDBPath);
                    db.Execute(sql);
                }
                void AssertRows(params string[] expected)
                    => CollectionAssert.AreEquivalent(expected, shell.MainChartList.Rows.Cast<LibraryChartRow>().Select(row => row.path).ToArray());
                void AssertSaved(string[] expected, bool definitionSaved)
                {
                    using LR2SongDBExtended read = composition.DatabaseScope.OpenSongReadOnly(values.LR2SongDBPath);
                    CollectionAssert.AreEquivalent(expected, read.Table<LR2SongDB.song>().Select(song => song.path).ToArray());
                    Assert.AreEqual(definitionSaved, read.Table<LR2SongDB.folder>().ToList().Any(row => row.path == definition));
                }
                void AssertIdle()
                {
                    Assert.IsFalse(shell.IsLibraryOperationInProgress);
                    Assert.IsFalse(composition.OperationAdmission.IsActive);
                    Assert.IsFalse(composition.PlaylistOperationAdmission.IsActive);
                }
            },
            scannerFactory: (_, values) => scanner = new SettingsChartFileScanner(Capture(values.BMSInstallDir, Path.Combine(values.BMSInstallDir, "keep.bms"))));

        static CapturedChartFileScanner Capture(string songs, params string[] charts)
            => CapturedChartFileScanner.FromFixture(charts, new Dictionary<string, IEnumerable<string>> { [songs] = [] }, [songs]);
        static void WriteChart(string path, string title, string notes)
            => File.WriteAllText(path, "#PLAYER 1\n#TITLE " + title + "\n#ARTIST Fixture\n#BPM 120\n#00111:" + notes + "\n");
    }

    /// <summary>通常一覧の要求が全置換の前の版を捕捉し、全置換の確定後に候補が採用を試みても、未処理例外なく確定後のカタログへ収束して終了できることを確認します。</summary>
    /// <remarks>
    /// 起動直後の候補が、全置換の版の公開と確定結果の登録の間に採用を試みて、UIディスパッチャー上の例外でアプリを終了へ広げた故障の統合側の保証です。
    /// 版の公開と登録の順序そのものは Core の確定のケースが分担し、このケースは修正前でも通る統合と収束の保証として標準構成の接続・Dispatcher・終了処理を通します。
    /// 全置換は先行要求の行差し替えの途中で一回だけ同期的に行い、先行要求の候補が全置換前の入力を持つ状態を作ります。
    /// 全置換に取って代わられた先行要求は取消で終わることがあり、どちらの待機が回収するかも時機で変わるため、二つの投影の待機では取消だけを正常な終端とします。
    /// </remarks>
    [TestMethod]
    public void FullReplacementDuringRegularRequest_ConvergesWithoutUnhandledDispatcherException()
    {
        TestUiDispatcherHost.Invoke(() => RegularChartListOwnerTestSupport.WithTemporarySongDb(songDb =>
        {
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.StartupSelectInstallPending = false;
                values.ScoreSource = ActiveScoreSource.Lr2;
            });
            var tasks = new RegularChartNavigationTestFixture.ProjectionTaskCollector(new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher));
            MainWindowViewModel viewModel = new ApplicationComposition(runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: new NoOpSettingsEditSession(settings), uiScheduler: tasks,
                applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create())
                .CreateMainWindowViewModelForTest();
            var lifetime = new MainWindowTestLifetime(viewModel, Task.CompletedTask);
            EventHandler? replacing = null;
            System.ComponentModel.PropertyChangedEventHandler? rowsChanged = null;
            try
            {
                lifetime.Run(() =>
                {
                    string directory = Path.GetDirectoryName(songDb) ?? throw new AssertFailedException();
                    ChartFile CreateChart(string name, char hash)
                    {
                        string path = Path.Combine(directory, name, "chart.bms");
                        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new AssertFailedException());
                        File.WriteAllText(path, "#PLAYER 1\n#TITLE " + name + "\n#ARTIST artist\n#BPM 120\n");
                        return ChartTestValues.Empty() with { Path = path, Md5 = new string(hash, 32), Title = name, Artist = "artist" };
                    }
                    ChartFile[] before = [CreateChart("before-a", 'a'), CreateChart("before-b", 'b')];
                    ChartFile[] after = [CreateChart("before-a", 'a'), CreateChart("after-c", 'c'), CreateChart("after-d", 'd')];
                    ApplicationDatabaseScope databaseScope = MainWindowViewModelTestFactory.GetComposition(viewModel).DatabaseScope;
                    using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDb)) { db.CreateTable<LR2SongDBExtended.bmson_song>(); }
                    TestBmsLibrary library = MainWindowViewModelTestFactory.CreateLibrary(databaseScope, songDb, settings, viewModel);
                    library.BmsCharts = before;
                    PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDb);
                    TestBmsPlaylist playlist = MainWindowViewModelTestFactory.CreatePlaylist(databaseScope, songDb, settings, library: library);
                    IStartupLibraryApplicationPort application = viewModel;
                    application.AttachStartupLibrary(library);
                    application.AttachStartupServices(new StartupLibraryServices(new LibraryProfile(false, songDb, [directory],
                        lr2ConfigOwner: null, lr2ScoreDbPath: null, canWriteLr2Config: false, canOutputLr2Folders: false,
                        canUseLr2Backup: false), library, playlist));
                    viewModel.MaintenanceTree.AttachLibrary(library);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(viewModel.RegularChartList.DeliverPendingLibraryChangesAsync(library, CancellationToken.None),
                        "full-replacement-initial-delivery");

                    var replacedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    replacing = (_, _) =>
                    {
                        if (replacedSignal.Task.IsCompleted) { return; }
                        library.BmsCharts = after;
                        replacedSignal.TrySetResult();
                    };
                    string[] expected = [.. after.Select(chart => chart.Path)];
                    var converged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void CheckConverged()
                    {
                        if (replacedSignal.Task.IsCompleted && viewModel.MainChartList.Rows is { } rows
                            && rows.Cast<LibraryChartRow>().Select(row => row.path).Order(StringComparer.Ordinal)
                                .SequenceEqual(expected.Order(StringComparer.Ordinal))) { converged.TrySetResult(); }
                    }
                    rowsChanged = (_, args) => { if (args.PropertyName == nameof(MainChartListViewModel.Rows)) { CheckConverged(); } };
                    viewModel.MainChartList.PropertyChanged += rowsChanged;
                    viewModel.MainChartList.RowsReplacing += replacing;
                    Assert.IsTrue(viewModel.RegularChartList.NavigateTree(null));
                    // 先行要求の行差し替えの途中で全置換が行われ、その時点の候補は全置換前の入力を持つ。
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(replacedSignal.Task, "full-replacement-during-rows-replacing");
                    TestUiDispatcherHost.AssertNoUnhandledExceptions("全置換の途中");
                    Assert.IsTrue(replacedSignal.Task.IsCompleted);
                    AwaitSupersededProjections(tasks, "full-replacement-prior-request-terminal");
                    TestUiDispatcherHost.AssertNoUnhandledExceptions("先行要求の終端");
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(viewModel.RegularChartList.DeliverPendingLibraryChangesAsync(library, CancellationToken.None),
                        "full-replacement-delivery");
                    CheckConverged();
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(converged.Task, "full-replacement-final-adoption");
                    TestUiDispatcherHost.AssertNoUnhandledExceptions("最終採用");
                    AwaitSupersededProjections(tasks, "full-replacement-presentation-drain");
                    TestUiDispatcherHost.AssertNoUnhandledExceptions("表示の消化");
                    CollectionAssert.AreEquivalent(expected, viewModel.MainChartList.Rows.Cast<LibraryChartRow>().Select(row => row.path).ToArray());
                });
                // 標準の終了処理の間に起きた未処理例外も検出する。
                TestUiDispatcherHost.AssertNoUnhandledExceptions("終了処理中");
            }
            finally
            {
                if (replacing != null) { viewModel.MainChartList.RowsReplacing -= replacing; }
                if (rowsChanged != null) { viewModel.MainChartList.PropertyChanged -= rowsChanged; }
            }
        }));
    }

    /// <summary>通常ルートへ移動し、その要求が開始した表示の終端まで待ちます。</summary>
    private static void ShowNormalList(RegularChartListOwner regular)
    {
        var arrived = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<RegularChartTreeNavigationPresentationRequestedEventArgs> requested = (_, args) => arrived.TrySetResult(args.Presentation);
        regular.TreeNavigationPresentationRequested += requested;
        Exception? failure = null;
        try
        {
            Assert.IsTrue(regular.NavigateTree(null));
            Await(arrived.Task, "catalog-projection-normal-typed-arrival");
            Await(arrived.Task.GetAwaiter().GetResult(), "catalog-projection-normal-presentation");
        }
        catch (Exception exception) { failure = exception; throw; }
        finally
        {
            try
            {
                // 実際に開始した表示Taskだけを回収する。画面移動の外側Taskは既存の画面停止処理が回収する。
                if (arrived.Task.IsCompletedSuccessfully)
                { Await(arrived.Task.GetAwaiter().GetResult(), "catalog-projection-normal-presentation-cleanup"); }
            }
            catch (Exception cleanupFailure) when (failure != null) { failure.Data["CatalogProjectionNormalCleanupFailure"] = cleanupFailure; }
            finally { regular.TreeNavigationPresentationRequested -= requested; }
        }
    }

    private static void Await(Task task, string reason) => TestUiDispatcherHost.AwaitTaskOnDispatcher(task, reason);
    /// <summary>後発の要求に取って代わられた投影の取消だけを正常な終端とし、それ以外の失敗はそのまま返します。</summary>
    /// <remarks>待機中に記録された画面側の未処理例外は、取消例外であっても失敗にするため、取消は投影のTaskだけから受け取ります。</remarks>
    private static void AwaitSupersededProjections(RegularChartNavigationTestFixture.ProjectionTaskCollector tasks, string reason)
    {
        Await(DrainAsync(), reason);

        async Task DrainAsync()
        {
            try { await tasks.DrainPriorAsync(); }
            catch (OperationCanceledException) { }
        }
    }
    private static T Field<T>(object target, string name) => (T)(target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target)
        ?? throw new AssertFailedException(name));

    /// <summary>再加入の通常ownerのdrainだけを一回保留し、解放後は実Dispatcherへ配送します。</summary>
    private sealed class DelayedDrainUiScheduler(IUiScheduler inner) : IUiScheduler
    {
        private readonly TaskCompletionSource reserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private ScheduledScoreOperation? held;
        private Task release = Task.CompletedTask;
        private int armed;
        internal Task Reserved => reserved.Task;
        internal void Arm() => Interlocked.Exchange(ref armed, 1);
        internal Task Release()
        {
            Interlocked.Exchange(ref armed, 0);
            ScheduledScoreOperation? operation = Interlocked.Exchange(ref held, null);
            if (operation != null)
            {
                release = inner.InvokeAsync(() =>
                {
                    try { operation.Run(); }
                    finally { operation.Complete(); }
                });
            }
            return release;
        }
        public bool IsAvailable => inner.IsAvailable;
        public bool CanExecuteInline => inner.CanExecuteInline;
        public bool CheckAccess() => inner.CheckAccess();
        public IUiScheduledOperation Schedule(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        {
            // 通常owner自身のdrainだけを識別し、foldertreeの遅延配送をgateと取り違えない。
            if (priority == UiSchedulePriority.Normal && action.Target?.GetType().DeclaringType == typeof(RegularChartListOwner)
                && Interlocked.CompareExchange(ref armed, 0, 1) == 1)
            {
                var operation = new ScheduledScoreOperation(action, accepted: true);
                held = operation;
                reserved.TrySetResult();
                return operation;
            }
            return inner.Schedule(action, priority);
        }
        public void Invoke(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal) => inner.Invoke(action, priority);
        public T Invoke<T>(Func<T> action, UiSchedulePriority priority = UiSchedulePriority.Normal) => inner.Invoke(action, priority);
        public Task InvokeAsync(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal) => inner.InvokeAsync(action, priority);
        public Task InvokeAsync(Func<Task> action, UiSchedulePriority priority = UiSchedulePriority.Normal) => inner.InvokeAsync(action, priority);
    }

    /// <summary>操作前に捕捉した完全な発見結果だけを返し、走査以降の解析・保存・通知は本番へ渡します。</summary>
    private sealed class ReloadScanner(string root) : IChartFileScanner
    {
        private CapturedChartFileScanner captured = CapturedChartFileScanner.FromFixture([], new Dictionary<string, IEnumerable<string>>(), []);
        internal void Capture(params string[] paths) => captured = CapturedChartFileScanner.FromFixture(paths,
            new Dictionary<string, IEnumerable<string>> { [root] = [] }, [root]);
        public ChartScanExecutionResult Scan(IEnumerable<string> roots, IEnumerable<string> extensions, bool verboseLog = false,
            bool includeTextSurface = true, bool includeDirectorySurface = false)
            => captured.Scan(roots, extensions, verboseLog, includeTextSurface, includeDirectorySurface);
    }

}
