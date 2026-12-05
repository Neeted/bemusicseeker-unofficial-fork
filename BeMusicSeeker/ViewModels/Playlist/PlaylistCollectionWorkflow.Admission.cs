using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Ribbit.Net;

namespace BeMusicSeeker.ViewModels;

internal sealed partial class PlaylistCollectionWorkflow
{
    // 実作業枠と送信枠を同じ境界で移します。探索ループだけが停止中の作業を再開します。
    // hostLimitは一般のホストへの同時送信数、searchIntervalはBMS SEARCHのAPIだけに掛ける送信開始の間隔です。
    // APIは設定にかかわらず同時1です。値は操作の開始時に捕捉したものを使い、進行中に変わりません。
    private sealed class WorkAdmission(TimeProvider clock, int limit, int hostLimit, TimeSpan searchInterval,
        CancellationToken stop, Action<string> log) : IDisposable
    {
        private const string BmsSearchApiHost = "api.bmssearch.net";
        private readonly object sync = new();
        private readonly Dictionary<string, Host> hosts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<Host> resumable = new();
        private readonly Queue<Task> completed = new();
        private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int active;

        internal bool CanAdvance
        {
            get { lock (sync) { return active < limit && completed.Count == 0; } }
        }

        internal IReadOnlyList<string> StoppedHosts
        {
            get
            {
                lock (sync)
                {
                    return Array.AsReadOnly(hosts.Values.Where(host => host.Stopped).Select(host => host.Name)
                        .Order(StringComparer.OrdinalIgnoreCase).ToArray());
                }
            }
        }

        internal bool IsStopped(string host)
        {
            lock (sync) { return host != null && hosts.TryGetValue(host, out Host state) && state.Stopped; }
        }

        internal Work Start()
        {
            lock (sync) { active++; }
            return new Work(this);
        }

        internal void Watch(Task task, Work work = null)
        {
            if (task.IsCompleted) { NotifyCompleted(task, work); }
            else { task.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(() => NotifyCompleted(task, work)); }
        }

        private void NotifyCompleted(Task task, Work work)
        {
            lock (sync)
            {
                if (work?.Active == true) { active--; }
                completed.Enqueue(task);
                changed.TrySetResult();
            }
        }

        internal bool TryTakeCompleted(out Task task)
        {
            lock (sync) { return completed.TryDequeue(out task); }
        }

        internal Task ObserveChanges()
        {
            lock (sync)
            {
                if (changed.Task.IsCompleted) { changed = new(TaskCreationOptions.RunContinuationsAsynchronously); }
                return changed.Task;
            }
        }

        internal void Signal()
        {
            lock (sync) { changed.TrySetResult(); }
        }

        internal bool TryResume()
        {
            lock (sync)
            {
                if (stop.IsCancellationRequested || active >= limit || completed.Count != 0) { return false; }
                while (resumable.TryDequeue(out Host host))
                {
                    host.Queued = false;
                    if (host.Waiters.Count == 0) { continue; }
                    if (!host.Stopped && !CanSend(host))
                    {
                        // 待ち手を残したまま列から外したホストは、必ず次の再開条件を登録し直します。
                        Schedule(host);
                        continue;
                    }
                    Waiter waiter = host.Waiters.Dequeue();
                    Resume(waiter);
                    if (stop.IsCancellationRequested) { waiter.Permission.SetCanceled(stop); }
                    else if (host.Stopped)
                    {
                        waiter.Work.WasStopped = true;
                        waiter.Permission.SetResult(false);
                    }
                    else
                    {
                        Reserve(host, waiter.Work);
                        waiter.Permission.SetResult(true);
                    }
                    Schedule(host);
                    return true;
                }
                return false;
            }
        }

        internal void CancelWaiting()
        {
            lock (sync)
            {
                foreach (Host host in hosts.Values)
                {
                    while (host.Waiters.TryDequeue(out Waiter waiter)) { waiter.Permission.SetCanceled(stop); }
                }
            }
        }

        // 送信枠を待たない多数の通常要求には、待ち列・タイマー・再開通知を作りません。
        private ValueTask<bool> AcquireAsync(Work work, string name)
        {
            Waiter waiter;
            lock (sync)
            {
                stop.ThrowIfCancellationRequested();
                Host host = GetHost(name);
                if (host.Stopped)
                {
                    work.WasStopped = true;
                    return ValueTask.FromResult(false);
                }
                if (host.Waiters.Count == 0 && CanSend(host))
                {
                    Reserve(host, work);
                    return ValueTask.FromResult(true);
                }

                waiter = new Waiter(work);
                host.Waiters.Enqueue(waiter);
                work.Active = false;
                active--;
                Schedule(host);
                changed.TrySetResult();
            }
            return AwaitPermissionAsync(waiter);
        }

        // 待ちは操作の取消（ループからの一括解除）と、待っているホストの停止でだけ終わります。通信の期限は数えません。
        private static async ValueTask<bool> AwaitPermissionAsync(Waiter waiter)
        {
            waiter.Work.PauseActivity?.Invoke();
            return await waiter.Permission.Task.ConfigureAwait(false);
        }

        private Host GetHost(string name)
        {
            if (hosts.TryGetValue(name, out Host host)) { return host; }
            bool bmsSearch = name.Equals(BmsSearchApiHost, StringComparison.OrdinalIgnoreCase);
            hosts.Add(name, host = new Host(name, bmsSearch ? 1 : hostLimit, bmsSearch ? searchInterval : TimeSpan.Zero));
            return host;
        }

        private static void Reserve(Host host, Work work)
        {
            host.InFlight++;
            work.ReservedHost = host;
        }

        private void Resume(Waiter waiter)
        {
            waiter.Work.Active = true;
            active++;
        }

        private bool CanSend(Host host) => host.InFlight < host.Limit && Remaining(host) <= TimeSpan.Zero;

        private TimeSpan Remaining(Host host) => host.LastStart is long last
            ? host.Interval - clock.GetElapsedTime(last)
            : TimeSpan.Zero;

        private void Schedule(Host host)
        {
            if (host.Waiters.Count == 0 || stop.IsCancellationRequested || host.Queued) { return; }
            if (!host.Stopped)
            {
                if (host.InFlight >= host.Limit) { return; }
                TimeSpan remaining = Remaining(host);
                if (remaining > TimeSpan.Zero)
                {
                    host.Timer ??= clock.CreateTimer(_ => OnIntervalElapsed(host), null, remaining, Timeout.InfiniteTimeSpan);
                    return;
                }
            }
            host.Queued = true;
            resumable.Enqueue(host);
            changed.TrySetResult();
        }

        private void OnIntervalElapsed(Host host)
        {
            lock (sync)
            {
                host.Timer?.Dispose();
                host.Timer = null;
                Schedule(host);
            }
        }

        private bool TryStart(Work work, CancellationToken token)
        {
            lock (sync)
            {
                token.ThrowIfCancellationRequested();
                stop.ThrowIfCancellationRequested();
                Host host = work.ReservedHost;
                if (host.Stopped)
                {
                    work.WasStopped = true;
                    return false;
                }
                if (host.Interval > TimeSpan.Zero) { host.LastStart = clock.GetTimestamp(); }
                work.Sent = true;
                work.StartOrder = ++host.StartCount;
                work.LastSentHost = host.Name;
                return true;
            }
        }

        private void RecordResult(Work work, HttpStatusCode? status, bool transportFailure, bool release)
        {
            string paused = null;
            lock (sync)
            {
                Host host = work.ReservedHost;
                if (work.Sent && SetResult(host, work, status, transportFailure)) { paused = host.Name; }
                if (release)
                {
                    work.ReservedHost = null;
                    work.Sent = false;
                    host.InFlight--;
                }
                Schedule(host);
            }
            if (paused != null) { log("playlist_collection paused_host host=" + paused); }
        }

        // 連続失敗は、通信失敗と500・502・504だけを数えます。数えた時点までに送信を始めていた要求の失敗は、同じ障害として追加しません。
        // 回復は2xx・3xxだけで、ほかの4xxと5xxは数えも戻しもしません。
        private static bool SetResult(Host host, Work work, HttpStatusCode? status, bool transportFailure)
        {
            if (host.Stopped) { return false; }
            if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                host.Stopped = true;
            }
            else if (transportFailure || status is HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout)
            {
                if (work.StartOrder > host.CountedStartOrder)
                {
                    host.CountedStartOrder = host.StartCount;
                    host.Stopped = ++host.ConsecutiveFailures >= 3;
                }
            }
            else if (status is { } code && (int)code is >= 200 and < 400) { host.ConsecutiveFailures = 0; }
            return host.Stopped;
        }

        public void Dispose()
        {
            lock (sync)
            {
                foreach (Host host in hosts.Values)
                {
                    host.Timer?.Dispose();
                    host.Timer = null;
                }
            }
        }

        internal sealed class Work(WorkAdmission owner) : CollectionHttpRequestContext
        {
            internal bool Active { get; set; } = true;
            internal bool WasStopped { get; set; }
            internal string LastSentHost { get; set; }
            internal Action PauseActivity { get; set; }
            internal Host ReservedHost { get; set; }
            internal bool Sent { get; set; }

            /// <summary>このホストで送信を始めた順序です。数えた失敗との前後を、時刻でなく順序で判定します。</summary>
            internal long StartOrder { get; set; }

            internal override ValueTask<bool> AcquireAsync(Uri destination) => owner.AcquireAsync(this, destination.IdnHost);

            internal override bool TryStart(CancellationToken cancellationToken) => owner.TryStart(this, cancellationToken);

            internal override void RecordResult(HttpStatusCode status) => owner.RecordResult(this, status, transportFailure: false, release: false);

            internal override void CompleteAndRelease(HttpStatusCode? status, bool transportFailure)
                => owner.RecordResult(this, status, transportFailure, release: true);
        }

        internal sealed class Host(string name, int limit, TimeSpan interval)
        {
            internal string Name { get; } = name;
            internal int Limit { get; } = limit;

            /// <summary>送信開始の最小間隔です。Zeroは間隔を空けません。</summary>
            internal TimeSpan Interval { get; } = interval;
            internal int InFlight { get; set; }
            internal long? LastStart { get; set; }
            internal bool Stopped { get; set; }
            internal int ConsecutiveFailures { get; set; }
            internal long StartCount { get; set; }
            internal long CountedStartOrder { get; set; }
            internal Queue<Waiter> Waiters { get; } = new();
            internal bool Queued { get; set; }
            internal ITimer Timer { get; set; }
        }

        internal sealed class Waiter(Work work)
        {
            internal Work Work { get; } = work;
            internal TaskCompletionSource<bool> Permission { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
