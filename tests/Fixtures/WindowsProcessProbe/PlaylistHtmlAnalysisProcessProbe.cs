using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading.Channels;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Processes;
using BeMusicSeeker.TestSupport.Wpf;

namespace BeMusicSeeker.WindowsProcessProbe;

/// <summary>製品の解析セッションと実プロセス間の通信・停止を、probe全体のJob停止前に観測します。</summary>
internal static class PlaylistHtmlAnalysisProcessProbe
{
    private const string TableHtml = """<!doctype html><html><head><meta name="bmstable" content="/表.json"></head><body></body></html>""";
    private static readonly TimeSpan AnalysisBudget = TimeSpan.FromSeconds(10);
    private static string ApplicationPath => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "application", "BeMusicSeeker.exe"));

    /// <summary>実製品の専用モードに正当な短いHTMLを渡し、候補の往復、操作内の再利用と操作間の分離を確認します。</summary>
    internal static async Task ProductWorkerReusesProcessWithinOneOperationOnly()
    {
        const string venueHtml = """
            <!doctype html><html><head><title>Work</title></head><body>
              <a href="bndlr://manifest/bms?url=https%3A%2F%2Fvenue.bmssearch.net%2Fentry%2F17%2Fmanifest">Manifest</a>
              <script type="application/json">
                {"bms":{"number":17,"exhibition":{"alias":"entry"},"downloadLinks":[
                  {"type":"CORE","downloadURL":"first.zip"},
                  {"type":"CORE","downloadURL":"second.zip"}]}}
              </script>
            </body></html>
            """;
        using var children = new ObservedChildren();
        ObservedChild first;
        await using (var session = new PlaylistHtmlAnalysisSession(ApplicationPath, TimeProvider.System, children.Start))
        {
            Assert.IsEmpty(children.Started, "文書を解析するまで子を起動しません。");
            PlaylistHtmlAnalysisResult venue = await session.ParseAsync(
                new Uri("https://venue.bmssearch.net/entry/17/"), venueHtml, CancellationToken.None);
            Assert.IsNotNull(venue.Page);
            CollectionAssert.AreEqual(
                new[]
                {
                    new PlaylistCollectionPageLink(new Uri("https://venue.bmssearch.net/entry/17/first.zip"),
                        PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
                    new PlaylistCollectionPageLink(new Uri("https://venue.bmssearch.net/entry/17/second.zip"),
                        PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
                    new PlaylistCollectionPageLink(new Uri("https://venue.bmssearch.net/entry/17/manifest"),
                        PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.VenueManifest)
                },
                venue.Page.GetLinks(null, PlaylistPackageCandidateRole.Diff).ToArray());
            first = children.Started.Single();

            ObservedChild second;
            await using (var other = new PlaylistHtmlAnalysisSession(ApplicationPath, TimeProvider.System, children.Start))
            {
                AssertTable(await ParseTableAsync(other));
                second = children.Started.Last();
                Assert.HasCount(2, children.Started);
                Assert.AreNotEqual(first.Id, second.Id, "重なる操作は解析子を共有しません。");
                AssertTable(await ParseTableAsync(session));
                const string unsupportedForm = """
                    <!doctype html><html><head><title>Download</title></head><body>
                    <form id="download-form" method="get" action="ftp://example.invalid/archive.zip"></form>
                    </body></html>
                    """;
                PlaylistHtmlAnalysisResult rejected = await session.ParseAsync(new Uri("https://drive.google.com/uc?id=example"),
                    unsupportedForm, CancellationToken.None);
                Assert.IsNotNull(rejected.Page);
                Assert.IsEmpty(rejected.Page.GetLinks(null, PlaylistPackageCandidateRole.Diff));
                Assert.IsTrue(rejected.Page.HasUnsupportedScheme(null, PlaylistPackageCandidateRole.Diff,
                    role => role == PlaylistPackageCandidateRole.Diff));
                Assert.IsTrue(rejected.Page.HasOnlyUnsupportedSchemes(PlaylistPackageCandidateRole.Diff));
                Assert.HasCount(2, children.Started, "同じ操作では待機中の解析子を再利用します。");
                first.AssertRunning();
                second.AssertRunning();
            }
            second.AssertReaped();
            first.AssertRunning();
        }
        first.AssertReaped();
        Assert.AreEqual(0, first.ExitCode);
    }

    /// <summary>開始時刻が異なる二つの実解析を保持し、期限切れの子だけが停止されることを確認します。</summary>
    internal static async Task DeadlineStopsOnlyOverdueWorkerAndLaterRequestsContinue()
    {
        using var control = new ControlClock();
        using CrossProcessGate firstGate = control.CreateGate("first");
        using CrossProcessGate secondGate = control.CreateGate("second");
        using var children = new ObservedChildren();
        await using (PlaylistHtmlAnalysisSession session = children.Open(control))
        {
            Task<PlaylistHtmlAnalysisResult>? first = null;
            Task<PlaylistHtmlAnalysisResult>? second = null;
            try
            {
                first = ParseTableAsync(session, "/held/first");
                await firstGate.WaitUntilEnteredAsync(first);
                Assert.AreEqual(AnalysisBudget, (await control.WaitForTimerAsync(first)).DueTime);
                ObservedChild expiredChild = children.Started.Single();

                control.Advance(TimeSpan.FromSeconds(1));
                second = ParseTableAsync(session, "/held/second");
                await secondGate.WaitUntilEnteredAsync(second);
                Assert.AreEqual(AnalysisBudget, (await control.WaitForTimerAsync(second)).DueTime);
                Assert.HasCount(2, children.Started);
                ObservedChild liveChild = children.Started.Last();

                control.Advance(TimeSpan.FromSeconds(8));
                expiredChild.AssertRunning();
                Assert.IsFalse(first.IsCompleted);
                control.Advance(TimeSpan.FromSeconds(1));
                PlaylistHtmlAnalysisResult expired = await first;
                Assert.IsNull(expired.Page, "期限を迎えた文書は候補なしになります。");
                Assert.AreEqual(AnalysisBudget, expired.Elapsed);
                expiredChild.AssertReaped();
                liveChild.AssertRunning();
                Assert.IsFalse(second.IsCompleted);

                AssertTable(await ParseTableAsync(session));
                Assert.HasCount(3, children.Started, "別の要求が解析中でも、回収後に次の文書へ進めます。");
                secondGate.Release();
                AssertTable(await second);
                AssertTable(await ParseTableAsync(session));
                Assert.HasCount(3, children.Started, "後続文書には生存している解析子を再利用できます。");
            }
            finally
            {
                firstGate.Release();
                secondGate.Release();
                await ObserveRemainingRequestsAsync(first, second);
            }
        }
        children.AssertAllReaped();
    }

    /// <summary>明示取消と終了要求を解析中の実子へ伝え、操作に残った待機中の解析子も回収します。</summary>
    internal static async Task CancellationAndOperationEndReapWorkingAndIdleChildren()
    {
        using var control = new ControlClock();
        using CrossProcessGate firstGate = control.CreateGate("first");
        using CrossProcessGate secondGate = control.CreateGate("second");
        using var children = new ObservedChildren();
        using var requestCancellation = new CancellationTokenSource();
        using var operationEnd = new CancellationTokenSource();
        await using (PlaylistHtmlAnalysisSession session = children.Open(control))
        {
            Task<PlaylistHtmlAnalysisResult>? first = null;
            Task<PlaylistHtmlAnalysisResult>? ending = null;
            try
            {
                first = ParseTableAsync(session, "/held/first", requestCancellation.Token);
                await firstGate.WaitUntilEnteredAsync(first);
                ObservedChild cancelledChild = children.Started.Single();
                requestCancellation.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => first);
                cancelledChild.AssertReaped();

                ending = ParseTableAsync(session, "/held/second", operationEnd.Token);
                await secondGate.WaitUntilEnteredAsync(ending);
                ObservedChild endingChild = children.Started.Last();
                AssertTable(await ParseTableAsync(session, cancellationToken: operationEnd.Token));
                Assert.HasCount(3, children.Started);
                ObservedChild idleChild = children.Started.Last();

                operationEnd.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => ending);
                endingChild.AssertReaped();
                idleChild.AssertRunning();
            }
            finally
            {
                firstGate.Release();
                secondGate.Release();
                await ObserveRemainingRequestsAsync(first, ending);
            }
        }
        children.AssertAllReaped();
    }

    /// <summary>実パイプに送信を開始した本文が残っている間に取り消し、元トークンとプロセス・パイプの終端を確認します。</summary>
    internal static async Task CancellationDuringBodyTransferPreservesCallerToken()
    {
        using var control = new ControlClock();
        using CrossProcessGate body = control.CreateGate("body");
        using var children = new ObservedChildren();
        using var cancellation = new CancellationTokenSource();
        await using PlaylistHtmlAnalysisSession session = children.Open(control, WorkerGateMode.HoldAfterFirstInputByte);
        // CIで、取消後に未送信分を再フラッシュした旧実装の切断エラーを再現できる送信量です。
        var uri = new Uri("https://author.example/chart-information?filter=" + new string('a', 2350));
        string description = string.Concat(Enumerable.Repeat("譜面の難易度や使用した音源については、配布ファイルに付属する説明を参照してください。", 52));
        string html = $"""
            <!doctype html><html lang="ja"><head><title>譜面情報</title>
            <meta name="bmstable" content="/表.json"></head><body><p>{description}</p></body></html>
            """;

        Task<PlaylistHtmlAnalysisResult> request = session.ParseAsync(uri, html, cancellation.Token);
        try
        {
            await body.WaitUntilEnteredAsync(request);
            control.AssertNoTimerRegistered();
            ObservedChild child = children.Started.Single();
            child.AssertRunning();
            cancellation.Cancel();

            OperationCanceledException failure = await Assert.ThrowsAsync<OperationCanceledException>(() => request);
            Assert.AreEqual(cancellation.Token, failure.CancellationToken);
            child.AssertReaped();
        }
        finally
        {
            body.Release();
            await ObserveRemainingRequestsAsync(request);
        }
    }

    /// <summary>子の起動・本文受信・結果送信を実子で保留し、解析時間から除外されることを確認します。</summary>
    internal static async Task DeadlineExcludesStartupAndPipeTransfers()
    {
        using var control = new ControlClock();
        using CrossProcessGate startup = control.CreateGate("startup");
        using CrossProcessGate body = control.CreateGate("body");
        using CrossProcessGate analysis = control.CreateGate("first");
        using CrossProcessGate result = control.CreateGate("result");
        using var children = new ObservedChildren();
        await using (PlaylistHtmlAnalysisSession session = children.Open(control, WorkerGateMode.HoldIo))
        {
            Task<PlaylistHtmlAnalysisResult> request = ParseTableAsync(session, "/held/first");
            try
            {
                await startup.WaitUntilEnteredAsync(request);
                control.AssertNoTimerRegistered();
                control.Advance(TimeSpan.FromSeconds(11));
                startup.Release();

                await body.WaitUntilEnteredAsync(request);
                control.AssertNoTimerRegistered();
                control.Advance(TimeSpan.FromSeconds(11));
                body.Release();

                await analysis.WaitUntilEnteredAsync(request);
                ControlledTimer timer = await control.WaitForTimerAsync(request);
                Assert.AreEqual(AnalysisBudget, timer.DueTime);
                control.Advance(TimeSpan.FromSeconds(2));
                analysis.Release();

                await result.WaitUntilEnteredAsync(request);
                control.Advance(AnalysisBudget);
                await TestUiDispatcherHost.AwaitNotificationAsync(timer.Stopped, request, "期限判定後の結果受信");
                children.Started.Single().AssertRunning();
                Assert.IsFalse(request.IsCompleted, "親は期限判定の後も受信を待ちます。");
                result.Release();
                PlaylistHtmlAnalysisResult completed = await request;
                AssertTable(completed);
                Assert.AreEqual(TimeSpan.FromSeconds(2), completed.Elapsed);
            }
            finally
            {
                startup.Release();
                body.Release();
                analysis.Release();
                result.Release();
                await ObserveRemainingRequestsAsync(request);
            }
        }
        children.AssertAllReaped();
    }

    /// <summary>存在しないexeと、解析開始後に応答を返さず終了する実子が、どちらも故障として伝わることを確認します。</summary>
    internal static async Task StartupAndIpcFailuresRemainFailures()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var control = new ControlClock();
        await using (var missing = new PlaylistHtmlAnalysisSession(workspace.GetPath("missing.exe"), control, StartProcess))
        {
            await Assert.ThrowsExactlyAsync<PlaylistHtmlAnalysisException>(() => ParseTableAsync(missing));
            control.AssertNoTimerRegistered();
        }

        using CrossProcessGate disconnect = control.CreateGate("disconnect");
        using var children = new ObservedChildren();
        await using (PlaylistHtmlAnalysisSession session = children.Open(control))
        {
            Task<PlaylistHtmlAnalysisResult> request = ParseTableAsync(session, "/held/disconnect");
            try
            {
                await disconnect.WaitUntilEnteredAsync(request);
                Assert.AreEqual(AnalysisBudget, (await control.WaitForTimerAsync(request)).DueTime);
                disconnect.Release();
                await Assert.ThrowsExactlyAsync<PlaylistHtmlAnalysisException>(() => request);
                children.AssertAllReaped();
            }
            finally
            {
                disconnect.Release();
                await ObserveRemainingRequestsAsync(request);
            }
        }
    }

    /// <summary>短い通常HTMLを同じ製品workerループへ渡し、fixture側の名前付きイベントだけで指定区間を保留します。</summary>
    internal static int RunWorker(string completionMap, string controlName, string ioMode)
    {
        using var mapping = MemoryMappedFile.OpenExisting(controlName, MemoryMappedFileRights.Read);
        using MemoryMappedViewAccessor ticks = mapping.CreateViewAccessor(0, sizeof(long), MemoryMappedFileAccess.Read);
        var time = new SharedTimestamp(ticks);
        using Stream input = Console.OpenStandardInput();
        using Stream output = Console.OpenStandardOutput();
        WorkerGateMode gateMode = Enum.Parse<WorkerGateMode>(ioMode);
        bool holdIo = gateMode == WorkerGateMode.HoldIo;
        bool holdAfterInputByte = gateMode == WorkerGateMode.HoldAfterFirstInputByte;
        using GatedWorkerPipe? delayedInput = holdIo || holdAfterInputByte
            ? new GatedWorkerPipe(input, controlName, "body", holdAfterInputByte)
            : null;
        using GatedWorkerPipe? delayedOutput = holdIo ? new GatedWorkerPipe(output, controlName, "result") : null;
        if (holdIo)
        {
            CrossProcessGate.ArriveAndWait(controlName, "startup");
        }
        PlaylistHtmlAnalysisWorker.Run(delayedInput ?? input, delayedOutput ?? output, completionMap, (uri, html) =>
        {
            const string heldPrefix = "/held/";
            if (uri.AbsolutePath.StartsWith(heldPrefix, StringComparison.Ordinal))
            {
                string stage = uri.AbsolutePath[heldPrefix.Length..];
                CrossProcessGate.ArriveAndWait(controlName, stage);
                if (stage == "disconnect")
                {
                    Environment.Exit(23);
                }
            }
            return PlaylistUrlAcquisitionWorkflow.ParseDownloadHtmlPage(uri, html);
        }, time);
        return 0;
    }

    private enum WorkerGateMode
    {
        AnalysisOnly,
        HoldIo,
        HoldAfterFirstInputByte
    }

    private static Task<PlaylistHtmlAnalysisResult> ParseTableAsync(PlaylistHtmlAnalysisSession session, string path = "/page",
        CancellationToken cancellationToken = default)
        => session.ParseAsync(new Uri("https://author.example" + path), TableHtml, cancellationToken);

    private static void AssertTable(PlaylistHtmlAnalysisResult result)
    {
        Assert.IsNotNull(result.Page);
        PlaylistCollectionPageLink link = result.Page.GetLinks(null, PlaylistPackageCandidateRole.Diff).Single();
        Assert.AreEqual(new Uri("https://author.example/表.json"), link.Uri);
        Assert.AreEqual(PlaylistPackageCandidateRole.Diff, link.Role);
        Assert.AreEqual(PlaylistCollectionDocumentKind.TableHeader, link.Kind);
    }

    private static async Task ObserveRemainingRequestsAsync(params Task?[] tasks)
        => await Task.WhenAll(tasks.OfType<Task>()).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    private static Process StartProcess(ProcessStartInfo start)
        => Process.Start(start) ?? throw new InvalidOperationException("解析子のProcessを取得できません。");

    private sealed class ObservedChildren : IDisposable
    {
        private readonly ConcurrentQueue<ObservedChild> started = new();

        internal ObservedChild[] Started => started.ToArray();

        internal Process Start(ProcessStartInfo start)
        {
            Process child = StartProcess(start);
            try
            {
                started.Enqueue(new ObservedChild(child));
                return child;
            }
            catch (Exception failure)
            {
                // 製品へ引き渡す前の観測に失敗した場合だけ、起動側がまだ子を所有しています。
                try
                {
                    if (!child.HasExited) { child.Kill(); }
                    var deadline = ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(10));
                    child.WaitForExitAsync().WaitAsync(deadline.Remaining).GetAwaiter().GetResult();
                    child.StandardInput.Dispose();
                    child.StandardOutput.Dispose();
                    child.StandardError.Dispose();
                }
                catch (Exception cleanup)
                {
                    failure.Data["UnhandedPlaylistWorkerCleanup"] = cleanup;
                }
                finally
                {
                    child.Dispose();
                }
                throw;
            }
        }

        internal PlaylistHtmlAnalysisSession Open(ControlClock control, WorkerGateMode gateMode = WorkerGateMode.AnalysisOnly) => new(ApplicationPath, control, start =>
        {
            string completionMap = start.ArgumentList[1];
            start.FileName = Environment.ProcessPath ?? throw new InvalidOperationException("probeの実行パスを取得できません。");
            start.ArgumentList.Clear();
            start.ArgumentList.Add("playlist-html-worker");
            start.ArgumentList.Add(completionMap);
            start.ArgumentList.Add(control.Name);
            start.ArgumentList.Add(gateMode.ToString());
            return Start(start);
        });

        internal void AssertAllReaped()
        {
            foreach (ObservedChild child in Started)
            {
                child.AssertReaped();
            }
        }

        public void Dispose()
        {
            foreach (ObservedChild child in Started)
            {
                child.Dispose();
            }
        }
    }

    private sealed class ObservedChild : IDisposable
    {
        private readonly Process identity;
        private readonly Stream input;
        private readonly Stream output;
        private readonly Stream error;

        internal ObservedChild(Process child)
        {
            input = child.StandardInput.BaseStream;
            output = child.StandardOutput.BaseStream;
            error = child.StandardError.BaseStream;
            identity = Process.GetProcessById(child.Id);
            try
            {
                // PID再利用の影響を受けず、セッションが元のProcessを破棄した後も終了を即時観測します。
                _ = identity.SafeHandle;
            }
            catch
            {
                identity.Dispose();
                throw;
            }
        }

        internal int Id => identity.Id;
        internal int ExitCode => identity.ExitCode;

        internal void AssertRunning() => Assert.IsFalse(identity.HasExited, $"解析子 {Id} は生存しています。");

        internal void AssertReaped()
        {
            Assert.IsTrue(identity.HasExited, $"解析子 {Id} は製品セッションが停止・回収します。");
            Assert.IsFalse(input.CanWrite, $"解析子 {Id} のstdinを閉じます。");
            Assert.IsFalse(output.CanRead, $"解析子 {Id} のstdoutを閉じます。");
            Assert.IsFalse(error.CanRead, $"解析子 {Id} のstderrを閉じます。");
        }

        public void Dispose() => identity.Dispose();
    }

    private sealed class CrossProcessGate : IDisposable
    {
        private readonly EventWaitHandle entered;
        private readonly EventWaitHandle released;
        private readonly string stage;

        internal CrossProcessGate(string control, string stage)
        {
            this.stage = stage;
            entered = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(control, stage, "entered"));
            try { released = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(control, stage, "release")); }
            catch
            {
                entered.Dispose();
                throw;
            }
        }

        internal async Task WaitUntilEnteredAsync(Task request)
        {
            var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            RegisteredWaitHandle waiter = ThreadPool.RegisterWaitForSingleObject(entered, (_, _) => arrived.TrySetResult(),
                null, Timeout.Infinite, executeOnlyOnce: true);
            try
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(arrived.Task, request, stage);
            }
            finally
            {
                waiter.Unregister(null);
            }
        }

        internal void Release() => released.Set();

        internal static void ArriveAndWait(string control, string stage)
        {
            using var entered = EventWaitHandle.OpenExisting(EventName(control, stage, "entered"));
            using var released = EventWaitHandle.OpenExisting(EventName(control, stage, "release"));
            entered.Set();
            released.WaitOne();
        }

        private static string EventName(string control, string stage, string purpose) => $"{control}.{stage}.{purpose}";

        public void Dispose()
        {
            released.Dispose();
            entered.Dispose();
        }
    }

    private sealed class SharedTimestamp(MemoryMappedViewAccessor ticks) : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks.ReadInt64(0);
    }

    private sealed class ControlClock : TimeProvider, IDisposable
    {
        private readonly MemoryMappedFile mapping;
        private readonly MemoryMappedViewAccessor ticks;
        private readonly ManualRequestTimeProvider timers = new();
        private readonly Channel<ControlledTimer> registrations = Channel.CreateUnbounded<ControlledTimer>();

        internal ControlClock()
        {
            Name = "Local\\BmsPlaylistHtml." + Guid.NewGuid().ToString("N");
            mapping = MemoryMappedFile.CreateNew(Name, sizeof(long));
            try { ticks = mapping.CreateViewAccessor(0, sizeof(long)); }
            catch
            {
                mapping.Dispose();
                throw;
            }
            ticks.Write(0, 1L);
        }

        internal string Name { get; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks.ReadInt64(0);

        internal CrossProcessGate CreateGate(string stage) => new(Name, stage);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ControlledTimer(timers.CreateTimer(callback, state, dueTime, period), dueTime);
            registrations.Writer.TryWrite(timer);
            return timer;
        }

        internal void Advance(TimeSpan duration)
        {
            ticks.Write(0, GetTimestamp() + duration.Ticks);
            timers.Advance(duration);
        }

        internal void AssertNoTimerRegistered() => Assert.IsFalse(registrations.Reader.TryPeek(out _));

        internal async Task<ControlledTimer> WaitForTimerAsync(Task request)
        {
            using var cancelWait = new CancellationTokenSource();
            Task<ControlledTimer> registered = registrations.Reader.ReadAsync(cancelWait.Token).AsTask();
            try
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(registered, request, "解析期限の登録");
                return await registered;
            }
            finally
            {
                cancelWait.Cancel();
            }
        }

        public void Dispose()
        {
            ticks.Dispose();
            mapping.Dispose();
        }
    }

    private sealed class ControlledTimer(ITimer timer, TimeSpan dueTime) : ITimer
    {
        private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TimeSpan DueTime => dueTime;
        internal Task Stopped => stopped.Task;

        public bool Change(TimeSpan due, TimeSpan period) => timer.Change(due, period);

        public void Dispose()
        {
            timer.Dispose();
            stopped.TrySetResult();
        }

        public async ValueTask DisposeAsync()
        {
            await timer.DisposeAsync();
            stopped.TrySetResult();
        }
    }

    // 製品ループで本文の読み取りと解析結果の書き込みが始まる時点を個別に保持します。
    private sealed class GatedWorkerPipe(Stream pipe, string control, string stage, bool holdAfterFirstInputByte = false) : Stream
    {
        private bool entered;

        public override bool CanRead => pipe.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => pipe.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => pipe.Flush();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (holdAfterFirstInputByte && !entered)
            {
                if (buffer.IsEmpty) { return 0; }
                int read = pipe.Read(buffer[..1]);
                if (read != 0)
                {
                    HoldFirstTransfer();
                }
                return read;
            }
            HoldFirstTransfer();
            return pipe.Read(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            HoldFirstTransfer();
            pipe.Write(buffer);
        }

        private void HoldFirstTransfer()
        {
            if (!entered)
            {
                entered = true;
                CrossProcessGate.ArriveAndWait(control, stage);
            }
        }
    }
}
