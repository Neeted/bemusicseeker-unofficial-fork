using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.BmsLibraryInternal;
using Newtonsoft.Json;
using Ribbit.Logging;
using Ribbit.Net;
using Ribbit.Util.Extensions;

namespace BeMusicSeeker.Models;

public partial class BMSPlaylist
{
    private const int PlaylistUrlCompletionTimeoutMs = 60000;

    private static readonly AppHttpClient playlistUrlCompletionTsvHttpClient = AppHttpClient.Create(PlaylistUrlCompletionTimeoutMs);

    private static readonly AppHttpClient playlistUrlCompletionStellaHttpClient = AppHttpClient.Create(PlaylistUrlCompletionTimeoutMs);

    private readonly object playlistUrlCompletionSnapshotLock = new();

    private readonly SemaphoreSlim playlistUrlCompletionRefreshSemaphore = new(1, 1);

    private IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> playlistUrlCompletionTsvSnapshot = new Dictionary<string, PlaylistUrlCompletionCandidate>(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> playlistUrlCompletionStellaSnapshot = new Dictionary<string, PlaylistUrlCompletionCandidate>(StringComparer.OrdinalIgnoreCase);

    private Uri playlistUrlCompletionTsvSnapshotSourceUri;

    private bool playlistUrlCompletionTsvSnapshotFetched;

    private bool playlistUrlCompletionStellaSnapshotFetched;

    private long playlistUrlCompletionRequestedVersion;

    private long playlistUrlCompletionCompletedVersion;

    private string playlistUrlCompletionLatestReason = "initial";

    private static void LogPlaylistUrlCompletionDiagnostic(Action write)
    {
        try { write(); }
        catch (Exception) { }
    }

    private PlaylistUrlCompletionOptionsSnapshot GetPlaylistUrlCompletionOptions()
    {
        return playlistUrlCompletionOptionsProvider()
            ?? throw new InvalidOperationException("Playlist URL completion options provider returned null.");
    }

    private bool IsPlaylistUrlCompletionEnabled()
    {
        return GetPlaylistUrlCompletionOptions().EnablePlaylistUrlCompletion;
    }

    /// <summary>
    /// プレイリスト URL 補完の再取得と再適用をバックグラウンドで予約します。
    /// 初期化や外部同期と競合しても最新要求だけへ収束するよう、versioning と単一実行セマフォで直列化します。
    /// 診断だけの失敗は隔離し、内部故障と所有する取消しは実処理の終端として返します。
    /// </summary>
    /// <param name="reason">ログに残す呼び出し理由。</param>
    internal void SchedulePlaylistUrlCompletionRefresh(string reason)
    {
        string normalizedReason = string.IsNullOrWhiteSpace(reason) ? "unspecified" : reason;
        playlistUrlCompletionLatestReason = normalizedReason;
        long requestedVersion = Interlocked.Increment(ref playlistUrlCompletionRequestedVersion);
        LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion schedule version=" + requestedVersion + " reason=" + normalizedReason));
        async Task work()
        {
            if (IsShutdownRequested)
            {
                LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion skipped reason=shutdown_requested requestReason=" + normalizedReason));
                return;
            }
            // 実処理の故障を成功に変換せず、所有スケジューラーの終端へ返します。
            await RefreshPlaylistUrlCompletionLoopAsync().ConfigureAwait(false);
        }
        if (StartupBackgroundTaskScheduler != null)
        {
            if (StartupBackgroundTaskScheduler("playlist_url_completion", normalizedReason, null, work))
            {
                return;
            }
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion skipped reason=startup_scheduler_rejected requestReason=" + normalizedReason));
            return;
        }
        if (IsShutdownRequested)
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion skipped reason=shutdown_requested requestReason=" + normalizedReason));
            return;
        }
        Task.Run(work).ObserveFault((task, _, _, _) =>
            NLogWrapper.FileLogger?.Warn(task.Exception, "playlist_url_completion_refresh_failed reason=" + normalizedReason));
    }

    /// <summary>
    /// 既に保持している補完スナップショットだけを使って、単一プレイリストへランタイム補完を適用します。
    /// 外部同期直後の新テーブルへ即時反映したいときに使い、補完のために DB 保存は行いません。
    /// </summary>
    /// <param name="table">適用対象のプレイリスト。</param>
    /// <param name="reason">ログに残す呼び出し理由。</param>
    internal void ApplyCachedPlaylistUrlCompletionToTable(BMSTable table, string reason)
    {
        if (table == null)
        {
            throw new ArgumentNullException(nameof(table));
        }
        PlaylistUrlCompletionOptionsSnapshot options = GetPlaylistUrlCompletionOptions();
        PlaylistUrlCompletionApplyStats applyStats = ApplyPlaylistUrlCompletionToTableCore(table, options);
        LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion apply_cached_table reason=" + (reason ?? string.Empty) + " table=" + FormatTextForLog(table.name) + " entries=" + applyStats.EntryCount + " changed=" + applyStats.ChangedEntryCount + " runtimeUrl=" + applyStats.RuntimeUrlCount + " runtimeUrlDiff=" + applyStats.RuntimeUrlDiffCount));
    }

    internal void ApplyCachedPlaylistUrlCompletionToTables(IEnumerable<BMSTable> tables, string reason)
    {
        List<BMSTable> tableList = [.. (tables ?? []).Where(table => table != null).Distinct()];
        if (tableList.Count == 0)
        {
            return;
        }
        PlaylistUrlCompletionOptionsSnapshot options = GetPlaylistUrlCompletionOptions();
        PlaylistUrlCompletionApplyStats aggregateStats = default;
        foreach (BMSTable table in tableList)
        {
            aggregateStats.Add(ApplyPlaylistUrlCompletionToTableCore(table, options));
        }
        LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion apply_cached_tables reason=" + (reason ?? string.Empty) + " tables=" + aggregateStats.TableCount + " entries=" + aggregateStats.EntryCount + " changed=" + aggregateStats.ChangedEntryCount + " runtimeUrl=" + aggregateStats.RuntimeUrlCount + " runtimeUrlDiff=" + aggregateStats.RuntimeUrlDiffCount));
    }

    private async Task RefreshPlaylistUrlCompletionLoopAsync()
    {
        await playlistUrlCompletionRefreshSemaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            while (true)
            {
                long targetVersion = Interlocked.Read(ref playlistUrlCompletionRequestedVersion);
                if (Interlocked.Read(ref playlistUrlCompletionCompletedVersion) >= targetVersion)
                {
                    return;
                }
                string reason = playlistUrlCompletionLatestReason;
                await RefreshPlaylistUrlCompletionCoreAsync(targetVersion, reason).ConfigureAwait(false);
                Interlocked.Exchange(ref playlistUrlCompletionCompletedVersion, targetVersion);
                if (Interlocked.Read(ref playlistUrlCompletionRequestedVersion) == targetVersion)
                {
                    return;
                }
                // NOTE:
                // 起動直後や連続リロードでは複数トリガーが短時間に重なります。
                // ここで最新 version を取り直すことで、中間要求を捨てつつ最後の 1 回だけを確実に反映します。
            }
        }
        finally
        {
            playlistUrlCompletionRefreshSemaphore.Release();
        }
    }

    private async Task RefreshPlaylistUrlCompletionCoreAsync(long version, string reason)
    {
        startupReadinessCoordinator.ShutdownToken.ThrowIfCancellationRequested();
        LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion start version=" + version + " reason=" + reason));
        await EnsureAllPlaylistEntriesLoadedAsync("playlist_url_completion").ConfigureAwait(false);
        PlaylistUrlCompletionOptionsSnapshot options = GetPlaylistUrlCompletionOptions();
        if (!options.EnablePlaylistUrlCompletion)
        {
            PlaylistUrlCompletionApplyStats disabledApplyStats = ClearPlaylistUrlCompletionFromLoadedTables();
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion finish version=" + version + " reason=" + reason + " disabled=true tables=" + disabledApplyStats.TableCount + " entries=" + disabledApplyStats.EntryCount + " changed=" + disabledApplyStats.ChangedEntryCount));
            return;
        }
        string configuredTsvSource = options.PlaylistMd5UrlMappingTsvUri;
        Uri tsvSourceUri = null;
        bool hasConfiguredTsvSource = !string.IsNullOrWhiteSpace(configuredTsvSource);
        bool hasValidConfiguredTsvSource = !hasConfiguredTsvSource || PlaylistUrlCompletionSupport.TryResolveSourceUri(configuredTsvSource, out tsvSourceUri);
        if (hasConfiguredTsvSource && !hasValidConfiguredTsvSource)
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Warn("playlist_url_completion_tsv_invalid_source raw=" + configuredTsvSource));
        }
        Task<PlaylistUrlCompletionRefreshSourceResult> tsvTask = FetchPlaylistUrlCompletionTsvSnapshotAsync(tsvSourceUri, hasConfiguredTsvSource, hasValidConfiguredTsvSource);
        Task<PlaylistUrlCompletionRefreshSourceResult> stellaTask = FetchPlaylistUrlCompletionStellaSnapshotAsync(options);
        PlaylistUrlCompletionRefreshSourceResult[] refreshResults = await Task.WhenAll(tsvTask, stellaTask)
            .LoggingAndPropagate((task, _, _, _) =>
            {
                if (task.IsFaulted)
                {
                    // 並行した取得元の失敗をここで診断し、表示用の例外履歴は保持しません。
                    NLogWrapper.FileLogger?.Warn(task.Exception, "playlist_url_completion_sources_failed version=" + version + " reason=" + reason);
                }
            }).ConfigureAwait(false);
        startupReadinessCoordinator.ShutdownToken.ThrowIfCancellationRequested();
        PlaylistUrlCompletionRefreshSourceResult tsvResult = refreshResults[0];
        PlaylistUrlCompletionRefreshSourceResult stellaResult = refreshResults[1];
        PlaylistUrlCompletionApplyStats applyStats = ApplyPlaylistUrlCompletionToLoadedTablesCore(
            options,
            tsvResult.Snapshot.Candidates,
            stellaResult.Snapshot.Candidates);
        LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion finish version=" + version + " reason=" + reason + " tsvCandidates=" + tsvResult.Snapshot.CandidateCount + " tsvDuplicateSkipped=" + tsvResult.Snapshot.DuplicateCount + " tsvIgnored=" + tsvResult.Snapshot.IgnoredRowCount + " tsvSnapshotReplaced=" + tsvResult.ShouldReplaceSnapshot.ToString().ToLowerInvariant() + " tsvSnapshotCached=" + tsvResult.UsedCachedSnapshot.ToString().ToLowerInvariant() + " stellaCandidates=" + stellaResult.Snapshot.CandidateCount + " stellaDuplicateSkipped=" + stellaResult.Snapshot.DuplicateCount + " stellaIgnored=" + stellaResult.Snapshot.IgnoredRowCount + " stellaSnapshotReplaced=" + stellaResult.ShouldReplaceSnapshot.ToString().ToLowerInvariant() + " stellaSnapshotCached=" + stellaResult.UsedCachedSnapshot.ToString().ToLowerInvariant() + " tables=" + applyStats.TableCount + " entries=" + applyStats.EntryCount + " changed=" + applyStats.ChangedEntryCount + " runtimeUrl=" + applyStats.RuntimeUrlCount + " runtimeUrlDiff=" + applyStats.RuntimeUrlDiffCount));
    }

    private async Task<PlaylistUrlCompletionRefreshSourceResult> FetchPlaylistUrlCompletionTsvSnapshotAsync(Uri sourceUri, bool hasConfiguredSource, bool hasValidConfiguredSource)
    {
        if (!hasConfiguredSource)
        {
            lock (playlistUrlCompletionSnapshotLock)
            {
                playlistUrlCompletionTsvSnapshot = PlaylistUrlCompletionSourceSnapshot.Empty.Candidates;
                playlistUrlCompletionTsvSnapshotFetched = true;
                playlistUrlCompletionTsvSnapshotSourceUri = null;
            }
            return PlaylistUrlCompletionRefreshSourceResult.ReplaceWith(PlaylistUrlCompletionSourceSnapshot.Empty);
        }
        if (!hasValidConfiguredSource || sourceUri == null)
        {
            return PlaylistUrlCompletionRefreshSourceResult.KeepCurrent(GetCachedPlaylistUrlCompletionTsvSnapshot());
        }
        lock (playlistUrlCompletionSnapshotLock)
        {
            if (playlistUrlCompletionTsvSnapshotFetched && PlaylistUrlCompletionSupport.UriEquals(playlistUrlCompletionTsvSnapshotSourceUri, sourceUri))
            {
                return PlaylistUrlCompletionRefreshSourceResult.FromCache(new PlaylistUrlCompletionSourceSnapshot(playlistUrlCompletionTsvSnapshot, 0, 0));
            }
        }
        try
        {
            string content = await FetchPlaylistUrlCompletionTsvContentAsync(sourceUri, startupReadinessCoordinator.ShutdownToken).ConfigureAwait(false);
            startupReadinessCoordinator.ShutdownToken.ThrowIfCancellationRequested();
            PlaylistUrlCompletionSourceSnapshot snapshot = PlaylistUrlCompletionSupport.ParseMd5UrlMappingTsv(content);
            lock (playlistUrlCompletionSnapshotLock)
            {
                playlistUrlCompletionTsvSnapshot = snapshot.Candidates;
                playlistUrlCompletionTsvSnapshotFetched = true;
                playlistUrlCompletionTsvSnapshotSourceUri = sourceUri;
            }
            return PlaylistUrlCompletionRefreshSourceResult.ReplaceWith(snapshot);
        }
        catch (OperationCanceledException) when (startupReadinessCoordinator.IsShutdownRequested) { throw; }
        catch (TaskCanceledException ex)
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Warn(ex, "playlist_url_completion_tsv_timeout source=" + sourceUri + " timeoutMs=" + PlaylistUrlCompletionTimeoutMs));
            return PlaylistUrlCompletionRefreshSourceResult.KeepCurrent(GetCachedPlaylistUrlCompletionTsvSnapshot());
        }
        catch (Exception ex2) when (ex2 is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Warn(ex2, "playlist_url_completion_tsv_failed source=" + sourceUri));
            return PlaylistUrlCompletionRefreshSourceResult.KeepCurrent(GetCachedPlaylistUrlCompletionTsvSnapshot());
        }
    }

    private async Task<PlaylistUrlCompletionRefreshSourceResult> FetchPlaylistUrlCompletionStellaSnapshotAsync(PlaylistUrlCompletionOptionsSnapshot options)
    {
        if (!options.EnableStellaFullPlaylistUrlCompletion)
        {
            return PlaylistUrlCompletionRefreshSourceResult.KeepCurrent(GetCachedPlaylistUrlCompletionStellaSnapshot());
        }
        var stellaUri = new Uri(PlaylistUrlCompletionSupport.StellaScoreUploadFullJsonUri, UriKind.Absolute);
        lock (playlistUrlCompletionSnapshotLock)
        {
            if (playlistUrlCompletionStellaSnapshotFetched)
            {
                return PlaylistUrlCompletionRefreshSourceResult.FromCache(new PlaylistUrlCompletionSourceSnapshot(playlistUrlCompletionStellaSnapshot, 0, 0));
            }
        }
        try
        {
            string content = await FetchPlaylistUrlCompletionStellaContentAsync(stellaUri, startupReadinessCoordinator.ShutdownToken).ConfigureAwait(false);
            startupReadinessCoordinator.ShutdownToken.ThrowIfCancellationRequested();
            PlaylistUrlCompletionSourceSnapshot snapshot = PlaylistUrlCompletionSupport.ParseStellaUploadFullJson(content);
            lock (playlistUrlCompletionSnapshotLock)
            {
                playlistUrlCompletionStellaSnapshot = snapshot.Candidates;
                playlistUrlCompletionStellaSnapshotFetched = true;
            }
            return PlaylistUrlCompletionRefreshSourceResult.ReplaceWith(snapshot);
        }
        catch (OperationCanceledException) when (startupReadinessCoordinator.IsShutdownRequested) { throw; }
        catch (TaskCanceledException ex)
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Warn(ex, "playlist_url_completion_stella_timeout source=" + stellaUri + " timeoutMs=" + PlaylistUrlCompletionTimeoutMs));
            return PlaylistUrlCompletionRefreshSourceResult.KeepCurrent(GetCachedPlaylistUrlCompletionStellaSnapshot());
        }
        catch (Exception ex2) when (ex2 is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or JsonException or FormatException)
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Warn(ex2, "playlist_url_completion_stella_failed source=" + stellaUri));
            return PlaylistUrlCompletionRefreshSourceResult.KeepCurrent(GetCachedPlaylistUrlCompletionStellaSnapshot());
        }
    }

    private PlaylistUrlCompletionSourceSnapshot GetCachedPlaylistUrlCompletionTsvSnapshot()
    {
        lock (playlistUrlCompletionSnapshotLock)
        {
            return new PlaylistUrlCompletionSourceSnapshot(playlistUrlCompletionTsvSnapshot, 0, 0);
        }
    }

    private PlaylistUrlCompletionSourceSnapshot GetCachedPlaylistUrlCompletionStellaSnapshot()
    {
        lock (playlistUrlCompletionSnapshotLock)
        {
            return new PlaylistUrlCompletionSourceSnapshot(playlistUrlCompletionStellaSnapshot, 0, 0);
        }
    }

    private async Task<string> FetchPlaylistUrlCompletionTsvContentAsync(Uri sourceUri, CancellationToken cancellationToken)
    {
        if (playlistUrlCompletionTsvContentFetcher != null)
        {
            return await playlistUrlCompletionTsvContentFetcher(sourceUri, cancellationToken).ConfigureAwait(false);
        }
        try
        {
            return await playlistUrlCompletionTsvHttpClient.GetStringAsync(sourceUri, null, cancellationToken).ConfigureAwait(false);
        }
        catch (UriFormatException failure) when (!sourceUri.IsFile)
        {
            // HttpClient は取得元または自動転送先の DNS 名を作れないと、この例外を直接返します。
            throw new HttpRequestException("Invalid HTTP host for the TSV source or redirect.", failure);
        }
    }

    private Task<string> FetchPlaylistUrlCompletionStellaContentAsync(Uri sourceUri, CancellationToken cancellationToken)
    {
        if (playlistUrlCompletionStellaContentFetcher != null)
        {
            return playlistUrlCompletionStellaContentFetcher(sourceUri, cancellationToken);
        }
        return playlistUrlCompletionStellaHttpClient.GetStringAsync(sourceUri, null, cancellationToken);
    }

    private PlaylistUrlCompletionApplyStats ApplyPlaylistUrlCompletionToLoadedTablesCore(
        PlaylistUrlCompletionOptionsSnapshot options,
        IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> tsvSnapshot,
        IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> stellaSnapshot)
    {
        List<BMSTable> tableSnapshot;
        using (rwlockBMSTables.GetReaderGuard())
        {
            tableSnapshot = [.. BMSTables];
        }
        PlaylistUrlCompletionApplyStats aggregateStats = default;
        foreach (BMSTable table in tableSnapshot)
        {
            aggregateStats.Add(ApplyPlaylistUrlCompletionToTableCore(table, options, tsvSnapshot, stellaSnapshot));
        }
        return aggregateStats;
    }

    private PlaylistUrlCompletionApplyStats ClearPlaylistUrlCompletionFromLoadedTables()
    {
        List<BMSTable> tableSnapshot;
        using (rwlockBMSTables.GetReaderGuard())
        {
            tableSnapshot = [.. BMSTables];
        }
        PlaylistUrlCompletionApplyStats aggregateStats = default;
        foreach (BMSTable table in tableSnapshot)
        {
            aggregateStats.Add(ClearPlaylistUrlCompletionFromTable(table));
        }
        return aggregateStats;
    }

    private PlaylistUrlCompletionApplyStats ApplyPlaylistUrlCompletionToTableCore(
        BMSTable table,
        PlaylistUrlCompletionOptionsSnapshot options,
        IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> tsvSnapshot = null,
        IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> stellaSnapshot = null)
    {
        if (table == null)
        {
            return default;
        }
        if (!table.ArePlaylistEntriesLoaded)
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion skip_unloaded_table table=\"" + (table.name ?? string.Empty).Replace("\"", "\"\"") + "\""));
            return new PlaylistUrlCompletionApplyStats
            {
                TableCount = 1
            };
        }
        if (!options.EnablePlaylistUrlCompletion)
        {
            return ClearPlaylistUrlCompletionFromTable(table);
        }
        if (!options.EnableStellaFullPlaylistUrlCompletion)
        {
            stellaSnapshot = PlaylistUrlCompletionSourceSnapshot.Empty.Candidates;
        }
        if (tsvSnapshot == null || stellaSnapshot == null)
        {
            lock (playlistUrlCompletionSnapshotLock)
            {
                tsvSnapshot ??= playlistUrlCompletionTsvSnapshot;
                stellaSnapshot ??= playlistUrlCompletionStellaSnapshot;
            }
        }
        var tableStats = new PlaylistUrlCompletionApplyStats
        {
            TableCount = 1
        };
        bool overwriteExisting = options.OverwritePlaylistUrlsWithCompletion;
        List<PlaylistEntryChange> changes = [];
        PlaylistEntryCommitReceipt committed;
        using (table.ReaderWriterLock.GetWriterGuard())
        {
            foreach (BMSTableEntry entry in table.entries ?? Enumerable.Empty<BMSTableEntry>())
            {
                if (entry == null || entry.is_removed || string.IsNullOrWhiteSpace(entry.md5) || string.Equals(entry.md5, BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                tableStats.EntryCount++;
                if (!tsvSnapshot.TryGetValue(entry.md5, out PlaylistUrlCompletionCandidate candidate))
                {
                    stellaSnapshot.TryGetValue(entry.md5, out candidate);
                }
                // NOTE:
                // Stella 補完は TSV に見つからなかった MD5 だけに限定する要件です。
                // そのため URL2 だけ空でも、TSV 側に MD5 がある限り Stella で補うことはしません。
                Uri completedUrl = candidate?.Url;
                Uri completedUrlDiff = candidate?.UrlDiff;
                PlaylistEntryValue before = entry.CaptureValue();
                if (entry.ApplyRuntimeUrlCompletion(completedUrl, completedUrlDiff, overwriteExisting))
                {
                    tableStats.ChangedEntryCount++;
                    changes.Add(table.CaptureEntryChange(entry, before));
                }
                if (entry.RuntimeUrlCompletion != null)
                {
                    tableStats.RuntimeUrlCount++;
                }
                if (entry.RuntimeUrlDiffCompletion != null)
                {
                    tableStats.RuntimeUrlDiffCount++;
                }
            }
            committed = table.CommitEntryValues(changes);
            RegisterEntryCommit(committed);
        }
        try { CompleteReferencesAndOutputs([committed], () => { }); }
        finally { SignalEntryCommitsAvailable(); }
        return tableStats;
    }

    private PlaylistUrlCompletionApplyStats ClearPlaylistUrlCompletionFromTable(BMSTable table)
    {
        if (table == null)
        {
            return default;
        }
        var tableStats = new PlaylistUrlCompletionApplyStats
        {
            TableCount = 1
        };
        if (!table.ArePlaylistEntriesLoaded)
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion clear_skip_unloaded_table table=\"" + (table.name ?? string.Empty).Replace("\"", "\"\"") + "\""));
            return tableStats;
        }
        List<PlaylistEntryChange> changes = [];
        PlaylistEntryCommitReceipt committed;
        using (table.ReaderWriterLock.GetWriterGuard())
        {
            foreach (BMSTableEntry entry in table.entries ?? Enumerable.Empty<BMSTableEntry>())
            {
                if (entry == null || entry.is_removed || string.IsNullOrWhiteSpace(entry.md5) || string.Equals(entry.md5, BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                tableStats.EntryCount++;
                PlaylistEntryValue before = entry.CaptureValue();
                if (entry.ClearRuntimeUrlCompletions())
                {
                    tableStats.ChangedEntryCount++;
                    changes.Add(table.CaptureEntryChange(entry, before));
                }
            }
            committed = table.CommitEntryValues(changes);
            RegisterEntryCommit(committed);
        }
        try { CompleteReferencesAndOutputs([committed], () => { }); }
        finally { SignalEntryCommitsAvailable(); }
        return tableStats;
    }

    private sealed class PlaylistUrlCompletionRefreshSourceResult
    {
        public bool ShouldReplaceSnapshot { get; private set; }

        public bool UsedCachedSnapshot { get; private set; }

        public PlaylistUrlCompletionSourceSnapshot Snapshot { get; private set; }

        public static PlaylistUrlCompletionRefreshSourceResult ReplaceWith(PlaylistUrlCompletionSourceSnapshot snapshot)
        {
            return new PlaylistUrlCompletionRefreshSourceResult
            {
                ShouldReplaceSnapshot = true,
                UsedCachedSnapshot = false,
                Snapshot = snapshot ?? PlaylistUrlCompletionSourceSnapshot.Empty
            };
        }

        public static PlaylistUrlCompletionRefreshSourceResult KeepCurrent(PlaylistUrlCompletionSourceSnapshot snapshot)
        {
            return new PlaylistUrlCompletionRefreshSourceResult
            {
                ShouldReplaceSnapshot = false,
                UsedCachedSnapshot = false,
                Snapshot = snapshot ?? PlaylistUrlCompletionSourceSnapshot.Empty
            };
        }

        public static PlaylistUrlCompletionRefreshSourceResult FromCache(PlaylistUrlCompletionSourceSnapshot snapshot)
        {
            return new PlaylistUrlCompletionRefreshSourceResult
            {
                ShouldReplaceSnapshot = false,
                UsedCachedSnapshot = true,
                Snapshot = snapshot ?? PlaylistUrlCompletionSourceSnapshot.Empty
            };
        }
    }

    private struct PlaylistUrlCompletionApplyStats
    {
        public int TableCount;

        public int EntryCount;

        public int ChangedEntryCount;

        public int RuntimeUrlCount;

        public int RuntimeUrlDiffCount;

        public void Add(PlaylistUrlCompletionApplyStats other)
        {
            TableCount += other.TableCount;
            EntryCount += other.EntryCount;
            ChangedEntryCount += other.ChangedEntryCount;
            RuntimeUrlCount += other.RuntimeUrlCount;
            RuntimeUrlDiffCount += other.RuntimeUrlDiffCount;
        }
    }
}
