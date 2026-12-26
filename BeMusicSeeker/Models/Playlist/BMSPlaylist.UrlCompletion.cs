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

    private static readonly Uri playlistUrlCompletionStellaUri = new(PlaylistUrlCompletionSupport.StellaScoreUploadFullJsonUri);

    private readonly ExternalDataCache externalDataCache;

    private readonly object playlistUrlCompletionSnapshotLock = new();

    private readonly SemaphoreSlim playlistUrlCompletionRefreshSemaphore = new(1, 1);

    private PlaylistUrlCompletionSources playlistUrlCompletionSources;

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
        long requestedVersion;
        lock (playlistUrlCompletionSnapshotLock)
        {
            playlistUrlCompletionLatestReason = normalizedReason;
            requestedVersion = Interlocked.Increment(ref playlistUrlCompletionRequestedVersion);
        }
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
        if (IsShutdownRequested) { return; }
        PlaylistUrlCompletionOptionsSnapshot options = GetPlaylistUrlCompletionOptions();
        PlaylistUrlCompletionSources sources = CapturePlaylistUrlCompletionSources(options);
        PlaylistUrlCompletionApplyStats applyStats = ApplyPlaylistUrlCompletionToTableCore(table, options, sources.TsvCandidates, sources.StellaCandidates);
        LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion apply_cached_table reason=" + (reason ?? string.Empty) + " table=" + FormatTextForLog(table.name) + " entries=" + applyStats.EntryCount + " changed=" + applyStats.ChangedEntryCount + " runtimeUrl=" + applyStats.RuntimeUrlCount + " runtimeUrlDiff=" + applyStats.RuntimeUrlDiffCount));
    }

    /// <summary>現在の取得元に対応する保持済み候補を、同期・取込みした表へまとめて適用します。</summary>
    internal void ApplyCachedPlaylistUrlCompletionToTables(IEnumerable<BMSTable> tables, string reason)
    {
        if (IsShutdownRequested) { return; }
        List<BMSTable> tableList = [.. (tables ?? []).Where(table => table != null).Distinct()];
        if (tableList.Count == 0)
        {
            return;
        }
        PlaylistUrlCompletionOptionsSnapshot options = GetPlaylistUrlCompletionOptions();
        PlaylistUrlCompletionSources sources = CapturePlaylistUrlCompletionSources(options);
        PlaylistUrlCompletionApplyStats aggregateStats = default;
        foreach (BMSTable table in tableList)
        {
            aggregateStats.Add(ApplyPlaylistUrlCompletionToTableCore(table, options, sources.TsvCandidates, sources.StellaCandidates));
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
                long targetVersion;
                string reason;
                lock (playlistUrlCompletionSnapshotLock)
                {
                    targetVersion = Interlocked.Read(ref playlistUrlCompletionRequestedVersion);
                    reason = playlistUrlCompletionLatestReason;
                }
                if (Interlocked.Read(ref playlistUrlCompletionCompletedVersion) >= targetVersion)
                {
                    return;
                }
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
        CancellationToken shutdown = startupReadinessCoordinator.ShutdownToken;
        bool isCurrent() => !shutdown.IsCancellationRequested && Interlocked.Read(ref playlistUrlCompletionRequestedVersion) == version;
        shutdown.ThrowIfCancellationRequested();
        LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion start version=" + version + " reason=" + reason));
        await EnsureAllPlaylistEntriesLoadedAsync("playlist_url_completion").ConfigureAwait(false);
        shutdown.ThrowIfCancellationRequested();
        if (!isCurrent()) { return; }

        PlaylistUrlCompletionOptionsSnapshot options = GetPlaylistUrlCompletionOptions();
        if (!options.EnablePlaylistUrlCompletion)
        {
            PlaylistUrlCompletionApplyStats cleared = ClearPlaylistUrlCompletionFromLoadedTables();
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion finish version=" + version + " reason=" + reason + " disabled=true tables=" + cleared.TableCount + " entries=" + cleared.EntryCount + " changed=" + cleared.ChangedEntryCount));
            return;
        }

        string configuredTsvSource = options.PlaylistMd5UrlMappingTsvUri;
        if (!PlaylistUrlCompletionSupport.TryResolveSourceUri(configuredTsvSource, out Uri tsvUri) && !string.IsNullOrWhiteSpace(configuredTsvSource))
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Warn("playlist_url_completion_tsv_invalid_source"));
        }
        bool useStella = options.EnableStellaFullPlaylistUrlCompletion;
        PlaylistUrlCompletionSources previous;
        lock (playlistUrlCompletionSnapshotLock)
        {
            previous = playlistUrlCompletionSources;
        }
        var available = new PlaylistUrlCompletionSources(
            ReadPlaylistUrlCompletionSource(ExternalDataKind.Md5UrlMap, tsvUri, previous.Tsv),
            useStella ? ReadPlaylistUrlCompletionSource(ExternalDataKind.StellaUploadFull, playlistUrlCompletionStellaUri, previous.Stella) : previous.Stella,
            useStella);
        bool applyAvailable = available.HasCandidates || (previous.HasCandidates && (available.HasVersion || tsvUri == null));
        if (applyAvailable)
        {
            bool published = TryPublishPlaylistUrlCompletionSources(available, isCurrent);
            shutdown.ThrowIfCancellationRequested();
            if (!published) { return; }
            ApplyAndLogPlaylistUrlCompletion(options, available, version, reason, "available");
        }
        // 有効な切替先に保存版がなければ、既存行の変更は取得結果と一緒に確定します。
        // それまで前のスナップショットを保持するため、再予約後も解除の要否を判定できます。
        shutdown.ThrowIfCancellationRequested();
        if (!isCurrent()) { return; }

        Task<PlaylistUrlCompletionSourceUpdate> tsvTask = FetchPlaylistUrlCompletionSourceAsync(
            ExternalDataKind.Md5UrlMap, tsvUri, available.Tsv, playlistUrlCompletionTsvHttpClient, playlistUrlCompletionTsvContentFetcher, shutdown);
        Task<PlaylistUrlCompletionSourceUpdate> stellaTask = FetchPlaylistUrlCompletionSourceAsync(
            ExternalDataKind.StellaUploadFull, useStella ? playlistUrlCompletionStellaUri : null, available.Stella,
            playlistUrlCompletionStellaHttpClient, playlistUrlCompletionStellaContentFetcher, shutdown);
        PlaylistUrlCompletionSourceUpdate[] updates = await Task.WhenAll(tsvTask, stellaTask)
            .LoggingAndPropagate((task, _, _, _) =>
            {
                if (task.IsFaulted)
                {
                    LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Warn(task.Exception, "playlist_url_completion_sources_failed version=" + version + " reason=" + reason));
                }
            }).ConfigureAwait(false);
        shutdown.ThrowIfCancellationRequested();
        var refreshed = new PlaylistUrlCompletionSources(updates[0].Version, updates[1].Version, useStella);
        if (refreshed == available && applyAvailable) { return; }
        bool publishedRefresh = TryPublishPlaylistUrlCompletionSources(refreshed, isCurrent);
        shutdown.ThrowIfCancellationRequested();
        if (!publishedRefresh) { return; }
        if ((!applyAvailable && previous.HasCandidates)
            || !ReferenceEquals(refreshed.Tsv?.Snapshot, available.Tsv?.Snapshot)
            || !ReferenceEquals(refreshed.Stella?.Snapshot, available.Stella?.Snapshot))
        {
            ApplyAndLogPlaylistUrlCompletion(options, refreshed, version, reason, "refreshed");
            if (updates[0].Content != null)
            {
                externalDataCache?.Write(ExternalDataKind.Md5UrlMap, tsvUri, updates[0].Content, isCurrent);
            }
            if (updates[1].Content != null)
            {
                externalDataCache?.Write(ExternalDataKind.StellaUploadFull, playlistUrlCompletionStellaUri, updates[1].Content, isCurrent);
            }
        }
        shutdown.ThrowIfCancellationRequested();
    }

    private PlaylistUrlCompletionSourceVersion ReadPlaylistUrlCompletionSource(
        ExternalDataKind kind, Uri source, PlaylistUrlCompletionSourceVersion current)
    {
        if (source == null) { return null; }
        if (PlaylistUrlCompletionSupport.UriEquals(current?.Source, source)) { return current; }

        string content = externalDataCache?.Read(kind, source);
        if (content == null) { return null; }
        PlaylistUrlCompletionSourceSnapshot snapshot = ParsePlaylistUrlCompletionSource(kind, source, content, "cache");
        return snapshot == null ? null : new PlaylistUrlCompletionSourceVersion(source, snapshot, ExternalDataCache.Hash(content), Fetched: false);
    }

    private static async Task<PlaylistUrlCompletionSourceUpdate> FetchPlaylistUrlCompletionSourceAsync(
        ExternalDataKind kind, Uri source, PlaylistUrlCompletionSourceVersion current,
        AppHttpClient httpClient, Func<Uri, CancellationToken, Task<string>> contentFetcher, CancellationToken shutdown)
    {
        if (source == null || current?.Fetched == true) { return new(current, null); }

        string content;
        try
        {
            Task<string> fetch = contentFetcher == null
                ? httpClient.GetStringAsync(source, cancellationToken: shutdown)
                : contentFetcher(source, shutdown);
            content = await fetch.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { throw; }
        // ホスト変換や本文の自動伸張に失敗した例外は、実HTTPの取得境界で判定します。
        catch (Exception failure) when (
            failure is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException
            || (contentFetcher == null && !source.IsFile && failure is (UriFormatException or InvalidDataException)))
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Warn(failure, $"playlist_url_completion_source_failed kind={kind}"));
            return new(current, null);
        }
        shutdown.ThrowIfCancellationRequested();
        string bodyHash = source.IsFile || content == null ? null : ExternalDataCache.Hash(content);
        if (bodyHash != null && bodyHash == current?.BodyHash)
        {
            return new(current with { Fetched = true }, null);
        }

        PlaylistUrlCompletionSourceSnapshot snapshot = ParsePlaylistUrlCompletionSource(kind, source, content, "response");
        return snapshot == null ? new(current, null) : new(new(source, snapshot, bodyHash, Fetched: true), source.IsFile ? null : content);
    }

    private static PlaylistUrlCompletionSourceSnapshot ParsePlaylistUrlCompletionSource(
        ExternalDataKind kind, Uri source, string content, string origin)
    {
        try
        {
            return kind == ExternalDataKind.Md5UrlMap
                ? PlaylistUrlCompletionSupport.ParseMd5UrlMappingTsv(content, requireTsvStructure: !source.IsFile)
                : PlaylistUrlCompletionSupport.ParseStellaUploadFullJson(content ?? string.Empty);
        }
        catch (Exception failure) when (failure is JsonException or FormatException)
        {
            LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Warn(failure, $"playlist_url_completion_format_failed kind={kind} origin={origin}"));
            return null;
        }
    }

    private bool TryPublishPlaylistUrlCompletionSources(PlaylistUrlCompletionSources sources, Func<bool> isCurrent)
    {
        lock (playlistUrlCompletionSnapshotLock)
        {
            if (!isCurrent()) { return false; }
            playlistUrlCompletionSources = sources;
            return true;
        }
    }

    private PlaylistUrlCompletionSources CapturePlaylistUrlCompletionSources(PlaylistUrlCompletionOptionsSnapshot options)
    {
        PlaylistUrlCompletionSupport.TryResolveSourceUri(options.PlaylistMd5UrlMappingTsvUri, out Uri source);
        lock (playlistUrlCompletionSnapshotLock)
        {
            PlaylistUrlCompletionSources current = playlistUrlCompletionSources;
            return new(
                PlaylistUrlCompletionSupport.UriEquals(current.Tsv?.Source, source) ? current.Tsv : null,
                current.Stella,
                options.EnableStellaFullPlaylistUrlCompletion);
        }
    }

    private void ApplyAndLogPlaylistUrlCompletion(
        PlaylistUrlCompletionOptionsSnapshot options, PlaylistUrlCompletionSources sources, long version, string reason, string phase)
    {
        PlaylistUrlCompletionApplyStats applied = ApplyPlaylistUrlCompletionToLoadedTablesCore(options, sources);
        PlaylistUrlCompletionSourceSnapshot tsv = sources.Tsv?.Snapshot ?? PlaylistUrlCompletionSourceSnapshot.Empty;
        PlaylistUrlCompletionSourceSnapshot stella = sources.UseStella ? sources.Stella?.Snapshot ?? PlaylistUrlCompletionSourceSnapshot.Empty : PlaylistUrlCompletionSourceSnapshot.Empty;
        LogPlaylistUrlCompletionDiagnostic(() => NLogWrapper.FileLogger?.Info("playlist_url_completion apply version=" + version + " reason=" + reason + " phase=" + phase + " tsvCandidates=" + tsv.CandidateCount + " tsvDuplicateSkipped=" + tsv.DuplicateCount + " tsvIgnored=" + tsv.IgnoredRowCount + " stellaCandidates=" + stella.CandidateCount + " stellaDuplicateSkipped=" + stella.DuplicateCount + " stellaIgnored=" + stella.IgnoredRowCount + " tables=" + applied.TableCount + " entries=" + applied.EntryCount + " changed=" + applied.ChangedEntryCount + " runtimeUrl=" + applied.RuntimeUrlCount + " runtimeUrlDiff=" + applied.RuntimeUrlDiffCount));
    }

    private PlaylistUrlCompletionApplyStats ApplyPlaylistUrlCompletionToLoadedTablesCore(
        PlaylistUrlCompletionOptionsSnapshot options,
        PlaylistUrlCompletionSources sources)
    {
        List<BMSTable> tableSnapshot;
        using (rwlockBMSTables.GetReaderGuard())
        {
            tableSnapshot = [.. BMSTables];
        }
        PlaylistUrlCompletionApplyStats aggregateStats = default;
        IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> tsvCandidates = sources.TsvCandidates;
        IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> stellaCandidates = sources.StellaCandidates;
        foreach (BMSTable table in tableSnapshot)
        {
            startupReadinessCoordinator.ShutdownToken.ThrowIfCancellationRequested();
            aggregateStats.Add(ApplyPlaylistUrlCompletionToTableCore(table, options, tsvCandidates, stellaCandidates));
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
            startupReadinessCoordinator.ShutdownToken.ThrowIfCancellationRequested();
            aggregateStats.Add(ClearPlaylistUrlCompletionFromTable(table));
        }
        return aggregateStats;
    }

    private PlaylistUrlCompletionApplyStats ApplyPlaylistUrlCompletionToTableCore(
        BMSTable table,
        PlaylistUrlCompletionOptionsSnapshot options,
        IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> tsvSnapshot,
        IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> stellaSnapshot)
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

    private sealed record PlaylistUrlCompletionSourceVersion(
        Uri Source, PlaylistUrlCompletionSourceSnapshot Snapshot, string BodyHash, bool Fetched);

    private readonly record struct PlaylistUrlCompletionSourceUpdate(PlaylistUrlCompletionSourceVersion Version, string Content);

    private readonly record struct PlaylistUrlCompletionSources(
        PlaylistUrlCompletionSourceVersion Tsv, PlaylistUrlCompletionSourceVersion Stella, bool UseStella)
    {
        public bool HasVersion => Tsv != null || (UseStella && Stella != null);

        public bool HasCandidates => Tsv?.Snapshot.CandidateCount > 0 || (UseStella && Stella?.Snapshot.CandidateCount > 0);

        public IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> TsvCandidates =>
            Tsv?.Snapshot.Candidates ?? PlaylistUrlCompletionSourceSnapshot.Empty.Candidates;

        public IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> StellaCandidates =>
            UseStella ? Stella?.Snapshot.Candidates ?? PlaylistUrlCompletionSourceSnapshot.Empty.Candidates
                : PlaylistUrlCompletionSourceSnapshot.Empty.Candidates;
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
