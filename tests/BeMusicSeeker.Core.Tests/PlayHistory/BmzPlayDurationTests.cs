using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class BmzPlayDurationTests
{
    /// <summary>
    /// 自然完走の曲長、停止時の位置と曲末尾の上限、FAILED・NoPlayコースの終了記録を区別し、
    /// 旧記録の欠損や曲頭の0秒を不当に補完しないことを確認する。
    /// </summary>
    [TestMethod]
    [DataRow(120_999L, 10_750_000L, false, false, false, 120, DisplayName = "自然完走は曲長")]
    [DataRow(120_000L, 10_750_000L, true, false, false, 10, DisplayName = "記録された途中停止")]
    [DataRow(30_000L, 39_000_000L, true, false, false, 30, DisplayName = "途中停止は曲末尾で上限")]
    [DataRow(120_000L, 0L, true, false, false, 0, DisplayName = "曲頭の停止は既知の0秒")]
    [DataRow(0L, null, false, false, false, 0, DisplayName = "曲長0は既知")]
    [DataRow(120_000L, 59_750_000L, false, true, false, 59, DisplayName = "途中FAILEDは終了位置")]
    [DataRow(120_000L, 123_750_000L, false, true, false, 120, DisplayName = "末尾に届いたFAILEDは曲長")]
    [DataRow(null, 10_750_000L, true, false, false, 10, DisplayName = "曲末尾不明の停止は位置のみ")]
    [DataRow(null, 10_750_000L, false, true, false, 10, DisplayName = "曲末尾不明のFAILEDは位置のみ")]
    [DataRow(120_000L, null, false, true, false, null, DisplayName = "終了位置を持たない旧FAILEDは欠損")]
    [DataRow(null, null, true, false, false, null, DisplayName = "位置を持たない途中停止は欠損")]
    [DataRow(null, 10_750_000L, false, false, false, null, DisplayName = "自然完走は曲長が不明なら欠損")]
    [DataRow(120_000L, 10_750_000L, false, false, true, 10, DisplayName = "NoPlayのコース各曲は終了位置")]
    [DataRow(120_000L, 123_750_000L, false, false, true, 120, DisplayName = "末尾に届いたNoPlayコース各曲は曲長")]
    [DataRow(120_000L, null, false, false, true, null, DisplayName = "終了位置を持たないNoPlayコース各曲は欠損")]
    public void Estimate_UsesDurationEvidence(long? lengthMs, long? endedAtUs, bool recordedStop,
        bool failed, bool courseResultAmbiguous, int? expectedSeconds)
    {
        int? actual = BmzPlayDuration.Estimate(string.Empty, string.Empty, lengthMs, endedAtUs,
            recordedStop, failed, courseResultAmbiguous);
        Assert.AreEqual(expectedSeconds, actual);
    }

    /// <summary>
    /// 同じ譜面でも当該プレイのファイルから速度を個別に読み、
    /// +3はBMZの119%へ丸めてから秒未満を落とし、+12は実時間を半分にする。
    /// </summary>
    [TestMethod]
    public void Estimate_AppliesEachRecordedSpeedBeforeRoundingDown()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string profile = workspace.RootDirectory;
        Directory.CreateDirectory(Path.Combine(profile, "replay"));
        const string sameChart = """
            version = 8
            chart_sha256 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            """;
        File.WriteAllText(Path.Combine(profile, "replay", "first.toml"), sameChart + """

            played_at = 1767229200
            freq_semitones = +3

            [[events]]
            time = 1000
            lane = "Key1"
            kind = "Press"
            device_kind = "Keyboard"
            """);
        File.WriteAllText(Path.Combine(profile, "replay", "second.toml"), sameChart + """

            played_at = 1767229201
            freq_semitones = 12
            events = []
            """);
        File.WriteAllText(Path.Combine(profile, "replay", "clamped.toml"), "events = []\nfreq_semitones = 18");

        Assert.AreEqual<int?>(8, BmzPlayDuration.Estimate(profile, "replay/first.toml", 10_709, null, false, false, false));
        Assert.AreEqual<int?>(5, BmzPlayDuration.Estimate(profile, "replay/second.toml", 30_000, 10_750_000, true, false, false));
        Assert.AreEqual<int?>(5, BmzPlayDuration.Estimate(profile, "replay/clamped.toml", 10_709, null, false, false, false));
    }

    /// <summary>
    /// 当該プレイのファイルが欠損し、別リプレイやプロファイル設定、TOMLの階層違い、プロファイル外に
    /// 速度だけが記録されている場合に、別の速度で過去の演奏時間を換算する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void Estimate_UsesNormalSpeedWhenTheExactReplayHasNoRootSpeed()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string profile = Path.Combine(workspace.RootDirectory, "profile");
        Directory.CreateDirectory(profile);
        string outside = Path.Combine(workspace.RootDirectory, "outside.toml");
        File.WriteAllText(outside, "freq_semitones = 12");
        File.WriteAllText(Path.Combine(profile, "profile.toml"), "[play]\nfreq_semitones = -12");
        File.WriteAllText(Path.Combine(profile, "other.toml"), "freq_semitones = 12");
        File.WriteAllText(Path.Combine(profile, "nested.toml"), """
            # freq_semitones = 12
            metadata = { freq_semitones = 12 }
            [[events]]
            freq_semitones = -12
            """);
        File.WriteAllText(Path.Combine(profile, "invalid.toml"), "freq_semitones = just invalid");

        foreach (string path in new[] { string.Empty, "missing.toml", "nested.toml", "invalid.toml", "../outside.toml", outside })
        {
            Assert.AreEqual<int?>(10, BmzPlayDuration.Estimate(profile, path, 10_709, null, false, false, false), path);
        }
    }

    /// <summary>
    /// 対象なし・算出根拠のないプレイだけ・算出できる0秒・既知未知の混在を区別し、
    /// 有限期間が保存済み全期間の0秒や期間外の時間を流用する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void FiniteTotals_SumAvailableDurationsAndDistinguishMissingFromZero()
    {
        var databaseScope = new ApplicationDatabaseScope();
        using SQLiteConnectionEx db = databaseScope.OpenProviderConnection(":memory:");
        db.Execute("""
            CREATE TABLE player_stats (
                id INTEGER PRIMARY KEY, play_count INTEGER, playtime_seconds INTEGER,
                fast_pgreat INTEGER DEFAULT 0, slow_pgreat INTEGER DEFAULT 0,
                fast_great INTEGER DEFAULT 0, slow_great INTEGER DEFAULT 0,
                fast_good INTEGER DEFAULT 0, slow_good INTEGER DEFAULT 0,
                fast_bad INTEGER DEFAULT 0, slow_bad INTEGER DEFAULT 0,
                fast_poor INTEGER DEFAULT 0, slow_poor INTEGER DEFAULT 0,
                fast_empty_poor INTEGER DEFAULT 0, slow_empty_poor INTEGER DEFAULT 0
            )
            """);
        db.Execute("INSERT INTO player_stats (id, play_count, playtime_seconds) VALUES (1, 0, 0)");
        db.Execute("CREATE TABLE imported_player_stats AS SELECT * FROM player_stats WHERE 0");
        db.Execute("CREATE TABLE imported_lr2_player (plays INTEGER, seconds INTEGER, perfect INTEGER, great INTEGER, good INTEGER, bad INTEGER, poor INTEGER)");
        db.Execute("CREATE TABLE score_history AS SELECT *, '' AS source_kind, 0 AS normal_best_eligible FROM player_stats WHERE 0");
        db.Execute("""
            CREATE VIEW imported_daily_deltas AS
            SELECT 0 AS day, 0 AS plays, 0 AS seconds,
                   0 AS epg, 0 AS lpg, 0 AS egr, 0 AS lgr, 0 AS egd, 0 AS lgd,
                   0 AS ebd, 0 AS lbd, 0 AS epr, 0 AS lpr, 0 AS ems, 0 AS lms
            WHERE 0
            """);
        var statistics = BmzPlayHistoryStatistics.Load(db,
            [new(10, 3, null), new(11, 5, 0), new(12, 7, 18), new(13, 11, 42)]);

        Assert.AreEqual<long?>(0, statistics.GetTotals(null, null).PlaytimeSeconds);
        Assert.AreEqual<long?>(0, statistics.GetTotals(8, 10).PlaytimeSeconds);
        Assert.IsNull(statistics.GetTotals(10, 11).PlaytimeSeconds);
        Assert.AreEqual<long?>(0, statistics.GetTotals(10, 12).PlaytimeSeconds);
        Assert.AreEqual<long?>(18, statistics.GetTotals(10, 13).PlaytimeSeconds);
    }
}
