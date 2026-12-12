#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>確定したBMZプロファイルの単曲履歴、統計、過去日観測を読取り専用で捕捉します。</summary>
/// <param name="databaseScope">読取り専用接続の寿命を所有するスコープ。</param>
internal sealed class BmzPlayHistoryReader(ApplicationDatabaseScope databaseScope)
{
    // ランプだけの保存行が持つ数値0と、実プレイで達成した数値0を区別する。
    // 直前のベストの数値がすべて0の場合だけ、同じベストキーの先行適格履歴を確認する。
    private const string ReadHistorySql = """
        SELECT h.id AS HistoryId, h.played_at AS PlayedAt, h.chart_sha256 AS Sha256,
               h.clear_type AS Clear, h.ex_score AS Exscore, h.bp AS Bp, h.max_combo AS Combo,
               h.fast_pgreat + h.slow_pgreat AS Perfect,
               h.fast_great + h.slow_great AS Great,
               h.fast_good + h.slow_good AS Good,
               h.fast_bad + h.slow_bad AS Bad,
               h.fast_poor + h.slow_poor AS Poor,
               h.fast_empty_poor + h.slow_empty_poor AS EmptyPoor,
               h.total_notes AS TotalNotes, h.course_score_id IS NOT NULL AS IsCourseStage,
               h.ln_policy AS LnPolicy, h.rule_mode AS RuleMode, h.gauge_type AS GaugeType,
               h.gauge_option AS GaugeOption, h.arrange AS Arrange, h.arrange_2p AS Arrange2P,
               h.applied_double_option AS AppliedDoubleOption, h.assist_mask AS AssistMask,
               h.replay_path AS ReplayPath,
               h.normal_best_eligible AS IsBestEligible, h.old_clear_type AS OldClear,
               h.old_ex_score AS OldExscore, h.old_bp AS OldBp, h.old_max_combo AS OldCombo,
               CASE WHEN h.old_ex_score = 0 AND h.old_bp = 0 AND h.old_max_combo = 0 AND h.old_cb = 0
                    THEN NOT EXISTS (
                        SELECT 1
                        FROM score_history AS prior
                        WHERE prior.chart_sha256 = h.chart_sha256
                          AND prior.ln_policy = h.ln_policy
                          AND prior.double_option = h.double_option
                          AND CASE prior.rule_mode WHEN 'Lr2Oraja' THEN 'Lr2Oraja' WHEN 'Dx' THEN 'Dx' ELSE 'Beatoraja' END
                            = CASE h.rule_mode WHEN 'Lr2Oraja' THEN 'Lr2Oraja' WHEN 'Dx' THEN 'Dx' ELSE 'Beatoraja' END
                          AND prior.normal_best_eligible = 1 AND prior.id < h.id
                    )
                    ELSE 0
               END AS OldBestIsClearOnly
        FROM score_history AS h
        WHERE h.source_kind = 'Local' AND h.autoplay = 0
        ORDER BY h.played_at DESC, h.id DESC
        """;

    private const string ReadEvidenceSql = """
        SELECT e.score_history_id AS HistoryId, json_valid(e.evidence_json) AS IsReadable,
               CASE WHEN json_valid(e.evidence_json) THEN json_extract(e.evidence_json, '$.ended_at') END AS EndedAtUs,
               CASE WHEN json_valid(e.evidence_json) THEN json_extract(e.evidence_json, '$.manually_stopped') END AS ManuallyStopped,
               CASE WHEN json_valid(e.evidence_json) THEN json_extract(e.evidence_json, '$.finished_early') END AS FinishedEarly
        FROM score_kaleid_plays AS e
        JOIN score_history AS h ON h.id = e.score_history_id
        WHERE h.source_kind = 'Local' AND h.autoplay = 0
        """;

    /// <summary>指定のスコアDBから履歴を取得し、別の読取りに失敗しても取得済みの履歴を返します。</summary>
    /// <param name="context">プロファイルの読取り条件。ルールとLN設定を読めなくても単曲履歴と統計は取得できます。</param>
    /// <param name="scoreDbPath">確定済みスコアDBパス。</param>
    internal BmzPlayHistoryReadResult Read(BmzScoreReadContext? context, string? scoreDbPath)
    {
        var source = PlayHistorySourceProfile.Bmz(scoreDbPath ?? string.Empty);
        var diagnostics = new List<PlayHistoryDiagnostic>();
        if (string.IsNullOrWhiteSpace(scoreDbPath) || !File.Exists(scoreDbPath))
        {
            diagnostics.Add(CreateDiagnostic(source, "read", "score_db_missing",
                "score.db is unavailable.", source.SourcePath));
            return new BmzPlayHistoryReadResult(source, [], diagnostics.AsReadOnly(),
                Lr2PlayHistorySchemaStatus.Unreadable, null, null);
        }

        try
        {
            using SQLiteConnectionEx db = databaseScope.OpenReadOnly(scoreDbPath);
            List<HistoryRow> history = db.Query<HistoryRow>(ReadHistorySql);
            IReadOnlyDictionary<long, StopEvidence>? evidence = ReadSupplement(
                () => ReadEvidence(db, source, diagnostics), source, diagnostics, "evidence", scoreDbPath);

            BmzLampHistory? lampHistory = null;
            string? lnModePolicy = context?.LnModePolicy;
            if (lnModePolicy != null && context?.RuleMode is { } ruleMode)
            {
                lampHistory = ReadSupplement(() => BmzLampHistory.ReadCandidates(db, ruleMode),
                    source, diagnostics, "lamp_candidates", scoreDbPath);
            }

            IEnumerable<string> lampHashes = lampHistory?.Sha256s ?? [];
            bool hasLampCandidates = lampHashes.Any();
            IReadOnlyDictionary<string, BmzChartMetadata>? metadata = null;
            if ((history.Count != 0 || hasLampCandidates) && context?.LibraryDbPath is { Length: > 0 } libraryDbPath)
            {
                metadata = ReadSupplement(
                    () => BmzChartMetadata.Load(databaseScope, libraryDbPath,
                        history.Select(row => row.Sha256).Concat(lampHashes)),
                    source, diagnostics, "metadata", libraryDbPath);
            }
            else if (hasLampCandidates)
            {
                diagnostics.Add(CreateDiagnostic(source, "metadata", "library_db_missing",
                    "library.db path is unavailable.", string.Empty));
            }

            IReadOnlyList<BmzLampObservation>? lampObservations = null;
            if (lampHistory != null && !hasLampCandidates)
            {
                lampObservations = [];
            }
            else if (lampHistory != null && metadata != null && lnModePolicy != null)
            {
                lampObservations = ReadSupplement(() => lampHistory.Resolve(lnModePolicy, metadata),
                    source, diagnostics, "lamp_observations", scoreDbPath);
            }

            string profileDirectory = Path.GetDirectoryName(scoreDbPath) ?? string.Empty;
            var rows = new List<BmzPlayHistoryRecord>(history.Count);
            var plays = new List<BmzTimedPlay>(history.Count);
            foreach (HistoryRow item in history)
            {
                BmzChartMetadata? chart = null;
                metadata?.TryGetValue(item.Sha256, out chart);
                StopEvidence? stop = null;
                evidence?.TryGetValue(item.HistoryId, out stop);
                ClearType clear = BmzScoreValues.ParseClear(item.Clear);
                int? duration = evidence != null && stop?.IsReadable != false
                    ? BmzPlayDuration.Estimate(profileDirectory, item.ReplayPath, chart?.LengthMs,
                        stop?.EndedAtUs, stop?.ManuallyStopped == true || stop?.FinishedEarly == true,
                        clear == ClearType.FAILED, item.IsCourseStage && item.Clear == "NoPlay")
                    : null;
                plays.Add(new BmzTimedPlay(item.PlayedAt,
                    item.Perfect + item.Great + item.Good + item.Bad + item.Poor + item.EmptyPoor, duration));
                if (!item.IsCourseStage)
                {
                    int? scoredNotes = item.TotalNotes;
                    if (scoredNotes == null && chart != null)
                    {
                        scoredNotes = ReadSupplement(
                            () => (int?)chart.GetScoredNotes(item.LnPolicy), source, diagnostics,
                            "scored_notes", scoreDbPath);
                    }
                    rows.Add(Convert(item, clear, scoredNotes, duration));
                }
            }

            BmzPlayHistoryStatistics? statistics = ReadSupplement(
                () => BmzPlayHistoryStatistics.Load(db, plays), source, diagnostics, "statistics", scoreDbPath);

            return new BmzPlayHistoryReadResult(source, rows.AsReadOnly(), diagnostics.AsReadOnly(),
                Lr2PlayHistorySchemaStatus.Installed, statistics, lampObservations);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or OperationCanceledException))
        {
            PlayHistoryReadDiagnostics.Report(exception, source.Provider.ToString(), "read", scoreDbPath);
            diagnostics.Add(CreateDiagnostic(source, "read", "read_failed", exception.Message, scoreDbPath,
                unexpectedFailure: true));
            return new BmzPlayHistoryReadResult(source, [], diagnostics.AsReadOnly(),
                Lr2PlayHistorySchemaStatus.Unreadable, null, null);
        }
    }

    private static IReadOnlyDictionary<long, StopEvidence> ReadEvidence(SQLiteConnectionEx db,
        PlayHistorySourceProfile source, List<PlayHistoryDiagnostic> diagnostics)
    {
        var evidence = new Dictionary<long, StopEvidence>();
        if (db.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'score_kaleid_plays'") == 0)
        {
            return evidence;
        }

        bool hasMalformedEvidence = false;
        foreach (StopEvidence stop in db.DeferredQuery<StopEvidence>(ReadEvidenceSql))
        {
            evidence.Add(stop.HistoryId, stop);
            hasMalformedEvidence |= !stop.IsReadable;
        }
        if (hasMalformedEvidence)
        {
            diagnostics.Add(CreateDiagnostic(source, "evidence", "invalid_evidence",
                "Some score_kaleid_plays evidence is invalid JSON.", source.SourcePath));
        }

        return evidence;
    }

    private static T? ReadSupplement<T>(Func<T> read, PlayHistorySourceProfile source,
        List<PlayHistoryDiagnostic> diagnostics, string stage, string path)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or OperationCanceledException))
        {
            PlayHistoryReadDiagnostics.Report(exception, source.Provider.ToString(), stage, path);
            diagnostics.Add(CreateDiagnostic(source, stage, stage + "_failed", exception.Message, path));
            return default;
        }
    }

    private static PlayHistoryDiagnostic CreateDiagnostic(PlayHistorySourceProfile source, string stage,
        string code, string message, string path, bool unexpectedFailure = false)
    {
        return new PlayHistoryDiagnostic
        {
            Provider = source.Provider,
            Stage = stage,
            Severity = unexpectedFailure ? PlayHistoryDiagnosticSeverity.Error : PlayHistoryDiagnosticSeverity.Warning,
            Code = "play_history_bmz_" + code,
            Message = message,
            SourcePath = path,
            IsUnexpectedFailure = unexpectedFailure
        };
    }

    private static BmzPlayHistoryRecord Convert(HistoryRow row, ClearType clear, int? scoredNotes, int? duration)
    {
        ClearType? oldClear = row.OldClear is { } oldLamp ? BmzScoreValues.ParseClear(oldLamp) : null;
        int? oldExscore = row.OldBestIsClearOnly ? null : row.OldExscore;
        int? oldBp = row.OldBestIsClearOnly ? null : row.OldBp;
        int? oldCombo = row.OldBestIsClearOnly ? null : row.OldCombo;
        string option = $"{row.RuleMode} / {row.LnPolicy} / {row.GaugeType} / {row.GaugeOption} / "
            + $"{row.Arrange} / {row.Arrange2P} / {row.AppliedDoubleOption}";
        if (row.AssistMask != 0)
        {
            option += $" / {row.AssistMask}";
        }

        return new BmzPlayHistoryRecord(
            row.HistoryId, row.PlayedAt, row.Sha256, clear, row.Exscore, row.Bp, row.Combo,
            row.Perfect, row.Great, row.Good, row.Bad, row.Poor, row.EmptyPoor, duration,
            option, scoredNotes,
            oldClear, row.IsBestEligible && (oldClear == null || clear > oldClear) ? clear : null,
            oldExscore, row.IsBestEligible && (oldExscore == null || row.Exscore > oldExscore) ? row.Exscore : null,
            oldBp, row.IsBestEligible && (oldBp == null || row.Bp < oldBp) ? row.Bp : null,
            oldCombo, row.IsBestEligible && (oldCombo == null || row.Combo > oldCombo) ? row.Combo : null);
    }

    private sealed class HistoryRow
    {
        public long HistoryId { get; set; }

        public long PlayedAt { get; set; }

        public string Sha256 { get; set; } = string.Empty;

        public string Clear { get; set; } = string.Empty;

        public int Exscore { get; set; }

        public int Bp { get; set; }

        public int Combo { get; set; }

        public int Perfect { get; set; }

        public int Great { get; set; }

        public int Good { get; set; }

        public int Bad { get; set; }

        public int Poor { get; set; }

        public int EmptyPoor { get; set; }

        public int? TotalNotes { get; set; }

        public bool IsCourseStage { get; set; }

        public string LnPolicy { get; set; } = string.Empty;

        public string RuleMode { get; set; } = string.Empty;

        public string GaugeType { get; set; } = string.Empty;

        public string GaugeOption { get; set; } = string.Empty;

        public string Arrange { get; set; } = string.Empty;

        public string Arrange2P { get; set; } = string.Empty;

        public string AppliedDoubleOption { get; set; } = string.Empty;

        public long AssistMask { get; set; }

        public string ReplayPath { get; set; } = string.Empty;

        public bool IsBestEligible { get; set; }

        public string? OldClear { get; set; }

        public int? OldExscore { get; set; }

        public int? OldBp { get; set; }

        public int? OldCombo { get; set; }

        public bool OldBestIsClearOnly { get; set; }
    }

    private sealed class StopEvidence
    {
        public long HistoryId { get; set; }

        public bool IsReadable { get; set; }

        public long? EndedAtUs { get; set; }

        public bool ManuallyStopped { get; set; }

        public bool FinishedEarly { get; set; }
    }
}
