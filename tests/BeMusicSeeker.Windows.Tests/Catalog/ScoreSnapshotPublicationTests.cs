using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using static BeMusicSeeker.TestSupport.Components.IrStartupTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>ローカル成績の取得と順位の確定が、通常一覧への独立した変更範囲を登録する境界を検証します。</summary>
[TestClass]
[TestCategory("Windows.Library")]
public sealed class ScoreSnapshotPublicationTests
{
    /// <summary>背景の成績16/128件を全件再構築せず、新規・変更のMD5だけを確定し、同じ順位では版と通知を増やしません。</summary>
    [TestMethod]
    [DataRow(16)]
    [DataRow(128)]
    public async Task RankingRefresh_RegistersOnlyNewAndChangedKeysWithoutRebuildingLocalLookup(int count)
    {
        var database = new ApplicationDatabaseScope();
        await using var fixture = new StartupFixture(database);
        BMSLibrary library = fixture.Library;
        fixture.SetLocalScores(Enumerable.Range(1, count - 1)
            .Select(index => new LR2ScoreDB.score { hash = Fixture.Hash(index), perfect = 10, totalnotes = 100 }).ToArray());
        await fixture.InitializeAsync();
        await TestUiDispatcherHost.AwaitNotificationAsync(fixture.FirstRankingStarted, fixture.WaitForWorkersAsync(), "初回順位worker開始");
        fixture.ReleaseRanking();
        await fixture.WaitForWorkersAsync();
        BMSLibrary.ScoreSnapshot first = library.CaptureScoreSnapshotForView();
        Assert.AreEqual(1, first.RankingsByHash[StartupFixture.Hash].Rank);

        string addedHash = Fixture.Hash(count);
        DateTime renewed = StartupFixture.XmlUpdate.AddDays(1);
        fixture.WriteRankingXml(StartupFixture.Hash, renewed, (456, 950, 0), (StartupFixture.PlayerId, 800, 200));
        fixture.WriteRankingXml(addedHash, renewed, (StartupFixture.PlayerId, 40, 0));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        library.StartupExecutionProgressReporterFactory = name => name == StartupFixture.RankingTaskName ? (_, running) =>
        {
            if (running && started.TrySetResult()) { release.Task.GetAwaiter().GetResult(); }
        }
        : null;
        var work = new ConcurrentQueue<string>();
        library.ScoreSnapshotWorkObserver = work.Enqueue;
        try
        {
            await Task.Run(() => library.InitializeScoresOnly(null));
            await TestUiDispatcherHost.AwaitNotificationAsync(started.Task, fixture.WaitForWorkersAsync(), "再取得後の順位worker開始");
            BMSLibrary.ScoreSnapshot before = library.CaptureScoreSnapshotForView();
            Assert.HasCount(count, before.ScoresByHash);
            Assert.IsTrue(work.Count(value => value == "score_lookup_source_enumerated") >= count);
            CollectionAssert.AreEquivalent(first.RankingsByHash.ToArray(), before.RankingsByHash.ToArray());
            int handled = library.NormalLibraryRefreshNotificationVersion;
            int catalogRevision = library.CatalogRevision;
            work.Clear();
            release.TrySetResult();
            await fixture.WaitForWorkersAsync();

            BMSLibrary.ScoreSnapshot after = library.CaptureScoreSnapshotForView();
            ScoreSnapshotChange change = library.GetNormalLibraryRefreshNotificationsAfter(handled).ScoreChanges.Single();
            Assert.AreEqual(before.Version, change.BaseVersion);
            Assert.AreEqual(before.Version + 1, change.Version);
            Assert.AreEqual(change.Version, after.Version);
            CollectionAssert.AreEquivalent(new[] { StartupFixture.Hash, addedHash }, change.Md5Keys.ToArray());
            Assert.IsEmpty(change.Sha256Keys);
            Assert.AreEqual(new Lr2IrRanking(2, 2, renewed), after.RankingsByHash[StartupFixture.Hash]);
            Assert.AreEqual(new Lr2IrRanking(1, 1, renewed), after.RankingsByHash[addedHash]);
            Assert.AreEqual(before.RankingsByHash[StartupFixture.CacheHash], after.RankingsByHash[StartupFixture.CacheHash]);
            Assert.AreEqual(1, before.RankingsByHash[StartupFixture.Hash].Rank);
            Assert.IsFalse(before.RankingsByHash.ContainsKey(addedHash));
            Assert.AreEqual(catalogRevision, library.CatalogRevision);
            Assert.AreSame(before.Scores, after.Scores);
            Assert.AreSame(before.ScoresByHash, after.ScoresByHash);
            Assert.AreSame(before.ScoresBySha256, after.ScoresBySha256);
            Assert.AreEqual(before.SourceGeneration, after.SourceGeneration);
            Assert.AreSame(before.PlayHistorySnapshot, after.PlayHistorySnapshot);
            Assert.IsFalse(work.Any(value => value is "score_lookup_source_enumerated" or "score_lookup_reference_copied"));

            int requestVersion = library.RankingRefreshCompletedVersion;
            int notificationVersion = library.NormalLibraryRefreshNotificationVersion;
            int notifications = 0;
            PropertyChangedEventHandler observe = (_, args) =>
            {
                if (args.PropertyName is nameof(BMSLibrary.ScoreSnapshotVersion) or nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion))
                {
                    Interlocked.Increment(ref notifications);
                }
            };
            library.PropertyChanged += observe;
            try
            {
                // score.dbの再取得を経ず、順位だけの後続処理を実行します。
                library.ScheduleInitializationFollowUp(new LibraryInitializationFollowUp("ranking_unchanged_test", false, 0));
                await fixture.WaitForWorkersAsync();
            }
            finally { library.PropertyChanged -= observe; }

            Assert.AreEqual(requestVersion + 1, library.RankingRefreshCompletedVersion);
            CollectionAssert.AreEqual(new[] { ("done", false), ("done", false), ("done", false) }, fixture.TerminalReports);
            Assert.AreEqual(after.Version, library.ScoreSnapshotVersion);
            Assert.AreEqual(notificationVersion, library.NormalLibraryRefreshNotificationVersion);
            Assert.AreEqual(0, notifications);
        }
        finally
        {
            release.TrySetResult();
            await fixture.WaitForWorkersAsync();
        }
    }

    /// <summary>実score.db再取得では、更新・追加・削除と取得元切替・正常空の版を登録し、BMS・BMSONを各取得元のハッシュで照合します。</summary>
    [TestMethod]
    public void FullLookupPublication_RegistersOldNewKeysAndEmptyVersionPosition()
    {
        using var fixture = new Fixture(2);
        fixture.Library.InitializeScoresOnly(null);
        BMSLibrary.ScoreSnapshot before = fixture.Library.GetScoreSnapshotForDiagnostics();
        fixture.ReplaceLr2Keys([2, 3], perfect: 30);
        int handled = fixture.Library.NormalLibraryRefreshNotificationVersion;
        fixture.Library.InitializeScoresOnly(null);
        BMSLibrary.ScoreSnapshot reacquired = fixture.Library.GetScoreSnapshotForDiagnostics();
        Assert.AreEqual(before.SourceGeneration + 1, reacquired.SourceGeneration);
        Assert.AreNotSame(before.PlayHistorySnapshot, reacquired.PlayHistorySnapshot);
        ScoreSnapshotChange replacement = fixture.Library.GetNormalLibraryRefreshNotificationsAfter(handled).ScoreChanges.Single();
        Assert.AreEqual(before.Version, replacement.BaseVersion);
        CollectionAssert.AreEquivalent(new[] { Fixture.Hash(1), Fixture.Hash(2), Fixture.Hash(3) }, replacement.Md5Keys.ToArray());
        Assert.AreEqual(60, fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "current.bms", Fixture.Hash(2), null).Score);
        Assert.AreEqual(20, fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "captured.bms", Fixture.Hash(2), null, before).Score);

        handled = fixture.Library.NormalLibraryRefreshNotificationVersion;
        fixture.UseBeatoraja();
        fixture.Library.InitializeScoresOnly(null);
        Assert.IsTrue(fixture.Library.ScoreSnapshotReady, "切替先の実DBが設定・loaderの受理条件を満たしている必要があります。");
        Assert.AreEqual(ActiveScoreSource.Beatoraja, fixture.Library.GetActiveScoreSourceForDiagnostics());
        ScoreSnapshotChange switched = fixture.Library.GetNormalLibraryRefreshNotificationsAfter(handled).ScoreChanges.Single();
        CollectionAssert.AreEquivalent(new[] { Fixture.Hash(2), Fixture.Hash(3) }, switched.Md5Keys.ToArray());
        CollectionAssert.AreEqual(new[] { Fixture.Sha256 }, switched.Sha256Keys.ToArray());
        Assert.AreEqual(20, fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "sha.bms", null, Fixture.Sha256).Score);
        Assert.AreEqual(20, fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "captured.bms", Fixture.Hash(1), null, before).Score);
        Assert.IsNull(fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "current.bms", Fixture.Hash(1), null).Score);
        Assert.AreEqual(20, fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bmson, "owned.bmson", Fixture.Hash(1), null, before).Score);
        ChartScoreSnapshot lr2Miss = fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bmson, "owned.bmson", Fixture.Hash(3), Fixture.Sha256, before);
        Assert.AreEqual(ClearType.NO_PLAY, lr2Miss.Clear);
        Assert.IsNull(lr2Miss.Score);
        Assert.AreEqual(20, fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bmson, "owned.bmson", Fixture.Hash(3), Fixture.Sha256).Score);
        ChartScoreSnapshot beatorajaMiss = fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bmson, "owned.bmson", Fixture.Hash(2), new string('a', 64));
        Assert.AreEqual(ClearType.NO_PLAY, beatorajaMiss.Clear);
        Assert.IsNull(beatorajaMiss.Score);

        fixture.ClearBeatoraja();
        handled = fixture.Library.NormalLibraryRefreshNotificationVersion;
        fixture.Library.InitializeScoresOnly(null);
        ScoreSnapshotChange removed = fixture.Library.GetNormalLibraryRefreshNotificationsAfter(handled).ScoreChanges.Single();
        CollectionAssert.AreEqual(new[] { Fixture.Sha256 }, removed.Sha256Keys.ToArray());
        handled = fixture.Library.NormalLibraryRefreshNotificationVersion;
        fixture.Library.InitializeScoresOnly(null);
        ScoreSnapshotChange empty = fixture.Library.GetNormalLibraryRefreshNotificationsAfter(handled).ScoreChanges.Single();
        Assert.AreEqual(removed.Version, empty.BaseVersion);
        Assert.AreEqual(removed.Version + 1, empty.Version);
        Assert.AreEqual(0, empty.Md5Keys.Count + empty.Sha256Keys.Count);
    }

    /// <summary>成績元未設定時の初回lookupは、通知が失敗しても空snapshotを一度だけ採用し、閲覧可能な版を一致させます。</summary>
    [TestMethod]
    public void GetBMSScores_UnconfiguredSourcePublishesOneEmptySnapshotDespiteNotificationFailure()
    {
        using var database = Lr2SongDbSyncTestSupport.TestDatabaseScope.Create();
        using (LR2SongDBExtended db = database.DatabaseScope.OpenSongWrite(database.SongDbPath))
        {
            db.CreateTable<LR2SongDB.song>();
        }
        var library = new TestBmsLibrary(database.DatabaseScope, database.SongDbPath);
        int attempts = 0;
        PropertyChangedEventHandler failVersion = (_, args) =>
        {
            if (args.PropertyName == nameof(BMSLibrary.ScoreSnapshotVersion))
            {
                attempts++;
                throw new InvalidOperationException("controlled on-demand notification failure");
            }
        };
        library.PropertyChanged += failVersion;
        try
        {
            Assert.IsEmpty(library.GetBMSScores());
            Assert.IsFalse(library.ScoreSnapshotReady);
            int version = library.ScoreSnapshotVersion;
            Assert.IsTrue(version > 0);
            Assert.AreEqual(version, library.GetScoreSnapshotForDiagnostics().Version);
            Assert.IsEmpty(library.GetBMSScores());
            Assert.AreEqual(version, library.ScoreSnapshotVersion);
            Assert.AreEqual(1, attempts);
        }
        finally
        {
            library.PropertyChanged -= failVersion;
            library.RequestShutdown("on-demand-fixture-cleanup");
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly Lr2SongDbSyncTestSupport.TestDatabaseScope database = Lr2SongDbSyncTestSupport.TestDatabaseScope.Create();
        private string Root => database.DirectoryPath;
        private readonly string scorePath;
        private readonly string beatorajaPath;
        private BmsLibraryOptionsSnapshot options = new();
        internal const string Sha256 = "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff";
        internal TestBmsLibrary Library { get; }
        internal static string Hash(int index) => index.ToString("x32");
        internal Fixture(int count)
        {
            scorePath = Path.Combine(Root, "score.db");
            // 設定側の既存受理条件はファイル名score.dbです。LR2と別directoryへ実DBを準備します。
            string beatorajaDirectory = Path.Combine(Root, "beatoraja");
            Directory.CreateDirectory(beatorajaDirectory);
            beatorajaPath = Path.Combine(beatorajaDirectory, "score.db");
            ReplaceLr2Keys(Enumerable.Range(1, count));
            using (SQLiteConnectionEx db = database.DatabaseScope.OpenProviderConnection(beatorajaPath))
            {
                db.Execute("CREATE TABLE score (sha256 TEXT, mode INTEGER, clear INTEGER, epg INTEGER, lpg INTEGER, egr INTEGER, lgr INTEGER, notes INTEGER, combo INTEGER, minbp INTEGER, playcount INTEGER, clearcount INTEGER)");
                db.Execute("INSERT INTO score VALUES (?, 0, 4, 10, 0, 0, 0, 100, 10, 1, 1, 1)", Sha256);
            }
            Library = new TestBmsLibrary(database.DatabaseScope, database.SongDbPath, null, scorePath,
                fileMutationService: null, dialogService: new UnexpectedBmsLibraryDialogService(), uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                optionsSnapshotProvider: () => options);
        }
        internal void ReplaceLr2Keys(IEnumerable<int> indices, int perfect = 10)
        {
            using LR2ScoreDBExtended db = database.DatabaseScope.OpenScoreWrite(scorePath);
            db.CreateTable<LR2ScoreDB.player>();
            db.CreateTable<LR2ScoreDB.score>();
            db.DeleteAll<LR2ScoreDB.score>();
            foreach (int index in indices) { db.Insert(new LR2ScoreDB.score { hash = Hash(index), perfect = perfect, totalnotes = 100 }); }
        }
        internal void UseBeatoraja() => options = new BmsLibraryOptionsSnapshot { ScoreSource = ActiveScoreSource.Beatoraja, BeatorajaScoreDbPath = beatorajaPath };
        internal void ClearBeatoraja() { using SQLiteConnectionEx db = database.DatabaseScope.OpenProviderConnection(beatorajaPath); db.Execute("DELETE FROM score"); }
        public void Dispose()
        {
            try { Library.RequestShutdown("score-publication-fixture"); }
            finally { database.Dispose(); }
        }
    }

}
