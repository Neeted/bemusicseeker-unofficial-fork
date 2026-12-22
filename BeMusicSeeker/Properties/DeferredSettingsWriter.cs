#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Ribbit.Logging;

namespace BeMusicSeeker.Properties;

/// <summary>通常設定の未保存キーをまとめ、所有スレッドで捕捉した差分を一つずつ書き込みます。</summary>
internal sealed class DeferredSettingsWriter : INotifyPropertyChanged
{
    private static readonly TimeSpan quietPeriod = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan maximumDelay = TimeSpan.FromSeconds(5);

    private readonly object gate = new();
    private readonly Func<string[], Action> captureWrite;
    private readonly TimeProvider clock;
    private readonly HashSet<string> pending = new(StringComparer.Ordinal);
    private Dispatcher? dispatcher;
    private ITimer? timer;
    private Task<Exception?>? writing;
    private Exception? failure;
    private long firstChange;
    private long lastChange;
    private bool stopped;
    private bool discarding;

    // 失敗した差分だけが残る間は、次の変更または明示的な保存要求まで自動保存を予約しません。
    private bool awaitingChange;

    /// <summary>保存開始時に指定キーの独立した書込み処理を作る窓口と、集約期限を計る時計を受け取ります。</summary>
    internal DeferredSettingsWriter(Func<string[], Action> captureWrite, TimeProvider clock)
    {
        this.captureWrite = captureWrite;
        this.clock = clock;
    }

    /// <summary>最後の保存に失敗し、未保存の差分が残っていることを示します。次の変更後の自動保存または再試行が成功すると解消します。</summary>
    public bool HasFailure
    {
        get { lock (gate) { return failure != null; } }
    }

    /// <summary>書込み中、または保存の完了を待つキーが残っていることを示します。</summary>
    internal bool HasPending
    {
        get { lock (gate) { return writing != null || pending.Count != 0; } }
    }

    /// <summary>保存失敗の表示状態が変わったとき、設定を所有する画面へ通知します。</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>設定を所有するディスパッチャーに保存開始を配送します。画面を持たない所有者は null を指定できます。</summary>
    internal void Start(Dispatcher? dispatcher)
    {
        lock (gate)
        {
            if (timer != null || stopped) { return; }
            this.dispatcher = dispatcher;
            timer = clock.CreateTimer(_ => TimerElapsed(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            Schedule();
        }
    }

    /// <summary>一組の変更を保存待ちに加えます。書込み中の同一キーは次回の書込みの対象です。保存に失敗した後は、この変更を起点に失敗した差分も含めて自動保存を再開します。</summary>
    internal void MarkChanged(IEnumerable<string> names)
    {
        lock (gate)
        {
            if (discarding) { return; }
            lastChange = clock.GetTimestamp();
            if (pending.Count == 0 || awaitingChange) { firstChange = lastChange; }
            awaitingChange = false;
            pending.UnionWith(names);
            Schedule();
        }
    }

    /// <summary>最新の差分まで保存します。保存に失敗した場合は診断へ記録し、未保存キーを残して false を返します。</summary>
    internal async Task<bool> FlushAsync()
    {
        return await DrainAsync().ConfigureAwait(false) == null;
    }

    /// <summary>自動保存を止め、進行中の書込みを待ちます。破棄しない場合は残りを保存し、失敗を呼出元へ返します。</summary>
    internal async Task StopAsync(bool discard)
    {
        Task<Exception?>? activeWrite;
        bool notify = false;
        lock (gate)
        {
            stopped = true;
            timer?.Dispose();
            timer = null;
            if (discard)
            {
                discarding = true;
                pending.Clear();
                notify = failure != null;
                failure = null;
            }
            activeWrite = writing;
        }
        if (notify) { NotifyFailureChanged(); }

        if (discard)
        {
            if (activeWrite != null) { await activeWrite.ConfigureAwait(false); }
            return;
        }

        Exception? error = await DrainAsync().ConfigureAwait(false);
        if (error != null) { ExceptionDispatchInfo.Throw(error); }
    }

    private async Task<Exception?> DrainAsync()
    {
        try
        {
            while (true)
            {
                Dispatcher? owner = GetDispatcher();
                Task<Exception?>? activeWrite = owner == null || owner.CheckAccess()
                    ? BeginOrJoinWrite()
                    : await owner.InvokeAsync(BeginOrJoinWrite).Task.ConfigureAwait(false);
                if (activeWrite == null) { return null; }

                Exception? error = await activeWrite.ConfigureAwait(false);
                if (error != null) { return error; }
            }
        }
        catch (Exception ex)
        {
            RecordDispatchFailure(ex);
            return ex;
        }
    }

    private Dispatcher? GetDispatcher()
    {
        lock (gate) { return dispatcher; }
    }

    private Task<Exception?>? BeginOrJoinWrite()
    {
        lock (gate)
        {
            return writing ?? (pending.Count > 0 ? BeginWrite() : null);
        }
    }

    private void TimerElapsed()
    {
        Dispatcher? owner = GetDispatcher();
        if (owner == null || owner.CheckAccess()) { WriteWhenDue(); }
        else { owner.InvokeAsync(WriteWhenDue, DispatcherPriority.Background); }
    }

    private void WriteWhenDue()
    {
        lock (gate)
        {
            if (!CanSchedule()) { return; }
            if (RemainingDelay() > TimeSpan.Zero) { Schedule(); }
            else { BeginWrite(); }
        }
    }

    private bool CanSchedule() => timer != null && writing == null && pending.Count > 0 && !awaitingChange;

    private TimeSpan RemainingDelay()
    {
        long now = clock.GetTimestamp();
        TimeSpan quiet = quietPeriod - clock.GetElapsedTime(lastChange, now);
        TimeSpan limit = maximumDelay - clock.GetElapsedTime(firstChange, now);
        return quiet < limit ? quiet : limit;
    }

    private void Schedule()
    {
        if (!CanSchedule()) { return; }
        TimeSpan remaining = RemainingDelay();
        timer?.Change(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    private Task<Exception?> BeginWrite()
    {
        string[] names = pending.ToArray();
        Action write;
        try { write = captureWrite(names); }
        catch (Exception ex) { write = () => ExceptionDispatchInfo.Throw(ex); }
        pending.Clear();
        timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        // 先に書込みを共有し、保存中の変更は空になった待ち集合へ受け付けます。
        return writing = Task.Run(() => Write(names, write));
    }

    private Exception? Write(string[] names, Action write)
    {
        Exception? error = null;
        try { write(); }
        catch (Exception ex)
        {
            error = ex;
            LogFailure(ex);
        }

        bool notify;
        lock (gate)
        {
            writing = null;
            notify = (failure != null) != (!discarding && error != null);
            failure = discarding ? null : error;
            // 書込み中に受け付けた変更があれば、その変更の間隔に従って失敗した差分も保存します。
            awaitingChange = failure != null && pending.Count == 0;
            if (failure != null) { pending.UnionWith(names); }
            Schedule();
        }
        if (notify) { NotifyFailureChanged(); }
        return error;
    }

    private void RecordDispatchFailure(Exception error)
    {
        LogFailure(error);
        bool notify;
        lock (gate)
        {
            if (discarding) { return; }
            notify = failure == null;
            failure = error;
            awaitingChange = true;
        }
        if (notify) { NotifyFailureChanged(); }
    }

    private static void LogFailure(Exception error)
    {
        NLogWrapper.FileLogger?.Warn(error, "deferred_settings_save failed");
    }

    private void NotifyFailureChanged()
    {
        void Notify()
        {
            try { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasFailure))); }
            catch (Exception ex) { LogFailure(ex); }
        }

        Dispatcher? owner = GetDispatcher();
        if (owner == null || owner.CheckAccess()) { Notify(); }
        else { owner.InvokeAsync(Notify); }
    }
}
