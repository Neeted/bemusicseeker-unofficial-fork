using BeMusicSeeker.TestSupport.Files;
using SQLite;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>承認済みの組合せで保存したBMZ PlayerのプロファイルとSQLiteデータをケースの領域内に作ります。</summary>
public sealed class BmzScoreTestData
{
    /// <summary>テストで参照するプロファイルの識別子です。</summary>
    public const string ProfileId = "seeker-test";

    /// <summary>異なるルール・LN区分・DOUBLE区分に競合するベストを持つ譜面です。</summary>
    public const string ChartSha256 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    /// <summary>ランプだけ保存されている譜面です。</summary>
    public const string LampOnlySha256 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    /// <summary>ベストの代表履歴IDを持ち、各数値が0の譜面です。</summary>
    public const string ZeroSha256 = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    /// <summary>代表履歴IDを持たず、適格な履歴に各数値が0である根拠が残る譜面です。</summary>
    public const string PriorZeroSha256 = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";

    /// <summary>スコアDBだけに存在する譜面です。</summary>
    public const string MissingChartSha256 = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";

    /// <summary>config.tomlとlibrary.dbが置かれるデータフォルダです。</summary>
    public string DataDirectory { get; }

    /// <summary>テストプロファイルのscore.dbです。</summary>
    public string ScoreDbPath { get; }

    /// <summary>データフォルダのlibrary.dbです。</summary>
    public string LibraryDbPath { get; }

    /// <summary>実ファイルを専有領域に準備し、SQLiteの接続を閉じて返します。</summary>
    public BmzScoreTestData(TestWorkspace workspace)
    {
        DataDirectory = workspace.GetPath("bmz");
        string profileDirectory = Path.Combine(DataDirectory, "profiles", ProfileId);
        Directory.CreateDirectory(profileDirectory);
        File.WriteAllText(Path.Combine(DataDirectory, "config.toml"), $"active_profile = \"{ProfileId}\"\n");
        File.WriteAllText(Path.Combine(profileDirectory, "profile.toml"), $$"""
            version = 1
            id = "{{ProfileId}}"
            display_name = "Seeker Test"

            [play]
            rule_mode = "Beatoraja"
            ln_mode_policy = "auto_cn"
            additional_rules = ["Dx", "Lr2Oraja"]
            """);

        LibraryDbPath = Path.Combine(DataDirectory, "library.db");
        using (var library = new SQLiteConnection(LibraryDbPath))
        {
            library.Execute("""
                CREATE TABLE charts (
                    id INTEGER PRIMARY KEY, sha256 TEXT NOT NULL, total_notes INTEGER NOT NULL, length_ms INTEGER,
                    import_version INTEGER NOT NULL DEFAULT 2,
                    has_undefined_ln INTEGER NOT NULL DEFAULT 0, has_defined_ln INTEGER NOT NULL DEFAULT 0,
                    has_defined_cn INTEGER NOT NULL DEFAULT 0, has_defined_hcn INTEGER NOT NULL DEFAULT 0,
                    has_defined_hln INTEGER NOT NULL DEFAULT 0, undefined_ln_pairs INTEGER NOT NULL DEFAULT 0,
                    defined_ln_pairs INTEGER NOT NULL DEFAULT 0, defined_cn_pairs INTEGER NOT NULL DEFAULT 0,
                    defined_hcn_pairs INTEGER NOT NULL DEFAULT 0, defined_hln_pairs INTEGER NOT NULL DEFAULT 0
                )
                """);
            library.Execute("CREATE INDEX idx_charts_sha256 ON charts(sha256)");
            library.Execute("""
                INSERT INTO charts (sha256, total_notes, length_ms, import_version, has_undefined_ln, undefined_ln_pairs)
                VALUES (?, 80, 90000, 1, 1, 5)
                """, ChartSha256);
            library.Execute("""
                INSERT INTO charts (sha256, total_notes, length_ms, has_undefined_ln, has_defined_ln,
                                    has_defined_cn, undefined_ln_pairs, defined_cn_pairs)
                VALUES (?, 100, 100000, 1, 1, 1, 7, 13)
                """, ChartSha256);
            library.Execute("""
                INSERT INTO charts (sha256, total_notes) VALUES (?, 100), (?, 100), (?, 100)
                """, LampOnlySha256, ZeroSha256, PriorZeroSha256);
        }

        ScoreDbPath = Path.Combine(profileDirectory, "score.db");
        using var scores = new SQLiteConnection(ScoreDbPath);
        scores.RunInTransaction(() =>
        {
            CreateScoreSchema(scores);
            InsertHistory(scores, 901, ChartSha256, "AutoCn", "Beatoraja", "Beatoraja");
            InsertHistory(scores, 902, ZeroSha256, "ForceLn", "Beatoraja");
            InsertHistory(scores, 903, PriorZeroSha256, "ForceLn", "");
            InsertHistory(scores, 904, LampOnlySha256, "ForceLn", "Beatoraja", eligible: false);
            InsertHistory(scores, 905, LampOnlySha256, "ForceCn", "Beatoraja");
            InsertHistory(scores, 906, LampOnlySha256, "ForceLn", "Dx");
            InsertHistory(scores, 907, LampOnlySha256, "ForceLn", "Beatoraja", doubleOption: "Battle");

            InsertBest(scores, ChartSha256, "AutoCn", "Off", "Beatoraja", "Hard", 180, 3, 2, 95, 2, 1, 901);
            InsertBest(scores, ChartSha256, "AutoCn", "Off", "Dx", "Max", 240, 0, 0, 120, 5, 5);
            InsertBest(scores, ChartSha256, "ForceCn", "Off", "Beatoraja", "Max", 240, 0, 0, 120, 6, 6);
            InsertBest(scores, ChartSha256, "AutoCn", "Battle", "Beatoraja", "Max", 240, 0, 0, 120, 7, 7);
            InsertBest(scores, LampOnlySha256, "ForceLn", "Off", "Beatoraja", "Easy", 0, 0, 0, 0, 1, 1);
            InsertBest(scores, ZeroSha256, "ForceLn", "Off", "Beatoraja", "Failed", 0, 0, 0, 0, 1, 0, 902);
            InsertBest(scores, PriorZeroSha256, "ForceLn", "Off", "Beatoraja", "Failed", 0, 0, 0, 0, 1, 0);
            InsertBest(scores, MissingChartSha256, "ForceLn", "Off", "Beatoraja", "Normal", 20, 4, 3, 7, 1, 1);
            InsertBest(scores, MissingChartSha256, "AutoCn", "Off", "Beatoraja", "Max", 200, 0, 0, 100, 2, 2);
            scores.Execute("""
                UPDATE chart_select_counts
                SET play_count = 12, clear_count = 10, extra_plays = 10, extra_clears = 9
                WHERE chart_sha256 = ? AND ln_policy = 'AutoCn' AND double_option = 'Off' AND rule_mode = 'Beatoraja'
                """, ChartSha256);
        });
    }

    private static void CreateScoreSchema(SQLiteConnection scores)
    {
        scores.Execute("PRAGMA user_version = 45");
        scores.Execute("""
            CREATE TABLE score_best (
                chart_sha256 TEXT NOT NULL, ln_policy TEXT NOT NULL, double_option TEXT NOT NULL, rule_mode TEXT NOT NULL,
                clear_type TEXT NOT NULL, ex_score INTEGER NOT NULL, bp INTEGER NOT NULL, cb INTEGER NOT NULL,
                max_combo INTEGER NOT NULL, play_count INTEGER NOT NULL, clear_count INTEGER NOT NULL,
                best_score_history_id INTEGER,
                PRIMARY KEY (chart_sha256, ln_policy, double_option, rule_mode)
            )
            """);
        scores.Execute("""
            CREATE TABLE chart_select_counts (
                chart_sha256 TEXT NOT NULL, ln_policy TEXT NOT NULL, double_option TEXT NOT NULL, rule_mode TEXT NOT NULL,
                clear_type TEXT NOT NULL, play_count INTEGER NOT NULL, clear_count INTEGER NOT NULL,
                extra_plays INTEGER NOT NULL DEFAULT 0, extra_clears INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (chart_sha256, ln_policy, double_option, rule_mode)
            ) WITHOUT ROWID
            """);
        scores.Execute("""
            CREATE TRIGGER chart_counts_insert AFTER INSERT ON score_best BEGIN
                INSERT INTO chart_select_counts
                    (chart_sha256, ln_policy, double_option, rule_mode, clear_type, play_count, clear_count)
                VALUES (NEW.chart_sha256, NEW.ln_policy, NEW.double_option, NEW.rule_mode,
                        NEW.clear_type, NEW.play_count, NEW.clear_count);
            END
            """);
        scores.Execute("""
            CREATE TABLE score_history (
                id INTEGER PRIMARY KEY, chart_sha256 TEXT NOT NULL,
                ln_policy TEXT NOT NULL DEFAULT 'ForceLn', double_option TEXT NOT NULL DEFAULT 'Off',
                played_at INTEGER NOT NULL, clear_type TEXT NOT NULL, gauge_type TEXT NOT NULL, gauge_value REAL,
                total_notes INTEGER NOT NULL, ex_score INTEGER NOT NULL, bp INTEGER NOT NULL, cb INTEGER NOT NULL,
                max_combo INTEGER NOT NULL,
                fast_pgreat INTEGER NOT NULL DEFAULT 0, slow_pgreat INTEGER NOT NULL DEFAULT 0,
                fast_great INTEGER NOT NULL DEFAULT 0, slow_great INTEGER NOT NULL DEFAULT 0,
                fast_good INTEGER NOT NULL DEFAULT 0, slow_good INTEGER NOT NULL DEFAULT 0,
                fast_bad INTEGER NOT NULL DEFAULT 0, slow_bad INTEGER NOT NULL DEFAULT 0,
                fast_poor INTEGER NOT NULL DEFAULT 0, slow_poor INTEGER NOT NULL DEFAULT 0,
                fast_empty_poor INTEGER NOT NULL DEFAULT 0, slow_empty_poor INTEGER NOT NULL DEFAULT 0,
                random_seed INTEGER, arrange TEXT NOT NULL DEFAULT 'Normal', gauge_option TEXT NOT NULL,
                rule_mode TEXT NOT NULL DEFAULT 'Beatoraja', assist_mask INTEGER NOT NULL DEFAULT 0,
                autoplay INTEGER NOT NULL DEFAULT 0, device_type TEXT NOT NULL DEFAULT 'keyboard', replay_path TEXT NOT NULL,
                course_score_id INTEGER, old_clear_type TEXT, old_ex_score INTEGER, old_max_combo INTEGER,
                old_bp INTEGER, old_cb INTEGER, source_kind TEXT NOT NULL DEFAULT 'Local',
                arrange_2p TEXT NOT NULL DEFAULT 'Normal', applied_double_option TEXT NOT NULL DEFAULT 'Off',
                seed_scheme TEXT NOT NULL DEFAULT 'legacy_shared_v3', source_min_bp INTEGER,
                normal_best_eligible INTEGER NOT NULL DEFAULT 1
            )
            """);
        scores.Execute("CREATE INDEX idx_score_history_chart_sha256 ON score_history(chart_sha256)");
    }

    private static void InsertBest(SQLiteConnection db, string hash, string lnPolicy, string doubleOption,
        string ruleMode, string clear, int exScore, int bp, int cb, int maxCombo, int plays, int clears, int? historyId = null)
    {
        db.Execute("""
            INSERT INTO score_best (chart_sha256, ln_policy, double_option, rule_mode, clear_type,
                                    ex_score, bp, cb, max_combo, play_count, clear_count, best_score_history_id)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """, hash, lnPolicy, doubleOption, ruleMode, clear, exScore, bp, cb, maxCombo, plays, clears, historyId);
    }

    private static void InsertHistory(SQLiteConnection db, int id, string hash, string lnPolicy, string ruleMode,
        string source = "Local", bool eligible = true, string doubleOption = "Off")
    {
        bool migrated = id == 901;
        db.Execute("""
            INSERT INTO score_history (id, chart_sha256, ln_policy, double_option, rule_mode, played_at, clear_type,
                                       gauge_type, gauge_option, total_notes, ex_score, bp, cb, max_combo,
                                       fast_pgreat, replay_path, source_kind, normal_best_eligible)
            VALUES (?, ?, ?, ?, ?, 1000, ?, 'Normal', 'Normal', ?, ?, ?, ?, ?, ?, '', ?, ?)
            """, id, hash, lnPolicy, doubleOption, ruleMode, migrated ? "Easy" : "Failed", migrated ? 120 : 100,
            migrated ? 180 : 0, migrated ? 20 : 0, migrated ? 15 : 0, migrated ? 80 : 0, migrated ? 90 : 0,
            source, eligible ? 1 : 0);
    }
}
