using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using SQLite;

namespace BeMusicSeeker.Tests;

/// <summary>BMZの実プロファイルとSQLiteを使い、通常選曲キーと共通成績への投影を確認します。</summary>
[TestClass]
public sealed class BmzScoreDbLoaderTests
{
    /// <summary>最新の譜面解析で通常ベストと回数を解決し、整数境界の達成率を成績と一覧表示に正確に反映します。</summary>
    [TestMethod]
    public void Load_UsesProfileChartKeyAndIndependentBests()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzScoreTestData(workspace);
        using (var writer = new SQLiteConnection(fixture.ScoreDbPath))
        {
            writer.Execute("UPDATE score_best SET ex_score = 58 WHERE chart_sha256 = ?", BmzScoreTestData.ZeroSha256);
        }
        var loader = new BmzScoreDbLoader(new ApplicationDatabaseScope());

        Dictionary<string, BMSScore> scores = loader.Load(ResolveContext(fixture));

        BMSScore best = scores[BmzScoreTestData.ChartSha256.ToUpperInvariant()];
        var snapshot = ChartScoreSnapshot.FromBmsScore(best, "chart.bmson");
        Assert.AreEqual(ClearType.HARD, snapshot.Clear);
        Assert.AreEqual(180, best.score);
        Assert.AreEqual(180, snapshot.Score);
        Assert.AreEqual(120, snapshot.TotalNotes);
        Assert.AreEqual(75, snapshot.Rate);
        Assert.AreEqual(0.75, snapshot.RateDouble);
        Assert.AreEqual(RankType.A, snapshot.Rank);
        Assert.AreEqual(3, snapshot.MinBp);
        Assert.AreEqual(95, snapshot.MaxCombo);
        Assert.AreEqual(12, best.playcount);
        Assert.AreEqual(10, best.clearcount);
        Assert.AreEqual(0, best.perfect);
        Assert.AreEqual(0, best.great);

        BMSScore boundary = scores[BmzScoreTestData.ZeroSha256];
        Assert.AreEqual(29, boundary.rate);
        Assert.AreEqual(29, ChartScoreSnapshot.FromBmsScore(boundary, "chart.bms").Rate);

        var missingChart = ChartScoreSnapshot.FromBmsScore(scores[BmzScoreTestData.MissingChartSha256], "");
        Assert.AreEqual(ClearType.CLEAR, missingChart.Clear);
        Assert.AreEqual(20, missingChart.Score);
        Assert.IsNull(missingChart.TotalNotes);
        Assert.IsNull(missingChart.Rate);
        Assert.IsNull(missingChart.RateDouble);
        Assert.AreEqual(RankType.INVALID, missingChart.Rank);
    }

    /// <summary>混合LN譜面の6設定と、AUTOで単一種のCN・HLNを持つ譜面について、選曲ベストと採点ノーツ数を確認します。</summary>
    [TestMethod]
    public void Load_MixedLongNotesSelectTheProfileBestAndCountScoredEnds()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzScoreTestData(workspace);
        const string mixed = BmzScoreTestData.ChartSha256;
        string cnOnly = new('1', 64);
        string hlnOnly = new('2', 64);
        using (var library = new SQLiteConnection(fixture.LibraryDbPath))
        {
            library.Execute("""
                INSERT INTO charts (sha256, import_version, total_notes, has_undefined_ln, has_defined_ln,
                                    has_defined_cn, has_defined_hcn, has_defined_hln, undefined_ln_pairs,
                                    defined_ln_pairs, defined_cn_pairs, defined_hcn_pairs, defined_hln_pairs)
                VALUES (?, 3, 100, 1, 1, 1, 1, 1, 1, 2, 4, 8, 16),
                       (?, 3, 100, 0, 0, 1, 0, 0, 0, 0, 4, 0, 0),
                       (?, 3, 100, 0, 0, 0, 0, 1, 0, 0, 0, 0, 16)
                """, mixed, cnOnly, hlnOnly);
        }
        using (var scores = new SQLiteConnection(fixture.ScoreDbPath))
        {
            // 同じ譜面の通常ベストには既に AutoCn = 180 と ForceCn = 240 があり、別ルールとBattleの行も競合します。
            scores.Execute("""
                INSERT INTO score_best (chart_sha256, ln_policy, double_option, rule_mode, clear_type,
                                        ex_score, bp, cb, max_combo, play_count, clear_count)
                VALUES (?, 'AutoLn', 'Off', 'Beatoraja', 'Normal', 101, 1, 1, 10, 1, 1),
                       (?, 'AutoHcn', 'Off', 'Beatoraja', 'Normal', 102, 1, 1, 10, 1, 1),
                       (?, 'ForceLn', 'Off', 'Beatoraja', 'Normal', 103, 1, 1, 10, 1, 1),
                       (?, 'ForceHcn', 'Off', 'Beatoraja', 'Normal', 104, 1, 1, 10, 1, 1),
                       (?, 'ForceCn', 'Off', 'Beatoraja', 'Normal', 105, 1, 1, 10, 1, 1),
                       (?, 'ForceHln', 'Off', 'Beatoraja', 'Normal', 106, 1, 1, 10, 1, 1),
                       (?, 'AutoLn', 'Off', 'Beatoraja', 'Normal', 107, 1, 1, 10, 1, 1),
                       (?, 'AutoLn', 'Off', 'Beatoraja', 'Normal', 108, 1, 1, 10, 1, 1)
                """, mixed, mixed, mixed, mixed, cnOnly, hlnOnly, cnOnly, hlnOnly);
        }

        // BMZ 68320d6f の ln_policy.rs に従い、基礎100に終点を加算します。
        // AUTO LNは定義済みCN・HCNの12、AUTO CN・HCNは未定義も含む13、強制CN・HCNは全31終点が対象です。
        (string Setting, string Sha256, int ExScore, int TotalNotes)[] cases =
        [
            ("auto_ln", mixed, 101, 112), ("auto_cn", mixed, 180, 113), ("auto_hcn", mixed, 102, 113),
            ("force_ln", mixed, 103, 100), ("force_cn", mixed, 240, 131), ("force_hcn", mixed, 104, 131),
            // AUTOで明示種が一つならその種の強制キーを使い、CNの終点4個だけが加点対象です。
            ("auto_ln", cnOnly, 105, 104), ("auto_ln", hlnOnly, 106, 100)
        ];
        string profilePath = Path.Combine(fixture.DataDirectory, "profiles", BmzScoreTestData.ProfileId, "profile.toml");
        var loader = new BmzScoreDbLoader(new ApplicationDatabaseScope());
        foreach ((string? setting, string? sha256, int exScore, int totalNotes) in cases)
        {
            File.WriteAllText(profilePath, $"[play]\nrule_mode = \"Beatoraja\"\nln_mode_policy = \"{setting}\"\n");
            BMSScore best = loader.Load(ResolveContext(fixture))[sha256];
            var projection = ChartScoreSnapshot.FromBmsScore(best, "chart.bmson");
            Assert.AreEqual(exScore, projection.Score, setting);
            Assert.AreEqual(totalNotes, projection.TotalNotes, setting);
        }
    }

    /// <summary>ランプだけの行と代表ID・適格履歴で裏付けた0を区別し、MD5での複製にも数値の欠損を伝えます。</summary>
    [TestMethod]
    public void Load_ProjectsMissingAndRecordedZeroThroughHashCopy()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzScoreTestData(workspace);
        // 既知の0ノーツと、ライブラリに存在せずノーツ数が不明な譜面を区別します。
        using (var library = new SQLiteConnection(fixture.LibraryDbPath))
        {
            library.Execute("UPDATE charts SET total_notes = 0 WHERE sha256 = ?", BmzScoreTestData.PriorZeroSha256);
        }
        var loader = new BmzScoreDbLoader(new ApplicationDatabaseScope());
        Dictionary<string, BMSScore> scores = loader.Load(ResolveContext(fixture));

        const string md5 = "1ad2def4ef56876b2934bada0dbec41a";
        BMSScore copy = scores[BmzScoreTestData.LampOnlySha256].WithFileHash(md5);
        Assert.AreEqual(md5, copy.hash);
        Assert.AreEqual(1, copy.playcount);
        var lampOnly = ChartScoreSnapshot.FromBmsScore(copy, "chart.bms");
        Assert.AreEqual(ClearType.EASY, lampOnly.Clear);
        Assert.AreEqual(100, lampOnly.TotalNotes);
        Assert.AreEqual(RankType.INVALID, lampOnly.Rank);
        Assert.IsNull(lampOnly.Score);
        Assert.IsNull(lampOnly.MinBp);
        Assert.IsNull(lampOnly.MaxCombo);
        Assert.IsNull(lampOnly.Rate);
        Assert.IsNull(lampOnly.RateDouble);

        var zero = ChartScoreSnapshot.FromBmsScore(scores[BmzScoreTestData.ZeroSha256], "chart.bms");
        Assert.AreEqual(ClearType.FAILED, zero.Clear);
        Assert.AreEqual(0, zero.Score);
        Assert.AreEqual(0, zero.MinBp);
        Assert.AreEqual(0, zero.MaxCombo);
        Assert.AreEqual(0, zero.Rate);
        Assert.AreEqual(0.0, zero.RateDouble);
        Assert.AreEqual(RankType.F, zero.Rank);

        var prior = ChartScoreSnapshot.FromBmsScore(
            scores[BmzScoreTestData.PriorZeroSha256].WithFileHash(md5), "chart.bmson");
        Assert.AreEqual(0, prior.Score);
        Assert.AreEqual(0, prior.MinBp);
        Assert.AreEqual(0, prior.MaxCombo);
        Assert.AreEqual(0, prior.TotalNotes);
        Assert.IsNull(prior.Rate);
        Assert.IsNull(prior.RateDouble);
        Assert.AreEqual(RankType.INVALID, prior.Rank);
    }

    /// <summary>ランプなしでも回数付きのプレイと実績0点を検出し、順位だけの譜面は未プレイとします。</summary>
    [TestMethod]
    public void Load_ProjectsPlayedWithoutClearLamp()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzScoreTestData(workspace);
        using (var writer = new SQLiteConnection(fixture.ScoreDbPath))
        {
            writer.Execute("UPDATE score_best SET clear_type = 'NoPlay' WHERE chart_sha256 IN (?, ?)",
                BmzScoreTestData.LampOnlySha256, BmzScoreTestData.ZeroSha256);
            // 実績0点の判定は、回数に依存させず確認します。
            writer.Execute("UPDATE chart_select_counts SET play_count = 0 WHERE chart_sha256 = ?",
                BmzScoreTestData.ZeroSha256);
        }
        var loader = new BmzScoreDbLoader(new ApplicationDatabaseScope());
        Dictionary<string, BMSScore> scores = loader.Load(ResolveContext(fixture));

        var lampOnly = ChartScoreSnapshot.FromBmsScore(scores[BmzScoreTestData.LampOnlySha256], "chart.bms");
        Assert.AreEqual(ClearType.NO_PLAY, lampOnly.Clear);
        Assert.IsTrue(lampOnly.IsPlayed);
        Assert.IsNull(lampOnly.Score);
        var zero = ChartScoreSnapshot.FromBmsScore(scores[BmzScoreTestData.ZeroSha256], "chart.bmson");
        Assert.AreEqual(ClearType.NO_PLAY, zero.Clear);
        Assert.IsTrue(zero.IsPlayed);
        Assert.AreEqual(0, zero.Score);

        var ranking = new Lr2IrRanking(1, 100, new DateTime(2026, 12, 8));
        var ranked = ChartScoreSnapshot.FromBmsScore(null, "chart.bms", ranking);
        Assert.AreEqual(1, ranked.Ranking);
        Assert.IsFalse(ranked.IsPlayed);
        Assert.IsFalse(ChartScoreSnapshot.FromBmsScore(new BMSScore { playcount = 1 }, "chart.bms").IsPlayed);
    }

    /// <summary>正常な空スコアを扱い、空の場合もライブラリの読み取り失敗を伝えます。</summary>
    [TestMethod]
    public void Load_ValidatesLibraryEvenWhenScoresAreEmpty()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzScoreTestData(workspace);
        using (var writer = new SQLiteConnection(fixture.ScoreDbPath))
        {
            writer.Execute("DELETE FROM score_best");
        }
        var databaseScope = new ApplicationDatabaseScope();
        var loader = new BmzScoreDbLoader(databaseScope);
        BmzScoreReadContext context = ResolveContext(fixture);
        Assert.HasCount(0, loader.Load(context));

        using (var writer = new SQLiteConnection(fixture.LibraryDbPath))
        {
            writer.Execute("DROP TABLE charts");
        }

        Assert.ThrowsExactly<SQLiteException>(() => loader.Load(context));
        Assert.AreEqual(0, databaseScope.ActiveConnectionCount);
    }

    /// <summary>書込み側が開いているWALの確定値を読み、DBとWALの内容を変更せず読み取り接続を解放します。</summary>
    [TestMethod]
    public void Load_ReadsCommittedWalWithoutChangingDatabase()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzScoreTestData(workspace);
        using var writer = new SQLiteConnection(fixture.ScoreDbPath);
        Assert.AreEqual("wal", writer.ExecuteScalar<string>("PRAGMA journal_mode=WAL"));
        writer.ExecuteScalar<int>("PRAGMA wal_autocheckpoint=0");
        Assert.AreEqual(1, writer.Execute("""
            UPDATE score_best SET clear_type = 'FullCombo'
            WHERE chart_sha256 = ? AND ln_policy = 'AutoCn' AND double_option = 'Off' AND rule_mode = 'Beatoraja'
            """, BmzScoreTestData.ChartSha256));
        string walPath = fixture.ScoreDbPath + "-wal";
        byte[] mainBefore = ReadSharedFile(fixture.ScoreDbPath);
        byte[] walBefore = ReadSharedFile(walPath);
        byte[] libraryBefore = File.ReadAllBytes(fixture.LibraryDbPath);
        var databaseScope = new ApplicationDatabaseScope();

        Dictionary<string, BMSScore> scores = new BmzScoreDbLoader(databaseScope).Load(ResolveContext(fixture));

        Assert.AreEqual(ClearType.FC, scores[BmzScoreTestData.ChartSha256].clear);
        Assert.AreEqual(0, databaseScope.ActiveConnectionCount);
        CollectionAssert.AreEqual(mainBefore, ReadSharedFile(fixture.ScoreDbPath));
        CollectionAssert.AreEqual(walBefore, ReadSharedFile(walPath));
        CollectionAssert.AreEqual(libraryBefore, File.ReadAllBytes(fixture.LibraryDbPath));
    }

    /// <summary>解決後にDBがなくなった場合は取得失敗を伝え、新しいDBファイルを作りません。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Load_ThrowsWithoutCreatingMissingDatabase(bool missingScoreDb)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzScoreTestData(workspace);
        BmzScoreReadContext context = ResolveContext(fixture);
        string path = missingScoreDb ? fixture.ScoreDbPath : fixture.LibraryDbPath;
        File.Delete(path);
        var databaseScope = new ApplicationDatabaseScope();
        var loader = new BmzScoreDbLoader(databaseScope);

        Assert.ThrowsExactly<SQLiteException>(() => loader.Load(context));

        Assert.IsFalse(File.Exists(path));
        Assert.AreEqual(0, databaseScope.ActiveConnectionCount);
    }

    private static BmzScoreReadContext ResolveContext(BmzScoreTestData fixture)
        => BmzConfigService.CreateReadContext(fixture.DataDirectory, BmzScoreTestData.ProfileId);

    private static byte[] ReadSharedFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
