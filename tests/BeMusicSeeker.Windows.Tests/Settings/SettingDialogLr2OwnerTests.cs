using System.IO;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Wpf.Lr2SettingsOwnerTestFixture;

namespace BeMusicSeeker.Tests;

/// <summary>LR2設定と実ライブラリ・出力ownerの接続を検証します。</summary>
/// <remarks>共有 culture・theme・Bass 受付と composition 購読を使うため非並列にします。</remarks>
[TestClass]
[TestCategory("Windows.SettingsCompletion")]
[DoNotParallelize]
public sealed class SettingDialogLr2OwnerTests
{
    private TestWorkspace? ownedWorkspace;

    /// <summary>初期化済みのケース専有媒体だけを返し、constructorでは領域を作りません。</summary>
    private TestWorkspace CaseWorkspace => ownedWorkspace
        ?? throw new InvalidOperationException("ケースの可変媒体はTestInitialize後に利用します。");

    /// <summary>ケースのconstructorと既存field準備が成功した後に可変媒体を所有します。</summary>
    [TestInitialize]
    public void InitializeWorkspace() => ownedWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

    /// <summary>ケース固有の処理と既存finallyが終わった後に、開始済みの所有媒体だけを回収します。</summary>
    [TestCleanup]
    public void CleanupWorkspace() => ownedWorkspace?.Dispose();

    /// <summary>このクラスの準備とモデルで共有するDBの所有者です。</summary>
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>無変更の二周期・Greekのlive表記訂正・ASCIIの次回起動での初検出を分担し、管理表/CLEAR FOLDERの全親とCRCを同じ操作で確定します。fresh起動は全体同期や任意修復による救済と区別します。</summary>
    [TestMethod]
    [DataRow("NormalOutput", "NormalOutput", false)]
    [DataRow("normalOutput", "NormalOutput", true)]
    [DataRow("αOutput", "ΑOutput", false)]
    [DoNotParallelize]
    public void NormalOutputScan_PreservesManagedHierarchyAndConvergesConfirmedPaths(string initialName, string observedName, bool detectOnStartup)
    {
        SettingsChartFileScanner? scanner = null;
        string hash = string.Empty;
        string outsideRow = string.Empty;
        string completedSignature = string.Empty;
        var restartProgress = new System.Collections.Concurrent.ConcurrentQueue<PlaylistSyncProgressSnapshot>();
        string[] stableRows = [];
        Dictionary<string, DateTime> stableFiles = new(StringComparer.Ordinal);
        WithInitializedLr2Owner(CaseWorkspace, (root, values) =>
        {
            string initialBase = Path.Combine(root, initialName);
            // WindowsではCreateDirectoryだけで既存名の大文字小文字が変わらないため、初回の物理表記も揃えます。
            if (!string.Equals(values.LR2CustomFolderOutputBaseDir, initialBase, StringComparison.Ordinal))
            { RenameOutputBase(root, values.LR2CustomFolderOutputBaseDir, initialBase); }
            values.LR2CustomFolderOutputBaseDir = initialBase;
            string pack = Directory.CreateDirectory(Path.Combine(values.LR2CustomFolderOutputBaseDir, "Pack")).FullName;
            File.WriteAllText(Path.Combine(pack, "normal.bms"), BmsLibraryInitializationTestSupport.CreateValidBmsText("Normal output BMS"));
            File.WriteAllText(Path.Combine(values.BMSInstallDir, "song.bms"), BmsLibraryInitializationTestSupport.CreateValidBmsText("Separate BMS root"));
            LR2Config config = TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath);
            config.AddBMSSearchDirectories([values.LR2CustomFolderOutputBaseDir]);
            config.Save(config.ConfigFilePath);
        }, (root, values, composition, shell, factory, failures, dialogs) =>
        {
            BMSLibrary library = factory.CreatedLibrary ?? throw new AssertFailedException();
            BMSPlaylist playlist = factory.CreatedPlaylist ?? throw new AssertFailedException();
            string previousBase = values.LR2CustomFolderOutputBaseDir;
            Assert.AreEqual(Path.Combine(root, initialName), previousBase);
            string currentBase = Path.Combine(root, observedName);
            string previousTable = Path.Combine(previousBase, "Table");
            string currentTable = Path.Combine(currentBase, "Table");
            string chart = Path.Combine(previousBase, "Pack", "normal.bms");
            hash = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(File.ReadAllBytes(chart))).ToLowerInvariant();
            var table = new BMSTable
            {
                playlist_id = 8292,
                name = "Table",
                symbol = "T",
                Output_dir = "Table",
                ignore_folder_output = LR2SongDBExtended.playlist.CustomFolderType.AllFolders
                    & ~LR2SongDBExtended.playlist.CustomFolderType.UserFolder
                    & ~LR2SongDBExtended.playlist.CustomFolderType.ClearFolder,
                entries = [PlaylistTestFixture.CreateEntry(hash, "Folder")],
                Folder_order = ["Folder"]
            };
            playlist.BMSTables.Add(table);
            playlist.CommitBMSTableWithEntriesToDB(table);
            playlist.ReOutputCustomFolder(table);
            string outsidePath = Lr2FolderPath.ToFolderPath(Path.Combine(root, "Outside"));
            string obsoleteParent = Lr2FolderPath.ToFolderPath(Path.Combine(previousBase, "GoneExternal"));
            string obsoleteCustom = Path.Combine(previousBase, "GoneExternal", "external.lr2folder");
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), values.LR2SongDBPath).OpenSongDb())
            {
                foreach (LR2SongDB.folder row in db.Table<LR2SongDB.folder>().ToList().Where(row => IsUnder(row.path, previousTable)))
                { row.adddate = 321; db.InsertOrReplace(row); }
                var outside = new LR2SongDB.folder { path = outsidePath, type = 1, title = "untouched", subtitle = "outside", parent = "outside-parent", date = 10, adddate = null, info_a = "keep" };
                db.InsertOrReplace(outside);
                outsideRow = Newtonsoft.Json.JsonConvert.SerializeObject(outside);
                db.InsertOrReplace(new LR2SongDB.folder { path = obsoleteParent, type = 1, title = "gone parent", date = 10, adddate = 111 });
                db.InsertOrReplace(new LR2SongDB.folder { path = obsoleteCustom, type = 4, title = "gone custom", date = 10, adddate = 222 });
                db.Execute("UPDATE song SET favorite = ?, tag = ?, adddate = ? WHERE hash = ?;", 7, "user-tag", 123, hash);
                completedSignature = "lr2_song_db_sync_v2|appSchema=1|chartInfoSchema=1|chartInfoParser=21|operationModeLR2DB=1";
                Lr2SongDbSyncStatusService.MarkCompleted(db,
                    "generated-complete", library.Lr2SongDbSyncRequestedVersion, DateTime.UtcNow);
                db.Execute("UPDATE lr2_song_db_sync_status SET signature = ?;", completedSignature);
            }
            string[] originalManaged = ReadManaged(composition.DatabaseScope, values, previousTable);
            Assert.IsTrue(originalManaged.Length > 3);
            AssertHierarchy(composition.DatabaseScope, values, previousBase);
            Assert.IsFalse(library.Lr2Synchronization.EvaluateLr2SongDbSyncStatus(true, DateTime.UtcNow).IsNeeded);
            if (detectOnStartup)
            {
                // 稼働中には再走査・保存・再出力せず、物理表記だけを変えてこの寿命を終えます。
                stableRows = originalManaged;
                RenameOutputBase(root, previousBase, currentBase);
                stableFiles = CaptureFileTimes(currentTable);
                return;
            }
            string candidate = Path.Combine(root, "Unconfirmed");
            shell.SettingDialog.BmsRootPathList.Add(candidate);
            BMSLibrary.ScoreSnapshot beforeScore = library.CaptureScoreSnapshotForView();
            long cacheVersion = library.BMSParentFolderListCacheVersion;
            int publications = 0;
            int confirmedNotifications = 0;
            composition.BmsRootRegistrations.Published += (_, _) => publications++;
            shell.SettingDialog.PropertyChanged += (_, args) =>
            { if (args.PropertyName == nameof(SettingsDialogViewModel.ConfirmedBMSDirectories)) { confirmedNotifications++; } };
            bool changed = !string.Equals(previousBase, currentBase, StringComparison.Ordinal);
            if (changed) { RenameOutputBase(root, previousBase, currentBase); }
            (scanner ?? throw new AssertFailedException()).Current = Scan(values, currentBase);
            Task<StartupInitializationResult> diff = shell.ReloadFileDiffAsync();
            TestUiDispatcherHost.AwaitTaskOnDispatcher(diff, "normal-output-file-diff");
            Assert.IsTrue(diff.GetAwaiter().GetResult().RequiredResult.CatalogConvergenceReady);
            Assert.IsFalse(composition.OperationAdmission.IsActive);
            Assert.IsFalse(composition.PlaylistOperationAdmission.IsActive);
            AssertHierarchy(composition.DatabaseScope, values, currentBase);
            string[] afterFirst = ReadManaged(composition.DatabaseScope, values, currentTable);
            if (!changed) { CollectionAssert.AreEqual(originalManaged, afterFirst); }
            AssertConverged(root, values, composition);
            CollectionAssert.Contains(shell.SettingDialog.BmsRootPathList.ToArray(), candidate);
            Assert.AreEqual(beforeScore.SourceGeneration, library.GetScoreRuntimeStateForDiagnostics().SourceGeneration);
            Assert.AreSame(beforeScore.PlayHistorySnapshot, library.CaptureScoreSnapshotForView().PlayHistorySnapshot);
            Assert.AreEqual(changed ? 1 : 0, publications);
            if (changed) { Assert.IsTrue(confirmedNotifications > 0); Assert.IsTrue(library.BMSParentFolderListCacheVersion > cacheVersion); }
            TestUiDispatcherHost.AwaitTaskOnDispatcher(shell.ReloadFileDiffAsync(), "normal-output-second-diff");
            CollectionAssert.AreEqual(afterFirst, ReadManaged(composition.DatabaseScope, values, currentTable));
            Assert.AreEqual(changed ? 1 : 0, publications);
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
            stableRows = afterFirst;
            stableFiles = CaptureFileTimes(currentTable);
            using LR2SongDBExtended statusDb = new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), values.LR2SongDBPath).OpenSongDbReadOnly();
            Assert.AreEqual(1, statusDb.ExecuteScalar<int>("SELECT COUNT(1) FROM playlist_custom_folder_output_status WHERE playlist_id = ? AND output_directory = ?;", table.playlist_id, currentTable));
        }, scannerFactory: (root, values) =>
        {
            string physicalBase = Directory.GetDirectories(root).Single(path =>
                string.Equals(Path.GetFileName(path), observedName, StringComparison.OrdinalIgnoreCase));
            return scanner = new SettingsChartFileScanner(Scan(values, physicalBase));
        }, afterRestart: (root, values, composition, shell, factory, failures, dialogs) =>
        {
            string tableDirectory = Path.Combine(root, observedName, "Table");
            AssertHierarchy(composition.DatabaseScope, values, Path.Combine(root, observedName));
            if (detectOnStartup)
            {
                AssertConverged(root, values, composition);
                Assert.AreEqual(stableRows.Length, ReadManaged(composition.DatabaseScope, values, tableDirectory).Length);
            }
            else
            {
                CollectionAssert.AreEqual(stableRows, ReadManaged(composition.DatabaseScope, values, tableDirectory), "保存済み出力状態が現行のfresh起動でも、初回生成で欠損を隠しません。");
            }
            AssertCompletedRun(composition.DatabaseScope, values);
            PlaylistSyncProgressSnapshot[] repair = [.. restartProgress.Where(progress => progress.Source == "custom_folder_repair")];
            Assert.IsTrue(repair.Length > 0, "起動の修復終端通知を実際に受け取ります。");
            Assert.IsTrue(repair.All(progress => !progress.IsActive && progress.TotalTableCount == 0 && progress.CompletedTableCount == 0),
                "表記訂正を任意repairで救済せず、必要な反映の後では修復対象0になります。");
            foreach ((string path, DateTime timestamp) in stableFiles) { Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path)); }
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
        }, playlistFactory: (composition, profile, library) => new BMSPlaylist(
            new BmsPlaylistLibraryBindings(library), profile.SongDbPath, profile.Lr2ConfigOwner, profile.Lr2ScoreDbPath,
            composition.PlaylistUrlCompletionOptionsProvider, composition.BeatorajaBmtOptionsProvider,
            composition.CustomFolderOutputSettingsProvider, composition.ApplicationPathSnapshot, composition.UiScheduler,
            lr2PlaylistFolderSynchronization: new FixturePlaylistFolderSynchronizationPort(library.Lr2PlaylistFolderSynchronization,
                () => composition.CustomFolderOutputSettingsProvider().LR2CustomFolderOutputBaseDir)),
        beforeRestart: (root, values, shell) =>
        {
            shell.PlaylistWorkspace.PlaylistSyncProgressChanged += (_, change) => restartProgress.Enqueue(change.Snapshot);
            if (!detectOnStartup) { return; }
            string previousBase = Path.Combine(root, initialName);
            Assert.AreEqual(previousBase, values.LR2CustomFolderOutputBaseDir);
            Assert.AreEqual(previousBase, TestSettingsFactory.OpenSettings(Path.Combine(root, "settings", "user.config")).LR2CustomFolderOutputBaseDir);
            CollectionAssert.Contains(TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath).GetBMSSearchDirectoriesForChangeTracking(), previousBase);
            CollectionAssert.AreEqual(stableRows, ReadManaged(MainWindowViewModelTestFactory.GetComposition(shell).DatabaseScope, values, Path.Combine(previousBase, "Table")));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(MainWindowViewModelTestFactory.GetComposition(shell).DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), values.LR2SongDBPath).OpenSongDbReadOnly();
            LR2SongDB.song song = db.Table<LR2SongDB.song>().Single(row => row.hash == hash);
            Assert.AreEqual(Path.Combine(previousBase, "Pack", "normal.bms"), song.path);
            Assert.AreEqual(((int?)7, "user-tag", (int?)123), (song.favorite, song.tag, song.adddate));
            AssertCompletedRun(MainWindowViewModelTestFactory.GetComposition(shell).DatabaseScope, values);
        });

        void AssertConverged(string root, Settings values, ApplicationComposition composition)
        {
            string previousBase = Path.Combine(root, initialName);
            string currentBase = Path.Combine(root, observedName);
            string currentTable = Path.Combine(currentBase, "Table");
            string obsoleteParent = Lr2FolderPath.ToFolderPath(Path.Combine(previousBase, "GoneExternal"));
            string obsoleteCustom = Path.Combine(previousBase, "GoneExternal", "external.lr2folder");
            string outsidePath = Lr2FolderPath.ToFolderPath(Path.Combine(root, "Outside"));
            bool changed = !string.Equals(previousBase, currentBase, StringComparison.Ordinal);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), values.LR2SongDBPath).OpenSongDbReadOnly())
            {
                var rows = db.Table<LR2SongDB.folder>().ToList();
                Assert.IsFalse(rows.Any(row => row.path == obsoleteParent || row.path == obsoleteCustom));
                Assert.AreEqual(outsideRow, Newtonsoft.Json.JsonConvert.SerializeObject(rows.Single(row => row.path == outsidePath)));
                if (changed)
                {
                    Assert.IsFalse(rows.Any(row => row.path.StartsWith(previousBase + Path.DirectorySeparatorChar, StringComparison.Ordinal)));
                    Assert.IsTrue(rows.Where(row => IsUnder(row.path, currentTable)).All(row => row.adddate > 321));
                }
                LR2SongDB.song song = db.Table<LR2SongDB.song>().Single(row => row.hash == hash);
                Assert.AreEqual(Path.Combine(currentBase, "Pack", "normal.bms"), song.path);
                Assert.AreEqual(((int?)7, "user-tag", (int?)123), (song.favorite, song.tag, song.adddate));
            }
            Assert.AreEqual(currentBase, values.LR2CustomFolderOutputBaseDir);
            Assert.AreEqual(currentBase, TestSettingsFactory.OpenSettings(Path.Combine(root, "settings", "user.config")).LR2CustomFolderOutputBaseDir);
            Assert.AreEqual(currentBase, composition.CustomFolderOutputSettingsProvider().LR2CustomFolderOutputBaseDir);
            Assert.AreEqual(currentBase, composition.ResolveLr2Config(values.LR2ConfigXmlPath).Capture().Placement.LR2CustomFolderOutputBaseDir);
            CollectionAssert.Contains(TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath).GetBMSSearchDirectoriesForChangeTracking(), currentBase);
            CollectionAssert.Contains(composition.ResolveLr2Config(values.LR2ConfigXmlPath).Capture().RegisteredRoots.ToArray(), currentBase);
            AssertCompletedRun(composition.DatabaseScope, values);
        }

        void AssertCompletedRun(ApplicationDatabaseScope databaseScope, Settings values)
        {
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), values.LR2SongDBPath).OpenSongDbReadOnly();
            LR2SongDBExtended.lr2_song_db_sync_status status = db.Table<LR2SongDBExtended.lr2_song_db_sync_status>().Single();
            Assert.AreEqual("generated-complete", status.run_id, "強制全体同期で表記訂正を救済しません。");
            Assert.AreEqual(completedSignature, status.signature);
            Assert.AreEqual(Lr2SongDbSyncStatusKind.Completed.ToString(), status.status);
        }

        static Dictionary<string, DateTime> CaptureFileTimes(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.GetLastWriteTimeUtc, StringComparer.Ordinal);

        static void RenameOutputBase(string root, string previousBase, string currentBase)
        {
            var directoryTimes = Directory.GetDirectories(previousBase, "*", SearchOption.AllDirectories).Prepend(previousBase)
                .ToDictionary(path => Path.GetRelativePath(previousBase, path), Directory.GetLastWriteTimeUtc, StringComparer.Ordinal);
            Dictionary<string, DateTime> fileTimes = CaptureFileTimes(previousBase);
            string intermediate = Path.Combine(root, "rename-owned-output");
            Directory.Move(previousBase, intermediate);
            Directory.Move(intermediate, currentBase);
            foreach ((string relative, DateTime timestamp) in directoryTimes)
            { Directory.SetLastWriteTimeUtc(Path.Combine(currentBase, relative), timestamp); }
            foreach ((string path, DateTime timestamp) in fileTimes)
            { Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(Path.Combine(currentBase, Path.GetRelativePath(previousBase, path)))); }
        }

        static bool IsUnder(string path, string directory) => path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        static IChartFileScanner Scan(Settings values, string outputBase) => CapturedChartFileScanner.FromFixture(
            [Path.Combine(values.BMSInstallDir, "song.bms"), Path.Combine(outputBase, "Pack", "normal.bms")],
            new Dictionary<string, IEnumerable<string>>(), [values.BMSInstallDir, outputBase]);
        static string[] ReadManaged(ApplicationDatabaseScope databaseScope, Settings values, string directory)
        {
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), values.LR2SongDBPath).OpenSongDbReadOnly();
            return db.Table<LR2SongDB.folder>().ToList().Where(row => IsUnder(row.path, directory)).OrderBy(row => row.path, StringComparer.Ordinal)
                .Select(Newtonsoft.Json.JsonConvert.SerializeObject).ToArray();
        }
        static void AssertHierarchy(ApplicationDatabaseScope databaseScope, Settings values, string outputBase)
        {
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), values.LR2SongDBPath).OpenSongDbReadOnly();
            var rows = db.Table<LR2SongDB.folder>().ToDictionary(row => row.path, StringComparer.Ordinal);
            Assert.AreEqual(Lr2SongFolderParentNormalizer.RootParentHash, rows[Lr2FolderPath.ToFolderPath(outputBase)].parent);
            string table = Path.Combine(outputBase, "Table");
            Assert.IsTrue(rows.ContainsKey(Lr2FolderPath.ToFolderPath(table)));
            Assert.IsTrue(rows.ContainsKey(Lr2FolderPath.ToFolderPath(Path.Combine(table, "CLEAR FOLDER"))));
            Assert.IsTrue(rows.ContainsKey(Path.Combine(table, "0000.lr2folder")));
            foreach (LR2SongDB.folder row in rows.Values.Where(row => IsUnder(row.path, table)))
            {
                string parent = Path.GetDirectoryName(row.path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? throw new AssertFailedException();
                Assert.IsTrue(rows.ContainsKey(Lr2FolderPath.ToFolderPath(parent)), row.path);
                Assert.AreEqual(Lr2SongFolderParentNormalizer.ComputeDirectoryHash(parent), row.parent, row.path);
            }
        }
    }

    /// <summary>物理列挙の環境依存だけを所有fixtureの実FSへ置き換え、受付検査とDB保存は同じLibraryの実portへ渡します。</summary>
    private sealed class FixturePlaylistFolderSynchronizationPort(ILr2PlaylistFolderSynchronizationPort actual,
        Func<string> outputBase) : ILr2PlaylistFolderSynchronizationPort
    {
        public CustomFolderOutputPhysicalSurface GetCurrentAppManagedCustomFolderOutputPhysicalSurface()
        {
            RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles([outputBase()],
                [new RootFileEnumerationGroup("managed", [".lr2folder"])]);
            Assert.IsTrue(result.Success && result.IsComplete, result.ErrorReason);
            return CustomFolderOutputPhysicalSurface.FromEntries(result.GetEntries("managed"), discoveryComplete: true);
        }

        public Lr2FolderFileDbSyncResult SyncPlaylistLr2FolderFileRows(string operation, Lr2FolderFileDbSyncRequest request,
            LibraryFileMutationCapability mutationCapability)
            => actual.SyncPlaylistLr2FolderFileRows(operation, request, mutationCapability);
    }

    /// <summary>起動XMLに登録済みの管理AをBへ移す前に未確定のユーザー追加・削除の破棄を確認し、その後のC確定でAをユーザー登録へ復活させません。</summary>
    /// <remarks>旧Aの実在だけを条件差とし、実設定保存・出力port・共有profileを動かします。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Lr2OutputConfirmationDiscardsApprovedCandidatesWithoutResurrectingOldOutput(bool keepOldDirectory)
    {
        WithInitializedLr2Owner(CaseWorkspace, (root, values) =>
        {
            LR2Config initial = TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath);
            initial.AddBMSSearchDirectories([values.LR2CustomFolderOutputBaseDir]);
            initial.Save(initial.ConfigFilePath);
        }, (root, values, composition, shell, factory, failures, dialogs) =>
        {
            SettingsDialogViewModel dialog = shell.SettingDialog;
            string original = values.LR2CustomFolderOutputBaseDir;
            string songs = values.BMSInstallDir;
            string staged = Directory.CreateDirectory(Path.Combine(root, "Staged")).FullName;
            dialog.BmsRootPathList.Remove(songs);
            dialog.AddBmsSearchRootPathsAsync([staged]).GetAwaiter().GetResult();
            string destination = Path.Combine(root, "MovedOutput");
            dialog.LR2CustomFolderOutputDir = destination;
            dialog.SelectedBmsSearchRootPath = staged;
            TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.CommitOutputSettingsAsync("normal"), "lr2-output-confirm");
            Assert.AreEqual(1, dialogs.ConfirmationCount, "候補破棄と出力確認を一回で案内します。");
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
            if (keepOldDirectory) { Directory.CreateDirectory(original); }
            else if (Directory.Exists(original)) { Directory.Delete(original); }
            CollectionAssert.AreEqual(new[] { songs }, dialog.AvailableBMSDirectories);
            CollectionAssert.AreEqual(new[] { songs }, dialog.ConfirmedBMSDirectories.ToArray());
            CollectionAssert.DoesNotContain(TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath).GetBMSSearchDirectoriesForChangeTracking(), staged);
            dialog.CancelBmsRoots();
            CollectionAssert.AreEqual(new[] { songs }, dialog.AvailableBMSDirectories);
            string added = Directory.CreateDirectory(Path.Combine(root, "C")).FullName;
            dialog.AddBmsSearchRootPathsAsync([added]).GetAwaiter().GetResult();
            TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.CommitBmsRootsAsync(), "lr2-user-confirm");
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
            string[] saved = TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath).GetBMSSearchDirectoriesForChangeTracking().ToArray();
            CollectionAssert.DoesNotContain(saved, original);
            CollectionAssert.Contains(saved, destination);
            CollectionAssert.Contains(saved, added);
            CollectionAssert.DoesNotContain(dialog.AvailableBMSDirectories, original);
            CollectionAssert.Contains((factory.CreatedLibrary ?? throw new AssertFailedException()).Lr2Synchronization.CaptureBmsDirectories().RequestedRoots.ToArray(), added);
        });
    }

    /// <summary>未完了の実DBで検索ルートを確定し、稼働中の再初期化も行います。両方がL/P内で差分を反映し、既存の全体同期記録を維持します。</summary>
    [TestMethod]
    public void Lr2DailySettingsRootAndReinitializeApplyLocalChangesWithIncompleteRun()
    {
        SettingsChartFileScanner? scanner = null;
        WithInitializedLr2Owner(CaseWorkspace, (_, values) =>
        {
            File.WriteAllText(Path.Combine(values.BMSInstallDir, "initial.bms"), BmsLibraryInitializationTestSupport.CreateValidBmsText("Initial BMS"));
        }, (root, values, composition, shell, factory, failures, _) =>
        {
            BMSLibrary library = factory.CreatedLibrary ?? throw new AssertFailedException();
            BMSPlaylist playlist = factory.CreatedPlaylist ?? throw new AssertFailedException();
            SettingsChartFileScanner scans = scanner ?? throw new AssertFailedException();
            var gateway = new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), values.LR2SongDBPath);
            string initial = Path.Combine(values.BMSInstallDir, "initial.bms");
            string addedRoot = Directory.CreateDirectory(Path.Combine(root, "Added")).FullName;
            string addedFolder = Directory.CreateDirectory(Path.Combine(addedRoot, "Pack")).FullName;
            string added = Path.Combine(addedFolder, "added.bms");
            File.WriteAllText(added, BmsLibraryInitializationTestSupport.CreateValidBmsText("Added by settings"));
            ChartFileSnapshot addedChart = ChartFileContentReader.ReadSnapshot(added);
            var table = new BMSTable
            {
                playlist_id = 8293,
                name = "Daily",
                symbol = "D",
                Output_dir = "Daily",
                ignore_folder_output = LR2SongDBExtended.playlist.CustomFolderType.AllFolders & ~LR2SongDBExtended.playlist.CustomFolderType.UserFolder,
                entries = [PlaylistTestFixture.CreateEntry(addedChart.Md5, "Daily Folder")],
                Folder_order = ["Daily Folder"]
            };
            playlist.BMSTables.Add(table);
            playlist.CommitBMSTableWithEntriesToDB(table);
            playlist.ReOutputCustomFolder(table);
            string generated = Path.Combine(values.LR2CustomFolderOutputBaseDir, "Daily", "0000.lr2folder");
            Assert.IsTrue(File.Exists(generated));
            using (LR2SongDBExtended db = gateway.OpenSongDb())
            {
                Lr2SongDbSyncStatusService.MarkIncomplete(db, "previous-settings-run", 1, 2, "input_surface", "previous shutdown", DateTime.UtcNow);
            }
            string previousRun = ReadRunRecord();
            int requestedVersion = library.Lr2SongDbSyncRequestedVersion;
            int completedVersion = library.Lr2SongDbSyncCompletedVersion;
            Assert.IsTrue(library.Lr2Synchronization.EvaluateLr2SongDbSyncStatus(true, DateTime.UtcNow).IsNeeded);

            var scanAdmissions = new System.Collections.Concurrent.ConcurrentQueue<(bool BothHeld, Task LibraryRelease, Task PlaylistRelease)>();
            scans.RootsObserved = roots =>
            {
                if (roots.Contains(addedRoot, StringComparer.OrdinalIgnoreCase))
                {
                    // 再初期化後の保守も受付を取得するため、走査を所有した操作固有の解放を追います。
                    Task libraryRelease = composition.OperationAdmission.WaitForIdleAsync();
                    Task playlistRelease = composition.PlaylistOperationAdmission.WaitForIdleAsync();
                    scanAdmissions.Enqueue((!libraryRelease.IsCompleted && !playlistRelease.IsCompleted, libraryRelease, playlistRelease));
                }
            };
            scans.Current = CapturedChartFileScanner.FromFixture([initial, added], new Dictionary<string, IEnumerable<string>>(),
                [values.BMSInstallDir, addedRoot]);
            SettingsDialogViewModel dialog = shell.SettingDialog;
            TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.AddBmsSearchRootPathsAsync([addedRoot]), "lr2-daily-add-root");
            TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.CommitBmsRootsAsync(), "lr2-daily-confirm-root");
            CollectionAssert.Contains(dialog.ConfirmedBMSDirectories.ToArray(), addedRoot);
            AssertChange(added, "Added by settings", addedChart);

            DateTime oldTime = File.GetLastWriteTimeUtc(added);
            File.WriteAllText(added, BmsLibraryInitializationTestSupport.CreateValidBmsText("Protected existing change"));
            File.SetLastWriteTimeUtc(added, oldTime.AddSeconds(2));
            string reinitializeFolder = Directory.CreateDirectory(Path.Combine(addedRoot, "ReinitializePack")).FullName;
            string reinitialized = Path.Combine(reinitializeFolder, "new.bms");
            File.WriteAllText(reinitialized, BmsLibraryInitializationTestSupport.CreateValidBmsText("Added during reinitialize"));
            ChartFileSnapshot reinitializedChart = ChartFileContentReader.ReadSnapshot(reinitialized);
            table.entries = [PlaylistTestFixture.CreateEntry(reinitializedChart.Md5, "Daily Folder")];
            playlist.CommitBMSTableWithEntriesToDB(table);
            File.Delete(generated);
            scans.Current = CapturedChartFileScanner.FromFixture([initial, added, reinitialized], new Dictionary<string, IEnumerable<string>>(),
                [values.BMSInstallDir, addedRoot]);
            TestUiDispatcherHost.AwaitTaskOnDispatcher(shell.ReinitializeLibraryAsync(), "lr2-daily-reinitialize");
            AssertChange(reinitialized, "Added during reinitialize", reinitializedChart);
            Assert.IsTrue(File.Exists(generated));
            using (LR2SongDBExtended db = gateway.OpenSongDbReadOnly())
            {
                Assert.AreEqual("Added by settings", db.Find<LR2SongDB.song>(added).title, "未完了DBの既存譜面行は保護します。");
            }

            void AssertChange(string path, string title, ChartFileSnapshot chart)
            {
                Assert.IsFalse(scanAdmissions.IsEmpty);
                while (scanAdmissions.TryDequeue(out (bool BothHeld, Task LibraryRelease, Task PlaylistRelease) scan))
                {
                    Assert.IsTrue(scan.BothHeld, path);
                    Assert.IsTrue(scan.LibraryRelease.IsCompletedSuccessfully, path);
                    Assert.IsTrue(scan.PlaylistRelease.IsCompletedSuccessfully, path);
                }
                Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
                Assert.AreEqual(requestedVersion, library.Lr2SongDbSyncRequestedVersion);
                Assert.AreEqual(completedVersion, library.Lr2SongDbSyncCompletedVersion);
                Assert.AreEqual(previousRun, ReadRunRecord());
                Assert.AreEqual("Daily", library.GetPlaylistReferenceDisplay(chart.Md5, chart.Sha256).Names);
                using LR2SongDBExtended db = gateway.OpenSongDbReadOnly();
                Assert.AreEqual(title, db.Find<LR2SongDB.song>(path).title);
                string folder = Path.GetDirectoryName(path) ?? throw new AssertFailedException();
                Assert.IsNotNull(db.Find<LR2SongDB.folder>(Lr2FolderPath.ToFolderPath(folder)));
                Assert.IsNotNull(db.Find<LR2SongDB.folder>(generated));
            }

            string ReadRunRecord()
            {
                using LR2SongDBExtended db = gateway.OpenSongDbReadOnly();
                return Newtonsoft.Json.JsonConvert.SerializeObject(
                    db.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName));
            }
        }, scannerFactory: (_, values) => scanner = new SettingsChartFileScanner(CapturedChartFileScanner.FromFixture(
            [Path.Combine(values.BMSInstallDir, "initial.bms")], new Dictionary<string, IEnumerable<string>>(), [values.BMSInstallDir])));
    }

    /// <summary>ユーザー登録Uを通常出力へ採用するときに競合候補を破棄し、Bへ移した後の新しいBMS編集・確定・取消でも旧Uを復活させません。</summary>
    /// <remarks>Uの一般ファイルを実移行後も残し、ディレクトリが消えたために偶然登録されない準備を避けます。</remarks>
    [TestMethod]
    public void Lr2UserRootAdoptionDiscardsCandidatesBeforeMovingOutputAndConfirmingBms()
    {
        WithInitializedLr2Owner(CaseWorkspace, (root, values) =>
        {
            string user = Directory.CreateDirectory(Path.Combine(root, "UserU")).FullName;
            string removed = Directory.CreateDirectory(Path.Combine(root, "RemovedUser")).FullName;
            File.WriteAllText(Path.Combine(user, "general.txt"), "keep general file");
            LR2Config initial = TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath);
            initial.AddBMSSearchDirectories([user, removed]);
            initial.Save(initial.ConfigFilePath);
        }, (root, values, composition, shell, factory, failures, dialogs) =>
        {
            SettingsDialogViewModel dialog = shell.SettingDialog;
            Lr2ConfigOwner owner = composition.ResolveLr2Config(values.LR2ConfigXmlPath);
            string songs = values.BMSInstallDir;
            string user = Path.Combine(root, "UserU");
            string removed = Path.Combine(root, "RemovedUser");
            string added = Directory.CreateDirectory(Path.Combine(root, "AddedUser")).FullName;
            CollectionAssert.Contains(dialog.ConfirmedBMSDirectories.ToArray(), user);
            dialog.BmsRootPathList.Remove(removed);
            dialog.AddBmsSearchRootPathsAsync([added]).GetAwaiter().GetResult();
            dialog.SelectedBmsSearchRootPath = added;
            dialog.LR2CustomFolderOutputDir = user;
            TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.CommitOutputSettingsAsync("normal"), "lr2-adopt-user-output");
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
            Assert.AreEqual(user, values.LR2CustomFolderOutputBaseDir);
            CollectionAssert.AreEqual(new[] { songs, removed }, dialog.AvailableBMSDirectories);
            CollectionAssert.AreEqual(new[] { songs, removed }, dialog.ConfirmedBMSDirectories.ToArray());
            CollectionAssert.Contains(owner.Capture().RegisteredRoots.ToArray(), user);
            CollectionAssert.Contains(owner.CaptureSaved().RegisteredRoots.ToArray(), removed);
            CollectionAssert.DoesNotContain(owner.CaptureSaved().RegisteredRoots.ToArray(), added);
            CollectionAssert.DoesNotContain(TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath).GetBMSSearchDirectoriesForChangeTracking(), added);

            string destination = Path.Combine(root, "OutputB");
            dialog.LR2CustomFolderOutputDir = destination;
            TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.CommitOutputSettingsAsync("normal"), "lr2-move-adopted-user-output");
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
            Assert.AreEqual(destination, values.LR2CustomFolderOutputBaseDir);
            Assert.AreEqual("keep general file", File.ReadAllText(Path.Combine(user, "general.txt")));
            CollectionAssert.AreEqual(new[] { songs, removed }, dialog.AvailableBMSDirectories);
            CollectionAssert.AreEqual(new[] { songs, removed }, dialog.ConfirmedBMSDirectories.ToArray());
            CollectionAssert.DoesNotContain(owner.Capture().RegisteredRoots.ToArray(), user);
            CollectionAssert.DoesNotContain(owner.CaptureSaved().RegisteredRoots.ToArray(), user);
            CollectionAssert.Contains(owner.CaptureSaved().RegisteredRoots.ToArray(), removed);
            CollectionAssert.DoesNotContain(owner.CaptureSaved().RegisteredRoots.ToArray(), added);
            CollectionAssert.DoesNotContain(TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath).GetBMSSearchDirectoriesForChangeTracking(), user);

            dialog.BmsRootPathList.Remove(removed);
            dialog.AddBmsSearchRootPathsAsync([added]).GetAwaiter().GetResult();
            TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.CommitBmsRootsAsync(), "lr2-confirm-new-user-roots");
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
            CollectionAssert.AreEqual(new[] { songs, added }, dialog.ConfirmedBMSDirectories.ToArray());
            CollectionAssert.AreEqual(new[] { songs, added }, dialog.AvailableBMSDirectories);
            foreach (IReadOnlyList<string> roots in new[] { owner.Capture().RegisteredRoots, owner.CaptureSaved().RegisteredRoots,
                TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath).GetBMSSearchDirectoriesForChangeTracking() })
            {
                CollectionAssert.DoesNotContain(roots.ToArray(), user);
                CollectionAssert.DoesNotContain(roots.ToArray(), removed);
                CollectionAssert.Contains(roots.ToArray(), destination);
                CollectionAssert.Contains(roots.ToArray(), added);
            }
            string cancelled = Directory.CreateDirectory(Path.Combine(root, "CancelledUser")).FullName;
            dialog.BmsRootPathList.Remove(songs);
            dialog.AddBmsSearchRootPathsAsync([cancelled]).GetAwaiter().GetResult();
            dialog.CancelBmsRoots();
            CollectionAssert.AreEqual(new[] { songs, added }, dialog.AvailableBMSDirectories);
            CollectionAssert.DoesNotContain(dialog.AvailableBMSDirectories, user);
            CollectionAssert.DoesNotContain(owner.CaptureSaved().RegisteredRoots.ToArray(), cancelled);
            Assert.AreEqual("keep general file", File.ReadAllText(Path.Combine(user, "general.txt")));
        });
    }

    /// <summary>XMLだけBMS Bへ成功した後の実ROOT表G削除が公開Aを保ち、最新候補の両媒体再保存でBを公開してGを復活させません。</summary>
    [TestMethod]
    public void Lr2PartialBmsSaveRetainsDeletedManagedRootThroughExplicitRetry()
    {
        WithInitializedLr2Owner(CaseWorkspace, null, (root, values, composition, shell, factory, failures, dialogs) =>
        {
            BMSPlaylist playlist = factory.CreatedPlaylist ?? throw new AssertFailedException();
            BMSLibrary library = factory.CreatedLibrary ?? throw new AssertFailedException();
            Lr2ConfigOwner owner = composition.ResolveLr2Config(values.LR2ConfigXmlPath);
            string original = values.BMSInstallDir;
            string added = Directory.CreateDirectory(Path.Combine(root, "B")).FullName;
            var table = new BMSTable { playlist_id = 8281, name = "Managed", Output_dir = "Managed", is_root_folder = true, entries = [] };
            playlist.BMSTables.Add(table);
            playlist.CommitBMSTableHeadersToDB([table]);
            playlist.SyncCustomFolderOutputSearchRootsAfterSettingsChange(values.LR2CustomFolderOutputBaseDirRootType);
            string managed = Path.Combine(values.LR2CustomFolderOutputBaseDirRootType, "Managed");
            CollectionAssert.Contains(owner.Capture().RegisteredRoots.ToArray(), managed);
            SettingsDialogViewModel dialog = shell.SettingDialog;
            dialog.BmsRootPathList.Remove(original);
            dialog.AddBmsSearchRootPathsAsync([added]).GetAwaiter().GetResult();
            dialog.ReplacementBmsInstallDir = added;
            string settingsPath = Path.Combine(root, "settings", "user.config");
            using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            { TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.CommitBmsRootsAsync(), "lr2-xml-only"); }
            Assert.AreEqual(1, failures.Count);
            CollectionAssert.Contains(owner.CaptureSaved().RegisteredRoots.ToArray(), added);
            CollectionAssert.Contains(owner.Capture().RegisteredRoots.ToArray(), original);
            CollectionAssert.DoesNotContain(owner.Capture().RegisteredRoots.ToArray(), added);
            var removal = new PlaylistRemovalWorkflowOwner(dialogs, () => playlist, () => library, () => owner, composition.CustomFolderOutputSettingsProvider);
            TestUiDispatcherHost.AwaitTaskOnDispatcher(removal.RemoveTreeTableAsync(table, () => { }), "lr2-managed-remove");
            CollectionAssert.DoesNotContain(owner.CaptureSaved().RegisteredRoots.ToArray(), managed);
            CollectionAssert.DoesNotContain(owner.Capture().RegisteredRoots.ToArray(), managed);
            CollectionAssert.Contains(owner.CaptureSaved().RegisteredRoots.ToArray(), added);
            CollectionAssert.Contains(owner.Capture().RegisteredRoots.ToArray(), original);
            TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.CommitBmsRootsAsync(), "lr2-explicit-retry");
            Assert.AreEqual(1, failures.Count, string.Join(Environment.NewLine, failures));
            CollectionAssert.Contains(owner.Capture().RegisteredRoots.ToArray(), added);
            CollectionAssert.DoesNotContain(owner.Capture().RegisteredRoots.ToArray(), original);
            CollectionAssert.DoesNotContain(owner.Capture().RegisteredRoots.ToArray(), managed);
            CollectionAssert.DoesNotContain(TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath).GetBMSSearchDirectoriesForChangeTracking(), managed);
        });
    }

    /// <summary>環境不足で未構築の状態から設定を確定して最初に開くと、保存したBMS登録を引き継ぎ、未完了の全体同期も終えます。</summary>
    [TestMethod]
    public void Lr2InitialSettingsSaveIsInheritedByFirstLibraryConstruction()
    {
        WithInitializedLr2Owner(CaseWorkspace, (_, values) =>
        {
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), values.LR2SongDBPath);
            gateway.EnsureAppOwnedSchema();
            using LR2SongDBExtended db = gateway.OpenSongDb();
            Lr2SongDbSyncStatusService.MarkIncomplete(db, "previous-initial-run", 1, 2, "input_surface", "previous shutdown", DateTime.UtcNow);
        }, (root, values, composition, shell, factory, failures, dialogs) =>
        {
            string added = Path.Combine(root, "InitialB");
            BMSLibrary library = factory.CreatedLibrary ?? throw new AssertFailedException();
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
            CollectionAssert.Contains(library.Lr2Synchronization.CaptureBmsDirectories().RequestedRoots.ToArray(), added);
            CollectionAssert.Contains(TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath).GetBMSSearchDirectoriesForChangeTracking(), added);
            Assert.IsTrue(library.Lr2SongDbSyncRequestedVersion > 0);
            Assert.AreEqual(library.Lr2SongDbSyncRequestedVersion, library.Lr2SongDbSyncCompletedVersion);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true),
                values.LR2SongDBPath).OpenSongDbReadOnly();
            LR2SongDBExtended.lr2_song_db_sync_status run = db.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName);
            Assert.AreEqual("Completed", run.status);
            Assert.AreNotEqual("previous-initial-run", run.run_id);
        }, initializeFirst: async (root, values, shell, dialogs) =>
        {
            string install = values.BMSInstallDir;
            string unavailable = Path.Combine(root, "UnavailableInstall");
            Directory.Move(install, unavailable);
            try
            {
                Assert.IsFalse(await shell.InitializeAsync());
                Assert.IsFalse(shell.HasActiveLibraryProfile);
                Assert.IsTrue(dialogs.MessageRequests.Count > 0);
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                    values.LR2SongDBPath).OpenSongDbReadOnly();
                Assert.AreEqual("previous-initial-run",
                    db.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName).run_id);
            }
            finally
            {
                Directory.Move(unavailable, install);
            }

            SettingsDialogViewModel dialog = shell.SettingDialog;
            dialog.SetPresentationActive(true);
            string added = Directory.CreateDirectory(Path.Combine(root, "InitialB")).FullName;
            await dialog.AddBmsSearchRootPathsAsync([added]);
            await dialog.CommitBmsRootsAsync();
            CollectionAssert.Contains(TestLr2ConfigFactory.Load(values.LR2ConfigXmlPath).GetBMSSearchDirectoriesForChangeTracking(), added);
            File.WriteAllText(values.LR2ConfigXmlPath, "<external-broken");
            await dialog.StartConfirmedEnvironmentAsync();
            return shell.IsInitializationCompleted && shell.HasActiveLibraryProfile;
        });
    }

    /// <summary>同じルート・XMLの再選択、取消、再表示は、外部XML内容とxml/xmhの新しい更新日時を採用しません。</summary>
    [TestMethod]
    public void Lr2AdoptedEnvironmentIgnoresExternalXmlAndTimestampChanges()
    {
        WithInitializedLr2Owner(CaseWorkspace, null, (root, values, composition, shell, factory, failures, dialogs) =>
        {
            string adopted = values.LR2ConfigXmlPath;
            string alternative = Path.Combine(Path.GetDirectoryName(adopted) ?? throw new AssertFailedException(), "config.xmh");
            string externalRoot = Directory.CreateDirectory(Path.Combine(root, "External")).FullName;
            string external = "<config><player><id>external</id></player><jukebox><path>" + System.Security.SecurityElement.Escape(externalRoot) + "</path></jukebox></config>";
            File.WriteAllText(adopted, external);
            File.WriteAllText(alternative, external);
            File.SetLastWriteTimeUtc(adopted, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(alternative, new DateTime(2002, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            SettingsDialogViewModel dialog = shell.SettingDialog;
            dialog.LR2RootPath = values.LR2RootPath + Path.DirectorySeparatorChar;
            Assert.AreEqual(adopted, dialog.LR2ConfigXmlPath);
            Assert.IsFalse(dialog.HasEnvironmentChanges);
            dialog.SelectLr2DetailPathAsync(nameof(SettingsDialogViewModel.LR2ConfigXmlPath), adopted).GetAwaiter().GetResult();
            dialog.CancelEnvironment();
            dialog.CancelBmsRoots();
            dialog.SetPresentationActive(false);
            dialog.RequestOpen();
            dialog.SetPresentationActive(true);
            CollectionAssert.DoesNotContain(dialog.AvailableBMSDirectories, externalRoot);
            CollectionAssert.Contains(dialog.AvailableBMSDirectories, values.BMSInstallDir);
            Assert.AreNotEqual("external", composition.ResolveLr2Config(adopted).Capture().PlayerId);
            Assert.AreEqual(adopted, dialog.LR2ConfigXmlPath);
            Assert.IsFalse(dialog.HasLr2PathSelectionError);
        });
    }
}
