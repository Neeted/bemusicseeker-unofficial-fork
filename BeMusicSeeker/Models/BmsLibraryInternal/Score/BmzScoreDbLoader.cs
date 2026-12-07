#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>BMZの通常選曲で使うローカルベストと取込み済みのプレイ回数を、SHA-256で引ける形に読み込みます。</summary>
internal sealed class BmzScoreDbLoader
{
    private readonly ApplicationDatabaseScope databaseScope;

    /// <summary>読み取り専用接続の寿命を管理するスコープを受け取ります。</summary>
    internal BmzScoreDbLoader(ApplicationDatabaseScope databaseScope) => this.databaseScope = databaseScope;

    /// <summary>確定済みのプロファイルの最新成績を読み、DBを評価できない場合は例外を呼び出し側へ返します。</summary>
    internal Dictionary<string, BMSScore> Load(BmzScoreReadContext context)
    {
        if (context.RuleMode is not string ruleMode || context.LnModePolicy is not string lnModePolicy)
        {
            throw new InvalidDataException(context.FailureMessage);
        }

        List<BestRow> rows = ReadBestRows(context.ScoreDbPath, ruleMode);
        IReadOnlyDictionary<string, BmzChartMetadata> charts = BmzChartMetadata.Load(
            databaseScope, context.LibraryDbPath, rows.Select(row => row.Sha256));
        var scores = new Dictionary<string, BMSScore>(StringComparer.OrdinalIgnoreCase);
        foreach (BestRow row in rows)
        {
            charts.TryGetValue(row.Sha256, out BmzChartMetadata? chart);
            string lnPolicy = chart?.ResolveLnPolicy(lnModePolicy) ?? "ForceLn";
            if (row.LnPolicy != lnPolicy)
            {
                continue;
            }

            if (row.Sha256.Length != 64 || row.Sha256.AsSpan().ContainsAnyExcept("0123456789abcdefABCDEF"))
            {
                throw new InvalidDataException($"Invalid BMZ chart SHA-256: {row.Sha256}");
            }

            var score = new BMSScore(
                row.HasNumericBest ? row.ExScore : null,
                chart?.GetScoredNotes(lnPolicy),
                row.HasNumericBest ? row.MinBp : null,
                row.HasNumericBest ? row.MaxCombo : null)
            {
                hash = row.Sha256,
                clear = BmzScoreValues.ParseClear(row.ClearType),
                playcount = (int)Math.Min(int.MaxValue, row.PlayCount),
                clearcount = (int)Math.Min(int.MaxValue, row.ClearCount)
            };
            scores.Add(row.Sha256, score);
        }
        return scores;
    }

    private List<BestRow> ReadBestRows(string scoreDbPath, string ruleMode)
    {
        using SQLiteConnectionEx connection = databaseScope.OpenReadOnly(scoreDbPath);
        // 旧形式のrule_modeも、数値の有無を判定する履歴照合ではBMZと同じ区分に揃えます。
        return connection.Query<BestRow>("""
            SELECT b.chart_sha256 AS Sha256, b.ln_policy AS LnPolicy, b.clear_type AS ClearType,
                   b.ex_score AS ExScore, b.bp AS MinBp, b.max_combo AS MaxCombo,
                   c.play_count AS PlayCount, c.clear_count AS ClearCount,
                   CASE WHEN b.best_score_history_id IS NOT NULL OR b.ex_score != 0 OR b.bp != 0
                             OR b.cb != 0 OR b.max_combo != 0
                        THEN 1 ELSE EXISTS (
                            SELECT 1 FROM score_history AS prior
                            WHERE prior.chart_sha256 = b.chart_sha256
                              AND prior.ln_policy = b.ln_policy
                              AND prior.double_option = b.double_option
                              AND CASE prior.rule_mode WHEN 'Lr2Oraja' THEN 'Lr2Oraja'
                                  WHEN 'Dx' THEN 'Dx' ELSE 'Beatoraja' END = b.rule_mode
                              AND prior.normal_best_eligible = 1
                        ) END AS HasNumericBest
            FROM score_best AS b
            JOIN chart_select_counts AS c USING (chart_sha256, ln_policy, double_option, rule_mode)
            WHERE b.rule_mode = ? AND b.double_option = 'Off'
            """, ruleMode);
    }

    private sealed class BestRow
    {
        public string Sha256 { get; set; } = string.Empty;

        public string LnPolicy { get; set; } = string.Empty;

        public string ClearType { get; set; } = string.Empty;

        public int ExScore { get; set; }

        public int MinBp { get; set; }

        public int MaxCombo { get; set; }

        public long PlayCount { get; set; }

        public long ClearCount { get; set; }

        public bool HasNumericBest { get; set; }
    }
}
