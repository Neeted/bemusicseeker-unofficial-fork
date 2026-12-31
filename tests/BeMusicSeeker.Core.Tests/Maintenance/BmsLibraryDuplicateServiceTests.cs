using System.Diagnostics;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.BmsLibraryDuplicateServiceTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>実解析・統合・DB確定と索引・通知を、共有Dispatcherを取得せず確認します。</summary>
[TestClass]
public sealed class BmsLibraryDuplicateServiceTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>外部単体入力の手動導入から衝突統合へ進み、実採番先を同token所属・package.path・Explorer要求まで一貫させます。</summary>
    [TestMethod]
    public void SingleFileInstall_MergeCollisionPublishesActualPackageAndExplorerPath()
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string root = Path.Combine(workspace.RootDirectory, "Library");
            string source = Path.Combine(root, "S"), destination = Path.Combine(root, "D"), external = Path.Combine(workspace.RootDirectory, "external");
            foreach (string directory in new[] { source, destination, external }) { Directory.CreateDirectory(directory); }
            const string common = "#TITLE Common\n#ARTIST Common\n#WAV01 tone.wav\n#00111:01\n";
            foreach (string directory in new[] { source, destination })
            {
                File.WriteAllText(Path.Combine(directory, "common.bms"), common);
                File.WriteAllText(Path.Combine(directory, "tone.wav"), "audio");
            }
            string input = Path.Combine(external, "a.bms"), collision = Path.Combine(destination, "a.bms");
            File.WriteAllText(input, "#TITLE External\n#ARTIST External\n#WAV01 tone.wav\n#00111:01\n");
            File.WriteAllText(Path.Combine(external, "readme.txt"), "未選択の兄弟");
            File.WriteAllText(collision, "#TITLE Collision\n#ARTIST Collision\n#WAV01 tone.wav\n#00111:01\n");
            byte[] original = File.ReadAllBytes(input), preserved = File.ReadAllBytes(collision);
            ChartFile[] owned = [.. Directory.EnumerateFiles(root, "*.bms", SearchOption.AllDirectories).Select(path => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)))];
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new RecordingDialogService(),
                new TestUiScheduler(() => null), () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = root,
                    KeepInstallablePackagesPending = true,
                    DeletePendingPackageSourceAfterInstall = false
                }, settings: TestBmsFactory.CreateRootSettings([root]))
            { BmsCharts = owned, BmsonCharts = [] };
            try
            {
                BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
                { foreach (ChartFile chart in library.BmsCharts) { db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(chart), typeof(LR2SongDB.song)); } });
                LibraryResourceIndexTestSupport.GetOwner(library).Replace(LibraryResourceIndex.CreateFromScanResult(ChartDirectoryScanTestSupport.BuildFromRoots([root])));
                library.InstallChartPackagesAutoWithProgressAsync([input], CancellationToken.None,
                    new InstallServiceComponentTestSupport.RecordingPackageInstallProgressWriter(), new LibraryOperationNotices()).GetAwaiter().GetResult();
                ChartPackage pending = library.ChartPackagesPending.Single();
                Assert.AreEqual(input, pending.path);
                Assert.IsTrue(library.SetPendingInstallDestination(pending.ChartEntries.Single(), source, false, new LibraryOperationNotices()));
                PendingInstallBatchResult installed = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([pending], new LibraryOperationNotices());
                Assert.IsTrue(installed.HasDurableCommit);
                Assert.IsFalse(installed.SessionReceipt.HasRequiredFailure);
                ChartPackage package = library.ChartPackagesInstalled.Single();
                OwnedChartToken token = package.ChartEntries.Single().Chart.Token;
                Assert.AreEqual(Path.Combine(source, "a.bms"), package.path);
                DuplicateMergeMaintenanceReceipt merged = library.MergeChartDirectory(source, destination, notices: new LibraryOperationNotices(), operationId: 1);
                Assert.IsTrue(merged.MergeApplied);
                string expected = Path.Combine(destination, "a_.bms");
                Assert.AreEqual(expected, package.path);
                Assert.AreEqual(expected, package.ChartEntries.Single().Chart.Path);
                Assert.AreSame(token, package.ChartEntries.Single().Chart.Token);
                CollectionAssert.AreEqual(original, File.ReadAllBytes(expected));
                CollectionAssert.AreEqual(preserved, File.ReadAllBytes(collision));
                using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.IsNotNull(verify.Find<LR2SongDB.song>(expected));
                var selected = new List<string>();
                PendingPackageWorkflowOwner explorer = PendingPackageWorkflowOwnerTestSupport.CreateOwner(() => library, [],
                    new PendingPackageStoreTestFixture.RecordingStore([]), PendingPackageWorkflowOwnerTestSupport.AcceptedDialogs(),
                    _ => throw new AssertFailedException("単体参照をdirectoryとして開きません。"),
                    path => { selected.Add(path); return new ExplorerOpenResult { Kind = ExplorerOpenResultKind.SelectedFile }; });
                explorer.OpenPackageSourceInExplorer(package);
                CollectionAssert.AreEqual(new[] { expected }, selected);
                Assert.IsTrue(File.Exists(Path.Combine(external, "readme.txt")));
            }
            finally { library.RequestShutdown("single-file-merge"); }
        });
    }

    /// <summary>
    /// 二種類の重複MD5で三フォルダが連結する入力から一群と四譜面を抽出し、間接的な連結の分断と重複警告の欠落を検出します。
    /// </summary>
    [TestMethod]
    public void Analyze_GroupsDirectoriesConnectedByDuplicateHashes()
    {

        var service = new BmsLibraryDuplicateService();
        List<ChartFile> files =
        [
            CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine("C:\\BMS", "DirA", "a.bms")),
            CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine("C:\\BMS", "DirB", "a.bms")),
            CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Path.Combine("C:\\BMS", "DirB", "b.bms")),
            CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Path.Combine("C:\\BMS", "DirC", "b.bms"))
        ];

        DuplicateAnalysisResult result = service.Analyze(CreateDuplicateAnalysisSnapshot(files, []));

        Assert.AreEqual(1, result.DuplicateGroups.Count);
        CollectionAssert.AreEquivalent(new[] { "C:\\BMS\\DirA", "C:\\BMS\\DirB", "C:\\BMS\\DirC" }, result.DuplicateGroups[0].Folders);
        Assert.AreEqual(4, result.DuplicateCharts.Count);
        Assert.AreEqual(3, result.ConnectedDirectoryCount);
        Assert.IsTrue(result.DuplicateGroups[0].ChartFiles.All(chart => chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart)));
    }

    /// <summary>
    /// 同じ譜面へ重複警告を二回適用しても強調と一件の表示要約を保ち、警告の二重追加を検出します。
    /// </summary>
    [TestMethod]
    public void ApplyDuplicateWarnings_SetsStructuredWarningWithoutDuplicates()
    {

        var service = new BmsLibraryDuplicateService();
        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine("C:\\BMS", "DirA", "a.bms"));

        file = service.ApplyDuplicateWarnings([file]).Single();
        file = service.ApplyDuplicateWarnings([file]).Single();

        Assert.IsTrue(file.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));
        Assert.IsTrue(ChartWarningProjectionFormatter.HasAnyHighlightedWarning(file.Warnings));
        Assert.AreEqual("[1] 重複譜面", ChartWarningProjectionFormatter.BuildDigestText(file.Warnings, file.InstallDestination));
    }

    /// <summary>
    /// BMSとBMSONのMD5一致だけを重複群へ含め、SHA256だけの一致や別MD5を誤って統合する判断を検出します。
    /// </summary>
    [TestMethod]
    public void Analyze_BuildSnapshotIncludesBmsonAndUsesMd5PrimaryLookupHash()
    {

        var service = new BmsLibraryDuplicateService();
        List<ChartFile> bmsFiles =
        [
            CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine("C:\\BMS", "DirA", "a.bms"), "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"),
            CreateFile("eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee", Path.Combine("C:\\BMS", "DirB", "b.bms"), "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"),
            CreateFile(null, Path.Combine("C:\\BMS", "DirE", "e.bms"), "9999999999999999999999999999999999999999999999999999999999999999")
        ];
        List<ChartFile> bmsonSongs =
        [
            (ChartTestValues.Empty(ChartFileKind.Bmson) with { Token = new OwnedChartToken() }) with {
                Path = Path.Combine("C:\\BMS", "DirC", "c.bmson"),
                RawTitle = "bmson md5 duplicate",
                Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                Sha256 = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd"
            },
            (ChartTestValues.Empty(ChartFileKind.Bmson) with { Token = new OwnedChartToken() }) with {
                Path = Path.Combine("C:\\BMS", "DirD", "d.bmson"),
                RawTitle = "sha256 only does not duplicate",
                Sha256 = "9999999999999999999999999999999999999999999999999999999999999999"
            },
            (ChartTestValues.Empty(ChartFileKind.Bmson) with { Token = new OwnedChartToken() }) with {
                Path = Path.Combine("C:\\BMS", "DirF", "f.bmson"),
                RawTitle = "md5 wins over sha256",
                Md5 = "ffffffffffffffffffffffffffffffff",
                Sha256 = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"
            }
        ];

        OwnedDuplicateChartRowSnapshot snapshot = CreateDuplicateAnalysisSnapshot(bmsFiles, bmsonSongs);

        DuplicateAnalysisResult result = service.Analyze(snapshot);

        Assert.AreEqual(1, result.DuplicateGroups.Count);
        Assert.AreEqual(1, snapshot.DuplicateHashCount);
        Assert.AreEqual(2, snapshot.DuplicateHashRowCount);
        Assert.AreEqual(2, result.ConnectedDirectoryCount);
        Assert.IsTrue(result.DuplicateGroups.Any(group => group.Folders.Count == 2 && group.Folders.Contains("C:\\BMS\\DirA") && group.Folders.Contains("C:\\BMS\\DirC")));
        Assert.IsTrue(result.DuplicateGroups.SelectMany(group => group.ChartFiles).Any(chart => chart.Kind == ChartFileKind.Bmson));
        Assert.IsTrue(result.DuplicateGroups.SelectMany(group => group.ChartFiles).Where(chart => chart.Kind == ChartFileKind.Bmson).All(chart => chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart)));
        Assert.IsFalse(result.DuplicateGroups.Any(group => group.Folders.Contains("C:\\BMS\\DirB") || group.Folders.Contains("C:\\BMS\\DirD") || group.Folders.Contains("C:\\BMS\\DirE") || group.Folders.Contains("C:\\BMS\\DirF")));
        Assert.AreEqual(2, result.DuplicateCharts.Count);
    }

    /// <summary>
    /// 重複群のフォルダに固有譜面を同梱しても、重複MD5を持つ二譜面だけへ警告を付けることを確認します。
    /// </summary>
    [TestMethod]
    public void Analyze_DuplicateWarningTargetsOnlyRowsWithDuplicateHash()
    {

        var service = new BmsLibraryDuplicateService();
        ChartFile duplicateBms = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine("C:\\BMS", "DirA", "a.bms"));
        ChartFile uniqueSibling = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Path.Combine("C:\\BMS", "DirA", "unique.bms"));
        ChartFile duplicateBmson = (ChartTestValues.Empty(ChartFileKind.Bmson) with { Token = new OwnedChartToken() }) with
        {
            Path = Path.Combine("C:\\BMS", "DirB", "b.bmson"),
            RawTitle = "bmson duplicate",
            Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
        };

        DuplicateAnalysisResult result = service.Analyze(
            CreateDuplicateAnalysisSnapshot([duplicateBms, uniqueSibling], [duplicateBmson]));

        Assert.AreEqual(1, result.DuplicateGroups.Count);
        Assert.AreEqual(2, result.DuplicateCharts.Count);
        Assert.IsTrue(result.DuplicateCharts.Any(chart => ReferenceEquals(chart.Token, duplicateBms.Token)));
        Assert.IsFalse(result.DuplicateCharts.Any(chart => ReferenceEquals(chart.Token, uniqueSibling.Token)));
        ChartFile uniqueChart = result.DuplicateGroups[0].ChartFiles.Single(chart => string.Equals(chart.Path, uniqueSibling.Path, System.StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(uniqueChart.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));
        ChartFile duplicateBmsonChart = result.DuplicateGroups[0].ChartFiles.Single(chart => chart.Kind == ChartFileKind.Bmson);
        Assert.IsTrue(duplicateBmsonChart.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));
    }

    /// <summary>
    /// 所持スナップショットから重複群と同梱譜面だけを具体化し、無関係な譜面の具体化とリソースの先行解析を検出します。
    /// </summary>
    [TestMethod]
    public void Analyze_OwnedCollectionSnapshotMaterializesOnlyGroupedRows()
    {

        var service = new BmsLibraryDuplicateService();
        ChartFile duplicateBms = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine("C:\\BMS", "DirA", "a.bms"));
        ChartFile uniqueSibling = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Path.Combine("C:\\BMS", "DirA", "unique.bms"));
        ChartFile unrelated = CreateFile("cccccccccccccccccccccccccccccccc", Path.Combine("C:\\BMS", "DirC", "c.bms"));
        ChartFile duplicateBmson = (ChartTestValues.Empty(ChartFileKind.Bmson) with { Token = new OwnedChartToken() }) with
        {
            Path = Path.Combine("C:\\BMS", "DirB", "b.bmson"),
            RawTitle = "bmson duplicate",
            Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
        };
        var ownedCharts = OwnedChartCollectionState.FromCharts(ChartTestValues.Combine([duplicateBms, uniqueSibling, unrelated], [duplicateBmson]));

        OwnedDuplicateChartRowSnapshot duplicateSnapshot = ownedCharts.CreateDuplicateChartRowSnapshot();
        IReadOnlyList<DuplicateChartRow> snapshotRows = duplicateSnapshot.Rows;
        Assert.AreEqual(4, snapshotRows.Count(row => row.Chart != null));
        Assert.IsTrue(snapshotRows.All(row => row.Chart.Resources == null), "重複検索でリソースを先行解析しません。");
        CollectionAssert.AreEquivalent(new[] { duplicateBms, uniqueSibling, unrelated }, duplicateSnapshot.BmsCharts.ToArray());
        Assert.AreEqual(1, duplicateSnapshot.DuplicateHashCount);
        Assert.AreEqual(2, duplicateSnapshot.DuplicateHashRowCount);

        DuplicateAnalysisResult result = service.Analyze(duplicateSnapshot);

        Assert.AreEqual(4, snapshotRows.Count(row => row.Chart != null));
        Assert.IsTrue(snapshotRows.All(row => row.Chart.Resources == null), "重複検索でリソースを先行解析しません。");
        Assert.AreEqual(4, snapshotRows.Count);
        Assert.AreEqual(3, result.MaterializedChartCount);
        Assert.AreEqual(2, result.ConnectedDirectoryCount);
        Assert.AreEqual(1, result.DuplicateGroups.Count);
        Assert.AreEqual(2, result.DuplicateCharts.Count);
        Assert.IsTrue(result.DuplicateCharts.Any(chart => ReferenceEquals(chart.Token, duplicateBms.Token)));
        Assert.IsFalse(result.DuplicateCharts.Any(chart => ReferenceEquals(chart.Token, uniqueSibling.Token)));
        Assert.IsFalse(result.DuplicateGroups[0].ChartFiles.Any(chart => string.Equals(chart.Path, unrelated.Path, System.StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(result.DuplicateGroups[0].ChartFiles.Single(chart => chart.Kind == ChartFileKind.Bmson).Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));
    }

    /// <summary>
    /// 同一フォルダの大文字小文字違いを含む重複入力でも固有の同梱譜面を同群へ含め、パス表記による分断を検出します。
    /// </summary>
    [TestMethod]
    public void Analyze_DuplicateConnectedDirectoryMatchingIgnoresPathCasing()
    {

        var service = new BmsLibraryDuplicateService();
        ChartFile duplicateLower = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine("C:\\BMS", "DirA", "a.bms"));
        ChartFile duplicateUpper = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine("C:\\BMS", "DIRA", "b.bms"));
        ChartFile uniqueSibling = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Path.Combine("C:\\BMS", "dira", "unique.bms"));

        DuplicateAnalysisResult result = service.Analyze(
            CreateDuplicateAnalysisSnapshot([duplicateLower, duplicateUpper, uniqueSibling], []));

        Assert.AreEqual(1, result.DuplicateGroups.Count);
        Assert.AreEqual(3, result.MaterializedChartCount);
        Assert.AreEqual(2, result.DuplicateCharts.Count);
        Assert.IsTrue(result.DuplicateGroups[0].ChartFiles.Any(chart => string.Equals(chart.Path, uniqueSibling.Path, System.StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// nullまたは空のパスを持つBMSONから重複行を作らず、識別できない譜面の重複索引への混入を検出します。
    /// </summary>
    [TestMethod]
    public void BuildSnapshot_SkipsBmsonRowsWithoutPath()
    {
        List<ChartFile> bmsonSongs =
        [
            ChartTestValues.Empty(ChartFileKind.Bmson) with {
                Path = null,
                RawTitle = "missing path",
                Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            },
            ChartTestValues.Empty(ChartFileKind.Bmson) with {
                Path = string.Empty,
                RawTitle = "blank path",
                Md5 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
            }
        ];

        OwnedDuplicateChartRowSnapshot snapshot = CreateDuplicateAnalysisSnapshot([], bmsonSongs);

        Assert.AreEqual(0, snapshot.Rows.Count);
        Assert.AreEqual(0, snapshot.DuplicateHashCount);
    }

    /// <summary>
    /// 実譜面衝突と保護readmeの将来通常先を含む統合で、全bytes・既存利用者列・採番実pathのDB/所持と一session確定・回収を保ちます。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void MergeChartDirectory_DifferentContentCollisionUsesActualDestinationEverywhere(bool overwriteCustom, bool customCollision)
    {

        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            using var caseWorkspace1 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string tempRootPath = Path.Combine(
                caseWorkspace1.RootDirectory,
                "BeMusicSeeker_DuplicateMergeBmsCollision_" + System.Guid.NewGuid().ToString("N"));
            string srcDir = Path.Combine(tempRootPath, "Src");
            string dstDir = Path.Combine(tempRootPath, "Dst");
            string srcChartPath = Path.Combine(srcDir, "chart.bms");
            string collisionPath = Path.Combine(dstDir, "chart.bms");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);
            File.WriteAllText(srcChartPath, "#PLAYER 1\r\n#TITLE merge source\r\n#ARTIST source\r\n#00111:01\r\n");
            File.WriteAllText(collisionPath, "#PLAYER 1\r\n#TITLE existing destination\r\n#ARTIST existing\r\n#00111:02\r\n");
            byte[] sourceBytes = File.ReadAllBytes(srcChartPath);
            byte[] collisionBytes = File.ReadAllBytes(collisionPath);
            File.WriteAllBytes(Path.Combine(dstDir, "readme.txt"), [1]);
            File.WriteAllBytes(Path.Combine(srcDir, "readme.txt"), [2, 3]);
            File.WriteAllBytes(Path.Combine(srcDir, "readme(1).txt"), [4, 5, 6]);
            File.SetLastWriteTimeUtc(Path.Combine(dstDir, "readme.txt"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path.Combine(srcDir, "readme.txt"), new DateTime(2020, 1, 3, 0, 0, 0, DateTimeKind.Utc));
            string customSource = Path.Combine(srcDir, "CustomOnly", "external.lr2folder");
            Directory.CreateDirectory(Path.Combine(srcDir, "CustomOnly"));
            File.WriteAllText(customSource, "#TITLE External\r\n#COMMAND song.level > 5", Encoding.ASCII);
            string customDestination = Path.Combine(dstDir, "CustomOnly", "external.lr2folder");
            Directory.CreateDirectory(Path.Combine(dstDir, "CustomOnly"));
            if (customCollision)
            {
                File.WriteAllText(customDestination, "#TITLE Existing\r\n#COMMAND song.level < 5", Encoding.ASCII);
                File.SetLastWriteTimeUtc(customDestination, new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            }
            bool sourceCustomWins = !customCollision || overwriteCustom;
            byte[] expectedCustomBytes = File.ReadAllBytes(sourceCustomWins ? customSource : customDestination);
            File.SetLastWriteTimeUtc(customSource, new DateTime(overwriteCustom ? 2022 : 2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            TestBmsLibrary? library = null;
            try
            {
                ChartFile sourceFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(srcChartPath));
                ChartFile existingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(collisionPath));
                existingFile = existingFile with { Favorite = 7 };
                existingFile = existingFile with { AddDate = 12345 };
                existingFile = existingFile with { Tag = "existing-user-tag" };
                using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
                {
                    songDb.InsertOrReplace(new LR2SongDB.folder { path = customSource, type = 2, title = "External", command = "song.level > 5", parent = "old", adddate = 123 });
                    if (customCollision)
                    {
                        songDb.InsertOrReplace(new LR2SongDB.folder
                        {
                            path = customDestination,
                            type = 2,
                            title = "Existing",
                            command = "song.level < 5",
                            parent = Lr2StoredPathReference.Compute(Path.Combine(dstDir, "CustomOnly") + Path.DirectorySeparatorChar),
                            adddate = 456
                        });
                    }
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(sourceFile), typeof(LR2SongDB.song));
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(existingFile), typeof(LR2SongDB.song));
                }

                library = new TestBmsLibrary(databaseScope,
                    songDbPath,
                    null,
                    null,
                    new TestFileMutationService(),
                    new RecordingDialogService(),
                    new TestUiScheduler(() => null),
                    () => new BmsLibraryOptionsSnapshot
                    {
                        OperationModeLR2DB = true,
                        EnableSmartComponentOverwrite = true,
                        KeepSmartOverwriteProtectedFilesByRenaming = true,
                        DeletePendingPackageSourceAfterInstall = false
                    }, settings: TestBmsFactory.CreateRootSettings([tempRootPath], lr2: true))
                {
                    BmsCharts = [sourceFile, existingFile],
                    BmsonCharts = []
                };

                ChartFile ownedExisting = library.BmsCharts.Single(chart => chart.Path == collisionPath);
                var firstMembership = PackageChartEntry.FromChart(ownedExisting);
                var secondMembership = PackageChartEntry.FromChart(ownedExisting);
                library.ChartPackagesInstalled = new System.Collections.ObjectModel.ObservableCollection<ChartPackage>(
                    [ChartPackage.FromChartEntries([firstMembership]), ChartPackage.FromChartEntries([secondMembership])]);

                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(srcDir, dstDir, notices: new LibraryOperationNotices(), operationId: 1);

                Assert.IsTrue(receipt.MergeApplied);
                Assert.IsNotNull(receipt.SessionReceipt);
                Assert.IsTrue(receipt.SessionReceipt.DurableCommit);
                Assert.AreEqual(1, receipt.SessionReceipt.ConfirmedChangeCount);
                Assert.AreEqual(1, receipt.SessionReceipt.CatalogChartPathChangeCount);
                Assert.AreEqual(dstDir, receipt.SessionReceipt.ConfirmedTargets.Single().DestinationPath);
                string actualDestinationPath = Directory.EnumerateFiles(dstDir, "*.bms").Single(path =>
                    !string.Equals(path, collisionPath, StringComparison.Ordinal));

                Assert.AreEqual(srcChartPath, sourceFile.Path);
                Assert.IsTrue(library.BmsCharts.Any(chart => chart.Path == actualDestinationPath));
                Assert.IsFalse(File.Exists(srcChartPath));
                Assert.IsTrue(File.Exists(collisionPath));
                Assert.IsTrue(File.Exists(actualDestinationPath));
                CollectionAssert.AreEqual(collisionBytes, File.ReadAllBytes(collisionPath));
                CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(actualDestinationPath));
                Assert.IsNotNull(library.BmsCharts.SingleOrDefault(file =>
                    string.Equals(file.Path, collisionPath, StringComparison.Ordinal)));
                Assert.IsNotNull(library.BmsCharts.SingleOrDefault(file =>
                    string.Equals(file.Path, actualDestinationPath, StringComparison.Ordinal)));

                using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                LR2SongDB.song existingRow = verify.Find<LR2SongDB.song>(collisionPath);
                Assert.IsNotNull(existingRow);
                Assert.AreEqual(existingFile.Md5, existingRow.hash);
                Assert.AreEqual(7, existingRow.favorite);
                Assert.AreEqual(12345, existingRow.adddate);
                Assert.AreEqual("existing-user-tag", existingRow.tag);
                Assert.AreEqual(1, existingRow.txt);
                ChartFile committedExisting = library.BmsCharts.Single(chart => chart.Path == collisionPath);
                Assert.AreSame(ownedExisting.Token, committedExisting.Token);
                Assert.AreEqual(1, committedExisting.Txt);
                Assert.AreEqual(1, firstMembership.Chart.Txt);
                Assert.AreEqual(1, secondMembership.Chart.Txt);

                LR2SongDB.song movedRow = verify.Find<LR2SongDB.song>(actualDestinationPath);
                Assert.IsNotNull(movedRow);
                Assert.AreEqual(sourceFile.Md5, movedRow.hash);
                Assert.AreEqual(1, movedRow.txt);
                Assert.IsNull(verify.Find<LR2SongDB.song>(srcChartPath));
                CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(dstDir, "readme.txt")));
                CollectionAssert.AreEqual(new byte[] { 4, 5, 6 }, File.ReadAllBytes(Path.Combine(dstDir, "readme(1).txt")));
                CollectionAssert.AreEqual(new byte[] { 2, 3 }, File.ReadAllBytes(Path.Combine(dstDir, "readme(2).txt")));
                CollectionAssert.AreEqual(expectedCustomBytes, File.ReadAllBytes(customDestination));
                if (sourceCustomWins)
                {
                    Assert.IsNull(verify.Find<LR2SongDB.folder>(customSource));
                }
                else
                {
                    // skipは移転事実ではなく、確定後cleanupで消える元customの即時DB退役は既存保証に含めません。
                    LR2SongDB.folder skippedCustom = verify.Find<LR2SongDB.folder>(customSource);
                    Assert.IsNotNull(skippedCustom);
                    Assert.AreEqual("External", skippedCustom.title);
                    Assert.AreEqual("song.level > 5", skippedCustom.command);
                    Assert.AreEqual(123, skippedCustom.adddate);
                    Assert.AreEqual("old", skippedCustom.parent);
                }
                LR2SongDB.folder movedCustom = verify.Find<LR2SongDB.folder>(customDestination);
                Assert.IsNotNull(movedCustom);
                Assert.AreEqual(sourceCustomWins ? "song.level > 5" : "song.level < 5", movedCustom.command);
                Assert.AreEqual(sourceCustomWins ? "External" : "Existing", movedCustom.title);
                Assert.AreEqual(sourceCustomWins ? 123 : 456, movedCustom.adddate);
                Assert.AreEqual(Lr2StoredPathReference.Compute(Path.Combine(dstDir, "CustomOnly") + Path.DirectorySeparatorChar), movedCustom.parent);
                Assert.IsNotNull(verify.Find<LR2SongDB.folder>(Path.Combine(dstDir, "CustomOnly") + Path.DirectorySeparatorChar));
                CollectionAssert.AreEquivalent(new[] { customDestination, collisionPath, actualDestinationPath, Path.Combine(dstDir, "readme.txt"),
                    Path.Combine(dstDir, "readme(1).txt"), Path.Combine(dstDir, "readme(2).txt") }, Directory.GetFiles(dstDir, "*", System.IO.SearchOption.AllDirectories));
                Assert.IsFalse(Directory.Exists(srcDir));
                Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable admission));
                admission.Dispose();
            }
            finally
            {
                library?.RequestShutdown("protected-name-merge");
                if (Directory.Exists(tempRootPath))
                {
                    Directory.Delete(tempRootPath, recursive: true);
                }
            }
        });
    }

    /// <summary>
    /// 所持側（統合先）に「既に所持」の記録があっても、その実ファイルが一件も実在しなければ、統合元の最後のコピーを消さずに統合を物理変更の前に見送ります。
    /// 見送る場合は、統合元・統合先のファイルとバイト列・全DB行（欠落した行を含む）・所持を変えず、統合元の固有の譜面も移さず、専用の案内を一件だけ出し、
    /// 汎用の統合失敗の案内・失敗の事実・確定を作りません。裏付けは、同じ主ハッシュの別名ファイル（欠落と実在の並びの順序によらず）・統合先以外のフォルダの実在でも成立し、
    /// その場合は従来どおり統合して統合元を消します。統合元の配下の子フォルダにしか実在しないコピーは裏付けにしません。
    /// DB行だけで所持を判定する誤り、移動元自身や配下のコピーを裏付けに数える誤り、一部だけ統合する誤り、最初の候補だけ・同名・統合先だけを確かめる誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow("bms-missing", false)]
    [DataRow("bmson-missing", false)]
    [DataRow("under-source-only", false)]
    [DataRow("alias-in-keep", true)]
    [DataRow("present-last", true)]
    [DataRow("present-first", true)]
    [DataRow("elsewhere-only", true)]
    public void MergeChartDirectory_AlreadyOwnedWithoutActualFile_RefusesBeforeAnyChangeUnlessBackedByAFile(string scenario, bool expectApplied)
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.Combine(Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException(), "Library");
            string source = Path.Combine(root, "Source"), keep = Path.Combine(root, "Keep");
            bool bmson = scenario == "bmson-missing";
            string ext = bmson ? ".bmson" : ".bms";
            string Text(string id) => bmson
                ? "{\"version\":\"1.0.0\",\"info\":{\"title\":\"" + id + "\",\"artist\":\"a\",\"mode_hint\":\"beat-7k\"},\"sound_channels\":[]}"
                : "#PLAYER 1\r\n#TITLE T\r\n#BPM 120\r\n#COMMENT " + id + "\r\n#00111:01\r\n";
            var registered = new List<string>();
            var deleted = new List<string>();
            void Add(string directory, string name, string id, bool exists = true)
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, name);
                File.WriteAllText(path, Text(id));
                registered.Add(path);
                if (!exists) { deleted.Add(path); }
            }
            string? backing = null;
            string alias = Path.Combine(keep, "alias" + ext), expectedChart = Path.Combine(source, "x" + ext);
            switch (scenario)
            {
                case "alias-in-keep": Add(keep, "x" + ext, "X", exists: false); Add(keep, "alias" + ext, "X"); backing = alias; break;
                case "present-last": Add(keep, "a" + ext, "X", exists: false); Add(keep, "b" + ext, "X"); backing = Path.Combine(keep, "b" + ext); break;
                case "present-first": Add(keep, "a" + ext, "X"); Add(keep, "b" + ext, "X", exists: false); backing = Path.Combine(keep, "a" + ext); break;
                case "elsewhere-only": Add(keep, "x" + ext, "X", exists: false); Add(Path.Combine(root, "Other"), "x" + ext, "X"); backing = Path.Combine(root, "Other", "x" + ext); break;
                case "under-source-only": Add(keep, "x" + ext, "X", exists: false); Add(Path.Combine(source, "Sub"), "x" + ext, "X"); expectedChart = Path.Combine(source, "Sub", "x" + ext); break;
                default: Add(keep, "x" + ext, "X", exists: false); break;
            }
            Add(source, "x" + ext, "X");
            Add(source, "y" + ext, "Y");
            File.WriteAllText(Path.Combine(source, "s.wav"), "source audio");
            ChartFile[] charts = [.. registered.Select(path => bmson
                ? ChartTestValues.ReadBmson(path)
                : BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)))];
            ChartFile[] bmsCharts = [.. charts.Where(chart => chart.Kind == ChartFileKind.Bms)];
            ChartFile[] bmsonCharts = [.. charts.Where(chart => chart.Kind == ChartFileKind.Bmson)];
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new RecordingDialogService(),
                new TestUiScheduler(() => null), () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false, BMSInstallDir = root },
                settings: TestBmsFactory.CreateRootSettings([root]))
            { BmsCharts = bmsCharts, BmsonCharts = bmsonCharts };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(bmsCharts);
            gateway.UpsertBmsonSongs(bmsonCharts);
            LibraryResourceIndexTestSupport.GetOwner(library).Replace(LibraryResourceIndex.CreateFromScanResult(ChartDirectoryScanTestSupport.BuildFromRoots([root])));
            foreach (string path in deleted) { File.Delete(path); }
            SortedDictionary<string, byte[]> TreeNow() => new(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
            string[] RowsNow()
            {
                using LR2SongDBExtended db = gateway.OpenSongDbReadOnly();
                return [.. db.Table<LR2SongDB.song>().Select(row => row.path + "|" + row.hash)
                    .Concat(db.Table<LR2SongDBExtended.bmson_song>().Select(row => row.path + "|bmson"))
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)];
            }
            SortedDictionary<string, byte[]> treeBefore = TreeNow();
            string[] rowsBefore = RowsNow();
            string[] chartPathsBefore = [.. library.BmsCharts.Concat(library.BmsonCharts).Select(chart => chart.Path).OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
            var notices = new LibraryOperationNotices();
            try
            {
                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(source, keep, notices: notices, operationId: 1);

                if (expectApplied)
                {
                    Assert.IsTrue(receipt.MergeApplied);
                    // 統合先の欠落した行は確定後の保守が読み込めず、その既存の案内だけが出ます。見送りの案内や汎用の統合失敗の案内は出しません。
                    Assert.IsTrue(notices.Snapshot().All(notice => deleted.Any(path => notice.MessageBoxText.Contains(path))), "裏付けがあれば、従来どおり統合します。");
                    Assert.IsFalse(Directory.Exists(source), "統合元は消えます。");
                    Assert.IsTrue(File.Exists(Path.Combine(keep, "y" + ext)), "固有の譜面は移ります。");
                    Assert.IsNotNull(backing);
                    CollectionAssert.AreEqual(treeBefore[backing], File.ReadAllBytes(backing), "裏付けのファイルは変わりません。");
                    return;
                }

                Assert.IsFalse(receipt.MergeApplied);
                Assert.AreEqual(0, receipt.SessionReceipt.ConfirmedChangeCount);
                Assert.AreEqual(0, receipt.SessionReceipt.ApplyCounts.CatalogApplyCount);
                Assert.IsNull(receipt.SessionReceipt.PrimaryFailure, "失敗の事実を持たない未適用です。");
                Assert.IsFalse(receipt.SessionReceipt.HasRequiredFailure);
                BMSLibrary.OperationDialogMessage notice = notices.Snapshot().Single();
                Assert.AreEqual(string.Format(Resources.Warn_BmsFolderMergeOwnedChartFileMissing, source, expectedChart), notice.MessageBoxText);
                CollectionAssert.AreEqual(treeBefore.Keys.ToArray(), TreeNow().Keys.ToArray(), "どちらのフォルダのファイルの集合も変わりません。");
                foreach (KeyValuePair<string, byte[]> item in TreeNow()) { CollectionAssert.AreEqual(treeBefore[item.Key], item.Value, item.Key); }
                Assert.IsFalse(File.Exists(Path.Combine(keep, "y" + ext)), "固有の譜面も部分的に移しません。");
                CollectionAssert.AreEqual(rowsBefore, RowsNow(), "所持側の欠落した行を含む全DB行が変わりません。");
                CollectionAssert.AreEqual(chartPathsBefore,
                    library.BmsCharts.Concat(library.BmsonCharts).Select(chart => chart.Path).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray());
            }
            finally { library.RequestShutdown("merge-owned-file-missing"); }
        });
    }

    private static OwnedDuplicateChartRowSnapshot CreateDuplicateAnalysisSnapshot(
        IEnumerable<ChartFile> bmsFiles,
        IEnumerable<ChartFile> bmsonSongs)
    {
        List<ChartFile> bmsFileList = [.. (bmsFiles ?? []).Where(file => file != null)];
        List<DuplicateChartRow> rows = [.. new[]
            {
                bmsFileList
                    .Select(file => (file)),
                (bmsonSongs ?? [])
                    .Where(song => song != null)
                    .Select(song => (song))
            }
            .SelectMany(charts => charts)
            .Select(DuplicateChartRow.CreateFromChart)
            .Where(row => row != null)];
        return new OwnedDuplicateChartRowSnapshot(rows, bmsFileList);
    }


    /// <summary>登録本体と空の登録子を含む統合元を物理変更前に拒否し、元先の譜面・音源・DB・所持を保全します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MergeChartDirectory_RejectsRegisteredSourceScope(bool emptyChild)
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            ChartFile[] charts = [LibraryResourceIndexTestSupport.CreateChart(source, "same.bms") with { Favorite = 7, Tag = "source-tag" }, LibraryResourceIndexTestSupport.CreateChart(destination, "same.bms") with { Favorite = 3, Tag = "destination-tag" }];
            string bmsonPath = Path.Combine(source, "unique.bmson");
            File.WriteAllText(bmsonPath, "{\"version\":\"1.0.0\",\"info\":{\"title\":\"Unique\",\"artist\":\"Artist\",\"mode_hint\":\"beat-7k\"},\"sound_channels\":[]}");
            ChartFile bmson = ChartTestValues.ReadBmson(bmsonPath) with { Token = new OwnedChartToken(), Favorite = 5, Tag = "bmson-tag" };
            string registration = emptyChild ? Path.Combine(source, "EmptyRegistered") : source;
            Directory.CreateDirectory(registration);
            File.WriteAllText(Path.Combine(source, "source.wav"), "source audio");
            File.WriteAllText(Path.Combine(destination, "destination.wav"), "destination audio");
            string configPath = Path.Combine(root, "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(configPath);
            settings.OperationModeLR2DB = emptyChild;
            settings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([root, registration]);
            settings.BMSRootPath = root;
            settings.BMSInstallDir = root;
            settings.ScanBmsFilesOnStartup = false;
            if (emptyChild)
            {
                settings.LR2RootPath = Path.Combine(root, "LR2");
                settings.LR2ConfigXmlPath = TestLr2ConfigFactory.CreateLr2Config(settings.LR2RootPath, root, registration).ConfigFilePath;
            }
            settings.Save();
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null),
                settings: settings)
            { BmsCharts = charts, BmsonCharts = [bmson] };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(charts);
            gateway.UpsertBmsonSongs([bmson]);
            var originalBytes = charts.Append(bmson).ToDictionary(chart => chart.Path, chart => File.ReadAllBytes(chart.Path));
            string[] registrations = new BmsRootRegistrationStore(settings, () => library.FixtureLr2Owner).CaptureUserRoots().ToArray();
            try
            {
                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(source, destination, 1, new LibraryOperationNotices(), reportAtTerminal: true);
                Assert.IsFalse(receipt.MergeApplied);
                Assert.AreEqual(0, receipt.SessionReceipt.ApplyCounts.CatalogApplyCount);
                Assert.AreEqual(0, receipt.SessionReceipt.ConfirmedChangeCount);
                foreach (KeyValuePair<string, byte[]> item in originalBytes) { CollectionAssert.AreEqual(item.Value, File.ReadAllBytes(item.Key)); }
                Assert.IsFalse(File.Exists(Path.Combine(destination, "unique.bmson")));
                Assert.AreEqual("source audio", File.ReadAllText(Path.Combine(source, "source.wav")));
                Assert.AreEqual("destination audio", File.ReadAllText(Path.Combine(destination, "destination.wav")));
                Assert.IsTrue(Directory.Exists(registration));
                CollectionAssert.AreEquivalent(charts.Select(chart => chart.Path).ToArray(), library.BmsCharts.Select(chart => chart.Path).ToArray());
                using LR2SongDBExtended db = gateway.OpenSongDbReadOnly();
                CollectionAssert.AreEquivalent(charts.Select(chart => chart.Path).ToArray(), db.Table<LR2SongDB.song>().Select(row => row.path).ToArray());
                foreach (ChartFile chart in charts) { Assert.AreEqual(chart.Favorite, db.Find<LR2SongDB.song>(chart.Path).favorite); Assert.AreEqual(chart.Tag, db.Find<LR2SongDB.song>(chart.Path).tag); }
                Assert.AreEqual(bmson.Path, db.Table<LR2SongDBExtended.bmson_song>().Single().path);
            }
            finally { library.RequestShutdown("registered-merge-rejection"); }
            Settings loaded = TestSettingsFactory.OpenSettings(configPath);
            var reloaded = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null),
                settings: loaded)
            { StartupBackgroundTaskScheduler = (_, _, _, _) => false };
            try
            {
                CollectionAssert.AreEqual(registrations, new BmsRootRegistrationStore(loaded, () => reloaded.FixtureLr2Owner).CaptureUserRoots().ToArray());
                Assert.AreEqual(root, loaded.BMSInstallDir);
                reloaded.InitializeStartup(null);
                CollectionAssert.AreEquivalent(charts.Select(chart => chart.Path).ToArray(), reloaded.BmsCharts.Select(chart => chart.Path).ToArray());
                Assert.AreEqual(bmson.Path, reloaded.BmsonCharts.Single().Path);
                foreach (ChartFile chart in charts) { ChartFile current = reloaded.BmsCharts.Single(item => item.Path == chart.Path); Assert.AreEqual(chart.Md5, current.Md5); Assert.AreEqual(chart.Favorite, current.Favorite); Assert.AreEqual(chart.Tag, current.Tag); }
                Assert.AreEqual(bmson.Md5, reloaded.BmsonCharts.Single().Md5);
            }
            finally { reloaded.RequestShutdown("registered-merge-reload"); }
        });
    }

    /// <summary>登録配下の通常作品と同prefix兄弟は統合でき、元を消費して実保存・次回読込みまで統合先へ揃います。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MergeChartDirectory_AllowsOrdinaryChildAndSimilarSibling(bool similarSibling)
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string registered = Path.Combine(root, "A");
            string source = similarSibling ? Path.Combine(root, "A2") : Path.Combine(registered, "Source");
            string destination = Path.Combine(registered, "Destination");
            ChartFile[] charts = [LibraryResourceIndexTestSupport.CreateChart(source, "same.bms"), LibraryResourceIndexTestSupport.CreateChart(source, "unique.bms"), LibraryResourceIndexTestSupport.CreateChart(destination, "same.bms")];
            File.WriteAllText(Path.Combine(source, "source.wav"), "source audio");
            File.WriteAllText(Path.Combine(destination, "kept.wav"), "destination audio");
            string configPath = Path.Combine(root, "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(configPath);
            settings.OperationModeLR2DB = false;
            settings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([registered]);
            settings.BMSRootPath = registered;
            settings.BMSInstallDir = registered;
            settings.ScanBmsFilesOnStartup = false;
            settings.Save();
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null),
                settings: settings)
            { BmsCharts = charts };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs(charts);
            string[] expected = [Path.Combine(destination, "same.bms"), Path.Combine(destination, "unique.bms")];
            try
            {
                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(source, destination, 1, new LibraryOperationNotices(), reportAtTerminal: true);
                Assert.IsTrue(receipt.MergeApplied, receipt.SessionReceipt.PrimaryFailure?.ToString());
                Assert.AreEqual(1, receipt.SessionReceipt.ApplyCounts.CatalogApplyCount);
                Assert.IsFalse(Directory.Exists(source));
                Assert.AreEqual("source audio", File.ReadAllText(Path.Combine(destination, "source.wav")));
                Assert.AreEqual("destination audio", File.ReadAllText(Path.Combine(destination, "kept.wav")));
                CollectionAssert.AreEquivalent(expected, library.BmsCharts.Select(chart => chart.Path).ToArray());
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                CollectionAssert.AreEquivalent(expected, db.Table<LR2SongDB.song>().Select(row => row.path).ToArray());
            }
            finally { library.RequestShutdown("ordinary-registered-child-merge"); }
            Settings loaded = TestSettingsFactory.OpenSettings(configPath);
            var reloaded = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null),
                settings: loaded)
            { StartupBackgroundTaskScheduler = (_, _, _, _) => false };
            try
            {
                CollectionAssert.AreEqual(new[] { registered }, BmsRootRegistrationStore.CaptureStandaloneRoots(loaded).ToArray());
                reloaded.InitializeStartup(null);
                CollectionAssert.AreEquivalent(expected, reloaded.BmsCharts.Select(chart => chart.Path).ToArray());
            }
            finally { reloaded.RequestShutdown("ordinary-registered-child-reload"); }
        });
    }

    /// <summary>
    /// リンクのない統合は、隠しフォルダ・二階層の入れ子フォルダ・統合先の対応する通常ディレクトリを含んでも従来どおり成功し、
    /// 配下を相対配置のまま統合先へ移して案内を出さない。リンクの検査が隠し属性の項目や通常のディレクトリを拒否する誤り、
    /// 入れ子や既存の統合先を壊す誤り、成功する統合へ案内を出す誤りを検出する。
    /// </summary>
    /// <remarks>リンクを含む統合の拒否は、実リンクを作れる専用環境のsuiteが担当する。ここは日常検証でリンクのない通常の経路を保つ。</remarks>
    [TestMethod]
    public void MergeChartDirectory_HiddenAndNestedDirectoriesWithoutLinksMergeWithoutNotice()
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            ChartFile[] charts = [LibraryResourceIndexTestSupport.CreateChart(source, "same.bms"), LibraryResourceIndexTestSupport.CreateChart(source, "unique.bms"), LibraryResourceIndexTestSupport.CreateChart(destination, "same.bms")];
            string hidden = Path.Combine(source, ".hidden");
            Directory.CreateDirectory(hidden);
            File.WriteAllText(Path.Combine(hidden, "hidden.wav"), "hidden audio");
            File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
            Directory.CreateDirectory(Path.Combine(source, "Nested", "Level2"));
            File.WriteAllText(Path.Combine(source, "Nested", "Level2", "deep.wav"), "deep audio");
            Directory.CreateDirectory(Path.Combine(destination, "Nested", "Level2"));
            File.WriteAllText(Path.Combine(destination, "Nested", "Level2", "existing.wav"), "existing audio");
            File.WriteAllText(Path.Combine(destination, "Nested", "existing.txt"), "existing text");
            Settings settings = TestBmsFactory.CreateRootSettings([root]);
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new RecordingDialogService(),
                new TestUiScheduler(() => null), settings: settings)
            { BmsCharts = charts };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs(charts);
            var notices = new LibraryOperationNotices();
            try
            {
                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(source, destination, 1, notices, reportAtTerminal: true);

                Assert.IsTrue(receipt.MergeApplied, receipt.SessionReceipt.PrimaryFailure?.ToString());
                Assert.AreEqual(0, notices.Snapshot().Count);
                Assert.AreEqual("hidden audio", File.ReadAllText(Path.Combine(destination, ".hidden", "hidden.wav")));
                Assert.AreEqual("deep audio", File.ReadAllText(Path.Combine(destination, "Nested", "Level2", "deep.wav")));
                Assert.AreEqual("existing audio", File.ReadAllText(Path.Combine(destination, "Nested", "Level2", "existing.wav")));
                Assert.AreEqual("existing text", File.ReadAllText(Path.Combine(destination, "Nested", "existing.txt")));
                Assert.IsTrue(File.Exists(Path.Combine(destination, "unique.bms")));
                Assert.IsFalse(Directory.Exists(source));
            }
            finally { library.RequestShutdown("hidden-nested-merge"); }
        });
    }

    /// <summary>実統合とsource後片付けの終端で旧新祖先の六分類・reverseを揃え、cleanup失敗時の実残存資源も親へ反映します。統合元と配下のサウンドセットディレクトリは、どちらの場合も統合先へ追従します。</summary>
    /// <remarks>本番session・小実DB・実FSを使い、cleanupだけを既存物理portで制御します。既存の確定/保守失敗行列は別caseに維持します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MergeChartDirectory_RefreshesAncestorResourcesAfterSourceCleanup(bool cleanupFails)
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string common = Path.Combine(Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException(), "Library");
            string oldParent = Path.Combine(common, "Old");
            string newParent = Path.Combine(common, "New");
            string source = Path.Combine(oldParent, "Child");
            string destination = Path.Combine(newParent, "Pack");
            string sibling = Path.Combine(common, "Sibling");
            ChartFile[] charts =
            [
                LibraryResourceIndexTestSupport.CreateChart(common, "common.bms"),
                LibraryResourceIndexTestSupport.CreateChart(oldParent, "old.bms"),
                LibraryResourceIndexTestSupport.CreateChart(newParent, "new.bms"),
                LibraryResourceIndexTestSupport.CreateChart(sibling, "sibling.bms"),
                LibraryResourceIndexTestSupport.CreateChart(source, "target.bms", "#WAV01 sound.wav\n#00111:01\n")
            ];
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(destination, "kept.wav"), "destination resource");
            File.WriteAllText(Path.Combine(sibling, "keep.wav"), "sibling resource");
            foreach (string resource in new[] { "sound.wav", "image.png", "movie.mpg" }) { File.WriteAllText(Path.Combine(source, resource), resource); }
            var cleanupFailure = new IOException("ancestor-cleanup-failure");
            bool cleanupReached = false;
            var filesystem = new TestFileMutationService
            {
                BeforeDeleteDirectory = path =>
                {
                    if (!path.Equals(source, StringComparison.OrdinalIgnoreCase)) { return; }
                    cleanupReached = true;
                    if (cleanupFails)
                    {
                        File.WriteAllText(Path.Combine(source, "orphan.wav"), "resource left by failed cleanup");
                        throw cleanupFailure;
                    }
                }
            };
            var enumerator = new RecordingRootFileEnumerator();
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                filesystem,
                new RecordingDialogService(),
                new TestUiScheduler(() => null),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false },
                settings: TestBmsFactory.CreateRootSettings([common]),
                rootFileEnumerator: enumerator)
            { BmsCharts = charts };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs(charts);
            LibraryResourceIndexOwner owner = LibraryResourceIndexTestSupport.GetOwner(library);
            owner.Replace(LibraryResourceIndex.CreateFromScanResult(ChartDirectoryScanTestSupport.BuildFromRoots([common])));
            LibraryResourceIndexSnapshot before = owner.CaptureSnapshot();
            library.FixtureSettings.SoundSetDirectories = StandaloneBmsRootPathSettings.Serialize([source, Path.Combine(source, "Sub"), destination, sibling]);
            try
            {
                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(source, destination, notices: new LibraryOperationNotices(), operationId: 1, reportAtTerminal: true);
                LibraryResourceIndexSnapshot after = owner.CaptureSnapshot();
                Assert.IsTrue(cleanupReached);
                // 統合先は最初の譜面が入るため、統合元は残った資源を祖先へ戻すために読みます。祖先は読みません。
                CollectionAssert.AreEquivalent(cleanupFails ? new[] { destination, source } : [destination], enumerator.Requests.Single());
                Assert.IsTrue(receipt.MergeApplied, receipt.SessionReceipt.PrimaryFailure?.ToString());
                Assert.IsNull(receipt.SessionReceipt.FinalizationFailure);
                CollectionAssert.AreEqual(new[] { destination, Path.Combine(destination, "Sub"), sibling },
                    StandaloneBmsRootPathSettings.Deserialize(library.FixtureSettings.SoundSetDirectories).ToArray());
                Assert.AreEqual(cleanupFails, receipt.SessionReceipt.CleanupFailure != null);
                if (cleanupFails)
                {
                    Assert.IsNotNull(receipt.SessionReceipt.CleanupFailure);
                    StringAssert.Contains(receipt.SessionReceipt.CleanupFailure.ToString(), "ancestor-cleanup-failure");
                }
                Assert.AreEqual(1, receipt.SessionReceipt.ApplyCounts.ReverseLookupApplyCount);
                Assert.AreEqual(before.Generation + 1, after.Generation);
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsNull(after.DirectoryLookupCache.GetEntryOrNull(source));
                Assert.AreSame(before.DirectoryLookupCache.GetEntryOrNull(sibling), after.DirectoryLookupCache.GetEntryOrNull(sibling));
                string[] oldAudio = cleanupFails ? ["Child/orphan.wav"] : [];
                LibraryResourceIndexTestSupport.AssertEntry(after.DirectoryLookupCache, oldParent, oldAudio, [], [], oldAudio, [], []);
                LibraryResourceIndexTestSupport.AssertEntry(after.DirectoryLookupCache, newParent,
                    ["Pack/sound.wav", "Pack/kept.wav"], ["Pack/image.png"], ["Pack/movie.mpg"], [], [], []);
                LibraryResourceIndexTestSupport.AssertEntry(after.DirectoryLookupCache, destination,
                    ["sound.wav", "kept.wav"], ["image.png"], ["movie.mpg"], ["sound.wav", "kept.wav"], ["image.png"], ["movie.mpg"]);
                LibraryResourceIndexTestSupport.AssertEntry(after.DirectoryLookupCache, common,
                    cleanupFails ? ["Old/Child/orphan.wav", "New/Pack/sound.wav", "New/Pack/kept.wav", "Sibling/keep.wav"]
                        : ["New/Pack/sound.wav", "New/Pack/kept.wav", "Sibling/keep.wav"],
                    ["New/Pack/image.png"], ["New/Pack/movie.mpg"], [], [], []);
                LibraryResourceIndexTestSupport.AssertEntry(before.DirectoryLookupCache, oldParent,
                    ["Child/sound.wav"], ["Child/image.png"], ["Child/movie.mpg"], [], [], []);
                Assert.AreEqual(0, after.DirectoryLookupCache.GetDirectoriesByAudioRelativeHash(LibraryResourceIndexTestSupport.ResourceHash("Child/sound.wav")).Count);
                CollectionAssert.AreEqual(new[] { newParent }, after.DirectoryLookupCache.GetDirectoriesByAudioRelativeHash(LibraryResourceIndexTestSupport.ResourceHash("Pack/sound.wav")).ToArray());
                CollectionAssert.AreEqual(new[] { newParent }, after.DirectoryLookupCache.GetDirectoriesByImageRelativeHash(LibraryResourceIndexTestSupport.ResourceHash("Pack/image.png")).ToArray());
                CollectionAssert.AreEqual(new[] { newParent }, after.DirectoryLookupCache.GetDirectoriesByMovieRelativeHash(LibraryResourceIndexTestSupport.ResourceHash("Pack/movie.mpg")).ToArray());
                Assert.AreEqual(cleanupFails, Directory.Exists(source));
                Assert.IsTrue(File.Exists(Path.Combine(destination, "target.bms")));
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.IsNull(db.Find<LR2SongDB.song>(charts[4].Path));
                Assert.IsNotNull(db.Find<LR2SongDB.song>(Path.Combine(destination, "target.bms")));
            }
            finally { library.RequestShutdown("merge-ancestor-test"); }
        });
    }

    /// <summary>
    /// BMSONの所持集合を置換すると既存の重複群を失効させ、古い検索結果を現在値として残す誤りを検出します。
    /// </summary>
    [TestMethod]
    public void BmsonSongsSetter_InvalidatesDuplicateCache()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                DuplicateChartGroups =
                [
                    new DuplicateGroup(
                        [
                            (CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", @"C:\BMS\DirA\a.bms"))
                        ],
                        [@"C:\BMS\DirA"])
                ],

                BmsonCharts =
                [
                    ChartTestValues.Empty(ChartFileKind.Bmson) with {
                        Path = @"C:\BMS\DirA\chart.bmson",
                        Folder = @"C:\BMS\DirA",
                        Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
                    }
                ]
            };

            Assert.IsNull(library.DuplicateChartGroups);
        });
    }

    /// <summary>直接の重複警告writerが追加・解除した同receiptを全排他解放後に配送し、通知先失敗でも確定値を維持する。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void SearchDuplicateChartGroups_PublishesCommittedWarningsAfterLocksRelease(bool clearWarning, bool notificationFails)
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            ChartFile first = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", @"C:\BMS\DirA\a.bms");
            if (clearWarning)
            {
                first = first with { Warnings = [ChartWarning.Create(ChartWarningKind.DuplicateChart)] };
            }
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts = clearWarning ? [first] : [first, CreateFile(first.Md5, @"C:\BMS\DirB\b.bms")]
            };
            CatalogChartCollectionSnapshot before = library.CaptureNormalLibraryChartSnapshot();
            int handled = library.NormalLibraryRefreshNotificationVersion;
            var delivered = new List<CatalogCommitReceipt>();
            bool locksReleased = true;
            library.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion)) { return; }
                locksReleased &= !library.IsWriteLockHeldInitializeMin && !library.IsWriteLockHeldInitializeBMSFiles
                    && !library.IsWriteLockHeldDuplicateChartGroups;
                delivered.AddRange(library.GetNormalLibraryRefreshNotificationsAfter(handled).CatalogCommits);
                if (notificationFails) { throw new InvalidOperationException("notification failed after commit"); }
            };
            library.SearchDuplicateChartGroups();
            Assert.IsTrue(locksReleased);
            Assert.AreEqual(1, delivered.Count);
            CatalogCommitReceipt receipt = delivered[0];
            Assert.AreEqual(before.CatalogRevision + 1, receipt.Revision);
            Assert.AreEqual(library.CatalogRevision, receipt.Revision);
            Assert.AreEqual(clearWarning, before.BmsRows[0].Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));
            Assert.AreEqual(!clearWarning, receipt.Snapshot.BmsRows[0].Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));
            Assert.AreSame(library.BmsCharts[0], receipt.Snapshot.BmsRows[0]);
            library.SearchDuplicateChartGroups();
            Assert.AreEqual(1, delivered.Count);
            Assert.AreEqual(receipt.Revision, library.CatalogRevision);
        });
    }

    /// <summary>
    /// 保証：重複検索が新しい群を格納したら、群の変更通知は検索から戻る前に呼出しスレッドへ、ライブラリの全ロックの解放後に配送され、
    /// 通知時点で戻り後と同じ群を読める。群の通知は警告の一覧通知より先に届き、0群でも警告の変更が無くても通知し、キャッシュ命中では通知しない。
    /// 通知先の失敗は検索の結果と警告の一覧通知を妨げない。
    /// </summary>
    /// <remarks>
    /// 受け手は群の通知の中で一覧の構築を失効させるため、通知が検索の戻り後に遅れて届くと、データ準備の完成通知や保守結果の後に受理した表示要求を取り消す。
    /// 遅い通知による取消し自体は契約上起こらない順序なので再現せず、通知の時機と所在をここで固定する。
    /// 通知先は失敗を記録だけで握る経路から呼ばれるため、通知先の中では表明せず、観測値を記録して戻り後に表明する。
    /// 読取りロックの保持は公開の状態から区別できないため、非公開の3つのロックを直接読む。
    /// </remarks>
    [TestMethod]
    [DataRow("duplicates")]
    [DataRow("noDuplicates")]
    [DataRow("subscriberThrows")]
    [DataRow("reSearch")]
    public void SearchDuplicateChartGroups_DeliversGroupsChangeOnCallerAfterAllLocksBeforeReturn(string scenario)
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            ChartFile first = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", @"C:\BMS\DirA\a.bms");
            bool hasDuplicates = scenario != "noDuplicates";
            bool? reSearchWasIncremental = null;
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts = hasDuplicates ? [first, CreateFile(first.Md5, @"C:\BMS\DirB\b.bms")] : [first]
            };
            if (scenario == "reSearch")
            {
                // 差分の再検索でも通知順を保つため、初回検索の後に所持集合を増分で変えて結果を失効させ、再検索を観測対象にする。
                library.DuplicateAnalysisObserver = analysis => reSearchWasIncremental = analysis.IsIncremental;
                library.SearchDuplicateChartGroups();
                Assert.AreEqual(false, reSearchWasIncremental, "初回は全体解析");
                OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(library).Commit(state => state.UpsertCharts([CreateFile(first.Md5, @"C:\BMS\DirC\c.bms")]));
                library.BmsonCharts = [ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = @"C:\BMS\DirD\d.bmson", Md5 = new string('d', 32) }];
                Assert.IsNull(library.DuplicateChartGroups, "再検索の前提として結果が失効している");
            }
            string[] gateNames = ["rwlockBMSFilesInitializedMin", "rwlockBMSFiles", "rwlockDuplicateChartGroups"];
            var groupNotifications = new List<(int ThreadId, string[] Holds, List<DuplicateGroup>? Groups)>();
            var order = new List<string>();
            library.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is not (nameof(BMSLibrary.DuplicateChartGroups) or nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion))) { return; }
                order.Add(args.PropertyName);
                if (args.PropertyName == nameof(BMSLibrary.DuplicateChartGroups))
                {
                    groupNotifications.Add((Environment.CurrentManagedThreadId,
                        [.. gateNames.SelectMany(name => InstallServiceComponentTestSupport.CaptureLibraryGateHoldsOnCurrentThread(library, name)
                            .Select(hold => name + "の" + hold))],
                        library.DuplicateChartGroups));
                }
                if (scenario == "subscriberThrows") { throw new InvalidOperationException("subscriber failed: " + args.PropertyName); }
            };
            int caller = Environment.CurrentManagedThreadId;

            library.SearchDuplicateChartGroups();

            if (scenario == "reSearch") { Assert.AreEqual(true, reSearchWasIncremental, "失効後の再検索は差分解析"); }
            var afterReturn = groupNotifications.ToList();
            List<DuplicateGroup>? groups = library.DuplicateChartGroups;
            Assert.IsTrue(afterReturn.Count >= 1, "SearchDuplicateChartGroupsの戻り前にグループ変更通知が配送されていません。");
            Assert.IsNotNull(groups, "購読者の失敗が検索の結果を妨げました。");
            foreach ((int threadId, string[] holds, List<DuplicateGroup>? observed) in afterReturn)
            {
                Assert.AreEqual(caller, threadId, $"グループ変更通知を呼出しスレッド（{caller}）以外の{threadId}で配送しました。");
                Assert.AreEqual(0, holds.Length, string.Join("、", holds) + "を保持したままグループ変更通知を配送しました。");
                Assert.AreSame(groups, observed, "グループ変更通知の時点で、戻り後と同じ群を読めません。");
            }
            Assert.AreEqual(hasDuplicates ? 1 : 0, groups.Count, "検索結果の群数の前提");
            int warningNotifications = order.Count(name => name == nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion));
            if (hasDuplicates)
            {
                Assert.IsTrue(warningNotifications >= 1, "購読者の失敗が検索の結果または警告の一覧通知を妨げました。");
                Assert.IsTrue(order.IndexOf(nameof(BMSLibrary.DuplicateChartGroups)) < order.IndexOf(nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion)),
                    "グループ変更通知を警告の一覧通知より後に配送しました（順序：" + string.Join(", ", order) + "）。");
            }
            else
            {
                Assert.AreEqual(0, warningNotifications, "警告の変更が無い検索の前提");
            }
            foreach (string name in gateNames)
            {
                Assert.AreEqual(0, InstallServiceComponentTestSupport.CaptureLibraryGateHoldsOnCurrentThread(library, name).Length, name + "を検索の戻り後も保持しています。");
            }

            library.SearchDuplicateChartGroups();

            Assert.AreEqual(afterReturn.Count, groupNotifications.Count, "キャッシュ命中でグループ変更通知を配送しました。");
            Assert.AreSame(groups, library.DuplicateChartGroups);
        });
    }

    /// <summary>保証：群のsetterは、値が変わったときだけ、setterから戻る前に呼出しスレッドで変更を通知し、通知時点で新しい値を読める。</summary>
    /// <remarks>群を直接差し替える画面のテストは、この同期通知で「群の変更通知の後に保守結果が返る」順序を入力するため、遅い通知へ戻ることをここで検出する。</remarks>
    [TestMethod]
    public void DuplicateChartGroupsSetter_DeliversChangeOnCallerBeforeReturnAndSkipsSameValue()
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null));
            var notifications = new List<(int ThreadId, List<DuplicateGroup>? Groups)>();
            library.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(BMSLibrary.DuplicateChartGroups))
                { notifications.Add((Environment.CurrentManagedThreadId, library.DuplicateChartGroups)); }
            };
            List<DuplicateGroup> groups = [];
            int caller = Environment.CurrentManagedThreadId;

            library.DuplicateChartGroups = groups;

            Assert.AreEqual(1, notifications.Count, "setterの戻り前にグループ変更通知が配送されていません。");
            Assert.AreEqual(caller, notifications[0].ThreadId, $"グループ変更通知を呼出しスレッド（{caller}）以外の{notifications[0].ThreadId}で配送しました。");
            Assert.AreSame(groups, notifications[0].Groups, "グループ変更通知の時点で新しい値を読めません。");

            library.DuplicateChartGroups = groups;

            Assert.AreEqual(1, notifications.Count, "同じ値の再代入でグループ変更通知を配送しました。");
        });
    }

    /// <summary>
    /// BMSとBMSONの重複を検索後にBMSONを除くと、再検索で群と警告を解除し、失効後の古い重複表示を検出します。
    /// </summary>
    [TestMethod]
    public void SearchDuplicateChartGroups_RebuildsAfterBmsonSongsChangeInvalidatesCache()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            ChartFile bmsFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine("C:\\BMS", "DirA", "a.bms"));
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts =
                [
                    bmsFile
                ],
                BmsonCharts =
                [
                    ChartTestValues.Empty(ChartFileKind.Bmson) with {
                        Path = Path.Combine("C:\\BMS", "DirB", "b.bmson"),
                        Folder = Path.Combine("C:\\BMS", "DirB"),
                        RawTitle = "duplicate",
                        Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
                    }
                ]
            };

            library.SearchDuplicateChartGroups();
            Assert.AreEqual(1, library.DuplicateChartGroups.Count);
            Assert.IsTrue(library.BmsCharts.Single().Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));
            Assert.IsFalse(bmsFile.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));

            library.BmsonCharts = [];
            Assert.IsNull(library.DuplicateChartGroups);

            library.SearchDuplicateChartGroups();
            Assert.AreEqual(0, library.DuplicateChartGroups.Count);
            Assert.IsFalse(library.BmsCharts.Single().Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));
        });
    }

    /// <summary>
    /// 所持集合へ持ち込まれた古い重複警告を全検索で解除し、追跡済み対象だけを消す不完全な再構築を検出します。
    /// </summary>
    [TestMethod]
    public void SearchDuplicateChartGroups_FullClearsUntrackedDuplicateWarningsAfterBmsFilesReplacement()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {

            ChartFile staleWarningFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine("C:\\BMS", "DirA", "a.bms"));
            staleWarningFile = staleWarningFile with { Warnings = [.. staleWarningFile.Warnings.Where(warning => warning.Kind != ChartWarningKind.DuplicateChart), ChartWarning.Create(ChartWarningKind.DuplicateChart)] };
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts =
                [
                    staleWarningFile
                ],
                BmsonCharts = []
            };

            library.SearchDuplicateChartGroups();

            Assert.AreEqual(0, library.DuplicateChartGroups.Count);
            Assert.IsFalse(library.BmsCharts.Single().Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));
            Assert.IsTrue(staleWarningFile.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart));
        });
    }

    /// <summary>
    /// 選択BMSONの実ファイルと所持集合が削除され、操作後のDBに対象行がないことを確認します。
    /// </summary>
    /// <remarks>実ファイル削除と所持集合への反映を実ライブラリで行い、操作後のSQLiteを読み戻します。</remarks>
    [TestMethod]
    public void RemoveLibraryCharts_BmsonPendingRow_UnregistersBmsonSong()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            using var caseWorkspace1 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string tempRootPath = Path.Combine(caseWorkspace1.RootDirectory, "BeMusicSeeker_DuplicateRemoveBmson_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRootPath);
            string chartPath = Path.Combine(tempRootPath, "chart.bmson");
            File.WriteAllText(chartPath, "{}");
            try
            {
                var library = new TestBmsLibrary(databaseScope,
                    songDbPath,
                    null,
                    null,
                    new TestFileMutationService(),
                    new RecordingDialogService(),
                    new TestUiScheduler(() => null));
                ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
                {
                    Path = chartPath,
                    Folder = tempRootPath,
                    RawTitle = "duplicate",
                    Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
                };
                library.BmsonCharts = [song];

                LibraryChartRemovalOutcome outcome = library.RemoveLibraryCharts(library.PrepareLibraryChartRemoval([LibraryChartRef.FromChartFile(song)]), sendToRecycleBin: false, approvedWholeFolderDeletePaths: [], notices: new LibraryOperationNotices());
                Assert.AreEqual(1, outcome.ConfirmedChartCount);
                Assert.IsTrue(outcome.CatalogDurable);
                Assert.IsFalse(outcome.HasError);

                Assert.IsFalse(File.Exists(chartPath));
                Assert.AreEqual(0, library.BmsonCharts.Count);
                using LR2SongDBExtended songDb = databaseScope.OpenSongReadOnly(songDbPath);
                Assert.IsNull(songDb.Find<LR2SongDBExtended.bmson_song>(chartPath));
            }
            finally
            {
                if (Directory.Exists(tempRootPath))
                {
                    Directory.Delete(tempRootPath, recursive: true);
                }
            }
        });
    }

    /// <summary>
    /// BMSONだけを所持するライブラリでも指定MD5から導入先を解決し、BMSだけを調べる検索の漏れを検出します。
    /// </summary>
    [TestMethod]
    public void TryGetInstalledDirectoryByHash_ResolvesBmsonOnlyLibrary()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            using var caseWorkspace2 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string tempRootPath = Path.Combine(caseWorkspace2.RootDirectory, "BeMusicSeeker_BmsonInstalledDir_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRootPath);
            string chartPath = Path.Combine(tempRootPath, "chart.bmson");
            File.WriteAllText(chartPath, "{}");
            try
            {
                var library = new TestBmsLibrary(databaseScope,
                    songDbPath,
                    null,
                    null,
                    new TestFileMutationService(),
                    new RecordingDialogService(),
                    new TestUiScheduler(() => null))
                {
                    BmsonCharts =
                    [
                        ChartTestValues.Empty(ChartFileKind.Bmson) with {
                            Path = chartPath,
                            Folder = tempRootPath,
                            RawTitle = "bmson",
                            Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                            Sha256 = new string('b', 64)
                        }
                    ]
                };

                bool resolved = library.TryGetInstalledDirectoryByHash("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", out string installDir);

                Assert.IsTrue(resolved);
                Assert.AreEqual(tempRootPath, installDir);
            }
            finally
            {
                if (Directory.Exists(tempRootPath))
                {
                    Directory.Delete(tempRootPath, recursive: true);
                }
            }
        });
    }

    /// <summary>
    /// 統合先のリソースを同じ受付で再検査し、保存・通知・次回表示を更新します。保守保存拒否時も確定した統合と元失敗を保持します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    /// <param name="bmson">falseはBMS、trueはBMSONの保存と通知を確認します。</param>
    /// <param name="maintenanceOutcome">0は正常、1は移動先の保守保存だけを拒否します。</param>
    /// <param name="useOuterAdmission">trueは実storeへ生存する外側受付を渡します。</param>
    [TestMethod]
    [DataRow(false, 0, false)]
    [DataRow(true, 0, true)]
    [DataRow(false, 1, false)]
    [DataRow(true, 1, true)]
    public void MergeChartDirectory_RechecksResourcesWithinAcceptedOperation(bool bmson, int maintenanceOutcome, bool useOuterAdmission)
    {

        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string sourceDirectory = Path.Combine(root, "Source");
            string destinationDirectory = Path.Combine(root, "Destination");
            Directory.CreateDirectory(sourceDirectory);
            Directory.CreateDirectory(destinationDirectory);
            string sourcePath = Path.Combine(sourceDirectory, bmson ? "chart.bmson" : "chart.bms");
            string destinationPath = Path.Combine(destinationDirectory, Path.GetFileName(sourcePath));
            File.WriteAllText(sourcePath, bmson
                ? "{\"version\":\"1.0.0\",\"info\":{\"title\":\"Merge\",\"mode_hint\":\"beat-7k\"},"
                    + "\"sound_channels\":[{\"name\":\"sound.wav\",\"notes\":[{\"x\":1,\"y\":0,\"l\":0}]}]}"
                : "#PLAYER 1\r\n#TITLE Merge\r\n#WAV01 sound.wav\r\n#00111:01\r\n");
            string resourcePath = Path.Combine(destinationDirectory, "sound.wav");
            File.WriteAllText(resourcePath, "destination resource");
            ChartFile? bmsFile = bmson ? null : BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourcePath));
            ChartFile? bmsonSong = bmson ? ChartTestValues.ReadBmson(sourcePath) : null;
            ChartFile chart = bmson ? (bmsonSong!) : (bmsFile!);
            ResourceHealthMaintenanceSnapshot initialInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart);
            Assert.AreEqual(1, initialInfo.WavFilesDefined);
            Assert.AreEqual(0, initialInfo.WavFilesExisting);
            chart = ChartFileProjection.WithMaintenance(chart, initialInfo);
            if (bmsonSong is not null)
            {
                bmsonSong = chart;
            }
            else if (bmsFile is not null)
            {
                bmsFile = chart;
            }
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                if (bmson)
                {
                    db.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(bmsonSong!), typeof(LR2SongDBExtended.bmson_song));
                }
                else
                {
                    db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(bmsFile!), typeof(LR2SongDB.song));
                }
                db.InsertOrReplace(MaintenanceStorageMapping.ToStorage(initialInfo), typeof(LR2SongDBExtended.maintenance));
                if (maintenanceOutcome == 1)
                {
                    // merge の既存情報の path 移転は通し、移動先 resource 再検査の書込だけを拒否します。
                    db.Execute("CREATE TRIGGER fail_merge_maintenance BEFORE INSERT ON maintenance "
                        + "WHEN NEW.path = '" + destinationPath.Replace("'", "''") + "' AND NEW.wav_files_existing = 1 "
                        + "BEGIN SELECT RAISE(ABORT, 'forced post-commit maintenance failure'); END;");
                }
            }
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts = bmsFile == null ? [] : [bmsFile],
                BmsonCharts = bmsonSong == null ? [] : [bmsonSong]
            };
            string pendingRoot = Path.Combine(root, "Pending");
            Directory.CreateDirectory(pendingRoot);
            PackageChartEntry CreatePending(string name, string? confirmedDestination, string[] candidates)
            {
                string path = Path.Combine(pendingRoot, name + ".bms");
                File.WriteAllText(path, "#TITLE Pending\n#WAV01 sound.wav\n#00111:01\n");
                var entry = PackageChartEntry.FromPath(path);
                BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
                entry.RestoreInstallDestinationState(new PackageChartInstallDestinationState(confirmedDestination, "evidence", "artist", candidates));
                entry.SetWarning(ChartWarning.CreateWithPathPair(ChartWarningKind.InstallEstimationAmbiguous, @"C:\Dest\A", @"C:\Dest\B"));
                return entry;
            }
            PackageChartEntry candidateOnly = CreatePending("candidate", null, [sourceDirectory, destinationDirectory]);
            PackageChartEntry outsideDestination = CreatePending("outside", destinationDirectory, [sourceDirectory]);
            PackageChartEntry sourceDestination = CreatePending("inside", sourceDirectory, [sourceDirectory, destinationDirectory]);
            PackageChartEntry unrelated = CreatePending("unrelated", null, [sourceDirectory + "Sibling"]);
            ChartPackage CreatePendingPackage(PackageChartEntry entry)
            {
                var package = ChartPackage.FromChartEntries([entry]);
                package.path = entry.Chart.Path;
                package.delete_parent = true;
                return package;
            }
            // 通常のパッケージ推定は確定DSTを含む群を再推定しないため、明示再推定する項目を独立した実入力にします。
            ChartPackage[] pendingPackages = [.. new[] { candidateOnly, outsideDestination, sourceDestination, unrelated }.Select(CreatePendingPackage)];
            ChartPackage pendingPackage = pendingPackages[0];
            library.ChartPackagesPending = pendingPackages;
            var resourceIndex = new LibraryResourceIndex();
            resourceIndex.DirectoryLookupCache.AddDir(sourceDirectory, []);
            resourceIndex.DirectoryLookupCache.AddDir(destinationDirectory, ["sound.wav"]);
            LibraryResourceIndexTestSupport.GetOwner(library).Replace(resourceIndex);
            foreach (ChartPackage package in pendingPackages)
            {
                BmsLibraryPackageInstallService.RefreshPendingResourceHealth(package.ChartEntries, package, resourceIndex.DirectoryLookupCache);
            }
            int sourceHealth = sourceDestination.Chart.WAVHealth ?? -1;
            Assert.AreEqual(100, outsideDestination.Chart.WAVHealth);
            ResourceHealthIndexSnapshot beforeSnapshot = library.GetResourceHealthIndexSnapshotForView("merge_health_before");
            Assert.AreEqual(1, beforeSnapshot.TargetCount);
            bool notifiedWithCurrentHealth = false;
            bool notifiedWhileReserved = false;
            library.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion))
                {
                    return;
                }
                using (LibraryFileMutationLease probe = library.Lr2Synchronization.TryBeginMutation("merge_health_notification_probe"))
                {
                    notifiedWhileReserved |= probe == null;
                }
                notifiedWithCurrentHealth |= (bmson ? library.BmsonCharts : library.BmsCharts)
                    .SingleOrDefault(chart => chart.Path == destinationPath)?.ResourceHealthMaintenanceSnapshot?.WavFilesExisting == 1;
            };

            DuplicateMergeMaintenanceReceipt receipt;
            using (LibraryFileMutationLease? operationLease = useOuterAdmission
                ? library.Lr2Synchronization.TryBeginMutation("duplicate_merge_workflow") : null)
            using (LibraryFileMutationCapability? capability = operationLease?.CreateMutationCapability())
            {
                receipt = useOuterAdmission
                    ? new BmsLibraryDuplicateMaintenanceStore(capability).MergeFolderWithReceipt(
                        library, sourceDirectory, destinationDirectory, operationId: 1, notices: new LibraryOperationNotices())
                    : library.MergeChartDirectory(sourceDirectory, destinationDirectory, notices: new LibraryOperationNotices(), operationId: 1, reportAtTerminal: true);
                if (useOuterAdmission)
                {
                    Assert.IsNotNull(operationLease);
                    Assert.IsNull(library.Lr2Synchronization.TryBeginMutation("duplicate_merge_terminal_probe"));
                }
            }

            Assert.IsTrue(receipt.MergeApplied);
            Assert.IsTrue(receipt.SessionReceipt.DurableCommit);
            Assert.AreEqual(new LibraryMutationSessionApplyCounts
            {
                CatalogApplyCount = 1,
                PackageReferenceApplyCount = 1,
                ReverseLookupApplyCount = 1,
                Lr2SyncCount = 1,
                RequiredPublicationCount = 1
            }, receipt.SessionReceipt.ApplyCounts);
            Assert.AreEqual(1, receipt.SessionReceipt.ConfirmedChangeCount);
            Assert.AreEqual(1, receipt.SessionReceipt.CatalogChartPathChangeCount);
            Assert.AreEqual(sourceDirectory, receipt.SessionReceipt.ConfirmedTargets.Single().SourcePath);
            Assert.AreEqual(destinationDirectory, receipt.SessionReceipt.ConfirmedTargets.Single().DestinationPath);
            Assert.AreEqual(useOuterAdmission, notifiedWhileReserved);
            Assert.AreEqual(sourcePath, bmsonSong?.Path ?? bmsFile!.Path);
            Assert.IsTrue((bmson ? library.BmsonCharts : library.BmsCharts).Any(chart => chart.Path == destinationPath));
            Assert.IsFalse(Directory.Exists(sourceDirectory));
            Assert.IsTrue(File.Exists(destinationPath));
            Assert.AreEqual(0, candidateOnly.Chart.InstallDestinationSuggestions.Count);
            Assert.AreEqual(ChartResourcePlacementBasis.Current, candidateOnly.ResourcePlacement.Basis);
            Assert.AreEqual(destinationDirectory, outsideDestination.Chart.InstallDestination);
            Assert.AreEqual(100, outsideDestination.Chart.WAVHealth);
            Assert.AreEqual(destinationDirectory, outsideDestination.ResourcePlacement.Directory);
            Assert.AreEqual(destinationDirectory, sourceDestination.Chart.InstallDestination);
            Assert.AreEqual(sourceHealth, sourceDestination.Chart.WAVHealth);
            Assert.AreEqual(destinationDirectory, sourceDestination.ResourcePlacement.Directory);
            Assert.AreEqual(0, sourceDestination.Chart.InstallDestinationSuggestions.Count);
            CollectionAssert.AreEqual(new[] { sourceDirectory + "Sibling" }, unrelated.Chart.InstallDestinationSuggestions.ToArray());
            Assert.AreEqual("destination resource", File.ReadAllText(resourcePath));
            using LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDBExtended.maintenance persisted = readback.Table<LR2SongDBExtended.maintenance>().Single(row => row.path == destinationPath);
            Assert.AreEqual(1, persisted.wav_files_defined);
            Assert.AreEqual(0, readback.Table<LR2SongDBExtended.maintenance>().Count(row => row.path == sourcePath));
            using (LibraryFileMutationLease afterMerge = library.Lr2Synchronization.TryBeginMutation("merge_health_completion_probe"))
            {
                Assert.IsNotNull(afterMerge);
            }
            if (maintenanceOutcome != 0)
            {
                Assert.IsTrue(receipt.HasDurableFinalizationFailure);
                Assert.IsNotNull(receipt.SessionReceipt.FinalizationFailure);
                Assert.AreSame(receipt.SessionReceipt.FinalizationFailure, receipt.SessionReceipt.PrimaryFailure);
                Assert.IsFalse(receipt.MaintenanceHadUpdates);
                Assert.IsFalse(notifiedWithCurrentHealth);
                Assert.AreEqual(0, persisted.wav_files_existing);
                Assert.IsFalse(receipt.MaintenanceResult.Canceled);
                return;
            }
            // 自動推定では候補を戻さず、利用者の明示要求後に現存する統合先から再生成します。
            Assert.IsTrue(library.ChartPackagesPending.Contains(pendingPackage), "明示再推定は現在も保留に所属する同じパッケージを要求します。");
            Assert.AreEqual(4, library.ChartPackagesPending.Count, "統合で保留項目の所属と数を変えません。");
            library.SearchEstimatedInstallationDirectory(pendingPackage, InstallEstimationCandidatePolicy.KeepUnrelated);
            Assert.IsTrue(candidateOnly.Chart.InstallDestination == destinationDirectory
                || candidateOnly.Chart.InstallDestinationSuggestions.Contains(destinationDirectory));
            Assert.IsFalse(receipt.SessionReceipt.HasRequiredFailure);
            Assert.IsTrue(receipt.MaintenanceHadUpdates);
            Assert.IsTrue(receipt.MaintenanceResult.CheckedFileCount > 0);
            Assert.AreEqual(ResourceHealthIndexUpdateMode.DeferOnUpdates, receipt.IntermediateMode);
            Assert.IsTrue(receipt.ResourceHealthIndexDeferred);
            Assert.IsFalse(receipt.ResourceHealthIndexDeltaApplied);
            Assert.IsFalse(receipt.ResourceHealthIndexFullRebuilt);
            Assert.IsTrue(notifiedWithCurrentHealth);
            ChartFile installed = (bmson ? library.BmsonCharts : library.BmsCharts).Single(chart => chart.Path == destinationPath);
            Assert.IsFalse(new BmsLibraryMaintenanceService().BuildResourceHealthWarnings(installed)
                .Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.AreEqual(1, persisted.wav_files_existing);
            Assert.AreSame(ResourceHealthIndexSnapshot.Empty, library.TryGetCurrentResourceHealthIndexSnapshotForView());

            var table = new MainChartListViewModel();
            PlaylistWorkspaceViewModel workspace = RegularChartListOwnerTestSupport.CreateWorkspaceForOwner(table);
            using RegularChartListOwner owner = RegularChartListOwnerTestSupport.CreateOwner(table, workspace);
            var route = new ChartListRefreshRoute(
                ChartListRefreshRouteKind.ContinueMainLibrary,
                MainViewUpdateMode.FolderFilterSelected,
                MainViewUpdateMode.FolderFilterSelected,
                MainViewUpdateMode.FolderFilterSelected,
                isPlaylistTreeActive: false,
                includeBmsonRows: bmson);
            RegularChartListEntryResult firstView = owner.ApplyMainLibraryView(
                route, library, parameter: null, treeParameter: null, preserveSummary: false, Stopwatch.StartNew());

            Assert.IsTrue(firstView.WasCommitted);
            Assert.AreEqual(1, table.Rows.Count);
            ResourceHealthIndexSnapshot rebuiltSnapshot = library.TryGetCurrentResourceHealthIndexSnapshotForView();
            Assert.AreNotSame(ResourceHealthIndexSnapshot.Empty, rebuiltSnapshot);
            Assert.AreNotSame(beforeSnapshot, rebuiltSnapshot);
            Assert.AreEqual(1, rebuiltSnapshot.TargetCount);
            Assert.IsFalse(rebuiltSnapshot.GetProjection(installed.Kind, installed.Path, installed.Md5).HasIssues);
            var displayedRow = (LibraryChartRow)table.Rows[0]!;
            Assert.IsFalse(displayedRow.WarningDigestText.Contains(Resources.WarningDigest_ResourceMissing, StringComparison.Ordinal));
            Assert.IsFalse(displayedRow.WarningTooltipText.Contains("WAV", StringComparison.OrdinalIgnoreCase));

            RegularChartListEntryResult cachedView = owner.ApplyMainLibraryView(
                route, library, parameter: null, treeParameter: null, preserveSummary: false, Stopwatch.StartNew());
            Assert.IsTrue(cachedView.WasCommitted);
            Assert.AreSame(rebuiltSnapshot, library.TryGetCurrentResourceHealthIndexSnapshotForView());
        });
    }

    /// <summary>
    /// BMS・BMSONの複数の元パスを統合し、表記違いと既存宛先を含めても物理配置・DB・各索引を揃え、古い不変スナップショットを保持します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    /// <param name="bmson">BMSとBMSONの各保存表を確認します。</param>
    /// <param name="caseVariant">同じ物理ファイルの大文字小文字違い、または別ファイルを元行にします。</param>
    /// <param name="destinationExists">既存宛先と利用者列を保持する条件です。</param>
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    public void MergeChartDirectory_ConsumesEveryConfirmedExactSourceKey(bool bmson, bool caseVariant, bool destinationExists)
    {

        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string extension = bmson ? ".bmson" : ".bms";
            string firstPath = Path.Combine(source, "chart" + extension);
            string secondPath = Path.Combine(source, (caseVariant ? "CHART" : "other") + extension);
            string existingPath = Path.Combine(destination, "chart" + extension);
            string content = bmson ? "{\"version\":\"1.0.0\",\"info\":{\"title\":\"exact merge\",\"mode_hint\":\"beat-7k\"},\"sound_channels\":[]}"
                : "#PLAYER 1\r\n#TITLE exact merge\r\n#00111:01\r\n";
            File.WriteAllText(firstPath, content);
            if (!caseVariant)
            {
                File.WriteAllText(secondPath, content);
            }
            if (destinationExists)
            {
                File.WriteAllText(existingPath, content);
            }
            string[] inputPaths = destinationExists ? [firstPath, secondPath, existingPath] : [firstPath, secondPath];
            List<ChartFile> bmsRows = bmson ? [] : [.. inputPaths.Select(path => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)))];
            List<ChartFile> bmsonRows = bmson ? [.. inputPaths.Select(path => ChartTestValues.ReadBmson(path))] : [];
            if (destinationExists && !bmson)
            {
                bmsRows[^1] = bmsRows[^1] with { Favorite = 7 };
                bmsRows[^1] = bmsRows[^1] with { Tag = "destination-user-tag" };
            }
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                foreach (ChartFile row in bmsRows)
                {
                    db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(row), typeof(LR2SongDB.song));
                }
                foreach (ChartFile row in bmsonRows)
                {
                    db.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(row), typeof(LR2SongDBExtended.bmson_song));
                }
                foreach (string path in inputPaths)
                {
                    db.InsertOrReplace(new LR2SongDBExtended.maintenance { path = path }, typeof(LR2SongDBExtended.maintenance));
                }
            }
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts = bmsRows,
                BmsonCharts = bmsonRows
            };

            string lookupHash = bmson ? bmsonRows[0].Md5 : bmsRows[0].Md5;
            string lookupSha256 = bmson ? bmsonRows[0].Sha256 : bmsRows[0].Sha256;
            ChartFileKind lookupKind = bmson ? ChartFileKind.Bmson : ChartFileKind.Bms;
            OwnedChartHashIndexVersionedSnapshot beforeHash = library.GetOwnedChartHashIndexSnapshot();
            InstalledChartLookupIndexSnapshot beforeInstalled = library.CreateInstalledChartLookupSnapshotForDiagnostics();
            PlaylistLibraryResolveIndexSnapshot beforePlaylist = library.GetPlaylistLibraryResolveIndexSnapshot(
                CancellationToken.None,
                out bool beforePlaylistCacheHit,
                out int beforePlaylistStaleRetries);
            Assert.IsFalse(beforePlaylistCacheHit);
            Assert.AreEqual(0, beforePlaylistStaleRetries);
            Assert.IsTrue(beforeHash.ContainsMd5(lookupHash));
            Assert.IsTrue(beforeInstalled.ContainsPrimaryHash(lookupHash));
            LibraryChartRef beforeRepresentative = beforePlaylist.ResolveChartForPlaylistHash(lookupHash, null);
            Assert.IsNotNull(beforeRepresentative);
            string beforeRepresentativePath = beforeRepresentative!.Path;
            string beforeRepresentativeMd5 = beforeRepresentative.Md5;
            string beforeRepresentativeSha256 = beforeRepresentative.Sha256;
            (ChartFileKind Kind, string Path, string Md5, string Sha256)[] beforeCandidates =
                CapturePlaylistCandidateFacts(beforePlaylist.GetMd5Candidates(lookupHash));
            Assert.IsTrue(beforeCandidates.Length > 0);
            Assert.IsTrue(beforeCandidates.All(candidate =>
                candidate.Kind == lookupKind
                && string.Equals(candidate.Md5, lookupHash, StringComparison.OrdinalIgnoreCase)
                && string.Equals(candidate.Sha256, lookupSha256, StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(beforeCandidates.Any(candidate =>
                string.Equals(candidate.Path, firstPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.Path, secondPath, StringComparison.OrdinalIgnoreCase)));

            int handledNotificationVersion = library.NormalLibraryRefreshNotificationVersion;
            DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(source, destination, notices: new LibraryOperationNotices(), operationId: 1);

            Assert.IsTrue(receipt.MergeApplied, receipt.SessionReceipt.PrimaryFailure?.ToString());
            NormalLibraryRefreshNotificationBatch notificationBatch =
                library.GetNormalLibraryRefreshNotificationsAfter(handledNotificationVersion);
            Assert.IsTrue(notificationBatch.ChangedCharts.Count > 0);
            Assert.AreEqual(!bmson, notificationBatch.ChangedCharts.Any(chart => chart.Kind == ChartFileKind.Bms));
            Assert.AreEqual(bmson, notificationBatch.ChangedCharts.Any(chart => chart.Kind == ChartFileKind.Bmson));
            Assert.IsFalse(Directory.Exists(source));
            string[] currentPaths = Directory.GetFiles(destination, "*" + extension);
            Assert.IsTrue(currentPaths.Length > 0);
            foreach (string path in currentPaths)
            {
                Assert.AreEqual(content, File.ReadAllText(path));
            }
            CollectionAssert.AreEquivalent(currentPaths, bmson
                ? library.BmsonCharts.Select(row => row.Path).ToArray()
                : library.BmsCharts.Select(row => row.Path).ToArray());
            using LR2SongDBExtended readback = databaseScope.OpenSongReadOnly(songDbPath);
            CollectionAssert.AreEquivalent(currentPaths, bmson
                ? readback.Table<LR2SongDBExtended.bmson_song>().Select(row => row.path).ToArray()
                : readback.Table<LR2SongDB.song>().Select(row => row.path).ToArray());
            Assert.IsNull(readback.Find<LR2SongDBExtended.maintenance>(firstPath));
            Assert.IsNull(readback.Find<LR2SongDBExtended.maintenance>(secondPath));
            if (destinationExists && !bmson)
            {
                Assert.AreEqual(7, readback.Find<LR2SongDB.song>(existingPath).favorite);
                Assert.AreEqual("destination-user-tag", readback.Find<LR2SongDB.song>(existingPath).tag);
            }
            OwnedChartHashIndexVersionedSnapshot afterHash = library.GetOwnedChartHashIndexSnapshot();
            InstalledChartLookupIndexSnapshot afterInstalled = library.CreateInstalledChartLookupSnapshotForDiagnostics();
            PlaylistLibraryResolveIndexSnapshot afterPlaylist = library.GetPlaylistLibraryResolveIndexSnapshot(
                CancellationToken.None,
                out bool afterPlaylistCacheHit,
                out int afterPlaylistStaleRetries);
            Assert.IsTrue(afterPlaylistCacheHit);
            Assert.AreEqual(0, afterPlaylistStaleRetries);
            Assert.IsTrue(afterHash.ContainsMd5(lookupHash));
            Assert.IsTrue(afterInstalled.ContainsPrimaryHash(lookupHash));
            Assert.IsTrue(afterInstalled.GetDistinctDirectoriesByPrimaryHash(lookupHash)
                .Contains(destination, StringComparer.OrdinalIgnoreCase));
            Assert.IsFalse(afterInstalled.GetDistinctDirectoriesByPrimaryHash(lookupHash)
                .Contains(source, StringComparer.OrdinalIgnoreCase));
            LibraryChartRef afterRepresentative = afterPlaylist.ResolveChartForPlaylistHash(lookupHash, null);
            Assert.IsNotNull(afterRepresentative);
            Assert.IsNotNull(beforePlaylist.ResolveChartForPlaylistHash(lookupHash, null));
            (ChartFileKind Kind, string Path, string Md5, string Sha256)[] afterCandidates =
                CapturePlaylistCandidateFacts(afterPlaylist.GetMd5Candidates(lookupHash));
            Assert.IsTrue(afterCandidates.Length > 0);
            Assert.IsTrue(afterCandidates.All(candidate =>
                candidate.Kind == lookupKind
                && string.Equals(candidate.Md5, lookupHash, StringComparison.OrdinalIgnoreCase)
                && string.Equals(candidate.Sha256, lookupSha256, StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(afterCandidates.All(candidate =>
                currentPaths.Contains(candidate.Path, StringComparer.OrdinalIgnoreCase)));
            foreach (string oldPath in new[] { firstPath, secondPath })
            {
                Assert.IsFalse(afterPlaylist.ContainsCandidate(lookupKind, oldPath));
            }
            foreach (string currentPath in currentPaths)
            {
                Assert.IsTrue(afterPlaylist.ContainsCandidate(lookupKind, currentPath));
            }
            Assert.AreEqual(beforeRepresentativePath, beforePlaylist.ResolveChartForPlaylistHash(lookupHash, null)!.Path);
            Assert.AreEqual(beforeRepresentativeMd5, beforePlaylist.ResolveChartForPlaylistHash(lookupHash, null)!.Md5);
            Assert.AreEqual(beforeRepresentativeSha256, beforePlaylist.ResolveChartForPlaylistHash(lookupHash, null)!.Sha256);
            CollectionAssert.AreEqual(
                beforeCandidates,
                CapturePlaylistCandidateFacts(beforePlaylist.GetMd5Candidates(lookupHash)));
        });
    }

    /// <summary>
    /// 重複BMSの除去と固有BMSONの移動を一回で確定し、両種類の変更通知と物理配置・DB登録の取り違えを検出します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    public void MergeChartDirectory_MixedKindsNotifiesChangedCommonTargets()
    {

        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);

            string sourceBmsPath = Path.Combine(source, "duplicate.bms");
            string destinationBmsPath = Path.Combine(destination, "duplicate.bms");
            string sourceBmsonPath = Path.Combine(source, "moved.bmson");
            string destinationBmsonPath = Path.Combine(destination, "moved.bmson");
            string bmsContent = "#PLAYER 1\r\n#TITLE mixed duplicate\r\n#00111:01\r\n";
            string bmsonContent =
                "{\"version\":\"1.0.0\",\"info\":{\"title\":\"mixed moved\",\"mode_hint\":\"beat-7k\"},\"sound_channels\":[]}";
            File.WriteAllText(sourceBmsPath, bmsContent);
            File.WriteAllText(destinationBmsPath, bmsContent);
            File.WriteAllText(sourceBmsonPath, bmsonContent);

            ChartFile sourceBms = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceBmsPath));
            ChartFile destinationBms = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(destinationBmsPath));
            ChartFile sourceBmson = ChartTestValues.ReadBmson(sourceBmsonPath);
            using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(songDbPath))
            {
                setup.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(sourceBms), typeof(LR2SongDB.song));
                setup.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(destinationBms), typeof(LR2SongDB.song));
                setup.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(sourceBmson), typeof(LR2SongDBExtended.bmson_song));
                setup.InsertOrReplace(new LR2SongDBExtended.maintenance { path = sourceBmsPath }, typeof(LR2SongDBExtended.maintenance));
                setup.InsertOrReplace(new LR2SongDBExtended.maintenance { path = destinationBmsPath }, typeof(LR2SongDBExtended.maintenance));
                setup.InsertOrReplace(new LR2SongDBExtended.maintenance { path = sourceBmsonPath }, typeof(LR2SongDBExtended.maintenance));
            }

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts = [sourceBms, destinationBms],
                BmsonCharts = [sourceBmson]
            };

            int handledNotificationVersion = library.NormalLibraryRefreshNotificationVersion;
            DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(source, destination, notices: new LibraryOperationNotices(), operationId: 1);

            Assert.IsTrue(receipt.MergeApplied, receipt.SessionReceipt.PrimaryFailure?.ToString());
            NormalLibraryRefreshNotificationBatch notificationBatch =
                library.GetNormalLibraryRefreshNotificationsAfter(handledNotificationVersion);
            Assert.IsTrue((notificationBatch.ChangedCharts.Count > 0 || notificationBatch.DeletedTokens.Count > 0 || notificationBatch.HasEffect(LibraryChartRefreshEffects.SourceChanged)));
            Assert.IsTrue(notificationBatch.ChangedCharts.Any(chart => chart.Kind == ChartFileKind.Bms));
            Assert.IsTrue(notificationBatch.ChangedCharts.Any(chart => chart.Kind == ChartFileKind.Bmson));
            Assert.IsFalse(Directory.Exists(source));
            Assert.IsTrue(File.Exists(destinationBmsPath));
            Assert.IsTrue(File.Exists(destinationBmsonPath));
            CollectionAssert.AreEquivalent(
                new[] { destinationBmsPath },
                library.BmsCharts.Select(file => file.Path).ToArray());
            CollectionAssert.AreEquivalent(
                new[] { destinationBmsonPath },
                library.BmsonCharts.Select(song => song.Path).ToArray());
            using LR2SongDBExtended readback = databaseScope.OpenSongReadOnly(songDbPath);
            CollectionAssert.AreEquivalent(
                new[] { destinationBmsPath },
                readback.Table<LR2SongDB.song>().Select(row => row.path).ToArray());
            CollectionAssert.AreEquivalent(
                new[] { destinationBmsonPath },
                readback.Table<LR2SongDBExtended.bmson_song>().Select(row => row.path).ToArray());
            Assert.IsNull(readback.Find<LR2SongDBExtended.maintenance>(sourceBmsPath));
            Assert.IsNull(readback.Find<LR2SongDBExtended.maintenance>(sourceBmsonPath));
        });
    }

    /// <summary>
    /// 未走査の起動直後は統合を拒否して旧DBと実体を保ち、差分走査でパスが収束した後だけ統合を受理することを確認します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    /// <param name="bmson">BMSとBMSONの旧保存行を確認します。</param>
    /// <param name="includePlainRow">ドットを含む旧パスに通常表記の行も併存させます。</param>
    /// <param name="dotFirst">二表記が併存する場合の保存順を反転します。</param>
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(false, true, true)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(true, true, true)]
    public void MergeChartDirectory_AfterStartupWithoutFileScanRejectsUntilReloadFileDiffConverges(
        bool bmson, bool includePlainRow, bool dotFirst)
    {

        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string extension = bmson ? ".bmson" : ".bms";
            string plainPath = Path.Combine(source, "chart" + extension);
            string dotPath = Path.Combine(source, ".", "chart" + extension);
            string sourceSharedPath = Path.Combine(source, "shared" + extension);
            string destinationSharedPath = Path.Combine(destination, "shared" + extension);
            string destinationChartPath = Path.Combine(destination, "chart" + extension);
            string content = bmson
                ? "{\"version\":\"1.0.0\",\"info\":{\"title\":\"unique chart\",\"mode_hint\":\"beat-7k\"},\"sound_channels\":[]}"
                : "#PLAYER 1\r\n#TITLE unique chart\r\n#00111:01\r\n";
            string sharedContent = content.Replace("unique chart", "shared chart", StringComparison.Ordinal);
            File.WriteAllText(plainPath, content);
            File.WriteAllText(sourceSharedPath, sharedContent);
            File.WriteAllText(destinationSharedPath, sharedContent);
            string[] oldPaths = !includePlainRow ? [dotPath]
                : dotFirst ? [dotPath, plainPath] : [plainPath, dotPath];
            string[] inputPaths = [.. oldPaths, sourceSharedPath, destinationSharedPath];
            using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(songDbPath))
            {
                foreach (string path in inputPaths)
                {
                    // parserのI/O正規化とは分けて、起動前に存在する旧DBのraw keyを保存する。
                    if (bmson)
                    {
                        ChartFile row = ChartTestValues.ReadBmson(path);
                        row = row with { Path = path };
                        setup.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(row), typeof(LR2SongDBExtended.bmson_song));
                    }
                    else
                    {
                        ChartFile row = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
                        row = row with { Path = path };
                        setup.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(row), typeof(LR2SongDB.song));
                    }
                    setup.InsertOrReplace(new LR2SongDBExtended.maintenance { path = path }, typeof(LR2SongDBExtended.maintenance));
                }
            }
            var options = new BmsLibraryOptionsSnapshot
            {
                OperationModeLR2DB = false,
                ScanBmsFilesOnStartup = false,
                PendingInstallEstimateMaxParallelPackages = 1
            };
            IChartFileScanner chartFileScanner = CapturedChartFileScanner.FromFixture(
                [plainPath, sourceSharedPath, destinationSharedPath],
                new Dictionary<string, IEnumerable<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    [source] = [],
                    [destination] = []
                },
                [root]);
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null),
                () => options,
                chartFileScanner,
                settings: TestBmsFactory.CreateRootSettings([root]))
            {

                StartupBackgroundTaskScheduler = (_, _, _, _) => false
            };
            try
            {
                library.InitializeStartup(null);
                CollectionAssert.AreEquivalent(inputPaths, bmson
                    ? library.BmsonCharts.Select(row => row.Path).ToArray()
                    : library.BmsCharts.Select(row => row.Path).ToArray());
                library.SearchDuplicateChartGroups();
                Assert.IsTrue(library.DuplicateChartGroups.Any(group =>
                    group.Folders.Contains(source) && group.Folders.Contains(destination)));

                DuplicateMergeMaintenanceReceipt blockedReceipt = library.MergeChartDirectory(source, destination, notices: new LibraryOperationNotices(), operationId: 1);

                Assert.IsFalse(blockedReceipt.MergeApplied);
                Assert.IsTrue(Directory.Exists(source));
                CollectionAssert.AreEquivalent(
                    new[] { plainPath, sourceSharedPath },
                    Directory.GetFiles(source, "*" + extension, System.IO.SearchOption.AllDirectories));
                CollectionAssert.AreEquivalent(
                    new[] { destinationSharedPath },
                    Directory.GetFiles(destination, "*" + extension, System.IO.SearchOption.AllDirectories));
                CollectionAssert.AreEquivalent(inputPaths, bmson
                    ? library.BmsonCharts.Select(row => row.Path).ToArray()
                    : library.BmsCharts.Select(row => row.Path).ToArray());
                using (LR2SongDBExtended blockedReadback = databaseScope.OpenSongReadOnly(songDbPath))
                {
                    CollectionAssert.AreEquivalent(inputPaths, bmson
                        ? blockedReadback.Table<LR2SongDBExtended.bmson_song>().Select(row => row.path).ToArray()
                        : blockedReadback.Table<LR2SongDB.song>().Select(row => row.path).ToArray());
                    foreach (string path in inputPaths)
                    {
                        Assert.IsNotNull(blockedReadback.Find<LR2SongDBExtended.maintenance>(path));
                    }
                }

                library.ReloadFileDiff();
                string[] convergedPaths = [plainPath, sourceSharedPath, destinationSharedPath];
                CollectionAssert.AreEquivalent(convergedPaths, bmson
                    ? library.BmsonCharts.Select(row => row.Path).ToArray()
                    : library.BmsCharts.Select(row => row.Path).ToArray());
                library.SearchDuplicateChartGroups();
                Assert.IsTrue(library.DuplicateChartGroups.Any(group =>
                    group.Folders.Contains(source) && group.Folders.Contains(destination)));

                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(source, destination, notices: new LibraryOperationNotices(), operationId: 2);

                Assert.IsTrue(receipt.MergeApplied, receipt.SessionReceipt.PrimaryFailure?.ToString());
                Assert.IsFalse(Directory.Exists(source));
                string[] expectedPaths = [destinationChartPath, destinationSharedPath];
                CollectionAssert.AreEquivalent(expectedPaths, Directory.GetFiles(destination, "*" + extension, System.IO.SearchOption.AllDirectories));
                Assert.AreEqual(content, File.ReadAllText(destinationChartPath));
                Assert.AreEqual(sharedContent, File.ReadAllText(destinationSharedPath));
                CollectionAssert.AreEquivalent(expectedPaths, bmson
                    ? library.BmsonCharts.Select(row => row.Path).ToArray()
                    : library.BmsCharts.Select(row => row.Path).ToArray());
                using LR2SongDBExtended readback = databaseScope.OpenSongReadOnly(songDbPath);
                CollectionAssert.AreEquivalent(expectedPaths, bmson
                    ? readback.Table<LR2SongDBExtended.bmson_song>().Select(row => row.path).ToArray()
                    : readback.Table<LR2SongDB.song>().Select(row => row.path).ToArray());
                foreach (string oldPath in oldPaths.Append(sourceSharedPath))
                {
                    Assert.IsNull(readback.Find<LR2SongDBExtended.maintenance>(oldPath));
                }
            }
            finally
            {
                library.RequestShutdown("dot-alias-merge-test");
            }
        });
    }

    /// <summary>
    /// 統合中の元フォルダ削除通知で所持集合が変わっても捕捉済みBMSONを移動先へ再登録し、保守対象の消失と索引更新の漏れを検出します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    public void MergeChartDirectory_BmsonOnly_ReRegistersSongAtDestination()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            using var caseWorkspace3 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string tempRootPath = Path.Combine(caseWorkspace3.RootDirectory, "BeMusicSeeker_DuplicateMergeBmson_" + System.Guid.NewGuid().ToString("N"));
            string srcDir = Path.Combine(tempRootPath, "Src");
            string dstDir = Path.Combine(tempRootPath, "Dst");
            string srcChartPath = Path.Combine(srcDir, "chart.bmson");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);
            File.WriteAllText(srcChartPath, "{}");
            try
            {
                TestFileMutationService fileMutationService = new();
                var library = new TestBmsLibrary(databaseScope,
                    songDbPath,
                    null,
                    null,
                    fileMutationService,
                    new RecordingDialogService(),
                    new TestUiScheduler(() => null));
                ChartFile sourceSong = ChartTestValues.Empty(ChartFileKind.Bmson) with
                {
                    Path = srcChartPath,
                    Folder = srcDir,
                    RawTitle = "merge target",
                    Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
                };
                library.BmsonCharts = [sourceSong];
                using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
                {
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(sourceSong), typeof(LR2SongDBExtended.bmson_song));
                }
                ResourceHealthIndexSnapshot beforeSnapshot = library.GetResourceHealthIndexSnapshotForView("duplicate_merge_before");
                Assert.AreEqual(1, beforeSnapshot.TargetCount);
                bool sourceCleanupObserved = false;
                fileMutationService.AfterDeleteDirectory = deletedDirectoryPath =>
                {
                    if (!string.Equals(deletedDirectoryPath, srcDir, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    sourceCleanupObserved = true;
                    // 元集合を削除通知中に置換しても、捕捉済みの保守入力を失わないことを確認します。
                    library.BmsonCharts = [];
                };

                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(srcDir, dstDir, notices: new LibraryOperationNotices(), operationId: 1);

                Assert.IsTrue(receipt.MergeApplied);
                Assert.AreEqual(ResourceHealthIndexUpdateMode.DeferOnUpdates, receipt.IntermediateMode);
                Assert.IsTrue(sourceCleanupObserved);
                Assert.IsTrue(receipt.MaintenanceHadUpdates);
                Assert.IsTrue(receipt.MaintenanceResult.HasUpdates);
                Assert.IsTrue(receipt.MaintenanceResult.CheckedFileCount > 0);
                Assert.IsTrue(receipt.IntermediateDeferred);
                Assert.IsTrue(receipt.ResourceHealthIndexDeferred);
                Assert.IsTrue(receipt.MaintenanceResult.ResourceHealthIndexDeferred);
                Assert.IsFalse(receipt.ResourceHealthIndexDeltaApplied);
                Assert.IsFalse(receipt.MaintenanceResult.ResourceHealthIndexDeltaApplied);
                Assert.IsFalse(receipt.ResourceHealthIndexFullRebuilt);
                Assert.IsFalse(receipt.MaintenanceResult.ResourceHealthIndexFullRebuilt);
                Assert.AreSame(ResourceHealthIndexSnapshot.Empty, library.TryGetCurrentResourceHealthIndexSnapshotForView());
                Assert.IsNotNull(receipt.SessionReceipt);

                string dstChartPath = Path.Combine(dstDir, "chart.bmson");
                Assert.IsFalse(File.Exists(srcChartPath));
                Assert.IsFalse(Directory.Exists(srcDir));
                Assert.IsTrue(File.Exists(dstChartPath));
                // 捕捉済みの変更事実から、cleanup 後に共通現在値が再登録されます。
                Assert.AreEqual(srcChartPath, sourceSong.Path);
                Assert.AreEqual(1, library.BmsonCharts.Count);
                Assert.AreEqual(dstChartPath, library.BmsonCharts[0].Path);
                Assert.AreEqual(Path.GetFileName(dstDir), library.BmsonCharts[0].Folder);
                Assert.AreEqual(dstDir, library.BmsonCharts[0].Directory);
                using (LR2SongDBExtended songDb = databaseScope.OpenSongReadOnly(songDbPath))
                {
                    Assert.IsNull(songDb.Find<LR2SongDBExtended.bmson_song>(srcChartPath));
                    Assert.IsNotNull(songDb.Find<LR2SongDBExtended.bmson_song>(dstChartPath));
                    Assert.IsTrue(songDb.Table<LR2SongDBExtended.maintenance>().Any(info => info.path == dstChartPath));
                }
                ResourceHealthIndexSnapshot rebuiltSnapshot = library.GetResourceHealthIndexSnapshotForView("duplicate_merge_after");
                Assert.AreNotSame(beforeSnapshot, rebuiltSnapshot);
                Assert.AreNotEqual(beforeSnapshot.Version, rebuiltSnapshot.Version);
                ResourceHealthIndexSnapshot cachedSnapshot = library.GetResourceHealthIndexSnapshotForView("duplicate_merge_cached");
                Assert.AreSame(rebuiltSnapshot, cachedSnapshot);
            }
            finally
            {
                if (Directory.Exists(tempRootPath))
                {
                    Directory.Delete(tempRootPath, recursive: true);
                }
            }
        });
    }

    /// <summary>
    /// 統合のDB確定を拒否すると成功公開を行わず、元登録・コピー済み両実体・復旧候補を保持し、物理変更を隠す失敗結果を検出します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MergeChartDirectory_CatalogFailureRetainsPreparedFilesAndSessionFacts(bool bmson)
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string sourcePath = Path.Combine(source, bmson ? "chart.bmson" : "chart.bms");
            string destinationPath = Path.Combine(destination, Path.GetFileName(sourcePath));
            File.WriteAllText(sourcePath, bmson
                ? "{\"version\":\"1.0.0\",\"info\":{\"title\":\"Merge\"}}"
                : "#PLAYER 1\r\n#TITLE Merge\r\n#00111:01\r\n");
            byte[] sourceBytes = File.ReadAllBytes(sourcePath);
            ChartFile? bmsFile = bmson ? null : BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourcePath));
            ChartFile? bmsonSong = bmson ? ChartTestValues.ReadBmson(sourcePath) : null;
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                if (bmson)
                {
                    db.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(bmsonSong!), typeof(LR2SongDBExtended.bmson_song));
                }
                else
                {
                    db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(bmsFile!), typeof(LR2SongDB.song));
                }
                db.Execute("CREATE TRIGGER fail_merge_catalog BEFORE INSERT ON " + (bmson ? "bmson_song" : "song")
                    + " WHEN NEW.path = '" + destinationPath.Replace("'", "''") + "' "
                    + "BEGIN SELECT RAISE(ABORT, 'forced canonical merge failure'); END;");
            }
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts = bmsFile == null ? [] : [bmsFile],
                BmsonCharts = bmsonSong == null ? [] : [bmsonSong]
            };
            library.FixtureSettings.SoundSetDirectories = source;
            int ownedCollectionPublicationCount = 0;
            library.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(BMSLibrary.CatalogRevision))
                {
                    ownedCollectionPublicationCount++;
                }
            };

            DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(source, destination, notices: new LibraryOperationNotices(), operationId: 1, reportAtTerminal: true);

            Assert.IsFalse(receipt.MergeApplied);
            Assert.IsFalse(receipt.HasDurableCommit);
            Assert.AreEqual(source, library.FixtureSettings.SoundSetDirectories, "確定していない統合へ登録を追従させません。");
            Assert.IsNotNull(receipt.SessionReceipt.ApplyFailure);
            Assert.IsNull(receipt.SessionReceipt.PhysicalFailure);
            Assert.AreEqual(1, receipt.SessionReceipt.ConfirmedChangeCount);
            Assert.AreEqual(1, receipt.SessionReceipt.CatalogChartPathChangeCount);
            Assert.AreEqual(sourcePath, bmsonSong?.Path ?? bmsFile!.Path);
            CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(sourcePath));
            CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(destinationPath));
            Assert.IsTrue(receipt.RecoveryPaths.Contains(sourcePath, StringComparer.OrdinalIgnoreCase));
            Assert.IsTrue(receipt.RecoveryPaths.Contains(destinationPath, StringComparer.OrdinalIgnoreCase));
            Assert.IsFalse(receipt.MaintenanceHadUpdates);
            Assert.AreEqual(0, ownedCollectionPublicationCount);
            using LR2SongDBExtended readback = databaseScope.OpenSongReadOnly(songDbPath);
            if (bmson)
            {
                Assert.IsNotNull(readback.Find<LR2SongDBExtended.bmson_song>(sourcePath));
                Assert.IsNull(readback.Find<LR2SongDBExtended.bmson_song>(destinationPath));
            }
            else
            {
                Assert.IsNotNull(readback.Find<LR2SongDB.song>(sourcePath));
                Assert.IsNull(readback.Find<LR2SongDB.song>(destinationPath));
            }
        });
    }

    /// <summary>
    /// LR2への必須反映が失敗しても確定済みの移動とDB登録を保持し、成功公開や保守続行による失敗の隠蔽を検出します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    public void MergeChartDirectory_Lr2FinalizationFailureReturnsDurableNonSuccessWithoutMaintenancePublication()
    {

        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            using var caseWorkspace4 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string tempRootPath = Path.Combine(
                caseWorkspace4.RootDirectory,
                "BeMusicSeeker_DuplicateMergeDurableFinalizationFailure_" + Guid.NewGuid().ToString("N"));
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Source");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "PackFinalizationFailure");
            string sourceChartPath = Path.Combine(sourceDirectoryPath, "chart.bms");
            string destinationChartPath = Path.Combine(destinationDirectoryPath, "chart.bms");
            string lr2RootPath = Path.Combine(tempRootPath, "LR2beta3");
            Directory.CreateDirectory(sourceDirectoryPath);
            Directory.CreateDirectory(destinationDirectoryPath);
            File.WriteAllText(
                sourceChartPath,
                "#PLAYER 1\r\n#TITLE merge finalization failure\r\n#ARTIST artist\r\n#00111:01\r\n",
                Encoding.ASCII);
            try
            {
                ChartFile sourceFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceChartPath));
                LR2Config lr2Config = TestLr2ConfigFactory.CreateLr2Config(lr2RootPath, tempRootPath);
                var lr2ConfigOwner = new BeMusicSeeker.Models.LR2.Lr2ConfigOwner(lr2Config);
                var library = new TestBmsLibrary(databaseScope,
                    songDbPath,
                    lr2ConfigOwner,
                    null,
                    new TestFileMutationService(),
                    new RecordingDialogService(),
                    new TestUiScheduler(() => null),
                    () => new BmsLibraryOptionsSnapshot
                    {
                        OperationModeLR2DB = true,
                        LR2RootPath = lr2RootPath
                    })
                {
                    BmsCharts = [sourceFile],
                    BmsonCharts = []
                };
                using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
                {
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(sourceFile), typeof(LR2SongDB.song));
                    songDb.Execute(
                        "CREATE TRIGGER fail_lr2_folder_insert BEFORE INSERT ON folder WHEN NEW.path LIKE '%PackFinalizationFailure%' "
                        + "BEGIN SELECT RAISE(ABORT, 'forced durable finalization failure'); END;");
                }

                int ownedCollectionPublicationCount = 0;
                int normalRefreshPublicationCount = 0;
                library.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(BMSLibrary.CatalogRevision))
                    {
                        ownedCollectionPublicationCount++;
                    }
                    if (args.PropertyName == nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion))
                    {
                        normalRefreshPublicationCount++;
                    }
                };

                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(
                    sourceDirectoryPath,
                    destinationDirectoryPath,
                    notices: new LibraryOperationNotices(),
                    operationId: 1);

                Assert.IsNotNull(receipt);
                Assert.IsFalse(receipt.MergeApplied);
                Assert.IsTrue(receipt.HasDurableCommit);
                Assert.IsTrue(receipt.HasDurableFinalizationFailure);
                Assert.IsFalse(receipt.ManualRecoveryRequired);
                Assert.IsFalse(receipt.CompletedWithCleanupFailure);
                Assert.IsNotNull(receipt.SessionReceipt);
                Assert.IsTrue(receipt.SessionReceipt.HasDurableFinalizationFailure);
                Assert.IsTrue(receipt.SessionReceipt.DurableCommit);
                Assert.AreEqual(1, receipt.SessionReceipt.ConfirmedChangeCount);
                Assert.IsNotNull(receipt.SessionReceipt.ApplyFailure);
                Assert.AreSame(receipt.SessionReceipt.ApplyFailure, receipt.SessionReceipt.PrimaryFailure);
                Assert.IsFalse(receipt.MaintenanceHadUpdates);
                Assert.IsFalse(receipt.MaintenanceResult.HasUpdates);
                Assert.AreEqual(0, ownedCollectionPublicationCount);
                Assert.AreEqual(0, normalRefreshPublicationCount);
                Assert.IsFalse(File.Exists(sourceChartPath));
                Assert.IsTrue(File.Exists(destinationChartPath));
                using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.IsNull(verifySongDb.Find<LR2SongDB.song>(sourceChartPath));
                Assert.IsNotNull(verifySongDb.Find<LR2SongDB.song>(destinationChartPath));
            }
            finally
            {
                if (Directory.Exists(tempRootPath))
                {
                    Directory.Delete(tempRootPath, recursive: true);
                }
            }
        });
    }

    /// <summary>
    /// 物理統合が失敗しても、失敗の案内は操作の収集先へ一件加わって元失敗を保持し、モデルのロックと受付を解放して、別統合へ再入できることを確認します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。案内を同期に表示して失敗する経路は存在しません。</remarks>
    [TestMethod]
    public void MergeChartDirectory_FailedMergeAddsNoticeKeepsFailureAndCanReenterAfterLeaseRelease()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            using var caseWorkspace5 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string tempRootPath = Path.Combine(caseWorkspace5.RootDirectory, "BeMusicSeeker_DuplicateMergeEffectFailure_" + System.Guid.NewGuid().ToString("N"));
            string srcDir = Path.Combine(tempRootPath, "Src");
            string dstDir = Path.Combine(tempRootPath, "Dst");
            string srcChartPath = Path.Combine(srcDir, "chart.bmson");
            string reentrySrcDir = Path.Combine(tempRootPath, "ReentrySrc");
            string reentryDstDir = Path.Combine(tempRootPath, "ReentryDst");
            string reentryChartPath = Path.Combine(reentrySrcDir, "reentry.bmson");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);
            Directory.CreateDirectory(reentrySrcDir);
            Directory.CreateDirectory(reentryDstDir);
            File.WriteAllText(srcChartPath, "{}");
            File.WriteAllText(reentryChartPath, "{}");
            try
            {
                TestFileMutationService fileMutationService = new()
                {
                    FailNextMutationCount = 1
                };
                RecordingDialogService dialogService = new();
                var library = new TestBmsLibrary(databaseScope,
                    songDbPath,
                    null,
                    null,
                    fileMutationService,
                    dialogService,
                    new TestUiScheduler(() => null));
                ChartFile sourceSong = ChartTestValues.Empty(ChartFileKind.Bmson) with
                {
                    Path = srcChartPath,
                    Folder = srcDir,
                    RawTitle = "failed merge target",
                    Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
                };
                ChartFile reentrySong = ChartTestValues.Empty(ChartFileKind.Bmson) with
                {
                    Path = reentryChartPath,
                    Folder = reentrySrcDir,
                    RawTitle = "reentry target",
                    Md5 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
                };
                library.BmsonCharts = [sourceSong, reentrySong];
                using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
                {
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(sourceSong), typeof(LR2SongDBExtended.bmson_song));
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(reentrySong), typeof(LR2SongDBExtended.bmson_song));
                }

                var notices = new LibraryOperationNotices();
                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(srcDir, dstDir, notices: notices, operationId: 1);
                bool locksReleased = !library.IsWriteLockHeldInitializeAll
                    && !library.IsWriteLockHeldInitializeMin
                    && !library.IsWriteLockHeldInitializeBMSFiles
                    && !library.IsWriteLockHeldPendingInstallCharts
                    && !library.IsWriteLockHeldDuplicateChartGroups;
                DuplicateMergeMaintenanceReceipt reentryReceipt = library.MergeChartDirectory(reentrySrcDir, reentryDstDir, notices: notices, operationId: 2);

                Assert.IsTrue(locksReleased);
                Assert.IsTrue(reentryReceipt.MergeApplied);
                Assert.AreEqual(1, notices.Snapshot().Count, "失敗の案内は操作の収集先へ一件だけ加わる。");
                Assert.AreEqual(0, dialogService.ShowCount + dialogService.Posted.Count, "モデルの窓口へ同期にも投函でも届けない。");
                Assert.IsFalse(receipt.MergeApplied);
                Assert.IsNotNull(receipt.SessionReceipt);
                Assert.IsFalse(receipt.SessionReceipt.DurableCommit);
                Assert.AreEqual(0, receipt.SessionReceipt.ConfirmedChangeCount);
                Assert.IsNotNull(receipt.SessionReceipt.PhysicalFailure);
                Assert.IsTrue(File.Exists(srcChartPath));
                Assert.IsFalse(File.Exists(Path.Combine(dstDir, "chart.bmson")));
                using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.IsNotNull(verify.Find<LR2SongDBExtended.bmson_song>(srcChartPath));
                Assert.IsNull(verify.Find<LR2SongDBExtended.bmson_song>(Path.Combine(dstDir, "chart.bmson")));
                Assert.IsNotNull(verify.Find<LR2SongDBExtended.bmson_song>(Path.Combine(reentryDstDir, "reentry.bmson")));
            }
            finally
            {
                if (Directory.Exists(tempRootPath))
                {
                    Directory.Delete(tempRootPath, recursive: true);
                }
            }
        });
    }

    /// <summary>
    /// BMSを移動しても既存DBのタイトル・お気に入り・登録日時・タグを保存し、解析値による利用者列の上書きを検出します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    public void MergeChartDirectory_BmsChartPreservesExistingLr2SongUserColumns()
    {

        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            using var caseWorkspace6 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string tempRootPath = Path.Combine(caseWorkspace6.RootDirectory, "BeMusicSeeker_DuplicateMergeBms_" + System.Guid.NewGuid().ToString("N"));
            string srcDir = Path.Combine(tempRootPath, "Src");
            string dstDir = Path.Combine(tempRootPath, "Dst");
            string srcChartPath = Path.Combine(srcDir, "chart.bms");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);
            File.WriteAllText(srcChartPath, "#PLAYER 1\r\n#TITLE merge target\r\n#ARTIST artist\r\n#00111:01\r\n", Encoding.ASCII);
            try
            {
                ChartFile sourceFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(srcChartPath));
                ChartFile existingRow = ChartTestValues.Empty() with
                {
                    Path = srcChartPath,
                    RawTitle = "database-title",
                    AddDate = 12345,
                    Tag = "merge-user-tag"
                };
                existingRow = existingRow with { Md5 = sourceFile.Md5 };
                existingRow = existingRow with { Favorite = 7 };
                using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
                {
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(existingRow), typeof(LR2SongDB.song));
                }

                var library = new TestBmsLibrary(databaseScope,
                    songDbPath,
                    null,
                    null,
                    new TestFileMutationService(),
                    new RecordingDialogService(),
                    new TestUiScheduler(() => null))
                {
                    BmsCharts = [sourceFile],
                    BmsonCharts = []
                };

                library.MergeChartDirectory(srcDir, dstDir, new LibraryOperationNotices());

                string dstChartPath = Path.Combine(dstDir, "chart.bms");
                Assert.IsFalse(File.Exists(srcChartPath));
                Assert.IsFalse(Directory.Exists(srcDir));
                Assert.IsTrue(File.Exists(dstChartPath));
                Assert.AreEqual(1, library.BmsCharts.Count);
                Assert.AreEqual(dstChartPath, library.BmsCharts[0].Path);
                using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.IsNull(verify.Find<LR2SongDB.song>(srcChartPath));
                LR2SongDB.song row = verify.Find<LR2SongDB.song>(dstChartPath);
                Assert.IsNotNull(row);
                Assert.AreEqual(sourceFile.Md5, row.hash);
                Assert.AreEqual("database-title", row.title);
                Assert.AreEqual("merge target", library.BmsCharts[0].Title);
                Assert.AreEqual(7, row.favorite);
                Assert.AreEqual(12345, row.adddate);
                Assert.AreEqual("merge-user-tag", row.tag);
                Assert.IsFalse(string.IsNullOrWhiteSpace(row.folder));
                Assert.IsFalse(string.IsNullOrWhiteSpace(row.parent));
            }
            finally
            {
                if (Directory.Exists(tempRootPath))
                {
                    Directory.Delete(tempRootPath, recursive: true);
                }
            }
        });
    }

    /// <summary>
    /// 同梱ファイルと宛先ディレクトリが衝突すると変更前に全体を拒否し、元実体・登録・宛先内容を損なう部分適用を検出します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    public void MergeChartDirectory_RejectsTypeConflictAndPreservesSourceRegistration()
    {

        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            using var caseWorkspace7 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string tempRootPath = Path.Combine(
                caseWorkspace7.RootDirectory,
                "BeMusicSeeker_DuplicateMergeTypeConflict_" + Guid.NewGuid().ToString("N"));
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Source");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Destination");
            string sourceChartPath = Path.Combine(sourceDirectoryPath, "chart.bms");
            string sourceBundledFilePath = Path.Combine(sourceDirectoryPath, "BGA");
            string destinationBundledDirectoryPath = Path.Combine(destinationDirectoryPath, "BGA");
            string destinationSentinelPath = Path.Combine(destinationBundledDirectoryPath, "sentinel.txt");
            Directory.CreateDirectory(sourceDirectoryPath);
            Directory.CreateDirectory(destinationBundledDirectoryPath);
            File.WriteAllText(sourceChartPath, "#PLAYER 1\r\n#TITLE merge conflict\r\n#ARTIST source\r\n#00111:01\r\n");
            File.WriteAllText(sourceBundledFilePath, "source bundled file");
            File.WriteAllText(destinationSentinelPath, "destination sentinel");
            byte[] sourceChartBytes = File.ReadAllBytes(sourceChartPath);
            byte[] sourceBundledFileBytes = File.ReadAllBytes(sourceBundledFilePath);
            try
            {
                ChartFile sourceFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceChartPath));
                using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
                {
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(sourceFile), typeof(LR2SongDB.song));
                }

                var library = new TestBmsLibrary(databaseScope,
                    songDbPath,
                    null,
                    null,
                    new TestFileMutationService(),
                    new RecordingDialogService(),
                    new TestUiScheduler(() => null))
                {
                    BmsCharts = [sourceFile],
                    BmsonCharts = []
                };

                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(
                    sourceDirectoryPath,
                    destinationDirectoryPath,
                    notices: new LibraryOperationNotices(),
                    operationId: 1);

                Assert.IsFalse(receipt.MergeApplied);
                Assert.IsNotNull(receipt.SessionReceipt);
                Assert.IsFalse(receipt.SessionReceipt.DurableCommit);
                Assert.AreEqual(0, receipt.SessionReceipt.ConfirmedChangeCount);
                Assert.AreEqual(1, receipt.SessionReceipt.ItemFailures.Count);
                Assert.IsFalse(receipt.SessionReceipt.HasRequiredFailure);
                FileDbMutationDestinationTypeConflict conflict = receipt.DestinationTypeConflicts.Single();
                Assert.AreEqual(sourceBundledFilePath, conflict.SourcePath);
                Assert.AreEqual(destinationBundledDirectoryPath, conflict.DestinationPath);
                Assert.IsFalse(conflict.ExpectedIsDirectory);
                Assert.IsTrue(conflict.ExistingIsDirectory);
                Assert.IsTrue(Directory.Exists(sourceDirectoryPath));
                CollectionAssert.AreEqual(sourceChartBytes, File.ReadAllBytes(sourceChartPath));
                CollectionAssert.AreEqual(sourceBundledFileBytes, File.ReadAllBytes(sourceBundledFilePath));
                Assert.IsTrue(Directory.Exists(destinationDirectoryPath));
                Assert.IsTrue(Directory.Exists(destinationBundledDirectoryPath));
                Assert.AreEqual("destination sentinel", File.ReadAllText(destinationSentinelPath));
                Assert.AreEqual(1, library.BmsCharts.Count);
                Assert.AreEqual(sourceChartPath, library.BmsCharts.Single().Path);
                using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.IsNotNull(verifySongDb.Find<LR2SongDB.song>(sourceChartPath));
                Assert.IsNull(verifySongDb.Find<LR2SongDB.song>(Path.Combine(destinationDirectoryPath, "chart.bms")));
            }
            finally
            {
                if (Directory.Exists(tempRootPath))
                {
                    Directory.Delete(LongPathFileSystem.ToExtendedPath(tempRootPath), recursive: true);
                }
            }
        });
    }

    /// <summary>
    /// 全BMSONが重複でも同梱リソースの移動と元登録の除去を一回で確定し、譜面移動がないことを無変更と扱う誤りを検出します。
    /// 導入時の不要ファイル除外を有効にしても、フォルダ統合では除外対象と同じ名前の同梱物も内容を保って移動します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    public void MergeChartDirectory_BmsonDuplicateSkip_CommitsResourceOnlySession()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            using var caseWorkspace8 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string tempRootPath = Path.Combine(caseWorkspace8.RootDirectory, "BeMusicSeeker_DuplicateMergeBmsonSkip_" + System.Guid.NewGuid().ToString("N"));
            string srcDir = Path.Combine(tempRootPath, "Src");
            string dstDir = Path.Combine(tempRootPath, "Dst");
            string srcChartPath = Path.Combine(srcDir, "chart.bmson");
            string dstChartPath = Path.Combine(dstDir, "chart.bmson");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);
            File.WriteAllText(srcChartPath, "{}");
            File.WriteAllText(dstChartPath, "{}");
            File.WriteAllText(Path.Combine(srcDir, "sound.wav"), "source resource");
            const string metadataDirectoryName = "__MACOSX";
            Directory.CreateDirectory(Path.Combine(srcDir, metadataDirectoryName));
            (string RelativePath, byte[] Contents)[] installExcludedContents =
            [
                (".DS_Store", [1, 2, 3]),
                ("._sound.wav", [0x00, 0x05, 0x16, 0x07, 0x42]),
                (Path.Combine(metadataDirectoryName, "package-data.bin"), [4, 5, 6])
            ];
            foreach ((string relativePath, byte[] contents) in installExcludedContents)
            {
                File.WriteAllBytes(Path.Combine(srcDir, relativePath), contents);
            }
            string duplicateHash = ChartTestValues.ReadBmson(srcChartPath).Md5;
            try
            {
                var library = new TestBmsLibrary(databaseScope,
                    songDbPath,
                    null,
                    null,
                    new TestFileMutationService(),
                    new RecordingDialogService(),
                    new TestUiScheduler(() => null),
                    () => new BmsLibraryOptionsSnapshot { ExcludeUnnecessaryInstallFiles = true });
                ChartFile sourceSong = ChartTestValues.Empty(ChartFileKind.Bmson) with
                {
                    Path = srcChartPath,
                    Folder = srcDir,
                    RawTitle = "src duplicate",
                    Md5 = duplicateHash
                };
                ChartFile destinationSong = ChartTestValues.Empty(ChartFileKind.Bmson) with
                {
                    Path = dstChartPath,
                    Folder = dstDir,
                    RawTitle = "dst duplicate",
                    Md5 = duplicateHash
                };
                library.BmsonCharts = [sourceSong, destinationSong];
                using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
                {
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(sourceSong), typeof(LR2SongDBExtended.bmson_song));
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(destinationSong), typeof(LR2SongDBExtended.bmson_song));
                }

                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(srcDir, dstDir, notices: new LibraryOperationNotices(), operationId: 1);

                Assert.IsTrue(receipt.MergeApplied, receipt.SessionReceipt.PrimaryFailure?.ToString());
                Assert.IsTrue(receipt.SessionReceipt.DurableCommit);
                Assert.AreEqual(1, receipt.SessionReceipt.ConfirmedChangeCount);
                Assert.AreEqual(0, receipt.SessionReceipt.CatalogChartPathChangeCount);
                Assert.AreEqual(1, receipt.SessionReceipt.CatalogChartRemovalCount);
                Assert.AreEqual("source resource", File.ReadAllText(Path.Combine(dstDir, "sound.wav")));
                foreach ((string relativePath, byte[] contents) in installExcludedContents)
                {
                    CollectionAssert.AreEqual(contents, File.ReadAllBytes(Path.Combine(dstDir, relativePath)), relativePath);
                }
                Assert.IsFalse(Directory.Exists(srcDir));
                Assert.IsTrue(File.Exists(dstChartPath));
                Assert.AreEqual(1, library.BmsonCharts.Count);
                Assert.AreEqual(dstChartPath, library.BmsonCharts[0].Path);
                using (LR2SongDBExtended songDb = databaseScope.OpenSongReadOnly(songDbPath))
                {
                    Assert.IsNull(songDb.Find<LR2SongDBExtended.bmson_song>(srcChartPath));
                    Assert.IsNotNull(songDb.Find<LR2SongDBExtended.bmson_song>(dstChartPath));
                }
            }
            finally
            {
                if (Directory.Exists(tempRootPath))
                {
                    Directory.Delete(tempRootPath, recursive: true);
                }
            }
        });
    }

    /// <summary>
    /// 統合先が所持中の正常な「extra.bmson」を、移動元の所持集合にない新しい壊れた「extra.bmson」が上書きしません。
    /// 統合先のbytes・song行のMD5・所持集合の現在値（パスとMD5）は変わらず、壊れた側は「extra(1).bmson」へ入り、統合は適用済み・必須失敗なしで移動元が消費されます。
    /// スマート上書きオン・保護改名オフで、譜面拡張子を保護拡張子へ足すだけの実装や日時だけで上書きする実装を検出します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    public void MergeChartDirectory_UnownedBmsonDoesNotOverwriteOwnedDestinationBmson()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            string tempRootPath = Path.Combine(caseWorkspace.RootDirectory, "BeMusicSeeker_DuplicateMergeUnownedBmson_" + System.Guid.NewGuid().ToString("N"));
            string srcDir = Path.Combine(tempRootPath, "Src");
            string dstDir = Path.Combine(tempRootPath, "Dst");
            string srcChartPath = Path.Combine(srcDir, "chart.bmson");
            string dstChartPath = Path.Combine(dstDir, "chart.bmson");
            string srcExtraPath = Path.Combine(srcDir, "extra.bmson");
            string dstExtraPath = Path.Combine(dstDir, "extra.bmson");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);
            File.WriteAllText(srcChartPath, "{}");
            File.WriteAllText(dstChartPath, "{}");
            File.WriteAllText(dstExtraPath, "{ }");
            File.WriteAllText(srcExtraPath, "{broken");
            File.SetLastWriteTimeUtc(dstExtraPath, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(srcExtraPath, new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            byte[] dstExtraBytes = File.ReadAllBytes(dstExtraPath);
            byte[] dstChartBytes = File.ReadAllBytes(dstChartPath);
            byte[] brokenBytes = File.ReadAllBytes(srcExtraPath);
            string duplicateHash = ChartTestValues.ReadBmson(srcChartPath).Md5;
            try
            {
                var library = new TestBmsLibrary(databaseScope,
                    songDbPath,
                    null,
                    null,
                    new TestFileMutationService(),
                    new RecordingDialogService(),
                    new TestUiScheduler(() => null),
                    () => new BmsLibraryOptionsSnapshot
                    {
                        OperationModeLR2DB = false,
                        EnableSmartComponentOverwrite = true,
                        KeepSmartOverwriteProtectedFilesByRenaming = false,
                        DeletePendingPackageSourceAfterInstall = false
                    });
                ChartFile sourceSong = ChartTestValues.Empty(ChartFileKind.Bmson) with
                {
                    Path = srcChartPath,
                    Folder = srcDir,
                    RawTitle = "src duplicate",
                    Md5 = duplicateHash
                };
                ChartFile destinationSong = ChartTestValues.Empty(ChartFileKind.Bmson) with
                {
                    Path = dstChartPath,
                    Folder = dstDir,
                    RawTitle = "dst duplicate",
                    Md5 = duplicateHash
                };
                string extraMd5 = ChartTestValues.ReadBmson(dstExtraPath).Md5;
                ChartFile destinationExtra = ChartTestValues.Empty(ChartFileKind.Bmson) with
                {
                    Path = dstExtraPath,
                    Folder = dstDir,
                    RawTitle = "dst extra",
                    Md5 = extraMd5
                };
                library.BmsonCharts = [sourceSong, destinationSong, destinationExtra];
                using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
                {
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(sourceSong), typeof(LR2SongDBExtended.bmson_song));
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(destinationSong), typeof(LR2SongDBExtended.bmson_song));
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsonRow(destinationExtra), typeof(LR2SongDBExtended.bmson_song));
                }

                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(srcDir, dstDir, notices: new LibraryOperationNotices(), operationId: 1);

                Assert.IsTrue(receipt.MergeApplied, receipt.SessionReceipt.PrimaryFailure?.ToString());
                Assert.IsFalse(receipt.SessionReceipt.HasRequiredFailure);
                Assert.IsFalse(Directory.Exists(srcDir));
                CollectionAssert.AreEqual(dstExtraBytes, File.ReadAllBytes(dstExtraPath));
                CollectionAssert.AreEqual(dstChartBytes, File.ReadAllBytes(dstChartPath));
                CollectionAssert.AreEqual(brokenBytes, File.ReadAllBytes(Path.Combine(dstDir, "extra(1).bmson")));
                ChartFile ownedExtra = library.BmsonCharts.Single(chart => chart.Path == dstExtraPath);
                Assert.AreEqual(extraMd5, ownedExtra.Md5);
                using (LR2SongDBExtended songDb = databaseScope.OpenSongReadOnly(songDbPath))
                {
                    Assert.AreEqual(extraMd5, songDb.Find<LR2SongDBExtended.bmson_song>(dstExtraPath).md5);
                }
            }
            finally
            {
                if (Directory.Exists(tempRootPath))
                {
                    Directory.Delete(tempRootPath, recursive: true);
                }
            }
        });
    }

    /// <summary>
    /// 対象譜面のない統合では実体と登録を保ち、冷えた索引の先行構築や温めた索引の無用な更新・再列挙を検出します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MergeChartDirectory_NoSourceChartsDoesNotBuildLookups(bool sourceExists)
    {

        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "EmptySource");
            string destination = Path.Combine(root, "EmptyDestination");
            if (sourceExists)
            {
                Directory.CreateDirectory(source);
            }
            Directory.CreateDirectory(destination);
            List<ChartFile> files = [];
            for (int index = 0; index < 16; index++)
            {
                files.Add(CreateFile(
                    (index + 1).ToString("x32"),
                    Path.Combine(root, "Background", index.ToString("D3") + ".bms"),
                    (index + 101).ToString("x64")));
            }
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts = files,
                BmsonCharts = []
            };
            // sourceなしのfixture seedは本番保存契約を検証しないため、一つのtransactionにまとめて共通DBロックの保持時間を短縮する。
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                foreach (ChartFile file in files)
                {
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(file), typeof(LR2SongDB.song));
                }
            });

            List<string> hashWork = [];
            List<string> playlistWork = [];
            List<string> installedWork = [];
            library.OwnedChartHashIndexStoreWorkObserver = hashWork.Add;
            library.PlaylistLibraryResolveIndexStoreWorkObserver = playlistWork.Add;
            library.InstalledChartLookupStoreWorkObserver = installedWork.Add;
            DuplicateMergeMaintenanceReceipt coldReceipt = library.MergeChartDirectory(source, destination, notices: new LibraryOperationNotices(), operationId: 1);
            Assert.IsFalse(coldReceipt.MergeApplied);
            Assert.AreEqual(sourceExists, Directory.Exists(source));
            Assert.IsFalse(coldReceipt.SessionReceipt.DurableCommit);
            Assert.AreEqual(0, coldReceipt.SessionReceipt.ConfirmedChangeCount);
            Assert.IsTrue(Directory.Exists(destination));
            Assert.AreEqual(files.Count, library.BmsCharts.Count);
            // ここはSELECT専用の観測なので、writer接続を保持せずread-only入口を使う。
            using (LR2SongDBExtended coldVerifyDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(files.Count, coldVerifyDb.Table<LR2SongDB.song>().Count());
            }
            Assert.AreEqual(0, hashWork.Count(operation => operation == "owned_hash_source_enumeration"));
            Assert.AreEqual(
                0,
                playlistWork.Count(operation => operation == "playlist_resolve_source_enumeration" || operation == "playlist_resolve_full_root_enumeration"));
            Assert.AreEqual(
                0,
                installedWork.Count(operation => operation == "installed_primary_hash_count_update"),
                "sourceなしmerge後にinstalled lookupを構築しました。");
            Assert.IsFalse(
                library.IsInstalledPrimaryHashLookupInitializedForDiagnostics(),
                "sourceなしmerge後にinstalled primary lookupを単独構築しました。");

            OwnedChartHashIndexVersionedSnapshot initialHash = library.GetOwnedChartHashIndexSnapshot();
            BMSLibrary.InstalledPrimaryHashWarmupResult initialPrimary = library.WarmInstalledPrimaryHashLookup("empty_source_merge_before");
            InstalledChartLookupIndexSnapshot initialInstalled = library.CreateInstalledChartLookupSnapshotForDiagnostics();
            PlaylistLibraryResolveIndexSnapshot initialPlaylist = library.GetPlaylistLibraryResolveIndexSnapshot(
                System.Threading.CancellationToken.None,
                out bool initialPlaylistCacheHit,
                out int initialPlaylistStaleRetries);
            Assert.IsFalse(initialPlaylistCacheHit);
            Assert.AreEqual(0, initialPlaylistStaleRetries);
            Assert.IsFalse(initialPrimary.FullDirectoryLookupInitialized);
            hashWork.Clear();
            playlistWork.Clear();
            installedWork.Clear();

            DuplicateMergeMaintenanceReceipt warmReceipt = library.MergeChartDirectory(source, destination, notices: new LibraryOperationNotices(), operationId: 2);
            Assert.IsFalse(warmReceipt.MergeApplied);
            Assert.IsFalse(warmReceipt.SessionReceipt.DurableCommit);
            Assert.AreEqual(0, warmReceipt.SessionReceipt.ConfirmedChangeCount);
            Assert.AreSame(initialHash, library.GetOwnedChartHashIndexSnapshot());
            Assert.AreSame(initialInstalled, library.CreateInstalledChartLookupSnapshotForDiagnostics());
            BMSLibrary.InstalledPrimaryHashWarmupResult updatedPrimary = library.WarmInstalledPrimaryHashLookup("empty_source_merge_after");
            PlaylistLibraryResolveIndexSnapshot updatedPlaylist = library.GetPlaylistLibraryResolveIndexSnapshot(
                System.Threading.CancellationToken.None,
                out bool updatedPlaylistCacheHit,
                out int updatedPlaylistStaleRetries);
            Assert.AreEqual("cached", updatedPrimary.Status);
            Assert.IsTrue(updatedPlaylistCacheHit);
            Assert.AreEqual(0, updatedPlaylistStaleRetries);
            Assert.AreSame(initialPlaylist, updatedPlaylist);
            Assert.AreEqual(0, hashWork.Count(operation => operation == "owned_hash_source_enumeration"));
            Assert.AreEqual(
                0,
                playlistWork.Count(operation => operation == "playlist_resolve_source_enumeration" || operation == "playlist_resolve_full_root_enumeration"));
            Assert.AreEqual(
                0,
                installedWork.Count(operation => operation == "installed_primary_hash_count_update"),
                "warm sourceなしmerge後にinstalled lookupへ更新を加えました。");
        });
    }

    /// <summary>
    /// 二回の実統合で重複群・実体・DB・温めた各索引を差分更新し、旧スナップショットの変更と全所持の再列挙を検出します。
    /// </summary>
    /// <remarks>実ファイルとSQLiteを通す確定・失敗境界を観測するため、局所フォルダと実ライブラリを使用します。</remarks>
    [TestMethod]
    [DataRow(16)]
    public void MergeChartDirectory_TwoWarmOperationsKeepIndexesCurrentWithoutFullRebuild(int backgroundCount)
    {

        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string? duplicateHash = null;
            List<ChartFile> files = [];
            for (int index = 0; index < backgroundCount; index++)
            {
                files.Add(CreateFile(
                    (index + 100).ToString("x32"),
                    Path.Combine(root, "Background", index.ToString("D3") + ".bms"),
                    (index + 1000).ToString("x64")));
            }

            var operations = new List<(string Source, string Destination, ChartFile Duplicate, ChartFile Unique, ChartFile DestinationDuplicate)>();
            for (int index = 1; index <= 2; index++)
            {
                string source = Path.Combine(root, "Source" + index);
                string destination = Path.Combine(root, "Destination" + index);
                Directory.CreateDirectory(source);
                Directory.CreateDirectory(destination);
                string duplicateSourcePath = Path.Combine(source, "duplicate.bms");
                string uniqueSourcePath = Path.Combine(source, "unique.bms");
                string destinationDuplicatePath = Path.Combine(destination, "duplicate.bms");
                File.WriteAllText(duplicateSourcePath, "#PLAYER 1\r\n#TITLE source duplicate\r\n");
                File.WriteAllText(uniqueSourcePath, "#PLAYER 1\r\n#TITLE source unique " + index + "\r\n");
                File.WriteAllText(destinationDuplicatePath, "#PLAYER 1\r\n#TITLE source duplicate\r\n");
                ChartFile duplicate = CreateParsedFile(duplicateSourcePath);
                ChartFile unique = CreateParsedFile(uniqueSourcePath);
                ChartFile destinationDuplicate = CreateParsedFile(destinationDuplicatePath);
                duplicateHash ??= duplicate.Md5;
                files.Add(duplicate);
                files.Add(unique);
                files.Add(destinationDuplicate);
                operations.Add((source, destination, duplicate, unique, destinationDuplicate));
            }

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new TestFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts = files,
                BmsonCharts = []
            };
            // warm操作前のfixture seedは本番保存契約を検証しないため、一つのtransactionにまとめて共通DBロックの保持時間を短縮する。
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                foreach (ChartFile file in files)
                {
                    songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(file), typeof(LR2SongDB.song));
                }
            });

            BMSLibrary.InstalledPrimaryHashWarmupResult initialPrimary = library.WarmInstalledPrimaryHashLookup("two_warm_operations_before");
            Assert.IsFalse(initialPrimary.FullDirectoryLookupInitialized);
            OwnedChartHashIndexVersionedSnapshot initialHash = library.GetOwnedChartHashIndexSnapshot();
            InstalledChartLookupIndexSnapshot initialInstalled = library.CreateInstalledChartLookupSnapshotForDiagnostics();
            PlaylistLibraryResolveIndexSnapshot initialPlaylist = library.GetPlaylistLibraryResolveIndexSnapshot(
                System.Threading.CancellationToken.None,
                out bool initialPlaylistCacheHit,
                out int initialPlaylistStaleRetries);
            Assert.IsFalse(initialPlaylistCacheHit);
            Assert.AreEqual(0, initialPlaylistStaleRetries);
            Assert.IsTrue(initialHash.ContainsMd5(duplicateHash!));
            Assert.IsTrue(initialInstalled.ContainsPrimaryHash(duplicateHash!));
            (ChartFileKind Kind, string Path, string Md5, string Sha256)[] initialDuplicateCandidates =
                CapturePlaylistCandidateFacts(initialPlaylist.GetMd5Candidates(duplicateHash!));
            Assert.IsTrue(initialDuplicateCandidates.Length > 0);
            Assert.IsTrue(initialDuplicateCandidates.Any(candidate =>
                string.Equals(candidate.Path, operations[0].Duplicate.Path, StringComparison.OrdinalIgnoreCase)
                && string.Equals(candidate.Md5, operations[0].Duplicate.Md5, StringComparison.OrdinalIgnoreCase)
                && string.Equals(candidate.Sha256, operations[0].Duplicate.Sha256, StringComparison.OrdinalIgnoreCase)));
            LibraryChartRef initialDuplicateRepresentative =
                initialPlaylist.ResolveChartForPlaylistHash(duplicateHash!, null);
            Assert.IsNotNull(initialDuplicateRepresentative);
            string initialDuplicateRepresentativePath = initialDuplicateRepresentative!.Path;
            string initialDuplicateRepresentativeMd5 = initialDuplicateRepresentative.Md5;
            string initialDuplicateRepresentativeSha256 = initialDuplicateRepresentative.Sha256;

            List<string> hashWork = [];
            List<string> playlistWork = [];
            List<string> installedWork = [];
            library.OwnedChartHashIndexStoreWorkObserver = hashWork.Add;
            library.PlaylistLibraryResolveIndexStoreWorkObserver = playlistWork.Add;
            library.InstalledChartLookupStoreWorkObserver = installedWork.Add;
            int ownedCollectionPublicationCount = 0;
            library.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(BMSLibrary.CatalogRevision))
                {
                    ownedCollectionPublicationCount++;
                }
            };
            byte[][] destinationDuplicateBytes = [.. operations.Select(operation => File.ReadAllBytes(operation.DestinationDuplicate.Path))];
            void AssertRemainingDuplicateState(int completedOperations)
            {
                string[] expectedFolders = [.. operations.SelectMany((operation, index) =>
                    index < completedOperations ? new[] { operation.Destination } : new[] { operation.Source, operation.Destination })];
                string[] expectedPaths = [.. files.Take(backgroundCount).Select(file => file.Path),
                    .. operations.SelectMany((operation, index) => index < completedOperations
                        ? new[] { operation.DestinationDuplicate.Path, Path.Combine(operation.Destination, "unique.bms") }
                        : new[] { operation.Duplicate.Path, operation.Unique.Path, operation.DestinationDuplicate.Path })];
                // 操作後も残る1グループを実検索と再利用で確認する。空になったことへ読み替えない。
                for (int read = 0; read < 2; read++)
                {
                    library.SearchDuplicateChartGroups();
                    Assert.AreEqual(1, library.DuplicateChartGroups.Count);
                    CollectionAssert.AreEquivalent(expectedFolders, library.DuplicateChartGroups[0].Folders.ToArray());
                    Assert.AreEqual(6 - completedOperations, library.DuplicateChartGroups[0].ChartFiles.Count);
                    Assert.AreEqual(4 - completedOperations, library.DuplicateChartGroups[0].ChartFiles.Count(chart => chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart)));
                    CollectionAssert.AreEquivalent(expectedPaths, library.BmsCharts.Select(file => file.Path).ToArray());
                }
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                List<LR2SongDB.song> rows = [.. db.Table<LR2SongDB.song>()];
                Assert.AreEqual(backgroundCount + 6 - completedOperations, rows.Count);
                CollectionAssert.AreEquivalent(expectedPaths, rows.Select(row => row.path).ToArray());
                foreach (ChartFile background in files.Take(backgroundCount))
                {
                    Assert.AreEqual(background.Md5, rows.Single(row => row.path == background.Path).hash);
                }
                for (int index = 0; index < operations.Count; index++)
                {
                    CollectionAssert.AreEqual(destinationDuplicateBytes[index], File.ReadAllBytes(operations[index].DestinationDuplicate.Path));
                }
            }
            AssertRemainingDuplicateState(0);
            Assert.AreEqual(4, initialDuplicateCandidates.Length);
            string expectedDuplicateHash = duplicateHash ?? throw new AssertFailedException("固定入力に重複hashが必要です。");
            for (int operationIndex = 0; operationIndex < operations.Count; operationIndex++)
            {
                (string source, string destination, ChartFile duplicate, ChartFile unique, ChartFile destinationDuplicate) = operations[operationIndex];
                string sourceDuplicatePath = Path.Combine(source, "duplicate.bms");
                string sourceUniquePath = Path.Combine(source, "unique.bms");
                string destinationDuplicatePath = Path.Combine(destination, "duplicate.bms");
                string destinationUniquePath = Path.Combine(destination, "unique.bms");
                DuplicateMergeMaintenanceReceipt receipt = library.MergeChartDirectory(
                    source,
                    destination,
                    notices: new LibraryOperationNotices(),
                    operationId: operationIndex + 1);

                Assert.IsTrue(receipt.MergeApplied, receipt.SessionReceipt.PrimaryFailure?.ToString());
                Assert.AreEqual(1, receipt.SessionReceipt.ConfirmedChangeCount);
                Assert.AreEqual(1, receipt.SessionReceipt.CatalogChartPathChangeCount);
                Assert.AreEqual(1, receipt.SessionReceipt.CatalogChartRemovalCount);
                Assert.AreEqual(operationIndex + 1, ownedCollectionPublicationCount);
                Assert.IsFalse(Directory.Exists(source));
                Assert.IsTrue(File.Exists(destinationDuplicate.Path));
                Assert.IsTrue(File.Exists(destinationUniquePath));
                AssertRemainingDuplicateState(operationIndex + 1);

                // ここはSELECT専用の観測なので、writer接続を保持せずread-only入口を使う。
                using (LR2SongDBExtended verifyDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                {
                    string[] dbPaths = verifyDb.Table<LR2SongDB.song>().Select(row => row.path).ToArray();
                    Assert.IsFalse(dbPaths.Contains(sourceDuplicatePath, StringComparer.OrdinalIgnoreCase));
                    Assert.IsFalse(dbPaths.Contains(sourceUniquePath, StringComparer.OrdinalIgnoreCase));
                    Assert.IsTrue(dbPaths.Contains(destinationDuplicatePath, StringComparer.OrdinalIgnoreCase));
                    Assert.IsTrue(dbPaths.Contains(destinationUniquePath, StringComparer.OrdinalIgnoreCase));
                    foreach (ChartFile backgroundFile in files.Take(backgroundCount))
                    {
                        Assert.IsTrue(
                            dbPaths.Contains(backgroundFile.Path, StringComparer.OrdinalIgnoreCase),
                            "merge後も未対象のbackground rowを保持します。");
                    }
                }

                OwnedChartHashIndexVersionedSnapshot updatedHash = library.GetOwnedChartHashIndexSnapshot();
                OwnedChartHashIndexVersionedSnapshot cachedHash = library.GetOwnedChartHashIndexSnapshot();
                InstalledChartLookupIndexSnapshot updatedInstalled = library.CreateInstalledChartLookupSnapshotForDiagnostics();
                InstalledChartLookupIndexSnapshot cachedInstalled = library.CreateInstalledChartLookupSnapshotForDiagnostics();
                BMSLibrary.InstalledPrimaryHashWarmupResult updatedPrimary = library.WarmInstalledPrimaryHashLookup("two_warm_operations_after");
                PlaylistLibraryResolveIndexSnapshot updatedPlaylist = library.GetPlaylistLibraryResolveIndexSnapshot(
                    System.Threading.CancellationToken.None,
                    out bool updatedPlaylistCacheHit,
                    out int updatedPlaylistStaleRetries);
                PlaylistLibraryResolveIndexSnapshot cachedPlaylist = library.GetPlaylistLibraryResolveIndexSnapshot(
                    System.Threading.CancellationToken.None,
                    out bool cachedPlaylistCacheHit,
                    out int cachedPlaylistStaleRetries);

                Assert.AreSame(updatedHash, cachedHash);
                Assert.IsTrue(updatedHash.ContainsMd5(duplicateHash!));
                Assert.IsTrue(updatedHash.ContainsMd5(unique.Md5));
                Assert.IsTrue(updatedInstalled.ContainsPrimaryHash(unique.Md5));
                Assert.IsFalse(updatedInstalled
                    .GetDistinctDirectoriesByPrimaryHash(unique.Md5)
                    .Contains(source, StringComparer.OrdinalIgnoreCase));
                Assert.IsTrue(updatedInstalled
                    .GetDistinctDirectoriesByPrimaryHash(unique.Md5)
                    .Contains(destination, StringComparer.OrdinalIgnoreCase));
                Assert.AreSame(updatedInstalled, cachedInstalled);
                Assert.IsTrue(updatedPrimary.FullDirectoryLookupInitialized);
                Assert.AreEqual("cached", updatedPrimary.Status);
                Assert.IsTrue(updatedPlaylistCacheHit);
                Assert.AreEqual(0, updatedPlaylistStaleRetries);
                Assert.IsTrue(cachedPlaylistCacheHit);
                Assert.AreEqual(0, cachedPlaylistStaleRetries);
                Assert.AreSame(updatedPlaylist, cachedPlaylist);
                Assert.AreEqual(3 - operationIndex, updatedPlaylist.GetMd5Candidates(expectedDuplicateHash).Count);
                Assert.IsFalse(updatedPlaylist.ContainsCandidate(ChartFileKind.Bms, sourceDuplicatePath));
                Assert.IsTrue(updatedPlaylist.ContainsCandidate(
                    ChartFileKind.Bms,
                    Path.Combine(destination, "duplicate.bms")));
                Assert.IsFalse(updatedPlaylist.ContainsCandidate(ChartFileKind.Bms, sourceUniquePath));
                Assert.IsTrue(updatedPlaylist.ContainsCandidate(
                    ChartFileKind.Bms,
                    Path.Combine(destination, "unique.bms")));
                Assert.IsTrue(CapturePlaylistCandidateFacts(updatedPlaylist.GetMd5Candidates(unique.Md5))
                    .Any(candidate =>
                        candidate.Kind == ChartFileKind.Bms
                        && string.Equals(candidate.Path, destinationUniquePath, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(candidate.Md5, unique.Md5, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(candidate.Sha256, unique.Sha256, StringComparison.OrdinalIgnoreCase)));
                Assert.IsNotNull(initialPlaylist.ResolveChartForPlaylistHash(duplicateHash, null));
                Assert.AreEqual(
                    initialDuplicateRepresentativePath,
                    initialPlaylist.ResolveChartForPlaylistHash(duplicateHash!, null)!.Path);
                Assert.AreEqual(
                    initialDuplicateRepresentativeMd5,
                    initialPlaylist.ResolveChartForPlaylistHash(duplicateHash!, null)!.Md5);
                Assert.AreEqual(
                    initialDuplicateRepresentativeSha256,
                    initialPlaylist.ResolveChartForPlaylistHash(duplicateHash!, null)!.Sha256);
                CollectionAssert.AreEqual(
                    initialDuplicateCandidates,
                    CapturePlaylistCandidateFacts(initialPlaylist.GetMd5Candidates(duplicateHash!)));
                Assert.IsTrue(initialInstalled.GetDistinctDirectoriesByPrimaryHash(duplicateHash!).Count > 0);
            }

            Assert.AreEqual(
                0,
                hashWork.Count(operation => operation == "owned_hash_source_enumeration"),
                "warm merge後のowned hash getterがsource全体を再列挙しました。");
            Assert.AreEqual(
                0,
                playlistWork.Count(operation => operation == "playlist_resolve_source_enumeration" || operation == "playlist_resolve_full_root_enumeration"),
                "warm merge後のplaylist resolve getterがsource全体を再列挙しました。");
            Assert.IsTrue(
                installedWork.Count(operation => operation == "installed_primary_hash_count_update") <= 8,
                "warm merge後にinstalled lookupを全件再構築しました。");
            Assert.IsTrue(
                installedWork.Count(operation => operation == "installed_primary_hash_count_update") > 0,
                "実mergeのinstalled lookup差分更新を観測できませんでした。");
        });
    }

    private static string IncrementalHash(char value) => new(value, 32);

    private static ChartFile IncrementalFile(char hash, string directory, string name)
        => CreateFile(IncrementalHash(hash), Path.Combine(@"C:\BMS", directory, name));

    private static ChartFile IncrementalBmson(char hash, string directory, string name)
        => (ChartTestValues.Empty(ChartFileKind.Bmson) with { Token = new OwnedChartToken() }) with
        {
            Path = Path.Combine(@"C:\BMS", directory, name),
            RawTitle = "bmson " + name,
            Md5 = IncrementalHash(hash)
        };

    private static ChartFile CurrentChart(OwnedChartCollectionState state, string directory, string name)
    {
        string path = Path.Combine(@"C:\BMS", directory, name);
        OwnedChartCollectionView view = state.CreateCollectionView();
        return view.BmsCharts.Concat(view.BmsonCharts).Single(chart => chart.Path == path);
    }

    /// <summary>無関係な重複グループ二つと固有譜面を、全シナリオの背景として置きます。</summary>
    private static List<ChartFile> IncrementalBackground() =>
    [
        IncrementalFile('u', "U1", "u.bms"), IncrementalFile('u', "U2", "u.bms"),
        IncrementalFile('v', "V1", "v.bms"), IncrementalFile('v', "V2", "v.bms"), IncrementalFile('w', "V1", "sibling.bms"),
        IncrementalFile('y', "W", "w1.bms"), IncrementalFile('z', "W", "w2.bms"),
    ];

    /// <summary>基底から現在までに所属が変わったハッシュを、スナップショットの行だけから独立に求め、影響する前回グループを返します。</summary>
    private static HashSet<DuplicateGroup> FindAffectedPreviousGroups(
        OwnedDuplicateChartRowSnapshot baseline, OwnedDuplicateChartRowSnapshot current, IReadOnlyList<DuplicateGroup> previous)
    {
        static Dictionary<string, HashSet<(OwnedChartToken Token, string Path)>> Membership(OwnedDuplicateChartRowSnapshot snapshot)
        {
            var result = new Dictionary<string, HashSet<(OwnedChartToken, string)>>(StringComparer.OrdinalIgnoreCase);
            foreach (DuplicateChartRow row in snapshot.Rows)
            {
                if (string.IsNullOrWhiteSpace(row.LookupHash)) { continue; }
                if (!result.TryGetValue(row.LookupHash, out HashSet<(OwnedChartToken, string)>? set)) { result[row.LookupHash] = set = []; }
                set.Add((row.Chart.Token, row.Path));
            }
            return result;
        }
        Dictionary<string, HashSet<(OwnedChartToken Token, string Path)>> before = Membership(baseline);
        Dictionary<string, HashSet<(OwnedChartToken Token, string Path)>> after = Membership(current);
        var changed = before.Keys.Concat(after.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(hash => !before.TryGetValue(hash, out HashSet<(OwnedChartToken Token, string Path)>? b) || !after.TryGetValue(hash, out HashSet<(OwnedChartToken Token, string Path)>? a) || !b.SetEquals(a)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var directories = baseline.Rows.Concat(current.Rows)
            .Where(row => !string.IsNullOrWhiteSpace(row.LookupHash) && changed.Contains(row.LookupHash))
            .Select(row => row.DirectoryPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. previous.Where(group => group.Folders.Any(directories.Contains))];
    }

    /// <summary>差分の結果が全体解析の結果と、フォルダ・譜面の識別とパス・順序・重複警告の有無・並びで一致することを表明します。</summary>
    private static void AssertSameAsFullAnalysis(IReadOnlyList<DuplicateGroup> actual, DuplicateAnalysisResult full, ISet<DuplicateGroup> retained)
    {
        Assert.AreEqual(full.DuplicateGroups.Count, actual.Count, "グループ数");
        for (int i = 1; i < actual.Count; i++)
        {
            Assert.IsTrue(string.CompareOrdinal(actual[i - 1].Header, actual[i].Header) <= 0, "見出しの序数順");
        }
        List<DuplicateGroup> remaining = [.. full.DuplicateGroups];
        foreach (DuplicateGroup group in actual)
        {
            DuplicateGroup? expected = remaining.FirstOrDefault(candidate => candidate.Folders.SequenceEqual(group.Folders, StringComparer.Ordinal));
            Assert.IsNotNull(expected, "全体解析に無いフォルダ列のグループ: " + string.Join("|", group.Folders));
            remaining.Remove(expected);
            Assert.AreEqual(expected.ChartFiles.Count, group.ChartFiles.Count, "グループ内の譜面数");
            for (int i = 0; i < group.ChartFiles.Count; i++)
            {
                Assert.AreSame(expected.ChartFiles[i].Token, group.ChartFiles[i].Token, "譜面の識別と順序");
                Assert.AreEqual(expected.ChartFiles[i].Path, group.ChartFiles[i].Path, "譜面のパス");
                Assert.AreEqual(HasDuplicateWarning(expected.ChartFiles[i]), HasDuplicateWarning(group.ChartFiles[i]), "重複警告の有無: " + group.ChartFiles[i].Path);
            }
            if (!retained.Contains(group))
            {
                Assert.AreEqual(expected.Header, group.Header, "再判定したグループの見出し");
            }
        }
    }

    private static bool HasDuplicateWarning(ChartFile chart) => chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart);

    /// <summary>
    /// 保証：前回結果と基底からの差分解析は、同じ現在の所持集合の全体解析と同じグループ（フォルダ・譜面・順序・重複警告・並び）になり、
    /// 影響範囲外の前回グループは同じインスタンスを保ち、影響したグループは作り直す。現在値の警告の付与・解除の対象は全体解析後の警告集合へ収束する。
    /// 検出する誤り：分裂・結合・解消・存続・新規発生の取りこぼし、兄弟譜面だけの変更の見落とし、パス大小文字の変更の見落とし、
    /// 重複でなくなった兄弟譜面の古い警告の持込み、無関係なグループの作り直し。
    /// </summary>
    /// <remarks>基底は FromCharts、現在は本番と同じ増分操作（Upsert・Remove・パス変更・ハッシュ変更）で作り、正解は現在の捕捉の全体解析とする。</remarks>
    [TestMethod]
    [DataRow("split")]
    [DataRow("mergeByMove")]
    [DataRow("mergeByAdd")]
    [DataRow("resolve")]
    [DataRow("survive")]
    [DataRow("newGroup")]
    [DataRow("unchanged")]
    [DataRow("md5Change")]
    [DataRow("bmsonJoin")]
    [DataRow("siblingOnly")]
    [DataRow("pathCaseOnly")]
    [DataRow("retainedTitleOnly")]
    [DataRow("staleSiblingWarning")]
    public void IncrementalAnalysis_MatchesFullAnalysisAndKeepsUnaffectedGroups(string scenario)
    {
        List<ChartFile> charts = IncrementalBackground();
        Action<OwnedChartCollectionState> mutate;
        switch (scenario)
        {
            case "split":
                charts.AddRange([IncrementalFile('a', "A1", "1.bms"), IncrementalFile('a', "A2", "1.bms"), IncrementalFile('b', "A2", "2.bms"),
                    IncrementalFile('b', "A3", "1.bms"), IncrementalFile('c', "A3", "2.bms"), IncrementalFile('c', "A4", "1.bms")]);
                mutate = state => state.RemoveChartRequests([OwnedChartRemoveRequest.FromChart(CurrentChart(state, "A3", "1.bms"))]);
                break;
            case "mergeByMove":
                charts.AddRange([IncrementalFile('a', "B1", "1.bms"), IncrementalFile('a', "B2", "1.bms"), IncrementalFile('q', "B2", "2.bms"),
                    IncrementalFile('b', "C1", "1.bms"), IncrementalFile('b', "C2", "1.bms")]);
                mutate = state => state.ApplyPathChanges([new LibraryChartPathChange
                {
                    Chart = CurrentChart(state, "B2", "1.bms"),
                    OldPath = Path.Combine(@"C:\BMS", "B2", "1.bms"),
                    NewPath = Path.Combine(@"C:\BMS", "C1", "moved.bms")
                }]);
                break;
            case "mergeByAdd":
                charts.AddRange([IncrementalFile('a', "D1", "1.bms"), IncrementalFile('a', "D2", "1.bms"),
                    IncrementalFile('b', "E1", "1.bms"), IncrementalFile('b', "E2", "1.bms")]);
                mutate = state => state.UpsertCharts([IncrementalFile('b', "D1", "added.bms")]);
                break;
            case "resolve":
                charts.AddRange([IncrementalFile('a', "F1", "1.bms"), IncrementalFile('a', "F2", "1.bms")]);
                mutate = state => state.RemoveChartRequests([OwnedChartRemoveRequest.FromChart(CurrentChart(state, "F2", "1.bms"))]);
                break;
            case "survive":
                charts.AddRange([IncrementalFile('a', "G1", "1.bms"), IncrementalFile('a', "G2", "1.bms"), IncrementalFile('a', "G3", "1.bms")]);
                mutate = state => state.RemoveChartRequests([OwnedChartRemoveRequest.FromChart(CurrentChart(state, "G3", "1.bms"))]);
                break;
            case "newGroup":
                mutate = state => state.UpsertCharts([IncrementalFile('n', "N1", "1.bms"), IncrementalFile('n', "N2", "1.bms")]);
                break;
            case "unchanged":
                mutate = state => state.ApplyCurrentChartValue(CurrentChart(state, "W", "w1.bms") with { RawTitle = "changed title only" });
                break;
            case "md5Change":
                charts.AddRange([IncrementalFile('a', "M1", "1.bms"), IncrementalFile('a', "M2", "1.bms"), IncrementalFile('a', "M3", "1.bms")]);
                mutate = state =>
                {
                    ChartFile current = CurrentChart(state, "M2", "1.bms");
                    state.ApplyDigestChanges([new LibraryChartDigestChange(ChartFileKind.Bms, current.Path, current.Md5, current.Sha256, IncrementalHash('k'), current.Sha256)]);
                };
                break;
            case "bmsonJoin":
                charts.AddRange([IncrementalFile('a', "H1", "1.bms"), IncrementalFile('a', "H2", "1.bms")]);
                mutate = state => state.UpsertCharts([IncrementalBmson('a', "H3", "h.bmson")]);
                break;
            case "siblingOnly":
                charts.AddRange([IncrementalFile('a', "J1", "1.bms"), IncrementalFile('a', "J2", "1.bms")]);
                mutate = state => state.UpsertCharts([IncrementalFile('s', "J1", "sibling.bms")]);
                break;
            case "pathCaseOnly":
                charts.AddRange([IncrementalFile('a', "P1", "1.bms"), IncrementalFile('a', "P2", "1.bms")]);
                mutate = state => state.ApplyPathChanges([new LibraryChartPathChange
                {
                    Chart = CurrentChart(state, "P2", "1.bms"),
                    OldPath = Path.Combine(@"C:\BMS", "P2", "1.bms"),
                    NewPath = Path.Combine(@"C:\BMS", "p2", "1.bms")
                }]);
                break;
            case "retainedTitleOnly":
                charts.AddRange([IncrementalFile('a', "R1", "1.bms"), IncrementalFile('a', "R2", "1.bms"),
                    IncrementalFile('b', "S1", "1.bms"), IncrementalFile('b', "S2", "1.bms")]);
                mutate = state =>
                {
                    state.ApplyCurrentChartValue(CurrentChart(state, "R1", "1.bms") with { Title = "zzz changed after capture", RawTitle = "zzz changed after capture" });
                    state.RemoveChartRequests([OwnedChartRemoveRequest.FromChart(CurrentChart(state, "S2", "1.bms"))]);
                };
                break;
            case "staleSiblingWarning":
                charts.AddRange([IncrementalFile('a', "K1", "1.bms"), IncrementalFile('a', "K2", "1.bms"), IncrementalFile('a', "K3", "1.bms"),
                    IncrementalFile('s', "K1", "sibling.bms") with { Warnings = [ChartWarning.Create(ChartWarningKind.DuplicateChart)] }]);
                mutate = state => state.RemoveChartRequests([OwnedChartRemoveRequest.FromChart(CurrentChart(state, "K3", "1.bms"))]);
                break;
            default:
                throw new InvalidOperationException(scenario);
        }
        var service = new BmsLibraryDuplicateService();
        var state = OwnedChartCollectionState.FromCharts(charts);
        OwnedDuplicateChartRowSnapshot baseline = state.CreateDuplicateChartRowSnapshot();
        DuplicateAnalysisResult previous = service.Analyze(baseline);

        mutate(state);
        OwnedDuplicateChartRowSnapshot current = state.CreateDuplicateChartRowSnapshot();
        DuplicateAnalysisResult incremental = service.AnalyzeIncremental(baseline, previous.DuplicateGroups, current, state.CreateDuplicateRowsInDirectory);
        DuplicateAnalysisResult full = service.Analyze(current);

        HashSet<DuplicateGroup> affected = FindAffectedPreviousGroups(baseline, current, previous.DuplicateGroups);
        HashSet<DuplicateGroup> retained = [.. previous.DuplicateGroups.Where(group => !affected.Contains(group))];
        Assert.IsTrue(incremental.IsIncremental);
        AssertSameAsFullAnalysis(incremental.DuplicateGroups, full, retained);
        foreach (DuplicateGroup group in previous.DuplicateGroups)
        {
            Assert.AreEqual(retained.Contains(group), incremental.DuplicateGroups.Any(result => ReferenceEquals(result, group)),
                "影響範囲外の前回グループは同じインスタンスで維持し、影響したグループは作り直す: " + string.Join("|", group.Folders));
        }
        Assert.AreEqual(retained.Count, incremental.DuplicateGroups.Count(group => previous.DuplicateGroups.Contains(group)));

        // 現在値の警告は、前回の警告集合から付与・解除の対象を反映すると全体解析後の集合になる。
        HashSet<OwnedChartToken> tracked = [.. previous.DuplicateCharts.Where(chart => chart.Kind == ChartFileKind.Bms).Select(chart => chart.Token)];
        tracked.ExceptWith(incremental.WarningClearTokens);
        tracked.UnionWith(incremental.DuplicateCharts.Where(chart => chart.Kind == ChartFileKind.Bms).Select(chart => chart.Token));
        HashSet<OwnedChartToken> expectedWarned = [.. full.DuplicateCharts.Where(chart => chart.Kind == ChartFileKind.Bms).Select(chart => chart.Token)];
        // 解除対象は現在の所持集合に生存する識別だけが対象で、消滅した識別は追跡集合から除かれるだけでよい。
        Assert.IsTrue(tracked.SetEquals(expectedWarned), "警告の対象が全体解析後の集合へ収束しません。");
        Assert.IsFalse(incremental.WarningClearTokens.Any(token => incremental.DuplicateCharts.Any(chart => ReferenceEquals(chart.Token, token))), "付与と解除の対象が重なります。");
        if (scenario == "staleSiblingWarning")
        {
            DuplicateGroup group = incremental.DuplicateGroups.Single(candidate => candidate.Folders.Contains(Path.Combine(@"C:\BMS", "K1")));
            Assert.IsFalse(HasDuplicateWarning(group.ChartFiles.Single(chart => chart.Path.EndsWith("sibling.bms", StringComparison.Ordinal))), "重複でなくなった兄弟譜面の古い警告をグループへ持ち込みました。");
        }
        if (scenario == "unchanged")
        {
            Assert.AreEqual(0, incremental.ChangedHashCount);
            Assert.AreEqual(0, incremental.MaterializedChartCount);
        }
        if (scenario == "retainedTitleOnly")
        {
            DuplicateGroup keptGroup = previous.DuplicateGroups.Single(group => group.Folders.Contains(Path.Combine(@"C:\BMS", "R1")));
            Assert.IsTrue(incremental.DuplicateGroups.Contains(keptGroup), "題名だけが変わったグループを維持します。");
            Assert.AreNotEqual(full.DuplicateGroups.Single(group => group.Folders.Contains(Path.Combine(@"C:\BMS", "R1"))).Header, keptGroup.Header, "維持グループの見出しは捕捉時の値で、全体解析と異なることを許容します。");
        }
    }

    /// <summary>
    /// 保証：無関係な重複グループと固有譜面が大量にあっても、一件の変更の差分解析が具体化・取得するのは再判定の範囲のフォルダの譜面だけである。
    /// 検出する誤り：全体解析をしてから同値のグループを再利用する実装、全所持譜面の走査・具体化。
    /// </summary>
    [TestMethod]
    public void IncrementalAnalysis_WorkIsBoundedByRecheckRange()
    {
        List<ChartFile> charts = [];
        for (int i = 0; i < 1000; i++)
        {
            charts.Add(CreateFile(i.ToString("x32"), Path.Combine(@"C:\BMS", "Solo" + i, "s.bms")));
        }
        for (int i = 0; i < 100; i++)
        {
            string hash = (100000 + i).ToString("x32");
            charts.Add(CreateFile(hash, Path.Combine(@"C:\BMS", "Pair" + i + "a", "p.bms")));
            charts.Add(CreateFile(hash, Path.Combine(@"C:\BMS", "Pair" + i + "b", "p.bms")));
        }
        var service = new BmsLibraryDuplicateService();
        var state = OwnedChartCollectionState.FromCharts(charts);
        OwnedDuplicateChartRowSnapshot baseline = state.CreateDuplicateChartRowSnapshot();
        DuplicateAnalysisResult previous = service.Analyze(baseline);
        Assert.AreEqual(100, previous.DuplicateGroups.Count);
        Assert.AreEqual(200, previous.MaterializedChartCount, "全体解析は全グループの譜面を具体化する前提");

        state.RemoveChartRequests([OwnedChartRemoveRequest.FromChart(CurrentChart(state, "Pair50b", "p.bms"))]);
        OwnedDuplicateChartRowSnapshot current = state.CreateDuplicateChartRowSnapshot();
        DuplicateAnalysisResult incremental = service.AnalyzeIncremental(baseline, previous.DuplicateGroups, current, state.CreateDuplicateRowsInDirectory);

        Assert.AreEqual(1, incremental.ChangedHashCount);
        Assert.AreEqual(1, incremental.RecheckedPreviousGroupCount);
        Assert.IsTrue(incremental.RecheckedDirectoryCount <= 2, "再判定の範囲は変更したグループの二フォルダだけ: " + incremental.RecheckedDirectoryCount);
        Assert.IsTrue(incremental.FetchedRowCount <= 2, "取得した現在行は範囲のフォルダの譜面だけ: " + incremental.FetchedRowCount);
        Assert.IsTrue(incremental.MaterializedChartCount <= 2, "具体化した譜面は範囲のフォルダの譜面だけ: " + incremental.MaterializedChartCount);
        Assert.AreEqual(99, incremental.DuplicateGroups.Count);
        Assert.AreEqual(99, incremental.DuplicateGroups.Count(group => previous.DuplicateGroups.Contains(group)));
    }

    /// <summary>
    /// 保証：実ライブラリの再検索は、初回は全体解析、以後は前回結果からの差分解析で、統合・削除・BMSON置換のいずれで失効した後も、
    /// 全体解析と同じグループと現在値の警告集合になり、影響範囲外のグループと譜面の現在値は書き換えない。検索1で警告した影響外のグループを後で解消すると警告が外れる。
    /// BMSの所持集合を全置換すると全体解析へ戻り、すべて新しいインスタンスになり、未追跡の警告も解除する。
    /// 検出する誤り：差分解析が使われない経路、警告の追跡の取りこぼし、無関係な譜面の現在値の書換え、全置換後に古い基底を使う誤り。
    /// </summary>
    /// <remarks>実ファイル・SQLite・実ライブラリで統合・削除を行う。各段の正解は、再検索直前に捕捉した現在の所持集合の全体解析とし、経路は解析の観測口で判定する。</remarks>
    [TestMethod]
    public void SearchDuplicateChartGroups_ReSearchAfterLibraryChangesMatchesFullAnalysisAndRewritesOnlyChangedWarnings()
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string root = Path.Combine(Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException(), "Library");
            ChartFile[] charts =
            [
                LibraryResourceIndexTestSupport.CreateChart(Path.Combine(root, "A1"), "a.bms"),
                LibraryResourceIndexTestSupport.CreateChart(Path.Combine(root, "A2"), "a.bms"),
                LibraryResourceIndexTestSupport.CreateChart(Path.Combine(root, "A3"), "a.bms"),
                LibraryResourceIndexTestSupport.CreateChart(Path.Combine(root, "A1"), "sibling.bms"),
                LibraryResourceIndexTestSupport.CreateChart(Path.Combine(root, "B1"), "b.bms"),
                LibraryResourceIndexTestSupport.CreateChart(Path.Combine(root, "B2"), "b.bms"),
                LibraryResourceIndexTestSupport.CreateChart(Path.Combine(root, "U1"), "u.bms"),
                LibraryResourceIndexTestSupport.CreateChart(Path.Combine(root, "U2"), "u.bms"),
                LibraryResourceIndexTestSupport.CreateChart(Path.Combine(root, "W"), "solo.bms"),
            ];
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new InstallServiceComponentTestSupport.RealFileMutationService(),
                new RecordingDialogService(), new TestUiScheduler(() => null), settings: TestBmsFactory.CreateRootSettings([root]))
            { BmsCharts = charts };
            try
            {
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs(charts);
                LibraryResourceIndexTestSupport.GetOwner(library).Replace(LibraryResourceIndex.CreateFromScanResult(ChartDirectoryScanTestSupport.BuildFromRoots([root])));
                var analyses = new List<DuplicateAnalysisResult>();
                library.DuplicateAnalysisObserver = analyses.Add;
                var service = new BmsLibraryDuplicateService();
                CatalogOwnedCollectionOwner owner = OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(library);
                OwnedDuplicateChartRowSnapshot Capture() => owner.Collection.CreateDuplicateChartRowSnapshot();
                HashSet<OwnedChartToken> Warned() => [.. library.BmsCharts.Where(HasDuplicateWarning).Select(chart => chart.Token)];
                ChartFile Current(string directory, string name) => library.BmsCharts.Single(chart => chart.Path == Path.Combine(root, directory, name));

                // 再検索の前後で、全体解析との一致、経路、インスタンスの維持、影響外の現在値の不変を確かめる。
                void ReSearchAfter(string label, Action operation, bool expectIncremental, bool refsShared, params (string Directory, string Name)[] unrelated)
                {
                    OwnedDuplicateChartRowSnapshot baseline = Capture();
                    List<DuplicateGroup> previous = library.DuplicateChartGroups ?? throw new AssertFailedException(label + ": 前回の結果がありません。");
                    ChartFile[] unrelatedBefore = [.. unrelated.Select(item => Current(item.Directory, item.Name))];
                    operation();
                    Assert.IsNull(library.DuplicateChartGroups, label + ": 操作で結果が失効する前提");
                    int count = analyses.Count;
                    library.SearchDuplicateChartGroups();
                    Assert.AreEqual(count + 1, analyses.Count, label);
                    Assert.AreEqual(expectIncremental, analyses[^1].IsIncremental, label + ": 解析の経路");
                    if (expectIncremental)
                    {
                        // 差分経路は全重複ハッシュの列（全ハッシュの走査と整列）を生成しない。全体解析を呼ぶ前に観測する。
                        Assert.IsFalse(Capture().IsDuplicateBucketListMaterialized, label + ": 差分経路で全重複ハッシュの列を生成しました。");
                        // 警告の確定後の捕捉を基底にするため、捕捉を作り直していない操作では内容比較の対象が変化分に限られる。
                        if (refsShared) { Assert.IsTrue(analyses[^1].ContentComparedBucketCount <= analyses[^1].ChangedHashCount, label + ": 内容比較が変化分を超えました。 " + analyses[^1].ContentComparedBucketCount + " > " + analyses[^1].ChangedHashCount); }
                    }
                    OwnedDuplicateChartRowSnapshot current = Capture();
                    DuplicateAnalysisResult full = service.Analyze(current);
                    HashSet<DuplicateGroup> retained = expectIncremental
                        ? [.. previous.Except(FindAffectedPreviousGroups(baseline, current, previous))] : [];
                    AssertSameAsFullAnalysis(library.DuplicateChartGroups!, full, retained);
                    foreach (DuplicateGroup group in previous)
                    {
                        Assert.AreEqual(retained.Contains(group), library.DuplicateChartGroups!.Contains(group), label + ": グループのインスタンス維持 " + string.Join("|", group.Folders));
                    }
                    Assert.IsTrue(Warned().SetEquals(full.DuplicateCharts.Where(chart => chart.Kind == ChartFileKind.Bms).Select(chart => chart.Token)), label + ": 現在値の警告の集合");
                    for (int i = 0; i < unrelated.Length; i++)
                    {
                        Assert.AreSame(unrelatedBefore[i], Current(unrelated[i].Directory, unrelated[i].Name), label + ": 影響外の現在値を書き換えました。");
                    }
                }

                library.SearchDuplicateChartGroups();
                Assert.IsFalse(analyses.Single().IsIncremental, "初回は全体解析");
                Assert.IsTrue(Warned().SetEquals(service.Analyze(Capture()).DuplicateCharts.Where(chart => chart.Kind == ChartFileKind.Bms).Select(chart => chart.Token)));
                Assert.IsTrue(HasDuplicateWarning(Current("U1", "u.bms")), "検索1でUのグループへ警告を付ける");
                Assert.IsFalse(HasDuplicateWarning(Current("A1", "sibling.bms")), "重複でない兄弟譜面に警告を付けない");

                ReSearchAfter("統合でBのグループを解消", () =>
                    Assert.IsTrue(library.MergeChartDirectory(Path.Combine(root, "B1"), Path.Combine(root, "B2"), 1, new LibraryOperationNotices()).MergeApplied),
                    true, true, ("U1", "u.bms"), ("A1", "a.bms"), ("A1", "sibling.bms"));

                ReSearchAfter("削除でAのグループが三フォルダから二フォルダへ存続", () =>
                    library.RemoveLibraryCharts(library.PrepareLibraryChartRemoval([LibraryChartRef.FromChartFile(Current("A3", "a.bms"))]), false, [], new LibraryOperationNotices()),
                    true, true, ("U1", "u.bms"));

                ChartFile bmson = ChartTestValues.Empty(ChartFileKind.Bmson) with
                {
                    Token = new OwnedChartToken(),
                    Path = Path.Combine(root, "A9", "a9.bmson"),
                    RawTitle = "a9",
                    Md5 = Current("A1", "a.bms").Md5
                };
                ReSearchAfter("BMSONの置換でAのグループへ加入", () => library.BmsonCharts = [bmson], true, false, ("U1", "u.bms"));

                // 検索1で警告し、その後の検索で影響外だったUのグループを解消すると、追跡した警告が外れる。
                ReSearchAfter("統合でUのグループを解消し追跡した警告を外す", () =>
                    Assert.IsTrue(library.MergeChartDirectory(Path.Combine(root, "U1"), Path.Combine(root, "U2"), 2, new LibraryOperationNotices()).MergeApplied),
                    true, true, ("A1", "a.bms"));

                // 公開setterでの外部設定は基底を捨て、その後に失効した再検索は全体解析へ戻る（失効にはBMSONの置換を使う）。
                ReSearchAfter("結果の外部設定後", () =>
                {
                    library.DuplicateChartGroups = [new DuplicateGroup([], [@"C:\external"])];
                    library.BmsonCharts = [];
                }, false, false);

                // BMSの所持集合の全置換は全体解析へ戻し、すべて新しいインスタンスになり、未追跡の古い警告も解除する。
                ChartFile stale = IncrementalFile('q', "Z3", "stale.bms") with { Warnings = [ChartWarning.Create(ChartWarningKind.DuplicateChart)] };
                ReSearchAfter("BMSの全置換", () => library.BmsCharts = [IncrementalFile('p', "Z1", "1.bms"), IncrementalFile('p', "Z2", "1.bms"), stale], false, false);
                Assert.IsFalse(HasDuplicateWarning(library.BmsCharts.Single(chart => chart.Path == stale.Path)), "未追跡の古い警告を全体解除します。");
            }
            finally { library.RequestShutdown("duplicate-research"); }
        });
    }

    private static ChartFile CreateParsedFile(string path)
    {
        ChartFile parsed = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
        return CreateFile(parsed.Md5, path, parsed.Sha256);
    }

    private static (ChartFileKind Kind, string Path, string Md5, string Sha256)[] CapturePlaylistCandidateFacts(
        IEnumerable<LibraryChartRef> candidates)
    {
        return [.. (candidates ?? [])
            .Where(candidate => candidate != null)
            .Select(candidate => (candidate.Kind, candidate.Path, candidate.Md5, candidate.Sha256))];
    }

}
