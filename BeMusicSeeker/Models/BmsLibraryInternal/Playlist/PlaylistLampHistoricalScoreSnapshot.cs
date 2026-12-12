using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// LR2・beatorajaの履歴行からランプの巻戻しに使う値を保持します。
/// </summary>
internal sealed class PlaylistLampHistoricalScoreChange
{
    /// <summary>Creates one immutable score change.</summary>
    internal PlaylistLampHistoricalScoreChange(
        ActiveScoreSource source,
        string chartKey,
        long sourceId,
        long playedAtUnixSeconds,
        long? oldPlayCount,
        int? oldClear,
        int? oldOperationHistory,
        int? oldExScore,
        int? oldTotalNotes)
    {
        Source = source;
        ChartKey = chartKey?.Trim() ?? string.Empty;
        SourceId = sourceId;
        PlayedAtUnixSeconds = playedAtUnixSeconds;
        OldPlayCount = oldPlayCount;
        OldClear = oldClear;
        OldOperationHistory = oldOperationHistory;
        OldExScore = oldExScore;
        OldTotalNotes = oldTotalNotes;
    }

    /// <summary>provider that produced the row.</summary>
    internal ActiveScoreSource Source { get; }

    /// <summary>provider chart identity (MD5 or SHA256).</summary>
    internal string ChartKey { get; }

    /// <summary>provider source id used for same-timestamp ordering.</summary>
    internal long SourceId { get; }

    /// <summary>UTC Unix timestamp in seconds.</summary>
    internal long PlayedAtUnixSeconds { get; }

    /// <summary>
    /// LR2 score playcount immediately before this history row. A null value is the
    /// provider's explicit first-play/no-previous-score sentinel.
    /// </summary>
    internal long? OldPlayCount { get; }

    /// <summary>stored old clear value.</summary>
    internal int? OldClear { get; }

    /// <summary>stored LR2 option-history value.</summary>
    internal int? OldOperationHistory { get; }

    /// <summary>stored old EX score.</summary>
    internal int? OldExScore { get; }

    /// <summary>stored old total notes.</summary>
    internal int? OldTotalNotes { get; }
}

/// <summary>
/// 通常成績と同じ取得組の履歴を使い、ランプ集計の過去成績を復元します。DBへ接続しません。
/// </summary>
internal sealed class PlaylistLampHistoricalScoreSnapshotReader
{
    /// <summary>
    /// 取得済みの全履歴から指定時刻帯の日付境界で過去スコアを復元します。
    /// </summary>
    /// <param name="sourceContext">現在成績と同時に捕捉した履歴の取得元と読取り結果。</param>
    /// <param name="currentScoreSnapshot">現在の変更不能なスコア。</param>
    /// <param name="selectedLocalDate">基準日のローカル日付。nullは最新。</param>
    /// <param name="cancellationToken">読取りの取消トークン。</param>
    /// <param name="timeZone">今日・履歴行の日付・翌日境界へ共通に使う時刻帯。省略時はこの要求のローカル時刻帯。</param>
    /// <returns>変更不能な過去スコアの復元結果。</returns>
    internal PlaylistLampHistoricalScoreSnapshotResult Read(
        PlaylistLampHistoricalScoreSourceContext sourceContext,
        PlaylistLampScoreSnapshot currentScoreSnapshot,
        DateTime? selectedLocalDate,
        CancellationToken cancellationToken = default,
        TimeZoneInfo timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(currentScoreSnapshot);
        cancellationToken.ThrowIfCancellationRequested();
        timeZone ??= TimeZoneInfo.Local;
        DateTime today = TimeZoneInfo.ConvertTime(DateTimeOffset.Now, timeZone).Date;

        if (sourceContext == null)
        {
            return CreateUnavailable(currentScoreSnapshot, selectedLocalDate, today, "Historical score source is not configured.");
        }
        if (sourceContext.ActiveScoreSource != currentScoreSnapshot.Source
            || sourceContext.SourceGeneration != currentScoreSnapshot.SourceGeneration)
        {
            return CreateUnavailable(currentScoreSnapshot, selectedLocalDate, today, "Historical score source changed while reading.");
        }
        if (!currentScoreSnapshot.IsScoreDataAvailable)
        {
            return CreateUnavailable(currentScoreSnapshot, selectedLocalDate, today, currentScoreSnapshot.FailureMessage);
        }

        if (sourceContext.ActiveScoreSource == ActiveScoreSource.Bmz)
        {
            return PlaylistLampHistoricalScoreSnapshotBuilder.BuildBmz(
                currentScoreSnapshot,
                selectedLocalDate,
                sourceContext.PlayHistorySnapshot?.Bmz?.LampObservations,
                today,
                timeZone,
                cancellationToken);
        }

        ReadChangesResult readResult = ReadChanges(sourceContext, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!readResult.IsAvailable)
        {
            return CreateUnavailable(
                currentScoreSnapshot,
                selectedLocalDate,
                today,
                readResult.FailureMessage);
        }

        return PlaylistLampHistoricalScoreSnapshotBuilder.Build(
            currentScoreSnapshot,
            sourceContext.ActiveScoreSource,
            selectedLocalDate,
            readResult.Changes,
            today,
            timeZone);
    }

    private static ReadChangesResult ReadChanges(
        PlaylistLampHistoricalScoreSourceContext sourceContext,
        CancellationToken cancellationToken)
    {
        try
        {
            if (sourceContext.ActiveScoreSource == ActiveScoreSource.Lr2)
            {
                Lr2PlayHistoryReadResult captured = sourceContext.PlayHistorySnapshot?.Lr2;
                if (captured == null) { return ReadChangesResult.Unavailable(string.Empty); }
                Lr2PlayHistoryReadResult result = Lr2PlayHistoryReader.ForPurpose(captured, true, true);
                if (result.HasErrors)
                {
                    return ReadChangesResult.Unavailable(DescribeDiagnostics(result.Diagnostics));
                }
                var changes = new List<PlaylistLampHistoricalScoreChange>(result.Rows.Count);
                foreach (Lr2PlayHistoryRecord row in result.Rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    changes.Add(new PlaylistLampHistoricalScoreChange(
                        ActiveScoreSource.Lr2,
                        row?.hash,
                        row?.history_id ?? 0L,
                        row?.played_at ?? 0L,
                        row?.old_playcount,
                        row?.old_clear,
                        row?.old_op_history,
                        row?.old_exscore,
                        row?.old_totalnotes));
                }
                return ReadChangesResult.Available(changes);
            }

            if (sourceContext.ActiveScoreSource == ActiveScoreSource.Beatoraja)
            {
                BeatorajaPlayHistoryReadResult result = sourceContext.PlayHistorySnapshot?.Beatoraja;
                if (result == null) { return ReadChangesResult.Unavailable(string.Empty); }
                if (result.SchemaStatus != Lr2PlayHistorySchemaStatus.Installed || result.HasErrors)
                {
                    // scorelog欠落はWarningでも読取不能です。playerだけの警告を失敗理由へ取り違えません。
                    return ReadChangesResult.Unavailable(DescribeDiagnostics(result.Diagnostics
                        .Where(diagnostic => string.Equals(diagnostic.SourcePath, result.SourceProfile.SourcePath, StringComparison.OrdinalIgnoreCase)).ToArray()));
                }
                var changes = new List<PlaylistLampHistoricalScoreChange>(result.Rows.Count);
                foreach (BeatorajaPlayHistoryRecord row in result.Rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int? totalNotes = row?.notes > 0 ? row.notes : null;
                    changes.Add(new PlaylistLampHistoricalScoreChange(
                        ActiveScoreSource.Beatoraja,
                        row?.sha256,
                        row?.history_id ?? 0L,
                        row?.played_at ?? 0L,
                        null,
                        row?.old_clear,
                        null,
                        row?.old_exscore,
                        totalNotes));
                }
                return ReadChangesResult.Available(changes);
            }

            return ReadChangesResult.Unavailable("No active score provider is configured.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            PlayHistoryReadDiagnostics.Report(exception, sourceContext.ActiveScoreSource.ToString(), "historical_score_changes", sourceContext.PlayHistorySnapshot?.ScoreDbPath);
            return ReadChangesResult.Unavailable(exception.Message);
        }
    }

    private static PlaylistLampHistoricalScoreSnapshotResult CreateUnavailable(
        PlaylistLampScoreSnapshot currentScoreSnapshot,
        DateTime? selectedLocalDate,
        DateTime today,
        string message)
    {
        PlaylistLampHistoricalDateRange range = new(null, today);
        if (!selectedLocalDate.HasValue)
        {
            return new PlaylistLampHistoricalScoreSnapshotResult(
                currentScoreSnapshot,
                range,
                null,
                PlaylistLampHistoricalSnapshotStatus.Latest,
                message);
        }
        return new PlaylistLampHistoricalScoreSnapshotResult(
            CreateFailedScoreSnapshot(currentScoreSnapshot, message),
            range,
            selectedLocalDate,
            PlaylistLampHistoricalSnapshotStatus.Unavailable,
            message);
    }

    private static PlaylistLampScoreSnapshot CreateFailedScoreSnapshot(
        PlaylistLampScoreSnapshot currentScoreSnapshot,
        string message)
    {
        return currentScoreSnapshot.WithScores(
            new Dictionary<string, PlaylistLampScore>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, PlaylistLampScore>(StringComparer.OrdinalIgnoreCase),
            message,
            ScoreTableLoadStatus.Failed);
    }

    private static string DescribeDiagnostics(IReadOnlyList<PlayHistoryDiagnostic> diagnostics)
    {
        PlayHistoryDiagnostic diagnostic = diagnostics?.FirstOrDefault(item => item?.Severity == PlayHistoryDiagnosticSeverity.Error)
            ?? diagnostics?.FirstOrDefault();
        return string.IsNullOrWhiteSpace(diagnostic?.Message)
            ? "Historical score history could not be read."
            : diagnostic.Message;
    }

    private sealed class ReadChangesResult
    {
        private ReadChangesResult(bool isAvailable, IReadOnlyList<PlaylistLampHistoricalScoreChange> changes, string failureMessage)
        {
            IsAvailable = isAvailable;
            Changes = changes ?? [];
            FailureMessage = failureMessage ?? string.Empty;
        }

        internal bool IsAvailable { get; }

        internal IReadOnlyList<PlaylistLampHistoricalScoreChange> Changes { get; }

        internal string FailureMessage { get; }

        internal static ReadChangesResult Available(IReadOnlyList<PlaylistLampHistoricalScoreChange> changes)
            => new(true, changes, string.Empty);

        internal static ReadChangesResult Unavailable(string message)
            => new(false, [], message);
    }
}

/// <summary>
/// 公開済みの現在成績と履歴から、情報源ごとの規則で基準日の成績を作ります。
/// </summary>
internal static class PlaylistLampHistoricalScoreSnapshotBuilder
{
    /// <summary>
    /// 指定時刻帯の翌日境界以降の履歴を時刻・同時刻の行IDの降順で巻き戻し、最新または過去スコアを構築します。
    /// </summary>
    /// <param name="currentScoreSnapshot">現在の変更不能なスコア。</param>
    /// <param name="activeSource">使用中の情報源。</param>
    /// <param name="selectedLocalDate">基準日のローカル日付。nullは最新。</param>
    /// <param name="changes">情報源の履歴行。順序は問いません。</param>
    /// <param name="todayLocalDate">今日の日付の明示値。省略時は指定時刻帯の今日。</param>
    /// <param name="timeZone">履歴行の日付と翌日境界へ共通に使う時刻帯。省略時はローカル時刻帯。</param>
    /// <returns>変更不能な過去スコアの復元結果。</returns>
    internal static PlaylistLampHistoricalScoreSnapshotResult Build(
        PlaylistLampScoreSnapshot currentScoreSnapshot,
        ActiveScoreSource activeSource,
        DateTime? selectedLocalDate,
        IEnumerable<PlaylistLampHistoricalScoreChange> changes,
        DateTime? todayLocalDate = null,
        TimeZoneInfo timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(currentScoreSnapshot);
        timeZone ??= TimeZoneInfo.Local;
        var today = DateTime.SpecifyKind((todayLocalDate ?? TimeZoneInfo.ConvertTime(DateTimeOffset.Now, timeZone).Date).Date, DateTimeKind.Unspecified);
        var rows = (changes ?? [])
            .Where(row => row != null && row.Source == activeSource)
            .ToList();
        DateTime? earliest = null;
        foreach (PlaylistLampHistoricalScoreChange row in rows)
        {
            if (!TryToLocalDate(row.PlayedAtUnixSeconds, timeZone, out DateTime localDate))
            {
                return CreateUnavailable(
                    currentScoreSnapshot,
                    selectedLocalDate,
                    today,
                    "Historical score row has an invalid Unix timestamp.");
            }
            if (localDate > today)
            {
                continue;
            }
            earliest = !earliest.HasValue || localDate < earliest.Value ? localDate : earliest;
        }
        PlaylistLampHistoricalDateRange range = new(earliest, today);

        if (!selectedLocalDate.HasValue)
        {
            return new PlaylistLampHistoricalScoreSnapshotResult(
                currentScoreSnapshot,
                range,
                null,
                PlaylistLampHistoricalSnapshotStatus.Latest);
        }

        var selected = DateTime.SpecifyKind(selectedLocalDate.Value.Date, DateTimeKind.Unspecified);
        if (!range.Contains(selected))
        {
            return CreateOutsideRange(currentScoreSnapshot, range, selected);
        }

        long cutoffUnixSeconds = LocalDateBoundary.ToUnixSeconds(selected.AddDays(1), timeZone);
        var futureRows = rows
            .Where(row => row.PlayedAtUnixSeconds >= cutoffUnixSeconds)
            .OrderByDescending(row => row.PlayedAtUnixSeconds)
            .ThenByDescending(row => row.SourceId)
            .ToList();
        var byHash = new Dictionary<string, PlaylistLampScore>(currentScoreSnapshot.ScoresByHash, StringComparer.OrdinalIgnoreCase);
        var bySha256 = new Dictionary<string, PlaylistLampScore>(currentScoreSnapshot.ScoresBySha256, StringComparer.OrdinalIgnoreCase);
        foreach (PlaylistLampHistoricalScoreChange row in futureRows)
        {
            if (string.IsNullOrWhiteSpace(row.ChartKey))
            {
                return new PlaylistLampHistoricalScoreSnapshotResult(
                    CreateFailedScoreSnapshot(currentScoreSnapshot, "Historical score row has no chart identity."),
                    range,
                    selected,
                    PlaylistLampHistoricalSnapshotStatus.Unavailable,
                    "Historical score row has no chart identity.");
            }
            if (!TryBuildOldScore(row, out PlaylistLampScore oldScore, out bool explicitNoScore, out string failureMessage))
            {
                return new PlaylistLampHistoricalScoreSnapshotResult(
                    CreateFailedScoreSnapshot(currentScoreSnapshot, failureMessage),
                    range,
                    selected,
                    PlaylistLampHistoricalSnapshotStatus.Unavailable,
                    failureMessage);
            }
            if (row.Source == ActiveScoreSource.Lr2)
            {
                if (explicitNoScore)
                {
                    byHash.Remove(row.ChartKey);
                }
                else
                {
                    byHash[row.ChartKey] = oldScore;
                }
            }
            else
            {
                if (explicitNoScore)
                {
                    bySha256.Remove(row.ChartKey);
                }
                else
                {
                    bySha256[row.ChartKey] = oldScore;
                }
            }
        }

        PlaylistLampScoreSnapshot snapshot = currentScoreSnapshot.WithScores(byHash, bySha256);
        return new PlaylistLampHistoricalScoreSnapshotResult(
            snapshot,
            range,
            selected,
            PlaylistLampHistoricalSnapshotStatus.Available);
    }

#nullable enable annotations
    /// <summary>
    /// BMZで基準日までに確認したプレイから、最高ランプと最高EXスコアを個別に復元します。
    /// 観測のない現在プレイ済みの譜面は基準日の成績とプレイの有無を不明とします。
    /// </summary>
    /// <param name="currentScoreSnapshot">履歴と同時に取得した現在成績。</param>
    /// <param name="selectedLocalDate">基準日のローカル日付。nullは最新。</param>
    /// <param name="observations">通常ベストと同じ区分の実プレイから発行された観測。nullは読取不可。</param>
    /// <param name="today">指定時刻帯の今日。</param>
    /// <param name="timeZone">観測の日付と翌日境界に使う時刻帯。</param>
    /// <param name="cancellationToken">復元を中断するトークン。</param>
    /// <returns>変更不能な過去スコアの復元結果。</returns>
    internal static PlaylistLampHistoricalScoreSnapshotResult BuildBmz(
        PlaylistLampScoreSnapshot currentScoreSnapshot,
        DateTime? selectedLocalDate,
        IReadOnlyList<BmzLampObservation>? observations,
        DateTime today,
        TimeZoneInfo timeZone,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (observations == null)
        {
            return CreateUnavailable(
                currentScoreSnapshot, selectedLocalDate, today, "BMZ lamp history is unavailable.");
        }

        DateTime? selected = selectedLocalDate is { } date ? DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified) : null;
        long? cutoff = selected.HasValue && selected.Value <= today
            ? LocalDateBoundary.ToUnixSeconds(selected.Value.AddDays(1), timeZone)
            : null;
        long? earliestUnixSeconds = null;
        var bestBySha256 = new Dictionary<string, (ClearType? Clear, int? ExScore, int? ScoredNotes)>(StringComparer.OrdinalIgnoreCase);
        foreach (BmzLampObservation observation in observations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (earliestUnixSeconds == null || observation.PlayedAtUnixSeconds < earliestUnixSeconds)
            {
                earliestUnixSeconds = observation.PlayedAtUnixSeconds;
            }
            if (cutoff == null || observation.PlayedAtUnixSeconds >= cutoff)
            {
                continue;
            }

            bestBySha256.TryGetValue(observation.Sha256, out (ClearType? Clear, int? ExScore, int? ScoredNotes) best);
            if (observation.Clear is { } clear && (best.Clear == null || clear > best.Clear))
            {
                best.Clear = clear;
            }
            if (observation.ExScore is { } exScore && (best.ExScore == null || exScore > best.ExScore))
            {
                best.ExScore = exScore;
                best.ScoredNotes = observation.ScoredNotes;
            }
            bestBySha256[observation.Sha256] = best;
        }

        DateTime? earliest = null;
        if (earliestUnixSeconds is { } seconds)
        {
            if (!TryToLocalDate(seconds, timeZone, out DateTime localDate))
            {
                return CreateUnavailable(
                    currentScoreSnapshot, selectedLocalDate, today, "BMZ lamp history has an invalid Unix timestamp.");
            }
            earliest = localDate;
        }
        var range = new PlaylistLampHistoricalDateRange(earliest <= today ? earliest : null, today);
        if (!selected.HasValue)
        {
            return new PlaylistLampHistoricalScoreSnapshotResult(
                currentScoreSnapshot, range, null, PlaylistLampHistoricalSnapshotStatus.Latest);
        }
        if (!range.Contains(selected.Value))
        {
            return CreateOutsideRange(currentScoreSnapshot, range, selected.Value);
        }

        var bySha256 = new Dictionary<string, PlaylistLampScore>(StringComparer.OrdinalIgnoreCase);
        foreach ((string sha256, (ClearType? Clear, int? ExScore, int? ScoredNotes) best) in bestBySha256)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bySha256.Add(sha256, PlaylistLampScore.FromBmzObservation(sha256, best.Clear, best.ExScore, best.ScoredNotes));
        }
        foreach ((string sha256, PlaylistLampScore current) in currentScoreSnapshot.ScoresBySha256)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (current.HasPlayed == true)
            {
                bySha256.TryAdd(sha256, PlaylistLampScore.UnknownHistory);
            }
        }

        return new PlaylistLampHistoricalScoreSnapshotResult(
            currentScoreSnapshot.WithScores(null, bySha256), range, selected, PlaylistLampHistoricalSnapshotStatus.Available);
    }

#nullable restore annotations

    private static PlaylistLampHistoricalScoreSnapshotResult CreateOutsideRange(
        PlaylistLampScoreSnapshot currentScoreSnapshot,
        PlaylistLampHistoricalDateRange range,
        DateTime selected)
    {
        const string message = "Selected historical date is outside the available range.";
        return new PlaylistLampHistoricalScoreSnapshotResult(
            CreateFailedScoreSnapshot(currentScoreSnapshot, message),
            range,
            selected,
            PlaylistLampHistoricalSnapshotStatus.Unavailable,
            message);
    }

    private static bool TryBuildOldScore(
        PlaylistLampHistoricalScoreChange row,
        out PlaylistLampScore score,
        out bool explicitNoScore,
        out string failureMessage)
    {
        score = null;
        explicitNoScore = false;
        failureMessage = string.Empty;
        if (row.Source == ActiveScoreSource.Lr2 && !row.OldPlayCount.HasValue)
        {
            explicitNoScore = true;
            return true;
        }
        if (row.Source == ActiveScoreSource.Lr2 && row.OldPlayCount is < 0)
        {
            failureMessage = "Historical LR2 score row has a negative old playcount.";
            return false;
        }

        bool noOldScore = !row.OldClear.HasValue
            && !row.OldOperationHistory.HasValue
            && !row.OldExScore.HasValue
            && !row.OldTotalNotes.HasValue;
        if (noOldScore)
        {
            if (row.Source == ActiveScoreSource.Lr2)
            {
                failureMessage = "Historical LR2 score row has incomplete old score values.";
                return false;
            }
            explicitNoScore = true;
            return true;
        }

        if (row.OldClear is not { } oldClear
            || row.OldExScore is not { } oldExScore
            || row.OldTotalNotes is not { } oldTotalNotes)
        {
            failureMessage = "Historical score row has incomplete old score values.";
            return false;
        }
        if (row.Source == ActiveScoreSource.Lr2 && row.OldOperationHistory is not { } oldOperationHistory)
        {
            failureMessage = "Historical LR2 score row has no old option history.";
            return false;
        }
        if (oldExScore < 0
            || oldTotalNotes <= 0
            || (long)oldExScore > 2L * oldTotalNotes
            || !IsValidClearValue(row.Source, oldClear))
        {
            failureMessage = "Historical score row has malformed old score values.";
            return false;
        }

        ClearType clear = row.Source == ActiveScoreSource.Lr2
            ? ClearTypeStorageConverter.FromLr2ScoreValue(oldClear, row.OldOperationHistory!.Value)
            : (ClearType)oldClear;
        score = PlaylistLampScore.FromExScore(
            row.Source == ActiveScoreSource.Lr2 ? row.ChartKey : null,
            row.Source == ActiveScoreSource.Beatoraja ? row.ChartKey : null,
            clear,
            oldExScore,
            oldTotalNotes);
        return true;
    }

    private static bool IsValidClearValue(ActiveScoreSource source, int value)
    {
        if (source == ActiveScoreSource.Beatoraja)
        {
            return value >= (int)ClearType.NO_PLAY && value <= (int)ClearType.MAX;
        }
        return value is 0 or 1 or 2 or 3 or 4 or 5 or 21;
    }

    private static bool TryToLocalDate(long unixSeconds, TimeZoneInfo timeZone, out DateTime localDate)
    {
        try
        {
            localDate = DateTime.SpecifyKind(
                TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(unixSeconds), timeZone).Date,
                DateTimeKind.Unspecified);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            localDate = default;
            return false;
        }
    }

    private static PlaylistLampScoreSnapshot CreateFailedScoreSnapshot(
        PlaylistLampScoreSnapshot currentScoreSnapshot,
        string message)
    {
        return currentScoreSnapshot.WithScores(
            new Dictionary<string, PlaylistLampScore>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, PlaylistLampScore>(StringComparer.OrdinalIgnoreCase),
            message,
            ScoreTableLoadStatus.Failed);
    }

    private static PlaylistLampHistoricalScoreSnapshotResult CreateUnavailable(
        PlaylistLampScoreSnapshot currentScoreSnapshot,
        DateTime? selectedLocalDate,
        DateTime today,
        string message)
    {
        PlaylistLampHistoricalDateRange range = new(null, today);
        if (!selectedLocalDate.HasValue)
        {
            return new PlaylistLampHistoricalScoreSnapshotResult(
                currentScoreSnapshot,
                range,
                null,
                PlaylistLampHistoricalSnapshotStatus.Latest,
                message);
        }
        return new PlaylistLampHistoricalScoreSnapshotResult(
            CreateFailedScoreSnapshot(currentScoreSnapshot, message),
            range,
            selectedLocalDate,
            PlaylistLampHistoricalSnapshotStatus.Unavailable,
            message);
    }
}
