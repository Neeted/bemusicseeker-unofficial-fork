using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    private readonly HashSet<Task> started = [];
    private WorkAdmission admission;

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

    // 共有結果を待つ対象と実行中の作業を別に数えます。導入中も開始済みの通信・解析は進みます。
    private async Task SearchAndApplyAsync(IEnumerable<SearchItem> searches, int limit, CancellationTokenSource stop)
    {
        using IEnumerator<SearchItem> next = searches.GetEnumerator();
        var ready = new Queue<SearchItem>();
        var waiting = new Dictionary<Task, List<SearchItem>>();
        var chartReady = new Queue<Target>();
        var bodyReady = new Queue<Target>();
        using var workAdmission = new WorkAdmission(transfer.CollectionClock, limit, options.HostConcurrency, options.BmsSearchRequestInterval, token, transfer.LogDownload);
        admission = workAdmission;
        using CancellationTokenRegistration wakeOnCancel = token.UnsafeRegister(_ => workAdmission.Signal(), null);
        bool canceledWaiting = false;
        try
        {
            while (true)
            {
                Task change = workAdmission.ObserveChanges();
                while (workAdmission.TryTakeCompleted(out Task work))
                {
                    if (started.Remove(work)) { await work.ConfigureAwait(false); }
                    if (waiting.Remove(work, out List<SearchItem> waiters))
                    {
                        foreach (SearchItem waiter in waiters) { ready.Enqueue(waiter); }
                    }
                }

                if (token.IsCancellationRequested)
                {
                    if (!canceledWaiting)
                    {
                        workAdmission.CancelWaiting();
                        canceledWaiting = true;
                    }
                    if (started.Count == 0) { return; }
                    await change.ConfigureAwait(false);
                    continue;
                }

                // 完了済みを先に探索・適用し、並列1でも採択した入力を次の通信より先に確定します。
                bool canAdvance = workAdmission.CanAdvance;
                bool shouldApply = ready.Count == 0 || !canAdvance
                    || chartReady.Count >= limit || bodyReady.Count >= limit;
                if (shouldApply && (chartReady.Count > 0 || bodyReady.Count > 0))
                {
                    if (chartReady.Count > 0) { await ApplyReadyAsync(chartReady, Stage.ChartReady, limit, ready).ConfigureAwait(false); }
                    else { await ApplyReadyAsync(bodyReady, Stage.BodyReady, limit, ready).ConfigureAwait(false); }
                    if (installFailed) { await stop.CancelAsync().ConfigureAwait(false); }
                    continue;
                }

                if (canAdvance && ready.TryDequeue(out SearchItem current))
                {
                    Advance(current, ready, waiting, chartReady, bodyReady);
                    continue;
                }
                if (workAdmission.TryResume()) { continue; }
                if (workAdmission.CanAdvance && next.MoveNext())
                {
                    Advance(next.Current, ready, waiting, chartReady, bodyReady);
                    continue;
                }
                if (started.Count == 0 && waiting.Count == 0 && ready.Count == 0) { return; }
                await change.ConfigureAwait(false);
            }
        }
        catch (Exception failure)
        {
            var failures = new List<Exception>();
            try { await stop.CancelAsync().ConfigureAwait(false); }
            catch (Exception cancellationFailure) { failures.Add(cancellationFailure); }
            workAdmission.CancelWaiting();
            var joined = Task.WhenAll(started);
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
            started.Clear();
        }
    }

    private void Advance(SearchItem current, Queue<SearchItem> ready, Dictionary<Task, List<SearchItem>> waiting,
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
                        if (!started.Contains(work)) { admission.Watch(work); }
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

    private Task<T> StartWork<T>(Func<WorkAdmission.Work, Task<T>> start)
    {
        WorkAdmission.Work work = admission.Start();
        Task<T> task = start(work);
        started.Add(task);
        admission.Watch(task, work);
        return task;
    }

    private sealed record LookupResult(IReadOnlyList<PlaylistExternalPackageLookupResult> Candidates,
        Rejection Rejection = Rejection.NoCandidate, PlaylistBmsSearchPattern Pattern = null);

    private async Task<LookupResult> LookupAsync(string source, Target target, PlaylistCollectionRowUrls row, WorkAdmission.Work work)
    {
        string host = PlaylistExternalPackageLookupService.GetLookupHost(source);
        string lastHost = null;
        Activity activity = null;
        void EndActivity()
        {
            activity?.Dispose();
            activity = null;
        }
        work.PauseActivity = EndActivity;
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
                if (CollectionInstall.IsOwned(target.Md5)) { return false; }
                lastHost = destination.IdnHost;
                activity ??= BeginActivity(PlaylistCollectionStage.Lookup, source, target.Md5);
                return true;
            }
            catch (Exception failure) { throw new InvalidOperationException("Playlist collection lookup could not check send permission.", failure); }
        }
        if (StopSearching(target)) { return new([]); }
        try
        {
            void ReportUnsupportedScheme() => RecordRejection(Rejection.UnsupportedScheme);
            PlaylistBmsSearchPattern pattern = null;
            IReadOnlyList<PlaylistExternalPackageLookupResult> candidates;
            if (source == PlaylistExternalPackageLookupService.BmsSearch)
            {
                pattern = await providers.LookupBmsSearchPatternAsync(target.Md5, MaySend, token, ReportUnsupportedScheme, work).ConfigureAwait(false);
                candidates = pattern?.Candidates ?? [];
            }
            else
            {
                candidates = await providers.LookupCandidatesAsync(source, target.Md5, row.Body, row.Diff, token, MaySend,
                    ReportUnsupportedScheme, work).ConfigureAwait(false);
            }
            if (work.WasStopped) { RecordRejection(Rejection.Unavailable); }
            return new(candidates, rejection, pattern);
        }
        catch (OperationCanceledException failure) when (PlaylistUrlAcquisitionWorkflow.IsCollectionTransportCancellation(failure, token))
        {
            // 取得元照会の送信と読取りは連結tokenを使います。応答解放の失敗は集約例外で伝わります。
            return new([], rejection);
        }
        catch (Exception failure) when (IsCandidateFailure(failure))
        {
            RecordRejection(RecordCandidateFailure(target.Md5, source, work.LastSentHost ?? lastHost ?? host,
                failure: failure));
            return new([], rejection);
        }
        finally { EndActivity(); }
    }

    private static string GetHttpHost(Uri uri) => PlaylistCollectionJson.IsHttpUri(uri) ? uri.IdnHost : null;

    private bool IsCandidateFailure(Exception failure)
        => failure is HttpRequestException or IOException or InvalidDataException or FormatException
            || (failure is OperationCanceledException && !token.IsCancellationRequested);

    private Rejection RecordCandidateFailure(string md5, string source, string host, HttpStatusCode? status = null,
        Exception failure = null)
    {
        status = (failure as HttpRequestException)?.StatusCode ?? status;
        host = GetHttpHost((failure as AppHttpRequestException)?.ResponseUri) ?? host;
        if (status == HttpStatusCode.NotFound) { return Rejection.NoCandidate; }
        string target = PlaylistCollectionJson.IsChartMd5(md5) ? " md5=" + md5 : string.Empty;
        string cause;
        if (status is { } responseCode && (int)responseCode is not (>= 200 and < 300))
        {
            cause = " status=" + ((int)responseCode).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            cause = " exception=" + failure.GetType().Name;
            if (failure is HttpRequestException requestFailure)
            {
                cause += " http_error=" + requestFailure.HttpRequestError;
            }
            if (AppHttpClient.FindSocketFailure(failure.InnerException) is { } socketFailure)
            {
                cause += " socket_error=" + socketFailure.SocketErrorCode;
            }
        }
        string destination = host == null ? string.Empty : " host=" + host;
        transfer.LogDownload("playlist_collection candidate_failed source=" + source + destination + target + cause);
        return Rejection.Unavailable;
    }

}
