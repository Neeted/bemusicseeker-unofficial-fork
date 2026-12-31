using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using static BeMusicSeeker.TestSupport.Components.BmsLibraryDuplicateServiceTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>
/// ライブラリの変更を本番の入口・実ファイル・実DBで確定し、資源索引が最終配置から作り直した索引と一致することと、
/// ファイルの列挙を必要なフォルダだけに限ることを確認します。
/// </summary>
/// <remarks>列挙の要求には、Entry のある祖先を含めません。要求したrootの完全一致で、余分な再走査も検出します。</remarks>
[TestClass]
public sealed class LibraryMutationResourceIndexTests
{
    private static readonly string[] BaseTree =
    [
        @"A\a.bms", @"A\a.wav", @"A\X\x.bms", @"A\X\x.wav", @"A\X\x.png", @"A\X\x.mpg", @"A\X\media\deep.wav",
        @"A\X\Y\y.bms", @"A\X\Y\y.wav", @"B\b.bms", @"B\b.png", @"C\only.wav", @"N\n.bms", @"N\n.wav"
    ];

    /// <summary>
    /// 譜面だけの削除・無効化で、譜面が残るフォルダは世代も変えず列挙もしない。最後の譜面が消えたフォルダは Entry だけを除き、
    /// Entry のある祖先がある場合に限ってそのフォルダを列挙し、資源を祖先へ戻す。所持していない譜面が残れば Entry を保つ。
    /// </summary>
    [TestMethod]
    [DataRow("last", false, @"A\X")]
    [DataRow("last", true, @"A\X")]
    [DataRow("disabledRowRemains", true, @"A\X")]
    [DataRow("lastNoAncestor", false, "")]
    [DataRow("childOfLast", false, @"A\X\Y")]
    [DataRow("remaining", false, null)]
    [DataRow("remaining", true, null)]
    [DataRow("unownedChartRemains", false, null)]
    public void ChartOnlyChange_ReadsOnlyFoldersThatLostTheirLastChart(string scenario, bool disable, string? enumerated)
    {
        string selected = scenario switch { "lastNoAncestor" => @"N\n.bms", "childOfLast" => @"A\X\Y\y.bms", _ => @"A\X\x.bms" };
        string[] extra = scenario switch
        {
            "remaining" => [@"A\X\kept.bmson"],
            "unownedChartRemains" => [@"A\X\unowned.pms"],
            _ => []
        };
        Run(extra, fixture =>
        {
            LibraryMutationSessionReceipt receipt;
            if (disable)
            {
                receipt = fixture.Library.RenameBMSFilesExtensionsWithReceipt(
                    [fixture.Library.PrepareLibraryFileExtensionRenameBatch([fixture.Owned(selected)], ".disabled")],
                    new LibraryOperationNotices(), unregister: scenario != "disabledRowRemains");
            }
            else
            {
                receipt = fixture.Delete([selected]).SessionReceipt;
            }

            fixture.AssertApplied(receipt, enumerated == null ? 0 : 1, string.IsNullOrEmpty(enumerated) ? [] : [enumerated]);
            if (enumerated == null)
            {
                Assert.AreSame(fixture.Before.Index, fixture.Current.Index);
                Assert.AreEqual(0, receipt.ApplyCounts.ReverseLookupApplyCount);
            }
        }, unowned: scenario == "unownedChartRemains" ? extra : []);
    }

    /// <summary>
    /// フォルダごとの削除と移動・改名で、Entry をまとめて除き・移し、Entry のある祖先が旧新どちらかにある場合だけ変更したフォルダを列挙する。
    /// 祖先がない場合と、大小文字だけの改名では列挙しない。
    /// 入れ子の譜面フォルダを共に削除する場合は、それぞれの削除の直前に読む。
    /// </summary>
    [TestMethod]
    [DataRow("delete", @"A\X\Y|A\X")]
    [DataRow("deleteNoAncestor", "")]
    [DataRow("moveAcross", @"B\X")]
    [DataRow("moveOutOfAncestor", @"C\X")]
    [DataRow("renameWithinParent", @"A\Renamed")]
    [DataRow("renameNoAncestor", "")]
    [DataRow("renameCaseOnly", "")]
    public void FolderChange_ReadsOnlyTheChangedFolderWhenAnAncestorHasAnEntry(string scenario, string enumerated)
    {
        Run([], fixture =>
        {
            LibraryMutationSessionReceipt receipt = scenario switch
            {
                "delete" => fixture.Delete([@"A\X\x.bms", @"A\X\Y\y.bms"], @"A\X", @"A\X\Y").SessionReceipt,
                "deleteNoAncestor" => fixture.Delete([@"N\n.bms"], "N").SessionReceipt,
                "moveAcross" => fixture.MoveX("B"),
                "moveOutOfAncestor" => fixture.MoveX("C"),
                "renameWithinParent" => fixture.Rename(@"A\X", "Renamed"),
                "renameNoAncestor" => fixture.Rename("N", "Renamed"),
                _ => fixture.Rename(@"A\X", "x")
            };

            fixture.AssertApplied(receipt, 1, enumerated.Length == 0 ? [] : enumerated.Split('|'));
        }, realFiles: scenario == "renameCaseOnly");
    }

    /// <summary>
    /// 導入先修正で譜面だけを移すと、譜面を失ったフォルダと新しい譜面フォルダだけを一度に列挙し、両方の祖先を揃える。
    /// 既に譜面のある統合先への統合では、最初の譜面が入った子フォルダだけを列挙し、統合先と両方の祖先は配置と後片付けの一覧だけで反映する。
    /// </summary>
    [TestMethod]
    [DataRow("repair", new[] { @"A\X\Y", @"B\D" })]
    [DataRow("merge", new[] { @"B\Y" })]
    public void ChartRelocation_MatchesFinalFilesystem(string scenario, string[] enumerated)
    {
        Run([@"B\D\own.wav"], fixture =>
        {
            LibraryMutationSessionReceipt receipt;
            if (scenario == "repair")
            {
                ChartFile target = ChartFileProjection.WithPackageState(fixture.Owned(@"A\X\Y\y.bms"), fixture.At(@"B\D"), string.Empty, string.Empty, []);
                receipt = fixture.Library.FixInstallationDirectoryCharts([target], approvedDuplicateRemovalChartPaths: null, new LibraryOperationNotices()).SessionReceipt;
            }
            else
            {
                receipt = fixture.Merge(@"A\X", "B").SessionReceipt;
            }

            fixture.AssertApplied(receipt, 1, enumerated);
        });
    }

    /// <summary>
    /// 統合元に譜面フォルダが残った場合は、統合元の Entry を作り直さない。残った譜面フォルダの資源は祖先の全照合値だけに残し、
    /// 譜面のないフォルダに残った資源は祖先の自己所有にも戻す。
    /// </summary>
    [TestMethod]
    public void MergeWithRemainingChart_KeepsItsResourcesOutOfAncestorSelfOwned()
    {
        Run([], fixture =>
        {
            fixture.Mutations.BeforeDeleteDirectory = path =>
            {
                if (!path.Equals(fixture.At(@"A\X"), StringComparison.OrdinalIgnoreCase)) { return; }
                fixture.Write(@"A\X\left\left.bms");
                fixture.Write(@"A\X\left\left.wav");
                fixture.Write(@"A\X\loose.wav");
                throw new IOException("cleanup stopped");
            };

            DuplicateMergeMaintenanceReceipt receipt = fixture.Merge(@"A\X", "B");

            Assert.IsNull(receipt.SessionReceipt.FinalizationFailure);
            CollectionAssert.AreEquivalent(new[] { fixture.At(@"B\Y"), fixture.At(@"A\X") }, fixture.Enumerator.Requests.SelectMany(roots => roots).ToArray());
            DirectoryResourceLookupCache cache = fixture.Current.DirectoryLookupCache;
            Assert.IsNull(cache.GetEntryOrNull(fixture.At(@"A\X")));
            Assert.IsNull(cache.GetEntryOrNull(fixture.At(@"A\X\left")));
            LibraryResourceIndexTestSupport.AssertEntry(cache, fixture.At("A"),
                ["a.wav", "X/left/left.wav", "X/loose.wav"], [], [], ["a.wav", "X/loose.wav"], [], []);
        });
    }

    /// <summary>
    /// 導入で、譜面のある導入先へは配置した資源だけを足して列挙せず、譜面のなかった既存フォルダと、フォルダごとの新規導入先だけを列挙する。
    /// 既存と同じ場所・同じ語幹の資源だけなら、索引の世代を変えない。
    /// </summary>
    [TestMethod]
    [DataRow("existingEntry", 1, "")]
    [DataRow("sameStem", 0, "")]
    [DataRow("chartlessFolder", 1, @"A\D")]
    [DataRow("wholeFolder", 1, @"A\New")]
    public void Install_ReadsOnlyFoldersThatBecomeChartFolders(string scenario, int generations, string enumerated)
    {
        Run([@"A\D\old.wav"], fixture =>
        {
            string pending = Path.Combine(fixture.Workspace, "Pending");
            string[] resources = scenario == "sameStem" ? ["x.ogg"] : ["x.ogg", "tone.wav", "tone.png", @"Y\inner.wav", @"media\movie.mpg"];
            foreach (string resource in resources) { fixture.WriteAbsolute(Path.Combine(pending, resource)); }
            string? destination = scenario switch
            {
                "wholeFolder" => null,
                "chartlessFolder" => fixture.At(@"A\D"),
                _ => fixture.At(@"A\X")
            };
            string chartPath = Path.Combine(pending, "New.bms");
            File.WriteAllText(chartPath, "#PLAYER 1\n#TITLE New\n#BPM 120\n#WAV01 tone.wav\n#00111:01\n");
            ChartFile chart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chartPath));
            PackageChartEntry entry = destination == null ? PackageChartEntry.FromChart(chart) : ChartPackageTestExtensions.CreateEntryWithInstallDestination(chart, destination);
            ChartPackage package = ChartPackageTestExtensions.CreatePackage(entry);
            package.path = pending;
            package.delete_parent = false;
            fixture.AddPending(package);
            fixture.InstallDirectory = fixture.At("A");

            LibraryMutationSessionReceipt receipt = destination == null
                ? fixture.Library.ForceInstallPendingPackagesWithReceipt([package], approveNormalInstallOverride: true, approvedNormalInstallOverridePackages: null, new LibraryOperationNotices())
                : fixture.Library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], new LibraryOperationNotices()).SessionReceipt;

            Assert.IsTrue(File.Exists(Path.Combine(destination ?? fixture.At(enumerated), "New.bms")));
            fixture.AssertApplied(receipt, generations, enumerated.Length == 0 ? [] : [enumerated]);
        });
    }

    /// <summary>
    /// 祖先の整合に必要な列挙が失敗・不完全・例外のときは、確定したファイルとDBを保ったまま必須反映失敗とし、索引の世代と内容を変えない。
    /// 削除の直前の読取りが失敗しても、削除そのものは行う。
    /// </summary>
    [TestMethod]
    [DataRow("lastChart", 2)]
    [DataRow("deleteFolder", 1)]
    [DataRow("deleteFolder", 3)]
    [DataRow("mergeRemaining", 2)]
    public void RequiredEnumerationFailure_KeepsPriorIndexAndCommittedChange(string scenario, int fault)
    {
        Run([], fixture =>
        {
            LibraryMutationSessionReceipt receipt;
            if (scenario == "mergeRemaining")
            {
                fixture.Mutations.BeforeDeleteDirectory = path =>
                {
                    if (path.Equals(fixture.At(@"A\X"), StringComparison.OrdinalIgnoreCase)) { throw new IOException("cleanup stopped"); }
                };
                receipt = fixture.Merge(@"A\X", "B").SessionReceipt;
            }
            else
            {
                receipt = (scenario == "lastChart" ? fixture.Delete([@"A\X\x.bms"]) : fixture.Delete([@"A\X\x.bms", @"A\X\Y\y.bms"], @"A\X", @"A\X\Y")).SessionReceipt;
            }

            Assert.AreEqual(1, fixture.Enumerator.Faults);
            Assert.IsTrue(receipt.DurableCommit);
            Assert.IsTrue(receipt.HasDurableFinalizationFailure);
            if (fault == (int)EnumerationFault.Throw) { Assert.AreSame(fixture.Enumerator.Failure, receipt.FinalizationFailure); }
            else { StringAssert.Contains((string)receipt.FinalizationFailure.Data["ResourceScanFailureReason"]!, fault == 1 ? "injected-failure" : "injected-incomplete"); }
            Assert.AreSame(fixture.Before.Index, fixture.Current.Index);
            Assert.AreEqual(fixture.Before.Generation, fixture.Current.Generation);
            Assert.IsFalse(File.Exists(fixture.At(@"A\X\x.bms")));
            Assert.AreEqual(scenario != "deleteFolder", Directory.Exists(fixture.At(@"A\X")));
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        }, faultRoot: @"A\X", fault: (EnumerationFault)fault);
    }

    /// <summary>外側に Entry のある祖先がない統合先の列挙が失敗しても操作は成功し、統合先の Entry だけを見送って、統合元の Entry は除く。</summary>
    [TestMethod]
    public void OptionalMergeDestinationFailure_SkipsOnlyTheNewEntry()
    {
        Run([], fixture =>
        {
            DuplicateMergeMaintenanceReceipt receipt = fixture.Merge("N", "C");

            Assert.AreEqual(1, fixture.Enumerator.Faults);
            Assert.IsTrue(receipt.MergeApplied);
            Assert.IsFalse(receipt.SessionReceipt.HasRequiredFailure, receipt.SessionReceipt.PrimaryFailure?.ToString());
            Assert.IsNull(fixture.Current.DirectoryLookupCache.GetEntryOrNull(fixture.At("N")));
            Assert.IsNull(fixture.Current.DirectoryLookupCache.GetEntryOrNull(fixture.At("C")));
            Assert.AreEqual(fixture.Before.Generation + 1, fixture.Current.Generation);
            Assert.AreEqual(fixture.Before.DirectoryLookupCache.Count - 1, fixture.Current.DirectoryLookupCache.Count);
        }, faultRoot: "C", fault: EnumerationFault.Unsuccessful);
    }

    private static void Run(string[] extra, Action<Fixture> test, string[]? unowned = null, string? faultRoot = null, EnumerationFault fault = EnumerationFault.None,
        bool realFiles = false)
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb(scope, songDb =>
        {
            var fixture = new Fixture(scope, songDb, [.. BaseTree, .. extra], unowned ?? [], faultRoot, fault, realFiles);
            try { test(fixture); }
            finally { fixture.Library.RequestShutdown("mutation-resource-index-test"); }
        });
    }

    /// <summary>既知の配置・所持譜面・索引を持つ実ライブラリです。パスは Library フォルダからの相対で指定します。</summary>
    private sealed class Fixture
    {
        private readonly ApplicationDatabaseScope scope;
        private readonly string songDb;
        private readonly string root;

        internal Fixture(ApplicationDatabaseScope scope, string songDb, string[] files, string[] unowned, string? faultRoot, EnumerationFault fault, bool realFiles)
        {
            this.scope = scope;
            this.songDb = songDb;
            Workspace = Path.GetDirectoryName(songDb)!;
            root = Path.Combine(Workspace, "Library");
            foreach (string file in files) { Write(file); }
            string[] owned = [.. files.Except(unowned).Where(ChartFileKindResolver.IsSupportedChartFilePath).Select(At)];
            ChartFile[] bms = [.. owned.Where(path => !path.EndsWith(".bmson", StringComparison.Ordinal))
                .Select(path => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)))];
            ChartFile[] bmson = [.. owned.Where(path => path.EndsWith(".bmson", StringComparison.Ordinal)).Select(ChartTestValues.ReadBmson)];
            var gateway = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), songDb);
            gateway.EnsureLibraryStartupSchema();
            gateway.UpsertSongs(bms);
            gateway.UpsertBmsonSongs(bmson);
            Enumerator = new RecordingRootFileEnumerator(faultRoot == null ? null : At(faultRoot), fault);
            Library = new TestBmsLibrary(scope, songDb, null, null, realFiles ? new ResilientFileMutationService() : Mutations, new RecordingDialogService(), new TestUiScheduler(() => null),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false, BMSInstallDir = InstallDirectory ?? root, FolderNameFormat = "%TITLE%" },
                settings: TestBmsFactory.CreateRootSettings([root]), rootFileEnumerator: Enumerator)
            { BmsCharts = bms, BmsonCharts = bmson };
            Before = LibraryResourceIndexTestSupport.ReplaceFromFilesystem(Library, root);
        }

        internal string Workspace { get; }

        internal string? InstallDirectory { get; set; }

        internal TestFileMutationService Mutations { get; } = new();

        internal RecordingRootFileEnumerator Enumerator { get; }

        internal TestBmsLibrary Library { get; }

        internal LibraryResourceIndexSnapshot Before { get; }

        internal LibraryResourceIndexSnapshot Current => LibraryResourceIndexTestSupport.GetOwner(Library).CaptureSnapshot();

        internal string At(string relative) => Path.Combine(root, relative);

        internal void Write(string relative) => WriteAbsolute(At(relative));

        internal void WriteAbsolute(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string name = Path.GetFileName(path);
            File.WriteAllText(path, path.EndsWith(".bmson", StringComparison.Ordinal)
                ? "{\"version\":\"1.0.0\",\"info\":{\"title\":\"" + name + "\",\"init_bpm\":120,\"resolution\":240},\"sound_channels\":[]}"
                : "#PLAYER 1\n#TITLE " + name + "\n#BPM 120\n");
        }

        internal ChartFile Owned(string relative) => Library.BmsCharts.Concat(Library.BmsonCharts).Single(chart => chart.Path == At(relative));

        internal void AddPending(ChartPackage package)
        {
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(scope, songDb, db => db.InsertOrReplace(package, typeof(LR2SongDBExtended.install)));
            Library.ChartPackagesPending = [package];
        }

        internal LibraryChartRemovalOutcome Delete(string[] charts, params string[] wholeFolders) => Library.RemoveLibraryCharts(
            Library.PrepareLibraryChartRemoval(charts.Select(chart => LibraryChartRef.FromChartFile(Owned(chart)))), false, wholeFolders.Select(At), new LibraryOperationNotices());

        internal LibraryMutationSessionReceipt Rename(string folder, string name)
            => Library.RenameChartFolderWithReceipt(At(folder), name, new LibraryOperationNotices(), reportAtTerminal: true);

        internal LibraryMutationSessionReceipt MoveX(string destination)
            => Library.MoveLibraryRootFolderWithReceipt([LibraryChartRef.FromChartFile(Owned(@"A\X\x.bms"))], At(destination), new LibraryOperationNotices(), reportAtTerminal: true);

        internal DuplicateMergeMaintenanceReceipt Merge(string source, string destination)
            => Library.MergeChartDirectory(At(source), At(destination), 1, new LibraryOperationNotices(), reportAtTerminal: true);

        /// <summary>操作の成功・世代・列挙したフォルダと、最終配置から作り直した索引との一致を確認します。</summary>
        internal void AssertApplied(LibraryMutationSessionReceipt receipt, int generations, string[] enumerated)
        {
            Assert.IsTrue(receipt.DurableCommit, receipt.PrimaryFailure?.ToString());
            Assert.IsFalse(receipt.HasRequiredFailure, receipt.PrimaryFailure?.ToString());
            CollectionAssert.AreEquivalent(enumerated.Select(At).ToArray(), Enumerator.Requests.SelectMany(roots => roots).ToArray(), "列挙したフォルダ");
            LibraryResourceIndexSnapshot current = Current;
            Assert.AreEqual(Before.Generation + generations, current.Generation);
            LibraryResourceIndexTestSupport.AssertMatchesFilesystem(Before.DirectoryLookupCache, current.DirectoryLookupCache, root);
        }
    }
}
