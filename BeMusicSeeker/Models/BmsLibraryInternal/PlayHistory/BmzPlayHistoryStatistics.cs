#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using BeMusicSeeker.Models.LR2;
using SQLite;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>期間集計に使うBMZの非オートのローカル単曲・コース各曲の記録です。</summary>
/// <param name="PlayedAt">プレイ日時のUTC Unix秒。</param>
/// <param name="JudgeCount">PGREATから空POORまでの12カウンターの合計。</param>
/// <param name="PlaytimeSeconds">個別に推定できた演奏時間。根拠がない場合は欠損。</param>
internal readonly record struct BmzTimedPlay(long PlayedAt, int JudgeCount, int? PlaytimeSeconds);

/// <summary>成績の取得時に捕捉したデータから、BMZプロファイルの期間別集計を返します。</summary>
internal sealed class BmzPlayHistoryStatistics
{
    private const string Counters = """
        play_count, playtime_seconds, fast_pgreat, slow_pgreat, fast_great, slow_great,
        fast_good, slow_good, fast_bad, slow_bad, fast_poor, slow_poor, fast_empty_poor, slow_empty_poor
        """;

    // 上流のplayer_statsと同じく、外部累計がなければ補正用の履歴走査を行わない。
    private const string AllTimeSql = $"""
        WITH baselines AS (
            SELECT {Counters}, 'raja' AS family FROM imported_player_stats WHERE id = 1
            UNION ALL
            SELECT plays, seconds, perfect, 0, great, 0, good, 0, bad, 0, poor, 0, 0, 0, 'lr2'
            FROM imported_lr2_player
        ), families(source_kind, family) AS (
            VALUES ('Beatoraja', 'raja'), ('Lr2Oraja', 'raja'), ('Lr2OrajaDx', 'raja'), ('Lr2', 'lr2')
        )
        SELECT {Counters}, 0 AS Part FROM player_stats WHERE id = 1
        UNION ALL
        SELECT SUM(play_count), SUM(playtime_seconds), SUM(fast_pgreat), SUM(slow_pgreat),
               SUM(fast_great), SUM(slow_great), SUM(fast_good), SUM(slow_good), SUM(fast_bad), SUM(slow_bad),
               SUM(fast_poor), SUM(slow_poor), SUM(fast_empty_poor), SUM(slow_empty_poor), 1
        FROM baselines HAVING COUNT(*) > 0
        UNION ALL
        SELECT COUNT(*), 0, COALESCE(SUM(fast_pgreat), 0), COALESCE(SUM(slow_pgreat), 0),
               COALESCE(SUM(fast_great), 0), COALESCE(SUM(slow_great), 0),
               COALESCE(SUM(fast_good), 0), COALESCE(SUM(slow_good), 0),
               COALESCE(SUM(fast_bad), 0), COALESCE(SUM(slow_bad), 0),
               COALESCE(SUM(fast_poor), 0), COALESCE(SUM(slow_poor), 0),
               COALESCE(SUM(fast_empty_poor), 0), COALESCE(SUM(slow_empty_poor), 0), 2
        FROM score_history
        WHERE EXISTS (SELECT 1 FROM baselines) AND normal_best_eligible = 1
            AND source_kind IN (SELECT source_kind FROM families JOIN baselines USING (family))
        HAVING EXISTS (SELECT 1 FROM baselines)
        ORDER BY Part
        """;

    private readonly IReadOnlyList<BmzTimedPlay> plays;
    private readonly (long? PlayCount, long? JudgeCount, long? PlaytimeSeconds) allTime;
    private readonly DailyTotal[]? daily;

    private BmzPlayHistoryStatistics(IReadOnlyList<BmzTimedPlay> plays,
        (long? PlayCount, long? JudgeCount, long? PlaytimeSeconds) allTime, DailyTotal[]? daily)
    {
        this.plays = plays;
        this.allTime = allTime;
        this.daily = daily;
    }

    /// <summary>
    /// 履歴取得と同じ読取り接続で保存累計と取り込み日計を捕捉します。
    /// 読めない集計は診断して欠損とし、読めた方を保持します。
    /// </summary>
    /// <param name="db">取得元のBMZ成績DBへの読取り接続。</param>
    /// <param name="plays">取得済みの非オートのローカル履歴。呼出し元は取得確定後に変更しません。</param>
    internal static BmzPlayHistoryStatistics Load(SQLiteConnectionEx db, IReadOnlyList<BmzTimedPlay> plays)
    {
        (long? PlayCount, long? JudgeCount, long? PlaytimeSeconds) allTime = Read(db, "all_time_statistics", () => ReadAllTime(db));
        DailyTotal[]? daily = Read(db, "daily_statistics", () => ReadDaily(db));
        return new(plays, allTime, daily);
    }

    /// <summary>
    /// 期間の指定がないときは補正済み保存累計を返します。
    /// 期間指定時は半開区間のローカル履歴と、期間に丸ごと入る取り込み日計の差分を合算します。
    /// </summary>
    internal (long? PlayCount, long? JudgeCount, long? PlaytimeSeconds) GetTotals(long? fromInclusive, long? toExclusive)
    {
        if (!fromInclusive.HasValue && !toExclusive.HasValue)
        {
            return allTime;
        }
        if (daily is null)
        {
            return default;
        }

        long played = 0;
        long judged = 0;
        long? seconds = null;
        foreach (BmzTimedPlay play in plays)
        {
            if (play.PlayedAt < fromInclusive || play.PlayedAt >= toExclusive)
            {
                continue;
            }

            played++;
            judged += play.JudgeCount;
            if (play.PlaytimeSeconds is int duration)
            {
                seconds = seconds.GetValueOrDefault() + duration;
            }
        }

        long importedPlays = 0;
        long importedJudges = 0;
        long importedSeconds = 0;
        foreach (DailyTotal day in daily)
        {
            if (day.Start < fromInclusive || day.End > toExclusive)
            {
                continue;
            }

            importedPlays += day.PlayCount;
            importedJudges += day.JudgeCount;
            importedSeconds += day.PlaytimeSeconds;
        }
        long? totalSeconds = played == 0 || seconds.HasValue || importedSeconds > 0 || importedPlays > 0
            ? seconds.GetValueOrDefault() + importedSeconds
            : null;
        return (played + importedPlays, judged + importedJudges, totalSeconds);
    }

    private static T? Read<T>(SQLiteConnectionEx db, string phase, Func<T> query)
    {
        try
        {
            return query();
        }
        catch (Exception failure) when (failure is SQLiteException or InvalidDataException or ArgumentOutOfRangeException)
        {
            PlayHistoryReadDiagnostics.Report(failure, "Bmz", phase, db.DatabasePath);
            return default;
        }
    }

    private static (long? PlayCount, long? JudgeCount, long? PlaytimeSeconds) ReadAllTime(SQLiteConnectionEx db)
    {
        List<CounterRow> counters = db.Query<CounterRow>(AllTimeSql);
        if (counters.Count == 0 || counters[0].Part != 0)
        {
            throw new InvalidDataException("BMZ player statistics are missing.");
        }

        CounterRow stored = counters[0];
        long[] storedJudges = stored.GetJudges();
        long judgeCount = 0;
        if (counters.Count == 1)
        {
            foreach (long judge in storedJudges)
            {
                judgeCount += judge;
            }
            return (stored.PlayCount, judgeCount, stored.PlaytimeSeconds);
        }

        CounterRow imported = counters[1];
        CounterRow covered = counters[2];
        long[] importedJudges = imported.GetJudges();
        long[] coveredJudges = covered.GetJudges();
        // 12判定を個別に下限0で補正した後に合計する。
        for (int i = 0; i < storedJudges.Length; i++)
        {
            judgeCount += Math.Max(0, storedJudges[i] - coveredJudges[i]) + importedJudges[i];
        }
        return (Math.Max(0, stored.PlayCount - covered.PlayCount) + imported.PlayCount, judgeCount,
            stored.PlaytimeSeconds + imported.PlaytimeSeconds);
    }

    private static DailyTotal[] ReadDaily(SQLiteConnectionEx db)
    {
        List<DailyRow> rows = db.Query<DailyRow>("""
            SELECT day AS Day, plays AS PlayCount, seconds AS PlaytimeSeconds,
                   epg + lpg + egr + lgr + egd + lgd + ebd + lbd + epr + lpr + ems + lms AS JudgeCount
            FROM imported_daily_deltas WHERE day > 0
            """);
        TimeZoneInfo timeZone = TimeZoneInfo.Local;
        var result = new DailyTotal[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            DailyRow row = rows[i];
            DateTime localDay = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(row.Day), timeZone).Date;
            result[i] = new(row.Day, LocalDateBoundary.ToUnixSeconds(localDay.AddDays(1), timeZone),
                row.PlayCount, row.JudgeCount, row.PlaytimeSeconds);
        }
        return result;
    }

    private readonly record struct DailyTotal(long Start, long End, long PlayCount, long JudgeCount, long PlaytimeSeconds);

    private sealed class DailyRow
    {
        public long Day { get; set; }
        public long PlayCount { get; set; }
        public long JudgeCount { get; set; }
        public long PlaytimeSeconds { get; set; }
    }

    private sealed class CounterRow
    {
        public int Part { get; set; }
        [Column("play_count")] public long PlayCount { get; set; }
        [Column("playtime_seconds")] public long PlaytimeSeconds { get; set; }
        [Column("fast_pgreat")] public long FastPgreat { get; set; }
        [Column("slow_pgreat")] public long SlowPgreat { get; set; }
        [Column("fast_great")] public long FastGreat { get; set; }
        [Column("slow_great")] public long SlowGreat { get; set; }
        [Column("fast_good")] public long FastGood { get; set; }
        [Column("slow_good")] public long SlowGood { get; set; }
        [Column("fast_bad")] public long FastBad { get; set; }
        [Column("slow_bad")] public long SlowBad { get; set; }
        [Column("fast_poor")] public long FastPoor { get; set; }
        [Column("slow_poor")] public long SlowPoor { get; set; }
        [Column("fast_empty_poor")] public long FastEmptyPoor { get; set; }
        [Column("slow_empty_poor")] public long SlowEmptyPoor { get; set; }

        public long[] GetJudges() =>
        [
            FastPgreat, SlowPgreat, FastGreat, SlowGreat, FastGood, SlowGood, FastBad, SlowBad,
            FastPoor, SlowPoor, FastEmptyPoor, SlowEmptyPoor
        ];
    }
}
