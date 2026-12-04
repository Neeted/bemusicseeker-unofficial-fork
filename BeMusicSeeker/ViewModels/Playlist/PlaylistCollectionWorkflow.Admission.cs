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
    private sealed class WorkAdmission(TimeProvider clock, int limit, CancellationToken stop, Action<string> log) : IDisposable
    {
        private static readonly TimeSpan SearchInterval = TimeSpan.FromMilliseconds(600);
        private readonly object sync = new();
        private readonly Dictionary<string, Host> hosts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<Host> resumable = new();
        private readonly Queue<Waiter> expired = new();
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
                if (expired.TryDequeue(out Waiter timedOut))
                {
                    Resume(timedOut);
                    timedOut.Permission.SetCanceled(timedOut.Token);
                    return true;
                }
                while (resumable.TryDequeue(out Host host))
                {
                    host.Queued = false;
                    if (host.Waiters.First is not { } first || (!host.Stopped && !CanSend(host))) { continue; }
                    host.Waiters.RemoveFirst();
                    Waiter waiter = first.Value;
                    Resume(waiter);
                    if (waiter.Token.IsCancellationRequested) { waiter.Permission.SetCanceled(waiter.Token); }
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
                while (expired.TryDequeue(out Waiter waiter)) { waiter.Permission.SetCanceled(stop); }
                foreach (Host host in hosts.Values)
                {
                    while (host.Waiters.First is { } first)
                    {
                        host.Waiters.RemoveFirst();
                        first.Value.Permission.SetCanceled(stop);
                    }
                }
            }
        }

        // 送信枠を待たない多数の通常要求には、待ち列・タイマー・再開通知を作りません。
        private ValueTask<bool> AcquireAsync(Work work, string name, CancellationToken token)
        {
            Waiter waiter;
            lock (sync)
            {
                token.ThrowIfCancellationRequested();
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

                waiter = new Waiter(work, host, token);
                waiter.Node = host.Waiters.AddLast(waiter);
                work.Active = false;
                active--;
                Schedule(host);
                changed.TrySetResult();
            }
            return AwaitPermissionAsync(waiter);
        }

        private async ValueTask<bool> AwaitPermissionAsync(Waiter waiter)
        {
            waiter.Work.PauseActivity?.Invoke();
            // 操作取消はループから一括解除します。転送の通信期限だけは、他の送信が終わる前にも列から取り出します。
            using CancellationTokenRegistration registration = waiter.Token != stop
                ? waiter.Token.UnsafeRegister(static state =>
                {
                    var pending = (Waiter)state;
                    pending.Work.Owner.OnWaitCanceled(pending);
                }, waiter)
                : default;
            return await waiter.Permission.Task.ConfigureAwait(false);
        }

        private void OnWaitCanceled(Waiter waiter)
        {
            lock (sync)
            {
                if (waiter.Node.List == null) { return; }
                waiter.Host.Waiters.Remove(waiter.Node);
                if (stop.IsCancellationRequested) { waiter.Permission.SetCanceled(stop); }
                else { expired.Enqueue(waiter); }
                Schedule(waiter.Host);
                changed.TrySetResult();
            }
        }

        private Host GetHost(string name)
        {
            if (hosts.TryGetValue(name, out Host host)) { return host; }
            hosts.Add(name, host = new Host(name));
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
            ? SearchInterval - clock.GetElapsedTime(last)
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
                if (host.Limit == 1) { host.LastStart = clock.GetTimestamp(); }
                work.Sent = true;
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
                if (work.Sent && SetResult(host, status, transportFailure)) { paused = host.Name; }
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

        private static bool SetResult(Host host, HttpStatusCode? status, bool transportFailure)
        {
            if (host.Stopped) { return false; }
            if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                host.Stopped = true;
            }
            else if (transportFailure || status is HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout)
            {
                host.Stopped = ++host.ConsecutiveFailures >= 3;
            }
            else if (status.HasValue) { host.ConsecutiveFailures = 0; }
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
            internal WorkAdmission Owner => owner;
            internal bool Active { get; set; } = true;
            internal bool WasStopped { get; set; }
            internal string LastSentHost { get; set; }
            internal Action PauseActivity { get; set; }
            internal Host ReservedHost { get; set; }
            internal bool Sent { get; set; }

            internal override ValueTask<bool> AcquireAsync(Uri destination, CancellationToken cancellationToken)
                => owner.AcquireAsync(this, destination.IdnHost, cancellationToken);

            internal override bool TryStart(CancellationToken cancellationToken) => owner.TryStart(this, cancellationToken);

            internal override void RecordResult(HttpStatusCode status) => owner.RecordResult(this, status, transportFailure: false, release: false);

            internal override void CompleteAndRelease(HttpStatusCode? status, bool transportFailure)
                => owner.RecordResult(this, status, transportFailure, release: true);
        }

        internal sealed class Host(string name)
        {
            internal string Name { get; } = name;
            internal int Limit { get; } = name.Equals("api.bmssearch.net", StringComparison.OrdinalIgnoreCase) ? 1 : 3;
            internal int InFlight { get; set; }
            internal long? LastStart { get; set; }
            internal bool Stopped { get; set; }
            internal int ConsecutiveFailures { get; set; }
            internal LinkedList<Waiter> Waiters { get; } = new();
            internal bool Queued { get; set; }
            internal ITimer Timer { get; set; }
        }

        internal sealed class Waiter(Work work, Host host, CancellationToken token)
        {
            internal Work Work { get; } = work;
            internal Host Host { get; } = host;
            internal CancellationToken Token { get; } = token;
            internal TaskCompletionSource<bool> Permission { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal LinkedListNode<Waiter> Node { get; set; }
        }
    }
}
