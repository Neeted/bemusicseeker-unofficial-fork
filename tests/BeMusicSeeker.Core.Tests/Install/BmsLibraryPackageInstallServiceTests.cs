using System.Diagnostics;
using System.Reflection;
using System.Xml.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using Microsoft.VisualBasic.FileIO;
using static BeMusicSeeker.TestSupport.Components.InstallServiceComponentTestSupport;
using static BeMusicSeeker.TestSupport.Components.PackageInstallFailureTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class BmsLibraryPackageInstallServiceTests
{
    /// <summary>確定後の実走査rootだけを使い、自身/祖先配下の保留を解除します。登録済みでも追加出力・ROOT出力は保持し、登録一覧や利用者一覧の誤使用を検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReevaluatePendingPackages_UsesActualScanRootsAndPreservesSource(bool ancestor)
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb((database, root) =>
        {
            string normal = Directory.CreateDirectory(Path.Combine(root, "Songs")).FullName;
            string source = ancestor ? Directory.CreateDirectory(Path.Combine(normal, "Child")).FullName : normal;
            string additional = Directory.CreateDirectory(Path.Combine(root, "Additional")).FullName;
            string rootOutput = Directory.CreateDirectory(Path.Combine(root, "RootOutput")).FullName;
            string unrelated = Directory.CreateDirectory(Path.Combine(root, "Unrelated")).FullName;
            Settings settings = TestBmsFactory.CreateRootSettings([normal]);
            settings.OperationModeLR2DB = true;
            settings.LR2RootPath = Path.Combine(root, "LR2");
            settings.LR2ConfigXmlPath = TestLr2ConfigFactory.CreateLr2Config(settings.LR2RootPath, normal, additional, rootOutput).ConfigFilePath;
            settings.LR2CustomFolderOutputBaseDir = normal;
            settings.LR2CustomFolderAdditionalOutputBaseDirs = CustomFolderOutputBaseRegistry.SerializeBaseDirectories([additional]);
            settings.LR2CustomFolderOutputBaseDirRootType = rootOutput;
            ChartPackage[] packages = new[] { source, additional, rootOutput, unrelated }.Select(directory =>
            {
                string path = CreateBmsFile(directory, "chart.bms", "#TITLE " + Path.GetFileName(directory));
                ChartPackage package = ChartPackageTestExtensions.CreatePackage([BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path))]);
                package.path = directory;
                return package;
            }).ToArray();
            var library = new TestBmsLibrary(databaseScope, database, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: settings)
            { BmsCharts = [], BmsonCharts = [], ChartPackagesPending = CreatePackageCollection(packages) };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), database).EnsureLibraryStartupSchema();
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, database, db =>
            { foreach (ChartPackage package in packages) { db.InsertOrReplace(package, typeof(LR2SongDBExtended.install)); } });
            try
            {
                Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable lease));
                Action publication;
                using (lease)
                using (LibraryFileMutationCapability capability = library.OperationAdmission.CreateMutationCapability(lease))
                { library.ReevaluatePendingPackagesForSearchRoots(capability, out publication); }
                publication();
                string[] expected = [additional, rootOutput, unrelated];
                CollectionAssert.AreEqual(expected, library.ChartPackagesPending.Select(package => package.path).ToArray());
                foreach (ChartPackage package in packages) { Assert.IsTrue(File.Exists(package.ChartEntries.Single().Chart.Path)); }
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), database).OpenSongDbReadOnly();
                CollectionAssert.AreEquivalent(expected, db.Table<LR2SongDBExtended.install>().Select(row => row.path).ToArray());
            }
            finally { library.RequestShutdown("pending-root-reevaluation-test"); }
        });
    }

    /// <summary>通常導入の成功先と既存所有祖先を一世代へ揃え、子の新資源を親から参照する次の差分の実推定まで成立させます。無関係な兄弟のEntryを置き換えません。</summary>
    [TestMethod]
    public void InstallPendingPackages_UpdatesAncestorResourcesForNextEstimate()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb((database, root) =>
        {
            string parent = Path.Combine(root, "Parent"), child = Path.Combine(parent, "Child"), sibling = Path.Combine(root, "Sibling");
            ChartFile parentChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(CreateBmsFile(parent, "parent.bms", "#TITLE Song")));
            ChartFile childChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(CreateBmsFile(child, "child.bms", "#TITLE Child")));
            ChartFile siblingChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(CreateBmsFile(sibling, "sibling.bms", "#TITLE Other")));
            File.WriteAllText(Path.Combine(sibling, "keep.wav"), "unchanged");
            string source = Path.Combine(root, "Pending");
            string sourceChart = CreateBmsFile(source, "new.bms", "#TITLE New\n#BPM 120\n#WAV01 new.wav\n#00111:01");
            File.WriteAllText(Path.Combine(source, "new.wav"), "new audio");
            ChartPackage package = ChartPackageTestExtensions.CreatePackage(ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceChart)), child));
            package.path = source;
            Settings settings = TestBmsFactory.CreateRootSettings([parent, sibling]);
            var library = new TestBmsLibrary(databaseScope, database, null, null, new RealFileMutationService(), new RecordingDialogService(),
                new TestUiScheduler(() => null), settings: settings)
            { BmsCharts = [parentChart, childChart, siblingChart], BmsonCharts = [], ChartPackagesPending = CreatePackageCollection([package]) };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), database).EnsureLibraryStartupSchema();
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, database, db =>
            {
                foreach (ChartFile chart in library.BmsCharts) { db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(chart), typeof(LR2SongDB.song)); }
                db.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
            });
            Assert.IsTrue(ChartDirectoryScanBuilder.TryBuildFromRoots([parent, sibling], out ChartScanResult initial, out _));
            LibraryResourceIndexOwner owner = LibraryResourceIndexTestSupport.GetOwner(library);
            owner.Replace(LibraryResourceIndex.CreateFromScanResult(initial));
            LibraryResourceIndexSnapshot before = owner.CaptureSnapshot();
            DirectoryResourceLookupCache.Entry siblingBefore = before.DirectoryLookupCache.GetEntryOrNull(sibling);
            try
            {
                PendingInstallBatchResult installed = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], new LibraryOperationNotices());
                Assert.IsTrue(installed.SessionReceipt.DurableCommit, installed.SessionReceipt.PrimaryFailure?.ToString());
                Assert.IsFalse(installed.SessionReceipt.HasRequiredFailure, installed.SessionReceipt.PrimaryFailure?.ToString());
                LibraryResourceIndexSnapshot after = owner.CaptureSnapshot();
                Assert.AreEqual(before.Generation + 1, after.Generation);
                LibraryResourceIndexTestSupport.AssertEntry(after.DirectoryLookupCache, parent, ["Child/new"], [], [], [], [], []);
                LibraryResourceIndexTestSupport.AssertEntry(after.DirectoryLookupCache, child, ["new"], [], [], ["new"], [], []);
                Assert.AreSame(siblingBefore, after.DirectoryLookupCache.GetEntryOrNull(sibling));
                CollectionAssert.AreEquivalent(new[] { parent }, after.DirectoryLookupCache.GetDirectoriesByAudioRelativeHash(LibraryResourceIndexTestSupport.ResourceHash("Child/new")).ToArray());
                CollectionAssert.AreEquivalent(new[] { child }, after.DirectoryLookupCache.GetDirectoriesByAudioRelativeHash(LibraryResourceIndexTestSupport.ResourceHash("new")).ToArray());
                string diffPath = CreateBmsFile(Path.Combine(root, "Diff"), "diff.bms", "#TITLE Song\n#BPM 120\n#WAV01 Child/new.wav\n#00111:01");
                ChartPackage diff = ChartPackageTestExtensions.CreatePackage([BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(diffPath))]);
                diff.path = Path.GetDirectoryName(diffPath) ?? throw new InvalidOperationException();
                library.ChartPackagesPending = CreatePackageCollection([diff]);
                BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, database, db => db.InsertOrReplace(diff, typeof(LR2SongDBExtended.install)));
                library.SearchEstimatedInstallationDirectory(diff);
                CollectionAssert.Contains(diff.ChartEntries.Single().Chart.InstallDestinationSuggestions.ToArray(), parent);
            }
            finally { library.RequestShutdown("ancestor-install-test"); }
        });
    }

    /// <summary>明示DSTの改名・削除を物理処理前に拒否し、元bytes・package・未確定DBを保持して再選択後の実導入を許可します。自動命名と通常file衝突は既存ケースへ分担します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MovePackageFilesWithReceipt_MissingExplicitDestinationRetainsSourceAndAllowsReselection(bool rename)
    {
        WithTemporaryDirectory(root =>
        {
            string source = CreateBmsFile(Path.Combine(root, "Source"), "chart.bms", "#TITLE Source");
            string destination = Directory.CreateDirectory(Path.Combine(root, "Destination")).FullName;
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(source))]);
            package.path = source;
            byte[] bytes = File.ReadAllBytes(source);
            if (rename) { Directory.Move(destination, destination + "-renamed"); } else { Directory.Delete(destination); }
            int commits = 0;
            FileDbMutationReceipt Move(string target) => new BmsLibraryPackageInstallService().MovePackageFilesWithReceipt(package, target,
                new BmsLibraryOptionsSnapshot(), (_, _) => throw new AssertFailedException("明示DSTは自動命名しません。"),
                exception => exception.Message, new RealFileMutationService(), new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly), new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                _ => { }, _ => { commits++; return FileDbMutationCommitResult.Durable(); }, PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                showMessageBoxOnInstallFail: false);
            FileDbMutationReceipt refused = Move(destination);
            Assert.IsFalse(refused.DurableCommit); Assert.IsInstanceOfType<DirectoryNotFoundException>(refused.Failure);
            StringAssert.Contains(refused.Failure.Message, Resources.Error_InstallDestinationMissing);
            Assert.AreEqual(0, commits); Assert.IsFalse(Directory.Exists(destination));
            Assert.AreEqual(source, package.ChartEntries.Single().Chart.Path);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(source));
            string next = rename ? destination + "-renamed" : Directory.CreateDirectory(destination + "-selected").FullName;
            FileDbMutationReceipt installed = Move(next);
            Assert.IsTrue(installed.DurableCommit, installed.Failure?.ToString()); Assert.AreEqual(1, commits);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(next, "chart.bms")));
        });
    }

    /// <summary>保留の実推定先導入も消失DSTを作り直さず、元bytes・DB・保留を維持し、再選択した先で成功します。</summary>
    [TestMethod]
    public void InstallPendingPackages_MissingDestinationPreservesPendingAndDatabase()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb((database, root) =>
        {
            string source = CreateBmsFile(Path.Combine(root, "Source"), "chart.bms", "#TITLE Pending");
            string destination = Directory.CreateDirectory(Path.Combine(root, "Destination")).FullName;
            ChartPackage package = ChartPackageTestExtensions.CreatePackage(ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(source)), destination));
            package.path = source;
            byte[] bytes = File.ReadAllBytes(source);
            var library = new TestBmsLibrary(databaseScope, database, null, null, new RealFileMutationService(), new RecordingDialogService(), new TestUiScheduler(() => null))
            { BmsCharts = [], BmsonCharts = [], ChartPackagesPending = CreatePackageCollection([package]) };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), database).EnsureLibraryStartupSchema();
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, database, db => db.InsertOrReplace(package, typeof(LR2SongDBExtended.install)));
            Directory.Move(destination, destination + "-renamed");
            try
            {
                PendingInstallBatchResult refused = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], new LibraryOperationNotices());
                Assert.IsFalse(refused.SessionReceipt.DurableCommit);
                Assert.AreEqual(1, library.ChartPackagesPending.Count); Assert.AreEqual(0, library.BmsCharts.Count);
                Assert.IsFalse(Directory.Exists(destination)); CollectionAssert.AreEqual(bytes, File.ReadAllBytes(source));
                using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), database).OpenSongDbReadOnly())
                { Assert.AreEqual(1, db.Table<LR2SongDBExtended.install>().Count()); Assert.AreEqual(0, db.Table<LR2SongDB.song>().Count()); }
                // 再選択は既存の譜面所有directory条件を使います。新位置の明示再読込み後の所持入力を準備します。
                ChartFile known = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(CreateBmsFile(destination + "-renamed", "known.bms", "#TITLE Known")));
                library.BmsCharts = [known];
                BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, database, db => db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(known), typeof(LR2SongDB.song)));
                Assert.IsTrue(library.SetPendingInstallDestination(package.ChartEntries.Single(), destination + "-renamed", false, new LibraryOperationNotices()));
                PendingInstallBatchResult accepted = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], new LibraryOperationNotices());
                Assert.IsTrue(accepted.SessionReceipt.DurableCommit, accepted.SessionReceipt.PrimaryFailure?.ToString());
                Assert.AreEqual(0, library.ChartPackagesPending.Count);
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(destination + "-renamed", "chart.bms")));
            }
            finally { library.RequestShutdown("missing-pending-destination-test"); }
        });
    }

    /// <summary>同じパッケージの一兄弟に採用画像の親参照があれば、音声0/0と設定OFFでも全体を保留し、別パッケージの即時導入資格を妨げません。</summary>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_ParentReferenceHoldsWholePackageWithoutAffectingOtherPackages()
    {
        WithTemporaryDirectory(root =>
        {
            string restricted = Path.Combine(root, "restricted"), allowed = Path.Combine(root, "allowed");
            Directory.CreateDirectory(restricted);
            Directory.CreateDirectory(allowed);
            File.WriteAllText(Path.Combine(restricted, "a.bms"), "#TITLE Good sibling\n#WAV01 sound.wav\n#00111:01\n");
            File.WriteAllText(Path.Combine(restricted, "b.bms"), "#TITLE Parent image\n#BMP01 ../cover.png\n#00104:01\n");
            File.WriteAllText(Path.Combine(allowed, "a.bms"), "#TITLE Allowed\n#WAV01 sound.wav\n#00111:01\n");
            File.WriteAllBytes(Path.Combine(restricted, "sound.wav"), []);
            File.WriteAllBytes(Path.Combine(allowed, "sound.wav"), []);
            foreach (bool strict in new[] { false, true })
            {
                AutoInstallWorkflowResult result = new BmsLibraryPackageInstallService().PrepareAutoInstallWorkflow([restricted, allowed], [], [], _ => false,
                    requireCompleteUsedResourcesForAutoInstall: strict);
                Assert.AreEqual(restricted, result.PendingPackagesToAdd.Single().path);
                Assert.AreEqual(allowed, result.AutoInstallCandidates.Single().path);
                ChartPackage pending = result.PendingPackagesToAdd.Single();
                Assert.AreEqual(2, pending.ChartEntries.Count);
                Assert.IsTrue(pending.ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path) == "b.bms").Chart.Warnings.Any(w => w.Kind == ChartWarningKind.UnsupportedResourcePath));
                Assert.IsFalse(pending.ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path) == "a.bms").Chart.Warnings.Any(w => w.Kind == ChartWarningKind.UnsupportedResourcePath));
            }
        });
    }

    /// <summary>実pathからのパッケージ読取りでUTF-8 BOM直後のTITLE・作者・判定名を共通値へ渡し、入口でCP932値を残す誤りを検出する。</summary>
    /// <remarks>条件網羅と資源・hashの保証はsnapshot系列へ分担し、この代表はWindowや導入DBを準備せず読取り接続だけを確認する。</remarks>
    [TestMethod]
    public void PackageChartEntry_FromPathReadsUtf8BomMetadata()
    {
        WithTemporaryDirectory(root =>
        {
            string path = Path.Combine(root, "utf8-bom.bms");
            File.WriteAllText(path, "#TITLE 導入する曲\r\n#ARTIST 導入作者\r\n", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var entry = PackageChartEntry.FromPath(path);

            Assert.IsNotNull(entry);
            Assert.AreEqual("導入する曲", entry.Chart.RawTitle);
            Assert.AreEqual("導入作者", entry.Chart.RawArtist);
            Assert.AreEqual("utf-8", entry.Chart.EncodingName);
        });
    }

    /// <summary>親フォルダと音源付き配下譜面を両入力順で渡し、直下譜面は一回だけ導入します。子階層譜面を含む親は既存規則で一件保留し、子だけの導入による実体欠落を防ぎます。</summary>
    /// <remarks>実取り込み入口から発見・物理配置・SQLite確定まで接続し、単独BMSONと隣接資源の受理条件は既存の発見テストに分担します。</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void InstallChartPackagesAuto_OverlappingDirectoryAndChartInputsInstallOnceWithoutStalePending(bool nested, bool chartFirst)
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDbPath, root) =>
        {
            string installRoot = Path.Combine(root, "Library");
            Directory.CreateDirectory(installRoot);
            string source = Path.Combine(root, "Song");
            string sourceChart = CreateBmsFile(source, "Song.bms", BmsLibraryInitializationTestSupport.CreateValidBmsText("Song"));
            byte[] chartBytes = File.ReadAllBytes(sourceChart);
            byte[] audioBytes = [1, 2, 3];
            File.WriteAllBytes(Path.Combine(source, "sound.wav"), audioBytes);
            string selectedChart = sourceChart;
            string childDirectory = Path.Combine(source, "Child");
            byte[] childBytes = [];
            if (nested)
            {
                selectedChart = CreateBmsFile(childDirectory, "child.bms",
                    BmsLibraryInitializationTestSupport.CreateValidBmsText("Song").Replace("sound.wav", "child.wav") + "#GENRE Child\n");
                childBytes = File.ReadAllBytes(selectedChart);
                File.WriteAllBytes(Path.Combine(childDirectory, "child.wav"), audioBytes);
            }
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new RealFileMutationService(),
                new RecordingDialogService(), new TestUiScheduler(() => null), () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installRoot,
                    FolderNameFormat = "%TITLE%",
                    KeepInstallablePackagesPending = false
                }, settings: TestBmsFactory.CreateRootSettings([installRoot]))
            {
                BmsCharts = [],
                BmsonCharts = [],

                ChartPackagesPending = CreatePackageCollection([]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            try
            {
                string[] inputs = chartFirst ? [selectedChart, source] : [source, selectedChart];
                PackageInstallCommandResult result = library.InstallChartPackagesAutoWithProgressAsync(inputs,
                    CancellationToken.None, new RecordingPackageInstallProgressWriter(), new LibraryOperationNotices()).GetAwaiter().GetResult();

                Assert.IsTrue(result.HasDurableCommit);
                Assert.IsFalse(result.HasRequiredFailure);
                Assert.AreEqual(nested ? 0 : 1, result.RegisteredPackages.Count);
                Assert.AreEqual(nested ? 0 : 1, library.ChartPackagesInstalled.Count);
                string destination = Path.Combine(installRoot, "Song");
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                if (nested)
                {
                    CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(sourceChart));
                    CollectionAssert.AreEqual(childBytes, File.ReadAllBytes(selectedChart));
                    CollectionAssert.AreEqual(audioBytes, File.ReadAllBytes(Path.Combine(source, "sound.wav")));
                    CollectionAssert.AreEqual(audioBytes, File.ReadAllBytes(Path.Combine(childDirectory, "child.wav")));
                    Assert.IsFalse(Directory.Exists(destination));
                    Assert.AreEqual(0, library.BmsCharts.Count);
                    Assert.AreEqual(0, db.Table<LR2SongDB.song>().Count());
                    ChartPackage pending = library.ChartPackagesPending.Single();
                    Assert.AreEqual(source, pending.path);
                    CollectionAssert.AreEquivalent(new[] { sourceChart, selectedChart }, pending.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
                    Assert.AreEqual(source, db.Table<LR2SongDBExtended.install>().Single().path);
                }
                else
                {
                    string destinationChart = Path.Combine(destination, "Song.bms");
                    CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(destinationChart));
                    CollectionAssert.AreEqual(audioBytes, File.ReadAllBytes(Path.Combine(destination, "sound.wav")));
                    Assert.IsFalse(Directory.Exists(source));
                    Assert.AreEqual(0, library.ChartPackagesPending.Count);
                    Assert.AreEqual(destinationChart, library.BmsCharts.Single().Path);
                    Assert.AreEqual(destinationChart, library.ChartPackagesInstalled.Single().ChartEntries.Single().Chart.Path);
                    Assert.AreEqual(destinationChart, db.Table<LR2SongDB.song>().Single().path);
                    Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
                }
            }
            finally { library.RequestShutdown("overlapping-package-input-test"); }
        });
    }

    /// <summary>
    /// 導入先の既存直下txt、後続パッケージが初めて配置するtxt、直下なしで子だけにtxtがある条件で、
    /// 入力Txtに依存せずDB・所持正本・導入済み項目が実配置に一致し、直後のLR2差分読込みで再解析しないことを保証します。
    /// </summary>
    /// <remarks>ケース専用の実FS・SQLite・固定設定を使い、一操作一回の保存反映とfile_diffへの実接続を確認します。</remarks>
    [TestMethod]
    [DataRow(0, true, false, 1)]
    [DataRow(0, false, true, 1)]
    [DataRow(1, false, false, 0)]
    public void EstimatedInstall_TextFlagMatchesFinalPlacementWithoutImmediateFileDiffReparse(
        int inputTxt, bool existingDirectText, bool laterPackageText, int expectedTxt)
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDbPath, root) =>
        {
            string destination = Path.Combine(root, "installed");
            Directory.CreateDirectory(destination);
            if (existingDirectText)
            {
                File.WriteAllText(Path.Combine(destination, "existing.txt"), "existing text");
            }
            string childDirectory = Path.Combine(destination, "child");
            Directory.CreateDirectory(childDirectory);
            File.WriteAllText(Path.Combine(childDirectory, "child-only.txt"), "child text");

            var packages = new List<ChartPackage>();
            var installedPaths = new List<string>();
            for (int index = 0; index < (laterPackageText ? 2 : 1); index++)
            {
                string source = Path.Combine(root, "pending-" + index);
                string name = "chart-" + index + ".bms";
                string sourcePath = CreateBmsFile(source, name,
                    BmsLibraryInitializationTestSupport.CreateValidBmsText("Text flag " + index));
                ChartFileSnapshot snapshot = ChartFileContentReader.ReadSnapshot(sourcePath);
                ChartFile chart = BmsChartFileParser.ParseSnapshot(snapshot) with
                {
                    Txt = inputTxt,
                    Date = Lr2SongRowEnricher.ToLr2UnixSeconds(snapshot.LastWriteTimeUtc)
                };
                if (laterPackageText && index == 1)
                {
                    File.WriteAllText(Path.Combine(source, "bundled.txt"), "bundled text");
                }
                ChartPackage package = ChartPackageTestExtensions.CreatePackage(
                    ChartPackageTestExtensions.CreateEntryWithInstallDestination(chart, destination));
                package.path = source;
                package.delete_parent = false;
                packages.Add(package);
                installedPaths.Add(Path.Combine(destination, name));
            }
            var options = new BmsLibraryOptionsSnapshot
            {
                OperationModeLR2DB = false,
                BMSInstallDir = destination,
                FolderNameFormat = "%TITLE%",
                DeletePendingPackageSourceAfterInstall = false,
                EnableSmartComponentOverwrite = false,
                KeepSmartOverwriteProtectedFilesByRenaming = false
            };
            string existingPath = CreateBmsFile(destination, "existing.bms",
                BmsLibraryInitializationTestSupport.CreateValidBmsText("Existing text owner"));
            ChartFileSnapshot existingSnapshot = ChartFileContentReader.ReadSnapshot(existingPath);
            ChartFile existing = BmsChartFileParser.ParseSnapshot(existingSnapshot) with
            {
                Txt = existingDirectText ? 1 : 0,
                Date = Lr2SongRowEnricher.ToLr2UnixSeconds(existingSnapshot.LastWriteTimeUtc),
                Favorite = 7,
                Tag = "保持する利用者列"
            };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null,
                new RealFileMutationService(), new RecordingDialogService(), new TestUiScheduler(() => null),
                () => options)
            {
                BmsCharts = [existing],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection(packages),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            existing = library.BmsCharts.Single();
            var firstMembership = ChartPackage.FromChartEntries([PackageChartEntry.FromChart(existing)]);
            var secondMembership = ChartPackage.FromChartEntries([PackageChartEntry.FromChart(existing)]);
            library.ChartPackagesInstalled = CreatePackageCollection([firstMembership, secondMembership]);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath,
                db => db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(existing), typeof(LR2SongDB.song)));

            PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(packages, new LibraryOperationNotices());

            Assert.IsTrue(result.HasDurableCommit);
            Assert.IsFalse(result.SessionReceipt.HasRequiredFailure);
            Assert.AreEqual(0, result.FailedPackages.Count);
            Assert.AreEqual(1, result.SessionReceipt.ApplyCounts.InstalledTargetApplyCount);
            Assert.AreEqual(packages.Count + 1, library.BmsCharts.Count);
            Assert.AreEqual(packages.Count + 2, library.ChartPackagesInstalled.SelectMany(package => package.ChartEntries).Count());
            Assert.AreEqual(existingDirectText || laterPackageText,
                Directory.EnumerateFiles(destination, "*.txt", System.IO.SearchOption.TopDirectoryOnly).Any());
            using (LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                foreach (string path in installedPaths)
                {
                    Assert.IsTrue(File.Exists(path));
                    Assert.AreEqual(expectedTxt, verifySongDb.ExecuteScalar<int>("SELECT txt FROM song WHERE path = ?;", path), path);
                    Assert.AreEqual(expectedTxt, library.BmsCharts.Single(chart => chart.Path == path).Txt, path);
                    Assert.AreEqual(expectedTxt, library.ChartPackagesInstalled.SelectMany(package => package.ChartEntries)
                        .Single(entry => entry.Chart.Path == path).Chart.Txt, path);
                }
            }

            ChartFile currentExisting = library.BmsCharts.Single(chart => chart.Path == existingPath);
            Assert.AreSame(existing.Token, currentExisting.Token);
            Assert.AreEqual(expectedTxt, currentExisting.Txt);
            Assert.AreEqual(7, currentExisting.Favorite);
            Assert.AreEqual("保持する利用者列", currentExisting.Tag);
            foreach (ChartPackage membership in new[] { firstMembership, secondMembership })
            {
                Assert.AreSame(existing.Token, membership.ChartEntries.Single().Chart.Token);
                Assert.AreEqual(expectedTxt, membership.ChartEntries.Single().Chart.Txt);
            }
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(expectedTxt, verify.ExecuteScalar<int>("SELECT txt FROM song WHERE path = ?;", existingPath));
            }

            // 物理配置後の固定実走査を渡し、Everythingの更新待ちに判定を依存させません。
            ChartScanResult scan = BmsLibraryInitializationTestSupport.CreateScanResult(
                Directory.EnumerateFiles(destination, "*.bms", System.IO.SearchOption.AllDirectories),
                new Dictionary<string, IEnumerable<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    [destination] = Directory.EnumerateFiles(destination, "*", System.IO.SearchOption.AllDirectories)
                        .Select(path => Path.GetRelativePath(destination, path)).ToArray()
                });
            SongTableFileCheckResult diff = new BmsLibraryInitializationService().ApplyFileScanDiff(
                new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath), TestEverythingClients.Unavailable,
                new BmsLibraryOptionsSnapshot { OperationModeLR2DB = true }, library.BmsCharts,
                new ChartScanExecutionResult { Success = true, Result = scan }, 0,
                () => throw new AssertFailedException("固定走査があるため追加走査は不要です。"));
            Assert.IsTrue(diff.Lr2ScanSurfaceAvailable);
            Assert.AreEqual(installedPaths.Count + 1, diff.BmsPathCount);
            Assert.AreEqual(0, diff.BmsAddedTargetCount);
            Assert.AreEqual(0, diff.BmsTextOnlyUpdateCount);
        });
    }

    /// <summary>部分列挙の観測済み資源は全種別で存在として扱い、未観測の参照は候補索引が空でも不足警告や0%へ変換しません。配置に保持した同じ文脈も未確認を返します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RefreshPendingResourceHealth_PartialSourceSurfaceDoesNotInventMissingResources(bool observed)
    {
        WithTemporaryDirectory(root =>
        {
            string path = CreateBmsFile(root, "chart.bms", "#TITLE Song\n#WAV01 tone.wav\n#BMP01 visual.bmp\n#BMP02 movie.avi\n#STAGEFILE stage.bmp\n#BACKBMP back.bmp\n#BANNER banner.bmp\n#00111:01\n#00104:0102\n");
            var entry = PackageChartEntry.FromPath(path);
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = root;
            var enumeration = new RootFileEnumerationResult { Success = false, IsComplete = false, ErrorReason = "access_denied" };
            enumeration.PathsByGroup[ChartDirectoryScanBuilder.AudioGroupName] = [Path.Combine(root, observed ? "tone.ogg" : "other.ogg")];
            enumeration.PathsByGroup[ChartDirectoryScanBuilder.ImageGroupName] = observed
                ? [.. new[] { "visual.jpg", "stage.jpg", "back.png", "banner.png" }.Select(name => Path.Combine(root, name))] : [];
            enumeration.PathsByGroup[ChartDirectoryScanBuilder.MovieGroupName] = observed ? [Path.Combine(root, "movie.mp4")] : [];
            PackageInstallSurfaceSnapshot surface = PackageInstallEstimationSnapshotBuilder.BuildDirectoryInstallSurfaceSnapshot(root, root, enumeration);
            // 既存のパッケージcache境界へ実builderの部分結果を接続し、手動変更時の再評価経路を通します。
            FieldInfo field = typeof(ChartPackage).GetField("packageInstallSurfaceSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Package source-surface cache field is unavailable.");
            field.SetValue(package, surface);
            string destination = Path.Combine(root, "Destination");
            entry.ApplyInstallDestinationMetadata(destination, "", "");
            var index = new DirectoryResourceLookupCache();
            index.AddDir(destination, []);
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], package, index);
            Assert.AreEqual(observed ? 100 : (int?)null, entry.Chart.WAVHealth);
            Assert.AreEqual(observed ? 100 : (int?)null, entry.Chart.BGAHealth);
            Assert.AreEqual(observed ? 100 : (int?)null, entry.Chart.MovieHealth);
            Assert.AreEqual(observed ? true : (bool?)null, entry.Chart.StagefileHealth);
            Assert.AreEqual(observed ? true : (bool?)null, entry.Chart.BackbmpHealth);
            Assert.AreEqual(observed ? true : (bool?)null, entry.Chart.BannerHealth);
            Assert.AreEqual(observed ? true : (bool?)null, entry.ResourcePlacement.Exists("tone", ChartResourceKind.Audio));
            Assert.IsFalse(entry.Chart.Warnings.Any(warning => warning.Category == ChartWarningCategory.ResourceHealth));
        });
    }

    /// <summary>設定先優先・先頭候補・入力元を実パッケージ同梱と固定候補索引で照合し、全六種類の健康度と不足警告を同じ結果へ揃えます。使用集合の重複と未使用定義も分母へ混ぜません。</summary>
    [TestMethod]
    [DataRow("configured")]
    [DataRow("candidate")]
    [DataRow("current")]
    public void RefreshPendingResourceHealth_SelectsPlacementAndCombinesAllResourceKinds(string selection)
    {
        WithTemporaryDirectory(root =>
        {
            string source = Path.Combine(root, "Source");
            string path = CreateBmsFile(source, "chart.bms", "#TITLE Song\n#WAV01 tone.wav\n#WAV02 absent.wav\n#WAV03 unused.wav\n#BMP01 visual.bmp\n#BMP02 movie.avi\n#STAGEFILE stage.bmp\n#BACKBMP back.bmp\n#BANNER banner.bmp\n#00111:010201\n#00104:0102\n");
            File.WriteAllText(Path.Combine(source, "tone.ogg"), "audio");
            File.WriteAllText(Path.Combine(source, "stage.jpg"), "image");
            var entry = PackageChartEntry.FromPath(path);
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = source;
            var cache = new DirectoryResourceLookupCache();
            string candidate = Path.Combine(root, "Candidate");
            string configured = Path.Combine(root, "Configured");
            cache.AddDir(candidate, ["absent.ogg", "visual.jpg", "movie.mp4", "back.png", "banner.png"]);
            cache.AddDir(configured, ["visual.jpg"]);
            if (selection != "current")
            {
                entry.ApplyCurrentChart(entry.Chart with { InstallDestinationSuggestions = [candidate] });
            }
            if (selection == "configured") { entry.ApplyInstallDestinationMetadata(configured, "", ""); }
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], package, cache);
            ChartFile chart = entry.Chart;
            Assert.AreEqual(selection == "candidate" ? 100 : 50, chart.WAVHealth);
            Assert.AreEqual(selection == "current" ? 0 : 100, chart.BGAHealth);
            Assert.AreEqual(selection == "candidate" ? 100 : 0, chart.MovieHealth);
            Assert.AreEqual(true, chart.StagefileHealth);
            Assert.AreEqual(selection == "candidate", chart.BackbmpHealth);
            Assert.AreEqual(selection == "candidate", chart.BannerHealth);
            Assert.AreEqual(2, chart.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(selection == "configured" ? configured : selection == "candidate" ? candidate : source, entry.ResourcePlacement.Directory);
            Assert.AreEqual(selection != "candidate", chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.AreEqual(selection != "candidate", chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceMovieMissing));
            Assert.AreEqual(selection == "current", chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceBgaMissing));
            Assert.IsFalse(chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceStagefileMissing));
            Assert.AreEqual(selection != "candidate", chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceBackbmpMissing));
            Assert.AreEqual(selection != "candidate", chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceBannerMissing));
        });
    }

    /// <summary>未取得候補は未確認、対象外は検査済み0件、名前付き非照合は個別不足として区別します。単一ファイルの親に音源があっても同梱としません。</summary>
    [TestMethod]
    [DataRow("unavailable")]
    [DataRow("excluded")]
    [DataRow("unmatchable")]
    [DataRow("zero")]
    [DataRow("single-file")]
    public void RefreshPendingResourceHealth_DistinguishesUnknownZeroAndSingleFileScope(string state)
    {
        WithTemporaryDirectory(root =>
        {
            string text = state == "zero" ? "#TITLE Empty\n" : "#WAV01 " + (state == "excluded" ? ".wav" : state == "unmatchable" ? "bad|name.wav" : "tone.wav") + "\n#00111:01\n";
            string path = CreateBmsFile(root, "chart.bms", text);
            File.WriteAllText(Path.Combine(root, "tone.ogg"), "audio");
            var entry = PackageChartEntry.FromPath(path);
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = path;
            string destination = Path.Combine(root, "Destination");
            entry.ApplyInstallDestinationMetadata(destination, "", "");
            var cache = new DirectoryResourceLookupCache();
            if (state != "unavailable") { cache.AddDir(destination, []); }
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], package, cache);
            if (state == "unavailable")
            {
                Assert.IsNull(entry.Chart.WAVHealth);
                Assert.IsNull(entry.Chart.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
                Assert.IsFalse(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            }
            else if (state is "zero" or "excluded")
            {
                Assert.IsNull(entry.Chart.WAVHealth);
                Assert.AreEqual(0, entry.Chart.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
                Assert.AreEqual(0, entry.Chart.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            }
            else
            {
                Assert.AreEqual(0, entry.Chart.WAVHealth);
                Assert.IsTrue(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            }
        });
    }

    /// <summary>部分file指定の発見では未使用定義の実在もfolder化の根拠にします。欠落した共通定義だけでは範囲を広げず、通常の使用資源数は保持します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PrepareAutoInstallWorkflow_UnusedDefinitionsPromoteOnlyWhenExisting(bool existing)
    {
        WithTemporaryDirectory(root =>
        {
            string directory = Path.Combine(root, "package");
            Directory.CreateDirectory(directory);
            foreach (string chart in new[] { "a", "b" })
            {
                File.WriteAllText(Path.Combine(directory, chart + ".bms"), "#WAV01 shared.wav\n#WAV02 shared2.wav\n#WAV03 " + chart + ".wav\n#00101:03\n");
            }

            if (existing)
            {
                File.WriteAllText(Path.Combine(directory, "shared.wav"), "");
            }

            string selected = Path.Combine(directory, "a.bms");
            AutoInstallWorkflowResult discovery = new BmsLibraryPackageInstallService().PrepareAutoInstallWorkflow([selected], [], [], _ => false);
            ChartPackage package = discovery.DiscoveredPackages.Single();
            Assert.AreEqual(existing ? directory : selected, package.path);
            Assert.AreEqual(existing ? 2 : 1, package.ChartEntries.Count);
            foreach (PackageChartEntry entry in package.ChartEntries)
            {
                Assert.AreEqual(1, entry.ResourceSnapshot.AudioReferenceCount);
            }
        });
    }

    /// <summary>同じ実入力を設定ON/OFFで分類し、非音声だけの欠損はOFFで許可、ONで保留とします。閾値(既定99%)未満の音源欠損は行頭の空白種別にかかわらず保留し、未定義ID・未使用定義は要求へ混入させず、配置未確認になっても全定義由来のLR2診断を保持します。STAGEFILE・BANNER・BACKBMPは個別に不足を検出します。</summary>
    [TestMethod]
    [DataRow("parent-image")]
    [DataRow("parent-movie")]
    [DataRow("parent-auxiliary")]
    [DataRow("parent-zero-audio")]
    [DataRow("excluded-parent")]
    [DataRow("later-parent")]
    [DataRow("image")]
    [DataRow("movie")]
    [DataRow("stagefile")]
    [DataRow("banner")]
    [DataRow("backbmp")]
    [DataRow("invalid-stagefile")]
    [DataRow("invalid-banner")]
    [DataRow("invalid-backbmp")]
    [DataRow("undefined-bmp")]
    [DataRow("audio")]
    [DataRow("space-tab-audio")]
    [DataRow("fullwidth-audio")]
    [DataRow("undefined-audio")]
    [DataRow("zero-audio")]
    [DataRow("unused")]
    public void PrepareAutoInstallWorkflow_ClassifiesUsedResourceCompletenessWithCapturedSetting(string condition)
    {
        WithTemporaryDirectory(root =>
        {
            string directory = Path.Combine(root, "package");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "sound.wav"), "sound");
            string text = "#TITLE Song\n#WAV01 sound.wav\n#00101:01\n" + (condition switch
            {
                "parent-image" => "#BMP01 ../missing.png\n#00104:01\n",
                "parent-movie" => "#BMP01 ../missing.mp4\n#00104:01\n",
                "parent-auxiliary" => "#STAGEFILE ../missing.png\n",
                "excluded-parent" => "#WAV02 ../.wav\n#00111:02\n#BMP01 ../unknown.xyz\n#00104:01\n",
                "later-parent" => "#STAGEFILE stage.png\n#STAGEFILE ../ignored.png\n",
                "image" => "#BMP01 missing.png\n#00104:01\n",
                "movie" => "#BMP01 missing.mp4\n#00104:01\n",
                "stagefile" => "#STAGEFILE missing.png\n",
                "banner" => "#BANNER absent.png\n",
                "backbmp" => "#BACKBMP background.png\n",
                "undefined-bmp" => "#00104:02\n",
                "audio" => "#WAV02 missing.wav\n#00101:02\n",
                "space-tab-audio" => "#WAV02 missing.wav\n \t#00111:02\n",
                "fullwidth-audio" => "#WAV02 missing.wav\n\u3000#00111:02\n",
                "undefined-audio" => "#00101:02\n",
                "unused" => "#WAV02 missing.wav\n#BMP01 missing.png\n#WAV03 ../unused.wav\n#STAGEFILE stage.png\n",
                _ => ""
            });
            if (condition == "parent-zero-audio") { text = "#TITLE Song\n#STAGEFILE ../missing.png\n"; }
            if (condition == "zero-audio")
            {
                text = "#TITLE Song\n#BMP01 missing.png\n#00104:01\n";
            }

            if (condition is "unused" or "later-parent") { File.WriteAllText(Path.Combine(directory, "stage.png"), "image"); }
            bool invalidAuxiliary = condition.StartsWith("invalid-", StringComparison.Ordinal);
            if (invalidAuxiliary)
            {
                string field = condition switch
                {
                    "invalid-stagefile" => "eyecatch_image",
                    "invalid-banner" => "banner_image",
                    _ => "back_image"
                };
                text = "{\"info\":{\"title\":\"Song\",\"" + field + "\":\"../missing.png\"},"
                    + "\"sound_channels\":[{\"name\":\"sound.wav\",\"notes\":[{\"x\":1,\"y\":0}]}]}";
            }
            File.WriteAllText(Path.Combine(directory, "chart." + (invalidAuxiliary ? "bmson" : "bms")), text,
                condition == "fullwidth-audio" ? System.Text.Encoding.GetEncoding("shift_jis") : new System.Text.UTF8Encoding(false));
            foreach (bool strict in new[] { false, true })
            {
                AutoInstallWorkflowResult result = new BmsLibraryPackageInstallService().PrepareAutoInstallWorkflow([directory], [], [], _ => false,
                    requireCompleteUsedResourcesForAutoInstall: strict);
                bool noMissingResources = condition is "unused" or "undefined-audio" or "undefined-bmp" or "excluded-parent" or "later-parent";
                bool parent = invalidAuxiliary || condition.StartsWith("parent-", StringComparison.Ordinal);
                bool pending = parent || condition is "audio" or "space-tab-audio" or "fullwidth-audio" || (strict && !noMissingResources);
                Assert.AreEqual(pending ? 1 : 0, result.PendingPackagesToAdd.Count, condition + "/" + strict);
                Assert.AreEqual(pending ? 0 : 1, result.AutoInstallCandidates.Count, condition + "/" + strict);
                ChartFile chart = result.DiscoveredPackages.Single().ChartEntries.Single().Chart;
                Assert.AreEqual(parent, chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath));
                Assert.AreEqual(!noMissingResources, chart.Warnings.Any(warning => warning.Category == ChartWarningCategory.ResourceHealth));
                Assert.IsFalse(chart.Resources.Any(reference => !reference.IsUsed));
                if (condition == "unused")
                {
                    Assert.AreEqual(true, chart.ResourceHealthMaintenanceSnapshot.Lr2ResourceHasParentTraversal);
                    PackageChartEntry entry = result.DiscoveredPackages.Single().ChartEntries.Single();
                    BmsLibraryPackageInstallService.ApplyPendingResourceHealthProjection(entry);
                    Assert.AreEqual(true, entry.Chart.ResourceHealthMaintenanceSnapshot.Lr2ResourceHasParentTraversal);
                    // 単一ファイル相当の導入先照合が未取得でも、解放した未使用定義のLR2診断は消しません。
                    entry.ApplyInstallDestinationMetadata(@"C:\UnindexedDestination", "", "");
                    BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], null, null);
                    Assert.IsNull(entry.Chart.StagefileHealth);
                    BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], null, null);
                    Assert.AreEqual(true, entry.Chart.ResourceHealthMaintenanceSnapshot.Lr2ResourceHasParentTraversal);
                }
            }
        });
    }

    /// <summary>
    /// 同梱分だけの音源存在件数/要求件数を、捕捉した最低充足率と丸めずに比較して初期分類することを確認します。
    /// 閾値ちょうどは自動、1件でも下回れば保留。範囲外の設定値は丸めず保留。要求0件は範囲内の設定で自動。
    /// 音源以外の完全要求(ON)は音源を100%へ引き上げず、音源以外の不足だけを保留にします。採用された親参照は閾値に関わらず保留です。
    /// </summary>
    // 列: 場面, 存在件数, 要求件数, 設定値, 音源以外の完全要求, 音源以外の状態, 保留になるか。
    [TestMethod]
    [DataRow("99-of-100-meets-99-off", 99, 100, 99, false, "", false)]
    [DataRow("99-of-100-meets-99-on", 99, 100, 99, true, "", false)]
    [DataRow("99-of-100-below-100", 99, 100, 100, false, "", true)]
    [DataRow("989-of-1000-below-99", 989, 1000, 99, false, "", true)]
    [DataRow("9-of-10-meets-90", 9, 10, 90, false, "", false)]
    [DataRow("9-of-10-below-91", 9, 10, 91, false, "", true)]
    [DataRow("zero-required-90", 0, 0, 90, false, "", false)]
    [DataRow("zero-required-100", 0, 0, 100, false, "", false)]
    [DataRow("full-below-range-89", 100, 100, 89, false, "", true)]
    [DataRow("full-above-range-101", 100, 100, 101, false, "", true)]
    [DataRow("zero-required-above-range-101", 0, 0, 101, false, "", true)]
    [DataRow("on-99-of-100-aux-complete", 99, 100, 99, true, "complete", false)]
    [DataRow("on-99-of-100-aux-missing", 99, 100, 99, true, "missing-bga", true)]
    [DataRow("off-99-of-100-aux-missing", 99, 100, 99, false, "missing-bga", false)]
    [DataRow("on-98-of-100-aux-complete", 98, 100, 99, true, "complete", true)]
    [DataRow("parent-reference-full-audio", 100, 100, 90, false, "parent-reference", true)]
    public void PrepareAutoInstallWorkflow_ClassifiesBundledAudioAgainstCapturedMinimum(
        string scenario, int existing, int required, int threshold, bool requireComplete, string auxiliary, bool expectPending)
    {
        WithTemporaryDirectory(root =>
        {
            string directory = Path.Combine(root, "package");
            Directory.CreateDirectory(directory);
            string extra = auxiliary switch
            {
                "complete" => "#BMP01 picture.png\n#00104:01\n",
                "missing-bga" => "#BMP01 missing.png\n#00104:01\n",
                "parent-reference" => "#STAGEFILE ../missing.png\n",
                _ => ""
            };
            if (auxiliary == "complete") { File.WriteAllText(Path.Combine(directory, "picture.png"), "image"); }
            WriteAudioChart(directory, "chart.bms", "a", required, existing, extra);

            AutoInstallWorkflowResult result = new BmsLibraryPackageInstallService().PrepareAutoInstallWorkflow([directory], [], [], _ => false,
                requireCompleteUsedResourcesForAutoInstall: requireComplete, autoNewInstallMinAudioHealth: threshold);

            Assert.AreEqual(expectPending ? 1 : 0, result.PendingPackagesToAdd.Count, scenario);
            Assert.AreEqual(expectPending ? 0 : 1, result.AutoInstallCandidates.Count, scenario);
            ChartFile chart = result.DiscoveredPackages.Single().ChartEntries.Single().Chart;
            // 自動導入できる場合も、不足の警告は表示に残します。
            bool anyMissing = existing < required || auxiliary is "missing-bga" or "parent-reference";
            Assert.AreEqual(anyMissing, chart.Warnings.Any(warning => warning.Category == ChartWarningCategory.ResourceHealth), scenario);
        });
    }

    /// <summary>1譜面でも閾値を下回ればパッケージ全体を保留し、全譜面が閾値を満たせば自動新規導入とします。集約ではなく譜面ごとに判定します。</summary>
    // 列: 場面, 譜面Bの存在件数, 保留になるか。譜面Aは100/100、設定値は99。
    [TestMethod]
    [DataRow("one-chart-below", 98, true)]
    [DataRow("both-meet", 99, false)]
    public void PrepareAutoInstallWorkflow_RequiresEveryChartToMeetCapturedMinimum(string scenario, int secondExisting, bool expectPending)
    {
        WithTemporaryDirectory(root =>
        {
            string directory = Path.Combine(root, "package");
            Directory.CreateDirectory(directory);
            WriteAudioChart(directory, "a.bms", "a", 100, scenario == "both-meet" ? 99 : 100, "");
            WriteAudioChart(directory, "b.bms", "b", 100, secondExisting, "");

            AutoInstallWorkflowResult result = new BmsLibraryPackageInstallService().PrepareAutoInstallWorkflow([directory], [], [], _ => false,
                autoNewInstallMinAudioHealth: 99);

            Assert.AreEqual(2, result.DiscoveredPackages.Single().ChartEntries.Count, scenario);
            Assert.AreEqual(expectPending ? 1 : 0, result.PendingPackagesToAdd.Count, scenario);
            Assert.AreEqual(expectPending ? 0 : 1, result.AutoInstallCandidates.Count, scenario);
        });
    }

    /// <summary>
    /// 要求件数 <paramref name="required"/> の音源を使うBMSを書き、先頭 <paramref name="existing"/> 件だけ実ファイルを作ります。
    /// 36進IDは1から採番し、一行100件ずつ別小節の音源チャンネルへ置いて、使用参照だけを要求件数へ数えさせます。
    /// </summary>
    private static void WriteAudioChart(string directory, string chartFileName, string prefix, int required, int existing, string extra)
    {
        const string digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var text = new System.Text.StringBuilder("#TITLE " + prefix + "\n");
        var lines = new List<string>();
        for (int i = 0; i < required; i++)
        {
            int id = i + 1;
            string name = prefix + i + ".wav";
            string key = new string([digits[id / 36], digits[id % 36]]);
            text.Append("#WAV").Append(key).Append(' ').Append(name).Append('\n');
            if (i < existing) { File.WriteAllText(Path.Combine(directory, name), "sound"); }
            if (i % 100 == 0) { lines.Add("#" + (i / 100 + 1).ToString("D3") + "01:"); }
            lines[^1] += key;
        }
        foreach (string line in lines) { text.Append(line).Append('\n'); }
        text.Append(extra);
        File.WriteAllText(Path.Combine(directory, chartFileName), text.ToString(), new System.Text.UTF8Encoding(false));
    }

    /// <summary>補助・件数の保存形が完了でもDB由来の古いnull診断は操作内の根拠へ使わず、実取得した全原文の新しいLR2診断を保持します。</summary>
    [TestMethod]
    public void ApplyPendingResourceHealthProjection_DoesNotReuseDbHydratedNullLr2Facts()
    {
        WithTemporaryDirectory(root =>
        {
            string path = Path.Combine(root, "chart.bms");
            File.WriteAllText(path, "#WAV01 sound.wav\n#00111:01\n");
            File.WriteAllText(Path.Combine(root, "sound.wav"), "sound");
            ChartFile parsed = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
            ResourceHealthMaintenanceSnapshot saved = MaintenanceStorageMapping.ToCommon(new LR2SongDBExtended.maintenance
            {
                path = path,
                hash = parsed.Md5,
                wav_files_defined = 0,
                bga_files_defined = 0,
                movie_files_defined = 0,
                is_stagefile_defined = false,
                is_banner_defined = false,
                is_backbmp_defined = false
            }, MaintenanceInfoOrigin.DbHydrated);
            Assert.IsTrue(saved.IsInformationChecked);
            var entry = PackageChartEntry.FromChart(ChartFileProjection.WithMaintenance(parsed, saved));
            BmsLibraryPackageInstallService.ApplyPendingResourceHealthProjection(entry);
            ResourceHealthMaintenanceSnapshot current = entry.Chart.ResourceHealthMaintenanceSnapshot;
            Assert.AreEqual(MaintenanceInfoOrigin.Calculated, current.Origin);
            Assert.AreEqual(1, current.WavFilesDefined);
            Assert.AreEqual(1, current.WavFilesExisting);
            Assert.AreEqual(0, current.Lr2WarningFlags);
            Assert.AreEqual(9, current.Lr2ResourceMaxRelativeCp932Bytes);
            Assert.AreEqual(false, current.Lr2ResourceHasParentTraversal);
        });
    }

    /// <summary>
    /// 通常・強制の導入で二つのパッケージの資源とDB行を確定し、二件目の物理準備中は旧索引を保ち、終端で一度だけ公開することを確認して途中公開を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    // force=falseは通常導入、trueは所持済み譜面も含む強制導入。
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PendingResourcePackages_InstallThroughLibraryAndPreserveEarlierResourceSnapshot(bool force)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, root) =>
        {
            string existingDirectory = Path.Combine(root, "Existing");
            string installationRoot = Path.Combine(root, "Installed");
            string[] sources = [Path.Combine(root, "Pending1"), Path.Combine(root, "Pending2")];
            string[] names = ["first.bms", "second.bms"];
            string body = "#BPM 120\r\n#WAV01 shared.wav\r\n#BMP01 picture.png\r\n#00104:01\r\n#BMP02 clip.mp4\r\n#00104:02\r\n#00111:01\r\n";
            var packages = new List<ChartPackage>();
            for (int i = 0; i < sources.Length; i++)
            {
                string path = CreateBmsFile(sources[i], names[i], "#TITLE P0Package" + i + "\r\n" + body);
                // 列挙・存在確認・移動に使うバイト列で、メディアの復号は行わない。
                File.WriteAllBytes(Path.Combine(sources[i], "shared.wav"), [1, 2, 3]);
                File.WriteAllBytes(Path.Combine(sources[i], "picture.png"), [4, 5]);
                File.WriteAllBytes(Path.Combine(sources[i], "clip.mp4"), [6, 7]);
                Directory.CreateDirectory(Path.Combine(sources[i], "sub"));
                File.WriteAllBytes(Path.Combine(sources[i], "sub", "extra.ogg"), [8, 9]);
                string destination = Path.Combine(installationRoot, "Estimated" + i);
                if (!force) { Directory.CreateDirectory(destination); }
                var entries = new List<PackageChartEntry>
                {
                    ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                        BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)), destination)
                };
                if (i == 0)
                {
                    string alternate = CreateBmsFile(sources[i], "alternate.bms", "#TITLE P0Alternate\r\n" + body);
                    entries.Add(ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                        BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(alternate)), destination));
                }
                ChartPackage package = ChartPackageTestExtensions.CreatePackage(entries.ToArray());
                package.path = sources[i];
                package.delete_parent = false;
                foreach (PackageChartEntry entry in entries)
                {
                    BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
                }
                packages.Add(package);
            }
            string existingPath = CreateBmsFile(existingDirectory, "existing.bms", "#TITLE Existing\r\n" + body);
            if (force)
            {
                // 強制導入でも所持済み譜面に実資源を導入する。
                File.Copy(Path.Combine(sources[0], names[0]), existingPath, overwrite: true);
            }
            File.WriteAllBytes(Path.Combine(existingDirectory, "shared.wav"), [1, 2, 3]);
            ChartFile existing = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(existingPath));
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(existing), typeof(LR2SongDB.song));
            }
            var fileMutations = new RealFileMutationService();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, fileMutations,
                new RecordingDialogService(), new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installationRoot,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [existing],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection(packages),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            OwnedChartToken existingToken = library.BmsCharts.Single().Token;
            uint shared = ChartResourceKeyHash.GetLookupHash("shared");
            uint image = ChartResourceKeyHash.GetLookupHash("picture");
            uint movie = ChartResourceKeyHash.GetLookupHash("clip");
            LibraryResourceIndexOwner owner = LibraryResourceIndexTestSupport.GetOwner(library);
            owner.Replace(LibraryResourceIndex.CreateFromCanonicalArrays(
                [existingDirectory], [[shared]], [[]], [[]], [[shared]], [[]], [[]],
                new Dictionary<uint, string[]> { [shared] = [existingDirectory] }, new Dictionary<uint, string[]>(), new Dictionary<uint, string[]>()));
            LibraryResourceIndexSnapshot before = owner.CaptureSnapshot();
            LibraryResourceIndexSnapshot? beforeSecondPackage = null;
            string[] audioAtSecondPackage = [];
            string[] imageAtSecondPackage = [];
            string[] movieAtSecondPackage = [];
            fileMutations.BeforeCopy = sourcePath =>
            {
                if (beforeSecondPackage.HasValue
                    || !(string.Equals(sourcePath, sources[1], StringComparison.OrdinalIgnoreCase)
                        || sourcePath.StartsWith(sources[1] + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }
                // 物理処理中の実索引結果を捕捉し、終端後のsnapshotだけでは見えない途中公開を観測する。
                // 表明はexecutor外で行い、処理失敗へ捕捉されて隠れないようにする。
                LibraryResourceIndexSnapshot snapshot = owner.CaptureSnapshot();
                beforeSecondPackage = snapshot;
                audioAtSecondPackage = snapshot.DirectoryLookupCache.GetDirectoriesByAudioRelativeHash(shared).ToArray();
                imageAtSecondPackage = snapshot.DirectoryLookupCache.GetDirectoriesByImageRelativeHash(image).ToArray();
                movieAtSecondPackage = snapshot.DirectoryLookupCache.GetDirectoriesByMovieRelativeHash(movie).ToArray();
            };

            LibraryMutationSessionReceipt sessionReceipt;
            if (force)
            {
                sessionReceipt = library.ForceInstallPendingPackagesWithReceipt(
                    packages, approveNormalInstallOverride: true, approvedNormalInstallOverridePackages: null, new LibraryOperationNotices());
            }
            else
            {
                PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(packages, new LibraryOperationNotices());
                Assert.AreEqual(0, result.FailedPackages.Count);
                sessionReceipt = result.SessionReceipt;
            }
            Assert.IsTrue(sessionReceipt.DurableCommit);
            Assert.AreEqual(new LibraryMutationSessionApplyCounts
            {
                InstalledTargetApplyCount = 1,
                ReverseLookupApplyCount = 1,
                Lr2SyncCount = 1,
                RequiredPublicationCount = 1
            }, sessionReceipt.ApplyCounts);
            Assert.IsFalse(sessionReceipt.HasRequiredFailure);
            Assert.IsFalse(sessionReceipt.HasDurableFinalizationFailure);
            foreach (PackageChartEntry entry in packages.SelectMany(package => package.ChartEntries))
            {
                ChartFile ownedChart = library.BmsCharts.Single(chart => chart.Path == entry.Chart.Path);
                Assert.IsNotNull(entry.Chart.Token);
                Assert.AreSame(ownedChart.Token, entry.Chart.Token);
            }


            string[] installedPaths = names.Select(name => library.BmsCharts.Single(file =>
                Path.GetFileName(file.Path) == name).Path).ToArray();
            string[] destinations = installedPaths.Select(path => Path.GetDirectoryName(path)!).ToArray();
            Assert.AreEqual(2, destinations.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.IsTrue(library.BmsCharts.Any(file => Path.GetFileName(file.Path) == "alternate.bms"));
            foreach (string destination in destinations)
            {
                CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(destination, "shared.wav")));
                CollectionAssert.AreEqual(new byte[] { 8, 9 }, File.ReadAllBytes(Path.Combine(destination, "sub", "extra.ogg")));
                Assert.IsTrue(File.Exists(Path.Combine(destination, "picture.png")));
                Assert.IsTrue(File.Exists(Path.Combine(destination, "clip.mp4")));
            }
            LibraryResourceIndexSnapshot intermediate = beforeSecondPackage
                ?? throw new AssertFailedException("The second package must reach real filesystem staging.");
            Assert.AreEqual(before.Generation, intermediate.Generation);
            CollectionAssert.AreEqual(new[] { existingDirectory }, audioAtSecondPackage);
            Assert.AreEqual(0, imageAtSecondPackage.Length);
            Assert.AreEqual(0, movieAtSecondPackage.Length);

            LibraryResourceIndexSnapshot after = owner.CaptureSnapshot();
            Assert.AreEqual(before.Generation + 1, after.Generation);
            Assert.AreSame(before.DirectoryLookupCache, intermediate.DirectoryLookupCache);
            Assert.AreNotSame(intermediate.DirectoryLookupCache, after.DirectoryLookupCache);
            CollectionAssert.AreEqual(new[] { existingDirectory },
                intermediate.DirectoryLookupCache.GetDirectoriesByAudioRelativeHash(shared).ToArray());
            Assert.AreEqual(0,
                intermediate.DirectoryLookupCache.GetDirectoriesByImageRelativeHash(image).Count);
            Assert.AreEqual(0,
                intermediate.DirectoryLookupCache.GetDirectoriesByMovieRelativeHash(movie).Count);
            CollectionAssert.AreEquivalent(new[] { existingDirectory }.Concat(destinations).ToArray(),
                after.DirectoryLookupCache.GetDirectoriesByAudioRelativeHash(shared).ToArray());
            CollectionAssert.AreEquivalent(destinations, after.DirectoryLookupCache.GetDirectoriesByImageRelativeHash(image).ToArray());
            CollectionAssert.AreEquivalent(destinations, after.DirectoryLookupCache.GetDirectoriesByMovieRelativeHash(movie).ToArray());
            CollectionAssert.AreEqual(new[] { existingDirectory }, before.DirectoryLookupCache.GetDirectoriesByAudioRelativeHash(shared).ToArray());
            Assert.AreEqual(0, before.DirectoryLookupCache.GetDirectoriesByImageRelativeHash(image).Count);
            Assert.AreEqual(0, before.DirectoryLookupCache.GetDirectoriesByMovieRelativeHash(movie).Count);
            using LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(4, readback.Table<LR2SongDB.song>().Count());
            Assert.AreEqual(1, readback.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", existingPath));
            foreach (string installedPath in installedPaths)
            {
                Assert.AreEqual(1, readback.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", installedPath));
            }
            Assert.AreSame(existingToken, library.BmsCharts.Single(file =>
                string.Equals(file.Path, existingPath, StringComparison.OrdinalIgnoreCase)).Token);
        });
    }
    /// <summary>
    /// 一要求の非交差パッケージを導入し、後続の管理フォルダとの交差だけをBusyで保留し、交差先へのFS・DB変更や成功の巻戻しを検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void AutoInstall_ManagedIntersectionBusyPreservesNonIntersectingCommittedPackage()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, root) =>
        {
            string installRoot = Path.Combine(root, "Library");
            string managed = Path.Combine(root, "Managed");
            string firstSource = Path.Combine(root, "Incoming");
            string crossingSource = Path.Combine(managed, "Crossing");
            Directory.CreateDirectory(installRoot);
            string firstPath = CreateBmsFile(firstSource, "first.bms", "#PLAYER 1\n#TITLE First");
            string crossingPath = CreateBmsFile(crossingSource, "cross.bms", "#PLAYER 1\n#TITLE Crossing");
            var options = new BmsLibraryOptionsSnapshot
            {
                OperationModeLR2DB = true,
                BMSInstallDir = installRoot,
                LR2CustomFolderOutputBaseDir = managed,
                FolderNameFormat = "%TITLE%",
                KeepInstallablePackagesPending = false
            };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new RealFileMutationService(), new RecordingDialogService(),
                new TestUiScheduler(() => null!), () => options, settings: TestBmsFactory.CreateRootSettings([installRoot], lr2: true))
            {
                BmsCharts = [],
                BmsonCharts = [],

                ChartPackagesPending = CreatePackageCollection([]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            Assert.IsTrue(library.Lr2Synchronization.PlaylistOperationAdmission.TryEnter(out IDisposable held));
            try
            {
                PackageInstallCommandResult result = library.InstallChartPackagesAutoWithProgressAsync([firstSource, crossingSource],
                    CancellationToken.None, new RecordingPackageInstallProgressWriter(), new LibraryOperationNotices()).GetAwaiter().GetResult();
                Assert.IsTrue(result.HasDurableCommit);
                Assert.IsTrue(result.HasRequiredFailure);
                Assert.AreEqual(1, result.RegisteredPackages.Count);
                Assert.AreEqual(1, result.SessionReceipt.ItemFailures.Count);
                StringAssert.Contains(result.SessionReceipt.ItemFailures.Single().Failure.Message, BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy);
                Assert.IsFalse(File.Exists(firstPath));
                Assert.IsTrue(File.Exists(Path.Combine(installRoot, "First", "first.bms")));
                Assert.IsTrue(File.Exists(crossingPath));
                Assert.IsFalse(Directory.Exists(Path.Combine(installRoot, "Crossing")));
                Assert.IsTrue(string.Equals(crossingSource, library.ChartPackagesPending.Single().path, StringComparison.OrdinalIgnoreCase));
                using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                {
                    Assert.IsNotNull(db.Find<LR2SongDB.song>(Path.Combine(installRoot, "First", "first.bms")));
                    Assert.IsNull(db.Find<LR2SongDB.song>(Path.Combine(installRoot, "Crossing", "cross.bms")));
                    Assert.AreEqual(1, db.Table<LR2SongDBExtended.install>().Count());
                }
                Assert.IsFalse(library.OperationAdmission.IsActive);
            }
            finally { held.Dispose(); }
            Assert.IsTrue(File.Exists(crossingPath), "Busy対象は自動再実行せず次の明示要求へ残します。");
            Assert.AreEqual(1, library.ChartPackagesPending.Count);
        });
    }

    /// <summary>
    /// 通常出力先を走査ルートに含むLR2連携で、表の処理がPを保持している間に通常出力先と無関係な導入をすると、
    /// 確定後の局所同期がPを取りに行かず必須失敗なしで確定し、導入先のフォルダ行とその登録ルート行の日時を実時刻で作り、
    /// 無関係な通常出力先の行を書き換えないことを確認する。確定後のBusy失敗、Incomplete記録、無関係なルート行の更新を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void AutoInstall_UnrelatedNormalOutputScanRootSyncsFoldersWithoutPostCommitBusy()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, root) =>
        {
            string installRoot = Path.Combine(root, "Library");
            string managed = Path.Combine(root, "Managed");
            string source = Path.Combine(root, "Incoming");
            Directory.CreateDirectory(installRoot);
            Directory.CreateDirectory(managed);
            string sourcePath = CreateBmsFile(source, "first.bms", "#PLAYER 1\n#TITLE First");
            const int installRootSentinelDate = 33333;
            var managedSentinel = new LR2SongDB.folder
            {
                path = Lr2FolderPath.ToFolderPath(managed),
                type = 1,
                title = "Managed Sentinel",
                parent = Lr2SongFolderParentNormalizer.RootParentHash,
                date = 11111,
                adddate = 22222
            };
            using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(songDbPath))
            {
                setup.CreateTable<LR2SongDB.folder>();
                setup.InsertOrReplace(managedSentinel);
                setup.InsertOrReplace(new LR2SongDB.folder
                {
                    path = Lr2FolderPath.ToFolderPath(installRoot),
                    type = 1,
                    title = "Library",
                    parent = Lr2SongFolderParentNormalizer.RootParentHash,
                    date = installRootSentinelDate,
                    adddate = 44444
                });
                Lr2SongDbSyncStatusService.MarkCompleted(setup, "previous-completed-run", 1, DateTime.UtcNow);
            }
            var options = new BmsLibraryOptionsSnapshot
            {
                OperationModeLR2DB = true,
                BMSInstallDir = installRoot,
                LR2CustomFolderOutputBaseDir = managed,
                FolderNameFormat = "%TITLE%",
                KeepInstallablePackagesPending = false
            };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new RealFileMutationService(), new RecordingDialogService(),
                new TestUiScheduler(() => null!), () => options, settings: TestBmsFactory.CreateRootSettings([installRoot, managed], lr2: true))
            {
                BmsCharts = [],
                BmsonCharts = [],

                ChartPackagesPending = CreatePackageCollection([]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            var notices = new LibraryOperationNotices();
            Assert.IsTrue(library.Lr2Synchronization.PlaylistOperationAdmission.TryEnter(out IDisposable held));
            try
            {
                PackageInstallCommandResult result = library.InstallChartPackagesAutoWithProgressAsync([source],
                    CancellationToken.None, new RecordingPackageInstallProgressWriter(), notices).GetAwaiter().GetResult();
                Assert.IsTrue(result.HasDurableCommit);
                Assert.IsNull(result.SessionReceipt.ApplyFailure, result.SessionReceipt.ApplyFailure?.ToString());
                Assert.IsNull(result.SessionReceipt.FinalizationFailure, result.SessionReceipt.FinalizationFailure?.ToString());
                Assert.IsFalse(result.HasDurableFinalizationFailure);
                Assert.AreEqual(0, result.SessionReceipt.ItemFailures.Count);
                Assert.IsFalse(notices.Snapshot().Any(message => message.MessageBoxText?.Contains(Resources.Warn_LibraryOperationBusy, StringComparison.Ordinal) == true));
                string installedDirectory = Path.Combine(installRoot, "First");
                Assert.IsFalse(File.Exists(sourcePath));
                Assert.IsTrue(File.Exists(Path.Combine(installedDirectory, "first.bms")));
                using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                {
                    Assert.IsNotNull(db.Find<LR2SongDB.song>(Path.Combine(installedDirectory, "first.bms")));
                    LR2SongDB.folder installedRow = db.Find<LR2SongDB.folder>(Lr2FolderPath.ToFolderPath(installedDirectory));
                    Assert.IsNotNull(installedRow, "導入先のフォルダ行を作ります。");
                    Assert.AreEqual(Lr2SongFolderParentNormalizer.ComputeDirectoryHash(installRoot), installedRow.parent);
                    Assert.AreEqual(Lr2SongRowEnricher.ToLr2UnixSeconds(Directory.GetLastWriteTimeUtc(installedDirectory)), installedRow.date);
                    LR2SongDB.folder installRootRow = db.Find<LR2SongDB.folder>(Lr2FolderPath.ToFolderPath(installRoot));
                    Assert.IsNotNull(installRootRow);
                    Assert.AreNotEqual(installRootSentinelDate, installRootRow.date, "祖先として入る登録ルートの日時を取り直します。");
                    Assert.AreEqual(Lr2SongRowEnricher.ToLr2UnixSeconds(Directory.GetLastWriteTimeUtc(installRoot)), installRootRow.date);
                    LR2SongDB.folder managedRow = db.Find<LR2SongDB.folder>(managedSentinel.path);
                    Assert.IsNotNull(managedRow);
                    Assert.AreEqual(
                        System.Text.Json.JsonSerializer.Serialize(new { managedSentinel.path, managedSentinel.title, managedSentinel.type, managedSentinel.parent, managedSentinel.date, managedSentinel.adddate }),
                        System.Text.Json.JsonSerializer.Serialize(new { managedRow.path, managedRow.title, managedRow.type, managedRow.parent, managedRow.date, managedRow.adddate }),
                        "変更と無関係な通常出力先の行は生成も更新もしません。");
                    LR2SongDBExtended.lr2_song_db_sync_status status =
                        db.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName);
                    Assert.AreEqual(Lr2SongDbSyncStatusKind.Completed.ToString(), status.status);
                }
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsTrue(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive, "呼出し側が保持するPは操作後も有効です。");
            }
            finally { held.Dispose(); }
            Assert.IsFalse(library.OperationAdmission.IsActive);
            Assert.IsFalse(library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
        });
    }

    /// <summary>
    /// 実Bmsonをパッケージから発見して所持判定へ渡し、BMS専用一覧に依存して所持のみのパッケージを取り落とす誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void GetPendingPackagesContainingOnlyInstalledCharts_UsesPackageChartEntries()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            var service = new BmsLibraryPackageInstallService();
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "package");
            Directory.CreateDirectory(packageDirectoryPath);
            string bmsonPath = Path.Combine(packageDirectoryPath, "chart.bmson");
            File.WriteAllText(bmsonPath, "{\"info\":{\"title\":\"Song\",\"mode_hint\":\"beat-7k\"},\"sound_channels\":[]}");
            var package = new ChartPackage
            {
                path = packageDirectoryPath
            };

            List<ChartPackage> result = service.GetPendingPackagesContainingOnlyInstalledCharts(
                [package],
                chart => chart?.Kind == ChartFileKind.Bmson && string.Equals(chart.Path, bmsonPath, StringComparison.OrdinalIgnoreCase));

            Assert.AreEqual(1, result.Count);
            Assert.AreSame(package, result[0]);
        });
    }
    /// <summary>
    /// 所持済みと新規譜面が混在する導入で新規行を確定し、元入力の削除設定に従って所持コピーを保持または削除して、設定を無視する入力削除を検出する。
    /// 所持側の実ファイルが欠落している場合は、設定が有効でも元入力の所持済み譜面と元フォルダを削除せず、新規譜面の導入は成功する。
    /// 本番の所持の重ね合わせ照会が実在確認につながっていない誤り（DB行だけを根拠に元入力を消す誤り）を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    // 第一値は元入力削除の設定、第二値はその設定から期待する実削除、第三値は所持側の実ファイルの実在。
    [TestMethod]
    [DataRow(false, false, true)]
    [DataRow(true, true, true)]
    [DataRow(true, false, false)]
    public void InstallPendingPackagesToEstimatedDestinations_MixedPackageSourceCleanupHonorsSetting(
        bool deletePendingPackageSourceAfterInstall,
        bool expectSourceCleanup,
        bool ownedFileExists)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string destinationDirectoryPath = Path.Combine(tempRootPath, "r5-01-installed");
            string sourceDirectoryPath = Path.Combine(tempRootPath, "r5-01-pending");
            string installedChartPath = CreateBmsFile(destinationDirectoryPath, "owned.bms", "#TITLE R5-01 Owned");
            string sourceOwnedChartPath = CreateBmsFile(sourceDirectoryPath, "owned.bms", "#TITLE R5-01 Owned");
            string sourceNewChartPath = CreateBmsFile(sourceDirectoryPath, "new.bms", "#TITLE R5-01 New");
            ChartFile installedChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedChartPath));
            ChartFile sourceOwnedChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceOwnedChartPath));
            ChartFile sourceNewChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceNewChartPath));
            Assert.AreEqual(installedChart.Md5, sourceOwnedChart.Md5);
            using (LR2SongDBExtended seedSongDb = databaseScope.OpenSongWrite(songDbPath))
            {
                seedSongDb.InsertOrReplace(
                    ChartSongStorageMapping.ToBmsRow(installedChart),
                    typeof(LR2SongDB.song));
            }
            if (!ownedFileExists)
            {
                // DB上は所持済みのまま、所持側の実ファイルだけを欠落させます。
                File.Delete(installedChartPath);
            }

            ChartPackage package = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(sourceOwnedChart, destinationDirectoryPath),
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(sourceNewChart, destinationDirectoryPath));
            package.path = sourceDirectoryPath;
            package.delete_parent = false;

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = destinationDirectoryPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = deletePendingPackageSourceAfterInstall,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [installedChart],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], new LibraryOperationNotices());

            Assert.IsTrue(result.HasDurableCommit);
            Assert.IsFalse(result.FailedPackages.Contains(package));
            Assert.AreEqual(ownedFileExists, File.Exists(installedChartPath));
            Assert.IsTrue(File.Exists(Path.Combine(destinationDirectoryPath, "new.bms")));
            Assert.AreEqual(expectSourceCleanup, !File.Exists(sourceOwnedChartPath));
            Assert.AreEqual(expectSourceCleanup, !Directory.Exists(sourceDirectoryPath));
            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>(
                "SELECT COUNT(1) FROM song WHERE path = ?;",
                installedChartPath));
            Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>(
                "SELECT COUNT(1) FROM song WHERE path = ?;",
                Path.Combine(destinationDirectoryPath, "new.bms")));
        });
    }

    /// <summary>
    /// 所持のみ二件の片付けは成功件数を保ち、片付け失敗が混在する場合だけ終端報告へ案内を集約し、確定失敗への誤分類や二重案内を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    // 第一値は終端への報告集約、第二値は片付け失敗の注入。
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void EstimatedCleanupKeepsNormalAdviceButDefersMixedAbnormalAdviceToTerminal(bool reportAtTerminal, bool cleanupFails)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((dbPath, root) =>
        {
            string installedDirectory = Path.Combine(root, "installed");
            string firstSource = Path.Combine(root, "pending-first");
            string secondSource = Path.Combine(root, "pending-second");
            ChartFile installed = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(CreateBmsFile(installedDirectory, "chart.bms", "#TITLE AlreadyInstalled")));
            ChartFile firstChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(CreateBmsFile(firstSource, "chart.bms", "#TITLE AlreadyInstalled")));
            ChartFile secondChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(CreateBmsFile(secondSource, "chart.bms", "#TITLE AlreadyInstalled")));
            ChartPackage first = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(firstChart, installedDirectory));
            ChartPackage second = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(secondChart, installedDirectory));
            first.path = firstSource;
            second.path = secondSource;
            first.delete_parent = second.delete_parent = false;
            foreach (PackageChartEntry entry in first.ChartEntries.Concat(second.ChartEntries))
            {
                BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
            }
            var dialogs = new FileDbReportRecordingDialogs();
            IFileMutationService files = cleanupFails ? new FailingDestinationDeleteFileMutationService(secondSource)
                : new RealFileMutationService();
            var library = new TestBmsLibrary(databaseScope, dbPath, null, null, files, dialogs,
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installedDirectory,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = true
                })
            {
                BmsCharts = [installed],
                ChartPackagesPending = CreatePackageCollection([first, second]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            var notices = new LibraryOperationNotices();
            PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(
                [first, second], notices, reportAtTerminal: reportAtTerminal);
            Assert.AreEqual(2, result.CleanupOnlySucceeded);
            Assert.IsTrue(result.SessionReceipt.DurableCommit);
            Assert.IsFalse(result.SessionReceipt.HasRequiredFailure);
            Assert.AreEqual(cleanupFails, result.CompletedWithCleanupFailure);
            Assert.AreEqual(reportAtTerminal && cleanupFails ? 0 : 1, notices.Snapshot().Count);
            Assert.AreEqual(0, dialogs.ModelMessages);
            Assert.IsFalse(Directory.Exists(firstSource));
            Assert.AreEqual(cleanupFails, Directory.Exists(secondSource));
            Assert.AreEqual(0, library.ChartPackagesPending.Count);
        });
    }
    /// <summary>
    /// 推定先のない先行パッケージは入力・警告を保留に残し、同じMD5を持つ後続の実導入を妨げる未実行ハッシュ予約を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void InstallPendingPackagesToEstimatedDestinations_EmptyDestinationPackageDoesNotReserveHashForLaterPackage()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string destinationDirectoryPath = Path.Combine(tempRootPath, "installed-r2-02");
            Directory.CreateDirectory(destinationDirectoryPath);
            string firstSourceDirectoryPath = Path.Combine(tempRootPath, "pending-empty-destination");
            string secondSourceDirectoryPath = Path.Combine(tempRootPath, "pending-valid-destination");
            string firstChartPath = CreateBmsFile(firstSourceDirectoryPath, "shared.bms", "#TITLE Shared");
            string secondSharedChartPath = CreateBmsFile(secondSourceDirectoryPath, "shared.bms", "#TITLE Shared");
            string secondUniqueChartPath = CreateBmsFile(secondSourceDirectoryPath, "unique.bms", "#TITLE Unique");
            ChartFile firstChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(firstChartPath));
            ChartFile secondSharedChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondSharedChartPath));
            ChartFile secondUniqueChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondUniqueChartPath));
            Assert.AreEqual(firstChart.Md5, secondSharedChart.Md5);

            ChartPackage firstPackage = ChartPackageTestExtensions.CreatePackage([firstChart]);
            firstPackage.path = firstSourceDirectoryPath;
            firstPackage.delete_parent = false;
            firstPackage.ChartEntries.Single().SetWarning(ChartWarning.CreateWithPathPair(ChartWarningKind.InstallEstimationAmbiguous, @"C:\Dest\A", @"C:\Dest\B"));
            string firstWarningDigest = ChartWarningTestHelpers.BuildDigestText(
                firstPackage.ChartEntries.Single());
            ChartPackage secondPackage = ChartPackageTestExtensions.CreatePackage([
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(secondSharedChart, destinationDirectoryPath),
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(secondUniqueChart, destinationDirectoryPath)]);
            secondPackage.path = secondSourceDirectoryPath;
            secondPackage.delete_parent = false;

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = destinationDirectoryPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([firstPackage, secondPackage]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(
                [firstPackage, secondPackage], new LibraryOperationNotices());

            Assert.IsTrue(File.Exists(Path.Combine(destinationDirectoryPath, "shared.bms")));
            Assert.IsTrue(File.Exists(Path.Combine(destinationDirectoryPath, "unique.bms")));
            Assert.IsTrue(File.Exists(firstChartPath));
            Assert.AreEqual(1, library.ChartPackagesPending.Count);
            Assert.AreSame(firstPackage, library.ChartPackagesPending.Single());
            Assert.AreEqual(string.Empty, firstPackage.ChartEntries.Single().Chart.InstallDestination);
            Assert.AreEqual(
                firstWarningDigest,
                ChartWarningTestHelpers.BuildDigestText(firstPackage.ChartEntries.Single()));

            string installedSharedPath = Path.Combine(destinationDirectoryPath, "shared.bms");
            string installedUniquePath = Path.Combine(destinationDirectoryPath, "unique.bms");
            Assert.IsTrue(library.BmsCharts.Any(file => string.Equals(file.Path, installedSharedPath, StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(library.BmsCharts.Any(file => string.Equals(file.Path, installedUniquePath, StringComparison.OrdinalIgnoreCase)));
            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", installedSharedPath));
            Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", installedUniquePath));
            Assert.IsTrue(result.SessionReceipt.DurableCommit);
            Assert.IsFalse(result.FailedPackages.Contains(secondPackage));
        });
    }
    /// <summary>
    /// 複数の物理準備後にDB反映が失敗したら保存行と一覧・索引を部分公開せず、準備済み出力を回復候補へ残し、確定前の部分成功を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void InstallPendingPackagesToEstimatedDestinations_CanonicalApplyFailureKeepsPreparedTargetsWithoutPartialPublication()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string installRootPath = Path.Combine(tempRootPath, "estimated-prefix-installed");
            string firstSourceDirectoryPath = Path.Combine(tempRootPath, "estimated-prefix-first");
            string secondSourceDirectoryPath = Path.Combine(tempRootPath, "estimated-prefix-second");
            string thirdSourceDirectoryPath = Path.Combine(tempRootPath, "estimated-prefix-third");
            string firstDestinationDirectoryPath = Path.Combine(installRootPath, "D1");
            Directory.CreateDirectory(firstDestinationDirectoryPath);
            string secondDestinationDirectoryPath = Path.Combine(installRootPath, "D2");
            Directory.CreateDirectory(secondDestinationDirectoryPath);
            string thirdDestinationDirectoryPath = firstDestinationDirectoryPath;
            string firstChartPath = CreateBmsFileWithResources(
                firstSourceDirectoryPath, "first.bms", "#TITLE Estimated Prefix First", "first-resource");
            string secondChartPath = CreateBmsFileWithResources(
                secondSourceDirectoryPath, "second.bms", "#TITLE Estimated Prefix Second", "second-resource");
            string thirdChartPath = CreateBmsFileWithResources(
                thirdSourceDirectoryPath, "third.bms", "#TITLE Estimated Prefix Third", "third-resource");
            string secondDestinationChartPath = Path.Combine(secondDestinationDirectoryPath, "second.bms");

            using (LR2SongDBExtended seedSongDb = databaseScope.OpenSongWrite(songDbPath))
            {
                string escapedSecondDestinationChartPath = secondDestinationChartPath.Replace("'", "''");
                seedSongDb.Execute(
                    "CREATE TRIGGER fail_second_estimated_install_target BEFORE INSERT ON song WHEN NEW.path = '"
                    + escapedSecondDestinationChartPath
                    + "' BEGIN SELECT RAISE(ABORT, 'forced second estimated-install target failure'); END;");
            }

            ChartPackage firstPackage = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(firstChartPath)),
                    firstDestinationDirectoryPath));
            ChartPackage secondPackage = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondChartPath)),
                    secondDestinationDirectoryPath));
            ChartPackage thirdPackage = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(thirdChartPath)),
                    thirdDestinationDirectoryPath));
            firstPackage.path = firstSourceDirectoryPath;
            secondPackage.path = secondSourceDirectoryPath;
            thirdPackage.path = thirdSourceDirectoryPath;
            firstPackage.delete_parent = secondPackage.delete_parent = thirdPackage.delete_parent = false;

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installRootPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([firstPackage, secondPackage, thirdPackage]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            LibraryResourceIndexOwner resourceOwner = LibraryResourceIndexTestSupport.GetOwner(library);
            resourceOwner.Replace(LibraryResourceIndex.CreateFromCanonicalArrays(
                [], [], [], [], [], [], [], new Dictionary<uint, string[]>(), new Dictionary<uint, string[]>(), new Dictionary<uint, string[]>()));
            LibraryResourceIndexSnapshot before = resourceOwner.CaptureSnapshot();

            PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(
                [firstPackage, secondPackage, thirdPackage], new LibraryOperationNotices());

            Assert.IsFalse(result.SessionReceipt.DurableCommit);
            Assert.AreEqual(new LibraryMutationSessionApplyCounts
            {
                InstalledTargetApplyCount = 1
            }, result.SessionReceipt.ApplyCounts);
            Assert.IsTrue(result.SessionReceipt.HasRequiredFailure);
            Assert.IsNotNull(result.SessionReceipt.ApplyFailure);
            Assert.IsFalse(result.SessionReceipt.ManualRecoveryRequired);
            Assert.AreEqual(0, result.FailedPackages.Count);
            Assert.AreEqual(3, library.ChartPackagesPending.Count);
            Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
            string firstDestinationChartPath = Path.Combine(firstDestinationDirectoryPath, "first.bms");
            string thirdDestinationChartPath = Path.Combine(thirdDestinationDirectoryPath, "third.bms");
            Assert.IsTrue(File.Exists(firstDestinationChartPath));
            Assert.IsTrue(File.Exists(secondDestinationChartPath));
            Assert.IsTrue(File.Exists(thirdDestinationChartPath));
            CollectionAssert.IsSubsetOf(
                new[] { firstDestinationChartPath, secondDestinationChartPath, thirdDestinationChartPath },
                result.SessionReceipt.CandidatePaths.ToArray());

            LibraryResourceIndexSnapshot after = resourceOwner.CaptureSnapshot();
            Assert.AreEqual(before.Generation, after.Generation);
            Assert.AreEqual(0, after.DirectoryLookupCache.Count);
            AssertResourceCandidates(after, "first-resource");
            AssertResourceCandidates(after, "second-resource");
            AssertResourceCandidates(after, "third-resource");
            foreach (string resourceKey in new[] { "first-resource", "second-resource", "third-resource" })
            {
                AssertResourceCandidates(before, resourceKey);
            }
            Assert.AreEqual(0, before.DirectoryLookupCache.Count);
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 },
                File.ReadAllBytes(Path.Combine(firstDestinationDirectoryPath, "first-resource.wav")));
            Assert.IsTrue(File.Exists(Path.Combine(firstDestinationDirectoryPath, "first-resource.png")));
            Assert.IsTrue(File.Exists(Path.Combine(firstDestinationDirectoryPath, "first-resource.mp4")));
            Assert.IsTrue(File.Exists(thirdChartPath));

            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(
                0,
                verifySongDb.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    Path.Combine(firstDestinationDirectoryPath, "first.bms")));
            Assert.AreEqual(
                0,
                verifySongDb.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    secondDestinationChartPath));
            Assert.AreEqual(
                0,
                verifySongDb.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    Path.Combine(thirdDestinationDirectoryPath, "third.bms")));
            Assert.AreEqual(firstSourceDirectoryPath, firstPackage.path, ignoreCase: true);
            Assert.AreEqual(secondSourceDirectoryPath, secondPackage.path, ignoreCase: true);
            Assert.AreEqual(thirdSourceDirectoryPath, thirdPackage.path, ignoreCase: true);
        });
    }
    /// <summary>
    /// 先行の物理成功だけを後続重複判定へ使い、後のDB失敗では保留・元入力と回復候補を保ち、同一譜面を二度物理導入する誤りを検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void InstallPendingPackagesToEstimatedDestinations_UsesPhysicalSuccessOverlayBeforeCanonicalApplyFailure()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string destinationDirectoryPath = Path.Combine(tempRootPath, "estimated-retry-installed");
            Directory.CreateDirectory(destinationDirectoryPath);
            string firstSourceDirectoryPath = Path.Combine(tempRootPath, "estimated-retry-first");
            string secondSourceDirectoryPath = Path.Combine(tempRootPath, "estimated-retry-second");
            string firstChartPath = CreateBmsFile(firstSourceDirectoryPath, "first.bms", "#TITLE Estimated Retry");
            string secondChartPath = CreateBmsFile(secondSourceDirectoryPath, "second.bms", "#TITLE Estimated Retry");
            ChartFile firstChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(firstChartPath));
            ChartFile secondChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondChartPath));
            Assert.AreEqual(firstChart.Md5, secondChart.Md5);
            string firstDestinationChartPath = Path.Combine(destinationDirectoryPath, "first.bms");
            string secondDestinationChartPath = Path.Combine(destinationDirectoryPath, "second.bms");

            using (LR2SongDBExtended seedSongDb = databaseScope.OpenSongWrite(songDbPath))
            {
                string escapedFirstDestinationChartPath = firstDestinationChartPath.Replace("'", "''");
                seedSongDb.Execute(
                    "CREATE TRIGGER fail_first_estimated_retry_target BEFORE INSERT ON song WHEN NEW.path = '"
                    + escapedFirstDestinationChartPath
                    + "' BEGIN SELECT RAISE(ABORT, 'forced first estimated-retry target failure'); END;");
            }

            ChartPackage firstPackage = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(firstChart, destinationDirectoryPath));
            ChartPackage secondPackage = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(secondChart, destinationDirectoryPath));
            firstPackage.path = firstSourceDirectoryPath;
            secondPackage.path = secondSourceDirectoryPath;
            firstPackage.delete_parent = secondPackage.delete_parent = false;

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = destinationDirectoryPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([firstPackage, secondPackage]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(
                [firstPackage, secondPackage], new LibraryOperationNotices());

            Assert.IsFalse(result.SessionReceipt.DurableCommit);
            Assert.IsTrue(result.SessionReceipt.HasRequiredFailure);
            Assert.IsNotNull(result.SessionReceipt.ApplyFailure);
            Assert.IsFalse(result.SessionReceipt.ManualRecoveryRequired);
            Assert.AreEqual(0, result.FailedPackages.Count);
            Assert.AreEqual(2, library.ChartPackagesPending.Count);
            Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
            Assert.IsTrue(File.Exists(firstDestinationChartPath));
            Assert.IsFalse(File.Exists(secondDestinationChartPath));
            Assert.IsTrue(File.Exists(firstChartPath));
            Assert.IsTrue(File.Exists(secondChartPath));
            CollectionAssert.Contains(result.SessionReceipt.CandidatePaths.ToArray(), firstDestinationChartPath);

            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(0, verifySongDb.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", firstDestinationChartPath));
            Assert.AreEqual(0, verifySongDb.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", secondDestinationChartPath));
        });
    }
    /// <summary>
    /// 先行導入の元入力片付けが失敗しても、後続の新規譜面または資源のみを再判定して確定し、片付け失敗を元の分類で終端へ残すことを確認する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    // falseは資源のみ、trueは未所持の独立譜面も含む後続入力。
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InstallPendingPackagesToEstimatedDestinations_ReevaluatesResourceOnlyAfterEarlierPhysicalSuccess(
        bool includeUniqueChart)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string destinationDirectoryPath = Path.Combine(tempRootPath, "estimated-resource-only-after-commit");
            string firstPendingDirectoryPath = Path.Combine(tempRootPath, "estimated-resource-only-first");
            string secondPendingDirectoryPath = Path.Combine(tempRootPath, "estimated-resource-only-second");
            Directory.CreateDirectory(destinationDirectoryPath);
            Directory.CreateDirectory(firstPendingDirectoryPath);
            Directory.CreateDirectory(secondPendingDirectoryPath);
            string firstBmsonPath = Path.Combine(firstPendingDirectoryPath, "chart.bmson");
            string secondBmsonPath = Path.Combine(secondPendingDirectoryPath, "chart.bmson");
            string secondUniqueBmsonPath = Path.Combine(secondPendingDirectoryPath, "unique.bmson");
            string secondResourcePath = Path.Combine(secondPendingDirectoryPath, "sound.wav");
            if (includeUniqueChart)
            {
                File.WriteAllText(firstBmsonPath, "{}");
                File.WriteAllText(secondBmsonPath, "{}");
                File.WriteAllText(secondUniqueBmsonPath, CreateBmsonJsonWithSound("unique.wav"));
            }
            else
            {
                string sharedBmson = CreateBmsonJsonWithSound("sound.wav");
                File.WriteAllText(firstBmsonPath, sharedBmson);
                File.WriteAllText(secondBmsonPath, sharedBmson);
                File.WriteAllText(secondResourcePath, "resource");
            }

            ChartFile firstSourceChart = (ChartTestValues.ReadBmson(firstBmsonPath));
            ChartFile? uniqueSourceChart = includeUniqueChart
                ? (ChartTestValues.ReadBmson(secondUniqueBmsonPath))
                : null;
            Assert.IsFalse(string.IsNullOrWhiteSpace(firstSourceChart?.Md5));
            if (includeUniqueChart)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(uniqueSourceChart?.Md5));
            }
            string sharedMd5 = firstSourceChart.Md5;
            string sharedSha256 = firstSourceChart.Sha256;
            ChartFile firstBmson = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = firstBmsonPath,
                Folder = firstPendingDirectoryPath,
                RawTitle = "Shared",
                RawArtist = "Artist",
                Md5 = sharedMd5,
                Sha256 = sharedSha256
            };
            ChartFile secondBmson = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = secondBmsonPath,
                Folder = secondPendingDirectoryPath,
                RawTitle = "Shared",
                RawArtist = "Artist",
                Md5 = sharedMd5,
                Sha256 = sharedSha256
            };
            ChartFile secondUniqueBmson = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = secondUniqueBmsonPath,
                Folder = secondPendingDirectoryPath,
                RawTitle = "Unique",
                RawArtist = "Artist",
                Md5 = uniqueSourceChart?.Md5 ?? "abcdefabcdefabcdefabcdefabcdefab",
                Sha256 = uniqueSourceChart?.Sha256 ?? "abcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcd"
            };
            var firstEntry = PackageChartEntry.FromChart(
                (firstBmson));
            firstEntry.ApplyInstallDestinationMetadata(destinationDirectoryPath, "Shared", "Artist");
            var secondEntry = PackageChartEntry.FromChart(
                (secondBmson));
            secondEntry.ApplyInstallDestinationMetadata(destinationDirectoryPath, "Shared", "Artist");
            var secondUniqueEntry = PackageChartEntry.FromChart(
                (secondUniqueBmson));
            secondUniqueEntry.ApplyInstallDestinationMetadata(destinationDirectoryPath, "Unique", "Artist");
            var firstPackage = ChartPackage.FromChartEntries([firstEntry]);
            firstPackage.path = firstPendingDirectoryPath;
            firstPackage.delete_parent = false;
            var secondPackage = ChartPackage.FromChartEntries(
                includeUniqueChart
                    ? [secondEntry, secondUniqueEntry]
                    : [secondEntry]);
            secondPackage.path = secondPendingDirectoryPath;
            secondPackage.delete_parent = false;

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new FailingDestinationDeleteFileMutationService(firstBmsonPath),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = destinationDirectoryPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = true,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([firstPackage, secondPackage]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(
                [firstPackage, secondPackage], new LibraryOperationNotices());

            string installedBmsonPath = Path.Combine(destinationDirectoryPath, "chart.bmson");
            Assert.IsTrue(File.Exists(installedBmsonPath));
            if (includeUniqueChart)
            {
                Assert.IsTrue(File.Exists(Path.Combine(destinationDirectoryPath, "unique.bmson")));
            }
            else
            {
                Assert.IsTrue(File.Exists(Path.Combine(destinationDirectoryPath, "sound.wav")));
            }
            Assert.IsTrue(File.Exists(firstBmsonPath));
            if (includeUniqueChart)
            {
                Assert.IsFalse(Directory.Exists(secondPendingDirectoryPath));
            }
            else
            {
                // 先行パッケージが独立した保存済みコピーを持つため、
                // 資源のみ導入でもその照合を根拠に元譜面を片付ける。
                Assert.IsFalse(Directory.Exists(secondPendingDirectoryPath));
                Assert.IsFalse(File.Exists(secondBmsonPath));
            }
            Assert.AreEqual(0, library.ChartPackagesPending.Count);
            Assert.IsTrue(result.PendingPackagesToRemove.Contains(firstPackage));
            Assert.IsTrue(result.PendingPackagesToRemove.Contains(secondPackage));
            Assert.IsTrue(result.SessionReceipt.DurableCommit);
            Assert.IsTrue(result.SessionReceipt.CompletedWithCleanupFailure);
            Assert.IsFalse(result.SessionReceipt.HasRequiredFailure);
            Assert.IsFalse(result.SessionReceipt.HasDurableFinalizationFailure);
            Assert.IsNotNull(result.SessionReceipt.CleanupFailure);
            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>(
                "SELECT COUNT(1) FROM bmson_song WHERE path = ?;",
                installedBmsonPath));
            if (includeUniqueChart)
            {
                Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM bmson_song WHERE path = ?;",
                    Path.Combine(destinationDirectoryPath, "unique.bmson")));
            }
        });
    }
    /// <summary>直下と子に全既所持譜面を持つpackageの資源だけを共通根へ上書きし、譜面bytes・MD5・所持件数とDBを保持して保留を解除します。「新規」の表示パッケージが直下と子階層の対応譜面を含むこと、譜面再登録がないことを検出します。</summary>
    /// <remarks>実FS・SQLiteと本番の資源上書き入口を接続します。相対構成の条件網羅・複数所持先の拒否はInstalledOnlyResourceOverwriteValidationTestsへ分担します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OverwritePendingInstalledOnlyPackagesResources_PreservesChartsAndUpdatesChildResourceAtPackageRoot(bool childText)
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDbPath, root) =>
        {
            string songRoot = Path.Combine(root, "Song");
            string inputRoot = Path.Combine(root, "Pack");
            const string rootBody = "#TITLE Song\n#ARTIST Artist\n#STAGEFILE cover.png\n";
            const string childBody = "#TITLE Song\n#ARTIST Artist\n#WAV01 tone.wav\n#00111:01\n";
            string installedRootPath = CreateBmsFile(songRoot, "root-old.bms", rootBody);
            string installedChildPath = CreateBmsFile(Path.Combine(songRoot, "sub"), "child-old.bms", childBody);
            string inputRootPath = CreateBmsFile(inputRoot, "root-old.bms", rootBody);
            string inputChildPath = CreateBmsFile(Path.Combine(inputRoot, "sub"), "child-old.bms", childBody);
            byte[] originalRootBytes = File.ReadAllBytes(installedRootPath);
            byte[] originalChildBytes = File.ReadAllBytes(installedChildPath);
            File.WriteAllBytes(Path.Combine(songRoot, "cover.png"), [7, 8]);
            File.WriteAllBytes(Path.Combine(inputRoot, "cover.png"), [7, 8]);
            File.WriteAllBytes(Path.Combine(songRoot, "sub", "tone.wav"), [1]);
            File.WriteAllBytes(Path.Combine(inputRoot, "sub", "tone.wav"), [2, 3, 4]);
            File.WriteAllText(Path.Combine(childText ? Path.Combine(inputRoot, "sub") : inputRoot, "notes.txt"), "documentation");
            Directory.CreateDirectory(Path.Combine(inputRoot, "directory.txt"));
            File.WriteAllText(Path.Combine(inputRoot, "directory.txt", "keep.wav"), "resource");
            ChartFile installedRoot = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedRootPath)) with { Txt = 0 };
            ChartFile installedChild = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedChildPath)) with { Txt = 0 };
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(inputRootPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(inputChildPath))]);
            package.path = inputRoot;
            package.delete_parent = false;
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, seedSongDb =>
            {
                seedSongDb.CreateTable<LR2SongDBExtended.install>();
                seedSongDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(installedRoot), typeof(LR2SongDB.song));
                seedSongDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(installedChild), typeof(LR2SongDB.song));
                seedSongDb.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
            });
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new RealFileMutationService(),
                new RecordingDialogService(), new TestUiScheduler(() => null), () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [installedRoot, installedChild],
                ChartPackagesPending = CreatePackageCollection([package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            installedRoot = library.BmsCharts.Single(chart => chart.Path == installedRootPath);
            installedChild = library.BmsCharts.Single(chart => chart.Path == installedChildPath);
            var priorMembership = ChartPackage.FromChartEntries([PackageChartEntry.FromChart(installedRoot), PackageChartEntry.FromChart(installedChild)]);
            library.ChartPackagesInstalled = CreatePackageCollection([priorMembership]);
            PendingInstalledOnlyResourceOverwriteResult result = library.OverwritePendingInstalledOnlyPackagesResources([package], new LibraryOperationNotices());

            Assert.AreEqual(1, result.SucceededInstall);
            Assert.AreEqual(0, result.Failed);
            Assert.IsTrue(result.HasDurableCommit);
            Assert.AreEqual(0, library.ChartPackagesPending.Count);
            Assert.AreEqual(2, library.ChartPackagesInstalled.Count);
            CollectionAssert.AreEqual(new byte[] { 2, 3, 4 }, File.ReadAllBytes(Path.Combine(songRoot, "sub", "tone.wav")));
            CollectionAssert.AreEqual(originalRootBytes, File.ReadAllBytes(installedRootPath));
            CollectionAssert.AreEqual(originalChildBytes, File.ReadAllBytes(installedChildPath));
            Assert.IsFalse(Directory.Exists(Path.Combine(songRoot, "sub", "sub")));
            Assert.AreEqual(2, library.BmsCharts.Count);
            Assert.AreEqual(installedRoot.Md5, library.BmsCharts.Single(chart => chart.Path == installedRootPath).Md5);
            Assert.AreEqual(installedChild.Md5, library.BmsCharts.Single(chart => chart.Path == installedChildPath).Md5);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
            Assert.AreEqual(2, db.Table<LR2SongDB.song>().Count());
            Assert.AreEqual(installedRoot.Md5, db.Find<LR2SongDB.song>(installedRootPath).hash);
            Assert.AreEqual(installedChild.Md5, db.Find<LR2SongDB.song>(installedChildPath).hash);
            foreach (ChartFile before in new[] { installedRoot, installedChild })
            {
                int expectedTxt = (before.Path == installedChildPath) == childText ? 1 : 0;
                ChartFile current = library.BmsCharts.Single(chart => chart.Path == before.Path);
                Assert.AreSame(before.Token, current.Token);
                Assert.AreEqual(expectedTxt, current.Txt);
                Assert.AreEqual(expectedTxt, db.Find<LR2SongDB.song>(before.Path).txt);
                PackageChartEntry[] memberships = [.. library.ChartPackagesInstalled.SelectMany(value => value.ChartEntries).Where(entry => entry.Chart.Token == before.Token)];
                // 既存の所属と、資源のみ導入の表示パッケージ（子階層の対応譜面を含む）の二つに所属します。
                Assert.AreEqual(2, memberships.Length);
                Assert.IsTrue(memberships.All(entry => entry.Chart.Txt == expectedTxt));
            }
            ChartPackage displayPackage = library.ChartPackagesInstalled.Single(value => !ReferenceEquals(value, priorMembership));
            CollectionAssert.AreEquivalent(
                new[] { installedRootPath, installedChildPath },
                displayPackage.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
        });
    }

    /// <summary>
    /// 資源導入・片付けのみのDB反映が失敗したら準備件数を成功として公開せず、保留行・入力と回復候補を保持して、未確定成功件数の漏出を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    // falseは資源上書き、trueは元入力の片付けだけをDB反映失敗の対象にする。
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OverwritePendingInstalledOnlyPackagesResources_CanonicalFailureDoesNotPublishSuccessCounts(
        bool cleanupOnly)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, root) =>
        {
            string installedDirectory = Path.Combine(root, "installed");
            string pendingDirectory = Path.Combine(root, "pending");
            const string chartBody = "#TITLE Resource Overwrite Failure";
            string installedChartPath = CreateBmsFile(installedDirectory, "chart.bms", chartBody);
            string pendingChartPath = CreateBmsFile(pendingDirectory, "chart.bms", chartBody);
            ChartFile installedChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedChartPath));
            ChartFile pendingChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingChartPath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingChart]);
            pendingPackage.path = pendingDirectory;
            pendingPackage.delete_parent = false;
            string pendingResourcePath = Path.Combine(pendingDirectory, "sound.wav");
            string installedResourcePath = Path.Combine(installedDirectory, "sound.wav");
            if (!cleanupOnly)
            {
                File.WriteAllBytes(pendingResourcePath, [1, 2, 3]);
            }
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, seedSongDb =>
            {
                seedSongDb.CreateTable<LR2SongDBExtended.install>();
                seedSongDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(installedChart), typeof(LR2SongDB.song));
                seedSongDb.InsertOrReplace(pendingPackage, typeof(LR2SongDBExtended.install));
                seedSongDb.Execute(
                    "CREATE TRIGGER fail_resource_overwrite_install_delete BEFORE DELETE ON install "
                    + "BEGIN SELECT RAISE(ABORT, 'resource-overwrite-canonical-marker'); END;");
            });
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    DeletePendingPackageSourceAfterInstall = true
                })
            {
                BmsCharts = [installedChart],
                ChartPackagesPending = CreatePackageCollection([pendingPackage]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            PendingInstalledOnlyResourceOverwriteResult result =
                library.OverwritePendingInstalledOnlyPackagesResources([pendingPackage], new LibraryOperationNotices());

            Assert.AreEqual(1, result.Processed);
            Assert.AreEqual(0, result.SucceededInstall);
            Assert.AreEqual(0, result.SucceededCleanupOnly);
            Assert.AreEqual(0, result.Failed, "canonical failure を架空の item failure に置き換えません。");
            Assert.IsFalse(result.HasDurableCommit);
            Assert.IsNotNull(result.SessionReceipt);
            Assert.IsTrue(result.SessionReceipt.HasRequiredFailure);
            Assert.IsNotNull(result.SessionReceipt.ApplyFailure);
            StringAssert.Contains(result.SessionReceipt.ApplyFailure.Message, "resource-overwrite-canonical-marker");
            Assert.AreSame(pendingPackage, library.ChartPackagesPending.Single());
            Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
            Assert.IsTrue(File.Exists(pendingChartPath));
            if (!cleanupOnly)
            {
                Assert.IsTrue(File.Exists(pendingResourcePath));
                Assert.IsTrue(File.Exists(installedResourcePath));
                CollectionAssert.Contains(result.RecoveryPaths.ToArray(), installedResourcePath);
            }
            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>(
                "SELECT COUNT(1) FROM install WHERE path = ?;", pendingDirectory));
            Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>(
                "SELECT COUNT(1) FROM song WHERE path = ?;", installedChartPath));
        });
    }

    /// <summary>
    /// 資源導入後の項目通知と保留集合通知が失敗しても永続確定・資源・所属を保ち、後続の導入済み集合通知へ到達することを確認する。
    /// 通知失敗による必須反映失敗への誤分類と、集合通知の延期scopeを完了しない誤りを検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void InstallPendingPackagesToEstimatedDestinations_SubscriberFailureDoesNotReclassifyCommittedInstall()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string destinationDirectoryPath = Path.Combine(tempRootPath, "installed-subscriber-failure");
            string pendingDirectoryPath = Path.Combine(tempRootPath, "pending-subscriber-failure");
            Directory.CreateDirectory(destinationDirectoryPath);
            Directory.CreateDirectory(pendingDirectoryPath);
            string installedBmsonPath = Path.Combine(destinationDirectoryPath, "chart.bmson");
            string pendingBmsonPath = Path.Combine(pendingDirectoryPath, "chart.bmson");
            string pendingResourcePath = Path.Combine(pendingDirectoryPath, "sound.wav");
            File.WriteAllText(installedBmsonPath, "{}");
            File.WriteAllText(pendingBmsonPath, "{}");
            File.WriteAllText(pendingResourcePath, "resource");
            ChartFile installedBmson = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = installedBmsonPath,
                Folder = destinationDirectoryPath,
                RawTitle = "Installed",
                Md5 = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee",
                Sha256 = new string('f', 64)
            };
            ChartFile pendingBmson = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = pendingBmsonPath,
                Folder = pendingDirectoryPath,
                RawTitle = "Pending",
                Md5 = installedBmson.Md5,
                Sha256 = installedBmson.Sha256
            };
            var pendingEntry = PackageChartEntry.FromChart(
                (pendingBmson));
            pendingEntry.ApplyInstallDestinationMetadata(destinationDirectoryPath, "Installed", "Artist");
            var pendingPackage = ChartPackage.FromChartEntries([pendingEntry]);
            pendingPackage.path = pendingDirectoryPath;
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null))
            {
                BmsCharts = null,
                BmsonCharts = [installedBmson],
                ChartPackagesPending = CreatePackageCollection([pendingPackage]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            Exception? packageEntryInspectionFailure = null;
            bool subscriberFailureReached = false;
            bool pendingCollectionSubscriberFailureReached = false;
            bool installedCollectionNotificationAfterSubscriberFailure = false;
            System.ComponentModel.PropertyChangedEventHandler handler = (_, _) =>
            {
                try
                {
                    AssertLibraryGateIsNotHeldByCurrentThread(library, "rwlockBMSFilesInitializedAll");
                    AssertLibraryGateIsNotHeldByCurrentThread(library, "rwlockPendingInstallCharts");
                    AssertLibraryGateIsNotHeldByCurrentThread(library, "rwlockBMSFiles");
                }
                catch (Exception exception)
                {
                    packageEntryInspectionFailure ??= exception;
                }
                if (File.Exists(Path.Combine(destinationDirectoryPath, "sound.wav")))
                {
                    subscriberFailureReached = true;
                    throw new InvalidOperationException("subscriber publication failed");
                }
            };
            System.ComponentModel.PropertyChangedEventHandler libraryHandler = (_, args) =>
            {
                if (args.PropertyName == nameof(BMSLibrary.ChartPackagesPending))
                {
                    pendingCollectionSubscriberFailureReached = true;
                    throw new InvalidOperationException("pending collection subscriber publication failed");
                }
                if (args.PropertyName == nameof(BMSLibrary.ChartPackagesInstalled))
                {
                    installedCollectionNotificationAfterSubscriberFailure |=
                        subscriberFailureReached && pendingCollectionSubscriberFailureReached;
                }
            };
            pendingEntry.PropertyChanged += handler;
            library.PropertyChanged += libraryHandler;
            try
            {
                PendingInstallBatchResult result =
                    library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([pendingPackage], new LibraryOperationNotices());

                Assert.IsNull(
                    packageEntryInspectionFailure,
                    packageEntryInspectionFailure?.ToString());
                Assert.IsTrue(subscriberFailureReached);
                Assert.IsTrue(pendingCollectionSubscriberFailureReached);
                Assert.IsTrue(installedCollectionNotificationAfterSubscriberFailure);
                Assert.IsTrue(result.SessionReceipt.DurableCommit);
                Assert.IsFalse(result.SessionReceipt.HasRequiredFailure);
                Assert.IsFalse(result.SessionReceipt.HasDurableFinalizationFailure);
                Assert.IsFalse(result.SessionReceipt.ManualRecoveryRequired);
                Assert.IsFalse(result.SessionReceipt.CompletedWithCleanupFailure);
                Assert.AreEqual(0, library.ChartPackagesPending.Count);
                Assert.AreEqual(1, library.ChartPackagesInstalled.Count);
                Assert.IsTrue(File.Exists(Path.Combine(destinationDirectoryPath, "sound.wav")));
            }
            finally
            {
                pendingEntry.PropertyChanged -= handler;
                library.PropertyChanged -= libraryHandler;
            }
        });
    }
    /// <summary>
    /// 譜面索引が空でも登録ルート自身・子孫を自動導入から除外し、単独動作とLR2設定の双方でFS・DBを変える再導入を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    // 第一値でLR2基点かBMS基点を選び、第二値で基点自身・配下フォルダ・配下ファイルを区別する。
    [TestMethod]
    [DataRow(false, "root")]
    [DataRow(false, "directory")]
    [DataRow(false, "file")]
    [DataRow(true, "directory")]
    public void InstallChartPackagesAuto_ExcludesRegisteredRootsWithoutChartIndex(
        bool useLr2,
        string sourceKind)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string registeredRoot = Path.Combine(tempRootPath, "Library");
            string rootChartPath = CreateBmsFile(registeredRoot, "root.bms", "#TITLE Root");
            string nestedDirectory = Path.Combine(registeredRoot, "Song");
            string nestedChartPath = CreateBmsFile(nestedDirectory, "chart.bms", "#TITLE Nested");
            File.WriteAllText(Path.Combine(nestedDirectory, "readme.txt"), "Keep the single-file drop separate.");
            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.CreateTable<LR2SongDBExtended.install>();
            }

            LR2Config? config = null;
            if (useLr2)
            {
                string configDirectory = Path.Combine(tempRootPath, "LR2files", "Config");
                Directory.CreateDirectory(configDirectory);
                string configPath = Path.Combine(configDirectory, "config.xml");
                new XDocument(new XElement("config",
                    new XElement("jukebox", new XElement("path", registeredRoot))))
                    .Save(configPath);
                config = TestLr2ConfigFactory.Load(configPath);
            }
            Lr2ConfigOwner? configOwner = config == null ? null : new Lr2ConfigOwner(config);
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                configOwner,
                null!,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = useLr2,
                    KeepInstallablePackagesPending = true
                });
            library.BmsCharts = [];
            library.FixtureSettings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize(useLr2 ? [] : [registeredRoot]);
            string sourcePath = sourceKind switch
            {
                "root" => registeredRoot,
                "directory" => nestedDirectory,
                _ => nestedChartPath
            };

            PackageInstallCommandResult installed = library.InstallChartPackagesAutoWithProgressAsync([sourcePath], CancellationToken.None, new RecordingPackageInstallProgressWriter(), new LibraryOperationNotices()).GetAwaiter().GetResult();

            Assert.AreEqual(0, installed.RegisteredPackages.Count);
            Assert.AreEqual(0, library.ChartPackagesPending.Count);
            Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
            Assert.AreEqual(0, new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).LoadInstallPackages().Count);
            Assert.IsTrue(File.Exists(rootChartPath));
            Assert.IsTrue(File.Exists(nestedChartPath));
        });
    }
    /// <summary>
    /// 主ハッシュだけを温めた状態から強制導入し、実FS・DB・現在索引へ新譜面を一度反映して過去索引は保ち、更新漏れと二重加算を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void ForceInstallPendingPackages_UpdatesPrimaryLookupThroughLibraryInstall()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, tempRootPath) =>
        {
            string installRootPath = Path.Combine(tempRootPath, "PrimaryOnlyInstalled");
            string existingDirectoryPath = Path.Combine(installRootPath, "Existing");
            string sourceDirectoryPath = Path.Combine(tempRootPath, "PrimaryOnlySource");
            string existingPath = CreateBmsFile(existingDirectoryPath, "existing.bms", "#TITLE Existing");
            string sourcePath = CreateBmsFile(sourceDirectoryPath, "added.bms", "#TITLE Primary Only Added");
            ChartFile existing = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(existingPath));
            ChartFile source = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourcePath));
            using (LR2SongDBExtended seedSongDb = databaseScope.OpenSongWrite(songDbPath))
            {
                seedSongDb.InsertOrReplace(
                    ChartSongStorageMapping.ToBmsRow(existing),
                    typeof(LR2SongDB.song));
            }

            ChartPackage package = ChartPackageTestExtensions.CreatePackage([source]);
            package.path = sourceDirectoryPath;
            package.delete_parent = false;
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installRootPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [existing],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            BMSLibrary.InstalledPrimaryHashWarmupResult primaryWarmup =
                library.WarmInstalledPrimaryHashLookup("primary_only_before_install");
            Assert.AreEqual("installed_primary_hash", primaryWarmup.IndexName);
            Assert.IsFalse(primaryWarmup.FullDirectoryLookupInitialized);
            Assert.IsTrue(OwnedChartCollectionTestSupport.IsInstalledPrimaryHashLookupInitialized(library));
            Assert.IsFalse(OwnedChartCollectionTestSupport.IsInstalledChartLookupIndexInitialized(library));
            IPrimaryHashLookup oldPrimary =
                OwnedChartCollectionTestSupport.InvokeCreateInstalledChartKeySnapshotExcludingCharts(library, []);
            Assert.IsTrue(oldPrimary.ContainsPrimaryHash(existing.Md5));
            Assert.IsFalse(oldPrimary.ContainsPrimaryHash(source.Md5));

            LibraryMutationSessionReceipt receipt = library.ForceInstallPendingPackagesWithReceipt(
                [package],
                approveNormalInstallOverride: true,
                approvedNormalInstallOverridePackages: null, new LibraryOperationNotices());

            Assert.IsTrue(receipt.DurableCommit);
            Assert.IsFalse(receipt.HasRequiredFailure);
            Assert.IsFalse(receipt.HasDurableFinalizationFailure);
            Assert.AreEqual(0, library.ChartPackagesPending.Count);
            Assert.AreEqual(1, library.ChartPackagesInstalled.Count);
            ChartFile installed = library.BmsCharts.Single(file => file.Md5 == source.Md5);
            Assert.AreNotEqual(sourcePath, installed.Path);
            StringAssert.StartsWith(installed.Path, installRootPath);
            Assert.IsTrue(File.Exists(installed.Path));
            Assert.IsTrue(OwnedChartCollectionTestSupport.IsInstalledPrimaryHashLookupInitialized(library));

            // 実導入後のprimary所有と、導入前に捕捉したsnapshotの不変性を確認します。
            BMSLibrary.InstalledPrimaryHashWarmupResult updatedPrimary =
                library.WarmInstalledPrimaryHashLookup("primary_only_after_install");
            IPrimaryHashLookup currentPrimary =
                OwnedChartCollectionTestSupport.InvokeCreateInstalledChartKeySnapshotExcludingCharts(library, []);
            Assert.AreEqual(2, updatedPrimary.PrimaryHashCount);
            Assert.IsTrue(currentPrimary.ContainsPrimaryHash(existing.Md5));
            Assert.AreEqual(1, currentPrimary.GetPrimaryHashCount(source.Md5));
            Assert.IsTrue(oldPrimary.ContainsPrimaryHash(existing.Md5));
            Assert.IsFalse(oldPrimary.ContainsPrimaryHash(source.Md5));
            using (LR2SongDBExtended verifySongDbBeforeFull = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(1, verifySongDbBeforeFull.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    installed.Path));
                Assert.AreEqual(0, verifySongDbBeforeFull.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    sourcePath));
            }

            InstalledChartLookupIndexSnapshot installedLookup =
                OwnedChartCollectionTestSupport.InvokeCreateInstalledChartLookupSnapshot(library);
            Assert.IsTrue(installedLookup.ContainsPrimaryHash(existing.Md5));
            Assert.IsTrue(installedLookup.ContainsPrimaryHash(source.Md5));
            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>(
                "SELECT COUNT(1) FROM song WHERE path = ?;",
                installed.Path));
            Assert.AreEqual(0, verifySongDb.ExecuteScalar<int>(
                "SELECT COUNT(1) FROM song WHERE path = ?;",
                sourcePath));
        });
    }
    /// <summary>
    /// 明示した推定先の正確なパスへ導入し、既存譜面を保ってFS・DB・索引とパッケージを更新することで、確定先の不一致を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void InstallPendingPackagesToEstimatedDestinations_AddsExactTargetThroughLibraryInstall()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, tempRootPath) =>
        {
            string installRootPath = Path.Combine(tempRootPath, "ExactInstalled");
            string destinationDirectoryPath = Path.Combine(installRootPath, "Target");
            Directory.CreateDirectory(destinationDirectoryPath);
            string sourceDirectoryPath = Path.Combine(tempRootPath, "ExactSource");
            string oldDirectoryPath = Path.Combine(installRootPath, "Existing");
            string oldPath = CreateBmsFile(oldDirectoryPath, "chart.bms", "#TITLE Original");
            string addedPath = CreateBmsFile(sourceDirectoryPath, "added.bms", "#TITLE Replacement");
            ChartFile oldChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(oldPath));
            ChartFile addedChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(addedPath));
            Assert.AreNotEqual(oldChart.Md5, addedChart.Md5);
            using (LR2SongDBExtended seedSongDb = databaseScope.OpenSongWrite(songDbPath))
            {
                seedSongDb.InsertOrReplace(
                    ChartSongStorageMapping.ToBmsRow(oldChart),
                    typeof(LR2SongDB.song));
            }

            ChartPackage package = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                    addedChart,
                    destinationDirectoryPath));
            package.path = sourceDirectoryPath;
            package.delete_parent = false;
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installRootPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [oldChart],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            BMSLibrary.InstalledPrimaryHashWarmupResult primaryWarmup =
                library.WarmInstalledPrimaryHashLookup("exact_target_before_install");
            Assert.IsFalse(primaryWarmup.FullDirectoryLookupInitialized);
            Assert.IsFalse(OwnedChartCollectionTestSupport.IsInstalledChartLookupIndexInitialized(library));
            IPrimaryHashLookup oldPrimary =
                OwnedChartCollectionTestSupport.InvokeCreateInstalledChartKeySnapshotExcludingCharts(library, []);
            Assert.IsTrue(oldPrimary.ContainsPrimaryHash(oldChart.Md5));
            Assert.IsFalse(oldPrimary.ContainsPrimaryHash(addedChart.Md5));

            PendingInstallBatchResult result =
                library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], new LibraryOperationNotices());

            Assert.IsTrue(result.SessionReceipt.DurableCommit);
            Assert.IsFalse(result.SessionReceipt.HasRequiredFailure);
            Assert.IsFalse(result.SessionReceipt.HasDurableFinalizationFailure);
            Assert.AreEqual(0, result.FailedPackages.Count);
            Assert.AreEqual(
                2,
                library.BmsCharts.Count,
                string.Join("|", library.BmsCharts.Select(file => file.Path + ":" + file.Md5)));
            ChartFile installed = library.BmsCharts.Single(file => file.Md5 == addedChart.Md5);
            string expectedInstalledPath = Path.Combine(destinationDirectoryPath, "added.bms");
            Assert.AreEqual(expectedInstalledPath, installed.Path);
            Assert.AreEqual(addedChart.Md5, installed.Md5);
            Assert.IsTrue(File.Exists(expectedInstalledPath));
            Assert.IsTrue(library.BmsCharts.Any(file => file.Path == oldPath && file.Md5 == oldChart.Md5));
            // 推定先導入の確定結果をprimary lookupとDBから確認します。
            BMSLibrary.InstalledPrimaryHashWarmupResult updatedPrimary =
                library.WarmInstalledPrimaryHashLookup("exact_target_after_install");
            IPrimaryHashLookup currentPrimary =
                OwnedChartCollectionTestSupport.InvokeCreateInstalledChartKeySnapshotExcludingCharts(library, []);
            Assert.AreEqual(2, updatedPrimary.PrimaryHashCount);
            Assert.IsTrue(currentPrimary.ContainsPrimaryHash(oldChart.Md5));
            Assert.IsTrue(currentPrimary.ContainsPrimaryHash(addedChart.Md5));
            Assert.IsTrue(oldPrimary.ContainsPrimaryHash(oldChart.Md5));
            Assert.IsFalse(oldPrimary.ContainsPrimaryHash(addedChart.Md5));
            using (LR2SongDBExtended verifySongDbBeforeFull = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(1, verifySongDbBeforeFull.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    expectedInstalledPath));
                Assert.AreEqual(1, verifySongDbBeforeFull.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    oldPath));
            }
            InstalledChartLookupIndexSnapshot installedLookup =
                OwnedChartCollectionTestSupport.InvokeCreateInstalledChartLookupSnapshot(library);
            Assert.IsTrue(installedLookup.ContainsPrimaryHash(oldChart.Md5));
            Assert.IsTrue(installedLookup.ContainsPrimaryHash(addedChart.Md5));
            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>(
                "SELECT COUNT(1) FROM song WHERE path = ?;",
                expectedInstalledPath));
            Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>(
                "SELECT COUNT(1) FROM song WHERE path = ?;",
                oldPath));
            Assert.AreEqual(2, verifySongDb.Table<LR2SongDB.song>().Count());
            Assert.AreEqual(expectedInstalledPath, package.ChartEntries.Single().Chart.Path);
        });
    }
    /// <summary>先行成功と保護名衝突packageを同要求で導入し、全bytes・実DB/所持・保存済み保留解除を一回の必須反映へ揃えます。準備失敗や先行成功の巻戻しを検出します。</summary>
    /// <remarks>条件網羅は最終計画境界へ分担し、この代表は実ライブラリのFS/SQLite/受付終端へ接続します。</remarks>
    [TestMethod]
    public void InstallPendingPackages_ProtectedNamesPreserveWholeBatchAndStoredPendingRemoval()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDbPath, root) =>
        {
            string installedRoot = Path.Combine(root, "Installed");
            string firstSource = Path.Combine(root, "FirstSource");
            string protectedSource = Path.Combine(root, "ProtectedSource");
            string firstDestination = Path.Combine(installedRoot, "First");
            Directory.CreateDirectory(firstDestination);
            string protectedDestination = Path.Combine(installedRoot, "Protected");
            string oldPath = CreateBmsFile(Path.Combine(installedRoot, "Existing"), "old.bms", "#TITLE Existing");
            string firstPath = CreateBmsFile(firstSource, "first.bms", "#TITLE First");
            string protectedPath = CreateBmsFile(protectedSource, "protected.bms", "#TITLE Protected");
            ChartFile[] charts = new[] { oldPath, firstPath, protectedPath }.Select(path => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path))).ToArray();
            byte[][] chartBytes = new[] { oldPath, firstPath, protectedPath }.Select(File.ReadAllBytes).ToArray();
            WriteProtectedNameFile(protectedDestination, "readme.txt", [1], false);
            WriteProtectedNameFile(protectedSource, "readme.txt", [2, 3], true);
            WriteProtectedNameFile(protectedSource, "readme(1).txt", [4, 5, 6], true);
            string untouched = WriteProtectedNameFile(Path.Combine(root, "Unrelated"), "sentinel.bin", [7, 8], false);
            ChartPackage[] packages =
            [
                ChartPackageTestExtensions.CreatePackage(ChartPackageTestExtensions.CreateEntryWithInstallDestination(charts[1], firstDestination)),
                ChartPackageTestExtensions.CreatePackage(ChartPackageTestExtensions.CreateEntryWithInstallDestination(charts[2], protectedDestination))
            ];
            packages[0].path = firstSource;
            packages[1].path = protectedSource;
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.CreateTable<LR2SongDBExtended.install>();
                db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(charts[0]), typeof(LR2SongDB.song));
                foreach (ChartPackage package in packages) { db.InsertOrReplace(package, typeof(LR2SongDBExtended.install)); }
            });
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new RealFileMutationService(), new RecordingDialogService(),
                new TestUiScheduler(() => null), () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installedRoot,
                    EnableSmartComponentOverwrite = true,
                    KeepSmartOverwriteProtectedFilesByRenaming = true,
                    DeletePendingPackageSourceAfterInstall = false
                })
            {
                BmsCharts = [charts[0]],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection(packages),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            try
            {
                PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(packages, new LibraryOperationNotices());

                Assert.AreEqual(0, result.FailedPackages.Count, result.SessionReceipt.PrimaryFailure?.ToString());
                Assert.IsTrue(result.SessionReceipt.DurableCommit);
                Assert.IsFalse(result.SessionReceipt.HasRequiredFailure);
                Assert.IsFalse(result.SessionReceipt.HasDurableFinalizationFailure);
                Assert.AreEqual(1, result.SessionReceipt.ApplyCounts.InstalledTargetApplyCount);
                Assert.AreEqual(1, result.SessionReceipt.ApplyCounts.RequiredPublicationCount);
                Assert.AreEqual(0, library.ChartPackagesPending.Count);
                Assert.AreEqual(2, library.ChartPackagesInstalled.Count);
                string[] finalCharts = [oldPath, Path.Combine(firstDestination, "first.bms"), Path.Combine(protectedDestination, "protected.bms")];
                CollectionAssert.AreEquivalent(finalCharts, library.BmsCharts.Select(chart => chart.Path).ToArray());
                using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                {
                    CollectionAssert.AreEquivalent(finalCharts, db.Table<LR2SongDB.song>().Select(row => row.path).ToArray());
                    Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
                    for (int index = 0; index < finalCharts.Length; index++)
                    {
                        LR2SongDB.song row = db.Find<LR2SongDB.song>(finalCharts[index]);
                        Assert.IsNotNull(row);
                        Assert.AreEqual(charts[index].Md5, row.hash);
                        CollectionAssert.AreEqual(chartBytes[index], File.ReadAllBytes(finalCharts[index]));
                    }
                }
                AssertProtectedNameFiles(protectedDestination, new Dictionary<string, byte[]>
                {
                    ["protected.bms"] = chartBytes[2],
                    ["readme.txt"] = [1],
                    ["readme(1).txt"] = [4, 5, 6],
                    ["readme(2).txt"] = [2, 3]
                });
                Assert.IsFalse(Directory.Exists(firstSource));
                Assert.IsFalse(Directory.Exists(protectedSource));
                CollectionAssert.AreEqual(new byte[] { 7, 8 }, File.ReadAllBytes(untouched));
                Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable admission));
                admission.Dispose();
            }
            finally { library.RequestShutdown("protected-install-names"); }
        });
    }

    /// <summary>
    /// 同じ内容を別フォルダへ実導入すると所有者数だけ増やし、ハッシュ集合の版とプレイリスト集計を再利用して、不要な全体失効を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void ForceInstallPendingPackages_SameDigestAdditionKeepsHashVersionAndPlaylistSummaryCache()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, tempRootPath) =>
        {
            string installRootPath = Path.Combine(tempRootPath, "SameDigestInstalled");
            string initialDirectoryPath = Path.Combine(installRootPath, "Initial");
            string sourceDirectoryPath = Path.Combine(tempRootPath, "SameDigestSource");
            string initialPath = CreateBmsFile(initialDirectoryPath, "chart.bms", "#TITLE Same Digest");
            string sourcePath = Path.Combine(sourceDirectoryPath, "chart.bms");
            Directory.CreateDirectory(sourceDirectoryPath);
            File.Copy(initialPath, sourcePath, overwrite: true);
            ChartFile initialChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(initialPath));
            ChartFile sourceChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourcePath));
            Assert.AreEqual(initialChart.Md5, sourceChart.Md5);
            Assert.AreEqual(initialChart.Sha256, sourceChart.Sha256);
            using (LR2SongDBExtended seedSongDb = databaseScope.OpenSongWrite(songDbPath))
            {
                seedSongDb.InsertOrReplace(
                    ChartSongStorageMapping.ToBmsRow(initialChart),
                    typeof(LR2SongDB.song));
            }

            ChartPackage package = ChartPackageTestExtensions.CreatePackage([sourceChart]);
            package.path = sourceDirectoryPath;
            package.delete_parent = false;
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installRootPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [initialChart],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            OwnedChartHashIndexVersionedSnapshot initialHashes = library.GetOwnedChartHashIndexSnapshot();
            Assert.AreEqual(1, initialHashes.GetMd5OwnerCount(initialChart.Md5));
            Assert.AreEqual(1, initialHashes.GetSha256OwnerCount(initialChart.Sha256));
            Assert.IsFalse(OwnedChartCollectionTestSupport.IsInstalledPrimaryHashLookupInitialized(library));
            Assert.IsFalse(OwnedChartCollectionTestSupport.IsInstalledChartLookupIndexInitialized(library));

            var table = new BMSTable { playlist_id = 42 };
            table.entries = [PlaylistSummaryAggregationTestSupport.CreateEntry(initialChart.Md5, initialChart.Sha256)];
            var summaryOwner = new PlaylistCatalogSummaryOwner();
            PlaylistSummaryCountResult initialSummary = summaryOwner.GetOrBuildTableCount(
                table,
                initialHashes,
                CancellationToken.None,
                out bool initialCacheHit);
            PlaylistSummaryCountResult cachedSummary = summaryOwner.GetOrBuildTableCount(
                table,
                initialHashes,
                CancellationToken.None,
                out bool cachedCacheHit);
            Assert.IsFalse(initialCacheHit);
            Assert.IsTrue(cachedCacheHit);
            Assert.AreEqual(1, initialSummary.OwnedCharts);
            Assert.AreEqual(1, cachedSummary.OwnedCharts);

            OwnedChartHashIndexVersionedSnapshot warmedHashes = library.GetOwnedChartHashIndexSnapshot();
            Assert.AreEqual(initialHashes.Version, warmedHashes.Version);
            Assert.IsFalse(OwnedChartCollectionTestSupport.IsInstalledPrimaryHashLookupInitialized(library));
            Assert.IsFalse(OwnedChartCollectionTestSupport.IsInstalledChartLookupIndexInitialized(library));

            LibraryMutationSessionReceipt receipt = library.ForceInstallPendingPackagesWithReceipt(
                [package],
                approveNormalInstallOverride: true,
                approvedNormalInstallOverridePackages: null, new LibraryOperationNotices());

            Assert.IsTrue(receipt.DurableCommit);
            Assert.IsFalse(receipt.HasRequiredFailure);
            Assert.IsFalse(receipt.HasDurableFinalizationFailure);
            Assert.AreEqual(
                2,
                library.BmsCharts.Count,
                string.Join("|", library.BmsCharts.Select(file => file.Path + ":" + file.Md5)));
            ChartFile installed = library.BmsCharts.Single(file =>
                !string.Equals(initialPath, file.Path, StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(initialChart.Md5, installed.Md5);
            Assert.AreNotEqual(initialPath, installed.Path);
            StringAssert.StartsWith(installed.Path, installRootPath);
            Assert.IsTrue(File.Exists(installed.Path));
            Assert.AreEqual(1, library.ChartPackagesInstalled.Count);

            // 同digestを別配置へ導入した後もprimary所有が維持されることを確認します。
            BMSLibrary.InstalledPrimaryHashWarmupResult updatedPrimary =
                library.WarmInstalledPrimaryHashLookup("hash_only_after_install");
            Assert.AreEqual(1, updatedPrimary.PrimaryHashCount);
            IPrimaryHashLookup currentPrimary =
                OwnedChartCollectionTestSupport.InvokeCreateInstalledChartKeySnapshotExcludingCharts(library, []);
            Assert.IsTrue(currentPrimary.ContainsPrimaryHash(initialChart.Md5));
            using (LR2SongDBExtended verifySongDbBeforeFull = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(2, verifySongDbBeforeFull.Table<LR2SongDB.song>().Count());
                Assert.AreEqual(1, verifySongDbBeforeFull.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    initialPath));
                Assert.AreEqual(1, verifySongDbBeforeFull.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    installed.Path));
            }

            OwnedChartHashIndexVersionedSnapshot updatedHashes = library.GetOwnedChartHashIndexSnapshot();
            PlaylistSummaryCountResult updatedSummary = summaryOwner.GetOrBuildTableCount(
                table,
                updatedHashes,
                CancellationToken.None,
                out bool updatedCacheHit);
            Assert.AreEqual(initialHashes.Version, updatedHashes.Version);
            Assert.AreEqual(2, updatedHashes.GetMd5OwnerCount(initialChart.Md5));
            Assert.AreEqual(2, updatedHashes.GetSha256OwnerCount(initialChart.Sha256));
            Assert.IsTrue(updatedCacheHit);
            Assert.AreEqual(1, updatedSummary.TotalCharts);
            Assert.AreEqual(1, updatedSummary.OwnedCharts);
            Assert.AreEqual(installed.Path, package.ChartEntries.Single().Chart.Path);
        });
    }
    /// <summary>
    /// 自動導入結果の宛先をFS・DB・索引と照合し、全件再構築なく通知を更新する。通知中は短いモデルロックを解放して外側受付を実Task終端まで保ち、途中の再受付を検出する。
    /// </summary>
    // 背景16件は少数変更と全件処理を区別する入力で、処理時間の比較値ではない。
    [TestMethod]
    [DataRow(16)]
    public void InstallChartPackagesAuto_UsesPreflightDestinationAndWarmDelta(int backgroundCount)
    {
        AssertNormalInstallRouteUsesPreflightDestinationAndWarmDelta("auto", backgroundCount);
    }

    // 推定先導入も同じ実catalog入口と局所差分を通るため、autoと同じ16件の背景で確認します。
    /// <summary>
    /// 推定先への実導入結果の宛先をFS・DB・索引と照合し、局所差分を通知して、通知時の排他解放と全件再構築の不在を確認する。
    /// </summary>
    // 背景16件は少数変更と全件処理を区別する入力で、処理時間の比較値ではない。
    [TestMethod]
    [DataRow(16)]
    public void InstallPendingPackagesToEstimatedDestinations_UsesPreflightDestinationAndWarmDelta(int backgroundCount)
    {
        AssertNormalInstallRouteUsesPreflightDestinationAndWarmDelta("estimated", backgroundCount);
    }

    // 強制導入も同じ実catalog入口と局所差分を通るため、autoと同じ16件の背景で確認します。
    /// <summary>
    /// 強制導入結果の宛先をFS・DB・索引と照合し、推定済みの別宛先を使わず局所差分と通知を更新して、誤った適用先や全件再構築を検出する。
    /// </summary>
    // 背景16件は少数変更と全件処理を区別する入力で、処理時間の比較値ではない。
    [TestMethod]
    [DataRow(16)]
    public void ForceInstallPendingPackages_UsesPreflightDestinationAndWarmDelta(int backgroundCount)
    {
        AssertNormalInstallRouteUsesPreflightDestinationAndWarmDelta("force", backgroundCount);
    }

    /// <summary>
    /// 資源不足の単体BMS・BMSONと通常フォルダを同時に新規導入し、既存実体と要求内予約を避けた準備宛先へ配置します。
    /// 宛先設定済み行も強制新規では別フォルダを使い、兄弟を保持したままsong DB・所持・新規・保留・install表を一致させ、発見時の単体警告を成功後の所持・live項目から解除します。
    /// </summary>
    /// <remarks>実取り込みで単体分類と保留保存を成立させ、実libraryの変更セッションとSQLite読戻しまでの接続を確認します。命名の物理条件は小さい実FSで観測します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ForceInstallPendingPackages_SingleChartsAndDirectoryUseReservedNewFolders(bool hasConfiguredDestination)
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDbPath, root) =>
        {
            string installRoot = Path.Combine(root, "Library");
            Directory.CreateDirectory(installRoot);
            string blockedFile = Path.Combine(installRoot, "Shared");
            File.WriteAllText(blockedFile, "existing file");
            string blockedDirectory = Path.Combine(installRoot, "Shared(2)");
            Directory.CreateDirectory(blockedDirectory);
            string blockedSentinel = Path.Combine(blockedDirectory, "keep.txt");
            File.WriteAllText(blockedSentinel, "existing directory");
            string firstParent = Path.Combine(root, "First");
            string secondParent = Path.Combine(root, "Second");
            string folderSource = Path.Combine(root, "Folder");
            string firstSource = CreateBmsFile(firstParent, "single.bms",
                "#PLAYER 1\n#TITLE Shared\n#GENRE First\n#WAV01 missing.wav\n#00111:01\n");
            Directory.CreateDirectory(secondParent);
            string secondSource = Path.Combine(secondParent, "single.bmson");
            File.WriteAllText(secondSource, CreateBmsonJsonWithSound("missing.wav").Replace("\"Bmson\"", "\"Shared\""));
            string folderChart = CreateBmsFile(folderSource, "folder.bms",
                "#PLAYER 1\n#TITLE Shared\n#GENRE Folder\n#WAV01 missing.wav\n#00111:01\n");
            string folderReadme = Path.Combine(folderSource, "readme.txt");
            File.WriteAllText(folderReadme, "folder readme");
            string[] siblingPaths = [
                Path.Combine(firstParent, "readme.txt"), Path.Combine(secondParent, "readme.txt"),
                CreateBmsFile(firstParent, "other.bms", "#TITLE Unselected first"),
                CreateBmsFile(secondParent, "other.bms", "#TITLE Unselected second")];
            File.WriteAllText(siblingPaths[0], "first readme");
            File.WriteAllText(siblingPaths[1], "second readme");
            byte[][] siblingBytes = siblingPaths.Select(File.ReadAllBytes).ToArray();
            string[] sourcePaths = [firstSource, secondSource, folderChart];
            byte[][] chartBytes = sourcePaths.Select(File.ReadAllBytes).ToArray();
            string configuredDestination = Path.Combine(root, "Configured");
            var options = new BmsLibraryOptionsSnapshot
            {
                OperationModeLR2DB = false,
                BMSInstallDir = installRoot,
                FolderNameFormat = "%TITLE%",
                DeletePendingPackageSourceAfterInstall = true,
                EnableSmartComponentOverwrite = false
            };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new RealFileMutationService(),
                new RecordingDialogService(), new TestUiScheduler(() => null), () => options, settings: TestBmsFactory.CreateRootSettings([installRoot]))
            {
                BmsCharts = [],
                BmsonCharts = [],

                ChartPackagesPending = CreatePackageCollection([]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            try
            {
                PackageInstallCommandResult imported = library.InstallChartPackagesAutoWithProgressAsync(
                    [firstSource, secondSource, folderSource], CancellationToken.None,
                    new RecordingPackageInstallProgressWriter(), new LibraryOperationNotices()).GetAwaiter().GetResult();
                Assert.IsFalse(imported.HasRequiredFailure);
                string[] packagePaths = [firstSource, secondSource, folderSource];
                ChartPackage[] packages = packagePaths.Select(path => library.ChartPackagesPending.Single(package => package.path == path)).ToArray();
                Assert.AreEqual(3, library.ChartPackagesPending.Count);
                Assert.AreEqual(firstSource, packages[0].path, "発見後も単体ファイルである入力を使います。");
                Assert.AreEqual(secondSource, packages[1].path);
                Assert.IsTrue(packages[0].ChartEntries.Single().Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.SingleBmsFile));
                Assert.IsTrue(packages[1].ChartEntries.Single().Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.SingleBmsonFile));
                if (hasConfiguredDestination)
                {
                    packages[0].ChartEntries.Single().SetInstallDestinationPathOnly(configuredDestination);
                    packages[1].ChartEntries.Single().SetInstallDestinationPathOnly(configuredDestination);
                }
                using (LR2SongDBExtended pendingDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                {
                    CollectionAssert.AreEquivalent(packagePaths, pendingDb.Table<LR2SongDBExtended.install>().Select(row => row.path).ToArray());
                }
                (IReadOnlyList<string> Paths, IReadOnlyDictionary<ChartPackage, string> Destinations, BmsLibraryOptionsSnapshot Options, PendingEstimatedInstallPreparation EstimatedInstallPreparation) preparation = library.PreparePendingPackagePhysicalScope(packages, forceInstall: true, overwriteResources: false);
                string[] destinations = [Path.Combine(installRoot, "Shared(3)"), Path.Combine(installRoot, "Shared(4)"), Path.Combine(installRoot, "Shared(5)")];
                for (int index = 0; index < packages.Length; index++)
                {
                    Assert.AreEqual(destinations[index], preparation.Destinations[packages[index]]);
                    Assert.IsFalse(Directory.Exists(destinations[index]), "宛先準備だけでは配置しません。");
                    CollectionAssert.Contains(preparation.Paths.ToArray(), destinations[index]);
                }
                LibraryMutationSessionReceipt receipt = library.ForceInstallPendingPackagesWithReceipt(packages,
                    approveNormalInstallOverride: true, approvedNormalInstallOverridePackages: null,
                    new LibraryOperationNotices(), preparedDestinations: preparation.Destinations, preparedOptions: preparation.Options);
                Assert.IsTrue(receipt.DurableCommit, receipt.PrimaryFailure?.ToString());
                Assert.IsFalse(receipt.HasRequiredFailure, receipt.PrimaryFailure?.ToString());
                Assert.AreEqual(0, library.ChartPackagesPending.Count);
                Assert.AreEqual(3, library.ChartPackagesInstalled.Count);
                string[] expectedPaths = sourcePaths.Select((path, index) => Path.Combine(destinations[index], Path.GetFileName(path))).ToArray();
                CollectionAssert.AreEquivalent(expectedPaths, library.BmsCharts.Concat(library.BmsonCharts).Select(chart => chart.Path).ToArray());
                CollectionAssert.AreEquivalent(expectedPaths, library.ChartPackagesInstalled.SelectMany(package => package.ChartEntries).Select(entry => entry.Chart.Path).ToArray());
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                CollectionAssert.AreEquivalent(new[] { expectedPaths[0], expectedPaths[2] }, db.Table<LR2SongDB.song>().Select(row => row.path).ToArray());
                Assert.AreEqual(expectedPaths[1], db.Table<LR2SongDBExtended.bmson_song>().Single().path);
                Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
                OwnedChartHashIndexVersionedSnapshot owned = library.GetOwnedChartHashIndexSnapshot();
                foreach (ChartFile installed in library.BmsCharts.Concat(library.BmsonCharts))
                {
                    Assert.IsTrue(owned.ContainsMd5(installed.Md5));
                    Assert.IsFalse((installed.Warnings ?? []).Any(warning => warning.Category == ChartWarningCategory.PackageLayout));
                }
                foreach (PackageChartEntry entry in library.ChartPackagesInstalled.SelectMany(package => package.ChartEntries))
                {
                    Assert.IsFalse((entry.Chart.Warnings ?? []).Any(warning => warning.Category == ChartWarningCategory.PackageLayout));
                }
                for (int index = 0; index < expectedPaths.Length; index++)
                {
                    CollectionAssert.AreEqual(chartBytes[index], File.ReadAllBytes(expectedPaths[index]));
                    Assert.IsFalse(File.Exists(sourcePaths[index]));
                    string[] expectedFiles = index == 2 ? ["folder.bms", "readme.txt"] : [Path.GetFileName(sourcePaths[index])];
                    CollectionAssert.AreEquivalent(expectedFiles, Directory.GetFiles(destinations[index], "*", System.IO.SearchOption.AllDirectories).Select(Path.GetFileName).ToArray());
                }
                for (int index = 0; index < siblingPaths.Length; index++)
                {
                    CollectionAssert.AreEqual(siblingBytes[index], File.ReadAllBytes(siblingPaths[index]));
                }
                Assert.IsTrue(Directory.Exists(firstParent));
                Assert.IsTrue(Directory.Exists(secondParent));
                Assert.AreEqual("existing file", File.ReadAllText(blockedFile));
                Assert.AreEqual("existing directory", File.ReadAllText(blockedSentinel));
                Assert.AreEqual("folder readme", File.ReadAllText(Path.Combine(destinations[2], "readme.txt")));
                Assert.IsFalse(Directory.Exists(configuredDestination));
            }
            finally { library.RequestShutdown("single-chart-new-install-test"); }
        });
    }
    /// <summary>
    /// BMS・Bmsonの導入後に実保存した資源充足値を新規・通常一覧へ反映し、導入前の単体・親参照警告が所持・live項目・新規再入場へ残る誤りと冷温索引による不足警告の欠落を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。 導入結果から新規・通常一覧の管理主体へ渡る警告と資源状態も観測する。</remarks>
    // 順に譜面種類(BMS/Bmson)、導入先資源の既存有無、健全性索引のcold/warm、親参照を指定します。親参照は実導入の代表一件で接続を確認します。
    [TestMethod]
    [DataRow(false, false, false, false)]
    [DataRow(false, false, true, false)]
    [DataRow(false, true, false, false)]
    [DataRow(false, true, true, false)]
    [DataRow(true, false, false, false)]
    [DataRow(true, false, true, false)]
    [DataRow(true, true, false, false)]
    [DataRow(true, true, true, false)]
    [DataRow(false, false, false, true)]
    public void InstallPendingPackages_ProjectsCurrentResourceWarningsInNewAndNormalViews(
        bool bmson,
        bool resourceAlreadyExistsAtDestination,
        bool resourceHealthIndexStartsWarm,
        bool parentReference)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, tempRootPath) =>
        {
            string pendingDirectoryPath = Path.Combine(tempRootPath, "pending-resource-projection");
            string destinationRootPath = Path.Combine(tempRootPath, "installed-resource-projection");
            string installedDirectoryPath = Path.Combine(
                destinationRootPath,
                bmson ? "Bmson" : "Pending resource");
            Directory.CreateDirectory(pendingDirectoryPath);
            Directory.CreateDirectory(destinationRootPath);
            string chartPath = Path.Combine(pendingDirectoryPath, bmson ? "chart.bmson" : "chart.bms");
            string resourcePath = parentReference ? "../missing.wav" : "missing.wav";
            if (bmson)
            {
                File.WriteAllText(chartPath, CreateBmsonJsonWithSound(resourcePath));
            }
            else
            {
                File.WriteAllText(
                    chartPath,
                    $"#PLAYER 1\r\n#TITLE Pending resource\r\n#WAV01 {resourcePath}\r\n#00111:01\r\n");
            }
            if (resourceAlreadyExistsAtDestination)
            {
                Directory.CreateDirectory(installedDirectoryPath);
                File.WriteAllBytes(Path.Combine(installedDirectoryPath, "missing.wav"), [1, 2, 3]);
            }
            ChartFile sourceChart = bmson
                ? (ChartTestValues.ReadBmson(chartPath))
                : (BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chartPath)));
            var pendingEntry = PackageChartEntry.FromChart(
                ChartFileProjection.WithPackageState(
                    sourceChart,
                    installedDirectoryPath,
                    "",
                    "",
                    sourceChart.Warnings));
            ChartWarningKind layoutKind = bmson ? ChartWarningKind.SingleBmsonFile : ChartWarningKind.SingleBmsFile;
            pendingEntry.SetWarning(layoutKind);
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == layoutKind));
            IReadOnlyList<ChartWarning> pendingWarnings =
                BmsLibraryPackageInstallService.ApplyPendingResourceHealthProjection(pendingEntry);
            Assert.IsTrue(pendingWarnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.AreEqual(parentReference, pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath));
            StringAssert.Contains(
                ChartWarningProjectionFormatter.BuildTooltipText(pendingWarnings),
                "WAV");
            var package = ChartPackage.FromChartEntries([pendingEntry]);
            package.path = pendingDirectoryPath;
            package.delete_parent = false;

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = destinationRootPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false
                })
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            if (resourceHealthIndexStartsWarm)
            {
                OwnedChartCollectionTestSupport.EnsureCurrentResourceHealthIndex(library);
            }
            bool notificationObserved = false;
            bool notificationObservedReleasedLease = false;
            Exception? notificationFailure = null;
            System.ComponentModel.PropertyChangedEventHandler handler = (_, args) =>
            {
                if (args.PropertyName != nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion))
                {
                    return;
                }
                try
                {
                    ChartFile installed = bmson
                        ? (library.BmsonCharts.Single())
                        : (library.BmsCharts.Single());
                    ResourceHealthIndexSnapshot snapshot = library.TryGetCurrentResourceHealthIndexSnapshotForView();
                    if (resourceHealthIndexStartsWarm)
                    {
                        Assert.AreNotSame(ResourceHealthIndexSnapshot.Empty, snapshot);
                        bool hasMissingWarning = snapshot.GetProjection(
                            installed.Kind,
                            installed.Path,
                            installed.Md5).Warnings.Any(
                                warning => warning.Kind == ChartWarningKind.ResourceWavMissing);
                        Assert.AreEqual(!resourceAlreadyExistsAtDestination, hasMissingWarning);
                    }
                    else
                    {
                        Assert.AreSame(ResourceHealthIndexSnapshot.Empty, snapshot);
                    }
                    using LibraryFileMutationLease probe = library.Lr2Synchronization.TryBeginMutation(
                        "resource_health_projection_notification_lease_probe");
                    notificationObservedReleasedLease |= probe != null;
                    notificationObserved = true;
                }
                catch (Exception exception)
                {
                    notificationFailure = exception;
                }
            };
            library.PropertyChanged += handler;
            try
            {
                LibraryMutationSessionReceipt receipt;
                if (resourceAlreadyExistsAtDestination)
                {
                    // 既存リソースのある導入先を自動採番でずらさないため、
                    // 明示した推定先をそのまま使う本番導入入口を通します。
                    PendingInstallBatchResult estimated = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(
                        [package], new LibraryOperationNotices());
                    receipt = estimated.SessionReceipt;
                }
                else
                {
                    receipt = library.ForceInstallPendingPackagesWithReceipt(
                        [package],
                        approveNormalInstallOverride: true,
                        approvedNormalInstallOverridePackages: null, new LibraryOperationNotices());
                }

                Assert.IsTrue(receipt.DurableCommit, receipt.PrimaryFailure?.ToString());
                Assert.IsFalse(receipt.HasRequiredFailure, receipt.PrimaryFailure?.ToString());
                Assert.IsNull(notificationFailure, notificationFailure?.ToString());
                Assert.IsTrue(notificationObserved);
                Assert.IsTrue(notificationObservedReleasedLease);
                Assert.AreEqual(0, library.ChartPackagesPending.Count);
                ChartFile installed = bmson
                    ? (library.BmsonCharts.Single())
                    : (library.BmsCharts.Single());
                Assert.AreEqual(
                    resourceAlreadyExistsAtDestination,
                    File.Exists(Path.Combine(installedDirectoryPath, "missing.wav")));
                ChartPackage installedPackage = library.ChartPackagesInstalled.Single();
                Assert.AreEqual(installedDirectoryPath, installedPackage.path);
                Assert.IsTrue(installedPackage.ChartEntries.Count > 0);
                using (LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                {
                    LR2SongDBExtended.maintenance maintenance = verifySongDb.Table<LR2SongDBExtended.maintenance>()
                        .Single(info => string.Equals(info.path, installed.Path, StringComparison.OrdinalIgnoreCase));
                    Assert.AreEqual(1, maintenance.wav_files_defined);
                    Assert.AreEqual(resourceAlreadyExistsAtDestination ? 1 : 0, maintenance.wav_files_existing);
                    Assert.AreEqual(0, maintenance.bga_files_defined);
                    Assert.AreEqual(0, maintenance.bga_files_existing);
                    Assert.AreEqual(0, maintenance.movie_files_defined);
                    Assert.AreEqual(0, maintenance.movie_files_existing);
                }
                Assert.IsNotNull(installed.Token);
                Assert.IsFalse(installed.Warnings.Any(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath));
                if (parentReference) { Assert.IsNull(installed.Resources, "実導入の必須保守後は通常の資源解放経路を通ります。"); }
                AssertCalculatedInstallResourceHealth(installed, resourceAlreadyExistsAtDestination);
                Assert.IsFalse((installed.Warnings ?? []).Any(warning => warning.Category == ChartWarningCategory.PackageLayout));
                foreach (PackageChartEntry installedEntry in installedPackage.ChartEntries)
                {
                    Assert.IsNotNull(installedEntry.Chart);
                    Assert.IsFalse((installedEntry.Chart.Warnings ?? []).Any(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath));
                    Assert.AreSame(installed.Token, installedEntry.Chart.Token);
                    AssertCalculatedInstallResourceHealth(installedEntry.Chart, resourceAlreadyExistsAtDestination);
                    Assert.IsFalse((installedEntry.Chart.Warnings ?? []).Any(warning => warning.Category == ChartWarningCategory.PackageLayout));
                    Assert.IsTrue(string.IsNullOrWhiteSpace(installedEntry.Chart.InstallDestination));
                    Assert.IsFalse((installedEntry.Chart.Warnings ?? []).Any(
                        warning => warning.Category == ChartWarningCategory.ResourceHealth));
                }
                ResourceHealthIndexSnapshot beforeView = library.TryGetCurrentResourceHealthIndexSnapshotForView();
                if (resourceHealthIndexStartsWarm)
                {
                    Assert.AreNotSame(ResourceHealthIndexSnapshot.Empty, beforeView);
                }
                else
                {
                    Assert.AreSame(ResourceHealthIndexSnapshot.Empty, beforeView);
                }

                var table = new MainChartListViewModel();
                PlaylistWorkspaceViewModel workspace = RegularChartListOwnerTestSupport.CreateWorkspaceForOwner(table);
                using RegularChartListOwner owner = RegularChartListOwnerTestSupport.CreateOwner(table, workspace);
                var newlyInstalledRoute = new ChartListRefreshRoute(
                    ChartListRefreshRouteKind.ContinueMainLibrary,
                    MainViewUpdateMode.NewlyInstalledFolderSelected,
                    MainViewUpdateMode.NewlyInstalledFolderSelected,
                    MainViewUpdateMode.NewlyInstalledFolderSelected,
                    isPlaylistTreeActive: false,
                    includeBmsonRows: bmson);
                RegularChartListEntryResult newlyInstalledView = owner.ApplyMainLibraryViewAsync(
                    newlyInstalledRoute,
                    library,
                    parameter: null,
                    treeParameter: installedPackage,
                    preserveSummary: false,
                    Stopwatch.StartNew()).GetAwaiter().GetResult();
                Assert.IsTrue(newlyInstalledView.WasCommitted);
                Assert.AreEqual(1, table.Rows.Count);
                ResourceHealthIndexSnapshot afterNewlyInstalledView = library.TryGetCurrentResourceHealthIndexSnapshotForView();
                Assert.AreNotSame(ResourceHealthIndexSnapshot.Empty, afterNewlyInstalledView);
                var installedRow = (LibraryChartRow)table.Rows[0]!;
                Assert.AreSame(installed.Token, installedRow.Chart.Token);
                Assert.IsFalse(installedRow.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath));
                AssertCalculatedInstallResourceHealth(installedRow.Chart, resourceAlreadyExistsAtDestination);
                Assert.IsFalse((installedRow.Chart.Warnings ?? []).Any(warning => warning.Category == ChartWarningCategory.PackageLayout));
                Assert.AreEqual(installed.WAVHealth, installedRow.WAVHealth);
                Assert.AreEqual(installed.BGAHealth, installedRow.BGAHealth);
                Assert.AreEqual(installed.MovieHealth, installedRow.MovieHealth);
                if (resourceAlreadyExistsAtDestination)
                {
                    Assert.IsFalse(installedRow.WarningDigestText.Contains(
                        Resources.WarningDigest_ResourceMissing,
                        StringComparison.Ordinal));
                    Assert.IsFalse(installedRow.WarningTooltipText.Contains(
                        "WAV",
                        StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    StringAssert.Contains(installedRow.WarningDigestText, Resources.WarningDigest_ResourceMissing);
                    StringAssert.Contains(installedRow.WarningTooltipText, "WAV");
                }

                var normalRoute = new ChartListRefreshRoute(
                    ChartListRefreshRouteKind.ContinueMainLibrary,
                    MainViewUpdateMode.FolderFilterSelected,
                    MainViewUpdateMode.FolderFilterSelected,
                    MainViewUpdateMode.FolderFilterSelected,
                    isPlaylistTreeActive: false,
                    includeBmsonRows: bmson);
                RegularChartListEntryResult normalView = owner.ApplyMainLibraryView(
                    normalRoute,
                    library,
                    parameter: null,
                    treeParameter: null,
                    preserveSummary: false,
                    Stopwatch.StartNew());
                Assert.IsTrue(normalView.WasCommitted);
                Assert.AreSame(afterNewlyInstalledView, library.TryGetCurrentResourceHealthIndexSnapshotForView());
                Assert.AreEqual(1, table.Rows.Count);
                var normalRow = (LibraryChartRow)table.Rows[0]!;
                Assert.AreSame(installed.Token, normalRow.Chart.Token);
                AssertCalculatedInstallResourceHealth(normalRow.Chart, resourceAlreadyExistsAtDestination);
                Assert.IsFalse((normalRow.Chart.Warnings ?? []).Any(warning => warning.Category == ChartWarningCategory.PackageLayout));
                Assert.AreEqual(installed.WAVHealth, normalRow.WAVHealth);
                Assert.AreEqual(installed.BGAHealth, normalRow.BGAHealth);
                Assert.AreEqual(installed.MovieHealth, normalRow.MovieHealth);
                if (resourceAlreadyExistsAtDestination)
                {
                    Assert.IsFalse(normalRow.WarningDigestText.Contains(
                        Resources.WarningDigest_ResourceMissing,
                        StringComparison.Ordinal));
                    Assert.IsFalse(normalRow.WarningTooltipText.Contains(
                        "WAV",
                        StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    StringAssert.Contains(normalRow.WarningDigestText, Resources.WarningDigest_ResourceMissing);
                    StringAssert.Contains(normalRow.WarningTooltipText, "WAV");
                }
                if (parentReference)
                {
                    RegularChartListEntryResult rebuiltView = owner.ApplyMainLibraryViewAsync(
                        newlyInstalledRoute, library, parameter: null, treeParameter: installedPackage,
                        preserveSummary: false, Stopwatch.StartNew()).GetAwaiter().GetResult();
                    Assert.IsTrue(rebuiltView.WasCommitted);
                    Assert.AreEqual(1, table.Rows.Count);
                    LibraryChartRow rebuiltRow = table.Rows[0] as LibraryChartRow ?? throw new AssertFailedException("再入場した新規一覧に譜面行が必要です。");
                    Assert.AreSame(installed.Token, rebuiltRow.Chart.Token);
                    Assert.IsFalse(rebuiltRow.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath));
                    AssertCalculatedInstallResourceHealth(rebuiltRow.Chart, wavExists: false);
                    StringAssert.Contains(rebuiltRow.WarningDigestText, Resources.WarningDigest_ResourceMissing);
                    StringAssert.Contains(rebuiltRow.WarningTooltipText, "WAV");
                    Assert.IsNull(library.BmsCharts.Single().Resources);
                    Assert.IsTrue(sourceChart.Resources.Any(reference => reference.RestrictsAutomaticDestination), "元の親参照解析結果は変更しません。");
                }
            }
            finally
            {
                library.PropertyChanged -= handler;
                library.RequestShutdown("install_resource_health_projection_test_cleanup");
            }
        });
    }

    private static void AssertCalculatedInstallResourceHealth(ChartFile chart, bool wavExists)
    {
        ResourceHealthMaintenanceSnapshot maintenance = chart.ResourceHealthMaintenanceSnapshot;
        Assert.IsNotNull(maintenance);
        Assert.AreEqual(MaintenanceInfoOrigin.Calculated, maintenance.Origin);
        Assert.AreEqual(1, maintenance.WavFilesDefined);
        Assert.AreEqual(wavExists ? 1 : 0, maintenance.WavFilesExisting);
        Assert.AreEqual(0, maintenance.BgaFilesDefined);
        Assert.AreEqual(0, maintenance.BgaFilesExisting);
        Assert.AreEqual(0, maintenance.MovieFilesDefined);
        Assert.AreEqual(0, maintenance.MovieFilesExisting);
        Assert.AreEqual(wavExists ? 100 : 0, chart.WAVHealth);
        Assert.IsNull(chart.BGAHealth);
        Assert.IsNull(chart.MovieHealth);
    }

    private static void AssertNormalInstallRouteUsesPreflightDestinationAndWarmDelta(
        string route,
        int backgroundCount)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            bool isAutoRoute = string.Equals(route, "auto", StringComparison.Ordinal);
            bool isEstimatedRoute = string.Equals(route, "estimated", StringComparison.Ordinal);
            bool isForceRoute = string.Equals(route, "force", StringComparison.Ordinal);
            Assert.IsTrue(isAutoRoute || isEstimatedRoute || isForceRoute);
            string installRootPath = Path.Combine(tempRootPath, "AutoInstalled");
            Directory.CreateDirectory(installRootPath);

            (string SourceDirectoryPath, string FirstSourcePath, string SecondSourcePath,
                string FirstResourceName, string SecondResourceName, ChartFile FirstSource,
                ChartFile SecondSource, ChartPackage Package) CreateInstallStep(int step)
            {
                string sourceDirectoryPath = Path.Combine(tempRootPath, "AutoSource" + step);
                string explicitDestinationDirectoryPath = Path.Combine(
                    isForceRoute ? Path.Combine(tempRootPath, "ConfiguredDestinations") : installRootPath,
                    "Explicit" + step);
                if (isEstimatedRoute) { Directory.CreateDirectory(explicitDestinationDirectoryPath); }
                string firstResourceName = "auto-" + step + "-first";
                string secondResourceName = "auto-" + step + "-second";
                string firstSourcePath = CreateBmsFileWithResources(
                    sourceDirectoryPath,
                    "first.bms",
                    "#TITLE Auto " + step + " First",
                    firstResourceName);
                string secondSourcePath = CreateBmsFileWithResources(
                    sourceDirectoryPath,
                    "second.bms",
                    "#TITLE Auto " + step + " Second",
                    secondResourceName);
                ChartFile firstSource = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(firstSourcePath));
                ChartFile secondSource = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondSourcePath));
                var package = ChartPackage.FromChartEntries([
                    ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                        firstSource,
                        explicitDestinationDirectoryPath),
                    ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                        secondSource,
                        explicitDestinationDirectoryPath)
                ]);
                package.path = sourceDirectoryPath;
                package.delete_parent = false;
                return (
                    sourceDirectoryPath,
                    firstSourcePath,
                    secondSourcePath,
                    firstResourceName,
                    secondResourceName,
                    firstSource,
                    secondSource,
                    package);
            }

            (string SourceDirectoryPath, string FirstSourcePath, string SecondSourcePath, string FirstResourceName, string SecondResourceName, ChartFile FirstSource, ChartFile SecondSource, ChartPackage Package) firstStep = CreateInstallStep(1);
            (string SourceDirectoryPath, string FirstSourcePath, string SecondSourcePath, string FirstResourceName, string SecondResourceName, ChartFile FirstSource, ChartFile SecondSource, ChartPackage Package) secondStep = CreateInstallStep(2);
            string backgroundDirectoryPath = Path.Combine(tempRootPath, "Background");
            var backgroundFiles = new List<ChartFile>(backgroundCount);
            for (int index = 0; index < backgroundCount; index++)
            {
                string backgroundPath = CreateBmsFile(
                    backgroundDirectoryPath,
                    "background-" + index + ".bms",
                    "#TITLE Background " + index);
                backgroundFiles.Add(BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(backgroundPath)));
            }
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, seedSongDb =>
            {
                foreach (ChartFile backgroundFile in backgroundFiles)
                {
                    seedSongDb.InsertOrReplace(
                        ChartSongStorageMapping.ToBmsRow(backgroundFile),
                        typeof(LR2SongDB.song));
                }
            });

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installRootPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    KeepInstallablePackagesPending = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                ChartPackagesPending = CreatePackageCollection(isAutoRoute ? [] : [firstStep.Package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            OwnedChartCollectionTestSupport.SetLibraryFilesWithoutNotification(library, backgroundFiles);
            OwnedChartCollectionTestSupport.SetLibraryBmsonSongsWithoutNotification(library, []);
            library.FixtureSettings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([installRootPath]);

            // 正対照として一度だけcold rootを構築し、実際の列挙markerが観測できる
            // ことを確認してから、同じlibraryをwarm状態へ戻して本番操作を測定します。
            List<string> coldHashWork = [];
            List<string> coldInstalledWork = [];
            library.OwnedChartHashIndexStoreWorkObserver = coldHashWork.Add;
            library.InstalledChartLookupStoreWorkObserver = coldInstalledWork.Add;
            OwnedChartCollectionTestSupport.SetLibraryFilesWithoutNotification(library, []);
            OwnedChartCollectionTestSupport.SetLibraryFilesWithoutNotification(library, backgroundFiles);
            _ = library.GetOwnedChartHashIndexSnapshot();
            InstalledChartLookupIndexSnapshot coldInstalled =
                OwnedChartCollectionTestSupport.InvokeCreateInstalledChartLookupSnapshot(library);
            _ = coldInstalled.Md5Directories.ToArray();
            _ = coldInstalled.Sha256Directories.ToArray();
            _ = coldInstalled.PrimaryHashCounts.ToArray();
            Assert.IsTrue(coldHashWork.Contains("owned_hash_source_enumeration"));
            Assert.IsTrue(coldHashWork.Contains("owned_hash_source_entry_visited"));
            Assert.IsTrue(coldInstalledWork.Contains("installed_root_map_enumeration"));
            Assert.IsTrue(coldInstalledWork.Contains("installed_root_map_key_visited"));
            Assert.IsTrue(coldInstalledWork.Contains("installed_primary_hash_count_update"));
            Assert.IsTrue(coldInstalledWork.Contains("installed_directory_bucket_update"));
            library.OwnedChartHashIndexStoreWorkObserver = null;
            library.InstalledChartLookupStoreWorkObserver = null;

            OwnedChartHashIndexVersionedSnapshot oldHash = library.GetOwnedChartHashIndexSnapshot();
            InstalledChartLookupIndexSnapshot oldInstalled =
                OwnedChartCollectionTestSupport.InvokeCreateInstalledChartLookupSnapshot(library);
            PlaylistLibraryResolveIndexSnapshot oldPlaylist = library.GetPlaylistLibraryResolveIndexSnapshot(
                CancellationToken.None,
                out bool oldPlaylistCacheHit,
                out int oldPlaylistStaleRetries);
            Assert.IsFalse(oldPlaylistCacheHit);
            Assert.AreEqual(0, oldPlaylistStaleRetries);
            Assert.AreEqual(backgroundCount, library.BmsCharts.Count);
            IPrimaryHashLookup oldPrimary =
                OwnedChartCollectionTestSupport.InvokeCreateInstalledChartKeySnapshotExcludingCharts(library, []);

            List<string> hashWork = [];
            List<string> playlistWork = [];
            List<string> installedWork = [];
            ResourceHealthIndexSnapshot resourceHealthSnapshot =
                library.GetResourceHealthIndexSnapshotForView("preflight_resource_health");
            List<string> resourceHealthWork = [];
            resourceHealthSnapshot.StoreWorkObserver = resourceHealthWork.Add;
            library.OwnedChartHashIndexStoreWorkObserver = hashWork.Add;
            library.PlaylistLibraryResolveIndexStoreWorkObserver = playlistWork.Add;
            library.InstalledChartLookupStoreWorkObserver = installedWork.Add;
            string? expectedSourcePath = null;
            string? expectedSourceHash = null;
            var readOnlySongDbGateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            int notificationCount = 0;
            Exception? notificationInspectionFailure = null;
            System.ComponentModel.PropertyChangedEventHandler inspectNotification = (_, args) =>
            {
                if (args.PropertyName != nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion))
                {
                    return;
                }
                notificationCount++;
                try
                {
                    ChartFile notifiedFirst = library.BmsCharts.Single(file => file.Md5 == expectedSourceHash);
                    Assert.IsFalse(string.Equals(notifiedFirst.Path, expectedSourcePath, StringComparison.OrdinalIgnoreCase));
                    // 構築しない取得で、公開後の遅延反映を見逃さず現在性を検査します。
                    ResourceHealthIndexSnapshot notifiedResourceHealth = library.TryGetCurrentResourceHealthIndexSnapshotForView();
                    Assert.AreNotSame(ResourceHealthIndexSnapshot.Empty, notifiedResourceHealth);
                    Assert.AreEqual(resourceHealthSnapshot.TargetCount + 2, notifiedResourceHealth.TargetCount);
                    Assert.IsTrue(notifiedResourceHealth.Version > resourceHealthSnapshot.Version);
                    Assert.IsFalse(notifiedResourceHealth.GetProjection((notifiedFirst)).HasIssues);
                    using LibraryFileMutationLease probe = library.Lr2Synchronization.TryBeginMutation(
                        "warm_install_notification_lease_probe");
                    if (isAutoRoute) { Assert.IsNull(probe, "必要な公開中も非同期操作の外側Lを保持します。"); }
                    else { Assert.IsNotNull(probe); }
                    AssertLibraryGateIsNotHeldByCurrentThread(library, "rwlockBMSFilesInitializedAll");
                    AssertLibraryGateIsNotHeldByCurrentThread(library, "rwlockPendingInstallCharts");
                    AssertLibraryGateIsNotHeldByCurrentThread(library, "rwlockBMSFiles");
                    // 通知の観測はSELECTだけなので、writer接続を使わず共有writer lockの保持を避けます。
                    using LR2SongDBExtended notifiedSongDb = readOnlySongDbGateway.OpenSongDbReadOnly();
                    Assert.AreEqual(
                        1,
                        notifiedSongDb.ExecuteScalar<int>(
                            "SELECT COUNT(1) FROM song WHERE path = ?;",
                            notifiedFirst.Path));
                }
                catch (Exception exception)
                {
                    notificationInspectionFailure ??= exception;
                }
            };
            library.PropertyChanged += inspectNotification;

            OwnedChartHashIndexVersionedSnapshot? snapshotAfterFirstHash = null;
            InstalledChartLookupIndexSnapshot? snapshotAfterFirstInstalled = null;
            PlaylistLibraryResolveIndexSnapshot? snapshotAfterFirstPlaylist = null;
            try
            {
                for (int stepIndex = 0; stepIndex < 2; stepIndex++)
                {
                    (string SourceDirectoryPath, string FirstSourcePath, string SecondSourcePath, string FirstResourceName, string SecondResourceName, ChartFile FirstSource, ChartFile SecondSource, ChartPackage Package) step = stepIndex == 0 ? firstStep : secondStep;
                    if (stepIndex > 0 && !isAutoRoute)
                    {
                        library.ChartPackagesPending = CreatePackageCollection([step.Package]);
                    }

                    expectedSourcePath = step.FirstSourcePath;
                    expectedSourceHash = step.FirstSource.Md5;
                    int previousNotificationVersion = library.NormalLibraryRefreshNotificationVersion;
                    int previousHashWorkCount = hashWork.Count;
                    int previousInstalledWorkCount = installedWork.Count;
                    int previousPlaylistWorkCount = playlistWork.Count;
                    int previousResourceHealthWorkCount = resourceHealthWork.Count;
                    int previousResourceHealthVersion = resourceHealthSnapshot.Version;
                    int previousResourceHealthTargetCount = resourceHealthSnapshot.TargetCount;
                    int previousNotificationCount = notificationCount;
                    notificationInspectionFailure = null;

                    LibraryMutationSessionReceipt sessionReceipt;
                    if (isAutoRoute)
                    {
                        PackageInstallCommandResult command = library.InstallChartPackagesAutoWithProgressAsync(
                            [step.SourceDirectoryPath],
                            CancellationToken.None,
                            new RecordingPackageInstallProgressWriter(), new LibraryOperationNotices()).GetAwaiter().GetResult();
                        Assert.AreEqual(1, command.RegisteredPackages.Count);
                        sessionReceipt = command.SessionReceipt;
                    }
                    else if (isEstimatedRoute)
                    {
                        PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(
                            [step.Package], new LibraryOperationNotices());
                        Assert.AreEqual(0, result.FailedPackages.Count);
                        sessionReceipt = result.SessionReceipt;
                    }
                    else
                    {
                        sessionReceipt = library.ForceInstallPendingPackagesWithReceipt(
                            [step.Package],
                            approveNormalInstallOverride: true,
                            approvedNormalInstallOverridePackages: null, new LibraryOperationNotices());
                    }

                    Assert.IsTrue(sessionReceipt.DurableCommit);
                    Assert.IsFalse(sessionReceipt.HasRequiredFailure);
                    Assert.IsFalse(sessionReceipt.HasDurableFinalizationFailure);
                    using (LibraryFileMutationLease terminalProbe = library.Lr2Synchronization.TryBeginMutation("warm_install_terminal_probe"))
                    {
                        Assert.IsNotNull(terminalProbe, "実操作終端後は新規の変更受付を取得できます。");
                    }
                    Assert.AreEqual(stepIndex + 1, library.ChartPackagesInstalled.Count);
                    Assert.AreEqual(0, library.ChartPackagesPending.Count);
                    ChartFile firstInstalled = library.BmsCharts.Single(file => file.Md5 == step.FirstSource.Md5);
                    ChartFile secondInstalled = library.BmsCharts.Single(file => file.Md5 == step.SecondSource.Md5);
                    string firstDestinationPath = firstInstalled.Path;
                    string secondDestinationPath = secondInstalled.Path;
                    Assert.IsFalse(string.Equals(firstDestinationPath, step.FirstSourcePath, StringComparison.OrdinalIgnoreCase));
                    Assert.IsFalse(string.Equals(secondDestinationPath, step.SecondSourcePath, StringComparison.OrdinalIgnoreCase));
                    StringAssert.StartsWith(firstDestinationPath, installRootPath);
                    StringAssert.StartsWith(secondDestinationPath, installRootPath);
                    if (isForceRoute)
                    {
                        string explicitDestination = Path.Combine(tempRootPath, "ConfiguredDestinations", "Explicit" + (stepIndex + 1));
                        Assert.IsFalse(string.Equals(Path.GetDirectoryName(firstDestinationPath), explicitDestination, StringComparison.OrdinalIgnoreCase));
                        Assert.IsFalse(string.Equals(Path.GetDirectoryName(secondDestinationPath), explicitDestination, StringComparison.OrdinalIgnoreCase));
                        Assert.IsFalse(File.Exists(Path.Combine(explicitDestination, Path.GetFileName(step.FirstSourcePath))));
                        Assert.IsFalse(File.Exists(Path.Combine(explicitDestination, Path.GetFileName(step.SecondSourcePath))));
                        foreach (string resourceName in new[] { step.FirstResourceName, step.SecondResourceName })
                        {
                            Assert.IsFalse(File.Exists(Path.Combine(explicitDestination, resourceName + ".wav")));
                            Assert.IsFalse(File.Exists(Path.Combine(explicitDestination, resourceName + ".png")));
                            Assert.IsFalse(File.Exists(Path.Combine(explicitDestination, resourceName + ".mp4")));
                        }
                    }
                    Assert.IsTrue(File.Exists(firstDestinationPath));
                    Assert.IsTrue(File.Exists(secondDestinationPath));
                    CollectionAssert.AreEqual(
                        new byte[] { 1, 2, 3 },
                        File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(firstDestinationPath)!, step.FirstResourceName + ".wav")));
                    CollectionAssert.AreEqual(
                        new byte[] { 1, 2, 3 },
                        File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(secondDestinationPath)!, step.SecondResourceName + ".wav")));
                    PackageChartEntry installedEntry = library.ChartPackagesInstalled
                        .SelectMany(package => package.ChartEntries)
                        .Single(entry => entry.Chart.Md5 == step.FirstSource.Md5);
                    Assert.AreEqual(firstDestinationPath, installedEntry.Chart.Path);

                    // 結果検証もSELECTだけなので、writer接続を使わず同じread-only経路を使います。
                    using (LR2SongDBExtended verifySongDb = readOnlySongDbGateway.OpenSongDbReadOnly())
                    {
                        Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", firstDestinationPath));
                        Assert.AreEqual(1, verifySongDb.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", secondDestinationPath));
                        Assert.AreEqual(0, verifySongDb.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", step.FirstSourcePath));
                        Assert.AreEqual(0, verifySongDb.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", step.SecondSourcePath));
                    }

                    OwnedChartHashIndexVersionedSnapshot updatedHash = library.GetOwnedChartHashIndexSnapshot();
                    OwnedChartHashIndexVersionedSnapshot cachedHash = library.GetOwnedChartHashIndexSnapshot();
                    BMSLibrary.InstalledPrimaryHashWarmupResult updatedPrimary =
                        library.WarmInstalledPrimaryHashLookup("preflight_primary_after_install_" + stepIndex);
                    IPrimaryHashLookup currentPrimary =
                        OwnedChartCollectionTestSupport.InvokeCreateInstalledChartKeySnapshotExcludingCharts(library, []);
                    Assert.AreEqual(backgroundCount + ((stepIndex + 1) * 2), updatedPrimary.PrimaryHashCount);
                    Assert.IsTrue(currentPrimary.ContainsPrimaryHash(backgroundFiles[0].Md5));
                    Assert.IsTrue(currentPrimary.ContainsPrimaryHash(firstInstalled.Md5));
                    Assert.IsTrue(currentPrimary.ContainsPrimaryHash(secondInstalled.Md5));
                    InstalledChartLookupIndexSnapshot updatedInstalled =
                        OwnedChartCollectionTestSupport.InvokeCreateInstalledChartLookupSnapshot(library);
                    InstalledChartLookupIndexSnapshot cachedInstalled =
                        OwnedChartCollectionTestSupport.InvokeCreateInstalledChartLookupSnapshot(library);
                    PlaylistLibraryResolveIndexSnapshot updatedPlaylist = library.GetPlaylistLibraryResolveIndexSnapshot(
                        CancellationToken.None,
                        out bool updatedPlaylistCacheHit,
                        out int updatedPlaylistStaleRetries);
                    PlaylistLibraryResolveIndexSnapshot cachedPlaylist = library.GetPlaylistLibraryResolveIndexSnapshot(
                        CancellationToken.None,
                        out bool cachedPlaylistCacheHit,
                        out int cachedPlaylistStaleRetries);
                    Assert.AreSame(updatedHash, cachedHash);
                    Assert.AreSame(updatedInstalled, cachedInstalled);
                    Assert.AreSame(updatedPlaylist, cachedPlaylist);
                    Assert.IsTrue(updatedPlaylistCacheHit, string.Join(";", playlistWork));
                    Assert.AreEqual(0, updatedPlaylistStaleRetries);
                    Assert.IsTrue(cachedPlaylistCacheHit);
                    Assert.AreEqual(0, cachedPlaylistStaleRetries);
                    Assert.IsTrue(oldHash.ContainsMd5(backgroundFiles[0].Md5));
                    Assert.IsTrue(oldInstalled.ContainsPrimaryHash(backgroundFiles[0].Md5));
                    Assert.IsTrue(oldPrimary.ContainsPrimaryHash(backgroundFiles[0].Md5));
                    Assert.IsFalse(oldPrimary.ContainsPrimaryHash(firstStep.FirstSource.Md5));
                    Assert.IsTrue(oldPlaylist.ContainsCandidate(ChartFileKind.Bms, backgroundFiles[0].Path));
                    Assert.IsTrue(updatedHash.ContainsMd5(backgroundFiles[0].Md5));
                    Assert.IsTrue(updatedHash.ContainsMd5(firstInstalled.Md5));
                    Assert.IsTrue(updatedHash.ContainsMd5(secondInstalled.Md5));
                    Assert.IsTrue(updatedInstalled.ContainsPrimaryHash(firstInstalled.Md5));
                    Assert.IsTrue(updatedInstalled.ContainsPrimaryHash(secondInstalled.Md5));
                    Assert.IsTrue(updatedPlaylist.ContainsCandidate(ChartFileKind.Bms, firstDestinationPath));
                    Assert.IsTrue(updatedPlaylist.ContainsCandidate(ChartFileKind.Bms, secondDestinationPath));
                    Assert.AreEqual(firstInstalled.Mode, library.CaptureCatalogReadSnapshot([LibraryChartRef.FromChartFile(firstInstalled)]).Resolve(LibraryChartRef.FromChartFile(firstInstalled)).Mode);
                    Assert.AreEqual(firstInstalled.Level, library.CaptureCatalogReadSnapshot([LibraryChartRef.FromChartFile(firstInstalled)]).Resolve(LibraryChartRef.FromChartFile(firstInstalled)).Level);

                    if (stepIndex == 0)
                    {
                        snapshotAfterFirstHash = updatedHash;
                        snapshotAfterFirstInstalled = updatedInstalled;
                        snapshotAfterFirstPlaylist = updatedPlaylist;
                    }
                    else
                    {
                        // 2回目のroot更新後も、1回目のimmutable snapshotはその内容を保持します。
                        Assert.IsTrue(snapshotAfterFirstHash!.ContainsMd5(firstStep.FirstSource.Md5));
                        Assert.IsTrue(snapshotAfterFirstInstalled!.ContainsPrimaryHash(firstStep.FirstSource.Md5));
                        Assert.IsTrue(snapshotAfterFirstPlaylist!.ContainsCandidate(
                            ChartFileKind.Bms,
                            library.BmsCharts.Single(file => file.Md5 == firstStep.FirstSource.Md5).Path));
                    }

                    NormalLibraryRefreshNotificationBatch notificationBatch =
                        library.GetNormalLibraryRefreshNotificationsAfter(previousNotificationVersion);
                    Assert.IsTrue(notificationCount > previousNotificationCount);
                    Assert.IsNull(notificationInspectionFailure, notificationInspectionFailure?.ToString());
                    Assert.IsTrue(notificationBatch.HasRefreshNotification);
                    Assert.IsTrue((notificationBatch.ChangedCharts.Count > 0 || notificationBatch.DeletedTokens.Count > 0 || notificationBatch.HasEffect(LibraryChartRefreshEffects.SourceChanged)));
                    Assert.IsTrue(notificationBatch.ChangedCharts.Any(chart => chart.Kind == ChartFileKind.Bms));
                    Assert.IsTrue(notificationBatch.HasEffect(LibraryChartRefreshEffects.SourceChanged));

                    ResourceHealthIndexSnapshot updatedResourceHealth =
                        library.TryGetCurrentResourceHealthIndexSnapshotForView();
                    Assert.AreEqual(previousResourceHealthTargetCount + 2, updatedResourceHealth.TargetCount);
                    Assert.IsTrue(updatedResourceHealth.Version > previousResourceHealthVersion);
                    Assert.IsFalse(updatedResourceHealth.GetProjection(
                        (firstInstalled)).HasIssues);
                    Assert.IsFalse(updatedResourceHealth.GetProjection(
                        (secondInstalled)).HasIssues);
                    string[] operationResourceHealthWork =
                        [.. resourceHealthWork.Skip(previousResourceHealthWorkCount)];
                    Assert.IsTrue(operationResourceHealthWork.Contains("entry_lookup"));
                    Assert.IsFalse(operationResourceHealthWork.Contains("warning_sequence_enumeration"));
                    Assert.IsFalse(operationResourceHealthWork.Contains("warning_sequence_entry_visited"));
                    resourceHealthSnapshot.StoreWorkObserver = null;
                    updatedResourceHealth.StoreWorkObserver = resourceHealthWork.Add;
                    resourceHealthSnapshot = updatedResourceHealth;

                    string[] operationHashWork = [.. hashWork.Skip(previousHashWorkCount)];
                    string[] operationInstalledWork = [.. installedWork.Skip(previousInstalledWorkCount)];
                    string[] operationPlaylistWork = [.. playlistWork.Skip(previousPlaylistWorkCount)];
                    Assert.IsFalse(operationHashWork.Contains("owned_hash_source_enumeration"));
                    Assert.IsFalse(operationHashWork.Contains("owned_hash_source_entry_visited"));
                    Assert.IsTrue(operationHashWork.Contains("owned_hash_delta_apply"));
                    Assert.IsFalse(operationInstalledWork.Contains("installed_root_map_enumeration"));
                    Assert.IsFalse(operationInstalledWork.Contains("installed_root_map_key_visited"));
                    Assert.IsTrue(operationInstalledWork.Contains("installed_primary_hash_count_update"));
                    Assert.IsTrue(
                        operationInstalledWork.Count(operation => operation == "installed_primary_hash_count_update") <= 8,
                        "warm installed lookup updated more primary hash entries than the fixed two-chart delta.");
                    Assert.IsTrue(
                        operationInstalledWork.Count(operation => operation == "installed_directory_bucket_entry_copied") < backgroundCount,
                        "warm installed lookup copied an entire directory bucket.");
                    Assert.IsFalse(operationPlaylistWork.Contains("playlist_resolve_source_enumeration"));
                    Assert.IsFalse(operationPlaylistWork.Contains("playlist_resolve_full_root_enumeration"));
                    Assert.IsFalse(operationPlaylistWork.Contains("playlist_resolve_full_root_key_visited"));
                }
            }
            finally
            {
                library.PropertyChanged -= inspectNotification;
                resourceHealthSnapshot.StoreWorkObserver = null;
                library.OwnedChartHashIndexStoreWorkObserver = null;
                library.PlaylistLibraryResolveIndexStoreWorkObserver = null;
                library.InstalledChartLookupStoreWorkObserver = null;
            }
        });
    }
    /// <summary>
    /// 未収束の自動導入は実入力を保留へ残しモデルの操作メッセージへ理由を渡し、収束前の物理導入や直接ダイアログの重複を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void InstallChartPackagesAuto_UnconvergedCatalogKeepsDiscoveredPackagePendingInsteadOfInstalling()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string installRoot = Path.Combine(tempRootPath, "Library");
            string sourceDirectory = Path.Combine(tempRootPath, "Incoming");
            Directory.CreateDirectory(installRoot);
            string sourceChartPath = CreateBmsFile(sourceDirectory, "chart.bms", "#TITLE Pending until file diff");
            var dialogService = new RecordingDialogService();
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                dialogService,
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installRoot,
                    FolderNameFormat = "%TITLE%",
                    KeepInstallablePackagesPending = false,
                    PendingInstallEstimateMaxParallelPackages = 1
                }, settings: TestBmsFactory.CreateRootSettings([installRoot]))
            {
                BmsCharts = [],
                BmsonCharts = [],

                ChartPackagesPending = CreatePackageCollection([]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            library.ResetCatalogPathConvergence(CatalogPathConvergenceBlockReason.StartupFileScanDisabled);

            var notices = new LibraryOperationNotices();
            PackageInstallCommandResult installed = library.InstallChartPackagesAutoWithProgressAsync([sourceDirectory], CancellationToken.None, new RecordingPackageInstallProgressWriter(), notices).GetAwaiter().GetResult();

            Assert.AreEqual(0, installed.RegisteredPackages.Count);
            Assert.AreEqual(1, library.ChartPackagesPending.Count);
            Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
            Assert.IsTrue(File.Exists(sourceChartPath));
            Assert.AreEqual(0, dialogService.Messages.Count);
            Assert.AreEqual(1, notices.Snapshot().Count);
        });
    }

    /// <summary>
    /// 複数排他の取得途中または解放が失敗しても取得済みを一度ずつ解放し、元失敗と片付け失敗を保って、排他漏れと失敗の上書きを検出する。
    /// </summary>
    [TestMethod]
    public void PendingEstimatedInstallMutationLease_ReleasesEveryGuardOnAcquireAndDisposeFailure()
    {
        var acquiredBeforeFailure = new TrackingDisposable();

        Assert.ThrowsExactly<InvalidOperationException>(() => PendingEstimatedInstallMutationLease.Acquire(
            () => acquiredBeforeFailure,
            () => throw new InvalidOperationException("acquire-failed")));
        Assert.AreEqual(1, acquiredBeforeFailure.DisposeCount);

        var throwingCleanupGuard = new TrackingDisposable(throwOnDispose: true);
        AggregateException acquisitionAndCleanupFailure = Assert.ThrowsExactly<AggregateException>(
            () => PendingEstimatedInstallMutationLease.Acquire(
                () => throwingCleanupGuard,
                () => throw new InvalidOperationException("acquire-failed-with-cleanup-error")));
        Assert.IsTrue(acquisitionAndCleanupFailure.Flatten().InnerExceptions.Any(
            exception => exception.Message == "acquire-failed-with-cleanup-error"));
        Assert.IsTrue(acquisitionAndCleanupFailure.Flatten().InnerExceptions.Any(
            exception => exception.Message == "dispose-failed"));
        Assert.AreEqual(1, throwingCleanupGuard.DisposeCount);

        var throwingGuard = new TrackingDisposable(throwOnDispose: true);
        var releasedGuard = new TrackingDisposable();
        var lease = PendingEstimatedInstallMutationLease.Acquire(
            () => throwingGuard,
            () => releasedGuard);

        Assert.ThrowsExactly<AggregateException>(() => lease.Dispose());
        Assert.AreEqual(1, throwingGuard.DisposeCount);
        Assert.AreEqual(1, releasedGuard.DisposeCount);
    }
    /// <summary>
    /// 重複MD5・異なる推定先・所持済みの空推定先・MD5差を分類して一度だけDBへ反映し、未確定の予約やSHA256だけによる重複排除を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    [DataRow("duplicate")]
    [DataRow("different_destinations")]
    [DataRow("installed_without_destination")]
    [DataRow("different_md5_same_sha256")]
    public void InstallPendingPackagesToEstimatedDestinations_ClassifiesEntriesBeforeOneCanonicalApply(string scenario)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, root) =>
        {
            bool hasBaseline = scenario is "installed_without_destination" or "different_md5_same_sha256";
            bool rejected = scenario == "different_destinations";
            bool duplicate = scenario == "duplicate";
            string source = Path.Combine(root, "Pending");
            string target = Path.Combine(root, "Installed", "Target");
            Directory.CreateDirectory(target);
            string firstPath = CreateBmsFile(hasBaseline ? Path.Combine(root, "Owned") : source,
                "first.bms", "#TITLE First");
            string secondPath = CreateBmsFile(source, "second.bms", duplicate ? "#TITLE First" : "#TITLE Second");
            ChartFile first = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(firstPath));
            ChartFile second = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondPath));
            if (scenario == "different_md5_same_sha256")
            {
                // 同一 SHA256 を明示し、BMS の primary identity が MD5 である契約を分離します。
                ChartFile firstWithSharedSha = CreateFile(first.Md5, firstPath);
                ChartFile secondWithSharedSha = CreateFile(second.Md5, secondPath);
                firstWithSharedSha = firstWithSharedSha with { Sha256 = new string('a', 64) };
                secondWithSharedSha = secondWithSharedSha with { Sha256 = new string('a', 64) };
                first = firstWithSharedSha;
                second = secondWithSharedSha;
            }
            PackageChartEntry firstEntry = ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                first, hasBaseline ? string.Empty : target);
            PackageChartEntry secondEntry = ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                second, rejected ? Path.Combine(root, "Installed", "Other") : target);
            var package = ChartPackage.FromChartEntries(scenario == "different_md5_same_sha256"
                ? [secondEntry] : [firstEntry, secondEntry]);
            package.path = source;
            package.delete_parent = false;
            if (hasBaseline)
            {
                using LR2SongDBExtended seed = databaseScope.OpenSongWrite(songDbPath);
                seed.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(first), typeof(LR2SongDB.song));
            }
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null,
                new RealFileMutationService(), new RecordingDialogService(), new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = Path.Combine(root, "Installed"),
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false
                })
            {
                BmsCharts = hasBaseline ? [first] : [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], new LibraryOperationNotices());

            Assert.AreEqual(!rejected, result.HasDurableCommit);
            Assert.AreEqual(rejected ? 0 : 1, result.SessionReceipt.ApplyCounts.InstalledTargetApplyCount);
            Assert.AreEqual(0, result.SessionReceipt.ApplyCounts.CatalogApplyCount);
            Assert.AreEqual(rejected ? 0 : 1, result.SessionReceipt.ApplyCounts.RequiredPublicationCount);
            Assert.AreEqual(rejected ? 1 : 0, library.ChartPackagesPending.Count);
            using LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual((hasBaseline ? 1 : 0) + (rejected ? 0 : 1), readback.Table<LR2SongDB.song>().Count());
            if (rejected)
            {
                Assert.AreEqual(default(LibraryMutationSessionApplyCounts), result.SessionReceipt.ApplyCounts);
                Assert.IsTrue(File.Exists(firstPath));
                Assert.IsTrue(File.Exists(secondPath));
                Assert.AreNotEqual(firstEntry.Chart.InstallDestination, secondEntry.Chart.InstallDestination);
                return;
            }
            string installedPath = Path.Combine(target, duplicate ? "first.bms" : "second.bms");
            Assert.IsTrue(File.Exists(installedPath));
            Assert.AreEqual(1, readback.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", installedPath));
            Assert.IsTrue(package.ChartEntries.All(entry => string.IsNullOrEmpty(entry.Chart.InstallDestination)));
            if (hasBaseline)
            {
                Assert.IsTrue(File.Exists(firstPath));
                Assert.AreEqual(1, readback.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", firstPath));
            }
            if (duplicate)
            {
                Assert.IsTrue(File.Exists(secondPath), "未消費の重複譜面は source cleanup 設定に従って保持する。");
                Assert.IsFalse(File.Exists(Path.Combine(target, "second.bms")));
                Assert.IsFalse(secondEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled));
            }
        });
    }
    /// <summary>
    /// 実Bmsonを共通導入経路からFS・Bmson保存行・所持へ反映し、BMS行への誤保存と保留・推定先の残存を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void InstallPendingPackagesToEstimatedDestinations_InstallsBmsonWithoutCompatibilityAdapter()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, root) =>
        {
            string source = Path.Combine(root, "Pending");
            string target = Path.Combine(root, "Installed");
            Directory.CreateDirectory(target);
            Directory.CreateDirectory(source);
            string sourcePath = Path.Combine(source, "chart.bmson");
            File.WriteAllText(sourcePath, CreateBmsonJsonWithSound("sound.wav"));
            File.WriteAllBytes(Path.Combine(source, "sound.wav"), [1, 2, 3]);
            var entry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(sourcePath)));
            entry.ApplyInstallDestinationMetadata(target, "Target", "Artist");
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = source;
            package.delete_parent = false;
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null,
                new RealFileMutationService(), new RecordingDialogService(), new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false, BMSInstallDir = target })
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], new LibraryOperationNotices());

            Assert.IsTrue(result.HasDurableCommit);
            Assert.IsFalse(result.SessionReceipt.HasRequiredFailure);
            Assert.AreEqual(1, result.SessionReceipt.ApplyCounts.InstalledTargetApplyCount);
            Assert.AreEqual(0, library.BmsCharts.Count);
            Assert.AreEqual(1, library.BmsonCharts.Count);
            Assert.AreEqual(0, library.ChartPackagesPending.Count);
            Assert.IsTrue(string.IsNullOrEmpty(entry.Chart.InstallDestination));
            string installedPath = Path.Combine(target, "chart.bmson");
            Assert.AreEqual(installedPath, library.BmsonCharts.Single().Path);
            Assert.IsTrue(File.Exists(installedPath));
            using LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(0, readback.Table<LR2SongDB.song>().Count());
            Assert.AreEqual(installedPath, readback.Table<LR2SongDBExtended.bmson_song>().Single().path);
        });
    }
    /// <summary>
    /// 自動導入の途中保留公開では先行の物理成功だけを所持と分類し、未導入の同一MD5を後続で実導入して、未実行ハッシュの予約を検出する。
    /// 新規配置の進捗は途中で保留になる候補も処理済みに含め、成功数だけの集計や全件0の通知を検出します。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void InstallChartPackagesAuto_OnlyPhysicalSuccessReservesHashesForLaterCandidates()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, root) =>
        {
            string installed = Path.Combine(root, "Installed");
            string first = Path.Combine(root, "First");
            string mixed = Path.Combine(root, "Mixed");
            string third = Path.Combine(root, "Third");
            const string resources = "\r\n#BPM 120\r\n#WAV01 sound.wav\r\n#00111:01";
            CreateBmsFile(first, "first.bms", "#TITLE First" + resources);
            CreateBmsFile(mixed, "matching.bms", "#TITLE First" + resources);
            CreateBmsFile(mixed, "unmatched.bms", "#TITLE Third" + resources);
            CreateBmsFile(third, "third.bms", "#TITLE Third" + resources);
            foreach (string directory in new[] { first, mixed, third })
            {
                File.WriteAllBytes(Path.Combine(directory, "sound.wav"), [1, 2, 3]);
            }
            Directory.CreateDirectory(installed);
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null,
                new RealFileMutationService(), new RecordingDialogService(), new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installed,
                    FolderNameFormat = "%TITLE%",
                    KeepInstallablePackagesPending = false
                }, settings: TestBmsFactory.CreateRootSettings([installed]))
            {
                BmsCharts = [],
                BmsonCharts = [],

                ChartPackagesPending = CreatePackageCollection([]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            bool? matchingInstalledAtPublication = null;
            bool? unmatchedInstalledAtPublication = null;
            System.ComponentModel.PropertyChangedEventHandler captureClassification = (_, args) =>
            {
                if (args.PropertyName != nameof(BMSLibrary.ChartPackagesPending)
                    || matchingInstalledAtPublication.HasValue || library.ChartPackagesPending.Count == 0) { return; }
                ChartPackage published = library.ChartPackagesPending.Single();
                matchingInstalledAtPublication = published.ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path) == "matching.bms")
                    .Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled);
                unmatchedInstalledAtPublication = published.ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path) == "unmatched.bms")
                    .Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled);
            };
            library.PropertyChanged += captureClassification;
            PackageInstallCommandResult result;
            var progress = new RecordingPackageInstallProgressWriter();
            try
            {
                result = library.InstallChartPackagesAutoWithProgressAsync(
                    [first, mixed, third], CancellationToken.None, progress, new LibraryOperationNotices()).GetAwaiter().GetResult();
            }
            finally { library.PropertyChanged -= captureClassification; }

            Assert.IsTrue(result.HasDurableCommit);
            Assert.IsFalse(result.HasRequiredFailure);
            CollectionAssert.AreEqual(
                new[] { (first, 0, 3), (first, 1, 3), (mixed, 1, 3), (mixed, 2, 3), (third, 2, 3), (third, 3, 3) },
                progress.Updates.Where(update => update.Kind == PackageInstallProgressKind.InstallNew)
                    .Select(update => (update.Path, update.Index, update.Total)).ToArray());
            Assert.AreEqual(1, result.SessionReceipt.ApplyCounts.InstalledTargetApplyCount);
            Assert.AreEqual(2, library.ChartPackagesInstalled.Count);
            ChartPackage pending = library.ChartPackagesPending.Single();
            Assert.AreEqual(mixed, pending.path);
            PackageChartEntry matching = pending.ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path) == "matching.bms");
            PackageChartEntry unmatched = pending.ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path) == "unmatched.bms");
            Assert.AreEqual(true, matchingInstalledAtPublication);
            Assert.AreEqual(false, unmatchedInstalledAtPublication);
            Assert.IsTrue(File.Exists(matching.Chart.Path));
            Assert.IsTrue(File.Exists(unmatched.Chart.Path));
            Assert.IsTrue(File.Exists(Path.Combine(installed, "First", "first.bms")));
            Assert.IsTrue(File.Exists(Path.Combine(installed, "Third", "third.bms")));
            using LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(2, readback.Table<LR2SongDB.song>().Count());
        });
    }
    /// <summary>
    /// 推定先と確認設定の有無によらず明示拒否したBmson導入は保留・実入力・DBを保ち、拒否条件を無視した物理変更を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    // 順に推定先の有無と新規導入確認の設定を変え、未承認入力を保つ。
    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void ForceInstallPendingPackages_RejectsUnapprovedPackageWithoutMaterializingBmson(bool hasDestination, bool showNewConfirmation)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, root) =>
        {
            string source = Path.Combine(root, "Pending");
            string target = Path.Combine(root, "Installed");
            Directory.CreateDirectory(source);
            string sourcePath = Path.Combine(source, "chart.bmson");
            File.WriteAllText(sourcePath, CreateBmsonJsonWithSound("sound.wav"));
            var entry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(sourcePath)));
            if (hasDestination)
            {
                entry.ApplyInstallDestinationMetadata(target, "Target", "Artist");
            }
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = source;
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null,
                new RealFileMutationService(), new RecordingDialogService(), new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false, BMSInstallDir = target, ShowNewPackageInstallConfirmMsg = showNewConfirmation })
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            LibraryMutationSessionReceipt receipt = library.ForceInstallPendingPackagesWithReceipt(
                [package], approveNormalInstallOverride: false, approvedNormalInstallOverridePackages: null, new LibraryOperationNotices());

            Assert.IsFalse(receipt.DurableCommit);
            Assert.AreEqual(default(LibraryMutationSessionApplyCounts), receipt.ApplyCounts);
            Assert.AreSame(package, library.ChartPackagesPending.Single());
            if (hasDestination)
            {
                Assert.AreEqual(target, entry.Chart.InstallDestination);
            }
            else
            {
                Assert.IsTrue(string.IsNullOrWhiteSpace(entry.Chart.InstallDestination));
            }
            Assert.IsTrue(File.Exists(sourcePath));
            Assert.IsFalse(Directory.Exists(target));
            using LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(0, readback.Table<LR2SongDBExtended.bmson_song>().Count());
        });
    }
    /// <summary>
    /// 承認が必要な対象を含む強制導入で判断が渡されない要求は、確認を表示せず物理処理の前に失敗して元入力・既存所持・保留を保持する。
    /// 明示の承認は新規先へだけ導入し、既存先は上書きしない。明示の不承認は保持し、承認が不要な対象だけの要求は判断なしでも導入する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他経路に接続するため独立したSQLite DBと実フォルダを用いる。モデルの窓口は記録用で、確認の表示を試みても承認に見える応答は返さず、Show・Postが0件であることを確かめる（確認を表示する実装では、承認が必要な行が例外にならない、または表示が1件になる）。</remarks>
    // 順に推定先の有無、新規導入の確認設定、判断（0:渡さない・1:承認・2:不承認）を区別する。
    [TestMethod]
    [DataRow(true, false, 0)]
    [DataRow(false, true, 0)]
    [DataRow(true, true, 0)]
    [DataRow(false, false, 0)]
    [DataRow(true, false, 1)]
    [DataRow(false, true, 1)]
    [DataRow(true, false, 2)]
    [DataRow(false, true, 2)]
    public void ForceInstallPendingPackagesWithReceipt_MissingApprovalFailsBeforeMutationAndExplicitDecisionIsHonored(
        bool hasDestination, bool showNewConfirmation, int decision)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, root) =>
        {
            string source = Path.Combine(root, "Pending");
            string installationRoot = Path.Combine(root, "NewInstalled");
            string explicitDestination = Path.Combine(root, "Explicit");
            Directory.CreateDirectory(installationRoot);
            string sourcePath = CreateBmsFileWithResources(source, "chart.bms", "#TITLE PublicForceTarget", "pending-resource");
            ChartFile sourceChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourcePath));
            var entry = PackageChartEntry.FromChart((sourceChart));
            if (hasDestination)
            {
                entry.ApplyInstallDestinationMetadata(explicitDestination, "Existing", "Artist");
            }
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = source;
            package.delete_parent = false;
            string existingPath = CreateBmsFile(explicitDestination, "existing.bms", "#TITLE Existing");
            ChartFile existingChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(existingPath));
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
                db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(existingChart), typeof(LR2SongDB.song)));
            Dictionary<string, byte[]> sourceBytes = Directory.GetFiles(source)
                .ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
            byte[] existingBytes = File.ReadAllBytes(existingPath);
            var dialogs = new BeMusicSeeker.TestSupport.Components.PendingPackageWorkflowOwnerTestSupport.RecordingLibraryDialogService();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null,
                new RealFileMutationService(), dialogs, new TestUiScheduler(() => null),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installationRoot,
                    FolderNameFormat = "%TITLE%",
                    ShowNewPackageInstallConfirmMsg = showNewConfirmation,
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                }, settings: TestBmsFactory.CreateRootSettings([installationRoot, explicitDestination]))
            {
                BmsCharts = [existingChart],
                BmsonCharts = [],

                ChartPackagesPending = CreatePackageCollection([package]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            existingChart = library.BmsCharts.Single();
            var notices = new LibraryOperationNotices();
            bool confirmationRequired = hasDestination || showNewConfirmation;
            bool? approveNormalInstallOverride = decision switch { 1 => true, 2 => false, _ => null };
            if (decision == 0 && confirmationRequired)
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => library.ForceInstallPendingPackagesWithReceipt(
                    [package], approveNormalInstallOverride, approvedNormalInstallOverridePackages: null, notices));
            }
            else
            {
                library.ForceInstallPendingPackagesWithReceipt(
                    [package], approveNormalInstallOverride, approvedNormalInstallOverridePackages: null, notices);
            }
            Assert.AreEqual(0, notices.Snapshot().Count);
            Assert.AreEqual(0, dialogs.CallCount, "モデルは確認を表示しない。");
            Assert.AreEqual(0, dialogs.PostCount);
            CollectionAssert.AreEqual(existingBytes, File.ReadAllBytes(existingPath));
            CollectionAssert.AreEqual(new[] { existingPath }, Directory.GetFiles(explicitDestination));
            bool accepted = decision == 1 || (decision == 0 && !confirmationRequired);
            using LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(1, readback.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ? AND hash = ?;", existingPath, existingChart.Md5));
            Assert.AreEqual(0, readback.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", sourcePath));
            if (!accepted)
            {
                Assert.AreSame(package, library.ChartPackagesPending.Single());
                Assert.AreEqual(source, package.path);
                Assert.AreEqual(sourcePath, entry.Chart.Path);
                Assert.AreEqual(hasDestination ? explicitDestination : string.Empty, entry.Chart.InstallDestination ?? string.Empty);
                Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
                Assert.AreSame(existingChart.Token, library.BmsCharts.Single().Token);
                CollectionAssert.AreEquivalent(sourceBytes.Keys.ToArray(), Directory.GetFiles(source));
                foreach ((string path, byte[] bytes) in sourceBytes)
                {
                    CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
                }
                Assert.AreEqual(0, Directory.GetFileSystemEntries(installationRoot, "*", System.IO.SearchOption.AllDirectories).Length);
                Assert.AreEqual(1, readback.Table<LR2SongDB.song>().Count());
                Assert.AreEqual(0, readback.Table<LR2SongDB.folder>().Count());
                Assert.AreEqual(0, readback.Table<LR2SongDBExtended.maintenance>().Count());
                Assert.AreEqual(0, readback.Table<LR2SongDBExtended.bmson_song>().Count());
                return;
            }

            Assert.AreEqual(0, library.ChartPackagesPending.Count);
            Assert.AreEqual(1, library.ChartPackagesInstalled.Count);
            ChartFile installed = library.BmsCharts.Single(chart => chart.Md5 == sourceChart.Md5);
            StringAssert.StartsWith(installed.Path, installationRoot + Path.DirectorySeparatorChar);
            Assert.IsFalse(string.Equals(Path.GetDirectoryName(installed.Path), explicitDestination, StringComparison.OrdinalIgnoreCase));
            CollectionAssert.AreEqual(sourceBytes[sourcePath], File.ReadAllBytes(installed.Path));
            foreach (string resourcePath in sourceBytes.Keys.Where(path => !string.Equals(path, sourcePath, StringComparison.OrdinalIgnoreCase)))
            {
                CollectionAssert.AreEqual(sourceBytes[resourcePath],
                    File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(installed.Path)!, Path.GetFileName(resourcePath))));
            }
            Assert.AreEqual(installed.Path, library.ChartPackagesInstalled.Single().ChartEntries.Single().Chart.Path);
            Assert.AreEqual(2, readback.Table<LR2SongDB.song>().Count());
            Assert.AreEqual(1, readback.ExecuteScalar<int>("SELECT COUNT(1) FROM song WHERE path = ?;", installed.Path));
        });
    }

    /// <summary>
    /// 実列挙した資源のうち明示除外パスを計画へ含めず、除外入力の誤移動を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void BuildComponentMovePlan_SkipsExcludedPaths()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            var service = new BmsLibraryPackageInstallService();
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "src");
            Directory.CreateDirectory(sourceDirectoryPath);
            string keepFilePath = Path.Combine(sourceDirectoryPath, "keep.txt");
            string skipFilePath = Path.Combine(sourceDirectoryPath, "skip.txt");
            File.WriteAllText(keepFilePath, "keep");
            File.WriteAllText(skipFilePath, "skip");

            ComponentMovePlanBuildResult result = service.BuildComponentMovePlan(
                [sourceDirectoryPath],
                Path.Combine(tempDirectoryPath, "dst"),
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { skipFilePath });

            Assert.AreEqual(1, result.PlanItems.Count);
            Assert.AreEqual(1, result.SkippedByExclusion);
            Assert.AreEqual(keepFilePath, result.PlanItems[0].SourcePath);
        });
    }

    /// <summary>
    /// 入力元の実更新日時が新しければ上書きを選び、古い宛先を優先して更新を失う誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void DecideComponentMove_PrefersOverwriteWhenSourceIsNewer()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            var service = new BmsLibraryPackageInstallService();
            string sourceFilePath = Path.Combine(tempDirectoryPath, "source.txt");
            string destinationFilePath = Path.Combine(tempDirectoryPath, "destination.txt");
            File.WriteAllText(sourceFilePath, "source");
            File.WriteAllText(destinationFilePath, "dest");
            File.SetLastWriteTimeUtc(destinationFilePath, DateTime.UtcNow.AddMinutes(-10));
            File.SetLastWriteTimeUtc(sourceFilePath, DateTime.UtcNow);

            ComponentMoveDecision decision = service.DecideComponentMove(sourceFilePath, destinationFilePath);

            Assert.AreEqual(ComponentMoveDecision.Overwrite, decision);
        });
    }

    /// <summary>
    /// 削除対象パスだけを差分へ除き、空になるパッケージの保存行削除を求めつつ元エントリを保ち、準備時の先行変更や対象外削除を検出する。
    /// </summary>
    [TestMethod]
    public void BuildPendingPackageMutationDelta_RemovesMatchedChartPathsAndDeletesEmptyPackages()
    {

        var service = new BmsLibraryPackageInstallService();
        ChartFile keepFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "C:\\Pending\\Pkg1\\keep.bms");
        ChartFile removeFile = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "C:\\Pending\\Pkg1\\remove.bms");
        ChartFile removeWholePackageFile = CreateFile("cccccccccccccccccccccccccccccccc", "C:\\Pending\\Pkg2\\only.bms");
        ChartPackage keepPackage = ChartPackageTestExtensions.CreatePackage([keepFile, removeFile]);
        keepPackage.path = "C:\\Pending\\Pkg1";
        keepPackage.delete_parent = false;
        ChartPackage removePackage = ChartPackageTestExtensions.CreatePackage([removeWholePackageFile]);
        removePackage.path = "C:\\Pending\\Pkg2";
        removePackage.delete_parent = false;

        PendingPackageMutationDelta delta = service.BuildPendingPackageMutationDelta(
            [keepPackage, removePackage],
            chartPathsToRemove: [removeFile.Path, removeWholePackageFile.Path]);

        Assert.IsTrue(delta.HasChanges);
        Assert.AreEqual(1, delta.RemainingPackages.Count);
        Assert.AreSame(keepPackage, delta.RemainingPackages[0]);
        CollectionAssert.AreEqual(new[] { keepFile, removeFile }, keepPackage.GetBmsChartsForTest());
        Assert.AreEqual(1, delta.EntryMutations.Count);
        Assert.AreSame(keepPackage, delta.EntryMutations[0].Package);
        CollectionAssert.AreEqual(new[] { keepFile.Path }, delta.EntryMutations[0].RemainingEntries.Select(entry => entry.Chart.Path).ToArray());
        CollectionAssert.AreEquivalent(new[] { "C:\\Pending\\Pkg2" }, delta.InstallPathsToDelete);
    }

    /// <summary>
    /// Bmsonも対象パスだけを差分から除き、残エントリと元パッケージを保って、種類による削除漏れや準備段階の直接変更を検出する。
    /// </summary>
    [TestMethod]
    public void BuildPendingPackageMutationDelta_RemovesAdapterlessBmsonByChartPathWithoutMaterializing()
    {

        var service = new BmsLibraryPackageInstallService();
        var keepEntry = PackageChartEntry.FromChart((ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = "C:\\Pending\\Pkg\\keep.bmson",
            Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            Sha256 = new string('a', 64)
        }));
        var removeEntry = PackageChartEntry.FromChart((ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = "C:\\Pending\\Pkg\\remove.bmson",
            Md5 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            Sha256 = new string('b', 64)
        }));
        var package = ChartPackage.FromChartEntries([keepEntry, removeEntry]);
        package.path = "C:\\Pending\\Pkg";

        PendingPackageMutationDelta delta = service.BuildPendingPackageMutationDelta(
            [package],
            chartPathsToRemove: [removeEntry.Chart.Path]);

        Assert.IsTrue(delta.HasChanges);
        Assert.AreEqual(1, delta.RemainingPackages.Count);
        Assert.AreSame(package, delta.RemainingPackages[0]);
        Assert.AreEqual(2, package.ChartEntries.Count);
        Assert.AreEqual(1, delta.EntryMutations.Count);
        Assert.AreSame(package, delta.EntryMutations[0].Package);
        Assert.AreEqual(keepEntry.Chart.Path, delta.EntryMutations[0].RemainingEntries.Single().Chart.Path);
        Assert.AreEqual(0, delta.InstallPathsToDelete.Count);
    }

    /// <summary>
    /// 所持ハッシュだけを移動防止の基準へ渡し、選択した未導入ハッシュを予約せず、計画段階で後続導入を排除する誤りを検出する。保留の一回列挙を要求照合と元入力捕捉に共用し、先行警告を変更しない。
    /// </summary>
    [TestMethod]
    public void BuildEstimatedInstallBatchPlan_FiltersCandidatesWithoutReservingUncommittedHashes()
    {

        var service = new BmsLibraryPackageInstallService();
        string destinationDirectory = "C:\\Installed\\Target";
        ChartFile installedFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "C:\\Lib\\a.bms");
        ChartFile cleanupInstalledFile = CreateFile("cccccccccccccccccccccccccccccccc", "C:\\Lib\\c.bms");
        ChartFile alreadyInstalledInPackage = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "C:\\Pending\\Pkg1\\a.bms");
        ChartFile newFile = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "C:\\Pending\\Pkg1\\b.bms");
        ChartFile cleanupOnlyFile = CreateFile("cccccccccccccccccccccccccccccccc", "C:\\Pending\\Pkg2\\c.bms");
        ChartPackage mixedPackage = ChartPackageTestExtensions.CreatePackage(
            ChartPackageTestExtensions.CreateEntryWithInstallDestination(alreadyInstalledInPackage, destinationDirectory),
            ChartPackageTestExtensions.CreateEntryWithInstallDestination(newFile, destinationDirectory));
        mixedPackage.path = "C:\\Pending\\Pkg1";
        mixedPackage.delete_parent = false;
        ChartPackage cleanupOnlyPackage = ChartPackageTestExtensions.CreatePackage(
            ChartPackageTestExtensions.CreateEntryWithInstallDestination(cleanupOnlyFile, destinationDirectory));
        cleanupOnlyPackage.path = "C:\\Pending\\Pkg2";
        cleanupOnlyPackage.delete_parent = false;

        int pendingEnumerationCount = 0;
        IEnumerable<ChartPackage> EnumeratePendingOnce()
        {
            Assert.AreEqual(1, ++pendingEnumerationCount, "要求照合と入力保護は同じ一回列挙を使います。");
            yield return mixedPackage;
            yield return cleanupOnlyPackage;
        }
        PendingInstallBatchPlan plan = service.BuildEstimatedInstallBatchPlan(
            [mixedPackage, cleanupOnlyPackage],
            EnumeratePendingOnce(),
            CreateInstalledChartLookup([installedFile, cleanupInstalledFile]));

        Assert.AreEqual(1, pendingEnumerationCount);
        Assert.AreEqual(2, plan.SelectedPendingPackages.Count);
        Assert.AreEqual(0, plan.CleanupOnlyCandidates.Count);
        Assert.IsTrue(plan.MoveGuardLookup.ContainsPrimaryHash(installedFile.Md5));
        Assert.IsFalse(plan.MoveGuardLookup.ContainsPrimaryHash(newFile.Md5));
        PackageChartEntry alreadyInstalledEntry = mixedPackage.ChartEntries.Single(entry => entry.Chart.Path == alreadyInstalledInPackage.Path);
        Assert.AreEqual(string.Empty, ChartWarningTestHelpers.BuildDigestText(alreadyInstalledEntry));
        Assert.AreEqual(2, plan.SelectedPendingCount);
        Assert.AreEqual(0, plan.CleanupOnlyCandidateCount);
    }

    /// <summary>
    /// 健全入力の手動待ちパッケージを自動導入対象から除いて別件数に数え、保留理由を導入可能として扱う誤りを検出する。
    /// </summary>
    [TestMethod]
    public void BuildEstimatedInstallBatchPlan_CountsDeferredManualHoldPackagesSeparately()
    {

        var service = new BmsLibraryPackageInstallService();
        ChartFile pendingFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "C:\\Pending\\Pkg1\\a.bms");
        ChartPackage deferredPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
        deferredPackage.path = "C:\\Pending\\Pkg1";
        deferredPackage.delete_parent = false;
        deferredPackage.DeferredEstimateReason = PendingEstimateDeferredReason.CompleteSourceAudio;

        PendingInstallBatchPlan plan = service.BuildEstimatedInstallBatchPlan(
            [deferredPackage],
            [deferredPackage],
            CreateInstalledChartLookup([]));

        Assert.AreEqual(0, plan.SelectedPendingPackages.Count);
        Assert.AreEqual(1, plan.DeferredManualHoldCount);
        Assert.AreEqual(string.Empty, ChartWarningProjectionFormatter.BuildDigestText(pendingFile.Warnings, pendingFile.InstallDestination));
    }

    /// <summary>
    /// 混在パッケージのBMS・Bmson双方から適用先を解除し、譜面種類による解除漏れを検出する。
    /// </summary>
    [TestMethod]
    public void ChartPackage_ClearEntryInstallDestinations_DoesNotMaterializeAdapterlessBmsonEntries()
    {
        ChartFile bmsFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "C:\\Pending\\Pkg\\a.bms");
        var adapterlessBmsonEntry = PackageChartEntry.FromChart(ChartFileProjection.WithPackageState((ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = "C:\\Pending\\Pkg\\adapterless.bmson",
            Md5 = "cccccccccccccccccccccccccccccccc"
        }), "C:\\Installed\\Target", "Installed", "Artist", []));
        PackageChartEntry bmsEntry = ChartPackageTestExtensions.CreateEntryWithInstallDestination(bmsFile, "C:\\Installed\\Target");
        var package = ChartPackage.FromChartEntries(
        [
            bmsEntry,
            adapterlessBmsonEntry
        ]);

        foreach (PackageChartEntry entry in package.ChartEntries)
        {
            entry.ClearInstallDestination();
        }

        Assert.AreEqual(string.Empty, bmsEntry.Chart.InstallDestination);
        Assert.AreEqual(string.Empty, adapterlessBmsonEntry.Chart.InstallDestination);
    }

    /// <summary>
    /// 音声・画像のないBmson入力を評価して両警告と健全性を現在エントリへ渡し、種類別資源や表示用値の欠落を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void ApplyPendingResourceHealthProjection_StoresWarningsAndHealthOnPackageEntry()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string chartPath = Path.Combine(tempDirectoryPath, "chart.bmson");
            ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = chartPath,
                Folder = tempDirectoryPath,
                RawTitle = "BMSON",
                RawArtist = "Artist",
                Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                Resources = TestChartResources.Create(["missing.wav"], ["missing.png"])
            };
            var entry = PackageChartEntry.FromChart((song));

            IReadOnlyList<ChartWarning> warnings = BmsLibraryPackageInstallService.ApplyPendingResourceHealthProjection(entry);

            Assert.IsTrue(warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.IsTrue(warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceBgaMissing));
            Assert.IsTrue(entry.Chart.WAVHealth.HasValue);
            Assert.IsTrue(entry.Chart.BGAHealth.HasValue);
        });
    }
    /// <summary>
    /// 登録ルートの大文字小文字・ドット・末尾区切り違いも保護し、同じprefixの外側兄弟は保留へ取り込んで、別名による保護回避と過剰除外を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    // falseは正規基点、trueは末尾区切りなどを含む同一基点の別表記。
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PrepareAutoInstallWorkflow_ExcludesRegisteredRootsButKeepsOutsideSibling(bool useRootAlias)
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string registeredRoot = Path.Combine(tempDirectoryPath, "Library");
            string outsideDirectory = Path.Combine(tempDirectoryPath, "Library-pending");
            string protectedChart = CreateBmsFile(registeredRoot, "owned.bms", "#TITLE Owned");
            string outsideChart = CreateBmsFile(outsideDirectory, "copy.bms", "#TITLE Copy");
            File.WriteAllText(Path.Combine(tempDirectoryPath, "not-dropped.txt"), "Keep separate source directories.");
            string rootPath = useRootAlias
                ? Path.Combine(registeredRoot, ".").ToUpperInvariant() + Path.DirectorySeparatorChar
                : registeredRoot;
            var service = new BmsLibraryPackageInstallService();

            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [registeredRoot, outsideDirectory],
                [],
                [rootPath],
                _ => true);

            Assert.AreEqual(1, result.DiscoveredPackages.Count);
            Assert.IsTrue(string.Equals(outsideDirectory, result.DiscoveredPackages[0].path,
                StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(1, result.PendingPackagesToAdd.Count);
            Assert.IsTrue(string.Equals(outsideDirectory, result.PendingPackagesToAdd[0].path,
                StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(0, result.AutoInstallCandidates.Count);
            Assert.AreEqual(0, result.PendingPackagesToRemove.Count);
            Assert.IsTrue(File.Exists(protectedChart));
            Assert.IsTrue(File.Exists(outsideChart));
        });
    }

    /// <summary>
    /// 実BMSの不足音声を保留Entryの警告へ投影し、DB書込みをせず計算済み件数と音声警告を保持する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_CapturesBmsResourceHealthWithoutDatabaseWrite()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "BmsMissingResource");
            Directory.CreateDirectory(packageDirectoryPath);
            string bmsFilePath = Path.Combine(packageDirectoryPath, "chart.bms");
            File.WriteAllText(
                bmsFilePath,
                "#PLAYER 1\r\n"
                + "#TITLE BMS\r\n"
                + "#WAVAA missing.wav\r\n#00101:AA\r\n"
                + "#00111:AA\r\n");
            var service = new BmsLibraryPackageInstallService();

            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [packageDirectoryPath],
                [],
                [],
                _ => false);

            Assert.AreEqual(1, result.PendingPackagesToAdd.Count);
            PackageChartEntry chartEntry = result.PendingPackagesToAdd[0].ChartEntries.Single();
            ChartFile file = chartEntry.Chart;
            Assert.IsNotNull(file);
            Assert.AreEqual(MaintenanceInfoOrigin.Calculated, file.ResourceHealthMaintenanceSnapshot?.Origin);
            Assert.IsTrue(chartEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        });
    }

    /// <summary>
    /// 同じパッケージの不足音声と健全な譜面を別々に評価し、一件目だけの評価や健全エントリへの誤警告を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_ProjectsResourceHealthForAllPackageEntries()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "BmsMixedResource");
            Directory.CreateDirectory(packageDirectoryPath);
            File.WriteAllText(
                Path.Combine(packageDirectoryPath, "missing.bms"),
                "#PLAYER 1\r\n"
                + "#TITLE Missing\r\n"
                + "#WAVAA missing.wav\r\n"
                + "#00111:AA\r\n");
            File.WriteAllText(
                Path.Combine(packageDirectoryPath, "healthy.bms"),
                "#PLAYER 1\r\n"
                + "#TITLE Healthy\r\n"
                + "#WAVAA sound.wav\r\n"
                + "#00111:AA\r\n");
            File.WriteAllBytes(Path.Combine(packageDirectoryPath, "sound.wav"), new byte[] { 1 });
            var service = new BmsLibraryPackageInstallService();

            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [packageDirectoryPath],
                [],
                [],
                _ => false);

            ChartPackage pendingPackage = result.PendingPackagesToAdd.Single();
            PackageChartEntry missingEntry = pendingPackage.ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path).Equals("missing.bms", StringComparison.OrdinalIgnoreCase));
            PackageChartEntry healthyEntry = pendingPackage.ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path).Equals("healthy.bms", StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(missingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.IsTrue(missingEntry.Chart.WAVHealth.HasValue);
            Assert.AreEqual(100, healthyEntry.Chart.WAVHealth);
            Assert.IsFalse(healthyEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            BmsLibraryPackageInstallService.ClearPendingInstallDestination(missingEntry);
            BmsLibraryPackageInstallService.ClearPendingInstallDestination(healthyEntry);
            Assert.AreEqual(0, missingEntry.Chart.WAVHealth);
            Assert.AreEqual(100, healthyEntry.Chart.WAVHealth);

            File.WriteAllText(Path.Combine(packageDirectoryPath, "missing.wav"), "now complete");
            AutoInstallWorkflowResult complete = service.PrepareAutoInstallWorkflow([packageDirectoryPath], [], [], _ => false);
            foreach (PackageChartEntry entry in complete.AutoInstallCandidates.SelectMany(package => package.ChartEntries))
            {
                File.Delete(Path.Combine(packageDirectoryPath, "missing.wav"));
                // 分類で使った一覧を項目へ残さず、再評価は現在のディスクを見ます。
                BmsLibraryPackageInstallService.ApplyPendingResourceHealthProjection(entry);
                Assert.AreEqual(Path.GetFileName(entry.Chart.Path) == "missing.bms" ? 0 : 100, entry.Chart.WAVHealth);
                BmsLibraryPackageInstallService.ClearPendingInstallDestination(entry);
                Assert.AreEqual(100, entry.Chart.WAVHealth);
            }
            Assert.IsTrue(complete.AutoInstallCandidates.Count > 0);
        });
    }

    /// <summary>
    /// 保証：一つのパッケージの譜面は、それぞれ自分のフォルダを基準に資源の有無を数える。
    /// 親子が同じ名前を参照し片方だけに実在する入力で、一覧をパッケージの基点やファイル名だけで共有する誤りと、同名フォルダを動画とみなす誤りを検出する。
    /// </summary>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_CountsResourcesFromEachChartsOwnFolder()
    {
        WithTemporaryDirectory(root =>
        {
            string package = Path.Combine(root, "Pack");
            string sub = Path.Combine(package, "sub");
            Directory.CreateDirectory(sub);
            Directory.CreateDirectory(Path.Combine(package, "se"));
            Directory.CreateDirectory(Path.Combine(package, "clip.mp4"));
            foreach (string file in new[] { "tone.wav", "se/KICK.OGG", "cover.png", "sub/snare.wav" }) { File.WriteAllBytes(Path.Combine(package, file), [1]); }
            string parentPath = Path.Combine(package, "parent.bms");
            string childPath = Path.Combine(sub, "child.bms");
            File.WriteAllText(parentPath, "#TITLE Parent\n#STAGEFILE cover.png\n#WAV01 tone.wav\n#WAV02 se/kick.wav\n#WAV03 missing.wav\n#BMP01 clip.mp4\n#00111:010203\n#00104:01\n");
            File.WriteAllText(childPath, "#TITLE Child\n#STAGEFILE cover.png\n#WAV01 tone.wav\n#WAV02 snare.wav\n#00111:0102\n");

            AutoInstallWorkflowResult result = new BmsLibraryPackageInstallService().PrepareAutoInstallWorkflow([package], [], [], _ => false);

            ChartPackage pending = result.PendingPackagesToAdd.Single();
            Assert.AreEqual(package, pending.path);
            Assert.HasCount(2, pending.ChartEntries);
            ChartFile parent = pending.ChartEntries.Single(entry => entry.Chart.Path == parentPath).Chart;
            ChartFile child = pending.ChartEntries.Single(entry => entry.Chart.Path == childPath).Chart;
            AssertHealth(parent, wav: (2, 3), movie: (0, 1), stagefile: true);
            AssertHealth(child, wav: (1, 2), movie: (0, 0), stagefile: false);
        });

        static void AssertHealth(ChartFile chart, (int Existing, int Defined) wav, (int Existing, int Defined) movie, bool stagefile)
        {
            ResourceHealthMaintenanceSnapshot health = chart.ResourceHealthMaintenanceSnapshot;
            Assert.AreEqual(wav, (health.WavFilesExisting ?? -1, health.WavFilesDefined ?? -1));
            Assert.AreEqual(movie, (health.MovieFilesExisting ?? -1, health.MovieFilesDefined ?? -1));
            Assert.AreEqual(stagefile, health.StagefileExisting);
            ChartWarningKind[] kinds = [.. chart.Warnings.Select(warning => warning.Kind)];
            CollectionAssert.Contains(kinds, ChartWarningKind.ResourceWavMissing);
            Assert.AreEqual(movie.Existing < movie.Defined, kinds.Contains(ChartWarningKind.ResourceMovieMissing));
            Assert.AreEqual(!stagefile, kinds.Contains(ChartWarningKind.ResourceStagefileMissing));
        }
    }

    /// <summary>
    /// 所持済みと分類した譜面にも不足音声の警告と健全性を投影し、所持判定で資源確認を省く誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_ProjectsResourceHealthForAlreadyInstalledEntries()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "BmsInstalledResource");
            Directory.CreateDirectory(packageDirectoryPath);
            string installedPath = Path.Combine(packageDirectoryPath, "installed.bms");
            File.WriteAllText(
                installedPath,
                "#PLAYER 1\r\n"
                + "#TITLE Installed\r\n"
                + "#WAVAA missing.wav\r\n"
                + "#00111:AA\r\n");
            var service = new BmsLibraryPackageInstallService();

            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [packageDirectoryPath],
                [],
                [],
                chart => string.Equals(chart?.Path, installedPath, StringComparison.OrdinalIgnoreCase));

            PackageChartEntry installedEntry = result.PendingPackagesToAdd.Single().ChartEntries.Single();
            Assert.IsTrue(installedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled));
            Assert.IsTrue(installedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.IsTrue(installedEntry.Chart.WAVHealth.HasValue);
        });
    }

    /// <summary>
    /// 元フォルダを実削除したパッケージだけを一覧除去の結果へ渡し、物理削除成功を反映しない誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void DeletePendingPackageSources_RemovesPackagesWhoseSourceWasDeleted()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            var service = new BmsLibraryPackageInstallService();
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "Pkg1");
            Directory.CreateDirectory(packageDirectoryPath);
            File.WriteAllText(Path.Combine(packageDirectoryPath, "chart.bms"), "#PLAYER 1");
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage(Enumerable.Empty<ChartFile>());
            pendingPackage.path = packageDirectoryPath;
            pendingPackage.delete_parent = false;

            PendingPackageSourceDeletionResult result = service.DeletePendingPackageSources(
                [new PendingPackageSourceDeletionTarget(pendingPackage)],
                sendToRecycleBin: false,
                new TestFileMutationService(),
                null,
                null);

            Assert.AreEqual(1, result.Requested);
            Assert.AreEqual(1, result.Processed);
            Assert.AreEqual(1, result.Removed);
            Assert.AreEqual(0, result.Failed);
            CollectionAssert.AreEqual(new[] { pendingPackage }, result.PackagesToRemove);
            Assert.IsFalse(Directory.Exists(packageDirectoryPath));
        });
    }

    /// <summary>
    /// 親資源がなく譜面を持つ子がある差分集（規則2）は、直下二譜面を各単体にし、子・孫を別に発見します。
    /// 再帰中の子ディレクトリの単体だけが親削除権限を持つことも確認し、子作品を親一式へ巻き込む誤りと親削除権限の取り違えを検出します。
    /// 子譜面のない直下譜面の分け方（規則3〜5）は <c>SearchChartPackagesRecursivelyWithMetadata_DirectChartsFollowUnitRulesInOrder</c> が担当します。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void SearchChartPackagesRecursivelyWithMetadata_PackagesSplitsIndependentChartsIntoSingleFilePackages(int descendants)
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "Pkg");
            Directory.CreateDirectory(packageDirectoryPath);
            File.WriteAllText(Path.Combine(packageDirectoryPath, "chart_a.bms"), "#PLAYER 1\r\n#TITLE A\r\n#WAVAA sound_a.wav\r\n#00111:AA\r\n");
            File.WriteAllText(Path.Combine(packageDirectoryPath, "chart_b.bms"), "#PLAYER 1\r\n#TITLE B\r\n#WAVAA sound_b.wav\r\n#00111:AA\r\n");

            var expectedPackages = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                [Path.Combine(packageDirectoryPath, "chart_a.bms")] = [Path.Combine(packageDirectoryPath, "chart_a.bms")],
                [Path.Combine(packageDirectoryPath, "chart_b.bms")] = [Path.Combine(packageDirectoryPath, "chart_b.bms")]
            };
            if (descendants > 0)
            {
                string child = Path.Combine(packageDirectoryPath, "ChildA");
                string chart = CreateBmsFile(child, "child.bms", BmsLibraryInitializationTestSupport.CreateValidBmsText("Child A"));
                File.WriteAllBytes(Path.Combine(child, "sound.wav"), [1, 2, 3]);
                expectedPackages.Add(child, [chart]);
            }
            if (descendants > 1)
            {
                string child = Path.Combine(packageDirectoryPath, "ChildB");
                string first = CreateBmsFile(child, "first.bms", "#PLAYER 1\r\n#TITLE B first\r\n#WAVAA missing_first.wav\r\n#00111:AA\r\n");
                string second = CreateBmsFile(child, "second.bms", "#PLAYER 1\r\n#TITLE B second\r\n#WAVAA missing_second.wav\r\n#00111:AA\r\n");
                string grandchild = Path.Combine(child, "Grandchild");
                Directory.CreateDirectory(grandchild);
                string bmson = Path.Combine(grandchild, "grandchild.bmson");
                File.WriteAllText(bmson, CreateBmsonJsonWithSound("grandchild.wav"));
                File.WriteAllBytes(Path.Combine(grandchild, "grandchild.wav"), [4, 5, 6]);
                expectedPackages.Add(first, [first]);
                expectedPackages.Add(second, [second]);
                expectedPackages.Add(grandchild, [bmson]);
            }

            var service = new BmsLibraryPackageInstallService();
            ChartPackageDiscoveryResult result = service.SearchChartPackagesRecursivelyWithMetadata(packageDirectoryPath);

            Assert.IsTrue(result.IsComplete);
            CollectionAssert.AreEquivalent(expectedPackages.Keys.ToArray(), result.Packages.Select(package => package.path).ToArray());
            CollectionAssert.AreEquivalent(expectedPackages.Values.SelectMany(paths => paths).ToArray(),
                result.Packages.SelectMany(package => package.ChartEntries).Select(entry => entry.Chart.Path).ToArray());
            foreach (ChartPackage package in result.Packages)
            {
                CollectionAssert.AreEquivalent(expectedPackages[package.path], package.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
                Assert.AreEqual(File.Exists(package.path) && Path.GetDirectoryName(package.path) != packageDirectoryPath,
                    package.delete_parent, "直下と再帰中の単体で親cleanup権限を維持します。");
            }
        });
    }

    /// <summary>
    /// 実Bmsonと同梱音声のフォルダを一つのBmsonパッケージとして発見し、BMSのないフォルダを取り落とす誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void SearchChartPackagesRecursivelyWithMetadata_DetectsPureBmsonDirectoryPackage()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "BmsonPkg");
            Directory.CreateDirectory(packageDirectoryPath);
            File.WriteAllText(Path.Combine(packageDirectoryPath, "chart.bmson"), "{\"version\":\"1.0.0\",\"info\":{\"title\":\"Title\",\"artist\":\"Artist\",\"mode_hint\":\"beat-7k\"},\"sound_channels\":[{\"name\":\"sound.wav\",\"notes\":[{\"x\":1,\"y\":0,\"l\":0}]}]}");
            File.WriteAllText(Path.Combine(packageDirectoryPath, "sound.wav"), "dummy");

            var service = new BmsLibraryPackageInstallService();
            ChartPackageDiscoveryResult result = service.SearchChartPackagesRecursivelyWithMetadata(packageDirectoryPath);

            Assert.AreEqual(1, result.Packages.Count);
            Assert.AreEqual(packageDirectoryPath, result.Packages[0].path);
            Assert.AreEqual(1, result.Packages[0].ChartEntries.Count(entry => entry?.Chart?.Kind == ChartFileKind.Bmson));
            Assert.IsTrue(result.Packages[0].ChartEntries.All(entry => entry.GetBmsChartForTest() == null));
        });
    }

    /// <summary>
    /// 規則1（直下の譜面が参照する実在資源があれば子譜面を含む一式）と規則2（資源がなく譜面を持つ子があれば直下を各単体にして子を別に発見）を確認します。
    /// 直下1譜面や、参照名が共通でも実在しない資源だけでは、規則3・4より規則2が先に当たり、親直下と子作品を分けます。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    [DataRow("single")]
    [DataRow("resources")]
    [DataRow("shared")]
    public void SearchChartPackagesRecursivelyWithMetadata_ParentResourcesControlChildPackageBoundary(string condition)
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "Pkg");
            string nestedDirectoryPath = Path.Combine(packageDirectoryPath, "sub");
            Directory.CreateDirectory(nestedDirectoryPath);
            File.WriteAllText(Path.Combine(packageDirectoryPath, "root.bms"), "#PLAYER 1\r\n#TITLE Root\r\n");
            File.WriteAllText(Path.Combine(nestedDirectoryPath, "another.bms"), "#PLAYER 1\r\n#TITLE Nested\r\n");
            var expectedCharts = new List<string>
            {
                Path.Combine(packageDirectoryPath, "root.bms"),
                Path.Combine(nestedDirectoryPath, "another.bms")
            };
            if (condition != "single")
            {
                File.WriteAllText(expectedCharts[0], "#PLAYER 1\r\n#TITLE Root\r\n#WAV01 shared.wav\r\n#00111:01\r\n");
                string second = CreateBmsFile(packageDirectoryPath, "second.bms", "#PLAYER 1\r\n#TITLE Second\r\n#WAV01 shared.wav\r\n#00111:01\r\n");
                expectedCharts.Add(second);
                if (condition == "resources") { File.WriteAllBytes(Path.Combine(packageDirectoryPath, "shared.wav"), [1, 2, 3]); }
            }

            var service = new BmsLibraryPackageInstallService();
            ChartPackageDiscoveryResult result = service.SearchChartPackagesRecursivelyWithMetadata(packageDirectoryPath);

            Assert.IsTrue(result.IsComplete);
            if (condition == "resources")
            {
                Assert.AreEqual(packageDirectoryPath, result.Packages.Single().path);
                CollectionAssert.AreEquivalent(expectedCharts, result.Packages.Single().ChartEntries.Select(entry => entry.Chart.Path).ToArray());
            }
            else
            {
                string[] expectedPackages = expectedCharts.Where(path => Path.GetDirectoryName(path) == packageDirectoryPath)
                    .Append(nestedDirectoryPath).ToArray();
                CollectionAssert.AreEquivalent(expectedPackages, result.Packages.Select(package => package.path).ToArray());
                CollectionAssert.AreEquivalent(expectedCharts, result.Packages.SelectMany(package => package.ChartEntries).Select(entry => entry.Chart.Path).ToArray());
            }
            Assert.IsTrue(result.Packages.All(package => !package.delete_parent));
        });
    }

    /// <summary>
    /// 子フォルダのBmsonへ入れ子警告と説明を付け、共通エントリへの捕捉後も警告を保ち解除できることで、種類別の警告欠落を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void ApplyNestedChartFileWarnings_AddsNestedWarningWithoutMaterializingAdapterlessBmsonEntries()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "Pkg");
            string nestedDirectoryPath = Path.Combine(packageDirectoryPath, "sub");
            Directory.CreateDirectory(nestedDirectoryPath);
            string rootBmsonPath = Path.Combine(packageDirectoryPath, "root.bmson");
            string nestedBmsonPath = Path.Combine(nestedDirectoryPath, "nested.bmson");
            File.WriteAllText(rootBmsonPath, CreateBmsonJsonWithSound("root.wav"));
            File.WriteAllText(nestedBmsonPath, CreateBmsonJsonWithSound("nested.wav"));
            var rootEntry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(rootBmsonPath)));
            var nestedEntry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(nestedBmsonPath)));
            var package = ChartPackage.FromChartEntries([rootEntry, nestedEntry]);
            package.path = packageDirectoryPath;

            bool applied = BmsLibraryPackageInstallService.ApplyNestedChartFileWarnings(package);

            Assert.IsTrue(applied);
            Assert.IsTrue(nestedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
            StringAssert.Contains(ChartWarningProjectionFormatter.BuildTooltipText(nestedEntry.Chart.Warnings), Resources.Warning_NestedChartFileInPackage);
            var normalizedNestedEntry = PackageChartEntry.FromChart(nestedEntry.Chart);
            Assert.IsTrue(normalizedNestedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
            var clearedNormalizedNestedEntry = PackageChartEntry.FromChart(nestedEntry.Chart);
            clearedNormalizedNestedEntry.ClearStructuredWarnings();
            Assert.IsFalse(clearedNormalizedNestedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
        });
    }

    /// <summary>
    /// 明示選択したBmson一件をファイルパッケージとして保留へ渡し、親の同梱入力へ勝手に範囲を広げる誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_DetectsSingleBmsonFileSelection()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "BmsonSingle");
            Directory.CreateDirectory(sourceDirectoryPath);
            string bmsonFilePath = Path.Combine(sourceDirectoryPath, "chart.bmson");
            File.WriteAllText(bmsonFilePath, "{\"version\":\"1.0.0\",\"info\":{\"title\":\"Title\",\"artist\":\"Artist\",\"mode_hint\":\"beat-7k\"},\"lines\":[{\"y\":0}]}");
            File.WriteAllText(Path.Combine(sourceDirectoryPath, "other.txt"), "note");

            var service = new BmsLibraryPackageInstallService();
            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [bmsonFilePath],
                [],
                [],
                _ => false);

            Assert.AreEqual(1, result.DiscoveredPackages.Count);
            Assert.AreEqual(bmsonFilePath, result.DiscoveredPackages[0].path);
            Assert.AreEqual(1, result.PendingPackagesToAdd.Count);
            Assert.AreEqual(bmsonFilePath, result.PendingPackagesToAdd[0].path);
            Assert.AreEqual(ChartFileKind.Bmson, result.PendingPackagesToAdd[0].ChartEntries.Single().Chart.Kind);
        });
    }

    /// <summary>
    /// 通常フォルダ入力の旧0.21・versionless・現代Bmsonを実導入し、音源ありは実配置・所持・専用song表と版21の詳細保存まで、欠損は元入力保持・不足警告付き保留・未導入まで確認します。
    /// </summary>
    /// <remarks>公開導入入口から実FS・本番保存・所持反映へ接続し、新規の読取り専用DB接続で観測します。キー優先・数値字句などの条件網羅は共通JSON境界へ分担し、各caseのDB・設定・実フォルダを所有して操作終端後に解放します。</remarks>
    [TestMethod]
    [DataRow("modern", false)]
    [DataRow("modern", true)]
    [DataRow("legacy", false)]
    [DataRow("legacy", true)]
    [DataRow("versionless", false)]
    [DataRow("versionless", true)]
    public async Task InstallChartPackagesAuto_BmsonFolderPreservesLegacyResourceAndStorageContracts(string format, bool soundExists)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await WithTemporarySongDbAsync(async (songDbPath, root) =>
        {
            string source = Path.Combine(root, "Source");
            string installRoot = Path.Combine(root, "Library");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(installRoot);
            string sourceChart = Path.Combine(source, "chart.bmson");
            string json = """
                {"version":"1.0.0","info":{"title":"Bmson","artist":"Artist","init_bpm":120,"resolution":240},
                 "bpm_events":[{"y":240,"bpm":240}],"stop_events":[{"y":240,"duration":240}],
                 "sound_channels":[{"name":"sound.wav","notes":[{"x":1,"y":0},{"x":2,"y":240},{"x":3,"y":480}]}]}
                """;
            if (format != "modern")
            {
                json = json.Replace("1.0.0", "0.21").Replace("init_bpm", "initBPM")
                    .Replace("bpm_events", "bpmNotes").Replace("\"bpm\"", "\"v\"")
                    .Replace("stop_events", "stopNotes").Replace("duration", "v")
                    .Replace("sound_channels", "soundChannel").Replace("\"resolution\":240", "\"resolution\":480");
                if (format == "versionless") { json = json.Replace("\"version\":\"0.21\",", string.Empty); }
            }
            File.WriteAllText(sourceChart, json);
            byte[] chartBytes = File.ReadAllBytes(sourceChart);
            byte[] audioBytes = [1, 2, 3];
            if (soundExists) { File.WriteAllBytes(Path.Combine(source, "sound.wav"), audioBytes); }
            string md5 = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(chartBytes));
            string sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(chartBytes));
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new RealFileMutationService(),
                new RecordingDialogService(), new TestUiScheduler(() => null), () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installRoot,
                    FolderNameFormat = "%TITLE%",
                    KeepInstallablePackagesPending = false
                }, settings: TestBmsFactory.CreateRootSettings([installRoot]))
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            try
            {
                PackageInstallCommandResult result = await library.InstallChartPackagesAutoWithProgressAsync(
                    [source], CancellationToken.None, new RecordingPackageInstallProgressWriter(), new LibraryOperationNotices());

                Assert.IsTrue(result.HasDurableCommit);
                Assert.IsFalse(result.HasRequiredFailure,
                    string.Join(Environment.NewLine, result.SessionReceipts.Select(receipt =>
                        $"PhysicalFailure={receipt.PhysicalFailure}; ApplyFailure={receipt.ApplyFailure}; FinalizationFailure={receipt.FinalizationFailure}"
                        + Environment.NewLine + string.Join(Environment.NewLine, receipt.ItemFailures.Select(failure => $"Target={failure.Target}; Failure={failure.Failure}"))))
                    + $"{Environment.NewLine}EstimationFailure={result.EstimationFailure}"
                    + Environment.NewLine + string.Join(Environment.NewLine, result.WorkflowFailures)
                    + Environment.NewLine + string.Join(Environment.NewLine, result.InputCleanupFailures.Select(failure => $"Path={failure.Path}; Failure={failure.Failure}")));
                Assert.AreEqual(0, library.BmsCharts.Count);
                Assert.AreEqual(soundExists ? 1 : 0, library.BmsonCharts.Count);
                Assert.AreEqual(soundExists ? 1 : 0, library.ChartPackagesInstalled.Count);
                Assert.AreEqual(soundExists ? 0 : 1, library.ChartPackagesPending.Count);
                Assert.AreEqual(soundExists, library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5));
                string destination = Path.Combine(installRoot, "Bmson");
                using LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.AreEqual(0, readback.Table<LR2SongDB.song>().Count());
                if (soundExists)
                {
                    string installedPath = Path.Combine(destination, "chart.bmson");
                    CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(installedPath));
                    CollectionAssert.AreEqual(audioBytes, File.ReadAllBytes(Path.Combine(destination, "sound.wav")));
                    ChartFile installed = library.BmsonCharts.Single();
                    Assert.AreEqual(installedPath, installed.Path);
                    Assert.AreEqual(installedPath, library.ChartPackagesInstalled.Single().ChartEntries.Single().Chart.Path);
                    Assert.AreEqual(md5, installed.Md5);
                    Assert.AreEqual(sha256, installed.Sha256);
                    Assert.IsNotNull(library.ResolveChartInfo(sha256, md5));
                    LR2SongDBExtended.bmson_song saved = readback.Table<LR2SongDBExtended.bmson_song>().Single();
                    Assert.AreEqual(installedPath, saved.path);
                    Assert.AreEqual(md5, saved.md5);
                    Assert.AreEqual(sha256, saved.sha256);
                    ChartDetails details = readback.Query<ChartDetails>("SELECT * FROM chart_info WHERE sha256 = ?;", sha256).Single();
                    Assert.AreEqual(22, details.parser_version);
                    Assert.AreEqual(md5, details.md5);
                    Assert.AreEqual(120d, details.minbpm);
                    Assert.AreEqual(240d, details.maxbpm);
                    Assert.AreEqual(3, details.notes);
                    Assert.AreEqual(1000, details.length);
                }
                else
                {
                    CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(sourceChart));
                    Assert.IsFalse(Directory.Exists(destination));
                    Assert.AreEqual(0, readback.Table<LR2SongDBExtended.bmson_song>().Count());
                    ChartPackage pending = library.ChartPackagesPending.Single();
                    Assert.AreEqual(source, pending.path);
                    PackageChartEntry entry = pending.ChartEntries.Single();
                    Assert.AreEqual(sourceChart, entry.Chart.Path);
                    Assert.AreEqual(1, entry.ResourceSnapshot.AudioReferenceCount);
                    ChartWarning wavWarning = entry.Chart.Warnings.Single(warning => warning.Kind == ChartWarningKind.ResourceWavMissing);
                    Assert.AreEqual((0, 0, 1), (wavWarning.Health, wavWarning.ExistingCount, wavWarning.DefinedCount));
                    Assert.AreEqual(source, readback.Table<LR2SongDBExtended.install>().Single().path);
                }
            }
            finally { library.RequestShutdown("bmson-folder-install-test"); }
        });
    }

    /// <summary>
    /// 実Bmsonの所持判定へ共通譜面を渡して所持警告を付け、BMS専用判定による警告の欠落を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_MarksInstalledBmsonEntry()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "BmsonInstalled");
            Directory.CreateDirectory(packageDirectoryPath);
            string installedBmsonPath = Path.Combine(packageDirectoryPath, "installed.bmson");
            string unmatchedBmsonPath = Path.Combine(packageDirectoryPath, "unmatched.bmson");
            File.WriteAllText(installedBmsonPath, CreateBmsonJsonWithSound("sound.wav"));
            File.WriteAllText(unmatchedBmsonPath, CreateBmsonJsonWithSound("sound.wav"));
            File.WriteAllText(Path.Combine(packageDirectoryPath, "sound.wav"), "audio");

            var service = new BmsLibraryPackageInstallService();

            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [packageDirectoryPath],
                [],
                [],
                chart => string.Equals(chart?.Path, installedBmsonPath, StringComparison.OrdinalIgnoreCase));

            PackageChartEntry installedEntry = result.DiscoveredPackages
                .SelectMany(package => package.ChartEntries)
                .First(entry => string.Equals(entry.Chart.Path, installedBmsonPath, StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(installedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled));
        });
    }

    /// <summary>
    /// 実BMS解析から捕捉した音声・動画・任意画像をエントリの資源入力へ渡し、解析後の共通投影で資源種類が落ちる誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PackageChartEntry_ResourceSnapshotUsesAcquiredBmsResourcesWithoutOwner()
    {
        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string chartPath = Path.Combine(tempDirectoryPath, "chart.bms");
            File.WriteAllText(
                chartPath,
                "#PLAYER 1\r\n"
                + "#TITLE Resource Owner\r\n"
                + "#WAV01 audio.wav\r\n"
                + "#BMP01 movie.mpg\r\n"
                + "#STAGEFILE stage.png\r\n"
                + "#00111:01\r\n"
                + "#00104:01\r\n");
            ChartFile bmsFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chartPath));
            ChartFile lightweightChart = (bmsFile);
            var entry = PackageChartEntry.FromChart(ChartFileProjection.ToImmutableSnapshot(lightweightChart));

            Assert.AreEqual(1, entry.ResourceSnapshot.AudioReferenceCount);
            Assert.AreEqual(1, entry.ResourceSnapshot.MovieReferenceCount);
            Assert.AreEqual(1, entry.ResourceSnapshot.OptionalImageReferenceCount);
        });
    }

    /// <summary>
    /// Bmsonの共通入力にある音声・動画・任意画像をエントリの資源入力へ渡し、BMS専用投影による種類別の欠落を検出する。
    /// </summary>
    [TestMethod]
    public void PackageChartEntry_ResourceSnapshotUsesAcquiredBmsonResourcesWithoutOwner()
    {
        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"D:\BMS\pkg\chart.bmson",
            Md5 = "11111111111111111111111111111111",
            RawTitle = "Resource Owner",
            Resources = TestChartResources.Create(["audio.wav"], ["movie.mpg"], stagefile: "stage.png"),
            Stagefile = "stage.png"
        };
        ChartFile lightweightChart = (song);
        var entry = PackageChartEntry.FromChart(ChartFileProjection.ToImmutableSnapshot(lightweightChart));

        Assert.AreEqual(1, entry.ResourceSnapshot.AudioReferenceCount);
        Assert.AreEqual(1, entry.ResourceSnapshot.MovieReferenceCount);
        Assert.AreEqual(1, entry.ResourceSnapshot.OptionalImageReferenceCount);
    }

    /// <summary>
    /// 資源と同じstemの譜面しか存在しない入力は音声・動画不足で保留へ残し、譜面自身を資源の代わりに数える誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_KeepsChartPackagePendingWhenOnlySameStemChartFileExists()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "BmsMissingSameStem");
            Directory.CreateDirectory(packageDirectoryPath);
            string bmsFilePath = Path.Combine(packageDirectoryPath, "chart.bme");
            File.WriteAllText(
                bmsFilePath,
                "#PLAYER 1\r\n"
                + "#TITLE Same Stem Missing\r\n"
                + "#ARTIST Test\r\n"
                + "#WAVAA chart.wav\r\n"
                + "#BMP01 chart.mpg\r\n"
                + "#00111:AA\r\n"
                + "#00104:01\r\n");
            var service = new BmsLibraryPackageInstallService();

            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [packageDirectoryPath],
                [],
                [],
                _ => false);

            Assert.AreEqual(1, result.DiscoveredPackages.Count);
            Assert.AreEqual(1, result.PendingPackagesToAdd.Count);
            Assert.AreEqual(0, result.AutoInstallCandidates.Count);
            PackageChartEntry chartEntry = result.PendingPackagesToAdd[0].ChartEntries
                .Single(entry => entry.Chart.Kind == ChartFileKind.Bms);
            ChartFile chart = chartEntry.Chart;
            Assert.IsNotNull(chart);
            Assert.AreEqual(1, chartEntry.ResourceSnapshot.AudioReferenceCount);
            Assert.AreEqual(1, chartEntry.ResourceSnapshot.MovieReferenceCount);
            Assert.IsTrue(chartEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.IsTrue(chartEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceMovieMissing));
        });
    }

    /// <summary>
    /// 同じstemの画像があっても音声・動画不足で保留へ残し、資源分類を越えて画像を代用する誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_DoesNotUseImageAsAudioOrMovieResource()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "BmsImageOnlySameStem");
            Directory.CreateDirectory(packageDirectoryPath);
            string bmsFilePath = Path.Combine(packageDirectoryPath, "chart.bme");
            File.WriteAllText(
                bmsFilePath,
                "#PLAYER 1\r\n"
                + "#TITLE Image Only Same Stem\r\n"
                + "#ARTIST Test\r\n"
                + "#WAVAA chart.wav\r\n"
                + "#BMP01 chart.mpg\r\n"
                + "#00111:AA\r\n"
                + "#00104:01\r\n");
            File.WriteAllText(Path.Combine(packageDirectoryPath, "chart.png"), "image");
            var service = new BmsLibraryPackageInstallService();

            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [packageDirectoryPath],
                [],
                [],
                _ => false);

            Assert.AreEqual(1, result.PendingPackagesToAdd.Count);
            Assert.AreEqual(0, result.AutoInstallCandidates.Count);
            PackageChartEntry chartEntry = result.PendingPackagesToAdd[0].ChartEntries
                .Single(entry => entry.Chart.Kind == ChartFileKind.Bms);
            ChartFile chart = chartEntry.Chart;
            Assert.IsNotNull(chart);
            Assert.AreEqual(1, chartEntry.ResourceSnapshot.AudioReferenceCount);
            Assert.AreEqual(1, chartEntry.ResourceSnapshot.MovieReferenceCount);
            Assert.IsTrue(chartEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.IsTrue(chartEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceMovieMissing));
        });
    }

    /// <summary>
    /// 同じstemの音声と動画をそれぞれの種類で確認して導入候補へ進め、名前だけの衝突で健全な入力を保留する誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_UsesSameStemAudioAndMovieResourcesByCategory()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "BmsCompleteSameStem");
            Directory.CreateDirectory(packageDirectoryPath);
            string bmsFilePath = Path.Combine(packageDirectoryPath, "chart.bme");
            File.WriteAllText(
                bmsFilePath,
                "#PLAYER 1\r\n"
                + "#TITLE Complete Same Stem\r\n"
                + "#ARTIST Test\r\n"
                + "#WAVAA chart.wav\r\n"
                + "#BMP01 chart.mpg\r\n"
                + "#00111:AA\r\n"
                + "#00104:01\r\n");
            File.WriteAllText(Path.Combine(packageDirectoryPath, "chart.wav"), "audio");
            File.WriteAllText(Path.Combine(packageDirectoryPath, "chart.mpg"), "movie");
            var service = new BmsLibraryPackageInstallService();

            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [packageDirectoryPath],
                [],
                [],
                _ => false);

            Assert.AreEqual(1, result.AutoInstallCandidates.Count);
            Assert.AreEqual(0, result.PendingPackagesToAdd.Count);
            PackageChartEntry chartEntry = result.AutoInstallCandidates[0].ChartEntries
                .Single(entry => entry.Chart.Kind == ChartFileKind.Bms);
            ChartFile chart = chartEntry.Chart;
            Assert.IsNotNull(chart);
            Assert.AreEqual(1, chartEntry.ResourceSnapshot.AudioReferenceCount);
            Assert.AreEqual(1, chartEntry.ResourceSnapshot.MovieReferenceCount);
            Assert.IsFalse(chartEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.IsFalse(chartEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceMovieMissing));
        });
    }

    /// <summary>
    /// 入れ子譜面の警告を音声不足より前に要約し、両説明を残して保留することで、警告の欠落や重要な構造警告の埋没を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_PrioritizesNestedChartWarningBeforeResourceWarnings()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "Pkg");
            string nestedDirectoryPath = Path.Combine(packageDirectoryPath, "sub");
            Directory.CreateDirectory(nestedDirectoryPath);
            File.WriteAllText(Path.Combine(packageDirectoryPath, "root.bms"), "#PLAYER 1\r\n#TITLE Root\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            File.WriteAllText(Path.Combine(packageDirectoryPath, "sound.wav"), "dummy");
            File.WriteAllText(Path.Combine(nestedDirectoryPath, "another.bms"), "#PLAYER 1\r\n#TITLE Nested\r\n#WAVAA missing.wav\r\n#00111:AA\r\n");
            var service = new BmsLibraryPackageInstallService();

            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [packageDirectoryPath],
                [],
                [],
                _ => false);

            Assert.AreEqual(1, result.PendingPackagesToAdd.Count);
            Assert.AreEqual(0, result.AutoInstallCandidates.Count);
            PackageChartEntry nestedEntry = result.PendingPackagesToAdd[0].ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path).Equals("another.bms", StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(nestedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
            Assert.IsTrue(nestedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.AreEqual("[2] " + BeMusicSeeker.Properties.Resources.WarningDigest_NestedChart + ", " + BeMusicSeeker.Properties.Resources.WarningDigest_ResourceMissing, ChartWarningTestHelpers.BuildDigestText(nestedEntry));
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(nestedEntry), BeMusicSeeker.Properties.Resources.Warning_NestedChartFileInPackage);
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(nestedEntry), "WAV");
        });
    }

    /// <summary>
    /// 明示Bmsonファイルでも隣接音声が揃えばフォルダ単位の導入候補にし、資源を残して単独譜面だけを導入する誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_ExplicitBmsonFileWithAdjacentResourcesUsesDirectoryPackage()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "BmsonWithResource");
            Directory.CreateDirectory(packageDirectoryPath);
            string bmsonFilePath = Path.Combine(packageDirectoryPath, "chart.bmson");
            File.WriteAllText(bmsonFilePath, CreateBmsonJsonWithSound("sound.wav"));
            File.WriteAllText(Path.Combine(packageDirectoryPath, "sound.wav"), "dummy");
            var service = new BmsLibraryPackageInstallService();

            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [bmsonFilePath],
                [],
                [],
                _ => false);

            Assert.AreEqual(1, result.DiscoveredPackages.Count);
            Assert.IsTrue(string.Equals(packageDirectoryPath, result.DiscoveredPackages[0].path, StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(1, result.AutoInstallCandidates.Count);
            Assert.IsTrue(string.Equals(packageDirectoryPath, result.AutoInstallCandidates[0].path, StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(0, result.PendingPackagesToAdd.Count);
            PackageChartEntry chartEntry = result.AutoInstallCandidates[0].ChartEntries.Single();
            Assert.AreEqual(ChartFileKind.Bmson, chartEntry.Chart.Kind);
            Assert.AreEqual(1, chartEntry.ResourceSnapshot.AudioReferenceCount);
            Assert.AreEqual(0, chartEntry.Chart.Warnings.Count);
        });
    }

    /// <summary>
    /// 明示フォルダと資源のある明示譜面ファイルを共にフォルダ導入候補へ分類し、未確定の探索総数と確認対象の実件数を区別します。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_ClassifiesDetectedDirectoriesAsInstallable()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string directoryPackagePath = Path.Combine(tempDirectoryPath, "DirPkg");
            Directory.CreateDirectory(directoryPackagePath);
            File.WriteAllText(Path.Combine(directoryPackagePath, "chart_dir.bms"), "#PLAYER 1\r\n#TITLE Dir\r\n#WAVAA sound_dir.wav\r\n#00111:AA\r\n");
            File.WriteAllText(Path.Combine(directoryPackagePath, "sound_dir.wav"), "audio");

            string filePackageDirectoryPath = Path.Combine(tempDirectoryPath, "SinglePkg");
            Directory.CreateDirectory(filePackageDirectoryPath);
            string singleFilePath = Path.Combine(filePackageDirectoryPath, "chart_single.bms");
            File.WriteAllText(singleFilePath, "#PLAYER 1\r\n#TITLE Single\r\n#WAVAA sound_single.wav\r\n#00111:AA\r\n");
            File.WriteAllText(Path.Combine(filePackageDirectoryPath, "sound_single.wav"), "audio");

            var service = new BmsLibraryPackageInstallService();
            var progress = new RecordingPackageInstallProgressWriter();
            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [directoryPackagePath, singleFilePath],
                [],
                [],
                _ => false,
                progressWriter: progress);

            Assert.AreEqual(2, result.DiscoveredPackages.Count);
            Assert.AreEqual(2, result.AutoInstallCandidates.Count);
            Assert.AreEqual(0, result.PendingPackagesToAdd.Count);
            Assert.IsTrue(Directory.Exists(result.AutoInstallCandidates[0].path));
            Assert.IsTrue(result.AutoInstallCandidates.Any(package => package.path.Equals(filePackageDirectoryPath, StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(result.DiscoveredPackages.All(package => package.GetBmsChartsForTest().Count > 0));
            PackageInstallProgressUpdate[] discovering = progress.Updates.Where(update => update.Kind == PackageInstallProgressKind.Discover).ToArray();
            Assert.IsTrue(discovering.All(update => update.Total == 0));
            Assert.AreEqual(2, discovering.Last().Index);
            PackageInstallProgressUpdate[] confirming = progress.Updates.Where(update => update.Kind == PackageInstallProgressKind.Classify).ToArray();
            Assert.IsTrue(confirming.All(update => update.Total == 2));
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, confirming.Select(update => update.Index).ToArray());
        });
    }

    /// <summary>
    /// 発見したパッケージの資源入力面は推定時に初めて構築して二度目は再利用し、発見段階の重複走査とキャッシュ不利用を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_DoesNotPrebuildSourceSurfaceForDiscoveredPackages()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
            {
                string directoryPackagePath = Path.Combine(tempDirectoryPath, "DirPkg");
                Directory.CreateDirectory(directoryPackagePath);
                File.WriteAllText(Path.Combine(directoryPackagePath, "chart_dir.bms"), "#PLAYER 1\r\n#TITLE Dir\r\n#WAVAA sound_dir.wav\r\n#00111:AA\r\n");
                File.WriteAllText(Path.Combine(directoryPackagePath, "sound_dir.wav"), "audio");

                string filePackageDirectoryPath = Path.Combine(tempDirectoryPath, "SinglePkg");
                Directory.CreateDirectory(filePackageDirectoryPath);
                string singleFilePath = Path.Combine(filePackageDirectoryPath, "chart_single.bms");
                File.WriteAllText(singleFilePath, "#PLAYER 1\r\n#TITLE Single\r\n#WAVAA sound_single.wav\r\n#00111:AA\r\n");
                File.WriteAllText(Path.Combine(filePackageDirectoryPath, "sound_single.wav"), "audio");

                var service = new BmsLibraryPackageInstallService();
                AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                    [directoryPackagePath, singleFilePath],
                    [],
                    [],
                    _ => false);

                Assert.AreEqual(2, result.DiscoveredPackages.Count);
                foreach (ChartPackage package in result.DiscoveredPackages)
                {
                    List<ChartFile> discoveredCharts = [.. package.GetBmsChartsForTest()];
                    PackageInstallEstimationSnapshot firstSnapshot = BuildPackageSnapshot(package, discoveredCharts);
                    PackageInstallEstimationSnapshot secondSnapshot = BuildPackageSnapshot(package, discoveredCharts);

                    Assert.IsTrue(discoveredCharts.Count > 0);
                    Assert.IsFalse(firstSnapshot.SourceSurfaceCacheHit);
                    Assert.IsTrue(secondSnapshot.SourceSurfaceCacheHit);
                    if (Directory.Exists(package.path))
                    {
                        Assert.AreEqual("bounded_fast_source_surface", firstSnapshot.SourceSurfaceScanBackend);
                        Assert.IsTrue(firstSnapshot.SourceSurfaceTrackedFileCount > 0);
                        Assert.IsTrue(firstSnapshot.SourceSurfaceResourceFileCount > 0);
                        Assert.IsTrue(firstSnapshot.BundledAudioCount > 0);
                    }
                    else
                    {
                        Assert.AreEqual(filePackageDirectoryPath, firstSnapshot.SourceDirectory);
                        Assert.AreEqual(string.Empty, firstSnapshot.SourceSurfaceScanBackend);
                        Assert.AreEqual(0, firstSnapshot.SourceSurfaceResourceFileCount);
                        Assert.AreEqual(0, firstSnapshot.SourceSurfaceTrackedFileCount);
                        Assert.AreEqual(0, firstSnapshot.SourceSurfaceVisitedFileSystemEntryCount);
                        Assert.AreEqual(0, firstSnapshot.SourceSurfaceMaxVisitedFileSystemEntryCount);
                        Assert.AreEqual(0, firstSnapshot.BundledAudioCount);
                        Assert.AreEqual(0, firstSnapshot.SourceCandidateResources.AudioFileNameHashCount);
                    }
                }
            });
    }

    /// <summary>
    /// 隣接資源のないフォルダで一部譜面だけを選択した場合は、指定された実ファイルだけを発見します。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_DiscoversOnlySelectedFilesWithoutAdjacentResources()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "Partial");
            Directory.CreateDirectory(sourceDirectoryPath);
            string firstFilePath = Path.Combine(sourceDirectoryPath, "chart_a.bms");
            string secondFilePath = Path.Combine(sourceDirectoryPath, "chart_b.bms");
            File.WriteAllText(firstFilePath, "#PLAYER 1\r\n#TITLE A\r\n");
            File.WriteAllText(secondFilePath, "#PLAYER 1\r\n#TITLE B\r\n");
            File.WriteAllText(Path.Combine(sourceDirectoryPath, "chart_c.bms"), "#PLAYER 1\r\n#TITLE C\r\n");

            var service = new BmsLibraryPackageInstallService();
            AutoInstallWorkflowResult result = service.PrepareAutoInstallWorkflow(
                [firstFilePath, secondFilePath],
                [],
                [],
                _ => false);

            CollectionAssert.AreEquivalent(new[] { firstFilePath, secondFilePath }, result.DiscoveredPackages.Select(package => package.path).ToArray());
            Assert.IsTrue(result.DiscoveredPackages.All(package => File.Exists(package.path)));
        });
    }
    /// <summary>
    /// 元保守の識別一致・大小文字差だけなら未評価のPath/Hash/Encoding/Fixedだけを導入先へ渡し、別path・別hashでは指定を渡しません。旧健全性・無視・LR2診断のコピーを検出します。
    /// detached準備だけで単体警告を解除し、DB確定失敗では宛先を補償して元入力・live項目の種類と事実・通知なしを保持し、確定前の公開や入力消費も検出します。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    [DataRow("matching")]
    [DataRow("case")]
    [DataRow("path")]
    [DataRow("hash")]
    public void MovePackageFilesWithReceipt_PrecommitFailureRetainsSourceAndRestoresPackageOwner(string maintenanceIdentity)
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "PendingPkg");
            string destinationDirectoryPath = Path.Combine(tempDirectoryPath, "Installed", "Pkg");
            Directory.CreateDirectory(destinationDirectoryPath);
            Directory.CreateDirectory(sourceDirectoryPath);
            string chartPath = Path.Combine(sourceDirectoryPath, "chart.bms");
            File.WriteAllText(chartPath, "#PLAYER 1\r\n#TITLE Receipt\r\n");
            ChartFile chart = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", chartPath);
            chart = ChartFileProjection.WithMaintenance(chart, new ResourceHealthMaintenanceSnapshot
            {
                Path = maintenanceIdentity == "path" ? chartPath + ".other" : maintenanceIdentity == "case" ? chartPath.ToUpperInvariant() : chartPath,
                Hash = maintenanceIdentity == "hash" ? "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" : chart.Md5.ToUpperInvariant(),
                Encoding = "big5",
                EncodingFixed = true,
                Origin = MaintenanceInfoOrigin.Calculated,
                WavFilesDefined = 1,
                WavFilesExisting = 0,
                FilesWarningIgnored = true,
                Lr2WarningFlags = (int)Lr2CompatibilityWarningFlags.ResourcePathTooLong,
                Lr2ResourceMaxRelativeCp932Bytes = 10000,
                Lr2ResourceHasParentTraversal = true
            });
            chart = ChartFileProjection.WithWarnings(chart, [.. chart.Warnings, ChartWarning.CreateResourceHealth(ChartWarningKind.ResourceWavMissing, 50, 1, 2)]);
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([chart]);
            package.path = sourceDirectoryPath;
            package.delete_parent = false;
            var service = new BmsLibraryPackageInstallService();
            bool callbackSawSource = false;
            bool callbackSawDestination = false;
            PackageChartEntry liveEntry = package.ChartEntries.Single();
            liveEntry.SetWarning(ChartWarningKind.SingleBmsFile);
            int liveNotifications = 0;
            System.ComponentModel.PropertyChangedEventHandler liveChanged = (_, _) => liveNotifications++;
            liveEntry.PropertyChanged += liveChanged;

            try
            {
                FileDbMutationReceipt receipt = service.MovePackageFilesWithReceipt(
                    package,
                    destinationDirectoryPath,
                    new BmsLibraryOptionsSnapshot
                    {
                        EnableSmartComponentOverwrite = false,
                        KeepSmartOverwriteProtectedFilesByRenaming = false
                    },
                    (_, _) => throw new AssertFailedException("createFolderPath should not be called for an explicit destination."),
                    exception => exception.Message,
                    new RealFileMutationService(),
                    new LibraryOperationNotices(),
                    new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                    new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                    _ => { },
                    installResult =>
                    {
                        Assert.AreNotSame(liveEntry, installResult.AddedEntries.Single(), "mutableな準備entryをlive項目と共有しません。");
                        Assert.AreEqual(chartPath, liveEntry.Chart.Path);
                        Assert.AreEqual(ChartWarning.Create(ChartWarningKind.SingleBmsFile), liveEntry.Chart.Warnings.Single(warning => warning.Kind == ChartWarningKind.SingleBmsFile));
                        Assert.IsFalse((installResult.AddedEntries.Single().Chart.Warnings ?? []).Any(warning => warning.Category == ChartWarningCategory.PackageLayout));
                        Assert.IsFalse((installResult.AddedCharts.Single().Warnings ?? []).Any(warning => warning.Category == ChartWarningCategory.PackageLayout));
                        Assert.AreEqual(0, liveNotifications);
                        callbackSawSource = Directory.Exists(sourceDirectoryPath) && File.Exists(chartPath);
                        callbackSawDestination = File.Exists(Path.Combine(destinationDirectoryPath, "chart.bms"));
                        Assert.AreEqual(Path.Combine(destinationDirectoryPath, "chart.bms"), installResult.AddedCharts.Single().Path);
                        ChartFile prepared = installResult.AddedCharts.Single();
                        ResourceHealthMaintenanceSnapshot seed = prepared.ResourceHealthMaintenanceSnapshot;
                        Assert.IsNotNull(seed);
                        Assert.AreEqual(prepared.Path, seed.Path);
                        Assert.AreEqual(chart.Md5, seed.Hash);
                        bool matches = maintenanceIdentity is "matching" or "case";
                        Assert.AreEqual(matches ? "big5" : null, seed.Encoding);
                        Assert.AreEqual(matches, seed.EncodingFixed);
                        Assert.AreEqual(new ResourceHealthMaintenanceSnapshot
                        {
                            Path = Path.Combine(destinationDirectoryPath, "chart.bms"),
                            Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                            Encoding = matches ? "big5" : null,
                            EncodingFixed = matches
                        }, seed, "新配置の識別と文字コード以外の保守状態を持ち越しません。");
                        Assert.AreEqual(MaintenanceInfoOrigin.None, seed.Origin);
                        Assert.IsFalse(seed.IsInformationChecked);
                        Assert.IsFalse(seed.FilesWarningIgnored);
                        Assert.IsNull(seed.WavFilesDefined);
                        Assert.IsNull(seed.WavFilesExisting);
                        Assert.IsNull(seed.BgaFilesDefined);
                        Assert.IsNull(seed.MovieFilesDefined);
                        Assert.IsNull(seed.StagefileDefined);
                        Assert.IsNull(seed.BannerDefined);
                        Assert.IsNull(seed.BackbmpDefined);
                        Assert.IsNull(seed.Lr2WarningFlags);
                        Assert.IsNull(seed.Lr2ResourceMaxRelativeCp932Bytes);
                        Assert.IsNull(seed.Lr2ResourceHasParentTraversal);
                        Assert.IsNull(prepared.WAVHealth);
                        Assert.IsFalse(prepared.Warnings.Any(w => w.Category is ChartWarningCategory.ResourceHealth or ChartWarningCategory.Lr2Compatibility));
                        Assert.AreEqual("big5", liveEntry.Chart.EncodingName);
                        Assert.IsTrue(liveEntry.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                        return FileDbMutationCommitResult.Failed(new InvalidOperationException("db-before-receipt"));
                    },
                    sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                    showMessageBoxOnInstallFail: false);

                Assert.AreEqual(FileDbMutationTerminalState.Failed, receipt.TerminalState);
                Assert.IsFalse(receipt.DurableCommit);
                Assert.AreEqual(1, receipt.CompensationAttemptCount);
                Assert.IsTrue(callbackSawSource);
                Assert.IsTrue(callbackSawDestination);
                Assert.IsTrue(Directory.Exists(sourceDirectoryPath));
                Assert.IsTrue(File.Exists(chartPath));
                Assert.IsFalse(File.Exists(Path.Combine(destinationDirectoryPath, "chart.bms")));
                Assert.AreEqual(sourceDirectoryPath, package.path);
                Assert.AreEqual(chartPath, chart.Path);
                Assert.AreSame(liveEntry, package.ChartEntries.Single());
                Assert.AreEqual(chartPath, liveEntry.Chart.Path);
                Assert.AreEqual(ChartWarning.Create(ChartWarningKind.SingleBmsFile), liveEntry.Chart.Warnings.Single(warning => warning.Kind == ChartWarningKind.SingleBmsFile));
                Assert.AreEqual(0, liveNotifications);
            }
            finally
            {
                liveEntry.PropertyChanged -= liveChanged;
            }
        });
    }

    /// <summary>
    /// 元フォルダと同じ・子・祖先の宛先を物理変更前に拒否し、保存callbackを呼ばず元入力を保って、自己重複移動の開始を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    [DataRow("same")]
    [DataRow("inside")]
    [DataRow("ancestor")]
    public void MovePackageFilesWithReceipt_RejectsOverlappingDirectoryDestinationBeforeMutation(string destinationShape)
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "Pending", "Source");
            Directory.CreateDirectory(sourceDirectoryPath);
            string sourceChartPath = CreateBmsFile(sourceDirectoryPath, "chart.bms", "#TITLE Overlap");
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([
                CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", sourceChartPath)]);
            package.path = sourceDirectoryPath;
            string destinationDirectoryPath = destinationShape switch
            {
                "same" => sourceDirectoryPath,
                "inside" => Path.Combine(sourceDirectoryPath, "Destination"),
                _ => Path.GetDirectoryName(sourceDirectoryPath)!
            };
            int durableCallbackCount = 0;

            FileDbMutationReceipt receipt = new BmsLibraryPackageInstallService().MovePackageFilesWithReceipt(
                package,
                destinationDirectoryPath,
                new BmsLibraryOptionsSnapshot
                {
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                },
                (_, _) => throw new AssertFailedException("createFolderPath should not be called for an explicit destination."),
                exception => exception.Message,
                new RealFileMutationService(),
                new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                _ => { },
                _ =>
                {
                    durableCallbackCount++;
                    return FileDbMutationCommitResult.Durable();
                },
                sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                showMessageBoxOnInstallFail: false);

            Assert.AreEqual(FileDbMutationTerminalState.Failed, receipt.TerminalState);
            Assert.AreEqual(0, durableCallbackCount);
            Assert.IsTrue(Directory.Exists(sourceDirectoryPath));
            Assert.IsTrue(File.Exists(sourceChartPath));
        });
    }
    /// <summary>
    /// 既存ファイル衝突を回避した実宛先をreceipt・準備結果・現在パッケージへ揃え、既存bytesを保って元を消費し、経路間の確定パス不一致を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_CollisionUsesReceiptDestinationForAllPackageState()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourcePath = Path.Combine(tempDirectoryPath, "PendingPkg", "chart.bms");
            string destinationDirectoryPath = Path.Combine(tempDirectoryPath, "Installed", "Pkg");
            string collisionPath = Path.Combine(destinationDirectoryPath, "chart.bms");
            Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
            Directory.CreateDirectory(destinationDirectoryPath);
            File.WriteAllText(sourcePath, "#PLAYER 1\r\n#TITLE source\r\n");
            File.WriteAllText(collisionPath, "#PLAYER 1\r\n#TITLE existing\r\n");
            byte[] sourceBytes = File.ReadAllBytes(sourcePath);
            byte[] collisionBytes = File.ReadAllBytes(collisionPath);

            ChartFile chart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourcePath));
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([chart]);
            package.path = sourcePath;
            package.delete_parent = false;
            string detachedProjectionPath = string.Empty;

            FileDbMutationReceipt receipt = new BmsLibraryPackageInstallService().MovePackageFilesWithReceipt(
                package,
                destinationDirectoryPath,
                new BmsLibraryOptionsSnapshot
                {
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                },
                (_, _) => throw new AssertFailedException("createFolderPath should not be called for an explicit destination."),
                exception => exception.Message,
                new RealFileMutationService(),
                new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                _ => { },
                installResult =>
                {
                    detachedProjectionPath = installResult.AddedCharts.Single().Path;
                    return FileDbMutationCommitResult.Durable();
                },
                sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                showMessageBoxOnInstallFail: false);

            Assert.IsTrue(receipt.DurableCommit);
            string actualDestinationPath = receipt.DestinationPaths.Single(path =>
                File.Exists(path)
                && !string.Equals(path, collisionPath, StringComparison.Ordinal));

            Assert.AreEqual(actualDestinationPath, detachedProjectionPath);
            Assert.AreEqual(actualDestinationPath, package.ChartEntries.Single().Chart.Path);
            Assert.AreEqual(actualDestinationPath, package.path);
            CollectionAssert.AreEqual(collisionBytes, File.ReadAllBytes(collisionPath));
            Assert.IsFalse(File.Exists(sourcePath));
            CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(actualDestinationPath));
        });
    }

    /// <summary>
    /// 単一BMS・単一Bmson・混在フォルダの実衝突解決先をbytesから識別し、準備結果と現在パッケージへ同じパスを渡して、入力形状別の宛先不一致を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    [DataRow("single-bms")]
    [DataRow("single-bmson")]
    [DataRow("directory-mixed")]
    public void MovePackageFilesWithReceipt_FormatShapesShareExactDestinationMap(string shape)
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            bool isDirectoryPackage = string.Equals(shape, "directory-mixed", StringComparison.Ordinal);
            string sourceRootPath = Path.Combine(tempDirectoryPath, "PendingPkg");
            string destinationDirectoryPath = Path.Combine(tempDirectoryPath, "Installed", "Pkg");
            Directory.CreateDirectory(sourceRootPath);
            Directory.CreateDirectory(destinationDirectoryPath);
            var sourcePaths = new List<string>();
            var collisionPaths = new List<string>();
            var sourceBytesByPath = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var collisionBytesByPath = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var entries = new List<PackageChartEntry>();

            void AddBmsChart(string relativePath, string sourceTitle, string existingTitle)
            {
                string sourcePath = Path.Combine(sourceRootPath, relativePath);
                string collisionPath = Path.Combine(destinationDirectoryPath, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
                Directory.CreateDirectory(Path.GetDirectoryName(collisionPath)!);
                File.WriteAllText(sourcePath, "#PLAYER 1\r\n#TITLE " + sourceTitle + "\r\n#00111:01\r\n");
                File.WriteAllText(collisionPath, "#PLAYER 1\r\n#TITLE " + existingTitle + "\r\n#00111:02\r\n");
                sourcePaths.Add(sourcePath);
                collisionPaths.Add(collisionPath);
                sourceBytesByPath[sourcePath] = File.ReadAllBytes(sourcePath);
                collisionBytesByPath[collisionPath] = File.ReadAllBytes(collisionPath);
                entries.Add(PackageChartEntry.FromChart(
                    (
                        BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourcePath)))));
            }

            void AddBmsonChart(string relativePath, string soundName, string md5)
            {
                string sourcePath = Path.Combine(sourceRootPath, relativePath);
                string collisionPath = Path.Combine(destinationDirectoryPath, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
                Directory.CreateDirectory(Path.GetDirectoryName(collisionPath)!);
                File.WriteAllText(sourcePath, CreateBmsonJsonWithSound(soundName));
                File.WriteAllText(collisionPath, CreateBmsonJsonWithSound(soundName + "-existing"));
                sourcePaths.Add(sourcePath);
                collisionPaths.Add(collisionPath);
                sourceBytesByPath[sourcePath] = File.ReadAllBytes(sourcePath);
                collisionBytesByPath[collisionPath] = File.ReadAllBytes(collisionPath);
                entries.Add(PackageChartEntry.FromChart(
                    (ChartTestValues.Empty(ChartFileKind.Bmson) with
                    {
                        Path = sourcePath,
                        Folder = Path.GetDirectoryName(sourcePath),
                        RawTitle = "Bmson " + soundName,
                        Md5 = md5
                    })));
            }

            if (string.Equals(shape, "single-bms", StringComparison.Ordinal))
            {
                AddBmsChart("chart.bms", "single bms source", "single bms existing");
            }
            else if (string.Equals(shape, "single-bmson", StringComparison.Ordinal))
            {
                AddBmsonChart("chart.bmson", "single-bmson", "22222222222222222222222222222222");
            }
            else
            {
                AddBmsChart("chart.bms", "mixed bms source", "mixed bms existing");
                AddBmsonChart("nested\\chart.bmson", "mixed-bmson", "44444444444444444444444444444444");
            }

            ChartPackage package = ChartPackageTestExtensions.CreatePackage(entries);
            package.path = isDirectoryPackage
                ? sourceRootPath
                : sourcePaths.Single();
            package.delete_parent = false;
            List<string> detachedProjectionPaths = [];
            FileDbMutationReceipt receipt = new BmsLibraryPackageInstallService().MovePackageFilesWithReceipt(
                package,
                destinationDirectoryPath,
                new BmsLibraryOptionsSnapshot
                {
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                },
                (_, _) => throw new AssertFailedException("createFolderPath should not be called for an explicit destination."),
                exception => exception.Message,
                new RealFileMutationService(),
                new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                 _ => { },
                 installResult =>
                 {
                     foreach (PackageChartEntry prepared in installResult.AddedEntries)
                     {
                         Assert.IsFalse(package.ChartEntries.Contains(prepared));
                     }
                     CollectionAssert.AreEquivalent(sourcePaths, package.ChartEntries.Select(entry => entry.Chart.Path).ToList());
                     detachedProjectionPaths.AddRange(installResult.AddedCharts.Select(chart => chart.Path));
                     return FileDbMutationCommitResult.Durable();
                 },
                 sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                 showMessageBoxOnInstallFail: false);

            Assert.IsTrue(receipt.DurableCommit);
            List<string> actualDestinationPaths = [.. receipt.DestinationPaths
                .Where(path => File.Exists(path))
                .Where(path => !collisionPaths.Contains(path, StringComparer.Ordinal))];
            Assert.AreEqual(sourcePaths.Count, actualDestinationPaths.Count);
            List<string> livePaths = [.. package.ChartEntries.Select(entry => entry.Chart.Path)];
            foreach (string sourcePath in sourcePaths)
            {
                string actualDestinationPath = actualDestinationPaths.Single(path =>
                    sourceBytesByPath[sourcePath].SequenceEqual(File.ReadAllBytes(path)));
                Assert.IsTrue(detachedProjectionPaths.Contains(actualDestinationPath, StringComparer.Ordinal));
                Assert.IsTrue(livePaths.Contains(actualDestinationPath, StringComparer.Ordinal));
                string collisionPath = collisionPaths.Single(path =>
                    string.Equals(Path.GetRelativePath(destinationDirectoryPath, path),
                        Path.GetRelativePath(sourceRootPath, sourcePath),
                        StringComparison.Ordinal));
                CollectionAssert.AreEqual(collisionBytesByPath[collisionPath], File.ReadAllBytes(collisionPath));
            }
            Assert.AreEqual(
                isDirectoryPackage ? destinationDirectoryPath : actualDestinationPaths.Single(),
                package.path);
        });
    }
    /// <summary>
    /// 同梱通常ファイルの宛先がフォルダなら上書き設定によらず全体を事前拒否し、先行譜面や既存フォルダのbytesを変更する誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    // smart上書きの有無の両方で、ファイルの宛先が既存フォルダなら拒否する。
    [TestMethod]
    [DataRow(true, "BGA")]
    [DataRow(false, "BGA")]
    // 所持集合にない譜面拡張子のファイルも、宛先がフォルダなら採番で回避せず従来どおり事前拒否する。
    [DataRow(true, "extra.bmson")]
    [DataRow(false, "extra.bmson")]
    public void MovePackageFilesWithReceipt_RejectsBundledFileWhenDestinationIsDirectory(bool enableSmartOverwrite, string bundledFileName)
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "PendingPkg");
            string destinationDirectoryPath = Path.Combine(tempDirectoryPath, "Installed", "Pkg");
            string sourceChartPath = CreateBmsFile(sourceDirectoryPath, "chart.bms", "#TITLE Type conflict");
            string sourceBundledFilePath = Path.Combine(sourceDirectoryPath, bundledFileName);
            File.WriteAllText(sourceBundledFilePath, "bundled-file");
            Directory.CreateDirectory(destinationDirectoryPath);
            string destinationBundledDirectoryPath = Path.Combine(destinationDirectoryPath, bundledFileName);
            Directory.CreateDirectory(destinationBundledDirectoryPath);
            string firstSentinelPath = Path.Combine(destinationBundledDirectoryPath, "first.sentinel");
            string secondSentinelPath = Path.Combine(destinationBundledDirectoryPath, "second.sentinel");
            File.WriteAllText(firstSentinelPath, "first-sentinel");
            File.WriteAllText(secondSentinelPath, "second-sentinel");
            byte[] sourceChartBytes = File.ReadAllBytes(sourceChartPath);
            byte[] sourceBundledFileBytes = File.ReadAllBytes(sourceBundledFilePath);
            byte[] firstSentinelBytes = File.ReadAllBytes(firstSentinelPath);
            byte[] secondSentinelBytes = File.ReadAllBytes(secondSentinelPath);
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceChartPath))]);
            package.path = sourceDirectoryPath;
            package.delete_parent = false;
            int durableCallbackCount = 0;

            FileDbMutationReceipt receipt = new BmsLibraryPackageInstallService().MovePackageFilesWithReceipt(
                package,
                destinationDirectoryPath,
                new BmsLibraryOptionsSnapshot
                {
                    EnableSmartComponentOverwrite = enableSmartOverwrite,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                },
                (_, _) => throw new AssertFailedException("createFolderPath should not be called for an explicit destination."),
                exception => exception.Message,
                new RealFileMutationService(),
                new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                _ => { },
                _ =>
                {
                    durableCallbackCount++;
                    return FileDbMutationCommitResult.Durable();
                },
                sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                showMessageBoxOnInstallFail: false);

            Assert.AreEqual(FileDbMutationTerminalState.Failed, receipt.TerminalState);
            Assert.IsFalse(receipt.DurableCommit);
            Assert.AreEqual(0, durableCallbackCount);
            Assert.IsNotNull(receipt.Failure);
            Assert.IsTrue(Directory.Exists(sourceDirectoryPath));
            CollectionAssert.AreEqual(sourceChartBytes, File.ReadAllBytes(sourceChartPath));
            CollectionAssert.AreEqual(sourceBundledFileBytes, File.ReadAllBytes(sourceBundledFilePath));
            Assert.IsTrue(Directory.Exists(destinationDirectoryPath));
            Assert.IsTrue(Directory.Exists(destinationBundledDirectoryPath));
            CollectionAssert.AreEqual(firstSentinelBytes, File.ReadAllBytes(firstSentinelPath));
            CollectionAssert.AreEqual(secondSentinelBytes, File.ReadAllBytes(secondSentinelPath));
            Assert.IsFalse(File.Exists(Path.Combine(destinationDirectoryPath, "chart.bms")));
        });
    }
    /// <summary>
    /// 型衝突の保留パッケージだけを失敗として保持し、前後の独立入力をFS・DB・一覧へ確定して、バッチ全体の停止や衝突入力の部分変更を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void InstallPendingPackagesToEstimatedDestinations_RejectsConflictingPackageAndContinuesIndependentPackages()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string installRootPath = Path.Combine(tempRootPath, "pending-route-installed");
            string firstSourceDirectoryPath = Path.Combine(tempRootPath, "pending-route-first");
            string conflictSourceDirectoryPath = Path.Combine(tempRootPath, "pending-route-conflict");
            string thirdSourceDirectoryPath = Path.Combine(tempRootPath, "pending-route-third");
            string firstDestinationDirectoryPath = Path.Combine(installRootPath, "first");
            string conflictDestinationDirectoryPath = Path.Combine(installRootPath, "conflict");
            string thirdDestinationDirectoryPath = Path.Combine(installRootPath, "third");
            string firstChartPath = CreateBmsFile(firstSourceDirectoryPath, "first.bms", "#TITLE Pending first");
            string conflictChartPath = CreateBmsFile(conflictSourceDirectoryPath, "conflict.bms", "#TITLE Pending conflict\n#WAVAA missing.wav\n#00111:AA\n");
            string thirdChartPath = CreateBmsFile(thirdSourceDirectoryPath, "third.bms", "#TITLE Pending third");
            string conflictBundledFilePath = Path.Combine(conflictSourceDirectoryPath, "BGA");
            File.WriteAllText(conflictBundledFilePath, "conflicting bundled file");
            Directory.CreateDirectory(firstDestinationDirectoryPath);
            Directory.CreateDirectory(conflictDestinationDirectoryPath);
            Directory.CreateDirectory(thirdDestinationDirectoryPath);
            string conflictDestinationDirectoryPathForBundledFile = Path.Combine(conflictDestinationDirectoryPath, "BGA");
            Directory.CreateDirectory(conflictDestinationDirectoryPathForBundledFile);
            string conflictSentinelPath = Path.Combine(conflictDestinationDirectoryPathForBundledFile, "sentinel.txt");
            File.WriteAllText(conflictSentinelPath, "destination sentinel");

            ChartPackage firstPackage = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(firstChartPath)),
                    firstDestinationDirectoryPath));
            ChartPackage conflictPackage = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(conflictChartPath)),
                    conflictDestinationDirectoryPath));
            ChartPackage thirdPackage = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(thirdChartPath)),
                    thirdDestinationDirectoryPath));
            firstPackage.path = firstSourceDirectoryPath;
            conflictPackage.path = conflictSourceDirectoryPath;
            thirdPackage.path = thirdSourceDirectoryPath;
            firstPackage.delete_parent = conflictPackage.delete_parent = thirdPackage.delete_parent = false;

            BmsLibraryPackageInstallService.InitializePendingResourceHealth(conflictPackage.ChartEntries.Single());

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installRootPath,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([firstPackage, conflictPackage, thirdPackage]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };

            PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(
                [firstPackage, conflictPackage, thirdPackage], new LibraryOperationNotices());

            Assert.IsTrue(result.SessionReceipt.DurableCommit);
            Assert.IsFalse(result.SessionReceipt.HasRequiredFailure);
            Assert.AreEqual(2, result.PendingPackagesToRemove.Count);
            Assert.AreEqual(2, result.DeferredInstalledPackages.Count);
            Assert.AreEqual(1, result.FailedPackages.Count);
            Assert.AreSame(conflictPackage, result.FailedPackages.Single());
            Assert.AreEqual(1, result.SessionReceipt.ItemFailures.Count);
            Assert.IsTrue(result.SessionReceipt.ItemFailures[0].IsDestinationTypeConflictRefusal);
            Assert.AreEqual(1, result.DestinationTypeConflicts.Count);
            Assert.AreEqual(conflictBundledFilePath, result.DestinationTypeConflicts[0].SourcePath);
            Assert.AreEqual(
                conflictDestinationDirectoryPathForBundledFile,
                result.DestinationTypeConflicts[0].DestinationPath);
            Assert.IsFalse(result.DestinationTypeConflicts[0].ExpectedIsDirectory);
            Assert.IsTrue(result.DestinationTypeConflicts[0].ExistingIsDirectory);

            Assert.IsTrue(File.Exists(Path.Combine(firstDestinationDirectoryPath, "first.bms")));
            Assert.IsTrue(File.Exists(Path.Combine(thirdDestinationDirectoryPath, "third.bms")));
            Assert.IsTrue(File.Exists(conflictChartPath));
            Assert.IsTrue(File.Exists(conflictBundledFilePath));
            Assert.IsTrue(Directory.Exists(conflictDestinationDirectoryPathForBundledFile));
            Assert.AreEqual("destination sentinel", File.ReadAllText(conflictSentinelPath));
            Assert.AreEqual(1, library.ChartPackagesPending.Count);
            Assert.AreSame(conflictPackage, library.ChartPackagesPending.Single());
            File.WriteAllText(Path.Combine(conflictSourceDirectoryPath, "missing.wav"), "later audio");
            library.RemoveInstallDestination(conflictPackage.ChartEntries, conflictPackage);
            Assert.AreEqual(0, conflictPackage.ChartEntries.Single().Chart.WAVHealth);
            Assert.AreEqual(2, library.ChartPackagesInstalled.Count);
            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            Assert.AreEqual(
                1,
                verifySongDb.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    Path.Combine(firstDestinationDirectoryPath, "first.bms")));
            Assert.AreEqual(
                0,
                verifySongDb.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    conflictChartPath));
            Assert.AreEqual(
                1,
                verifySongDb.ExecuteScalar<int>(
                    "SELECT COUNT(1) FROM song WHERE path = ?;",
                    Path.Combine(thirdDestinationDirectoryPath, "third.bms")));
        });
    }
    /// <summary>
    /// 通常・強制導入で開始前に消えた入力の固定指定を保留に残し、同じMD5の後続だけを実導入・保存して、失敗入力のハッシュ予約や指定の拡散を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    // falseは通常導入、trueは強制導入で同じ開始前入力消失を注入する。
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InstallPendingPackages_RejectsMissingSourceAndContinuesIndependentPackages(bool force)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb((songDbPath, root) =>
        {
            string installationRoot = Path.Combine(root, "Installed");
            string[] sources = [Path.Combine(root, "First"), Path.Combine(root, "Missing"), Path.Combine(root, "Last")];
            string[] titles = ["First", "Shared", "Shared"];
            var packages = new List<ChartPackage>();
            for (int i = 0; i < sources.Length; i++)
            {
                if (!force) { Directory.CreateDirectory(Path.Combine(installationRoot, titles[i])); }
                string chartPath = CreateBmsFile(sources[i], "chart.bms", "#TITLE " + titles[i]);
                ChartPackage package = ChartPackageTestExtensions.CreatePackage(
                    ChartPackageTestExtensions.CreateEntryWithInstallDestination(
                        BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chartPath)),
                        Path.Combine(installationRoot, titles[i])));
                package.path = sources[i];
                package.delete_parent = false;
                packages.Add(package);
            }
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, seedSongDb =>
            {
                seedSongDb.CreateTable<LR2SongDBExtended.install>();
                foreach (ChartPackage package in packages)
                {
                    seedSongDb.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
                }
            });
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    BMSInstallDir = installationRoot,
                    FolderNameFormat = "%TITLE%",
                    DeletePendingPackageSourceAfterInstall = false,
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                })
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection(packages),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            foreach (ChartPackage pending in packages)
            {
                PackageChartEntry entry = pending.ChartEntries.Single();
                library.AssignEncoding([entry.Chart], "big5", pendingEntries: [entry]);
            }
            // 保留一覧への読み込み後、導入操作を開始する前に source が削除された状態です。
            Directory.Delete(sources[1], recursive: true);

            LibraryMutationSessionReceipt receipt = force
                ? library.ForceInstallPendingPackagesWithReceipt(
                    packages, approveNormalInstallOverride: true,
                    approvedNormalInstallOverridePackages: null, new LibraryOperationNotices(), reportAtTerminal: true)
                : library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(
                    packages, new LibraryOperationNotices(), reportAtTerminal: true).SessionReceipt;

            Assert.IsTrue(receipt.DurableCommit);
            Assert.IsTrue(receipt.HasRequiredFailure);
            Assert.IsFalse(receipt.HasDurableFinalizationFailure);
            Assert.IsNull(receipt.PhysicalFailure);
            Assert.IsNull(receipt.FailedTarget);
            Assert.AreEqual(0, receipt.UnprocessedTargets.Count);
            Assert.AreEqual(0, receipt.DestinationTypeConflicts.Count);
            Assert.AreEqual(1, receipt.ItemFailures.Count);
            Assert.AreEqual(sources[1], receipt.ItemFailures[0].Target.SourcePath);
            Assert.IsInstanceOfType(receipt.ItemFailures[0].Failure, typeof(FileNotFoundException));
            Assert.AreEqual(1, library.ChartPackagesPending.Count);
            Assert.AreSame(packages[1], library.ChartPackagesPending.Single());
            Assert.AreEqual(sources[1], packages[1].path);
            Assert.AreEqual(
                Path.Combine(installationRoot, "Shared"),
                packages[1].ChartEntries.Single().Chart.InstallDestination);
            Assert.AreEqual(2, library.ChartPackagesInstalled.Count);
            Assert.AreEqual("big5", packages[1].ChartEntries.Single().Chart.EncodingName);
            Assert.IsTrue(packages[1].ChartEntries.Single().Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            Assert.IsTrue(File.Exists(Path.Combine(installationRoot, "First", "chart.bms")));
            Assert.IsTrue(File.Exists(Path.Combine(installationRoot, "Shared", "chart.bms")));
            Assert.IsFalse(Directory.Exists(sources[1]));

            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            CollectionAssert.AreEquivalent(
                new[]
                {
                    Path.Combine(installationRoot, "First", "chart.bms"),
                    Path.Combine(installationRoot, "Shared", "chart.bms")
                },
                verifySongDb.Table<LR2SongDB.song>().Select(row => row.path).ToArray());
            Assert.AreEqual(sources[1], verifySongDb.Table<LR2SongDBExtended.install>().Single().path);
            foreach (string title in new[] { "First", "Shared" })
            {
                LR2SongDBExtended.maintenance saved = verifySongDb.Find<LR2SongDBExtended.maintenance>(
                    Path.Combine(installationRoot, title, "chart.bms"));
                Assert.IsNotNull(saved);
                Assert.AreEqual("big5", saved.encoding);
                Assert.IsTrue(saved.is_encoding_fixed);
            }
            Assert.IsNull(verifySongDb.Find<LR2SongDBExtended.maintenance>(Path.Combine(sources[1], "chart.bms")));
        });
    }
    /// <summary>
    /// 宛先ルートが通常ファイルならフォルダ作成や保存callbackの前に型衝突として拒否し、元譜面と既存ファイルの破損を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_RejectsFileDestinationRootBeforeMutation()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "PendingPkg");
            string destinationPath = Path.Combine(tempDirectoryPath, "Installed");
            string sourceChartPath = CreateBmsFile(sourceDirectoryPath, "chart.bms", "#TITLE Root conflict");
            File.WriteAllText(destinationPath, "existing destination file");
            byte[] sourceBytes = File.ReadAllBytes(sourceChartPath);
            int durableCallbackCount = 0;
            ChartPackage package = ChartPackageTestExtensions.CreatePackage(
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceChartPath)));
            package.path = sourceDirectoryPath;
            package.delete_parent = false;

            FileDbMutationReceipt receipt = new BmsLibraryPackageInstallService().MovePackageFilesWithReceipt(
                package,
                destinationPath,
                new BmsLibraryOptionsSnapshot
                {
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                },
                (_, _) => throw new AssertFailedException("createFolderPath should not be called for an explicit destination."),
                exception => exception.Message,
                new RealFileMutationService(),
                new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                _ => { },
                _ =>
                {
                    durableCallbackCount++;
                    return FileDbMutationCommitResult.Durable();
                },
                sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                showMessageBoxOnInstallFail: false);

            Assert.AreEqual(FileDbMutationTerminalState.Failed, receipt.TerminalState);
            Assert.IsFalse(receipt.DurableCommit);
            Assert.AreEqual(0, durableCallbackCount);
            FileDbMutationDestinationTypeConflict conflict = receipt.DestinationTypeConflicts.Single();
            Assert.AreEqual(sourceDirectoryPath, conflict.SourcePath);
            Assert.AreEqual(destinationPath, conflict.DestinationPath);
            Assert.IsTrue(conflict.ExpectedIsDirectory);
            Assert.IsFalse(conflict.ExistingIsDirectory);
            Assert.IsTrue(Directory.Exists(sourceDirectoryPath));
            CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(sourceChartPath));
            Assert.AreEqual("existing destination file", File.ReadAllText(destinationPath));
        });
    }
    /// <summary>
    /// 明示順の後半資源に型衝突があれば先行資源を公開せず保存callbackも呼ばない。終端に一時準備が残らないことを確認し、パッケージの部分変更を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void BuildComponentMovePlan_ExplicitOrderedCandidatesRejectWholePackageBeforePromotion()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "PendingPkg");
            string destinationDirectoryPath = Path.Combine(tempDirectoryPath, "Installed", "Pkg");
            Directory.CreateDirectory(sourceDirectoryPath);
            Directory.CreateDirectory(destinationDirectoryPath);
            string firstSourcePath = Path.Combine(sourceDirectoryPath, "normal.bin");
            string secondSourcePath = Path.Combine(sourceDirectoryPath, "BGA");
            File.WriteAllText(firstSourcePath, "normal");
            File.WriteAllText(secondSourcePath, "bundled-file");
            string secondDestinationPath = Path.Combine(destinationDirectoryPath, "BGA");
            Directory.CreateDirectory(secondDestinationPath);
            string sentinelPath = Path.Combine(secondDestinationPath, "sentinel.txt");
            File.WriteAllText(sentinelPath, "sentinel");
            ComponentMovePlanBuildResult componentPlan = new BmsLibraryPackageInstallService().BuildComponentMovePlan(
                [firstSourcePath, secondSourcePath],
                destinationDirectoryPath,
                excludedComponentPaths: null);
            Assert.AreEqual(2, componentPlan.PlanItems.Count);
            Assert.AreEqual(firstSourcePath, componentPlan.PlanItems[0].SourcePath);
            Assert.AreEqual(secondSourcePath, componentPlan.PlanItems[1].SourcePath);
            var mutationPaths = componentPlan.PlanItems.Select(item =>
            {
                string stagingPath = LongPathFileSystem.CreateMutationSiblingPath(item.DestinationPath, "stage");
                string backupPath = LongPathFileSystem.EntryExists(item.DestinationPath)
                    ? LongPathFileSystem.CreateMutationSiblingPath(item.DestinationPath, "backup")
                    : string.Empty;
                return new FileDbMutationPathPlan(
                    item.SourcePath,
                    item.DestinationPath,
                    stagingPath,
                    backupPath,
                    isDirectory: false);
            }).ToList();
            FileDbMutationPlan plan = new(
                Guid.NewGuid(),
                mutationPaths,
                [firstSourcePath, secondSourcePath],
                [],
                recursiveSourceCleanup: false);
            bool durableCallbackCalled = false;
            FileDbMutationReceipt receipt = new FileDbMutationExecutor(
                plan,
                new RealFileMutationService(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree))
                .Execute(() =>
                {
                    durableCallbackCalled = true;
                    return FileDbMutationCommitResult.Durable();
                });

            Assert.AreEqual(FileDbMutationTerminalState.Failed, receipt.TerminalState);
            Assert.IsFalse(receipt.DurableCommit);
            Assert.IsFalse(durableCallbackCalled);
            Assert.IsInstanceOfType(receipt.Failure, typeof(FileDbMutationDestinationTypeConflictException));
            Assert.IsTrue(File.Exists(firstSourcePath));
            Assert.IsFalse(File.Exists(Path.Combine(destinationDirectoryPath, "normal.bin")));
            Assert.IsTrue(File.Exists(secondSourcePath));
            Assert.IsTrue(Directory.Exists(secondDestinationPath));
            Assert.AreEqual("sentinel", File.ReadAllText(sentinelPath));
            foreach (FileDbMutationPathPlan path in mutationPaths)
            {
                Assert.IsFalse(LongPathFileSystem.FileExists(path.StagingPath));
                Assert.IsFalse(LongPathFileSystem.EntryExists(path.BackupPath));
            }
        });
    }
    /// <summary>
    /// 保存callback時に元譜面を、durable finalizer時に元ディレクトリを保ち、終端後は元入力を片付けて導入先を保持します。実親参照の導入前警告は準備中のliveに残し、成功detached/liveで解除して資源参照を保持します。保守後の通常解放と新規再構築は実ライブラリ導入の表示検証へ分担します。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_DurableCommitFinalizesSourceAfterCanonicalFinalizer()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "PendingPkg");
            string destinationDirectoryPath = Path.Combine(tempDirectoryPath, "Installed", "Pkg");
            Directory.CreateDirectory(destinationDirectoryPath);
            Directory.CreateDirectory(sourceDirectoryPath);
            string chartPath = Path.Combine(sourceDirectoryPath, "chart.bms");
            File.WriteAllText(chartPath, "#PLAYER 1\n#TITLE Receipt success\n#WAV01 ../missing.wav\n#00111:01\n");
            ChartFile chart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chartPath));
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([chart]);
            package.path = sourceDirectoryPath;
            package.delete_parent = false;
            var service = new BmsLibraryPackageInstallService();
            bool callbackSawSource = false;
            bool durableFinalizerSawSource = false;
            PackageChartEntry live = package.ChartEntries.Single();
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(live);
            Assert.IsTrue(live.Chart.Warnings.Any(w => w.Kind == ChartWarningKind.UnsupportedResourcePath));

            FileDbMutationReceipt receipt = service.MovePackageFilesWithReceipt(
                package,
                destinationDirectoryPath,
                new BmsLibraryOptionsSnapshot
                {
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                },
                (_, _) => throw new AssertFailedException("createFolderPath should not be called for an explicit destination."),
                exception => exception.Message,
                new RealFileMutationService(),
                new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                 _ => { },
                 prepared =>
                 {
                     Assert.IsTrue(live.Chart.Warnings.Any(w => w.Kind == ChartWarningKind.UnsupportedResourcePath));
                     Assert.IsFalse(prepared.AddedEntries.Single().Chart.Warnings.Any(w => w.Kind == ChartWarningKind.UnsupportedResourcePath));
                     Assert.IsFalse(prepared.AddedCharts.Single().Warnings.Any(w => w.Kind == ChartWarningKind.UnsupportedResourcePath));
                     callbackSawSource = Directory.Exists(sourceDirectoryPath) && File.Exists(chartPath);
                     return FileDbMutationCommitResult.Durable(() => durableFinalizerSawSource = Directory.Exists(sourceDirectoryPath));
                 },
                 sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                 showMessageBoxOnInstallFail: false,
                 onPreflightPrepared: prepared =>
                 {
                     Assert.AreNotSame(live, prepared.AddedEntries.Single());
                     Assert.IsTrue(live.Chart.Warnings.Any(w => w.Kind == ChartWarningKind.UnsupportedResourcePath));
                     Assert.IsFalse(prepared.AddedEntries.Single().Chart.Warnings.Any(w => w.Kind == ChartWarningKind.UnsupportedResourcePath));
                 });

            Assert.AreEqual(FileDbMutationTerminalState.Completed, receipt.TerminalState);
            Assert.IsTrue(receipt.DurableCommit);
            Assert.AreEqual(0, receipt.CompensationAttemptCount);
            Assert.IsTrue(callbackSawSource);
            Assert.IsTrue(durableFinalizerSawSource);
            Assert.IsFalse(Directory.Exists(sourceDirectoryPath));
            Assert.IsTrue(File.Exists(Path.Combine(destinationDirectoryPath, "chart.bms")));
            Assert.AreEqual(chartPath, chart.Path);
            Assert.AreEqual(Path.Combine(destinationDirectoryPath, "chart.bms"), package.ChartEntries.Single().Chart.Path);
            Assert.IsFalse(live.Chart.Warnings.Any(w => w.Kind == ChartWarningKind.UnsupportedResourcePath));
            Assert.IsTrue(live.Chart.Resources.Any(reference => reference.RestrictsAutomaticDestination));
        });
    }
    /// <summary>
    /// 強制導入では排他解放後に各エントリを通知し、先行購読者の例外後も後続通知・DB・物理確定を保って、通知失敗による中断を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void ForceInstallPendingPackages_PublishesEntryNotificationsAfterLeaseAndBestEffort()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "PendingNotification");
            string installRootPath = Path.Combine(tempRootPath, "Installed");
            string firstChartPath = CreateBmsFile(
                sourceDirectoryPath,
                "first.bms",
                "#TITLE Notification Package");
            string secondChartPath = CreateBmsFile(
                sourceDirectoryPath,
                "second.bms",
                "#TITLE Notification Package");
            ChartFile firstChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(firstChartPath));
            ChartFile secondChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondChartPath));
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([firstChart, secondChart]);
            package.path = sourceDirectoryPath;
            package.delete_parent = false;

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    FolderNameFormat = "%TITLE%",
                    BMSInstallDir = installRootPath
                });
            library.BmsCharts = [firstChart, secondChart];
            library.ChartPackagesPending = CreatePackageCollection([package]);
            library.ChartPackagesInstalled = CreatePackageCollection([]);

            int firstNotificationCount = 0;
            int secondNotificationCount = 0;
            bool firstNotificationAcquiredLease = false;
            bool secondNotificationAcquiredLease = false;
            Exception? callbackFailure = null;
            package.ChartEntries[0].PropertyChanged += (_, _) =>
            {
                firstNotificationCount++;
                try
                {
                    using LibraryFileMutationLease lease = library.Lr2Synchronization.TryBeginMutation(
                        "test_notification_after_force_install");
                    if (lease == null)
                    {
                        throw new InvalidOperationException("The notification still held the package mutation lease.");
                    }
                    firstNotificationAcquiredLease = true;
                }
                catch (Exception exception)
                {
                    callbackFailure ??= exception;
                }
                throw new InvalidOperationException("first subscriber failure");
            };
            package.ChartEntries[1].PropertyChanged += (_, _) =>
            {
                secondNotificationCount++;
                try
                {
                    using LibraryFileMutationLease lease = library.Lr2Synchronization.TryBeginMutation(
                        "test_notification_after_force_install_later_entry");
                    if (lease == null)
                    {
                        throw new InvalidOperationException("The later notification still held the package mutation lease.");
                    }
                    secondNotificationAcquiredLease = true;
                }
                catch (Exception exception)
                {
                    callbackFailure ??= exception;
                }
            };

            LibraryMutationSessionReceipt receipt = library.ForceInstallPendingPackagesWithReceipt(
                [package],
                approveNormalInstallOverride: true,
                approvedNormalInstallOverridePackages: null, new LibraryOperationNotices());

            Assert.IsNull(callbackFailure, callbackFailure?.ToString());
            Assert.IsTrue(firstNotificationCount > 0);
            Assert.IsTrue(secondNotificationCount > 0);
            Assert.IsTrue(firstNotificationAcquiredLease);
            Assert.IsTrue(secondNotificationAcquiredLease);
            Assert.IsTrue(receipt.DurableCommit);
            Assert.IsFalse(receipt.HasRequiredFailure);
            Assert.IsFalse(receipt.ManualRecoveryRequired);
            Assert.AreEqual(0, library.ChartPackagesPending.Count);
            Assert.AreEqual(1, library.ChartPackagesInstalled.Count);
            Assert.AreSame(package, library.ChartPackagesInstalled.Single());
            Assert.AreNotEqual(sourceDirectoryPath, package.path, ignoreCase: true);
            Assert.IsTrue(Directory.Exists(package.path));
            Assert.IsFalse(Directory.Exists(sourceDirectoryPath));
            foreach (PackageChartEntry entry in package.ChartEntries)
            {
                Assert.IsTrue(
                    entry.Chart.Path.StartsWith(
                        package.path + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase));
                Assert.IsTrue(File.Exists(entry.Chart.Path));
            }

            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            List<LR2SongDB.song> installedRows = [.. verifySongDb.Table<LR2SongDB.song>()];
            Assert.IsTrue(package.ChartEntries.All(entry =>
                installedRows.Any(row => string.Equals(row.path, entry.Chart.Path, StringComparison.OrdinalIgnoreCase))));
        });
    }
    /// <summary>
    /// 自動導入の全物理準備後にDB反映が失敗したら部分一覧・保存行を公開せず、元入力と実フォルダの回復候補を残して、未確定成功の公開を検出する。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    [TestMethod]
    public void InstallChartPackagesAutoWithProgress_CanonicalApplyFailurePublishesNoPartialPackageState()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string installRootPath = Path.Combine(tempRootPath, "AutoInstalled");
            string firstSourceDirectoryPath = Path.Combine(tempRootPath, "AutoPendingFirst");
            string secondSourceDirectoryPath = Path.Combine(tempRootPath, "AutoPendingSecond");
            string thirdSourceDirectoryPath = Path.Combine(tempRootPath, "AutoPendingThird");
            CreateBmsFile(firstSourceDirectoryPath, "first.bms", "#TITLE Auto Prefix First");
            CreateBmsFile(secondSourceDirectoryPath, "second.bms", "#TITLE Auto Prefix Second");
            CreateBmsFile(thirdSourceDirectoryPath, "third.bms", "#TITLE Auto Prefix Third");
            string firstDestinationChartPath = Path.Combine(installRootPath, "Auto Prefix First", "first.bms");
            string secondDestinationChartPath = Path.Combine(installRootPath, "Auto Prefix Second", "second.bms");
            string thirdDestinationChartPath = Path.Combine(installRootPath, "Auto Prefix Third", "third.bms");
            string firstDestinationDirectoryPath = Path.GetDirectoryName(firstDestinationChartPath)!;
            string secondDestinationDirectoryPath = Path.GetDirectoryName(secondDestinationChartPath)!;
            string thirdDestinationDirectoryPath = Path.GetDirectoryName(thirdDestinationChartPath)!;

            using (LR2SongDBExtended seedSongDb = databaseScope.OpenSongWrite(songDbPath))
            {
                string escapedSecondDestinationChartPath = secondDestinationChartPath.Replace("'", "''");
                seedSongDb.Execute(
                    "CREATE TRIGGER fail_second_auto_install_target BEFORE INSERT ON song WHEN NEW.path = '"
                    + escapedSecondDestinationChartPath
                    + "' BEGIN SELECT RAISE(ABORT, 'forced second auto-install target failure'); END;");
            }

            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                new RealFileMutationService(),
                new RecordingDialogService(),
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    FolderNameFormat = "%TITLE%",
                    BMSInstallDir = installRootPath,
                    KeepInstallablePackagesPending = false
                });
            library.BmsCharts = [];
            Directory.CreateDirectory(installRootPath);
            library.FixtureSettings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([installRootPath]);

            PackageInstallCommandResult commandResult = library.InstallChartPackagesAutoWithProgressAsync(
                [firstSourceDirectoryPath, secondSourceDirectoryPath, thirdSourceDirectoryPath],
                CancellationToken.None,
                new RecordingPackageInstallProgressWriter(), new LibraryOperationNotices()).GetAwaiter().GetResult();

            Assert.IsFalse(commandResult.HasDurableCommit);
            Assert.IsTrue(commandResult.HasRequiredFailure);
            Assert.IsNotNull(commandResult.SessionReceipt.ApplyFailure);
            Assert.IsFalse(commandResult.ManualRecoveryRequired);
            Assert.AreEqual(0, commandResult.RegisteredPackages.Count);
            Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
            Assert.AreEqual(0, library.ChartPackagesPending.Count);

            // セッション全体のDB失敗を対象別補償へ読み替えず、準備済み物理出力を回復候補として残す。
            // 保存確定前なので元入力の片付けは始まらない。
            Assert.IsTrue(File.Exists(firstDestinationChartPath));
            Assert.IsTrue(File.Exists(secondDestinationChartPath));
            Assert.IsTrue(File.Exists(thirdDestinationChartPath));
            Assert.IsTrue(Directory.Exists(firstSourceDirectoryPath));
            Assert.IsTrue(Directory.Exists(secondSourceDirectoryPath));
            Assert.IsTrue(Directory.Exists(thirdSourceDirectoryPath));
            // 自動採番パッケージの物理準備単位はフォルダなので、
            // 回復候補にも実際に昇格したフォルダ境界を残す。
            Assert.IsTrue(commandResult.RecoveryPaths.Contains(firstDestinationDirectoryPath, StringComparer.OrdinalIgnoreCase));
            Assert.IsTrue(commandResult.RecoveryPaths.Contains(secondDestinationDirectoryPath, StringComparer.OrdinalIgnoreCase));
            Assert.IsTrue(commandResult.RecoveryPaths.Contains(thirdDestinationDirectoryPath, StringComparer.OrdinalIgnoreCase));

            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            List<LR2SongDB.song> installedRows = [.. verifySongDb.Table<LR2SongDB.song>()];
            Assert.IsFalse(installedRows.Any(row => string.Equals(
                row.path,
                firstDestinationChartPath,
                StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(installedRows.Any(row => string.Equals(
                row.path,
                secondDestinationChartPath,
                StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(installedRows.Any(row => string.Equals(
                row.path,
                thirdDestinationChartPath,
                StringComparison.OrdinalIgnoreCase)));
            Assert.AreEqual(0, verifySongDb.Table<LR2SongDBExtended.install>().Count());
        });
    }
    /// <summary>
    /// 強制導入の途中コピーが失敗しても先行成功とその文字コードだけを一回保存し、構造警告も成功分だけ解除します。失敗・未処理保留の指定と構造警告・実評価したLR2警告の種類と事実・物理失敗を保ち、未実行資源や指定の拡散を検出します。
    /// </summary>
    /// <remarks>実ライブラリの保存・排他・通知経路に接続するため独立したSQLite DBと実フォルダを用いる。</remarks>
    // 第一値は終端集約、第二値はコピー中の入力消失(falseは別のコピー失敗)を選ぶ。
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void ForceInstallPendingPackages_PreservesPhysicalSuccessPrefixAndUnprocessedSuffix(
        bool reportAtTerminal,
        bool sourceFileMissingDuringCopy)
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath, string tempRootPath)
        {
            string installRootPath = Path.Combine(tempRootPath, "Installed");
            string firstSourceDirectoryPath = Path.Combine(tempRootPath, "PendingFirst");
            string secondSourceDirectoryPath = Path.Combine(tempRootPath, "PendingSecond-🎵");
            string thirdSourceDirectoryPath = Path.Combine(tempRootPath, "PendingThird-🎵");
            string firstChartPath = CreateBmsFileWithResources(
                firstSourceDirectoryPath, "first.bms", "#TITLE Prefix First", "first-resource");
            string secondChartPath = CreateBmsFileWithResources(
                secondSourceDirectoryPath, "second.bms", "#TITLE Prefix Second", "second-resource");
            string thirdChartPath = CreateBmsFileWithResources(
                thirdSourceDirectoryPath, "third.bms", "#TITLE Prefix Third", "third-resource");
            ChartFile firstChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(firstChartPath));
            ChartFile secondChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondChartPath));
            ChartFile thirdChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(thirdChartPath));
            ChartPackage firstPackage = ChartPackageTestExtensions.CreatePackage([firstChart]);
            ChartPackage secondPackage = ChartPackageTestExtensions.CreatePackage([secondChart]);
            ChartPackage thirdPackage = ChartPackageTestExtensions.CreatePackage([thirdChart]);
            firstPackage.path = firstSourceDirectoryPath;
            secondPackage.path = secondSourceDirectoryPath;
            thirdPackage.path = thirdSourceDirectoryPath;
            firstPackage.delete_parent = false;
            secondPackage.delete_parent = false;
            thirdPackage.delete_parent = false;

            string firstDestinationDirectoryPath = Path.Combine(installRootPath, "Prefix First");
            string secondDestinationDirectoryPath = Path.Combine(installRootPath, "Prefix Second");
            string secondDestinationChartPath = Path.Combine(secondDestinationDirectoryPath, "second.bms");
            var fileMutations = new RealFileMutationService();
            fileMutations.BeforeCopy = sourcePath =>
            {
                if (string.Equals(sourcePath, secondSourceDirectoryPath, StringComparison.OrdinalIgnoreCase)
                    || sourcePath.StartsWith(secondSourceDirectoryPath + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (sourceFileMissingDuringCopy)
                    {
                        // 開始前の存在確認を通過後、コピー中に一ファイルが失われるケースです。
                        // 同じ FileNotFoundException でも事前拒否へ格下げしてはいけません。
                        File.Delete(secondChartPath);
                        throw new FileNotFoundException("source disappeared during copy", secondChartPath);
                    }
                    throw new IOException("forced second force-install physical failure");
                }
            };

            var dialogs = new FileDbReportRecordingDialogs();
            var library = new TestBmsLibrary(databaseScope,
                songDbPath,
                null,
                null,
                fileMutations,
                dialogs,
                new TestUiScheduler(() => null!),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = false,
                    FolderNameFormat = "%TITLE%",
                    BMSInstallDir = installRootPath
                });
            library.BmsCharts = [firstChart, secondChart, thirdChart];
            library.ChartPackagesPending = CreatePackageCollection([firstPackage, secondPackage, thirdPackage]);
            library.ChartPackagesInstalled = CreatePackageCollection([]);

            var originalLr2Warnings = new Dictionary<ChartPackage, ChartWarning[]>();
            foreach (ChartPackage pending in new[] { firstPackage, secondPackage, thirdPackage })
            {
                PackageChartEntry pendingEntry = pending.ChartEntries.Single();
                pendingEntry.SetWarning(ChartWarningKind.SingleBmsFile);
                BmsLibraryPackageInstallService.InitializePendingResourceHealth(pendingEntry);
                originalLr2Warnings.Add(pending, (pendingEntry.Chart.Warnings ?? [])
                    .Where(warning => warning.Category == ChartWarningCategory.Lr2Compatibility).ToArray());
                Assert.AreEqual(!ReferenceEquals(pending, firstPackage), originalLr2Warnings[pending]
                    .Any(warning => warning.Kind == ChartWarningKind.Lr2PathEncodingUnsupported));
                library.AssignEncoding([pendingEntry.Chart], "big5", pendingEntries: [pendingEntry]);
                Assert.IsTrue(pendingEntry.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            }

            LibraryResourceIndexOwner resourceOwner = LibraryResourceIndexTestSupport.GetOwner(library);
            resourceOwner.Replace(LibraryResourceIndex.CreateFromCanonicalArrays(
                [], [], [], [], [], [], [], new Dictionary<uint, string[]>(), new Dictionary<uint, string[]>(), new Dictionary<uint, string[]>()));
            LibraryResourceIndexSnapshot before = resourceOwner.CaptureSnapshot();

            var notices = new LibraryOperationNotices();
            LibraryMutationSessionReceipt receipt = library.ForceInstallPendingPackagesWithReceipt(
                [firstPackage, secondPackage, thirdPackage],
                approveNormalInstallOverride: true,
                approvedNormalInstallOverridePackages: null, notices, reportAtTerminal: reportAtTerminal);
            Assert.AreEqual(reportAtTerminal ? 0 : 1, notices.Snapshot().Count);
            Assert.AreEqual(0, dialogs.ModelMessages);

            Assert.IsTrue(receipt.DurableCommit);
            Assert.IsTrue(receipt.HasRequiredFailure);
            Assert.AreEqual(1, receipt.ApplyCounts.InstalledTargetApplyCount);
            Assert.AreEqual(1, receipt.ApplyCounts.RequiredPublicationCount);
            foreach (ChartPackage pending in new[] { secondPackage, thirdPackage })
            {
                Assert.AreEqual("big5", pending.ChartEntries.Single().Chart.EncodingName);
                Assert.AreEqual(ChartWarning.Create(ChartWarningKind.SingleBmsFile), pending.ChartEntries.Single().Chart.Warnings.Single(warning => warning.Kind == ChartWarningKind.SingleBmsFile));
                CollectionAssert.AreEquivalent(originalLr2Warnings[pending],
                    (pending.ChartEntries.Single().Chart.Warnings ?? [])
                        .Where(warning => warning.Category == ChartWarningCategory.Lr2Compatibility).ToArray());
                Assert.IsTrue(pending.ChartEntries.Single().Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                Assert.AreEqual(pending.ChartEntries.Single().Chart.Path,
                    pending.ChartEntries.Single().Chart.ResourceHealthMaintenanceSnapshot.Path);
            }
            Assert.IsNotNull(receipt.PhysicalFailure);
            Assert.AreEqual(0, receipt.ItemFailures.Count);
            Assert.IsFalse(receipt.ManualRecoveryRequired);
            Assert.IsNotNull(receipt.FailedTarget);
            StringAssert.StartsWith(receipt.FailedTarget.SourcePath, secondSourceDirectoryPath);
            Assert.AreEqual(1, receipt.UnprocessedTargets.Count);
            Assert.AreEqual(thirdSourceDirectoryPath, receipt.UnprocessedTargets[0].SourcePath, ignoreCase: true);

            Assert.AreEqual(1, library.ChartPackagesInstalled.Count);
            Assert.AreSame(firstPackage, library.ChartPackagesInstalled.Single());
            Assert.IsFalse((firstPackage.ChartEntries.Single().Chart.Warnings ?? []).Any(warning => warning.Category == ChartWarningCategory.PackageLayout));
            Assert.IsFalse((library.BmsCharts.Single(chart => chart.Path == Path.Combine(firstDestinationDirectoryPath, "first.bms"))
                .Warnings ?? []).Any(warning => warning.Category == ChartWarningCategory.PackageLayout));
            Assert.AreEqual(2, library.ChartPackagesPending.Count);
            CollectionAssert.Contains(library.ChartPackagesPending.ToList(), secondPackage);
            CollectionAssert.Contains(library.ChartPackagesPending.ToList(), thirdPackage);
            CollectionAssert.DoesNotContain(library.ChartPackagesPending.ToList(), firstPackage);

            Assert.IsFalse(Directory.Exists(firstSourceDirectoryPath));
            Assert.IsTrue(File.Exists(Path.Combine(installRootPath, "Prefix First", "first.bms")));
            Assert.AreEqual(
                Path.Combine(installRootPath, "Prefix First", "first.bms"),
                firstPackage.ChartEntries.Single().Chart.Path);
            Assert.AreEqual(secondSourceDirectoryPath, secondPackage.path);
            Assert.IsTrue(Directory.Exists(secondSourceDirectoryPath));
            Assert.IsFalse(Directory.Exists(secondDestinationDirectoryPath));
            Assert.AreEqual(thirdSourceDirectoryPath, thirdPackage.path);
            Assert.IsTrue(Directory.Exists(thirdSourceDirectoryPath));
            Assert.IsFalse(Directory.Exists(Path.Combine(installRootPath, "Prefix Third")));

            LibraryResourceIndexSnapshot after = resourceOwner.CaptureSnapshot();
            Assert.AreEqual(before.Generation + 1, after.Generation);
            CollectionAssert.AreEquivalent(new[] { firstDestinationDirectoryPath },
                after.DirectoryLookupCache.Keys.ToArray());
            AssertResourceCandidates(after, "first-resource", firstDestinationDirectoryPath);
            AssertResourceCandidates(after, "second-resource");
            // パッケージごとに異なるキーを使い、失敗・未実行の資源が先行成功の候補に隠れないようにする。
            AssertResourceCandidates(after, "third-resource");
            foreach (string resourceKey in new[] { "first-resource", "second-resource", "third-resource" })
            {
                AssertResourceCandidates(before, resourceKey);
            }
            Assert.AreEqual(0, before.DirectoryLookupCache.Count);
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 },
                File.ReadAllBytes(Path.Combine(firstDestinationDirectoryPath, "first-resource.wav")));
            Assert.IsTrue(File.Exists(Path.Combine(firstDestinationDirectoryPath, "first-resource.png")));
            Assert.IsTrue(File.Exists(Path.Combine(firstDestinationDirectoryPath, "first-resource.mp4")));
            Assert.IsTrue(File.Exists(thirdChartPath));

            using LR2SongDBExtended verifySongDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            List<LR2SongDB.song> installedRows = [.. verifySongDb.Table<LR2SongDB.song>()];
            Assert.IsTrue(installedRows.Any(row => string.Equals(
                row.path,
                Path.Combine(installRootPath, "Prefix First", "first.bms"),
                StringComparison.OrdinalIgnoreCase)));
            LR2SongDBExtended.maintenance savedEncoding = verifySongDb.Find<LR2SongDBExtended.maintenance>(
                Path.Combine(installRootPath, "Prefix First", "first.bms"));
            Assert.IsNotNull(savedEncoding);
            Assert.AreEqual("big5", savedEncoding.encoding);
            Assert.IsTrue(savedEncoding.is_encoding_fixed);
            Assert.IsNull(verifySongDb.Find<LR2SongDBExtended.maintenance>(secondChartPath));
            Assert.IsNull(verifySongDb.Find<LR2SongDBExtended.maintenance>(thirdChartPath));
            Assert.IsFalse(installedRows.Any(row => string.Equals(
                row.path,
                secondDestinationChartPath,
                StringComparison.OrdinalIgnoreCase)));
        });
    }
    /// <summary>
    /// 通常同等と、後続通常先でもある実在suffix同内容の省略を保ち、元入力はdurable後だけ消費します。予約だけで同内容先を除外する退行や後続上書きを検出します。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MovePackageFilesWithReceipt_SmartSameComponentDeletesSourceDuringFinalize(bool protectedSuffix)
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "PendingSame");
            string destinationDirectoryPath = Path.Combine(tempDirectoryPath, "InstalledSame");
            Directory.CreateDirectory(sourceDirectoryPath);
            Directory.CreateDirectory(destinationDirectoryPath);
            string sourcePath = Path.Combine(sourceDirectoryPath, "notes.txt");
            string destinationPath = Path.Combine(destinationDirectoryPath, "notes.txt");
            string otherSource = Path.Combine(sourceDirectoryPath, "notes(1).txt");
            if (protectedSuffix)
            {
                WriteProtectedNameFile(sourceDirectoryPath, "notes.txt", [2, 3], true);
                WriteProtectedNameFile(sourceDirectoryPath, "notes(1).txt", [4, 5, 6], true);
                WriteProtectedNameFile(destinationDirectoryPath, "notes.txt", [1], false);
                WriteProtectedNameFile(destinationDirectoryPath, "notes(1).txt", [2, 3], false);
            }
            else
            {
                File.WriteAllText(sourcePath, "same-content");
                File.WriteAllText(destinationPath, "same-content");
                File.SetLastWriteTimeUtc(destinationPath, File.GetLastWriteTimeUtc(sourcePath));
            }
            ChartPackage package = ChartPackageTestExtensions.CreatePackage(Enumerable.Empty<ChartFile>());
            package.path = sourceDirectoryPath;
            package.delete_parent = false;
            var service = new BmsLibraryPackageInstallService();
            bool callbackSawSource = false;

            FileDbMutationReceipt receipt = service.MovePackageFilesWithReceipt(
                package,
                destinationDirectoryPath,
                new BmsLibraryOptionsSnapshot
                {
                    EnableSmartComponentOverwrite = true,
                    KeepSmartOverwriteProtectedFilesByRenaming = protectedSuffix
                },
                (_, _) => throw new AssertFailedException("createFolderPath should not be called for an explicit destination."),
                exception => exception.Message,
                new RealFileMutationService(),
                new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                _ => { },
                 _ =>
                 {
                     callbackSawSource = File.Exists(sourcePath) && (!protectedSuffix || File.Exists(otherSource));
                     return FileDbMutationCommitResult.Durable();
                 },
                 sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                 showMessageBoxOnInstallFail: false);

            Assert.AreEqual(FileDbMutationTerminalState.Completed, receipt.TerminalState);
            Assert.IsTrue(receipt.DurableCommit);
            Assert.IsTrue(callbackSawSource);
            Assert.IsFalse(File.Exists(sourcePath));
            Assert.IsFalse(Directory.Exists(sourceDirectoryPath));
            Assert.IsTrue(File.Exists(destinationPath));
            if (protectedSuffix)
            {
                AssertProtectedNameFiles(destinationDirectoryPath, new Dictionary<string, byte[]>
                {
                    ["notes.txt"] = [1],
                    ["notes(1).txt"] = [2, 3],
                    ["notes(1)(1).txt"] = [4, 5, 6]
                });
                Assert.IsFalse(File.Exists(otherSource));
            }
        });
    }
    /// <summary>
    /// 所持集合にない譜面拡張子のファイルが宛先の同名ファイルと更新日時が異なっても、同内容の場合は宛先を保って採番せず、
    /// 入力元をdurable確定の後にだけ消費します。宛先が異なる拡張子のバックアップの短縮名なら、同内容でも実名が譜面拡張子のファイルを別に配置します。
    /// スマート上書きのオン・オフに関わらず同じで、内容の同一を日時で代用する誤りと確定前の消費を検出します。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void MovePackageFilesWithReceipt_UnownedChartExtensionSameContentKeepsDestinationAndConsumesSourceAfterDurable(bool enableSmartOverwrite, bool backup)
    {
        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourceDirectoryPath = Path.Combine(tempDirectoryPath, "PendingChartSame");
            string destinationDirectoryPath = Path.Combine(tempDirectoryPath, "InstalledChartSame");
            string sourceName = backup ? "REFERE~1.BMS" : "extra.bmson";
            string existingName = backup ? "ReferenceChart.bmsbackup" : "extra.bmson";
            byte[] original = backup ? "#TITLE Extra\r\n#BPM 120\r\n#00111:01\r\n"u8.ToArray() : [7, 8, 9];
            string sourcePath = WriteProtectedNameFile(sourceDirectoryPath, sourceName, original, true);
            WriteProtectedNameFile(destinationDirectoryPath, existingName, original, false);
            var expected = new Dictionary<string, byte[]> { [existingName] = original };
            if (backup)
            {
                string chartName = File.Exists(Path.Combine(destinationDirectoryPath, sourceName)) ? "REFERE~1(1).BMS" : sourceName;
                expected.Add(chartName, original);
            }
            ChartPackage package = ChartPackageTestExtensions.CreatePackage(Enumerable.Empty<ChartFile>());
            package.path = sourceDirectoryPath;
            package.delete_parent = false;
            bool callbackSawSource = false;

            FileDbMutationReceipt receipt = new BmsLibraryPackageInstallService().MovePackageFilesWithReceipt(
                package,
                destinationDirectoryPath,
                new BmsLibraryOptionsSnapshot
                {
                    EnableSmartComponentOverwrite = enableSmartOverwrite,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                },
                (_, _) => throw new AssertFailedException("createFolderPath should not be called for an explicit destination."),
                exception => exception.Message,
                new RealFileMutationService(),
                new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                _ => { },
                _ =>
                {
                    callbackSawSource = File.Exists(sourcePath);
                    return FileDbMutationCommitResult.Durable();
                },
                sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                showMessageBoxOnInstallFail: false);

            Assert.AreEqual(FileDbMutationTerminalState.Completed, receipt.TerminalState);
            Assert.IsTrue(receipt.DurableCommit);
            Assert.IsTrue(callbackSawSource);
            Assert.IsFalse(File.Exists(sourcePath));
            AssertProtectedNameFiles(destinationDirectoryPath, expected);
        });
    }
    /// <summary>
    /// 単体BMS・BMSONは宛先未指定でも明示宛先でもファイルだけを配置し、兄弟を保持します。
    /// 自動命名をフォルダ移動へ読み替える誤りと、明示宛先差分での衝突回避・現在パス更新の欠落を検出します。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void MovePackageFilesWithReceipt_SingleFilePackageFinalizesFileSource(bool bmson, bool automaticDestination)
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            string sourcePath = Path.Combine(tempDirectoryPath, bmson ? "single.bmson" : "single.bms");
            string destinationDirectoryPath = Path.Combine(tempDirectoryPath, "InstalledSingle");
            string sourceText = bmson ? CreateBmsonJsonWithSound("missing.wav") : "#PLAYER 1\r\n#TITLE Single";
            File.WriteAllText(sourcePath, sourceText);
            string sibling = Path.Combine(tempDirectoryPath, "readme.txt");
            File.WriteAllText(sibling, "keep sibling");
            string destinationPath = Path.Combine(destinationDirectoryPath, Path.GetFileName(sourcePath));
            if (!automaticDestination)
            {
                Directory.CreateDirectory(destinationDirectoryPath);
                File.WriteAllText(destinationPath, "existing chart");
            }
            string expectedDestinationPath = automaticDestination ? destinationPath
                : Path.Combine(destinationDirectoryPath, Path.GetFileNameWithoutExtension(sourcePath) + "_" + Path.GetExtension(sourcePath));
            ChartFile chart = bmson ? ChartTestValues.ReadBmson(sourcePath)
                : BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourcePath));
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([chart]);
            package.path = sourcePath;
            package.delete_parent = false;
            var service = new BmsLibraryPackageInstallService();

            FileDbMutationReceipt receipt = service.MovePackageFilesWithReceipt(
                package,
                automaticDestination ? null : destinationDirectoryPath,
                new BmsLibraryOptionsSnapshot
                {
                    EnableSmartComponentOverwrite = false,
                    KeepSmartOverwriteProtectedFilesByRenaming = false
                },
                (_, _) => automaticDestination ? destinationDirectoryPath
                    : throw new AssertFailedException("createFolderPath should not be called for an explicit destination."),
                exception => exception.Message,
                new RealFileMutationService(),
                new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                _ => { },
                 _ => FileDbMutationCommitResult.Durable(),
                 sourceCleanupPolicy: PackageSourceCleanupPolicy.PreserveUnconsumedContents,
                 showMessageBoxOnInstallFail: false);

            Assert.AreEqual(FileDbMutationTerminalState.Completed, receipt.TerminalState);
            Assert.IsTrue(receipt.DurableCommit);
            Assert.IsFalse(File.Exists(sourcePath));
            Assert.AreEqual(sourceText, File.ReadAllText(expectedDestinationPath));
            Assert.AreEqual("keep sibling", File.ReadAllText(sibling));
            Assert.IsTrue(Directory.Exists(tempDirectoryPath));
            if (!automaticDestination)
            {
                Assert.AreEqual("existing chart", File.ReadAllText(destinationPath));
            }
            Assert.AreEqual(sourcePath, chart.Path);
            Assert.AreEqual(expectedDestinationPath, package.ChartEntries.Single().Chart.Path);
        });
    }

    /// <summary>
    /// Bmsonを保護資源の対象外、テキストを保護対象と分類し、譜面の上書き判断へ資源保護を誤適用する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void IsSmartOverwriteProtectedExtension_DoesNotTreatBmsonAsProtectedResource()
    {
        Assert.IsFalse(BmsLibraryPackageInstallService.IsSmartOverwriteProtectedExtension("chart.bmson"));
        Assert.IsTrue(BmsLibraryPackageInstallService.IsSmartOverwriteProtectedExtension("notes.txt"));
    }

    /// <summary>
    /// 管理一覧に一譜面しかなくても実在する二譜面を全選択すると資源ごと削除し、再走査した集合と成功件数・除去pathの不一致を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void DeletePendingCharts_DeletesWholePackageDirectoryWhenSelectionCoversPackage()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            var service = new BmsLibraryPackageInstallService();
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "PendingPkg");
            Directory.CreateDirectory(packageDirectoryPath);
            string chartPath = Path.Combine(packageDirectoryPath, "chart.bms");
            File.WriteAllText(chartPath, "#PLAYER 1\r\n");
            string secondChartPath = Path.Combine(packageDirectoryPath, "second.bms");
            File.WriteAllText(secondChartPath, "#PLAYER 1\r\n#TITLE second\r\n");
            File.WriteAllText(Path.Combine(packageDirectoryPath, "sound.wav"), "resource");
            string resourceDirectoryPath = Path.Combine(packageDirectoryPath, "images");
            Directory.CreateDirectory(resourceDirectoryPath);
            File.WriteAllText(Path.Combine(resourceDirectoryPath, "stage.png"), "image");
            ChartFile chart = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", chartPath);
            ChartFile secondChart = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", secondChartPath);
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([chart]);
            package.path = packageDirectoryPath;
            package.delete_parent = false;

            PendingFileDeletionResult result = service.DeletePendingCharts(
                [chart, secondChart],
                [package],
                sendToRecycleBin: false,
                deleteContainingPackageFoldersWhenNoBms: true,
                new RealFileMutationService(),
                null,
                null);

            Assert.AreEqual(2, result.Requested);
            Assert.AreEqual(2, result.Processed);
            Assert.AreEqual(2, result.Removed);
            Assert.AreEqual(0, result.Failed);
            Assert.AreEqual(0, result.Skipped);
            CollectionAssert.AreEquivalent(new[] { chartPath, secondChartPath }, result.ChartPathsToRemove);
            Assert.IsFalse(Directory.Exists(packageDirectoryPath));
        });
    }

    /// <summary>
    /// 完全捕捉後に不正または有効未選択の子BMSONを追加したfolderと、復元部分一覧でも、選択BMSだけを削除し非対象の譜面・資源を保つ。
    /// </summary>
    /// <remarks>小さい実FSと本番の発見・削除サービスを使い、全体skipと誤ったフォルダ削除をともに検出する。</remarks>
    [TestMethod]
    [DataRow("added-invalid-child")]
    [DataRow("restored-invalid")]
    [DataRow("added-unselected-child")]
    public void DeletePendingCharts_ChangedOrRestoredFoldersDeleteOnlySelectedFiles(string provenance)
    {
        WithTemporaryDirectory(tempDirectoryPath =>
        {
            string packagePath = Path.Combine(tempDirectoryPath, "package");
            string nested = Path.Combine(packagePath, "nested");
            Directory.CreateDirectory(packagePath);
            string selectedPath = Path.Combine(packagePath, "selected.bms");
            File.WriteAllText(selectedPath, "#PLAYER 1\r\n#TITLE selected\r\n#BPM 120\r\n#00111:01\r\n");
            string unselectedPath = Path.Combine(nested, "unselected.bmson");
            string resourcePath = Path.Combine(nested, "sound.wav");
            void AddUnselectedChild()
            {
                Directory.CreateDirectory(nested);
                File.WriteAllText(unselectedPath, provenance == "added-unselected-child" ? CreateBmsonJsonWithSound("sound.wav") : "{invalid json");
                File.WriteAllBytes(resourcePath, [3, 1, 4]);
            }
            var service = new BmsLibraryPackageInstallService();
            ChartPackage package;
            if (provenance == "restored-invalid")
            {
                AddUnselectedChild();
                package = new ChartPackage { path = packagePath };
            }
            else
            {
                ChartPackageDiscoveryResult discovery = service.SearchChartPackagesRecursivelyWithMetadata(packagePath);
                Assert.IsTrue(discovery.IsComplete);
                package = discovery.Packages.Single();
            }
            Assert.AreEqual(packagePath, package.path);
            Assert.AreEqual(1, package.ChartEntries.Count);
            ChartFile selected = package.ChartEntries.Single().Chart;
            Assert.AreEqual(selectedPath, selected.Path);
            if (provenance != "restored-invalid") { AddUnselectedChild(); }
            byte[] unselectedBytes = File.ReadAllBytes(unselectedPath);
            byte[] resourceBytes = File.ReadAllBytes(resourcePath);

            PendingFileDeletionResult result = service.DeletePendingCharts(
                [selected], [package], sendToRecycleBin: false, deleteContainingPackageFoldersWhenNoBms: true,
                new RealFileMutationService(), null, null);

            Assert.AreEqual(1, result.Requested);
            Assert.AreEqual(1, result.Processed);
            Assert.AreEqual(1, result.Removed);
            Assert.AreEqual(0, result.Failed);
            Assert.AreEqual(0, result.Skipped);
            CollectionAssert.AreEqual(new[] { selectedPath }, result.ChartPathsToRemove);
            Assert.IsFalse(File.Exists(selectedPath));
            Assert.IsTrue(Directory.Exists(packagePath));
            CollectionAssert.AreEqual(unselectedBytes, File.ReadAllBytes(unselectedPath));
            CollectionAssert.AreEqual(resourceBytes, File.ReadAllBytes(resourcePath));
        });
    }

    /// <summary>
    /// Bmsonパッケージの全譜面選択とフォルダ削除指定で同梱資源も実削除し、種類によるフォルダ片付けの欠落を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void DeletePendingCharts_DeletesWholeAdapterlessBmsonPackageDirectoryFromPackageSelectionWithoutMaterializing()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            var service = new BmsLibraryPackageInstallService();
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "PendingBmsonPkg");
            Directory.CreateDirectory(packageDirectoryPath);
            string bmsonPath = Path.Combine(packageDirectoryPath, "chart.bmson");
            File.WriteAllText(bmsonPath, CreateBmsonJsonWithSound("sound.wav"));
            File.WriteAllText(Path.Combine(packageDirectoryPath, "sound.wav"), "resource");
            ChartFile bmsonSong = ChartTestValues.ReadBmson(bmsonPath);
            var adapterlessBmsonEntry = PackageChartEntry.FromChart((bmsonSong));
            var package = ChartPackage.FromChartEntries([adapterlessBmsonEntry]);
            package.path = packageDirectoryPath;

            PendingFileDeletionResult result = service.DeletePendingCharts(
                [adapterlessBmsonEntry.Chart],
                [package],
                sendToRecycleBin: false,
                deleteContainingPackageFoldersWhenNoBms: true,
                new RealFileMutationService(),
                null,
                null);

            Assert.AreEqual(1, result.Requested);
            Assert.AreEqual(1, result.Processed);
            Assert.AreEqual(1, result.Removed);
            Assert.AreEqual(0, result.Failed);
            Assert.AreEqual(0, result.Skipped);
            CollectionAssert.AreEqual(new[] { bmsonPath }, result.ChartPathsToRemove);
            Assert.IsFalse(Directory.Exists(packageDirectoryPath));
        });
    }

    /// <summary>
    /// フォルダ削除を指定しないBmson選択は譜面ファイルを実削除して対象結果へ返し、種類による削除漏れを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void DeletePendingCharts_DeletesAdapterlessBmsonChartByPathWithoutMaterializing()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            var service = new BmsLibraryPackageInstallService();
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "PendingBmsonPkg");
            Directory.CreateDirectory(packageDirectoryPath);
            string bmsonPath = Path.Combine(packageDirectoryPath, "chart.bmson");
            File.WriteAllText(bmsonPath, CreateBmsonJsonWithSound("sound.wav"));
            File.WriteAllText(Path.Combine(packageDirectoryPath, "sound.wav"), "resource");
            ChartFile bmsonSong = ChartTestValues.ReadBmson(bmsonPath);
            var adapterlessBmsonEntry = PackageChartEntry.FromChart((bmsonSong));
            var package = ChartPackage.FromChartEntries([adapterlessBmsonEntry]);
            package.path = packageDirectoryPath;

            PendingFileDeletionResult result = service.DeletePendingCharts(
                [adapterlessBmsonEntry.Chart],
                [package],
                sendToRecycleBin: false,
                deleteContainingPackageFoldersWhenNoBms: false,
                new RealFileMutationService(),
                null,
                null);

            Assert.AreEqual(1, result.Requested);
            Assert.AreEqual(1, result.Processed);
            Assert.AreEqual(1, result.Removed);
            Assert.AreEqual(0, result.Failed);
            Assert.AreEqual(0, result.Skipped);
            CollectionAssert.AreEqual(new[] { bmsonPath }, result.ChartPathsToRemove);
            Assert.IsFalse(File.Exists(bmsonPath));
        });
    }

    /// <summary>
    /// Bmsonのパッケージフォルダ削除が失敗すると元譜面と資源を保ち、失敗対象を報告して、失敗を削除成功や一覧除去へ読み替える誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void DeletePendingCharts_FailedPackageFolderDeleteDoesNotMaterializeAdapterlessBmsonEntries()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            var service = new BmsLibraryPackageInstallService();
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "PendingBmsonPkg");
            Directory.CreateDirectory(packageDirectoryPath);
            string bmsonPath = Path.Combine(packageDirectoryPath, "chart.bmson");
            File.WriteAllText(bmsonPath, CreateBmsonJsonWithSound("sound.wav"));
            File.WriteAllText(Path.Combine(packageDirectoryPath, "sound.wav"), "resource");
            ChartFile bmsonSong = ChartTestValues.ReadBmson(bmsonPath);
            var adapterlessBmsonEntry = PackageChartEntry.FromChart((bmsonSong));
            var package = ChartPackage.FromChartEntries([adapterlessBmsonEntry]);
            package.path = packageDirectoryPath;

            PendingFileDeletionResult result = service.DeletePendingCharts(
                [adapterlessBmsonEntry.Chart],
                [package],
                sendToRecycleBin: false,
                deleteContainingPackageFoldersWhenNoBms: true,
                new FailingDeleteDirectoryFileMutationService(),
                null,
                null);

            Assert.AreEqual(1, result.Requested);
            Assert.AreEqual(1, result.Processed);
            Assert.AreEqual(0, result.Removed);
            Assert.AreEqual(1, result.Failed);
            Assert.AreEqual(1, result.Failures.Count);
            Assert.IsTrue(result.Failures[0].IsDirectory);
            Assert.AreEqual(packageDirectoryPath, result.Failures[0].Path);
            Assert.AreEqual(0, result.Skipped);
            Assert.AreEqual(0, result.ChartPathsToRemove.Count);
            Assert.IsTrue(File.Exists(bmsonPath));
            Assert.IsTrue(File.Exists(Path.Combine(packageDirectoryPath, "sound.wav")));
            Assert.IsTrue(Directory.Exists(packageDirectoryPath));
        });
    }

    /// <summary>
    /// 混在とBmsonのみのパッケージからBMSだけを捕捉し、拡張子修正の対象へBmsonを混ぜる誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void GetPendingBmsFormatChartFilesSnapshot_ExcludesBmsonCharts()
    {
        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            var service = new BmsLibraryPackageInstallService();
            string bmsonPath = Path.Combine(tempDirectoryPath, "chart.bmson");
            File.WriteAllText(bmsonPath, CreateBmsonJsonWithSound("sound.wav"));
            ChartFile bmsFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Path.Combine(tempDirectoryPath, "chart.bms"));
            var adapterlessBmsonEntry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(bmsonPath)));
            var plainBmsonPathEntry = PackageChartEntry.FromChart((ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = Path.Combine(tempDirectoryPath, "plain.bmson"),
                Md5 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
            }));
            var package = ChartPackage.FromChartEntries([PackageChartEntry.FromChart((bmsFile)), adapterlessBmsonEntry, plainBmsonPathEntry]);
            var adapterlessBmsonPackage = ChartPackage.FromChartEntries([adapterlessBmsonEntry]);

            List<ChartFile> result = service.GetPendingBmsFormatChartFilesSnapshot([package, adapterlessBmsonPackage]);

            CollectionAssert.AreEqual(new[] { bmsFile }, result.ToArray());
        });
    }

    /// <summary>
    /// 対象譜面が空なら件数なしを返して変更callbackを呼ばず、空入力から不要な変更処理を始める誤りを検出する。
    /// </summary>
    [TestMethod]
    public void RenamePendingZeroNoteBmsFormatChartsToInvalidExtensions_EmptyInputDoesNotInvokeRename()
    {
        var service = new BmsLibraryPackageInstallService();
        int renameCallCount = 0;

        PendingZeroNoteRenameResult result = service.RenamePendingZeroNoteBmsFormatChartsToInvalidExtensions(
            [],
            delegate
            {
                renameCallCount++;
                return new RenameInvalidExtensionOutcome
                {
                    Action = RenameInvalidExtensionAction.Renamed
                };
            });

        Assert.AreEqual(0, result.Total);
        Assert.AreEqual(0, result.Processed);
        Assert.AreEqual(0, renameCallCount);
    }

    /// <summary>
    /// 拡張子変更・重複削除・失敗を別件数と対象結果へ分け、成功パスだけを登録解除へ渡して、失敗対象の誤除去を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void RenamePendingBmsFormatChartFileExtensions_ReturnsRenamedDuplicateDeletedAndFailedFiles()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            var service = new BmsLibraryPackageInstallService();
            var fileOperationService = new BmsLibraryLibraryFileOperationsService();
            var fileMutationService = new RealFileMutationService();
            string renameSourcePath = Path.Combine(tempDirectoryPath, "rename_me.bms");
            string duplicateSourcePath = Path.Combine(tempDirectoryPath, "duplicate.bms");
            string duplicateDestinationPath = Path.Combine(tempDirectoryPath, "duplicate.bme");
            string failureSourcePath = Path.Combine(tempDirectoryPath, "failure.bms");
            File.WriteAllText(renameSourcePath, "rename");
            File.WriteAllText(duplicateSourcePath, "same");
            File.WriteAllText(duplicateDestinationPath, "same");
            File.WriteAllText(failureSourcePath, "failure");
            ChartFile renameFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", renameSourcePath);
            ChartFile duplicateFile = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", duplicateSourcePath);
            ChartFile failureFile = CreateFile("cccccccccccccccccccccccccccccccc", failureSourcePath);
            duplicateFile = duplicateFile with { Md5 = fileOperationService.TryComputeFileMd5ForPath(duplicateSourcePath) };

            PendingExtensionRenameResult result = service.RenamePendingBmsFormatChartFileExtensions(
                [
                    (renameFile),
                    (duplicateFile),
                    (failureFile)
                ],
                ".bme",
                delegate (ChartFile file, string requestedPath)
                {
                    if (ReferenceEquals(file, failureFile))
                    {
                        return new RenameInvalidExtensionOutcome
                        {
                            Action = RenameInvalidExtensionAction.Skipped,
                            FinalPath = requestedPath,
                            FailureException = new IOException("failure")
                        };
                    }
                    return fileOperationService.ProcessInvalidExtensionRename(file, requestedPath, fileMutationService, null);
                });

            Assert.AreEqual(3, result.Total);
            Assert.AreEqual(1, result.Renamed);
            Assert.AreEqual(1, result.DuplicateDeleted);
            Assert.AreEqual(1, result.Skipped);
            Assert.AreEqual(1, result.Failed);
            CollectionAssert.AreEquivalent(new[] { renameFile.Path, duplicateFile.Path }, result.ChartPathsToRemove);
            Assert.AreEqual(1, result.Failures.Count);
            Assert.AreSame(failureFile, result.Failures[0].File);
        });
    }

    /// <summary>
    /// 単一譜面の導入後に元親が空なら親も削除し、消費済みの空フォルダが残る誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_DeletesParentDirectory_WhenRemainingFilesAreEmpty()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            SafeDeleteMoveSetup setup = CreateSingleChartParentDeleteSetup(tempDirectoryPath, "install-target", "#TITLE Installed");

            bool moved = ExecuteSingleChartParentDeleteMoveWithReceipt(setup, independentlyOwnedLookup: null);

            Assert.IsTrue(moved);
            Assert.IsFalse(Directory.Exists(setup.ParentDirectoryPath));
            Assert.IsTrue(File.Exists(Path.Combine(setup.DestinationDirectoryPath, "install-target.bms")));
        });
    }

    /// <summary>
    /// 導入後の元親に未所持譜面が残れば親と残譜面を保ち、未導入入力を巻き込む片付けを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_KeepsParentDirectory_WhenUninstalledChartRemains()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            SafeDeleteMoveSetup setup = CreateSingleChartParentDeleteSetup(tempDirectoryPath, "install-target", "#TITLE Installed");
            string remainingChartPath = CreateBmsFile(setup.ParentDirectoryPath, "remain-uninstalled.bms", "#TITLE Remain Uninstalled");

            bool moved = ExecuteSingleChartParentDeleteMoveWithReceipt(setup, independentlyOwnedLookup: null);

            Assert.IsTrue(moved);
            Assert.IsTrue(Directory.Exists(setup.ParentDirectoryPath));
            Assert.IsTrue(File.Exists(remainingChartPath));
            Assert.IsTrue(File.Exists(Path.Combine(setup.DestinationDirectoryPath, "install-target.bms")));
        });
    }

    /// <summary>
    /// 独立所持で裏付けた残譜面を通常は整理し、別保留の単体完全一致・directory配下があれば追加整理全体だけを見送ります。同prefix兄弟は保護範囲へ含めません。
    /// </summary>
    /// <remarks>実receiptとFSで本人の正常移動・元消費、独立所持コピー、親の削除可否を確認します。保留入力は本番の一回列挙で捕捉し、捕捉後のpackage.path変更で元範囲を失わないことも確認します。実ZIP・DB・表示への接続はSplitZipKeepsOtherPendingInputが分担します。</remarks>
    [TestMethod]
    [DataRow("none", false)]
    [DataRow("file", true)]
    [DataRow("directory", true)]
    [DataRow("prefix-sibling", false)]
    public void MovePackageFilesWithReceipt_DeletesParentDirectory_WhenOnlyInstalledChartsRemain(string referenceKind, bool preserveResiduals)
    {
        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            SafeDeleteMoveSetup setup = CreateSingleChartParentDeleteSetup(tempDirectoryPath, "install-target", "#TITLE Installed");
            string remainingChartPath = CreateBmsFile(setup.ParentDirectoryPath, "remain-installed.bms", "#TITLE Remain Installed");
            string unreferencedPath = CreateBmsFile(setup.ParentDirectoryPath, "unreferenced.bms", "#TITLE Unreferenced Installed");
            byte[] residualBytes = File.ReadAllBytes(remainingChartPath);
            string independentlyOwnedPath = Path.Combine(tempDirectoryPath, "Installed", "Owned", "remain-installed.bms");
            Directory.CreateDirectory(Path.GetDirectoryName(independentlyOwnedPath) ?? throw new AssertFailedException());
            File.Copy(remainingChartPath, independentlyOwnedPath);
            string otherOwnedPath = Path.Combine(Path.GetDirectoryName(independentlyOwnedPath) ?? throw new AssertFailedException(), "unreferenced.bms");
            File.Copy(unreferencedPath, otherOwnedPath);
            IInstalledChartLookupIndex lookup = CreateInstalledChartLookup([
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(independentlyOwnedPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(otherOwnedPath))]);
            List<ChartPackage> pending = [setup.Package];
            if (referenceKind != "none")
            {
                var other = ChartPackage.FromChartEntries([]);
                other.path = referenceKind switch
                {
                    "file" => remainingChartPath,
                    "directory" => setup.ParentDirectoryPath,
                    _ => Path.Combine(setup.ParentDirectoryPath, "remain")
                };
                if (referenceKind == "prefix-sibling") { Directory.CreateDirectory(other.path); }
                // delete_parentを元入力scopeへ拡げると同prefix兄弟行まで整理を見送るため、trueで確認します。
                other.delete_parent = true;
                pending.Add(other);
            }
            PendingInstallBatchPlan plan = new BmsLibraryPackageInstallService().BuildEstimatedInstallBatchPlan([], pending, lookup);
            if (pending.Count > 1) { pending[1].path = Path.Combine(tempDirectoryPath, "changed-after-capture"); }
            bool moved = ExecuteSingleChartParentDeleteMoveWithReceipt(
                setup, lookup, new PendingInstallInputProtection(setup.Package, plan.InputReferences));

            Assert.IsTrue(moved);
            Assert.AreEqual(preserveResiduals, Directory.Exists(setup.ParentDirectoryPath));
            Assert.AreEqual(preserveResiduals, File.Exists(remainingChartPath));
            Assert.AreEqual(preserveResiduals, File.Exists(unreferencedPath), "別保留が一つでも参照すれば追加整理全体を見送ります。");
            Assert.IsFalse(File.Exists(setup.SourceChartPath));
            Assert.IsTrue(File.Exists(Path.Combine(setup.DestinationDirectoryPath, "install-target.bms")));
            CollectionAssert.AreEqual(residualBytes, File.ReadAllBytes(independentlyOwnedPath));
            if (preserveResiduals) { CollectionAssert.AreEqual(residualBytes, File.ReadAllBytes(remainingChartPath)); }
        });
    }

    /// <summary>
    /// 残譜面の独立所持コピーは、実ファイルが実在する一件があって初めて元親の追加削除の根拠になる。DB上の所持だけ（実ファイル欠落）なら追加削除を行わず、
    /// 元の親と残存物を残したまま導入自体は成功する。欠落と実在が並ぶ場合は、実在する一件で裏付けが成立し削除する（候補の並び順に依存しない）。
    /// DB行だけで残存物を削除する誤り、最初の候補だけを確かめる誤り、導入ごと拒否する誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。所持の照会は、実在するファイルから作ってから削除したパスを使う。</remarks>
    // 第一値は所持側の候補（missing=欠落、present=実在。名前の昇順に並ぶ）、第二値は追加削除が行われること。
    [TestMethod]
    [DataRow("missing-only", false)]
    [DataRow("missing-then-present", true)]
    [DataRow("present-then-missing", true)]
    public void MovePackageFilesWithReceipt_RetainsResiduals_WhenIndependentOwnershipHasNoActualFile(string candidates, bool expectResidualCleanup)
    {
        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            SafeDeleteMoveSetup setup = CreateSingleChartParentDeleteSetup(tempDirectoryPath, "install-target", "#TITLE Installed");
            string remainingChartPath = CreateBmsFile(setup.ParentDirectoryPath, "remain-installed.bms", "#TITLE Remain Installed");
            byte[] residualBytes = File.ReadAllBytes(remainingChartPath);
            string ownedDirectory = Path.Combine(tempDirectoryPath, "Installed", "Owned");
            Directory.CreateDirectory(ownedDirectory);
            List<ChartFile> owned = [];
            List<string> missing = [];
            string[] names = candidates switch
            {
                "missing-only" => ["a.bms"],
                "missing-then-present" => ["a.bms", "b.bms"],
                _ => ["a.bms", "b.bms"]
            };
            for (int index = 0; index < names.Length; index++)
            {
                string path = Path.Combine(ownedDirectory, names[index]);
                File.Copy(remainingChartPath, path);
                owned.Add(BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)));
                bool isMissing = candidates switch
                {
                    "missing-only" => true,
                    "missing-then-present" => index == 0,
                    _ => index == 1
                };
                if (isMissing) { missing.Add(path); }
            }
            InstalledChartLookupIndexSnapshot lookup = CreateInstalledChartLookup(owned);
            foreach (string path in missing) { File.Delete(path); }

            bool moved = ExecuteSingleChartParentDeleteMoveWithReceipt(setup, lookup);

            Assert.IsTrue(moved, "導入自体は拒否しません。");
            Assert.IsFalse(File.Exists(setup.SourceChartPath));
            Assert.IsTrue(File.Exists(Path.Combine(setup.DestinationDirectoryPath, "install-target.bms")));
            Assert.AreEqual(!expectResidualCleanup, Directory.Exists(setup.ParentDirectoryPath));
            Assert.AreEqual(!expectResidualCleanup, File.Exists(remainingChartPath));
            if (!expectResidualCleanup) { CollectionAssert.AreEqual(residualBytes, File.ReadAllBytes(remainingChartPath)); }
        });
    }

    /// <summary>
    /// 所持譜面が元親の片付け範囲内にあれば範囲外のコピーがあっても親を保ち、所持パスを巻き込む削除を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_KeepsParentDirectory_WhenOwnedChartRemainsInsideCleanupBoundary()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            SafeDeleteMoveSetup setup = CreateSingleChartParentDeleteSetup(tempDirectoryPath, "install-target", "#TITLE Installed");
            string insideOwnedPath = Path.Combine(setup.ParentDirectoryPath, "Registered", "owned-inside.bms");
            string outsideOwnedPath = Path.Combine(tempDirectoryPath, "Installed", "Owned", "owned-outside.bms");
            Directory.CreateDirectory(Path.GetDirectoryName(insideOwnedPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(outsideOwnedPath)!);
            File.Copy(setup.SourceChartPath, insideOwnedPath);
            File.Copy(setup.SourceChartPath, outsideOwnedPath);

            bool moved = ExecuteSingleChartParentDeleteMoveWithReceipt(
                setup,
                CreateInstalledChartLookup([
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(insideOwnedPath)),
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(outsideOwnedPath))]));

            Assert.IsTrue(moved);
            Assert.IsTrue(Directory.Exists(setup.ParentDirectoryPath));
            Assert.IsTrue(File.Exists(insideOwnedPath));
            Assert.IsTrue(File.Exists(outsideOwnedPath));
            Assert.IsTrue(File.Exists(Path.Combine(setup.DestinationDirectoryPath, "install-target.bms")));
        });
    }

    /// <summary>
    /// 残譜面に安全な所持コピーがあってもreadmeなど別資源が残れば元親を保ち、未消費資源を削る片付けを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_KeepsParentDirectory_WhenNonChartFileRemains()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            SafeDeleteMoveSetup setup = CreateSingleChartParentDeleteSetup(tempDirectoryPath, "install-target", "#TITLE Installed");
            string readmePath = Path.Combine(setup.ParentDirectoryPath, "readme.txt");
            string safeResidualPath = CreateBmsFile(
                setup.ParentDirectoryPath,
                "safe-residual.bms",
                "#TITLE Safe Residual");
            string safeResidualOwnedPath = Path.Combine(
                tempDirectoryPath,
                "Installed",
                "Owned",
                "safe-residual.bms");
            Directory.CreateDirectory(Path.GetDirectoryName(safeResidualOwnedPath)!);
            File.Copy(safeResidualPath, safeResidualOwnedPath);
            File.WriteAllText(readmePath, "remaining text");

            bool moved = ExecuteSingleChartParentDeleteMoveWithReceipt(
                setup,
                CreateInstalledChartLookup([BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(safeResidualOwnedPath))]));

            Assert.IsTrue(moved);
            Assert.IsTrue(Directory.Exists(setup.ParentDirectoryPath));
            Assert.IsTrue(File.Exists(safeResidualPath));
            Assert.IsTrue(File.Exists(readmePath));
            Assert.IsTrue(File.Exists(safeResidualOwnedPath));
            Assert.IsTrue(File.Exists(Path.Combine(setup.DestinationDirectoryPath, "install-target.bms")));
        });
    }

    /// <summary>
    /// 残譜面が今回の実導入先と同じ内容なら導入先を独立コピーの根拠にして親を消費し、安全な重複の片付け漏れを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_DeletesParentDirectory_WhenResidualMatchesPlanDestination()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            SafeDeleteMoveSetup setup = CreateSingleChartParentDeleteSetup(tempDirectoryPath, "install-target", "#TITLE Installed");
            string residualChartPath = Path.Combine(setup.ParentDirectoryPath, "same-as-install-target.bms");
            File.Copy(setup.SourceChartPath, residualChartPath);

            bool moved = ExecuteSingleChartParentDeleteMoveWithReceipt(setup, independentlyOwnedLookup: null);

            Assert.IsTrue(moved);
            Assert.IsFalse(Directory.Exists(setup.ParentDirectoryPath));
            Assert.IsTrue(File.Exists(Path.Combine(setup.DestinationDirectoryPath, "install-target.bms")));
        });
    }

    /// <summary>
    /// 子にハッシュを照合できない残譜面があれば安全な重複も含め元親を保ち、不明入力を削除可能と扱う誤りを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_KeepsParentDirectory_WhenRemainingChartHashCannotBeMatched()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            SafeDeleteMoveSetup setup = CreateSingleChartParentDeleteSetup(tempDirectoryPath, "install-target", "#TITLE Installed");
            string nestedDirectoryPath = Path.Combine(setup.ParentDirectoryPath, "Nested");
            Directory.CreateDirectory(nestedDirectoryPath);
            string nestedChartPath = CreateBmsFile(nestedDirectoryPath, "remain-nested.bms", "#TITLE Nested Remain");
            string safeResidualPath = CreateBmsFile(
                setup.ParentDirectoryPath,
                "safe-residual.bms",
                "#TITLE Safe Residual");
            string safeResidualOwnedPath = Path.Combine(
                tempDirectoryPath,
                "Installed",
                "Owned",
                "safe-residual.bms");
            Directory.CreateDirectory(Path.GetDirectoryName(safeResidualOwnedPath)!);
            File.Copy(safeResidualPath, safeResidualOwnedPath);

            bool moved = ExecuteSingleChartParentDeleteMoveWithReceipt(
                setup,
                CreateInstalledChartLookup([BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(safeResidualOwnedPath))]));

            Assert.IsTrue(moved);
            Assert.IsTrue(Directory.Exists(setup.ParentDirectoryPath));
            Assert.IsTrue(File.Exists(safeResidualPath));
            Assert.IsTrue(File.Exists(nestedChartPath));
            Assert.IsTrue(File.Exists(safeResidualOwnedPath));
            Assert.IsTrue(File.Exists(Path.Combine(setup.DestinationDirectoryPath, "install-target.bms")));
        });
    }

    /// <summary>
    /// 子に残る譜面も片付け範囲外の実所持コピーを確認できれば元親を消費し、再帰残譜面の確認漏れによる不要保留を検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_DeletesParentDirectory_WhenNestedRemainingChartsAreAllInstalled()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            SafeDeleteMoveSetup setup = CreateSingleChartParentDeleteSetup(tempDirectoryPath, "install-target", "#TITLE Installed");
            string nestedDirectoryPath = Path.Combine(setup.ParentDirectoryPath, "Nested");
            Directory.CreateDirectory(nestedDirectoryPath);
            string nestedChartPath = CreateBmsFile(nestedDirectoryPath, "remain-nested-installed.bms", "#TITLE Nested Installed");
            string independentlyOwnedPath = Path.Combine(tempDirectoryPath, "Installed", "Owned", "remain-nested-installed.bms");
            Directory.CreateDirectory(Path.GetDirectoryName(independentlyOwnedPath)!);
            File.Copy(nestedChartPath, independentlyOwnedPath);

            bool moved = ExecuteSingleChartParentDeleteMoveWithReceipt(
                setup,
                CreateInstalledChartLookup([BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(independentlyOwnedPath))]));

            Assert.IsTrue(moved);
            Assert.IsFalse(Directory.Exists(setup.ParentDirectoryPath));
            Assert.IsTrue(File.Exists(Path.Combine(setup.DestinationDirectoryPath, "install-target.bms")));
        });
    }

    /// <summary>
    /// 残Bmsonの実所持コピーを範囲外で確認して元親を消費し、BMS以外の重複入力を確認できない片付け漏れを検出する。
    /// </summary>
    /// <remarks>実ファイルの存在・内容と物理操作の成否を観測するため独立した作業フォルダを用いる。</remarks>
    [TestMethod]
    public void MovePackageFilesWithReceipt_DeletesParentDirectory_WhenRemainingBmsonChartIsInstalled()
    {

        WithTemporaryDirectory(delegate (string tempDirectoryPath)
        {
            SafeDeleteMoveSetup setup = CreateSingleChartParentDeleteSetup(tempDirectoryPath, "install-target", "#TITLE Installed");
            string remainingBmsonPath = Path.Combine(setup.ParentDirectoryPath, "remain-installed.bmson");
            File.WriteAllText(remainingBmsonPath, CreateBmsonJsonWithSound("sound.wav"));
            string independentlyOwnedPath = Path.Combine(tempDirectoryPath, "Installed", "Owned", "remain-installed.bmson");
            Directory.CreateDirectory(Path.GetDirectoryName(independentlyOwnedPath)!);
            File.Copy(remainingBmsonPath, independentlyOwnedPath);

            bool moved = ExecuteSingleChartParentDeleteMoveWithReceipt(
                setup,
                CreateInstalledChartLookup(
                    [],
                    [ChartTestValues.ReadBmson(independentlyOwnedPath)]));

            Assert.IsTrue(moved);
            Assert.IsFalse(Directory.Exists(setup.ParentDirectoryPath));
            Assert.IsTrue(File.Exists(Path.Combine(setup.DestinationDirectoryPath, "install-target.bms")));
        });
    }

    /// <summary>対応する四書庫拡張子と各大文字形の通常ディレクトリを展開せず返し、展開通知・準備警告なしで譜面と音源の内容を保持します。</summary>
    [TestMethod]
    [DataRow(".zip")]
    [DataRow(".7z")]
    [DataRow(".rar")]
    [DataRow(".lzh")]
    [DataRow(".ZIP")]
    [DataRow(".7Z")]
    [DataRow(".RAR")]
    [DataRow(".LZH")]
    public void ExpandInstallSources_PreservesArchiveNamedDirectory(string extension)
    {
        WithTemporaryDirectory(root =>
        {
            string directory = Path.Combine(root, "work" + extension);
            string chart = CreateBmsFile(directory, "chart.bms", BmsLibraryInitializationTestSupport.CreateValidBmsText("Directory input"));
            byte[] chartBytes = File.ReadAllBytes(chart);
            byte[] audioBytes = [1, 2, 3];
            string audio = Path.Combine(directory, "sound.wav");
            File.WriteAllBytes(audio, audioBytes);
            var progress = new RecordingPackageInstallProgressWriter();
            var notices = new LibraryOperationNotices();
            List<string> createdInputs = [];
            List<string> logs = [];
            try
            {
                List<string> expanded = new BmsLibraryPackageInstallService().ExpandInstallSourcesWithProgress(
                    [directory], new RealFileMutationService(),
                    new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly), logs.Add, notices,
                    progress, CancellationToken.None, createdInputs.Add);

                CollectionAssert.AreEqual(new[] { directory }, expanded);
                Assert.AreEqual(0, progress.ArchiveStarts.Count());
                Assert.AreEqual(1, progress.SourceProcessedCount);
                Assert.AreEqual(0, createdInputs.Count);
                Assert.AreEqual(0, notices.Snapshot().Count);
                Assert.IsFalse(logs.Any(message => message.Contains("extract_failed", StringComparison.OrdinalIgnoreCase)));
                CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(chart));
                CollectionAssert.AreEqual(audioBytes, File.ReadAllBytes(audio));
            }
            finally
            {
                foreach (string path in createdInputs)
                {
                    TempDirectoryPublisher.TryDeleteManagedPath(path,
                        logWarning: (failedPath, exception) => Trace.WriteLine("展開先の回収失敗: " + failedPath + " " + exception));
                }
            }
        });
    }

    private static InstalledChartLookupIndexSnapshot CreateInstalledChartLookup(IEnumerable<ChartFile> installedFiles)
    {
        return CreateInstalledChartLookup(installedFiles, []);
    }

    private static InstalledChartLookupIndexSnapshot CreateInstalledChartLookup(
        IEnumerable<ChartFile> installedFiles,
        IEnumerable<ChartFile> installedBmsonSongs)
    {
        var state = new InstalledChartLookupIndexState();
        foreach (ChartFile file in installedFiles ?? [])
        {
            if (file != null)
            {
                state.AddChart(file.Path, file.Md5, file.Sha256);
            }
        }
        foreach (ChartFile song in installedBmsonSongs ?? [])
        {
            if (song != null)
            {
                state.AddChart(song.Path, song.Md5, song.Sha256);
            }
        }
        return state.CreateSnapshot();
    }


    private static PackageInstallEstimationSnapshot BuildPackageSnapshot(ChartPackage package, IEnumerable<ChartFile> targetFiles)
    {
        List<ChartFile> targetFileList = [.. (targetFiles ?? []).Where(file => file != null)];
        List<PackageChartEntry> targetEntries = targetFileList.Count == 0
            ? package.ChartEntries
            : ResolvePackageEntries(package, targetFileList);
        return package.GetOrBuildInstallEstimationSnapshotFromEntries(targetEntries);
    }

    private static List<PackageChartEntry> ResolvePackageEntries(ChartPackage package, IEnumerable<ChartFile> targetFiles)
    {
        List<PackageChartEntry> packageEntries = package.ChartEntries;
        var result = new List<PackageChartEntry>();
        foreach (ChartFile targetFile in (targetFiles ?? []).Where(file => file != null))
        {
            PackageChartEntry? packageEntry = packageEntries.FirstOrDefault(entry => IsSamePackageChartTarget(entry, targetFile));
            result.Add(packageEntry ?? PackageChartEntry.FromChart((targetFile)));
        }
        return [.. result.Where(entry => entry?.Chart != null)];
    }

    private static bool IsSamePackageChartTarget(PackageChartEntry entry, ChartFile targetFile)
    {
        if (entry?.Chart == null || targetFile == null)
        {
            return false;
        }
        if (ReferenceEquals(entry.GetBmsChartForTest(), targetFile))
        {
            return true;
        }
        return !string.IsNullOrWhiteSpace(entry.Chart.Path)
            && !string.IsNullOrWhiteSpace(targetFile.Path)
            && entry.Chart.Path.Equals(targetFile.Path, StringComparison.OrdinalIgnoreCase);
    }

    private static SafeDeleteMoveSetup CreateSingleChartParentDeleteSetup(string tempDirectoryPath, string chartBaseName, string chartBody)
    {
        string parentDirectoryPath = Path.Combine(tempDirectoryPath, "Pending", "Parent");
        string destinationDirectoryPath = Path.Combine(tempDirectoryPath, "Installed", "Package");
        Directory.CreateDirectory(destinationDirectoryPath);
        Directory.CreateDirectory(parentDirectoryPath);
        string sourceChartPath = CreateBmsFile(parentDirectoryPath, chartBaseName + ".bms", chartBody);
        ChartFile sourceChart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceChartPath));
        ChartPackage package = ChartPackageTestExtensions.CreatePackage([sourceChart]);
        package.path = sourceChartPath;
        package.delete_parent = true;
        return new SafeDeleteMoveSetup
        {
            ParentDirectoryPath = parentDirectoryPath,
            DestinationDirectoryPath = destinationDirectoryPath,
            SourceChartPath = sourceChartPath,
            Package = package
        };
    }

    private static bool ExecuteSingleChartParentDeleteMoveWithReceipt(
        SafeDeleteMoveSetup setup,
        IInstalledChartLookupIndex? independentlyOwnedLookup,
        PendingInstallInputProtection? pendingInputProtection = null)
    {
        var service = new BmsLibraryPackageInstallService();
        var fileMutationService = new RealFileMutationService();
        FileDbMutationReceipt receipt = service.MovePackageFilesWithReceipt(
            setup.Package,
            setup.DestinationDirectoryPath,
            new BmsLibraryOptionsSnapshot
            {
                EnableSmartComponentOverwrite = false,
                KeepSmartOverwriteProtectedFilesByRenaming = false
            },
            (_, _) => throw new AssertFailedException("createFolderPath should not be called when destination is specified."),
            ex => ex.Message,
            fileMutationService,
            new LibraryOperationNotices(),
            new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
            new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
            _ => { },
            _ => FileDbMutationCommitResult.Durable(),
            showMessageBoxOnInstallFail: false,
            sourceCleanupPolicy: PackageSourceCleanupPolicy.DeleteVerifiedResidualContents,
            independentOwnershipLookup: independentlyOwnedLookup,
            pendingInputProtection: pendingInputProtection);
        return receipt?.DurableCommit == true
            && receipt.TerminalState != FileDbMutationTerminalState.DurableFinalizationFailed;
    }

    private static string CreateBmsFileWithResources(
        string directoryPath,
        string fileName,
        string titleLine,
        string resourceKey)
    {
        string chartPath = CreateBmsFile(directoryPath, fileName, titleLine
            + "\r\n#BPM 120\r\n#WAV01 " + resourceKey + ".wav"
            + "\r\n#BMP01 " + resourceKey + ".png"
            + "\r\n#BMP02 " + resourceKey + ".mp4\r\n#00111:01\r\n");
        // 列挙・検査・転送だけのバイト列で、メディアの復号は行わない。
        File.WriteAllBytes(Path.Combine(directoryPath, resourceKey + ".wav"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(directoryPath, resourceKey + ".png"), [4, 5]);
        File.WriteAllBytes(Path.Combine(directoryPath, resourceKey + ".mp4"), [6, 7]);
        return chartPath;
    }

    private static void AssertResourceCandidates(
        LibraryResourceIndexSnapshot snapshot,
        string resourceKey,
        params string[] expectedDirectories)
    {
        uint hash = ChartResourceKeyHash.GetLookupHash(resourceKey);
        CollectionAssert.AreEquivalent(expectedDirectories,
            snapshot.DirectoryLookupCache.GetDirectoriesByAudioRelativeHash(hash).ToArray(), "Audio: " + resourceKey);
        CollectionAssert.AreEquivalent(expectedDirectories,
            snapshot.DirectoryLookupCache.GetDirectoriesByImageRelativeHash(hash).ToArray(), "Image: " + resourceKey);
        CollectionAssert.AreEquivalent(expectedDirectories,
            snapshot.DirectoryLookupCache.GetDirectoriesByMovieRelativeHash(hash).ToArray(), "Movie: " + resourceKey);
    }

    private static string CreateBmsonJsonWithSound(string soundName)
    {
        return CreateBmsonJsonWithSounds(soundName);
    }

    private sealed class SafeDeleteMoveSetup
    {
        public string ParentDirectoryPath { get; set; } = string.Empty;

        public string DestinationDirectoryPath { get; set; } = string.Empty;

        public string SourceChartPath { get; set; } = string.Empty;

        public ChartPackage Package { get; set; } = null!;
    }


    private sealed class TestFileMutationService : IFileMutationService
    {
        public void EnsureDirectory(string directoryPath, FileMutationOptions options = null!)
        {
            if (!string.IsNullOrWhiteSpace(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }
        }

        public void MoveFile(string sourcePath, string destinationPath, bool overwrite, FileMutationOptions options = null!)
        {
            throw new NotSupportedException();
        }

        public void MoveDirectory(string sourcePath, string destinationPath, bool overwrite, FileMutationOptions options = null!)
        {
            throw new NotSupportedException();
        }

        public void CopyFile(string sourcePath, string destinationPath, bool overwrite, FileMutationOptions options = null!)
        {
            throw new NotSupportedException();
        }

        public void CopyDirectory(string sourcePath, string destinationPath, bool overwrite, FileMutationOptions options = null!)
        {
            throw new NotSupportedException();
        }

        public void DeleteFileDirect(string filePath, FileMutationOptions options = null!)
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }

        public void DeleteFileShell(string filePath, UIOption uiOption, RecycleOption recycleOption, FileMutationOptions options = null!)
        {
            DeleteFileDirect(filePath, options);
        }

        public void DeleteDirectoryDirect(string directoryPath, bool recursive, FileMutationOptions options = null!)
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, recursive);
            }
        }

        public void DeleteDirectoryShell(string directoryPath, UIOption uiOption, RecycleOption recycleOption, FileMutationOptions options = null!)
        {
            DeleteDirectoryDirect(directoryPath, recursive: true, options);
        }

        public void SetTimestamps(string path, bool isDirectory, DateTime? creationTime, DateTime? lastWriteTime, FileMutationOptions options = null!)
        {
        }
    }

    private sealed class TrackingDisposable(bool throwOnDispose = false) : IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose()
        {
            DisposeCount++;
            if (throwOnDispose)
            {
                throw new InvalidOperationException("dispose-failed");
            }
        }
    }

    private sealed class FailingDeleteDirectoryFileMutationService : IFileMutationService
    {
        public void EnsureDirectory(string directoryPath, FileMutationOptions options = null!)
        {
            if (!string.IsNullOrWhiteSpace(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }
        }

        public void MoveFile(string sourcePath, string destinationPath, bool overwrite, FileMutationOptions options = null!)
        {
            throw new NotSupportedException();
        }

        public void MoveDirectory(string sourcePath, string destinationPath, bool overwrite, FileMutationOptions options = null!)
        {
            throw new NotSupportedException();
        }

        public void CopyFile(string sourcePath, string destinationPath, bool overwrite, FileMutationOptions options = null!)
        {
            throw new NotSupportedException();
        }

        public void CopyDirectory(string sourcePath, string destinationPath, bool overwrite, FileMutationOptions options = null!)
        {
            throw new NotSupportedException();
        }

        public void DeleteFileDirect(string filePath, FileMutationOptions options = null!)
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }

        public void DeleteFileShell(string filePath, UIOption uiOption, RecycleOption recycleOption, FileMutationOptions options = null!)
        {
            DeleteFileDirect(filePath, options);
        }

        public void DeleteDirectoryDirect(string directoryPath, bool recursive, FileMutationOptions options = null!)
        {
            throw new IOException("required_directory_delete_failure");
        }

        public void DeleteDirectoryShell(string directoryPath, UIOption uiOption, RecycleOption recycleOption, FileMutationOptions options = null!)
        {
            DeleteDirectoryDirect(directoryPath, recursive: true, options);
        }

        public void SetTimestamps(string path, bool isDirectory, DateTime? creationTime, DateTime? lastWriteTime, FileMutationOptions options = null!)
        {
        }
    }

}
