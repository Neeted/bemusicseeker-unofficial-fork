using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using static BeMusicSeeker.TestSupport.Components.BmsLibraryInitializationTestSupport;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;
namespace BeMusicSeeker.Tests;


[TestClass]
public sealed partial class BmsLibraryInitializationInstallTests
{
    private TestWorkspace? ownedWorkspace;

    /// <summary>ケース開始後だけ利用できる、可変ファイル領域の所有者です。</summary>
    private TestWorkspace CaseWorkspace => ownedWorkspace
        ?? throw new InvalidOperationException("ケースの可変媒体はTestInitialize後に利用します。");

    /// <summary>constructorと既存field準備の成功後にケース専有領域を取得します。</summary>
    [TestInitialize]
    public void InitializeWorkspace() => ownedWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

    /// <summary>既存finallyと接続・Task終端の後にケース専有領域を回収します。</summary>
    [TestCleanup]
    public void CleanupWorkspace() => ownedWorkspace?.Dispose();

    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>
    /// 保存済み親子重複を起動で単体と子作品へ整理しても自動推定せず、手動要求では実ライブラリの導入先へ推定できる。
    /// </summary>
    /// <remarks>実ライブラリの起動入口・DB・物理入力・通知を接続し、処理段階を跨ぐ確定と受付の保証を確認する。</remarks>
    [TestMethod]
    public async Task Initialize_RestoresPendingWithoutAutomaticEstimationAndAllowsManualEstimation()
    {

        string root = Path.Combine(CaseWorkspace.RootDirectory, nameof(BmsLibraryInitializationInstallTests), Guid.NewGuid().ToString("N"));
        string installed = Path.Combine(root, "Library", "Song");
        string pending = Path.Combine(root, "Pending");
        Directory.CreateDirectory(installed);
        Directory.CreateDirectory(pending);
        string installedChart = Path.Combine(installed, "chart.bms");
        string pendingChart = Path.Combine(pending, "diff.bms");
        string child = Path.Combine(pending, "Child");
        Directory.CreateDirectory(child);
        File.WriteAllText(Path.Combine(child, "child.bms"), CreateValidBmsText("Child"), Encoding.ASCII);
        string songDb = Path.Combine(root, "song.db");
        File.WriteAllText(installedChart, CreateValidBmsText("Song"), Encoding.ASCII);
        File.WriteAllText(pendingChart, CreateValidBmsText("Song") + "#PLAYLEVEL 12\r\n", Encoding.ASCII);
        File.WriteAllBytes(Path.Combine(installed, "sound.wav"), [1]);
        File.WriteAllBytes(songDb, []);
        var backgroundWork = new ConcurrentQueue<Func<Task>>();
        var observer = new CountingInstallEstimationObserver();
        TestBmsLibrary? library = null;
        try
        {
            ExecuteSongDbFixtureTransaction(databaseScope, songDb, connection =>
            {
                connection.CreateTable<LR2SongDBExtended.install>();
                connection.InsertOrReplace(new LR2SongDBExtended.install { path = pending, delete_parent = false });
                connection.InsertOrReplace(new LR2SongDBExtended.install { path = child, delete_parent = true });
            });
            var options = new BmsLibraryOptionsSnapshot
            {
                OperationModeLR2DB = false,
                ScanBmsFilesOnStartup = true,
                PendingInstallEstimateMaxParallelPackages = 1
            };
            library = new TestBmsLibrary(databaseScope, songDb, null, null, null, new RecordingDialogService(),
                new TestUiScheduler(() => null), () => options,
                CapturedChartFileScanner.FromFixture([installedChart],
                    new Dictionary<string, IEnumerable<string>>
                    {
                        [installed] = ["sound.wav"]
                    }, [installed]), observer, settings: TestBmsFactory.CreateRootSettings([Path.Combine(root, "Library")]))
            {

                StartupBackgroundTaskScheduler = (_, _, _, work) =>
                {
                    backgroundWork.Enqueue(work);
                    return true;
                }
            };
            int pendingPublications = 0;
            bool admissionHeldAtPendingPublication = false;
            library.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(BMSLibrary.ChartPackagesPending)) { return; }
                pendingPublications++;
                admissionHeldAtPendingPublication |= library.OperationAdmission.IsActive
                    || library.Lr2Synchronization.PlaylistOperationAdmission.IsActive;
            };
            library.Initialize(null, null, BMSLibrary.LibraryInitializeMode.Startup);
            Assert.IsTrue(pendingPublications > 0);
            Assert.IsFalse(admissionHeldAtPendingPublication, "同期公開入口の必須通知は自有L/Pの解放後です。");
            Assert.IsFalse(library.GetInstallEstimationProgressSnapshot().IsActive);
            while (backgroundWork.TryDequeue(out Func<Task>? work))
            {
                await work();
            }
            Assert.AreEqual(0, observer.StartedCount, "復元と必須背景更新では評価を開始しません。");
            Assert.AreEqual(2, library.ChartPackagesPending.Count);
            ChartPackage restored = library.ChartPackagesPending.Single(package => package.path == pendingChart);
            Assert.IsTrue(library.ChartPackagesPending.Single(package => package.path == child).delete_parent);
            using (LR2SongDBExtended restoredDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDb).OpenSongDbReadOnly())
            {
                CollectionAssert.AreEquivalent(new[] { pendingChart, child }, restoredDb.Table<LR2SongDBExtended.install>().Select(row => row.path).ToArray());
            }
            Assert.IsTrue(restored.ChartEntries.All(entry => string.IsNullOrEmpty(entry.Chart.InstallDestination)));

            library.SearchEstimatedInstallationDirectory(restored);

            Assert.AreEqual(installed, restored.ChartEntries.Single().Chart.InstallDestination);
        }
        finally
        {
            while (backgroundWork.TryDequeue(out Func<Task>? work))
            {
                await work();
            }
            library?.RequestShutdown("startup-pending-restore-test");
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class CountingInstallEstimationObserver : IInstallEstimationExecutionObserver
    {
        internal int StartedCount;

        public IDisposable BeginWorkItem(InstallEstimationWorkItemObservation observation)
        {
            Interlocked.Increment(ref StartedCount);
            return new Scope();
        }

        public void ObserveProgress(InstallEstimationProgressObservation observation) { }

        public void ObserveResultApplied(InstallEstimationAppliedObservation observation) { }

        private sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }
    }

    /// <summary>
    /// 導入BMSの保存でLR2のfolder・parent hashを生成し、immutable入力を変えず表示folderをdirectory名から復元する。
    /// </summary>
    [TestMethod]
    public void UpsertSongs_FillsLr2FolderAndParentForInstalledBmsRows()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string chartDirectoryPath = Path.Combine(lr2RootPath, "Installed");
            Directory.CreateDirectory(chartDirectoryPath);
            string bmsPath = Path.Combine(chartDirectoryPath, "chart.bms");
            File.WriteAllText(bmsPath, CreateValidBmsText("Installed"), Encoding.ASCII);
            using (LR2SongDBExtended songDbConnection = databaseScope.OpenSongWrite(songDbPath))
            {
                songDbConnection.CreateTable<LR2SongDB.song>();
            }

            ChartFile file = ChartTestValues.Empty() with
            {
                Path = bmsPath,
                Folder = null
            };
            file = file with { Md5 = "cccccccccccccccccccccccccccccccc" };

            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs([file]);

            Assert.IsNull(file.Folder, "生成列の保存は捕捉済みの共通入力を書き換えません。");
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDB.song stored = verify.Table<LR2SongDB.song>().Single();
            Assert.AreEqual(bmsPath, stored.path);
            Assert.AreEqual(file.Md5, stored.hash);
            Assert.AreEqual(Lr2SongFolderParentNormalizer.ComputeDirectoryHash(chartDirectoryPath), stored.folder);
            Assert.AreEqual(Lr2SongFolderParentNormalizer.ComputeDirectoryHash(lr2RootPath), stored.parent);
            ChartFile projected = ChartSongStorageMapping.FromBmsRow(stored);
            Assert.AreEqual("Installed", projected.Folder, "表示用FolderはLR2の保存hashから逆算しません。");
            Assert.IsNull(file.Folder);
        });
    }

    /// <summary>
    /// CP932不能な導入pathもDBへ保存し、旧入力を書き換えず現在所持集合へpath互換警告を公開する。
    /// </summary>
    [TestMethod]
    public void UpsertSongs_PreservesShiftJisUnsupportedInstalledBmsRowsWithWarning()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string chartDirectoryPath = Path.Combine(lr2RootPath, "Installed😀");
            Directory.CreateDirectory(chartDirectoryPath);
            string bmsPath = Path.Combine(chartDirectoryPath, "chart.bms");
            File.WriteAllText(bmsPath, CreateValidBmsText("Installed Emoji"), Encoding.ASCII);
            using (LR2SongDBExtended songDbConnection = databaseScope.OpenSongWrite(songDbPath))
            {
                songDbConnection.CreateTable<LR2SongDB.song>();
            }

            ChartFile file = ChartTestValues.Empty() with
            {
                Path = bmsPath,
                Folder = null
            };
            file = file with { Md5 = "dddddddddddddddddddddddddddddddd" };

            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs([file]);

            Assert.IsNull(file.Folder);
            Assert.AreEqual(0, file.Warnings.Count, "保存による旧入力への警告書戻しを行いません。");
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDB.song stored = verify.Table<LR2SongDB.song>().Single();
            Assert.AreEqual(bmsPath, stored.path);
            Assert.AreEqual(file.Md5, stored.hash);
            Assert.IsNull(stored.parent);
            var currentOwner = new CatalogOwnedCollectionOwner();
            currentOwner.ReplaceCharts([ChartSongStorageMapping.FromBmsRow(stored)], []);
            ChartFile current = currentOwner.BmsRows.Single();
            Assert.IsTrue(current.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2PathEncodingUnsupported));
            Assert.AreEqual(bmsPath, current.Path);
            Assert.AreEqual(file.Md5, current.Md5);
            Assert.AreEqual(0, file.Warnings.Count);
        });
    }

    /// <summary>
    /// 導入BMSの生成列だけを更新してtitle・hash・日時を反映し、favorite・txt・adddate・tagの利用者指定値を維持する。
    /// </summary>
    [TestMethod]
    public void UpsertSongs_UpdatesGeneratedColumnsWithoutOverwritingUserSongColumns()
    {
        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string chartDirectoryPath = Path.Combine(lr2RootPath, "MergeSong");
            Directory.CreateDirectory(chartDirectoryPath);
            string bmsPath = Path.Combine(chartDirectoryPath, "chart.bms");
            File.WriteAllText(bmsPath, CreateValidBmsText("Updated Title"), Encoding.ASCII);
            using (LR2SongDBExtended songDbConnection = databaseScope.OpenSongWrite(songDbPath))
            {
                songDbConnection.RunInTransaction(() =>
                {
                    songDbConnection.CreateTable<LR2SongDB.song>();
                    ChartFile existing = ChartTestValues.Empty() with
                    {
                        Path = bmsPath,
                        Date = 100,
                        AddDate = 12345,
                        Tag = "user-tag"
                    };
                    existing = existing with { Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" };
                    existing = existing with { Favorite = 7 };
                    existing = existing with { Txt = 1 };
                    songDbConnection.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(existing), typeof(LR2SongDB.song));
                });
            }

            ChartFile updated = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsPath));
            updated = updated with { Date = 200 };

            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs([updated]);

            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDB.song row = verify.Table<LR2SongDB.song>().Single();
            Assert.AreEqual(bmsPath, row.path);
            Assert.AreEqual("Updated Title", row.title);
            Assert.AreEqual(updated.Md5, row.hash);
            Assert.AreEqual(200, row.date);
            Assert.AreEqual(7, row.favorite);
            Assert.AreEqual(1, row.txt);
            Assert.AreEqual(12345, row.adddate);
            Assert.AreEqual("user-tag", row.tag);
        });
    }

    /// <summary>
    /// directoryと単独BMSのpendingを復元して既導入・単独警告を各譜面へ付け、存在しないpackageだけを退役する。
    /// </summary>
    [TestMethod]
    public void LoadInstallTable_InitializesPendingWarningsAndCounts()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string directoryPackagePath = Path.Combine(lr2RootPath, "PendingDir");
            Directory.CreateDirectory(directoryPackagePath);
            string directoryChartPath = Path.Combine(directoryPackagePath, "dir_chart.bms");
            File.WriteAllText(directoryChartPath, "#PLAYER 1\r\n#TITLE Dir\r\n");

            string singleFileDirectoryPath = Path.Combine(lr2RootPath, "Single");
            Directory.CreateDirectory(singleFileDirectoryPath);
            string singleFileChartPath = Path.Combine(singleFileDirectoryPath, "single_chart.bms");
            File.WriteAllText(singleFileChartPath, "#PLAYER 1\r\n#TITLE Single\r\n");

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDBExtended.install>();
                    songDb.InsertOrReplace(new ChartPackage
                    {
                        path = directoryPackagePath,
                        delete_parent = false
                    }, typeof(LR2SongDBExtended.install));
                    songDb.InsertOrReplace(new ChartPackage
                    {
                        path = singleFileChartPath,
                        delete_parent = false
                    }, typeof(LR2SongDBExtended.install));
                    songDb.InsertOrReplace(new ChartPackage
                    {
                        path = Path.Combine(lr2RootPath, "MissingPkg"),
                        delete_parent = false
                    }, typeof(LR2SongDBExtended.install));
                });
            }

            string installedHash = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(directoryChartPath)).Md5;
            var service = new BmsLibraryInitializationService();

            InstallTableLoadResult result = service.LoadInstallTable(
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath),
                [],
                chart => string.Equals(chart?.Md5, installedHash, StringComparison.OrdinalIgnoreCase));

            Assert.AreEqual(2, result.PendingPackages.Count);
            Assert.AreEqual(1, result.InstallPathsToDelete.Count);
            Assert.AreEqual(1, result.InstalledWarningCount);
            Assert.AreEqual(1, result.SingleFileWarningCount);
            Assert.AreEqual(0, result.StrictWarningCount);
            Assert.IsTrue(result.LoadMs >= 0);
            Assert.IsTrue(result.WarningInitMs >= 0);
            Assert.IsTrue(result.TotalMs >= 0);
            ChartPackage installedWarningPackage = result.PendingPackages.Single(pkg => pkg.path.Equals(directoryPackagePath, StringComparison.OrdinalIgnoreCase));
            ChartPackage singleFileWarningPackage = result.PendingPackages.Single(pkg => pkg.path.Equals(singleFileChartPath, StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(installedWarningPackage.ChartEntries[0].Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled));
            Assert.IsTrue(singleFileWarningPackage.ChartEntries[0].Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.SingleBmsFile));
        });
    }

    /// <summary>
    /// 登録root内の旧pendingを公開前に退役し、後のroot追加も反映しながら物理sourceとcatalog行を維持する。
    /// </summary>
    [TestMethod]
    public void ReloadInstallTable_ExcludesRegisteredRootsBeforePendingPublicationAndPreservesSources()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string registeredRoot = Path.Combine(lr2RootPath, "Library");
            string nestedDirectory = Path.Combine(registeredRoot, "Song");
            string outsideDirectory = Path.Combine(lr2RootPath, "Library-pending");
            string remainingDirectory = Path.Combine(lr2RootPath, "Downloads");
            string[] packageDirectories = [registeredRoot, nestedDirectory, outsideDirectory, remainingDirectory];
            var chartContents = new Dictionary<string, string>();
            foreach (string directory in packageDirectories)
            {
                Directory.CreateDirectory(directory);
                string chartPath = Path.Combine(directory, "chart.bms");
                string content = CreateValidBmsText(Path.GetFileName(directory));
                File.WriteAllText(chartPath, content, Encoding.ASCII);
                chartContents.Add(chartPath, content);
            }
            string nestedChartPath = Path.Combine(nestedDirectory, "chart.bms");
            string nestedAlias = Path.Combine(nestedDirectory, ".");
            string[] protectedRows = [registeredRoot, nestedDirectory, nestedChartPath, nestedAlias];
            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDBExtended.install>();
                    songDb.CreateTable<LR2SongDB.song>();
                    songDb.InsertOrReplace(new LR2SongDB.song
                    {
                        path = nestedChartPath,
                        hash = "11111111111111111111111111111111",
                        title = "Keep catalog"
                    });
                    foreach (string sourcePath in protectedRows.Concat(new[] { outsideDirectory, remainingDirectory }))
                    {
                        songDb.InsertOrReplace(new ChartPackage { path = sourcePath }, typeof(LR2SongDBExtended.install));
                    }
                });
            }
            var dbGateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            var owner = new PackageLifecycleOwner(
                dbGateway,
                new TestUiScheduler(() => null!),
                _ => { },
                packages => new ObservableCollection<ChartPackage>(packages ?? []),
                () => { },
                _ => { });
            string rootAlias = Path.Combine(registeredRoot, ".").ToUpperInvariant()
                + Path.DirectorySeparatorChar;

            InstallTableLoadResult firstLoad = owner.ReloadInstallTableWithoutPublishing(
                new BmsLibraryInitializationService(),
                dbGateway,
                [rootAlias],
                _ => true, out _);

            CollectionAssert.AreEquivalent(protectedRows, firstLoad.InstallPathsToDelete);
            Assert.AreEqual(2, firstLoad.PendingPackages.Count);
            CollectionAssert.AreEquivalent(
                new[] { outsideDirectory, remainingDirectory },
                owner.PendingPackages.Select(package => package.path).ToArray());
            CollectionAssert.AreEquivalent(
                new[] { outsideDirectory, remainingDirectory },
                dbGateway.LoadInstallPackages().Select(package => package.path).ToArray());

            InstallTableLoadResult secondLoad = owner.ReloadInstallTableWithoutPublishing(
                new BmsLibraryInitializationService(),
                dbGateway,
                [registeredRoot, outsideDirectory],
                _ => true, out _);

            CollectionAssert.AreEquivalent(new[] { outsideDirectory }, secondLoad.InstallPathsToDelete);
            Assert.AreEqual(1, owner.PendingPackages.Count);
            Assert.AreEqual(remainingDirectory, owner.PendingPackages[0].path);
            Assert.AreEqual(remainingDirectory, dbGateway.LoadInstallPackages().Single().path);
            foreach (KeyValuePair<string, string> chart in chartContents)
            {
                Assert.AreEqual(chart.Value, File.ReadAllText(chart.Key));
            }
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDB.song catalogRow = verify.Table<LR2SongDB.song>().Single();
            Assert.AreEqual(nestedChartPath, catalogRow.path);
            Assert.AreEqual("Keep catalog", catalogRow.title);
        });
    }

    /// <summary>
    /// 起動時の復元で、重複する保存行 [D(dir), D/a.bms] を取り込みと同じ分け方で再分類します。D は資源も譜面を持つ子もない二譜面とreadmeです。
    /// 同じ作品（同じTITLE・ARTIST）なら規則4でDの一式を残してa.bms行を削除し、別曲なら規則5でa・bの単体へ分けてD行を削除しb行を追加します。
    /// 検出する誤り: 起動時の復元だけ旧規則で別曲をDへまとめる、同じ作品を単体へ割る、変わらない行を不要に削除・再登録する。
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void LoadInstallTable_OverlappingRowsRestoreWithSameUnitRules(bool sameWork)
    {
        WithTemporaryLr2SongDb((lr2RootPath, songDbPath) =>
        {
            string parent = Path.Combine(lr2RootPath, "Collection");
            Directory.CreateDirectory(parent);
            string a = Path.Combine(parent, "a.bms");
            string b = Path.Combine(parent, "b.bms");
            File.WriteAllText(a, CreateValidBmsText(sameWork ? "Same" : "A"), Encoding.ASCII);
            File.WriteAllText(b, CreateValidBmsText(sameWork ? "Same" : "B"), Encoding.ASCII);
            File.WriteAllText(Path.Combine(parent, "readme.txt"), "readme");
            ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.CreateTable<LR2SongDBExtended.install>();
                db.Insert(new LR2SongDBExtended.install { path = parent, delete_parent = false });
                db.Insert(new LR2SongDBExtended.install { path = a, delete_parent = false });
            });
            var dbGateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);

            InstallTableLoadResult result = new BmsLibraryInitializationService().LoadInstallTable(dbGateway, []);

            string[] expectedPackages = sameWork ? [parent] : [a, b];
            CollectionAssert.AreEquivalent(expectedPackages, result.PendingPackages.Select(package => package.path).ToArray());
            CollectionAssert.AreEquivalent(new[] { a, b }, result.PendingPackages.SelectMany(package => package.ChartEntries).Select(entry => entry.Chart.Path).ToArray());
            Assert.IsTrue(result.PendingPackages.All(package => !package.delete_parent));
            CollectionAssert.AreEquivalent(sameWork ? new[] { a } : new[] { parent }, result.InstallPathsToDelete);
            CollectionAssert.AreEquivalent(sameWork ? Array.Empty<string>() : new[] { b }, result.InstallRowsToUpsert.Select(package => package.path).ToArray());
        });
    }

    /// <summary>
    /// 同一正規pathのpendingは先頭を採用し、重複alias・譜面なし・不存在の保存行を除いてDBと公開集合を一致させる。
    /// </summary>
    [TestMethod]
    public void LoadInstallTable_CanonicalPathFirstWinsAndStartupCleanupConvergesDatabase()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string validPackagePath = Path.Combine(lr2RootPath, "CanonicalPending");
            Directory.CreateDirectory(validPackagePath);
            File.WriteAllText(
                Path.Combine(validPackagePath, "chart.bms"),
                CreateValidBmsText("Canonical pending"),
                Encoding.ASCII);
            string duplicateAliasPath = Path.Combine(validPackagePath, ".");
            string noChartPackagePath = Path.Combine(lr2RootPath, "NoChartPending");
            Directory.CreateDirectory(noChartPackagePath);
            string missingPackagePath = Path.Combine(lr2RootPath, "MissingPending");

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDBExtended.install>();
                    songDb.InsertOrReplace(new ChartPackage { path = validPackagePath }, typeof(LR2SongDBExtended.install));
                    songDb.InsertOrReplace(new ChartPackage { path = duplicateAliasPath }, typeof(LR2SongDBExtended.install));
                    songDb.InsertOrReplace(new ChartPackage { path = noChartPackagePath }, typeof(LR2SongDBExtended.install));
                    songDb.InsertOrReplace(new ChartPackage { path = missingPackagePath }, typeof(LR2SongDBExtended.install));
                });
            }

            var dbGateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            var packageLifecycleOwner = new PackageLifecycleOwner(
                dbGateway,
                new TestUiScheduler(() => null!),
                _ => { },
                packages => new ObservableCollection<ChartPackage>(packages ?? []),
                () => { },
                _ => { });
            InstallTableLoadResult result = packageLifecycleOwner.ReloadInstallTableWithoutPublishing(
                new BmsLibraryInitializationService(),
                dbGateway,
                [],
                _ => false, out _);

            string canonicalValidPackagePath = LongPathFileSystem.TrimTrailingDirectorySeparators(
                LongPathFileSystem.NormalizePathForStorage(validPackagePath));
            Assert.AreEqual(1, result.PendingPackages.Count);
            Assert.AreEqual(canonicalValidPackagePath, result.PendingPackages[0].path);
            CollectionAssert.AreEquivalent(
                new[] { duplicateAliasPath, noChartPackagePath, missingPackagePath },
                result.InstallPathsToDelete);

            List<ChartPackage> remainingInstallRows = dbGateway.LoadInstallPackages();
            Assert.AreEqual(1, remainingInstallRows.Count);
            Assert.AreEqual(canonicalValidPackagePath, remainingInstallRows[0].path);
            Assert.AreEqual(1, packageLifecycleOwner.PendingPackages.Count);
            Assert.AreEqual(canonicalValidPackagePath, packageLifecycleOwner.PendingPackages[0].path);
            CollectionAssert.AreEquivalent(
                result.PendingPackages[0].ChartEntries
                    .Select(entry => entry.Chart?.Path)
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .ToArray(),
                packageLifecycleOwner.PendingPackages[0].ChartEntries
                    .Select(entry => entry.Chart?.Path)
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .ToArray());
        });
    }

    /// <summary>
    /// Windowsの物理範囲整理ではcase-onlyも同unitへ揃え、現DB列挙順の最初の有効rowのdelete_parentを保持します。
    /// 先頭falseと後続trueでもORせず、全raw別名キーの除去・入力bytes保持・後続packageの追加を確認します。
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void LoadInstallTable_SoleNonCanonicalSurvivorConvergesDatabaseBeforePendingPublication(bool firstDeleteParent)
    {
        WithTemporaryLr2SongDb((lr2RootPath, songDbPath) =>
        {
            string packagePath = Path.Combine(lr2RootPath, "SoleAliasPending");
            Directory.CreateDirectory(packagePath);
            string chartPath = Path.Combine(packagePath, "chart.bms");
            File.WriteAllText(chartPath, CreateValidBmsText("Sole alias pending"), Encoding.ASCII);
            byte[] inputBytes = File.ReadAllBytes(chartPath);
            string[] rawPaths = [Path.Combine(packagePath, "."), Path.Combine(lr2RootPath, "solealiaspending"), Path.Combine(lr2RootPath, "solealiaspending", ".")];
            ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.CreateTable<LR2SongDBExtended.install>();
                for (int index = 0; index < rawPaths.Length; index++)
                {
                    db.Insert(new LR2SongDBExtended.install { path = rawPaths[index], delete_parent = index == 0 ? firstDeleteParent : !firstDeleteParent });
                }
            });
            var dbGateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            ChartPackage firstValid = dbGateway.LoadInstallPackages().First();
            string canonicalPath = LongPathFileSystem.TrimTrailingDirectorySeparators(LongPathFileSystem.NormalizePathForStorage(firstValid.path));
            var owner = new PackageLifecycleOwner(dbGateway, new TestUiScheduler(() => null), _ => { },
                packages => new ObservableCollection<ChartPackage>(packages ?? []), () => { }, _ => { });
            InstallTableLoadResult result = owner.ReloadInstallTableWithoutPublishing(new BmsLibraryInitializationService(), dbGateway, [], _ => false, out _);
            Assert.AreEqual(1, result.PendingPackages.Count);
            Assert.AreEqual(canonicalPath, result.PendingPackages.Single().path);
            Assert.AreEqual(firstValid.delete_parent, result.PendingPackages.Single().delete_parent);
            CollectionAssert.AreEquivalent(rawPaths.Where(path => !string.Equals(path, canonicalPath, StringComparison.Ordinal)).ToArray(), result.InstallPathsToDelete);
            Assert.AreEqual(1, owner.PendingPackages.Count);
            ChartPackage row = dbGateway.LoadInstallPackages().Single();
            Assert.AreEqual(canonicalPath, row.path);
            Assert.AreEqual(firstValid.delete_parent, row.delete_parent);
            foreach (string rawPath in rawPaths.Where(path => !string.Equals(path, canonicalPath, StringComparison.Ordinal)))
            {
                Assert.IsFalse(dbGateway.LoadInstallPackages().Any(candidate => string.Equals(candidate.path, rawPath, StringComparison.Ordinal)));
            }
            CollectionAssert.AreEqual(inputBytes, File.ReadAllBytes(chartPath));
            var followOnPackage = new ChartPackage { path = Path.Combine(lr2RootPath, "FollowOnPackage") };
            owner.ApplyPendingPackageMutationDelta(new PendingPackageMutationDelta
            {
                HasChanges = true,
                RemainingPackages = [.. owner.PendingPackages]
            }, [followOnPackage], [followOnPackage]);
            Assert.AreEqual(2, owner.PendingPackages.Count);
            CollectionAssert.AreEquivalent(new[] { canonicalPath, followOnPackage.path }, dbGateway.LoadInstallPackages().Select(package => package.path).ToArray());
        });
    }

    /// <summary>
    /// pending DBを開けない場合は元のSQLite失敗を伝播し、空の復元結果へ読み替えない。
    /// </summary>
    [TestMethod]
    public void LoadInstallTable_DatabaseFailureIsPropagated()
    {
        string missingSongDbPath = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_MissingInitTests_" + Guid.NewGuid().ToString("N"), "song.db");
        var service = new BmsLibraryInitializationService();

        Assert.ThrowsExactly<SQLite.SQLiteException>(() => service.LoadInstallTable(new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), missingSongDbPath), []));
    }

    /// <summary>
    /// bmsonの既導入判定を各entryに反映し、未一致entryもBMS互換adapterを作らずに維持する。
    /// </summary>
    [TestMethod]
    public void LoadInstallTable_ChecksInstalledChartsWithoutMaterializingUnmatchedBmsonEntries()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string directoryPackagePath = Path.Combine(lr2RootPath, "PendingBmsonDir");
            Directory.CreateDirectory(directoryPackagePath);
            string installedBmsonPath = CreateBmsonFile(directoryPackagePath, "installed.bmson", "Installed", "Artist");
            string unmatchedBmsonPath = Path.Combine(directoryPackagePath, "unmatched.bmson");
            File.WriteAllText(unmatchedBmsonPath, "{\"version\":\"1.0.0\",\"info\":{\"title\":\"Unmatched\",\"artist\":\"Artist\",\"mode_hint\":\"beat-7k\"},\"sound_channels\":[],\"lines\":[{\"y\":0}]}");

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDBExtended.install>();
                    songDb.InsertOrReplace(new ChartPackage
                    {
                        path = directoryPackagePath,
                        delete_parent = false
                    }, typeof(LR2SongDBExtended.install));
                });
            }

            var service = new BmsLibraryInitializationService();

            InstallTableLoadResult result = service.LoadInstallTable(
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath),
                [],
                chart => string.Equals(chart?.Path, installedBmsonPath, StringComparison.OrdinalIgnoreCase));

            ChartPackage pendingPackage = result.PendingPackages.Single();
            PackageChartEntry installedEntry = pendingPackage.ChartEntries.Single(entry => string.Equals(entry.Chart.Path, installedBmsonPath, StringComparison.OrdinalIgnoreCase));
            PackageChartEntry unmatchedEntry = pendingPackage.ChartEntries.Single(entry => string.Equals(entry.Chart.Path, unmatchedBmsonPath, StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(1, result.InstalledWarningCount);
            Assert.IsNull(installedEntry.GetBmsChartForTest());
            Assert.IsTrue(installedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled));
            Assert.IsNull(unmatchedEntry.GetBmsChartForTest());
        });
    }

    /// <summary>
    /// bmsonのWAV不足を復元時に警告し、BMS互換adapterの生成を前提にしない。
    /// </summary>
    [TestMethod]
    public void LoadInstallTable_AddsBmsonResourceWarningWithoutMaterializingCompatibilityAdapter()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string directoryPackagePath = Path.Combine(lr2RootPath, "PendingBmsonResource");
            Directory.CreateDirectory(directoryPackagePath);
            string bmsonPath = Path.Combine(directoryPackagePath, "chart.bmson");
            File.WriteAllText(bmsonPath, CreateBmsonJsonWithSound("missing.wav"));

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDBExtended.install>();
                    songDb.InsertOrReplace(new ChartPackage
                    {
                        path = directoryPackagePath,
                        delete_parent = false
                    }, typeof(LR2SongDBExtended.install));
                });
            }

            var service = new BmsLibraryInitializationService();

            InstallTableLoadResult result = service.LoadInstallTable(
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath),
                [],
                _ => false);

            ChartPackage pendingPackage = result.PendingPackages.Single();
            PackageChartEntry entry = pendingPackage.ChartEntries.Single();
            Assert.AreEqual(1, result.StrictWarningCount);
            Assert.IsNull(entry.GetBmsChartForTest());
            Assert.AreEqual(ChartFileKind.Bmson, entry.Chart.Kind);
            Assert.IsTrue(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        });
    }

    /// <summary>
    /// 同一pending内のWAV不足と正常bmsonへそれぞれのhealth・警告を投影し、一件目だけの結果を共有しない。
    /// </summary>
    [TestMethod]
    public void LoadInstallTable_ProjectsResourceHealthForAllPackageEntries()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string directoryPackagePath = Path.Combine(lr2RootPath, "PendingBmsonResources");
            Directory.CreateDirectory(directoryPackagePath);
            string missingBmsonPath = Path.Combine(directoryPackagePath, "missing.bmson");
            string healthyBmsonPath = Path.Combine(directoryPackagePath, "healthy.bmson");
            File.WriteAllText(missingBmsonPath, CreateBmsonJsonWithSound("missing.wav"));
            File.WriteAllText(healthyBmsonPath, CreateBmsonJsonWithSound("sound.wav"));
            File.WriteAllBytes(Path.Combine(directoryPackagePath, "sound.wav"), new byte[] { 1 });

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDBExtended.install>();
                    songDb.InsertOrReplace(new ChartPackage
                    {
                        path = directoryPackagePath,
                        delete_parent = false
                    }, typeof(LR2SongDBExtended.install));
                });
            }

            var service = new BmsLibraryInitializationService();
            InstallTableLoadResult result = service.LoadInstallTable(
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath),
                [],
                _ => false);

            ChartPackage pendingPackage = result.PendingPackages.Single();
            PackageChartEntry missingEntry = pendingPackage.ChartEntries.Single(entry => string.Equals(entry.Chart.Path, missingBmsonPath, StringComparison.OrdinalIgnoreCase));
            PackageChartEntry healthyEntry = pendingPackage.ChartEntries.Single(entry => string.Equals(entry.Chart.Path, healthyBmsonPath, StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(1, result.StrictWarningCount);
            Assert.IsTrue(missingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.IsTrue(missingEntry.Chart.WAVHealth.HasValue);
            Assert.AreEqual(100, healthyEntry.Chart.WAVHealth);
            Assert.IsFalse(healthyEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            var cache = new DirectoryResourceLookupCache();
            string destination = Path.Combine(lr2RootPath, "candidate");
            cache.AddDir(destination, ["missing.wav", "sound.wav"]);
            cache.AddDir(directoryPackagePath, []);
            foreach (PackageChartEntry entry in pendingPackage.ChartEntries)
            {
                entry.SetInstallDestinationPathOnly(destination);
            }
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth(pendingPackage.ChartEntries, pendingPackage, cache, cache.GetEntryOrNull(directoryPackagePath));
            Assert.AreEqual(100, missingEntry.Chart.WAVHealth);
            File.WriteAllText(Path.Combine(directoryPackagePath, "missing.wav"), "later");
            File.Delete(Path.Combine(directoryPackagePath, "sound.wav"));
            new BeMusicSeeker.ViewModels.BmsLibraryPendingPackageStore().ClearPackages([pendingPackage]);
            Assert.AreEqual(0, missingEntry.Chart.WAVHealth);
            Assert.AreEqual(100, healthyEntry.Chart.WAVHealth);
            Assert.IsTrue(missingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.IsFalse(healthyEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        });
    }

    /// <summary>
    /// pendingのnested BMSも復元してnested・WAV不足の両警告を残し、表示digestとtooltipへ優先順で接続する。
    /// </summary>
    [TestMethod]
    public void LoadInstallTable_RestoresNestedChartsAndPrioritizesNestedWarning()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string directoryPackagePath = Path.Combine(lr2RootPath, "PendingDir");
            string nestedDirectoryPath = Path.Combine(directoryPackagePath, "sub");
            Directory.CreateDirectory(nestedDirectoryPath);
            File.WriteAllText(Path.Combine(directoryPackagePath, "root.bms"), "#PLAYER 1\r\n#TITLE Root\r\n");
            File.WriteAllText(Path.Combine(nestedDirectoryPath, "another.bms"), "#PLAYER 1\r\n#TITLE Nested\r\n#WAVAA missing.wav\r\n#00111:AA\r\n");

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDBExtended.install>();
                    songDb.InsertOrReplace(new ChartPackage
                    {
                        path = directoryPackagePath,
                        delete_parent = false
                    }, typeof(LR2SongDBExtended.install));
                });
            }

            var service = new BmsLibraryInitializationService();
            InstallTableLoadResult result = service.LoadInstallTable(
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath),
                [],
                file => false);

            Assert.AreEqual(1, result.PendingPackages.Count);
            Assert.AreEqual(2, result.PendingPackages[0].GetBmsChartsForTest().Count);
            PackageChartEntry nestedEntry = result.PendingPackages[0].ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path).Equals("another.bms", StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(nestedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
            Assert.IsTrue(nestedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.AreEqual("[2] " + BeMusicSeeker.Properties.Resources.WarningDigest_NestedChart + ", " + BeMusicSeeker.Properties.Resources.WarningDigest_ResourceMissing, ChartWarningTestHelpers.BuildDigestText(nestedEntry));
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(nestedEntry), BeMusicSeeker.Properties.Resources.Warning_NestedChartFileInPackage);
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(nestedEntry), "WAV");
        });
    }

    /// <summary>
    /// 過去の閏日の異常folderを修復候補として捕捉し、捕捉段階では物理日時を変更しない。
    /// </summary>
    [TestMethod]
    public void LeapYearCandidateCapture_DetectsFolderTimestampInAnyLeapYear()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string folderPath = Path.Combine(lr2RootPath, "Songs", "LeapYearFolder");
            Directory.CreateDirectory(folderPath);
            Directory.SetLastWriteTime(folderPath, new DateTime(2024, 2, 29, 12, 0, 0));

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDB.song>();
                    songDb.CreateTable<LR2SongDB.folder>();
                    songDb.CreateTable<LR2SongDBExtended.maintenance>();
                    songDb.InsertOrReplace(new LR2SongDB.folder
                    {
                        path = folderPath + Path.DirectorySeparatorChar,
                        title = "LeapYearFolder",
                        parent = "e2977170",
                        type = 1,
                        date = null,
                        adddate = 0
                    }, typeof(LR2SongDB.folder));
                });
            }

            var fileMutationService = new RecordingFileMutationService();
            var service = new BmsLibraryInitializationService();

            IReadOnlyList<LeapYearFolderRepairCandidate> candidates = service.CaptureLeapYearFolderRepairCandidates(new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath), lr2RootPath, out _);
            Assert.AreEqual(1, candidates.Count);
            Assert.AreEqual(0, fileMutationService.TimestampCalls.Count);
            Assert.AreEqual(folderPath + Path.DirectorySeparatorChar, candidates[0].OriginalFolderPath);
            Assert.AreEqual(folderPath, candidates[0].Path);

        });
    }

    /// <summary>
    /// 承認済みで日時が変わらないfolderだけを修復してDBの異常日時列を退役し、同列の別raw keyには承認を適用しない。
    /// </summary>
    [TestMethod]
    public void LeapYearFolderRepair_RevalidatesApprovedCandidateAndPersistsAfterTimestampMutation()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string folderPath = Path.Combine(lr2RootPath, "Songs", "LeapYearRepair");
            Directory.CreateDirectory(folderPath);
            Directory.SetLastWriteTime(folderPath, new DateTime(2024, 2, 29, 12, 0, 0));

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDB.song>();
                    songDb.CreateTable<LR2SongDB.folder>();
                    songDb.InsertOrReplace(new LR2SongDB.folder
                    {
                        path = folderPath + Path.DirectorySeparatorChar,
                        title = "LeapYearRepair",
                        parent = "e2977170",
                        type = 1,
                        date = null,
                        adddate = 0
                    }, typeof(LR2SongDB.folder));
                });
            }

            var service = new BmsLibraryInitializationService();
            IReadOnlyList<LeapYearFolderRepairCandidate> candidates = service.CaptureLeapYearFolderRepairCandidates(new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath), lr2RootPath, out _);
            Assert.AreEqual(1, candidates.Count);
            Assert.AreEqual(folderPath, candidates[0].Path);
            var unapprovedAlias = new LR2SongDB.folder
            {
                path = (folderPath + Path.DirectorySeparatorChar).ToUpperInvariant(),
                title = "LeapYearRepair",
                parent = "e2977170",
                type = 1,
                date = null,
                adddate = 0
            };
            Assert.IsFalse(candidates[0].MatchesCatalogRow(unapprovedAlias), "列が同じ別raw keyは承認対象と一致しません。");
            using (LR2SongDBExtended seed = databaseScope.OpenSongWrite(songDbPath)) { seed.Insert(unapprovedAlias); }

            var fileMutationService = new RecordingFileMutationService
            {
                OnSetTimestamps = call => Directory.SetLastWriteTime(call.Path, call.LastWriteTime.GetValueOrDefault())
            };
            LeapYearFolderRepairResult repair = service.RepairLeapYearFolderTimestamps(
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath),
                candidates,
                fileMutationService,
                null,
                exception => exception.Message);

            Assert.AreEqual(1, repair.RepairedCount);
            Assert.AreEqual(folderPath, repair.RepairedPaths.Single());
            Assert.AreEqual(0, repair.Failures.Count);
            Assert.AreEqual(1, fileMutationService.TimestampCalls.Count);
            Assert.AreEqual(folderPath, fileMutationService.TimestampCalls[0].Path);
            Assert.AreEqual(fileMutationService.TimestampCalls[0].LastWriteTime, Directory.GetLastWriteTime(folderPath));
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDB.folder persistedFolder = verify.Table<LR2SongDB.folder>().Single(row => row.path == folderPath + Path.DirectorySeparatorChar);
            LR2SongDB.folder keptAlias = verify.Table<LR2SongDB.folder>().Single(row => row.path == unapprovedAlias.path);
            Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(unapprovedAlias), System.Text.Json.JsonSerializer.Serialize(keptAlias));
            Assert.IsNull(persistedFolder.adddate);
            Assert.IsNull(persistedFolder.date);
        });
    }

    /// <summary>
    /// 候補捕捉後に日時が別の対象日時へ変わったfolderには修復を適用せず、旧保存状態も変更しない。
    /// </summary>
    [TestMethod]
    public void LeapYearFolderRepair_SkipsCandidateWhenTimestampChangesAfterCapture()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string folderPath = Path.Combine(lr2RootPath, "Songs", "LeapYearReplacement");
            Directory.CreateDirectory(folderPath);
            Directory.SetLastWriteTime(folderPath, new DateTime(2024, 2, 29, 12, 0, 0));

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDB.song>();
                    songDb.CreateTable<LR2SongDB.folder>();
                    songDb.InsertOrReplace(new LR2SongDB.folder
                    {
                        path = folderPath + Path.DirectorySeparatorChar,
                        title = "LeapYearReplacement",
                        parent = "e2977170",
                        type = 1,
                        date = null,
                        adddate = 0
                    }, typeof(LR2SongDB.folder));
                });
            }

            var service = new BmsLibraryInitializationService();
            IReadOnlyList<LeapYearFolderRepairCandidate> candidates = service.CaptureLeapYearFolderRepairCandidates(new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath), lr2RootPath, out _);
            Assert.AreEqual(1, candidates.Count);

            // 3月1日も旧不具合の対象範囲なので、現在日時の条件だけでは置換後のfolderを誤修復する。
            Directory.SetLastWriteTime(folderPath, new DateTime(2024, 3, 1, 12, 0, 0));
            var fileMutationService = new RecordingFileMutationService();
            LeapYearFolderRepairResult repair = service.RepairLeapYearFolderTimestamps(
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath),
                candidates,
                fileMutationService,
                null,
                exception => exception.Message);

            Assert.AreEqual(0, repair.RepairedCount);
            Assert.AreEqual(0, repair.Failures.Count);
            Assert.AreEqual(0, fileMutationService.TimestampCalls.Count);
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDB.folder persistedFolder = verify.Table<LR2SongDB.folder>().Single();
            Assert.AreEqual(0, persistedFolder.adddate);
            Assert.IsNull(persistedFolder.date);
        });
    }

    /// <summary>
    /// 日時変更serviceがない修復は対象path付き失敗を返し、DBだけを修復済みに更新しない。
    /// </summary>
    [TestMethod]
    public void LeapYearFolderRepair_MissingMutationServiceFailsWithoutPersistingCatalogUpdate()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string folderPath = Path.Combine(lr2RootPath, "Songs", "LeapYearMissingMutationService");
            Directory.CreateDirectory(folderPath);
            Directory.SetLastWriteTime(folderPath, new DateTime(2024, 2, 29, 12, 0, 0));

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDB.song>();
                    songDb.CreateTable<LR2SongDB.folder>();
                    songDb.InsertOrReplace(new LR2SongDB.folder
                    {
                        path = folderPath + Path.DirectorySeparatorChar,
                        title = "LeapYearMissingMutationService",
                        parent = "e2977170",
                        type = 1,
                        date = null,
                        adddate = 0
                    }, typeof(LR2SongDB.folder));
                });
            }

            var service = new BmsLibraryInitializationService();
            IReadOnlyList<LeapYearFolderRepairCandidate> candidates = service.CaptureLeapYearFolderRepairCandidates(new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath), lr2RootPath, out _);
            LeapYearFolderRepairResult repair = service.RepairLeapYearFolderTimestamps(
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath),
                candidates,
                fileMutationService: null,
                targetOnlyFileMutationOptions: null,
                getDisplayedExceptionMessage: exception => exception.Message);

            Assert.AreEqual(0, repair.RepairedCount);
            Assert.AreEqual(1, repair.Failures.Count);
            Assert.AreEqual(folderPath, repair.Failures[0].Path);
            Assert.IsNotNull(repair.Failures[0].Exception);
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDB.folder persistedFolder = verify.Table<LR2SongDB.folder>().Single();
            Assert.AreEqual(0, persistedFolder.adddate);
            Assert.IsNull(persistedFolder.date);
        });
    }

    /// <summary>
    /// 修復確認中にcatalogの候補識別が変わると起動で日時変更を行わず、置換後の保存行を維持する。
    /// </summary>
    /// <remarks>実ライブラリの起動入口・DB・物理入力・通知を接続し、処理段階を跨ぐ確定と受付の保証を確認する。</remarks>
    [TestMethod]
    public void Initialize_SkipsApprovedLeapYearFolderWhenCatalogIdentityChangesBeforeAdmission()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string folderPath = Path.Combine(lr2RootPath, "Songs", "PublicReplacement");
            Directory.CreateDirectory(folderPath);
            Directory.SetLastWriteTime(folderPath, new DateTime(2024, 2, 29, 12, 0, 0));

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDB.song>();
                    songDb.CreateTable<LR2SongDB.folder>();
                    songDb.InsertOrReplace(new LR2SongDB.folder
                    {
                        path = folderPath + Path.DirectorySeparatorChar,
                        title = "PublicReplacement",
                        parent = "e2977170",
                        type = 1,
                        date = null,
                        adddate = 0
                    }, typeof(LR2SongDB.folder));
                });
            }

            var dialogService = new RecordingDialogService
            {
                ResultToReturn = MessageBoxResult.Yes
            };
            dialogService.OnShow = dialogCall =>
            {
                if (dialogCall.Button == MessageBoxButton.YesNo)
                {
                    using LR2SongDBExtended replacementDb = databaseScope.OpenSongWrite(songDbPath);
                    LR2SongDB.folder replacement = replacementDb.Table<LR2SongDB.folder>().Single();
                    replacement.title = "PublicReplacementUpdated";
                    replacementDb.InsertOrReplace(replacement, typeof(LR2SongDB.folder));
                }
            };
            var fileMutationService = new RecordingFileMutationService();
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                new Lr2ConfigOwner(TestLr2ConfigFactory.CreateLr2Config(lr2RootPath)),
                null,
                fileMutationService,
                dialogService,
                new TestUiScheduler(() => null!),
                () => CreateInitializationOptions(lr2RootPath));
            library.StartupBackgroundTaskScheduler = (_, _, _, _) => false;

            library.Initialize(null, null, BMSLibrary.LibraryInitializeMode.Startup);

            Assert.AreEqual(0, fileMutationService.TimestampCalls.Count);
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDB.folder persistedFolder = verify.Table<LR2SongDB.folder>().Single();
            Assert.AreEqual(0, persistedFolder.adddate);
            Assert.IsNull(persistedFolder.date);
        });
    }

    /// <summary>
    /// 起動と全再初期化で両受付中に安定候補だけを修復し、受付解放後の通知再入を許し、確認中の終了では物理・DBを変更しない。
    /// </summary>
    /// <remarks>実ライブラリの起動入口・DB・物理入力・通知を接続し、処理段階を跨ぐ確定と受付の保証を確認する。</remarks>
    [TestMethod]
    [DataRow(BMSLibrary.LibraryInitializeMode.Startup, false)] // 通常起動で修復
    [DataRow(BMSLibrary.LibraryInitializeMode.FullReinitialize, false)] // 全再初期化で修復
    [DataRow(BMSLibrary.LibraryInitializeMode.Startup, true)] // 通常起動の確認中に終了
    [DataRow(BMSLibrary.LibraryInitializeMode.FullReinitialize, true)] // 全再初期化の確認中に終了
    public void Initialize_RepairsStableLeapYearFolderBeforeDeferredDialogAndAllowsReentry(BMSLibrary.LibraryInitializeMode mode, bool shutdownDuringConfirmation)
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string folderPath = Path.Combine(lr2RootPath, "Songs", "PublicStable");
            Directory.CreateDirectory(folderPath);
            Directory.SetLastWriteTime(folderPath, new DateTime(2024, 2, 29, 12, 0, 0));

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDB.song>();
                    songDb.CreateTable<LR2SongDB.folder>();
                    songDb.InsertOrReplace(new LR2SongDB.folder
                    {
                        path = folderPath + Path.DirectorySeparatorChar,
                        title = "PublicStable",
                        parent = "e2977170",
                        type = 1,
                        date = null,
                        adddate = 0
                    }, typeof(LR2SongDB.folder));
                });
            }

            var dialogService = new RecordingDialogService
            {
                ResultToReturn = MessageBoxResult.Yes
            };
            var fileMutationService = new RecordingFileMutationService();
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                new Lr2ConfigOwner(TestLr2ConfigFactory.CreateLr2Config(lr2RootPath)),
                null,
                fileMutationService,
                dialogService,
                new TestUiScheduler(() => null!),
                () => CreateInitializationOptions(lr2RootPath));
            library.StartupBackgroundTaskScheduler = (_, _, _, _) => false;
            bool timestampObservedWithoutModelGuards = false;
            bool callbackAfterReleaseObserved = false;
            fileMutationService.OnSetTimestamps = timestampCall =>
            {
                Assert.IsTrue(library.OperationAdmission.IsActive);
                Assert.IsTrue(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
                Directory.SetLastWriteTime(timestampCall.Path, timestampCall.LastWriteTime.GetValueOrDefault());
                timestampObservedWithoutModelGuards = !library.IsWriteLockHeldInitializeAll
                    && !library.IsWriteLockHeldInitializeMin
                    && !library.IsWriteLockHeldInitializeBMSFiles;
            };
            dialogService.OnShow = dialogCall =>
            {
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
                if (dialogCall.Button == MessageBoxButton.YesNo)
                {
                    Assert.AreEqual(MessageBoxResult.No, dialogCall.DefaultResult);
                    if (shutdownDuringConfirmation) { library.RequestShutdown("public_confirmation_shutdown"); }
                }
            };
            dialogService.OnPost = () =>
            {
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
                callbackAfterReleaseObserved = true;
                Assert.IsFalse(library.IsWriteLockHeldInitializeAll);
                Assert.IsFalse(library.IsWriteLockHeldInitializeMin);
                Assert.IsFalse(library.IsWriteLockHeldInitializeBMSFiles);
                library.InitializeScoresOnly(null);
            };

            library.Initialize(null, null, mode);

            if (shutdownDuringConfirmation)
            {
                Assert.AreEqual(0, fileMutationService.TimestampCalls.Count);
                Assert.AreEqual(1, dialogService.Calls.Count);
                Assert.AreEqual(0, dialogService.Posted.Count);
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
                Assert.IsFalse(callbackAfterReleaseObserved);
                Assert.AreEqual(new DateTime(2024, 2, 29, 12, 0, 0), Directory.GetLastWriteTime(folderPath));
                using LR2SongDBExtended unchanged = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                LR2SongDB.folder saved = unchanged.Table<LR2SongDB.folder>().Single();
                Assert.AreEqual(0, saved.adddate);
                Assert.IsNull(saved.date);
                return;
            }
            Assert.AreEqual(1, fileMutationService.TimestampCalls.Count);
            Assert.IsTrue(timestampObservedWithoutModelGuards);
            Assert.IsTrue(callbackAfterReleaseObserved);
            Assert.AreEqual(fileMutationService.TimestampCalls[0].LastWriteTime, Directory.GetLastWriteTime(folderPath));
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDB.folder persistedFolder = verify.Table<LR2SongDB.folder>().Single();
            Assert.IsNull(persistedFolder.adddate);
            Assert.IsNull(persistedFolder.date);
        });
    }

    /// <summary>
    /// 単独bmsonとして保存されたpendingには形式に対応した単独警告を公開する。
    /// </summary>
    [TestMethod]
    public void LoadInstallTable_AssignsBmsonSingleFileWarning()
    {

        WithTemporaryLr2SongDb(delegate (string lr2RootPath, string songDbPath)
        {
            string singleFileDirectoryPath = Path.Combine(lr2RootPath, "Pending");
            Directory.CreateDirectory(singleFileDirectoryPath);
            string singleFileChartPath = Path.Combine(singleFileDirectoryPath, "single_chart.bmson");
            File.WriteAllText(singleFileChartPath, "{\"version\":\"1.0.0\",\"info\":{\"title\":\"Single\",\"artist\":\"Artist\"},\"lines\":[{\"y\":0}]}");

            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.RunInTransaction(() =>
                {
                    songDb.CreateTable<LR2SongDBExtended.install>();
                    songDb.InsertOrReplace(new ChartPackage
                    {
                        path = singleFileChartPath,
                        delete_parent = false
                    }, typeof(LR2SongDBExtended.install));
                });
            }

            var service = new BmsLibraryInitializationService();
            InstallTableLoadResult result = service.LoadInstallTable(
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath),
                [],
                file => false);

            Assert.AreEqual(1, result.PendingPackages.Count);
            Assert.AreEqual(1, result.SingleFileWarningCount);
            Assert.IsTrue(result.PendingPackages[0].ChartEntries[0].Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.SingleBmsonFile));
        });
    }

    /// <summary>
    /// 対象folderの条件だけを読取り候補を限定し、検査中のDB・実日時・schemaを変えず不存在DBも作らない。
    /// </summary>
    [TestMethod]
    public void LeapYearCandidateCapture_ReadsOnlyEligibleFoldersAndDoesNotCreateDatabaseOrSchema()
    {
        WithTemporaryLr2SongDb((lr2Root, dbPath) =>
        {
            string folder = Path.Combine(lr2Root, "Songs", "Candidate");
            Directory.CreateDirectory(folder);
            DateTime sentinel = new(2024, 2, 29, 12, 0, 0);
            Directory.SetLastWriteTime(folder, sentinel);
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(dbPath))
            {
                db.RunInTransaction(() =>
                {
                    db.CreateTable<LR2SongDB.folder>();
                    db.Insert(new LR2SongDB.folder { path = folder + Path.DirectorySeparatorChar, type = 1, date = -1, adddate = 0, title = "eligible" });
                    db.Insert(new LR2SongDB.folder { path = folder, type = 1, date = null, adddate = -1, title = "abnormal adddate" });
                    db.Insert(new LR2SongDB.folder { path = "Songs\\Candidate", type = 1, date = null, adddate = 0, title = "relative" });
                    db.Insert(new LR2SongDB.folder { path = folder + "\\.", type = 2, date = null, adddate = 0, title = "other type" });
                    db.Insert(new LR2SongDB.folder { path = Path.Combine(lr2Root, "missing"), type = 1, date = null, adddate = 0, title = "missing" });
                    db.Insert(new LR2SongDB.folder { path = folder + "\\..\\Candidate", type = 1, date = 123, adddate = 0, title = "ordinary date" });
                });
            }
            byte[] saved = File.ReadAllBytes(dbPath);
            var service = new BmsLibraryInitializationService();
            IReadOnlyList<LeapYearFolderRepairCandidate> candidates = service.CaptureLeapYearFolderRepairCandidates(new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), dbPath), lr2Root, out IReadOnlyList<LeapYearFolderRepairCandidate> unreadable);
            Assert.AreEqual(1, candidates.Count);
            Assert.AreEqual(folder, candidates[0].Path);
            Assert.AreEqual(0, unreadable.Count);
            CollectionAssert.AreEqual(saved, File.ReadAllBytes(dbPath));
            Assert.AreEqual(sentinel, Directory.GetLastWriteTime(folder));
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), dbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(0L, db.ExecuteScalar<long>("SELECT COUNT(1) FROM sqlite_master WHERE name IN ('song','chart_info','app_schema');"));
                Assert.AreEqual(6L, db.ExecuteScalar<long>("SELECT COUNT(1) FROM folder;"));
            }
            // 補正の対象になる標準配置のパスを使い、存在しない song.db を作らないことまで到達させます。
            string absentRoot = Path.Combine(lr2Root, "absent");
            string absent = Path.Combine(absentRoot, "LR2files", "Database", "song.db");
            Assert.AreEqual(0, service.CaptureLeapYearFolderRepairCandidates(new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), absent), absentRoot, out _).Count);
            Assert.IsFalse(File.Exists(absent));
            Assert.IsFalse(Directory.Exists(absentRoot));
        });
    }

    /// <summary>
    /// No・Cancel・未選択の修復確認は非承認として続行し、日時と保存列を保って両受付解放後に検出警告を通知する。
    /// </summary>
    /// <remarks>実ライブラリの起動入口・DB・物理入力・通知を接続し、処理段階を跨ぐ確定と受付の保証を確認する。</remarks>
    [TestMethod]
    [DataRow((int)MessageBoxResult.No)]
    [DataRow((int)MessageBoxResult.Cancel)]
    [DataRow((int)MessageBoxResult.None)]
    public void Initialize_LeapYearDeclineKeepsTimestampAndWarnsAfterBothAdmissions(int choice)
    {
        WithTemporaryLr2SongDb((lr2Root, dbPath) =>
        {
            string folder = Path.Combine(lr2Root, "Songs", "Declined");
            Directory.CreateDirectory(folder);
            DateTime sentinel = new(2024, 2, 29, 12, 0, 0);
            Directory.SetLastWriteTime(folder, sentinel);
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(dbPath))
            {
                db.RunInTransaction(() =>
                {
                    db.CreateTable<LR2SongDB.song>();
                    db.CreateTable<LR2SongDB.folder>();
                    db.Insert(new LR2SongDB.folder { path = folder + Path.DirectorySeparatorChar, type = 1, date = null, adddate = 0, title = "declined" });
                });
            }
            var dialogs = new RecordingDialogService { ResultToReturn = (MessageBoxResult)choice };
            var mutation = new RecordingFileMutationService();
            var library = new TestBmsLibrary(databaseScope, dbPath, new Lr2ConfigOwner(TestLr2ConfigFactory.CreateLr2Config(lr2Root)), null, mutation, dialogs, new TestUiScheduler(() => null), () => CreateInitializationOptions(lr2Root));
            library.StartupBackgroundTaskScheduler = (_, _, _, _) => false;
            dialogs.OnShow = _ =>
            {
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            };
            dialogs.OnPost = () =>
            {
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            };
            library.InitializeStartup(null);
            Assert.AreEqual(0, mutation.TimestampCalls.Count);
            Assert.AreEqual(sentinel, Directory.GetLastWriteTime(folder));
            Assert.AreEqual(1, dialogs.Calls.Count(call => call.Button == MessageBoxButton.YesNo));
            Assert.AreEqual(1, dialogs.Calls.Count, "確認だけが同期の表示で、OKの警告は同期の表示で要求しない。");
            Assert.AreEqual(1, dialogs.Posted.Count(message => message.MessageBoxText == BeMusicSeeker.Properties.Resources.Warn_LR2LeapYearBugDetected));
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), dbPath).OpenSongDbReadOnly();
            Assert.AreEqual(0, verify.Table<LR2SongDB.folder>().Single().adddate);
        });
    }

    /// <summary>
    /// 一部と全件の日時修復失敗を区別し、成功対象だけを保存する。両受付解放後の通知は、長い原因の後でも対象パスの全文を標本に示す。
    /// </summary>
    /// <remarks>実ライブラリの起動入口・DB・物理入力・通知を接続し、処理段階を跨ぐ確定と受付の保証を確認する。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Initialize_LeapYearPartialRepairPreservesSuccessAndNotifiesOriginalFailureAfterBothAdmissions(bool allFail)
    {
        WithTemporaryLr2SongDb((lr2Root, dbPath) =>
        {
            string first = Path.Combine(lr2Root, "Songs", "一つ目  First");
            string second = Path.Combine(lr2Root, "Songs", "二つ目  Second");
            DateTime sentinel = new(2024, 2, 29, 12, 0, 0);
            foreach (string folder in new[] { first, second }) { Directory.CreateDirectory(folder); Directory.SetLastWriteTime(folder, sentinel); }
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(dbPath))
            {
                db.RunInTransaction(() =>
                {
                    db.CreateTable<LR2SongDB.song>();
                    db.CreateTable<LR2SongDB.folder>();
                    foreach (string folder in new[] { first, second }) { db.Insert(new LR2SongDB.folder { path = folder + Path.DirectorySeparatorChar, type = 1, date = null, adddate = 0, title = folder }); }
                });
            }
            var original = new IOException("partial repair failure " + new string('x', 240));
            var dialogs = new RecordingDialogService { ResultToReturn = MessageBoxResult.Yes };
            var mutation = new RecordingFileMutationService();
            var library = new TestBmsLibrary(databaseScope, dbPath, new Lr2ConfigOwner(TestLr2ConfigFactory.CreateLr2Config(lr2Root)), null, mutation, dialogs, new TestUiScheduler(() => null), () => CreateInitializationOptions(lr2Root));
            library.StartupBackgroundTaskScheduler = (_, _, _, _) => false;
            mutation.OnSetTimestamps = call =>
            {
                Assert.IsTrue(library.OperationAdmission.IsActive);
                Assert.IsTrue(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
                if (allFail || call.Path == first) { throw original; }
                Directory.SetLastWriteTime(call.Path, call.LastWriteTime.GetValueOrDefault());
            };
            dialogs.OnShow = _ =>
            {
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            };
            dialogs.OnPost = () =>
            {
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            };
            library.InitializeStartup(null);
            Assert.AreEqual(2, mutation.TimestampCalls.Count);
            Assert.AreEqual(sentinel, Directory.GetLastWriteTime(first));
            if (allFail) { Assert.AreEqual(sentinel, Directory.GetLastWriteTime(second)); }
            else { Assert.AreNotEqual(sentinel, Directory.GetLastWriteTime(second)); }
            Assert.IsTrue(dialogs.Posted.Any(message => message.MessageBoxText.Contains(first, StringComparison.Ordinal) && message.MessageBoxText.Contains(original.Message, StringComparison.Ordinal)));
            if (allFail)
            {
                string grouped = OperationNoticeGrouping.Group(dialogs.Posted).Single().MessageBoxText;
                StringAssert.Contains(grouped, first);
                StringAssert.Contains(grouped, second);
            }
            Assert.AreEqual(allFail ? 0 : 1, dialogs.Posted.Count(message => message.MessageBoxText == BeMusicSeeker.Properties.Resources.Warn_LR2LeapYearBugDetected));
            Assert.AreEqual(0, dialogs.Calls.Count(call => call.Button == MessageBoxButton.OK), "OKの通知は同期の表示で要求せず、投函で届ける。");
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), dbPath).OpenSongDbReadOnly();
            Assert.AreEqual(0, verify.Table<LR2SongDB.folder>().Single(row => row.title == first).adddate);
            LR2SongDB.folder secondRow = verify.Table<LR2SongDB.folder>().Single(row => row.title == second);
            if (allFail) { Assert.AreEqual(0, secondRow.adddate); }
            else { Assert.IsNull(secondRow.adddate); }
        });
    }

    /// <summary>
    /// 日時修復後のcatalog読込みが失敗しても修復の確定と警告を保ち、元のSQLite失敗を成功初期化へ読み替えない。
    /// </summary>
    /// <remarks>実ライブラリの起動入口・DB・物理入力・通知を接続し、処理段階を跨ぐ確定と受付の保証を確認する。</remarks>
    [TestMethod]
    public void Initialize_LeapYearRepairFollowedByCatalogFailureRetainsRepairAndDoesNotBecomeSuccess()
    {
        WithTemporaryLr2SongDb((lr2Root, dbPath) =>
        {
            string folder = Path.Combine(lr2Root, "Songs", "BeforeLoadFailure");
            Directory.CreateDirectory(folder);
            DateTime sentinel = new(2024, 2, 29, 12, 0, 0);
            Directory.SetLastWriteTime(folder, sentinel);
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(dbPath))
            {
                db.RunInTransaction(() =>
                {
                    db.CreateTable<LR2SongDB.song>();
                    db.CreateTable<LR2SongDB.folder>();
                    db.Insert(new LR2SongDB.folder { path = folder + Path.DirectorySeparatorChar, type = 1, date = null, adddate = 0 });
                });
            }
            var dialogs = new RecordingDialogService { ResultToReturn = MessageBoxResult.Yes };
            var mutation = new RecordingFileMutationService();
            var library = new TestBmsLibrary(databaseScope, dbPath, new Lr2ConfigOwner(TestLr2ConfigFactory.CreateLr2Config(lr2Root)), null, mutation, dialogs, new TestUiScheduler(() => null), () => CreateInitializationOptions(lr2Root));
            library.StartupBackgroundTaskScheduler = (_, _, _, _) => false;
            mutation.OnSetTimestamps = call =>
            {
                Assert.IsTrue(library.OperationAdmission.IsActive);
                Assert.IsTrue(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
                Directory.SetLastWriteTime(call.Path, call.LastWriteTime.GetValueOrDefault());
                // 次の通常loadで実DBエラーを起こし、修復の部分確定を成功初期化と取り違えない。
                using LR2SongDBExtended db = databaseScope.OpenSongWrite(dbPath);
                db.DropTable<LR2SongDB.song>();
            };
            dialogs.OnShow = call =>
            {
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
                Assert.IsFalse(library.IsWriteLockHeldInitializeAll);
                Assert.IsFalse(library.IsWriteLockHeldInitializeMin);
            };
            dialogs.OnPost = () =>
            {
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
                Assert.IsFalse(library.IsWriteLockHeldInitializeAll);
                Assert.IsFalse(library.IsWriteLockHeldInitializeMin);
            };
            SQLite.SQLiteException failure = Assert.ThrowsExactly<SQLite.SQLiteException>(() => library.InitializeStartup(null));
            StringAssert.Contains(failure.Message, "song");
            Assert.AreEqual(1, mutation.TimestampCalls.Count);
            Assert.AreNotEqual(sentinel, Directory.GetLastWriteTime(folder));
            Assert.AreEqual(1, dialogs.Posted.Count(message => message.MessageBoxText == BeMusicSeeker.Properties.Resources.Warn_LR2LeapYearBugDetected));
            Assert.AreEqual(0, dialogs.Calls.Count(call => call.Button == MessageBoxButton.OK), "OKの通知は同期の表示で要求せず、投函で届ける。");
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), dbPath).OpenSongDbReadOnly();
            Assert.IsNull(verify.Table<LR2SongDB.folder>().Single().adddate);
        });
    }
    private static BmsLibraryOptionsSnapshot CreateInitializationOptions(string lr2RootPath)
    {
        return new BmsLibraryOptionsSnapshot
        {
            OperationModeLR2DB = true,
            LR2RootPath = lr2RootPath,
            ScanBmsFilesOnStartup = false,
            UpdateLr2IrRankingCacheOnStartup = false,
            EnableDownloadLr2IrScoreAndDetectUnsent = false,
            UseBeatorajaScoreDb = false,
            EnableReadOptimizedPragmas = false,
            PendingInstallEstimateMaxParallelPackages = 1
        };
    }

}
