using System.Globalization;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using SQLite;
using IrData = BeMusicSeeker.Models.LR2.LR2SongDBExtended.ir_data;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class BmsLibraryIrServiceTests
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

    /// <summary>ローカルLR2のBPが-1なら、譜面への成績投影は総ノーツ数を使い、元の成績値は保持します。</summary>
    [TestMethod]
    public void ChartScoreSnapshot_ProjectsLr2MinBpMinusOneAsTotalNotes()
    {
        const string hash = "13131313131313131313131313131313";
        ChartFile file = ChartTestValues.Empty() with { Md5 = hash, Path = hash + ".bms" };
        BMSScore score = CreateScore(hash, ClearType.HARD, pg: 300, gr: 50, minbp: -1);
        score.totalnotes = 200;

        ChartFile chart = ChartFileProjection.WithScore(file, ChartScoreSnapshot.FromBmsScore(score, file.Path));

        Assert.AreEqual(200, chart.Score.MinBp);
        Assert.AreEqual(-1, score.minbp);
    }

    /// <summary>
    /// 実beatoraja DBのmode0だけを読み、成績変換と未記録BP・実績0・正数の両一覧への共通投影を確認する。
    /// 投影は元DBと成績を変えず、外部DB更新後の再読込みでは実績BPへ戻ることを確認する。
    /// </summary>
    [TestMethod]
    public void BeatorajaScoreDbLoader_ReadsModeZeroScoresOnly()
    {
        var databaseScope = new ApplicationDatabaseScope();
        string rootDirectoryPath = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeekerBeatorajaScoreTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootDirectoryPath);
        string scoreDbPath = Path.Combine(rootDirectoryPath, "score.db");
        try
        {
            using (SQLiteConnectionEx connection = databaseScope.OpenProviderConnection(scoreDbPath))
            {
                connection.Execute(
                    "CREATE TABLE score (sha256 TEXT NOT NULL, mode INTEGER, clear INTEGER, epg INTEGER, lpg INTEGER, egr INTEGER, lgr INTEGER, notes INTEGER, combo INTEGER, minbp INTEGER, playcount INTEGER, clearcount INTEGER, PRIMARY KEY(sha256, mode));");
                connection.RunInTransaction(() =>
                {
                    connection.Execute(
                        "INSERT INTO score (sha256, mode, clear, epg, lpg, egr, lgr, notes, combo, minbp, playcount, clearcount) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?);",
                        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", 0, 2, 100, 20, 30, 10, 200, 180, 5, 7, 3);
                    connection.Execute(
                        "INSERT INTO score (sha256, mode, clear, epg, lpg, egr, lgr, notes, combo, minbp, playcount, clearcount) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?);",
                        "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC", 0, 4, 150, 25, 40, 15, 300, 240, 6, 8, 4);
                    connection.Execute(
                        "INSERT INTO score (sha256, mode, clear, epg, lpg, egr, lgr, notes, combo, minbp, playcount, clearcount) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?);",
                        "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", 10000, 7, 500, 0, 0, 0, 500, 500, 0, 1, 1);
                    connection.Execute(
                        "INSERT INTO score (sha256, mode, clear, epg, lpg, egr, lgr, notes, combo, minbp, playcount, clearcount) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?);",
                        new string('d', 64), 0, 5, 0, 0, 0, 0, 0, 0, int.MaxValue, 9, 2);
                    connection.Execute(
                        "INSERT INTO score (sha256, mode, clear, epg, lpg, egr, lgr, notes, combo, minbp, playcount, clearcount) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?);",
                        new string('e', 64), 0, 8, 100, 20, 30, 10, 200, 180, 0, 4, 1);
                });
            }

            var loader = new BeatorajaScoreDbLoader(databaseScope);
            Dictionary<string, BMSScore> scores = loader.LoadModeZeroScores(scoreDbPath);

            Assert.AreEqual(4, scores.Count);
            Assert.IsTrue(scores.TryGetValue("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", out BMSScore? score));
            Assert.IsNotNull(score);
            BMSScore loadedScore = score;
            Assert.AreEqual(ClearType.INVALID, loadedScore.clear);
            Assert.AreEqual(120, loadedScore.perfect);
            Assert.AreEqual(40, loadedScore.great);
            Assert.AreEqual(200, loadedScore.totalnotes);
            Assert.AreEqual(180, loadedScore.maxcombo);
            Assert.AreEqual(5, loadedScore.minbp);
            Assert.AreEqual(280, loadedScore.score);
            Assert.AreEqual(70, loadedScore.rate);
            Assert.AreEqual(RankType.A, loadedScore.rank);
            Assert.AreEqual(7, loadedScore.playcount);
            Assert.AreEqual(3, loadedScore.clearcount);
            AssertProjectedBp(loadedScore, expectedBp: 5, ClearType.INVALID);
            Assert.IsTrue(scores.TryGetValue("cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc", out BMSScore? easyScore));
            Assert.IsNotNull(easyScore);
            BMSScore loadedEasyScore = easyScore;
            Assert.AreEqual(ClearType.EASY, loadedEasyScore.clear);

            BMSScore unrecordedScore = scores[new string('d', 64)];
            AssertProjectedBp(unrecordedScore, expectedBp: null, ClearType.CLEAR);
            Assert.AreEqual(int.MaxValue, unrecordedScore.minbp);
            Assert.AreEqual(0, unrecordedScore.totalnotes);
            Assert.AreEqual(9, unrecordedScore.playcount);
            Assert.AreEqual(2, unrecordedScore.clearcount);
            BMSScore zeroBpScore = scores[new string('e', 64)];
            AssertProjectedBp(zeroBpScore, expectedBp: 0, ClearType.FC);
            Assert.AreEqual(0, zeroBpScore.minbp);
            Assert.AreEqual(4, zeroBpScore.playcount);
            Assert.AreEqual(1, zeroBpScore.clearcount);

            using (SQLiteConnectionEx observation = databaseScope.OpenProviderConnection(scoreDbPath, SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.FullMutex))
            {
                Assert.AreEqual(int.MaxValue, observation.ExecuteScalar<int>("SELECT minbp FROM score WHERE sha256 = ? AND mode = 0;", unrecordedScore.hash));
                Assert.AreEqual(0, observation.ExecuteScalar<int>("SELECT minbp FROM score WHERE sha256 = ? AND mode = 0;", zeroBpScore.hash));
            }
            using (SQLiteConnectionEx externalPlayer = databaseScope.OpenProviderConnection(scoreDbPath))
            {
                externalPlayer.Execute("UPDATE score SET epg = ?, lpg = ?, egr = ?, lgr = ?, notes = ?, combo = ?, minbp = ?, playcount = ?, clearcount = ? WHERE sha256 = ? AND mode = 0;", 100, 20, 30, 10, 200, 180, 12, 10, 3, unrecordedScore.hash);
            }

            BMSScore replayedScore = loader.LoadModeZeroScores(scoreDbPath)[unrecordedScore.hash];
            AssertProjectedBp(replayedScore, expectedBp: 12, ClearType.CLEAR);
            Assert.AreEqual(12, replayedScore.minbp);
            Assert.AreEqual(200, replayedScore.totalnotes);
            Assert.AreEqual(10, replayedScore.playcount);
            Assert.AreEqual(3, replayedScore.clearcount);
            Assert.AreEqual(int.MaxValue, unrecordedScore.minbp);
        }
        finally
        {
            if (Directory.Exists(rootDirectoryPath))
            {
                Directory.Delete(rootDirectoryPath, recursive: true);
            }
        }

        static void AssertProjectedBp(BMSScore score, int? expectedBp, ClearType expectedClear)
        {
            ChartFile file = ChartTestValues.Empty() with
            {
                Md5 = new string('1', 32),
                Sha256 = score.hash,
                Path = score.hash + ".bms"
            };
            ChartFile chart = ChartFileProjection.WithScore(file, ChartScoreSnapshot.FromBmsScore(score, file.Path));
            var libraryRow = LibraryChartRow.FromChartFile(chart);
            var librarySource = ChartListSourceRow.FromChartFile(chart);
            var playlistSource = new PlaylistDetailSourceRow(new BMSTableEntry(file), file, scoreSnapshot: chart.Score);
            PlaylistDetailRow playlistRow = playlistSource.CreateViewRow();

            Assert.AreEqual(expectedBp, chart.Score.MinBp);
            Assert.AreEqual(expectedBp, libraryRow.minbp);
            Assert.AreEqual(expectedBp, librarySource.MinBp);
            Assert.AreEqual(expectedBp, playlistSource.minbp);
            Assert.AreEqual(expectedBp, playlistRow.minbp);
            Assert.AreEqual(score.hash, playlistSource.sha256);
            Assert.AreEqual(expectedClear, libraryRow.clear);
            Assert.AreEqual(expectedClear, librarySource.Clear);
            Assert.AreEqual(expectedClear, playlistSource.clear);
            Assert.AreEqual(expectedClear, playlistRow.clear);
        }
    }

    /// <summary>
    /// beatoraja利用時は実LR2 DBがあってもbeatorajaだけを読み、LR2 score/IDを合算しない。
    /// </summary>
    [TestMethod]
    public void LoadScoreTable_UsesBeatorajaAsExclusiveSourceWhenEnabled()
    {
        using var env = TempIrEnvironment.Create();
        CreateLr2ScoreDb(env.ScoreDbPath);
        string beatorajaScoreDbPath = Path.Combine(env.RootDirectoryPath, "beatoraja", "player1", "score.db");
        CreateBeatorajaScoreDb(beatorajaScoreDbPath);
        var service = new BmsLibraryInitializationService();

        ScoreTableLoadResult result = service.LoadScoreTable(
            env.CreateGateway(),
            new BmsLibraryOptionsSnapshot
            {
                ScoreSource = ActiveScoreSource.Beatoraja,
                BeatorajaScoreDbPath = beatorajaScoreDbPath
            });

        Assert.AreEqual(ActiveScoreSource.Beatoraja, result.ActiveScoreSource);
        Assert.AreEqual(ScoreTableLoadStatus.Loaded, result.Status);
        Assert.AreEqual(0, result.Scores.Count);
        Assert.AreEqual(0, result.LR2Id);
        Assert.AreEqual(1, result.BeatorajaScoresBySha256.Count);
        Assert.IsTrue(result.BeatorajaScoresBySha256.ContainsKey("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
    }

    /// <summary>
    /// beatoraja無効時は実LR2 scoreとplayer IDを読み、beatoraja側の結果を残さない。
    /// </summary>
    [TestMethod]
    public void LoadScoreTable_UsesLr2SourceWhenBeatorajaIsDisabled()
    {
        using var env = TempIrEnvironment.Create();
        CreateLr2ScoreDb(env.ScoreDbPath);
        var service = new BmsLibraryInitializationService();

        ScoreTableLoadResult result = service.LoadScoreTable(
            env.CreateGateway(),
            new BmsLibraryOptionsSnapshot
            {
                ScoreSource = ActiveScoreSource.Lr2
            });

        Assert.AreEqual(ActiveScoreSource.Lr2, result.ActiveScoreSource);
        Assert.AreEqual(ScoreTableLoadStatus.Loaded, result.Status);
        Assert.AreEqual(1, result.Scores.Count);
        Assert.AreEqual(123, result.LR2Id);
        Assert.AreEqual(0, result.BeatorajaScoresBySha256.Count);
    }

    /// <summary>
    /// 選択したbeatoraja DBが不在なら元取得失敗を返し、実在LR2 DBへ黙って切り替えない。
    /// </summary>
    [TestMethod]
    public void LoadScoreTable_reportsBeatorajaFailureWithoutFallingBackToLr2()
    {
        using var env = TempIrEnvironment.Create();
        CreateLr2ScoreDb(env.ScoreDbPath);
        string missingBeatorajaScoreDbPath = Path.Combine(env.RootDirectoryPath, "beatoraja", "player1", "score.db");
        var service = new BmsLibraryInitializationService();

        ScoreTableLoadResult result = service.LoadScoreTable(
            env.CreateGateway(),
            new BmsLibraryOptionsSnapshot
            {
                ScoreSource = ActiveScoreSource.Beatoraja,
                BeatorajaScoreDbPath = missingBeatorajaScoreDbPath
            });

        Assert.AreEqual(ActiveScoreSource.Beatoraja, result.ActiveScoreSource);
        Assert.AreEqual(ScoreTableLoadStatus.Failed, result.Status);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.FailureMessage));
        Assert.AreEqual(0, result.Scores.Count);
        Assert.AreEqual(0, result.BeatorajaScoresBySha256.Count);
    }

    /// <summary>
    /// LR2/beatorajaの選択DBが空でもLoadedと空scoreを返し、別接続での後続テーブル作成が成功する。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LoadScoreTable_EmptySelectedDatabaseIsLoaded(bool beatoraja)
    {
        using var env = TempIrEnvironment.Create();
        using (SQLiteConnectionEx db = env.DatabaseScope.OpenProviderConnection(env.ScoreDbPath))
        {
            db.RunInTransaction(() =>
            {
                if (beatoraja)
                {
                    db.Execute("CREATE TABLE score (sha256 TEXT, mode INTEGER, clear INTEGER, epg INTEGER, lpg INTEGER, egr INTEGER, lgr INTEGER, notes INTEGER, combo INTEGER, minbp INTEGER, playcount INTEGER, clearcount INTEGER)");
                }
                else
                {
                    db.CreateTable<BMSScore>();
                    db.CreateTable<LR2ScoreDB.player>();
                    db.Insert(new LR2ScoreDB.player { id = "player", irid = 0 });
                }
            });
        }
        var service = new BmsLibraryInitializationService();
        ScoreTableLoadResult result = service.LoadScoreTable(env.CreateGateway(), new BmsLibraryOptionsSnapshot
        {
            ScoreSource = beatoraja ? ActiveScoreSource.Beatoraja : ActiveScoreSource.Lr2,
            BeatorajaScoreDbPath = beatoraja ? env.ScoreDbPath : null
        });
        Assert.AreEqual(ScoreTableLoadStatus.Loaded, result.Status);
        Assert.AreEqual(0, result.Scores.Count + result.BeatorajaScoresBySha256.Count);
        using SQLiteConnectionEx writeAfterRead = env.DatabaseScope.OpenProviderConnection(env.ScoreDbPath);
        writeAfterRead.Execute("CREATE TABLE released_connection (value INTEGER)");
    }

    /// <summary>
    /// LR2/beatorajaどちらも選択パス未設定ならNotConfiguredと空scoreを返し、取得失敗や架空DBへ置き換えない。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LoadScoreTable_NoSelectedDatabaseIsNotConfigured(bool beatoraja)
    {
        using var env = TempIrEnvironment.Create();
        var service = new BmsLibraryInitializationService();
        ScoreTableLoadResult result = service.LoadScoreTable(new BmsLibraryDbGateway(env.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), env.SongDbPath, null),
            new BmsLibraryOptionsSnapshot { ScoreSource = beatoraja ? ActiveScoreSource.Beatoraja : ActiveScoreSource.Lr2 });
        Assert.AreEqual(ScoreTableLoadStatus.NotConfigured, result.Status);
        Assert.AreEqual(0, result.Scores.Count + result.BeatorajaScoresBySha256.Count);
    }

    private const string FirstHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string SecondHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string ThirdHash = "cccccccccccccccccccccccccccccccc";
    private const string FourthHash = "dddddddddddddddddddddddddddddddd";
    private const int PlayerId = 123;
    private const int OtherPlayerId = 456;

    /// <summary>旧表の未更新・XML消失・解析失敗の順位を読み、同じIDの更新分だけを差し替えます。</summary>
    [TestMethod]
    public void PreparedRankingRefresh_UsesAndUpdatesLegacyRowsForSelectedPlayer()
    {
        using var env = TempIrEnvironment.Create(legacySchema: true);
        var service = new BmsLibraryIrService();
        var previous = new DateTime(2026, 1, 1, 12, 0, 0);
        DateTime latest = previous.AddDays(1);
        env.InsertLegacyRow(FirstHash, PlayerId, rank: 10, playersNum: 100, previous, previous);
        env.InsertLegacyRow(SecondHash, PlayerId, rank: -1, playersNum: 8, previous, previous);
        env.InsertLegacyRow(ThirdHash, PlayerId, rank: 7, playersNum: 30, previous, previous);
        env.InsertLegacyRow(FourthHash, PlayerId, rank: 20, playersNum: 50, previous, previous);
        env.InsertLegacyRow(FourthHash, OtherPlayerId, rank: 15, playersNum: 50, previous, previous);
        env.WriteCacheXml(FirstHash, previous, "<score>意図的に再解析できない未更新XML");
        env.WriteCacheXml(ThirdHash, latest, "<score>壊れた更新XML");
        // 本人の自己ベストと同じ点の他者と、より高い点の他者がいます。
        env.WriteCacheXml(FourthHash.ToUpperInvariant(), latest, RankingXml(latest,
            Row(PlayerId, pg: 400), Row(4, pg: 600), Row(5, pg: 500), Row(PlayerId, pg: 500)));
        BmsLibraryDbGateway gateway = env.CreateGateway();
        string unchangedRows = env.CaptureLegacyRowsExceptUpdated(PlayerId, FourthHash);
        string originalRows = env.CaptureLegacyRowsExceptUpdated(0, string.Empty);

        BmsLibraryIrService.IrCacheRefreshPlan plan = service.PrepareRankingScoresRefreshPlanForLibrary(PlayerId, env.ScoreDbPath, gateway);

        Assert.AreEqual(originalRows, env.CaptureLegacyRowsExceptUpdated(0, string.Empty), "準備で保存しない");
        Assert.HasCount(4, plan.RankingsByHash);
        Assert.AreEqual(new Lr2IrRanking(10, 100, previous), plan.RankingsByHash[FirstHash.ToUpperInvariant()]);
        Assert.AreEqual(new Lr2IrRanking(-1, 8, previous), plan.RankingsByHash[SecondHash]);
        Assert.AreEqual(new Lr2IrRanking(7, 30, previous), plan.RankingsByHash[ThirdHash]);
        Assert.AreEqual(new Lr2IrRanking(2, 4, latest), plan.RankingsByHash[FourthHash]);
        Assert.AreEqual(2, plan.Result.CacheFilesReloaded);
        Assert.AreEqual(1, plan.Result.XmlParseFailedCount);
        Assert.AreEqual(1, plan.Result.IrDataUpsertCount);

        service.CommitPreparedRankingScoresRefreshPlan(plan, PlayerId, gateway);

        Assert.IsFalse(plan.Result.BulkInsertUsed);
        Assert.AreEqual(unchangedRows, env.CaptureLegacyRowsExceptUpdated(PlayerId, FourthHash));
        AssertStoredRanking(gateway.LoadIrData(PlayerId).Single(row => row.hash == FourthHash), new Lr2IrRanking(2, 4, latest), latest);
        AssertStoredRanking(gateway.LoadIrData(OtherPlayerId).Single(), new Lr2IrRanking(15, 50, previous), previous);

        BmsLibraryIrService.IrCacheRefreshPlan next = service.PrepareRankingScoresRefreshPlanForLibrary(PlayerId, env.ScoreDbPath, gateway);
        service.CommitPreparedRankingScoresRefreshPlan(next, PlayerId, gateway);
        Assert.AreEqual(1, next.Result.CacheFilesReloaded, "失敗した更新XMLだけは次回も試す");
        Assert.AreEqual(0, next.Result.IrDataUpsertCount);
        Assert.AreEqual(new Lr2IrRanking(2, 4, latest), next.RankingsByHash[FourthHash]);
    }

    /// <summary>選択IDが空のときは、有効な複数XMLを一括保存します。EXスコアがintの上限を超える行も順位に数え、0点の本人と本人不在を区別します。</summary>
    [TestMethod]
    [DataRow(1, false)]
    [DataRow(2, true)]
    public void PreparedRankingRefresh_BulkInsertsValidRowsForAnEmptyPlayer(int degree, bool hasOtherPlayer)
    {
        using var env = TempIrEnvironment.Create();
        var lastUpdate = new DateTime(2026, 2, 1, 12, 0, 0);
        DateTime cacheUpdate = lastUpdate.AddMinutes(15);
        BmsLibraryDbGateway gateway = env.CreateGateway();
        if (hasOtherPlayer)
        {
            gateway.UpsertIrData([new IrData { hash = FirstHash, lr2id = OtherPlayerId, rank = 20, players_num = 50 }]);
        }
        env.WriteCacheXml(FirstHash, cacheUpdate, RankingXml(lastUpdate, Row(PlayerId, pg: 0), Row(4, pg: int.MaxValue, gr: 1)));
        // 7項目のどれかが不正な行は、本人の最高点にも参加人数にも入れてはいけません。
        env.WriteCacheXml(SecondHash, cacheUpdate, RankingXml(lastUpdate,
            Row(4, pg: 50),
            Row(PlayerId, pg: 700).Replace("<minbp>0</minbp>", "<minbp>-12</minbp>", StringComparison.Ordinal),
            Row(4, pg: 900).Replace("<notes>1000</notes>", "<notes>不正</notes>", StringComparison.Ordinal)
                .Replace("<clear>4</clear>", "", StringComparison.Ordinal)));
        env.WriteCacheXml("not-a-hash", cacheUpdate, RankingXml(lastUpdate, Row(PlayerId, pg: 800)));

        var service = new BmsLibraryIrService(degree);
        BmsLibraryIrService.IrCacheRefreshPlan plan = service.PrepareRankingScoresRefreshPlanForLibrary(PlayerId, env.ScoreDbPath, gateway);
        service.CommitPreparedRankingScoresRefreshPlan(plan, PlayerId, gateway);

        Assert.IsTrue(plan.Result.BulkInsertUsed);
        Assert.AreEqual(degree, plan.Result.XmlReloadDegree);
        Assert.AreEqual(3, plan.Result.XmlScoresParsed);
        Assert.AreEqual(2, plan.Result.IrDataUpsertCount);
        Assert.AreEqual(new Lr2IrRanking(2, 2, lastUpdate), plan.RankingsByHash[FirstHash]);
        Assert.AreEqual(new Lr2IrRanking(-1, 1, lastUpdate), plan.RankingsByHash[SecondHash]);
        IrData[] rows = [.. gateway.LoadIrData(PlayerId).OrderBy(row => row.hash, StringComparer.Ordinal)];
        Assert.HasCount(2, rows);
        Assert.AreEqual(FirstHash, rows[0].hash);
        Assert.AreEqual(SecondHash, rows[1].hash);
        AssertStoredRanking(rows[0], new Lr2IrRanking(2, 2, lastUpdate), cacheUpdate);
        AssertStoredRanking(rows[1], new Lr2IrRanking(-1, 1, lastUpdate), cacheUpdate);
        if (hasOtherPlayer)
        {
            Assert.AreEqual(20, gateway.LoadIrData(OtherPlayerId).Single().rank);
        }
    }

    /// <summary>旧行で捕捉時刻が空なら、末尾日時で未更新と判定して順位を保ったままファイル時刻を補います。</summary>
    [TestMethod]
    public void PreparedRankingRefresh_RecordsMissingCacheTimestampWithoutParsingUnchangedXml()
    {
        using var env = TempIrEnvironment.Create(legacySchema: true);
        BmsLibraryDbGateway gateway = env.CreateGateway();
        var lastUpdate = new DateTime(2026, 2, 1, 12, 0, 0);
        DateTime cacheUpdate = lastUpdate.AddMinutes(15);
        env.InsertLegacyRow(FirstHash, PlayerId, rank: 10, playersNum: 100, lastUpdate, null);
        env.WriteCacheXml(FirstHash, cacheUpdate, "<score>未読込み" + RankingXml(lastUpdate));

        var service = new BmsLibraryIrService();
        BmsLibraryIrService.IrCacheRefreshPlan plan = service.PrepareRankingScoresRefreshPlanForLibrary(PlayerId, env.ScoreDbPath, gateway);
        service.CommitPreparedRankingScoresRefreshPlan(plan, PlayerId, gateway);

        Assert.AreEqual(0, plan.Result.CacheFilesReloaded);
        Assert.AreEqual(1, plan.Result.IrDataUpsertCount);
        Assert.AreEqual(new Lr2IrRanking(10, 100, lastUpdate), plan.RankingsByHash[FirstHash]);
        AssertStoredRanking(gateway.LoadIrData(PlayerId).Single(), new Lr2IrRanking(10, 100, lastUpdate), cacheUpdate);
    }

    /// <summary>Irフォルダ自体がなければ、保存済み順位を読み込まず新たな書込みもしません。</summary>
    [TestMethod]
    public void PreparedRankingRefresh_SkipsSavedRowsWhenIrDirectoryIsMissing()
    {
        using var env = TempIrEnvironment.Create();
        BmsLibraryDbGateway gateway = env.CreateGateway();
        gateway.UpsertIrData([new IrData { hash = FirstHash, lr2id = PlayerId, rank = 20, players_num = 50 }]);
        Directory.Delete(env.IrDirectoryPath);

        var service = new BmsLibraryIrService();
        BmsLibraryIrService.IrCacheRefreshPlan plan = service.PrepareRankingScoresRefreshPlanForLibrary(PlayerId, env.ScoreDbPath, gateway);
        service.CommitPreparedRankingScoresRefreshPlan(plan, PlayerId, gateway);

        Assert.IsEmpty(plan.RankingsByHash);
        Assert.AreEqual(0, plan.Result.DbRows);
        Assert.AreEqual(0, plan.Result.IrDataUpsertCount);
        Assert.AreEqual(20, gateway.LoadIrData(PlayerId).Single().rank);
    }

    /// <summary>保存済み順位DBのMD5変換に失敗した場合、正常な空の計画を返さず、全保存列を保ちます。</summary>
    [TestMethod]
    public void PreparedRankingRefresh_PropagatesSavedRankingReadFailure()
    {
        using var env = TempIrEnvironment.Create(legacySchema: true);
        var lastUpdate = new DateTime(2026, 2, 1, 12, 0, 0);
        env.WriteCacheXml(FirstHash, lastUpdate, RankingXml(lastUpdate, Row(PlayerId, pg: 500)));
        env.InsertLegacyRow("unmaterializable-hash", PlayerId, rank: 20, playersNum: 50, lastUpdate, lastUpdate);
        BmsLibraryDbGateway gateway = env.CreateGateway();
        string originalRows = env.CaptureLegacyRowsExceptUpdated(0, string.Empty);

        Assert.Throws<Exception>(() => gateway.LoadIrDataWithMetrics(PlayerId));
        Assert.Throws<Exception>(() =>
        {
            var service = new BmsLibraryIrService();
            BmsLibraryIrService.IrCacheRefreshPlan plan = service.PrepareRankingScoresRefreshPlanForLibrary(PlayerId, env.ScoreDbPath, gateway);
            service.CommitPreparedRankingScoresRefreshPlan(plan, PlayerId, gateway);
        });
        Assert.AreEqual(originalRows, env.CaptureLegacyRowsExceptUpdated(0, string.Empty));
    }

    /// <summary>保存順位は指定IDに絞って読取り専用の接続で読み、プロセス排他を取得しません。</summary>
    [TestMethod]
    public void LoadIrDataWithMetrics_FiltersByLr2IdInSqlLoader()
    {
        using var env = TempIrEnvironment.Create();
        BmsLibraryDbGateway gateway = env.CreateGateway();
        gateway.UpsertIrData(
        [
            new IrData { hash = FirstHash, lr2id = PlayerId, rank = 10 },
            new IrData { hash = SecondHash, lr2id = OtherPlayerId, rank = 20 }
        ]);

        IrDataLoadResult result = gateway.LoadIrDataWithMetrics(PlayerId);

        Assert.AreEqual(FirstHash, result.Rows.Single().hash);
        Assert.IsTrue(result.ReadOnly);
        Assert.AreEqual(0L, result.DbLockWaitMs);
    }

    /// <summary>従来の非一意表を作り直さず、旧DBの同一hash・IDの重複行を保持します。</summary>
    [TestMethod]
    public void EnsureIrDataSchema_AllowsLegacyDuplicateRows()
    {
        using var env = TempIrEnvironment.Create(legacySchema: true);
        var lastUpdate = new DateTime(2026, 2, 1);
        env.InsertLegacyRow(FirstHash, PlayerId, rank: 10, playersNum: 100, lastUpdate, null);
        env.InsertLegacyRow(FirstHash, PlayerId, rank: 12, playersNum: 100, lastUpdate, null);
        using (LR2SongDBExtended songDb = env.DatabaseScope.OpenSongWrite(env.SongDbPath))
        {
            BmsLibraryDbGateway.EnsureIrDataSchema(songDb);
        }

        BmsLibraryDbGateway gateway = env.CreateGateway();
        Assert.HasCount(2, gateway.LoadIrData(PlayerId));
        gateway.UpsertIrData([new IrData { hash = FirstHash, lr2id = PlayerId, rank = 8, players_num = 100 }]);
        Assert.AreEqual(8, gateway.LoadIrData(PlayerId).Single().rank);
    }

    /// <summary>端末のカルチャに依存せず、末尾のグレゴリオ暦日時と有効行を保存します。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("ja-JP")]
    [DataRow("en-US")]
    [DataRow("de-DE")]
    [DataRow("fr-FR")]
    [DataRow("th-TH")]
    [DataRow("ar-SA")]
    public void PreparedRankingRefresh_UsesInvariantXmlDateAndFields(string cultureName)
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            using var env = TempIrEnvironment.Create();
            var lastUpdate = new DateTime(2026, 4, 2, 13, 14, 15);
            env.WriteCacheXml(FirstHash, lastUpdate.AddHours(1), RankingXml(lastUpdate,
                Row(PlayerId, pg: 100, gr: 50), Row(4, pg: 120, gr: 10), Row(5, pg: 120, gr: 11)));
            BmsLibraryIrService.IrCacheRefreshPlan plan = new BmsLibraryIrService(1)
                .PrepareRankingScoresRefreshPlanForLibrary(PlayerId, env.ScoreDbPath, env.CreateGateway());

            Assert.AreEqual(new Lr2IrRanking(2, 3, lastUpdate), plan.RankingsByHash[FirstHash]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    /// <summary>末尾日時が空・不正の場合はファイル時刻を使い、開始タグが完全一致しない従来のXMLも読みます。</summary>
    [TestMethod]
    public void PreparedRankingRefresh_UsesCacheWriteTimeAndParsesScoreWithAttributes()
    {
        using var env = TempIrEnvironment.Create();
        var cacheUpdate = new DateTime(2026, 4, 2, 13, 14, 15);
        env.WriteCacheXml(FirstHash, cacheUpdate, RankingXml(null, Row(PlayerId, pg: 500)) + "\0");
        env.WriteCacheXml(SecondHash, cacheUpdate, RankingXml(null, Row(PlayerId, pg: 500))
            .Replace("<lastupdate></lastupdate>", "<lastupdate>invalid</lastupdate>", StringComparison.Ordinal));
        env.WriteCacheXml(ThirdHash, cacheUpdate, "<root>" + Row(PlayerId, pg: 500)
            .Replace("<score>", "<score kind=\"ranking\">", StringComparison.Ordinal) + "</root>");

        BmsLibraryIrService.IrCacheRefreshPlan plan = new BmsLibraryIrService()
            .PrepareRankingScoresRefreshPlanForLibrary(PlayerId, env.ScoreDbPath, env.CreateGateway());

        Assert.HasCount(3, plan.RankingsByHash);
        Assert.AreEqual(new Lr2IrRanking(1, 1, cacheUpdate), plan.RankingsByHash[FirstHash]);
        Assert.AreEqual(new Lr2IrRanking(1, 1, cacheUpdate), plan.RankingsByHash[SecondHash]);
        Assert.AreEqual(new Lr2IrRanking(1, 1, cacheUpdate), plan.RankingsByHash[ThirdHash]);
    }

    private static void AssertStoredRanking(IrData row, Lr2IrRanking expected, DateTime cacheWriteTime)
    {
        Assert.AreEqual(expected.Rank, row.rank);
        Assert.AreEqual(expected.PlayersNum, row.players_num);
        Assert.AreEqual(expected.LastUpdate, row.lastupdate);
        Assert.AreEqual(cacheWriteTime, row.lastcacheupdate);
    }

    private static string Row(int lr2Id, int pg, int gr = 0)
    {
        return FormattableString.Invariant(
            $"<score><id>{lr2Id}</id><clear>4</clear><notes>1000</notes><combo>900</combo><pg>{pg}</pg><gr>{gr}</gr><minbp>0</minbp></score>");
    }

    private static string RankingXml(DateTime? lastUpdate, params string[] rows)
    {
        return "<root>\n<ranking>\n" + string.Join("\n", rows) + "\n</ranking>\n<lastupdate>"
            + lastUpdate?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "</lastupdate>\n";
    }


    private static BMSScore CreateScore(string hash, ClearType clear, int pg, int gr, int minbp)
    {
        return new BMSScore
        {
            hash = hash,
            clear = clear,
            perfect = pg,
            great = gr,
            totalnotes = 1000,
            maxcombo = 900,
            minbp = minbp
        };
    }

    private static void CreateLr2ScoreDb(string scoreDbPath)
    {
        var databaseScope = new ApplicationDatabaseScope();
        Directory.CreateDirectory(Path.GetDirectoryName(scoreDbPath)!);
        using SQLiteConnectionEx connection = databaseScope.OpenProviderConnection(scoreDbPath);
        connection.RunInTransaction(() =>
        {
            connection.CreateTable<BMSScore>();
            connection.CreateTable<LR2ScoreDB.player>();
            connection.Insert(new BMSScore
            {
                hash = "12121212121212121212121212121212",
                clear = ClearType.HARD,
                perfect = 300,
                great = 50,
                totalnotes = 400,
                maxcombo = 350,
                minbp = 20
            });
            connection.Insert(new LR2ScoreDB.player
            {
                id = "player",
                irid = 123
            });
        });
    }

    private static void CreateBeatorajaScoreDb(string scoreDbPath)
    {
        var databaseScope = new ApplicationDatabaseScope();
        Directory.CreateDirectory(Path.GetDirectoryName(scoreDbPath)!);
        using SQLiteConnectionEx connection = databaseScope.OpenProviderConnection(scoreDbPath);
        connection.RunInTransaction(() =>
        {
            connection.Execute(
                "CREATE TABLE score (sha256 TEXT NOT NULL, mode INTEGER, clear INTEGER, epg INTEGER, lpg INTEGER, egr INTEGER, lgr INTEGER, notes INTEGER, combo INTEGER, minbp INTEGER, playcount INTEGER, clearcount INTEGER, PRIMARY KEY(sha256, mode));");
            connection.Execute(
                "INSERT INTO score (sha256, mode, clear, epg, lpg, egr, lgr, notes, combo, minbp, playcount, clearcount) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?);",
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", 0, 2, 100, 20, 30, 10, 200, 180, 5, 7, 3);
        });
    }

    private sealed class TempIrEnvironment : IDisposable
    {
        private readonly TestWorkspace workspace;
        /// <summary>fixtureの実接続と窓口が同じ排他・寿命を共有します。</summary>
        internal ApplicationDatabaseScope DatabaseScope { get; } = new();

        private TempIrEnvironment(TestWorkspace workspace, string rootDirectoryPath, bool legacySchema)
        {
            this.workspace = workspace;
            RootDirectoryPath = rootDirectoryPath;
            SongDbPath = Path.Combine(rootDirectoryPath, "song.db");
            ScoreDbPath = Path.Combine(rootDirectoryPath, "LR2files", "Database", "score.db");
            IrDirectoryPath = Path.Combine(rootDirectoryPath, "Ir");
            Directory.CreateDirectory(Path.GetDirectoryName(ScoreDbPath)!);
            Directory.CreateDirectory(IrDirectoryPath);
            using LR2SongDBExtended songDb = DatabaseScope.OpenSongWrite(SongDbPath);
            if (legacySchema)
            {
                songDb.Execute("""
                    CREATE TABLE ir_data (hash VARCHAR, rank INTEGER, players_num INTEGER, lr2id INTEGER,
                        clear INTEGER, notes INTEGER, combo INTEGER, pg INTEGER, gr INTEGER, minbp INTEGER,
                        average FLOAT, sigma FLOAT, lastupdate BIGINT, lastcacheupdate BIGINT);
                    """);
            }
            BmsLibraryDbGateway.EnsureIrDataSchema(songDb);
        }

        public string RootDirectoryPath { get; }

        public string SongDbPath { get; }

        public string ScoreDbPath { get; }

        public string IrDirectoryPath { get; }

        public static TempIrEnvironment Create(bool legacySchema = false)
        {
            var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            try
            {
                return new TempIrEnvironment(workspace, workspace.RootDirectory, legacySchema);
            }
            catch
            {
                workspace.Dispose();
                throw;
            }
        }

        public BmsLibraryDbGateway CreateGateway()
        {
            return new BmsLibraryDbGateway(DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), SongDbPath, ScoreDbPath);
        }

        public void InsertLegacyRow(string hash, int lr2Id, int rank, int playersNum, DateTime lastUpdate, DateTime? cacheUpdate)
        {
            using SQLiteConnectionEx db = DatabaseScope.OpenProviderConnection(SongDbPath);
            db.Execute("""
                INSERT INTO ir_data (hash, rank, players_num, lr2id, clear, notes, combo, pg, gr, minbp, average, sigma, lastupdate, lastcacheupdate)
                VALUES (?, ?, ?, ?, 4, 1000, 900, 450, 50, 12, 700, 50, ?, ?);
                """, hash, rank, playersNum, lr2Id, lastUpdate, cacheUpdate);
        }

        public string CaptureLegacyRowsExceptUpdated(int lr2Id, string hash)
        {
            using SQLiteConnectionEx db = DatabaseScope.OpenProviderConnection(SongDbPath, SQLiteOpenFlags.ReadOnly);
            return db.ExecuteScalar<string>("""
                SELECT group_concat(value, ';') FROM (
                    SELECT quote(hash)||','||quote(rank)||','||quote(players_num)||','||quote(lr2id)||','
                        ||quote(clear)||','||quote(notes)||','||quote(combo)||','||quote(pg)||','||quote(gr)||','
                        ||quote(minbp)||','||quote(average)||','||quote(sigma)||','||quote(lastupdate)||','||quote(lastcacheupdate) AS value
                    FROM ir_data WHERE lr2id != ? OR hash != ? ORDER BY lr2id, hash);
                """, lr2Id, hash);
        }

        public void WriteCacheXml(string hash, DateTime fileWriteTime, string xml)
        {
            string path = Path.Combine(IrDirectoryPath, hash + ".xml");
            File.WriteAllText(path, xml, Encoding.GetEncoding("shift_jis"));
            File.SetLastWriteTime(path, fileWriteTime);
        }

        public void Dispose()
        {
            workspace.Dispose();
        }
    }
}
