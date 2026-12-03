using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using Ribbit.Net;

namespace BeMusicSeeker.ViewModels;

internal sealed partial class PlaylistCollectionWorkflow
{
    private CancellationToken token;
    private CancellationToken shutdownToken;
    private readonly HashSet<Task> running = [];
    private readonly ConcurrentDictionary<string, byte> stoppedHosts = new(StringComparer.OrdinalIgnoreCase);

    private sealed record SearchItem(Target Target, Stage Stage, IEnumerator<Task> Steps)
    {
        internal bool IsCurrent => Target.Stage == Stage;
    }

    private IEnumerable<SearchItem> EnumerateChartSearches(IReadOnlyList<Target> targets)
    {
        foreach (Target target in targets)
        {
            if (target.Stage != Stage.NotStarted) { continue; }
            target.Stage = Stage.ChartSearch;
            yield return new SearchItem(target, Stage.ChartSearch, FindChart(target).GetEnumerator());
        }
    }

    // 共有結果を待つ対象と、実行中の作業を別に数えます。自動収集の導入中も開始済みの通信は進みます。
    private async Task SearchAndApplyAsync(IEnumerable<SearchItem> searches, int limit, CancellationTokenSource stop)
    {
        using IEnumerator<SearchItem> next = searches.GetEnumerator();
        var ready = new Queue<SearchItem>();
        var waiting = new Dictionary<Task, List<SearchItem>>();
        var chartReady = new Queue<Target>();
        var bodyReady = new Queue<Target>();
        try
        {
            while (true)
            {
                foreach (Task work in running.Where(task => task.IsCompleted).ToArray())
                {
                    running.Remove(work);
                    await work.ConfigureAwait(false);
                }
                foreach (Task work in waiting.Keys.Where(task => task.IsCompleted).ToArray())
                {
                    foreach (SearchItem waiter in waiting[work]) { ready.Enqueue(waiter); }
                    waiting.Remove(work);
                }

                if (token.IsCancellationRequested)
                {
                    if (running.Count == 0) { return; }
                    await Task.WhenAny(running).ConfigureAwait(false);
                    continue;
                }

                // 既に再開できる探索は続け、件数が揃うか、次の新規探索・通信待ちに入る前に準備済みを適用します。
                bool shouldApply = ready.Count == 0 || running.Count >= limit
                    || chartReady.Count >= limit || bodyReady.Count >= limit;
                if (shouldApply && (chartReady.Count > 0 || bodyReady.Count > 0))
                {
                    if (chartReady.Count > 0) { await ApplyReadyAsync(chartReady, Stage.ChartReady, limit, ready).ConfigureAwait(false); }
                    else { await ApplyReadyAsync(bodyReady, Stage.BodyReady, limit, ready).ConfigureAwait(false); }
                    if (installFailed) { await stop.CancelAsync().ConfigureAwait(false); }
                    continue;
                }

                if (running.Count < limit && ready.TryDequeue(out SearchItem current))
                {
                    Advance(current, ready, waiting, chartReady, bodyReady);
                    continue;
                }
                if (running.Count < limit && next.MoveNext())
                {
                    Advance(next.Current, ready, waiting, chartReady, bodyReady);
                    continue;
                }
                if (running.Count == 0 && waiting.Count == 0) { return; }
                await Task.WhenAny(running.Concat(waiting.Keys)).ConfigureAwait(false);
            }
        }
        catch (Exception failure)
        {
            var failures = new List<Exception>();
            try { await stop.CancelAsync().ConfigureAwait(false); }
            catch (Exception cancellationFailure) { failures.Add(cancellationFailure); }
            var joined = Task.WhenAll(running);
            try { await joined.ConfigureAwait(false); }
            catch (OperationCanceledException) when (joined.IsCanceled) { }
            catch (Exception) when (joined.Exception is AggregateException errors) { failures.AddRange(errors.InnerExceptions); }
            if (failures.Count > 0)
            {
                failures.Insert(0, failure);
                throw new AggregateException(failures);
            }
            throw;
        }
        finally
        {
            foreach (SearchItem item in ready) { item.Steps.Dispose(); }
            foreach (List<SearchItem> items in waiting.Values)
            {
                foreach (SearchItem item in items) { item.Steps.Dispose(); }
            }
            running.Clear();
        }
    }

    private static void Advance(SearchItem current, Queue<SearchItem> ready, Dictionary<Task, List<SearchItem>> waiting,
        Queue<Target> chartReady, Queue<Target> bodyReady)
    {
        try
        {
            if (current.IsCurrent && current.Steps.MoveNext())
            {
                Task work = current.Steps.Current;
                if (work.IsCompleted) { ready.Enqueue(current); }
                else
                {
                    if (!waiting.TryGetValue(work, out List<SearchItem> items))
                    {
                        waiting.Add(work, items = []);
                    }
                    items.Add(current);
                }
                return;
            }
            if (current.IsCurrent)
            {
                Target target = current.Target;
                if (current.Stage == Stage.ManualSearch || target.Outcome == Outcome.AlreadyOwned || target.Chart == null)
                {
                    target.Stage = Stage.Done;
                }
                else if (current.Stage == Stage.ChartSearch)
                {
                    target.Stage = Stage.ChartReady;
                    chartReady.Enqueue(target);
                }
                else if (target.Body == null)
                {
                    target.Stage = Stage.Deferred;
                }
                else
                {
                    target.Stage = Stage.BodyReady;
                    bodyReady.Enqueue(target);
                }
            }
        }
        catch
        {
            current.Steps.Dispose();
            throw;
        }
        current.Steps.Dispose();
    }

    private Task<T> StartWork<T>(Func<Task<T>> start)
    {
        Task<T> task = start();
        running.Add(task);
        return task;
    }

    private sealed record LookupResult(IReadOnlyList<PlaylistExternalPackageLookupResult> Candidates, Rejection Rejection = Rejection.NoCandidate);

    private async Task<LookupResult> LookupAsync(string source, Target target, PlaylistCollectionRowUrls row)
    {
        string host = PlaylistExternalPackageLookupService.GetLookupHost(source);
        Rejection rejection = Rejection.NoCandidate;
        void RecordRejection(Rejection reason)
        {
            if (reason > rejection) { rejection = reason; }
        }
        bool MaySend(Uri destination)
        {
            try
            {
                if (target.Stage is not (Stage.ChartSearch or Stage.ChartReady or Stage.BodySearch)
                    || token.IsCancellationRequested) { return false; }
                if (!IsHostStopped(destination)) { return !CollectionInstall.IsOwned(target.Md5); }
                RecordRejection(Rejection.Unavailable);
                return false;
            }
            catch (Exception failure) { throw new InvalidOperationException("Playlist collection lookup could not check send permission.", failure); }
        }
        if (StopSearching(target)) { return new([]); }
        if (host != null && stoppedHosts.ContainsKey(host)) { return new([], Rejection.Unavailable); }
        using Activity activity = host == null ? null : BeginActivity(PlaylistCollectionStage.Lookup, source, target.Md5);
        try
        {
            IReadOnlyList<PlaylistExternalPackageLookupResult> candidates = await providers.LookupCandidatesAsync(source, target.Md5, row.Body, row.Diff, token, MaySend,
                (uri, failure) => RecordRejection(RecordCandidateFailure(failure, uri.Host, source)),
                () => RecordRejection(Rejection.UnsupportedScheme)).ConfigureAwait(false);
            return new(candidates, rejection);
        }
        catch (OperationCanceledException failure) when (PlaylistUrlAcquisitionWorkflow.IsCollectionTransportCancellation(failure, token))
        {
            // 取得元照会の送信と読取りは連結tokenを使います。応答解放の失敗は集約例外で伝わります。
            return new([], rejection);
        }
        catch (Exception failure) when (IsCandidateFailure(failure))
        {
            RecordRejection(RecordCandidateFailure(failure, host, source));
            return new([], rejection);
        }
    }

    private bool IsHostStopped(Uri destination) => stoppedHosts.ContainsKey(destination.IdnHost);

    private bool IsCandidateFailure(Exception failure)
        => failure is HttpRequestException or IOException or InvalidDataException or FormatException
            || (failure is OperationCanceledException && !token.IsCancellationRequested);

    private Rejection RecordCandidateFailure(Exception failure, string host, string source)
    {
        if (failure is HttpRequestException { StatusCode: HttpStatusCode.NotFound }) { return Rejection.NoCandidate; }
        if (failure is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable })
        {
            StopHost((failure as AppHttpRequestException)?.ResponseUri?.IdnHost ?? host);
        }
        transfer.LogDownload("playlist_collection candidate_failed source=" + source + " host=" + host + Environment.NewLine + failure);
        return Rejection.Unavailable;
    }

    private void StopHost(string host)
    {
        if (!string.IsNullOrEmpty(host))
        {
            stoppedHosts.TryAdd(host, 0);
            transfer.LogDownload("playlist_collection paused_host host=" + host);
        }
    }
}
