using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;
using static BeMusicSeeker.TestSupport.Components.PlaylistSummaryAggregationTestSupport;

namespace BeMusicSeeker.Tests;


/// <summary>ライブラリ変更を所持ハッシュ索引へ反映し、再利用と局所更新を検証する。</summary>
/// <remarks>実ライブラリと専用DB・削除対象ファイルを使う。所持判断の入力変換だけでは検出できない変更確定後の索引失効・旧スナップショット不変を担う。</remarks>
[TestClass]
public sealed class PlaylistSummaryMutationAndWarmTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>共同構築後にライブラリ集合を別ハッシュへ差替えると所持版が進み、両索引から旧ハッシュを除いて新ハッシュを含める。集合差替後の索引再利用を検出する。</summary>
    [TestMethod]
    public void GetOwnedChartHashIndexSnapshot_RebuildsAfterLibraryOwnershipChanges()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new PlaylistSummaryAggregationTestDoubles.RecordingDialogService(), new TestUiScheduler(() => null))
            {
                BmsCharts =
                [
                    CreateLibraryFile(@"C:\Songs\old.bms", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")
                ]
            };
            BMSLibrary.InstalledPrimaryHashWarmupResult build = library.WarmInstalledPrimaryHashLookup("test", warmOwnedHashIfCold: true);
            Assert.AreEqual("built", build.Status);
            Assert.IsTrue(build.BuiltOwnedHash);
            Assert.AreEqual("cached", library.WarmOwnedChartHashIndexSnapshot("test").Status);
            IPrimaryHashLookup oldPrimary = library.CreateInstalledChartKeySnapshotExcludingChartsForDiagnostics([]);
            Assert.AreEqual(1, oldPrimary.GetPrimaryHashCount("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
            OwnedChartHashIndexVersionedSnapshot first = library.GetOwnedChartHashIndexSnapshot();

            library.BmsCharts =
            [
                CreateLibraryFile(@"C:\Songs\new.bms", "cccccccccccccccccccccccccccccccc", "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd")
            ];
            BMSLibrary.InstalledPrimaryHashWarmupResult rebuilt = library.WarmInstalledPrimaryHashLookup("test", warmOwnedHashIfCold: true);
            Assert.IsTrue(rebuilt.BuiltOwnedHash);
            IPrimaryHashLookup newPrimary = library.CreateInstalledChartKeySnapshotExcludingChartsForDiagnostics([]);
            Assert.AreEqual(0, newPrimary.GetPrimaryHashCount("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
            Assert.AreEqual(1, newPrimary.GetPrimaryHashCount("cccccccccccccccccccccccccccccccc"));
            Assert.AreEqual(1, oldPrimary.GetPrimaryHashCount("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
            Assert.AreEqual(1, first.GetMd5OwnerCount("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
            OwnedChartHashIndexVersionedSnapshot second = library.GetOwnedChartHashIndexSnapshot();

            Assert.IsTrue(second.Version > first.Version);
            CollectionAssert.DoesNotContain(new List<string>(second.Md5Hashes), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            CollectionAssert.Contains(new List<string>(second.Md5Hashes), "cccccccccccccccccccccccccccccccc");
        });
    }

    /// <summary>実譜面の削除確定後は削除ハッシュを除き、残る譜面のハッシュと新世代を返す。ライブラリ変更と所持索引の接続漏れを検出する。</summary>
    [TestMethod]
    public void GetOwnedChartHashIndexSnapshot_AppliesRemovalAfterLibraryMutation()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            string rootPath = Path.Combine(Path.GetDirectoryName(songDbPath)!, "Songs");
            Directory.CreateDirectory(rootPath);
            string removedPath = Path.Combine(rootPath, "removed.bms");
            string keptPath = Path.Combine(rootPath, "kept.bms");
            File.WriteAllText(removedPath, "#PLAYER 1");
            File.WriteAllText(keptPath, "#PLAYER 1");
            ChartFile removedFile = CreateLibraryFile(removedPath, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
            ChartFile keptFile = CreateLibraryFile(keptPath, "cccccccccccccccccccccccccccccccc", "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd");
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new PlaylistSummaryAggregationTestDoubles.RecordingDialogService(), new TestUiScheduler(() => null))
            {
                BmsCharts = [removedFile, keptFile]
            };
            OwnedChartHashIndexVersionedSnapshot first = library.GetOwnedChartHashIndexSnapshot();
            LibraryChartRemovalOutcome removal = library.RemoveLibraryCharts(
                library.PrepareLibraryChartRemoval([LibraryChartRef.FromChartFile((removedFile))]),
                sendToRecycleBin: false,
                approvedWholeFolderDeletePaths: [], notices: new LibraryOperationNotices());
            Assert.IsFalse(removal.HasError);
            OwnedChartHashIndexVersionedSnapshot second = library.GetOwnedChartHashIndexSnapshot();

            Assert.IsTrue(second.Version > first.Version);
            CollectionAssert.DoesNotContain(new List<string>(second.Md5Hashes), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            CollectionAssert.Contains(new List<string>(second.Md5Hashes), "cccccccccccccccccccccccccccccccc");
        });
    }

    /// <summary>初回の事前構築を再利用し、ライブラリ差替後は新しい所持・索引世代で再構築する。毎回の再構築と失効後の旧結果再利用を検出する。</summary>
    [TestMethod]
    public void WarmOwnedChartHashIndexSnapshot_BuildsReusesAndRebuildsAfterOwnershipChange()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new PlaylistSummaryAggregationTestDoubles.RecordingDialogService(), new TestUiScheduler(() => null))
            {
                BmsCharts =
                [
                    CreateLibraryFile(@"C:\Songs\old.bms", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")
                ]
            };

            OwnedHashIndexWarmupResult first = library.WarmOwnedChartHashIndexSnapshot("test");
            OwnedHashIndexWarmupResult second = library.WarmOwnedChartHashIndexSnapshot("test");

            Assert.AreEqual("built", first.Status);
            Assert.AreEqual(1, first.Md5Count);
            Assert.AreEqual(1, first.Sha256Count);
            Assert.AreEqual(library.CatalogRevision, first.CatalogRevision);
            Assert.IsTrue(first.CatalogRevision > 0);
            Assert.AreEqual("cached", second.Status);
            Assert.AreEqual(first.SnapshotVersion, second.SnapshotVersion);
            Assert.AreEqual(first.InvalidationVersion, second.InvalidationVersion);
            Assert.AreEqual(first.CatalogRevision, second.CatalogRevision);

            library.BmsCharts =
            [
                CreateLibraryFile(@"C:\Songs\new.bms", "cccccccccccccccccccccccccccccccc", "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd")
            ];

            OwnedHashIndexWarmupResult third = library.WarmOwnedChartHashIndexSnapshot("test");
            OwnedChartHashIndexVersionedSnapshot snapshot = library.GetOwnedChartHashIndexSnapshot();

            Assert.AreEqual("built", third.Status);
            Assert.IsTrue(third.SnapshotVersion > second.SnapshotVersion);
            Assert.IsTrue(third.InvalidationVersion > second.InvalidationVersion);
            Assert.AreEqual(library.CatalogRevision, third.CatalogRevision);
            Assert.IsTrue(third.CatalogRevision > second.CatalogRevision);
            Assert.AreEqual(third.SnapshotVersion, snapshot.Version);
            CollectionAssert.DoesNotContain(new List<string>(snapshot.Md5Hashes), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            CollectionAssert.Contains(new List<string>(snapshot.Md5Hashes), "cccccccccccccccccccccccccccccccc");
        });
    }

    /// <summary>
    /// 同じMD5の一件を削除した確定後、削除操作の終端前に共同構築しても両索引の残数は1のまま。
    /// 次の削除でのみ0になり、旧値を保つことで、確定済み削除の二重反映と後続差分の欠落を検出する。
    /// </summary>
    [TestMethod]
    public void WarmHashIndexes_AfterRemovalCommitDoesNotSubtractTheRemovedChartTwice()
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string md5 = new('a', 32);
            string sha = new('b', 64);
            string directory = Path.Combine(Path.GetDirectoryName(songDbPath)!, "Songs");
            Directory.CreateDirectory(directory);
            ChartFile first = CreateLibraryFile(Path.Combine(directory, "first.bms"), md5, sha);
            ChartFile last = CreateLibraryFile(Path.Combine(directory, "last.bms"), md5, sha);
            File.WriteAllText(first.Path, "#PLAYER 1");
            File.WriteAllText(last.Path, "#PLAYER 1");
            using var committed = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var options = new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false };
            int before = int.MaxValue;
            TestBmsLibrary? library = null;
            library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new PlaylistSummaryAggregationTestDoubles.RecordingDialogService(), new TestUiScheduler(() => null), () =>
                {
                    // カタログ確定後、LR2同期の要否を確認する地点で削除側だけを止める。
                    if (!committed.IsSet && library?.CatalogRevision > before)
                    {
                        committed.Set();
                        release.Wait();
                    }
                    return options;
                })
            {
                BmsCharts = [first, last]
            };
            CatalogOwnedCollectionOwner owner = OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(library);
            IPrimaryHashLookup Primary() => library.CreateInstalledChartKeySnapshotExcludingChartsForDiagnostics([]);
            LibraryChartRemovalOutcome Remove(ChartFile chart) => library.RemoveLibraryCharts(
                library.PrepareLibraryChartRemoval([LibraryChartRef.FromChartFile(chart)]),
                sendToRecycleBin: false, approvedWholeFolderDeletePaths: [], notices: new LibraryOperationNotices());

            Assert.AreEqual(2, library.BmsCharts.Count);
            before = library.CatalogRevision;
            Task<LibraryChartRemovalOutcome> removal = ConcurrencyProbe.StartDedicated(() => Remove(first));
            Task<(IPrimaryHashLookup Primary, OwnedChartHashIndexVersionedSnapshot Owned)>? warm = null;
            try
            {
                ConcurrencyProbe.WaitForSignal(committed, removal, "削除のカタログ確定");
                warm = ConcurrencyProbe.StartDedicated(() =>
                {
                    Assert.AreEqual(last.Path, library.BmsCharts.Single().Path);
                    Assert.IsFalse(owner.IsInstalledPrimaryHashLookupInitialized());
                    Assert.IsFalse(owner.IsHashIndexWarm());
                    Assert.IsTrue(library.WarmInstalledPrimaryHashLookup("test", warmOwnedHashIfCold: true).BuiltOwnedHash);
                    return (Primary(), library.GetOwnedChartHashIndexSnapshot());
                });
                ConcurrencyProbe.AssertCompletesWhileHeld(warm, "削除確定後の主・所持索引の共同構築", removal);
                (IPrimaryHashLookup Primary, OwnedChartHashIndexVersionedSnapshot Owned) initial = warm.GetAwaiter().GetResult();
                Assert.AreEqual(1, initial.Primary.GetPrimaryHashCount(md5));
                Assert.AreEqual(1, initial.Owned.GetMd5OwnerCount(md5));
            }
            finally
            {
                release.Set();
                Task.WhenAll(removal, warm ?? Task.CompletedTask).GetAwaiter().GetResult();
            }

            Assert.IsFalse(removal.GetAwaiter().GetResult().HasError);
            Assert.IsTrue(owner.IsInstalledPrimaryHashLookupInitialized());
            Assert.IsTrue(owner.IsHashIndexWarm());
            Assert.AreEqual(1, Primary().GetPrimaryHashCount(md5));
            Assert.AreEqual(1, library.GetOwnedChartHashIndexSnapshot().GetMd5OwnerCount(md5));
            Assert.IsFalse(Remove(last).HasError);
            Assert.AreEqual(0, Primary().GetPrimaryHashCount(md5));
            Assert.AreEqual(0, library.GetOwnedChartHashIndexSnapshot().GetMd5OwnerCount(md5));
            (IPrimaryHashLookup Primary, OwnedChartHashIndexVersionedSnapshot Owned) previous = warm.GetAwaiter().GetResult();
            Assert.AreEqual(1, previous.Primary.GetPrimaryHashCount(md5));
            Assert.AreEqual(1, previous.Owned.GetMd5OwnerCount(md5));
        });
    }

    /// <summary>主・所持索引の共同構築後に同じハッシュを持つBMS・bmsonを順に削除し、最後の所有者が消えた時だけ所属ハッシュ集合の世代を進める。早すぎる未所持化と旧索引の可変共有を検出する。</summary>
    [TestMethod]
    public void GetOwnedChartHashIndexSnapshot_TracksBmsAndBmsonOwnerCountsAndKeepsOldSnapshot()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).EnsureBmsonSchema();
            const string sharedMd5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            const string sharedSha256 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
            string rootPath = Path.Combine(Path.GetDirectoryName(songDbPath)!, "Songs");
            Directory.CreateDirectory(rootPath);
            string bmsPath = Path.Combine(rootPath, "shared.bms");
            string bmsonPath = Path.Combine(rootPath, "shared.bmson");
            File.WriteAllText(bmsPath, "#PLAYER 1");
            File.WriteAllText(bmsonPath, "{}");
            ChartFile bmsFile = CreateLibraryFile(bmsPath, sharedMd5, sharedSha256);
            ChartFile bmsonSong = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = bmsonPath,
                Md5 = sharedMd5,
                Sha256 = sharedSha256
            };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new PlaylistSummaryAggregationTestDoubles.RecordingDialogService(), new TestUiScheduler(() => null))
            {
                BmsCharts = [bmsFile],
                BmsonCharts = [bmsonSong]
            };

            Assert.IsTrue(library.WarmInstalledPrimaryHashLookup("test", warmOwnedHashIfCold: true).BuiltOwnedHash);
            IPrimaryHashLookup initialPrimary = library.CreateInstalledChartKeySnapshotExcludingChartsForDiagnostics([]);
            Assert.AreEqual(2, initialPrimary.GetPrimaryHashCount(sharedMd5));
            OwnedChartHashIndexVersionedSnapshot initial = library.GetOwnedChartHashIndexSnapshot();
            Assert.AreEqual(2, initial.GetMd5OwnerCount(sharedMd5));
            Assert.AreEqual(2, initial.GetSha256OwnerCount(sharedSha256));
            Assert.IsTrue(initial.ContainsMd5(sharedMd5));
            Assert.IsTrue(initial.ContainsSha256(sharedSha256));

            LibraryChartRemovalOutcome removeBms = library.RemoveLibraryCharts(
                library.PrepareLibraryChartRemoval([LibraryChartRef.FromChartFile((bmsFile))]),
                sendToRecycleBin: false,
                approvedWholeFolderDeletePaths: [], notices: new LibraryOperationNotices());
            Assert.IsFalse(removeBms.HasError);
            OwnedChartHashIndexVersionedSnapshot oneOwner = library.GetOwnedChartHashIndexSnapshot();

            IPrimaryHashLookup onePrimary = library.CreateInstalledChartKeySnapshotExcludingChartsForDiagnostics([]);
            Assert.AreEqual(1, onePrimary.GetPrimaryHashCount(sharedMd5));
            Assert.AreEqual(initial.Version, oneOwner.Version);
            Assert.AreEqual(1, oneOwner.GetMd5OwnerCount(sharedMd5));
            Assert.AreEqual(1, oneOwner.GetSha256OwnerCount(sharedSha256));
            Assert.IsTrue(oneOwner.ContainsMd5(sharedMd5));
            Assert.IsTrue(oneOwner.ContainsSha256(sharedSha256));

            LibraryChartRemovalOutcome removeBmson = library.RemoveLibraryCharts(
                library.PrepareLibraryChartRemoval([LibraryChartRef.FromChartFile((bmsonSong))]),
                sendToRecycleBin: false,
                approvedWholeFolderDeletePaths: [], notices: new LibraryOperationNotices());
            Assert.IsFalse(removeBmson.HasError);
            OwnedChartHashIndexVersionedSnapshot empty = library.GetOwnedChartHashIndexSnapshot();

            Assert.AreEqual(0, library.CreateInstalledChartKeySnapshotExcludingChartsForDiagnostics([]).GetPrimaryHashCount(sharedMd5));
            Assert.AreEqual(2, initialPrimary.GetPrimaryHashCount(sharedMd5));
            Assert.AreEqual(1, onePrimary.GetPrimaryHashCount(sharedMd5));
            Assert.IsTrue(empty.Version > oneOwner.Version);
            Assert.AreEqual(0, empty.GetMd5OwnerCount(sharedMd5));
            Assert.AreEqual(0, empty.GetSha256OwnerCount(sharedSha256));
            Assert.IsFalse(empty.ContainsMd5(sharedMd5));
            Assert.IsFalse(empty.ContainsSha256(sharedSha256));

            Assert.AreEqual(2, initial.GetMd5OwnerCount(sharedMd5));
            Assert.AreEqual(2, initial.GetSha256OwnerCount(sharedSha256));
            Assert.AreEqual(1, oneOwner.GetMd5OwnerCount(sharedMd5));
            Assert.AreEqual(1, oneOwner.GetSha256OwnerCount(sharedSha256));
        });
    }

    /// <summary>初回の全譜面走査後は既知の削除差分で対象キーだけを更新し、全譜面・全キーを走査しない。少数変更に対する全件再構築の退行を検出する。</summary>
    [TestMethod]
    public void GetOwnedChartHashIndexSnapshot_ColdBuildEnumeratesSourceThenKnownDeltaAvoidsFullBuilder()
    {
        WithTemporarySongDb(databaseScope, delegate (string songDbPath)
        {
            string rootPath = Path.Combine(Path.GetDirectoryName(songDbPath)!, "Songs");
            Directory.CreateDirectory(rootPath);
            string removedPath = Path.Combine(rootPath, "removed.bms");
            string keptPath = Path.Combine(rootPath, "kept.bms");
            File.WriteAllText(removedPath, "#PLAYER 1");
            File.WriteAllText(keptPath, "#PLAYER 1");
            ChartFile removedFile = CreateLibraryFile(
                removedPath,
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
            ChartFile keptFile = CreateLibraryFile(
                keptPath,
                "cccccccccccccccccccccccccccccccc",
                "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd");
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new PlaylistSummaryAggregationTestDoubles.RecordingDialogService(), new TestUiScheduler(() => null))
            {
                BmsCharts = [removedFile, keptFile]
            };
            List<string> storeWork = [];
            library.OwnedChartHashIndexStoreWorkObserver = storeWork.Add;

            OwnedChartHashIndexVersionedSnapshot cold = library.GetOwnedChartHashIndexSnapshot();
            Assert.IsTrue(storeWork.Contains("owned_hash_source_enumeration"));
            Assert.AreEqual(2, storeWork.Count(operation => operation == "owned_hash_source_entry_visited"));
            Assert.IsTrue(storeWork.Contains("owned_hash_root_capture"));
            Assert.AreEqual(2, cold.GetMd5OwnerCount("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")
                + cold.GetMd5OwnerCount("cccccccccccccccccccccccccccccccc"));

            storeWork.Clear();
            LibraryChartRemovalOutcome removal = library.RemoveLibraryCharts(
                library.PrepareLibraryChartRemoval([LibraryChartRef.FromChartFile((removedFile))]),
                sendToRecycleBin: false,
                approvedWholeFolderDeletePaths: [], notices: new LibraryOperationNotices());
            Assert.IsFalse(removal.HasError);
            OwnedChartHashIndexVersionedSnapshot updated = library.GetOwnedChartHashIndexSnapshot();

            Assert.AreEqual(0, storeWork.Count(operation => operation == "owned_hash_source_enumeration"));
            Assert.AreEqual(0, storeWork.Count(operation => operation == "owned_hash_source_entry_visited"));
            Assert.IsTrue(storeWork.Contains("owned_hash_delta_apply"));
            Assert.IsTrue(storeWork.Count(operation => operation == "owned_hash_count_root_update") <= 2);
            Assert.AreEqual(0, storeWork.Count(operation => operation == "owned_hash_root_enumeration"));
            Assert.AreEqual(0, storeWork.Count(operation => operation == "owned_hash_root_key_visited"));
            Assert.AreEqual(0, updated.GetMd5OwnerCount("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
            Assert.AreEqual(1, updated.GetMd5OwnerCount("cccccccccccccccccccccccccccccccc"));
            Assert.AreEqual(0, updated.GetSha256OwnerCount("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"));
            Assert.AreEqual(1, updated.GetSha256OwnerCount("dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd"));
        });
    }

}
