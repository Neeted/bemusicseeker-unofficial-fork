using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Windows.Library")]
public sealed class BmsLibraryPendingPackageRegroupTests
{
    /// <summary>一回の一括設定で、選択順の最初の候補をパッケージ全項目へ一度だけ反映し、設定済み・候補なしは無通知、消失した第一候補は対象だけ拒否して残りを続けます。第二候補への切替、選択行だけの設定済み判定、行ごとの重複処理を検出します。</summary>
    [TestMethod]
    public void SetFirstInstallCandidates_PendingSelection_AppliesFirstCandidatePerPackageAndSkipsIneligible()
    {
        WithTemporaryLibrary((root, database, library) =>
        {
            string a = Path.Combine(root, "KnownA"), b = Path.Combine(root, "KnownB"), missing = Path.Combine(root, "Missing");
            library.BmsCharts = [ReadChart(CreateBmsFile(a, "a.bms", "Known A")), ReadChart(CreateBmsFile(b, "b.bms", "Known B"))];
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(a, b));
            PackageChartEntry Entry(string package, string name, string? destination, params string[] candidates)
            {
                ChartFile chart = ReadChart(CreateBmsFile(Path.Combine(root, package), name + ".bms", package + name));
                ChartWarning[] warnings = candidates.Length == 0 ? [] : [ChartWarning.CreateWithPath(ChartWarningKind.InstallEstimationUnrelated, b)];
                return PackageChartEntry.FromChart(ChartFileProjection.WithPackageState(chart, destination, string.Empty, string.Empty, candidates, warnings));
            }
            ChartPackage Package(string name, params PackageChartEntry[] entries)
            {
                var package = ChartPackage.FromChartEntries(entries);
                package.path = Path.Combine(root, name);
                return package;
            }
            PackageChartEntry[] p1 = [Entry("P1", "e1", null), Entry("P1", "e2", null, b, a), Entry("P1", "e3", null, a), Entry("P1", "e4", null, a)];
            PackageChartEntry[] p2 = [Entry("P2", "e1", null, a), Entry("P2", "e2", b)];
            PackageChartEntry[] p3 = [Entry("P3", "e1", null)];
            PackageChartEntry[] p4 = [Entry("P4", "e1", null, missing, a)];
            PackageChartEntry[] p5 = [Entry("P5", "e1", null, a)];
            PackageChartEntry[] all = [.. p1, .. p2, .. p3, .. p4, .. p5];
            SeedPendingPackages(library, database, Package("P1", p1), Package("P2", p2), Package("P3", p3), Package("P4", p4), Package("P5", p5));
            Assert.IsTrue(p1.Concat(p4).Concat(p5).All(entry => string.IsNullOrEmpty(entry.Chart.InstallDestination)));
            Assert.IsFalse(Directory.Exists(missing));
            string[][] candidatesBefore = [.. all.Select(entry => entry.Chart.InstallDestinationSuggestions.ToArray())];
            var notices = new LibraryOperationNotices();

            IReadOnlyList<PackageChartEntry> applied = library.SetFirstInstallCandidates(
                [p1[0], p1[1], p1[2], p2[0], p3[0], p4[0], p5[0]], isOwnedChartEdit: false, notices);

            CollectionAssert.AreEquivalent(p1.Concat(p5).ToArray(), applied.ToArray());
            Assert.IsTrue(p1.All(entry => entry.Chart.InstallDestination == b && entry.Chart.InstallDestinationTitle == "Known B"));
            Assert.AreEqual(a, p5[0].Chart.InstallDestination);
            Assert.IsTrue(string.IsNullOrEmpty(p2[0].Chart.InstallDestination));
            Assert.AreEqual(b, p2[1].Chart.InstallDestination);
            Assert.IsTrue(string.IsNullOrEmpty(p3[0].Chart.InstallDestination));
            Assert.IsTrue(string.IsNullOrEmpty(p4[0].Chart.InstallDestination));
            for (int i = 0; i < all.Length; i++)
            {
                CollectionAssert.AreEqual(candidatesBefore[i], all[i].Chart.InstallDestinationSuggestions.ToArray());
                Assert.AreEqual(candidatesBefore[i].Length > 0, all[i].Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationUnrelated));
                Assert.IsTrue(File.Exists(all[i].Chart.Path));
            }
            string notice = notices.Snapshot().Single().MessageBoxText;
            StringAssert.Contains(notice, missing);
        });
    }

    /// <summary>所持の一括設定は選択した未設定譜面だけを変え、同じパスの保留・設定済み・未選択を変えません。保留パッケージへ広げる対象解決の流用を検出します。</summary>
    [TestMethod]
    public void SetFirstInstallCandidates_OwnedSelection_ChangesOnlySelectedChartsAndKeepsSamePathPending()
    {
        WithTemporaryLibrary((root, database, library) =>
        {
            string a = Path.Combine(root, "KnownA"), b = Path.Combine(root, "KnownB"), owned = Path.Combine(root, "Owned");
            ChartFile[] charts = [.. Enumerable.Range(1, 3).Select(i => ReadChart(CreateBmsFile(owned, $"o{i}.bms", "Owned" + i)))];
            library.BmsCharts = [ReadChart(CreateBmsFile(a, "a.bms", "Known A")), ReadChart(CreateBmsFile(b, "b.bms", "Known B")), .. charts];
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(a, b, owned));
            PackageChartEntry Entry(ChartFile chart, string? destination, params string[] candidates)
                => PackageChartEntry.FromChart(ChartFileProjection.WithPackageState(chart, destination, string.Empty, string.Empty, candidates,
                    [ChartWarning.CreateWithPath(ChartWarningKind.InstallEstimationUnrelated, b)]));
            PackageChartEntry o1 = Entry(charts[0], null, a, b), o2 = Entry(charts[1], b, a), o3 = Entry(charts[2], null, a);
            PackageChartEntry pending = Entry(charts[0], null, b);
            var package = ChartPackage.FromChartEntries([pending]);
            package.path = owned;
            SeedPendingPackages(library, database, package);
            var notices = new LibraryOperationNotices();

            IReadOnlyList<PackageChartEntry> applied = library.SetFirstInstallCandidates([o1, o2], isOwnedChartEdit: true, notices);

            Assert.AreSame(o1, applied.Single());
            Assert.AreEqual(a, o1.Chart.InstallDestination);
            CollectionAssert.AreEqual(new[] { a, b }, o1.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(o1.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationUnrelated));
            Assert.AreEqual(b, o2.Chart.InstallDestination);
            Assert.IsTrue(string.IsNullOrEmpty(o3.Chart.InstallDestination));
            Assert.IsTrue(string.IsNullOrEmpty(pending.Chart.InstallDestination));
            Assert.AreEqual(0, notices.Snapshot().Count);
        });
    }

    /// <summary>単一・一括の実再推定でhash候補が異なる場合と解決不能の場合の確定DSTを守り、混合既所持警告だけは更新します。資源未取得の対象元を排他openし不要な再読取りを検出、要求外entryを保持し、解放・全クリア後だけ再推定します。hash/資源枝前のskip制御は静的確認、候補条件表は既存推定テストへ分担します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void SearchEstimatedInstallationDirectory_PreservesExplicitDestinationUntilAllCleared(bool batch, bool unresolved)
    {
        WithTemporaryLibrary((root, database, library) =>
        {
            string knownDirectory = Path.Combine(root, "HashKnown");
            string manualDirectory = Path.Combine(root, "Manual");
            ChartFile known = ReadChart(CreateBmsFile(knownDirectory, "known.bms", "Known"));
            ChartFile manual = ReadChart(CreateBmsFile(manualDirectory, "manual.bms", "Manual"));
            library.BmsCharts = [known, manual];
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(knownDirectory, manualDirectory));
            ChartPackage[] packages = Enumerable.Range(0, 2).Select(index =>
            {
                string source = Path.Combine(root, "Pending" + index);
                string knownSource = CreateBmsFile(unresolved ? Path.Combine(source, "Sub") : source, "known.bms", "Known");
                var missing = PackageChartEntry.FromChart(ReadChart(CreateBmsFile(source, "new.bms", "New" + index)));
                var package = ChartPackage.FromChartEntries([PackageChartEntry.FromChart(ReadChart(knownSource)), missing]);
                package.path = source;
                return package;
            }).ToArray();
            string unrelatedSource = Path.Combine(root, "Unrequested");
            var unrelatedEntry = PackageChartEntry.FromChart(ReadChart(CreateBmsFile(unrelatedSource, "known.bms", "Known")));
            var unrelatedPackage = ChartPackage.FromChartEntries([unrelatedEntry]);
            unrelatedPackage.path = unrelatedSource;
            SeedPendingPackages(library, database, packages.Append(unrelatedPackage).ToArray());
            foreach (ChartPackage package in packages)
            {
                Assert.IsTrue(library.SetPendingInstallDestination(package.ChartEntries[1], manualDirectory, false, new LibraryOperationNotices()));
                Assert.AreEqual(known.Md5, package.ChartEntries[0].Chart.Md5);
                Assert.IsFalse(package.ChartEntries[0].Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled),
                    "新parseの既所持hash entryは、再推定前にはまだ既所持警告を持ちません。");
            }
            Assert.AreEqual(known.Md5, unrelatedEntry.Chart.Md5);
            Assert.IsFalse(unrelatedEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled));
            string unrelatedDestinationBefore = unrelatedEntry.Chart.InstallDestination;
            ChartWarning[] unrelatedWarningsBefore = unrelatedEntry.Chart.Warnings.ToArray();
            var sourceHandles = new List<FileStream>();
            try
            {
                foreach (ChartPackage package in packages)
                {
                    PackageChartEntry target = package.ChartEntries[1];
                    target.ApplyCurrentChart(target.Chart with { Resources = null });
                    Assert.IsNull(target.Chart.Resources, "資源参照を解放した正常な未取得状態から再推定します。");
                    sourceHandles.Add(File.Open(target.Chart.Path, FileMode.Open, FileAccess.Read, FileShare.None));
                }
                if (batch) { library.SearchEstimatedInstallationDirectory(packages); }
                else { foreach (ChartPackage package in packages) { library.SearchEstimatedInstallationDirectory(package); } }
            }
            finally
            {
                foreach (FileStream handle in sourceHandles) { handle.Dispose(); }
            }
            foreach (ChartPackage package in packages)
            {
                Assert.AreEqual(manualDirectory, package.ChartEntries[1].Chart.InstallDestination);
                Assert.IsTrue(package.ChartEntries[0].Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled),
                    "確定DSTの全clear前でも、実再推定で既所持分類の警告を更新します。");
                Assert.IsFalse(package.ChartEntries[1].Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled),
                    "未所持entryへ既所持警告を付けません。");
            }
            AssertUnrequestedEntryUnchanged();
            foreach (ChartPackage package in packages)
            {
                library.RemoveInstallDestination(package.ChartEntries, package);
                Assert.IsTrue(package.ChartEntries.All(entry => string.IsNullOrWhiteSpace(entry.Chart.InstallDestination)));
            }
            if (batch) { library.SearchEstimatedInstallationDirectory(packages); }
            else { foreach (ChartPackage package in packages) { library.SearchEstimatedInstallationDirectory(package); } }
            foreach (ChartPackage package in packages)
            {
                Assert.AreNotEqual(manualDirectory, package.ChartEntries[1].Chart.InstallDestination);
                Assert.IsTrue(unresolved
                    ? package.DeferredEstimateReason == PendingEstimateDeferredReason.InstalledDestinationResolveFailed
                    : package.ChartEntries[1].Chart.InstallDestinationSuggestions.Contains(knownDirectory));
            }
            AssertUnrequestedEntryUnchanged();

            void AssertUnrequestedEntryUnchanged()
            {
                Assert.AreEqual(unrelatedDestinationBefore, unrelatedEntry.Chart.InstallDestination);
                CollectionAssert.AreEqual(unrelatedWarningsBefore,
                    unrelatedEntry.Chart.Warnings.ToArray(),
                    "要求外の新parse既所持hash entryは警告もDSTも更新しません。");
            }
        });
    }

    /// <summary>単体入力の確定DSTを保持した再推定でも、アプリ内で最後の所持を削除した事実を警告へ反映します。別所持・未対象・元配置と再選択後の表示を保持します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void SearchEstimatedInstallationDirectory_RefreshesOwnedWarningAfterChartRemoval(bool batch, bool anotherCopy)
    {
        InstallServiceComponentTestSupport.WithTemporarySongDb((dbPath, root) =>
        {
            string registered = Directory.CreateDirectory(Path.Combine(root, "Library")).FullName;
            string song = Directory.CreateDirectory(Path.Combine(registered, "S")).FullName;
            string input = Directory.CreateDirectory(Path.Combine(root, "External")).FullName;
            const string text = "#TITLE Song\n#ARTIST Artist\n#WAV01 sound.wav\n#00111:01\n";
            string aPath = CreateBmsFileWithContents(song, "a.bms", text);
            string basePath = CreateBmsFileWithContents(song, "base.bms", text + "#GENRE base\n");
            string sourcePath = CreateBmsFileWithContents(input, "a.bms", text);
            File.WriteAllText(Path.Combine(input, "readme.txt"), "not selected");
            File.WriteAllText(Path.Combine(song, "sound.wav"), "retained audio");
            List<ChartFile> owned = [ReadChart(aPath), ReadChart(basePath)];
            if (anotherCopy) { owned.Add(ReadChart(CreateBmsFileWithContents(Path.Combine(registered, "Other"), "a.bms", text))); }
            var scope = new ApplicationDatabaseScope();
            var library = new TestBmsLibrary(scope, dbPath, null, null, new InstallServiceComponentTestSupport.RealFileMutationService(), new FileDbReportRecordingDialogs(),
                new TestUiScheduler(() => null), () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false }, settings: TestBmsFactory.CreateRootSettings([registered]))
            { BmsCharts = owned, BmsonCharts = [], ChartPackagesPending = [], ChartPackagesInstalled = [] };
            try
            {
                new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), dbPath).UpsertSongs(owned);
                AutoInstallWorkflowResult discovered = new BmsLibraryPackageInstallService().PrepareAutoInstallWorkflow([sourcePath], [], [], _ => true);
                ChartPackage package = discovered.DiscoveredPackages.Single();
                Assert.AreEqual(sourcePath, package.path, "未選択readmeだけでは単体をフォルダへ昇格しません。");
                library.ChartPackagesPending = [package];
                PackageChartEntry entry = package.ChartEntries.Single();
                Assert.IsTrue(library.SetPendingInstallDestination(entry, song, false, new LibraryOperationNotices()));
                void Estimate() { if (batch) { library.SearchEstimatedInstallationDirectory([package]); } else { library.SearchEstimatedInstallationDirectory(package); } }
                Estimate();
                AssertWarning(true);
                library.RemoveLibraryCharts(library.PrepareLibraryChartRemoval([LibraryChartRef.FromChartFile(library.BmsCharts.Single(chart => chart.Path == aPath))]), false, [], new LibraryOperationNotices());
                Assert.IsFalse(File.Exists(aPath));
                Assert.IsTrue(File.Exists(basePath));
                Assert.IsTrue(File.Exists(Path.Combine(song, "sound.wav")));
                Estimate();
                Assert.AreEqual(song, entry.Chart.InstallDestination);
                AssertWarning(anotherCopy);
                library.RemoveInstallDestination(package.ChartEntries, package);
                AssertWarning(anotherCopy);
                Assert.AreEqual(0, entry.Chart.WAVHealth);
                Assert.AreEqual(text, File.ReadAllText(sourcePath));
                Assert.AreEqual("not selected", File.ReadAllText(Path.Combine(input, "readme.txt")));
                void AssertWarning(bool expected)
                {
                    Assert.AreEqual(expected, entry.Chart.Warnings.Any(w => w.Kind == ChartWarningKind.AlreadyInstalled));
                    LibraryChartRow row = new MainChartRowProjectionOwner().CreatePackageRow(library, entry);
                    Assert.AreEqual(expected, row.WarningDigestText.Contains(BeMusicSeeker.Properties.Resources.WarningDigest_AlreadyInstalled, StringComparison.Ordinal));
                    Assert.AreEqual(expected, ChartWarningProjectionFormatter.BuildDisplayText(row.Chart, null, false).Contains(BeMusicSeeker.Properties.Resources.Warning_AlreadyInstalled, StringComparison.Ordinal));
                }
            }
            finally { library.RequestShutdown("pending-owned-warning"); }
        });
    }

    /// <summary>同pathの所持/保留要求を分離し、所持は一譜面だけ、保留は全項目へ適用します。実推定の保留理由は所持編集で維持し、保留編集だけで解除します。親参照診断・失効保留拒否・新所持要求を保ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SetPendingDestination_OriginSeparatesOwnedChartFromSamePathPendingGroup(bool bmson)
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            string source = Path.Combine(root, "source"), ownedDst = Path.Combine(root, "owned-dst"), pendingDst = Path.Combine(root, "pending-dst");
            Directory.CreateDirectory(source); Directory.CreateDirectory(ownedDst); Directory.CreateDirectory(pendingDst);
            string path = Path.Combine(source, bmson ? "a.bmson" : "a.bms");
            File.WriteAllText(path, bmson ? "{\"version\":\"1.0.0\",\"info\":{\"title\":\"A\",\"mode_hint\":\"beat-7k\",\"init_bpm\":120,\"resolution\":240},\"sound_channels\":[]}"
                : "#PLAYER 1\n#TITLE A\n#BPM 120\n");
            ChartFile owned = bmson ? BmsonChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)) : ReadChart(path);
            string siblingPath = Path.Combine(source, bmson ? "sibling.bmson" : "sibling.bms"); File.Copy(path, siblingPath);
            ChartFile sibling = owned with { Path = siblingPath };
            ChartFile knownA = ReadChart(CreateBmsFileWithContents(ownedDst, "known.bms", "#TITLE known A\n"));
            ChartFile knownB = ReadChart(CreateBmsFileWithContents(pendingDst, "known.bms", "#TITLE known B\n"));
            library.BmsCharts = bmson ? [knownA, knownB] : [owned, sibling, knownA, knownB];
            if (bmson) { library.BmsonCharts = [owned, sibling]; }
            var first = PackageChartEntry.FromChart(owned); var second = PackageChartEntry.FromChart(sibling);
            string unsupportedPath = CreateBmsFileWithContents(source, "unsupported.bms",
                "#PLAYER 1\r\n#TITLE Unsupported Resource Path\r\n#ARTIST Test\r\n#WAVAA ..\\Base\\sound.wav\r\n#00111:AA\r\n");
            var unsupported = PackageChartEntry.FromChart(ReadChart(unsupportedPath));
            var package = ChartPackage.FromChartEntries([first, second, unsupported]); package.path = source;
            SeedPendingPackages(library, db, package);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(source, ownedDst, pendingDst));
            library.SearchEstimatedInstallationDirectory(package);
            Assert.AreEqual(PendingEstimateDeferredReason.None, package.DeferredEstimateReason);
            PendingEstimateDeferredReason reasonBefore = package.DeferredEstimateReason;
            ChartWarning[][] warningsBefore = package.ChartEntries.Select(entry => entry.Chart.Warnings.ToArray()).ToArray();
            ChartWarning unsupportedWarning = unsupported.Chart.Warnings.Single(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath);
            var store = new BmsLibraryPendingPackageStore();
            Assert.IsTrue(GridRowResolver.TryGetInstallDestinationEditTarget(LibraryChartRow.FromChartFile(owned), ChartOperationSourceScope.Library,
                MainViewOperationSection.FullScanCheck, out ChartOperationTarget ownedTarget));
            Assert.IsTrue(PendingInstallDestinationEditRequest.TryCreate(ownedTarget, out PendingInstallDestinationEditRequest ownedRequest));
            ChartFile changed = store.SetPending(library, ownedRequest, ownedDst, new LibraryOperationNotices()).Single();
            Assert.IsNotNull(changed); Assert.AreEqual(ownedDst, changed.InstallDestination);
            Assert.AreEqual(reasonBefore, package.DeferredEstimateReason);
            for (int index = 0; index < package.ChartEntries.Count; index++)
            {
                CollectionAssert.AreEqual(warningsBefore[index], package.ChartEntries[index].Chart.Warnings.ToArray());
            }
            Assert.IsTrue(string.IsNullOrEmpty(first.Chart.InstallDestination)); Assert.IsTrue(string.IsNullOrEmpty(second.Chart.InstallDestination));
            Assert.IsTrue(string.IsNullOrEmpty(unsupported.Chart.InstallDestination));
            Assert.IsTrue(string.IsNullOrEmpty(sibling.InstallDestination));
            Assert.IsTrue(GridRowResolver.TryGetInstallDestinationEditTarget(LibraryChartRow.FromPackageChartEntry(first), ChartOperationSourceScope.PendingPackage,
                MainViewOperationSection.InstallPending, out ChartOperationTarget pendingTarget));
            Assert.IsTrue(PendingInstallDestinationEditRequest.TryCreate(pendingTarget, out PendingInstallDestinationEditRequest pendingRequest));
            Assert.IsNotNull(store.SetPending(library, pendingRequest, pendingDst, new LibraryOperationNotices()));
            Assert.AreEqual(pendingDst, first.Chart.InstallDestination); Assert.AreEqual(pendingDst, second.Chart.InstallDestination);
            Assert.AreEqual(pendingDst, unsupported.Chart.InstallDestination);
            Assert.AreEqual(PendingEstimateDeferredReason.None, package.DeferredEstimateReason);
            Assert.AreEqual(unsupportedWarning, unsupported.Chart.Warnings.Single(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath));
            Assert.AreEqual(ownedDst, changed.InstallDestination); Assert.IsTrue(string.IsNullOrEmpty(sibling.InstallDestination));
            SeedPendingPackages(library, db);
            Assert.IsNull(store.SetPending(library, pendingRequest, ownedDst, new LibraryOperationNotices()));
            Assert.AreEqual(pendingDst, first.Chart.InstallDestination); Assert.AreEqual(pendingDst, second.Chart.InstallDestination);
            Assert.IsTrue(GridRowResolver.TryGetInstallDestinationEditTarget(LibraryChartRow.FromChartFile(owned), ChartOperationSourceScope.Library,
                MainViewOperationSection.FullScanCheck, out ChartOperationTarget freshTarget));
            Assert.IsTrue(PendingInstallDestinationEditRequest.TryCreate(freshTarget, out PendingInstallDestinationEditRequest freshRequest));
            Assert.AreEqual(pendingDst, store.SetPending(library, freshRequest, pendingDst, new LibraryOperationNotices())?.Single().InstallDestination);
        });
    }
    /// <summary>同じ群で捕捉時点が異なる同梱入力を先頭一件で代表せず、不明Anyとして明示指定を受理します。</summary>
    [TestMethod]
    public void SelectDestination_DifferentCapturedSourceContextsAreUnverifiable()
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            string source = Path.Combine(root, "Pending");
            string destination = Path.Combine(root, "Installed");
            string[] names = [.. Enumerable.Range(0, 10).Select(i => $"tone{i}.wav")];
            PackageChartEntry[] entries = Enumerable.Range(0, 2).Select(i =>
            {
                ChartFile chart = ReadChart(CreateBmsFileWithContents(source, $"target{i}.bms", "#TITLE abc\n#ARTIST abc\n"))
                    with
                { Resources = TestChartResources.Create(names) };
                var entry = PackageChartEntry.FromChart(chart);
                var bundled = new DirectoryResourceLookupCache.Entry(entry.ResourceSnapshot.AudioReferences.Take(9 - i).Select(r => r.RelativePathHash), [], []);
                entry.ReplaceResourceHealthProjection(null, [], new ChartResourcePlacement(ChartResourcePlacementBasis.Current, source, bundled));
                return entry;
            }).ToArray();
            var package = ChartPackage.FromChartEntries(entries);
            package.path = source;
            library.BmsCharts = [
                ReadChart(CreateBmsFileWithContents(destination, "a.bms", "#TITLE abc\n#ARTIST xyz\n")),
                ReadChart(CreateBmsFileWithContents(destination, "b.bms", "#TITLE abd\n#ARTIST abe\n"))];
            SeedPendingPackages(library, db, package);
            Assert.IsTrue(library.SetPendingInstallDestination(entries[0], destination, false, new LibraryOperationNotices()));
            Assert.IsTrue(entries.All(entry => entry.Chart.InstallDestinationTitle == "abc"));
        });
    }

    /// <summary>同一バッチの89%と90%を別々に分類し、候補0件でCurrentになった項目も捕捉済み源側を失いません。</summary>
    [TestMethod]
    public void SearchBatch_UsesIndependentSourceRulesAndRetainsCurrentContext()
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            string destination = Path.Combine(root, "Installed");
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(destination, "candidate.bms", "#TITLE xyz\n#ARTIST abc\n"))];
            string[] names = [.. Enumerable.Range(0, 100).Select(i => $"tone{i}.wav")];
            foreach (string name in names) { File.WriteAllText(Path.Combine(destination, name), "audio"); }
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination));
            ChartPackage[] packages = Enumerable.Range(89, 2).Select(supplied =>
            {
                string source = Path.Combine(root, "Pending" + supplied);
                ChartFile chart = ReadChart(CreateBmsFileWithContents(source, "target.bms", "#TITLE abc\n#ARTIST abc\n"))
                    with
                { Resources = TestChartResources.Create(names) };
                foreach (string name in names.Take(supplied)) { File.WriteAllText(Path.Combine(source, name), "audio"); }
                var package = ChartPackage.FromChartEntries([PackageChartEntry.FromChart(chart)]);
                package.path = source;
                return package;
            }).ToArray();
            SeedPendingPackages(library, db, packages);
            library.SearchEstimatedInstallationDirectory(packages);
            for (int index = 0; index < packages.Length; index++)
            {
                PackageChartEntry entry = packages[index].ChartEntries.Single();
                Assert.AreEqual(index == 0 ? 1 : 0, entry.Chart.InstallDestinationSuggestions.Count);
                Assert.AreEqual(index == 0 ? "xyz" : string.Empty, entry.Chart.InstallDestinationTitle);
                PackageChartEntry detached = entry.ToChartEntrySnapshot();
                var audio = InstallEstimationSourceAudio.Evaluate(detached.ResourceSnapshot, detached.ResourcePlacement.BundledResources, detached.ResourcePlacement.BundledResourcesComplete);
                Assert.AreEqual(index == 0 ? InstallEstimationRelatedRule.AnyField : InstallEstimationRelatedRule.BothFields, audio.RelatedRule);
                Assert.IsFalse(entry.Chart.Status.HasFlag(ChartFileStatus.SEARCHING));
                packages[index].InvalidateInstallEstimationSnapshot();
                foreach (string name in names) { File.WriteAllText(Path.Combine(packages[index].path, name), "later"); }
                Assert.IsTrue(library.SetPendingInstallDestination(entry, destination, false, new LibraryOperationNotices()));
                Assert.IsNull(packages[index].CaptureInstallEstimationSurfaceSnapshot(), "捕捉済みのバッチ入力を手動表示と健康度へ共用し、追加列挙しません。");
                Assert.AreEqual(index == 0 ? InstallEstimationRelatedRule.AnyField : InstallEstimationRelatedRule.BothFields,
                    InstallEstimationSourceAudio.Evaluate(entry.ResourceSnapshot, entry.ResourcePlacement.BundledResources, entry.ResourcePlacement.BundledResourcesComplete).RelatedRule);
            }
        });
    }

    /// <summary>源側80/90%をroot/子の正しい同梱配置で数え、親・兄弟の同名や配置先込み100%を混ぜません。推定・選択・空編集・再選択では捕捉結果を使い、全DST明示クリア後だけ後続の入力元変更を再推定します。</summary>
    [TestMethod]
    [DataRow(8, "abc", false)]
    [DataRow(9, "abd", false)]
    [DataRow(8, "abc", true)]
    [DataRow(9, "abd", true)]
    public void SelectDestination_UsesCapturedSourceRuleAcrossEditingAndExplicitReestimation(int supplied, string expectedTitle, bool nested)
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            string source = Path.Combine(root, "Pending");
            string destination = Path.Combine(root, "Installed");
            string chartDirectory = nested ? Path.Combine(source, "sub") : source;
            string destinationResources = nested ? Path.Combine(destination, "sub") : destination;
            Directory.CreateDirectory(destinationResources);
            string requirements = string.Join("", Enumerable.Range(1, 10).Select(i => $"#WAV{i:D2} tone{i}.wav\n"))
                + "#00111:01020304050607080910\n";
            var entry = PackageChartEntry.FromPath(CreateBmsFileWithContents(chartDirectory, "target.bms", "#TITLE abc\n#ARTIST abc\n" + requirements));
            PackageChartEntry[] targets = nested
                ? [PackageChartEntry.FromPath(CreateBmsFileWithContents(source, "root.bms", "#TITLE abc\n#ARTIST abc\n")), entry] : [entry];
            var package = ChartPackage.FromChartEntries(targets);
            package.path = source;
            library.BmsCharts = [
                ReadChart(CreateBmsFileWithContents(destination, "a.bms", "#TITLE abc\n#ARTIST xyz\n")),
                ReadChart(CreateBmsFileWithContents(destination, "b.bms", "#TITLE abd\n#ARTIST abe\n"))];
            foreach (int i in Enumerable.Range(1, 10))
            {
                File.WriteAllText(Path.Combine(destinationResources, $"tone{i}.ogg"), "audio");
                if (i <= supplied) { File.WriteAllText(Path.Combine(chartDirectory, $"tone{i}.ogg"), "audio"); }
                else if (nested)
                {
                    string sibling = Path.Combine(source, "sibling");
                    Directory.CreateDirectory(sibling);
                    File.WriteAllText(Path.Combine(source, $"tone{i}.ogg"), "wrong parent");
                    File.WriteAllText(Path.Combine(sibling, $"tone{i}.ogg"), "wrong sibling");
                }
            }
            var lookup = new DirectoryResourceLookupCache();
            lookup.AddDir(destination, Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(destination, path)));
            SetLibraryResourceIndex(library, lookup);
            SeedPendingPackages(library, db, package);
            if (nested)
            {
                // 混在の確定先を保持し、未設定の子だけを新しく推定しません。全件明示クリアした後に全群を推定します。
                targets[0].ApplyInstallDestinationMetadata(destination, string.Empty, string.Empty);
                library.SearchEstimatedInstallationDirectory(package);
                Assert.AreEqual(destination, targets[0].Chart.InstallDestination);
                Assert.IsTrue(string.IsNullOrWhiteSpace(entry.Chart.InstallDestination));
                library.RemoveInstallDestination(targets, package);
            }
            library.SearchEstimatedInstallationDirectory(package);
            Assert.AreEqual(expectedTitle, entry.Chart.InstallDestinationTitle);
            Assert.AreEqual(100, entry.Chart.WAVHealth);
            // 捕捉後にFSを変えても、手動表示のために入力元を再列挙しません。
            foreach (int i in Enumerable.Range(1, 10)) { File.WriteAllText(Path.Combine(chartDirectory, $"tone{i}.ogg"), "later"); }
            Assert.IsTrue(library.SetPendingInstallDestination(entry, destination, false, new LibraryOperationNotices()));
            Assert.AreEqual(expectedTitle, entry.Chart.InstallDestinationTitle);
            Assert.IsTrue(library.SetPendingInstallDestination(entry, string.Empty, false, new LibraryOperationNotices()));
            Assert.IsTrue(library.SetPendingInstallDestination(entry, destination, false, new LibraryOperationNotices()));
            Assert.AreEqual(expectedTitle, entry.Chart.InstallDestinationTitle);
            // 明示クリアでCurrentへ戻った後、detached要求境界でも同じ源側評価を再現できます。
            library.RemoveInstallDestination(targets, package);
            Assert.AreEqual(ChartResourcePlacementBasis.Current, entry.ResourcePlacement.Basis);
            PackageChartEntry detached = entry.ToChartEntrySnapshot();
            var sourceAudio = InstallEstimationSourceAudio.Evaluate(ChartResourceSnapshot.CreatePlacedAggregate([(detached.ResourceSnapshot.ResourceReferences, detached.ResourcePlacement.RelativeDirectory)]),
                detached.ResourcePlacement.BundledResources, detached.ResourcePlacement.BundledResourcesComplete);
            Assert.AreEqual(supplied == 9 ? InstallEstimationRelatedRule.BothFields : InstallEstimationRelatedRule.AnyField, sourceAudio.RelatedRule);
            Assert.IsTrue(library.SetPendingInstallDestination(detached, destination, false, new LibraryOperationNotices()));
            Assert.AreEqual(expectedTitle, entry.Chart.InstallDestinationTitle);
            library.RemoveInstallDestination(targets, package);
            package.InvalidateInstallEstimationSnapshot();
            library.SearchEstimatedInstallationDirectory(package);
            Assert.AreEqual("abd", entry.Chart.InstallDestinationTitle);
        });
    }

    /// <summary>未推定の手入力は源側不明でも受理し、表示照合のために隠れた入力元取得を始めません。</summary>
    [TestMethod]
    public void SelectDestination_UncapturedSourceUsesAnyFieldAndAcceptsExplicitPath()
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            string source = Path.Combine(root, "Pending");
            string destination = Path.Combine(root, "Installed");
            var entry = PackageChartEntry.FromPath(CreateBmsFileWithContents(source, "target.bms", "#TITLE abc\n#ARTIST abc\n#WAV01 tone.wav\n#00111:01\n"));
            File.WriteAllText(Path.Combine(source, "tone.ogg"), "audio");
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = source;
            library.BmsCharts = [
                ReadChart(CreateBmsFileWithContents(destination, "a.bms", "#TITLE abc\n#ARTIST xyz\n")),
                ReadChart(CreateBmsFileWithContents(destination, "b.bms", "#TITLE abd\n#ARTIST abe\n"))];
            SeedPendingPackages(library, db, package);
            Assert.IsNull(package.CaptureInstallEstimationSurfaceSnapshot());
            Assert.IsTrue(library.SetPendingInstallDestination(entry, destination, false, new LibraryOperationNotices()));
            Assert.AreEqual("abc", entry.Chart.InstallDestinationTitle);
        });
    }
    /// <summary>手動編集は解決済みのパッケージ同梱を使い、パッケージクリアは対象の現在配置へ戻します。別の保留パッケージや通常所持の投影は変更しません。</summary>
    [TestMethod]
    [DataRow("packages")]
    [DataRow("pending")]
    [DataRow("correct")]
    public void SetAndClearPendingInstallDestination_RefreshesResolvedPackagePlacement(string clearRoute)
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            string source = Path.Combine(root, "Source");
            var entry = PackageChartEntry.FromPath(CreateBmsFileWithContents(source, "chart.bms", "#WAV01 tone.wav\n#00111:01\n"));
            File.WriteAllText(Path.Combine(source, "tone.ogg"), "audio");
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = source;
            var otherEntry = PackageChartEntry.FromPath(CreateBmsFileWithContents(Path.Combine(root, "Other"), "other.bms", "#WAV01 absent.wav\n#00111:01\n"));
            var other = ChartPackage.FromChartEntries([otherEntry]);
            other.path = Path.GetDirectoryName(otherEntry.Chart.Path);
            string destination = Path.Combine(root, "Destination");
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(destination, "owned.bms", "#TITLE Owned\n"))];
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination));
            SeedPendingPackages(library, db, package, other);
            int otherChanges = 0;
            otherEntry.PropertyChanged += (_, _) => otherChanges++;
            Assert.IsTrue(library.SetPendingInstallDestination(entry, destination, false, new LibraryOperationNotices()));
            Assert.AreEqual(100, entry.Chart.WAVHealth);
            Assert.AreEqual(ChartResourcePlacementBasis.Destination, entry.ResourcePlacement.Basis);
            File.Delete(Path.Combine(source, "tone.ogg"));
            var store = new BeMusicSeeker.ViewModels.BmsLibraryPendingPackageStore();
            var target = new BeMusicSeeker.ViewModels.ChartOperationTarget(entry.Chart, null,
                BeMusicSeeker.ViewModels.ChartOperationSourceScope.PendingPackage, false, true, false,
                BeMusicSeeker.ViewModels.ChartOperationCapabilities.UpdateInstallDestination | BeMusicSeeker.ViewModels.ChartOperationCapabilities.RepairInstalledLocation, entry);
            if (clearRoute == "packages") { store.ClearPackages([package]); }
            else if (clearRoute == "pending")
            {
                Assert.IsTrue(BeMusicSeeker.ViewModels.PendingInstallDestinationClearRequest.TryCreate([target], out PendingInstallDestinationClearRequest? request));
                store.ClearPending(library, request);
            }
            else
            {
                Assert.IsTrue(BeMusicSeeker.ViewModels.RepairInstalledLocationRequest.TryCreate([target], out RepairInstalledLocationRequest? request));
                store.ClearCorrect(library, request);
            }
            Assert.AreEqual(100, entry.Chart.WAVHealth);
            Assert.AreEqual(ChartResourcePlacementBasis.Current, entry.ResourcePlacement.Basis);
            Assert.AreEqual(0, otherChanges);
            Assert.IsNull(otherEntry.ResourcePlacement);
            var owned = PackageChartEntry.FromChart(library.BmsCharts.Single());
            Assert.IsTrue(library.SetPendingInstallDestination(owned, destination, true, new LibraryOperationNotices()));
            Assert.IsNull(owned.ResourcePlacement);
            library.RemoveInstallDestination([owned], null);
            Assert.IsNull(owned.ResourcePlacement);
        });
    }

    /// <summary>ハッシュ候補への推定で兄弟だけに欠損があっても全推定対象へ理由を配送し、実編集・空編集・再推定・明示クリアで理由と現在健康度を独立して更新します。</summary>
    [TestMethod]
    public void SearchAndEdit_GroupAudioReasonRemainsIndependentOfCurrentHealth()
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            const string metadata = "#TITLE Song\n#ARTIST Artist\n";
            string destination = Path.Combine(root, "Installed");
            string complete = Path.Combine(root, "Complete");
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(destination, "owned.bms", metadata)),
                ReadChart(CreateBmsFileWithContents(complete, "other.bms", metadata + "#GENRE other\n"))];
            File.WriteAllText(Path.Combine(destination, "tone.ogg"), "audio");
            File.WriteAllText(Path.Combine(complete, "tone.ogg"), "audio");
            File.WriteAllText(Path.Combine(complete, "absent.ogg"), "audio");
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination, complete));
            string source = Path.Combine(root, "Pending");
            var package = ChartPackage.FromChartEntries([
                PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "owned.bms", metadata))),
                PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "full.bms", metadata + "#WAV01 tone.wav\n#00111:01\n"))),
                PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "missing.bms", metadata + "#WAV01 absent.wav\n#00111:01\n")))]);
            package.path = source;
            SeedPendingPackages(library, db, package);
            library.SearchEstimatedInstallationDirectory(package);
            PackageChartEntry full = GetEntryByFileName(package, "full.bms");
            PackageChartEntry missing = GetEntryByFileName(package, "missing.bms");
            Assert.AreEqual(100, full.Chart.WAVHealth);
            Assert.AreEqual(0, missing.Chart.WAVHealth);
            foreach (PackageChartEntry entry in new[] { full, missing })
            {
                Assert.IsTrue(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAudioMissing));
            }
            Assert.IsFalse(GetEntryByFileName(package, "owned.bms").Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAudioMissing));
            Assert.IsTrue(library.SetPendingInstallDestination(missing, complete, false, new LibraryOperationNotices()));
            Assert.AreEqual(100, missing.Chart.WAVHealth);
            Assert.IsTrue(missing.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAudioMissing));
            Assert.IsTrue(library.SetPendingInstallDestination(missing, destination, false, new LibraryOperationNotices()));
            Assert.AreEqual(0, missing.Chart.WAVHealth);
            Assert.IsTrue(library.SetPendingInstallDestination(missing, string.Empty, false, new LibraryOperationNotices()));
            Assert.AreEqual(0, missing.Chart.WAVHealth);
            Assert.AreEqual(ChartResourcePlacementBasis.FirstCandidate, missing.ResourcePlacement.Basis);
            library.SearchEstimatedInstallationDirectory(package);
            Assert.AreEqual(1, missing.Chart.Warnings.Count(warning => warning.Kind == ChartWarningKind.InstallEstimationAudioMissing));
            library.RemoveInstallDestination([full, missing], package);
            Assert.IsTrue(new[] { full, missing }.All(entry => !entry.Chart.Warnings.Any(warning => warning.Category == ChartWarningCategory.InstallEstimation)));
            Assert.AreEqual(ChartResourcePlacementBasis.Current, missing.ResourcePlacement.Basis);
            library.SearchEstimatedInstallationDirectory(package);
            Assert.IsTrue(missing.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAudioMissing));
            File.WriteAllText(Path.Combine(destination, "absent.ogg"), "new audio");
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination, complete));
            library.SearchEstimatedInstallationDirectory(package);
            Assert.AreEqual(destination, missing.Chart.InstallDestination);
            Assert.AreEqual(100, missing.Chart.WAVHealth);
            Assert.IsFalse(new[] { full, missing }.Any(entry => entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAudioMissing)));
        });
    }

    /// <summary>全譜面が既所持の複数パッケージも通常一括入口で全対象を評価・反映します。未所持だけへ再フィルターして結果を捨てる誤りを検出します。</summary>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_AllOwnedBatchEvaluatesAndAppliesAllTargets()
    {
        var observer = new RecordingInstallEstimationExecutionObserver();
        WithTemporaryLibrary((root, db, library) =>
        {
            string destination = Path.Combine(root, "Installed");
            const string body = "#TITLE Song\n#ARTIST Artist\n";
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(destination, "base.bms", body))];
            ChartPackage[] packages = Enumerable.Range(0, 2).Select(i =>
            {
                string source = Path.Combine(root, "Pending", i.ToString());
                var package = ChartPackage.FromChartEntries([PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "base.bms", body)))]);
                package.path = source;
                return package;
            }).ToArray();
            SeedPendingPackages(library, db, packages);
            library.SearchEstimatedInstallationDirectory(packages);
            foreach (ChartPackage package in packages)
            {
                ChartFile chart = package.ChartEntries.Single().Chart;
                Assert.AreEqual(destination, chart.InstallDestination);
                Assert.AreEqual("Song", chart.InstallDestinationTitle);
                Assert.IsFalse(chart.Status.HasFlag(ChartFileStatus.SEARCHING));
            }
        }, observer);
        Assert.AreEqual(2, observer.WorkItems.Count);
        Assert.IsFalse(observer.Progress.Last().IsActive);
        Assert.IsTrue(observer.Progress.Any(progress => progress.CompletedWorkCount == 2));
    }

    /// <summary>実hash候補の音源不足を個別・一括入口で保留し、Strongな候補表示を残します。開始した推定のSEARCHING・進捗も終端します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SearchEstimatedInstallationDirectory_HashIncompleteAudioPreservesCandidatesAndCompletes(bool batch)
    {
        var observer = new RecordingInstallEstimationExecutionObserver();
        WithTemporaryLibrary((root, db, library) =>
        {
            string destination = Path.Combine(root, "Installed");
            const string owned = "#TITLE Song\n#ARTIST Artist\n";
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(destination, "base.bms", owned))];
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination));
            var packages = new List<ChartPackage>();
            for (int i = 0; i < (batch ? 2 : 1); i++)
            {
                string source = Path.Combine(root, "Pending", i.ToString());
                var package = ChartPackage.FromChartEntries([
                    PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "base.bms", owned))),
                    PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "missing.bms", owned + "#WAV01 absent.wav\n#00111:01\n")))]);
                package.path = source;
                packages.Add(package);
            }
            SeedPendingPackages(library, db, packages.ToArray());
            if (batch)
            {
                library.SearchEstimatedInstallationDirectory(packages);
            }
            else
            {
                library.SearchEstimatedInstallationDirectory(packages.Single());
            }

            foreach (ChartPackage package in packages)
            {
                PackageChartEntry entry = GetEntryByFileName(package, "missing.bms");
                Assert.IsTrue(string.IsNullOrEmpty(entry.Chart.InstallDestination));
                Assert.AreEqual("Song", entry.Chart.InstallDestinationTitle);
                CollectionAssert.AreEqual(new[] { destination }, entry.Chart.InstallDestinationSuggestions.ToArray());
                Assert.IsFalse(entry.Chart.Status.HasFlag(ChartFileStatus.SEARCHING));
            }
        }, observer);
        Assert.IsFalse(observer.Progress.Last().IsActive);
        Assert.IsTrue(observer.Progress.Any(progress => progress.CompletedWorkCount == (batch ? 2 : 1)));
    }

    /// <summary>実builderの上限超過を個別・二件一括の手動ハッシュ経路へ渡し、Strongかつ候補音源完備でも導入先を設定せず、全対象へ上限WARNING・保留理由を反映して進捗を終端します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SearchEstimatedInstallationDirectory_HashSourceSurfaceLimitWarnsAndCompletes(bool batch)
    {
        var observer = new RecordingInstallEstimationExecutionObserver();
        WithTemporaryLibrary((root, db, library) =>
        {
            string destination = Path.Combine(root, "Installed");
            const string owned = "#TITLE Song\n#ARTIST Artist\n";
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(destination, "base.bms", owned))];
            File.WriteAllText(Path.Combine(destination, "sound.wav"), "audio");
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination));
            var packages = new List<ChartPackage>();
            for (int i = 0; i < (batch ? 2 : 1); i++)
            {
                string source = Path.Combine(root, "Pending", i.ToString());
                var package = ChartPackage.FromChartEntries([
                    PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "base.bms", owned))),
                    PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "missing.bms", owned + "#WAV01 sound.wav\n#00111:01\n")))]);
                File.WriteAllText(Path.Combine(source, "partial.wav"), "audio");
                package.path = source;
                packages.Add(package);
            }
            SeedPendingPackages(library, db, packages.ToArray());
            foreach (ChartPackage package in packages) { SeedHashSourceSurfaceLimitFixture(package, testSettings.ExcludeUnnecessaryInstallFiles); }
            if (batch) { library.SearchEstimatedInstallationDirectory(packages); }
            else { library.SearchEstimatedInstallationDirectory(packages.Single()); }
            foreach (ChartPackage package in packages)
            {
                PackageChartEntry target = GetEntryByFileName(package, "missing.bms");
                Assert.IsTrue(string.IsNullOrEmpty(target.Chart.InstallDestination));
                Assert.AreEqual(PendingEstimateDeferredReason.SourceSurfaceScanLimitExceeded, package.DeferredEstimateReason);
                ChartWarning warning = target.Chart.Warnings.Single(item => item.Kind == ChartWarningKind.SourceSurfaceScanLimitExceeded);
                Assert.AreEqual(1, warning.Count);
                Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Warning_SourceSurfaceScanLimitExceeded, 1), ChartWarningProjectionFormatter.GetDetailText(warning));
                Assert.IsTrue(package.ChartEntries.All(entry => !entry.Chart.Status.HasFlag(ChartFileStatus.SEARCHING)));
            }
        }, observer);
        Assert.IsFalse(observer.Progress.Last().IsActive);
        Assert.IsTrue(observer.Progress.Any(progress => progress.CompletedWorkCount == (batch ? 2 : 1)));
    }

    /// <summary>操作と同じ除外設定の低上限surfaceを実builderで作り、キャッシュへ渡します。自然な上限入力境界が使えるようになった時点で反射による準備を退役します。</summary>
    private static void SeedHashSourceSurfaceLimitFixture(ChartPackage package, bool excludeUnnecessaryInstallFiles)
    {
        PackageInstallSurfaceSnapshot surface = PackageInstallEstimationSnapshotBuilder.BuildPackageInstallSurfaceSnapshot(package.path,
            maxVisitedFileSystemEntryCount: 1, excludeUnnecessaryInstallFiles);
        Assert.IsTrue(surface.ScanLimitExceeded);
        Assert.AreEqual(package.path, surface.SourcePath);
        Assert.IsTrue(surface.VisitedFileSystemEntryCount > surface.MaxVisitedFileSystemEntryCount);
        FieldInfo field = typeof(ChartPackage).GetField("packageInstallSurfaceSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Package source-surface cache field is unavailable.");
        field.SetValue(package, surface);
    }

    /// <summary>実索引・保留DBの3パッケージで保持方針を末端まで渡し、次の通常操作では方針を残しません。BMS/BMSON混在と外側バッチの適用を確認し、入力捕捉後のgateで設定97から100へ変更しても全兄弟に捕捉済み97を適用します。</summary>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_ThreePackagesKeepPolicyIsOperationLocal()
    {
        bool normalPhase = false;
        using var release = new ManualResetEventSlim();
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var observer = new RecordingInstallEstimationExecutionObserver(workItemObserver: _ =>
        {
            if (normalPhase) { captured.TrySetResult(); release.Wait(); }
        });
        testSettings.InstallDestinationAutoApplyMinAudioHealth = 97;
        WithTemporaryLibrary((root, db, library) =>
        {
            string strong = Path.Combine(root, "Strong");
            string unrelated = Path.Combine(root, "Unrelated");
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(strong, "base.bms", "#TITLE Song\n#ARTIST Artist\n")),
                ReadChart(CreateBmsFileWithContents(unrelated, "base.bms", "#TITLE ZZZZ\n#ARTIST XXXX\n"))];
            string[] names = Enumerable.Range(0, 100).Select(index => "sound" + index + ".wav").ToArray();
            foreach (string name in names) { File.WriteAllText(Path.Combine(unrelated, name), "audio"); }
            foreach (string name in names.Take(97)) { File.WriteAllText(Path.Combine(strong, name), "audio"); }
            File.WriteAllText(Path.Combine(strong, "extra.wav"), "audio");
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(strong, unrelated));
            ChartPackage[] packages = Enumerable.Range(0, 3).Select(index =>
            {
                string source = Path.Combine(root, "Pending", index.ToString());
                string bmsBody = "#TITLE Song\n#ARTIST Artist\n" + string.Concat(names.Select((name, soundIndex) =>
                    "#WAV" + (soundIndex + 1).ToString("X2") + " " + name + "\n#00101:" + (soundIndex + 1).ToString("X2") + "\n"));
                string path = CreateBmsFileWithContents(source, index % 2 == 0 ? "pending.bms" : "pending.bmson", bmsBody);
                if (index % 2 != 0)
                {
                    File.WriteAllText(path, "{\"info\":{\"title\":\"Song\",\"artist\":\"Artist\"},\"sound_channels\":["
                        + string.Join(",", names.Select(name => "{\"name\":\"" + name + "\",\"notes\":[{\"x\":1,\"y\":0}]}")) + "]}");
                }
                ChartFile chart = index % 2 == 0 ? ReadChart(path) : ChartTestValues.ReadBmson(path);
                var package = ChartPackage.FromChartEntries([PackageChartEntry.FromChart(chart)]);
                package.path = source;
                return package;
            }).ToArray();
            SeedPendingPackages(library, db, packages);
            library.SearchEstimatedInstallationDirectory(packages, InstallEstimationCandidatePolicy.KeepUnrelated);
            foreach (ChartPackage package in packages)
            {
                ChartFile chart = package.ChartEntries.Single().Chart;
                Assert.IsTrue(string.IsNullOrWhiteSpace(chart.InstallDestination));
                Assert.AreEqual("ZZZZ", chart.InstallDestinationTitle);
                CollectionAssert.AreEqual(new[] { unrelated, strong }, chart.InstallDestinationSuggestions.ToArray());
                Assert.IsFalse(chart.Status.HasFlag(ChartFileStatus.SEARCHING));
            }
            normalPhase = true;
            var operation = Task.Run(() => library.SearchEstimatedInstallationDirectory(packages));
            try
            {
                Task first = Task.WhenAny(captured.Task, operation).GetAwaiter().GetResult();
                if (first == operation) { operation.GetAwaiter().GetResult(); Assert.Fail("設定捕捉後のgateへ到達しませんでした。"); }
                captured.Task.GetAwaiter().GetResult();
                testSettings.InstallDestinationAutoApplyMinAudioHealth = 100;
                release.Set();
                operation.GetAwaiter().GetResult();
            }
            finally
            {
                release.Set();
                try { operation.GetAwaiter().GetResult(); } catch { /* 元原因を維持して全評価の終端後にfixtureを解放します。 */ }
            }
            foreach (ChartPackage package in packages)
            {
                ChartFile chart = package.ChartEntries.Single().Chart;
                Assert.AreEqual(strong, chart.InstallDestination);
                Assert.AreEqual("Song", chart.InstallDestinationTitle);
                Assert.AreEqual(0, chart.InstallDestinationSuggestions.Count);
                Assert.IsFalse(chart.Status.HasFlag(ChartFileStatus.SEARCHING));
            }
            Assert.AreEqual(100, testSettings.InstallDestinationAutoApplyMinAudioHealth);
            normalPhase = false;
            foreach (ChartPackage package in packages)
            {
                Assert.IsTrue(library.SetPendingInstallDestination(package.ChartEntries.Single(), string.Empty, false, new LibraryOperationNotices()));
            }
            library.SearchEstimatedInstallationDirectory(packages);
            foreach (ChartPackage package in packages)
            {
                ChartFile chart = package.ChartEntries.Single().Chart;
                Assert.IsTrue(string.IsNullOrWhiteSpace(chart.InstallDestination), "次の要求は変更済み100の閾値を使います。");
                CollectionAssert.AreEqual(new[] { strong }, chart.InstallDestinationSuggestions.ToArray());
                Assert.IsFalse(chart.Status.HasFlag(ChartFileStatus.SEARCHING));
            }
        }, observer);
    }

    /// <summary>混在パッケージの未所持群で決まるRelatedの根拠を、選択・空編集・再選択では適用先全群へ一括投影します。所持多数派による比較対象の逆転を防ぎ、少数ペアの追加・削除・所属変更後も同じ比較群で明示再評価します。</summary>
    [TestMethod]
    public void SetPendingInstallDestination_RelatedEvidenceFollowsGroupAndCatalogChanges()
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            string destination = Path.Combine(root, "Destination");
            string other = Path.Combine(root, "Other");
            string minorityPath = CreateBmsFileWithContents(Path.Combine(destination, "Child"), "minority.bms", "#TITLE Song\n#ARTIST Original Artist\n");
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(destination, "a.bms", "#TITLE ZZZZ\n#ARTIST XXXX\n")),
                ReadChart(CreateBmsFileWithContents(destination, "b.bms", "#TITLE ZZZZ\n#ARTIST XXXX\n#GENRE other\n")),
                ReadChart(CreateBmsFileWithContents(destination, "c.bms", "#TITLE ZZZZ\n#ARTIST XXXX\n#GENRE third\n")),
                ReadChart(minorityPath), ReadChart(CreateBmsFileWithContents(other, "other.bms", "#TITLE Other\n#ARTIST Other\n"))];
            File.WriteAllText(Path.Combine(destination, "tone.wav"), "audio");
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination));
            string source = Path.Combine(root, "Pending");
            PackageChartEntry[] entries = Enumerable.Range(0, 2).Select(index => PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source,
                index + ".bms", "#TITLE Song\n#ARTIST Artist\n#WAV01 tone.wav\n#00111:01\n#GENRE " + index + "\n")))).ToArray();
            PackageChartEntry[] ownedEntries = library.BmsCharts.Where(chart => Path.GetDirectoryName(chart.Path) == destination)
                .Select(chart => PackageChartEntry.FromPath(CreateBmsFileWithContents(source, Path.GetFileName(chart.Path), File.ReadAllText(chart.Path)))).ToArray();
            var package = ChartPackage.FromChartEntries(entries.Concat(ownedEntries));
            package.path = source;
            SeedPendingPackages(library, db, package);
            library.SearchEstimatedInstallationDirectory(package);
            Assert.IsTrue(entries.All(entry => entry.Chart.InstallDestinationTitle == "Song" && entry.Chart.InstallDestinationArtist == "Original Artist"));
            Assert.IsTrue(ownedEntries.All(entry => string.IsNullOrWhiteSpace(entry.Chart.InstallDestination)));
            Assert.IsTrue(library.SetPendingInstallDestination(entries[0], destination, false, new LibraryOperationNotices()));
            AssertEvidence("Song", "Original Artist");
            Assert.IsTrue(library.SetPendingInstallDestination(entries[0], string.Empty, false, new LibraryOperationNotices()));
            AssertEvidence(string.Empty, string.Empty);
            Assert.IsTrue(entries.All(entry => entry.Chart.InstallDestinationSuggestions.Contains(destination)));
            Assert.IsTrue(library.SetPendingInstallDestination(entries[1], destination, false, new LibraryOperationNotices()));
            AssertEvidence("Song", "Original Artist");

            CatalogOwnedCollectionOwner owner = typeof(BMSLibrary).GetField("catalogOwnedCollectionOwner", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(library)
                as CatalogOwnedCollectionOwner ?? throw new InvalidOperationException("Catalog owner is unavailable.");
            ChartFile added = ReadChart(CreateBmsFileWithContents(destination, "new.bms", "#TITLE Song\n#ARTIST Artist\n"));
            owner.ApplyCommittedChartUpsert([added], out _);
            Assert.IsTrue(library.SetPendingInstallDestination(entries[0], destination, false, new LibraryOperationNotices()));
            AssertEvidence("Song", "Artist");
            owner.ApplyMutation([OwnedChartRemoveRequest.FromChart(owner.BmsRows.Single(chart => chart.Path == added.Path))], []);
            Assert.IsTrue(library.SetPendingInstallDestination(entries[0], destination, false, new LibraryOperationNotices()));
            AssertEvidence("Song", "Original Artist");
            ChartFile minority = owner.BmsRows.Single(chart => chart.Path == minorityPath);
            string movedPath = Path.Combine(other, "moved.bms");
            File.Move(minorityPath, movedPath);
            owner.ApplyMutation([], [new LibraryChartPathChange { Chart = minority, OldPath = minorityPath, NewPath = movedPath }]);
            Assert.IsTrue(library.SetPendingInstallDestination(entries[0], destination, false, new LibraryOperationNotices()));
            AssertEvidence("ZZZZ", "XXXX");
            Assert.IsTrue(library.SetPendingInstallDestination(entries[1], other, false, new LibraryOperationNotices()));
            AssertEvidence("Song", "Original Artist");

            void AssertEvidence(string title, string artist)
            {
                foreach (PackageChartEntry entry in package.ChartEntries)
                {
                    Assert.AreEqual(title, entry.Chart.InstallDestinationTitle);
                    Assert.AreEqual(artist, entry.Chart.InstallDestinationArtist);
                }
            }
        });
    }

    /// <summary>複合入口と再導入の実入口で設定97を一回捕捉します。先頭反映で100へ変更しても、後続の独立譜面を含む兄弟は97%の候補を同じ判断で自動設定します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SearchInstallationDirectory_CombinedAndReinstallKeepCapturedAudioThreshold(bool reinstall)
    {
        testSettings.InstallDestinationAutoApplyMinAudioHealth = 97;
        WithTemporaryLibrary((root, db, library) =>
        {
            string destination = Path.Combine(root, "Installed");
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(destination, "base.bms", "#TITLE Song\n#ARTIST Artist\n"))];
            string[] names = Enumerable.Range(0, 100).Select(index => "sound" + index + ".wav").ToArray();
            foreach (string name in names.Take(97)) { File.WriteAllText(Path.Combine(destination, name), "audio"); }
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination));
            string body = "#TITLE Song\n#ARTIST Artist\n" + string.Concat(names.Select((name, index) =>
                "#WAV" + (index + 1).ToString("X2") + " " + name + "\n#00101:" + (index + 1).ToString("X2") + "\n"));
            PackageChartEntry[] entries = Enumerable.Range(0, 2).Select(index => PackageChartEntry.FromPath(
                CreateBmsFileWithContents(Path.Combine(root, "Pending", index.ToString()), "pending.bms", body))).ToArray();
            int changed = 0;
            entries[0].PropertyChanged += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(entries[0].Chart.InstallDestination) && Interlocked.CompareExchange(ref changed, 1, 0) == 0)
                {
                    testSettings.InstallDestinationAutoApplyMinAudioHealth = 100;
                }
            };
            if (reinstall)
            {
                library.SearchCorrectInstallationDirectoryCharts(entries);
            }
            else
            {
                var package = ChartPackage.FromChartEntries([entries[0]]);
                package.path = Path.GetDirectoryName(entries[0].Chart.Path);
                SeedPendingPackages(library, db, package);
                library.SearchEstimatedInstallationDirectory([package], [entries[1]], InstallEstimationCandidatePolicy.RelatedOnly);
            }
            Assert.AreEqual(1, changed);
            Assert.AreEqual(100, testSettings.InstallDestinationAutoApplyMinAudioHealth);
            foreach (PackageChartEntry entry in entries)
            {
                Assert.AreEqual(destination, entry.Chart.InstallDestination);
                Assert.AreEqual("Song", entry.Chart.InstallDestinationTitle);
                Assert.IsFalse(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAudioMissing));
                Assert.IsFalse(entry.Chart.Status.HasFlag(ChartFileStatus.SEARCHING));
            }
        });
    }

    /// <summary>loose譜面の一意ハッシュ入口へ明示保持を伝播します。TITLEのない実BMSONは判定不能の候補を保持操作だけで示し、通常操作では表示を空に戻します。サウンドセットディレクトリへ登録した後の通常操作は、設定を読んで候補と専用警告を示します。</summary>
    [TestMethod]
    public void SearchEstimatedInstallationDirectoryForLooseCharts_KeepUnavailableHashCandidateOnlyForCurrentOperation()
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            string destination = Path.Combine(root, "Installed");
            string source = Path.Combine(root, "Pending");
            ChartFile owned = ChartTestValues.ReadBmson(CreateBmsonFile(destination, "owned.bmson", string.Empty, "Artist"));
            library.BmsonCharts = [owned];
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(destination, "base.bms", "#TITLE Song\n#ARTIST Artist\n"))];
            File.WriteAllText(Path.Combine(destination, "sound.wav"), "audio");
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination));
            var entry = PackageChartEntry.FromChart(ChartTestValues.ReadBmson(CreateBmsonFile(source, "pending.bmson", string.Empty, "Artist")));
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = source;
            SeedPendingPackages(library, db, package);
            library.SearchEstimatedInstallationDirectoryForLooseCharts([entry], InstallEstimationCandidatePolicy.KeepUnrelated);
            Assert.IsTrue(string.IsNullOrWhiteSpace(entry.Chart.InstallDestination));
            Assert.AreEqual("Song", entry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Artist", entry.Chart.InstallDestinationArtist);
            CollectionAssert.AreEqual(new[] { destination }, entry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataUnavailable));
            library.SearchEstimatedInstallationDirectoryForLooseCharts([entry]);
            Assert.IsTrue(string.IsNullOrWhiteSpace(entry.Chart.InstallDestination));
            Assert.AreEqual(string.Empty, entry.Chart.InstallDestinationTitle);
            Assert.AreEqual(string.Empty, entry.Chart.InstallDestinationArtist);
            Assert.AreEqual(0, entry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(entry.Chart.Warnings.Any(warning => warning.Category == ChartWarningCategory.InstallEstimation));
            Assert.IsFalse(entry.Chart.Status.HasFlag(ChartFileStatus.SEARCHING));

            testSettings.SoundSetDirectories = destination;
            library.SearchEstimatedInstallationDirectoryForLooseCharts([entry]);
            Assert.IsTrue(string.IsNullOrWhiteSpace(entry.Chart.InstallDestination));
            CollectionAssert.AreEqual(new[] { destination }, entry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationSoundSet));
        });
    }

    private readonly BeMusicSeeker.Properties.Settings testSettings = TestSettingsFactory.CreateIsolatedSettings();

    /// <summary>混在の対象は未所持群だけの最頻ペアとし、所持群を混ぜた逆転や全譜面一致の要求を検出する。使用音源が完全な候補だけをStrongで設定する。</summary>
    /// <remarks>実譜面・実保留DBから個別入口を通します。Strongの文字列条件表はサービス側へ分担します。</remarks>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SearchEstimatedInstallationDirectory_HashCandidateUsesMissingGroupDominantPairWithCompleteAudio(bool strong)
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            string source = Path.Combine(root, "Pending", "Mixed");
            string destination = Path.Combine(root, "Installed", "Candidate");
            var installed = new List<ChartFile>();
            var pending = new List<PackageChartEntry>();
            // 所持4件を混ぜるとOtherが最頻になり、未所持群だけならSongが最頻になる。
            for (int i = 0; i < 4; i++)
            {
                string contents = "#TITLE Other\r\n#ARTIST Artist\r\n#GENRE " + i + "\r\n";
                installed.Add(ReadChart(CreateBmsFileWithContents(destination, "owned" + i + ".bms", contents)));
                pending.Add(PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "owned" + i + ".bms", contents))));
            }
            for (int i = 0; i < 5; i++)
            {
                installed.Add(ReadChart(CreateBmsFileWithContents(destination, "representative" + i + ".bms", "#TITLE Song\r\n#ARTIST Artist\r\n#GENRE rep" + i + "\r\n")));
            }
            for (int i = 0; i < 3; i++)
            {
                string title = i < 2 ? (strong ? "Song" : "Different") : "Other";
                pending.Add(PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "missing" + i + ".bms", "#TITLE " + title + "\r\n#ARTIST Artist\r\n#WAV01 absent.wav\r\n#00111:01\r\n#GENRE missing" + i + "\r\n"))));
            }
            library.BmsCharts = installed;
            var package = ChartPackage.FromChartEntries(pending);
            package.path = source;
            SeedPendingPackages(library, db, package);
            File.WriteAllText(Path.Combine(destination, "absent.wav"), "audio");
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination));
            library.SearchEstimatedInstallationDirectory(package);
            foreach (PackageChartEntry entry in package.ChartEntries.Where(entry => Path.GetFileName(entry.Chart.Path).StartsWith("missing", StringComparison.Ordinal)))
            {
                Assert.AreEqual(strong ? destination : string.Empty, entry.Chart.InstallDestination ?? string.Empty);
                Assert.AreEqual(strong ? "Song" : "Other", entry.Chart.InstallDestinationTitle);
                Assert.AreEqual("Artist", entry.Chart.InstallDestinationArtist);
                Assert.AreEqual(!strong, entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));
                if (!strong) { CollectionAssert.AreEqual(new[] { destination }, entry.Chart.InstallDestinationSuggestions.ToArray()); }
            }
        });
    }

    /// <summary>一括ハッシュ評価の拒否を実pipelineからentryへ反映し、候補・表示・警告、SEARCHING解除と進捗終端を保証する。</summary>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_BatchHashMetadataRejectionPublishesCandidatesAndCompletes()
    {
        var observer = new RecordingInstallEstimationExecutionObserver();
        WithTemporaryLibrary((root, db, library) =>
        {
            string destination = Path.Combine(root, "Installed");
            const string owned = "#TITLE Base\r\n#ARTIST Artist\r\n";
            library.BmsCharts = [ReadChart(CreateBmsFileWithContents(destination, "base.bms", owned))];
            var packages = new List<ChartPackage>();
            for (int i = 0; i < 2; i++)
            {
                string source = Path.Combine(root, "Pending", i.ToString());
                var package = ChartPackage.FromChartEntries([
                    PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "base.bms", owned))),
                    PackageChartEntry.FromChart(ReadChart(CreateBmsFileWithContents(source, "missing.bms", "#TITLE Other\r\n#ARTIST Artist\r\n")))]);
                package.path = source;
                packages.Add(package);
            }
            SeedPendingPackages(library, db, packages.ToArray());
            library.SearchEstimatedInstallationDirectory(packages);
            foreach (ChartPackage package in packages)
            {
                PackageChartEntry entry = GetEntryByFileName(package, "missing.bms");
                Assert.IsTrue(string.IsNullOrWhiteSpace(entry.Chart.InstallDestination));
                Assert.AreEqual("Base", entry.Chart.InstallDestinationTitle);
                Assert.AreEqual("Artist", entry.Chart.InstallDestinationArtist);
                CollectionAssert.AreEqual(new[] { destination }, entry.Chart.InstallDestinationSuggestions.ToArray());
                Assert.IsTrue(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));
                Assert.IsFalse(entry.Chart.Status.HasFlag(ChartFileStatus.SEARCHING));
            }
        }, observer);
        Assert.AreEqual(2, observer.WorkItems.Count);
        Assert.IsTrue(observer.Progress.Any(progress => progress.CompletedWorkCount == 2));
        Assert.IsFalse(observer.Progress.Last().IsActive);
    }

    /// <summary>単独bmsonの一意ハッシュ先でも所持フォルダの実在最頻ペアを比較し、異なる代表が多数なら候補・表示・警告を保って拒否する。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SearchEstimatedInstallationDirectory_StandaloneBmsonHashRequiresFolderStrong(bool strong)
    {
        WithTemporaryLibrary((root, db, library) =>
        {
            string destination = Path.Combine(root, "Installed");
            string source = Path.Combine(root, "Pending");
            string pendingPath = CreateBmsonFile(source, "pending.bmson", "Song", "Artist");
            ChartFile owned = ChartTestValues.ReadBmson(CreateBmsonFile(destination, "owned.bmson", "Song", "Artist"));
            library.BmsonCharts = [owned];
            string title = strong ? "Song" : "Other";
            library.BmsCharts = Enumerable.Range(0, 2).Select(i => ReadChart(CreateBmsFileWithContents(destination, i + ".bms", "#TITLE " + title + "\r\n#ARTIST Artist\r\n#GENRE " + i + "\r\n"))).ToList();
            var entry = PackageChartEntry.FromChart(ChartTestValues.ReadBmson(pendingPath));
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = pendingPath;
            SeedPendingPackages(library, db, package);
            File.WriteAllText(Path.Combine(destination, "sound.wav"), "audio");
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destination));
            library.SearchEstimatedInstallationDirectory(entry, asParallel: false);
            Assert.AreEqual(strong ? destination : string.Empty, entry.Chart.InstallDestination ?? string.Empty);
            Assert.AreEqual("Song", entry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Artist", entry.Chart.InstallDestinationArtist);
            if (!strong)
            {
                CollectionAssert.AreEqual(new[] { destination }, entry.Chart.InstallDestinationSuggestions.ToArray());
                Assert.IsTrue(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));
            }
        });
    }

    /// <summary>分割した二つの保留に同じ導入先があっても、単一パッケージの再推定が公開集合と保存行を勝手に結合しない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_DoesNotRegroupSplitPackagesWhenPendingDestinationsMatch()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageA");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "PackageA");
            ChartPackage firstPackage = CreatePendingSingleFilePackage(CreateBmsFile(sourceDirectoryPath, "a.bms", "Same A"), destinationDirectoryPath);
            ChartPackage secondPackage = CreatePendingSingleFilePackage(CreateBmsFile(sourceDirectoryPath, "b.bms", "Same B"), destinationDirectoryPath);

            library.BmsCharts = [];
            SeedPendingPackages(library, songDbPath, firstPackage, secondPackage);

            library.SearchEstimatedInstallationDirectory(firstPackage);

            AssertPendingPackagePaths(library, firstPackage.path, secondPackage.path);
            CollectionAssert.AreEquivalent(new[] { firstPackage.path, secondPackage.path }, LoadInstallPaths(songDbPath));
        });
    }

    /// <summary>譜面指定の再推定でも、同じ導入先を持つ別の保留パッケージを公開集合や保存行から失わせない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectoryByFile_DoesNotRegroupSplitPackagesWhenPendingDestinationsMatch()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageB");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "PackageB");
            ChartPackage firstPackage = CreatePendingSingleFilePackage(CreateBmsFile(sourceDirectoryPath, "a.bms", "Same A"), destinationDirectoryPath);
            ChartPackage secondPackage = CreatePendingSingleFilePackage(CreateBmsFile(sourceDirectoryPath, "b.bms", "Same B"), destinationDirectoryPath);

            library.BmsCharts = [];
            SeedPendingPackages(library, songDbPath, firstPackage, secondPackage);

            library.SearchEstimatedInstallationDirectory(PackageChartEntry.FromChart((firstPackage.GetBmsChartsForTest().Single())), asParallel: false, fixMode: false);

            AssertPendingPackagePaths(library, firstPackage.path, secondPackage.path);
            CollectionAssert.AreEquivalent(new[] { firstPackage.path, secondPackage.path }, LoadInstallPaths(songDbPath));
        });
    }

    /// <summary>別entryから同じBmsonパスを指定すると、保留パッケージを解決して保留理由を解除し、対象パスを保持する。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectoryByFiles_MatchesAdapterlessBmsonPackageByChartPath()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageBmsonAdapterless");
            string chartPath = CreateBmsonFile(sourceDirectoryPath, "chart.bmson", "Adapterless", "Test");
            ChartFile bmsonSong = ChartTestValues.ReadBmson(chartPath);
            var pendingPackage = ChartPackage.FromChartEntries(
            [
                PackageChartEntry.FromChart((bmsonSong))
            ]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            pendingPackage.DeferredEstimateReason = PendingEstimateDeferredReason.CompleteSourceAudio;
            var selectedChart = PackageChartEntry.FromChart((bmsonSong));

            library.BmsCharts = [];
            SeedPendingPackages(library, songDbPath, pendingPackage);


            library.SearchEstimatedInstallationDirectory([selectedChart], asParallel: false, fixMode: false);

            PackageChartEntry entry = pendingPackage.ChartEntries.Single();
            Assert.AreEqual(PendingEstimateDeferredReason.None, pendingPackage.DeferredEstimateReason);

            Assert.AreEqual(chartPath, entry.Chart.Path);
        });
    }



    /// <summary>二件の一括推定が外側並列・内側単一の契約で両対象を処理し、対象名付きの進捗を全件適用から非稼働へ終える。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MultiPackageBatchReportsExecutionPolicyAndProgress()
    {

        const int packageCount = 2;
        int expectedWorkItemDegree = Math.Max(1, Environment.ProcessorCount - 1);
        int expectedMaxActive = Math.Min(packageCount, expectedWorkItemDegree);
        using var observer = new RecordingInstallEstimationExecutionObserver(expectedMaxActive);

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string firstSourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "ObserverFirst");
            string secondSourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "ObserverSecond");
            string firstPendingPath = CreateBmsFile(firstSourceDirectoryPath, "first.bms", "Observer First");
            string secondPendingPath = CreateBmsFile(secondSourceDirectoryPath, "second.bms", "Observer Second");
            ChartPackage firstPackage = CreatePendingSingleFilePackage(firstPendingPath);
            ChartPackage secondPackage = CreatePendingSingleFilePackage(secondPendingPath);

            // 未所持の対応譜面を一件ずつ持つ二つのパッケージから、二件の評価要求を実受付する。
            library.BmsCharts = [];
            SeedPendingPackages(library, songDbPath, firstPackage, secondPackage);

            library.SearchEstimatedInstallationDirectory([firstPackage, secondPackage]);
        }, observer);

        Assert.AreEqual(packageCount, observer.WorkItems.Count);
        Assert.AreEqual(expectedMaxActive, observer.MaxActive);
        CollectionAssert.AreEqual(
            Enumerable.Range(0, packageCount).ToArray(),
            observer.WorkItems.Select(item => item.OrderIndex).OrderBy(order => order).ToArray());
        Assert.IsTrue(observer.WorkItems.All(item => item.Source == PendingInstallEstimateBatchSource.ManualReestimate));
        Assert.IsTrue(observer.WorkItems.All(item => item.WorkItemDegree == expectedWorkItemDegree));
        Assert.IsTrue(observer.WorkItems.All(item => item.CandidateEvaluationDegree == 1));
        CollectionAssert.AreEquivalent(
            new[] { "first.bms", "second.bms" },
            observer.WorkItems.Select(item => item.DisplayName).ToArray());

        List<InstallEstimationProgressObservation> activeProgress =
            [.. observer.Progress.Where(progress => progress.IsActive)];
        Assert.IsTrue(activeProgress.Count > 0);
        Assert.IsTrue(activeProgress.All(progress =>
            progress.Source == InstallEstimationProgressSource.ManualReestimate
            && progress.TotalWorkCount == packageCount
            && progress.CompletedWorkCount >= 0
            && progress.CompletedWorkCount <= packageCount));
        CollectionAssert.AreEqual(
            Enumerable.Range(0, packageCount + 1).ToArray(),
            activeProgress.Select(progress => progress.CompletedWorkCount).Distinct().ToArray());
        InstallEstimationProgressObservation inactiveProgress = observer.Progress.Last();
        Assert.IsFalse(inactiveProgress.IsActive);
        Assert.AreEqual(InstallEstimationProgressSource.None, inactiveProgress.Source);
        Assert.AreEqual(0, inactiveProgress.TotalWorkCount);
        Assert.AreEqual(0, inactiveProgress.CompletedWorkCount);

        Assert.AreEqual(packageCount, observer.Attempts.Count);
        Assert.IsTrue(observer.Attempts.All(attempt =>
            attempt.Source == PendingInstallEstimateBatchSource.ManualReestimate
            && !string.IsNullOrWhiteSpace(attempt.DisplayName)));
        CollectionAssert.AreEqual(
            Enumerable.Range(0, packageCount).ToArray(),
            observer.Attempts.Select(attempt => attempt.OrderIndex).OrderBy(order => order).ToArray());
    }

    /// <summary>一括推定の観測先が失敗したとき、元例外をそのまま呼出し元へ伝え、正常終了に置き換えない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_ObserverFailureIsPropagated()
    {

        var observer = new ThrowingInstallEstimationExecutionObserver();
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
            WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
            {
                ChartPackage firstPackage = CreatePendingSingleFilePackage(
                    CreateBmsFile(Path.Combine(tempRootPath, "Pending", "FailureFirst"), "first.bms", "Failure First"));
                ChartPackage secondPackage = CreatePendingSingleFilePackage(
                    CreateBmsFile(Path.Combine(tempRootPath, "Pending", "FailureSecond"), "second.bms", "Failure Second"));
                library.BmsCharts = [];
                SeedPendingPackages(library, songDbPath, firstPackage, secondPackage);

                library.SearchEstimatedInstallationDirectory([firstPackage, secondPackage]);
            }, observer));
        Assert.AreSame(observer.Failure, failure);
    }

    /// <summary>単一譜面の相対リソースから入力元を除く導入先を選び、無関係な下位フォルダの走査警告を付けない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_SingleFileRelativeResourceSelectsExternalCandidateWithoutSourceScanWarning()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "RelativeSingleFile");
            string candidateDirectoryPath = Path.Combine(tempRootPath, "Installed", "RelativeCandidate");
            string sourceSoundDirectoryPath = Path.Combine(sourceDirectoryPath, "sound");
            string candidateSoundDirectoryPath = Path.Combine(candidateDirectoryPath, "sound");
            string unrelatedNestedDirectoryPath = Path.Combine(sourceDirectoryPath, "Unrelated", "Nested");
            Directory.CreateDirectory(sourceSoundDirectoryPath);
            Directory.CreateDirectory(candidateSoundDirectoryPath);
            Directory.CreateDirectory(unrelatedNestedDirectoryPath);
            string pendingPath = CreateBmsFileWithContents(
                sourceDirectoryPath,
                "pending.bms",
                "#PLAYER 1\r\n#TITLE Relative\r\n#ARTIST Test\r\n#WAVAA sound/00.wav\r\n#00111:AA\r\n");
            string candidatePath = CreateBmsFileWithContents(
                candidateDirectoryPath,
                "candidate.bms",
                "#PLAYER 1\r\n#TITLE Relative\r\n#ARTIST Test\r\n");
            File.WriteAllText(Path.Combine(sourceSoundDirectoryPath, "00.wav"), "source");
            File.WriteAllText(Path.Combine(candidateSoundDirectoryPath, "00.wav"), "candidate");
            File.WriteAllText(Path.Combine(unrelatedNestedDirectoryPath, "noise.bin"), "noise");
            ChartPackage pendingPackage = CreatePendingSingleFilePackage(pendingPath);
            library.BmsCharts = [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(candidatePath))];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(sourceDirectoryPath, ["pending.bms", Path.Combine("sound", "00.wav")]);
            cache.AddDir(candidateDirectoryPath, ["candidate.bms", Path.Combine("sound", "00.wav")]);
            SetLibraryResourceIndex(library, cache);

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            PackageChartEntry entry = GetOnlyEntry(pendingPackage);
            Assert.AreEqual(candidateDirectoryPath, entry.Chart.InstallDestination);
            Assert.AreNotEqual(sourceDirectoryPath, entry.Chart.InstallDestination);
            Assert.IsTrue(entry.ResourceSnapshot.AudioReferences.Single().IsPathAware);
            Assert.IsFalse(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.SourceSurfaceScanLimitExceeded));
        });
    }

    /// <summary>明示保持操作では非関連の二候補を未確定にし、候補の表示ペア・両候補・非関連理由を表示用警告へ残す。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_LowConfidenceLeavesInstallDestinationEmptyAndShowsRepresentativeMetadata()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageLowConfidence");
            string candidateADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string candidateBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string pendingFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Pending\r\n#ARTIST Test\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            CreateBmsFileWithContents(candidateADirectoryPath, "candidateA.bms", "#PLAYER 1\r\n#TITLE Candidate A\r\n#ARTIST Artist A\r\n");
            CreateBmsFileWithContents(candidateBDirectoryPath, "candidateB.bms", "#PLAYER 1\r\n#TITLE Candidate B\r\n#ARTIST Artist B\r\n");
            File.WriteAllText(Path.Combine(candidateADirectoryPath, "sound.wav"), "a");
            File.WriteAllText(Path.Combine(candidateBDirectoryPath, "sound.wav"), "b");

            ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
            pendingPackage.path = pendingFilePath;
            pendingPackage.delete_parent = true;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateADirectoryPath, "candidateA.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateBDirectoryPath, "candidateB.bms")))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateADirectoryPath, candidateBDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage, InstallEstimationCandidatePolicy.KeepUnrelated);

            PackageChartEntry pendingEntry = GetOnlyEntry(pendingPackage);
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestination));
            Assert.AreEqual("Candidate A", pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Artist A", pendingEntry.Chart.InstallDestinationArtist);
            CollectionAssert.AreEquivalent(new[] { candidateADirectoryPath, candidateBDirectoryPath }, pendingEntry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationUnrelated));
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingEntry), string.Format(BeMusicSeeker.Properties.Resources.Warning_InstallEstimationUnrelated, candidateADirectoryPath));
            StringAssert.Contains(ChartWarningTestHelpers.BuildDigestText(pendingEntry), BeMusicSeeker.Properties.Resources.WarningDigest_InstallEstimationUnrelated);
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingEntry), candidateADirectoryPath);
        });
    }

    /// <summary>BmsonのStrong不成立の二候補も自動確定せず、同じentryへ代表メタデータと不一致候補を反映する。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_AdapterlessBmsonLowConfidenceStaysOnChartEntry()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageBmsonLowConfidence");
            string candidateADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string candidateBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string pendingBmsonPath = CreateBmsonFile(sourceDirectoryPath, "pending.bmson", "Pending Bmson", "Pending Artist");
            CreateBmsFileWithContents(candidateADirectoryPath, "candidateA.bms", "#PLAYER 1\r\n#TITLE Candidate A\r\n#ARTIST Artist A\r\n");
            CreateBmsFileWithContents(candidateBDirectoryPath, "candidateB.bms", "#PLAYER 1\r\n#TITLE Candidate B\r\n#ARTIST Artist B\r\n");
            File.WriteAllText(Path.Combine(candidateADirectoryPath, "sound.wav"), "a");
            File.WriteAllText(Path.Combine(candidateBDirectoryPath, "sound.wav"), "b");

            var entry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(pendingBmsonPath)));
            var pendingPackage = ChartPackage.FromChartEntries([entry]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateADirectoryPath, "candidateA.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateBDirectoryPath, "candidateB.bms")))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateADirectoryPath, candidateBDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            Assert.IsTrue(string.IsNullOrWhiteSpace(entry.Chart.InstallDestination));
            Assert.AreEqual("Candidate A", entry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Artist A", entry.Chart.InstallDestinationArtist);
            CollectionAssert.AreEquivalent(new[] { candidateADirectoryPath, candidateBDirectoryPath }, entry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));

        });
    }

    /// <summary>複数Bmsonの一括推定でも、Strong不成立の対象に二候補と不一致警告を残し、先頭候補へ確定しない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_BatchAdapterlessBmsonLowConfidenceStaysOnChartEntry()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string firstSourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageBmsonBatchLowConfidence");
            string secondSourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageBmsonBatchOther");
            string candidateADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string candidateBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string firstPendingBmsonPath = CreateBmsonFile(firstSourceDirectoryPath, "pending.bmson", "Pending Bmson", "Pending Artist");
            string secondPendingBmsonPath = CreateBmsonFile(secondSourceDirectoryPath, "other.bmson", "Other Bmson", "Other Artist");
            CreateBmsFileWithContents(candidateADirectoryPath, "candidateA.bms", "#PLAYER 1\r\n#TITLE Candidate A\r\n#ARTIST Artist A\r\n");
            CreateBmsFileWithContents(candidateBDirectoryPath, "candidateB.bms", "#PLAYER 1\r\n#TITLE Candidate B\r\n#ARTIST Artist B\r\n");
            File.WriteAllText(Path.Combine(candidateADirectoryPath, "sound.wav"), "a");
            File.WriteAllText(Path.Combine(candidateBDirectoryPath, "sound.wav"), "b");

            var firstEntry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(firstPendingBmsonPath)));
            var firstPackage = ChartPackage.FromChartEntries([firstEntry]);
            firstPackage.path = firstSourceDirectoryPath;
            firstPackage.delete_parent = false;
            var secondEntry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(secondPendingBmsonPath)));
            var secondPackage = ChartPackage.FromChartEntries([secondEntry]);
            secondPackage.path = secondSourceDirectoryPath;
            secondPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateADirectoryPath, "candidateA.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateBDirectoryPath, "candidateB.bms")))
            ];
            SeedPendingPackages(library, songDbPath, firstPackage, secondPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(firstSourceDirectoryPath, secondSourceDirectoryPath, candidateADirectoryPath, candidateBDirectoryPath));

            library.SearchEstimatedInstallationDirectory([firstPackage, secondPackage]);

            Assert.IsTrue(string.IsNullOrWhiteSpace(firstEntry.Chart.InstallDestination));
            Assert.AreEqual("Candidate A", firstEntry.Chart.InstallDestinationTitle);
            CollectionAssert.AreEquivalent(new[] { candidateADirectoryPath, candidateBDirectoryPath }, firstEntry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(firstEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));
        });
    }

    /// <summary>混在パッケージの所持先を解決できないと、未所持entryの一般推定へ迂回せず専用の保留理由と警告を付ける。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MixedPackageUnresolvedInstalledDestination_DefersWithoutFallbackEstimation()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMixedUnresolved");
            string installedADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string installedBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string pendingInstalledAPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Installed A\r\n#ARTIST Test\r\n");
            string pendingInstalledBPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Installed B\r\n#ARTIST Test\r\n");
            string pendingMissingPath = CreateBmsFileWithContents(sourceDirectoryPath, "missing.bms", "#PLAYER 1\r\n#TITLE Missing\r\n#ARTIST Test\r\n#WAVAA missing.wav\r\n#00111:AA\r\n");
            string installedAPath = CreateBmsFileWithContents(installedADirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Installed A\r\n#ARTIST Test\r\n");
            string installedBPath = CreateBmsFileWithContents(installedBDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Installed B\r\n#ARTIST Test\r\n");

            ChartFile pendingInstalledA = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledAPath));
            ChartFile pendingInstalledB = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledBPath));
            ChartFile pendingMissing = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingMissingPath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingInstalledA, pendingInstalledB, pendingMissing]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedAPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBPath))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            Assert.AreEqual(PendingEstimateDeferredReason.InstalledDestinationResolveFailed, pendingPackage.DeferredEstimateReason);
            Assert.IsTrue(GetEntryByFileName(pendingPackage, "installedA.bms").Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled));
            Assert.IsTrue(GetEntryByFileName(pendingPackage, "installedB.bms").Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.AlreadyInstalled));
            PackageChartEntry pendingMissingEntry = GetEntryByFileName(pendingPackage, "missing.bms");
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingMissingEntry.Chart.InstallDestination));
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingMissingEntry.Chart.InstallDestinationTitle));
            Assert.AreEqual(0, pendingMissingEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingMissingEntry));
            Assert.IsTrue(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationResolveFailed));
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingMissingEntry), BeMusicSeeker.Properties.Resources.Warning_InstalledDestinationResolveFailed);
        });
    }

    /// <summary>正常4件と親参照1件の80%で候補と代表情報まで到達し、自動確定だけを止めます。警告を保った明示候補選択も確認します。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_ParentResourcePath_KeepsCandidateAndBlocksAutomaticDestination()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageUnsupportedResourcePath");
            string candidateDirectoryPath = Path.Combine(tempRootPath, "Installed", "Candidate");
            string pendingFilePath = CreateBmsFileWithContents(
                sourceDirectoryPath,
                "unsupported.bms",
                "#PLAYER 1\r\n"
                + "#TITLE Unsupported Resource Path\r\n"
                + "#ARTIST Test\r\n"
                + "#WAVAA ..\\Base\\sound.wav\r\n"
                + "#WAV01 one.wav\r\n#WAV02 two.wav\r\n#WAV03 three.wav\r\n#WAV04 four.wav\r\n"
                + "#00111:AA01020304\r\n");
            string candidateFilePath = CreateBmsFileWithContents(candidateDirectoryPath, "candidate.bms", "#PLAYER 1\r\n#TITLE Unsupported Resource Path\r\n#ARTIST Test\r\n");
            foreach (string name in new[] { "one", "two", "three", "four" }) { File.WriteAllText(Path.Combine(candidateDirectoryPath, name + ".ogg"), "audio"); }
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath))]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;

            library.BmsCharts = [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(candidateFilePath))];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            Assert.AreEqual(PendingEstimateDeferredReason.None, pendingPackage.DeferredEstimateReason);
            PackageChartEntry pendingEntry = GetEntryByFileName(pendingPackage, "unsupported.bms");
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestination));
            CollectionAssert.AreEqual(new[] { candidateDirectoryPath }, pendingEntry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsFalse(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestinationTitle));
            Assert.AreEqual(80, pendingEntry.Chart.WAVHealth);
            Assert.IsFalse(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath));
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingEntry), BeMusicSeeker.Properties.Resources.Warning_UnsupportedResourcePath);
            Assert.IsTrue(library.SetPendingInstallDestination(pendingEntry, candidateDirectoryPath, false, new LibraryOperationNotices()));
            Assert.AreEqual(candidateDirectoryPath, pendingEntry.Chart.InstallDestination);
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath));
        });
    }

    /// <summary>現在ディレクトリ付き参照を正規化して候補を選びます。拡張子だけ・未知BMPの使用参照は対象外とし、通常音声だけで自動確定できることを確認します。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SearchEstimatedInstallationDirectory_CurrentDirectoryResourcePath_NormalizesAndEstimates(bool usesEmptyKey)
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageCurrentDirectoryResourcePath");
            string candidateDirectoryPath = Path.Combine(tempRootPath, "Installed", "Candidate");
            string pendingFilePath = CreateBmsFileWithContents(
                sourceDirectoryPath,
                "current-dir.bms",
                "#PLAYER 1\r\n"
                + "#TITLE Current Directory Resource Path\r\n"
                + "#ARTIST Test\r\n"
                + "#WAVAA .\\sound.wav\r\n"
                + "#WAVAB .wav\r\n#WAVAC .ogg\r\n#BMPAA .png\r\n#BMPAB mystery.xyz\r\n#00104:AB\r\n"
                + (usesEmptyKey ? "#00101:ABAC\r\n#00104:AA\r\n" : "")
                + "#00111:AA\r\n");
            string candidateFilePath = CreateBmsFileWithContents(candidateDirectoryPath, "candidate.bms", "#PLAYER 1\r\n#TITLE Current Directory Resource Path\r\n#ARTIST Test\r\n");
            File.WriteAllText(Path.Combine(candidateDirectoryPath, "sound.wav"), "audio");
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath))]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;

            library.BmsCharts = [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(candidateFilePath))];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            Assert.AreEqual(PendingEstimateDeferredReason.None, pendingPackage.DeferredEstimateReason);
            PackageChartEntry pendingEntry = GetEntryByFileName(pendingPackage, "current-dir.bms");
            Assert.AreEqual(candidateDirectoryPath, pendingEntry.Chart.InstallDestination);
            Assert.IsFalse(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.UnsupportedResourcePath));
        });
    }

    /// <summary>混在パッケージでは所持ハッシュの候補順だけで確定せず、未所持譜面の最終評価に合う導入先を選ぶ。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MixedPackageMultipleCandidates_UsesFinalEvaluationWinner()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMixedWinner");
            string installedADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string installedBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string pendingInstalledAPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Installed A\r\n#ARTIST Test\r\n");
            string pendingInstalledBPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Installed B\r\n#ARTIST Test\r\n");
            string pendingMissingPath = CreateBmsFileWithContents(sourceDirectoryPath, "missing.bms", "#PLAYER 1\r\n#TITLE Installed B\r\n#ARTIST Test\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            string installedAPath = CreateBmsFileWithContents(installedADirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Installed A\r\n#ARTIST Test\r\n");
            string installedBPath = CreateBmsFileWithContents(installedBDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Installed B\r\n#ARTIST Test\r\n");
            File.WriteAllText(Path.Combine(installedBDirectoryPath, "sound.wav"), "b");

            ChartFile pendingInstalledA = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledAPath));
            ChartFile pendingInstalledB = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledBPath));
            ChartFile pendingMissing = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingMissingPath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingInstalledA, pendingInstalledB, pendingMissing]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedAPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBPath))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, installedADirectoryPath, installedBDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            Assert.AreEqual(PendingEstimateDeferredReason.None, pendingPackage.DeferredEstimateReason);
            PackageChartEntry pendingMissingEntry = GetEntryByFileName(pendingPackage, "missing.bms");
            Assert.AreEqual(installedBDirectoryPath, pendingMissingEntry.Chart.InstallDestination);
            Assert.AreEqual(0, pendingMissingEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationAmbiguous));
            Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationResolveFailed));
        });
    }

    /// <summary>混在パッケージの実在ペアと資源評価が同等なら、BMSとBmsonを通したディレクトリ固有ハッシュ数で一意の候補を選ぶ。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MixedPackageEquivalentCandidates_UsesDirectoryUniquePrimaryHashCount()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMixedCountTieBreak");
            string installedADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string installedBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string pendingInstalledAPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Song\r\n#ARTIST Test\r\n#GENRE A\r\n");
            string pendingInstalledBPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Song\r\n#ARTIST Test\r\n#GENRE B\r\n");
            string pendingMissingPath = CreateBmsFileWithContents(sourceDirectoryPath, "missing.bms", "#PLAYER 1\r\n#TITLE Song\r\n#ARTIST Test\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            string installedAPath = CreateBmsFileWithContents(installedADirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Song\r\n#ARTIST Test\r\n#GENRE A\r\n");
            string installedBPath = CreateBmsFileWithContents(installedBDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Song\r\n#ARTIST Test\r\n#GENRE B\r\n");
            // 追加bmsonは基本情報を持たせず、両候補の支持数を同等にして一意ハッシュ数だけの差を作ります。
            string extraABmsonPath = CreateBmsonFile(installedADirectoryPath, "extraA.bmson", "", "");
            File.WriteAllText(Path.Combine(installedADirectoryPath, "sound.wav"), "a");
            File.WriteAllText(Path.Combine(installedBDirectoryPath, "sound.wav"), "b");

            ChartFile pendingInstalledA = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledAPath));
            ChartFile pendingInstalledB = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledBPath));
            ChartFile pendingMissing = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingMissingPath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingInstalledA, pendingInstalledB, pendingMissing]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedAPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBPath))
            ];
            library.BmsonCharts =
            [
                ChartTestValues.ReadBmson(extraABmsonPath)
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, installedADirectoryPath, installedBDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            Assert.AreEqual(PendingEstimateDeferredReason.None, pendingPackage.DeferredEstimateReason);
            PackageChartEntry pendingMissingEntry = GetEntryByFileName(pendingPackage, "missing.bms");
            Assert.AreEqual(installedADirectoryPath, pendingMissingEntry.Chart.InstallDestination);
            Assert.AreEqual(0, pendingMissingEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingMissingEntry));
            Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationAmbiguous));
            Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationAutoAppliedAmbiguous));
        });
    }

    /// <summary>混在パッケージの複数有力候補を未確定で残し、通常の推定曖昧ではなく所持先曖昧の警告と両パスを示す。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MixedPackageMultipleViableCandidates_ShowsInstalledDestinationAmbiguousWarning()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMixedAmbiguous");
            string installedADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string installedBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string pendingInstalledAPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Target Song (A)\r\n#ARTIST Test\r\n");
            string pendingInstalledBPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Target Song (B)\r\n#ARTIST Test\r\n");
            string pendingMissingPath = CreateBmsFileWithContents(sourceDirectoryPath, "missing.bms", "#PLAYER 1\r\n#TITLE Target Song (Missing)\r\n#ARTIST Test\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            string installedAPath = CreateBmsFileWithContents(installedADirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Target Song (A)\r\n#ARTIST Test\r\n");
            string installedBPath = CreateBmsFileWithContents(installedBDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Target Song (B)\r\n#ARTIST Test\r\n");
            File.WriteAllText(Path.Combine(installedADirectoryPath, "sound.wav"), "a");
            File.WriteAllText(Path.Combine(installedBDirectoryPath, "sound.wav"), "b");

            ChartFile pendingInstalledA = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledAPath));
            ChartFile pendingInstalledB = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledBPath));
            ChartFile pendingMissing = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingMissingPath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingInstalledA, pendingInstalledB, pendingMissing]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedAPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBPath))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, installedADirectoryPath, installedBDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            Assert.AreEqual(PendingEstimateDeferredReason.None, pendingPackage.DeferredEstimateReason);
            PackageChartEntry pendingMissingEntry = GetEntryByFileName(pendingPackage, "missing.bms");
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingMissingEntry.Chart.InstallDestination));
            CollectionAssert.AreEquivalent(new[] { installedADirectoryPath, installedBDirectoryPath }, pendingMissingEntry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingMissingEntry));
            Assert.IsTrue(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationAmbiguous));
            Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAmbiguous));
            StringAssert.Contains(ChartWarningTestHelpers.BuildDigestText(pendingMissingEntry), BeMusicSeeker.Properties.Resources.WarningDigest_InstalledDestinationAmbiguous);
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingMissingEntry), BeMusicSeeker.Properties.Resources.Warning_InstalledDestinationAmbiguous.Split('\n')[0]);
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingMissingEntry), installedADirectoryPath);
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingMissingEntry), installedBDirectoryPath);
        });
    }

    /// <summary>強いメタデータ一致と自動適用設定がある混在パッケージは先頭候補へ確定しても、全候補と自動適用の曖昧警告を保持する。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MixedPackageStrongMetadataWithSetting_AutoAppliesFirstCandidateAndKeepsAutoAppliedWarning()
    {

        WithAutoApplyAmbiguousInstallDestination(true, delegate
        {
            WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
            {
                string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMixedAutoApplyStrong");
                string installedADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
                string installedBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
                string installedAContents = "#PLAYER 1\r\n#TITLE Target Song\r\n#ARTIST Artist\r\n#GENRE A\r\n";
                string installedBContents = "#PLAYER 1\r\n#TITLE Target Song\r\n#ARTIST Artist\r\n#GENRE B\r\n";
                string pendingInstalledAPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedA.bms", installedAContents);
                string pendingInstalledBPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedB.bms", installedBContents);
                string pendingMissingPath = CreateBmsFileWithContents(sourceDirectoryPath, "missing.bms", "#PLAYER 1\r\n#TITLE Target Song (Another)\r\n#ARTIST Artist / Diff\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
                string installedAPath = CreateBmsFileWithContents(installedADirectoryPath, "installedA.bms", installedAContents);
                string installedBPath = CreateBmsFileWithContents(installedBDirectoryPath, "installedB.bms", installedBContents);
                File.WriteAllText(Path.Combine(installedADirectoryPath, "sound.wav"), "a");
                File.WriteAllText(Path.Combine(installedBDirectoryPath, "sound.wav"), "b");

                ChartFile pendingInstalledA = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledAPath));
                ChartFile pendingInstalledB = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledBPath));
                ChartFile pendingMissing = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingMissingPath));
                ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingInstalledA, pendingInstalledB, pendingMissing]);
                pendingPackage.path = sourceDirectoryPath;
                pendingPackage.delete_parent = false;
                library.BmsCharts =
                [
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedAPath)),
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBPath))
                ];
                SeedPendingPackages(library, songDbPath, pendingPackage);
                SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, installedADirectoryPath, installedBDirectoryPath));

                library.SearchEstimatedInstallationDirectory(pendingPackage);

                PackageChartEntry pendingMissingEntry = GetEntryByFileName(pendingPackage, "missing.bms");
                Assert.AreEqual(installedADirectoryPath, pendingMissingEntry.Chart.InstallDestination);
                Assert.AreEqual("Target Song", pendingMissingEntry.Chart.InstallDestinationTitle);
                Assert.AreEqual("Artist", pendingMissingEntry.Chart.InstallDestinationArtist);
                CollectionAssert.AreEqual(new[] { installedADirectoryPath, installedBDirectoryPath }, pendingMissingEntry.Chart.InstallDestinationSuggestions.ToArray());
                Assert.IsTrue(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingMissingEntry));
                Assert.IsTrue(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationAutoAppliedAmbiguous));
                Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationAmbiguous));
                Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAmbiguous));
                StringAssert.Contains(ChartWarningTestHelpers.BuildDigestText(pendingMissingEntry), BeMusicSeeker.Properties.Resources.WarningDigest_InstalledDestinationAutoAppliedAmbiguous);
                StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingMissingEntry), BeMusicSeeker.Properties.Resources.Warning_InstalledDestinationAutoAppliedAmbiguous.Split('\n')[0]);
                StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingMissingEntry), installedADirectoryPath);
                StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingMissingEntry), installedBDirectoryPath);
            });
        });
    }

    /// <summary>自動適用設定が無効なら、強いメタデータ一致があっても混在パッケージを確定せず両候補と所持先曖昧警告を残す。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MixedPackageStrongMetadataWithSettingOff_LeavesInstallDestinationEmpty()
    {

        WithAutoApplyAmbiguousInstallDestination(false, delegate
        {
            WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
            {
                string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMixedAutoApplyStrongOff");
                string installedADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
                string installedBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
                string installedAContents = "#PLAYER 1\r\n#TITLE Target Song\r\n#ARTIST Artist\r\n#GENRE A\r\n";
                string installedBContents = "#PLAYER 1\r\n#TITLE Target Song\r\n#ARTIST Artist\r\n#GENRE B\r\n";
                string pendingInstalledAPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedA.bms", installedAContents);
                string pendingInstalledBPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedB.bms", installedBContents);
                string pendingMissingPath = CreateBmsFileWithContents(sourceDirectoryPath, "missing.bms", "#PLAYER 1\r\n#TITLE Target Song (Another)\r\n#ARTIST Artist / Diff\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
                string installedAPath = CreateBmsFileWithContents(installedADirectoryPath, "installedA.bms", installedAContents);
                string installedBPath = CreateBmsFileWithContents(installedBDirectoryPath, "installedB.bms", installedBContents);
                File.WriteAllText(Path.Combine(installedADirectoryPath, "sound.wav"), "a");
                File.WriteAllText(Path.Combine(installedBDirectoryPath, "sound.wav"), "b");

                ChartFile pendingInstalledA = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledAPath));
                ChartFile pendingInstalledB = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledBPath));
                ChartFile pendingMissing = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingMissingPath));
                ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingInstalledA, pendingInstalledB, pendingMissing]);
                pendingPackage.path = sourceDirectoryPath;
                pendingPackage.delete_parent = false;
                library.BmsCharts =
                [
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedAPath)),
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBPath))
                ];
                SeedPendingPackages(library, songDbPath, pendingPackage);
                SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, installedADirectoryPath, installedBDirectoryPath));

                library.SearchEstimatedInstallationDirectory(pendingPackage);

                PackageChartEntry pendingMissingEntry = GetEntryByFileName(pendingPackage, "missing.bms");
                Assert.IsTrue(string.IsNullOrWhiteSpace(pendingMissingEntry.Chart.InstallDestination));
                Assert.AreEqual("Target Song", pendingMissingEntry.Chart.InstallDestinationTitle);
                Assert.AreEqual("Artist", pendingMissingEntry.Chart.InstallDestinationArtist);
                CollectionAssert.AreEqual(new[] { installedADirectoryPath, installedBDirectoryPath }, pendingMissingEntry.Chart.InstallDestinationSuggestions.ToArray());
                Assert.IsTrue(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingMissingEntry));
                Assert.IsTrue(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationAmbiguous));
                Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationAutoAppliedAmbiguous));
                Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAmbiguous));
            });
        });
    }

    /// <summary>自動適用設定が有効でもStrong不成立の混在パッケージは未確定にし、不一致警告を残して自動適用済みとしない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MixedPackageWeakMetadataWithSetting_LeavesInstallDestinationEmpty()
    {

        WithAutoApplyAmbiguousInstallDestination(true, delegate
        {
            WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
            {
                string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMixedAutoApplyWeak");
                string installedADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
                string installedBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
                string pendingInstalledAPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Installed A\r\n#ARTIST Test\r\n");
                string pendingInstalledBPath = CreateBmsFileWithContents(sourceDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Installed B\r\n#ARTIST Test\r\n");
                string pendingMissingPath = CreateBmsFileWithContents(sourceDirectoryPath, "missing.bms", "#PLAYER 1\r\n#TITLE Missing\r\n#ARTIST Test\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
                string installedAPath = CreateBmsFileWithContents(installedADirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Installed A\r\n#ARTIST Test\r\n");
                string installedBPath = CreateBmsFileWithContents(installedBDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Installed B\r\n#ARTIST Test\r\n");
                File.WriteAllText(Path.Combine(installedADirectoryPath, "sound.wav"), "a");
                File.WriteAllText(Path.Combine(installedBDirectoryPath, "sound.wav"), "b");

                ChartFile pendingInstalledA = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledAPath));
                ChartFile pendingInstalledB = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingInstalledBPath));
                ChartFile pendingMissing = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingMissingPath));
                ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingInstalledA, pendingInstalledB, pendingMissing]);
                pendingPackage.path = sourceDirectoryPath;
                pendingPackage.delete_parent = false;
                library.BmsCharts =
                [
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedAPath)),
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBPath))
                ];
                SeedPendingPackages(library, songDbPath, pendingPackage);
                SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, installedADirectoryPath, installedBDirectoryPath));

                library.SearchEstimatedInstallationDirectory(pendingPackage);

                PackageChartEntry pendingMissingEntry = GetEntryByFileName(pendingPackage, "missing.bms");
                Assert.IsTrue(string.IsNullOrWhiteSpace(pendingMissingEntry.Chart.InstallDestination));
                CollectionAssert.AreEquivalent(new[] { installedADirectoryPath, installedBDirectoryPath }, pendingMissingEntry.Chart.InstallDestinationSuggestions.ToArray());
                Assert.IsTrue(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingMissingEntry));
                Assert.IsTrue(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));
                Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstalledDestinationAutoAppliedAmbiguous));
                Assert.IsFalse(pendingMissingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAmbiguous));
            });
        });
    }

    /// <summary>リソース同順位からStrong候補を適用し、所持現在値の変更後はキャッシュの失効で照合とMIX切断表示を同時に更新する。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MetadataTieBreakSelectsMatchingCandidate()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMetadataTieBreak");
            string candidateADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string candidateBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string pendingFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Target Song (Another)\r\n#ARTIST Artist / Diff\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            CreateBmsFileWithContents(candidateADirectoryPath, "candidateA1.bms", "#PLAYER 1\r\n#TITLE Another Song\r\n#ARTIST Someone\r\n");
            CreateBmsFileWithContents(candidateADirectoryPath, "candidateA2.bms", "#PLAYER 1\r\n#TITLE Another Song [7K]\r\n#ARTIST Someone\r\n");
            CreateBmsFileWithContents(candidateBDirectoryPath, "candidateB1.bms", "#PLAYER 1\r\n#TITLE Target Song\r\n#ARTIST Artist\r\n");
            CreateBmsFileWithContents(candidateBDirectoryPath, "candidateB2.bms", "#PLAYER 1\r\n#TITLE Target Song (Hyper)\r\n#ARTIST Artist / obj: diff\r\n");
            File.WriteAllText(Path.Combine(candidateADirectoryPath, "sound.wav"), "a");
            File.WriteAllText(Path.Combine(candidateBDirectoryPath, "sound.wav"), "b");

            ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
            pendingPackage.path = pendingFilePath;
            pendingPackage.delete_parent = true;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateADirectoryPath, "candidateA1.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateADirectoryPath, "candidateA2.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateBDirectoryPath, "candidateB1.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateBDirectoryPath, "candidateB2.bms")))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateADirectoryPath, candidateBDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            PackageChartEntry pendingEntry = GetOnlyEntry(pendingPackage);
            Assert.AreEqual(candidateBDirectoryPath, pendingEntry.Chart.InstallDestination);
            Assert.AreEqual("Target Song", pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Artist", pendingEntry.Chart.InstallDestinationArtist);
            Assert.IsFalse(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));
            Assert.AreEqual(0, pendingEntry.Chart.InstallDestinationSuggestions.Count);

            // 同じ実パスの所持現在値を変更し、既存キャッシュの失効でStrongと表示が同時に更新されることを確認します。
            library.RemoveInstallDestination([pendingEntry], pendingPackage);
            library.BmsCharts = [.. library.BmsCharts.Select(chart => chart with { RawTitle = "Ark (remix/5keys)", Artist = string.Empty, RawArtist = string.Empty })];
            library.SearchEstimatedInstallationDirectory(pendingPackage);
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestination));
            Assert.AreEqual(string.Empty, pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual(string.Empty, pendingEntry.Chart.InstallDestinationArtist);
            Assert.AreEqual(0, pendingEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(pendingEntry.Chart.Warnings.Any(warning => warning.Category == ChartWarningCategory.InstallEstimation));

        });
    }

    /// <summary>通常推定の強いメタデータ一致を自動適用する設定では先頭候補を選びつつ、曖昧警告と全候補を維持する。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_AmbiguousStrongMetadataWithSetting_AppliesDestinationAndKeepsWarning()
    {

        WithAutoApplyAmbiguousInstallDestination(true, delegate
        {
            WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
            {
                string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageAmbiguousStrongMetadata");
                string candidateADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
                string candidateBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
                string pendingFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Target Song (Another)\r\n#ARTIST Artist / Diff\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
                CreateBmsFileWithContents(candidateADirectoryPath, "candidateA.bms", "#PLAYER 1\r\n#TITLE Target Song\r\n#ARTIST Artist\r\n");
                CreateBmsFileWithContents(candidateBDirectoryPath, "candidateB.bms", "#PLAYER 1\r\n#TITLE Target Song\r\n#ARTIST Artist\r\n");
                File.WriteAllText(Path.Combine(candidateADirectoryPath, "sound.wav"), "a");
                File.WriteAllText(Path.Combine(candidateBDirectoryPath, "sound.wav"), "b");

                ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
                ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
                pendingPackage.path = pendingFilePath;
                pendingPackage.delete_parent = true;
                library.BmsCharts =
                [
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateADirectoryPath, "candidateA.bms"))),
                    BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateBDirectoryPath, "candidateB.bms")))
                ];
                SeedPendingPackages(library, songDbPath, pendingPackage);
                SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateADirectoryPath, candidateBDirectoryPath));

                library.SearchEstimatedInstallationDirectory(pendingPackage);

                PackageChartEntry pendingEntry = GetOnlyEntry(pendingPackage);
                Assert.AreEqual(candidateADirectoryPath, pendingEntry.Chart.InstallDestination);
                Assert.AreEqual("Target Song", pendingEntry.Chart.InstallDestinationTitle);
                Assert.AreEqual("Artist", pendingEntry.Chart.InstallDestinationArtist);
                Assert.IsTrue(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));
                CollectionAssert.AreEqual(new[] { candidateADirectoryPath, candidateBDirectoryPath }, pendingEntry.Chart.InstallDestinationSuggestions.ToArray());
                Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAmbiguous));
                StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingEntry), candidateADirectoryPath);
                StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingEntry), candidateBDirectoryPath);
            });
        });
    }

    /// <summary>リソースの単一候補でも別題・別作者または片側空作者なら確定せず、空作者の候補もTITLEを表示して不一致専用警告を渡す。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SearchEstimatedInstallationDirectory_MetadataMismatchLeavesInstallDestinationEmptyAndShowsSingleSuggestion(bool emptyArtist)
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMetadataMismatch");
            string candidateDirectoryPath = Path.Combine(tempRootPath, "Installed", "OnlyCandidate");
            string pendingFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Target Song\r\n#ARTIST Base Artist obj: Diff\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            CreateBmsFileWithContents(candidateDirectoryPath, "candidate.bms", emptyArtist ? "#TITLE Target Song\r\n#ARTIST OBJ: Diff\r\n" : "#PLAYER 1\r\n#TITLE Completely Different\r\n#ARTIST Another Artist\r\n");
            File.WriteAllText(Path.Combine(candidateDirectoryPath, "sound.wav"), "dst");

            ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
            pendingPackage.path = pendingFilePath;
            pendingPackage.delete_parent = true;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateDirectoryPath, "candidate.bms")))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            PackageChartEntry pendingEntry = GetOnlyEntry(pendingPackage);
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestination));
            Assert.AreEqual(emptyArtist ? "Target Song" : "Completely Different", pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual(emptyArtist ? string.Empty : "Another Artist", pendingEntry.Chart.InstallDestinationArtist);
            CollectionAssert.AreEqual(new[] { candidateDirectoryPath }, pendingEntry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingEntry), string.Format(BeMusicSeeker.Properties.Resources.Warning_InstallEstimationMetadataMismatch, candidateDirectoryPath));
            StringAssert.Contains(ChartWarningTestHelpers.BuildDigestText(pendingEntry), BeMusicSeeker.Properties.Resources.WarningDigest_InstallEstimationMetadataMismatch);
        });
    }

    /// <summary>候補が一件もないと、空の導入先・代表情報・候補一覧を保ち、曖昧さや不一致の警告を誤って付けない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_HighConfidenceWithoutCandidate_DoesNotSetLowConfidenceState()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageNoCandidate");
            string pendingFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Pending\r\n#ARTIST Test\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");

            ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
            pendingPackage.path = pendingFilePath;
            pendingPackage.delete_parent = true;
            library.BmsCharts = [];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            PackageChartEntry pendingEntry = GetOnlyEntry(pendingPackage);
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestination));
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestinationTitle));
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestinationArtist));
            Assert.AreEqual(0, pendingEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));
            Assert.IsFalse(pendingEntry.Chart.Warnings.Any(warning => warning.Category == ChartWarningCategory.InstallEstimation));
            Assert.AreEqual(0, pendingEntry.Chart.WAVHealth);
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        });
    }

    /// <summary>所持ハッシュで結合先が解決したBMSパッケージでは、全entryの導入先と代表タイトル・作者を揃える。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_ResolvedPathUpdatesRepresentativeMetadata()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMergeResolved");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "PackageMergeResolved");
            string pendingFileAPath = CreateBmsFileWithContents(sourceDirectoryPath, "pendingA.bms", "#PLAYER 1\r\n#TITLE Installed Title\r\n#ARTIST Installed Artist\r\n");
            string pendingFileBPath = CreateBmsFileWithContents(sourceDirectoryPath, "pendingB.bms", "#PLAYER 1\r\n#TITLE Installed Title\r\n#ARTIST Installed Artist\r\n");
            string installedFileAPath = CreateBmsFileWithContents(destinationDirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Installed Title\r\n#ARTIST Installed Artist\r\n");
            string installedFileBPath = CreateBmsFileWithContents(destinationDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Installed Title\r\n#ARTIST Installed Artist\r\n");

            string minorityPath = CreateBmsFileWithContents(destinationDirectoryPath, "a.bms", "#TITLE Minority\r\n#ARTIST Other\r\n");
            ChartFile pendingFileA = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFileAPath));
            ChartFile pendingFileB = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFileBPath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFileA, pendingFileB]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(minorityPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedFileAPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedFileBPath))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            foreach (PackageChartEntry pendingEntry in pendingPackage.ChartEntries)
            {
                Assert.AreEqual(destinationDirectoryPath, pendingEntry.Chart.InstallDestination);
                Assert.AreEqual("Installed Title", pendingEntry.Chart.InstallDestinationTitle);
                Assert.AreEqual("Installed Artist", pendingEntry.Chart.InstallDestinationArtist);
            }
        });
    }

    /// <summary>Bmsonの所持ハッシュから結合先を解決し、非空RawArtistに引きずられずArtistを正規化して代表表示へ渡す。空Artistも補完しない。</summary>
    /// <remarks>chart役割付きsubartistsを実解析し、対象と所持のRawArtistを異なる現在値へ替え、空作者行ではArtistを空にして、RawArtistを誤採用した一致・補完を検出する。実SQLiteと所持索引を接続し、falseは主作者、trueは空作者のStrongによる自動適用を確認する。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SearchEstimatedInstallationDirectory_ResolvesBmsonFromInstalledBmsonHash(bool emptyArtist)
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "BmsonMergeResolved");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "BmsonMergeResolved");
            string pendingBmsonPath = CreateBmsonFile(sourceDirectoryPath, "pending.bmson", "Installed Bmson", "Bmson Artist", "chart: Contributor");
            string installedBmsonPath = CreateBmsonFile(destinationDirectoryPath, "installed.bmson", "Installed Bmson", "Bmson Artist", "chart: Contributor");
            ChartFile pendingBmson = ChartTestValues.ReadBmson(pendingBmsonPath);
            ChartFile installedBmson = ChartTestValues.ReadBmson(installedBmsonPath);
            Assert.AreNotEqual(installedBmson.RawArtist, installedBmson.Artist);
            pendingBmson = pendingBmson with { RawArtist = "Pending Raw Artist", Artist = emptyArtist ? string.Empty : pendingBmson.Artist };
            installedBmson = installedBmson with { RawArtist = "Installed Raw Artist", Artist = emptyArtist ? string.Empty : installedBmson.Artist };
            var pendingBmsonEntry = PackageChartEntry.FromChart(pendingBmson);
            var pendingPackage = ChartPackage.FromChartEntries([pendingBmsonEntry]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts = [];
            library.BmsonCharts = [installedBmson];
            SeedPendingPackages(library, songDbPath, pendingPackage);

            File.WriteAllText(Path.Combine(destinationDirectoryPath, "sound.wav"), "audio");
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destinationDirectoryPath));
            library.SearchEstimatedInstallationDirectory(pendingPackage);

            PackageChartEntry entry = pendingPackage.ChartEntries.Single();
            Assert.AreEqual(destinationDirectoryPath, entry.Chart.InstallDestination);
            Assert.AreEqual("Installed Bmson", entry.Chart.InstallDestinationTitle);
            Assert.AreEqual(emptyArtist ? string.Empty : "Bmson Artist", entry.Chart.InstallDestinationArtist);
            Assert.IsFalse(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));

        });
    }

    /// <summary>所持Bmsonの修復推定は現在パスの自己一致を候補から外し、リソースを満たす別ディレクトリを選ぶ。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchCorrectInstallationDirectoryCharts_BmsonOwnedChartIgnoresCurrentInstalledIndexSelfMatch()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Installed", "BmsonWrong");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "BmsonCorrect");
            string sourceBmsonPath = CreateBmsonFile(sourceDirectoryPath, "source.bmson", "Repair Bmson", "Bmson Artist");
            string destinationBmsPath = CreateBmsFileWithContents(destinationDirectoryPath, "destination.bms", "#PLAYER 1\r\n#TITLE Repair Bmson\r\n#ARTIST Bmson Artist\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            Directory.CreateDirectory(destinationDirectoryPath);
            File.WriteAllText(Path.Combine(destinationDirectoryPath, "sound.wav"), "sound");
            ChartFile sourceSong = ChartTestValues.ReadBmson(sourceBmsonPath);
            library.BmsCharts = [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(destinationBmsPath))];
            library.BmsonCharts = [sourceSong];
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, destinationDirectoryPath));

            var entry = PackageChartEntry.FromChart((sourceSong));
            library.SearchCorrectInstallationDirectoryCharts([entry]);

            Assert.AreEqual(destinationDirectoryPath, entry.Chart.InstallDestination);

        });
    }

    /// <summary>BMSとBmsonが混在しても両種の所持ハッシュを用いて、同じ結合先を全entryへ反映する。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_ResolvesMixedBmsAndBmsonPackage()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "MixedMergeResolved");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "MixedMergeResolved");
            string pendingBmsPath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Mixed BMS\r\n#ARTIST Mixed Artist\r\n");
            string installedBmsPath = CreateBmsFileWithContents(destinationDirectoryPath, "installed.bms", "#PLAYER 1\r\n#TITLE Mixed BMS\r\n#ARTIST Mixed Artist\r\n");
            string pendingBmsonPath = CreateBmsonFile(sourceDirectoryPath, "pending.bmson", "Mixed Bmson", "Mixed Artist");
            string installedBmsonPath = CreateBmsonFile(destinationDirectoryPath, "installed.bmson", "Mixed Bmson", "Mixed Artist");
            ChartFile pendingBms = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingBmsPath));
            var pendingBmsonEntry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(pendingBmsonPath)));
            var pendingPackage = ChartPackage.FromChartEntries([PackageChartEntry.FromChart((pendingBms)), pendingBmsonEntry]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBmsPath))
            ];
            library.BmsonCharts =
            [
                ChartTestValues.ReadBmson(installedBmsonPath)
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);

            File.WriteAllText(Path.Combine(destinationDirectoryPath, "sound.wav"), "audio");
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destinationDirectoryPath));
            library.SearchEstimatedInstallationDirectory(pendingPackage);

            foreach (PackageChartEntry pendingEntry in pendingPackage.ChartEntries)
            {
                Assert.AreEqual(destinationDirectoryPath, pendingEntry.Chart.InstallDestination);
            }

        });
    }

    /// <summary>混在譜面の所持先が分割されている場合、最多候補がStrong偽なら、その候補を保持して未設定にし、Strong真の少数候補や別の資源候補へ逃がさない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MixedSplitInstalledDirectoriesUsesMostMatchingDirectory()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "MixedMergeSplit");
            string primaryDestinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "MixedMergePrimary");
            string secondaryDestinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "MixedMergeSecondary");
            string pendingBmsAPath = CreateBmsFileWithContents(sourceDirectoryPath, "pendingA.bms", "#PLAYER 1\r\n#TITLE Majority BMS A\r\n#ARTIST Mixed Artist\r\n");
            string pendingBmsBPath = CreateBmsFileWithContents(sourceDirectoryPath, "pendingB.bms", "#PLAYER 1\r\n#TITLE Majority BMS B\r\n#ARTIST Mixed Artist\r\n");
            string installedBmsAPath = CreateBmsFileWithContents(primaryDestinationDirectoryPath, "installedA.bms", "#PLAYER 1\r\n#TITLE Majority BMS A\r\n#ARTIST Mixed Artist\r\n");
            string installedBmsBPath = CreateBmsFileWithContents(primaryDestinationDirectoryPath, "installedB.bms", "#PLAYER 1\r\n#TITLE Majority BMS B\r\n#ARTIST Mixed Artist\r\n");
            string pendingBmsonPath = CreateBmsonFile(sourceDirectoryPath, "pending.bmson", "Minority Bmson", "Mixed Artist");
            string installedBmsonPath = CreateBmsonFile(secondaryDestinationDirectoryPath, "installed.bmson", "Minority Bmson", "Mixed Artist");
            ChartFile pendingBmsA = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingBmsAPath));
            ChartFile pendingBmsB = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingBmsBPath));
            var pendingBmsonEntry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(pendingBmsonPath)));
            var pendingPackage = ChartPackage.FromChartEntries([PackageChartEntry.FromChart((pendingBmsA)), PackageChartEntry.FromChart((pendingBmsB)), pendingBmsonEntry]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBmsAPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBmsBPath))
            ];
            library.BmsonCharts =
            [
                ChartTestValues.ReadBmson(installedBmsonPath)
            ];
            // 同一ハッシュの譜面自体を偽装せず、所持フォルダの別譜面で代表を変更する。
            library.BmsCharts = library.BmsCharts.Concat(Enumerable.Range(0, 3).Select(i => ReadChart(
                CreateBmsFileWithContents(primaryDestinationDirectoryPath, "extra" + i + ".bms", "#TITLE Unrelated\r\n#ARTIST Other\r\n#GENRE " + i + "\r\n")))).ToList();
            // 要求群の最頻ペアを少数側と揃える。既所持一致数は2対1のまま。
            pendingPackage.ReplaceChartEntries(pendingPackage.ChartEntries.Concat(Enumerable.Range(0, 3).Select(i => PackageChartEntry.FromChart(ReadChart(
                CreateBmsFileWithContents(sourceDirectoryPath, "missing" + i + ".bms", "#TITLE Minority Bmson\r\n#ARTIST Mixed Artist\r\n#WAV01 sound.wav\r\n#00101:01\r\n#00111:01\r\n#GENRE missing" + i + "\r\n"))))));
            string resourceDirectory = Path.Combine(tempRootPath, "Installed", "ResourceCandidate");
            library.BmsCharts = library.BmsCharts.Append(ReadChart(CreateBmsFileWithContents(resourceDirectory, "resource.bms", "#TITLE Minority Bmson\r\n#ARTIST Mixed Artist\r\n"))).ToList();
            File.WriteAllText(Path.Combine(resourceDirectory, "sound.wav"), "resource");
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(resourceDirectory));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            foreach (PackageChartEntry pendingEntry in pendingPackage.ChartEntries.Where(entry => Path.GetFileName(entry.Chart.Path).StartsWith("missing", StringComparison.Ordinal)))
            {
                Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestination));
                Assert.AreEqual("Majority BMS A", pendingEntry.Chart.InstallDestinationTitle);
                Assert.AreEqual("Mixed Artist", pendingEntry.Chart.InstallDestinationArtist);
                CollectionAssert.AreEqual(new[] { primaryDestinationDirectoryPath }, pendingEntry.Chart.InstallDestinationSuggestions.ToArray());
                Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));
            }

        });
    }

    /// <summary>混在譜面の所持ハッシュ数が同数なら、実リソースを満たす候補へ評価を進め、ハッシュだけの候補を選ばない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectory_MixedSplitTieFallsBackToResourceCandidate()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "MixedMergeTie");
            string resourceDestinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "ResourceWinner");
            string hashOnlyDestinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "HashOnlyTie");
            string pendingBmsPath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Tie BMS\r\n#ARTIST Mixed Artist\r\n#WAVAA sound.wav\r\n#00101:AA\r\n#00111:AA\r\n");
            string installedBmsPath = CreateBmsFileWithContents(resourceDestinationDirectoryPath, "installed.bms", "#PLAYER 1\r\n#TITLE Tie BMS\r\n#ARTIST Mixed Artist\r\n#WAVAA sound.wav\r\n#00101:AA\r\n#00111:AA\r\n");
            string pendingBmsonPath = CreateBmsonFile(sourceDirectoryPath, "pending.bmson", "Tie Bmson", "Mixed Artist");
            string installedBmsonPath = CreateBmsonFile(hashOnlyDestinationDirectoryPath, "installed.bmson", "Tie Bmson", "Mixed Artist");
            File.WriteAllText(Path.Combine(resourceDestinationDirectoryPath, "sound.wav"), "resource");
            ChartFile pendingBms = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingBmsPath));
            var pendingBmsonEntry = PackageChartEntry.FromChart((ChartTestValues.ReadBmson(pendingBmsonPath)));
            var pendingPackage = ChartPackage.FromChartEntries([PackageChartEntry.FromChart((pendingBms)), pendingBmsonEntry]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(installedBmsPath))
            ];
            library.BmsonCharts =
            [
                ChartTestValues.ReadBmson(installedBmsonPath)
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, resourceDestinationDirectoryPath, hashOnlyDestinationDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            foreach (PackageChartEntry pendingEntry in pendingPackage.ChartEntries)
            {
                Assert.AreEqual(resourceDestinationDirectoryPath, pendingEntry.Chart.InstallDestination);
            }

        });
    }

    /// <summary>譜面一覧からの結合先探索では入力元を候補から外し、外部候補の導入先・代表情報を反映する。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SearchEstimatedInstallationDirectoryForLooseCharts_UsesExternalCandidateOnly()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMergeByFile");
            string candidateDirectoryPath = Path.Combine(tempRootPath, "Installed", "MergeCandidate");
            string pendingFilePath = CreateBmsFileWithContents(
                sourceDirectoryPath,
                "pending.bms",
                "#PLAYER 1\r\n#TITLE Installed Title\r\n#ARTIST Installed Artist obj: Diff\r\n#WAVAA 00.wav\r\n#00101:AA\r\n#WAVAB 01.wav\r\n#00101:AB\r\n#00111:AAAB\r\n");
            File.WriteAllText(Path.Combine(sourceDirectoryPath, "00.wav"), "src");
            File.WriteAllText(Path.Combine(sourceDirectoryPath, "01.wav"), "src");
            CreateBmsFileWithContents(candidateDirectoryPath, "installed.bms", "#PLAYER 1\r\n#TITLE Installed Title\r\n#ARTIST Installed Artist\r\n");
            File.WriteAllText(Path.Combine(candidateDirectoryPath, "00.wav"), "dst");
            File.WriteAllText(Path.Combine(candidateDirectoryPath, "01.wav"), "dst");

            ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
            pendingPackage.path = pendingFilePath;
            pendingPackage.delete_parent = true;
            library.BmsCharts = [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateDirectoryPath, "installed.bms")))];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateDirectoryPath));

            var pendingEntry = PackageChartEntry.FromChart((pendingFile));
            library.SearchEstimatedInstallationDirectoryForLooseCharts([pendingEntry]);

            Assert.AreEqual(candidateDirectoryPath, pendingEntry.Chart.InstallDestination);
            Assert.AreEqual("Installed Title", pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Installed Artist", pendingEntry.Chart.InstallDestinationArtist);
            Assert.AreEqual(0, pendingEntry.Chart.InstallDestinationSuggestions.Count);
        });
    }

    /// <summary>所持BMSのRawTitle・RawArtistから実在最頻ペアを手動導入先の代表表示へ渡し、合成表示の未知SUBARTIST混入と同じパスの現在値変更後のキャッシュ残存を検出する。</summary>
    /// <remarks>所持索引と実SQLiteの保留entryを接続し、副題と未知の副作者を含む実BMSを使う。全RawTitleが空なら合成Titleから補わず代表情報を空にする。</remarks>
    [TestMethod]
    public void SetPendingInstallDestination_UpdatesRepresentativeMetadata()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string pendingDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageManual");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "Manual");
            string pendingFilePath = CreateBmsFileWithContents(pendingDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Pending\r\n#ARTIST Test\r\n");
            string minorityPath = CreateBmsFileWithContents(destinationDirectoryPath, "a.bms", "#TITLE Minority\r\n#ARTIST Other\r\n");
            string installedFilePath = CreateBmsFileWithContents(destinationDirectoryPath, "installed.bms", "#PLAYER 1\r\n#TITLE Installed Title\r\n#SUBTITLE Alternate Name\r\n#ARTIST Installed Artist\r\n#SUBARTIST Unrelated Contribution\r\n");
            string majorityPath = CreateBmsFileWithContents(destinationDirectoryPath, "z.bms", "#TITLE Installed Title\r\n#ARTIST Installed Artist\r\n");

            ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
            pendingPackage.path = pendingFilePath;
            pendingPackage.delete_parent = true;
            library.BmsCharts = [.. new[] { minorityPath, installedFilePath, majorityPath }
                .Select(path => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)))];
            SeedPendingPackages(library, songDbPath, pendingPackage);

            PackageChartEntry pendingEntry = GetOnlyEntry(pendingPackage);
            bool succeeded = library.SetPendingInstallDestination(pendingEntry, destinationDirectoryPath, false, new LibraryOperationNotices());

            Assert.IsTrue(succeeded);
            Assert.AreEqual(destinationDirectoryPath, pendingEntry.Chart.InstallDestination);
            Assert.AreEqual("Installed Title", pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Installed Artist", pendingEntry.Chart.InstallDestinationArtist);
            Assert.AreEqual(0, pendingEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));

            // 同じ所持パスの現在値を入れ替え、比較と表示の共通キャッシュが同じ失効で更新されることを確認します。
            library.BmsCharts = [.. library.BmsCharts.Select(chart => chart with { RawTitle = "Updated", RawArtist = "Updated Artist", Artist = "Updated Artist Unrelated Contribution" })];
            Assert.IsTrue(library.SetPendingInstallDestination(pendingEntry, destinationDirectoryPath, false, new LibraryOperationNotices()));
            Assert.AreEqual("Updated", pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Updated Artist", pendingEntry.Chart.InstallDestinationArtist);
            library.BmsCharts = [.. library.BmsCharts.Select(chart => chart with { RawTitle = string.Empty })];
            Assert.IsTrue(library.SetPendingInstallDestination(pendingEntry, destinationDirectoryPath, false, new LibraryOperationNotices()));
            Assert.AreEqual(destinationDirectoryPath, pendingEntry.Chart.InstallDestination);
            Assert.AreEqual(string.Empty, pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual(string.Empty, pendingEntry.Chart.InstallDestinationArtist);
        });
    }

    /// <summary>Bmson保留へ親ディレクトリを手動指定すると、下位ディレクトリの所持譜面から代表情報を解決する。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SetPendingInstallDestination_UpdatesAdapterlessBmsonEntryWithoutMaterializingAdapter()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string pendingDirectoryPath = Path.Combine(tempRootPath, "Pending", "BmsonManual");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Installed", "BmsonManual");
            string pendingBmsonPath = CreateBmsonFile(pendingDirectoryPath, "pending.bmson", "Pending Bmson", "Pending Artist");
            string nestedDestinationDirectoryPath = Path.Combine(destinationDirectoryPath, "Nested");
            string installedBmsonPath = CreateBmsonFile(nestedDestinationDirectoryPath, "installed.bmson", "Installed Bmson", "Installed Artist");
            File.WriteAllText(installedBmsonPath, """
                {"version":"1.0.0","info":{"title":"Installed Bmson","subtitle":"Alternate Name","chart_name":"ANOTHER","artist":"Installed Artist"},"sound_channels":[]}
                """);
            ChartFile pendingSong = ChartTestValues.ReadBmson(pendingBmsonPath);
            var entry = PackageChartEntry.FromChart((pendingSong));
            var pendingPackage = ChartPackage.FromChartEntries([entry]);
            pendingPackage.path = pendingDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts = [];
            library.BmsonCharts = [ChartTestValues.ReadBmson(installedBmsonPath)];
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(destinationDirectoryPath, nestedDestinationDirectoryPath));
            SeedPendingPackages(library, songDbPath, pendingPackage);
            bool succeeded = library.SetPendingInstallDestination(entry, destinationDirectoryPath, false, new LibraryOperationNotices());

            Assert.IsTrue(succeeded);

            Assert.AreEqual(destinationDirectoryPath, entry.Chart.InstallDestination);
            Assert.AreEqual("Installed Bmson", entry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Installed Artist", entry.Chart.InstallDestinationArtist);
        });
    }

    /// <summary>パッケージに属さない所持BMSも手動指定を受理し、所持候補の導入先と代表情報を反映する。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SetPendingInstallDestination_AllowsStandaloneLibraryFileForFullScan()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Library", "Source");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Library", "Destination");
            string sourceFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "source.bms", "#PLAYER 1\r\n#TITLE Source\r\n#ARTIST Test\r\n");
            string destinationFilePath = CreateBmsFileWithContents(destinationDirectoryPath, "destination.bms", "#PLAYER 1\r\n#TITLE Destination Title\r\n#ARTIST Destination Artist\r\n");

            ChartFile sourceFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceFilePath));
            library.BmsCharts =
            [
                sourceFile,
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(destinationFilePath))
            ];

            var sourceEntry = PackageChartEntry.FromChart((sourceFile));
            bool succeeded = library.SetPendingInstallDestination(sourceEntry, destinationDirectoryPath, true, new LibraryOperationNotices());

            Assert.IsTrue(succeeded);
            Assert.AreEqual(destinationDirectoryPath, sourceEntry.Chart.InstallDestination);
            Assert.AreEqual("Destination Title", sourceEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Destination Artist", sourceEntry.Chart.InstallDestinationArtist);
            Assert.AreEqual(0, sourceEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(sourceEntry));
        });
    }

    /// <summary>パッケージに属さない所持Bmsonも手動指定を受理し、導入先・代表情報を更新して推定警告を残さない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SetPendingInstallDestination_AllowsStandaloneLibraryBmsonForFullScanWithoutAdapter()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Library", "BmsonSource");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Library", "BmsonDestination");
            string sourceBmsonPath = CreateBmsonFile(sourceDirectoryPath, "source.bmson", "Source Bmson", "Source Artist");
            string destinationBmsonPath = CreateBmsonFile(destinationDirectoryPath, "destination.bmson", "Destination Bmson", "Destination Artist");
            ChartFile sourceSong = ChartTestValues.ReadBmson(sourceBmsonPath);
            ChartFile destinationSong = ChartTestValues.ReadBmson(destinationBmsonPath);
            var sourceEntry = PackageChartEntry.FromChart((sourceSong));
            library.BmsCharts = [];
            library.BmsonCharts = [sourceSong, destinationSong];

            bool succeeded = library.SetPendingInstallDestination(sourceEntry, destinationDirectoryPath, true, new LibraryOperationNotices());

            Assert.IsTrue(succeeded);

            Assert.AreEqual(destinationDirectoryPath, sourceEntry.Chart.InstallDestination);
            Assert.AreEqual("Destination Bmson", sourceEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Destination Artist", sourceEntry.Chart.InstallDestinationArtist);
            Assert.AreEqual(0, sourceEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(sourceEntry.Chart.Warnings.Any(warning => warning.Category == ChartWarningCategory.InstallEstimation));
        });
    }

    /// <summary>所持集合にも保留にも属さない外部譜面の手動導入先指定を拒否し、管理対象として受理しない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SetPendingInstallDestination_RejectsStandaloneFileThatIsNotInLibrary()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "External", "Source");
            string destinationDirectoryPath = Path.Combine(tempRootPath, "Library", "Destination");
            string sourceFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "source.bms", "#PLAYER 1\r\n#TITLE Source\r\n#ARTIST Test\r\n");
            string destinationFilePath = CreateBmsFileWithContents(destinationDirectoryPath, "destination.bms", "#PLAYER 1\r\n#TITLE Destination Title\r\n#ARTIST Destination Artist\r\n");

            ChartFile sourceFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourceFilePath));
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(destinationFilePath))
            ];

            bool succeeded = library.SetPendingInstallDestination(PackageChartEntry.FromChart((sourceFile)), destinationDirectoryPath, false, new LibraryOperationNotices());

            Assert.IsFalse(succeeded);
        });
    }

    /// <summary>不一致候補からの手動選択は同じパッケージの全entryへ反映し、候補と理由を保ちながら別パッケージを変更しない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SetPendingInstallDestination_FromLowConfidenceCandidates_PreservesWarningAndSuggestions()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageLowConfidenceManual");
            string candidateADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string candidateBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string pendingFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Pending\r\n#ARTIST Test\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            CreateBmsFileWithContents(candidateADirectoryPath, "candidateA.bms", "#PLAYER 1\r\n#TITLE Candidate A\r\n#ARTIST Artist A\r\n");
            CreateBmsFileWithContents(candidateBDirectoryPath, "candidateB.bms", "#PLAYER 1\r\n#TITLE Candidate B\r\n#ARTIST Artist B\r\n");
            string minorityPath = CreateBmsFileWithContents(candidateBDirectoryPath, "a-minority.bms", "#TITLE Minority\r\n#ARTIST Other\r\n");
            string majorityPath = CreateBmsFileWithContents(candidateBDirectoryPath, "z-majority.bms", "#TITLE Candidate B\r\n#ARTIST Artist B\r\n");
            File.WriteAllText(Path.Combine(candidateADirectoryPath, "sound.wav"), "a");
            File.WriteAllText(Path.Combine(candidateBDirectoryPath, "sound.wav"), "b");

            ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
            string secondFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "second.bms", "#PLAYER 1\r\n#TITLE Second\r\n#ARTIST Test\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile, BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondFilePath))]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(minorityPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(majorityPath)),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateADirectoryPath, "candidateA.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateBDirectoryPath, "candidateB.bms")))
            ];
            string otherFilePath = CreateBmsFileWithContents(Path.Combine(tempRootPath, "Other"), "other.bms", "#PLAYER 1\r\n#TITLE Other\r\n");
            ChartPackage otherPackage = ChartPackageTestExtensions.CreatePackage([BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(otherFilePath))]);
            otherPackage.path = otherFilePath;
            otherPackage.delete_parent = true;
            PackageChartEntry otherEntry = GetOnlyEntry(otherPackage);
            otherEntry.ApplyInstallDestinationMetadata(candidateADirectoryPath, "Other title", "Other artist");
            SeedPendingPackages(library, songDbPath, pendingPackage, otherPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateADirectoryPath, candidateBDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage, InstallEstimationCandidatePolicy.KeepUnrelated);

            PackageChartEntry pendingEntry = pendingPackage.ChartEntries.First();
            bool succeeded = library.SetPendingInstallDestination(pendingEntry, candidateBDirectoryPath, false, new LibraryOperationNotices());

            Assert.IsTrue(succeeded);
            foreach (PackageChartEntry entry in pendingPackage.ChartEntries)
            {
                Assert.AreEqual(candidateBDirectoryPath, entry.Chart.InstallDestination);
                Assert.AreEqual("Candidate B", entry.Chart.InstallDestinationTitle);
                Assert.AreEqual("Artist B", entry.Chart.InstallDestinationArtist);
                CollectionAssert.AreEquivalent(new[] { candidateADirectoryPath, candidateBDirectoryPath }, entry.Chart.InstallDestinationSuggestions.ToArray());
                Assert.IsTrue(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationUnrelated));
            }
            Assert.AreEqual(candidateADirectoryPath, otherEntry.Chart.InstallDestination);
            Assert.AreEqual("Other title", otherEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Other artist", otherEntry.Chart.InstallDestinationArtist);
            Assert.AreEqual(0, otherEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsTrue(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationUnrelated));
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingEntry), string.Format(BeMusicSeeker.Properties.Resources.Warning_InstallEstimationUnrelated, candidateADirectoryPath));
            StringAssert.Contains(ChartWarningTestHelpers.BuildTooltipText(pendingEntry), candidateADirectoryPath);
        });
    }

    /// <summary>Bmsonの不一致候補を手動選択しても、選択先の代表情報と元の両候補・不一致警告を同じentryに保持する。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SetPendingInstallDestination_FromAdapterlessBmsonLowConfidenceCandidate_PreservesWarningAndSuggestions()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageBmsonLowConfidenceManual");
            string candidateADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string candidateBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string pendingBmsonPath = CreateBmsonFile(sourceDirectoryPath, "pending.bmson", "Pending Bmson", "Pending Artist");
            CreateBmsFileWithContents(candidateADirectoryPath, "candidateA.bms", "#PLAYER 1\r\n#TITLE Candidate A\r\n#ARTIST Artist A\r\n");
            CreateBmsFileWithContents(candidateBDirectoryPath, "candidateB.bms", "#PLAYER 1\r\n#TITLE Candidate B\r\n#ARTIST Artist B\r\n");
            File.WriteAllText(Path.Combine(candidateADirectoryPath, "sound.wav"), "a");
            File.WriteAllText(Path.Combine(candidateBDirectoryPath, "sound.wav"), "b");

            ChartFile pendingSong = ChartTestValues.ReadBmson(pendingBmsonPath);
            var entry = PackageChartEntry.FromChart((pendingSong));
            var pendingPackage = ChartPackage.FromChartEntries([entry]);
            pendingPackage.path = sourceDirectoryPath;
            pendingPackage.delete_parent = false;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateADirectoryPath, "candidateA.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateBDirectoryPath, "candidateB.bms")))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateADirectoryPath, candidateBDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);

            bool succeeded = library.SetPendingInstallDestination(entry, candidateBDirectoryPath, false, new LibraryOperationNotices());

            Assert.IsTrue(succeeded);

            Assert.AreEqual(candidateBDirectoryPath, entry.Chart.InstallDestination);
            Assert.AreEqual("Candidate B", entry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Artist B", entry.Chart.InstallDestinationArtist);
            CollectionAssert.AreEquivalent(new[] { candidateADirectoryPath, candidateBDirectoryPath }, entry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(entry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));
        });
    }

    /// <summary>手動解除と任意の実ディレクトリ指定は不一致候補を保ち、存在しない後続指定を拒否して確定済み情報を戻さない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SetPendingInstallDestination_WithManualDirectory_PreservesLowConfidenceState()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageLowConfidenceManualFree");
            string candidateADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string candidateBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string manualDirectoryPath = Path.Combine(tempRootPath, "Installed", "Manual");
            string pendingFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Pending\r\n#ARTIST Test\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            CreateBmsFileWithContents(candidateADirectoryPath, "candidateA.bms", "#PLAYER 1\r\n#TITLE Candidate A\r\n#ARTIST Artist A\r\n");
            CreateBmsFileWithContents(candidateBDirectoryPath, "candidateB.bms", "#PLAYER 1\r\n#TITLE Candidate B\r\n#ARTIST Artist B\r\n");
            string manualInstalledFilePath = CreateBmsFileWithContents(manualDirectoryPath, "manual.bms", "#PLAYER 1\r\n#TITLE Manual Title\r\n#ARTIST Manual Artist\r\n");
            File.WriteAllText(Path.Combine(candidateADirectoryPath, "sound.wav"), "a");
            File.WriteAllText(Path.Combine(candidateBDirectoryPath, "sound.wav"), "b");

            ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
            pendingPackage.path = pendingFilePath;
            pendingPackage.delete_parent = true;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateADirectoryPath, "candidateA.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateBDirectoryPath, "candidateB.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(manualInstalledFilePath))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateADirectoryPath, candidateBDirectoryPath, manualDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage, InstallEstimationCandidatePolicy.KeepUnrelated);

            PackageChartEntry pendingEntry = GetOnlyEntry(pendingPackage);
            Assert.IsTrue(library.SetPendingInstallDestination(pendingEntry, string.Empty, false, new LibraryOperationNotices()));
            Assert.IsTrue(string.IsNullOrEmpty(pendingEntry.Chart.InstallDestination));
            Assert.AreEqual(string.Empty, pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual(string.Empty, pendingEntry.Chart.InstallDestinationArtist);
            CollectionAssert.AreEquivalent(new[] { candidateADirectoryPath, candidateBDirectoryPath }, pendingEntry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationUnrelated));
            bool succeeded = library.SetPendingInstallDestination(pendingEntry, manualDirectoryPath, false, new LibraryOperationNotices());

            Assert.IsTrue(succeeded);
            Assert.AreEqual(manualDirectoryPath, pendingEntry.Chart.InstallDestination);
            Assert.AreEqual("Manual Title", pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Manual Artist", pendingEntry.Chart.InstallDestinationArtist);
            CollectionAssert.AreEquivalent(new[] { candidateADirectoryPath, candidateBDirectoryPath }, pendingEntry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.IsTrue(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationUnrelated));
            ChartWarning[] warningsBeforeRejection = pendingEntry.Chart.Warnings.ToArray();
            Assert.IsFalse(library.SetPendingInstallDestination(pendingEntry, Path.Combine(tempRootPath, "Missing"), false, new LibraryOperationNotices()));
            Assert.AreEqual(manualDirectoryPath, pendingEntry.Chart.InstallDestination);
            Assert.AreEqual("Manual Title", pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Manual Artist", pendingEntry.Chart.InstallDestinationArtist);
            CollectionAssert.AreEquivalent(new[] { candidateADirectoryPath, candidateBDirectoryPath }, pendingEntry.Chart.InstallDestinationSuggestions.ToArray());
            CollectionAssert.AreEqual(warningsBeforeRejection, pendingEntry.Chart.Warnings.ToArray());
        });
    }

    /// <summary>導入先の明示消去は曖昧推定の代表情報・候補・表示警告をすべて除き、古い警告行を残さない。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void RemoveInstallDestination_ClearsAllAmbiguousWarningLinesAndRepresentativeMetadata()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageLowConfidenceClear");
            string candidateADirectoryPath = Path.Combine(tempRootPath, "Installed", "A");
            string candidateBDirectoryPath = Path.Combine(tempRootPath, "Installed", "B");
            string pendingFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Pending\r\n#ARTIST Test\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            CreateBmsFileWithContents(candidateADirectoryPath, "candidateA.bms", "#PLAYER 1\r\n#TITLE Pending\r\n#ARTIST Test\r\n");
            CreateBmsFileWithContents(candidateBDirectoryPath, "candidateB.bms", "#PLAYER 1\r\n#TITLE Pending\r\n#ARTIST Test\r\n");
            File.WriteAllText(Path.Combine(candidateADirectoryPath, "sound.wav"), "a");
            File.WriteAllText(Path.Combine(candidateBDirectoryPath, "sound.wav"), "b");

            ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
            pendingPackage.path = pendingFilePath;
            pendingPackage.delete_parent = true;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateADirectoryPath, "candidateA.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateBDirectoryPath, "candidateB.bms")))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateADirectoryPath, candidateBDirectoryPath));

            library.SearchEstimatedInstallationDirectory(pendingPackage);
            PackageChartEntry pendingEntry = GetOnlyEntry(pendingPackage);
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAmbiguous));

            library.RemoveInstallDestination([pendingEntry], pendingPackage);

            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestination));
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestinationTitle));
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestinationArtist));
            Assert.AreEqual(0, pendingEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));
            Assert.IsFalse(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationAmbiguous));
            Assert.IsFalse(pendingEntry.Chart.Warnings.Any(warning => warning.Category == ChartWarningCategory.InstallEstimation));
            Assert.AreEqual(0, pendingEntry.Chart.WAVHealth);
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        });
    }

    /// <summary>メタデータ不一致からの手動変更や空指定は不一致の文脈を保持し、明示消去時だけ推定警告を除いて他の警告を保つ。</summary>
    /// <remarks>実譜面とリソースを候補評価へ渡し、実SQLiteの保留行とライブラリ窓口を接続する。画面構築は不要で、設定はケース固有に分離する。</remarks>
    [TestMethod]
    public void SetPendingInstallDestination_MetadataMismatchEditsPreserveContextUntilExplicitClear()
    {

        WithTemporaryLibrary(delegate (string tempRootPath, string songDbPath, BMSLibrary library)
        {
            string sourceDirectoryPath = Path.Combine(tempRootPath, "Pending", "PackageMetadataMismatchClear");
            string candidateDirectoryPath = Path.Combine(tempRootPath, "Installed", "OnlyCandidate");
            string pendingFilePath = CreateBmsFileWithContents(sourceDirectoryPath, "pending.bms", "#PLAYER 1\r\n#TITLE Target Song\r\n#ARTIST Base Artist obj: Diff\r\n#WAVAA sound.wav\r\n#00111:AA\r\n");
            CreateBmsFileWithContents(candidateDirectoryPath, "candidate.bms", "#PLAYER 1\r\n#TITLE Completely Different\r\n#ARTIST Another Artist\r\n");
            File.WriteAllText(Path.Combine(candidateDirectoryPath, "sound.wav"), "dst");
            string manualDirectoryPath = Path.Combine(tempRootPath, "Installed", "Manual");
            string manualFilePath = CreateBmsFileWithContents(manualDirectoryPath, "manual.bms", "#PLAYER 1\r\n#TITLE Manual Title\r\n#ARTIST Manual Artist\r\n");

            ChartFile pendingFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(pendingFilePath));
            ChartPackage pendingPackage = ChartPackageTestExtensions.CreatePackage([pendingFile]);
            pendingPackage.path = pendingFilePath;
            pendingPackage.delete_parent = true;
            library.BmsCharts =
            [
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(candidateDirectoryPath, "candidate.bms"))),
                BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(manualFilePath))
            ];
            SeedPendingPackages(library, songDbPath, pendingPackage);
            SetLibraryResourceIndex(library, BuildDirectoryLookupCache(sourceDirectoryPath, candidateDirectoryPath));

            pendingPackage.ChartEntries.Single().SetWarning(ChartWarningKind.SingleBmsFile);
            library.SearchEstimatedInstallationDirectory(pendingPackage);
            PackageChartEntry pendingEntry = GetOnlyEntry(pendingPackage);
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));

            ChartWarning[] estimationWarnings = pendingEntry.Chart.Warnings.Where(warning => warning.Category == ChartWarningCategory.InstallEstimation).ToArray();
            Assert.IsTrue(library.SetPendingInstallDestination(pendingEntry, candidateDirectoryPath, false, new LibraryOperationNotices()));
            Assert.AreEqual(candidateDirectoryPath, pendingEntry.Chart.InstallDestination);
            Assert.AreEqual("Completely Different", pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Another Artist", pendingEntry.Chart.InstallDestinationArtist);
            Assert.IsTrue(library.SetPendingInstallDestination(pendingEntry, string.Empty, false, new LibraryOperationNotices()));
            Assert.IsTrue(string.IsNullOrEmpty(pendingEntry.Chart.InstallDestination));
            Assert.AreEqual(string.Empty, pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual(string.Empty, pendingEntry.Chart.InstallDestinationArtist);
            CollectionAssert.AreEqual(new[] { candidateDirectoryPath }, pendingEntry.Chart.InstallDestinationSuggestions.ToArray());
            CollectionAssert.AreEqual(estimationWarnings, pendingEntry.Chart.Warnings.Where(warning => warning.Category == ChartWarningCategory.InstallEstimation).ToArray());
            Assert.IsTrue(library.SetPendingInstallDestination(pendingEntry, manualDirectoryPath, false, new LibraryOperationNotices()));
            Assert.AreEqual(manualDirectoryPath, pendingEntry.Chart.InstallDestination);
            Assert.AreEqual("Manual Title", pendingEntry.Chart.InstallDestinationTitle);
            Assert.AreEqual("Manual Artist", pendingEntry.Chart.InstallDestinationArtist);
            CollectionAssert.AreEqual(new[] { candidateDirectoryPath }, pendingEntry.Chart.InstallDestinationSuggestions.ToArray());
            CollectionAssert.AreEqual(estimationWarnings, pendingEntry.Chart.Warnings.Where(warning => warning.Category == ChartWarningCategory.InstallEstimation).ToArray());
            ChartWarning[] otherWarnings = pendingEntry.Chart.Warnings.Where(warning => warning.Category is not (ChartWarningCategory.InstallEstimation or ChartWarningCategory.ResourceHealth)).ToArray();
            Assert.IsTrue(otherWarnings.Length > 0);
            library.RemoveInstallDestination([pendingEntry], pendingPackage);
            CollectionAssert.AreEqual(otherWarnings, pendingEntry.Chart.Warnings.Where(warning => warning.Category != ChartWarningCategory.ResourceHealth).ToArray());
            Assert.IsTrue(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.AreEqual(0, pendingEntry.Chart.WAVHealth);

            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestination));
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestinationTitle));
            Assert.IsTrue(string.IsNullOrWhiteSpace(pendingEntry.Chart.InstallDestinationArtist));
            Assert.AreEqual(0, pendingEntry.Chart.InstallDestinationSuggestions.Count);
            Assert.IsFalse(ChartWarningTestHelpers.ContainsLowConfidenceInstallEstimationWarning(pendingEntry));
            Assert.IsFalse(pendingEntry.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.InstallEstimationMetadataMismatch));
        });
    }

    private static void AssertPendingPackagePaths(BMSLibrary library, params string[] expectedPaths)
    {
        Assert.AreEqual(expectedPaths.Length, library.ChartPackagesPending.Count);
        CollectionAssert.AreEquivalent(
            expectedPaths,
            library.ChartPackagesPending.Select(package => package.path).ToArray());
    }

    private static void SeedPendingPackages(BMSLibrary library, string songDbPath, params ChartPackage[] packages)
    {
        // 本番の保留登録に相当するfixture境界で、元配置の初期評価を明示します。
        foreach (PackageChartEntry entry in packages.SelectMany(package => package.ChartEntries))
        {
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
        }
        SeedInitializedPendingPackages(library, songDbPath, packages);
    }

    private static void SeedInitializedPendingPackages(BMSLibrary library, string songDbPath, params ChartPackage[] packages)
    {
        ApplicationDatabaseScope databaseScope = library.DatabaseScope;
        library.ChartPackagesPending = CreatePackageCollection(packages);
        // pending packageのschemaとseedだけを一つのtransactionへまとめ、本番の保存契約は変更せずfixtureのautocommit反復を減らす。
        BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
        {
            songDb.CreateTable<LR2SongDBExtended.install>();
            foreach (ChartPackage package in packages)
            {
                songDb.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
            }
        });
    }

    private static DirectoryResourceLookupCache BuildDirectoryLookupCache(params string[] directories)
    {
        var cache = new DirectoryResourceLookupCache();
        foreach (string directoryPath in directories.Where(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path)))
        {
            cache.AddDir(directoryPath, Directory.GetFiles(directoryPath, "*", SearchOption.TopDirectoryOnly).Select(Path.GetFileName));
        }
        return cache;
    }

    private static void SetLibraryResourceIndex(BMSLibrary library, DirectoryResourceLookupCache cache)
    {
        var index = new LibraryResourceIndex();
        typeof(LibraryResourceIndex)
            .GetProperty(nameof(LibraryResourceIndex.DirectoryLookupCache), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .SetValue(index, cache);
        FieldInfo ownerField = typeof(BMSLibrary).GetField(
            "libraryResourceIndexOwner",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var owner = (LibraryResourceIndexOwner)ownerField.GetValue(library)!;
        owner.Replace(index);
    }

    private static string[] LoadInstallPaths(string songDbPath)
    {
        var databaseScope = new ApplicationDatabaseScope();
        // 全呼出し元はSeedPendingPackagesでinstall表を準備済みなので、SELECT専用read-only接続で観測する。
        using LR2SongDBExtended songDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
        return [.. songDb.Query<InstallRowRecord>("SELECT path FROM install")
            .Select(row => row.path)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
    }

    private static ChartPackage CreatePendingSingleFilePackage(string filePath, string installDestination = "")
    {
        ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(filePath));
        var entry = PackageChartEntry.FromChart((file));
        if (!string.IsNullOrWhiteSpace(installDestination))
        {
            entry.SetInstallDestinationPathOnly(installDestination);
        }
        var package = ChartPackage.FromChartEntries([entry]);
        package.path = filePath;
        package.delete_parent = true;
        return package;
    }

    private static PackageChartEntry GetOnlyEntry(ChartPackage package)
    {
        Assert.IsNotNull(package);
        return package.ChartEntries.Single();
    }

    private static PackageChartEntry GetEntryByFileName(ChartPackage package, string fileName)
    {
        Assert.IsNotNull(package);
        return package.ChartEntries.Single(entry => Path.GetFileName(entry.Chart.Path).Equals(fileName, StringComparison.OrdinalIgnoreCase));
    }

    private static string CreateBmsFile(string directoryPath, string fileName, string titleSuffix)
    {
        return CreateBmsFileWithContents(directoryPath, fileName, "#PLAYER 1\r\n#TITLE " + titleSuffix + "\r\n#ARTIST Test\r\n");
    }

    private static string CreateBmsFileWithContents(string directoryPath, string fileName, string contents)
    {
        Directory.CreateDirectory(directoryPath);
        string filePath = Path.Combine(directoryPath, fileName);
        File.WriteAllText(filePath, contents);
        return filePath;
    }

    /// <summary>テスト入力の実BMSを現在の解析器で読み取ります。</summary>
    private static ChartFile ReadChart(string path) => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));

    private static string CreateBmsonFile(string directoryPath, string fileName, string title, string artist, string? subartist = null)
    {
        Directory.CreateDirectory(directoryPath);
        string filePath = Path.Combine(directoryPath, fileName);
        File.WriteAllText(filePath, "{"
            + "\"version\":\"1.0.0\","
            + "\"info\":{\"title\":\"" + title + "\",\"artist\":\"" + artist + "\""
            + (subartist == null ? string.Empty : ",\"subartists\":[\"" + subartist + "\"]")
            + ",\"mode_hint\":\"beat-7k\"},"
            + "\"sound_channels\":[{\"name\":\"sound.wav\",\"notes\":[{\"x\":1,\"y\":0,\"l\":0}]}]"
            + "}");
        return filePath;
    }

    private static ObservableCollection<ChartPackage> CreatePackageCollection(IEnumerable<ChartPackage> packages)
    {
        return new ObservableCollection<ChartPackage>([.. (packages ?? [])]);
    }

    private void WithTemporaryLibrary(
        Action<string, string, BMSLibrary> testAction,
        IInstallEstimationExecutionObserver? installEstimationExecutionObserver = null)
    {
        var databaseScope = new ApplicationDatabaseScope();
        using var caseWorkspace1 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempRootPath = Path.Combine(caseWorkspace1.RootDirectory, "BeMusicSeeker_PendingRegroupTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRootPath);
        string songDbPath = Path.Combine(tempRootPath, "song.db");
        File.WriteAllBytes(songDbPath, []);
        try
        {
            TestBmsLibrary library = installEstimationExecutionObserver == null
                ? new TestBmsLibrary(databaseScope, songDbPath, null!, null, null!, new RecordingDialogService(), settings: testSettings)
                : new TestBmsLibrary(databaseScope, songDbPath, null!, null, null!, new RecordingDialogService(), installEstimationExecutionObserver, settings: testSettings);
            testAction(tempRootPath, songDbPath, library);
        }
        finally
        {
            if (Directory.Exists(tempRootPath))
            {
                Directory.Delete(tempRootPath, recursive: true);
            }
        }
    }

    private void WithAutoApplyAmbiguousInstallDestination(bool enabled, Action action)
    {
        bool original = testSettings.AutoApplyAmbiguousInstallDestination;
        try
        {
            testSettings.AutoApplyAmbiguousInstallDestination = enabled;
            action();
        }
        finally
        {
            testSettings.AutoApplyAmbiguousInstallDestination = original;
        }
    }

    private sealed class RecordingInstallEstimationExecutionObserver : IInstallEstimationExecutionObserver, IDisposable
    {
        private readonly object gate = new();
        private readonly Barrier? workItemBarrier;
        private readonly Action<InstallEstimationAppliedObservation>? attemptObserver;
        private readonly Action<InstallEstimationWorkItemObservation>? workItemObserver;
        private int activeWorkItems;
        private int maxActive;

        internal RecordingInstallEstimationExecutionObserver(
            int expectedMaxActive = 0,
            Action<InstallEstimationAppliedObservation>? attemptObserver = null,
            Action<InstallEstimationWorkItemObservation>? workItemObserver = null)
        {
            this.attemptObserver = attemptObserver;
            this.workItemObserver = workItemObserver;
            if (expectedMaxActive > 1)
            {
                workItemBarrier = new Barrier(expectedMaxActive);
            }
        }

        internal List<InstallEstimationWorkItemObservation> WorkItems { get; } = [];

        internal List<InstallEstimationProgressObservation> Progress { get; } = [];

        internal List<InstallEstimationAppliedObservation> Attempts { get; } = [];

        internal int MaxActive => Volatile.Read(ref maxActive);

        public IDisposable BeginWorkItem(InstallEstimationWorkItemObservation observation)
        {
            lock (gate)
            {
                WorkItems.Add(observation);
            }
            int currentActive = Interlocked.Increment(ref activeWorkItems);
            UpdateMaxActive(currentActive);
            workItemBarrier?.SignalAndWait();
            workItemObserver?.Invoke(observation);
            return new WorkItemScope(this);
        }

        public void ObserveProgress(InstallEstimationProgressObservation observation)
        {
            lock (gate)
            {
                Progress.Add(observation);
            }
        }

        public void ObserveResultApplied(InstallEstimationAppliedObservation observation)
        {
            lock (gate)
            {
                Attempts.Add(observation);
            }
            attemptObserver?.Invoke(observation);
        }

        /// <summary>実一括処理の終端後に、同時到達を観測する局所barrierを回収する。</summary>
        public void Dispose()
        {
            workItemBarrier?.Dispose();
        }

        private void UpdateMaxActive(int currentActive)
        {
            while (true)
            {
                int previousMax = Volatile.Read(ref maxActive);
                if (currentActive <= previousMax
                    || Interlocked.CompareExchange(ref maxActive, currentActive, previousMax) == previousMax)
                {
                    return;
                }
            }
        }

        private void EndWorkItem()
        {
            Interlocked.Decrement(ref activeWorkItems);
        }

        private sealed class WorkItemScope(RecordingInstallEstimationExecutionObserver owner) : IDisposable
        {
            private RecordingInstallEstimationExecutionObserver? owner = owner;

            public void Dispose()
            {
                Interlocked.Exchange(ref owner, null)?.EndWorkItem();
            }
        }
    }

    private sealed class ThrowingInstallEstimationExecutionObserver : IInstallEstimationExecutionObserver
    {
        internal readonly InvalidOperationException Failure = new("install-estimation observer failed");

        public IDisposable BeginWorkItem(InstallEstimationWorkItemObservation observation)
        {
            throw Failure;
        }

        public void ObserveProgress(InstallEstimationProgressObservation observation)
        {
        }

        public void ObserveResultApplied(InstallEstimationAppliedObservation observation)
        {
        }
    }

    private sealed class RecordingDialogService : IBmsLibraryDialogService
    {
        public UiDialogDefaultResult Confirm(string messageBoxText, string caption, UiDialogButton button, UiDialogIcon icon, UiDialogDefaultResult defaultResult = UiDialogDefaultResult.None)
        {
            return UiDialogDefaultResult.OK;
        }

        public void Post(IReadOnlyList<BMSLibrary.OperationDialogMessage> messages, Func<bool> shouldSuppress)
        {
        }
    }

    private sealed class InstallRowRecord
    {
        public string path { get; set; } = string.Empty;
    }

}
