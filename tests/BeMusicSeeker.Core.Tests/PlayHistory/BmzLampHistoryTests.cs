using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

/// <summary>BMZの実SQLiteに保存された根拠から、過去日の到達値を取得する境界を確認します。</summary>
[TestClass]
public sealed class BmzLampHistoryTests
{
    private const string Chart = BmzScoreTestData.ChartSha256;
    private const string LampOnlyChart = BmzScoreTestData.LampOnlySha256;
    private const string ZeroChart = BmzScoreTestData.ZeroSha256;
    private const string MissingChart = BmzScoreTestData.MissingChartSha256;
    private const long FirstDate = 2_100_000_000;
    private const long ImportedAt = FirstDate + 1000;

    /// <summary>通常ベストと同じルール・LN・DOUBLEの適格な通常およびコース内プレイを読み、ランプとEXを別々に復元します。異なる区分の混入、採点ノーツ数の取り違え、ランプだけの仮のEXを検出します。</summary>
    [TestMethod]
    public void Read_UsesCurrentKeyAndIndependentBestValues()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzPlayHistoryTestFixture(workspace);
        var scope = new ApplicationDatabaseScope();
        using (SQLiteConnectionEx db = scope.OpenProviderConnection(fixture.ScoreDbPath))
        {
            db.Execute("""
                INSERT INTO score_history (id, chart_sha256, ln_policy, double_option, rule_mode,
                    played_at, clear_type, ex_score, course_score_id, normal_best_eligible, autoplay,
                    old_clear_type, old_ex_score, total_notes, gauge_type, gauge_option, bp, cb, max_combo, replay_path)
                VALUES
                    (1000, ?, 'AutoCn', 'Off', 'Beatoraja', ?, 'Failed', 160, NULL, 1, 0, 'Easy', 110, 120, 'Normal', 'Default', 12, 8, 90, ''),
                    (1001, ?, 'AutoCn', 'Off', '', ?, 'Hard', 110, 1, 1, 0, 'Easy', 160, 120, 'Hard', 'Default', 2, 1, 110, ''),
                    (1002, ?, 'AutoCn', 'Off', 'Dx', ?, 'Max', 240, NULL, 1, 0, NULL, NULL, 120, 'Normal', 'Default', 0, 0, 120, ''),
                    (1003, ?, 'AutoCn', 'Battle', 'Beatoraja', ?, 'Max', 240, NULL, 1, 0, NULL, NULL, 120, 'Normal', 'Default', 0, 0, 120, ''),
                    (1004, ?, 'ForceCn', 'Off', 'Beatoraja', ?, 'Max', 240, NULL, 1, 0, NULL, NULL, 120, 'Normal', 'Default', 0, 0, 120, ''),
                    (1005, ?, 'AutoCn', 'Off', 'Beatoraja', ?, 'Max', 240, NULL, 0, 0, NULL, NULL, 120, 'Normal', 'Default', 0, 0, 120, ''),
                    (1006, ?, 'AutoCn', 'Off', 'Beatoraja', ?, 'Max', 240, NULL, 1, 1, NULL, NULL, 120, 'Normal', 'Default', 0, 0, 120, ''),
                    (1007, ?, 'ForceLn', 'Off', 'Beatoraja', ?, 'Failed', 0, NULL, 1, 0, NULL, NULL, 100, 'Normal', 'Default', 100, 99, 0, ''),
                    (1008, ?, 'ForceLn', 'Off', 'Beatoraja', ?, 'Easy', 130, NULL, 1, 0, NULL, NULL, 100, 'Easy', 'Default', 5, 3, 65, ''),
                    (1009, ?, 'AutoCn', 'Off', 'Beatoraja', ?, 'Hard', 200, NULL, 1, 0, NULL, NULL, 100, 'Hard', 'Default', 0, 0, 100, ''),
                    (1010, ?, 'ForceLn', 'Off', 'Beatoraja', ?, 'NoPlay', 18, 1, 1, 0, NULL, NULL, 100, 'Normal', 'Default', 0, 0, 9, '')
                """,
                Chart, FirstDate, Chart, FirstDate + 1, Chart, FirstDate + 2, Chart, FirstDate + 3,
                Chart, FirstDate + 4, Chart, FirstDate + 5, Chart, FirstDate + 6,
                ZeroChart, FirstDate + 7, MissingChart, FirstDate + 8, MissingChart, FirstDate + 9,
                ZeroChart, FirstDate + 11);
            db.Execute("""
                INSERT INTO score_unrecorded_plays (chart_sha256, ln_policy, double_option, rule_mode, played_at)
                VALUES (?, 'ForceLn', 'Off', 'Beatoraja', ?)
                """, LampOnlyChart, FirstDate + 10);
        }

        BmzLampObservation[] observations = ReadObservations(fixture, scope);

        CollectionAssert.AreEquivalent(new BmzLampObservation[]
        {
            new(Chart, FirstDate, ClearType.EASY, 160, 120),
            new(Chart, FirstDate + 1, ClearType.HARD, 160, 120),
            new(ZeroChart, FirstDate + 7, ClearType.FAILED, 0, 100),
            new(MissingChart, FirstDate + 8, ClearType.EASY, 130, null),
            new(ZeroChart, FirstDate + 11, ClearType.NO_PLAY, 18, 100)
        }, observations);
    }

    /// <summary>外部個別ログは履歴に紐付く元の日時と当該プレイの値を復元します。取込日、当時の区分を特定できない更新差、集計や日付なしの履歴、取込み直前のベストを転用する誤りを検出します。</summary>
    [TestMethod]
    public void Read_RequiresOriginalDateAndBucketForExternalRecords()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzPlayHistoryTestFixture(workspace);
        var scope = new ApplicationDatabaseScope();
        using (SQLiteConnectionEx db = scope.OpenProviderConnection(fixture.ScoreDbPath))
        {
            db.Execute("""
                INSERT INTO score_history (id, chart_sha256, ln_policy, played_at, clear_type, ex_score,
                    old_clear_type, old_ex_score, source_kind, total_notes, gauge_type, gauge_option, bp, cb, max_combo, replay_path)
                VALUES
                    (1010, ?, 'AutoCn', ?, 'Easy', 80, 'Max', 240, 'Beatoraja', 120, 'Easy', 'Default', 15, 10, 40, ''),
                    (1011, ?, 'ForceLn', ?, 'Failed', 0, 'Hard', 180, 'Beatoraja', 100, 'Normal', 'Default', 100, 99, 0, ''),
                    (1012, ?, 'ForceLn', ?, 'Hard', 180, 'Max', 200, 'Beatoraja', 100, 'Hard', 'Default', 3, 1, 89, '')
                """, Chart, ImportedAt, ZeroChart, ImportedAt, ZeroChart, ImportedAt);
            db.Execute("""
                INSERT INTO imported_chart_details (history_id, mode, aggregate_row, date, avg_us) VALUES
                    (1010, 1, 0, ?, 132000),
                    (1010, 1, 0, ?, 132000),
                    (1012, 1, 0, 0, 120000),
                    (1012, 1, 1, 0, 120000)
                """, FirstDate, FirstDate + 2);
            db.Execute("""
                INSERT INTO imported_play_counts (target_kind, target_hash, source_kind, source_key, source_mode,
                    ln_policy, rule_mode, double_option, played_at, play_count, clear_count, chart_history_id)
                VALUES
                    ('chart', ?, 'Beatoraja', ?, 0, 'ForceLn', 'Beatoraja', 'Off', ?, 1, 0, 1011),
                    ('chart', ?, 'Beatoraja', ?, 1, 'ForceLn', 'Beatoraja', 'Off', ?, 4, 2, 1012)
                """, ZeroChart, ZeroChart, FirstDate + 1, ZeroChart, ZeroChart, FirstDate + 3);
            db.Execute("""
                INSERT INTO imported_log_count_origins (target_kind, target_hash, source_kind, source_key, source_mode)
                VALUES ('chart', ?, 'Beatoraja', ?, 0)
                """, ZeroChart, ZeroChart);
            db.Execute("""
                INSERT INTO imported_best_updates (target_kind, target_hash, source_kind, source_mode, ln_policy,
                    rule_mode, played_at, old_clear, new_clear, old_ex, new_ex, old_combo, new_combo)
                VALUES ('chart', ?, 'Beatoraja', 0, 'ForceLn', 'Beatoraja', ?, 5, 10, 160, 200, 80, 100)
                """, ZeroChart, FirstDate + 4);
        }

        BmzLampObservation[] observations = ReadObservations(fixture, scope);

        CollectionAssert.AreEquivalent(new BmzLampObservation[]
        {
            new(Chart, FirstDate, ClearType.EASY, 80, 120),
            new(ZeroChart, FirstDate + 1, ClearType.FAILED, 0, 100)
        }, observations);
    }

    /// <summary>IR復元でも当該プレイの値は使えます。IR来歴が付いた行の直前ベストは独立した演奏証拠がある場合に限って使い、後挿入時の成績を過去へ遡らせる誤りを検出します。</summary>
    [TestMethod]
    public void Read_TakesPreviousBestFromAnIrTaggedRowOnlyWithLocalEvidence()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzPlayHistoryTestFixture(workspace);
        var scope = new ApplicationDatabaseScope();
        using (SQLiteConnectionEx db = scope.OpenProviderConnection(fixture.ScoreDbPath))
        {
            db.Execute("""
                INSERT INTO score_history (id, chart_sha256, ln_policy, played_at, clear_type, ex_score,
                    old_clear_type, old_ex_score, total_notes, gauge_type, gauge_option, bp, cb, max_combo, replay_path)
                VALUES
                    (1020, ?, 'AutoCn', ?, 'Easy', 100, 'Max', 240, 120, 'Easy', 'Default', 15, 8, 70, ''),
                    (1021, ?, 'AutoCn', ?, 'Failed', 20, 'Hard', 120, 120, 'Normal', 'Default', 60, 50, 10, '')
                """, Chart, FirstDate, Chart, FirstDate + 1);
            db.Execute("""
                INSERT INTO score_history_sources
                    (score_history_id, source, provider, account_id, remote_score_id, imported_at)
                VALUES
                    (1020, 'bmz_ir', 'test', 'test', 'remote-1020', ?),
                    (1021, 'bmz_ir', 'test', 'test', 'remote-1021', ?)
                """, ImportedAt, ImportedAt);
            db.Execute("""
                INSERT INTO score_kaleid_plays (score_history_id, evidence_json)
                VALUES (1021, '{"ended_at":10200000,"manually_stopped":false,"finished_early":true}')
                """);
        }

        BmzLampObservation[] observations = ReadObservations(fixture, scope);

        CollectionAssert.AreEquivalent(new BmzLampObservation[]
        {
            new(Chart, FirstDate, ClearType.EASY, 100, 120),
            new(Chart, FirstDate + 1, ClearType.HARD, 120, 120)
        }, observations);
    }

    private static BmzLampObservation[] ReadObservations(BmzPlayHistoryTestFixture fixture, ApplicationDatabaseScope scope)
    {
        BmzLampHistory candidates;
        using (SQLiteConnectionEx db = scope.OpenReadOnly(fixture.ScoreDbPath))
        {
            candidates = BmzLampHistory.ReadCandidates(db, "Beatoraja");
        }
        IReadOnlyDictionary<string, BmzChartMetadata> metadata =
            BmzChartMetadata.Load(scope, fixture.LibraryDbPath, candidates.Sha256s);
        return candidates.Resolve("AutoCn", metadata).Where(row => row.PlayedAtUnixSeconds >= FirstDate).ToArray();
    }
}
