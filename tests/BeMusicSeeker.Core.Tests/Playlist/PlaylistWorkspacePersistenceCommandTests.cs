using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Components.PlaylistWorkspaceFixtureData;
using static BeMusicSeeker.TestSupport.Components.PlaylistWorkspaceFixtureFactory;
using static BeMusicSeeker.TestSupport.Components.PlaylistWorkspaceTestDataSupport;
using static BeMusicSeeker.TestSupport.Components.SharedPlaylistWorkspaceFixture;
using PlaylistWorkspaceViewModelTests = BeMusicSeeker.Tests.PlaylistWorkspaceExternalSourceTests;

namespace BeMusicSeeker.Tests;


/// <summary>backup・復元・export・BMT順序・dropの実確定と、summary buildの世代・取消・終端を検証します。</summary>
/// <remarks>実SQLite、出力、configの確定順と失敗後の事実は実資源を用い、UIは既存schedulerの受理・実行・完了を制御します。画面の所有modalと入力操作はWPF代表が分担し、process DB lock競争だけ非並列です。</remarks>
[TestClass]
public sealed class PlaylistWorkspacePersistenceCommandTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>旧ファイルの削除共有禁止と旧path限定のSQLite削除失敗を実SQL復元→workspace通知まで通し、残存警告でも新出力・readiness・終了許可・受付解放を保ちます。故障解除後の現在表の明示再出力で過去の整理を再開しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlaylistRestore_PreviousCleanupFailureWarnsWithoutBlockingReadinessOrExit(bool failDatabaseCleanup)
    {
        await using var fixture = new PlaylistRestoreOutputFixture();
        fixture.PersistAndOutput(PlaylistRestoreOutputFixture.Table(1, "A"));
        string backupPath = Path.Combine(fixture.DirectoryPath, "restore.sql");
        File.WriteAllText(backupPath, fixture.Playlist.GetPlaylistDump());
        fixture.PersistAndOutput(PlaylistRestoreOutputFixture.Table(1, "B", "Changed"));
        string oldDirectory = Path.Combine(fixture.Settings.LR2CustomFolderOutputBaseDir, "B");
        string oldFile = Path.Combine(oldDirectory, "0000.lr2folder");
        string newFile = Path.Combine(fixture.Settings.LR2CustomFolderOutputBaseDir, "A", "0000.lr2folder");
        FileStream? held = null;
        var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
        PlaylistWorkspaceViewModel workspace = BmsPlaylistTestSupport.CreatePlaylistWorkspace(fixture.Playlist, fixture.Library,
            () => fixture.OutputSettings, () => fixture.Config, playlistWorkspaceDialogService: dialogs);
        try
        {
            if (failDatabaseCleanup)
            {
                using LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb);
                string path = oldFile.Replace("'", "''", StringComparison.Ordinal);
                db.Execute("CREATE TRIGGER fail_restore_old_cleanup BEFORE DELETE ON folder WHEN OLD.path = '" + path
                    + "' BEGIN SELECT RAISE(ABORT, 'old output cleanup failure'); END;");
            }
            else { held = new FileStream(oldFile, FileMode.Open, FileAccess.Read, FileShare.Read); }

            Assert.IsTrue(await workspace.RestorePlaylistBackupAsync(backupPath), "旧整理の残存だけで終了を拒否しません。");
            await fixture.Playlist.StartupReadiness.WaitForRequiredPlaylistReadinessAsync();
            Assert.IsTrue(File.Exists(newFile));
            StringAssert.Contains(BmsPlaylistTestSupport.ReadShiftJisText(newFile), "#TITLE Saved");
            using (LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb))
            {
                Assert.AreEqual("A", db.Table<BMSTable>().Single().Output_dir);
                Assert.IsTrue(db.Table<LR2SongDB.folder>().Any(row => row.path == newFile && row.title == "Saved"));
                Assert.IsTrue(db.Table<LR2SongDB.folder>().Any(row => row.path == oldFile));
            }
            if (!failDatabaseCleanup) { Assert.IsTrue(File.Exists(oldFile)); }
            // 同じ見出し・重要度の通知は一件へまとまるため、表示された通知の組で確認します。
            IReadOnlyList<UiMessageRequest> shown = dialogs.MessageRequests;
            Assert.IsTrue(shown.Any(item => item.Icon == System.Windows.MessageBoxImage.Exclamation));
            Assert.IsTrue(shown.Any(item => item.Icon == System.Windows.MessageBoxImage.Exclamation
                && item.MessageBoxText.Contains(oldDirectory, StringComparison.OrdinalIgnoreCase)), "残存する旧配置を警告で識別できます。");
            Assert.IsTrue(shown.Any(item => item.MessageBoxText.Contains(Resources.Msg_success_playlist_restore, StringComparison.Ordinal)));
            Assert.IsFalse(shown.Any(item => item.Icon == System.Windows.MessageBoxImage.Hand
                || item.MessageBoxText.Contains(Resources.Msg_failed_playlist_restore, StringComparison.Ordinal)));
            Assert.IsTrue(fixture.Playlist.CanEnterPlaylistMutation);
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            held?.Dispose();
            held = null;
            if (failDatabaseCleanup)
            {
                using LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb);
                db.Execute("DROP TRIGGER fail_restore_old_cleanup;");
            }
            fixture.Playlist.ReOutputCustomFolder(fixture.Playlist.BMSTables.Single());
            using (LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb))
            { Assert.IsTrue(db.Table<LR2SongDB.folder>().Any(row => row.path == oldFile), "明示再出力へ過去の旧整理を持ち越しません。"); }
            Assert.AreEqual(!failDatabaseCleanup, File.Exists(oldFile));
        }
        finally
        {
            held?.Dispose();
            workspace.StopPlaylistSummaryDataBuild();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
        }
    }

    /// <summary>順序四入口を実DB・本番サマリー・configへ接続し、同期前のP保持、無変更と次操作を確認します。</summary>
    [TestMethod]
    // 四つの入口へ異なる選択を渡し、どれも独立期待の3→1→2へ並べ替えます。
    [DataRow("top")]
    [DataRow("bottom")]
    [DataRow("visible")]
    [DataRow("drop")]
    public async Task BmtOrderCommands_CompleteDatabaseSummaryAndConfigInOneAcceptedTask(string command)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspacePersistenceCommandTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? operation = null;
        PlaylistWorkspaceViewModel? workspace = null;
        bool gateEnabled = false;
        try
        {
            string db = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, directory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, db);
            string root = Path.Combine(directory, "beatoraja");
            string output = Path.Combine(root, "table");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(root, "beatoraja.jar"), string.Empty);
            string config = Path.Combine(root, BeatorajaConfigService.ConfigFileName);
            File.WriteAllText(config, "{\"tablepath\":\"table\",\"tableURL\":[\"https://example.com/unmanaged\"]}");
            var options = new BeatorajaBmtOptionsSnapshot { EnableBeatorajaBmtOutput = true, BeatorajaRootPath = root, RegisterBeatorajaBmtUrls = true };
            BMSTable[] tables = Enumerable.Range(1, 3).Select(id => new BMSTable
            {
                playlist_id = id,
                name = "Table " + id,
                bmt_sort = id,
                last_update = new DateTime(2024, 1, 1),
                Folder_order = ["Folder"],
                entries = [new BMSTableEntry { title = "Song " + id, md5 = new string((char)('a' + id), 32), folder = "Folder" }]
            }).ToArray();
            var playlist = new TestBmsPlaylist(databaseScope, db, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () =>
                {
                    if (gateEnabled)
                    {
                        entered.TrySetResult();
                        release.Task.GetAwaiter().GetResult();
                    }
                    return options;
                }, () => new CustomFolderOutputSettingsSnapshot(), PlaylistTestFixture.CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, db, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null))
            { BMSTables = new ObservableCollection<BMSTable>(tables) };
            playlist.CommitBMSTablesWithEntriesToDB(tables);
            await playlist.BmtOutput.ExportAllAsync("order-test-initial");
            string[] files = Directory.GetFiles(output);
            Dictionary<string, byte[]> bytes = files.ToDictionary(path => path, File.ReadAllBytes);
            Dictionary<string, DateTime> times = files.ToDictionary(path => path, File.GetLastWriteTimeUtc);
            var library = new TestBmsLibrary(databaseScope, db, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null));
            workspace = CreateDetailWorkspace(out _, playlistStoreProvider: () => playlist,
                playlistLibraryProvider: () => library,
                playlistSummaryBmtSort: new PlaylistSummaryBmtSortCoordinator(() => playlist, () => playlist.BMSTables));
            workspace.RefreshPlaylistTreeTables(playlist, library);
            workspace.IsPlaylistSummaryMode = true;
            workspace.RequestPlaylistSummarySort(nameof(PlaylistSummaryRow.BmtSort), System.ComponentModel.ListSortDirection.Ascending);
            workspace.RebuildPlaylistSummaryView(runAsync: false);
            PlaylistSummaryRow[] rows = workspace.PlaylistSummaryView.ToArray();
            Assert.AreEqual(3, rows.Length);
            PlaylistSummaryRow[] desired = [rows[2], rows[0], rows[1]];
            gateEnabled = true;
            operation = Task.Run(async () =>
            {
                switch (command)
                {
                    case "top": await workspace.MoveSummaryRowsToBmtTopAsync([rows[2]]); break;
                    case "bottom": await workspace.MoveSummaryRowsToBmtBottomAsync([rows[0], rows[1]]); break;
                    case "visible": await workspace.ApplyCurrentVisibleBmtOrderAsync(desired); break;
                    case "drop": await workspace.DropSummaryRowsInBmtOrderAsync(rows, [rows[2]], 0, 3); break;
                    default: Assert.Fail("Unknown input"); break;
                }
            });
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, operation, "BMT order URL sync gate");
            Assert.IsFalse(operation.IsCompleted);
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), db).OpenSongDbReadOnly())
            {
                CollectionAssert.AreEqual(new int?[] { 3, 1, 2 }, verify.Table<BMSTable>().OrderBy(table => table.bmt_sort).Select(table => table.playlist_id).ToArray());
            }
            Assert.ThrowsExactly<InvalidOperationException>(() => playlist.AcquirePlaylistMutationLease("order-test-competing"));
            release.TrySetResult();
            await operation;
            CollectionAssert.AreEqual(new int?[] { 3, 1, 2 }, workspace.PlaylistSummaryView.Select(row => row.PlaylistId).ToArray());
            CollectionAssert.AreEqual(new[] { "https://example.com/unmanaged", "bemusicseeker://playlist/3", "bemusicseeker://playlist/1", "bemusicseeker://playlist/2" },
                BeatorajaConfigService.ReadTableUrls(root).ToArray());
            foreach (string file in files)
            {
                CollectionAssert.AreEqual(bytes[file], File.ReadAllBytes(file));
                Assert.AreEqual(times[file], File.GetLastWriteTimeUtc(file));
            }
            long generation = workspace.CurrentPlaylistSummaryDataRebuildGeneration;
            await workspace.ApplyCurrentVisibleBmtOrderAsync(workspace.PlaylistSummaryView.ToArray());
            Assert.AreEqual(generation, workspace.CurrentPlaylistSummaryDataRebuildGeneration);
            foreach (string file in files)
            {
                CollectionAssert.AreEqual(bytes[file], File.ReadAllBytes(file));
                Assert.AreEqual(times[file], File.GetLastWriteTimeUtc(file));
            }
            Assert.IsTrue(playlist.TryEnterPlaylistMutation(out IDisposable next));
            next.Dispose();
        }
        finally
        {
            release.TrySetResult();
            try { if (operation != null) { await operation; } }
            finally
            {
                try
                {
                    if (workspace != null)
                    {
                        workspace.StopPlaylistSummaryDataBuild();
                        await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
                    }
                }
                finally { Directory.Delete(directory, recursive: true); }
            }
        }
    }

    /// <summary>出力失敗のpath・詳細をworkspaceの受信境界へ渡し、warning receiptを既存表示通知へ配送して失敗情報の欠落を検出します。</summary>
    [TestMethod]
    public async Task BmtOutputFailure_PublishesIndependentNotificationReceipt()
    {
        using var uiContext = new SingleThreadSynchronizationContext();
        using var notices = new PlaylistNoticeProbe(() => SynchronizationContext.Current == uiContext);
        PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(out _, playlistWorkspaceDialogService: notices.Dialogs);
        await uiContext.RunAsync(() => workspace.ReportBmtOutputFailures(Array.AsReadOnly(new[]
        {
            new BmtTableExportService.FileOperationFailure("owned-output/locked.bmt", "sharing-denied")
        })));
        await notices.WaitForRequestsAsync(1);
        Assert.IsFalse(notices.BlockedOnUiContext, "UIの文脈から依頼しません。");
        UiMessageRequest notification = notices.Messages.Single();
        Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, notification.Icon);
        StringAssert.Contains(notification.MessageBoxText, "owned-output/locked.bmt");
        StringAssert.Contains(notification.MessageBoxText, "sharing-denied");
    }

    /// <summary>
    /// 操作の収集先がない呼出しの BMT 出力の失敗は、受付（P）が空くまで依頼を待ち、空いた後に、受付を取得できる状態で依頼する。
    /// 収集先がないのに Pを保持したまま依頼する誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task BmtOutputFailure_WithoutOperationCollector_IsRequestedAfterThePlaylistIsIdle()
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(owned.RootDirectory, "bmt-failure-without-collector");
        Directory.CreateDirectory(directory);
        string databasePath = Path.Combine(directory, "song.db");
        using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(databasePath)) { }
        using var uiContext = new SingleThreadSynchronizationContext();
        using var notices = new PlaylistNoticeProbe(() => SynchronizationContext.Current == uiContext);
        BMSPlaylist? playlistForProbe = null;
        var admissionFreeAtRequest = new List<bool>();
        notices.Requested = _ =>
        {
            bool free = playlistForProbe!.TryEnterPlaylistMutation(out IDisposable probe);
            probe?.Dispose();
            lock (admissionFreeAtRequest) { admissionFreeAtRequest.Add(free); }
        };
        using PlaylistWorkspaceViewModel workspace = CreateBackupWorkspace(databaseScope, databasePath,
            [new BMSTable { playlist_id = 1, name = "R", symbol = "R", bmt_sort = 1 }],
            out BMSPlaylist playlist, out _, modelUiScheduler: new TestUiScheduler(() => null),
            playlistWorkspaceDialogService: notices.Dialogs);
        playlistForProbe = playlist;
        Assert.IsTrue(playlist.TryEnterPlaylistMutation(out IDisposable held));
        try
        {
            await uiContext.RunAsync(() => workspace.ReportBmtOutputFailures(new[] { new BmtTableExportService.FileOperationFailure("out/locked.bmt", "sharing-denied") }));
        }
        finally { held.Dispose(); }

        await ConcurrencyProbe.AssertCompletesWhileHeldAsync(notices.WaitForRequestsAsync(1), "bmt-failure-request-after-idle");
        // 受付を保持したまま依頼する誤りは、依頼の時点で受付を取得できない（false）として記録されます。
        lock (admissionFreeAtRequest) { CollectionAssert.AreEqual(new[] { true }, admissionFreeAtRequest, "依頼の時点で受付を取得できます。"); }
        Assert.IsFalse(notices.BlockedOnUiContext, "UIの文脈から依頼しません。");
    }

    /// <summary>代表順序入口を実configの解析・読取り・置換失敗へ接続し、確定DB、実通知中のP、出力保全と修復後の明示操作を保証します。</summary>
    [TestMethod]
    // corruptはJSON解析、readは共有拒否の読込、replaceは読める共有lock下の置換失敗です。
    [DataRow("corrupt")]
    [DataRow("read")]
    [DataRow("replace")]
    public async Task BmtOrderConfigFailure_KeepsCommittedOrderAndAdmissionThroughNotification(string fault)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspacePersistenceCommandTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TestBmsPlaylist? playlist = null;
        PlaylistWorkspaceViewModel? workspace = null;
        Task? operation = null;
        FileStream? heldConfig = null;
        bool failureObserved = false;
        Exception? primaryFailure = null;
        try
        {
            // 表示は未完了のまま保持し、保存の操作が表示を待たずに完了し、Pを解放済みであることを確認します。
            using var uiContext = new SingleThreadSynchronizationContext();
            using var notices = new PlaylistNoticeProbe(() => SynchronizationContext.Current == uiContext) { HoldDisplay = true };
            (TestBmsPlaylist Playlist, PlaylistWorkspaceViewModel Workspace, string DatabasePath, string ConfigPath, string OutputPath) fixture = await CreateBmtOrderFailureFixtureAsync(databaseScope, directory, outputEnabled: true, playlistWorkspaceDialogService: notices.Dialogs);
            playlist = fixture.Playlist;
            workspace = fixture.Workspace;
            string originalConfig = File.ReadAllText(fixture.ConfigPath);
            string[] files = Directory.GetFiles(fixture.OutputPath);
            Dictionary<string, byte[]> bytes = files.ToDictionary(path => path, File.ReadAllBytes);
            Dictionary<string, DateTime> times = files.ToDictionary(path => path, File.GetLastWriteTimeUtc);
            if (fault == "corrupt") { File.WriteAllText(fixture.ConfigPath, "{"); }
            else { heldConfig = new FileStream(fixture.ConfigPath, FileMode.Open, FileAccess.Read, fault == "read" ? FileShare.None : FileShare.ReadWrite); }
            PlaylistWorkspaceViewModel startedWorkspace = workspace;
            operation = uiContext.RunAsync(() => startedWorkspace.MoveSummaryRowsToBmtTopAsync([startedWorkspace.PlaylistSummaryView.Single(row => row.PlaylistId == 3)]));
            PlaylistMutationPostCommitException failure = await Assert.ThrowsExactlyAsync<PlaylistMutationPostCommitException>(() => operation);
            failureObserved = true;
            Assert.IsInstanceOfType(failure.GetBaseException(), fault == "corrupt" ? typeof(Newtonsoft.Json.JsonReaderException) : typeof(IOException));
            await notices.WaitForRequestsAsync(1);
            Assert.IsFalse(notices.BlockedOnUiContext, "UIの文脈から依頼しません。");
            Assert.AreEqual(1, notices.Messages.Count);
            StringAssert.Contains(notices.Messages[0].MessageBoxText, fixture.ConfigPath);
            StringAssert.Contains(notices.Messages[0].MessageBoxText, failure.GetBaseException().Message);
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.DatabasePath).OpenSongDbReadOnly())
            {
                CollectionAssert.AreEqual(new int?[] { 3, 1, 2 }, verify.Table<BMSTable>().OrderBy(table => table.bmt_sort).Select(table => table.playlist_id).ToArray());
            }
            Assert.IsTrue(playlist.TryEnterPlaylistMutation(out IDisposable acceptedWhileDisplayHeld), "表示が未完了でも、保存の受付は解放済みです。");
            acceptedWhileDisplayHeld.Dispose();
            foreach (string file in files)
            {
                CollectionAssert.AreEqual(bytes[file], File.ReadAllBytes(file));
                Assert.AreEqual(times[file], File.GetLastWriteTimeUtc(file));
            }
            await playlist.WaitForPlaylistMutationIdleAsync();
            heldConfig?.Dispose();
            heldConfig = null;
            Assert.AreEqual(fault == "corrupt" ? "{" : originalConfig, File.ReadAllText(fixture.ConfigPath));
            var repaired = Newtonsoft.Json.Linq.JObject.Parse(originalConfig);
            var repairedUrls = repaired["tableURL"] as Newtonsoft.Json.Linq.JArray;
            Assert.IsNotNull(repairedUrls);
            repairedUrls.Insert(1, "https://example.com/repaired-unmanaged");
            File.WriteAllText(fixture.ConfigPath, repaired.ToString());
            operation = workspace.MoveSummaryRowsToBmtTopAsync([workspace.PlaylistSummaryView.Single(row => row.PlaylistId == 2)]);
            await operation;
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.DatabasePath).OpenSongDbReadOnly())
            {
                CollectionAssert.AreEqual(new int?[] { 2, 3, 1 }, verify.Table<BMSTable>().OrderBy(table => table.bmt_sort).Select(table => table.playlist_id).ToArray());
            }
            var actualUrls = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(fixture.ConfigPath))["tableURL"] as Newtonsoft.Json.Linq.JArray;
            Assert.IsNotNull(actualUrls);
            CollectionAssert.AreEqual(new[] { "https://example.com/unmanaged", "https://example.com/repaired-unmanaged", "bemusicseeker://playlist/2", "bemusicseeker://playlist/3", "bemusicseeker://playlist/1" }, actualUrls.Values<string>().ToArray());
            Assert.AreEqual(1, notices.Messages.Count, "修復後の成功は通知を依頼しません。");
            foreach (string file in files)
            {
                CollectionAssert.AreEqual(bytes[file], File.ReadAllBytes(file));
                Assert.AreEqual(times[file], File.GetLastWriteTimeUtc(file));
            }
        }
        catch (Exception exception) { primaryFailure = exception; throw; }
        finally
        {
            release.TrySetResult();
            try
            {
                try { if (operation != null) { await operation; } }
                catch (Exception cleanupFailure) when (primaryFailure != null || failureObserved)
                {
                    Trace.WriteLine("BMT設定失敗テストの操作回収: " + cleanupFailure);
                }
                try
                {
                    if (playlist != null) { await playlist.WaitForPlaylistMutationIdleAsync(); }
                    if (workspace != null)
                    {
                        workspace.StopPlaylistSummaryDataBuild();
                        await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
                    }
                }
                finally { heldConfig?.Dispose(); Directory.Delete(directory, recursive: true); }
            }
            catch (Exception cleanupFailure) when (primaryFailure != null)
            {
                Trace.WriteLine("BMT設定失敗テストの資源回収: " + cleanupFailure);
            }
        }
    }


    /// <summary>
    /// 復元の失敗で、BMT 出力の失敗が先に集まっていても、復元の失敗の通知を補い、BMT の警告と両方を表示します。
    /// BMT の警告を「警告・エラーが集まっている」と数えて、復元の失敗の通知を落とす誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task PlaylistRestore_BmtOutputFailureDoesNotSuppressTheRestoreFailureNotice()
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(owned.RootDirectory, "restore-bmt-failure");
        Directory.CreateDirectory(directory);
        string databasePath = Path.Combine(directory, "song.db");
        using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(databasePath)) { }
        using PlaylistWorkspaceViewModel workspace = CreateBackupWorkspace(databaseScope, databasePath,
            [new BMSTable { playlist_id = 1, name = "R", symbol = "R", bmt_sort = 1 }],
            out BMSPlaylist _, out PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService dialogs,
            modelUiScheduler: new TestUiScheduler(() => null));

        bool restored = await workspace.RestorePlaylistBackupAsync(Path.Combine(directory, "absent.sql"), () =>
        {
            workspace.ReportBmtOutputFailures(new[] { new BmtTableExportService.FileOperationFailure("restore-output/locked.bmt", "sharing-denied") });
            return Task.FromResult(true);
        });

        Assert.IsFalse(restored);
        Assert.AreEqual(2, dialogs.MessageRequests.Count, "BMT の警告と、復元の失敗の通知の両方を表示します。");
        UiMessageRequest warning = dialogs.MessageRequests.Single(request => request.Icon == System.Windows.MessageBoxImage.Exclamation);
        Assert.AreEqual(string.Format(Resources.Beatoraja_bmt_output_failure_format, "restore-output/locked.bmt", "sharing-denied"), warning.MessageBoxText);
        UiMessageRequest failure = dialogs.MessageRequests.Single(request => request.Icon == System.Windows.MessageBoxImage.Hand);
        StringAssert.Contains(failure.MessageBoxText, Resources.Msg_failed_playlist_restore);
    }

    /// <summary>
    /// 復元の失敗で、出力を止めた表の警告が先に集まっていても、復元の失敗の通知を補い、停止警告と両方を表示します。
    /// 停止警告を「警告・エラーが集まっている」と数えて、復元の失敗の通知を落とす誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task PlaylistRestore_StoppedOutputsWarningDoesNotSuppressTheRestoreFailureNotice()
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(owned.RootDirectory, "restore-stopped-failure");
        Directory.CreateDirectory(directory);
        string databasePath = Path.Combine(directory, "song.db");
        using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(databasePath)) { }
        using PlaylistWorkspaceViewModel workspace = CreateBackupWorkspace(databaseScope, databasePath,
            [new BMSTable { playlist_id = 1, name = "R", symbol = "R", bmt_sort = 1 }],
            out BMSPlaylist playlist, out PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService dialogs,
            modelUiScheduler: new TestUiScheduler(() => null));

        bool restored = await workspace.RestorePlaylistBackupAsync(Path.Combine(directory, "absent.sql"), () =>
        {
            playlist.OperationNotificationOwner.ReportStoppedOutput(new PlaylistStoppedOutput("Stopped", @"C:\Output\Shared", PlaylistOutputStopReason.Collision));
            return Task.FromResult(true);
        });

        Assert.IsFalse(restored);
        Assert.AreEqual(2, dialogs.MessageRequests.Count, "停止警告と、復元の失敗の通知の両方を表示します。");
        UiMessageRequest warning = dialogs.MessageRequests.Single(request => request.Icon == System.Windows.MessageBoxImage.Exclamation);
        StringAssert.Contains(warning.MessageBoxText, @"Stopped: C:\Output\Shared");
        UiMessageRequest failure = dialogs.MessageRequests.Single(request => request.Icon == System.Windows.MessageBoxImage.Hand);
        StringAssert.Contains(failure.MessageBoxText, Resources.Msg_failed_playlist_restore);
    }

    /// <summary>
    /// 四つの順序入口でconfig出力失敗後もheader表示TaskとPを保持し、解放後に元失敗と次受付へ到達します。
    /// 出力失敗の通知は、Pを保持している間は依頼せず、Pが解放されて空いた後に、受付を取得できる状態で一件だけ依頼します。
    /// </summary>
    [TestMethod]
    [DataRow("current")]
    [DataRow("top")]
    [DataRow("bottom")]
    [DataRow("drag")]
    public async Task BmtOrderOutputFailure_WaitsForSavedHeaderDelivery(string route)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(owned.RootDirectory, "order-header-gate");
        Directory.CreateDirectory(directory);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // 操作をUIの文脈から始め、通知の依頼がUIの文脈から行われて同期にブロックしないことも確かめます。
        using var uiContext = new SingleThreadSynchronizationContext();
        using var notices = new PlaylistNoticeProbe(() => SynchronizationContext.Current == uiContext);
        var admissionFreeAtRequest = new List<bool>();
        bool hold = false;
        async Task Apply(Action action)
        {
            if (hold) { entered.TrySetResult(); await release.Task; }
            action();
        }
        (TestBmsPlaylist Playlist, PlaylistWorkspaceViewModel Workspace, string DatabasePath, string ConfigPath, string OutputPath) fixture = await CreateBmtOrderFailureFixtureAsync(databaseScope, directory, outputEnabled: true, restoreUiApplyScheduler: Apply, playlistWorkspaceDialogService: notices.Dialogs);
        using PlaylistWorkspaceViewModel workspace = fixture.Workspace;
        notices.Requested = _ =>
        {
            bool free;
            try { using LibraryFileMutationLease probe = fixture.Playlist.AcquirePlaylistMutationLease("order-notice-request-probe"); free = true; }
            catch (InvalidOperationException) { free = false; }
            lock (admissionFreeAtRequest) { admissionFreeAtRequest.Add(free); }
        };
        Task? operation = null;
        try
        {
            PlaylistSummaryRow[] rows = workspace.PlaylistSummaryView.ToArray();
            string config = File.ReadAllText(fixture.ConfigPath);
            File.WriteAllText(fixture.ConfigPath, "{");
            hold = true;
            operation = uiContext.RunAsync(() => route switch
            {
                "current" => workspace.ApplyCurrentVisibleBmtOrderAsync(rows.Reverse()),
                "top" => workspace.MoveSummaryRowsToBmtTopAsync([rows[2]]),
                "bottom" => workspace.MoveSummaryRowsToBmtBottomAsync([rows[0]]),
                _ => workspace.DropSummaryRowsInBmtOrderAsync(rows, [rows[2]], 0)
            });
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, operation, "order output failure and header gate");
            Assert.IsFalse(operation.IsCompleted);
            Assert.AreEqual(0, notices.Messages.Count, "Pを保持している間は、出力失敗の通知を依頼しません。");
            Assert.IsFalse(fixture.Playlist.WaitForPlaylistMutationIdleAsync().IsCompleted);
            Assert.ThrowsExactly<InvalidOperationException>(() => fixture.Playlist.AcquirePlaylistMutationLease("order-gate-competing"));
            int[] expected = route == "current" ? [3, 2, 1] : route == "bottom" ? [2, 3, 1] : [3, 1, 2];
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.DatabasePath).OpenSongDbReadOnly())
            { CollectionAssert.AreEqual(expected, verify.Table<BMSTable>().OrderBy(table => table.bmt_sort).Select(table => table.playlist_id ?? throw new AssertFailedException("保存表のIDがありません。")).ToArray()); }
            // DBの新順序は確定済みですが、現在行への投影は未完了です。
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, rows.Select(row => row.BmtSort).ToArray());
            release.TrySetResult();
            PlaylistMutationPostCommitException failure = await Assert.ThrowsExactlyAsync<PlaylistMutationPostCommitException>(() => operation);
            Assert.IsInstanceOfType<Newtonsoft.Json.JsonReaderException>(failure.GetBaseException());
            CollectionAssert.AreEqual(expected, workspace.PlaylistSummaryView.Select(row => row.PlaylistId ?? throw new AssertFailedException("現在行のIDがありません。")).ToArray());
            foreach (PlaylistSummaryRow row in rows) { Assert.AreEqual(fixture.Playlist.BMSTables.Single(table => table.playlist_id == row.PlaylistId).bmt_sort, row.BmtSort); }
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(notices.WaitForRequestsAsync(1), "order-bmt-failure-notice-request");
            lock (admissionFreeAtRequest) { CollectionAssert.AreEqual(new[] { true }, admissionFreeAtRequest, "通知の依頼の時点で、Pを取得できます。"); }
            Assert.IsFalse(notices.BlockedOnUiContext);
            File.WriteAllText(fixture.ConfigPath, config);
            hold = false;
            using LibraryFileMutationLease next = fixture.Playlist.AcquirePlaylistMutationLease("order-gate-next");
        }
        finally
        {
            release.TrySetResult();
            if (operation != null) { try { await operation; } catch (PlaylistMutationPostCommitException) { } }
            await fixture.Playlist.WaitForPlaylistMutationIdleAsync();
            workspace.StopPlaylistSummaryDataBuild(); await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            fixture.Playlist.RequestShutdown("order-header-gate-test");
        }
    }

    /// <summary>保持falseでも無効の通常順序編集は実config・台帳の読取不能へ依存せず、DBだけを保存し通知・出力変更を行わないことを保証します。</summary>
    [TestMethod]
    public async Task BmtOrderDisabled_SavesOrderWithoutReadingLockedConfigOrManifest()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspacePersistenceCommandTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestBmsPlaylist? playlist = null;
        PlaylistWorkspaceViewModel? workspace = null;
        FileStream? heldConfig = null;
        FileStream? heldManifest = null;
        Task? operation = null;
        Exception? primaryFailure = null;
        using var noOutputNotices = new PlaylistNoticeProbe(() => false);
        try
        {
            (TestBmsPlaylist Playlist, PlaylistWorkspaceViewModel Workspace, string DatabasePath, string ConfigPath, string OutputPath) fixture = await CreateBmtOrderFailureFixtureAsync(databaseScope, directory, outputEnabled: false, playlistWorkspaceDialogService: noOutputNotices.Dialogs);
            playlist = fixture.Playlist;
            workspace = fixture.Workspace;
            string manifest = Path.Combine(fixture.OutputPath, BmtTableExportService.ManifestFileName);
            string[] files = Directory.GetFiles(fixture.OutputPath);
            Dictionary<string, byte[]> bytes = files.ToDictionary(path => path, File.ReadAllBytes);
            Dictionary<string, DateTime> times = files.ToDictionary(path => path, File.GetLastWriteTimeUtc);
            byte[] configBytes = File.ReadAllBytes(fixture.ConfigPath);
            DateTime configTime = File.GetLastWriteTimeUtc(fixture.ConfigPath);
            heldConfig = new FileStream(fixture.ConfigPath, FileMode.Open, FileAccess.Read, FileShare.None);
            heldManifest = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.None);
            operation = workspace.MoveSummaryRowsToBmtTopAsync([workspace.PlaylistSummaryView.Single(row => row.PlaylistId == 3)]);
            await operation;
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.DatabasePath).OpenSongDbReadOnly())
            {
                CollectionAssert.AreEqual(new int?[] { 3, 1, 2 }, verify.Table<BMSTable>().OrderBy(table => table.bmt_sort).Select(table => table.playlist_id).ToArray());
            }
            Assert.AreEqual(0, noOutputNotices.Messages.Count);
            foreach (string file in files)
            {
                byte[] actual = new byte[bytes[file].Length];
                if (file == manifest) { heldManifest.ReadExactly(actual); }
                else { actual = File.ReadAllBytes(file); }
                CollectionAssert.AreEqual(bytes[file], actual);
                Assert.AreEqual(times[file], File.GetLastWriteTimeUtc(file));
            }
            byte[] actualConfig = new byte[configBytes.Length];
            heldConfig.ReadExactly(actualConfig);
            CollectionAssert.AreEqual(configBytes, actualConfig);
            Assert.AreEqual(configTime, File.GetLastWriteTimeUtc(fixture.ConfigPath));
            Assert.IsTrue(playlist.TryEnterPlaylistMutation(out IDisposable next));
            next.Dispose();
        }
        catch (Exception exception) { primaryFailure = exception; throw; }
        finally
        {
            try
            {
                try
                {
                    try { if (operation != null) { await operation; } }
                    catch (Exception cleanupFailure) when (primaryFailure != null)
                    {
                        Trace.WriteLine("無効BMTテストの操作回収: " + cleanupFailure);
                    }
                    if (playlist != null) { await playlist.WaitForPlaylistMutationIdleAsync(); }
                    if (workspace != null)
                    {
                        workspace.StopPlaylistSummaryDataBuild();
                        await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
                    }
                }
                finally { heldManifest?.Dispose(); heldConfig?.Dispose(); Directory.Delete(directory, recursive: true); }
            }
            catch (Exception cleanupFailure) when (primaryFailure != null)
            {
                Trace.WriteLine("無効BMTテストの資源回収: " + cleanupFailure);
            }
        }
    }

    /// <summary>設定失敗と無効操作の判定に共用する、実SQLite・gzip・台帳・configと本番通知接続を持つ三表を準備します。</summary>
    /// <param name="databaseScope">呼出し元と接続・書込み排他を共有するfixtureのDB所有者。</param>
    private static async Task<(TestBmsPlaylist Playlist, PlaylistWorkspaceViewModel Workspace, string DatabasePath, string ConfigPath, string OutputPath)> CreateBmtOrderFailureFixtureAsync(ApplicationDatabaseScope databaseScope, string directory, bool outputEnabled, Func<Action, Task>? restoreUiApplyScheduler = null, IUiDialogService? playlistWorkspaceDialogService = null)
    {
        string db = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, directory);
        PlaylistPersistenceRepository.EnsureSchema(databaseScope, db);
        string root = Path.Combine(directory, "beatoraja");
        string output = Path.Combine(root, "table");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(root, "beatoraja.jar"), string.Empty);
        string config = Path.Combine(root, BeatorajaConfigService.ConfigFileName);
        File.WriteAllText(config, "{\"tablepath\":\"table\",\"tableURL\":[\"https://example.com/unmanaged\"]}");
        var options = new BeatorajaBmtOptionsSnapshot { EnableBeatorajaBmtOutput = true, BeatorajaRootPath = root, RegisterBeatorajaBmtUrls = true };
        BMSTable[] tables = Enumerable.Range(1, 3).Select(id => new BMSTable
        {
            playlist_id = id,
            name = "Table " + id,
            bmt_sort = id,
            last_update = new DateTime(2024, 1, 1),
            Folder_order = ["Folder"],
            entries = [new BMSTableEntry { title = "Song " + id, md5 = new string((char)('a' + id), 32), folder = "Folder" }]
        }).ToArray();
        var playlist = new TestBmsPlaylist(databaseScope, db, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => options, () => new CustomFolderOutputSettingsSnapshot(), PlaylistTestFixture.CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, db, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null))
        { BMSTables = new ObservableCollection<BMSTable>(tables) };
        playlist.CommitBMSTablesWithEntriesToDB(tables);
        await playlist.BmtOutput.ExportAllAsync("config-failure-initial");
        File.WriteAllText(Path.Combine(output, "unmanaged.bmt"), "unmanaged-content");
        options = new BeatorajaBmtOptionsSnapshot { EnableBeatorajaBmtOutput = outputEnabled, BeatorajaRootPath = root, RegisterBeatorajaBmtUrls = true, KeepBeatorajaBmtFilesWhenOutputDisabled = false };
        var library = new TestBmsLibrary(databaseScope, db, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null));
        PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(out _, playlistStoreProvider: () => playlist,
            playlistLibraryProvider: () => library,
            playlistSummaryBmtSort: new PlaylistSummaryBmtSortCoordinator(() => playlist, () => playlist.BMSTables),
            restoreUiApplyScheduler: restoreUiApplyScheduler, playlistWorkspaceDialogService: playlistWorkspaceDialogService);
        workspace.RefreshPlaylistTreeTables(playlist, library);
        workspace.IsPlaylistSummaryMode = true;
        workspace.RequestPlaylistSummarySort(nameof(PlaylistSummaryRow.BmtSort), System.ComponentModel.ListSortDirection.Ascending);
        workspace.RebuildPlaylistSummaryView(runAsync: false);
        playlist.BmtOutput.FailureReporter = workspace.ReportBmtOutputFailures;
        return (playlist, workspace, db, config, output);
    }

    /// <summary>実backupを別DBへ復元して日本語名を保持し、未接続・空集合の警告と書込み失敗のerrorを区別します。通知先が失敗しても確定bytesを保持し、失敗を再送出せず既存backupを保護します。</summary>
    [TestMethod]
    public async Task PlaylistWorkspaceBackupPlaylistAsync_PublishesSuccessWarningAndFailureReceipts()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspaceViewModelTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var unavailableDialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            PlaylistWorkspaceViewModel unavailableWorkspace = CreateDetailWorkspace(out _, playlistWorkspaceDialogService: unavailableDialogs);
            string unavailablePath = Path.Combine(tempDirectory, "unavailable-backup.sql");

            await unavailableWorkspace.BackupPlaylistAsync(unavailablePath);

            Assert.IsFalse(File.Exists(unavailablePath));
            UiMessageRequest unavailableNotice = unavailableDialogs.MessageRequests.Single();
            Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, unavailableNotice.Icon);
            StringAssert.Contains(unavailableNotice.MessageBoxText, BeMusicSeeker.Properties.Resources.Msg_warn_playlist_backup);

            string successDbDirectory = Path.Combine(tempDirectory, "success");
            Directory.CreateDirectory(successDbDirectory);
            string successDbPath = Path.Combine(successDbDirectory, "song.db");
            using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(successDbPath))
            {
            }
            BMSPlaylist successPlaylist;
            PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService successDialogs;
            PlaylistWorkspaceViewModel successWorkspace = CreateBackupWorkspace(databaseScope,
                successDbPath,
                [new BMSTable { playlist_id = 1, name = "バックアップ", symbol = "B", bmt_sort = 1 }],
                out successPlaylist,
                out successDialogs, modelUiScheduler: new TestUiScheduler(() => null));
            successPlaylist.CommitBMSTableHeaderToDB(successPlaylist.BMSTables.Single());
            string successPath = Path.Combine(tempDirectory, "backup.sql");

            await successWorkspace.BackupPlaylistAsync(successPath);

            Assert.IsTrue(File.Exists(successPath));
            byte[] backupBytes = File.ReadAllBytes(successPath);
            Assert.IsFalse(backupBytes.Length >= 3
                && backupBytes[0] == 0xEF
                && backupBytes[1] == 0xBB
                && backupBytes[2] == 0xBF);
            string backupDump = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetString(backupBytes);
            string roundTripDbDirectory = Path.Combine(tempDirectory, "round-trip");
            Directory.CreateDirectory(roundTripDbDirectory);
            string roundTripDbPath = Path.Combine(roundTripDbDirectory, "song.db");
            using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(roundTripDbPath))
            {
            }
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, roundTripDbPath);
            new PlaylistPersistenceRepository(databaseScope, roundTripDbPath).LoadPlaylistDump(backupDump);
            using (LR2SongDBExtended verifyRoundTrip = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), roundTripDbPath).OpenSongDbReadOnly())
            {
                BMSTable restored = verifyRoundTrip.Table<BMSTable>().Single();
                Assert.AreEqual("バックアップ", restored.name);
                Assert.AreEqual("B", restored.symbol);
            }
            Assert.AreEqual(1, successDialogs.MessageRequests.Count);
            Assert.AreEqual(System.Windows.MessageBoxImage.Asterisk, successDialogs.MessageRequests[0].Icon);
            StringAssert.Contains(successDialogs.MessageRequests[0].MessageBoxText, BeMusicSeeker.Properties.Resources.Msg_success_playlist_backup);

            // 通知窓口が同期で失敗しても、確定した保存の結果を変えず、操作は失敗しません。
            successDialogs.MessageTaskFactory = _ => throw new InvalidOperationException("backup notification dialog failed");
            string notifiedSuccessPath = Path.Combine(tempDirectory, "notified-success.sql");
            await successWorkspace.BackupPlaylistAsync(notifiedSuccessPath);
            CollectionAssert.AreEqual(backupBytes, File.ReadAllBytes(notifiedSuccessPath));
            Assert.AreEqual(2, successDialogs.MessageRequests.Count);
            successDialogs.MessageTaskFactory = null;

            string previousBackupPath = Path.Combine(tempDirectory, "previous-backup.sql");
            byte[] previousBackupBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes("previous backup bytes");
            File.WriteAllBytes(previousBackupPath, previousBackupBytes);
            using (var lockedDestination = new FileStream(
                previousBackupPath,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None))
            {
                await successWorkspace.BackupPlaylistAsync(previousBackupPath);
            }
            CollectionAssert.AreEqual(previousBackupBytes, File.ReadAllBytes(previousBackupPath));
            Assert.AreEqual(3, successDialogs.MessageRequests.Count);
            Assert.AreEqual(System.Windows.MessageBoxImage.Hand, successDialogs.MessageRequests[2].Icon);

            string emptyDbDirectory = Path.Combine(tempDirectory, "empty");
            Directory.CreateDirectory(emptyDbDirectory);
            string emptyDbPath = Path.Combine(emptyDbDirectory, "song.db");
            using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(emptyDbPath))
            {
            }
            BMSPlaylist emptyPlaylist;
            PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService emptyDialogs;
            PlaylistWorkspaceViewModel emptyWorkspace = CreateBackupWorkspace(databaseScope,
                emptyDbPath,
                [],
                out emptyPlaylist,
                out emptyDialogs, modelUiScheduler: new TestUiScheduler(() => null));
            string emptyPath = Path.Combine(tempDirectory, "empty-backup.sql");

            await emptyWorkspace.BackupPlaylistAsync(emptyPath);

            Assert.IsFalse(File.Exists(emptyPath));
            UiMessageRequest emptyNotice = emptyDialogs.MessageRequests.Single();
            Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, emptyNotice.Icon);
            StringAssert.Contains(emptyNotice.MessageBoxText, BeMusicSeeker.Properties.Resources.Msg_warn_playlist_backup);

            string failureDbDirectory = Path.Combine(tempDirectory, "failure");
            Directory.CreateDirectory(failureDbDirectory);
            string failureDbPath = Path.Combine(failureDbDirectory, "song.db");
            using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(failureDbPath))
            {
            }
            BMSPlaylist failurePlaylist;
            PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService failureDialogs;
            PlaylistWorkspaceViewModel failureWorkspace = CreateBackupWorkspace(databaseScope,
                failureDbPath,
                [new BMSTable { playlist_id = 2, name = "Failure", symbol = "F", bmt_sort = 1 }],
                out failurePlaylist,
                out failureDialogs, modelUiScheduler: new TestUiScheduler(() => null));
            string invalidPath = Path.Combine(tempDirectory, "missing", "backup.sql");

            await failureWorkspace.BackupPlaylistAsync(invalidPath);

            Assert.IsFalse(File.Exists(invalidPath));
            UiMessageRequest failureNotification = failureDialogs.MessageRequests.Single();
            Assert.AreEqual(System.Windows.MessageBoxImage.Hand, failureNotification.Icon);
            StringAssert.Contains(
                failureNotification.MessageBoxText,
                BeMusicSeeker.Properties.Resources.Msg_failed_playlist_backup);
            StringAssert.Contains(failureNotification.MessageBoxText, "missing");
            Assert.IsFalse(failureDialogs.MessageRequests.Any(request => request.MessageBoxText.IndexOf(
                BeMusicSeeker.Properties.Resources.Msg_success_playlist_backup,
                StringComparison.Ordinal) >= 0));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>DB確定後のUI所属検査を失敗させ、確定DBと旧表示集合を区別し、一回のerror通知と終了不可の結果を返してDB lockを残しません。</summary>
    [TestMethod]
    public async Task PlaylistWorkspaceRestorePlaylistBackupAsync_UiApplyFailureKeepsCommittedDatabaseAndOldCollection()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspaceViewModelTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = Path.Combine(tempDirectory, "song.db");
            using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(songDbPath))
            {
            }
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.Execute("INSERT INTO playlist (playlist_id, name, symbol, folder_order, folder_sort_key, folder_sort_ascending, entry_type, page_url, header_url, data_url, compat_prefix, last_update, org_name, org_symbol, ignore_folder_output, is_external_sync, output_dir, is_root_folder) VALUES (1, 'Before background restore', 'before', '', 0, 1, 0, NULL, NULL, NULL, NULL, 638857728000000000, NULL, NULL, 0, 0, NULL, 0);");
            }

            PlaylistWorkspaceViewModel workspace = CreateBackupWorkspace(databaseScope,
                songDbPath,
                [new BMSTable { playlist_id = 1, name = "Before background restore", symbol = "before" }],
                out BMSPlaylist _,
                out PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService dialogs,
                action => Task.Run(action),
                restoreUiThreadCheck: () => false, modelUiScheduler: new TestUiScheduler(() => null));
            string backupPath = Path.Combine(tempDirectory, "restore.sql");
            File.WriteAllText(backupPath, CreatePlaylistRestoreDump(2, "Should not apply", "rejected"), Encoding.UTF8);

            Assert.IsFalse(await workspace.RestorePlaylistBackupAsync(backupPath));

            UiMessageRequest failure = dialogs.MessageRequests.Single();
            Assert.AreEqual(System.Windows.MessageBoxImage.Hand, failure.Icon);
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                BMSTable existing = verify.Table<BMSTable>().Single();
                Assert.AreEqual(2, existing.playlist_id);
                Assert.AreEqual("Should not apply", existing.name);
            }
            Assert.AreEqual("Before background restore", workspace.CapturePlaylistTreeTablesSnapshot().Single().name);
            Assert.IsFalse(databaseScope.IsSongGateEnteredByCurrentThread);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>途中まで有効なSQL dumpの後半を失敗させ、実DBの表・行・courseと旧モデル参照を全て保持し、失敗通知後の次保存を受理します。</summary>
    [TestMethod]
    public async Task PlaylistWorkspaceRestorePlaylistBackupAsync_RollsBackInvalidDumpAndReleasesLock()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspaceViewModelTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = Path.Combine(tempDirectory, "song.db");
            using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(songDbPath))
            {
            }
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.Execute("INSERT INTO playlist (playlist_id, name, symbol, folder_order, folder_sort_key, folder_sort_ascending, entry_type, page_url, header_url, data_url, compat_prefix, last_update, org_name, org_symbol, ignore_folder_output, is_external_sync, output_dir, is_root_folder) VALUES (1, 'Keep on failure', 'keep', '', 0, 1, 0, NULL, NULL, NULL, NULL, 638857728000000000, NULL, NULL, 0, 0, NULL, 0);");
            }

            PlaylistWorkspaceViewModel workspace = CreateBackupWorkspace(databaseScope,
                songDbPath,
                [new BMSTable { playlist_id = 1, name = "Keep on failure", symbol = "keep" }],
                out BMSPlaylist playlist,
                out PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService dialogs, modelUiScheduler: new TestUiScheduler(() => null));
            using (LR2SongDBExtended seed = databaseScope.OpenSongWrite(songDbPath))
            {
                seed.Execute("INSERT INTO playlist_entry (playlist_id, md5, title) VALUES (1, 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', 'Old entry');");
                seed.Execute("INSERT INTO playlist_course (playlist_id, course_order, course_json) VALUES (1, 0, '{old-course}');");
            }
            BMSTable oldLive = playlist.BMSTables.Single();
            string invalidBackupPath = Path.Combine(tempDirectory, "invalid.sql");
            File.WriteAllText(
                invalidBackupPath,
                CreatePlaylistRestoreDump(2, "Partial replacement", "P") + "\v" + Environment.NewLine + "THIS IS NOT SQL",
                Encoding.UTF8);

            Assert.IsFalse(await workspace.RestorePlaylistBackupAsync(invalidBackupPath));

            UiMessageRequest failure = dialogs.MessageRequests.Single();
            Assert.AreEqual(System.Windows.MessageBoxImage.Hand, failure.Icon);
            StringAssert.Contains(failure.MessageBoxText, BeMusicSeeker.Properties.Resources.Msg_failed_playlist_restore);
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual("Keep on failure", verify.Table<BMSTable>().Single().name);
                Assert.AreEqual("Old entry", verify.Table<LR2SongDBExtended.playlist_entry>().Single().title);
                Assert.AreEqual("{old-course}", verify.Table<LR2SongDBExtended.playlist_course>().Single().course_json);
            }
            Assert.AreSame(oldLive, playlist.BMSTables.Single());
            playlist.CommitBMSTableHeaderToDB(oldLive);
            Assert.IsFalse(databaseScope.IsSongGateEnteredByCurrentThread);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>復元の最終検査を実L/P取得中に呼び、拒否ではdump読取り・DB変更・出力へ進まず、終了不可を返して両受付を解放します。</summary>
    /// <remarks>存在しないdumpと通知0で読取り前の拒否を識別します。設定候補ごとの拒否条件はSettings系列、実復元の成功・必須失敗は隣接ケースが分担します。</remarks>
    [TestMethod]
    public async Task PlaylistWorkspaceRestorePlaylistBackupAsync_FinalCheckRefusesInsideAdmissionWithoutSideEffects()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspacePersistenceCommandTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestBmsLibrary? library = null;
        TestBmsPlaylist? playlist = null;
        PlaylistWorkspaceViewModel? workspace = null;
        try
        {
            string songDbPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, directory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null));
            int customOutputInputs = 0;
            int bmtOutputInputs = 0;
            var outputPort = new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath);
            playlist = new TestBmsPlaylist(new BmsPlaylistLibraryBindings(library), songDbPath, () => { customOutputInputs++; return new CustomFolderOutputSettingsSnapshot(); }, beatorajaBmtOptionsProvider: () => { bmtOutputInputs++; return new BeatorajaBmtOptionsSnapshot(); }, lr2PlaylistFolderSynchronization: outputPort, uiScheduler: new TestUiScheduler(() => null));
            var table = new BMSTable
            {
                playlist_id = 4203,
                name = "Keep on final refusal",
                symbol = "keep",
                entries = [new BMSTableEntry { md5 = new string('a', 32), title = "Keep entry", folder = "Folder" }]
            };
            playlist.BMSTables.Add(table);
            playlist.CommitBMSTableWithEntriesToDB(table);
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            workspace = BmsPlaylistTestSupport.CreatePlaylistWorkspace(playlist, library, playlistWorkspaceDialogService: dialogs);
            customOutputInputs = 0;
            bmtOutputInputs = 0;
            outputPort.Operations.Clear();
            int checks = 0;
            bool libraryHeldDuringCheck = false;
            bool playlistHeldDuringCheck = false;
            Task<bool> RefuseBeforeExitAsync()
            {
                checks++;
                libraryHeldDuringCheck = !library.OperationAdmission.TryEnter(out IDisposable libraryLease);
                libraryLease?.Dispose();
                playlistHeldDuringCheck = !playlist.TryEnterPlaylistMutation(out IDisposable playlistLease);
                playlistLease?.Dispose();
                return Task.FromResult(false);
            }
            string missingDump = Path.Combine(directory, "missing.sql");
            Assert.IsFalse(File.Exists(missingDump));

            Assert.IsFalse(await workspace.RestorePlaylistBackupAsync(missingDump, RefuseBeforeExitAsync), "最終検査の拒否では終了を許可しません。");

            Assert.AreEqual(1, checks);
            Assert.IsTrue(libraryHeldDuringCheck, "最終検査は実L取得後に行います。");
            Assert.IsTrue(playlistHeldDuringCheck, "最終検査は実P取得後に行います。");
            Assert.AreEqual(0, dialogs.MessageRequests.Count, "読込みへ進むと存在しないdumpの失敗通知が発生します。");
            Assert.AreEqual(0, customOutputInputs);
            Assert.AreEqual(0, bmtOutputInputs);
            Assert.AreEqual(0, outputPort.Operations.Count);
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                BMSTable persisted = verify.Table<BMSTable>().Single();
                Assert.AreEqual(4203, persisted.playlist_id);
                Assert.AreEqual("Keep on final refusal", persisted.name);
                Assert.AreEqual("keep", persisted.symbol);
                Assert.AreEqual("Keep entry", verify.Table<LR2SongDBExtended.playlist_entry>().Single().title);
            }
            Assert.AreSame(table, playlist.BMSTables.Single());
            Assert.AreSame(table, workspace.CapturePlaylistTreeTablesSnapshot().Single());
            Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable nextLibraryLease));
            using (nextLibraryLease)
            {
                Assert.IsTrue(playlist.TryEnterPlaylistMutation(out IDisposable nextPlaylistLease));
                nextPlaylistLease.Dispose();
            }
        }
        finally
        {
            workspace?.RefreshPlaylistTreeTables(null);
            playlist?.RequestShutdown("restore-final-refusal-fixture");
            library?.RequestShutdown("restore-final-refusal-fixture");
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }

    /// <summary>backup読取り失敗ではDB・モデル・公開一覧の既存表を保持し、L/P解放後にErrorを一回通知して終了不可を返します。</summary>
    [TestMethod]
    public async Task PlaylistWorkspaceRestorePlaylistBackupAsync_ReportsReadFailureWithoutAuthorizingExit()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using PlaylistWorkspaceTestPorts.OwnedPlaylistStore owned = PlaylistWorkspaceTestPorts.CreateOwnedPlaylistStore(databaseScope, modelUiScheduler: new TestUiScheduler(() => null));
        var table = new BMSTable { playlist_id = 4202, name = "Keep on read failure", symbol = "keep" };
        owned.Store.BMSTables.Add(table);
        owned.Store.CommitBMSTableHeaderToDB(table);
        var library = new TestBmsLibrary(owned.DatabaseScope, owned.SongDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
            }));
        bool libraryReleasedBeforeNotification = false;
        bool playlistReleasedBeforeNotification = false;
        var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService
        {
            MessageRequestedHook = _ =>
            {
                libraryReleasedBeforeNotification = library.OperationAdmission.TryEnter(out IDisposable libraryLease);
                libraryLease?.Dispose();
                playlistReleasedBeforeNotification = owned.Store.TryEnterPlaylistMutation(out IDisposable playlistLease);
                playlistLease?.Dispose();
            },
        };
        PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(out _, playlistStoreProvider: () => owned.Store,
            playlistLibraryProvider: () => library, playlistWorkspaceDialogService: dialogs);
        workspace.RefreshPlaylistTreeTables(owned.Store, library);
        try
        {
            Assert.AreSame(table, workspace.CapturePlaylistTreeTablesSnapshot().Single());
            string missingPath = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspaceViewModelTests) + "-" + Guid.NewGuid().ToString("N") + ".sql");

            Assert.IsFalse(await workspace.RestorePlaylistBackupAsync(missingPath));

            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(owned.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), owned.SongDbPath).OpenSongDbReadOnly())
            {
                BMSTable persisted = verify.Table<BMSTable>().Single();
                Assert.AreEqual(4202, persisted.playlist_id);
                Assert.AreEqual("Keep on read failure", persisted.name);
                Assert.AreEqual("keep", persisted.symbol);
            }
            Assert.AreSame(table, owned.Store.BMSTables.Single());
            BMSTable published = workspace.CapturePlaylistTreeTablesSnapshot().Single();
            Assert.AreSame(table, published);
            Assert.AreEqual(4202, published.playlist_id);
            Assert.AreEqual("Keep on read failure", published.name);
            Assert.AreEqual("keep", published.symbol);
            UiMessageRequest failure = dialogs.MessageRequests.Single();
            Assert.IsTrue(libraryReleasedBeforeNotification);
            Assert.IsTrue(playlistReleasedBeforeNotification);
            Assert.AreEqual(System.Windows.MessageBoxImage.Hand, failure.Icon);
            StringAssert.Contains(failure.MessageBoxText, BeMusicSeeker.Properties.Resources.Msg_failed_playlist_restore);
            StringAssert.Contains(failure.MessageBoxText, missingPath);
        }
        finally
        {
            workspace.RefreshPlaylistTreeTables(null);
        }
    }

    /// <summary>空Data_urlでは実headerから選択dataへ到達し、主要項目・空receiptとシリアライズ中の正本URLを保ちます。同名の別ディレクトリと両保存先の予約文字も区別します。</summary>
    [TestMethod]
    [DataRow("header.json", "data.json")]
    [DataRow("header.json", "other/header.json")]
    [DataRow("見出し # %23/header # %23.json", "データ # %23/data # %23.json")]
    public async Task PlaylistWorkspaceExportPlaylistTableAsync_WritesJsonAndPreservesDataUrl(string headerRelativePath, string dataRelativePath)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspaceViewModelTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            SerializationObservedTable table = CreateJsonExportTable();
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(out _, playlistWorkspaceDialogService: dialogs);
            string headerPath = Path.Combine(tempDirectory, headerRelativePath);
            string dataPath = Path.Combine(tempDirectory, dataRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(headerPath) ?? throw new InvalidOperationException());
            Directory.CreateDirectory(Path.GetDirectoryName(dataPath) ?? throw new InvalidOperationException());
            table.DataUrlReadObserver = () => AssertJsonExportSourceUrls(table, null);

            dialogs.JsonExportResults.Enqueue(new(UiDialogStatus.Accepted, new(headerPath, dataPath)));
            await workspace.ExportPlaylistTableAsync(table);

            AssertExportedJsonDataReference(headerPath, dataPath, absoluteFileReference: false);
            AssertJsonExportSourceUrls(table, null);
            Assert.AreEqual(0, dialogs.MessageRequests.Count, "出力の成功は通知を依頼しません。");
        }
        finally { Directory.Delete(tempDirectory, recursive: true); }
    }

    /// <summary>既存の絶対リモート参照と相対参照は選択したローカルdataへ置換せず、既存先の出力置換・主要項目・正本URL・空receiptを保ちます。</summary>
    [TestMethod]
    [DataRow("https://example.test/export-data.json")]
    [DataRow("../published/data%23.json")]
    public async Task PlaylistWorkspaceExportPlaylistTableAsync_PreservesExistingDataReference(string existingDataReference)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspaceViewModelTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            SerializationObservedTable table = CreateJsonExportTable();
            var persistedDataUrl = new Uri(existingDataReference, UriKind.RelativeOrAbsolute);
            table.Data_url = persistedDataUrl;
            table.DataUrlReadObserver = () => AssertJsonExportSourceUrls(table, persistedDataUrl);
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(out _, playlistWorkspaceDialogService: dialogs);
            string headerPath = Path.Combine(tempDirectory, "header.json");
            string otherDirectory = Path.Combine(tempDirectory, "other");
            Directory.CreateDirectory(otherDirectory);
            string dataPath = Path.Combine(otherDirectory, "header.json");
            File.WriteAllText(headerPath, "old header");
            File.WriteAllText(dataPath, "old data");

            dialogs.JsonExportResults.Enqueue(new(UiDialogStatus.Accepted, new(headerPath, dataPath)));
            await workspace.ExportPlaylistTableAsync(table);

            var header = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(headerPath));
            var data = Newtonsoft.Json.Linq.JArray.Parse(File.ReadAllText(dataPath));
            Assert.AreEqual(existingDataReference, (string?)header["data_url"]);
            Assert.AreEqual("Export chart", (string?)data[0]["title"]);
            AssertJsonExportSourceUrls(table, persistedDataUrl);
            Assert.AreEqual(0, dialogs.MessageRequests.Count, "出力の成功は通知を依頼しません。");
        }
        finally { Directory.Delete(tempDirectory, recursive: true); }
    }

    /// <summary>既存先の実Replace失敗と初回の保存失敗で旧内容または不在を保持し、header成功後のdata失敗を部分失敗として通知します。表示・診断故障でも次の明示出力へ進めます。</summary>
    [TestMethod]
    // 最初の四条件は旧テストの表示・診断故障の分離、最後は初回出力の不完全ファイル非公開を担います。
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    [DataRow(false, false, false)]
    public async Task PlaylistWorkspaceExportPlaylistTableAsync_PublishesFileFailureAndPreservesHeaderFirstOrder(
        bool failNotification, bool failDiagnostics, bool existingDestination)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspaceViewModelTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var table = new BMSTable { name = "Export failure", Folder_order = [] };
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            var diagnostics = new List<(Exception Exception, string Diagnostic)>();
            var presentationFailure = new InvalidOperationException("JSON export receipt display failed");
            var diagnosticFailure = new InvalidOperationException("JSON export diagnostic failed");
            bool injectNotificationFailure = failNotification;
            bool injectDiagnosticFailure = failDiagnostics;
            // 通知窓口の失敗は、操作の結果にも必須の診断先にも加えず、次の明示出力へ進めることを確認します。
            dialogs.MessageTaskFactory = request => injectNotificationFailure
                ? throw presentationFailure
                : Task.FromResult(UiDialogResult.FromMessageBoxResult(System.Windows.MessageBoxResult.OK));
            int seenMessages = 0;
            PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(out _,
                reloadFailureLog: (exception, diagnostic) =>
                {
                    diagnostics.Add((exception, diagnostic));
                    if (injectDiagnosticFailure) { throw diagnosticFailure; }
                }, playlistWorkspaceDialogService: dialogs);
            string headerPath = Path.Combine(tempDirectory, "header.json");
            string dataPath = Path.Combine(tempDirectory, existingDestination ? "data.json" : Path.Combine("missing", "data.json"));
            File.WriteAllText(headerPath, "old header");
            if (existingDestination) { File.WriteAllText(dataPath, "old data"); }
            // Delete共有を与えず、通常の直接上書きなら成功してしまう条件でReplace失敗を発生させます。
            using (FileStream? heldData = existingDestination
                ? new FileStream(dataPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null)
            {
                dialogs.JsonExportResults.Enqueue(new(UiDialogStatus.Accepted, new(headerPath, dataPath)));
                await workspace.ExportPlaylistTableAsync(table);
            }
            Assert.AreEqual("Export failure", (string?)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(headerPath))["name"]);
            if (existingDestination) { Assert.AreEqual("old data", File.ReadAllText(dataPath)); }
            else { Assert.IsFalse(File.Exists(dataPath)); }
            AssertExportFailure("data", dataPath, BeMusicSeeker.Properties.Resources.Playlist_json_export_partial_failure);

            seenMessages = dialogs.MessageRequests.Count;
            diagnostics.Clear();
            string failedHeader = existingDestination ? headerPath : Path.Combine(tempDirectory, "missing", "header.json");
            string untouchedData = Path.Combine(tempDirectory, "untouched-data.json");
            if (existingDestination)
            {
                File.WriteAllText(headerPath, "old header");
                File.WriteAllText(untouchedData, "untouched data");
            }
            using (FileStream? heldHeader = existingDestination
                ? new FileStream(failedHeader, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null)
            {
                dialogs.JsonExportResults.Enqueue(new(UiDialogStatus.Accepted, new(failedHeader, untouchedData)));
                await workspace.ExportPlaylistTableAsync(table);
            }
            if (existingDestination)
            {
                Assert.AreEqual("old header", File.ReadAllText(headerPath));
                Assert.AreEqual("untouched data", File.ReadAllText(untouchedData));
            }
            else
            {
                Assert.IsFalse(File.Exists(failedHeader));
                Assert.IsFalse(File.Exists(untouchedData));
            }
            AssertExportFailure("header", failedHeader, BeMusicSeeker.Properties.Resources.Msg_failed_save_playlist);

            injectNotificationFailure = false;
            injectDiagnosticFailure = false;
            seenMessages = dialogs.MessageRequests.Count;
            diagnostics.Clear();
            string freshData = Path.Combine(tempDirectory, "fresh-data.json");
            dialogs.JsonExportResults.Enqueue(new(UiDialogStatus.Accepted, new(headerPath, freshData)));
            await workspace.ExportPlaylistTableAsync(table);
            Assert.AreEqual("Export failure", (string?)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(headerPath))["name"]);
            Assert.AreEqual(0, Newtonsoft.Json.Linq.JArray.Parse(File.ReadAllText(freshData)).Count);
            Assert.IsNull(table.Data_url);
            Assert.AreEqual(seenMessages, dialogs.MessageRequests.Count, "出力の成功は通知を依頼しません。");
            Assert.AreEqual(0, diagnostics.Count);

            void AssertExportFailure(string stage, string path, string message)
            {
                Assert.IsNull(table.Data_url);
                UiMessageRequest failure = dialogs.MessageRequests.Skip(seenMessages).Single();
                Assert.AreEqual(System.Windows.MessageBoxImage.Hand, failure.Icon);
                Assert.AreEqual(message, failure.MessageBoxText);
                Assert.AreEqual(1, diagnostics.Count, "通知窓口の失敗は、操作の必須の診断先へ加えません。");
                Assert.IsInstanceOfType<IOException>(diagnostics[0].Exception);
                Assert.IsNotNull(diagnostics[0].Exception.InnerException, "元のI/O原因を保持します。");
                StringAssert.Contains(diagnostics[0].Diagnostic, "playlist_json_export_write_failed stage=" + stage);
                StringAssert.Contains(diagnostics[0].Diagnostic, "path=" + path);
            }
        }
        finally { Directory.Delete(tempDirectory, recursive: true); }
    }

    /// <summary>専用画面の取消と、Acceptedに混入した同一保存先をWorkspace入口で止め、既存ファイル・DB・正本を変更しません。条件網羅は保存先VMへ分担します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PlaylistWorkspaceExportPlaylistTableAsync_CancellationAndInvalidAcceptancePreserveState(bool cancelled)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspaceViewModelTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            var table = new BMSTable
            {
                playlist_id = 7820,
                name = "Unchanged",
                symbol = "KEEP",
                Folder_order = [],
                Header_url = new Uri("https://example.test/header.json"),
                Data_url = new Uri("https://example.test/data.json"),
                entries = [new BMSTableEntry { md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", title = "Kept entry" }]
            };
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot(), null, uiScheduler: new TestUiScheduler(() => null))
            { BMSTables = new ObservableCollection<BMSTable>([table]) };
            playlist.CommitBMSTableWithEntriesToDB(table);
            string beforeHeader = table.HeaderToJson();
            string beforeData = table.DataToJson();
            byte[] beforeDb = File.ReadAllBytes(songDbPath);
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(out _, playlistStoreProvider: () => playlist,
                playlistWorkspaceDialogService: dialogs);
            string headerPath = Path.Combine(tempDirectory, "header.json");
            string dataPath = Path.Combine(tempDirectory, "data.json");
            File.WriteAllText(headerPath, "existing header");
            File.WriteAllText(dataPath, "existing data");
            dialogs.JsonExportResults.Enqueue(new(cancelled ? UiDialogStatus.CancelledByUser : UiDialogStatus.Accepted,
                new(headerPath, Path.Combine(tempDirectory, ".", "HEADER.JSON"))));

            await workspace.ExportPlaylistTableAsync(table);

            Assert.AreEqual("existing header", File.ReadAllText(headerPath));
            Assert.AreEqual("existing data", File.ReadAllText(dataPath));
            Assert.AreEqual(beforeHeader, table.HeaderToJson());
            Assert.AreEqual(beforeData, table.DataToJson());
            CollectionAssert.AreEqual(beforeDb, File.ReadAllBytes(songDbPath));
            Assert.AreEqual(cancelled ? 0 : 1, dialogs.MessageRequests.Count, "操作の通知は依頼せず、同一保存先の拒否だけを案内します。");
            if (!cancelled)
            {
                Assert.AreEqual(BeMusicSeeker.Properties.Resources.Playlist_json_export_paths_same, dialogs.LastMessageRequest.MessageBoxText);
            }
        }
        finally { Directory.Delete(tempDirectory, recursive: true); }
    }

    /// <summary>専用画面の表示失敗を元例外付きで返し、ファイルや出力receiptを作りません。</summary>
    [TestMethod]
    public async Task PlaylistWorkspaceExportPlaylistTableAsync_DialogFailurePropagatesBeforeWriting()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistWorkspaceViewModelTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(out _, playlistWorkspaceDialogService: dialogs);
            var table = new BMSTable { name = "Export dialog failure", Folder_order = [] };
            string headerPath = Path.Combine(tempDirectory, "header.json");
            string dataPath = Path.Combine(tempDirectory, "data.json");
            File.WriteAllText(headerPath, "existing header");
            File.WriteAllText(dataPath, "existing data");
            var error = new IOException("export dialog unavailable");
            // 有効なパスが添付されていてもFailedをAcceptedとして使わないことを確認します。
            dialogs.JsonExportResults.Enqueue(new(UiDialogStatus.Failed, new(headerPath, dataPath), error: error));
            InvalidOperationException failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => workspace.ExportPlaylistTableAsync(table));
            Assert.AreSame(error, failure.InnerException);
            Assert.AreEqual("existing header", File.ReadAllText(headerPath));
            Assert.AreEqual("existing data", File.ReadAllText(dataPath));
            Assert.AreEqual(0, dialogs.MessageRequests.Count);
        }
        finally { Directory.Delete(tempDirectory, recursive: true); }
    }

    /// <summary>summary buildの後発開始で先行tokenを取消し、modeを外れたら後発も取消して新buildを拒否し、両完了後にidleへ戻します。</summary>
    [TestMethod]
    public void PlaylistWorkspaceSummaryDataBuildCancelsSupersededAndHiddenWork()
    {
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!);
        workspace.IsPlaylistSummaryMode = true;

        Assert.IsTrue(workspace.TryBeginPlaylistSummaryDataBuild(out PlaylistSummaryDataBuildRequest first));
        Assert.IsTrue(workspace.TryBeginPlaylistSummaryDataBuild(out PlaylistSummaryDataBuildRequest second));

        Assert.IsTrue(first.CancellationToken.IsCancellationRequested);
        Assert.IsFalse(second.CancellationToken.IsCancellationRequested);
        Assert.IsTrue(second.Generation > first.Generation);

        workspace.IsPlaylistSummaryMode = false;

        Assert.IsTrue(second.CancellationToken.IsCancellationRequested);
        Assert.IsFalse(workspace.TryBeginPlaylistSummaryDataBuild(out _));
        workspace.CompletePlaylistSummaryDataBuild(first);
        workspace.CompletePlaylistSummaryDataBuild(second);
        Assert.IsTrue(workspace.IsPlaylistSummaryDataBuildIdle);
    }

    /// <summary>重なる二buildのidle待機は先行完了だけで終端せず、後発buildの完了まで待つことを確認します。</summary>
    [TestMethod]
    public async Task PlaylistSummaryDataBuildIdleWaitIncludesEveryOverlappingBuild()
    {
        PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(out _);
        workspace.IsPlaylistSummaryMode = true;
        Assert.IsTrue(workspace.TryBeginPlaylistSummaryDataBuild(out PlaylistSummaryDataBuildRequest first));
        Task idle = workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
        Assert.IsTrue(workspace.TryBeginPlaylistSummaryDataBuild(out PlaylistSummaryDataBuildRequest second));

        workspace.CompletePlaylistSummaryDataBuild(first);
        Assert.IsFalse(idle.IsCompleted);
        workspace.CompletePlaylistSummaryDataBuild(second);

        await idle.ConfigureAwait(false);
    }

    /// <summary>同じ表・所持版の実count cacheは表示data世代が進んでも再利用し、明示count失効後だけ取得を拒否することを確認します。</summary>
    [TestMethod]
    public void PlaylistWorkspaceTableCountCacheReusesContentKeyAcrossDataGenerations()
    {
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!);
        var expected = new PlaylistSummaryCountResult
        {
            ScannedEntries = 4,
            TotalCharts = 3,
            OwnedCharts = 2
        };
        var table = new BMSTable
        {
            playlist_id = 1
        };
        Assert.IsTrue(workspace.CatalogSummaryOwner.TrySetTableCount(
            table,
            ownedSnapshotVersion: 1,
            countResult: expected,
            expectedGeneration: workspace.CatalogSummaryOwner.TableCountCacheGeneration));

        workspace.BeginPlaylistSummaryDataRebuildGeneration();
        workspace.BeginPlaylistSummaryDataRebuildGeneration();

        Assert.IsTrue(workspace.CatalogSummaryOwner.TryGetTableCount(table, ownedSnapshotVersion: 1, out PlaylistSummaryCountResult actual));
        Assert.AreEqual(expected.ScannedEntries, actual.ScannedEntries);
        Assert.AreEqual(expected.TotalCharts, actual.TotalCharts);
        Assert.AreEqual(expected.OwnedCharts, actual.OwnedCharts);

        workspace.CatalogSummaryOwner.InvalidateTableCounts();
        Assert.IsFalse(workspace.CatalogSummaryOwner.TryGetTableCount(table, ownedSnapshotVersion: 1, out _));
    }

    /// <summary>count cache失効前のbuild結果を保存しようとしても拒否し、古いcountを現cacheへ復活させないことを確認します。</summary>
    [TestMethod]
    public void PlaylistWorkspaceTableCountCacheRejectsResultFromBuildBeforeInvalidation()
    {
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!);
        workspace.IsPlaylistSummaryMode = true;
        Assert.IsTrue(workspace.TryBeginPlaylistSummaryDataBuild(out PlaylistSummaryDataBuildRequest staleBuild));
        var staleResult = new PlaylistSummaryCountResult
        {
            ScannedEntries = 4,
            TotalCharts = 3,
            OwnedCharts = 2
        };

        long tableCountGeneration = workspace.CatalogSummaryOwner.TableCountCacheGeneration;
        workspace.CatalogSummaryOwner.InvalidateTableCounts();

        var table = new BMSTable
        {
            playlist_id = 1
        };
        Assert.IsFalse(workspace.CatalogSummaryOwner.TrySetTableCount(
            table,
            ownedSnapshotVersion: 1,
            countResult: staleResult,
            expectedGeneration: tableCountGeneration));
        Assert.IsFalse(workspace.CatalogSummaryOwner.TryGetTableCount(table, ownedSnapshotVersion: 1, out _));
        workspace.CompletePlaylistSummaryDataBuild(staleBuild);
    }

    /// <summary>終了停止でactive buildを取消し、新buildと既存要求の表示適用を拒否して既存build完了後にidleへ戻します。</summary>
    [TestMethod]
    public void PlaylistWorkspaceSummaryDataBuildCannotRestartAfterShutdownStop()
    {
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!);
        workspace.IsPlaylistSummaryMode = true;
        Assert.IsTrue(workspace.TryBeginPlaylistSummaryDataBuild(out PlaylistSummaryDataBuildRequest activeBuild));
        long presentationGeneration = workspace.BeginPlaylistSummaryPresentationGeneration();

        workspace.StopPlaylistSummaryDataBuild();

        Assert.IsTrue(activeBuild.CancellationToken.IsCancellationRequested);
        Assert.IsFalse(workspace.TryBeginPlaylistSummaryDataBuild(out _));
        Assert.IsFalse(workspace.TryApplyPlaylistSummary(new PlaylistSummaryApplyRequest
        {
            Rows = new ObservableCollection<PlaylistSummaryRow> { new() },
            PresentationGeneration = presentationGeneration,
            DataRebuildGeneration = activeBuild.Generation
        }));
        workspace.CompletePlaylistSummaryDataBuild(activeBuild);
        Assert.IsTrue(workspace.IsPlaylistSummaryDataBuildIdle);
    }

    /// <summary>data更新は実行中buildを取消して表示だけの保留を優先度の低いものとして統合し、data保留を一度だけ消費することを確認します。</summary>
    [TestMethod]
    public void PlaylistWorkspaceDeferredDataRefreshCancelsBuildAndDominatesPresentation()
    {
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!);
        workspace.IsPlaylistSummaryMode = true;
        Assert.IsTrue(workspace.TryBeginPlaylistSummaryDataBuild(out PlaylistSummaryDataBuildRequest activeBuild));
        workspace.RequestDeferredPlaylistSummaryPresentationRefresh();

        long nextBuildGeneration = workspace.RequestPlaylistSummaryDataRefresh().NextBuildGeneration;
        workspace.RequestDeferredPlaylistSummaryPresentationRefresh();

        Assert.IsTrue(activeBuild.CancellationToken.IsCancellationRequested);
        Assert.AreEqual(workspace.CurrentPlaylistSummaryDataRebuildGeneration + 1L, nextBuildGeneration);
        Assert.IsTrue(workspace.HasDeferredPlaylistSummaryRefresh());
        Assert.AreEqual(
            PlaylistSummaryDeferredRefreshKind.Data,
            workspace.TakeDeferredPlaylistSummaryRefresh(dataRefreshRequired: false));
        Assert.AreEqual(
            PlaylistSummaryDeferredRefreshKind.None,
            workspace.TakeDeferredPlaylistSummaryRefresh(dataRefreshRequired: false));
        workspace.CompletePlaylistSummaryDataBuild(activeBuild);
    }

    /// <summary>表示だけの保留も外部data更新指定ではdataとして消費し、summary modeを外れた保留は復帰時に再実行しないことを確認します。</summary>
    [TestMethod]
    public void PlaylistWorkspaceDeferredRefreshPrefersDataAndDropsPendingWorkOnModeExit()
    {
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!);
        workspace.IsPlaylistSummaryMode = true;
        workspace.RequestDeferredPlaylistSummaryPresentationRefresh();

        Assert.AreEqual(
            PlaylistSummaryDeferredRefreshKind.Data,
            workspace.TakeDeferredPlaylistSummaryRefresh(dataRefreshRequired: true));

        workspace.RequestDeferredPlaylistSummaryPresentationRefresh();
        workspace.IsPlaylistSummaryMode = false;
        workspace.IsPlaylistSummaryMode = true;

        Assert.AreEqual(
            PlaylistSummaryDeferredRefreshKind.None,
            workspace.TakeDeferredPlaylistSummaryRefresh(dataRefreshRequired: false));
    }

    /// <summary>非表示のdata更新ではcacheを失効して予約せず、表示中の複数要求は次build世代のdata保留へ集約することを確認します。</summary>
    [TestMethod]
    public void PlaylistWorkspaceDataRefreshRequestOwnsVisibilityAndDeferralDecision()
    {
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!);
        long hiddenDataGeneration = workspace.CurrentPlaylistSummaryDataRebuildGeneration;
        long hiddenCacheGeneration = workspace.CurrentPlaylistSummaryRowsCacheGeneration;

        PlaylistSummaryDataRefreshRequestResult hidden = workspace.RequestPlaylistSummaryDataRefresh();

        Assert.IsFalse(hidden.Queued);
        Assert.AreEqual(0L, hidden.NextBuildGeneration);
        Assert.IsTrue(workspace.CurrentPlaylistSummaryDataRebuildGeneration > hiddenDataGeneration);
        Assert.IsTrue(workspace.CurrentPlaylistSummaryRowsCacheGeneration > hiddenCacheGeneration);

        workspace.IsPlaylistSummaryMode = true;
        PlaylistSummaryDataRefreshRequestResult visible = workspace.RequestPlaylistSummaryDataRefresh();
        Assert.IsTrue(visible.Queued);
        Assert.AreEqual(workspace.CurrentPlaylistSummaryDataRebuildGeneration + 1L, visible.NextBuildGeneration);

        PlaylistSummaryDataRefreshRequestResult coalesced = workspace.RequestPlaylistSummaryDataRefresh();
        Assert.IsTrue(coalesced.Queued);
        Assert.AreEqual(workspace.CurrentPlaylistSummaryDataRebuildGeneration + 1L, coalesced.NextBuildGeneration);
        Assert.AreEqual(
            PlaylistSummaryDeferredRefreshKind.Data,
            workspace.TakeDeferredPlaylistSummaryRefresh(dataRefreshRequired: false));
    }

    /// <summary>shellが表示更新を保留する間はdata要求を保持し、許可後に消費してidleへ戻し、非表示要求は失効だけ行うことを確認します。</summary>
    [TestMethod]
    public void PlaylistWorkspaceSummaryDataRefreshUsesShellGateAndDrainsWhenAllowed()
    {
        bool deferred = true;
        PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(
            out _,
            presentationRefreshDeferredProvider: _ => deferred);
        workspace.IsPlaylistSummaryMode = true;

        long initialGeneration = workspace.CurrentPlaylistSummaryDataRebuildGeneration;
        long deferredGeneration = workspace.RequestPlaylistSummaryDataRefresh(
            "test_deferred_summary_data",
            rebuildAsync: false);

        Assert.AreEqual(initialGeneration + 2L, deferredGeneration);
        Assert.IsTrue(
            workspace.TakeDeferredPlaylistSummaryRefresh(dataRefreshRequired: false)
                == PlaylistSummaryDeferredRefreshKind.Data);

        deferred = false;
        long drainedGeneration = workspace.RequestPlaylistSummaryDataRefresh(
            "test_drained_summary_data",
            rebuildAsync: false);

        Assert.IsTrue(drainedGeneration > deferredGeneration);
        Assert.IsTrue(
            workspace.TakeDeferredPlaylistSummaryRefresh(dataRefreshRequired: false)
                == PlaylistSummaryDeferredRefreshKind.None);
        Assert.IsTrue(workspace.IsPlaylistSummaryDataBuildIdle);

        workspace.IsPlaylistSummaryMode = false;
        long hiddenGenerationBefore = workspace.CurrentPlaylistSummaryDataRebuildGeneration;
        Assert.AreEqual(
            0L,
            workspace.RequestPlaylistSummaryDataRefresh(
                "test_hidden_summary_data",
                rebuildAsync: false));
        Assert.IsTrue(workspace.CurrentPlaylistSummaryDataRebuildGeneration > hiddenGenerationBefore);
    }

    /// <summary>非表示では保留消費を開始せず、表示中の有効cacheに対する表示だけの保留は再buildなしでviewへ適用します。</summary>
    [TestMethod]
    public void PlaylistWorkspaceDeferredRefreshDrainOwnsHiddenAndPresentationRoutes()
    {
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!);

        Assert.AreEqual(
            0L,
            workspace.DrainDeferredPlaylistSummaryRefresh(
                dataRefreshRequired: true,
                rebuildAsync: false));

        workspace.IsPlaylistSummaryMode = true;
        long dataGeneration = workspace.BeginPlaylistSummaryDataRebuildGeneration();
        var rows = new List<PlaylistSummaryRow> { new() };
        Assert.IsTrue(workspace.TrySetPlaylistSummaryRowsCache(rows, dataGeneration));
        workspace.RequestDeferredPlaylistSummaryPresentationRefresh();

        long presentationGenerationBefore = workspace.CurrentPlaylistSummaryPresentationGeneration;
        Assert.AreEqual(
            0L,
            workspace.DrainDeferredPlaylistSummaryRefresh(
                dataRefreshRequired: false,
                rebuildAsync: false));
        Assert.IsTrue(workspace.CurrentPlaylistSummaryPresentationGeneration > presentationGenerationBefore);
        Assert.AreEqual(1, workspace.PlaylistSummaryView.Count);
    }

    /// <summary>型付き構成の実dropからDB・参照確定を通し、操作通知内と実Task終端後の両方で保存値と参照表示を確認します。</summary>
    [TestMethod]
    public async Task PlaylistDropReferenceIndex_IsCommittedBeforeOperationNotification()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(
            migrationWorkspace.RootDirectory,
            nameof(PlaylistWorkspaceViewModelTests),
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        TestBmsLibrary? libraryForCleanup = null;
        TestBmsPlaylist? playlistForCleanup = null;
        PlaylistWorkspaceViewModel? workspaceForCleanup = null;
        try
        {
            string songDbPath = Path.Combine(tempDirectory, "song.db");
            using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(songDbPath))
            {
            }
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            BMSTable table = new()
            {
                playlist_id = 7815,
                name = "Drop target",
                symbol = "DROP",
                Output_dir = "DropTarget",
                Folder_order = ["Imported"]
            };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null));
            libraryForCleanup = library;
            var playlist = new TestBmsPlaylist(new BmsPlaylistLibraryBindings(library), songDbPath, () => new CustomFolderOutputSettingsSnapshot(), playlistUrlCompletionOptionsProvider: () => new PlaylistUrlCompletionOptionsSnapshot(), beatorajaBmtOptionsProvider: () => new BeatorajaBmtOptionsSnapshot(), uiScheduler: new TestUiScheduler(() => null))
            {
                BMSTables = new ObservableCollection<BMSTable>([table])
            };
            playlistForCleanup = playlist;
            // 正規の初回保存でDBと参照ownerへ空表を登録してから、局所dropを始める。
            playlist.CommitBMSTableWithEntriesToDB(table);
            PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(
                out _,
                playlistStoreProvider: () => playlist,
                playlistLibraryProvider: () => library);
            workspaceForCleanup = workspace;
            workspace.RefreshPlaylistTreeTables(playlist);

            const string md5 = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
            ChartFile chart = (
                ChartSongStorageMapping.FromBmsRow(ChartSongStorageMapping.FromRawSongValues(CreateSongTableRow(md5, @"C:\Library\drop-chart.bms"))));
            var libraryRow = LibraryChartRow.FromChartFile(chart);
            await workspace.AddRowsToFolderAsync(
                [libraryRow],
                table,
                PlaylistFolderNode.CreateFolder("Imported"));

            // 通知の依頼の時点では、確定したDBと参照が公開済みです。通知がなくても、終端の状態を確認します。
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(1, db.Table<LR2SongDBExtended.playlist_entry>().Count(entry => entry.playlist_id == table.playlist_id && entry.md5 == md5));
            }
            Assert.AreEqual("DROP", library.GetPlaylistReferenceDisplay(chart).Symbols);
            Assert.AreEqual("Drop target", library.GetPlaylistReferenceDisplay(chart).Names);
        }
        finally
        {
            if (workspaceForCleanup != null)
            {
                workspaceForCleanup.CancelDetailBuilds();
                await workspaceForCleanup.WaitForDetailBuildIdleAsync();
                await workspaceForCleanup.WaitForPlaylistSummaryDataBuildIdleAsync();
                workspaceForCleanup.Dispose();
            }
            playlistForCleanup?.RequestShutdown("playlist_drop_reference_test");
            libraryForCleanup?.RequestShutdown("playlist_drop_reference_test");
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>同じ入力順の三譜面を一括と分割でrootへ追加し、独立した期待所属・folder順と実DBが一致して分割による分類のずれを検出します。</summary>
    [TestMethod]
    public async Task PlaylistRootFolderDrop_UsesPlannedFoldersAcrossBatchAndSplitInputs()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(
            migrationWorkspace.RootDirectory,
            "playlist-root-drop-working-set-" + Guid.NewGuid().ToString("N"));
        string batchDirectory = Path.Combine(tempDirectory, "batch");
        string splitDirectory = Path.Combine(tempDirectory, "split");
        Directory.CreateDirectory(batchDirectory);
        Directory.CreateDirectory(splitDirectory);
        try
        {
            (_, _, BMSTable batchTable, PlaylistWorkspaceViewModel batchWorkspace,
                ChartFile batchChartA, ChartFile batchChartB, ChartFile batchChartC) = CreateRootDropWorkingSetFixture(databaseScope, batchDirectory, 7820);
            (_, _, BMSTable splitTable, PlaylistWorkspaceViewModel splitWorkspace,
                ChartFile splitChartA, ChartFile splitChartB, ChartFile splitChartC) = CreateRootDropWorkingSetFixture(databaseScope, splitDirectory, 7821);

            await batchWorkspace.AddRowsToFolderAsync(
                [
                    LibraryChartRow.FromChartFile(batchChartA),
                    LibraryChartRow.FromChartFile(batchChartB),
                    LibraryChartRow.FromChartFile(batchChartC)
                ],
                batchTable);

            await splitWorkspace.AddRowsToFolderAsync(
                [
                    LibraryChartRow.FromChartFile(splitChartA),
                    LibraryChartRow.FromChartFile(splitChartB)
                ],
                splitTable);
            await splitWorkspace.AddRowsToFolderAsync(
                [LibraryChartRow.FromChartFile(splitChartC)],
                splitTable);

            string[] batchFolders = [.. batchTable.folder_list.Where(folder => !string.IsNullOrWhiteSpace(folder))];
            string[] splitFolders = [.. splitTable.folder_list.Where(folder => !string.IsNullOrWhiteSpace(folder))];
            string[] batchEntries = [.. batchTable.GetEntriesExceptDummy()
                .Select(entry => entry.md5 + "|" + entry.folder)
                .OrderBy(value => value, StringComparer.Ordinal)];
            string[] splitEntries = [.. splitTable.GetEntriesExceptDummy()
                .Select(entry => entry.md5 + "|" + entry.folder)
                .OrderBy(value => value, StringComparer.Ordinal)];

            string[] expectedFolders = ["Alpha", "Zeta"];
            string[] expectedEntries = [
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa|Zeta",
                "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb|Alpha",
                "cccccccccccccccccccccccccccccccc|Alpha"
            ];
            CollectionAssert.AreEqual(expectedFolders, batchFolders, "batch folders: " + string.Join(",", batchFolders));
            CollectionAssert.AreEqual(expectedFolders, splitFolders, "split folders: " + string.Join(",", splitFolders));
            CollectionAssert.AreEqual(expectedEntries, batchEntries, "batch entries: " + string.Join(",", batchEntries));
            CollectionAssert.AreEqual(expectedEntries, splitEntries, "split entries: " + string.Join(",", splitEntries));

            AssertPersistedRootDropEntries(databaseScope,
                Path.Combine(batchDirectory, "song.db"),
                7820,
                batchEntries);
            AssertPersistedRootDropEntries(databaseScope,
                Path.Combine(splitDirectory, "song.db"),
                7821,
                splitEntries);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>package内の既存hash一致を現folderへ統合し、packageなしの同タイトルは接尾辞付き別folderとして実保存して名前だけの誤統合を防ぎます。</summary>
    [TestMethod]
    public async Task PlaylistRootFolderDrop_MergesByPackageHashAndSuffixesNameCollisions()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(
            migrationWorkspace.RootDirectory,
            "playlist-root-drop-classification-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            const string existingHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            const string mergedHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
            const string sameTitleHash = "cccccccccccccccccccccccccccccccc";
            BMSTable table = new()
            {
                playlist_id = 7822,
                name = "Root classification",
                symbol = "ROOT-CLASSIFICATION",
                Output_dir = "RootClassification",
                entry_type = LR2SongDBExtended.playlist.EntryUnitType.Folder,
                is_root_folder = true,
                Folder_order = ["Existing"],
                entries =
                [
                    new BMSTableEntry
                    {
                        md5 = existingHash,
                        title = "Existing source",
                        folder = "Existing"
                    }
                ]
            };
            string mergeDirectory = Path.Combine(tempDirectory, "merge-directory");
            string noPackageDirectory = Path.Combine(tempDirectory, "no-package-directory");
            ChartFile packageAnchor = CreatePlaylistDropBmsFile(
                existingHash,
                "Package anchor",
                Path.Combine(mergeDirectory, "anchor.bms"));
            ChartFile mergedFile = CreatePlaylistDropBmsFile(
                mergedHash,
                "Merged song",
                Path.Combine(mergeDirectory, "merged.bms"));
            ChartFile sameTitleFile = CreatePlaylistDropBmsFile(
                sameTitleHash,
                "Existing",
                Path.Combine(noPackageDirectory, "same-title.bms"));
            (_, TestBmsLibrary library, BMSTable activeTable, PlaylistWorkspaceViewModel workspace) =
                CreateRootDropStore(databaseScope, tempDirectory, table, [packageAnchor, mergedFile]);
            AssertPersistedRootDropEntries(databaseScope, Path.Combine(tempDirectory, "song.db"), 7822, [existingHash + "|Existing"]);

            await workspace.AddRowsToFolderAsync(
                [
                    LibraryChartRow.FromChartFile((mergedFile)),
                    LibraryChartRow.FromChartFile((sameTitleFile))
                ],
                activeTable);

            Assert.AreEqual(2, activeTable.folder_list.Count(folder => !string.IsNullOrWhiteSpace(folder)));
            Assert.IsTrue(activeTable.GetEntriesExceptDummy().Any(entry =>
                entry.md5 == existingHash && entry.folder == "Existing"));
            Assert.IsTrue(activeTable.GetEntriesExceptDummy().Any(entry =>
                entry.md5 == mergedHash && entry.folder == "Existing"));
            BMSTableEntry sameTitleEntry = activeTable.GetEntriesExceptDummy().Single(entry => entry.md5 == sameTitleHash);
            Assert.AreEqual("Existing (2)", sameTitleEntry.folder);

            AssertPersistedRootDropEntries(databaseScope,
                Path.Combine(tempDirectory, "song.db"),
                7822,
                [.. activeTable.GetEntriesExceptDummy()
                    .Select(entry => entry.md5 + "|" + entry.folder)
                    .OrderBy(value => value, StringComparer.Ordinal)]);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>保存済み詳細の同表root再分類・別表コピーで編集値を正本と新readonly DBへ保持し、表示用URLの材料化と重複先の上書きを防ぎます。未所持詳細も保持します。</summary>
    [TestMethod]
    [DataRow(false)] // 同表の表示前sourceを移動します。
    [DataRow(true)] // 別表の表示行をコピーし、コピー元も保持します。
    public async Task PlaylistRootFolderDrop_PreservesEditedEntryValuesAndExistingDuplicates(bool copyFromAnotherTable)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string adoptedHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string duplicateHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        const string anchorHash = "cccccccccccccccccccccccccccccccc";
        const string missingHash = "dddddddddddddddddddddddddddddddd";
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-root-drop-edited-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        BMSPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        PlaylistWorkspaceViewModel? workspace = null;
        try
        {
            static BMSTableEntry EditedEntry(string hash, string prefix, double level, string folder = "") => new()
            {
                md5 = hash,
                title = prefix + " title",
                folder = folder,
                memo = prefix + " memo",
                comment = prefix + " comment",
                Url = new Uri("https://example.com/" + prefix + "/url1"),
                Url_diff = new Uri("https://example.com/" + prefix + "/url2"),
                name_diff = prefix + " name_diff",
                level = level
            };
            BMSTableEntry adopted = EditedEntry(adoptedHash, "adopted", 17.25);
            BMSTableEntry duplicateInput = EditedEntry(duplicateHash, "discarded", 28.5);
            BMSTableEntry existing = EditedEntry(duplicateHash, "existing", 39.75, "Classified");
            BMSTableEntry missing = EditedEntry(missingHash, "missing", 41.5);
            BMSTable table = new()
            {
                playlist_id = 7824,
                name = "Edited drop target",
                Output_dir = "EditedDropTarget",
                entry_type = LR2SongDBExtended.playlist.EntryUnitType.Folder,
                is_root_folder = true,
                Folder_order = ["Classified"],
                entries = [new BMSTableEntry { md5 = anchorHash, title = "Anchor", folder = "Classified" }, existing]
            };
            BMSTable source = copyFromAnotherTable
                ? new BMSTable { playlist_id = 7825, name = "Edited source", Output_dir = "EditedSource", entry_type = LR2SongDBExtended.playlist.EntryUnitType.Folder, entries = [adopted, duplicateInput, missing] }
                : table;
            if (!copyFromAnotherTable) { table.entries = [.. table.entries, adopted, duplicateInput, missing]; }
            string chartDirectory = Path.Combine(tempDirectory, "package");
            ChartFile adoptedChart = CreatePlaylistDropBmsFile(adoptedHash, "Catalog adopted", Path.Combine(chartDirectory, "adopted.bms"));
            ChartFile duplicateChart = CreatePlaylistDropBmsFile(duplicateHash, "Catalog duplicate", Path.Combine(chartDirectory, "duplicate.bms"));
            ChartFile anchorChart = CreatePlaylistDropBmsFile(anchorHash, "Anchor", Path.Combine(chartDirectory, "anchor.bms"));
            (playlist, library, _, workspace) = CreateRootDropStore(databaseScope, tempDirectory, table, [adoptedChart, duplicateChart, anchorChart]);
            if (copyFromAnotherTable)
            {
                playlist.BMSTables.Add(source);
                playlist.CommitBMSTableWithEntriesToDB(source);
            }
            adopted.ApplyRuntimeUrlCompletion(new Uri("https://example.com/runtime/url1"), new Uri("https://example.com/runtime/url2"), overwriteExisting: true);
            Assert.AreNotEqual(adopted.Url, adopted.EffectiveUrl);
            List<PlaylistDetailSourceRow> sourceRows = [new(adopted, adoptedChart), new(duplicateInput, duplicateChart), new(missing, resolvedChart: null)];
            if (!copyFromAnotherTable) { sourceRows.Add(new(existing, duplicateChart)); }
            object[] rows = [.. sourceRows.Select(row => copyFromAnotherTable ? (object)row.CreateViewRow() : row)];

            await workspace.AddRowsToFolderAsync(rows, table);

            string songDbPath = Path.Combine(tempDirectory, "song.db");
            using LR2SongDBExtended database = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            static void AssertValues(BMSTable current, LR2SongDBExtended database, string hash, string prefix, double level, string folder)
            {
                PlaylistEntryValue value = current.CaptureEntriesReadSnapshot().Entries.Single(change => change.After.Md5 == hash).After;
                LR2SongDBExtended.playlist_entry persisted = database.Table<LR2SongDBExtended.playlist_entry>()
                    .Single(entry => entry.playlist_id == current.playlist_id && entry.md5 == hash);
                string[] expected = [prefix + " memo", prefix + " comment", "https://example.com/" + prefix + "/url1", "https://example.com/" + prefix + "/url2", prefix + " name_diff", folder];
                CollectionAssert.AreEqual(expected, new[] { value.Memo, value.Comment, value.Url.AbsoluteUri, value.UrlDiff.AbsoluteUri, value.NameDiff, value.Folder });
                CollectionAssert.AreEqual(expected, new[] { persisted.memo, persisted.comment, persisted.url, persisted.url_diff, persisted.name_diff, persisted.folder });
                Assert.AreEqual(level, value.Level);
                Assert.AreEqual(level, persisted.level);
            }
            AssertValues(table, database, adoptedHash, "adopted", 17.25, "Classified");
            AssertValues(table, database, duplicateHash, "existing", 39.75, "Classified");
            AssertValues(table, database, missingHash, "missing", 41.5, "");
            if (!copyFromAnotherTable) { Assert.AreSame(missing, table.entries.Single(entry => entry.md5 == missingHash)); }
            Assert.AreEqual(4, table.CaptureEntriesReadSnapshot().Entries.Count(change => !change.After.IsRemoved));
            Assert.AreEqual(4, database.Table<LR2SongDBExtended.playlist_entry>().Count(entry => entry.playlist_id == table.playlist_id && !entry.is_removed));
            if (copyFromAnotherTable)
            {
                AssertValues(source, database, adoptedHash, "adopted", 17.25, "");
                AssertValues(source, database, duplicateHash, "discarded", 28.5, "");
                AssertValues(source, database, missingHash, "missing", 41.5, "");
            }
        }
        finally
        {
            if (workspace != null)
            {
                workspace.CancelDetailBuilds();
                await workspace.WaitForDetailBuildIdleAsync();
                await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
                workspace.Dispose();
            }
            playlist?.RequestShutdown("playlist_root_drop_edited_test");
            library?.RequestShutdown("playlist_root_drop_edited_test");
            if (Directory.Exists(tempDirectory)) { Directory.Delete(tempDirectory, recursive: true); }
        }
    }

    /// <summary>実外部同期で削除履歴だけとなったfolderへ同hash譜面を再追加し、履歴を保持しつつ新active行を別folderへ実保存します。</summary>
    [TestMethod]
    public async Task PlaylistRootFolderDrop_DoesNotClassifyIntoRemovedOnlyFolderHistory()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string historyHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        string tempDirectory = Path.Combine(
            migrationWorkspace.RootDirectory,
            "playlist-root-drop-removed-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerPath = Path.Combine(tempDirectory, "header.json");
            string scorePath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(
                headerPath,
                BmsPlaylistTestSupport.CreateUtf8BomBytes(
                    "{\r\n\"name\":\"Removed history source\",\r\n\"symbol\":\"REMOVED-HISTORY\",\r\n\"entry_type\":\"folder\",\r\n\"compat_prefix\":\"\",\r\n\"folder_order\":[\"Old\"],\r\n\"folder_sort_key\":\"\",\r\n\"folder_sort_ascending\":true,\r\n\"data_url\":\"./score.json\"\r\n}"));
            File.WriteAllBytes(
                scorePath,
                BmsPlaylistTestSupport.CreateUtf8BomBytes(
                    "[{\"md5\":\"" + historyHash + "\",\"title\":\"Old source\",\"artist\":\"Artist\",\"level\":\"1\"}]"));

            string songDbPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            BMSPlaylist playlist = new TestBmsPlaylist(databaseScope, songDbPath, PlaylistTestFixture.CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope,
                    songDbPath,
                    CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null));
            BMSTable table = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerPath));
            table.playlist_id = 7823;
            table.entry_type = LR2SongDBExtended.playlist.EntryUnitType.Folder;
            table.is_root_folder = true;
            table.Folder_order = ["Old"];
            BMSTableEntry oldEntry = table.entries.Single();
            oldEntry.folder = "Old";
            oldEntry.parent = table;
            table.EnableExternalSync();
            playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
            PersistPlaylistAggregate(databaseScope, songDbPath, table);

            File.WriteAllBytes(scorePath, BmsPlaylistTestSupport.CreateUtf8BomBytes("[]"));
            PlaylistExternalSyncOwner.PlaylistReloadOperationResult reloadResults =
                await playlist.ExternalSyncOwner.ReloadPlaylistTargetsAsync(
                    [table],
                    reason: "test_removed_only_folder_history");

            Assert.IsTrue(reloadResults.Single().Succeeded);
            BMSTable historyTable = playlist.BMSTables.Single();
            Assert.AreEqual(
                1,
                historyTable.entries.Count(entry => entry.md5 == historyHash && entry.is_removed),
                "The canonical reload must leave a removed history row for the drop to encounter.");
            Assert.AreEqual("Old", historyTable.entries.Single(entry => entry.md5 == historyHash).folder);
            historyTable.DisableExternalSync();

            string dropDirectory = Path.Combine(tempDirectory, "drop-directory");
            ChartFile packageAnchor = CreatePlaylistDropBmsFile(
                historyHash,
                "Package anchor",
                Path.Combine(dropDirectory, "anchor.bms"));
            ChartFile droppedFile = CreatePlaylistDropBmsFile(
                historyHash,
                "New song",
                Path.Combine(dropDirectory, "new-song.bms"));
            TestBmsLibrary library = new(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null))
            {
                BmsCharts = [packageAnchor, droppedFile]
            };
            PlaylistWorkspaceViewModel workspace = BmsPlaylistTestSupport.CreatePlaylistWorkspace(
                playlist,
                library);

            await workspace.AddRowsToFolderAsync(
                [LibraryChartRow.FromChartFile((droppedFile))],
                historyTable);

            BMSTableEntry? activeEntry = historyTable.entries.SingleOrDefault(
                entry => entry.md5 == historyHash && !entry.is_removed);
            Assert.IsNotNull(
                activeEntry,
                "A chart matching only removed folder history must remain as a new active entry.");
            Assert.AreNotEqual(
                "Old",
                activeEntry!.folder,
                "A removed-only folder must not become the root-drop classification target.");
            Assert.AreEqual(
                1,
                historyTable.entries.Count(entry => entry.md5 == historyHash && !entry.is_removed));
            Assert.AreEqual(
                1,
                historyTable.entries.Count(entry => entry.md5 == historyHash && entry.is_removed));

            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(
                1L,
                verify.ExecuteScalar<long>(
                    "SELECT COUNT(1) FROM playlist_entry WHERE playlist_id = ? AND md5 = ? AND is_removed = 0;",
                    7823,
                    historyHash));
            Assert.AreNotEqual(
                "Old",
                verify.ExecuteScalar<string>(
                    "SELECT folder FROM playlist_entry WHERE playlist_id = ? AND md5 = ? AND is_removed = 0;",
                    7823,
                    historyHash));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>実再同期でH@Bを履歴化してから明示再追加・移動・コピーし、新DB・参照表示・実LR2 COMMAND・gzip BMTまでBの生存所属一件と入力元の値を確認します。</summary>
    /// <remarks>履歴置換の分岐とDB前失敗はEntryCommitの局所テスト、DB後失敗・P寿命は既存Admission系列が分担します。Windowを作らず、受理Taskとbuild終端後にownerと固有tempを回収します。</remarks>
    [TestMethod]
    [DataRow("library")]
    [DataRow("move")]
    [DataRow("copy")]
    public async Task PlaylistDrop_RemovedDestinationUsesCurrentInputAndCompletesRequiredOutputs(string inputKind)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string keptHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-drop-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        BMSPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        PlaylistWorkspaceViewModel? workspace = null;
        try
        {
            string songDbPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            string outputBase = Path.Combine(tempDirectory, "lr2");
            string bmtRoot = Path.Combine(tempDirectory, "beatoraja");
            CustomFolderOutputSettingsSnapshot outputSettings = new()
            {
                OperationModeLR2DB = true,
                LR2CustomFolderOutputBaseDir = outputBase,
                LR2CustomFolderOutputBaseDirRootType = outputBase,
                LR2CustomFolderAdditionalOutputBaseDirs = "[]"
            };
            ChartFile chart = CreatePlaylistDropBmsFile(hash, "Catalog H", Path.Combine(tempDirectory, "charts", "h.bms"));
            library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null)) { BmsCharts = [chart] };
            playlist = new TestBmsPlaylist(new BmsPlaylistLibraryBindings(library), songDbPath, () => outputSettings, playlistUrlCompletionOptionsProvider: () => new PlaylistUrlCompletionOptionsSnapshot(), beatorajaBmtOptionsProvider: () => new BeatorajaBmtOptionsSnapshot
            {
                EnableBeatorajaBmtOutput = true,
                BeatorajaBmtTablePath = Path.Combine(bmtRoot, "table.json")
            }, lr2PlaylistFolderSynchronization: PlaylistTestFixture.CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope,
                    songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null));
            string headerPath = Path.Combine(tempDirectory, "header.json");
            string scorePath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllText(headerPath, "{\"name\":\"History destination\",\"symbol\":\"HISTORY\",\"entry_type\":\"folder\",\"compat_prefix\":\"\",\"folder_order\":[\"B\"],\"data_url\":\"./score.json\"}");
            string keptJson = "{\"md5\":\"" + keptHash + "\",\"title\":\"Kept K\",\"level\":\"B\"}";
            File.WriteAllText(scorePath, "[{\"md5\":\"" + hash + "\",\"title\":\"Old H\",\"level\":\"B\"}," + keptJson + "]");
            BMSTable table = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerPath));
            table.playlist_id = 7826;
            table.Output_dir = "HistoryDestination";
            table.is_root_folder = false;
            table.ignore_folder_output = LR2SongDBExtended.playlist.CustomFolderType.AllFolders
                & ~LR2SongDBExtended.playlist.CustomFolderType.UserFolder
                & ~LR2SongDBExtended.playlist.CustomFolderType.AllSongsFolder;
            BMSTableEntry old = table.entries.Single(entry => entry.md5 == hash);
            old.memo = "old history memo";
            old.adddate = new DateTime(2020, 1, 2, 3, 4, 5);
            table.EnableExternalSync();
            playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
            playlist.CommitBMSTableWithEntriesToDB(table);
            File.WriteAllText(scorePath, "[" + keptJson + "]");
            PlaylistExternalSyncOwner.PlaylistReloadOperationResult reload = await playlist.ExternalSyncOwner.ReloadPlaylistTargetsAsync(
                [table], reason: "test_explicit_add_to_removed_destination");
            Assert.IsTrue(reload.Single().Succeeded);
            table = playlist.BMSTables.Single();
            Assert.AreEqual(1, table.entries.Count(entry => entry.md5 == hash && entry.folder == "B" && entry.is_removed));
            Assert.AreEqual(1, table.entries.Count(entry => entry.md5 == keptHash && entry.folder == "B" && !entry.is_removed));
            table.DisableExternalSync();
            BMSTableEntry source = new()
            {
                md5 = hash,
                title = "Current H",
                folder = "A",
                memo = "current memo",
                comment = "current comment",
                Url = new Uri("https://example.com/current/main"),
                Url_diff = new Uri("https://example.com/current/diff"),
                name_diff = "current name diff",
                level = 17.25,
                adddate = new DateTime(2024, 5, 6, 7, 8, 9)
            };
            BMSTable? sourceTable = null;
            if (inputKind == "move")
            {
                table.entries = [.. table.entries, source];
                playlist.CommitBMSTableWithEntriesToDB(table);
            }
            else if (inputKind == "copy")
            {
                sourceTable = new BMSTable { playlist_id = 7827, name = "Current source", Output_dir = "CurrentSource", entries = [source] };
                playlist.BMSTables.Add(sourceTable);
                playlist.CommitBMSTableWithEntriesToDB(sourceTable);
            }
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.Execute("INSERT INTO song (hash, title, path, folder) VALUES (?, 'Catalog H', 'h.bms', 'package-h');", hash);
                db.Execute("INSERT INTO song (hash, title, path, folder) VALUES (?, 'Kept K', 'k.bms', 'package-k');", keptHash);
            }
            workspace = BmsPlaylistTestSupport.CreatePlaylistWorkspace(playlist, library, () => outputSettings);
            source.ApplyRuntimeUrlCompletion(new Uri("https://example.com/runtime/main"), new Uri("https://example.com/runtime/diff"), overwriteExisting: true);
            object row = inputKind == "library" ? LibraryChartRow.FromChartFile(chart) : new PlaylistDetailSourceRow(source, chart).CreateViewRow();
            DateTime started = DateTime.Now;
            await workspace.AddRowsToFolderAsync([row], table, PlaylistFolderNode.CreateFolder("B"));
            DateTime completed = DateTime.Now;
            await workspace.WaitForDetailBuildIdleAsync();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            BMSTableEntry active = table.entries.Single(entry => entry.md5 == hash && entry.folder == "B");
            Assert.IsFalse(active.is_removed);
            Assert.IsFalse(table.entries.Any(entry => entry.md5 == hash && entry.folder == "A"));
            Assert.AreEqual(inputKind == "library" ? null : "current memo", active.memo);
            if (inputKind == "library")
            {
                Assert.IsTrue(active.adddate >= started && active.adddate <= completed);
                Assert.AreNotEqual(old.adddate, active.adddate);
            }
            else
            {
                Assert.AreEqual(source.adddate, active.adddate);
                CollectionAssert.AreEqual(new[] { "current comment", "current name diff", "https://example.com/current/main", "https://example.com/current/diff" },
                    new[] { active.comment, active.name_diff, active.Url.AbsoluteUri, active.Url_diff.AbsoluteUri });
                Assert.AreEqual(17.25, active.level);
            }
            Assert.IsTrue(library.GetPlaylistReferenceDisplay(chart).Names.Contains("History destination", StringComparison.Ordinal));
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                LR2SongDBExtended.playlist_entry persisted = db.Table<LR2SongDBExtended.playlist_entry>()
                    .Single(entry => entry.playlist_id == table.playlist_id && entry.md5 == hash);
                Assert.IsFalse(persisted.is_removed);
                Assert.AreEqual("B", persisted.folder);
                Assert.AreEqual(active.memo, persisted.memo);
                Assert.AreEqual(active.comment, persisted.comment);
                Assert.AreEqual(active.name_diff, persisted.name_diff);
                Assert.AreEqual(active.url, persisted.url);
                Assert.AreEqual(active.url_diff, persisted.url_diff);
                Assert.AreEqual(active.level, persisted.level);
                // 既存のSQLite ticks保存精度で追加時刻を保持します。
                Assert.AreEqual(active.adddate, persisted.adddate);
                if (sourceTable != null)
                {
                    LR2SongDBExtended.playlist_entry copiedFrom = db.Table<LR2SongDBExtended.playlist_entry>().Single(entry => entry.playlist_id == sourceTable.playlist_id);
                    Assert.AreEqual("current memo", copiedFrom.memo);
                    Assert.AreEqual("A", copiedFrom.folder);
                    Assert.AreEqual(source.adddate, copiedFrom.adddate);
                    Assert.AreSame(source, sourceTable.entries.Single());
                }
                var commands = Directory.GetFiles(Path.Combine(outputBase, table.output_dir), "*.lr2folder", SearchOption.AllDirectories)
                    .Select(path => File.ReadAllText(path, Encoding.GetEncoding("shift_jis")))
                    .ToDictionary(text => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Single(line => line.StartsWith("#TITLE ", StringComparison.Ordinal))[7..],
                        text => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Single(line => line.StartsWith("#COMMAND ", StringComparison.Ordinal))[9..]);
                foreach (string title in new[] { "B", "History destination ALL" })
                {
                    CollectionAssert.AreEquivalent(new[] { hash, keptHash }, db.Query<LR2SongDB.song>("SELECT song.* FROM song WHERE " + commands[title]).Select(song => song.hash).ToArray());
                }
            }
            string bmt = Directory.GetFiles(bmtRoot, "*.bmt", SearchOption.AllDirectories).Single();
            using (var compressed = new GZipStream(File.OpenRead(bmt), CompressionMode.Decompress))
            using (var reader = new StreamReader(compressed))
            {
                var document = Newtonsoft.Json.Linq.JObject.Parse(reader.ReadToEnd());
                Newtonsoft.Json.Linq.JToken folder = document["folder"]?.Single(value => value.Value<string>("name") == "B")
                    ?? throw new AssertFailedException("BMT folder B missing");
                Assert.AreEqual(1, folder["songs"]?.Count(song => song.Value<string>("md5") == hash));
            }
            DateTime sameFolderDate = active.adddate;
            string? sameFolderMemo = active.memo;
            int sameFolderRevision = table.PlaylistEntriesRevision;
            await workspace.AddRowsToFolderAsync([new PlaylistDetailSourceRow(active, chart).CreateViewRow()], table, PlaylistFolderNode.CreateFolder("B"));
            Assert.AreSame(active, table.entries.Single(entry => entry.md5 == hash && entry.folder == "B"));
            Assert.AreEqual(sameFolderDate, active.adddate);
            Assert.AreEqual(sameFolderMemo, active.memo);
            Assert.AreEqual(sameFolderRevision, table.PlaylistEntriesRevision);
        }
        finally
        {
            if (workspace != null)
            {
                workspace.CancelDetailBuilds();
                await workspace.WaitForDetailBuildIdleAsync();
                await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
                workspace.Dispose();
            }
            playlist?.RequestShutdown("playlist_drop_history_test");
            library?.RequestShutdown("playlist_drop_history_test");
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    /// <summary>Busyのdropを未開始として拒否し、実DB・LR2・BMT・参照更新を終端まで所有して、出力・準備失敗後も確定行を保持しDB失敗は別errorで通知します。</summary>
    [TestMethod]
    public async Task PlaylistDropAdmission_AwaitsRequiredOutputsAndPreservesCommittedFactsAcrossFailures()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        static string ReadBmtText(string path)
        {
            using FileStream file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        string tempDirectory = Path.Combine(
            migrationWorkspace.RootDirectory,
            nameof(PlaylistWorkspaceViewModelTests),
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        TestBmsLibrary? libraryForCleanup = null;
        TestBmsPlaylist? playlistForCleanup = null;
        PlaylistWorkspaceViewModel? workspaceForCleanup = null;
        try
        {
            string outputBaseDirectory = Path.Combine(tempDirectory, "custom-folder-output");
            string bmtTablePath = Path.Combine(tempDirectory, "beatoraja", "table.json");
            CustomFolderOutputSettingsSnapshot outputSettings = new()
            {
                OperationModeLR2DB = true,
                LR2CustomFolderOutputBaseDir = outputBaseDirectory,
                LR2CustomFolderOutputBaseDirRootType = outputBaseDirectory,
                LR2CustomFolderAdditionalOutputBaseDirs = "[]"
            };
            string songDbPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            var outputAdmission = new ChartFileOperationSynchronizer();
            Settings librarySettings = TestSettingsFactory.CreateIsolatedSettings();
            var library = new TestBmsLibrary(databaseScope, songDbPath, getLR2Config: null, _lr2ScoreDB: null, startupRequiredFileScanReason: null, optionsSnapshotProvider: () => BmsLibraryOptionsSnapshot.CreateCurrent(librarySettings), playlistOperationAdmission: outputAdmission, applicationPathSnapshot: TestBmsFactory.IsolatedApplicationPaths, uiScheduler: new TestUiScheduler(() => null));
            libraryForCleanup = library;
            int lr2SyncProbeCount = 0;
            int lr2SyncProbeLeaseUnavailableCount = 0;
            TestLr2PlaylistFolderSynchronizationPort synchronization = PlaylistTestFixture.CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope,
                songDbPath,
                CustomFolderOutputPhysicalSurface.Empty);
            synchronization.SynchronizationStartProbe = mutationCapability =>
            {
                lr2SyncProbeCount++;
                Assert.IsNotNull(mutationCapability);
                bool acquired = outputAdmission.TryEnter(out IDisposable competingLease);
                using (competingLease)
                {
                    Assert.IsFalse(acquired);
                    lr2SyncProbeLeaseUnavailableCount++;
                }
            };
            var table = new BMSTable
            {
                playlist_id = 7816,
                name = "Drop admission target",
                symbol = "DROP-ADMISSION",
                Output_dir = "DropAdmission",
                Folder_order = ["Imported", "Fault", "PreparationFault", "DatabaseFault"]
            };
            var playlist = new TestBmsPlaylist(new BmsPlaylistLibraryBindings(library), songDbPath, () => outputSettings, playlistUrlCompletionOptionsProvider: () => new PlaylistUrlCompletionOptionsSnapshot(), beatorajaBmtOptionsProvider: () => new BeatorajaBmtOptionsSnapshot
            {
                EnableBeatorajaBmtOutput = true,
                BeatorajaBmtTablePath = bmtTablePath
            }, lr2PlaylistFolderSynchronization: synchronization, uiScheduler: new TestUiScheduler(() => null))
            {
                BMSTables = new ObservableCollection<BMSTable>([table])
            };
            playlistForCleanup = playlist;
            // 初回保存はLR2/BMTを出力せず、正規の空表登録をDBと参照ownerへ確定する。
            playlist.CommitBMSTableWithEntriesToDB(table);
            int uiInvalidationCount = 0;
            int uiEffectOutsideLeaseCount = 0;
            int notificationCount = 0;
            int notificationEffectOutsideLeaseCount = 0;
            bool notificationCallbackFailure = false;
            var committedAtNotification = new List<bool>();
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService
            {
                // 通知の依頼の時点で、確定したDB・参照が公開済みで、LR2同期の受付を取得できる（Pを解放済み）ことを記録します。
                MessageRequestedHook = _ =>
                {
                    using (LR2SongDBExtended committed = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                    {
                        bool visible = true;
                        foreach (BMSTableEntry current in table.GetEntriesExceptDummy())
                        {
                            visible &= committed.Table<LR2SongDBExtended.playlist_entry>().Count(entry =>
                                entry.playlist_id == table.playlist_id && entry.md5 == current.md5) == 1;
                            visible &= library.GetPlaylistReferenceDisplay(current.md5, current.sha256).Symbols == "DROP-ADMISSION";
                        }
                        lock (committedAtNotification) { committedAtNotification.Add(visible); }
                    }
                    using (LibraryFileMutationLease callbackLease = library.Lr2Synchronization.TryBeginMutation(
                               "playlist_drop_notification_effect_probe"))
                    {
                        if (callbackLease != null)
                        {
                            notificationEffectOutsideLeaseCount++;
                        }
                    }
                    notificationCount++;
                    if (notificationCallbackFailure)
                    {
                        throw new InvalidOperationException("playlist drop secondary notification failure");
                    }
                },
            };
            PlaylistWorkspaceViewModel workspace = BmsPlaylistTestSupport.CreatePlaylistWorkspace(
                playlist,
                library,
                () => outputSettings, playlistWorkspaceDialogService: dialogs);
            workspaceForCleanup = workspace;
            int legacyBmtScheduleCount = 0;

            workspace.PlaylistDetailReloadRefreshRequested +=
                (_, _) =>
                {
                    using (LibraryFileMutationLease callbackLease = library.Lr2Synchronization.TryBeginMutation(
                               "playlist_drop_ui_effect_probe"))
                    {
                        if (callbackLease != null)
                        {
                            uiEffectOutsideLeaseCount++;
                        }
                    }
                    uiInvalidationCount++;
                };
            playlist.StartupBackgroundTaskScheduler = (_, _, _, _) => { legacyBmtScheduleCount++; return false; };
            const string md5 = "ffffffffffffffffffffffffffffffff";
            ChartFile chart = (
                ChartSongStorageMapping.FromBmsRow(ChartSongStorageMapping.FromRawSongValues(CreateSongTableRow(md5, Path.Combine(tempDirectory, "drop-chart.bms")))));
            var libraryRow = LibraryChartRow.FromChartFile(chart);
            const string outputFailureMd5 = "11111111111111111111111111111111";
            ChartFile outputFailureChart = (
                ChartSongStorageMapping.FromBmsRow(ChartSongStorageMapping.FromRawSongValues(CreateSongTableRow(outputFailureMd5, Path.Combine(tempDirectory, "drop-output-failure-chart.bms")))));
            var outputFailureLibraryRow = LibraryChartRow.FromChartFile(outputFailureChart);
            const string preparationFailureMd5 = "22222222222222222222222222222222";
            ChartFile preparationFailureChart = (
                ChartSongStorageMapping.FromBmsRow(ChartSongStorageMapping.FromRawSongValues(CreateSongTableRow(preparationFailureMd5, Path.Combine(tempDirectory, "drop-preparation-failure-chart.bms")))));
            var preparationFailureLibraryRow = LibraryChartRow.FromChartFile(preparationFailureChart);
            workspace.RequestDetailSelection(table, PlaylistFolderNode.CreateFolder("Imported"));
            workspace.IsPlaylistDetailViewActive = true;

            Assert.IsTrue(outputAdmission.TryEnter(out IDisposable incumbent));
            using (incumbent)
            {
                Assert.IsNotNull(incumbent);
                await workspace.AddRowsToFolderAsync(
                        [libraryRow],
                        table,
                        PlaylistFolderNode.CreateFolder("Imported"));

                Assert.AreEqual(0, table.GetEntriesExceptDummy().Count());
                using (LR2SongDBExtended verifyBusy = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                {
                    Assert.AreEqual(0, verifyBusy.Table<LR2SongDBExtended.playlist_entry>().Count());
                }
                Assert.IsFalse(Directory.Exists(Path.Combine(outputBaseDirectory, table.Output_dir)));
                Assert.AreEqual(0, uiInvalidationCount);
                Assert.AreEqual(0, uiEffectOutsideLeaseCount);
                // 拒否の案内は、受付を取得せずに待たずに依頼する一件だけです。LR2同期の受付は他者が保持しないため、依頼の時点で取得できます。
                Assert.AreEqual(1, notificationCount);
                Assert.AreEqual(1, notificationEffectOutsideLeaseCount);
                // Pの競合の案内は、ライブラリ側の明示要求の競合と同じ文言・重大度（警告）・見出しです。
                UiMessageRequest busyNotice = dialogs.MessageRequests.Single();
                Assert.AreEqual(Resources.Warn_LibraryOperationBusy, busyNotice.MessageBoxText);
                Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, busyNotice.Icon);
                Assert.AreEqual(Resources.Warning, busyNotice.Caption);
                Assert.AreEqual(0, legacyBmtScheduleCount);
                Assert.AreEqual(0, lr2SyncProbeCount);
                Assert.AreEqual(0, lr2SyncProbeLeaseUnavailableCount);
            }


            notificationCallbackFailure = true;
            int notificationCountBeforeFreshRequest = notificationCount;

            await workspace.AddRowsToFolderAsync(
                [libraryRow],
                table,
                PlaylistFolderNode.CreateFolder("Imported"));

            Assert.AreEqual(1, table.GetEntriesExceptDummy().Count());
            string outputDirectory = Path.Combine(outputBaseDirectory, table.Output_dir);
            string[] generatedFiles = Directory.GetFiles(
                outputDirectory,
                "*.lr2folder",
                SearchOption.AllDirectories);
            Assert.IsTrue(generatedFiles.Length > 0);
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(1, verify.Table<LR2SongDBExtended.playlist_entry>().Count());
                Assert.IsTrue(verify.Table<LR2SongDB.folder>().Any(folder =>
                    generatedFiles.Any(path => string.Equals(path, folder.path, StringComparison.OrdinalIgnoreCase))));
            }
            Assert.AreEqual(1, uiInvalidationCount);
            Assert.AreEqual(1, uiEffectOutsideLeaseCount);
            Assert.AreEqual(notificationCountBeforeFreshRequest, notificationCount, "通知のない成功は、通知を依頼しません。");
            Assert.AreEqual(1, notificationEffectOutsideLeaseCount);

            Assert.AreEqual(1, lr2SyncProbeCount);
            Assert.AreEqual(1, lr2SyncProbeLeaseUnavailableCount);
            Assert.AreEqual(0, legacyBmtScheduleCount);
            string bmt = Directory.GetFiles(bmtTablePath, "*.bmt").Single();
            StringAssert.Contains(ReadBmtText(bmt), md5);

            synchronization.Failure = new InvalidOperationException("playlist drop output failure");
            int notificationCountBeforeOutputFailure = notificationCount;

            InvalidOperationException outputFailure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                workspace.AddRowsToFolderAsync(
                    [outputFailureLibraryRow],
                    table,
                    PlaylistFolderNode.CreateFolder("Fault")));

            Assert.AreEqual("playlist drop output failure", outputFailure.Message);
            Assert.AreSame(synchronization.Failure, outputFailure);

            Assert.AreEqual(2, lr2SyncProbeCount);
            Assert.AreEqual(2, lr2SyncProbeLeaseUnavailableCount);
            using (LibraryFileMutationLease releasedLease = library.Lr2Synchronization.TryBeginMutation(
                       "playlist_drop_output_failure_release_probe"))
            {
                Assert.IsNotNull(releasedLease);
            }
            Assert.AreEqual(2, table.GetEntriesExceptDummy().Count());
            using (LR2SongDBExtended verifyOutputFailure = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(2, verifyOutputFailure.Table<LR2SongDBExtended.playlist_entry>().Count());
            }
            Assert.AreEqual(2, uiInvalidationCount);
            Assert.AreEqual(2, uiEffectOutsideLeaseCount);
            Assert.AreEqual(notificationCountBeforeOutputFailure + 1, notificationCount);
            Assert.AreEqual(2, notificationEffectOutsideLeaseCount);
            UiMessageRequest outputFailureNotification = dialogs.MessageRequests[^1];
            Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, outputFailureNotification.Icon);
            Assert.AreEqual(2, dialogs.MessageRequests.Count);
            Assert.AreEqual("DROP-ADMISSION", library.GetPlaylistReferenceDisplay(outputFailureChart).Symbols);
            Assert.AreEqual("Drop admission target", library.GetPlaylistReferenceDisplay(outputFailureChart).Names);
            Assert.AreEqual(0, legacyBmtScheduleCount);
            StringAssert.Contains(ReadBmtText(bmt), outputFailureMd5);

            synchronization.Failure = null!;
            NotSupportedException preparationFailure = new("playlist drop preparation failure");
            // 主な失敗の前に、操作が Information の通知と BMT 出力の失敗（Warning）を集めていた場合も、
            // BMT 出力の失敗は補充の判定に数えず、主な失敗の Error を補い、すべて同じ操作の通知として表示する。
            synchronization.PhysicalSurfaceFactory = () =>
            {
                Assert.IsTrue(playlist.OperationNotificationOwner.TryAddToCurrentSession(
                    new PlaylistOperationNotificationOwner.OperationNotification(
                        PlaylistOperationNotificationOwner.OperationNotificationText.FromResource(nameof(Resources.Beatoraja_table_url_import_no_urls)),
                        nameof(Resources.Information),
                        PlaylistOperationNotificationOwner.OperationNotificationSeverity.Information)));
                workspace.ReportBmtOutputFailures(new[] { new BmtTableExportService.FileOperationFailure("drop-output/locked.bmt", "sharing-denied") });
                throw preparationFailure;
            };
            int notificationCountBeforePreparationFailure = notificationCount;

            NotSupportedException caughtPreparationFailure = await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
                workspace.AddRowsToFolderAsync(
                    [preparationFailureLibraryRow],
                    table,
                    PlaylistFolderNode.CreateFolder("PreparationFault")));

            Assert.AreEqual("playlist drop preparation failure", caughtPreparationFailure.Message);
            Assert.AreSame(preparationFailure, caughtPreparationFailure);

            Assert.AreEqual(3, table.GetEntriesExceptDummy().Count());
            using (LR2SongDBExtended verifyPreparationFailure = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(3, verifyPreparationFailure.Table<LR2SongDBExtended.playlist_entry>().Count());
            }
            Assert.AreEqual(3, uiInvalidationCount);
            Assert.AreEqual(3, uiEffectOutsideLeaseCount);
            Assert.AreEqual(notificationCountBeforePreparationFailure + 3, notificationCount, "Information・BMT の Warning・補充の Error を、それぞれの組として依頼します。");
            Assert.AreEqual(5, notificationEffectOutsideLeaseCount);
            UiMessageRequest preparationInformation = dialogs.MessageRequests[^3];
            UiMessageRequest preparationBmtWarning = dialogs.MessageRequests[^2];
            Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, preparationBmtWarning.Icon);
            Assert.AreEqual(string.Format(Resources.Beatoraja_bmt_output_failure_format, "drop-output/locked.bmt", "sharing-denied"), preparationBmtWarning.MessageBoxText);
            Assert.AreEqual(Resources.Beatoraja_table_url_import_no_urls, preparationInformation.MessageBoxText);
            Assert.AreEqual(System.Windows.MessageBoxImage.Asterisk, preparationInformation.Icon);
            Assert.AreEqual(System.Windows.MessageBoxImage.Hand, dialogs.MessageRequests[^1].Icon, "補充の Error は Information の後に続けます。");
            Assert.AreEqual(2, lr2SyncProbeCount);
            Assert.AreEqual(2, lr2SyncProbeLeaseUnavailableCount);
            using (LibraryFileMutationLease releasedPreparationLease = library.Lr2Synchronization.TryBeginMutation(
                       "playlist_drop_preparation_failure_release_probe"))
            {
                Assert.IsNotNull(releasedPreparationLease);
            }
            Assert.AreEqual("DROP-ADMISSION", library.GetPlaylistReferenceDisplay(preparationFailureChart).Symbols);
            Assert.AreEqual("Drop admission target", library.GetPlaylistReferenceDisplay(preparationFailureChart).Names);
            Assert.AreEqual(0, legacyBmtScheduleCount);
            StringAssert.Contains(ReadBmtText(bmt), preparationFailureMd5);

            // DB 書込み拒否は出力側の warning を生成しないため、drop の終端が generic error を一度だけ補う。
            notificationCallbackFailure = false;
            int notificationCountBeforeDatabaseFailure = notificationCount;
            int notificationEffectCountBeforeDatabaseFailure = notificationEffectOutsideLeaseCount;
            using (LR2SongDBExtended failDatabaseWrite = databaseScope.OpenSongWrite(songDbPath))
            {
                failDatabaseWrite.Execute(
                    "CREATE TRIGGER playlist_drop_test_write_failure "
                    + "BEFORE INSERT ON playlist WHEN NEW.playlist_id = 7816 "
                    + "BEGIN SELECT RAISE(ABORT, 'playlist drop DB write failure'); END;");
            }
            const string databaseFailureMd5 = "33333333333333333333333333333333";
            ChartFile databaseFailureChart = (
                ChartSongStorageMapping.FromBmsRow(ChartSongStorageMapping.FromRawSongValues(CreateSongTableRow(databaseFailureMd5, Path.Combine(tempDirectory, "drop-database-failure-chart.bms")))));
            Exception? databaseFailure = null;
            try
            {
                await workspace.AddRowsToFolderAsync(
                    [LibraryChartRow.FromChartFile(databaseFailureChart)],
                    table,
                    PlaylistFolderNode.CreateFolder("DatabaseFault"));
            }
            catch (Exception exception)
            {
                databaseFailure = exception;
            }

            Assert.IsNotNull(databaseFailure);
            StringAssert.Contains((databaseFailure ?? throw new AssertFailedException("Database write was not rejected.")).Message,
                "playlist drop DB write failure");
            Assert.AreEqual(3, table.GetEntriesExceptDummy().Count());
            using (LR2SongDBExtended unchanged = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            { Assert.AreEqual(3, unchanged.Table<LR2SongDBExtended.playlist_entry>().Count()); }
            Assert.AreEqual(string.Empty, library.GetPlaylistReferenceDisplay(databaseFailureChart).Symbols);
            Assert.AreEqual(notificationCountBeforeDatabaseFailure + 1, notificationCount);
            Assert.AreEqual(notificationEffectCountBeforeDatabaseFailure + 1, notificationEffectOutsideLeaseCount);
            UiMessageRequest databaseFailureNotice = dialogs.MessageRequests[^1];
            Assert.AreEqual(System.Windows.MessageBoxImage.Hand, databaseFailureNotice.Icon);
            lock (committedAtNotification) { Assert.IsTrue(committedAtNotification.All(visible => visible), "通知の依頼の時点で、確定したDBと参照は公開済みです。"); }
            Assert.IsTrue(outputAdmission.TryEnter(out IDisposable releasedAfterDatabaseFailure),
                "DB失敗の通知終端後は同じPで次の明示操作を受け付けます。");
            releasedAfterDatabaseFailure.Dispose();
        }
        finally
        {
            if (workspaceForCleanup != null)
            {
                workspaceForCleanup.CancelDetailBuilds();
                await workspaceForCleanup.WaitForDetailBuildIdleAsync();
                await workspaceForCleanup.WaitForPlaylistSummaryDataBuildIdleAsync();
                workspaceForCleanup.Dispose();
            }
            playlistForCleanup?.RequestShutdown("playlist_drop_reference_test");
            libraryForCleanup?.RequestShutdown("playlist_drop_reference_test");
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>ドロップの必要出力（LR2同期）でPを保持する間はフォルダ改名をBusyで拒否し、解放後の次の明示改名だけを受理します。</summary>
    /// <remarks>通知は受付の解放後に依頼されるため、保持の地点は必要出力の途中です。排他権の寿命と、Busyの案内が一件だけ届くことを確認します。</remarks>
    [TestMethod]
    public async Task PlaylistMutationAdmission_RejectsCompetingEditUntilDropOutputCompletes()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(
            migrationWorkspace.RootDirectory,
            nameof(PlaylistWorkspaceViewModelTests),
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        Task? dropTask = null;
        Exception? primaryFailure = null;
        using var releaseSynchronization = new ManualResetEventSlim(false);
        try
        {
            string outputBaseDirectory = Path.Combine(tempDirectory, "custom-folder-output");
            string songDbPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            CustomFolderOutputSettingsSnapshot outputSettings = new()
            {
                OperationModeLR2DB = true,
                LR2CustomFolderOutputBaseDir = outputBaseDirectory,
                LR2CustomFolderOutputBaseDirRootType = outputBaseDirectory,
                LR2CustomFolderAdditionalOutputBaseDirs = "[]"
            };
            var synchronizationStarted = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            TestLr2PlaylistFolderSynchronizationPort synchronization = PlaylistTestFixture.CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope,
                songDbPath,
                CustomFolderOutputPhysicalSurface.Empty);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => outputSettings, synchronization, uiScheduler: new TestUiScheduler(() => null))
            {
                BMSTables = new ObservableCollection<BMSTable>
                {
                    new BMSTable
                    {
                        playlist_id = 7817,
                        name = "Admission target",
                        symbol = "ADMISSION",
                        Output_dir = "AdmissionTarget",
                        Folder_order = ["Imported"]
                    }
                }
            };
            BMSTable table = playlist.BMSTables.Single();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null));
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            PlaylistWorkspaceViewModel workspace = BmsPlaylistTestSupport.CreatePlaylistWorkspace(
                playlist,
                library,
                () => outputSettings, playlistWorkspaceDialogService: dialogs);
            synchronization.SynchronizationStartProbe = _ =>
            {
                synchronizationStarted.TrySetResult(true);
                releaseSynchronization.Wait();
            };
            ChartFile chart = (
                ChartSongStorageMapping.FromBmsRow(ChartSongStorageMapping.FromRawSongValues(
                    CreateSongTableRow(
                        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine(tempDirectory, "admission-chart.bms")))));

            dropTask = Task.Run(() => workspace.AddRowsToFolderAsync(
                [LibraryChartRow.FromChartFile(chart)],
                table,
                PlaylistFolderNode.CreateFolder("Imported")));
            // 到達前に導入が失敗した場合も観測し、実時間の制限では同期順序を判定しない。
            Task reached = await Task.WhenAny(synchronizationStarted.Task, dropTask);
            if (reached == dropTask)
            {
                await dropTask;
                Assert.IsTrue(synchronizationStarted.Task.IsCompletedSuccessfully);
            }
            await synchronizationStarted.Task;

            await workspace.RenameFolderAsync(
                table,
                PlaylistFolderNode.CreateFolder("Imported"),
                "Renamed");

            UiMessageRequest rejected = dialogs.MessageRequests.Single();
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy, rejected.MessageBoxText);
            Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, rejected.Icon, "Pの競合は警告として案内し、エラーにしない。");
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.Warning, rejected.Caption);
            Assert.IsTrue(table.entries.Any(entry => entry.folder == "Imported"));
            Assert.IsFalse(table.entries.Any(entry => entry.folder == "Renamed"));

            releaseSynchronization.Set();
            await dropTask!;
            await workspace.RenameFolderAsync(
                table,
                PlaylistFolderNode.CreateFolder("Imported"),
                "Renamed");

            Assert.IsTrue(table.entries.Any(entry => entry.folder == "Renamed"));
        }
        catch (Exception failure)
        {
            primaryFailure = failure;
            throw;
        }
        finally
        {
            releaseSynchronization.Set();
            if (dropTask != null)
            {
                try
                {
                    await dropTask;
                }
                catch (Exception cleanupFailure) when (primaryFailure is not null)
                {
                    Trace.WriteLine("導入通知の後片付け失敗: " + cleanupFailure);
                }
            }
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>古い表参照の行削除を現表ID・hashへ解決し、同タイトル別hashをstaleとして拒否して一致hashだけを削除します。</summary>
    [TestMethod]
    public async Task PlaylistEntryRemoval_ResolvesStaleIdentityAndRejectsNameOnlyFallback()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(
            migrationWorkspace.RootDirectory,
            nameof(PlaylistWorkspaceViewModelTests),
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            CustomFolderOutputSettingsSnapshot outputSettings = new();
            var currentEntry = new BMSTableEntry
            {
                md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                title = "Stable title",
                folder = "Folder"
            };
            var currentTable = new BMSTable
            {
                playlist_id = 7818,
                name = "Current table",
                entries = [currentEntry],
                Folder_order = ["Folder"]
            };
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => outputSettings, null, uiScheduler: new TestUiScheduler(() => null))
            {
                BMSTables = new ObservableCollection<BMSTable>([currentTable])
            };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null));
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            PlaylistWorkspaceViewModel workspace = BmsPlaylistTestSupport.CreatePlaylistWorkspace(
                playlist,
                library,
                () => outputSettings, playlistWorkspaceDialogService: dialogs);
            var staleTable = new BMSTable
            {
                playlist_id = currentTable.playlist_id,
                name = "Old table"
            };
            var sameTitleDifferentHash = new BMSTableEntry
            {
                playlist_id = currentTable.playlist_id,
                parent = staleTable,
                md5 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                title = currentEntry.title,
                folder = "Folder"
            };

            await workspace.DeleteSelectedEntriesAsync([
                new PlaylistDetailSourceRow(sameTitleDifferentHash, resolvedChart: null)]);

            Assert.AreEqual(1, currentTable.GetEntriesExceptDummy().Count());
            Assert.IsTrue(dialogs.MessageRequests.Any(request =>
                request.MessageBoxText == BeMusicSeeker.Properties.Resources.Warn_PlaylistMutationStale
                && request.Icon == System.Windows.MessageBoxImage.Hand), "対象消失による拒否を、Pの解放後に通知します。");

            int rejectionsBefore = dialogs.MessageRequests.Count;
            var staleEntry = new BMSTableEntry
            {
                playlist_id = currentTable.playlist_id,
                parent = staleTable,
                md5 = currentEntry.md5,
                folder = currentEntry.folder,
                title = currentEntry.title
            };
            await workspace.DeleteSelectedEntriesAsync([
                new PlaylistDetailSourceRow(staleEntry, resolvedChart: null)]);

            Assert.AreEqual(0, currentTable.GetEntriesExceptDummy().Count());
            Assert.AreEqual(rejectionsBefore, dialogs.MessageRequests.Count);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>通常playlist行のdropを許可し、summary混在・特殊folder・外部同期表を拒否して禁止対象へのdrop受付を防ぎます。</summary>
    [TestMethod]
    public void PlaylistWorkspaceDropPolicyRejectsMixedExternalAndSpecialTargets()
    {
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!);
        var table = new BMSTable();
        var entry = new TestablePlaylistEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Folder");
        PlaylistDetailRow playlistRow = new PlaylistDetailSourceRow(entry, resolvedChart: null).CreateViewRow();
        var specialFolder = PlaylistFolderNode.CreateSpecial(PlaylistFolderNodeSpecialKind.NotOwned);

        Assert.IsTrue(workspace.CanAcceptDrop([playlistRow], table, PlaylistFolderNode.CreateFolder("Folder")));
        Assert.IsFalse(workspace.CanAcceptDrop([playlistRow, new PlaylistSummaryRow()], table));
        Assert.IsFalse(workspace.CanAcceptDrop([playlistRow], table, specialFolder));

        table.is_external_sync = true;
        Assert.IsFalse(workspace.CanAcceptDrop([playlistRow], table));
    }

    /// <summary>store未接続でも外部同期表への作成・改名・追加・削除を各種別の拒否として返し、永続化へ到達して未接続例外を起こしません。</summary>
    [TestMethod]
    public async Task PlaylistWorkspaceExternalMutationRejectsBeforePersistenceAccess()
    {
        using var uiContext = new SingleThreadSynchronizationContext();
        using var notices = new PlaylistNoticeProbe(() => SynchronizationContext.Current == uiContext);
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!,
            playlistWorkspaceDialogService: notices.Dialogs);
        var table = new BMSTable { is_external_sync = true };

        await uiContext.RunAsync(async () =>
        {
            await workspace.CreateFolderAsync(table);
            await workspace.RenameFolderAsync(table, PlaylistFolderNode.CreateFolder("Folder"), "Renamed");
            await workspace.AddRowsToFolderAsync([], table);
            await workspace.DeleteSelectedEntriesAsync([
                new PlaylistDetailSourceRow(new BMSTableEntry { parent = table }, resolvedChart: null)]);
        });
        // storeを持たない入口の拒否は、呼出し元が戻った後に待たずに依頼されます。
        await notices.WaitForRequestsAsync(4);
        Assert.IsFalse(notices.BlockedOnUiContext, "UIの文脈から依頼しません。");

        CollectionAssert.AreEquivalent(
            new[]
            {
                BeMusicSeeker.Properties.Resources.Msg_failed_create_playlist_folder,
                BeMusicSeeker.Properties.Resources.Msg_failed_rename_playlist_folder,
                BeMusicSeeker.Properties.Resources.Msg_failed_add_playlist_entry,
                BeMusicSeeker.Properties.Resources.Msg_failed_remove_playlist_entry
            },
            notices.Messages.Select(request => request.MessageBoxText).ToArray());
    }

    /// <summary>空選択とnull・無関係なobjectを削除へ渡しても処理を開始せず、store未接続の永続化へ到達しないことを確認します。</summary>
    [TestMethod]
    public async Task PlaylistWorkspaceDeleteSelectedEntries_IgnoresEmptyAndNonPlaylistRows()
    {
        PlaylistWorkspaceViewModel workspace = CreateDetailWorkspace(out _);

        await workspace.DeleteSelectedEntriesAsync([]);
        await workspace.DeleteSelectedEntriesAsync([null!, new object()]);
    }

    /// <summary>特殊folderへの改名・削除・追加はstore未接続でも処理を開始せず、特殊選択を通常folderとして永続化へ渡しません。</summary>
    [TestMethod]
    public async Task PlaylistWorkspaceSpecialFolderMutationIsIgnoredWithoutPersistenceAccess()
    {
        PlaylistWorkspaceViewModel workspace = CreateBareHydrationWorkspace(PlaylistWorkspaceFixturePorts.PlaylistStoreProvider, () => null!);
        var table = new BMSTable();
        var specialFolder = PlaylistFolderNode.CreateSpecial(PlaylistFolderNodeSpecialKind.NotOwned);

        await workspace.RenameFolderAsync(table, specialFolder, "Renamed");
        await workspace.PlaylistRemovalWorkflow.RemoveFolderAsync(table, specialFolder);
        await workspace.AddRowsToFolderAsync([], table, specialFolder);
    }

    /// <summary>空文字・空白名の実folderへ所持追加・同表移動・別表コピーし、root分類せず正確な所属キーと編集値をDBへ保存します。同一所属の再drop、非対象行と元ファイルも保持します。</summary>
    [TestMethod]
    [DataRow("", "library")]
    [DataRow("", "move")]
    [DataRow("", "copy")]
    [DataRow("   ", "library")]
    [DataRow("   ", "move")]
    [DataRow("   ", "copy")]
    public async Task PlaylistFolderDrop_EmptyNamedNodeKeepsExactMembership(string folderName, string inputKind)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-empty-folder-drop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        BMSPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        PlaylistWorkspaceViewModel? workspace = null;
        try
        {
            const string hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            const string keptHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
            var sourceEntry = new BMSTableEntry
            {
                md5 = hash,
                title = "Edited title",
                folder = "Source",
                memo = "Input memo",
                comment = "Input comment",
                Url = new Uri("https://example.test/input"),
                Url_diff = new Uri("https://example.test/input-diff"),
                name_diff = "Input diff",
                level = 17.25,
                adddate = new DateTime(2025, 2, 3, 4, 5, 6)
            };
            var kept = new BMSTableEntry { md5 = keptHash, title = "Kept", folder = folderName, memo = "Kept memo", level = 23.5 };
            var target = new BMSTable
            {
                playlist_id = 7830,
                name = "Exact folder target",
                Output_dir = "ExactFolderTarget",
                entry_type = LR2SongDBExtended.playlist.EntryUnitType.Folder,
                is_root_folder = true,
                Folder_order = [folderName, "Source"],
                entries = inputKind == "move" ? [kept, sourceEntry] : [kept]
            };
            string path = Path.Combine(directory, "charts", "input.bms");
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException());
            byte[] bytes = Encoding.ASCII.GetBytes("#TITLE Input\n#BPM 120\n");
            File.WriteAllBytes(path, bytes);
            ChartFile chart = CreatePlaylistDropBmsFile(hash, "Catalog title", path);
            (playlist, library, _, workspace) = CreateRootDropStore(databaseScope, directory, target, [chart]);
            var sourceTable = new BMSTable
            {
                playlist_id = 7831,
                name = "Copy source",
                Output_dir = "CopySource",
                entry_type = LR2SongDBExtended.playlist.EntryUnitType.Folder
            };
            if (inputKind == "copy")
            {
                sourceTable.entries = [sourceEntry];
                playlist.BMSTables.Add(sourceTable);
                playlist.CommitBMSTableWithEntriesToDB(sourceTable);
            }
            sourceEntry.ApplyRuntimeUrlCompletion(new Uri("https://example.test/runtime"), null, overwriteExisting: true);
            object row = inputKind == "library" ? LibraryChartRow.FromChartFile(chart) : new PlaylistDetailSourceRow(sourceEntry, chart).CreateViewRow();
            var node = PlaylistFolderNode.CreateFolder(folderName);

            await workspace.AddRowsToFolderAsync([row], target, node);

            BMSTableEntry current = target.entries.Single(entry => entry.md5 == hash && !entry.is_removed);
            Assert.AreEqual(folderName, current.folder);
            string[] expectedCharts = [hash + "|" + folderName, keptHash + "|" + folderName];
            CollectionAssert.AreEquivalent(expectedCharts, target.entries.Where(entry => !entry.is_removed && entry.md5 != BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER)
                .Select(entry => entry.md5 + "|" + entry.folder).ToArray());
            // 最後の譜面を移した通常名Sourceは、既存の空folder保持規則による専用placeholderだけを残します。
            string[] expectedPlaceholders = inputKind == "move" ? ["Source"] : [];
            CollectionAssert.AreEquivalent(expectedPlaceholders, target.entries.Where(entry => !entry.is_removed && entry.md5 == BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER)
                .Select(entry => entry.folder).ToArray());
            Assert.AreEqual("Kept memo", kept.memo);
            Assert.AreEqual(23.5, kept.level);
            if (inputKind != "library")
            {
                Assert.AreEqual("Input memo", current.memo);
                Assert.AreEqual("Input comment", current.comment);
                Assert.AreEqual("https://example.test/input", current.Url.AbsoluteUri);
                Assert.AreEqual("https://example.test/input-diff", current.Url_diff.AbsoluteUri);
                Assert.AreEqual("Input diff", current.name_diff);
                Assert.AreEqual(17.25, current.level);
                Assert.AreEqual(new DateTime(2025, 2, 3, 4, 5, 6), current.adddate);
            }
            PlaylistEntryValue before = current.CaptureValue();
            int revision = target.CaptureEntriesReadSnapshot().Revision;
            await workspace.AddRowsToFolderAsync([new PlaylistDetailSourceRow(current, chart).CreateViewRow()], target, node);
            Assert.AreSame(current, target.entries.Single(entry => entry.md5 == hash && !entry.is_removed));
            Assert.AreEqual(before, current.CaptureValue(), "同じ所属への再dropで値・日時を変更しません。");
            Assert.AreEqual(revision, target.CaptureEntriesReadSnapshot().Revision);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), Path.Combine(directory, "song.db")).OpenSongDbReadOnly();
            LR2SongDBExtended.playlist_entry saved = db.Table<LR2SongDBExtended.playlist_entry>()
                .Single(entry => entry.playlist_id == target.playlist_id && entry.md5 == hash && !entry.is_removed);
            CollectionAssert.AreEquivalent(expectedCharts, db.Table<LR2SongDBExtended.playlist_entry>()
                .Where(entry => entry.playlist_id == target.playlist_id && !entry.is_removed && entry.md5 != BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER)
                .Select(entry => entry.md5 + "|" + entry.folder).ToArray());
            CollectionAssert.AreEquivalent(expectedPlaceholders, db.Table<LR2SongDBExtended.playlist_entry>()
                .Where(entry => entry.playlist_id == target.playlist_id && !entry.is_removed && entry.md5 == BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER)
                .Select(entry => entry.folder).ToArray());
            Assert.AreEqual(folderName, saved.folder);
            Assert.AreEqual(current.memo, saved.memo);
            Assert.AreEqual(current.comment, saved.comment);
            Assert.AreEqual(current.Url?.AbsoluteUri ?? string.Empty, saved.url ?? string.Empty);
            Assert.AreEqual(current.Url_diff?.AbsoluteUri ?? string.Empty, saved.url_diff ?? string.Empty);
            Assert.AreEqual(current.level, saved.level);
            Assert.AreEqual(current.adddate, saved.adddate);
            Assert.AreEqual(0, db.Table<LR2SongDBExtended.playlist_entry>().Count(entry => entry.playlist_id == target.playlist_id && entry.md5 == hash && entry.folder == "Source" && !entry.is_removed));
            LR2SongDBExtended.playlist_entry savedKept = db.Table<LR2SongDBExtended.playlist_entry>().Single(entry => entry.playlist_id == target.playlist_id && entry.md5 == keptHash);
            Assert.AreEqual(folderName, savedKept.folder);
            Assert.AreEqual("Kept memo", savedKept.memo);
            Assert.AreEqual(23.5, savedKept.level);
            if (inputKind == "copy")
            {
                Assert.AreEqual("Source", sourceEntry.folder);
                LR2SongDBExtended.playlist_entry savedSource = db.Table<LR2SongDBExtended.playlist_entry>().Single(entry => entry.playlist_id == sourceTable.playlist_id && entry.md5 == hash);
                Assert.AreEqual("Source", savedSource.folder);
                Assert.AreEqual("Input memo", savedSource.memo);
                Assert.AreEqual("https://example.test/input", savedSource.url);
                Assert.AreEqual("https://example.test/input-diff", savedSource.url_diff);
                Assert.AreEqual("Input comment", savedSource.comment);
                Assert.AreEqual("Input diff", savedSource.name_diff);
                Assert.AreEqual(17.25, savedSource.level);
                Assert.AreEqual(new DateTime(2025, 2, 3, 4, 5, 6), savedSource.adddate);
            }
            Assert.AreEqual(path, chart.Path);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
        }
        finally
        {
            if (workspace != null)
            {
                workspace.CancelDetailBuilds();
                await workspace.WaitForDetailBuildIdleAsync();
                await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
                workspace.Dispose();
            }
            playlist?.RequestShutdown("playlist_empty_folder_drop_test");
            library?.RequestShutdown("playlist_empty_folder_drop_test");
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }

    /// <summary>SHAだけの表をローカル化し、同じBMSを追加しても、元の所属へのメモ編集と追加分の削除を別々に保存します。</summary>
    [TestMethod]
    public async Task DetailEdit_DroppedMd5InSameFolderPreservesOriginalShaMembership()
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string sha = "0f2d25ad1c1008812591edbfecdefef4cd033446a3956c7e9b694d010bfd8e7e";
        const string md5 = "839194ef691f63a91a97b2a7c481bb1d";
        string file = Path.Combine(ThemeTestFiles.FindRepositoryRoot(), "devdocs", "acceptance", "net10-existing-data", "fixture.bms");
        ChartFile chart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(file));
        var table = new BMSTable("""{"name":"SHA input","compat_prefix":"","level_order":["F"]}""",
            new Uri("https://example.test/table/"), new Uri("https://example.test/table/header.json"),
            $$"""[{"sha256":"{{sha}}","title":"Table title","level":"F"}]""")
        { playlist_id = 7530 };
        table.EnableExternalSync();
        var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService
        {
            ConfirmationResult = UiDialogResult.FromMessageBoxResult(System.Windows.MessageBoxResult.OK)
        };
        (BMSPlaylist? playlist, TestBmsLibrary? library, BMSTable _, PlaylistWorkspaceViewModel? workspace) = CreateRootDropStore(databaseScope, owned.RootDirectory, table, [chart], dialogs);
        string songDb = Path.Combine(owned.RootDirectory, "song.db");
        PlaylistDetailRow[] PublishedRows() => [.. workspace.DetailViewState.View.Rows.Cast<PlaylistDetailRow>()];
        List<LR2SongDBExtended.playlist_entry> ReadDatabase()
        {
            using LR2SongDBExtended db = databaseScope.OpenSongReadOnly(songDb);
            return db.Table<LR2SongDBExtended.playlist_entry>().Where(row => row.playlist_id == table.playlist_id).ToList();
        }
        void AssertEntries(IEnumerable<LR2SongDBExtended.playlist_entry> rows, bool includesDrop)
        {
            var expected = new List<(string?, string, string, string, string?, bool)> { (null, sha, "F", "Table title", "Saved memo", false) };
            if (includesDrop) { expected.Add((md5, sha, "F", "E1 Fixture Song", null, false)); }
            CollectionAssert.AreEquivalent(expected, rows.Select(row => (row.md5, row.sha256, row.folder, row.title, row.memo, row.is_removed)).ToArray());
        }
        try
        {
            workspace.SetDetailDataSource(new PlaylistDetailDataSource(library, playlist, new MainChartRowProjectionOwner()));
            await workspace.ApplyPlaylistSummaryCellActionAsync([new PlaylistSummaryRow { TableRef = table }], nameof(PlaylistSummaryRow.IsExternalSync), false);
            Assert.IsFalse(table.is_external_sync);
            await workspace.AddRowsToFolderAsync([LibraryChartRow.FromChartFile(chart)], table, PlaylistFolderNode.CreateFolder("F"));
            workspace.InitializePlaylistDetailFilter(ChartListFilterSnapshot.Default);
            workspace.RequestDetailSelection(table, PlaylistFolderNode.CreateFolder("F"));
            await workspace.RequestDetailRefreshTask(MainViewUpdateMode.PlaylistFilterSelected, MainViewUpdateMode.PlaylistFilterSelected,
                MainViewUpdateMode.PlaylistFilterSelected, false, default);
            await workspace.WaitForDetailBuildIdleAsync();
            PlaylistDetailRow original = PublishedRows().Single(row => row.Entry.md5 == null && row.Entry.sha256 == sha);
            Assert.AreEqual(md5, original.Chart?.Md5);
            var edit = new MainChartListCellEditContext(original, nameof(PlaylistDetailRow.memo), ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
            workspace.BeginDetailEdit(edit);
            await workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(edit, "Saved memo", true));
            await workspace.WaitForDetailBuildIdleAsync();
            PlaylistDetailRow[] edited = PublishedRows();
            Assert.AreEqual("Saved memo", edited.Single(row => row.Entry.md5 == null).memo);
            AssertEntries(edited.Select(row => row.Entry), true);
            AssertEntries(ReadDatabase(), true);

            await workspace.DeleteSelectedEntriesAsync([edited.Single(row => row.Entry.md5 == md5)]);
            await workspace.WaitForDetailBuildIdleAsync();
            PlaylistDetailRow remaining = PublishedRows().Single();
            Assert.AreEqual("Saved memo", remaining.memo);
            AssertEntries([remaining.Entry], false);
            AssertEntries(ReadDatabase(), false);
            var fresh = new TestBmsPlaylist(databaseScope, songDb, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(),
                () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot(), uiScheduler: new TestUiScheduler(() => null));
            try
            {
                fresh.BMSTables = new ObservableCollection<BMSTable>(new PlaylistPersistenceRepository(databaseScope, songDb).LoadPlaylistHeaders());
                BMSTable reloaded = fresh.BMSTables.Single();
                fresh.EnsurePlaylistEntriesLoaded(reloaded, "sha_membership_readback");
                AssertEntries(reloaded.entries, false);
            }
            finally { fresh.RequestShutdown("sha_membership_readback"); }
        }
        finally
        {
            workspace.CancelDetailBuilds();
            await workspace.WaitForDetailBuildIdleAsync();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            workspace.Dispose();
            playlist.RequestShutdown("sha_membership_edit");
            library.RequestShutdown("sha_membership_edit");
        }
    }

    /// <summary>通常の改名で失効した空名nodeへの追加をstaleとして拒否し、表rootの分類へ読み替えません。</summary>
    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public async Task PlaylistFolderDrop_RenamedEmptyNodeIsRejectedAsStale(string folderName)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-stale-empty-drop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var table = new BMSTable
        {
            playlist_id = 7832,
            name = "Stale folder",
            Output_dir = "StaleFolder",
            entry_type = LR2SongDBExtended.playlist.EntryUnitType.Folder,
            is_root_folder = true,
            Folder_order = [folderName],
            entries = [new BMSTableEntry { md5 = new string('b', 32), title = "Existing", folder = folderName }]
        };
        ChartFile chart = CreatePlaylistDropBmsFile(new string('a', 32), "Input", Path.Combine(directory, "input.bms"));
        var rootDropDialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
        (BMSPlaylist playlist, TestBmsLibrary library, _, PlaylistWorkspaceViewModel workspace) = CreateRootDropStore(databaseScope, directory, table, [chart], rootDropDialogs);
        try
        {
            var staleNode = PlaylistFolderNode.CreateFolder(folderName);
            await workspace.RenameFolderAsync(table, staleNode, "Renamed");
            await workspace.AddRowsToFolderAsync([LibraryChartRow.FromChartFile(chart)], table, staleNode);
            UiMessageRequest rejected = rootDropDialogs.MessageRequests.Single();
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.Warn_PlaylistMutationStale, rejected.MessageBoxText);
            Assert.AreEqual("Renamed", table.entries.Single().folder);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), Path.Combine(directory, "song.db")).OpenSongDbReadOnly();
            LR2SongDBExtended.playlist_entry saved = db.Table<LR2SongDBExtended.playlist_entry>().Single(entry => entry.playlist_id == table.playlist_id && !entry.is_removed);
            Assert.AreEqual(new string('b', 32), saved.md5);
            Assert.AreEqual("Renamed", saved.folder);
        }
        finally
        {
            workspace.CancelDetailBuilds();
            await workspace.WaitForDetailBuildIdleAsync();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            workspace.Dispose();
            playlist.RequestShutdown("playlist_stale_empty_drop_test");
            library.RequestShutdown("playlist_stale_empty_drop_test");
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }

    /// <summary>新しい空欄・空白入力を唯一の名前なしへまとめ、既存の名前なしの位置と改名統合規則を保ちます。未指定なら先頭へ置き、通常文字のある入力は前後空白も保存します。</summary>
    [TestMethod]
    [DataRow("", "", false)]
    [DataRow("   ", "", false)]
    [DataRow("　", "", false)]
    [DataRow(" \t　", "", true)]
    [DataRow(" A ", " A ", false)]
    public async Task PlaylistFolderRename_NewInputUsesCanonicalUnnamedMembership(string input, string expectedName, bool hasUnnamed)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-whitespace-rename-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var table = new BMSTable
        {
            playlist_id = 7833,
            name = "Whitespace rename",
            Folder_order = hasUnnamed ? ["Keep", "", "A", "Tail"] : ["Keep", "A", "Tail"],
            entries = [new BMSTableEntry { md5 = new string('a', 32), title = "A", folder = "A" },
                new BMSTableEntry { md5 = new string('b', 32), title = "Moved", folder = "A" },
                new BMSTableEntry { md5 = new string('c', 32), title = "Kept", folder = "Keep" },
                new BMSTableEntry { md5 = new string('d', 32), title = "Tail", folder = "Tail" }]
        };
        if (hasUnnamed)
        {
            table.entries = [.. table.entries, new BMSTableEntry { md5 = new string('a', 32), title = "Existing destination", folder = "", comment = "destination comment" }];
        }
        (BMSPlaylist playlist, TestBmsLibrary library, _, PlaylistWorkspaceViewModel workspace) = CreateRootDropStore(databaseScope, directory, table, []);
        try
        {
            workspace.RequestDetailSelection(table, PlaylistFolderNode.CreateFolder("A"));

            await workspace.RenameFolderAsync(table, PlaylistFolderNode.CreateFolder("A"), input);

            PlaylistDetailSelection selection = workspace.CapturePlaylistDetailSelection();
            Assert.AreSame(table, selection.Table);
            Assert.AreEqual(PlaylistDetailSelectionScope.Folder, selection.Scope);
            Assert.AreEqual(expectedName, selection.FolderName);
            if (hasUnnamed)
            {
                string hash = new('a', 32);
                Assert.AreEqual("destination comment", table.entries.Single(entry => entry.md5 == hash).comment);
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                    Path.Combine(directory, "song.db")).OpenSongDbReadOnly();
                Assert.AreEqual("destination comment", db.Table<LR2SongDBExtended.playlist_entry>().Single(row => row.md5 == hash).comment);
            }
            string[] expectedOrder = hasUnnamed ? ["Keep", "", "Tail"]
                : expectedName == "" ? ["", "Keep", "Tail"] : ["Keep", " A ", "Tail"];
            AssertPersistedFolderMutationState(databaseScope, Path.Combine(directory, "song.db"), table, expectedOrder, expectedOrder,
                [(new string('a', 32), expectedName), (new string('b', 32), expectedName),
                    (new string('c', 32), "Keep"), (new string('d', 32), "Tail")]);
        }
        finally
        {
            workspace.CancelDetailBuilds();
            await workspace.WaitForDetailBuildIdleAsync();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            workspace.Dispose();
            playlist.RequestShutdown("playlist_whitespace_rename_test");
            library.RequestShutdown("playlist_whitespace_rename_test");
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }

    /// <summary>
    /// 条件：BMT保存順の移動（先頭・末尾）を、別の処理がPを保持している状態で行う。
    /// 期待結果：副作用なしで拒否し、BMT保存順を変えず、競合の警告を一回だけ案内する（汎用の失敗にしない）。解放後に自動再実行しない。
    /// 検出する誤り：受付拒否の無言化・汎用の失敗化、拒否した順序の変更を後から適用する誤り。
    /// </summary>
    [TestMethod]
    [DataRow("top")]
    [DataRow("bottom")]
    public async Task BmtOrderCommand_PlaylistBusyWarnsOnceWithoutChanges(string direction)
    {
        using var notices = new PlaylistNoticeProbe(() => false);
        await using var fixture = new PlaylistPrefixCommitTestFixture(modelUiScheduler: new TestUiScheduler(() => null), playlistWorkspaceDialogService: notices.Dialogs);
        var second = new BMSTable { playlist_id = 7494, name = "Second", symbol = "S", entries = [], bmt_sort = 2 };
        fixture.Table.bmt_sort = 1;
        fixture.Playlist.BMSTables.Add(second);
        fixture.Playlist.CommitBMSTableHeadersToDB([fixture.Table, second]);
        var rows = new List<PlaylistSummaryRow> { new() { TableRef = direction == "top" ? second : fixture.Table } };
        Assert.IsTrue(fixture.Playlist.TryEnterPlaylistMutation(out IDisposable lease));
        using (lease)
        {
            await (direction == "top" ? fixture.Workspace.MoveSummaryRowsToBmtTopAsync(rows) : fixture.Workspace.MoveSummaryRowsToBmtBottomAsync(rows));

            await notices.WaitForRequestsAsync(1);
            PlaylistBusyNoticeAssertions.AssertOnlyBusyWarnings(notices.Messages, 1);
            Assert.AreEqual(1, fixture.Table.bmt_sort);
            Assert.AreEqual(2, second.bmt_sort);
            using LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb);
            Assert.AreEqual(1L, db.ExecuteScalar<long>("SELECT bmt_sort FROM playlist WHERE playlist_id = 7492;"));
        }

        Assert.AreEqual(1, fixture.Table.bmt_sort, "解放後に拒否した移動を自動で再実行しません。");
        Assert.AreEqual(2, second.bmt_sort);
        PlaylistBusyNoticeAssertions.AssertOnlyBusyWarnings(notices.Messages, 1);
    }

    /// <summary>
    /// 条件：フォルダ順が自動（明示順が空）の表で、譜面を含むフォルダを削除するか名前なしへ改名し、続けて表名だけを保存する。
    /// 期待結果：メモリ・DB・再読込みのいずれでも明示順が空のままで自動として読まれ、名前なしの所属は表示順に現れる。
    /// 検出する誤り：名前なしへの所属変更が空文字だけの明示順を作って手動整列へ切り替わる誤り、別項目の保存で表示順を明示順として固定する誤り。
    /// </summary>
    [TestMethod]
    [DataRow("delete")]
    [DataRow("rename-to-unnamed")]
    public async Task PlaylistFolderMutation_AutoOrderTableKeepsEmptyExplicitOrder(string operation)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-auto-order-folder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var table = new BMSTable
        {
            playlist_id = 7851,
            name = "Auto order",
            Folder_order = [],
            entries = [new BMSTableEntry { md5 = new string('a', 32), title = "A", folder = "A" },
                new BMSTableEntry { md5 = new string('c', 32), title = "Kept", folder = "Keep" }]
        };
        (BMSPlaylist playlist, TestBmsLibrary library, _, PlaylistWorkspaceViewModel workspace) = CreateRootDropStore(databaseScope, directory, table, []);
        try
        {
            string songDb = Path.Combine(directory, "song.db");
            Assert.IsTrue(PlaylistPropertyValues.Capture(table).IsAutoFolderSort);

            Assert.IsTrue(operation == "delete"
                ? playlist.RemoveFolderBMSTable(table, "A")
                : playlist.RenameFolderBMSTable(table, "A", ""));

            (string Hash, string Folder)[] expectedEntries = [(new string('a', 32), ""), (new string('c', 32), "Keep")];
            AssertPersistedFolderMutationState(databaseScope, songDb, table, [], ["Keep", ""], expectedEntries);
            Assert.IsTrue(PlaylistPropertyValues.Capture(table).IsAutoFolderSort);

            // 続く名前だけの保存（概要のセル編集）も、明示順を作らず自動のままにします。
            Assert.AreEqual(PlaylistSummaryPropertyEditCompletion.Success, await workspace.CompleteSummaryPropertyEditAsync(
                new PlaylistSummaryRow { TableRef = table }, nameof(PlaylistSummaryRow.Name), "Auto order renamed", commit: true));

            Assert.AreEqual("Auto order renamed", table.name);
            AssertPersistedFolderMutationState(databaseScope, songDb, table, [], ["Keep", ""], expectedEntries);
            Assert.IsTrue(PlaylistPropertyValues.Capture(table).IsAutoFolderSort);
        }
        finally
        {
            workspace.CancelDetailBuilds();
            await workspace.WaitForDetailBuildIdleAsync();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            workspace.Dispose();
            playlist.RequestShutdown("playlist_auto_order_folder_test");
            library.RequestShutdown("playlist_auto_order_folder_test");
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }

    /// <summary>
    /// 条件：保存済みの明示順が手動の `[B]`、旧版が保存した空文字だけの `[""]`、先頭が空文字の手動順 `["", "A"]` の表で、表名だけを保存する。
    /// 期待結果：どの表も保存済みの明示順をメモリ・DBで保ち、`[""]` は自動、`["", "A"]` と `[B]` は手動として読み、BMT出力の folder_order は `[""]` だけ空の配列にする。
    /// 検出する誤り：並び順欄を編集していない保存が表示順を明示順として固定する誤り、`[""]` を手動として扱う誤り、`["", "A"]` を自動へ潰す誤り、BMT出力が規則と食い違う誤り。
    /// </summary>
    [TestMethod]
    [DataRow("manual", new[] { "B" }, false)]
    [DataRow("legacy-empty", new[] { "" }, true)]
    [DataRow("empty-then-name", new[] { "", "A" }, false)]
    public async Task PlaylistPropertySave_NameOnlyKeepsStoredFolderOrder(string label, string[] storedOrder, bool expectedAuto)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-name-only-order-" + label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var table = new BMSTable
        {
            playlist_id = 7852,
            name = "Name only",
            Folder_order = storedOrder,
            entries = [new BMSTableEntry { md5 = new string('a', 32), title = "A", folder = "A" },
                new BMSTableEntry { md5 = new string('b', 32), title = "B", folder = "B" },
                new BMSTableEntry { md5 = new string('c', 32), title = "C", folder = "C" }]
        };
        (BMSPlaylist playlist, TestBmsLibrary library, _, PlaylistWorkspaceViewModel workspace) = CreateRootDropStore(databaseScope, directory, table, []);
        try
        {
            string songDb = Path.Combine(directory, "song.db");
            string[] expectedNodeOrder = [.. table.folder_list];
            Assert.AreEqual(expectedAuto, PlaylistPropertyValues.Capture(table).IsAutoFolderSort);
            // BMT出力の入力指紋は、空文字だけの順序を空の順序（自動）と同じ入力にし、手動の順序とは区別します。
            string Fingerprint(string[] order) => BmtTableExportService.CreatePlaylistExportMetadata(new BMSTable
            {
                playlist_id = 7853,
                name = "Fingerprint",
                Folder_order = order,
                entries = [new BMSTableEntry { md5 = new string('a', 32), title = "A", folder = "A" }]
            })!.ProjectionInputSha256;
            Assert.AreEqual(expectedAuto, Fingerprint(storedOrder) == Fingerprint([]));

            // 名前だけの保存（概要のセル編集）は、保存済みの明示順を変更対象にしません。
            Assert.AreEqual(PlaylistSummaryPropertyEditCompletion.Success, await workspace.CompleteSummaryPropertyEditAsync(
                new PlaylistSummaryRow { TableRef = table }, nameof(PlaylistSummaryRow.Name), "Name only renamed", commit: true));

            Assert.AreEqual("Name only renamed", table.name);
            AssertPersistedFolderMutationState(databaseScope, songDb, table, storedOrder, expectedNodeOrder,
                [(new string('a', 32), "A"), (new string('b', 32), "B"), (new string('c', 32), "C")]);
            Assert.AreEqual(expectedAuto, PlaylistPropertyValues.Capture(table).IsAutoFolderSort);
        }
        finally
        {
            workspace.CancelDetailBuilds();
            await workspace.WaitForDetailBuildIdleAsync();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            workspace.Dispose();
            playlist.RequestShutdown("playlist_name_only_order_test");
            library.RequestShutdown("playlist_name_only_order_test");
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }

    /// <summary>旧空白名の同一原文・取消と名前なしへの空白入力は無変更にし、旧値を空欄や別空白へ変更した場合だけ名前なしへ移します。別の旧空白所属を統合しません。</summary>
    [TestMethod]
    [DataRow("   ", "   ", "   ", true)]
    [DataRow("   ", null, "   ", true)]
    [DataRow("", "　", "", true)]
    [DataRow("   ", " ", "", false)]
    [DataRow("   ", "", "", false)]
    public async Task PlaylistFolderRename_StoredWhitespaceAndNoChangeKeepExactKeys(string before, string? input, string expectedName, bool unchanged)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-raw-folder-rename-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var table = new BMSTable
        {
            playlist_id = 7836,
            name = "Stored folder names",
            Folder_order = ["Keep", before, "　", "Tail"],
            entries = [new BMSTableEntry { md5 = new string('a', 32), title = "Before", folder = before },
                new BMSTableEntry { md5 = new string('b', 32), title = "Legacy", folder = "　" },
                new BMSTableEntry { md5 = new string('c', 32), title = "Kept", folder = "Keep" },
                new BMSTableEntry { md5 = new string('d', 32), title = "Tail", folder = "Tail" }]
        };
        (BMSPlaylist playlist, TestBmsLibrary library, _, PlaylistWorkspaceViewModel workspace) = CreateRootDropStore(databaseScope, directory, table, []);
        try
        {
            workspace.RequestDetailSelection(table, PlaylistFolderNode.CreateFolder(before));
            int revision = table.PlaylistEntriesRevision;
            DateTime updated = table.last_update;
            IReadOnlyList<PlaylistFolderNode> nodes = table.FolderNodes;

            await workspace.RenameFolderAsync(table, PlaylistFolderNode.CreateFolder(before), input);

            string[] expectedOrder = unchanged ? ["Keep", before, "　", "Tail"] : ["", "Keep", "　", "Tail"];
            AssertPersistedFolderMutationState(databaseScope, Path.Combine(directory, "song.db"), table, expectedOrder, expectedOrder,
                [(new string('a', 32), expectedName), (new string('b', 32), "　"),
                    (new string('c', 32), "Keep"), (new string('d', 32), "Tail")]);
            PlaylistDetailSelection selection = workspace.CapturePlaylistDetailSelection();
            Assert.AreEqual(PlaylistDetailSelectionScope.Folder, selection.Scope);
            Assert.AreEqual(expectedName, selection.FolderName);
            if (unchanged)
            {
                Assert.AreEqual(revision, table.PlaylistEntriesRevision);
                Assert.AreEqual(updated, table.last_update);
                Assert.AreSame(nodes, table.FolderNodes, "無変更では現在の構成も交換しません。");
            }
        }
        finally
        {
            workspace.CancelDetailBuilds();
            await workspace.WaitForDetailBuildIdleAsync();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            workspace.Dispose();
            playlist.RequestShutdown("playlist_raw_rename_test");
            library.RequestShutdown("playlist_raw_rename_test");
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }

    /// <summary>表rootのMD5分類では名前なし・旧空白名を候補にせず、通常候補があればそこへ、なければ通常の新規名へ保存します。明示子dropの保証は既存系列へ分担します。</summary>
    [TestMethod]
    [DataRow("", false)]
    [DataRow("   ", false)]
    [DataRow("", true)]
    [DataRow("   ", true)]
    public async Task PlaylistRootFolderDrop_ExcludesUnnamedAndStoredWhitespaceCandidates(string excludedName, bool hasNamedCandidate)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-root-unnamed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var table = new BMSTable
        {
            playlist_id = 7837,
            name = "Root unnamed classification",
            entry_type = LR2SongDBExtended.playlist.EntryUnitType.Folder,
            is_root_folder = true,
            Folder_order = hasNamedCandidate ? [excludedName, "Existing"] : [excludedName],
            entries = [new BMSTableEntry { md5 = new string('a', 32), title = "Excluded", folder = excludedName }]
        };
        if (hasNamedCandidate) { table.entries = [.. table.entries, new BMSTableEntry { md5 = new string('a', 32), title = "Eligible", folder = "Existing" }]; }
        string packageDirectory = Path.Combine(directory, "package");
        ChartFile anchor = CreatePlaylistDropBmsFile(new string('a', 32), "Anchor", Path.Combine(packageDirectory, "anchor.bms"));
        ChartFile incoming = CreatePlaylistDropBmsFile(new string('b', 32), "Incoming", Path.Combine(packageDirectory, "incoming.bms"));
        (BMSPlaylist playlist, TestBmsLibrary library, _, PlaylistWorkspaceViewModel workspace) = CreateRootDropStore(databaseScope, directory, table, [anchor, incoming]);
        try
        {
            await workspace.AddRowsToFolderAsync([LibraryChartRow.FromChartFile(incoming)], table);

            string expectedName = hasNamedCandidate ? "Existing" : "Incoming";
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), Path.Combine(directory, "song.db")).OpenSongDbReadOnly();
            Assert.AreEqual(expectedName, table.entries.Single(entry => entry.md5 == new string('b', 32)).folder);
            Assert.AreEqual(expectedName, db.Table<LR2SongDBExtended.playlist_entry>()
                .Single(entry => entry.playlist_id == table.playlist_id && entry.md5 == new string('b', 32)).folder);
            Assert.IsTrue(db.Table<LR2SongDBExtended.playlist_entry>().Any(entry =>
                entry.playlist_id == table.playlist_id && entry.md5 == new string('a', 32) && entry.folder == excludedName));
        }
        finally
        {
            workspace.CancelDetailBuilds();
            await workspace.WaitForDetailBuildIdleAsync();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            workspace.Dispose();
            playlist.RequestShutdown("playlist_root_unnamed_test");
            library.RequestShutdown("playlist_root_unnamed_test");
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }

    /// <summary>最後の譜面の移動・削除後、正規の名前なしはノードもダミーも残さず、旧空白名は通常の空フォルダを保持します。未使用の明示順序は保持でき、読込みで書き換えません。</summary>
    [TestMethod]
    [DataRow("", false, false)]
    [DataRow("", true, false)]
    [DataRow("   ", false, false)]
    [DataRow("   ", false, true)]
    [DataRow("A", false, true)]
    [DataRow("A", true, true)]
    [DataRow("   ", true, false)]
    [DataRow("   ", true, true)]
    public async Task PlaylistFolderLastEntry_PreservesOnlyNamedEmptyFolders(string folderName, bool delete, bool history)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-whitespace-last-entry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var entry = new BMSTableEntry { md5 = new string('a', 32), title = "Moving", folder = folderName };
        var table = new BMSTable
        {
            playlist_id = 7834,
            name = "Whitespace last entry",
            Folder_order = [folderName, "B"],
            entries = [entry, new BMSTableEntry { md5 = new string('b', 32), title = "Kept", folder = "B" }]
        };
        if (history) { table.entries = [.. table.entries, new BMSTableEntry { md5 = new string('c', 32), title = "History", folder = folderName, is_removed = true }]; }
        (BMSPlaylist playlist, TestBmsLibrary library, _, PlaylistWorkspaceViewModel workspace) = CreateRootDropStore(databaseScope, directory, table, []);
        try
        {
            PlaylistDetailRow row = new PlaylistDetailSourceRow(entry, resolvedChart: null).CreateViewRow();
            if (delete) { await workspace.DeleteSelectedEntriesAsync([row]); }
            else { await workspace.AddRowsToFolderAsync([row], table, PlaylistFolderNode.CreateFolder("B")); }

            List<(string Hash, string Folder)> expected = [(new string('b', 32), "B")];
            if (history) { expected.Add((new string('c', 32), folderName)); }
            if (!delete) { expected.Add((new string('a', 32), "B")); }
            if (folderName != "") { expected.Add((BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER, folderName)); }
            AssertPersistedFolderMutationState(databaseScope, Path.Combine(directory, "song.db"), table, [folderName, "B"],
                folderName == "" ? ["B"] : [folderName, "B"], [.. expected]);
            if (history && folderName.Length > 0)
            {
                await workspace.RenameFolderAsync(table, PlaylistFolderNode.CreateFolder(folderName), "Renamed");
                Assert.AreEqual(1, table.entries.Count(value => value.folder == "Renamed" && value.md5 == BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER));
                Assert.IsFalse(table.entries.Any(value => value.folder == folderName));
                BMSTableEntry kept = table.entries.Single(value => value.md5 == new string('b', 32));
                await workspace.AddRowsToFolderAsync([new PlaylistDetailSourceRow(kept, resolvedChart: null).CreateViewRow()],
                    table, PlaylistFolderNode.CreateFolder("Renamed"));
                Assert.IsFalse(table.entries.Any(value => value.folder == "Renamed" && value.md5 == BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER));
                Assert.IsTrue(table.entries.Any(value => value.folder == "Renamed" && value.is_removed));
                Assert.AreEqual(1, table.entries.Count(value => value.folder == "Renamed" && !value.is_removed && value.md5 != BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER));
                var repository = new PlaylistPersistenceRepository(databaseScope, Path.Combine(directory, "song.db"));
                IReadOnlyList<BMSTableEntry> saved = repository.LoadPersistedPlaylistEntries(table.playlist_id, activeOnly: false);
                Assert.IsFalse(saved.Any(value => value.folder == "Renamed" && value.md5 == BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER));
                Assert.AreEqual(2, saved.Count(value => value.folder == "Renamed"));
            }
        }
        finally
        {
            workspace.CancelDetailBuilds();
            await workspace.WaitForDetailBuildIdleAsync();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            workspace.Dispose();
            playlist.RequestShutdown("playlist_whitespace_last_entry_test");
            library.RequestShutdown("playlist_whitespace_last_entry_test");
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }

    /// <summary>履歴とdummyだけの名前付き空folder同士を統合し、宛先dummyを一つにして元所属を直後・DB・新モデルから退役します。</summary>
    [TestMethod]
    public async Task PlaylistFolderRename_MergesTwoHistoricalEmptyFolders()
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(owned.RootDirectory, "empty-folder-merge"); Directory.CreateDirectory(directory);
        BMSTableEntry source = BMSTableEntry.CreateDummyBMSTableEntry(), destination = BMSTableEntry.CreateDummyBMSTableEntry();
        source.folder = "A"; destination.folder = "B";
        string sourceHash = new('a', 32), destinationHash = new('b', 32);
        var table = new BMSTable
        {
            playlist_id = 7836,
            name = "Historical empty merge",
            Folder_order = ["A", "B"],
            entries = [source, destination,
                new BMSTableEntry { md5 = sourceHash, title = "Old A", folder = "A", is_removed = true },
                new BMSTableEntry { md5 = destinationHash, title = "Old B", folder = "B", is_removed = true }]
        };
        (BMSPlaylist playlist, TestBmsLibrary library, _, PlaylistWorkspaceViewModel workspace) = CreateRootDropStore(databaseScope, directory, table, []);
        try
        {
            await workspace.RenameFolderAsync(table, PlaylistFolderNode.CreateFolder("A"), "B");
            AssertPersistedFolderMutationState(databaseScope, Path.Combine(directory, "song.db"), table, ["B"], ["B"],
                [(BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER, "B"), (sourceHash, "B"), (destinationHash, "B")]);
            Assert.AreEqual(2, table.entries.Count(entry => entry.is_removed));
            Assert.AreEqual(1, table.entries.Count(entry => !entry.is_removed));
        }
        finally
        {
            workspace.CancelDetailBuilds(); await workspace.WaitForDetailBuildIdleAsync(); await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            workspace.Dispose(); playlist.RequestShutdown("empty-folder-merge"); library.RequestShutdown("empty-folder-merge");
        }
    }

    /// <summary>空の通常フォルダから名前なしへの改名で空ノードを作らず、既存の名前なしに実譜面があれば選択します。旧空白名は別所属として維持します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlaylistFolderRename_EmptyDestinationDoesNotTreatWhitespaceAsEmptyMembership(bool hasUnnamed)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-empty-rename-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var dummy = BMSTableEntry.CreateDummyBMSTableEntry();
        dummy.folder = "A";
        var table = new BMSTable
        {
            playlist_id = 7835,
            name = "Empty rename",
            Folder_order = ["A", "   ", "B"],
            entries = [dummy, new BMSTableEntry { md5 = new string('a', 32), title = "Whitespace", folder = "   " },
                new BMSTableEntry { md5 = new string('b', 32), title = "B", folder = "B" }]
        };
        if (hasUnnamed) { table.entries = [.. table.entries, new BMSTableEntry { md5 = new string('c', 32), title = "Unnamed", folder = "" }]; }
        (BMSPlaylist playlist, TestBmsLibrary library, _, PlaylistWorkspaceViewModel workspace) = CreateRootDropStore(databaseScope, directory, table, []);
        try
        {
            workspace.RequestDetailSelection(table, PlaylistFolderNode.CreateFolder("A"));
            await workspace.RenameFolderAsync(table, PlaylistFolderNode.CreateFolder("A"), string.Empty);

            string[] expectedOrder = hasUnnamed ? ["", "   ", "B"] : ["   ", "B"];
            List<(string Hash, string Folder)> expected = [(new string('a', 32), "   "), (new string('b', 32), "B")];
            if (hasUnnamed) { expected.Add((new string('c', 32), "")); }
            AssertPersistedFolderMutationState(databaseScope, Path.Combine(directory, "song.db"), table, expectedOrder, expectedOrder, [.. expected]);
            PlaylistDetailSelection selection = workspace.CapturePlaylistDetailSelection();
            Assert.AreSame(table, selection.Table);
            Assert.AreEqual(hasUnnamed ? PlaylistDetailSelectionScope.Folder : PlaylistDetailSelectionScope.OrdinaryRoot, selection.Scope);
            Assert.AreEqual(hasUnnamed ? "" : null, selection.FolderName);
        }
        finally
        {
            workspace.CancelDetailBuilds();
            await workspace.WaitForDetailBuildIdleAsync();
            await workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
            workspace.Dispose();
            playlist.RequestShutdown("playlist_empty_rename_test");
            library.RequestShutdown("playlist_empty_rename_test");
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }

    /// <summary>呼出し元と同じDB所有者で保存状態の期待結果を確認します。</summary>
    /// <param name="databaseScope">呼出し元と接続・書込み排他を共有するfixtureのDB所有者。</param>
    private static void AssertPersistedFolderMutationState(ApplicationDatabaseScope databaseScope, string songDbPath, BMSTable table,
        string[] expectedStoredOrder, string[] expectedNodeOrder, (string Hash, string Folder)[] expectedEntries)
    {
        CollectionAssert.AreEqual(expectedStoredOrder, table.Folder_order.ToArray());
        CollectionAssert.AreEqual(expectedNodeOrder, table.folder_list.ToArray());
        CollectionAssert.AreEqual(expectedNodeOrder, table.FolderNodes.Where(node => !node.IsSpecial).Select(node => node.FolderName).ToArray());
        CollectionAssert.AreEquivalent(expectedEntries, table.entries.Select(entry => (entry.md5, entry.folder)).ToArray());
        using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
        {
            string savedOrder = db.Table<LR2SongDBExtended.playlist>().Single(item => item.playlist_id == table.playlist_id).folder_order;
            CollectionAssert.AreEqual(expectedStoredOrder, System.Text.Json.JsonSerializer.Deserialize<string[]>(savedOrder)
                ?? throw new AssertFailedException("保存した明示順序がありません。"));
            CollectionAssert.AreEquivalent(expectedEntries, db.Table<LR2SongDBExtended.playlist_entry>()
                .Where(entry => entry.playlist_id == table.playlist_id).Select(entry => (entry.md5, entry.folder)).ToArray());
        }
        var freshStore = new TestBmsPlaylist(databaseScope, songDbPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, uiScheduler: new TestUiScheduler(() => null));
        try
        {
            freshStore.BMSTables = new ObservableCollection<BMSTable>(new PlaylistPersistenceRepository(databaseScope, songDbPath).LoadPlaylistHeaders());
            BMSTable fresh = freshStore.BMSTables.Single(item => item.playlist_id == table.playlist_id);
            Assert.AreNotSame(table, fresh);
            Assert.IsFalse(fresh.ArePlaylistEntriesLoaded);
            freshStore.EnsurePlaylistEntriesLoaded(fresh, "folder_mutation_readback");
            CollectionAssert.AreEqual(expectedStoredOrder, fresh.Folder_order.ToArray());
            CollectionAssert.AreEqual(expectedNodeOrder, fresh.folder_list.ToArray());
            CollectionAssert.AreEqual(expectedNodeOrder, fresh.FolderNodes.Where(node => !node.IsSpecial).Select(node => node.FolderName).ToArray());
            CollectionAssert.AreEquivalent(expectedEntries, fresh.entries.Select(entry => (entry.md5, entry.folder)).ToArray());
            using LR2SongDBExtended afterRead = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            CollectionAssert.AreEqual(expectedStoredOrder, System.Text.Json.JsonSerializer.Deserialize<string[]>(
                afterRead.Table<LR2SongDBExtended.playlist>().Single(item => item.playlist_id == table.playlist_id).folder_order)
                ?? throw new AssertFailedException("読込み後の明示順序がありません。"));
        }
        finally { freshStore.RequestShutdown("playlist_folder_mutation_readback_test"); }
    }

    /// <summary>呼出し元と同じDB所有者でテスト対象と保存入力を準備します。</summary>
    /// <param name="databaseScope">呼出し元と接続・書込み排他を共有するfixtureのDB所有者。</param>
    private static (BMSPlaylist Playlist, TestBmsLibrary Library, BMSTable Table, PlaylistWorkspaceViewModel Workspace,
        ChartFile ChartA, ChartFile ChartB, ChartFile ChartC) CreateRootDropWorkingSetFixture(ApplicationDatabaseScope databaseScope,
        string tempDirectory,
        int playlistId)
    {
        string directoryA = Path.Combine(tempDirectory, "directory-a");
        string directoryB = Path.Combine(tempDirectory, "directory-b");
        string directoryC = Path.Combine(tempDirectory, "directory-c");
        ChartFile chartAFile = CreatePlaylistDropBmsFile(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            "Zeta",
            Path.Combine(directoryA, "zeta.bms"));
        ChartFile chartBFile = CreatePlaylistDropBmsFile(
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            "Alpha",
            Path.Combine(directoryB, "alpha.bms"));
        ChartFile chartCFile = CreatePlaylistDropBmsFile(
            "cccccccccccccccccccccccccccccccc",
            "Gamma",
            Path.Combine(directoryC, "gamma.bms"));
        ChartFile packageAnchorA = CreatePlaylistDropBmsFile(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            "Package anchor A",
            Path.Combine(directoryC, "package-anchor-a.bms"));
        ChartFile packageAnchorB = CreatePlaylistDropBmsFile(
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            "Package anchor B",
            Path.Combine(directoryC, "package-anchor-b.bms"));
        BMSTable table = new()
        {
            playlist_id = playlistId,
            name = "Root drop",
            symbol = "ROOT-DROP-" + playlistId,
            Output_dir = "RootDrop" + playlistId,
            entry_type = LR2SongDBExtended.playlist.EntryUnitType.Folder,
            is_root_folder = true,
            Folder_order = []
        };
        (BMSPlaylist playlist, TestBmsLibrary library, BMSTable activeTable, PlaylistWorkspaceViewModel workspace) =
            CreateRootDropStore(databaseScope, tempDirectory, table, [chartAFile, chartBFile, chartCFile, packageAnchorA, packageAnchorB]);
        return (
            playlist,
            library,
            activeTable,
            workspace,
            (chartAFile),
            (chartBFile),
            (chartCFile));
    }

    /// <summary>呼出し元と同じDB所有者でテスト対象と保存入力を準備します。</summary>
    /// <param name="databaseScope">呼出し元と接続・書込み排他を共有するfixtureのDB所有者。</param>
    private static (BMSPlaylist Playlist, TestBmsLibrary Library, BMSTable Table, PlaylistWorkspaceViewModel Workspace) CreateRootDropStore(ApplicationDatabaseScope databaseScope,
        string tempDirectory,
        BMSTable table,
        IEnumerable<ChartFile> libraryFiles,
        IUiDialogService? playlistWorkspaceDialogService = null)
    {
        string songDbPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, tempDirectory);
        PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
        BMSPlaylist playlist = new TestBmsPlaylist(databaseScope, songDbPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot(), null, uiScheduler: new TestUiScheduler(() => null))
        {
            BMSTables = new ObservableCollection<BMSTable>([table])
        };
        // 局所ドロップの前提となる既存所属をDBにも用意し、未変更行を全表保存で補わせません。
        playlist.CommitBMSTableWithEntriesToDB(table);
        TestBmsLibrary library = new(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null))
        {
            BmsCharts = [.. libraryFiles ?? []]
        };
        PlaylistWorkspaceViewModel workspace = BmsPlaylistTestSupport.CreatePlaylistWorkspace(
            playlist,
            library,
            () => new CustomFolderOutputSettingsSnapshot(), playlistWorkspaceDialogService: playlistWorkspaceDialogService);
        return (playlist, library, table, workspace);
    }

    private static ChartFile CreatePlaylistDropBmsFile(string md5, string title, string path)
    {
        string[] values = CreateSongTableRow(md5, path);
        values[1] = title;
        return ChartSongStorageMapping.FromBmsRow(ChartSongStorageMapping.FromRawSongValues(values));
    }

    /// <summary>呼出し元と同じDB所有者で保存状態の期待結果を確認します。</summary>
    /// <param name="databaseScope">呼出し元と接続・書込み排他を共有するfixtureのDB所有者。</param>
    private static void AssertPersistedRootDropEntries(ApplicationDatabaseScope databaseScope,
        string songDbPath,
        int playlistId,
        IReadOnlyList<string> expectedEntries)
    {
        using LR2SongDBExtended database = databaseScope.OpenSongWrite(songDbPath);
        string[] persistedEntries = [.. database.Table<LR2SongDBExtended.playlist_entry>()
            .Where(entry => entry.playlist_id == playlistId && !entry.is_removed)
            .Select(entry => entry.md5 + "|" + entry.folder)
            .OrderBy(value => value, StringComparer.Ordinal)];
        CollectionAssert.AreEqual(expectedEntries.ToArray(), persistedEntries);
    }

    private static void AssertJsonExportSourceUrls(SerializationObservedTable table, Uri? dataUrl)
    {
        Assert.AreEqual(dataUrl, table.Data_url, "シリアライズ中も終端後も正本Data_urlを保持します。");
        Assert.AreEqual(new Uri("https://example.test/export-header.json"), table.Header_url);
        Assert.AreEqual(new Uri("https://example.test/export-page/"), table.Page_url);
    }

    private static SerializationObservedTable CreateJsonExportTable() => new()
    {
        name = "Export",
        symbol = "EX",
        Header_url = new Uri("https://example.test/export-header.json"),
        Page_url = new Uri("https://example.test/export-page/"),
        Folder_order = [],
        entries = [new BMSTableEntry { md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", title = "Export chart", folder = "12", level = 12 }]
    };

    private static void AssertExportedJsonDataReference(string headerPath, string dataPath, bool absoluteFileReference)
    {
        var header = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(headerPath));
        string dataReference = (string?)header["data_url"] ?? throw new AssertFailedException("data_urlを出力します。");
        Assert.IsFalse(string.IsNullOrEmpty(dataReference));
        var referenceUri = new Uri(dataReference, UriKind.RelativeOrAbsolute);
        Assert.AreEqual(absoluteFileReference, referenceUri.IsAbsoluteUri);
        if (absoluteFileReference)
        {
            Assert.IsTrue(dataReference.StartsWith("file:", StringComparison.OrdinalIgnoreCase),
                "rawドライブパスをfile URIの代わりに出力しません。");
            Assert.IsTrue(referenceUri.IsFile);
        }

        // 文書のcanonical file URIを基準にし、implicit-file baseの%二重escapeをoracleへ持ち込みません。
        var headerDocumentUri = new Uri(new Uri(Path.GetFullPath(headerPath)).AbsoluteUri);
        var resolvedDataUri = new Uri(headerDocumentUri, referenceUri);
        Assert.IsTrue(resolvedDataUri.IsAbsoluteUri);
        Assert.IsTrue(resolvedDataUri.IsFile);
        Assert.IsTrue(StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(dataPath), resolvedDataUri.LocalPath),
            "出力参照は選択したdata完全パスへ解決します。");
        var data = Newtonsoft.Json.Linq.JArray.Parse(File.ReadAllText(resolvedDataUri.LocalPath));
        Assert.AreEqual("Export", (string?)header["name"]);
        Assert.AreEqual("EX", (string?)header["symbol"]);
        Assert.AreEqual(1, data.Count);
        Assert.AreEqual("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", (string?)data[0]["md5"]);
        Assert.AreEqual("Export chart", (string?)data[0]["title"]);
        Assert.AreEqual("12", (string?)data[0]["level"]);
    }

    private sealed class SerializationObservedTable : BMSTable
    {
        internal Action? DataUrlReadObserver { get; set; }

        public override string data_url
        {
            get { DataUrlReadObserver?.Invoke(); return base.data_url; }
            set { base.data_url = value; }
        }
    }

}
