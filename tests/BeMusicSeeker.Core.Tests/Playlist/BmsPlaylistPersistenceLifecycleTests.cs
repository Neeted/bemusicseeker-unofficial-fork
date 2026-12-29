using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Util.Extensions;
using static BeMusicSeeker.TestSupport.Components.BmsPlaylistTestSupport;
using static BeMusicSeeker.TestSupport.Components.PlaylistTestFixture;

namespace BeMusicSeeker.Tests;


/// <summary>実SQLiteの保存・復元と、それを所有するplaylist/workspaceの通知・受付・必須準備を検証します。</summary>
/// <remarks>DBと出力の確定順は実SQLiteと必要なファイルで観測し、treeの実VM接続だけ共有UI構成を使います。画面操作は上位WPFケースが分担します。</remarks>
[TestClass]
public sealed class BmsPlaylistPersistenceLifecycleTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>実SQL保存→別状態の出力→復元を通し、追加・改名・空集合・ID再利用・別表の旧path再利用・旧親新子・旧ROOTの通常/追加先化・種類一部/全無効で旧ファイルと行だけを整理します。追加代表は同じlibraryの実差分再読込みでも再発見されないことを確認します。</summary>
    [TestMethod]
    [DataRow("append")]
    [DataRow("rename")]
    [DataRow("empty")]
    [DataRow("id-reuse")]
    [DataRow("path-reuse")]
    [DataRow("child")]
    [DataRow("root-normal")]
    [DataRow("root-additional")]
    [DataRow("partial-disabled")]
    [DataRow("all-disabled")]
    public async Task PlaylistRestore_CleansPreviousLocationsAndProtectsCurrentPlacement(string scenario)
    {
        await using var fixture = new PlaylistRestoreOutputFixture();
        LR2SongDBExtended.playlist.CustomFolderType all = LR2SongDBExtended.playlist.CustomFolderType.AllFolders;
        LR2SongDBExtended.playlist.CustomFolderType both = all & ~LR2SongDBExtended.playlist.CustomFolderType.UserFolder & ~LR2SongDBExtended.playlist.CustomFolderType.AllSongsFolder;
        BMSTable[] saved = scenario switch
        {
            "empty" => [],
            "path-reuse" => [PlaylistRestoreOutputFixture.Table(2, "Shared")],
            "child" => [PlaylistRestoreOutputFixture.Table(1, Path.Combine("Parent", "Child"))],
            "root-additional" => [PlaylistRestoreOutputFixture.Table(1, "A", baseName: "Additional")],
            "all-disabled" => [PlaylistRestoreOutputFixture.Table(1, "A", ignored: all)],
            _ => [PlaylistRestoreOutputFixture.Table(1, "A")]
        };
        BMSTable[] current = scenario switch
        {
            "append" => [PlaylistRestoreOutputFixture.Table(1, "A", "Changed"), PlaylistRestoreOutputFixture.Table(2, "B", "Added")],
            "path-reuse" => [PlaylistRestoreOutputFixture.Table(1, "Shared", "Other owner"), PlaylistRestoreOutputFixture.Table(2, "Retired", "Changed")],
            "child" => [PlaylistRestoreOutputFixture.Table(1, "Parent", "Changed")],
            "root-normal" or "root-additional" => [PlaylistRestoreOutputFixture.Table(1, "A", "Changed", root: true)],
            "partial-disabled" or "all-disabled" => [PlaylistRestoreOutputFixture.Table(1, "A", "Changed", ignored: both)],
            _ => [PlaylistRestoreOutputFixture.Table(1, "B", "Changed")]
        };
        string[] scopes = saved.Concat(current).Select(fixture.OutputDirectory).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        fixture.PersistAndOutput(saved);
        string dump = fixture.Playlist.GetPlaylistDump();
        string[] savedLayout = fixture.CaptureFolderLayout(scopes);
        if (scenario == "id-reuse") { current[0].entries.Single().md5 = new string('b', 32); }
        fixture.PersistAndOutput(current);
        // 実ファイルが既に消えた残存行も、同じ配置の期待集合から除かれることを確認します。
        using (LR2SongDBExtended stale = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb))
        { stale.InsertOrReplace(new LR2SongDB.folder { path = Path.Combine(fixture.OutputDirectory(current[0]), "db-only.lr2folder"), title = "DB-only stale" }); }
        string[] oldFiles = current.SelectMany(table => Directory.GetFiles(fixture.OutputDirectory(table), "*.lr2folder", SearchOption.AllDirectories)).ToArray();
        string? ordinary = scenario is "partial-disabled" or "all-disabled" ? Path.Combine(fixture.OutputDirectory(current[0]), "keep.txt") : null;
        if (ordinary != null) { File.WriteAllText(ordinary, "same-location ordinary file"); }

        await fixture.Playlist.RestorePlaylistDumpAsync(dump);

        // 新readerや起動時補正を行う前に判定し、後続の補正で旧残存を隠しません。
        fixture.AssertCurrentOutput(saved);
        CollectionAssert.AreEquivalent(savedLayout, fixture.CaptureFolderLayout(scopes), "旧ROOT行・不要旧dir行を除き、新子への祖先行を保全します。");
        foreach (string oldFile in oldFiles.Where(file => !saved.Any(table =>
            file.StartsWith(fixture.OutputDirectory(table) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
        { Assert.IsFalse(File.Exists(oldFile), oldFile); }
        using (LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb))
        {
            foreach (BMSTable retired in current.Where(table => !saved.Any(target => fixture.OutputDirectory(target) == fixture.OutputDirectory(table)
                || fixture.OutputDirectory(target).StartsWith(fixture.OutputDirectory(table) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
            {
                string retiredPath = fixture.OutputDirectory(retired).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                Assert.IsFalse(db.Table<LR2SongDB.folder>().Any(row => string.Equals(row.path.TrimEnd(Path.DirectorySeparatorChar),
                    retiredPath.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                    || row.path.StartsWith(retiredPath, StringComparison.OrdinalIgnoreCase)), retiredPath);
            }
        }
        if (ordinary != null) { Assert.AreEqual("same-location ordinary file", File.ReadAllText(ordinary)); }
        await fixture.Playlist.StartupReadiness.WaitForRequiredPlaylistReadinessAsync();
        Assert.IsTrue(fixture.Playlist.CanEnterPlaylistMutation);
        if (scenario == "append")
        {
            fixture.Library.ReloadFileDiff();
            Assert.AreEqual(
                string.Format(BeMusicSeeker.Properties.Resources.Warn_EverythingFallbackScanUsed, "everything_rejected_by_test"),
                fixture.LibraryDialogs.PostedMessages.Single().MessageBoxText,
                "走査を見送らず管理側の走査へ切り替えた警告だけを、待たない投函で宣言した窓口へ依頼する。");
            Assert.IsTrue(File.Exists(Path.Combine(fixture.OutputDirectory(saved[0]), "0000.lr2folder")));
            Assert.IsFalse(Directory.Exists(fixture.OutputDirectory(current[1])));
            using LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb);
            string removedPrefix = fixture.OutputDirectory(current[1]) + Path.DirectorySeparatorChar;
            Assert.IsFalse(db.Table<LR2SongDB.folder>().Any(row => row.path.StartsWith(removedPrefix, StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>standaloneの実SQL保存・復元は、LR2で既に作られた全ファイルのbytes/mtimeと全folder行を一切変更しません。</summary>
    [TestMethod]
    public async Task PlaylistRestore_StandalonePreservesExistingFilesAndFolderRows()
    {
        await using var fixture = new PlaylistRestoreOutputFixture();
        fixture.PersistAndOutput(PlaylistRestoreOutputFixture.Table(1, "A"));
        string dump = fixture.Playlist.GetPlaylistDump();
        LR2SongDBExtended.playlist.CustomFolderType both = LR2SongDBExtended.playlist.CustomFolderType.AllFolders
            & ~LR2SongDBExtended.playlist.CustomFolderType.UserFolder & ~LR2SongDBExtended.playlist.CustomFolderType.AllSongsFolder;
        fixture.PersistAndOutput(PlaylistRestoreOutputFixture.Table(1, "A", "Changed", ignored: both),
            PlaylistRestoreOutputFixture.Table(2, "B", "Added", root: true));
        fixture.Settings.OperationModeLR2DB = false;
        string[] files = Directory.GetFiles(fixture.DirectoryPath, "*.lr2folder", SearchOption.AllDirectories);
        Dictionary<string, byte[]> bytes = files.ToDictionary(path => path, File.ReadAllBytes);
        Dictionary<string, DateTime> times = files.ToDictionary(path => path, File.GetLastWriteTimeUtc);
        string[] BeforeRows()
        {
            using LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb);
            return db.Query<LR2SongDB.folder>("SELECT * FROM folder ORDER BY path;")
                .Select(Newtonsoft.Json.JsonConvert.SerializeObject).ToArray();
        }
        string[] rows = BeforeRows();

        _ = fixture.Playlist.GetPlaylistDump();
        await fixture.Playlist.RestorePlaylistDumpAsync(dump);

        CollectionAssert.AreEquivalent(files, Directory.GetFiles(fixture.DirectoryPath, "*.lr2folder", SearchOption.AllDirectories));
        foreach (string file in files)
        {
            CollectionAssert.AreEqual(bytes[file], File.ReadAllBytes(file));
            Assert.AreEqual(times[file], File.GetLastWriteTimeUtc(file));
        }
        CollectionAssert.AreEqual(rows, BeforeRows());
        Assert.AreEqual("A", fixture.Playlist.BMSTables.Single().Output_dir);
    }
    /// <summary>実DB保存境界で全件/一部失効の厳格保存を拒否し、一部だけの保存を防ぎます。入力空と非厳格の現行対象だけ保存する互換契約も同じDBで確認します。</summary>
    [TestMethod]
    public async Task CommitHeaders_CurrentTargetRequirementRejectsAllAndPartialRetirementButAllowsEmpty()
    {
        await using var fixture = new PlaylistPrefixCommitTestFixture(modelUiScheduler: new TestUiScheduler(() => null));
        var active = new BMSTable { playlist_id = 7493, name = "Before", entries = [] };
        fixture.Playlist.BMSTables.Add(active);
        fixture.Playlist.CommitBMSTableHeadersToDB([active]);
        fixture.Playlist.BMSTables.Remove(fixture.Table);
        active.name = "After";
        Assert.ThrowsExactly<InvalidOperationException>(() => fixture.Playlist.CommitBMSTableHeadersToDB([fixture.Table]));
        Assert.ThrowsExactly<InvalidOperationException>(() => fixture.Playlist.CommitBMSTableHeadersToDB([active, fixture.Table]));
        Assert.AreEqual(0, fixture.Playlist.CommitBMSTableHeadersToDB([]).Count);
        Assert.IsTrue(fixture.Playlist.CanEnterPlaylistMutation);
        using (LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb))
        {
            Assert.AreEqual("Before", db.ExecuteScalar<string>("SELECT name FROM playlist WHERE playlist_id = ?", active.playlist_id));
        }
        Assert.AreEqual(0, fixture.Playlist.CommitBMSTableHeadersToDB([fixture.Table], requireCurrentTarget: false).Count);
        Assert.AreEqual(1, fixture.Playlist.CommitBMSTableHeadersToDB([active, fixture.Table], requireCurrentTarget: false).Count);
        using LR2SongDBExtended verify = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb);
        Assert.AreEqual("After", verify.ExecuteScalar<string>("SELECT name FROM playlist WHERE playlist_id = ?", active.playlist_id));
        Assert.AreEqual("Prefix", verify.ExecuteScalar<string>("SELECT name FROM playlist WHERE playlist_id = ?", fixture.Table.playlist_id));
    }

    private readonly BeMusicSeeker.Properties.Settings testSettings = TestSettingsFactory.CreateIsolatedSettings();

    /// <summary>出力状態の設定・ハッシュ・更新時刻を実SQLiteへ保存して再取得し、指定表の削除まで確認して保存項目の欠落や残存を検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void PlaylistPersistenceRepository_CustomFolderOutputStatusRoundTripsAndDeletes()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            var repository = new PlaylistPersistenceRepository(databaseScope, songDbPath);
            var expected = new CustomFolderOutputStatusRow
            {
                PlaylistId = 7101,
                OutputDirectory = "C:\\CustomFolder\\Table",
                IsRootFolder = 1,
                IgnoreFolderOutput = 4,
                EntryType = 2,
                FolderSortKey = 3,
                FolderSortAscending = 0,
                EnableUnsent = 1,
                HeaderSha256 = "header",
                DataSha256 = "data",
                LastUpdateTicks = 123456789L,
                PhysicalMtimeSignature = "mtime"
            };

            repository.PersistCustomFolderOutputStatusRows([expected]);

            CustomFolderOutputStatusRow actual = repository.ReadCustomFolderOutputStatusRows().Single().Value;
            Assert.AreEqual(expected.PlaylistId, actual.PlaylistId);
            Assert.AreEqual(expected.OutputDirectory, actual.OutputDirectory);
            Assert.AreEqual(expected.IsRootFolder, actual.IsRootFolder);
            Assert.AreEqual(expected.IgnoreFolderOutput, actual.IgnoreFolderOutput);
            Assert.AreEqual(expected.EntryType, actual.EntryType);
            Assert.AreEqual(expected.FolderSortKey, actual.FolderSortKey);
            Assert.AreEqual(expected.FolderSortAscending, actual.FolderSortAscending);
            Assert.AreEqual(expected.EnableUnsent, actual.EnableUnsent);
            Assert.AreEqual(expected.HeaderSha256, actual.HeaderSha256);
            Assert.AreEqual(expected.DataSha256, actual.DataSha256);
            Assert.AreEqual(expected.LastUpdateTicks, actual.LastUpdateTicks);
            Assert.AreEqual(expected.PhysicalMtimeSignature, actual.PhysicalMtimeSignature);

            repository.DeleteCustomFolderOutputStatus(expected.PlaylistId);
            Assert.AreEqual(0, repository.ReadCustomFolderOutputStatusRows().Count);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>旧保存mask 0x7FEを実SQLiteへ保存してスキーマ準備を再適用し、読戻しでも保存値を改変しないことを確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void EnsureSchema_PreservesLegacyCustomFolderOutputMask()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            const int playlistId = 6101;
            const int legacyMask = 0x7FE;
            using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(songDbPath))
            {
                setup.InsertOrReplace(new BMSTable
                {
                    playlist_id = playlistId,
                    name = "LegacyMask",
                    symbol = "LM",
                    ignore_folder_output = (LR2SongDBExtended.playlist.CustomFolderType)legacyMask
                }, typeof(LR2SongDBExtended.playlist));
            }

            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);

            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(
                legacyMask,
                verify.ExecuteScalar<int>("SELECT ignore_folder_output FROM playlist WHERE playlist_id = ?;", playlistId));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>フォルダ名変更・作成・削除、行削除、dropを実DB triggerで失敗させ、表示中の参照と保存内容を復元して次の保存を受理することを確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void PlaylistLocalMutation_DatabaseFailureRestoresLiveStateAndAllowsFollowingSave()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] mutationKinds = ["rename-folder", "create-folder", "remove-folder", "remove-entry", "drop"];
        foreach (string mutationKind in mutationKinds)
        {
            string tempDirectory = Path.Combine(
                migrationWorkspace.RootDirectory,
                "BmsPlaylistUpdateTests",
                "mutation-failure-" + mutationKind + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            try
            {
                string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
                PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
                const int playlistId = 9071;
                BMSTableEntry targetEntry = CreateEntry(
                    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                    "Original");
                targetEntry.playlist_id = playlistId;
                targetEntry.title = "Target before failure";
                BMSTableEntry retainedEntry = CreateEntry(
                    "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                    "Keep");
                retainedEntry.playlist_id = playlistId;
                retainedEntry.title = "Retained before failure";
                BMSTable table = new()
                {
                    playlist_id = playlistId,
                    name = "Mutation failure target",
                    symbol = "MF",
                    last_update = new DateTime(2026, 9, 9, 12, 0, 0, DateTimeKind.Local),
                    entries = [targetEntry, retainedEntry]
                };
                table.Folder_order = ["Original", "Keep"];
                using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(songDbPath))
                {
                    setup.InsertOrReplace(table, typeof(LR2SongDBExtended.playlist));
                    setup.InsertOrReplace(targetEntry, typeof(LR2SongDBExtended.playlist_entry));
                    setup.InsertOrReplace(retainedEntry, typeof(LR2SongDBExtended.playlist_entry));
                }

                var playlist = new TestBmsPlaylist(databaseScope, songDbPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot { EnableBeatorajaBmtOutput = false }, () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope,
                        songDbPath,
                        CustomFolderOutputPhysicalSurface.Empty), settings: testSettings, uiScheduler: new TestUiScheduler(() => null))
                {
                    BMSTables = new ObservableCollection<BMSTable>([table])
                };

                int initialRevision = table.PlaylistEntriesRevision;
                DateTime initialLastUpdate = table.last_update;
                string[] initialFolderOrder = [.. table.Folder_order];
                string[] initialEntryFolders = [targetEntry.folder, retainedEntry.folder];
                const string triggerName = "playlist_mutation_test_write_failure";
                using (LR2SongDBExtended failDatabaseWrite = databaseScope.OpenSongWrite(songDbPath))
                {
                    failDatabaseWrite.Execute(
                        "CREATE TRIGGER " + triggerName + " "
                        + "BEFORE INSERT ON playlist WHEN NEW.playlist_id = 9071 "
                        + "BEGIN SELECT RAISE(ABORT, 'playlist mutation DB write failure'); END;");
                }

                Exception? failure = null;
                try
                {
                    ApplyMutationForFailureCase(
                        playlist,
                        table,
                        targetEntry,
                        mutationKind,
                        "FailedFolder");
                }
                catch (Exception exception)
                {
                    failure = exception;
                }

                Assert.IsNotNull(failure, mutationKind);
                StringAssert.Contains(failure!.ToString(), "playlist mutation DB write failure", mutationKind);
                Assert.AreEqual(initialRevision, table.PlaylistEntriesRevision, mutationKind);
                Assert.AreEqual(initialLastUpdate, table.last_update, mutationKind);
                CollectionAssert.AreEqual(initialFolderOrder, table.Folder_order.ToArray(), mutationKind);
                CollectionAssert.AreEqual(
                    new BMSTableEntry[] { targetEntry, retainedEntry },
                    table.entries.ToArray(),
                    mutationKind);
                Assert.AreSame(table, targetEntry.parent, mutationKind);
                Assert.AreSame(table, retainedEntry.parent, mutationKind);
                CollectionAssert.AreEqual(initialEntryFolders, new[] { targetEntry.folder, retainedEntry.folder }, mutationKind);
                Assert.AreEqual("Target before failure", targetEntry.title, mutationKind);
                Assert.AreEqual("Retained before failure", retainedEntry.title, mutationKind);

                using (LR2SongDBExtended verifyFailedWrite = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                {
                    BMSTable persistedTable = verifyFailedWrite.Table<BMSTable>()
                        .Single(item => item.playlist_id == playlistId);
                    Assert.AreEqual("Mutation failure target", persistedTable.name, mutationKind);
                    CollectionAssert.AreEqual(initialFolderOrder, persistedTable.Folder_order.ToArray(), mutationKind);
                    List<BMSTableEntry> persistedEntries = [.. verifyFailedWrite.Table<BMSTableEntry>()
                        .Where(item => item.playlist_id == playlistId && !item.is_removed)
                        .OrderBy(item => item.md5, StringComparer.Ordinal)];
                    CollectionAssert.AreEqual(
                        new[] { targetEntry.md5, retainedEntry.md5 },
                        persistedEntries.Select(item => item.md5).ToArray(),
                        mutationKind);
                    Assert.IsTrue(persistedEntries.All(item =>
                        item.title is "Target before failure" or "Retained before failure"), mutationKind);
                }

                using (LR2SongDBExtended removeFailureTrigger = databaseScope.OpenSongWrite(songDbPath))
                {
                    removeFailureTrigger.Execute("DROP TRIGGER " + triggerName + ";");
                }

                ApplyMutationAfterFailure(playlist, table, targetEntry, mutationKind, "AfterFailure");

                using (LR2SongDBExtended verifyFollowingWrite = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                {
                    BMSTable persistedTable = verifyFollowingWrite.Table<BMSTable>()
                        .Single(item => item.playlist_id == playlistId);
                    List<BMSTableEntry> persistedEntries = [.. verifyFollowingWrite.Table<BMSTableEntry>()
                        .Where(item => item.playlist_id == playlistId && !item.is_removed)];
                    AssertFollowingMutationState(
                        persistedTable,
                        persistedEntries,
                        targetEntry,
                        mutationKind);
                }
            }
            finally
            {
                if (Directory.Exists(tempDirectory))
                {
                    Directory.Delete(tempDirectory, recursive: true);
                }
            }
        }
    }

    private static void ApplyMutationForFailureCase(
        BMSPlaylist playlist,
        BMSTable table,
        BMSTableEntry targetEntry,
        string mutationKind,
        string folderName)
    {
        switch (mutationKind)
        {
            case "rename-folder":
                playlist.RenameFolderBMSTable(table, "Original", folderName);
                return;
            case "create-folder":
                playlist.CreateNewFolderBMSTable(table, folderName);
                return;
            case "remove-folder":
                playlist.RemoveFolderBMSTable(table, "Original");
                return;
            case "remove-entry":
                playlist.RemoveEntriesBMSTable([targetEntry], table);
                return;
            case "drop":
                BMSTableEntry droppedEntry = CreateEntry(
                    "cccccccccccccccccccccccccccccccc",
                    folderName);
                droppedEntry.playlist_id = table.playlist_id;
                PlaylistDropMutationResult result = playlist.ApplyPlaylistDropMutation(
                    table,
                    "PlaylistLocalMutation_DatabaseFailure",
                    folderName,
                    [],
                    [droppedEntry],
                    []);
                Assert.IsTrue(result.Applied);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutationKind), mutationKind, null);
        }
    }

    private static void ApplyMutationAfterFailure(
        BMSPlaylist playlist,
        BMSTable table,
        BMSTableEntry targetEntry,
        string mutationKind,
        string folderName)
    {
        switch (mutationKind)
        {
            case "rename-folder":
                playlist.RenameFolderBMSTable(table, "Original", folderName);
                return;
            case "create-folder":
                playlist.CreateNewFolderBMSTable(table, folderName);
                return;
            case "remove-folder":
                playlist.RemoveFolderBMSTable(table, "Original");
                return;
            case "remove-entry":
                playlist.RemoveEntriesBMSTable([targetEntry], table);
                return;
            case "drop":
                BMSTableEntry droppedEntry = CreateEntry(
                    "dddddddddddddddddddddddddddddddd",
                    folderName);
                droppedEntry.playlist_id = table.playlist_id;
                PlaylistDropMutationResult result = playlist.ApplyPlaylistDropMutation(
                    table,
                    "PlaylistLocalMutation_FollowingSave",
                    folderName,
                    [],
                    [droppedEntry],
                    []);
                Assert.IsTrue(result.Applied);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutationKind), mutationKind, null);
        }
    }

    private static void AssertFollowingMutationState(
        BMSTable persistedTable,
        IReadOnlyList<BMSTableEntry> persistedEntries,
        BMSTableEntry targetEntry,
        string mutationKind)
    {
        switch (mutationKind)
        {
            case "rename-folder":
                CollectionAssert.Contains(persistedTable.Folder_order.ToArray(), "AfterFailure", mutationKind);
                Assert.IsTrue(persistedEntries.Any(entry => entry.md5 == targetEntry.md5 && entry.folder == "AfterFailure"), mutationKind);
                Assert.IsFalse(persistedEntries.Any(entry => entry.folder == "FailedFolder"), mutationKind);
                return;
            case "create-folder":
                Assert.IsTrue(
                    persistedEntries.Any(entry =>
                        entry.md5 == "00000000000000000000000000000000"
                        && entry.folder == "AfterFailure"),
                    mutationKind);
                Assert.IsFalse(persistedEntries.Any(entry => entry.folder == "FailedFolder"), mutationKind);
                return;
            case "remove-folder":
                CollectionAssert.DoesNotContain(persistedTable.Folder_order.ToArray(), "Original", mutationKind);
                Assert.IsTrue(persistedEntries.Any(entry => entry.md5 == targetEntry.md5 && string.IsNullOrEmpty(entry.folder)), mutationKind);
                return;
            case "remove-entry":
                Assert.IsFalse(persistedEntries.Any(entry => entry.md5 == targetEntry.md5), mutationKind);
                Assert.IsTrue(persistedEntries.Any(entry => entry.md5 == "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"), mutationKind);
                return;
            case "drop":
                Assert.IsTrue(persistedEntries.Any(entry => entry.md5 == "dddddddddddddddddddddddddddddddd" && entry.folder == "AfterFailure"), mutationKind);
                Assert.IsFalse(persistedEntries.Any(entry => entry.md5 == "cccccccccccccccccccccccccccccccc"), mutationKind);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutationKind), mutationKind, null);
        }
    }

    /// <summary>表示中の表へフォルダ変更と行削除を行い、選択の追従と詳細再読込を公開して変更を古い表示へ取り残す誤りを検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task PlaylistWorkspaceMutation_ReportsDetailContentChangeForCurrentTable()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            BMSTable table = new()
            {
                playlist_id = 9012,
                name = "WorkspaceMutation",
                symbol = "WM",
                entries = [CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Mutation")]
            };
            BMSTableEntry entry = table.entries.Single();
            entry.folder = "Mutation";
            entry.parent = table;
            using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(songDbPath))
            {
                setup.InsertOrReplace(table, typeof(LR2SongDBExtended.playlist));
                setup.InsertOrReplace(entry, typeof(LR2SongDBExtended.playlist_entry));
            }
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings)
            {
                BMSTables = new ObservableCollection<BMSTable>([table])
            };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings);
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService
            {
                ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
            };
            var workspace = new PlaylistWorkspaceViewModel(
                action => action(),
                new MainChartListViewModel(action => action()),
                new PlaylistDetailBuildState(),
                new PlaylistDetailViewState(),
                _ => { },
                _ => { },
                () => new CustomFolderOutputSettingsSnapshot(),
                PlaylistWorkspaceFixturePorts.CreateUrlAcquisitionWorkflow(),
                PlaylistWorkspaceFixturePorts.CreateExternalPackageLookupService(),
                PlaylistWorkspaceFixturePorts.UrlAcquisitionOptionsProvider,
            PlaylistWorkspaceFixturePorts.PlaylistUrlInstallSink,
            PlaylistWorkspaceFixturePorts.PlaylistUrlBrowserOpenSink,
                PlaylistWorkspaceFixturePorts.ExternalPlaylistImportWarningLog,
                PlaylistWorkspaceFixturePorts.ExternalPlaylistImportInfoLog,
                PlaylistWorkspaceFixturePorts.BeatorajaTableUrlImportWarningLog,
                PlaylistWorkspaceFixturePorts.BeatorajaTableUrlImportInfoLog,
                PlaylistWorkspaceFixturePorts.PlaylistSummaryColumnSettingsStore,
                PlaylistWorkspaceFixturePorts.PlaylistSummaryBmtSortCoordinator,
                PlaylistWorkspaceFixturePorts.KeywordSearchHistorySettingsStore,
                PlaylistWorkspaceFixturePorts.KeywordSearchFavoritesSettingsStore,
                () => playlist,
                PlaylistWorkspaceFixturePorts.PlaylistPropertySaveService,
                () => library,
                () => null!,
                _ => { },
                new ObservableCollection<BMSTable>(),
                (_, _) => false,
                () => true,
                () => MainViewUpdateMode.FolderFilterSelected,
                () => Task.CompletedTask,
                () => false,
                () => { },
                _ => { },
                (exception, message) => { }, (_, _) => false, (_, _) => false, PlaylistWorkspaceFixturePorts.PlaylistRestoreUiApplyScheduler, PlaylistWorkspaceFixturePorts.PlaylistRestoreUiThreadCheck, dialogs);
            workspace.RequestDetailSelection(table, PlaylistFolderNode.CreateFolder("Mutation"));
            workspace.IsPlaylistDetailViewActive = true;

            int detailReloadCount = 0;
            workspace.PlaylistDetailReloadRefreshRequested += (_, _) => detailReloadCount++;



            await workspace.RenameFolderAsync(table, PlaylistFolderNode.CreateFolder("Mutation"), "Renamed");
            Assert.AreEqual("Renamed", workspace.CapturePlaylistDetailSelection()!.FolderName);
            await workspace.CreateFolderAsync(table);
            await workspace.PlaylistRemovalWorkflow.RemoveFolderAsync(table, PlaylistFolderNode.CreateFolder("Renamed"));
            Assert.AreEqual(string.Empty, workspace.CapturePlaylistDetailSelection()!.FolderName);
            await workspace.DeleteSelectedEntriesAsync([
                new PlaylistDetailSourceRow(entry, resolvedChart: null)]);

            Assert.AreEqual(4, detailReloadCount);

        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>異なる二表の選択行を一度に削除し、両方の実DBとモデルへの反映と一回の変更通知を確認して片方だけの保存や通知の分裂を検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task PlaylistWorkspaceDeleteSelectedEntries_GroupsRowsByParentAndPersistsEachTable()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            BMSTable firstTable = new()
            {
                playlist_id = 9013,
                name = "First delete group",
                entries = [CreateEntry("11111111111111111111111111111111", "First")]
            };
            BMSTable secondTable = new()
            {
                playlist_id = 9014,
                name = "Second delete group",
                entries = [CreateEntry("22222222222222222222222222222222", "Second")]
            };
            BMSTableEntry firstEntry = firstTable.entries.Single();
            BMSTableEntry secondEntry = secondTable.entries.Single();
            firstEntry.playlist_id = firstTable.playlist_id;
            secondEntry.playlist_id = secondTable.playlist_id;
            using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(songDbPath))
            {
                setup.InsertOrReplace(firstTable, typeof(LR2SongDBExtended.playlist));
                setup.InsertOrReplace(secondTable, typeof(LR2SongDBExtended.playlist));
                setup.InsertOrReplace(firstEntry, typeof(LR2SongDBExtended.playlist_entry));
                setup.InsertOrReplace(secondEntry, typeof(LR2SongDBExtended.playlist_entry));
            }
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings)
            {
                BMSTables = new ObservableCollection<BMSTable>([firstTable, secondTable])
            };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings);
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            var workspace = new PlaylistWorkspaceViewModel(
                action => action(),
                new MainChartListViewModel(action => action()),
                new PlaylistDetailBuildState(),
                new PlaylistDetailViewState(),
                _ => { },
                _ => { },
                () => new CustomFolderOutputSettingsSnapshot(),
                PlaylistWorkspaceFixturePorts.CreateUrlAcquisitionWorkflow(),
                PlaylistWorkspaceFixturePorts.CreateExternalPackageLookupService(),
                PlaylistWorkspaceFixturePorts.UrlAcquisitionOptionsProvider,
                PlaylistWorkspaceFixturePorts.PlaylistUrlInstallSink,
                PlaylistWorkspaceFixturePorts.PlaylistUrlBrowserOpenSink,
                PlaylistWorkspaceFixturePorts.ExternalPlaylistImportWarningLog,
                PlaylistWorkspaceFixturePorts.ExternalPlaylistImportInfoLog,
                PlaylistWorkspaceFixturePorts.BeatorajaTableUrlImportWarningLog,
                PlaylistWorkspaceFixturePorts.BeatorajaTableUrlImportInfoLog,
                PlaylistWorkspaceFixturePorts.PlaylistSummaryColumnSettingsStore,
                PlaylistWorkspaceFixturePorts.PlaylistSummaryBmtSortCoordinator,
                PlaylistWorkspaceFixturePorts.KeywordSearchHistorySettingsStore,
                PlaylistWorkspaceFixturePorts.KeywordSearchFavoritesSettingsStore,
                () => playlist,
                PlaylistWorkspaceFixturePorts.PlaylistPropertySaveService,
                () => library,
                () => null!,
                _ => { },
                new ObservableCollection<BMSTable>(),
                (_, _) => false,
                () => true,
                () => MainViewUpdateMode.FolderFilterSelected,
                () => Task.CompletedTask,
                () => false,
                () => { },
                _ => { },
                (exception, message) => { },
                (_, _) => false,
                (_, _) => false,
                PlaylistWorkspaceFixturePorts.PlaylistRestoreUiApplyScheduler,
                PlaylistWorkspaceFixturePorts.PlaylistRestoreUiThreadCheck,
                dialogs);

            await workspace.DeleteSelectedEntriesAsync([
                new PlaylistDetailSourceRow(firstEntry, resolvedChart: null),
                new PlaylistDetailSourceRow(secondEntry, resolvedChart: null)]);

            Assert.IsFalse(firstTable.entries.Contains(firstEntry));
            Assert.IsFalse(secondTable.entries.Contains(secondEntry));
            Assert.AreEqual(0, dialogs.MessageRequests.Count, "一要求の二表削除の成功は、通知を依頼しません。");
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(0, verify.Table<BMSTableEntry>().Count(entry =>
                (entry.playlist_id == firstTable.playlist_id && entry.md5 == firstEntry.md5
                    || entry.playlist_id == secondTable.playlist_id && entry.md5 == secondEntry.md5)
                && !entry.is_removed));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>編集開始後に行または表を削除し、完了をstaleとして拒否して実DBを変えず、削除対象を再生成しないことを確認します。</summary>
    [TestMethod]
    // falseは表全体、trueは編集中の行だけを退役させる条件です。
    [DataRow(false)]
    [DataRow(true)]
    [TestCategory("Playlist")]
    public async Task DetailEdit_RejectsRemovedTargetWithoutResurrectingDatabase(bool removeEntryOnly)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            BMSTable table = new()
            {
                playlist_id = 9032,
                name = "RemovedPlaylist",
                entries = [CreateEntry("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "Removed")]
            };
            BMSTableEntry entry = table.entries.Single();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false }, settings: testSettings);
            var playlist = new TestBmsPlaylist(new BmsPlaylistLibraryBindings(library), songDbPath, () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, beatorajaBmtOptionsProvider: () => new BeatorajaBmtOptionsSnapshot(), settings: testSettings, uiScheduler: new TestUiScheduler(() => null))
            {
                BMSTables = new ObservableCollection<BMSTable>([table])
            };
            playlist.CommitBMSTableWithEntriesToDB(table);
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            PlaylistWorkspaceViewModel workspace = SharedPlaylistWorkspaceFixture.CreateDetailWorkspace(out _,
                playlistStoreProvider: () => playlist, playlistLibraryProvider: () => library,
                playlistWorkspaceDialogService: dialogs);
            var source = new PlaylistDetailSourceRow(entry, resolvedChart: null);
            workspace.DetailViewState.Source.Rows = [source];
            var context = new MainChartListCellEditContext(source.CreateViewRow(), nameof(PlaylistDetailRow.memo),
                ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
            workspace.BeginDetailEdit(context);
            if (removeEntryOnly)
            {
                Assert.IsTrue(playlist.RemoveEntriesBMSTable([entry], table));
            }
            else
            {
                playlist.RemoveBMSTable(table);
            }
            string deletedDatabase = playlist.GetPlaylistDump();

            await workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "rejected memo", commit: true));

            UiMessageRequest rejected = dialogs.MessageRequests.Single();
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.Warn_PlaylistMutationStale, rejected.MessageBoxText, "対象消失による拒否を、Pの解放後に一件だけ通知します。");
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.Error, rejected.Caption);
            Assert.AreEqual(System.Windows.MessageBoxImage.Hand, rejected.Icon);
            Assert.AreEqual(deletedDatabase, playlist.GetPlaylistDump());
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(removeEntryOnly ? 1 : 0, verify.Table<BMSTable>().Count(row => row.playlist_id == table.playlist_id));
            Assert.AreEqual(0, verify.Table<BMSTableEntry>().Count(row => row.playlist_id == table.playlist_id && row.md5 == entry.md5));
        }
        finally
        {
            if (Directory.Exists(tempDirectory)) { Directory.Delete(tempDirectory, recursive: true); }
        }
    }

    /// <summary>新しい表のdraftを作成・改名しても、明示登録前のモデル集合・実DB・変更通知へ漏れないことを確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void CreateBMSTable_NewDraftDoesNotChangeCanonicalCollectionOrDatabase()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            int notifications = 0;
            playlist.BMSTables.CollectionChanged += (_, _) => notifications++;
            BMSTable draft = playlist.CreateBMSTable();
            draft.name = "Unaccepted draft";
            Assert.IsNull(draft.playlist_id);
            Assert.AreEqual(0, notifications);
            Assert.AreEqual(0, playlist.BMSTables.Count);
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(0, verify.Table<BMSTable>().Count());
        }
        finally { Directory.Delete(tempDirectory, recursive: true); }
    }

    /// <summary>実削除後のcollection通知を失敗させ、元の失敗を返しながら表と行の削除をモデル・DB双方で確定していることを確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void RemoveBMSTable_CollectionNotificationFailureLeavesVisibleAndDurableStateRemoved()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            BMSTable table = new()
            {
                playlist_id = 9033,
                name = "RemovalNotificationFailure",
                entries = [CreateEntry("cccccccccccccccccccccccccccccccc", "Removed")]
            };
            using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(songDbPath))
            {
                setup.InsertOrReplace(table, typeof(LR2SongDBExtended.playlist));
                setup.InsertOrReplace(table.entries.Single(), typeof(LR2SongDBExtended.playlist_entry));
            }
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings)
            {
                BMSTables = new ObservableCollection<BMSTable>([table])
            };
            playlist.BMSTables.CollectionChanged += (_, request) =>
            {
                if (request.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove)
                {
                    throw new InvalidOperationException("test remove notification failure");
                }
            };

            InvalidOperationException notificationFailure = Assert.ThrowsExactly<InvalidOperationException>(
                () => playlist.RemoveBMSTable(table));

            Assert.AreEqual("test remove notification failure", notificationFailure.Message);
            Assert.AreEqual(0, playlist.BMSTables.Count);
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(0, verify.Table<BMSTable>().Count(row => row.playlist_id == table.playlist_id));
            Assert.AreEqual(0, verify.Table<BMSTableEntry>().Count(row => row.playlist_id == table.playlist_id));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>取得URIのない表を再読込対象から除外し、結果を生成せず対象数ゼロの進捗を通知することを確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task ReloadPlaylistTargetsAsync_SkipsTargetsWithoutAbsoluteUri()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            var table = new BMSTable
            {
                name = "NoUri",
                symbol = "N"
            };
            playlist.BMSTables = new ObservableCollection<BMSTable>(new[] { table });
            List<PlaylistSyncProgressSnapshot> snapshots = [];

            PlaylistExternalSyncOwner.PlaylistReloadOperationResult results = await playlist.ExternalSyncOwner.ReloadPlaylistTargetsAsync([table], progressCallback: snapshots.Add, reason: "test_skip_no_uri");

            Assert.AreEqual(0, results.Count);
            Assert.IsTrue(snapshots.Count >= 2);
            Assert.IsTrue(snapshots.All(snapshot => snapshot.TotalTableCount == 0));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>正常JSONと破損JSONを同じ要求で取得し、各表の成功・失敗を戻り値とcallback双方へ届けて対象結果の欠落を検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task ReloadPlaylistTargetsAsync_ReturnsEachTargetOutcome()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.EnablePlaylistUrlCompletion = false;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string goodHeaderPath = Path.Combine(tempDirectory, "good-header.json");
            string goodScorePath = Path.Combine(tempDirectory, "good-score.json");
            string badHeaderPath = Path.Combine(tempDirectory, "bad-header.json");
            File.WriteAllBytes(goodHeaderPath, CreateUtf8BomBytes("{\r\n\"name\":\"GoodTarget\",\r\n\"symbol\":\"G\",\r\n\"data_url\":\"./good-score.json\",\r\n\"level_order\":[1]\r\n}"));
            File.WriteAllBytes(goodScorePath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Good Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));
            File.WriteAllBytes(badHeaderPath, CreateUtf8BomBytes("{ invalid json"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            BMSTable goodTable = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(goodHeaderPath));
            var badTable = new BMSTable
            {
                name = "BadTarget",
                symbol = "B",
                Header_url = new Uri(badHeaderPath)
            };
            playlist.BMSTables = new ObservableCollection<BMSTable>(new[] { goodTable, badTable });
            var syncResults = new ConcurrentQueue<PlaylistExternalSyncOwner.PlaylistReloadTargetResult>();

            PlaylistExternalSyncOwner.PlaylistReloadOperationResult results = await playlist.ExternalSyncOwner.ReloadPlaylistTargetsAsync([goodTable, badTable], syncResultCallback: syncResults.Enqueue, reason: "test_partial_failure");

            Assert.AreEqual(2, results.Count);
            Assert.AreEqual(2, syncResults.Count);
            foreach (PlaylistExternalSyncOwner.PlaylistReloadTargetResult result in results)
            {
                Assert.AreSame(result, syncResults.Single(reported => ReferenceEquals(reported.SourceTable, result.SourceTable)));
            }
            Assert.IsTrue(results.Any(result => result.SourceTable == goodTable && result.Succeeded));
            Assert.IsTrue(results.Any(result => result.SourceTable == badTable && !result.Succeeded));
            Assert.IsTrue(syncResults.Any(result => result.SourceTable == goodTable && result.Succeeded));
            Assert.IsTrue(syncResults.Any(result => result.SourceTable == badTable && !result.Succeeded));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>外部初期化は明示名・旧名の単一名化後の衝突候補を表ごとに除外します。除外表の旧先との再衝突も拒否し、安全な表だけをDB・正本へ反映します。</summary>
    /// <remarks>duplicate はAの新しい名前がBの現在の名前と同名になる除外、legacy は出力先の重なりで除外したAの名前をBが受理されること、retained は別名のBが除外したAの旧先（明示出力名）と重なる除外です。</remarks>
    [TestMethod]
    [DataRow("duplicate")]
    [DataRow("legacy")]
    [DataRow("retained")]
    [TestCategory("Playlist")]
    public async Task ApplyPlaylistSummaryExternalPropertyInitializationAsync_DoesNotTakeAnotherPendingTableCurrentOutputDir(string conflict)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.EnablePlaylistUrlCompletion = false;
        testSettings.OperationModeLR2DB = true;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            testSettings.LR2CustomFolderOutputBaseDir = Path.Combine(tempDirectory, "Output");
            testSettings.LR2CustomFolderOutputBaseDirRootType = Path.Combine(tempDirectory, "Root");
            testSettings.LR2RootPath = tempDirectory;
            string dataJsonPath = Path.Combine(tempDirectory, "score.json");
            string headerAPath = Path.Combine(tempDirectory, "header-a.json");
            string headerBPath = Path.Combine(tempDirectory, "header-b.json");
            File.WriteAllBytes(dataJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"External Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));
            File.WriteAllBytes(headerAPath, CreateUtf8BomBytes("{\r\n\"name\":\"OutputB\",\r\n\"symbol\":\"A2\",\r\n\"data_url\":\"./score.json\",\r\n\"level_order\":[1]\r\n}"));
            File.WriteAllBytes(headerBPath, CreateUtf8BomBytes("{\r\n\"name\":\"OutputB\",\r\n\"symbol\":\"B2\",\r\n\"data_url\":\"./score.json\",\r\n\"level_order\":[1]\r\n}"));

            if (conflict == "retained")
            {
                File.WriteAllBytes(headerBPath, CreateUtf8BomBytes("{\"name\":\"Shared\",\"symbol\":\"B2\",\"data_url\":\"./score.json\"}"));
            }
            string headerCPath = Path.Combine(tempDirectory, "header-c.json");
            File.WriteAllBytes(headerCPath, CreateUtf8BomBytes("{\"name\":\"Safe\",\"symbol\":\"C2\",\"data_url\":\"./score.json\"}"));
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            BMSTable tableA = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerAPath));
            BMSTable tableB = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerBPath));
            tableA.playlist_id = 9502;
            tableA.name = "LocalA";
            tableA.symbol = "A1";
            tableA.Output_dir = conflict == "retained" ? "Shared" : "LocalA";
            tableB.playlist_id = 9503;
            tableB.name = conflict == "duplicate" ? "OutputB" : "LocalB";
            tableB.symbol = "B1";
            tableB.output_dir = conflict == "duplicate" ? "OutputB" : @"Output\B";
            BMSTable tableC = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerCPath));
            tableC.playlist_id = 9504;
            tableC.symbol = "C1";
            playlist.BMSTables = new ObservableCollection<BMSTable>(new[] { tableA, tableB, tableC });
            playlist.CommitBMSTableHeadersToDB(playlist.BMSTables);
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings);
            List<string> warnings = [];
            var workspace = new PlaylistWorkspaceViewModel(
                action => action(),
                new MainChartListViewModel(action => action()),
                new PlaylistDetailBuildState(),
                new PlaylistDetailViewState(),
                _ => { },
                _ => { },
                () => CustomFolderOutputSettingsSnapshot.CreateCurrent(testSettings),
                PlaylistWorkspaceFixturePorts.CreateUrlAcquisitionWorkflow(),
                PlaylistWorkspaceFixturePorts.CreateExternalPackageLookupService(),
                PlaylistWorkspaceFixturePorts.UrlAcquisitionOptionsProvider,
            PlaylistWorkspaceFixturePorts.PlaylistUrlInstallSink,
            PlaylistWorkspaceFixturePorts.PlaylistUrlBrowserOpenSink,
                PlaylistWorkspaceFixturePorts.ExternalPlaylistImportWarningLog,
                PlaylistWorkspaceFixturePorts.ExternalPlaylistImportInfoLog,
                PlaylistWorkspaceFixturePorts.BeatorajaTableUrlImportWarningLog,
                PlaylistWorkspaceFixturePorts.BeatorajaTableUrlImportInfoLog,
                PlaylistWorkspaceFixturePorts.PlaylistSummaryColumnSettingsStore,
                PlaylistWorkspaceFixturePorts.PlaylistSummaryBmtSortCoordinator,
                PlaylistWorkspaceFixturePorts.KeywordSearchHistorySettingsStore,
                PlaylistWorkspaceFixturePorts.KeywordSearchFavoritesSettingsStore,
                () => playlist,
                PlaylistWorkspaceFixturePorts.PlaylistPropertySaveService,
                () => library,
                () => null!,
                warnings.Add,
                new ObservableCollection<BMSTable>(),
                (_, _) => false,
                () => true,
                () => MainViewUpdateMode.FolderFilterSelected,
                () => Task.CompletedTask,
                () => false,
                () => { },
                _ => { },
                (exception, message) => { }, (_, _) => false, (_, _) => false, PlaylistWorkspaceFixturePorts.PlaylistRestoreUiApplyScheduler, PlaylistWorkspaceFixturePorts.PlaylistRestoreUiThreadCheck, playlistWorkspaceDialogService: UndeclaredDialogs.Create());
            workspace.ConfigureCatalogNotificationQueue(action => action());

            await workspace.ApplyPlaylistSummaryExternalPropertyInitializationAsync(
                [new PlaylistSummaryRow { TableRef = tableA }, new PlaylistSummaryRow { TableRef = tableB }, new PlaylistSummaryRow { TableRef = tableC }],
                new PlaylistWorkspaceViewModel.PlaylistSummaryExternalPropertyInitializationOptions
                {
                    Name = true,
                    Symbol = true,
                    OutputDirectory = true
                });

            Assert.AreEqual("LocalA", tableA.name);
            Assert.AreEqual("A1", tableA.symbol);
            Assert.AreEqual(conflict == "retained" ? "Shared" : "LocalA", tableA.Output_dir);
            Assert.AreEqual(conflict == "retained" ? "LocalB" : "OutputB", tableB.name);
            Assert.AreEqual(conflict == "retained" ? "B1" : "B2", tableB.symbol);
            Assert.AreEqual("OutputB", tableB.Output_dir);
            Assert.AreEqual("C2", tableC.symbol);
            Assert.AreEqual(conflict == "retained" ? 2 : 1, warnings.Count);
            using LR2SongDBExtended reader = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual("A1", reader.Table<BMSTable>().Single(table => table.playlist_id == 9502).symbol);
            Assert.AreEqual(conflict == "retained" ? "B1" : "B2", reader.Table<BMSTable>().Single(table => table.playlist_id == 9503).symbol);
            Assert.AreEqual("C2", reader.Table<BMSTable>().Single(table => table.playlist_id == 9504).symbol);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>外部初期化で名前を変える対象は、新しい名前がいずれかの表の現在の名前、または先に受理した対象の新しい名前と同名になる場合に、記号を含めて対象ごと除外します。</summary>
    /// <remarks>
    /// スタンドアロンで確認し、LR2の出力先の重なりによる偶然の除外を避けます。名前の入替えと別の対象の旧名の取得は除外し、大文字小文字だけの違いと自分の現在の名前は受理します。
    /// 表示窓口は未宣言の要求を検出するため、除外で利用者への通知が増えないことも確認します。片方向の旧名を見落とす誤りを検出します。
    /// </remarks>
    [TestMethod]
    [DataRow("unselected-current")]
    [DataRow("earlier-accepted")]
    [DataRow("swap")]
    [DataRow("chain")]
    [DataRow("case-only")]
    [DataRow("own-name")]
    [TestCategory("Playlist")]
    public async Task ApplyPlaylistSummaryExternalPropertyInitializationAsync_ExcludesTargetsWhoseNewNameDuplicates(string condition)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.EnablePlaylistUrlCompletion = false;
        testSettings.OperationModeLR2DB = false;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            // External が null の表は選択しません。選択する表は、外部の名前 External と記号 "E<番号>" を持つヘッダーから作ります。
            (string Local, string? External)[] definitions = condition switch
            {
                "unselected-current" => [("Taken", null), ("X", "Taken")],
                "earlier-accepted" => [("A", "Same"), ("B", "Same")],
                "swap" => [("A", "B"), ("B", "A")],
                "chain" => [("Other", "Old"), ("Old", "Fresh")],
                "case-only" => [("Taken", null), ("X", "taken")],
                "own-name" => [("Same", "Same")],
                _ => throw new AssertFailedException(condition)
            };
            File.WriteAllBytes(Path.Combine(tempDirectory, "score.json"), CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"External Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            var tables = new List<BMSTable>();
            for (int index = 0; index < definitions.Length; index++)
            {
                BMSTable table;
                if (definitions[index].External is string externalName)
                {
                    string headerPath = Path.Combine(tempDirectory, "header-" + index + ".json");
                    File.WriteAllBytes(headerPath, CreateUtf8BomBytes("{\"name\":\"" + externalName + "\",\"symbol\":\"E" + index + "\",\"data_url\":\"./score.json\"}"));
                    table = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerPath));
                }
                else
                {
                    table = new BMSTable { entries = [] };
                }
                table.playlist_id = 9600 + index;
                table.name = definitions[index].Local;
                table.symbol = "L" + index;
                tables.Add(table);
            }
            playlist.BMSTables = new ObservableCollection<BMSTable>(tables);
            playlist.CommitBMSTableHeadersToDB(playlist.BMSTables);
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings);
            using PlaylistWorkspaceViewModel workspace = SharedPlaylistWorkspaceFixture.CreateDetailWorkspace(out _,
                playlistStoreProvider: () => playlist, playlistLibraryProvider: () => library, playlistWorkspaceDialogService: UndeclaredDialogs.Create());

            await workspace.ApplyPlaylistSummaryExternalPropertyInitializationAsync(
                [.. tables.Where((_, index) => definitions[index].External != null).Select(table => new PlaylistSummaryRow { TableRef = table })],
                new PlaylistWorkspaceViewModel.PlaylistSummaryExternalPropertyInitializationOptions { Name = true, Symbol = true });

            string[] actual = [.. tables.Select(table => table.name + ":" + table.symbol)];
            if (condition == "earlier-accepted")
            {
                // どちらの対象が先に受理されるかには依存しません。一方だけが新しい名前と記号になり、他方は名前・記号とも元のままです。
                CollectionAssert.Contains(new[] { "Same:E0|B:L1", "A:L0|Same:E1" }, string.Join("|", actual));
            }
            else
            {
                string[] expected = condition switch
                {
                    "unselected-current" => ["Taken:L0", "X:L1"],
                    "swap" => ["A:L0", "B:L1"],
                    "chain" => ["Other:L0", "Fresh:E1"],
                    "case-only" => ["Taken:L0", "taken:E1"],
                    "own-name" => ["Same:E0"],
                    _ => throw new AssertFailedException(condition)
                };
                CollectionAssert.AreEqual(expected, actual);
            }
            using LR2SongDBExtended reader = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            CollectionAssert.AreEqual(actual, reader.Table<BMSTable>().ToList().OrderBy(row => row.playlist_id).Select(row => row.name + ":" + row.symbol).ToArray(), "DBの名前と記号は正本と一致します。");
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>外部プロパティ初期化の実取得・保存後、ローカル追加行を含む既存表示・参照の更新をworkspaceへ公開します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task ApplyPlaylistSummaryExternalPropertyInitializationAsync_PublishesExternalPropertiesThroughWorkspace()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.EnablePlaylistUrlCompletion = false;
        testSettings.OperationModeLR2DB = false;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(
                headerJsonPath,
                CreateUtf8BomBytes("{\r\n\"name\":\"External:Name\",\r\n\"symbol\":\"😀\",\r\n\"data_url\":\"./score.json\",\r\n\"level_order\":[1]\r\n}"));
            File.WriteAllBytes(
                scoreJsonPath,
                CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"External Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            BMSTable table = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerJsonPath));
            table.playlist_id = 9501;
            table.name = "Local Name";
            table.symbol = "L";
            table.ApplyEntryMutation(table.PrepareHeaderMutation(new PlaylistHeaderEdit
            { Fields = PlaylistHeaderFields.CompatPrefix, CompatPrefix = string.Empty }));
            table.Output_dir = "CustomOutput";
            table.DisableExternalSync();
            table.AddBMSTableEntriesToFolder([CreateEntry("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "★1")], "★1");
            foreach (BMSTableEntry entry in table.entries)
            {
                entry.playlist_id = table.playlist_id;
            }
            table.Folder_order = ["1", "★1"];
            playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
            playlist.CommitBMSTableWithEntriesToDB(table);

            BMSLibrary library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings);
            PlaylistWorkspaceViewModel workspace = CreatePlaylistWorkspace(playlist, library);
            int detailReloadCount = 0;
            int keywordValueCandidatesChangedCount = 0;
            workspace.RequestDetailSelection(table, PlaylistFolderNode.CreateFolder("1"));
            workspace.IsPlaylistDetailViewActive = true;
            workspace.PlaylistDetailReloadRefreshRequested += (_, _) => detailReloadCount++;

            workspace.PlaylistKeywordValueCandidatesChanged += (_, _) => keywordValueCandidatesChangedCount++;


            await workspace.ApplyPlaylistSummaryExternalPropertyInitializationAsync(
                [new PlaylistSummaryRow { TableRef = table }],
                new PlaylistWorkspaceViewModel.PlaylistSummaryExternalPropertyInitializationOptions
                {
                    Name = true,
                    Symbol = true,
                    CompatPrefix = true,
                    OutputDirectory = true
                });

            Assert.AreEqual("External:Name", table.name);
            Assert.AreEqual("😀", table.symbol);
            Assert.AreEqual("LEVEL ", table.compat_prefix);
            Assert.AreEqual(BMSTable.CreateDefaultOutputDirectoryName("External:Name"), table.Output_dir);
            Assert.IsFalse(table.is_external_sync);
            Assert.AreEqual("LEVEL 1", table.entries[0].folder);
            Assert.AreEqual("LEVEL ★1", table.entries[1].folder);
            CollectionAssert.AreEqual(new[] { "LEVEL 1", "LEVEL ★1" }, table.Folder_order.ToArray());
            Assert.AreEqual("LEVEL 1", workspace.CapturePlaylistDetailSelection()!.FolderName);
            CollectionAssert.Contains(workspace.GetPlaylistKeywordValueCandidates().ToArray(), "External:Name");
            Assert.IsTrue(keywordValueCandidatesChangedCount > 0);
            Assert.AreEqual(1, detailReloadCount);


            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDBExtended.playlist persisted = verify.Table<LR2SongDBExtended.playlist>().Single(row => row.playlist_id == 9501);
            Assert.AreEqual("External:Name", persisted.name);
            Assert.AreEqual("😀", persisted.symbol);
            Assert.AreEqual("LEVEL ", persisted.compat_prefix);
            Assert.IsNull(persisted.output_dir);
            Assert.AreEqual(
                "LEVEL 1",
                verify.ExecuteScalar<string>(
                    "SELECT folder FROM playlist_entry WHERE playlist_id = ? AND md5 = ?;",
                    9501,
                    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
            Assert.AreEqual(
                "LEVEL ★1",
                verify.ExecuteScalar<string>(
                    "SELECT folder FROM playlist_entry WHERE playlist_id = ? AND md5 = ?;",
                    9501,
                    "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>接頭辞変更後の同じID・更新日時・ハッシュを持つ表へSQLを復元し、実出力の検索条件とfolder行が復元済み項目に一致するまで待つことを確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task PlaylistRestore_RebuildsCurrentOutputAfterPrefixOnlyChange()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-restore-output-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestBmsPlaylist? playlist = null;
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, directory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            string bmsRoot = Path.Combine(directory, "BMS");
            Directory.CreateDirectory(bmsRoot);
            testSettings.OperationModeLR2DB = true;
            testSettings.LR2RootPath = Path.Combine(directory, "LR2");
            testSettings.LR2CustomFolderOutputBaseDir = Path.Combine(bmsRoot, "CustomFolder");
            testSettings.LR2CustomFolderOutputBaseDirRootType = Path.Combine(directory, "RootOutput");
            testSettings.LR2CustomFolderAdditionalOutputBaseDirs = "[]";
            LR2Config config = TestLr2ConfigFactory.CreateLr2Config(testSettings.LR2RootPath, bmsRoot);
            var configOwner = new BeMusicSeeker.Models.LR2.Lr2ConfigOwner(config);
            var table = new BMSTable
            {
                playlist_id = 8012,
                name = "RestorePrefix",
                symbol = "RP",
                Output_dir = "RestorePrefix",
                compat_prefix = "A",
                folder_sort_key = LR2SongDBExtended.playlist.CustomFolderSortType.NONE,
                ignore_folder_output = LR2SongDBExtended.playlist.CustomFolderType.AllFolders
                    & ~LR2SongDBExtended.playlist.CustomFolderType.UserFolder,
                entries = [CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "A1")],
                Folder_order = ["A1"]
            };
            table.entries.Single().playlist_id = table.playlist_id;
            using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(songDbPath))
            {
                setup.CreateTable<LR2SongDB.folder>();
                setup.InsertOrReplace(table, typeof(LR2SongDBExtended.playlist));
                setup.InsertOrReplace(table.entries.Single(), typeof(LR2SongDBExtended.playlist_entry));
                setup.InsertOrReplace(new LR2SongDB.song
                {
                    path = Path.Combine(bmsRoot, "chart.bms"),
                    hash = table.entries.Single().md5,
                    title = "Restored song"
                }, typeof(LR2SongDB.song));
            }
            var synchronization = new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath)
            {
                PhysicalSurfaceFactory = () => Directory.Exists(testSettings.LR2CustomFolderOutputBaseDir)
                    ? CustomFolderOutputPhysicalSurface.FromEntries(
                        Directory.GetFiles(testSettings.LR2CustomFolderOutputBaseDir, "*.lr2folder", SearchOption.AllDirectories)
                            .Select(path => new FileInfo(path))
                            .Select(file => new RootFileEnumerationEntry(file.FullName, file.LastWriteTimeUtc, file.Length)),
                        discoveryComplete: true)
                    : CustomFolderOutputPhysicalSurface.Empty
            };
            playlist = new TestBmsPlaylist(databaseScope, songDbPath, configOwner, null, null, () => PlaylistUrlCompletionOptionsSnapshot.CreateCurrent(testSettings), () => BeatorajaBmtOptionsSnapshot.CreateCurrent(testSettings), () => CustomFolderOutputSettingsSnapshot.CreateCurrent(testSettings), synchronization, uiScheduler: new TestUiScheduler(() => null), settings: testSettings)
            {
                BMSTables = new ObservableCollection<BMSTable>([table]),
                StartupBackgroundTaskScheduler = (_, _, _, _) => false
            };
            playlist.ReOutputCustomFoldersAndCommitHeadersToDB([table], "restore_prefix_initial_output");
            string sql = playlist.GetPlaylistDump();
            DateTime lastUpdate = table.last_update;
            string outputPath = Path.Combine(testSettings.LR2CustomFolderOutputBaseDir, table.Output_dir, "0000.lr2folder");
            StringAssert.Contains(File.ReadAllText(outputPath, Encoding.GetEncoding("shift_jis")), "#TITLE A1");

            playlist.CommitPlaylistHeaderEdits(new Dictionary<BMSTable, PlaylistHeaderEdit>
            {
                [table] = new PlaylistHeaderEdit { Fields = PlaylistHeaderFields.CompatPrefix, CompatPrefix = "B" }
            }, capability: null);
            playlist.ReOutputCustomFoldersAndCommitHeadersToDB([table], "restore_prefix_changed_output");
            Assert.AreEqual(lastUpdate, table.last_update);
            StringAssert.Contains(File.ReadAllText(outputPath, Encoding.GetEncoding("shift_jis")), "#TITLE B1");
            await playlist.ReloadTablesAsync(exportBeatorajaBmt: false);
            CustomFolderOutputStatusRow beforeRestore = new PlaylistPersistenceRepository(databaseScope, songDbPath)
                .ReadCustomFolderOutputStatusRows()[table.playlist_id!.Value];
            Assert.AreEqual(lastUpdate.Ticks, beforeRestore.LastUpdateTicks);
            Assert.AreEqual(table.header_sha256 ?? string.Empty, beforeRestore.HeaderSha256);
            Assert.AreEqual(table.data_sha256 ?? string.Empty, beforeRestore.DataSha256);

            await playlist.RestorePlaylistDumpAsync(sql);

            BMSTable restored = playlist.BMSTables.Single();
            Assert.AreEqual("A", restored.compat_prefix);
            Assert.AreEqual(lastUpdate, restored.last_update);
            Assert.AreEqual("A1", restored.entries.Single().folder);
            string output = File.ReadAllText(outputPath, Encoding.GetEncoding("shift_jis"));
            StringAssert.Contains(output, "#TITLE A1");
            string command = output.Split(["\r\n", "\n"], StringSplitOptions.None)
                .Single(line => line.StartsWith("#COMMAND ", StringComparison.Ordinal))["#COMMAND ".Length..];
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual("A1", verify.ExecuteScalar<string>("SELECT folder FROM playlist_entry WHERE playlist_id = ?;", table.playlist_id));
            Assert.AreEqual("A1", verify.Table<LR2SongDB.folder>().Single(row => row.path == outputPath).title);
            CollectionAssert.AreEqual(new[] { table.entries.Single().md5 },
                verify.Query<LR2SongDB.song>("SELECT song.* FROM song WHERE " + command).Select(row => row.hash).ToArray());
        }
        finally
        {
            playlist?.RequestShutdown("restore_prefix_test_cleanup");
            Directory.Delete(directory, recursive: true);
        }
    }

    // 復元確定後の出力先 I/O 失敗を、復元呼出元と必須準備の待機側へ同じ例外で伝える。
    /// <summary>実DBへの復元確定後に出力先I/Oを失敗させ、復元内容を保持しつつ呼出元と必須準備待機を同じ例外で終端させて待機の残留を検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task PlaylistRestore_PostApplyOutputFailureTerminalizesReadiness()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, "playlist-restore-readiness-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestBmsPlaylist? playlist = null;
        Task? readiness = null;
        try
        {
            string dbPath = CreateTempSongDbPath(databaseScope, directory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, dbPath);
            string lr2Root = Path.Combine(directory, "LR2");
            // 配置検証ではなく、出力先の子にある通常ファイルとの衝突で I/O 失敗を起こす。
            string bmsRoot = Path.Combine(directory, "BMS");
            Directory.CreateDirectory(bmsRoot);
            LR2Config config = TestLr2ConfigFactory.CreateLr2Config(lr2Root, bmsRoot);
            var configOwner = new BeMusicSeeker.Models.LR2.Lr2ConfigOwner(config);
            string outputBase = Path.Combine(directory, "RootOutput");
            Directory.CreateDirectory(outputBase);
            File.WriteAllText(Path.Combine(outputBase, "BlockedRoot"), "directory creation collision");
            var settings = new CustomFolderOutputSettingsSnapshot
            {
                OperationModeLR2DB = true,
                LR2RootPath = lr2Root,
                LR2CustomFolderOutputBaseDirRootType = outputBase
            };
            playlist = new TestBmsPlaylist(databaseScope, dbPath, configOwner, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => settings, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, dbPath, CustomFolderOutputPhysicalSurface.Empty), settings: testSettings, uiScheduler: new TestUiScheduler(() => null));
            playlist.StartupBackgroundTaskScheduler = (_, _, _, _) => false;
            BMSTable previous = PlaylistRestoreOutputFixture.Table(8010, "OldRoot", root: true);
            playlist.BMSTables.Add(previous);
            playlist.CommitBMSTableWithEntriesToDB(previous);
            playlist.ReOutputCustomFolder(previous);
            string previousFile = Path.Combine(outputBase, "OldRoot", "0000.lr2folder");
            byte[] previousBytes = File.ReadAllBytes(previousFile);
            string backupPath = Path.Combine(directory, "restore.sql");
            File.WriteAllText(backupPath,
                PlaylistWorkspaceFixtureData.CreatePlaylistRestoreDump(8011, "Restored root", "R")
                + "\v" + Environment.NewLine
                + "UPDATE playlist SET output_dir = 'BlockedRoot', is_root_folder = 1 WHERE playlist_id = 8011;");
            IOException restoreFailure = await Assert.ThrowsExactlyAsync<IOException>(() =>
                playlist.RestorePlaylistDumpAsync(File.ReadAllText(backupPath)));

            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), dbPath).OpenSongDbReadOnly())
            {
                BMSTable restored = verify.Table<BMSTable>().Single();
                Assert.AreEqual(8011, restored.playlist_id);
                Assert.AreEqual("Restored root", restored.name);
                Assert.IsTrue(restored.is_root_folder);
            }
            Assert.AreEqual(8011, playlist.BMSTables.Single().playlist_id);
            Assert.AreEqual("Restored root", playlist.BMSTables.Single().name);
            CollectionAssert.AreEqual(previousBytes, File.ReadAllBytes(previousFile));
            using (LR2SongDBExtended previousOutput = databaseScope.OpenSongWrite(dbPath))
            { Assert.IsTrue(previousOutput.Table<LR2SongDB.folder>().Any(row => row.path == previousFile)); }

            readiness = playlist.StartupReadiness.WaitForRequiredPlaylistReadinessAsync();
            IOException readinessFailure = await Assert.ThrowsExactlyAsync<IOException>(() =>
                readiness);
            Assert.AreSame(restoreFailure, readinessFailure);
        }
        finally
        {
            // catch 欠落の negative control でも pending consumer を残さない。
            playlist?.RequestShutdown("restore_readiness_test_cleanup");
            if (readiness != null)
            {
                try { await readiness; }
                catch (OperationCanceledException) { }
                catch (IOException) { }
            }
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>旧ONと旧OFFの二表を通常修復し、同じ連番に移る削除済み譜面の実定義とDB行、旧OFFの全ファイルの更新時刻を確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task ReloadTables_RepairsPreviouslyEnabledUnsentOutputAndPreservesCurrentFiles()
    {
        await using var fixture = new PlaylistRestoreOutputFixture();
        const int onId = 81;
        const int offId = 82;
        const string removedHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        const string otherRemovedHash = "cccccccccccccccccccccccccccccccc";
        LR2SongDBExtended.playlist.CustomFolderType ignored = LR2SongDBExtended.playlist.CustomFolderType.AllFolders & ~LR2SongDBExtended.playlist.CustomFolderType.OtherFolder;
        BMSTable on = PlaylistRestoreOutputFixture.Table(onId, "PreviouslyOn", ignored: ignored);
        BMSTable off = PlaylistRestoreOutputFixture.Table(offId, "PreviouslyOff", ignored: ignored);
        fixture.PersistAndOutput(on, off);
        string onDirectory = fixture.OutputDirectory(on);
        string offDirectory = fixture.OutputDirectory(off);
        string reusedFile = Path.Combine(onDirectory, "0002.lr2folder");
        string formerLastFile = Path.Combine(onDirectory, "0003.lr2folder");
        string[] offFiles = Directory.GetFiles(offDirectory, "*.lr2folder");
        var oldTime = new DateTime(2024, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        Dictionary<string, DateTime> offTimes;
        using (LR2SongDBExtended seed = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb))
        {
            foreach ((int id, string hash) in new[] { (onId, removedHash), (offId, otherRemovedHash) })
            {
                seed.Insert(new LR2SongDB.song { hash = hash, path = hash + ".bms", title = hash });
                seed.Execute("INSERT INTO playlist_entry (playlist_id, md5, is_removed) VALUES (?, ?, 1)", id, hash);
            }

            // 旧ONでは未送信が0002、削除済みが0003だった。実体とDB行をその並びに戻す。
            LR2SongDB.folder removed = seed.Get<LR2SongDB.folder>(reusedFile);
            File.Copy(reusedFile, formerLastFile);
            removed.path = formerLastFile;
            seed.Insert(removed);
            const string unsentCommand = "song.hash IN (SELECT md5 FROM playlist_entry WHERE playlist_id = 81 AND ifnull(is_removed, 0) = 0)"
                + " AND NOT EXISTS (SELECT hash FROM ir_score WHERE ir_score.hash = song.hash AND score.clear = ir_score.clear"
                + " AND maxcombo = combo AND perfect = pg AND great = gr AND good = gd AND bad = bd AND poor = pr AND score.minbp = ir_score.minbp)"
                + " AND score.clear IS NOT NULL ORDER BY UPPER(title) ASC";
            string unsentText = ReadShiftJisText(reusedFile).Replace("#TITLE REMOVED SONGS", "#TITLE UNSENT SONGS").Replace(removed.command, unsentCommand);
            File.WriteAllText(reusedFile, unsentText, Encoding.GetEncoding("shift_jis"));
            seed.Execute("UPDATE folder SET title = 'UNSENT SONGS', command = ? WHERE path = ?", unsentCommand, reusedFile);

            // 初期状態の日付と署名を実ファイルに揃え、旧ON以外の不整合を修復理由にしない。
            var surface = new List<RootFileEnumerationEntry>();
            foreach (string path in Directory.GetFiles(onDirectory, "*.lr2folder").Concat(offFiles))
            {
                File.SetLastWriteTimeUtc(path, oldTime);
                var file = new FileInfo(path);
                seed.Execute("UPDATE folder SET date = ? WHERE path = ?", file.LastWriteTimeUtc.ToUnixtime(), path);
                surface.Add(new RootFileEnumerationEntry(path, file.LastWriteTimeUtc, file.Length));
            }
            offTimes = offFiles.ToDictionary(path => path, File.GetLastWriteTimeUtc);
            PlaylistCustomFolderOutputOwner.CustomFolderOutputPhysicalMtimeSignatureIndex signatures = PlaylistCustomFolderOutputOwner.CreatePhysicalMtimeSignatureIndex([onDirectory, offDirectory],
                CustomFolderOutputPhysicalSurface.FromEntries(surface, discoveryComplete: true));
            foreach ((string directory, int id, int oldFlag) in new[] { (onDirectory, onId, 1), (offDirectory, offId, 0) })
            {
                seed.Execute("UPDATE folder SET date = ? WHERE path = ?", Directory.GetLastWriteTimeUtc(directory).ToUnixtime(), Lr2FolderPath.ToFolderPath(directory));
                Assert.IsTrue(signatures.TryGetSignature(directory, out string signature));
                Assert.AreEqual(1, seed.Execute("UPDATE playlist_custom_folder_output_status SET enable_unsent = ?, physical_mtime_signature = ? WHERE playlist_id = ?", oldFlag, signature, id));
            }
        }

        await fixture.Playlist.ReloadTablesAsync(exportBeatorajaBmt: false);

        string[] expectedFiles = ["0000.lr2folder", "0001.lr2folder", "0002.lr2folder"];
        string[] expectedTitles = ["MY BEST", "NEW SONGS", "REMOVED SONGS"];
        CollectionAssert.AreEquivalent(expectedFiles, Directory.GetFiles(onDirectory, "*.lr2folder").Select(Path.GetFileName).ToArray());
        using LR2SongDBExtended verify = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly();
        var rows = verify.Table<LR2SongDB.folder>().AsEnumerable()
            .Where(row => row.path.StartsWith(onDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && row.path.EndsWith(".lr2folder", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(row => row.path);
        CollectionAssert.AreEquivalent(expectedFiles.Select(name => Path.Combine(onDirectory, name)).ToArray(), rows.Keys.ToArray());
        for (int i = 0; i < expectedFiles.Length; i++)
        {
            string path = Path.Combine(onDirectory, expectedFiles[i]);
            string[] lines = File.ReadAllLines(path, Encoding.GetEncoding("shift_jis"));
            CollectionAssert.Contains(lines, "#TITLE " + expectedTitles[i]);
            Assert.AreEqual(expectedTitles[i], rows[path].title);
            string sql = lines.Single(line => line.StartsWith("#COMMAND ", StringComparison.Ordinal))["#COMMAND ".Length..];
            Assert.AreEqual(sql, rows[path].command);
            if (path == reusedFile)
            {
                CollectionAssert.AreEqual(new[] { removedHash },
                    verify.Query<LR2SongDB.song>("SELECT song.* FROM song WHERE " + sql).Select(song => song.hash).ToArray());
            }
        }
        Assert.AreEqual(1, verify.ExecuteScalar<int>("SELECT COUNT(*) FROM playlist_custom_folder_output_status WHERE playlist_id = ? AND enable_unsent = 0", onId));
        Assert.AreEqual(3, offTimes.Count);
        CollectionAssert.AreEquivalent(offFiles, Directory.GetFiles(offDirectory, "*.lr2folder"));
        foreach ((string path, DateTime timestamp) in offTimes) { Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path), path); }
    }

    /// <summary>二表の欠損出力と余分な出力を実ファイル・DBで修復し、現ファイル時刻を保ちながらreceipt、進捗の要求識別、失敗時の非active終端を確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task ReloadTables_HydrationRepairRegeneratesBatchPrunesStaleRowsAndPreservesCurrentFiles()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string lr2RootPath = Path.Combine(tempDirectory, "LR2");
            string bmsRoot = Path.Combine(tempDirectory, "BMS");
            string outputBaseDir = Path.Combine(bmsRoot, "#BeMusicSeeker");
            Directory.CreateDirectory(bmsRoot);
            testSettings.OperationModeLR2DB = true;
            testSettings.LR2RootPath = lr2RootPath;
            testSettings.LR2CustomFolderOutputBaseDir = outputBaseDir;
            testSettings.LR2CustomFolderOutputBaseDirRootType = Path.Combine(tempDirectory, "RootOutput");
            testSettings.LR2CustomFolderAdditionalOutputBaseDirs = "[]";
            LR2Config config = TestLr2ConfigFactory.CreateLr2Config(lr2RootPath, bmsRoot);
            var configOwner = new BeMusicSeeker.Models.LR2.Lr2ConfigOwner(config);
            CustomFolderOutputSettingsSnapshot repairSettings = new()
            {
                OperationModeLR2DB = true,
                LR2RootPath = lr2RootPath,
                LR2CustomFolderOutputBaseDir = outputBaseDir,
                LR2CustomFolderOutputBaseDirRootType = testSettings.LR2CustomFolderOutputBaseDirRootType,
                LR2CustomFolderAdditionalOutputBaseDirs = "[]"
            };

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            TestLr2PlaylistFolderSynchronizationPort synchronization = CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty);
            var tableA = new BMSTable
            {
                playlist_id = 7603,
                name = "Reload repair A",
                symbol = "RRA",
                Output_dir = "ReloadRepairA",
                ignore_folder_output = LR2SongDBExtended.playlist.CustomFolderType.AllFolders
                    & ~LR2SongDBExtended.playlist.CustomFolderType.UserFolder
                    & ~LR2SongDBExtended.playlist.CustomFolderType.AllSongsFolder,
                entries =
                [
                    CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Folder A"),
                    CreateEntry("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "Folder B")
                ],
                Folder_order = ["Folder A", "Folder B"]
            };
            var tableB = new BMSTable
            {
                playlist_id = 7604,
                name = "Reload repair B",
                symbol = "RRB",
                Output_dir = "ReloadRepairB",
                ignore_folder_output = tableA.ignore_folder_output,
                entries = [CreateEntry("cccccccccccccccccccccccccccccccc", "Folder C")],
                Folder_order = ["Folder C"]
            };
            foreach (BMSTable table in new[] { tableA, tableB })
            {
                foreach (BMSTableEntry entry in table.entries)
                {
                    entry.playlist_id = table.playlist_id;
                }
            }
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, configOwner, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => repairSettings, synchronization, settings: testSettings, uiScheduler: new TestUiScheduler(() => null))
            {
                BMSTables = new ObservableCollection<BMSTable>([tableA, tableB])
            };

            using (LR2SongDBExtended seed = databaseScope.OpenSongWrite(songDbPath))
            {
                foreach (BMSTable table in new[] { tableA, tableB })
                {
                    seed.InsertOrReplace(table, typeof(LR2SongDBExtended.playlist));
                    foreach (BMSTableEntry entry in table.entries)
                    {
                        seed.InsertOrReplace(entry, typeof(LR2SongDBExtended.playlist_entry));
                    }
                }
            }
            playlist.ReOutputCustomFoldersAndCommitHeadersToDB([tableA, tableB], "seed_reload_repair");
            string outputDirA = Path.Combine(outputBaseDir, tableA.Output_dir);
            string outputDirB = Path.Combine(outputBaseDir, tableB.Output_dir);
            string[] filesA = Directory.GetFiles(outputDirA, "*.lr2folder", SearchOption.AllDirectories);
            string[] filesB = Directory.GetFiles(outputDirB, "*.lr2folder", SearchOption.AllDirectories);
            Assert.IsTrue(filesA.Length >= 3);
            Assert.IsTrue(filesB.Length >= 2);
            string preservedFile = filesA[0];
            string missingFileA = filesA[^1];
            string missingFileB = filesB[^1];
            DateTime preservedTimestamp = new(2026, 6, 1, 1, 2, 3, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(preservedFile, preservedTimestamp);
            File.Delete(missingFileA);
            File.Delete(missingFileB);
            string staleFile = Path.Combine(outputDirA, "stale.lr2folder");
            File.WriteAllText(staleFile, "#TITLE stale", Encoding.GetEncoding("shift_jis"));
            using (LR2SongDBExtended seed = databaseScope.OpenSongWrite(songDbPath))
            {
                seed.Insert(new LR2SongDB.folder
                {
                    path = staleFile,
                    title = "stale",
                    type = 2,
                    parent = Lr2SongFolderParentNormalizer.ComputeDirectoryHash(outputDirA)
                }, typeof(LR2SongDB.folder));
            }
            RootFileEnumerationEntry[] physicalEntries = filesA
                .Concat(filesB)
                .Append(staleFile)
                .Where(File.Exists)
                .Select(path => new FileInfo(path))
                .Select(file => new RootFileEnumerationEntry(
                    file.FullName,
                    file.LastWriteTimeUtc,
                    file.Length))
                .ToArray();
            var capturedPhysicalSurface =
                CustomFolderOutputPhysicalSurface.FromEntries(physicalEntries, discoveryComplete: true);
            synchronization.PhysicalSurfaceFactory = () => capturedPhysicalSurface;
            PlaylistPersistenceRepository statusRepository = new(databaseScope, songDbPath);
            Dictionary<int, CustomFolderOutputStatusRow> seededStatusRows =
                statusRepository.ReadCustomFolderOutputStatusRows();
            Assert.IsTrue(seededStatusRows.TryGetValue(tableB.playlist_id!.Value, out CustomFolderOutputStatusRow? seededStatusB));
            seededStatusB!.PhysicalMtimeSignature = "stale-before-reload";
            statusRepository.PersistCustomFolderOutputStatusRows(seededStatusRows.Values);

            var repairProgress = new List<PlaylistSyncProgressSnapshot>();
            playlist.ProgressRequestFactory = (name, version) => new(7, 22, name, version);
            PlaylistEntriesHydrationOwner.PlaylistEntriesHydrationReceipt? receipt = null;
            int completionVersionAtReceipt = -1;
            playlist.PlaylistEntriesHydrationReceiptPublished += (_, eventArgs) =>
            {
                receipt = eventArgs.Receipt;
                completionVersionAtReceipt = playlist.PlaylistEntriesHydrationCompletedVersion;
            };
            playlist.CustomFolderOutputRepairProgressReporter = snapshot =>
            {
                repairProgress.Add(snapshot);
                throw new InvalidOperationException("deterministic progress observer failure");
            };

            await playlist.ReloadTablesAsync(exportBeatorajaBmt: false);

            Assert.IsNotNull(receipt);
            Assert.AreEqual(1, receipt!.RequestVersion);
            Assert.AreEqual(0, completionVersionAtReceipt);
            Assert.AreEqual(1, playlist.PlaylistEntriesHydrationCompletedVersion);
            Assert.IsTrue(playlist.BMSTables.All(table => table.ArePlaylistEntriesLoaded));
            Assert.IsTrue(File.Exists(missingFileA));
            Assert.IsTrue(File.Exists(missingFileB));
            Assert.IsFalse(File.Exists(staleFile));
            Assert.AreEqual(preservedTimestamp, File.GetLastWriteTimeUtc(preservedFile));
            Assert.AreEqual("playlist_lr2folder_batch_sync", synchronization.Operations[^1]);

            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(0L, verify.ExecuteScalar<long>("SELECT COUNT(1) FROM folder WHERE path = ?;", staleFile));
                Assert.AreEqual(1L, verify.ExecuteScalar<long>("SELECT COUNT(1) FROM folder WHERE path = ?;", missingFileA));
                Assert.AreEqual(1L, verify.ExecuteScalar<long>("SELECT COUNT(1) FROM folder WHERE path = ?;", missingFileB));
            }
            Dictionary<int, CustomFolderOutputStatusRow> statusRows =
                new PlaylistPersistenceRepository(databaseScope, songDbPath).ReadCustomFolderOutputStatusRows();
            Assert.IsTrue(statusRows.TryGetValue(tableA.playlist_id!.Value, out CustomFolderOutputStatusRow? statusA));
            Assert.IsTrue(statusRows.TryGetValue(tableB.playlist_id!.Value, out CustomFolderOutputStatusRow? statusB));
            Assert.AreEqual(tableA.Output_dir, Path.GetFileName(statusA!.OutputDirectory.TrimEnd(Path.DirectorySeparatorChar)));
            Assert.AreEqual(tableB.Output_dir, Path.GetFileName(statusB!.OutputDirectory.TrimEnd(Path.DirectorySeparatorChar)));
            Assert.IsFalse(string.IsNullOrWhiteSpace(statusA.PhysicalMtimeSignature));
            Assert.IsFalse(string.IsNullOrWhiteSpace(statusB.PhysicalMtimeSignature));
            PlaylistSyncProgressSnapshot[] activeProgress = repairProgress
                .Where(snapshot => snapshot.IsActive)
                .ToArray();
            Assert.IsTrue(activeProgress.Length > 0);
            OperationProgressRequest repairRequest = receipt.ProgressRequest with { Source = "playlist_custom_folder_output_repair" };
            Assert.IsTrue(repairProgress.All(snapshot => snapshot.Source == "custom_folder_repair" && snapshot.Request == repairRequest));
            Assert.AreEqual(7L, repairRequest.Generation);
            Assert.AreEqual(22L, repairRequest.OperationToken);
            Assert.AreEqual(1, activeProgress.Select(snapshot => snapshot.TotalTableCount).Distinct().Count());
            Assert.IsTrue(activeProgress.All(snapshot => snapshot.TotalTableCount > 0));
            Assert.IsTrue(activeProgress.All(snapshot => snapshot.CompletedTableCount > 0));
            Assert.IsTrue(activeProgress.All(snapshot => snapshot.CompletedTableCount < snapshot.TotalTableCount));
            Assert.IsTrue(activeProgress
                .Zip(activeProgress.Skip(1), (previous, current) =>
                    current.CompletedTableCount >= previous.CompletedTableCount)
                .All(nondecreasing => nondecreasing));
            Assert.IsTrue(repairProgress.Take(repairProgress.Count - 1).All(snapshot => snapshot.IsActive));
            Assert.IsFalse(repairProgress[^1].IsActive);

            repairProgress.Clear();
            Dictionary<int, CustomFolderOutputStatusRow> staleStatusRows =
                statusRepository.ReadCustomFolderOutputStatusRows();
            foreach (CustomFolderOutputStatusRow row in staleStatusRows.Values)
            {
                row.PhysicalMtimeSignature = "stale-before-failure";
            }
            statusRepository.PersistCustomFolderOutputStatusRows(staleStatusRows.Values);
            var expectedRepairFailure = new InvalidOperationException("deterministic startup repair failure");
            synchronization.Failure = expectedRepairFailure;

            InvalidOperationException actualRepairFailure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => playlist.ReloadTablesAsync(exportBeatorajaBmt: false));

            Assert.AreSame(expectedRepairFailure, actualRepairFailure);
            Assert.IsTrue(repairProgress.Any(snapshot => snapshot.IsActive));
            OperationProgressRequest failedRepairRequest = repairProgress[0].Request;
            Assert.IsNotNull(failedRepairRequest);
            Assert.AreNotEqual(repairRequest, failedRepairRequest);
            Assert.AreEqual("playlist_custom_folder_output_repair", failedRepairRequest.Source);
            Assert.AreEqual(7L, failedRepairRequest.Generation);
            Assert.AreEqual(22L, failedRepairRequest.OperationToken);
            Assert.AreEqual(playlist.PlaylistEntriesHydrationRequestedVersion, failedRepairRequest.Version);
            Assert.IsTrue(repairProgress.All(snapshot => snapshot.Source == "custom_folder_repair" && snapshot.Request == failedRepairRequest));
            Assert.IsTrue(repairProgress.Take(repairProgress.Count - 1).All(snapshot => snapshot.IsActive));
            Assert.IsFalse(repairProgress[^1].IsActive);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>修復対象のない実再読込で、同じhydration要求を示す非active進捗だけを公開して架空の実行中表示を検出します。受理した任意補完workも実終端まで回収し、DB利用中のdir削除とcleanupによる主失敗の上書きを防ぎます。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task ReloadTables_ZeroTargetRepairPublishesOnlyInactiveProgress()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        TestBmsPlaylist? playlist = null;
        Task? reloadTask = null;
        var acceptedWork = new ConcurrentQueue<Task>();
        var releaseWork = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? primaryFailure = null;
        try
        {
            string lr2RootPath = Path.Combine(tempDirectory, "LR2");
            string bmsRoot = Path.Combine(tempDirectory, "BMS");
            string outputBaseDir = Path.Combine(bmsRoot, "#BeMusicSeeker");
            Directory.CreateDirectory(bmsRoot);
            testSettings.OperationModeLR2DB = true;
            testSettings.LR2RootPath = lr2RootPath;
            testSettings.LR2CustomFolderOutputBaseDir = outputBaseDir;
            testSettings.LR2CustomFolderOutputBaseDirRootType = Path.Combine(tempDirectory, "RootOutput");
            testSettings.LR2CustomFolderAdditionalOutputBaseDirs = "[]";
            LR2Config config = TestLr2ConfigFactory.CreateLr2Config(lr2RootPath, bmsRoot);
            var configOwner = new BeMusicSeeker.Models.LR2.Lr2ConfigOwner(config);
            CustomFolderOutputSettingsSnapshot repairSettings = new()
            {
                OperationModeLR2DB = true,
                LR2RootPath = lr2RootPath,
                LR2CustomFolderOutputBaseDir = outputBaseDir,
                LR2CustomFolderOutputBaseDirRootType = testSettings.LR2CustomFolderOutputBaseDirRootType,
                LR2CustomFolderAdditionalOutputBaseDirs = "[]"
            };
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            playlist = new TestBmsPlaylist(databaseScope, songDbPath, configOwner, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => repairSettings, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope,
                    songDbPath,
                    CustomFolderOutputPhysicalSurface.Empty), settings: testSettings, uiScheduler: new TestUiScheduler(() => null));
            var repairProgress = new List<PlaylistSyncProgressSnapshot>();
            playlist.CustomFolderOutputRepairProgressReporter = repairProgress.Add;
            playlist.StartupBackgroundTaskScheduler = (_, _, _, work) =>
            {
                // 元の進捗観測点は任意workの実開始前に保ち、実delegateを一度実行するTaskを所有する。
                var task = Task.Run(async () =>
                {
                    await releaseWork.Task.ConfigureAwait(false);
                    await work().ConfigureAwait(false);
                });
                acceptedWork.Enqueue(task);
                return true;
            };

            reloadTask = playlist.ReloadTablesAsync(exportBeatorajaBmt: false);
            await reloadTask;

            Assert.AreEqual(1, repairProgress.Count);
            Assert.AreEqual("custom_folder_repair", repairProgress[0].Source);
            Assert.IsNotNull(repairProgress[0].Request);
            Assert.AreEqual("playlist_custom_folder_output_repair", repairProgress[0].Request.Source);
            Assert.AreEqual(playlist.PlaylistEntriesHydrationRequestedVersion, repairProgress[0].Request.Version);
            Assert.IsFalse(repairProgress.Any(snapshot => snapshot.IsActive));
            Assert.IsFalse(repairProgress[^1].IsActive);
        }
        catch (Exception ex)
        {
            primaryFailure = ex;
            throw;
        }
        finally
        {
            var cleanupFailures = new List<Exception>();
            try
            {
                if (reloadTask != null)
                {
                    try { await reloadTask; }
                    catch (Exception ex)
                    {
                        // tryで観測済みの同じReload faultはcleanupの別原因へ重複計上しない。
                        if (!ReferenceEquals(ex, primaryFailure)) { cleanupFailures.Add(ex); }
                    }
                }
            }
            finally
            {
                releaseWork.TrySetResult();
            }
            // 一度のReloadが予約producerなので、その終端後に受理Taskを固定して実workまで回収する。
            var workCompletion = Task.WhenAll(acceptedWork.ToArray());
            try { await workCompletion; }
            catch (Exception ex) { cleanupFailures.Add(workCompletion.Exception ?? ex); }
            if (playlist != null)
            {
                try
                {
                    playlist.RequestShutdown("zero-target-repair-test-complete");
                    await playlist.WaitForPlaylistMutationIdleAsync();
                }
                catch (Exception ex) { cleanupFailures.Add(ex); }
            }
            try
            {
                if (Directory.Exists(tempDirectory)) { Directory.Delete(tempDirectory, recursive: true); }
            }
            catch (Exception ex) { cleanupFailures.Add(ex); }
            if (cleanupFailures.Count > 0)
            {
                var cleanupFailure = new AggregateException(cleanupFailures);
                if (primaryFailure == null) { throw cleanupFailure; }
                System.Diagnostics.Trace.WriteLine("zero-target fixtureのcleanup二次失敗: " + cleanupFailure);
            }
        }
    }

    /// <summary>P保有中の再読込と出力を拒否し、実DB・ファイル・同期回数を変えず、解放時の自動再実行を避けて次の明示再読込を受理します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task ReloadTables_BusyParentIsSideEffectFreeWithoutReservation()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string lr2RootPath = Path.Combine(tempDirectory, "LR2");
            string bmsRoot = Path.Combine(tempDirectory, "BMS");
            string outputBaseDirectory = Path.Combine(bmsRoot, "#BeMusicSeeker");
            Directory.CreateDirectory(bmsRoot);
            testSettings.OperationModeLR2DB = true;
            testSettings.LR2RootPath = lr2RootPath;
            testSettings.LR2CustomFolderOutputBaseDir = outputBaseDirectory;
            testSettings.LR2CustomFolderOutputBaseDirRootType = Path.Combine(tempDirectory, "RootOutput");
            testSettings.LR2CustomFolderAdditionalOutputBaseDirs = "[]";
            LR2Config config = TestLr2ConfigFactory.CreateLr2Config(lr2RootPath, bmsRoot);
            var configOwner = new BeMusicSeeker.Models.LR2.Lr2ConfigOwner(config);
            CustomFolderOutputSettingsSnapshot repairSettings = new()
            {
                OperationModeLR2DB = true,
                LR2RootPath = lr2RootPath,
                LR2CustomFolderOutputBaseDir = outputBaseDirectory,
                LR2CustomFolderOutputBaseDirRootType = testSettings.LR2CustomFolderOutputBaseDirRootType,
                LR2CustomFolderAdditionalOutputBaseDirs = "[]"
            };

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            const int playlistId = 7611;
            BMSTable persistedTable = new()
            {
                playlist_id = playlistId,
                name = "Busy repair",
                symbol = "BR",
                Output_dir = "BusyRepair",
                entries = [CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Busy folder")],
                Folder_order = ["Busy folder"]
            };
            foreach (BMSTableEntry entry in persistedTable.entries)
            {
                entry.playlist_id = playlistId;
            }
            using (LR2SongDBExtended seed = databaseScope.OpenSongWrite(songDbPath))
            {
                seed.InsertOrReplace(persistedTable, typeof(LR2SongDBExtended.playlist));
                foreach (BMSTableEntry entry in persistedTable.entries)
                {
                    seed.InsertOrReplace(entry, typeof(LR2SongDBExtended.playlist_entry));
                }
            }

            TestLr2PlaylistFolderSynchronizationPort synchronization = CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope,
                songDbPath,
                CustomFolderOutputPhysicalSurface.Empty);
            var outputAdmission = new ChartFileOperationSynchronizer();
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, configOwner, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => repairSettings, synchronization, mutationAdmission: outputAdmission, settings: testSettings, uiScheduler: new TestUiScheduler(() => null))
            {
                BMSTables = new ObservableCollection<BMSTable>([persistedTable])
            };

            Dictionary<string, byte[]> SnapshotFiles()
                => Directory.EnumerateFiles(tempDirectory, "*", SearchOption.AllDirectories)
                    .Where(path => !string.Equals(path, songDbPath, StringComparison.OrdinalIgnoreCase)
                        && !path.StartsWith(songDbPath + "-", StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(
                        path => Path.GetRelativePath(tempDirectory, path),
                        File.ReadAllBytes,
                        StringComparer.OrdinalIgnoreCase);
            string[] SnapshotDirectories()
                => Directory.EnumerateDirectories(tempDirectory, "*", SearchOption.AllDirectories)
                    .Select(path => Path.GetRelativePath(tempDirectory, path))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            (long PlaylistCount, string Name, string Symbol, string OutputDirectory,
                long EntryCount, string EntryMd5, string EntryFolder, long FolderRowCount,
                long StatusRowCount) SnapshotDatabase()
            {
                using LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath);
                return (
                    db.ExecuteScalar<long>("SELECT COUNT(1) FROM playlist WHERE playlist_id = ?;", playlistId),
                    db.ExecuteScalar<string>("SELECT name FROM playlist WHERE playlist_id = ?;", playlistId),
                    db.ExecuteScalar<string>("SELECT symbol FROM playlist WHERE playlist_id = ?;", playlistId),
                    db.ExecuteScalar<string>("SELECT output_dir FROM playlist WHERE playlist_id = ?;", playlistId),
                    db.ExecuteScalar<long>("SELECT COUNT(1) FROM playlist_entry WHERE playlist_id = ?;", playlistId),
                    db.ExecuteScalar<string>("SELECT md5 FROM playlist_entry WHERE playlist_id = ?;", playlistId),
                    db.ExecuteScalar<string>("SELECT folder FROM playlist_entry WHERE playlist_id = ?;", playlistId),
                    db.ExecuteScalar<long>("SELECT COUNT(1) FROM folder;"),
                    db.ExecuteScalar<long>("SELECT COUNT(1) FROM playlist_custom_folder_output_status;"));
            }

            Dictionary<string, byte[]> filesBeforeRepair = SnapshotFiles();
            string[] directoriesBeforeRepair = SnapshotDirectories();
            (long PlaylistCount, string Name, string Symbol, string OutputDirectory, long EntryCount, string EntryMd5, string EntryFolder, long FolderRowCount, long StatusRowCount) databaseBeforeRepair = SnapshotDatabase();
            int synchronizationOperationCountBeforeRepair = synchronization.Operations.Count;

            Assert.IsTrue(outputAdmission.TryEnter(out IDisposable heldOutput));
            using IDisposable incumbent = heldOutput;
            Task reloadTask = playlist.ReloadTablesAsync(exportBeatorajaBmt: false);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => reloadTask);

            Assert.AreEqual(0, synchronization.Operations.Count - synchronizationOperationCountBeforeRepair);
            Assert.AreEqual(databaseBeforeRepair, SnapshotDatabase());
            CollectionAssert.AreEqual(directoriesBeforeRepair, SnapshotDirectories());
            Dictionary<string, byte[]> filesAfterRepair = SnapshotFiles();
            CollectionAssert.AreEquivalent(filesBeforeRepair.Keys.ToArray(), filesAfterRepair.Keys.ToArray());
            foreach (string path in filesBeforeRepair.Keys)
            {
                CollectionAssert.AreEqual(filesBeforeRepair[path], filesAfterRepair[path], path);
            }

            BMSTable activeTable = playlist.BMSTables.Single();
            Assert.ThrowsExactly<InvalidOperationException>(() => playlist.ReOutputCustomFolder(activeTable));



            Assert.AreEqual(0, synchronization.Operations.Count - synchronizationOperationCountBeforeRepair);
            Assert.AreEqual(databaseBeforeRepair, SnapshotDatabase());
            CollectionAssert.AreEqual(directoriesBeforeRepair, SnapshotDirectories());
            filesAfterRepair = SnapshotFiles();
            CollectionAssert.AreEquivalent(filesBeforeRepair.Keys.ToArray(), filesAfterRepair.Keys.ToArray());
            foreach (string path in filesBeforeRepair.Keys)
            {
                CollectionAssert.AreEqual(filesBeforeRepair[path], filesAfterRepair[path], path);
            }
            incumbent.Dispose();
            Assert.AreEqual(synchronizationOperationCountBeforeRepair, synchronization.Operations.Count, "P解放で任意修復を再実行しません。");
            await playlist.ReloadTablesAsync(exportBeatorajaBmt: false);
            Assert.IsTrue(synchronization.Operations.Count > synchronizationOperationCountBeforeRepair);
            Assert.IsTrue(Directory.GetFiles(Path.Combine(outputBaseDirectory, activeTable.Output_dir), "*.lr2folder").Length > 0);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>実初期化で完成receiptを版通知より先に公開し、捕捉後のモデル行削除でもreceiptの行集合と同じ参照を保ちます。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task InitializeAsync_PublishesLoadedReceiptBeforeCompletionVersion()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            const int playlistId = 7051;
            BMSTable persistedTable = new()
            {
                playlist_id = playlistId,
                name = "HydrationReceipt",
                symbol = "HR",
                Output_dir = "HydrationReceipt"
            };
            BMSTableEntry persistedEntry = CreateEntry(
                "dddddddddddddddddddddddddddddddd",
                "Receipt folder");
            persistedEntry.playlist_id = playlistId;
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.InsertOrReplace(persistedTable, typeof(LR2SongDBExtended.playlist));
                db.InsertOrReplace(persistedEntry, typeof(LR2SongDBExtended.playlist_entry));
            }

            BMSTable table = new()
            {
                playlist_id = playlistId,
                name = persistedTable.name,
                symbol = persistedTable.symbol,
                Output_dir = persistedTable.Output_dir
            };
            table.MarkEntriesNotLoaded();
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), settings: testSettings, uiScheduler: new TestUiScheduler(() => null))
            {
                BMSTables = new ObservableCollection<BMSTable>(new[] { table })
            };
            var execution = new List<(OperationProgressRequest Request, bool Running)>();
            playlist.ProgressRequestFactory = (name, version) => new(8, 31, name, version);
            playlist.RequestProgressReporter = (request, running) => execution.Add((request, running));
            var requestNotifications = new List<OperationProgressRequest>();
            var completedNotifications = new List<OperationProgressRequest>();
            playlist.PlaylistEntriesHydrationRequested += (_, args) => requestNotifications.Add(args.Request);
            playlist.PlaylistEntriesHydrationCompleted += (_, args) => completedNotifications.Add(args.Request);
            PlaylistEntriesHydrationOwner.PlaylistEntriesHydrationReceipt? receipt = null;
            int completedVersionAtReceipt = -1;
            playlist.PlaylistEntriesHydrationReceiptPublished += (_, eventArgs) =>
            {
                receipt = eventArgs.Receipt;
                completedVersionAtReceipt = playlist.PlaylistEntriesHydrationCompletedVersion;
            };

            await playlist.InitializeAsync(reloadExtPlaylist: false, exportBeatorajaBmt: false);

            Assert.IsNotNull(receipt);
            PlaylistEntriesHydrationOwner.PlaylistEntriesHydrationReceipt completedReceipt = receipt!;
            Assert.AreEqual(1, completedReceipt.RequestVersion);
            var expectedRequest = new OperationProgressRequest(8, 31, "playlist_entries_hydration", 1);
            Assert.AreEqual(expectedRequest, completedReceipt.ProgressRequest);
            CollectionAssert.AreEqual(new[] { expectedRequest }, requestNotifications);
            CollectionAssert.AreEqual(new[] { expectedRequest }, completedNotifications);
            CollectionAssert.AreEqual(new[] { (expectedRequest, true), (expectedRequest, false) }, execution);
            Assert.AreEqual("Initialize", completedReceipt.Reason);
            Assert.AreEqual(1, completedReceipt.Tables.Count);
            Assert.AreSame(table, completedReceipt.Tables[0].Table);
            Assert.AreEqual(1, completedReceipt.Tables[0].Entries.Count);
            table.RemoveBMSTableEntries(table.entries.ToArray());
            Assert.AreEqual(1, completedReceipt.Tables[0].Entries.Count);
            Assert.AreEqual(0, completedVersionAtReceipt);
            Assert.AreEqual(1, playlist.PlaylistEntriesHydrationCompletedVersion);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>必須receiptの受信先を失敗させ、P保有中に元例外で終端して完了版を進めず、受付を解放して次の明示初期化だけを実行します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task InitializeAsync_ConsumerFailureFaultsWithoutRetryAndReleasesAdmission()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            BMSTable table = new()
            {
                playlist_id = 7052,
                name = "HydrationFailure",
                symbol = "HF",
                Output_dir = "HydrationFailure"
            };
            table.MarkEntriesNotLoaded();
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), settings: testSettings, uiScheduler: new TestUiScheduler(() => null))
            {
                BMSTables = new ObservableCollection<BMSTable>(new[] { table })
            };
            int consumerCalls = 0;
            var failure = new InvalidOperationException("deterministic receipt consumer failure");
            EventHandler<PlaylistEntriesHydrationOwner.PlaylistEntriesHydrationReceiptEventArgs> consumer = (_, _) =>
            {
                consumerCalls++;
                Assert.IsFalse(playlist.TryEnterPlaylistMutation(out _), "Required publication still owns P.");
                throw failure;
            };
            playlist.PlaylistEntriesHydrationReceiptPublished += consumer;

            InvalidOperationException observed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => playlist.InitializeAsync(reloadExtPlaylist: false, exportBeatorajaBmt: false));
            Assert.AreSame(failure, observed);
            Assert.AreEqual(1, consumerCalls);
            Assert.AreEqual(1, playlist.PlaylistEntriesHydrationRequestedVersion);
            Assert.AreEqual(0, playlist.PlaylistEntriesHydrationCompletedVersion);
            Assert.IsTrue(playlist.TryEnterPlaylistMutation(out IDisposable next));
            next.Dispose();
            playlist.PlaylistEntriesHydrationReceiptPublished -= consumer;
            await playlist.InitializeAsync(reloadExtPlaylist: false, exportBeatorajaBmt: false);
            Assert.AreEqual(2, playlist.PlaylistEntriesHydrationCompletedVersion);
            Assert.AreEqual(1, consumerCalls, "A fresh request must not replay a failed receiver.");
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>単独モードで表名を実DBへ保存し、既存行を消さずにヘッダーだけを更新することを確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void CommitBMSTableHeaderToDB_PersistsPlaylistNameInStandaloneMode()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.OperationModeLR2DB = false;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            var table = new BMSTable
            {
                playlist_id = 7101,
                name = "BeforeName",
                symbol = "BN",
                Output_dir = "BeforeName"
            };
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.InsertOrReplace(table, typeof(LR2SongDBExtended.playlist));
                db.Execute("INSERT INTO playlist_entry (playlist_id, md5, title, folder) VALUES (7101, 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', 'Song', '1');");
            }
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings)
            {
                BMSTables = new ObservableCollection<BMSTable>(new[] { table })
            };

            table.name = "AfterName";
            playlist.CommitBMSTableHeaderToDB(table);

            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual("AfterName", verify.ExecuteScalar<string>("SELECT name FROM playlist WHERE playlist_id = 7101;"));
            Assert.AreEqual(1L, verify.ExecuteScalar<long>("SELECT COUNT(1) FROM playlist_entry WHERE playlist_id = 7101;"));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>単独モードで互換prefixを変更し、ヘッダーと二行のフォルダ名を同じ実DBへ保存して部分更新を検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void CommitPlaylistHeaderEdits_PersistsPrefixRewrittenFoldersInStandaloneMode()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.OperationModeLR2DB = false;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            var table = new BMSTable
            {
                playlist_id = 7201,
                name = "PrefixTable",
                symbol = "PT",
                Output_dir = "PrefixTable",
                compat_prefix = "LEVEL ",
                entries =
                [
                    CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "LEVEL 1"),
                    CreateEntry("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "LEVEL 2")
                ],
                Folder_order = ["LEVEL 2", "LEVEL 1"]
            };
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.InsertOrReplace(table, typeof(LR2SongDBExtended.playlist));
                foreach (BMSTableEntry entry in table.entries)
                {
                    db.InsertOrReplace(entry, typeof(LR2SongDBExtended.playlist_entry));
                }
            }
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings)
            {
                BMSTables = new ObservableCollection<BMSTable>(new[] { table })
            };

            DateTime lastUpdate = table.last_update;
            IReadOnlyList<PlaylistEntryCommitReceipt> receipts = playlist.CommitPlaylistHeaderEdits(
                new Dictionary<BMSTable, PlaylistHeaderEdit>
                { [table] = new PlaylistHeaderEdit { Fields = PlaylistHeaderFields.CompatPrefix, CompatPrefix = "★" } }, capability: null);
            Assert.AreEqual(lastUpdate, table.last_update);
            Assert.AreEqual(2, receipts.Single().Changes.Length);

            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            string firstFolder = verify.ExecuteScalar<string>("SELECT folder FROM playlist_entry WHERE playlist_id = 7201 AND md5 = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';");
            string secondFolder = verify.ExecuteScalar<string>("SELECT folder FROM playlist_entry WHERE playlist_id = 7201 AND md5 = 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb';");
            CollectionAssert.AreEqual(new[] { "★1", "★2" }, new[] { firstFolder, secondFolder });
            Assert.AreEqual("★", verify.ExecuteScalar<string>("SELECT compat_prefix FROM playlist WHERE playlist_id = 7201;"));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>行未読込の表を保存する前に実DBから行を取得し、未読込を空集合として保存して既存行を消す誤りを検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void CommitBMSTableWithEntriesToDB_HydratesUnloadedEntriesBeforeCommit()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.OperationModeLR2DB = false;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistUpdateTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            const int playlistId = 7251;
            BMSTable persistedTable = new()
            {
                playlist_id = playlistId,
                name = "HydratedTable",
                symbol = "HT",
                Output_dir = "HydratedTable"
            };
            BMSTableEntry persistedEntry = CreateEntry(
                "cccccccccccccccccccccccccccccccc",
                "Hydrated folder");
            persistedEntry.playlist_id = playlistId;
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.InsertOrReplace(persistedTable, typeof(LR2SongDBExtended.playlist));
                db.InsertOrReplace(persistedEntry, typeof(LR2SongDBExtended.playlist_entry));
            }

            BMSTable unloadedTable = new()
            {
                playlist_id = playlistId,
                name = persistedTable.name,
                symbol = persistedTable.symbol,
                Output_dir = persistedTable.Output_dir
            };
            unloadedTable.MarkEntriesNotLoaded();
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath, CustomFolderOutputPhysicalSurface.Empty), uiScheduler: new TestUiScheduler(() => null), settings: testSettings)
            {
                BMSTables = new ObservableCollection<BMSTable>(new[] { unloadedTable })
            };

            Assert.IsFalse(unloadedTable.ArePlaylistEntriesLoaded);
            playlist.CommitBMSTableWithEntriesToDB(unloadedTable);

            Assert.IsTrue(unloadedTable.ArePlaylistEntriesLoaded);
            Assert.AreEqual(1, unloadedTable.entries.Count);
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(
                1L,
                verify.ExecuteScalar<long>(
                    "SELECT COUNT(1) FROM playlist_entry WHERE playlist_id = ? AND md5 = ?;",
                    playlistId,
                    persistedEntry.md5));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

}
