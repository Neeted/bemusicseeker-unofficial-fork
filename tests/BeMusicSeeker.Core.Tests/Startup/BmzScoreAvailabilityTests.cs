using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Tests;

/// <summary>BMZの再読込みから通常成績の公開と譜面の照合までを確認します。</summary>
[TestClass]
public sealed class BmzScoreAvailabilityTests
{
    private const string Md5 = "11111111111111111111111111111111";

    /// <summary>
    /// LR2からBMZへ切り替えると、所持BMSONの通常一覧・プレイリスト詳細にSHA-256成績が表示されます。
    /// 同じBMZ DBを再取得した場合は追加・更新・削除のSHA-256を一度に通知し、捕捉済みの成績を保持します。
    /// </summary>
    [TestMethod]
    public void InitializeScoresOnly_SwitchesToBmzAndPublishesSha256ChangesOnReload()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var data = new BmzScoreTestData(workspace);
        var databaseScope = new ApplicationDatabaseScope();
        string lr2Path = workspace.GetPath("lr2-score.db");
        using (LR2ScoreDBExtended db = databaseScope.OpenScoreWrite(lr2Path))
        {
            db.CreateTable<LR2ScoreDB.player>();
            db.CreateTable<LR2ScoreDB.score>();
            db.Insert(new LR2ScoreDB.score { hash = Md5, perfect = 10, totalnotes = 100 });
        }

        BmsLibraryOptionsSnapshot options = BmzOptions(data) with { ScoreSource = ActiveScoreSource.Lr2 };
        var dialogs = new BmsLibraryInitializationTestSupport.RecordingDialogService();
        TestBmsLibrary library = CreateLibrary(databaseScope, workspace, dialogs, () => options, lr2Path);
        try
        {
            ChartFile chart = CreateChart(workspace);
            PlaylistEntryValue entry = new BMSTableEntry(chart).CaptureValue();
            library.InitializeScoresOnly(null);

            BMSLibrary.ScoreSnapshot before = library.CaptureScoreSnapshotForView();
            Assert.IsNotNull(before);
            Assert.AreEqual(ActiveScoreSource.Lr2, before.ActiveScoreSource);
            Assert.AreEqual(lr2Path, before.ScoreDbPath);
            Assert.AreEqual(20, before.ScoresByHash[Md5].score);
            Assert.AreEqual(0, before.ScoresBySha256.Count);

            options = options with { ScoreSource = ActiveScoreSource.Bmz };
            library.InitializeScoresOnly(null);

            BMSLibrary.ScoreSnapshot published = library.CaptureScoreSnapshotForView();
            Assert.IsNotNull(published);
            Assert.AreEqual(ActiveScoreSource.Bmz, published.ActiveScoreSource);
            Assert.AreEqual(data.ScoreDbPath, published.ScoreDbPath);
            Assert.AreEqual(ScoreTableLoadStatus.Loaded, published.LoadStatus);
            Assert.IsTrue(library.ScoreSnapshotReady);
            Assert.IsTrue(published.Version > before.Version);
            Assert.AreEqual(0, published.ScoresByHash.Count);
            Assert.AreEqual(180, published.ScoresBySha256[BmzScoreTestData.ChartSha256].score);

            ChartScoreSnapshot normal = library.ResolveChartScoreSnapshot(chart.Kind, chart.Path, chart.Md5, chart.Sha256);
            ChartScoreSnapshot detail = PlaylistEntryScoreSnapshotResolver.Resolve(entry, chart, entryChartInfo: null, published);
            AssertScore(normal, 180, RankType.A);
            AssertScore(detail, 180, RankType.A);

            const string removedSha256 = BmzScoreTestData.LampOnlySha256;
            const string addedSha256 = "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff";
            ChangeBmzScores(databaseScope, data.ScoreDbPath, removedSha256, addedSha256);

            var changes = new List<ScoreSnapshotChange>();
            System.ComponentModel.PropertyChangedEventHandler record = ScoreSnapshotTestSupport.CreateChangeHandler(library, changes.Add);
            library.PropertyChanged += record;
            try { library.InitializeScoresOnly(null); }
            finally { library.PropertyChanged -= record; }

            BMSLibrary.ScoreSnapshot renewed = library.CaptureScoreSnapshotForView();
            Assert.IsNotNull(renewed);
            ScoreSnapshotChange change = changes.Single();
            Assert.AreEqual(published.Version, change.BaseVersion);
            Assert.AreEqual(renewed.Version, change.Version);
            Assert.IsTrue(change.Version > change.BaseVersion);
            Assert.AreEqual(0, change.Md5Keys.Count);
            CollectionAssert.IsSubsetOf(new[] { removedSha256, chart.Sha256, addedSha256 }, change.Sha256Keys.ToArray());
            Assert.IsTrue(published.ScoresBySha256.ContainsKey(removedSha256));
            Assert.IsFalse(published.ScoresBySha256.ContainsKey(addedSha256));
            Assert.IsFalse(renewed.ScoresBySha256.ContainsKey(removedSha256));
            Assert.IsTrue(renewed.ScoresBySha256.ContainsKey(addedSha256));

            AssertScore(library.ResolveChartScoreSnapshot(chart.Kind, chart.Path, chart.Md5, chart.Sha256, published), 180, RankType.A);
            AssertScore(PlaylistEntryScoreSnapshotResolver.Resolve(entry, chart, entryChartInfo: null, published), 180, RankType.A);
            AssertScore(library.ResolveChartScoreSnapshot(chart.Kind, chart.Path, chart.Md5, chart.Sha256), 210, RankType.AA);
            AssertScore(PlaylistEntryScoreSnapshotResolver.Resolve(entry, chart, entryChartInfo: null, renewed), 210, RankType.AA);
            Assert.AreEqual(0, dialogs.Posted.Count);
            Assert.AreEqual(0, databaseScope.ActiveConnectionCount);
            Assert.AreEqual(0, databaseScope.SqliteCloseFailureCount);
        }
        finally { library.RequestShutdown("bmz-score-availability-test"); }
    }

    /// <summary>BMZ成績公開後の未設定・正常空・読取失敗を区別し、全ケースで古い成績を外します。読取失敗は対象パスと診断を保持して一度案内されます。</summary>
    [TestMethod]
    [DataRow(false, false, DisplayName = "プロファイル未設定")]
    [DataRow(true, false, DisplayName = "正常空")]
    [DataRow(true, true, DisplayName = "成績テーブル読取失敗")]
    public void InitializeScoresOnly_UnconfiguredEmptyAndFailedBmzReloadsDropPriorScore(bool configured, bool broken)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var data = new BmzScoreTestData(workspace);
        var databaseScope = new ApplicationDatabaseScope();
        BmsLibraryOptionsSnapshot options = BmzOptions(data);
        var dialogs = new BmsLibraryInitializationTestSupport.RecordingDialogService();
        TestBmsLibrary library = CreateLibrary(databaseScope, workspace, dialogs, () => options);
        try
        {
            ChartFile chart = CreateChart(workspace);
            library.InitializeScoresOnly(null);
            Assert.AreEqual(180, library.ResolveChartScoreSnapshot(chart.Kind, chart.Path, chart.Md5, chart.Sha256).Score);

            if (!configured)
            {
                options = options with { BmzProfileId = string.Empty };
            }
            else
            {
                using SQLiteConnectionEx db = databaseScope.OpenProviderConnection(data.ScoreDbPath);
                db.Execute(broken ? "DROP TABLE score_best" : "DELETE FROM score_best");
            }

            library.InitializeScoresOnly(null);

            BMSLibrary.ScoreSnapshot published = library.CaptureScoreSnapshotForView();
            Assert.IsNotNull(published);
            ScoreTableLoadStatus expected = !configured ? ScoreTableLoadStatus.NotConfigured
                : broken ? ScoreTableLoadStatus.Failed : ScoreTableLoadStatus.Loaded;
            Assert.AreEqual(expected, published.LoadStatus);
            Assert.AreEqual(ActiveScoreSource.Bmz, published.ActiveScoreSource);
            Assert.AreEqual(configured ? data.ScoreDbPath : string.Empty, published.ScoreDbPath);
            Assert.AreEqual(configured && !broken, library.ScoreSnapshotReady);
            Assert.AreEqual(0, published.ScoresByHash.Count);
            Assert.AreEqual(0, published.ScoresBySha256.Count);
            ChartScoreSnapshot projection = library.ResolveChartScoreSnapshot(chart.Kind, chart.Path, chart.Md5, chart.Sha256);
            Assert.AreEqual(ClearType.NO_PLAY, projection.Clear);
            Assert.IsNull(projection.Score);
            Assert.AreEqual(0, dialogs.Calls.Count);
            if (broken)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(published.LoadFailureMessage));
                Assert.AreEqual(Resources.Error_RecommendationScoreReadFailed, dialogs.Posted.Single().MessageBoxText);
            }
            else
            {
                Assert.AreEqual(string.Empty, published.LoadFailureMessage);
                Assert.AreEqual(0, dialogs.Posted.Count);
            }
            Assert.AreEqual(0, databaseScope.ActiveConnectionCount);
            Assert.AreEqual(0, databaseScope.SqliteCloseFailureCount);
        }
        finally { library.RequestShutdown("bmz-score-availability-test"); }
    }

    private static void ChangeBmzScores(ApplicationDatabaseScope databaseScope, string scorePath, string removedSha256, string addedSha256)
    {
        using SQLiteConnectionEx db = databaseScope.OpenProviderConnection(scorePath);
        db.RunInTransaction(() =>
        {
            Assert.AreEqual(1, db.Execute("""
                UPDATE score_best SET ex_score = 210
                WHERE chart_sha256 = ? AND ln_policy = 'AutoCn' AND rule_mode = 'Beatoraja' AND double_option = 'Off'
                """, BmzScoreTestData.ChartSha256));
            Assert.AreEqual(1, db.Execute("DELETE FROM score_best WHERE chart_sha256 = ?", removedSha256));
            Assert.AreEqual(1, db.Execute("DELETE FROM chart_select_counts WHERE chart_sha256 = ?", removedSha256));
            Assert.AreEqual(1, db.Execute("""
                INSERT INTO score_best (chart_sha256, ln_policy, double_option, rule_mode, clear_type,
                                        ex_score, bp, cb, max_combo, play_count, clear_count)
                VALUES (?, 'ForceLn', 'Off', 'Beatoraja', 'Normal', 30, 2, 1, 10, 1, 1)
                """, addedSha256));
        });
    }

    private static void AssertScore(ChartScoreSnapshot projection, int exScore, RankType rank)
    {
        Assert.AreEqual(ClearType.HARD, projection.Clear);
        Assert.AreEqual(exScore, projection.Score);
        Assert.AreEqual(rank, projection.Rank);
    }

    private static BmsLibraryOptionsSnapshot BmzOptions(BmzScoreTestData data) => new()
    {
        ScoreSource = ActiveScoreSource.Bmz,
        BmzDataDirectory = data.DataDirectory,
        BmzProfileId = BmzScoreTestData.ProfileId
    };

    private static ChartFile CreateChart(TestWorkspace workspace) => ChartTestValues.Empty(ChartFileKind.Bmson) with
    {
        Path = workspace.GetPath("chart.bmson"),
        Md5 = Md5,
        Sha256 = BmzScoreTestData.ChartSha256
    };

    private static TestBmsLibrary CreateLibrary(ApplicationDatabaseScope databaseScope, TestWorkspace workspace,
        IBmsLibraryDialogService dialogs, Func<BmsLibraryOptionsSnapshot> getOptions, string? scorePath = null)
        => new(databaseScope, PlaylistTestFixture.CreateTempSongDbPath(databaseScope, workspace.RootDirectory),
            getLR2Config: null, _lr2ScoreDB: scorePath, fileMutationService: null, dialogService: dialogs,
            uiScheduler: new TestUiScheduler(() => null), optionsSnapshotProvider: getOptions);
}
