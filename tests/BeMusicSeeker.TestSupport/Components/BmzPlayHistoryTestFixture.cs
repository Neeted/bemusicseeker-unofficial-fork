using BeMusicSeeker.Models;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>最新成績のBMZ fixtureに、実SQLiteの履歴・外部集計と履歴リプレイを追加します。</summary>
internal sealed class BmzPlayHistoryTestFixture
{
    /// <summary>選択済みプロファイルの識別子です。</summary>
    internal const string ProfileId = BmzScoreTestData.ProfileId;
    /// <summary>同秒の単曲2行と最新ベストが対応する譜面です。</summary>
    internal const string ChartSha256 = BmzScoreTestData.ChartSha256;
    /// <summary>現在はランプだけを持つ譜面です。</summary>
    internal const string LampOnlySha256 = BmzScoreTestData.LampOnlySha256;
    /// <summary>最新EXとBPの真の0を持つ譜面です。</summary>
    internal const string ZeroSha256 = BmzScoreTestData.ZeroSha256;
    /// <summary>以前の正規プレイの真の0を持つ譜面です。</summary>
    internal const string PriorZeroSha256 = BmzScoreTestData.PriorZeroSha256;
    /// <summary>BMZのライブラリに曲長の記録がない譜面です。</summary>
    internal const string MissingChartSha256 = BmzScoreTestData.MissingChartSha256;
    /// <summary>2026年11月26日午前0時のUTC+09境界です。</summary>
    internal static readonly long DayStartEpochSeconds = new DateTimeOffset(2026, 11, 26, 0, 0, 0, TimeSpan.FromHours(9)).ToUnixTimeSeconds();
    /// <summary>翌日のUTC+09境界です。</summary>
    internal static readonly long DayEndEpochSeconds = DayStartEpochSeconds + 86_400;
    /// <summary>テストのローカル日をOSの時刻帯から分離します。</summary>
    internal static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("UTC+09", TimeSpan.FromHours(9), "UTC+09", "UTC+09");

    private const string ReplayRelativePath = "replays/history/fixture-11.toml";

    private readonly BmzScoreTestData score;

    /// <summary>BMZのデータディレクトリです。</summary>
    internal string DataDirectory => score.DataDirectory;
    /// <summary>選択対象プロファイルのscore.dbです。</summary>
    internal string ScoreDbPath => score.ScoreDbPath;
    /// <summary>譜面の採点ノーツ数と曲長を持つlibrary.dbです。</summary>
    internal string LibraryDbPath => score.LibraryDbPath;
    /// <summary>単曲ID 11に対応する倍速リプレイです。</summary>
    internal string ReplayPath => Path.Combine(Path.GetDirectoryName(ScoreDbPath) ?? throw new InvalidOperationException(), ReplayRelativePath);

    /// <summary>ケース所有のworkspaceに上流形式の入力を作成します。実譜面を走査する場合はそのファイル内容のSHA-256を指定できます。</summary>
    internal BmzPlayHistoryTestFixture(TestWorkspace workspace, string chartSha256 = ChartSha256)
    {
        score = new BmzScoreTestData(workspace);
        var scope = new ApplicationDatabaseScope();
        using (SQLiteConnectionEx library = scope.OpenProviderConnection(LibraryDbPath))
        {
            library.Execute("UPDATE charts SET sha256 = ? WHERE sha256 = ?", chartSha256, ChartSha256);
            library.Execute("UPDATE charts SET length_ms = 61500 WHERE sha256 = ? AND import_version = 2", chartSha256);
            library.Execute("UPDATE charts SET length_ms = 7250 WHERE sha256 = ?", ZeroSha256);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(ReplayPath) ?? throw new InvalidOperationException());
        File.WriteAllText(ReplayPath, FormattableString.Invariant($"""
            version = 8
            chart_sha256 = "{chartSha256}"
            ln_policy = "AutoCn"
            played_at = {DayStartEpochSeconds}
            freq_semitones = 12
            events = []
            """));

        using SQLiteConnectionEx db = scope.OpenProviderConnection(ScoreDbPath);
        if (chartSha256 != ChartSha256)
        {
            db.Execute("UPDATE score_history SET chart_sha256 = ? WHERE chart_sha256 = ?", chartSha256, ChartSha256);
            db.Execute("UPDATE score_best SET chart_sha256 = ? WHERE chart_sha256 = ?", chartSha256, ChartSha256);
            db.Execute("UPDATE chart_select_counts SET chart_sha256 = ? WHERE chart_sha256 = ?", chartSha256, ChartSha256);
        }

        // 最新成績のfixtureは別途、外部履歴の採用を検査します。補正対象はこのfixtureの17・18に固定します。
        db.Execute("UPDATE score_history SET source_kind = 'Local' WHERE chart_sha256 = ?", chartSha256);
        CreateHistoryTables(db);
        CreateStatisticsTables(db);
        SeedHistory(db, chartSha256);
        SeedStatistics(db);
    }

    private static void SeedHistory(SQLiteConnectionEx db, string chartSha256)
    {
        db.Execute("""
            INSERT INTO course_scores (id, course_hash, ex_score, max_ex_score, clear_type, gauge_type, gauge_value,
                max_combo, bp, course_failed, course_clear, trophies_json, played_at)
            VALUES (1, ?, 230, 300, 'Hard', 'Hard', 79, 130, 50, 0, 1, '[]', ?)
            """, new string('f', 64), DayStartEpochSeconds + 100);

        InsertHistory(db, 10, chartSha256, DayStartEpochSeconds - 1, "Easy", 1);
        InsertHistory(db, 11, chartSha256, DayStartEpochSeconds, "Hard", 1);
        InsertHistory(db, 12, chartSha256, DayStartEpochSeconds, "Failed", 40);
        InsertHistory(db, 13, chartSha256, DayStartEpochSeconds + 60, "Failed", 12);
        InsertHistory(db, 14, MissingChartSha256, DayStartEpochSeconds + 90, "Failed", 3);
        InsertHistory(db, 15, ZeroSha256, DayStartEpochSeconds + 100, "NoPlay", 9);
        InsertHistory(db, 16, chartSha256, DayEndEpochSeconds, "Normal", 2);
        InsertHistory(db, 17, chartSha256, DayStartEpochSeconds + 120, "Hard", 90, "Lr2");
        InsertHistory(db, 18, chartSha256, DayStartEpochSeconds + 130, "Hard", 70, "Beatoraja");
        InsertHistory(db, 19, chartSha256, DayStartEpochSeconds + 140, "Hard", 500, "Beatoraja");
        InsertHistory(db, 20, chartSha256, DayStartEpochSeconds + 150, "Max", 600);

        db.Execute("""
            UPDATE score_history SET slow_pgreat = 2, fast_great = 3, slow_great = 4, fast_good = 5, slow_good = 6,
                fast_bad = 7, slow_bad = 8, fast_poor = 9, slow_poor = 10, fast_empty_poor = 11, slow_empty_poor = 12,
                ex_score = 13, bp = 57, cb = 34, max_combo = 21, old_clear_type = 'Easy', old_ex_score = 10,
                old_bp = 60, old_max_combo = 18, old_cb = 38, replay_path = ?, arrange = 'Mirror'
            WHERE id = 11
            """, ReplayRelativePath);
        db.Execute("""
            UPDATE score_history SET ex_score = 80, bp = 7, cb = 7, max_combo = 21, old_clear_type = 'Hard',
                old_ex_score = 180, old_bp = 2, old_max_combo = 99, old_cb = 2
            WHERE id = 12
            """);
        db.Execute("UPDATE score_history SET rule_mode = 'Dx', double_option = 'Battle', applied_double_option = 'Battle', normal_best_eligible = 0 WHERE id = 13");
        db.Execute("""
            UPDATE score_history SET ln_policy = 'ForceLn', ex_score = 6, bp = 117, cb = 117, max_combo = 3,
                old_clear_type = 'Normal', old_ex_score = 20, old_bp = 4, old_cb = 3, old_max_combo = 7
            WHERE id = 14
            """);
        db.Execute("UPDATE score_history SET course_score_id = 1 WHERE id = 15");
        db.Execute("UPDATE score_history SET normal_best_eligible = 0 WHERE id = 19");
        db.Execute("UPDATE score_history SET autoplay = 1 WHERE id = 20");
        db.Execute("""
            INSERT INTO score_kaleid_plays (score_history_id, evidence_json) VALUES
                (11, '{"ended_at":62000000,"manually_stopped":false,"finished_early":false}'),
                (12, '{"ended_at":61500000,"manually_stopped":false,"finished_early":false}'),
                (13, '{"ended_at":10750000,"manually_stopped":true,"finished_early":false}'),
                (15, '{"ended_at":10750000,"manually_stopped":true,"finished_early":false}')
            """);
        db.Execute("""
            INSERT INTO imported_chart_details (history_id, mode, aggregate_row, date) VALUES (17, 0, 1, 0), (18, 0, 0, ?)
            """, DayStartEpochSeconds + 130);
        db.Execute("""
            INSERT INTO score_history_sources (score_history_id, source, provider, account_id, remote_score_id, imported_at)
            VALUES (17, 'score_db_aggregate', 'Lr2', '', 'aggregate-17', ?),
                   (18, 'scoredatalog', 'Beatoraja', '', 'individual-18', ?)
            """, DayStartEpochSeconds + 120, DayStartEpochSeconds + 130);
        db.Execute("""
            INSERT INTO imported_best_updates (target_kind, target_hash, source_kind, source_mode, ln_policy, rule_mode,
                played_at, old_clear, new_clear, old_ex, new_ex, old_combo, new_combo, old_bp, new_bp)
            VALUES ('chart', ?, 'Beatoraja', 0, 'AutoCn', 'Beatoraja', ?, 5, 6, 210, 230, 60, 90, 20, 1)
            """, chartSha256, DayStartEpochSeconds + 200);
        db.Execute("""
            INSERT INTO score_unrecorded_plays (chart_sha256, ln_policy, double_option, rule_mode, played_at)
            VALUES (?, 'AutoCn', 'Off', 'Beatoraja', ?)
            """, LampOnlySha256, DayStartEpochSeconds + 300);
    }

    private static void InsertHistory(SQLiteConnectionEx db, long id, string sha256, long playedAt, string clear, int fastPg, string source = "Local")
    {
        db.Execute("""
            INSERT INTO score_history (id, chart_sha256, ln_policy, played_at, clear_type, gauge_type, total_notes,
                ex_score, bp, cb, max_combo, fast_pgreat, slow_pgreat, fast_great, slow_great, fast_good, slow_good,
                fast_bad, slow_bad, fast_poor, slow_poor, fast_empty_poor, slow_empty_poor, gauge_option, replay_path, source_kind)
            VALUES (?, ?, 'AutoCn', ?, ?, 'Hard', 120, 0, 0, 0, 0, ?, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 'Default', '', ?)
            """, id, sha256, playedAt, clear, fastPg, source);
    }

    private static void SeedStatistics(SQLiteConnectionEx db)
    {
        db.Execute("""
            INSERT INTO player_stats VALUES (1, 40, 20, 1000, 115, 200, 100, 70, 60, 40, 30, 20, 16, 12, 16, 18, 18, 0)
            """);
        db.Execute("""
            INSERT INTO imported_player_stats VALUES (1, 12, 10, 240, 90, 100, 50, 20, 20, 10, 6, 5, 6, 3, 4, 3, 3, 0)
            """);
        db.Execute("INSERT INTO imported_lr2_player VALUES (1, 9, 6, 3, 190, 85, 90, 50, 20, 6, 4)");
        db.Execute("""
            INSERT INTO imported_daily_stats VALUES
                (?, 9, 7, 200, 70, 90, 47, 20, 20, 10, 6, 5, 5, 3, 3, 0, 0),
                (?, 12, 10, 240, 90, 100, 50, 20, 20, 10, 6, 5, 6, 3, 4, 3, 3)
            """, DayStartEpochSeconds - 86_400, DayStartEpochSeconds);
    }

    private static void CreateStatisticsTables(SQLiteConnectionEx db)
    {
        const string counters = """
            id INTEGER PRIMARY KEY CHECK (id = 1), play_count INTEGER NOT NULL, clear_count INTEGER NOT NULL,
            playtime_seconds INTEGER NOT NULL, max_combo INTEGER NOT NULL,
            fast_pgreat INTEGER NOT NULL, slow_pgreat INTEGER NOT NULL, fast_great INTEGER NOT NULL, slow_great INTEGER NOT NULL,
            fast_good INTEGER NOT NULL, slow_good INTEGER NOT NULL, fast_bad INTEGER NOT NULL, slow_bad INTEGER NOT NULL,
            fast_poor INTEGER NOT NULL, slow_poor INTEGER NOT NULL, fast_empty_poor INTEGER NOT NULL, slow_empty_poor INTEGER NOT NULL,
            updated_at INTEGER NOT NULL
            """;
        db.Execute($"CREATE TABLE player_stats ({counters})");
        db.Execute($"CREATE TABLE imported_player_stats ({counters})");
        db.Execute("""
            CREATE TABLE imported_lr2_player (
                id INTEGER PRIMARY KEY CHECK (id = 1), plays INTEGER NOT NULL, clears INTEGER NOT NULL, fails INTEGER NOT NULL,
                seconds INTEGER NOT NULL, maxcombo INTEGER NOT NULL, perfect INTEGER NOT NULL, great INTEGER NOT NULL,
                good INTEGER NOT NULL, bad INTEGER NOT NULL, poor INTEGER NOT NULL)
            """);
        db.Execute("""
            CREATE TABLE imported_daily_stats (
                day INTEGER PRIMARY KEY, plays INTEGER NOT NULL, clears INTEGER NOT NULL, seconds INTEGER NOT NULL,
                maxcombo INTEGER NOT NULL, epg INTEGER NOT NULL, lpg INTEGER NOT NULL, egr INTEGER NOT NULL, lgr INTEGER NOT NULL,
                egd INTEGER NOT NULL, lgd INTEGER NOT NULL, ebd INTEGER NOT NULL, lbd INTEGER NOT NULL,
                epr INTEGER NOT NULL, lpr INTEGER NOT NULL, ems INTEGER NOT NULL, lms INTEGER NOT NULL)
            """);
        db.Execute("""
            CREATE VIEW imported_daily_deltas AS SELECT day,
                MAX(0, plays-LAG(plays,1,plays) OVER (ORDER BY day)) AS plays,
                MAX(0, clears-LAG(clears,1,clears) OVER (ORDER BY day)) AS clears,
                MAX(0, seconds-LAG(seconds,1,seconds) OVER (ORDER BY day)) AS seconds,
                MAX(0, epg-LAG(epg,1,epg) OVER (ORDER BY day)) AS epg,
                MAX(0, lpg-LAG(lpg,1,lpg) OVER (ORDER BY day)) AS lpg,
                MAX(0, egr-LAG(egr,1,egr) OVER (ORDER BY day)) AS egr,
                MAX(0, lgr-LAG(lgr,1,lgr) OVER (ORDER BY day)) AS lgr,
                MAX(0, egd-LAG(egd,1,egd) OVER (ORDER BY day)) AS egd,
                MAX(0, lgd-LAG(lgd,1,lgd) OVER (ORDER BY day)) AS lgd,
                MAX(0, ebd-LAG(ebd,1,ebd) OVER (ORDER BY day)) AS ebd,
                MAX(0, lbd-LAG(lbd,1,lbd) OVER (ORDER BY day)) AS lbd,
                MAX(0, epr-LAG(epr,1,epr) OVER (ORDER BY day)) AS epr,
                MAX(0, lpr-LAG(lpr,1,lpr) OVER (ORDER BY day)) AS lpr,
                MAX(0, ems-LAG(ems,1,ems) OVER (ORDER BY day)) AS ems,
                MAX(0, lms-LAG(lms,1,lms) OVER (ORDER BY day)) AS lms
            FROM imported_daily_stats
            """);
    }

    private static void CreateHistoryTables(SQLiteConnectionEx db)
    {
        db.Execute("""
            CREATE TABLE IF NOT EXISTS course_scores (
                id INTEGER PRIMARY KEY, course_hash TEXT NOT NULL, source TEXT NOT NULL DEFAULT '', course_key TEXT NOT NULL DEFAULT '',
                title TEXT NOT NULL DEFAULT '', kind TEXT NOT NULL DEFAULT '', constraints_json TEXT NOT NULL DEFAULT '{}',
                chart_sha256s_json TEXT NOT NULL DEFAULT '[]', ex_score INTEGER NOT NULL, max_ex_score INTEGER NOT NULL,
                clear_type TEXT NOT NULL, gauge_type TEXT NOT NULL, gauge_value REAL NOT NULL, max_combo INTEGER NOT NULL, bp INTEGER NOT NULL,
                course_failed INTEGER NOT NULL, course_clear INTEGER NOT NULL, arrange TEXT NOT NULL DEFAULT 'Normal',
                trophies_json TEXT NOT NULL, played_at INTEGER NOT NULL, rule_mode TEXT NOT NULL DEFAULT 'Beatoraja',
                ln_policy TEXT NOT NULL DEFAULT 'ForceLn', replay_only INTEGER NOT NULL DEFAULT 0,
                replay_source_kind TEXT NOT NULL DEFAULT 'Local', replay_source_path TEXT NOT NULL DEFAULT '',
                replay_source_fingerprint TEXT NOT NULL DEFAULT '')
            """);
        db.Execute("""
            CREATE TABLE score_kaleid_plays (
                score_history_id INTEGER PRIMARY KEY REFERENCES score_history (id) ON DELETE CASCADE, evidence_json TEXT NOT NULL)
            """);
        db.Execute("""
            CREATE TABLE score_history_sources (
                id INTEGER PRIMARY KEY, score_history_id INTEGER NOT NULL REFERENCES score_history (id) ON DELETE CASCADE,
                source TEXT NOT NULL, provider TEXT NOT NULL, account_id TEXT NOT NULL, remote_score_id TEXT NOT NULL,
                verification TEXT NOT NULL DEFAULT '', server_received_at INTEGER NOT NULL DEFAULT 0, imported_at INTEGER NOT NULL,
                UNIQUE(source, provider, account_id, remote_score_id))
            """);
        db.Execute("""
            CREATE TABLE imported_chart_details (
                history_id INTEGER NOT NULL REFERENCES score_history (id) ON DELETE CASCADE, mode INTEGER NOT NULL,
                aggregate_row INTEGER NOT NULL, date INTEGER NOT NULL, avg_us INTEGER, trophy TEXT, op_history INTEGER,
                best_gauge INTEGER, clear_db INTEGER, clear_sd INTEGER, clear_ex INTEGER,
                PRIMARY KEY(history_id,mode,aggregate_row,date)) WITHOUT ROWID
            """);
        db.Execute("""
            CREATE TABLE imported_play_counts (
                target_kind TEXT NOT NULL, target_hash TEXT NOT NULL, source_kind TEXT NOT NULL, source_key TEXT NOT NULL,
                source_mode INTEGER NOT NULL, ln_policy TEXT NOT NULL, rule_mode TEXT NOT NULL, double_option TEXT NOT NULL,
                play_count INTEGER NOT NULL, clear_count INTEGER NOT NULL, played_at INTEGER NOT NULL,
                chart_history_id INTEGER REFERENCES score_history (id) ON DELETE CASCADE,
                course_score_id INTEGER REFERENCES course_scores (id) ON DELETE CASCADE,
                CHECK ((target_kind='chart' AND chart_history_id IS NOT NULL AND course_score_id IS NULL)
                    OR (target_kind='course' AND course_score_id IS NOT NULL AND chart_history_id IS NULL)),
                PRIMARY KEY(target_kind,target_hash,source_kind,source_key,source_mode)) WITHOUT ROWID
            """);
        db.Execute("""
            CREATE TABLE imported_log_count_origins (
                target_kind TEXT NOT NULL, target_hash TEXT NOT NULL, source_kind TEXT NOT NULL, source_key TEXT NOT NULL,
                source_mode INTEGER NOT NULL, PRIMARY KEY(target_kind,target_hash,source_kind,source_key,source_mode),
                FOREIGN KEY(target_kind,target_hash,source_kind,source_key,source_mode) REFERENCES imported_play_counts
                    (target_kind,target_hash,source_kind,source_key,source_mode) ON DELETE CASCADE) WITHOUT ROWID
            """);
        db.Execute("""
            CREATE TABLE imported_best_updates (
                target_kind TEXT NOT NULL, target_hash TEXT NOT NULL, source_kind TEXT NOT NULL, source_mode INTEGER NOT NULL,
                ln_policy TEXT NOT NULL, rule_mode TEXT NOT NULL, played_at INTEGER NOT NULL, old_clear INTEGER NOT NULL,
                new_clear INTEGER NOT NULL, old_ex INTEGER NOT NULL, new_ex INTEGER NOT NULL, old_combo INTEGER NOT NULL,
                new_combo INTEGER NOT NULL, old_bp INTEGER, new_bp INTEGER, old_avg_us INTEGER, new_avg_us INTEGER)
            """);
        db.Execute("""
            CREATE TABLE score_unrecorded_plays (
                chart_sha256 TEXT NOT NULL, ln_policy TEXT NOT NULL, double_option TEXT NOT NULL, rule_mode TEXT NOT NULL,
                played_at INTEGER NOT NULL, PRIMARY KEY(chart_sha256,ln_policy,double_option,rule_mode))
            """);
    }
}
