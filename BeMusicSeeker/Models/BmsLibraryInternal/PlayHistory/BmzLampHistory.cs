#nullable enable

using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>指定の日時までに確認できた、現在の成績区分の到達値です。</summary>
/// <param name="Sha256">譜面のSHA-256です。</param>
/// <param name="PlayedAtUnixSeconds">値への到達を確認できたUnix秒です。</param>
/// <param name="Clear">ランプの下限です。根拠がない場合はnullです。</param>
/// <param name="ExScore">EXスコアの下限です。根拠がない場合はnullです。</param>
/// <param name="ScoredNotes">同じ成績区分の採点ノーツ数です。譜面情報がない場合はnullです。</param>
internal readonly record struct BmzLampObservation(
    string Sha256,
    long PlayedAtUnixSeconds,
    ClearType? Clear,
    int? ExScore,
    int? ScoredNotes);

/// <summary>過去日の到達値の候補を保持し、譜面情報を使って現在の成績区分のランプとEXを確定します。</summary>
internal sealed class BmzLampHistory
{
    // 取り込んだ履歴の played_at は取込日時の場合があるため、個別ログと確認できる日時を使う。
    // 同一履歴に複数の個別ログが紐づく場合は、同じ到達値を確認できる最初の日時を使う。
    // scorelog の更新差分には DOUBLE 区分も個別履歴への参照もない。
    // ランプのみの保存に残る最新日時からは、その時点のランプを特定できない。
    // IR来歴は新規挿入と既存行への後付けを区別しない。現地演奏の証拠があれば直前ベストも使う。
    private const string ObservationQuery = """
        WITH import_dates AS (
            SELECT history_id, date AS played_at
            FROM imported_chart_details
            WHERE aggregate_row = 0 AND date > 0
            UNION ALL
            SELECT c.chart_history_id, c.played_at
            FROM imported_play_counts AS c
            JOIN imported_log_count_origins
                USING (target_kind, target_hash, source_kind, source_key, source_mode)
            JOIN score_history AS h
                ON h.id = c.chart_history_id
                AND h.chart_sha256 = c.target_hash
                AND h.chart_sha256 = c.source_key
                AND h.source_kind = c.source_kind
                AND h.ln_policy = c.ln_policy
                AND h.rule_mode = c.rule_mode
                AND h.double_option = c.double_option
            WHERE c.target_kind = 'chart' AND c.played_at > 0
        ),
        first_import_dates AS (
            SELECT history_id, MIN(played_at) AS played_at
            FROM import_dates
            GROUP BY history_id
        )
        SELECT h.chart_sha256 AS Sha256, h.ln_policy AS LnPolicy,
            CASE WHEN h.source_kind = 'Local' THEN h.played_at ELSE d.played_at END AS PlayedAt,
            h.clear_type AS ClearName, h.ex_score AS ExScore,
            h.old_clear_type AS PreviousClearName, h.old_ex_score AS PreviousExScore,
            (h.source_kind = 'Local' AND (
                EXISTS (SELECT 1 FROM score_kaleid_plays AS k WHERE k.score_history_id = h.id)
                OR NOT EXISTS (
                    SELECT 1 FROM score_history_sources AS s
                    WHERE s.score_history_id = h.id AND s.source = 'bmz_ir'
                )
            )) AS HasLocalPreviousBest
        FROM score_history AS h
        LEFT JOIN first_import_dates AS d ON d.history_id = h.id
        WHERE CASE h.rule_mode WHEN 'Lr2Oraja' THEN 'Lr2Oraja'
            WHEN 'Dx' THEN 'Dx' ELSE 'Beatoraja' END = ?
            AND h.double_option = 'Off'
            AND h.normal_best_eligible = 1 AND h.autoplay = 0
            AND ((h.source_kind = 'Local' AND h.played_at > 0)
                OR (h.source_kind <> 'Local' AND d.played_at IS NOT NULL));
        """;

    private readonly IReadOnlyList<HistoryRow> rows;

    private BmzLampHistory(List<HistoryRow> rows) => this.rows = rows;

    /// <summary>候補に含まれる譜面のSHA-256を列挙し、プレイログと譜面情報の読取りを共有できるようにします。</summary>
    internal IEnumerable<string> Sha256s => rows.Select(row => row.Sha256);

    /// <summary>確定した採点ルールの候補を読取り専用の接続から取得します。読取り失敗は呼出し元へ返します。</summary>
    internal static BmzLampHistory ReadCandidates(SQLiteConnectionEx db, string ruleMode) =>
        new(db.Query<HistoryRow>(ObservationQuery, ruleMode));

    /// <summary>候補を確定LN区分で照合し、採点ノーツ数を添えた独立の到達値を返します。</summary>
    /// <remarks>空の結果は到達値がないことを表します。</remarks>
    internal IReadOnlyList<BmzLampObservation> Resolve(
        string lnModePolicy,
        IReadOnlyDictionary<string, BmzChartMetadata> metadata)
    {
        List<BmzLampObservation> observations = [];
        foreach (HistoryRow row in rows)
        {
            metadata.TryGetValue(row.Sha256, out BmzChartMetadata? chart);
            string lnPolicy = chart?.ResolveLnPolicy(lnModePolicy) ?? "ForceLn";
            if (row.LnPolicy != lnPolicy)
            {
                continue;
            }

            ClearType? clear = row.ClearName is string name ? BmzScoreValues.ParseClear(name) : null;
            int? exScore = row.ExScore;
            if (row.HasLocalPreviousBest)
            {
                // 直前ベストのNoPlayとEX 0には、数値ベストのない行の初期値が含まれる。
                if (row.PreviousClearName is string previousName)
                {
                    ClearType previous = BmzScoreValues.ParseClear(previousName);
                    if (previous > ClearType.NO_PLAY && (clear is null || previous > clear.Value))
                    {
                        clear = previous;
                    }
                }
                if (row.PreviousExScore is > 0 && (exScore is null || row.PreviousExScore > exScore))
                {
                    exScore = row.PreviousExScore;
                }
            }

            observations.Add(new BmzLampObservation(row.Sha256, row.PlayedAt, clear, exScore, chart?.GetScoredNotes(lnPolicy)));
        }
        return observations.AsReadOnly();
    }

    private sealed class HistoryRow
    {
        public string Sha256 { get; set; } = string.Empty;

        public string LnPolicy { get; set; } = string.Empty;

        public long PlayedAt { get; set; }

        public string? ClearName { get; set; }

        public int? ExScore { get; set; }

        public string? PreviousClearName { get; set; }

        public int? PreviousExScore { get; set; }

        public bool HasLocalPreviousBest { get; set; }
    }
}
