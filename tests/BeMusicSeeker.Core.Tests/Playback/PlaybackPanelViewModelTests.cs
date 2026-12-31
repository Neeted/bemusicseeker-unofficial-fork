using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using Ribbit.BMS;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackPanelViewModelTests
{
    private readonly BeMusicSeeker.Properties.Settings testSettings = TestSettingsFactory.CreateIsolatedSettings();

    /// <summary>同じ行への先行入力と後続入力が、それぞれの実Task・Ready・世代を受け取り、受付拒否は以前の開始を受け取りません。</summary>
    [TestMethod]
    public async Task InputReceiptBelongsToItsOwnAcceptedAction()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("chart.bms");
        File.WriteAllText(path, "#BPM 120");
        var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0;
        var player = new FakeBmsPlayer
        {
            BeginOperation = _ =>
            {
                if (++starts == 1) { return new(firstReady.Task, completion.Task); }
                secondEntered.TrySetResult();
                return new(secondReady.Task, completion.Task);
            }
        };
        ChartFile chart = ChartTestValues.Empty() with { Path = path };
        var rows = new MainChartListViewModel { Rows = new List<object> { chart } };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => { }, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        var first = new PlaybackInputReceipt();
        var second = new PlaybackInputReceipt();
        Task earlier = panel.HandleTableRowActivation(0, chart, receipt: first);
        Task later = Task.CompletedTask;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(player.StartObserved.Task, earlier, "first-receipt-start");
            later = panel.HandleTableRowActivation(0, chart, receipt: second);
            firstReady.TrySetResult();
            await earlier;
            await TestUiDispatcherHost.AwaitNotificationAsync(secondEntered.Task, later, "second-receipt-start");
            Assert.IsNotNull(first.ActionTask);
            Assert.IsTrue(first.ActionTask.IsCompletedSuccessfully);
            Assert.IsNotNull(first.Start);
            Assert.AreSame(firstReady.Task, first.Start.Ready);
            secondReady.TrySetResult();
            await later;
            Assert.IsNotNull(second.ActionTask);
            Assert.AreNotSame(first.ActionTask, second.ActionTask);
            Assert.IsNotNull(second.Start);
            Assert.AreSame(secondReady.Task, second.Start.Ready);
            Assert.AreSame(completion.Task, second.Start.Completion);
            Assert.AreNotEqual(first.Start.Generation, second.Start.Generation);
            Assert.AreEqual(path, second.Start.ChartPath);
            Assert.IsNull(first.Failure);
            Assert.IsNull(second.Failure);
            var rejected = new PlaybackInputReceipt();
            await panel.HandleTableRowActivation(-1, chart, receipt: rejected);
            Assert.IsNull(rejected.ActionTask);
            Assert.IsNull(rejected.Start);
        }
        finally
        {
            firstReady.TrySetResult(); secondReady.TrySetResult(); completion.TrySetResult();
            try { await Task.WhenAll(earlier, later); }
            finally { await panel.CloseForShutdown(); }
        }
    }

    /// <summary>通常の候補列から一時配置Bへ進み、実parser入力不良だけなら回収・元名復元・受付解放後にCへ進む。Stopと独立した回収・復元失敗では再開しない。</summary>
    [TestMethod]
    [DataRow("continue")]
    [DataRow("stop")]
    [DataRow("cleanup")]
    [DataRow("restore")]
    public async Task TemporaryInputFailureReturnsToOriginalCursorOnlyAfterSuccessfulCleanup(string condition)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string source = Directory.CreateDirectory(workspace.GetPath("source")).FullName;
        string destination = Directory.CreateDirectory(workspace.GetPath("destination")).FullName;
        string first = workspace.GetPath("A.bms");
        string last = workspace.GetPath("C.bms");
        string bad = Path.Combine(source, "bad.bms");
        string copied = Path.Combine(destination, "bad_.bms");
        File.WriteAllText(first, "#BPM 120\n#00111:01\n");
        File.WriteAllText(last, "#BPM 120\n#00111:01\n");
        File.WriteAllText(bad, "#BPM 120\n#RANDOM 2147483647\n");
        byte[] original = File.ReadAllBytes(bad);
        File.WriteAllText(Path.Combine(destination, "bad.bms"), "existing destination");
        string songDb = workspace.GetPath("song.db");
        File.WriteAllBytes(songDb, []);
        PackageChartEntry entry = ChartPackageTestExtensions.CreateEntryWithInstallDestination(ChartTestValues.Empty() with { Path = bad }, destination);
        var rows = new MainChartListViewModel
        {
            Rows = new List<object> { ChartTestValues.Empty() with { Path = first },
            LibraryChartRow.FromChartFile(entry.Chart), ChartTestValues.Empty() with { Path = last } }
        };
        var operations = new ChartFileOperationSynchronizer();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new FakePlaybackDialogService();
        var notices = new List<Exception>();
        var player = new FakeBmsPlayer
        {
            BeginOperation = path =>
            {
                if (path == copied)
                {
                    Exception failure = Assert.ThrowsExactly<BMSFile.InvalidBmsFileException>(() => PlaybackChart.Load(path));
                    entered.TrySetResult(failure);
                    return new PlaybackStartOperation(ready.Task, ready.Task);
                }
                if (path == last)
                {
                    Assert.IsFalse(operations.IsActive);
                    Assert.IsFalse(File.Exists(copied));
                    CollectionAssert.AreEqual(original, File.ReadAllBytes(bad));
                }
                return new PlaybackStartOperation(Task.CompletedTask, completion.Task);
            }
        };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, failure => notices.Add(failure), operations, temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        panel.AttachLibrary(new TestBmsLibrary(new ApplicationDatabaseScope(), songDb, null, null, null, new UnexpectedBmsLibraryDialogService(),
            new TestUiScheduler(() => null), settings: testSettings));
        FileStream? locked = null;
        Task? navigation = null;
        Task stop = Task.CompletedTask;
        try
        {
            await panel.StartAtIndex(0);
            var input = new PlaybackInputReceipt();
            navigation = panel.HandleNextButton(input);
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, navigation, "temporary-input-ready");
            Assert.IsTrue(operations.IsActive);
            Assert.IsFalse(File.Exists(bad));
            if (condition == "cleanup") { locked = new FileStream(copied, FileMode.Open, FileAccess.Read, FileShare.Read); }
            if (condition == "restore") { File.WriteAllText(bad, "third party"); }
            if (condition == "stop")
            {
                stop = panel.StopPlayback();
                Assert.IsNull(panel.NowPlayingChart);
                Assert.IsFalse(stop.IsCompleted, "Ready所有gateの実終端までStopも待ちます。");
            }
            ready.SetException(await entered.Task);
            await Task.WhenAll(navigation, stop);
            Assert.IsNotNull(input.ActionTask);
            Assert.IsTrue(input.ActionTask.IsCompletedSuccessfully, "製品の候補探索終端は開始成功と別です。");
            Assert.IsNotNull(input.Start);
            Assert.AreSame(ready.Task, input.Start.Ready);
            Assert.AreEqual(bad, input.Start.ChartPath);
            Assert.AreEqual(copied, input.Start.PlaybackPath);
            Assert.IsNotNull(input.Failure, "次候補が成功しても最初の実故障を隠しません。");
            Assert.IsFalse(operations.IsActive);
            CollectionAssert.AreEqual(condition == "continue" ? new[] { first, copied, last } : new[] { first, copied }, player.Starts.ToArray());
            Assert.AreEqual(condition == "continue" ? last : null, panel.NowPlayingChart?.Path);
            Assert.AreEqual(condition == "continue" ? 1 : 0, notices.Count);
            if (condition == "continue") { Assert.AreSame(await entered.Task, notices[0]); }
            if (condition is "cleanup" or "restore")
            {
                var aggregate = dialogs.LastPlaybackFailure as AggregateException;
                Assert.IsNotNull(aggregate);
                Exception[] causes = aggregate.Flatten().InnerExceptions.ToArray();
                Assert.AreEqual(2, causes.Length);
                Assert.IsTrue(causes.Any(cause => ReferenceEquals(cause, entered.Task.Result)));
                Assert.IsTrue(causes.Any(cause => cause is IOException));
                Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
                Assert.AreEqual(condition == "cleanup" ? 1 : 0, dialogs.TemporaryFilesRemainNotificationCount);
            }
            else { Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount); }
            Assert.AreEqual("existing destination", File.ReadAllText(Path.Combine(destination, "bad.bms")));
            if (condition == "restore") { Assert.AreEqual("third party", File.ReadAllText(bad)); }
            else { CollectionAssert.AreEqual(original, File.ReadAllBytes(bad)); }
        }
        finally
        {
            locked?.Dispose();
            ready.TrySetCanceled();
            completion.TrySetResult();
            try { await Task.WhenAll(navigation ?? Task.CompletedTask, stop); }
            finally { panel.BeginShutdown(); await panel.CloseForShutdown(); }
        }
    }

    /// <summary>方式の確定は現再生を維持し、候補のない送り・Pause/Resume/Restart/Stop・L Busyではfactoryを消費せず、次の開始だけが一度実行して採用し、成功後は再生成しません。</summary>
    /// <remarks>内蔵のplayer同士の切替を、bmsonの明示起動と通常送りで確認します。次回方式がbmsonを開けない場合はPlaybackPanelDoesNotSendBmsonToAnExternalPlayerWithoutThatCapability、変更の停止順はFileMutation系列が担当します。</remarks>
    [TestMethod]
    public async Task ConfirmedPlayerFactoryIsUsedOnlyAtNextPlaybackStart()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = Enumerable.Range(0, 4).Select(_ => workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")).ToArray();
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new FakeBmsPlayer { Completion = completion.Task };
        var second = new FakeBmsPlayer { Completion = completion.Task };
        var third = new FakeBmsPlayer { Completion = completion.Task };
        object[] charts = paths.Select((path, index) => (object)(ChartTestValues.Empty(index is 1 or 2 ? ChartFileKind.Bmson : ChartFileKind.Bms) with { Path = path })).ToArray();
        var rows = new MainChartListViewModel { Rows = charts.ToList(), SelectedIndex = 0 };
        var operations = new ChartFileOperationSynchronizer();
        var panel = new PlaybackPanelViewModel(first, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => Assert.Fail("再生失敗"), operations, temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        int created = 0;
        var runtime = (ISettingsDialogPlaybackRuntimePort)panel;
        try
        {
            await panel.StartAtIndex(0);
            ChartFile? current = panel.NowPlayingChart;
            runtime.UsePlayerForNextPlayback(() => { created++; return second; });
            await panel.Previous();
            Assert.AreSame(current, panel.NowPlayingChart);
            Assert.AreEqual(0, created, "先頭で候補のないPreviousは次回要求を消費しません。");
            Assert.AreEqual(0, first.CloseProcessCount);
            Assert.AreSame(current, panel.NowPlayingChart);
            Assert.IsTrue(panel.IsPlaying);
            await panel.Start(forceNewPlay: false);
            Assert.AreEqual(0, created, "一時停止は次の再生開始に含めません。");
            Assert.AreSame(current, panel.NowPlayingChart);
            Assert.IsTrue(panel.IsPaused);
            await panel.Start(forceNewPlay: false);
            Assert.AreSame(current, panel.NowPlayingChart);
            Assert.IsTrue(panel.IsPlaying);
            panel.RestartPlayingBmsFile();
            await panel.StopPlayback();
            Assert.AreEqual(0, created, "一時停止・再開・再演奏・停止は次回要求を消費しません。");
            Assert.IsTrue(operations.TryEnter(out IDisposable busy));
            using (busy) { await panel.StartAtIndex(1); }
            Assert.AreEqual(0, created);
            Assert.AreEqual(0, second.Starts.Count, "L Busyを解放するだけでは自動開始しません。");
            int closedBeforeReplacement = first.CloseProcessCount;
            await panel.ExecuteTableRowActivation(1, charts[1]);
            Assert.AreEqual(1, created);
            Assert.AreEqual(closedBeforeReplacement + 1, first.CloseProcessCount);
            int closedAfterReplacement = first.CloseProcessCount;
            CollectionAssert.AreEqual(new[] { paths[1] }, second.Starts.ToArray());
            Assert.AreEqual(paths[1], panel.NowPlayingChart?.Path);
            await panel.StartAtIndex(0);
            Assert.AreEqual(1, created, "採用成功後の明示開始は同じfactoryを再実行しません。");
            Assert.AreEqual(closedAfterReplacement, first.CloseProcessCount, "採用成功後の開始で旧playerを再び終了しません。");
            CollectionAssert.AreEqual(new[] { paths[1], paths[0] }, second.Starts.ToArray());
            Assert.AreEqual(paths[0], panel.NowPlayingChart?.Path);
            runtime.UsePlayerForNextPlayback(() => { created++; return third; });
            await panel.Next();
            Assert.AreEqual(2, created);
            CollectionAssert.AreEqual(new[] { paths[1] }, third.Starts.ToArray(), "Nextの開始で次回方式を採用します。");
            await panel.StartAtIndex(3);
            Assert.AreEqual(paths[3], panel.NowPlayingChart?.Path);
            runtime.UsePlayerForNextPlayback(() => { created++; return second; });
            int closed = third.CloseProcessCount;
            ChartFile? last = panel.NowPlayingChart;
            await panel.Next();
            Assert.AreEqual(2, created, "末尾で候補のないNextは次回要求を消費しません。");
            Assert.AreEqual(closed, third.CloseProcessCount);
            Assert.AreSame(last, panel.NowPlayingChart);
            Assert.IsTrue(panel.IsPlaying);
        }
        finally
        {
            completion.TrySetResult();
            panel.BeginShutdown();
            await panel.CloseForShutdown();
            foreach (string path in paths) { File.Delete(path); }
        }
    }

    /// <summary>置換の失敗は元原因を返して要求を保持し、置換中の新保存は成功/失敗どちらでも残します。</summary>
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task PendingPlayerReplacementRetainsFailuresAndNewerRequests(bool failReplacement, bool saveNewRequest)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = Enumerable.Range(0, 3).Select(_ => workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")).ToArray();
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new FakeBmsPlayer { Completion = completion.Task };
        var second = new FakeBmsPlayer { Completion = completion.Task };
        var third = new FakeBmsPlayer { Completion = completion.Task };
        object[] charts = paths.Select((path, index) => (object)(ChartTestValues.Empty(index == 1 ? ChartFileKind.Bmson : ChartFileKind.Bms) with { Path = path })).ToArray();
        var rows = new MainChartListViewModel { Rows = charts.ToList(), SelectedIndex = 0 };
        var panel = new PlaybackPanelViewModel(first, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => Assert.Fail("再生失敗"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        var runtime = (ISettingsDialogPlaybackRuntimePort)panel;
        var failure = new IOException("旧playerの解放失敗");
        int secondCreated = 0;
        int thirdCreated = 0;
        Task? start = null;
        try
        {
            await panel.StartAtIndex(0);
            first.CloseCompletion = () => { entered.TrySetResult(); return release.Task; };
            runtime.UsePlayerForNextPlayback(() => { secondCreated++; return second; });
            Task acceptedStart = panel.StartAtIndex(2);
            start = acceptedStart;
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, acceptedStart, "pending-player-close");
            if (saveNewRequest)
            {
                runtime.UsePlayerForNextPlayback(() => { thirdCreated++; return third; });
            }
            if (failReplacement) { release.SetException(failure); }
            else { release.SetResult(); }
            if (failReplacement)
            {
                Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<IOException>(() => acceptedStart));
                Assert.AreEqual(0, second.Starts.Count, "置換失敗を旧playerでの代替成功に変えません。");
            }
            else { await acceptedStart; }
            first.CloseCompletion = null;
            await panel.StartAtIndex(2);
            Assert.AreEqual(saveNewRequest ? 1 : 2, secondCreated);
            Assert.AreEqual(saveNewRequest ? 1 : 0, thirdCreated);
            CollectionAssert.AreEqual(new[] { paths[2] }, (saveNewRequest ? third : second).Starts.ToArray());
        }
        finally
        {
            release.TrySetResult();
            first.CloseCompletion = null;
            completion.TrySetResult();
            try
            {
                if (start != null) { try { await start; } catch (IOException) { } }
            }
            finally
            {
                try
                {
                    panel.BeginShutdown();
                    await panel.CloseForShutdown();
                }
                finally { foreach (string path in paths) { File.Delete(path); } }
            }
        }
    }

    /// <summary>通常/一時配置のClose待ち・採用後UI待ちをStopで失効させ、未採用要求の保持と採用済みplayerの再利用、新保存の保持を確認します。</summary>
    /// <remarks>実queue・次回設定port・置換を通し、Close/UIのgateを解放して開始と停止の実終端を回収します。停止中の不要copy、故障通知、自動再開がないことを観測します。</remarks>
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    public async Task PendingPlayerReplacement_StopCancelsStartWithoutConsumingUnadoptedOrNewRequest(
        bool temporaryInstall, bool afterAdoption, bool saveNewRequest)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            var databaseScope = new ApplicationDatabaseScope();
            string root = workspace.RootDirectory;
            Directory.CreateDirectory(root);
            string firstPath = Path.Combine(root, "first.bms");
            string targetPath = Path.Combine(root, "target.bms");
            string destination = Path.Combine(root, "destination");
            File.WriteAllText(firstPath, "first");
            File.WriteAllText(targetPath, "target");
            Directory.CreateDirectory(destination);
            var closeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = new FakeBmsPlayer { Completion = completion.Task, Duration = TimeSpan.FromSeconds(1) };
            var second = new FakeBmsPlayer { Completion = completion.Task, Duration = TimeSpan.FromSeconds(2) };
            var third = new FakeBmsPlayer { Completion = completion.Task };
            ChartFile target = ChartTestValues.Empty() with { Path = targetPath };
            if (temporaryInstall) { target = ChartPackageTestExtensions.CreateEntryWithInstallDestination(target, destination).Chart; }
            var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = firstPath }, target }, SelectedIndex = 0 };
            var dispatcher = new QueuedPlaybackUiDispatcher();
            var dialogs = new FakePlaybackDialogService();
            var operations = new ChartFileOperationSynchronizer();
            var panel = new PlaybackPanelViewModel(first, dispatcher, new MainChartListPlaybackQueue(rows),
                new InMemoryPlaybackSettingsStore(), dialogs, _ => Assert.Fail("停止は入力故障ではありません。"), operations, temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
            if (temporaryInstall)
            {
                string songDb = Path.Combine(root, "song.db");
                File.WriteAllBytes(songDb, []);
                panel.AttachLibrary(new TestBmsLibrary(databaseScope, songDb, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings));
            }
            var settingsRuntime = (ISettingsDialogPlaybackRuntimePort)panel;
            int secondCreated = 0;
            int thirdCreated = 0;
            int started = 0;
            Task start = Task.CompletedTask;
            Task stop = Task.CompletedTask;
            try
            {
                await panel.StartAtIndex(0);
                dispatcher.RunAll();
                panel.PlaybackStarted += (_, _) => started++;
                first.CloseCompletion = () => { closeEntered.TrySetResult(); return releaseClose.Task; };
                settingsRuntime.UsePlayerForNextPlayback(() => { secondCreated++; return second; });
                start = panel.ExecuteTableRowActivation(1, target);
                await TestUiDispatcherHost.AwaitNotificationAsync(closeEntered.Task, start, "stop-replacement-close-entered");
                Assert.IsFalse(start.IsCompleted, "旧Closeの実終端前には開始要求を返しません。");
                if (afterAdoption)
                {
                    releaseClose.TrySetResult();
                    await TestUiDispatcherHost.AwaitNotificationAsync(dispatcher.WaitForPendingActionsAsync(1), start, "stop-replacement-ui-pending");
                }
                stop = panel.StopPlayback();
                Assert.IsNull(panel.NowPlayingChart, "Stopが世代と表示を先に失効させます。");
                if (saveNewRequest) { settingsRuntime.UsePlayerForNextPlayback(() => { thirdCreated++; return third; }); }
                Assert.AreEqual(0, Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).Count());
                releaseClose.TrySetResult();
                await CompleteQueuedPlaybackUiAsync(Task.WhenAll(start, stop), dispatcher);
                Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
                Assert.AreEqual(0, second.Starts.Count);
                Assert.AreEqual(0, third.Starts.Count);
                Assert.AreEqual(0, started);
                Assert.IsNull(panel.NowPlayingChart);
                Assert.IsFalse(panel.IsPlaying);
                Assert.AreEqual(0, rows.SelectedIndex);
                Assert.IsFalse(operations.IsActive, "一時配置のLを要求終端で解放します。");
                Assert.AreEqual(afterAdoption ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(1), panel.CurrentlyPlayingDuration);
                Assert.AreEqual(1, secondCreated);
                Assert.AreEqual(0, thirdCreated, "停止した要求から新保存へ乗り換えません。");
                first.CloseCompletion = null;
                await CompleteQueuedPlaybackUiAsync(panel.StartAtIndex(1), dispatcher);
                Assert.AreEqual(saveNewRequest || afterAdoption ? 1 : 2, secondCreated);
                Assert.AreEqual(saveNewRequest ? 1 : 0, thirdCreated);
                Assert.AreEqual(1, (saveNewRequest ? third : second).Starts.Count);
                Assert.AreSame(target, panel.NowPlayingChart);
                Assert.IsTrue(panel.IsPlaying);
                Assert.IsFalse(operations.IsActive);
                Assert.IsTrue(File.Exists(targetPath));
                Assert.AreEqual(0, Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).Count());
            }
            finally
            {
                releaseClose.TrySetResult();
                first.CloseCompletion = null;
                completion.TrySetResult();
                try { await CompleteQueuedPlaybackUiAsync(Task.WhenAll(start, stop), dispatcher); }
                finally
                {
                    panel.BeginShutdown();
                    try { await CompleteQueuedPlaybackUiAsync(panel.CloseForShutdown(), dispatcher); }
                    finally { DisposeWorkspace(); }
                }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>factoryの実行中にStopが完了しても、その要求は再び有効化されず、未採用factoryを次の明示開始へ保持します。</summary>
    [TestMethod]
    public async Task PendingPlayerFactory_StopBeforeReturnKeepsRequestForExplicitStart()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("path.tmp");
        File.WriteAllBytes(path, []);
        var first = new FakeBmsPlayer();
        var second = new FakeBmsPlayer();
        var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = path } } };
        var panel = new PlaybackPanelViewModel(first, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => Assert.Fail("停止は故障ではありません。"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        int created = 0;
        ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() =>
        {
            if (++created == 1) { panel.StopPlayback().GetAwaiter().GetResult(); }
            return second;
        });
        try
        {
            await panel.StartAtIndex(0);
            Assert.IsNull(panel.NowPlayingChart);
            Assert.AreEqual(0, second.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
            await panel.StartAtIndex(0);
            Assert.AreEqual(2, created);
            Assert.IsTrue(panel.IsPlaying);
            Assert.AreEqual(1, second.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
        }
        finally { panel.BeginShutdown(); await panel.CloseForShutdown(); File.Delete(path); }
    }

    /// <summary>停止で世代が失効していても、旧Closeの実故障を取消へ変えず一度通知し、未採用要求を保持します。</summary>
    [TestMethod]
    public async Task PendingPlayerReplacement_StopDoesNotSuppressOldCloseFailure()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("path.tmp");
        File.WriteAllBytes(path, []);
        var closeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new FakeBmsPlayer();
        var second = new FakeBmsPlayer();
        var dialogs = new FakePlaybackDialogService();
        var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = path } } };
        var panel = new PlaybackPanelViewModel(first, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, _ => Assert.Fail("Close故障を入力故障へ変えません。"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        first.CloseCompletion = () => { closeEntered.TrySetResult(); return releaseClose.Task; };
        int created = 0;
        ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() => { created++; return second; });
        var failure = new IOException("旧Closeの実故障");
        Task start = panel.HandleTableRowActivation(0, rows.Rows[0]);
        Task stop = Task.CompletedTask;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(closeEntered.Task, start, "stop-close-failure");
            stop = panel.StopPlayback();
            first.CloseCompletion = null;
            releaseClose.TrySetException(failure);
            await Task.WhenAll(start, stop);
            Assert.AreSame(failure, dialogs.LastPlaybackFailure);
            Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
            Assert.IsNull(panel.NowPlayingChart);
            await panel.StartAtIndex(0);
            Assert.AreEqual(2, created);
            Assert.IsTrue(panel.IsPlaying);
        }
        finally
        {
            first.CloseCompletion = null;
            releaseClose.TrySetResult();
            try { await Task.WhenAll(start, stop); }
            finally { panel.BeginShutdown(); await panel.CloseForShutdown(); File.Delete(path); }
        }
    }

    /// <summary>通常・一時配置の受理後に実player交換の統計準備が失敗しても候補を保持し、次の明示開始で再採用し、成功後は再生成しません。</summary>
    /// <remarks>旧曲の実開始から設定runtime portへfactoryを渡し、実queue・受付・player交換と既存probeを通します。故障通知と要求Taskの終端で自動再試行なし・旧session保全・一時経路のL解放を確認し、失敗後の変更通知で元playerの購読の維持を確認します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConfirmedPlayerFactory_ApplyFailureKeepsCandidateForNextExplicitStart(bool temporaryInstall)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            var databaseScope = new ApplicationDatabaseScope();
            string root = workspace.RootDirectory;
            Directory.CreateDirectory(root);
            string oldPath = Path.Combine(root, "old.bms");
            string targetPath = Path.Combine(root, "target.bms");
            string destination = Path.Combine(root, "destination");
            string songDb = Path.Combine(root, "song.db");
            File.WriteAllText(oldPath, "old chart");
            File.WriteAllText(targetPath, "target chart");
            File.WriteAllBytes(songDb, []);
            Directory.CreateDirectory(destination);
            ChartFile oldChart = ChartTestValues.Empty() with { Path = oldPath, RawTitle = "現在の曲" };
            ChartFile target = ChartTestValues.Empty() with { Path = targetPath, RawTitle = "次の曲" };
            if (temporaryInstall) { target = ChartPackageTestExtensions.CreateEntryWithInstallDestination(target, destination).Chart; }
            var rows = new MainChartListViewModel { Rows = new List<object> { oldChart, target } };
            var first = new FakeBmsPlayer();
            var replacement = new FakeBmsPlayer { ThrowOnTelemetryRead = true };
            var dialogs = new FakePlaybackDialogService();
            var operations = new ChartFileOperationSynchronizer();
            var panel = new PlaybackPanelViewModel(first, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                new InMemoryPlaybackSettingsStore(), dialogs, _ => Assert.Fail("入力故障へ読み替えません。"), operations, temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
            if (temporaryInstall) { panel.AttachLibrary(new TestBmsLibrary(databaseScope, songDb, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings)); }
            int created = 0;
            Task operation = Task.CompletedTask;
            try
            {
                operation = panel.StartAtIndex(0);
                await operation;
                Assert.AreSame(oldChart, panel.NowPlayingChart);
                Assert.IsTrue(panel.IsPlaying);
                ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() => { created++; return replacement; });
                Task notified = dialogs.WaitForPlaybackFailureAsync();
                operation = panel.HandleTableRowActivation(1, target);
                await TestUiDispatcherHost.AwaitNotificationAsync(notified, operation, "next-player-apply-failure");
                await operation;
                Assert.AreEqual(1, created, "失敗した要求の終端でfactoryを自動再試行しません。");
                Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
                Assert.IsInstanceOfType<InvalidOperationException>(dialogs.LastPlaybackFailure);
                Assert.AreSame(oldChart, panel.NowPlayingChart);
                Assert.AreEqual("現在の曲", panel.PlayerHeaderTitle);
                Assert.IsTrue(panel.IsPlaying);
                Assert.AreEqual(0, rows.SelectedIndex);
                Assert.AreEqual(0, first.CloseProcessCount);
                Assert.AreEqual(0, replacement.CloseProcessCount);
                Assert.AreEqual(0, replacement.Commands.Count);
                Assert.IsFalse(operations.IsActive, "採用準備が失敗しても一時試聴のLを解放します。");
                Assert.AreEqual(0, Directory.GetFiles(destination).Length);
                first.Duration = TimeSpan.FromSeconds(20);
                first.Raise(nameof(IBMSPlayer.Duration));
                Assert.AreEqual(TimeSpan.FromSeconds(20), panel.CurrentlyPlayingDuration, "採用準備が失敗しても元playerの変更通知を受け取ります。");

                replacement.ThrowOnTelemetryRead = false;
                operation = panel.StartAtIndex(1);
                await operation;
                Assert.AreEqual(2, created, "失敗時に保持したfactoryは次の明示開始で再実行します。");
                Assert.AreEqual(1, first.CloseProcessCount);
                Assert.AreSame(target, panel.NowPlayingChart);
                Assert.IsTrue(panel.IsPlaying);
                Assert.AreEqual(1, replacement.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
                Assert.IsFalse(operations.IsActive);
                operation = panel.StartAtIndex(1);
                await operation;
                Assert.AreEqual(2, created, "採用成功後は保留factoryを再実行しません。");
                Assert.AreEqual(1, first.CloseProcessCount);
                Assert.AreEqual(2, replacement.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
                Assert.AreSame(target, panel.NowPlayingChart);
                Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
                Assert.IsFalse(operations.IsActive);
            }
            finally
            {
                try { await operation; }
                finally
                {
                    panel.BeginShutdown();
                    try { await panel.CloseForShutdown(); }
                    finally { DisposeWorkspace(); }
                }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>
    /// 冒頭の競合確認後に別操作がLを先取りすると、Start/Next/Previous/実際の行activation入口はいずれも旧player・保留factory・session・異なる曲名/字幕/作者・表示対象・選択・イベント・実ファイルを変えません。旧終了callbackと後続の明示開始・停止・終了が引き続き有効で、受理後だけ保留playerを一回採用します。
    /// 一時コピーの受付競合で拒否した明示開始は受付使用中の警告を一度だけ表示し、解放後の明示開始は警告しません。
    /// </summary>
    [TestMethod]
    [DataRow("Start")]
    [DataRow("Next")]
    [DataRow("Previous")]
    [DataRow("Activate")]
    [DataRow("PlayButton")]
    public async Task TemporaryCopy_AdmissionRacePreservesExistingSessionUntilExplicitInput(string entry)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            var databaseScope = new ApplicationDatabaseScope();
            string root = workspace.RootDirectory;
            Directory.CreateDirectory(root);
            string source = Path.Combine(root, "pending.bms");
            string normal = Path.Combine(root, "normal.bms");
            string previousNormal = Path.Combine(root, "previous-normal.bms");
            string destination = Path.Combine(root, "destination");
            string songDb = Path.Combine(root, "song.db");
            Directory.CreateDirectory(destination);
            File.WriteAllText(source, "pending");
            File.WriteAllText(normal, "normal");
            File.WriteAllText(previousNormal, "previous normal");
            File.WriteAllBytes(songDb, []);
            ChartFile pending = ChartPackageTestExtensions.CreateEntryWithInstallDestination(ChartTestValues.Empty() with { Path = source, Title = "新しい曲 [新しい字幕]", RawTitle = "新しい曲", Subtitle = "[新しい字幕]", Artist = "新しい作者" }, destination).Chart;
            var pendingRow = LibraryChartRow.FromChartFile(pending);
            ChartFile normalChart = ChartTestValues.Empty() with { Path = normal, Title = "現在の曲 [現在の字幕]", RawTitle = "現在の曲", Subtitle = "[現在の字幕]", Artist = "現在の作者" };
            // 通常曲はkind/pathで識別するため、前後の開始位置には別の実在pathを使います。
            var rows = new MainChartListViewModel { Rows = new List<object> { normalChart, pendingRow, normalChart with { Path = previousNormal } } };
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            var queue = new GatedPlaybackChartQueue(new MainChartListPlaybackQueue(rows), entered, release);
            var operations = new ChartFileOperationSynchronizer();
            var player = new FakeBmsPlayer();
            var replacementPlayer = new FakeBmsPlayer();
            int createdPlayers = 0;
            var dialogs = new FakePlaybackDialogService();
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true };
            var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), queue, settings, dialogs, _ => { }, operations, temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
            panel.AttachLibrary(new TestBmsLibrary(databaseScope, songDb, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings));
            Task attempt = Task.CompletedTask;
            IDisposable? otherOperation = null;
            try
            {
                // 開始後の先読みも次の行を解決するため、待機は対象の入力の候補だけに掛けます。
                queue.Armed = false;
                if (entry != "PlayButton") { await panel.StartAtIndex(entry == "Previous" ? 2 : 0); }
                queue.Armed = true;
                if (entry is "Start" or "PlayButton") { rows.SelectedIndex = 1; }
                if (entry == "Activate") { panel.TogglePause(); }
                ChartFile? oldChart = panel.NowPlayingChart;
                (string PlayerHeaderTitle, string PlayerHeaderSubtitle, string PlayerHeaderArtist, ChartFileStatus, int SelectedIndex) oldState = (panel.PlayerHeaderTitle, panel.PlayerHeaderSubtitle, panel.PlayerHeaderArtist, panel.GetPlaybackStatus(oldChart), rows.SelectedIndex);
                ChartFile? oldDisplayedChart = panel.DisplayedChart;
                string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order().ToArray();
                int starting = 0;
                int started = 0;
                panel.PlaybackStarting += (_, _) => starting++;
                panel.PlaybackStarted += (_, _) => started++;
                Action<object, EventArgs>? oldExit = player.ExitHandler;
                ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() => { createdPlayers++; return replacementPlayer; });
                attempt = entry switch
                {
                    "Activate" => panel.HandleTableRowActivation(1, pendingRow),
                    "PlayButton" => panel.HandlePlayButton(),
                    _ => Task.Run(() => entry switch
                    {
                        "Start" => panel.Start(),
                        "Next" => panel.Next(),
                        _ => panel.Previous()
                    })
                };
                await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, attempt, "temporary-admission-candidate");
                Assert.IsTrue(operations.TryEnter(out otherOperation));
                release.Set();
                await attempt;
                Assert.AreSame(oldChart, panel.NowPlayingChart);
                Assert.AreEqual(oldState, (panel.PlayerHeaderTitle, panel.PlayerHeaderSubtitle, panel.PlayerHeaderArtist, panel.GetPlaybackStatus(oldChart), rows.SelectedIndex));
                Assert.AreSame(oldDisplayedChart, panel.DisplayedChart);
                CollectionAssert.AreEqual(files, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order().ToArray());
                Assert.AreEqual(0, Directory.GetFiles(destination).Length);
                Assert.AreEqual(0, starting);
                Assert.AreEqual(0, started);
                Assert.AreEqual(0, createdPlayers, "受付拒否では確定済みの次player factoryを消費しません。");
                Assert.AreEqual(0, player.CloseProcessCount, "受付拒否では旧playerを終了しません。");
                Assert.AreEqual(0, replacementPlayer.Commands.Count);
                Assert.AreEqual(entry == "PlayButton" ? 0 : 1, player.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
                Assert.AreEqual(1, dialogs.LibraryOperationBusyNotificationCount, "一時コピーの受付競合で拒否した明示開始は一度だけ警告します。");
                otherOperation.Dispose();
                otherOperation = null;
                Assert.AreSame(oldChart, panel.NowPlayingChart);
                oldExit?.Invoke(player, EventArgs.Empty);
                Assert.IsNull(panel.NowPlayingChart, "拒否で旧世代の終了callbackを無効化しません。");
                await panel.StartAtIndex(1);
                Assert.AreEqual(1, createdPlayers, "次の明示入力が受理された後だけ保留playerを一回採用します。");
                Assert.AreEqual(1, replacementPlayer.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
                Assert.AreEqual(1, starting);
                Assert.AreEqual(1, started);
                Assert.IsNotNull(panel.NowPlayingChart);
                Assert.AreEqual(source, panel.NowPlayingChart.Path);
                Assert.AreEqual("新しい曲", panel.PlayerHeaderTitle);
                Assert.AreEqual("[新しい字幕]", panel.PlayerHeaderSubtitle);
                Assert.AreEqual("新しい作者", panel.PlayerHeaderArtist);
                Assert.AreEqual(source, panel.DisplayedChart?.Path);
                await panel.StopPlayback();
                await panel.CloseForShutdown();
                Assert.IsFalse(operations.IsActive);
                Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
                Assert.AreEqual(1, dialogs.LibraryOperationBusyNotificationCount, "解放後の明示開始は警告しません。");
            }
            finally
            {
                release.Set();
                otherOperation?.Dispose();
                try { await attempt; }
                finally
                {
                    await panel.CloseForShutdown();
                    DisposeWorkspace();
                }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>先行開始のReady待機中にbmson行を起動してから外部方式を保存すると、FIFO後に拒否し、現在曲・選択・header・パネルの開閉・要求を維持します。</summary>
    /// <remarks>実Handle入口のTaskで行解決への到達と拒否終端を観測し、後続bmsの明示開始で要求の残存を確認します。finallyでReadyと行gateを解放し、開始・起動Taskとownerを回収します。</remarks>
    [TestMethod]
    public async Task QueuedRowActivationRechecksPendingCapabilityWithoutChangingCurrentHeader()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = Enumerable.Range(0, 3).Select(index => workspace.GetPath(Guid.NewGuid().ToString("N") + (index == 1 ? ".bmson" : ".bms"))).ToArray();
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredRow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseRow = new ManualResetEventSlim();
        var player = new FakeBmsPlayer { Ready = ready.Task, Completion = completion.Task };
        var starter = new RecordingExternalProgramStarter();
        string executable = workspace.GetPath("mBMplay.exe");
        File.WriteAllBytes(executable, []);
        object[] charts = paths.Select((path, index) => (object)(ChartTestValues.Empty(index == 1 ? ChartFileKind.Bmson : ChartFileKind.Bms) with { Path = path, RawTitle = index == 1 ? "拒否対象" : "現在曲" })).ToArray();
        var rows = new MainChartListViewModel { Rows = charts.ToList(), SelectedIndex = 2 };
        var queue = new GatedPlaybackChartQueue(new MainChartListPlaybackQueue(rows), enteredRow, releaseRow);
        var dialogs = new FakePlaybackDialogService();
        var settings = new InMemoryPlaybackSettingsStore { PlayerPanelState = PlayerPanelState.TITLE_LARGE };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), queue,
            settings, dialogs, _ => Assert.Fail("再生失敗"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold,
            externalProgramLaunchGateway: starter.Gateway);
        Task start = panel.StartAtIndex(2);
        Task? activation = null;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(player.StartObserved.Task, start, "queued-activation-ready");
            ChartFile? current = panel.NowPlayingChart;
            activation = panel.HandleTableRowActivation(1, charts[1]);
            Assert.AreSame(current, panel.DisplayedChart, "FIFO待機中の未確定行をheaderへ先行表示しません。");
            Assert.AreEqual("現在曲", panel.PlayerHeaderTitle);
            ((ISettingsDialogPlaybackRuntimePort)panel).UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, executable, "{filePath}", mbmplayPlaysBmson: false));
            ready.SetResult();
            await start;
            await TestUiDispatcherHost.AwaitNotificationAsync(enteredRow.Task, activation, "queued-activation-row");
            releaseRow.Set();
            await activation;
            Assert.AreEqual(0, starter.Starts.Length);
            Assert.AreEqual(0, player.CloseProcessCount);
            CollectionAssert.AreEqual(new[] { paths[2] }, player.Starts.ToArray());
            Assert.AreSame(current, panel.NowPlayingChart);
            Assert.AreSame(current, panel.DisplayedChart);
            Assert.AreEqual("現在曲", panel.PlayerHeaderTitle);
            Assert.AreEqual(2, rows.SelectedIndex);
            Assert.IsTrue(panel.IsPlaying);
            Assert.AreEqual(PlayerPanelState.TITLE_LARGE, settings.PlayerPanelState);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
            await panel.HandleTableRowActivation(0, charts[0]);
            CollectionAssert.AreEqual(new[] { paths[0] }, starter.Starts.Select(info => info.ArgumentList.Single()).ToArray(),
                "拒否した行起動は次回方式の要求を消費しません。");
            Assert.IsNull(panel.NowPlayingChart, "別窓の起動は再生状態を持ちません。");
        }
        finally
        {
            ready.TrySetResult();
            releaseRow.Set();
            completion.TrySetResult();
            try
            {
                await Task.WhenAll(start, activation ?? Task.CompletedTask);
            }
            finally
            {
                try
                {
                    panel.BeginShutdown();
                    await panel.CloseForShutdown();
                }
                finally { foreach (string path in paths) { File.Delete(path); } }
            }
        }
    }

    /// <summary>Ready待ち中に実UI入口で受け付けた二行をStopで取り消し、全Task終端後も停止を保ちます。次回factoryは取消で消費せず、停止後の明示入力だけが採用します。</summary>
    [TestMethod]
    public async Task QueuedRowActivation_StopCancelsAcceptedRowsAndPreservesNextPlayer()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = Enumerable.Range(0, 4).Select(index => workspace.GetPath($"{index}.bms")).ToArray();
        foreach (string path in paths) { File.WriteAllBytes(path, []); }
        object[] charts = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToArray();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Ready = ready.Task, Completion = completion.Task };
        var replacement = new FakeBmsPlayer { Completion = completion.Task };
        var rows = new MainChartListViewModel { Rows = charts.ToList() };
        var dialogs = new FakePlaybackDialogService();
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, _ => Assert.Fail("取消から入力不良通知を出しません。"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        Task start = panel.StartAtIndex(0);
        Task second = Task.CompletedTask;
        Task third = Task.CompletedTask;
        Task stop = Task.CompletedTask;
        int created = 0;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(player.StartObserved.Task, start, "stop-queued-ready");
            second = panel.HandleTableRowActivation(1, charts[1]);
            third = panel.HandleTableRowActivation(2, charts[2]);
            ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() => { created++; return replacement; });
            stop = panel.HandleStopButton();
            Assert.IsNull(panel.NowPlayingChart, "StopのUI受付で現在曲を解除します。");
            ready.SetResult();
            await Task.WhenAll(start, second, third, stop);
            CollectionAssert.AreEqual(new[] { paths[0] }, player.Starts.ToArray());
            Assert.AreEqual(0, replacement.Starts.Count);
            Assert.AreEqual(0, created);
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsFalse(panel.IsPlaying);
            Assert.IsFalse(panel.IsPaused);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
            await panel.HandleTableRowActivation(3, charts[3]);
            Assert.AreEqual(1, created);
            CollectionAssert.AreEqual(new[] { paths[3] }, replacement.Starts.ToArray());
            Assert.AreEqual(paths[3], panel.NowPlayingChart?.Path);
        }
        finally
        {
            ready.TrySetResult();
            completion.TrySetResult();
            try { await Task.WhenAll(start, second, third, stop); }
            finally { panel.BeginShutdown(); await panel.CloseForShutdown(); }
        }
    }

    /// <summary>停止なしの行activationは先行Ready後に全行を順次開始し、通常選曲の世代更新を入力取消へ読み替えません。</summary>
    [TestMethod]
    public async Task AcceptedRowActivations_KeepEachStartWithoutStop()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = Enumerable.Range(0, 3).Select(index => workspace.GetPath($"{index}.bms")).ToArray();
        foreach (string path in paths) { File.WriteAllBytes(path, []); }
        object[] charts = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToArray();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Ready = ready.Task, Completion = completion.Task };
        var rows = new MainChartListViewModel { Rows = charts.ToList() };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => Assert.Fail("入力不良"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        Task start = panel.StartAtIndex(0);
        Task second = Task.CompletedTask;
        Task third = Task.CompletedTask;
        try
        {
            Func<Task>? secondAction = panel.AcceptTableRowActivation(1, charts[1]);
            Func<Task>? thirdAction = panel.AcceptTableRowActivation(2, charts[2]);
            Assert.IsNotNull(secondAction);
            Assert.IsNotNull(thirdAction);
            second = secondAction();
            third = thirdAction();
            CollectionAssert.AreEqual(new[] { paths[0] }, player.Starts.ToArray());
            Assert.IsFalse(second.IsCompleted);
            Assert.IsFalse(third.IsCompleted);
            ready.SetResult();
            await Task.WhenAll(start, second, third);
            CollectionAssert.AreEqual(paths, player.Starts.ToArray());
            Assert.AreEqual(paths[2], panel.NowPlayingChart?.Path);
        }
        finally
        {
            ready.TrySetResult();
            completion.TrySetResult();
            try { await Task.WhenAll(start, second, third); }
            finally { panel.BeginShutdown(); await panel.CloseForShutdown(); }
        }
    }

    /// <summary>本番受付のB/C→Stop→Dをworkerと異なる順に実行してもA/Dだけを開始します。D先行では旧Closeを呼ばず、Close先行ではDのBeginStartが解放を待ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AcceptedStop_DoesNotCloseLaterStart(bool closeFirst)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = Enumerable.Range(0, 4).Select(index => workspace.GetPath($"{index}.bms")).ToArray();
        foreach (string path in paths) { File.WriteAllBytes(path, []); }
        object[] charts = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToArray();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Completion = completion.Task };
        var rows = new MainChartListViewModel { Rows = charts.ToList() };
        var dialogs = new FakePlaybackDialogService();
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, _ => Assert.Fail("入力不良"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        Task stopTask = Task.CompletedTask;
        Task newStart = Task.CompletedTask;
        int closes = 0;
        int closeCompletions = 0;
        try
        {
            await panel.StartAtIndex(0);
            Func<Task>? second = panel.AcceptTableRowActivation(1, charts[1]);
            Func<Task>? third = panel.AcceptTableRowActivation(2, charts[2]);
            Func<Task> stop = panel.AcceptStopPlayback();
            Func<Task>? last = panel.AcceptTableRowActivation(3, charts[3]);
            Assert.IsNotNull(second);
            Assert.IsNotNull(third);
            Assert.IsNotNull(last);
            player.BeforeClose = () => closes++;
            player.CloseCompletion = () => { closeCompletions++; closeEntered.TrySetResult(); return releaseClose.Task; };
            if (closeFirst)
            {
                stopTask = stop();
                await TestUiDispatcherHost.AwaitNotificationAsync(closeEntered.Task, stopTask, "accepted-stop-close");
                newStart = last();
                CollectionAssert.AreEqual(new[] { paths[0] }, player.Starts.ToArray());
                Assert.IsFalse(newStart.IsCompleted);
                releaseClose.SetResult();
                await Task.WhenAll(stopTask, newStart);
            }
            else
            {
                newStart = last();
                await newStart;
                stopTask = stop();
                await stopTask;
            }
            await second();
            await third();
            CollectionAssert.AreEqual(new[] { paths[0], paths[3] }, player.Starts.ToArray());
            Assert.AreEqual(closeFirst ? 1 : 0, closes, "D開始後の旧StopはplayerをCloseしません。");
            Assert.AreEqual(closeFirst ? 1 : 0, closeCompletions);
            Assert.AreEqual(paths[3], panel.NowPlayingChart?.Path);
            Assert.IsTrue(panel.IsPlaying);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
        }
        finally
        {
            releaseClose.TrySetResult();
            completion.TrySetResult();
            try { await Task.WhenAll(stopTask, newStart); }
            finally
            {
                player.BeforeClose = null;
                player.CloseCompletion = null;
                panel.BeginShutdown();
                await panel.CloseForShutdown();
            }
        }
    }

    /// <summary>通常開始AのStop受付後、後続の空選択Playは停止世代を上書きせずAの実Closeと終端を保ちます。空選択判定中の再Stopでも同じ停止所有を維持します。</summary>
    /// <remarks>単一Stopが世代捕捉と現在曲判定の間へ入る到達はsourceの排他順で確認し、このケースは同じ空選択clearの競合を既存queue境界で固定します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EmptySelectionStart_AfterStopDoesNotInvalidateCapturedClose(bool stopAgain)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("playing.bms");
        File.WriteAllBytes(path, []);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var selectionEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseSelection = new ManualResetEventSlim();
        var closeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Completion = completion.Task };
        var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = path } } };
        var queue = new GatedPlaybackChartQueue(new MainChartListPlaybackQueue(rows), selectionEntered, releaseSelection);
        var dialogs = new FakePlaybackDialogService();
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), queue,
            new InMemoryPlaybackSettingsStore(), dialogs, _ => Assert.Fail("空選択と停止で入力不良を通知しません。"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        Func<Task>? firstStop = null;
        Task play = Task.CompletedTask;
        Task stop = Task.CompletedTask;
        bool closeFinished = false;
        try
        {
            await panel.StartAtIndex(0);
            CollectionAssert.AreEqual(new[] { path }, player.Starts.ToArray());
            firstStop = panel.AcceptStopPlayback();
            Assert.IsNull(panel.NowPlayingChart);
            Assert.AreEqual(0, player.CloseProcessCount, "最初のStopは受付だけで、AのCloseは未実行です。");
            rows.SelectedIndex = -1;
            if (stopAgain)
            {
                queue.BeforeSelectedIndexRead = () =>
                {
                    queue.BeforeSelectedIndexRead = null;
                    selectionEntered.TrySetResult();
                    releaseSelection.Wait();
                };
            }
            play = panel.HandlePlayButton();
            Func<Task> capturedStop = firstStop;
            if (stopAgain)
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(selectionEntered.Task, play, "empty-selection-entered");
                capturedStop = panel.AcceptStopPlayback();
                releaseSelection.Set();
            }
            await play;
            CollectionAssert.AreEqual(new[] { path }, player.Starts.ToArray(), "空選択では別の開始を行いません。");
            player.CloseCompletion = async () =>
            {
                closeEntered.TrySetResult();
                await releaseClose.Task;
                closeFinished = true;
            };
            if (!stopAgain) { firstStop = null; }
            stop = capturedStop();
            await TestUiDispatcherHost.AwaitNotificationAsync(closeEntered.Task, stop, "empty-selection-stop-close");
            Assert.IsFalse(stop.IsCompleted, "実Closeの終端まで停止Taskを完了させません。");
            releaseClose.SetResult();
            await stop;
            Assert.IsTrue(closeFinished);
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsFalse(panel.IsPlaying);
            Assert.IsFalse(panel.IsPaused);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
        }
        finally
        {
            releaseSelection.Set();
            releaseClose.TrySetResult();
            completion.TrySetResult();
            try { await Task.WhenAll(play, stop); }
            finally
            {
                try { if (firstStop != null) { await firstStop(); } }
                finally
                {
                    player.CloseCompletion = null;
                    panel.BeginShutdown();
                    await panel.CloseForShutdown();
                }
            }
        }
    }

    /// <summary>遅い旧世代の演奏中の故障を一度通知し、現在曲とそのPLAY表示は保全します。</summary>
    [TestMethod]
    public async Task NaturalExit_StaleFailurePreservesReplacementAndStillNotifies()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = [workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")];
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var player = new FakeBmsPlayer();
        var dialogs = new FakePlaybackDialogService();
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, _ => { }, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            await panel.StartAtIndex(0);
            Action<Exception> oldFailure = player.PlaybackFailureHandler ?? throw new AssertFailedException("旧故障通知先がありません。");
            await panel.StartAtIndex(1);
            var failure = new IOException("遅い演奏故障");
            oldFailure(failure);
            Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
            Assert.AreSame(failure, dialogs.LastPlaybackFailure);
            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(paths[1], panel.NowPlayingChart.Path);
            Assert.IsTrue(panel.IsPlaying);
        }
        finally { await panel.CloseForShutdown(); foreach (string path in paths) { File.Delete(path); } }
    }

    /// <summary>曲の途中に一覧・再生モード・位置を変えても先読み候補を差し替えず、次の実選曲は最新一覧へ従って一回準備することを確認します。</summary>
    [TestMethod]
    public async Task SongStart_PreparesOnceAndUsesLiveTargetAfterListAndModeChanges()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int unexpectedNotificationCount = 0;
        string[] paths = [workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")];
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Completion = completion.Task };
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount),
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            await panel.StartAtIndex(0);
            Assert.AreEqual(paths[1], player.Preloads.Single().Path);
            await panel.Start(forceNewPlay: false); // 同じ曲のPause
            panel.RestartPlayingBmsFile();
            Assert.IsTrue(player.Commands.Contains("Restart"), "曲の先頭へ戻す操作はplayerへ届きます。");
            rows.Rows = new List<object> { (ChartTestValues.Empty() with { Path = paths[0] }), (ChartTestValues.Empty() with { Path = paths[2] }) };
            panel.RepeatPlayMode = true;
            Assert.AreEqual(1, player.Preloads.Count, "曲の途中では候補を差し替えません。");
            await panel.Next();
            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(paths[2], panel.NowPlayingChart.Path, "先読みしたBではなく現在の送り先Cへ進みます。");
            Assert.AreEqual(paths[0], player.Preloads.Last().Path, "Cの開始で次の一件を準備します。");
        }
        finally
        {
            await panel.StopPlayback();
            completion.TrySetResult();
            foreach (string path in paths) { File.Delete(path); }
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>
    /// Lの使用中に受けた試聴の各明示開始（Start・再生ボタン・Next・Previous・行の起動・StartAtIndex）は、受付使用中の警告を一度だけ表示し、
    /// 再生開始・現在曲の停止・playerの終了を行わず現在曲を保ちます。解放だけでは何も実行せず、次の明示開始は警告なしで一回だけ開始します。
    /// 明示開始の黙った拒否・警告の重複・拒否時の停止・予約による自動開始を検出します。
    /// </summary>
    [TestMethod]
    [DataRow("Start")]
    [DataRow("PlayButton")]
    [DataRow("Next")]
    [DataRow("Previous")]
    [DataRow("Activate")]
    [DataRow("StartAtIndex")]
    public async Task ExplicitStart_WhileLibraryOperationBusyWarnsOnceAndKeepsCurrentSong(string entry)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = Enumerable.Range(0, 3).Select(index => workspace.GetPath($"busy-{index}.bms")).ToArray();
        foreach (string path in paths) { File.WriteAllText(path, "busy"); }
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        var operations = new ChartFileOperationSynchronizer();
        var player = new FakeBmsPlayer();
        var dialogs = new FakePlaybackDialogService();
        int unexpectedNotificationCount = 0;
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, _ => Interlocked.Increment(ref unexpectedNotificationCount), operations,
            temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        int PlayStarts() => player.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal));
        IDisposable? held = null;
        try
        {
            await panel.StartAtIndex(1);
            rows.SelectedIndex = 2;
            ChartFile? current = panel.NowPlayingChart;
            Assert.IsNotNull(current);
            int startsBefore = PlayStarts();
            Assert.IsTrue(operations.TryEnter(out held));
            Task attempt = entry switch
            {
                "Start" => panel.Start(),
                "PlayButton" => panel.HandlePlayButton(null),
                "Next" => panel.Next(),
                "Previous" => panel.Previous(),
                "Activate" => panel.HandleTableRowActivation(2, rows.Rows[2]),
                _ => panel.StartAtIndex(2)
            };
            await attempt;
            Assert.AreEqual(1, dialogs.LibraryOperationBusyNotificationCount, "明示開始の拒否は一度だけ警告します。");
            Assert.AreSame(current, panel.NowPlayingChart, "拒否では現在曲を変えません。");
            Assert.AreEqual(startsBefore, PlayStarts(), "拒否では再生を開始しません。");
            Assert.AreEqual(0, player.CloseProcessCount, "拒否では現在のplayerを終了しません。");
            held.Dispose();
            held = null;
            Assert.AreEqual(startsBefore, PlayStarts(), "解放だけでは予約した開始を実行しません。");
            await panel.StartAtIndex(2);
            Assert.AreEqual(startsBefore + 1, PlayStarts());
            Assert.AreEqual(paths[2], panel.NowPlayingChart?.Path);
            Assert.AreEqual(1, dialogs.LibraryOperationBusyNotificationCount, "受理された次の明示開始は警告しません。");
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
        }
        finally
        {
            held?.Dispose();
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>
    /// 試聴の自然終了による次曲がLの使用中で進めない場合は、従来どおり現在曲を停止し、受付使用中の警告を表示しません。
    /// 自然終了を明示開始と同じ警告経路へ流す誤りと、次曲の開始を検出します。
    /// </summary>
    [TestMethod]
    public async Task NaturalExit_WhileLibraryOperationBusyStopsWithoutBusyWarning()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = [workspace.GetPath("natural-0.tmp"), workspace.GetPath("natural-1.tmp")];
        foreach (string path in paths) { File.WriteAllBytes(path, []); }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Completion = completion.Task };
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        var operations = new ChartFileOperationSynchronizer();
        var dialogs = new FakePlaybackDialogService();
        int unexpectedNotificationCount = 0;
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, _ => Interlocked.Increment(ref unexpectedNotificationCount), operations,
            temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        var receipt = new PlaybackInputReceipt();
        IDisposable? held = null;
        try
        {
            await panel.HandleTableRowActivation(0, rows.Rows[0], receipt: receipt);
            PlaybackStartReceipt start = receipt.Start ?? throw new AssertFailedException("開始の受領が記録されませんでした。");
            ChartFile current = panel.NowPlayingChart ?? throw new AssertFailedException("現在曲がありません。");
            Assert.IsTrue(operations.TryEnter(out held));
            await panel.AcceptNextPlayback(player, (start.Generation, player, current))();
            Assert.AreEqual(0, dialogs.LibraryOperationBusyNotificationCount, "自然終了の次曲は警告しません。");
            Assert.IsNull(panel.NowPlayingChart, "使用中の自然終了は従来どおり現在曲を停止します。");
            Assert.AreEqual(1, player.Starts.Count, "使用中の自然終了は次曲を開始しません。");
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
        }
        finally
        {
            held?.Dispose();
            completion.TrySetResult();
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>
    /// 実際の登録用コピー受付を保持中も現在曲を止めず、選択からの開始・行起動・前後送り・自然次曲を受け入れます。
    /// 配置先のない保留譜面も元のファイルから再生し、操作案内を出しません。
    /// </summary>
    [TestMethod]
    public async Task ScoreViewerCopy_AllowsOrdinaryPlaybackThroughSelectionAndNaturalExit()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 4);
        ChartFile[] charts = paths.Select(path => ChartTestValues.Empty() with { Path = path }).ToArray();
        ChartFile pending = ChartPackageTestExtensions.CreateEntryWithInstallDestination(
            charts[2], workspace.GetPath("absent-destination")).Chart;
        var rows = new MainChartListViewModel
        {
            Rows = new List<object> { charts[0], charts[1], LibraryChartRow.FromChartFile(pending), charts[3] }
        };
        var operations = new ChartFileOperationSynchronizer();
        var player = new FakeBmsPlayer();
        var dialogs = new FakePlaybackDialogService();
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, _ => Assert.Fail("通常の試聴で失敗を通知しません。"), operations);
        try
        {
            await panel.StartAtIndex(0);
            ChartFile? first = panel.NowPlayingChart;
            Assert.IsNotNull(first);
            Assert.IsTrue(operations.TryEnterScoreViewerCopy(out IDisposable copy));
            using (copy)
            {
                Assert.AreSame(first, panel.NowPlayingChart);
                Assert.IsTrue(panel.IsPlaying);
                rows.SelectedIndex = 1;
                await panel.Start();
                Assert.AreEqual(paths[1], panel.NowPlayingChart?.Path);
                await panel.HandleTableRowActivation(0, rows.Rows[0]);
                Assert.AreEqual(paths[0], panel.NowPlayingChart?.Path);
                await panel.Next();
                Assert.AreEqual(paths[1], panel.NowPlayingChart?.Path);
                await panel.Previous();
                Assert.AreEqual(paths[0], panel.NowPlayingChart?.Path);

                var receipt = new PlaybackInputReceipt();
                await panel.HandleTableRowActivation(2, rows.Rows[2], receipt: receipt);
                PlaybackStartReceipt start = receipt.Start ?? throw new AssertFailedException("保留譜面の通常開始がありません。");
                ChartFile current = panel.NowPlayingChart ?? throw new AssertFailedException("現在曲がありません。");
                Assert.AreEqual(paths[2], current.Path);
                await panel.AcceptNextPlayback(player, (start.Generation, player, current))();
                Assert.AreEqual(paths[3], panel.NowPlayingChart?.Path);
                Assert.IsTrue(panel.IsPlaying);
                Assert.IsTrue(operations.IsActive, "試聴がコピーの受付を解放しません。");
                Assert.AreEqual(0, player.CloseProcessCount);
                Assert.AreEqual(0, dialogs.LibraryOperationBusyNotificationCount);
                Assert.AreEqual(0, dialogs.TemporaryPlaybackRequiresInternalPlayerCount);
                Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
                CollectionAssert.AreEqual(
                    new[] { paths[0], paths[1], paths[0], paths[1], paths[0], paths[2], paths[3] },
                    player.Starts.ToArray());
            }
        }
        finally
        {
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    /// <summary>
    /// 登録用コピー中に前方の候補が一時配置を要するとき、手動送りは元曲を維持して一度警告し、自然終了は元曲の再生表示だけを警告なしで解除します。
    /// 候補の飛ばし・受付解放後の自動開始・古い自然終了による新しい曲の停止を検出します。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ScoreViewerCopy_RejectsTemporaryPlaybackWithTheCorrectSessionOutcome(bool natural)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 3);
        string destination = workspace.GetPath("destination");
        Directory.CreateDirectory(destination);
        ChartFile[] charts = paths.Select(path => ChartTestValues.Empty() with { Path = path }).ToArray();
        ChartFile pending = ChartPackageTestExtensions.CreateEntryWithInstallDestination(charts[1], destination).Chart;
        var rows = new MainChartListViewModel { Rows = new List<object> { charts[0], LibraryChartRow.FromChartFile(pending), charts[2] } };
        var operations = new ChartFileOperationSynchronizer();
        var player = new FakeBmsPlayer();
        var dialogs = new FakePlaybackDialogService();
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, _ => Assert.Fail("受付拒否で再生の失敗を通知しません。"), operations);
        var receipt = new PlaybackInputReceipt();
        try
        {
            await panel.HandleTableRowActivation(0, rows.Rows[0], receipt: receipt);
            PlaybackStartReceipt start = receipt.Start ?? throw new AssertFailedException("元曲の開始がありません。");
            ChartFile current = panel.NowPlayingChart ?? throw new AssertFailedException("現在曲がありません。");
            Assert.IsTrue(operations.TryEnterScoreViewerCopy(out IDisposable copy));
            using (copy)
            {
                if (natural)
                {
                    await panel.AcceptNextPlayback(player, (start.Generation, player, current))();
                    Assert.IsNull(panel.NowPlayingChart);
                    Assert.IsFalse(panel.IsPlaying);
                    Assert.AreEqual(ChartFileStatus.NONE, panel.GetPlaybackStatus(current));
                }
                else
                {
                    await panel.Next();
                    Assert.AreSame(current, panel.NowPlayingChart);
                    Assert.IsTrue(panel.IsPlaying);
                    Assert.AreEqual(0, player.CloseProcessCount);
                }

                Assert.AreEqual(1, player.Starts.Count);
                Assert.AreEqual(0, rows.SelectedIndex);
                Assert.AreEqual(natural ? 0 : 1, dialogs.LibraryOperationBusyNotificationCount);
                Assert.AreEqual(0, dialogs.TemporaryPlaybackRequiresInternalPlayerCount);
                Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
                Assert.IsTrue(File.Exists(paths[1]));
                Assert.AreEqual(0, Directory.GetFileSystemEntries(destination).Length);
                Assert.IsTrue(operations.IsActive);
            }

            Assert.AreEqual(1, player.Starts.Count, "コピー受付の解放で、拒否済みの次曲を開始しません。");
            if (natural)
            {
                await panel.StartAtIndex(2);
                await panel.AcceptNextPlayback(player, (start.Generation, player, current))();
                Assert.AreEqual(paths[2], panel.NowPlayingChart?.Path);
                Assert.IsTrue(panel.IsPlaying);
            }
        }
        finally
        {
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    /// <summary>
    /// 手動送りと自然次曲で、通常の候補の準備が入力不良になり、次の一時配置候補がコピーと競合すると、失敗した候補の再生表示を解除します。
    /// 入力不良の通知を一回保ち、競合の案内は手動時だけ一回表示し、一時配置候補をコピー中にも解放後にも開始しません。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ScoreViewerCopy_TemporaryRejectionClearsCandidateWithFailedReady(bool natural)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 3);
        string destination = workspace.GetPath("destination");
        Directory.CreateDirectory(destination);
        ChartFile[] charts = paths.Select(path => ChartTestValues.Empty() with { Path = path }).ToArray();
        ChartFile pending = ChartPackageTestExtensions.CreateEntryWithInstallDestination(charts[2], destination).Chart;
        var rows = new MainChartListViewModel { Rows = new List<object> { charts[0], charts[1], LibraryChartRow.FromChartFile(pending) } };
        var readyEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new InvalidDataException("次曲の譜面を読み込めません。");
        var player = new FakeBmsPlayer
        {
            BeginOperation = path =>
            {
                if (path != paths[1]) { return new PlaybackStartOperation(Task.CompletedTask, Task.CompletedTask); }
                readyEntered.TrySetResult();
                return new PlaybackStartOperation(ready.Task, ready.Task);
            }
        };
        var operations = new ChartFileOperationSynchronizer();
        var dialogs = new FakePlaybackDialogService();
        var notices = new List<Exception>();
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, notices.Add, operations);
        var receipt = new PlaybackInputReceipt();
        try
        {
            await panel.HandleTableRowActivation(0, rows.Rows[0], receipt: receipt);
            PlaybackStartReceipt start = receipt.Start ?? throw new AssertFailedException("元曲の開始がありません。");
            ChartFile current = panel.NowPlayingChart ?? throw new AssertFailedException("現在曲がありません。");
            Assert.IsTrue(operations.TryEnterScoreViewerCopy(out IDisposable copy));
            using (copy)
            {
                Task attempt = natural
                    ? panel.AcceptNextPlayback(player, (start.Generation, player, current))()
                    : panel.Next();
                try
                {
                    await TestUiDispatcherHost.AwaitNotificationAsync(readyEntered.Task, attempt, "score-viewer-copy-next-ready");
                    Assert.AreEqual(paths[1], panel.NowPlayingChart?.Path);
                    Assert.AreEqual(ChartFileStatus.LOADING, panel.GetPlaybackStatus(charts[1]));
                    ready.SetException(failure);
                    await attempt;

                    Assert.IsNull(panel.NowPlayingChart);
                    Assert.AreEqual((int)ChartFileStatus.NONE, panel.PlaybackStatusValue);
                    Assert.AreEqual(1, rows.SelectedIndex);
                    Assert.AreEqual(1, notices.Count);
                    Assert.AreSame(failure, notices[0]);
                    Assert.AreEqual(natural ? 0 : 1, dialogs.LibraryOperationBusyNotificationCount);
                    Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
                    Assert.AreEqual(0, Directory.GetFileSystemEntries(destination).Length);
                    CollectionAssert.AreEqual(paths[..2], player.Starts.ToArray());
                }
                finally
                {
                    ready.TrySetCanceled();
                    await attempt;
                }
            }
            CollectionAssert.AreEqual(paths[..2], player.Starts.ToArray(), "コピーを解放しても候補を予約開始しません。");
            Assert.IsNull(panel.NowPlayingChart);
        }
        finally
        {
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    /// <summary>
    /// ファイル変更の受付中は再生を拒否し、現在曲の停止終端後だけ書込みを許可します。停止失敗時には物理変更と自動再開を行わないことも確認します。
    /// 変更受付中の明示開始の拒否は受付使用中の警告を一度だけ表示し、汎用の失敗通知を出しません。
    /// </summary>
    /// <remarks>Ready待ちの代表はmutationの同期停止受付を現在曲解除で観測し、後発UI Stopのworkerを遅らせても変更前停止が実Closeへ合流することを確認します。</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task FileMutation_StopsCurrentSongBeforeWritingAndRejectsPlaybackWhileBusy(bool failStop, bool laterUiStop)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int unexpectedNotificationCount = 0;
        string[] paths = [workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")];
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopAccepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!laterUiStop) { ready.SetResult(); }
        var player = new FakeBmsPlayer { Ready = ready.Task, Completion = completion.Task };
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        var operations = new ChartFileOperationSynchronizer();
        var playbackDialogs = new FakePlaybackDialogService();
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), playbackDialogs, _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount), operations, temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        var store = new PhysicalChartDeletionStore();
        var mutation = new SelectedChartMutationWorkflowOwner(
            () => UninitializedBmsLibrary.Create(),
            operations, new ChartMutationActivityOwner(), panel, new FileDbReportRecordingDialogs(), new AcceptedChartDeletionDialog(), store);
        var target = new ChartOperationTarget(CreatePlaybackTargetChart(ChartFileKind.Bms, paths[1]), null,
            ChartOperationSourceScope.Library, true, false, false, ChartOperationCapabilities.RemoveFromLibrary);
        Task<SelectedChartMutationResult>? deletion = null;
        Task start = Task.CompletedTask;
        Func<Task>? delayedUiStop = null;
        void ObserveStop(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(panel.NowPlayingChart) && panel.NowPlayingChart == null)
            {
                stopAccepted.TrySetResult();
            }
        }
        panel.PropertyChanged += ObserveStop;
        try
        {
            start = panel.StartAtIndex(0);
            await TestUiDispatcherHost.AwaitNotificationAsync(player.StartObserved.Task, start, "playback.mutation-start");
            if (!laterUiStop) { await start; }
            player.CloseCompletion = () => { entered.TrySetResult(); return cleanup.Task; };
            deletion = mutation.DeleteAsync(new SelectedChartDeleteRequest([target], target, MainViewOperationSection.Library, sendToRecycleBin: true));
            if (laterUiStop)
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(stopAccepted.Task, deletion, "playback.mutation-stop-accepted");
                Assert.IsTrue(operations.IsActive);
                delayedUiStop = panel.AcceptStopPlayback();
                ready.SetResult();
            }
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, deletion, "playback.mutation-stop");
            await panel.StartAtIndex(1);
            Assert.AreEqual(1, player.Starts.Count, "変更受付中の再生を後から実行する予約にはしません。");
            Assert.AreEqual(1, playbackDialogs.LibraryOperationBusyNotificationCount, "変更受付中の明示開始は一度だけ警告します。");
            Assert.AreEqual(0, playbackDialogs.PlaybackFailureNotificationCount);
            Assert.AreEqual(0, store.Mutations, "停止完了前にファイルを変更しません。");
            Assert.IsTrue(File.Exists(paths[1]));
            Assert.IsFalse(deletion.IsCompleted, "実Closeの終端前に変更要求を完了させません。");
            if (failStop) { cleanup.SetException(new IOException("停止処理が失敗しました。")); }
            else { cleanup.SetResult(); }
            SelectedChartMutationResult result = await deletion;
            await start;
            Assert.AreEqual(!failStop, result.Succeeded);
            Assert.AreEqual(failStop ? 0 : 1, store.Mutations);
            Assert.IsNull(panel.NowPlayingChart, "変更対象が次曲だけでも現在曲を止めます。");
            Assert.IsTrue(File.Exists(paths[0]));
            Assert.AreEqual(failStop, File.Exists(paths[1]));
            Assert.IsFalse(operations.IsActive);
            Assert.AreEqual(1, player.Starts.Count, "変更後には自動再開しません。");
            Assert.AreEqual(1, playbackDialogs.LibraryOperationBusyNotificationCount, "解放だけでは再警告も再実行もしません。");
        }
        finally
        {
            ready.TrySetResult();
            cleanup.TrySetResult();
            completion.TrySetResult();
            try { await Task.WhenAll(start, deletion is null ? Task.CompletedTask : deletion); }
            finally
            {
                panel.PropertyChanged -= ObserveStop;
                player.CloseCompletion = null;
                try { if (delayedUiStop != null) { await delayedUiStop(); } }
                finally
                {
                    await panel.StopPlayback();
                    foreach (string path in paths) { File.Delete(path); }
                }
            }
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>内蔵playerのReady受信で開始を確定し、演奏CompletionやUI投稿の受信を待たずに次候補を一件準備することを確認します。</summary>
    [TestMethod]
    public async Task InternalReady_StartsNextPreparationBeforeCompletionOrUiPublication()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int unexpectedNotificationCount = 0;
        string firstPath = workspace.GetPath("firstPath.tmp");
        File.WriteAllBytes(firstPath, []);
        string secondPath = workspace.GetPath("secondPath.tmp");
        File.WriteAllBytes(secondPath, []);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Ready = ready.Task, Completion = completion.Task };
        var rows = new MainChartListViewModel { Rows = new List<object> { (ChartTestValues.Empty() with { Path = firstPath }), (ChartTestValues.Empty() with { Path = secondPath }) } };
        var dispatcher = new QueuedPlaybackUiDispatcher();
        var panel = new PlaybackPanelViewModel(player, dispatcher, new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount),
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        rows.SelectedIndex = 0;
        Task start = panel.Start();
        try
        {
            await player.StartObserved.Task;
            Assert.IsTrue(((ChartFileStatus)panel.PlaybackStatusValue).HasFlag(ChartFileStatus.LOADING));
            Assert.IsFalse(start.IsCompleted);
            Assert.AreEqual(0, player.Preloads.Count);
            ready.SetResult();
            await start;
            Assert.IsTrue(panel.IsPlaying);
            Assert.IsFalse(completion.Task.IsCompleted);
            Assert.AreEqual(secondPath, player.Preloads.Single().Path);
            Assert.AreEqual(0, rows.SelectedIndex);
            dispatcher.RunAll();
        }
        finally
        {
            ready.TrySetResult();
            await start;
            await panel.StopPlayback();
            completion.TrySetResult();
            dispatcher.RunAll();
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>先のNextがReady待機中でも後から届いたNextを捨てず、受付順に各対象を一回ずつ開始することを確認します。</summary>
    [TestMethod]
    public async Task ReceivedNextRequests_KeepEachStartWhileEarlierReadyIsPending()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int unexpectedNotificationCount = 0;
        string[] paths = [workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")];
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Completion = completion.Task };
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        Task? firstNext = null;
        Task? secondNext = null;
        try
        {
            await panel.StartAtIndex(0);
            player.Ready = ready.Task;
            firstNext = panel.Next();
            secondNext = panel.Next();
            CollectionAssert.AreEqual(paths.Take(2).ToArray(), player.Starts.ToArray());
            Assert.IsFalse(firstNext.IsCompleted);
            Assert.IsFalse(secondNext.IsCompleted);
            ready.SetResult();
            await Task.WhenAll(firstNext, secondNext);
            CollectionAssert.AreEqual(paths, player.Starts.ToArray());
            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(paths[2], panel.NowPlayingChart.Path);
        }
        finally
        {
            ready.TrySetResult();
            if (firstNext != null) { await firstNext; }
            if (secondNext != null) { await secondNext; }
            await panel.StopPlayback();
            completion.TrySetResult();
            foreach (string path in paths) { File.Delete(path); }
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>Readyの入力不良が開始時または非同期に届いても一回通知して次の有効曲へ進み、同じ失敗を重ねず、同じ開始内では待機中に保存された次回player要求を消費しません。</summary>
    /// <remarks>同期失敗は既存のskip保証、非同期失敗はReady待機中の次回設定保存と後続の明示開始までを確認します。</remarks>
    [TestMethod]
    [DataRow("bmson", 0)]
    [DataRow("bmson", 1)]
    [DataRow("bmson", 2)]
    [DataRow("bms", 0)]
    [DataRow("bms", 1)]
    [DataRow("bms", 2)]
    [DataRow("data", 1)]
    public async Task InternalReady_InvalidInputNotifiesAndSkipsOnce(string inputKind, int failureBoundary)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = workspace.GetPath("firstPath.tmp");
        File.WriteAllBytes(firstPath, []);
        string nextPath = workspace.GetPath("nextPath.tmp");
        File.WriteAllBytes(nextPath, []);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool asynchronous = failureBoundary == 2;
        string invalidPath = workspace.GetPath("invalid." + (inputKind == "bmson" ? "bmson" : "bms"));
        File.WriteAllText(invalidPath, inputKind == "bmson" ? "{\"info\":{\"init_bpm\":0}}" : "#BPM 120\n#RANDOM 2147483647\n");
        Exception failure = inputKind switch
        {
            "bmson" => Assert.ThrowsExactly<Ribbit.BMS.InvalidBmsonFileException>(() => Ribbit.BMS.PlaybackChart.Load(invalidPath)),
            "bms" => Assert.ThrowsExactly<Ribbit.BMS.BMSFile.InvalidBmsFileException>(() => Ribbit.BMS.PlaybackChart.Load(invalidPath)),
            _ => new InvalidDataException("Invalid selected chart.")
        };
        if (!asynchronous) { ready.SetException(failure); }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer
        {
            BeginOperation = path => path == firstPath
                ? failureBoundary == 0 ? throw failure : new PlaybackStartOperation(ready.Task, ready.Task)
                : new PlaybackStartOperation(Task.CompletedTask, completion.Task)
        };
        var replacement = new FakeBmsPlayer { Completion = completion.Task };
        int created = 0;
        int notices = 0;
        var rows = new MainChartListViewModel { Rows = new List<object> { (ChartTestValues.Empty() with { Path = firstPath }), (ChartTestValues.Empty() with { Path = nextPath }) } };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), observed => { Assert.AreSame(failure, observed); notices++; }, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        rows.SelectedIndex = 0;
        Task start = panel.Start();
        try
        {
            await player.StartObserved.Task;
            if (asynchronous)
            {
                Assert.IsTrue(((ChartFileStatus)panel.PlaybackStatusValue).HasFlag(ChartFileStatus.LOADING));
                ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() => { created++; return replacement; });
                ready.SetException(failure);
            }
            await start;
            Assert.AreEqual(1, notices);
            CollectionAssert.AreEqual(new[] { firstPath, nextPath }, player.Starts.ToArray());
            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(nextPath, panel.NowPlayingChart.Path);
            Assert.IsTrue(panel.IsPlaying);
            Assert.AreEqual(0, created, "候補のskipは新しい再生要求としてpendingを取り直しません。");
            if (asynchronous)
            {
                await panel.StartAtIndex(1);
                Assert.AreEqual(1, created);
                CollectionAssert.AreEqual(new[] { nextPath }, replacement.Starts.ToArray());
            }
        }
        finally
        {
            ready.TrySetException(failure);
            await start;
            completion.TrySetResult();
            panel.BeginShutdown();
            await panel.CloseForShutdown();
            File.Delete(firstPath);
            File.Delete(nextPath);
        }
    }

    /// <summary>短曲の終了callbackがReady前に重複して届いても、Ready後に自然停止を一回だけ実行することを確認します。</summary>
    [TestMethod]
    public async Task InternalShortSong_CallbackAndCompletionBeforeReadyCauseOneNaturalStop()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int unexpectedNotificationCount = 0;
        string path = workspace.GetPath("path.tmp");
        File.WriteAllBytes(path, []);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Ready = ready.Task };
        var rows = new MainChartListViewModel { Rows = new List<object> { (ChartTestValues.Empty() with { Path = path }) } };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        Task closed = player.WaitForCommandAsync("Close");
        Task start = panel.StartAtIndex(0);
        try
        {
            await player.StartObserved.Task;
            player.ExitHandler?.Invoke(player, EventArgs.Empty);
            player.ExitHandler?.Invoke(player, EventArgs.Empty);
            Assert.IsFalse(closed.IsCompleted);
            ready.SetResult();
            await start;
            await closed;
            Assert.AreEqual(1, player.CloseProcessCount);
            Assert.IsNull(panel.NowPlayingChart);
        }
        finally
        {
            ready.TrySetResult();
            await start;
            panel.BeginShutdown();
            await panel.CloseForShutdown();
            File.Delete(path);
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>単曲再生の自然停止が先読み回収失敗を受け取ると、元の原因を一回通知し停止表示を維持して次曲を始めないことを確認します。</summary>
    [TestMethod]
    public async Task NaturalSinglePlayStop_NotifiesPreloadCleanupFailureOnceWithoutStartingNextSong()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int unexpectedNotificationCount = 0;
        string[] paths = [workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")];
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Completion = completion.Task };
        var dialogs = new FakePlaybackDialogService();
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore { SinglePlay = true, RepeatPlay = false }, dialogs,
            _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        var failure = new InvalidOperationException("The next-song decoder cleanup failed.");
        try
        {
            await panel.StartAtIndex(0);
            Assert.AreEqual(paths[1], player.Preloads.Single().Path);
            player.CloseCompletion = () => { closeEntered.TrySetResult(); return closeCompletion.Task; };

            player.ExitHandler?.Invoke(player, EventArgs.Empty);
            completion.SetResult();
            await closeEntered.Task;
            closeCompletion.SetException(failure);
            await dialogs.WaitForPlaybackFailureAsync();

            Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
            Assert.AreSame(failure, dialogs.LastPlaybackFailure);
            CollectionAssert.AreEqual(new[] { paths[0] }, player.Starts.ToArray());
            Assert.AreEqual(1, player.CloseProcessCount);
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsFalse(panel.IsPlaying);
            Assert.IsFalse(panel.IsPaused);
        }
        finally
        {
            completion.TrySetResult();
            closeCompletion.TrySetResult();
            player.CloseCompletion = null;
            await panel.CloseForShutdown();
            await completion.Task;
            foreach (string path in paths) { File.Delete(path); }
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>採用した先読みが停止後に失敗しても元の原因を一回通知し、失効した開始の表示や再生を復活させないことを確認します。</summary>
    [TestMethod]
    public async Task AdoptedPreloadFailure_AfterStopNotifiesOnceWithoutRestarting()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int unexpectedNotificationCount = 0;
        string[] paths = [workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")];
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var firstCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextPreparation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextStartEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer
        {
            BeginOperation = path =>
            {
                if (path == paths[0]) { return new PlaybackStartOperation(Task.CompletedTask, firstCompletion.Task); }
                nextStartEntered.TrySetResult();
                return new PlaybackStartOperation(nextPreparation.Task, nextPreparation.Task);
            }
        };
        var dialogs = new FakePlaybackDialogService();
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount),
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        var failure = new InvalidOperationException("The adopted next-song preparation failed.");
        Task? next = null;
        Task? stop = null;
        try
        {
            await panel.StartAtIndex(0);
            Assert.AreEqual(paths[1], player.Preloads.Single().Path);
            next = panel.Next();
            await TestUiDispatcherHost.AwaitNotificationAsync(nextStartEntered.Task, next, "playback.next-start");
            stop = panel.StopPlayback();
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsFalse(next.IsCompleted);
            Assert.IsFalse(stop.IsCompleted);

            nextPreparation.SetException(failure);
            await Task.WhenAll(next, stop);
            await dialogs.WaitForPlaybackFailureAsync();

            Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
            Assert.AreSame(failure, dialogs.LastPlaybackFailure);
            CollectionAssert.AreEqual(paths, player.Starts.ToArray());
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsFalse(panel.IsPlaying);
            Assert.IsFalse(panel.IsPaused);
        }
        finally
        {
            nextPreparation.TrySetCanceled();
            firstCompletion.TrySetResult();
            if (next != null) { await next; }
            if (stop != null) { await stop; }
            await panel.CloseForShutdown();
            await firstCompletion.Task;
            foreach (string path in paths) { File.Delete(path); }
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>player交換と終了の双方は旧playerのClose終端を待ち、回収前に新playerの表示値へ切り替えないことを確認します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InternalReplacementAndShutdown_WaitForCloseTerminal(bool shutdown)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer
        {
            MusicDuration = TimeSpan.FromSeconds(10),
            CloseCompletion = () => { entered.TrySetResult(); return cleanup.Task; }
        };
        var replacement = new FakeBmsPlayer { MusicDuration = TimeSpan.FromSeconds(20) };
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        (PlaybackPanelViewModel panel, _) = CreatePanelWithCharts(workspace, player, 1);
        if (!shutdown) { ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() => replacement); }
        Task terminal = shutdown ? panel.CloseForShutdown() : panel.StartAtIndex(0);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, terminal, "playback.terminal-close");
            Assert.IsFalse(terminal.IsCompleted);
            Assert.AreEqual(TimeSpan.FromSeconds(10), panel.CurrentlyPlayingMusicDuration);
            cleanup.SetResult();
            await terminal;
            if (!shutdown) { Assert.AreEqual(TimeSpan.FromSeconds(20), panel.CurrentlyPlayingMusicDuration); }
        }
        finally
        {
            cleanup.TrySetResult();
            await terminal;
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    /// <summary>一時配置が必要な次候補はさらに先へ飛ばさず先読みを止め、配置先がなくコピー不要の未導入候補だけを直接準備することを確認します。</summary>
    /// <remarks>実在する譜面と配置先の有無を候補計算へ渡し、コピーは開始せず局所playerの準備要求を観測します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreloadCandidate_DoesNotSkipTemporaryTargetAndAllowsPendingTargetWithoutCopy(bool destinationExists)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            int unexpectedNotificationCount = 0;
            string root = workspace.RootDirectory;
            Directory.CreateDirectory(root);
            string destination = Path.Combine(root, "destination");
            if (destinationExists) { Directory.CreateDirectory(destination); }
            string currentPath = Path.Combine(root, "current.bms");
            string nextPath = Path.Combine(root, "pending.bms");
            string thirdPath = Path.Combine(root, "third.bms");
            foreach (string path in new[] { currentPath, nextPath, thirdPath }) { File.WriteAllText(path, string.Empty); }
            ChartFile nextChart = ChartPackageTestExtensions.CreateEntryWithInstallDestination((ChartTestValues.Empty() with { Path = nextPath }), destination).Chart;
            var rows = new MainChartListViewModel { Rows = new List<object> { (ChartTestValues.Empty() with { Path = currentPath }), LibraryChartRow.FromChartFile(nextChart), (ChartTestValues.Empty() with { Path = thirdPath }) } };
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var player = new FakeBmsPlayer { Completion = completion.Task };
            var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
            try
            {
                await panel.StartAtIndex(0);
                Assert.AreEqual(destinationExists ? null : nextPath, player.NextSongPath);
                Assert.AreEqual(destinationExists ? 0 : 1, player.Preloads.Count);
                Assert.IsNotNull(panel.NowPlayingChart);
                Assert.AreEqual(currentPath, panel.NowPlayingChart.Path);
                Assert.AreEqual(0, rows.SelectedIndex);
            }
            finally
            {
                await panel.StopPlayback();
                completion.TrySetResult();
                DisposeWorkspace();
            }
            Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>通常発見した入れ子パッケージで衝突なし・入力元兄弟・両側複数・ディレクトリ占有から開始名を決め、元入力と第三者のバイト内容・相対配置を保全します。</summary>
    /// <remarks>実コピーを内蔵BeginStartのReadyまで保持し、要求TaskとLの未終端、Completion前の所有物回収を観測します。ディレクトリ占有の代表はReady故障を重ねます。兄弟衝突の一代表はReady途中に実Stopを入力し、通常取消の無通知・元名復元・受付解放と次の明示再試聴を確認します。</remarks>
    [TestMethod]
    [DataRow(0, "chart.bms", false, false)]
    [DataRow(1, "chart__.bms", false, false)]
    [DataRow(2, "chart_____.bms", false, false)]
    [DataRow(3, "chart___.bms", false, false)]
    [DataRow(3, "chart___.bms", true, false)]
    [DataRow(1, "chart__.bms", false, true)]
    public async Task TemporaryCopy_IsRetainedUntilReadyAndRemovedBeforeCompletion(int collision, string expectedName, bool failReady, bool stopBeforeReady)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            string root = workspace.RootDirectory;
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PlaybackPanelViewModel? panel = null;
            Task start = Task.CompletedTask;
            Task retry = Task.CompletedTask;
            Task stop = Task.CompletedTask;
            try
            {
                string source = Path.Combine(root, "source");
                string destination = Path.Combine(root, "destination");
                Directory.CreateDirectory(Path.Combine(source, "charts"));
                Directory.CreateDirectory(Path.Combine(destination, "charts/extra"));
                string chartPath = Path.Combine(source, "charts", "chart.bms");
                const string chartText = "#PLAYER 1\n#TITLE Nested\n#WAV01 extra/kick.wav\n#STAGEFILE extra/banner.png\n#00111:01\n";
                File.WriteAllText(chartPath, chartText);
                File.WriteAllText(Path.Combine(source, "root.bms"), "#PLAYER 1\n#TITLE Root\n#STAGEFILE root-stage.png\n");
                File.WriteAllText(Path.Combine(source, "root-stage.png"), "root background");
                string[] resources = ["charts/extra/kick.wav", "charts/other/kick.wav", "charts/extra/banner.png", "top.wav"];
                foreach (string resource in resources)
                {
                    string path = Path.Combine(source, resource);
                    string? parent = Path.GetDirectoryName(path);
                    Assert.IsNotNull(parent);
                    Directory.CreateDirectory(parent);
                    File.WriteAllText(path, resource);
                }
                string[] sourceCollisions = collision switch
                {
                    1 => ["chart_.bms"],
                    2 => ["chart_.bms", "chart___.bms"],
                    _ => []
                };
                string[] destinationCollisions = collision switch
                {
                    1 or 3 => ["chart.bms"],
                    2 => ["chart.bms", "chart__.bms", "chart____.bms"],
                    _ => []
                };
                foreach (string name in sourceCollisions)
                {
                    File.WriteAllText(Path.Combine(source, "charts", name), "#PLAYER 1\n#TITLE Source sibling " + name + "\n");
                }
                foreach (string name in destinationCollisions)
                {
                    File.WriteAllText(Path.Combine(destination, "charts", name), "existing destination " + name);
                }
                if (collision == 3)
                {
                    Directory.CreateDirectory(Path.Combine(source, "charts/chart_.bms"));
                    File.WriteAllBytes(Path.Combine(source, "charts/chart_.bms/keep.bin"), [0, 127, 255]);
                    Directory.CreateDirectory(Path.Combine(destination, "charts/chart__.bms"));
                    File.WriteAllBytes(Path.Combine(destination, "charts/chart__.bms/keep.bin"), [255, 0, 127]);
                }
                File.WriteAllText(Path.Combine(destination, "charts/extra/banner.png"), "existing image");
                string outside = Path.Combine(root, "outside.wav");
                File.WriteAllText(outside, "outside package");
                string songDb = Path.Combine(root, "song.db");
                File.WriteAllBytes(songDb, []);
                (Dictionary<string, byte[]> Files, string[] Directories) sourceBefore = ReadTree(source);
                (Dictionary<string, byte[]> Files, string[] Directories) destinationBefore = ReadTree(destination);
                byte[] chartBytes = File.ReadAllBytes(chartPath);
                byte[] outsideBytes = File.ReadAllBytes(outside);
                ChartPackage package = new BmsLibraryPackageInstallService()
                    .SearchChartPackagesRecursivelyWithMetadata(source).Packages.Single();
                Assert.AreEqual(source, package.path);
                Assert.IsTrue(package.ChartEntries.Count >= 2);
                Assert.IsTrue(package.ChartEntries.Any(entry => entry.Chart.Path == Path.Combine(source, "root.bms")));
                var failure = new InvalidOperationException("内蔵Readyの元原因");
                var dialogs = new FakePlaybackDialogService();
                var player = new FakeBmsPlayer { Ready = ready.Task, Completion = completion.Task };
                var operations = new ChartFileOperationSynchronizer();
                panel = CreateTemporaryInstallPanel(testSettings, chartPath, destination, songDb,
                    player, dialogs, out _, operations, discoveredPackage: package, uiScheduler: new TestUiScheduler(() => null));
                string expectedPath = Path.Combine(destination, "charts", expectedName);
                start = panel.StartAtIndex(0);
                await TestUiDispatcherHost.AwaitNotificationAsync(player.StartObserved.Task, start, "temporary-ready-start");
                string copiedPath = await player.StartObserved.Task;
                Assert.AreEqual(expectedPath, copiedPath);
                Assert.IsFalse(player.LastAllowPreload);
                Assert.IsTrue(operations.IsActive, "Ready前から一時配置の権限を保持します。");
                Assert.IsFalse(start.IsCompleted, "実開始要求はReadyを待ちます。");
                CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(copiedPath));
                CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(Path.Combine(source, "charts", expectedName)));
                Assert.AreEqual(collision == 0, File.Exists(chartPath), "衝突なしなら元名を保ち、改名時は最終名へ移動します。");
                foreach (KeyValuePair<string, byte[]> file in sourceBefore.Files.Where(pair => pair.Key != Path.Combine("charts", "chart.bms")))
                {
                    CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(Path.Combine(source, file.Key)), file.Key);
                }
                foreach (KeyValuePair<string, byte[]> file in destinationBefore.Files)
                {
                    CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(Path.Combine(destination, file.Key)), file.Key);
                }
                foreach (string resource in resources.Where(path => !path.EndsWith("banner.png", StringComparison.Ordinal)))
                {
                    Assert.AreEqual(resource, File.ReadAllText(Path.Combine(destination, resource)));
                }
                Assert.AreEqual("existing image", File.ReadAllText(Path.Combine(destination, "charts/extra/banner.png")));
                Assert.IsFalse(File.Exists(Path.Combine(destination, "outside.wav")));
                if (stopBeforeReady)
                {
                    stop = panel.HandleStopButton();
                    Assert.IsNull(panel.NowPlayingChart);
                    Assert.IsFalse(start.IsCompleted, "停止だけでは準備Taskと所有コピーの回収は完了しません。");
                    Assert.IsTrue(operations.IsActive);
                    CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(copiedPath));
                    CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(Path.Combine(source, "charts", expectedName)));
                    ready.SetCanceled();
                }
                else if (failReady) { ready.SetException(failure); }
                else { ready.SetResult(); }
                await Task.WhenAll(start, stop);
                Assert.IsFalse(operations.IsActive, "回収と元名復元の終端後にLを解放します。");
                AssertTree(source, sourceBefore);
                AssertTree(destination, destinationBefore);
                CollectionAssert.AreEqual(outsideBytes, File.ReadAllBytes(outside));
                Assert.IsFalse(completion.Task.IsCompleted, "演奏Taskの終端まで一時配置や受付を保持しません。");
                Assert.AreEqual(failReady ? 1 : 0, dialogs.PlaybackFailureNotificationCount);
                if (failReady)
                {
                    Assert.AreSame(failure, dialogs.LastPlaybackFailure);
                    Assert.IsNull(panel.NowPlayingChart);
                }
                else if (stopBeforeReady)
                {
                    Assert.IsNull(panel.NowPlayingChart);
                    Assert.IsFalse(panel.IsPlaying);
                    Assert.IsFalse(panel.IsPaused);
                }
                else
                {
                    Assert.IsNotNull(panel.NowPlayingChart);
                    Assert.AreEqual(chartPath, panel.NowPlayingChart.Path);
                }
                if (collision == 0 || failReady || stopBeforeReady)
                {
                    await panel.StopPlayback();
                    player.Ready = Task.CompletedTask;
                    player.BeforePlayStart = () =>
                    {
                        CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(expectedPath));
                        Assert.AreEqual("charts/extra/kick.wav", File.ReadAllText(Path.Combine(destination, "charts/extra/kick.wav")));
                    };
                    retry = panel.StartAtIndex(0);
                    await retry;
                    CollectionAssert.AreEqual(new[] { expectedPath, expectedPath }, player.Starts.ToArray());
                    Assert.AreEqual(failReady ? 1 : 0, dialogs.PlaybackFailureNotificationCount);
                    Assert.IsTrue(panel.IsPlaying);
                    Assert.IsFalse(operations.IsActive);
                    AssertTree(source, sourceBefore);
                    AssertTree(destination, destinationBefore);
                }
            }
            finally
            {
                ready.TrySetResult();
                completion.TrySetResult();
                try { await Task.WhenAll(start, stop, retry, completion.Task); }
                finally
                {
                    try { if (panel != null) { await panel.CloseForShutdown(); } }
                    finally { if (Directory.Exists(root)) { DisposeWorkspace(); } }
                }
            }

            static (Dictionary<string, byte[]> Files, string[] Directories) ReadTree(string path) =>
                (Directory.GetFiles(path, "*", SearchOption.AllDirectories)
                    .ToDictionary(file => Path.GetRelativePath(path, file), File.ReadAllBytes, StringComparer.OrdinalIgnoreCase),
                Directory.GetDirectories(path, "*", SearchOption.AllDirectories)
                    .Select(directory => Path.GetRelativePath(path, directory)).ToArray());

            static void AssertTree(string path, (Dictionary<string, byte[]> Files, string[] Directories) expected)
            {
                (Dictionary<string, byte[]> Files, string[] Directories) actual = ReadTree(path);
                CollectionAssert.AreEquivalent(expected.Files.Keys.ToArray(), actual.Files.Keys.ToArray());
                CollectionAssert.AreEquivalent(expected.Directories, actual.Directories);
                foreach (KeyValuePair<string, byte[]> file in expected.Files) { CollectionAssert.AreEqual(file.Value, actual.Files[file.Key], file.Key); }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>停止と早送りの開始・終了の各commandが再生ownerを通して対象playerへ届くことを、実際の呼出し通知で確認します。</summary>
    [TestMethod]
    public async Task PlaybackCommands_ExecuteThroughPlaybackOwner()
    {
        var player = new FakeBmsPlayer();
        PlaybackPanelViewModel panel = CreatePanel(testSettings, player);

        Task closeObserved = player.WaitForCommandAsync("Close");
        panel.StopCommand.Execute();
        await closeObserved;

        Task fastForwardStartObserved = player.WaitForCommandAsync("FastForwardStart");
        panel.FastForwardStartCommand.Execute();
        await fastForwardStartObserved;

        Task fastForwardEndObserved = player.WaitForCommandAsync("FastForwardEnd");
        panel.FastForwardEndCommand.Execute();
        await fastForwardEndObserved;
    }

    /// <summary>指定したplayer統計とその変更を表示へ反映し、現在曲がない間の時刻指定は届かず、pause・restart・方向操作・音量変更が同じplayerへ正しく渡ることを確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_TracksTelemetryAndDelegatesPlayerCommands()
    {
        var player = new FakeBmsPlayer
        {
            Duration = TimeSpan.FromSeconds(120),
            StopTime = TimeSpan.FromSeconds(115),
            BmsDuration = TimeSpan.FromSeconds(100),
            MusicDuration = TimeSpan.FromSeconds(110),
            CurrentVoices = 2,
            MaxVoices = 8,
            NoteDensity = 3,
            NoteDensityMax = 9,
            Bpm = 180,
            MinBpm = 120,
            MaxBpm = 240,
            Total = 75.5,
            Combo = 12,
            Notes = 345,
            Measure = 16,
            LastMeasure = 64
        };
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        (PlaybackPanelViewModel panel, string[] paths) = CreatePanelWithCharts(workspace, player, 1);

        Assert.AreEqual(player.Duration, panel.CurrentlyPlayingDuration);
        Assert.AreEqual(player.StopTime, panel.CurrentlyPlayingStopTime);
        Assert.AreEqual(player.BmsDuration, panel.CurrentlyPlayingBmsDuration);
        Assert.AreEqual(player.MusicDuration, panel.CurrentlyPlayingMusicDuration);
        Assert.AreEqual(player.CurrentVoices, panel.CurrentlyPlayingCurrentVoices);
        Assert.AreEqual(player.MaxVoices, panel.CurrentlyPlayingMaxVoices);
        Assert.AreEqual(player.NoteDensity, panel.CurrentlyPlayingNoteDensity);
        Assert.AreEqual(player.NoteDensityMax, panel.CurrentlyPlayingNoteDensityMax);
        Assert.AreEqual(player.Bpm, panel.CurrentlyPlayingBpm);
        Assert.AreEqual(player.MinBpm, panel.CurrentlyPlayingMinBpm);
        Assert.AreEqual(player.MaxBpm, panel.CurrentlyPlayingMaxBpm);
        Assert.AreEqual(player.Total, panel.CurrentlyPlayingTotal);
        Assert.AreEqual(player.Combo, panel.CurrentlyPlayingCombo);
        Assert.AreEqual(player.Notes, panel.CurrentlyPlayingNotes);
        Assert.AreEqual(player.Measure, panel.CurrentlyPlayingMeasure);
        Assert.AreEqual(player.LastMeasure, panel.CurrentlyPlayingLastMeasure);

        player.Duration = TimeSpan.FromSeconds(200);
        player.CurrentTime = TimeSpan.FromSeconds(5);
        player.Raise(nameof(IBMSPlayer.Duration));
        player.Raise(nameof(IBMSPlayer.CurrentTime));
        Assert.AreEqual(player.Duration, panel.CurrentlyPlayingDuration);
        Assert.AreEqual(player.CurrentTime, panel.CurrentlyPlayingTime);

        panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(15);
        Assert.AreEqual(TimeSpan.FromSeconds(5), player.CurrentTime, "現在曲がない間の時刻指定はplayerへ届きません。");

        panel.StartAtIndex(0).GetAwaiter().GetResult();
        Assert.IsTrue(panel.IsPlaying);
        panel.TogglePause();
        panel.RestartPlayingBmsFile();
        panel.FastForwardStart();
        panel.FastForwardEnd();
        panel.FastBackwardStart();
        panel.FastBackwardEnd();
        int originalVolume = testSettings.uBMplayVolume;
        try
        {
            panel.PlayerVolume = originalVolume == 100 ? 99 : originalVolume + 1;
            Assert.IsTrue(player.Commands.Contains("VolumeChanged"));
        }
        finally
        {
            testSettings.uBMplayVolume = originalVolume;
        }

        CollectionAssert.AreEqual(
            new[]
            {
                "PlayStart:" + paths[0],
                "Pause",
                "Restart",
                "FastForwardStart",
                "FastForwardEnd",
                "FastBackwardStart",
                "FastBackwardEnd",
                "VolumeChanged"
            },
            player.Commands.ToArray());
    }

    /// <summary>UI投稿が未実行の間は統計を更新せず、停止で失効した開始通知を捨てながら最新統計だけ反映することを確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_DispatchesTelemetryAndSuppressesStalePlaybackEventsThroughUiBoundary()
    {
        var player = new FakeBmsPlayer { MusicDuration = TimeSpan.FromSeconds(10) };
        var dispatcher = new QueuedPlaybackUiDispatcher();
        var panel = new PlaybackPanelViewModel(
            player,
            dispatcher,
            new MainChartListPlaybackQueue(new MainChartListViewModel()),
            new SettingsPlaybackSettingsStore(() => testSettings),
            new FakePlaybackDialogService(),
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        int startingCount = 0;
        int startedCount = 0;
        panel.PlaybackStarting += (_, _) => startingCount++;
        panel.PlaybackStarted += (_, _) => startedCount++;

        player.MusicDuration = TimeSpan.FromSeconds(20);
        player.Raise(nameof(IBMSPlayer.MusicDuration));
        long generation = panel.BeginPlayback(ChartTestValues.Empty(), 0);
        panel.StopPlayback().GetAwaiter().GetResult();

        Assert.AreEqual(TimeSpan.FromSeconds(10), panel.CurrentlyPlayingMusicDuration);
        Assert.AreEqual(0, startingCount);
        Assert.AreEqual(0, startedCount);
        // 内訳はMusicDurationの通知、再生開始イベント、停止でplayerを閉じた後の表示値の再取得です。
        Assert.AreEqual(3, dispatcher.PendingCount);

        dispatcher.RunAll();

        Assert.AreEqual(TimeSpan.FromSeconds(20), panel.CurrentlyPlayingMusicDuration);
        Assert.AreEqual(0, startingCount);
        Assert.AreEqual(0, startedCount);
        panel.NotifyPlaybackStarted(generation);
        dispatcher.RunAll();
        Assert.AreEqual(0, startedCount);
    }

    /// <summary>Close後の統計再読込みをUI受信まで待ち、旧playerの未受信更新が交換済みplayerの表示値を上書きしないことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_CloseRefreshUsesUiBoundaryAndIgnoresReplacedPlayer()
    {
        var first = new FakeBmsPlayer { MusicDuration = TimeSpan.FromSeconds(10) };
        var dispatcher = new QueuedPlaybackUiDispatcher();
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        (PlaybackPanelViewModel panel, _) = CreatePanelWithCharts(workspace, first, 1, dispatcher: dispatcher);

        first.MusicDuration = TimeSpan.FromSeconds(20);
        panel.StopPlayback().GetAwaiter().GetResult();
        Assert.AreEqual(TimeSpan.FromSeconds(10), panel.CurrentlyPlayingMusicDuration);
        dispatcher.RunAll();
        Assert.AreEqual(TimeSpan.FromSeconds(20), panel.CurrentlyPlayingMusicDuration);

        first.MusicDuration = TimeSpan.FromSeconds(30);
        panel.StopPlayback().GetAwaiter().GetResult();
        var replacement = new FakeBmsPlayer { MusicDuration = TimeSpan.FromSeconds(40) };
        ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() => replacement);
        var displayed = new List<TimeSpan>();
        panel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaybackPanelViewModel.CurrentlyPlayingMusicDuration)) { displayed.Add(panel.CurrentlyPlayingMusicDuration); }
        };
        Task replacementTask = panel.StartAtIndex(0);
        // 旧playerの未受信更新を残したまま採用を終え、採用後の反映と合わせて配送します。
        await TestUiDispatcherHost.AwaitNotificationAsync(dispatcher.WaitForPendingActionsAsync(2), replacementTask, "replaced-player-refresh");
        Assert.AreEqual(0, displayed.Count);
        while (!replacementTask.IsCompleted)
        {
            dispatcher.RunAll();
            await Task.WhenAny(dispatcher.WaitForPendingActionsAsync(1), replacementTask);
        }
        await replacementTask;
        dispatcher.RunAll();

        Assert.IsFalse(displayed.Contains(TimeSpan.FromSeconds(30)), "交換した旧playerの未受信更新は一度も表示しません。");
        Assert.AreEqual(TimeSpan.FromSeconds(40), panel.CurrentlyPlayingMusicDuration);
    }

    /// <summary>player Close中にも別Taskからsession開始を完了でき、外部呼出しをsession guardの内側で待つdeadlockを起こさないことを確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_StopDoesNotHoldSessionGuardAcrossPlayerClose()
    {
        var player = new FakeBmsPlayer();
        PlaybackPanelViewModel panel = CreatePanel(testSettings, player);
        ChartFile replacementSession = ChartTestValues.Empty();
        Task? sessionProbe = null;
        player.BeforeClose = () =>
        {
            sessionProbe = ConcurrencyProbe.StartDedicated(() => panel.BeginPlayback(replacementSession, 7));
            ConcurrencyProbe.AssertCompletesWhileHeld(sessionProbe, "player Close中のsession開始");
        };

        panel.BeginPlayback(ChartTestValues.Empty(), 3);
        panel.StopPlayback().GetAwaiter().GetResult();

        Assert.IsNotNull(sessionProbe);
        sessionProbe.GetAwaiter().GetResult();
        Assert.AreSame(replacementSession, panel.NowPlayingChart);
    }

    /// <summary>進行中のplayer開始を停止が追い越さず、開始呼出し終端後にCloseして現在曲を解除する順序を確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_StopSerializesWithInFlightPlayerStartAndClosesItAfterward()
    {
        var player = new FakeBmsPlayer();
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        (PlaybackPanelViewModel panel, string[] paths) = CreatePanelWithCharts(workspace, player, 1);
        var startEntered = new ManualResetEventSlim();
        var releaseStart = new ManualResetEventSlim();
        player.BeforePlayStart = () =>
        {
            startEntered.Set();
            releaseStart.Wait();
        };

        var start = Task.Run(() => panel.StartAtIndex(0));
        startEntered.Wait();
        var stop = Task.Run(() => panel.StopPlayback());
        Assert.IsFalse(stop.Wait(TimeSpan.FromMilliseconds(100)));

        releaseStart.Set();
        stop.Wait();
        start.Wait();
        CollectionAssert.AreEqual(
            new[] { "PlayStart:" + paths[0], "Close" },
            player.Commands.ToArray());
        Assert.IsNull(panel.NowPlayingChart);
    }

    /// <summary>player交換で旧playerを閉じ購読を解除し、旧統計通知を無視することを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_ReplacementClosesOldPlayerAndDetachesEvents()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var first = new FakeBmsPlayer { MusicDuration = TimeSpan.FromSeconds(10) };
        var second = new FakeBmsPlayer { MusicDuration = TimeSpan.FromSeconds(20) };
        (PlaybackPanelViewModel panel, _) = CreatePanelWithCharts(workspace, first, 1);
        ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() => second);

        await panel.StartAtIndex(0);

        Assert.AreEqual(1, first.CloseProcessCount);
        Assert.AreEqual(second.MusicDuration, panel.CurrentlyPlayingMusicDuration);

        first.MusicDuration = TimeSpan.FromSeconds(99);
        first.Raise(nameof(IBMSPlayer.MusicDuration));
        Assert.AreEqual(second.MusicDuration, panel.CurrentlyPlayingMusicDuration);

        int closed = second.CloseProcessCount;
        await panel.StopPlayback();
        Assert.AreEqual(closed + 1, second.CloseProcessCount);
    }

    /// <summary>設定適用portの次回方式は明示開始まで現在のplayerを維持し、機器テストportの停止は交換後playerを閉じることを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_SettingsRuntimePortSeparatesReplacementAndAudioTestStop()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var first = new FakeBmsPlayer();
        var replacement = new FakeBmsPlayer();
        (PlaybackPanelViewModel panel, _) = CreatePanelWithCharts(workspace, first, 1);
        var settingsRuntime = (ISettingsDialogPlaybackRuntimePort)panel;

        settingsRuntime.UsePlayerForNextPlayback(() => replacement);
        Assert.AreEqual(0, first.CloseProcessCount);
        await panel.StartAtIndex(0);
        Assert.AreEqual(1, first.CloseProcessCount);

        int closed = replacement.CloseProcessCount;
        await ((IAudioDeviceTestPlaybackPort)panel).StopPlayback();

        Assert.AreEqual(closed + 1, replacement.CloseProcessCount);
        Assert.IsNull(panel.NowPlayingChart);
        settingsRuntime.NotifySettingsChanged();
    }

    /// <summary>現在曲のsessionだけが終了で次曲へ進み、旧世代および停止後の終了callbackでは現在状態を変更しないことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_OwnsSessionStateAndIgnoresStaleExitCallbacks()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var player = new FakeBmsPlayer();
        (PlaybackPanelViewModel panel, string[] paths) = CreatePanelWithCharts(workspace, player, 3);
        int startingCount = 0;
        int startedCount = 0;
        panel.PlaybackStarting += (_, _) => startingCount++;
        panel.PlaybackStarted += (_, _) => startedCount++;

        await panel.StartAtIndex(0);
        Action<object, EventArgs> firstExit = player.ExitHandler!;
        Assert.AreEqual(paths[0], panel.NowPlayingChart?.Path);
        Assert.IsTrue(panel.IsPlaying);
        Assert.AreEqual(1, startingCount);
        Assert.AreEqual(1, startedCount);

        await panel.StartAtIndex(1);
        Action<object, EventArgs> secondExit = player.ExitHandler!;
        firstExit(player, EventArgs.Empty);
        Assert.AreEqual(2, player.Starts.Count);

        secondExit(player, EventArgs.Empty);
        Action<object, EventArgs> thirdExit = player.ExitHandler!;
        CollectionAssert.AreEqual(paths, player.Starts.ToArray());

        await panel.StopPlayback();
        int closed = player.CloseProcessCount;
        thirdExit(player, EventArgs.Empty);
        CollectionAssert.AreEqual(paths, player.Starts.ToArray());
        Assert.IsNull(panel.NowPlayingChart);
        Assert.AreEqual(closed, player.CloseProcessCount);
    }

    /// <summary>同じ曲への開始操作でpauseと再開を切り替え、再生中・停止中のbindingへ状態通知を揃えて公開することを確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_TogglePausePublishesPlayingAndPausedStates()
    {
        var player = new FakeBmsPlayer();
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        (PlaybackPanelViewModel panel, _) = CreatePanelWithCharts(workspace, player, 1);
        var changed = new List<string>();
        panel.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);
        panel.StartAtIndex(0).GetAwaiter().GetResult();

        Assert.IsTrue(panel.IsPlaying);
        Assert.IsFalse(panel.IsPaused);
        changed.Clear();

        panel.Start(forceNewPlay: false).GetAwaiter().GetResult();

        Assert.IsFalse(panel.IsPlaying);
        Assert.IsTrue(panel.IsPaused);
        CollectionAssert.IsSubsetOf(
            new[] { nameof(panel.IsPlaying), nameof(panel.IsPaused) },
            changed);
        changed.Clear();

        panel.Start(forceNewPlay: false).GetAwaiter().GetResult();

        Assert.IsTrue(panel.IsPlaying);
        Assert.IsFalse(panel.IsPaused);
        Assert.AreEqual(2, player.Commands.Count(command => command == "Pause"));
        CollectionAssert.IsSubsetOf(
            new[] { nameof(panel.IsPlaying), nameof(panel.IsPaused) },
            changed);
    }

    /// <summary>BMS・bmsonの共通キューで譜面の種類と、大文字・小文字を区別しないパスで再生対象を照合します。元の成績と検索状態を保ち、終了通知では一曲だけ進めます。</summary>
    [TestMethod]
    public async Task PlaybackPanelChartQueueKeepsIdentityStatusAndSingleAdvance()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int unexpectedNotificationCount = 0;
        string[] paths = [workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")];
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Ready = ready.Task };
        var chartList = new MainChartListViewModel { SelectedIndex = 0 };
        var settings = new InMemoryPlaybackSettingsStore();
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(chartList),
            settings, new FakePlaybackDialogService(), _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        chartList.RowProjection.SetPlaybackStatusProvider(panel.GetPlaybackStatus);
        ChartFile first = (ChartTestValues.Empty() with { Path = paths[0] });
        first = ChartFileProjection.WithScore(first, ChartScoreSnapshot.FromBmsScore(new BMSScore { perfect = 100, great = 12, totalnotes = 200 }, first.Path));
        var entry = PackageChartEntry.FromChart((first));
        entry.SetSearchingStatus(isSearching: true);
        var firstRow = LibraryChartRow.FromChartFile(first);
        chartList.RowProjection.ConfigureLibraryRow(null, firstRow);
        LibraryChartRow searchingRow = chartList.RowProjection.CreatePackageRow(null, entry);
        ChartFile bmson = ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = paths[1], RawTitle = "Bmson", Subtitle = "[Another]", RawArtist = "Author" };
        LibraryChartRow bmsonRow = chartList.RowProjection.CreateLibraryRow(null, (bmson));
        ChartFile last = (ChartTestValues.Empty() with { Path = paths[2] });
        chartList.Rows = new List<object> { firstRow, bmsonRow, last };
        Task start = panel.StartAtIndex(0);
        try
        {
            await player.StartObserved.Task;
            Assert.AreEqual(ChartFileStatus.LOADING, firstRow.status & ChartFileStatus.PLAYALL);
            Assert.AreEqual(ChartFileStatus.NONE, first.Status);
            Assert.AreEqual(ChartFileStatus.NONE, firstRow.Chart.Status);
            Assert.AreEqual(ChartFileStatus.LOADING | ChartFileStatus.SEARCHING, searchingRow.status);
            ready.SetResult();
            await start;
            Assert.AreEqual(ChartFileStatus.PLAY, firstRow.status);
            Assert.AreEqual(ChartFileStatus.PLAY | ChartFileStatus.SEARCHING, searchingRow.status);
            Assert.AreEqual(ChartFileStatus.NONE, bmsonRow.status & ChartFileStatus.PLAYALL, "先読み候補に状態を付けません。");
            LibraryChartRow alias = chartList.RowProjection.CreateLibraryRow(null,
                ((ChartTestValues.Empty() with { Path = paths[0].ToUpperInvariant() })));
            Assert.AreEqual(ChartFileStatus.PLAY, alias.status & ChartFileStatus.PLAYALL);
            Assert.AreEqual(ChartFileStatus.NONE, panel.GetPlaybackStatus((ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = paths[0] })));
            Assert.AreEqual(ChartFileStatus.NONE, panel.GetPlaybackStatus((last)));
            panel.TogglePause();
            Assert.AreEqual(ChartFileStatus.PAUSE, firstRow.status & ChartFileStatus.PLAYALL);
            Assert.AreEqual(ChartFileStatus.PAUSE, alias.status & ChartFileStatus.PLAYALL);
            panel.TogglePause();
            panel.FastForwardStart();
            Assert.AreEqual(ChartFileStatus.PLAY | ChartFileStatus.FORWARD, firstRow.status & ChartFileStatus.PLAYALL);
            panel.FastForwardEnd();
            panel.FastBackwardStart();
            Assert.AreEqual(ChartFileStatus.PLAY | ChartFileStatus.BACKWARD, firstRow.status & ChartFileStatus.PLAYALL);
            panel.FastBackwardEnd();
            Assert.AreEqual(ChartFileStatus.PLAY, firstRow.status & ChartFileStatus.PLAYALL);
            Action<object, EventArgs> firstExit = player.ExitHandler ?? throw new AssertFailedException("終了通知がありません。");
            var nextStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler nextStartedHandler = (_, _) =>
            {
                if (panel.NowPlayingChart?.Path == paths[1])
                {
                    nextStarted.TrySetResult();
                }
            };
            panel.PlaybackStarted += nextStartedHandler;
            try
            {
                firstExit(player, EventArgs.Empty);
                await nextStarted.Task;
            }
            finally { panel.PlaybackStarted -= nextStartedHandler; }
            firstExit(player, EventArgs.Empty);
            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(ChartFileKind.Bmson, panel.NowPlayingChart.Kind);
            Assert.AreEqual("Bmson", panel.PlayerHeaderTitle);
            Assert.AreEqual("[Another]", panel.PlayerHeaderSubtitle);
            Assert.AreEqual(ChartFileStatus.PLAY, bmsonRow.status & ChartFileStatus.PLAYALL);
            Assert.AreEqual(ChartFileStatus.NONE, alias.status & ChartFileStatus.PLAYALL);
            Assert.AreEqual(ChartFileStatus.NONE, firstRow.status);
            Assert.AreEqual(ChartFileStatus.SEARCHING, searchingRow.status);
            panel.TogglePause();
            Assert.AreEqual(ChartFileStatus.PAUSE, bmsonRow.status & ChartFileStatus.PLAYALL);
            panel.TogglePause();
            await panel.Next();
            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(paths[2], panel.NowPlayingChart.Path);
            Assert.AreEqual(ChartFileStatus.NONE, bmsonRow.status & ChartFileStatus.PLAYALL);
            CollectionAssert.AreEqual(paths, player.Starts.ToArray());
            await panel.StopPlayback();
            Assert.AreEqual(ChartFileStatus.NONE, panel.GetPlaybackStatus((last)));
            Assert.AreEqual(212, firstRow.score);
            Assert.AreEqual(212, searchingRow.score);
            Assert.AreEqual(ChartFileStatus.NONE, first.Status);
        }
        finally
        {
            ready.TrySetResult();
            await start;
            panel.BeginShutdown();
            await panel.CloseForShutdown();
            foreach (string path in paths)
            {
                File.Delete(path);
            }
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>次回方式がbmson非対応なら、明示行を副作用前に拒否して現在曲・選択・header・状態を保ちます。</summary>
    [TestMethod]
    public async Task PlaybackPanelDoesNotSendBmsonToAnExternalPlayerWithoutThatCapability()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = [workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")];
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Completion = completion.Task };
        var starter = new RecordingExternalProgramStarter();
        string executable = workspace.GetPath("mBMplay.exe");
        File.WriteAllBytes(executable, []);
        ChartFile current = ChartTestValues.Empty() with { Path = paths[0], RawTitle = "現在曲" };
        var row = LibraryChartRow.FromChartFile(ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = paths[1], RawTitle = "拒否対象" });
        var list = new MainChartListViewModel { Rows = new List<object> { current, row }, SelectedIndex = 0 };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(list),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => Assert.Fail("再生失敗"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold,
            externalProgramLaunchGateway: starter.Gateway);
        try
        {
            await panel.StartAtIndex(0);
            ((ISettingsDialogPlaybackRuntimePort)panel).UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, executable, "{filePath}", mbmplayPlaysBmson: false));
            panel.TogglePause();
            string[] commands = player.Commands.ToArray();
            await panel.HandleTableRowActivation(1, row);
            await panel.ExecuteTableRowActivation(1, row);
            Assert.AreSame(current, panel.NowPlayingChart);
            Assert.AreEqual(0, list.SelectedIndex);
            Assert.AreEqual("現在曲", panel.PlayerHeaderTitle);
            Assert.IsTrue(panel.IsPaused, "形式拒否は一時停止の状態を変えません。");
            Assert.AreEqual(0, starter.Starts.Length);
            CollectionAssert.AreEqual(commands, player.Commands.ToArray());
        }
        finally
        {
            completion.TrySetResult();
            panel.BeginShutdown();
            await panel.CloseForShutdown();
            foreach (string path in paths) { File.Delete(path); }
        }
    }

    /// <summary>現在曲の終了で次曲と一覧選択を一回進め、旧終了callbackの再送ではさらに送りを行わないことを確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_PlayerExitAdvancesExactlyOnceToTheNextChart()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = workspace.GetPath("firstPath.tmp");
        File.WriteAllBytes(firstPath, []);
        string secondPath = workspace.GetPath("secondPath.tmp");
        File.WriteAllBytes(secondPath, []);
        bool originalRepeat = testSettings.RepeatPlayMode;
        bool originalFolderSkip = testSettings.FolderSkipPlayMode;
        bool originalSingle = testSettings.SinglePlayMode;
        var player = new FakeBmsPlayer();
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { (ChartTestValues.Empty() with { Path = firstPath }), (ChartTestValues.Empty() with { Path = secondPath }) },
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            new FakePlaybackDialogService(),
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            testSettings.RepeatPlayMode = false;
            testSettings.FolderSkipPlayMode = false;
            testSettings.SinglePlayMode = false;
            panel.Start().GetAwaiter().GetResult();
            Action<object, EventArgs> firstExit = player.ExitHandler!;

            firstExit(player, EventArgs.Empty);

            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(secondPath, panel.NowPlayingChart.Path);
            Assert.AreEqual(1, chartList.SelectedIndex);
            Assert.IsFalse(chartList.Rows.Cast<ChartFile>().ElementAt(0).Status.HasFlag(ChartFileStatus.PLAYALL));
            Assert.IsTrue(panel.IsPlaying);
            CollectionAssert.AreEqual(
                new[] { "PlayStart:" + firstPath, "PlayStart:" + secondPath },
                player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).ToArray());

            firstExit(player, EventArgs.Empty);
            Assert.AreEqual(2, player.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
        }
        finally
        {
            testSettings.RepeatPlayMode = originalRepeat;
            testSettings.FolderSkipPlayMode = originalFolderSkip;
            testSettings.SinglePlayMode = originalSingle;
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }

    /// <summary>停止、置換を伴う開始、player終了のそれぞれで失効した開始の終了callbackを引き渡さないことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_StopReplaceAndCloseInvalidateRunningSessions()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var firstPlayer = new FakeBmsPlayer();
        var replacementPlayer = new FakeBmsPlayer();
        (PlaybackPanelViewModel panel, string[] paths) = CreatePanelWithCharts(workspace, firstPlayer, 3);

        await panel.StartAtIndex(0);
        Action<object, EventArgs> stoppedExit = firstPlayer.ExitHandler!;
        await panel.StopPlayback();
        stoppedExit(firstPlayer, EventArgs.Empty);
        Assert.AreEqual(1, firstPlayer.Starts.Count);

        await panel.StartAtIndex(0);
        Action<object, EventArgs> replacedExit = firstPlayer.ExitHandler!;
        ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() => replacementPlayer);
        await panel.StartAtIndex(1);
        replacedExit(firstPlayer, EventArgs.Empty);
        CollectionAssert.AreEqual(new[] { paths[1] }, replacementPlayer.Starts.ToArray());

        Action<object, EventArgs> closedExit = replacementPlayer.ExitHandler!;
        int closed = replacementPlayer.CloseProcessCount;
        panel.BeginShutdown();
        await panel.CloseForShutdown();
        closedExit(replacementPlayer, EventArgs.Empty);

        CollectionAssert.AreEqual(new[] { paths[1] }, replacementPlayer.Starts.ToArray());
        Assert.AreEqual(closed + 1, replacementPlayer.CloseProcessCount);
    }

    /// <summary>正常曲の再生中でも、明示Startのリピート対象一万件がすべて利用不能なら有限探索で停止し、現在曲を解除します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_StopsAfterAllRepeatCandidatesAreUnavailable()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 1);
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { ChartTestValues.Empty() with { Path = paths[0] } },
            SelectedIndex = 0
        };
        var player = new FakeBmsPlayer();
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new InMemoryPlaybackSettingsStore { RepeatPlay = true },
            new FakePlaybackDialogService(),
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            await panel.Start();
            Assert.IsTrue(panel.IsPlaying);
            chartList.Rows = Enumerable.Range(0, 10000).Select(_ => (object)ChartTestValues.Empty()).ToList();
            chartList.SelectedIndex = 0;

            await panel.Start();

            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsFalse(panel.IsPlaying);
            Assert.IsFalse(panel.IsPaused);
            CollectionAssert.AreEqual(new[] { "PlayStart:" + paths[0] }, player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).ToArray());
        }
        finally
        {
            try { await panel.CloseForShutdown(); }
            finally { File.Delete(paths[0]); }
        }
    }

    /// <summary>入力不良が4096件続いても再帰的送りで落ちず、各対象を一回試行・通知して停止することを確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_StopsAfterManyInvalidChartsWithoutRecursiveAdvance()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chartPath.tmp");
        File.WriteAllBytes(chartPath, []);
        bool originalRepeat = testSettings.RepeatPlayMode;
        bool originalFolderSkip = testSettings.FolderSkipPlayMode;
        var player = new FakeBmsPlayer { PlayStartException = new InvalidDataException("invalid chart") };
        var chartList = new MainChartListViewModel
        {
            Rows = Enumerable.Range(0, 4096).Select(_ => (object)(ChartTestValues.Empty() with { Path = chartPath })).ToList(),
            SelectedIndex = 0
        };
        int warningCount = 0;
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            new FakePlaybackDialogService(),
            _ => warningCount++,
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            testSettings.RepeatPlayMode = false;
            testSettings.FolderSkipPlayMode = false;

            panel.Start().GetAwaiter().GetResult();

            Assert.IsNull(panel.NowPlayingChart);
            Assert.AreEqual(4096, player.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
            Assert.AreEqual(4096, warningCount);
        }
        finally
        {
            testSettings.RepeatPlayMode = originalRepeat;
            testSettings.FolderSkipPlayMode = originalFolderSkip;
            File.Delete(chartPath);
        }
    }

    /// <summary>開始呼出しの同期失敗では先に現在曲を解除してから元例外を一回通知することを確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_NotifiesAndStopsAfterPlayerStartFailure()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chartPath.tmp");
        File.WriteAllBytes(chartPath, []);
        var failure = new InvalidOperationException("player start failed");
        var player = new FakeBmsPlayer { PlayStartException = failure };
        var dialogs = new FakePlaybackDialogService();
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { (ChartTestValues.Empty() with { Path = chartPath }) },
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            dialogs,
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        dialogs.BeforePlaybackFailureNotification = () =>
        {
            Assert.IsNull(panel.NowPlayingChart);
        };
        try
        {
            panel.Start().GetAwaiter().GetResult();

            Assert.AreSame(failure, dialogs.LastPlaybackFailure);
            Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
            Assert.IsNull(panel.NowPlayingChart);
        }
        finally
        {
            File.Delete(chartPath);
        }
    }

    /// <summary>開始のReadyが遅れて失敗した場合、元例外を通知して表示状態だけ解除し追加Closeを行わないことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_ObservesAsynchronousPlayerStartFailure()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chartPath.tmp");
        File.WriteAllBytes(chartPath, []);
        var failure = new InvalidOperationException("async player start failed");
        var completion = new TaskCompletionSource<object>();
        var player = new FakeBmsPlayer { Ready = completion.Task };
        var dialogs = new FakePlaybackDialogService();
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { (ChartTestValues.Empty() with { Path = chartPath }) },
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            dialogs,
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            Task start = panel.Start();

            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);

            Task failureNotification = dialogs.WaitForPlaybackFailureAsync();
            completion.SetException(failure);

            await start;
            await failureNotification;
            Assert.AreSame(failure, dialogs.LastPlaybackFailure);
            Assert.IsNull(panel.NowPlayingChart);
            Assert.AreEqual(0, player.CloseProcessCount);
        }
        finally
        {
            File.Delete(chartPath);
        }
    }

    /// <summary>非同期開始が失敗した場合、表示を停止へ戻しそのsessionの終了callbackを引き渡さないことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_DropsExitAfterAsynchronousStartFailure()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Ready = completion.Task };
        var dialogs = new FakePlaybackDialogService();
        (PlaybackPanelViewModel panel, _) = CreatePanelWithCharts(workspace, player, 2, dialogs);
        Task start = panel.StartAtIndex(0);
        Action<object, EventArgs> exit = player.ExitHandler!;

        completion.SetException(new InvalidOperationException("async player start failed before exit"));
        await start;
        Assert.IsNull(panel.NowPlayingChart);
        exit(player, EventArgs.Empty);

        Assert.AreEqual(1, player.Starts.Count);
        Assert.IsNull(panel.NowPlayingChart);
        Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
    }

    /// <summary>commandから開始した未完了Taskが取消された場合、現在曲解除の通知まで到達し故障ダイアログを出さないことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_StopsCurrentPlaybackWhenAsyncPlayerStartIsCanceled()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chartPath.tmp");
        File.WriteAllBytes(chartPath, []);
        var completion = new TaskCompletionSource<object>();
        var player = new FakeBmsPlayer { Ready = completion.Task };
        var dialogs = new FakePlaybackDialogService();
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { (ChartTestValues.Empty() with { Path = chartPath }) },
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            dialogs,
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            var stopped = new TaskCompletionSource<object?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            PropertyChangedEventHandler stoppedHandler = (_, args) =>
            {
                if (args.PropertyName == nameof(PlaybackPanelViewModel.NowPlayingChart)
                    && panel.NowPlayingChart == null)
                {
                    stopped.TrySetResult(null);
                }
            };
            panel.PropertyChanged += stoppedHandler;
            try
            {
                panel.StartCommand.Execute();
                completion.SetCanceled();

                await stopped.Task;
            }
            finally
            {
                panel.PropertyChanged -= stoppedHandler;
            }
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
            Assert.IsNull(panel.NowPlayingChart);
        }
        finally
        {
            File.Delete(chartPath);
        }
    }

    /// <summary>開始時点ですでに取消済みのTaskも停止として扱い、現在曲を残したり故障通知を出したりしないことを確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_TreatsAlreadyCanceledPlayerStartAsStoppedWithoutFailureDialog()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chartPath.tmp");
        File.WriteAllBytes(chartPath, []);
        var player = new FakeBmsPlayer
        {
            Ready = Task.FromCanceled<object>(new CancellationToken(canceled: true))
        };
        var dialogs = new FakePlaybackDialogService();
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { (ChartTestValues.Empty() with { Path = chartPath }) },
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            dialogs,
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            panel.Start().GetAwaiter().GetResult();

            Assert.IsNull(panel.NowPlayingChart);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
        }
        finally
        {
            File.Delete(chartPath);
        }
    }

    /// <summary>停止後の遅い開始失敗は新しい要求の表示を消さず、入力不良は通知しないことと、新要求の取消が表示を解除することを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_IgnoresLateStartFailureAfterNewGenerationBegins()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var firstCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer();
        var dialogs = new FakePlaybackDialogService();
        (PlaybackPanelViewModel panel, string[] paths) = CreatePanelWithCharts(workspace, player, 2, dialogs);
        player.BeginOperation = path =>
        {
            if (path == paths[1]) { secondStarted.TrySetResult(); }
            return new PlaybackStartOperation(path == paths[0] ? firstCompletion.Task : secondCompletion.Task, Task.CompletedTask);
        };

        Task firstStarted = player.WaitForCommandAsync("PlayStart:" + paths[0]);
        Task first = panel.StartAtIndex(0);
        await TestUiDispatcherHost.AwaitNotificationAsync(firstStarted, first, "first-start-before-stop");
        Task stop = panel.StopPlayback();
        Task second = panel.StartAtIndex(1);
        try
        {
            firstCompletion.SetException(new IOException("stale player start failed"));
            await TestUiDispatcherHost.AwaitNotificationAsync(secondStarted.Task, second, "second-start-after-stale-failure");
            await Task.WhenAll(first, stop);
            Assert.AreEqual(paths[1], panel.NowPlayingChart?.Path);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
            secondCompletion.SetCanceled();
            await second;
            Assert.IsNull(panel.NowPlayingChart);
        }
        finally
        {
            firstCompletion.TrySetResult();
            secondCompletion.TrySetResult();
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    /// <summary>非同期開始失敗を通知した後も同じplayerで明示再生を受け付け、余分なCloseや再通知なしで開始できることを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_RecoversAfterAsynchronousPlayerStartFailure()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chartPath.tmp");
        File.WriteAllBytes(chartPath, []);
        var completion = new TaskCompletionSource<object>();
        var player = new FakeBmsPlayer { Ready = completion.Task };
        var dialogs = new FakePlaybackDialogService();
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { (ChartTestValues.Empty() with { Path = chartPath }) },
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            dialogs,
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            Task start = panel.Start();
            Task failureNotification = dialogs.WaitForPlaybackFailureAsync();
            completion.SetException(new InvalidOperationException("recoverable player start failed"));
            await start;
            await failureNotification;

            player.Ready = Task.CompletedTask;
            panel.Start().GetAwaiter().GetResult();

            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(2, player.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
            Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
            Assert.AreEqual(0, player.CloseProcessCount);
        }
        finally
        {
            File.Delete(chartPath);
        }
    }

    /// <summary>直接開始の失敗通知自体が失敗しても処理を収束させ、次の再生や余分なCloseを始めないことを確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_DirectStartContainsNotificationFailureWithoutFollowingPlayback()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chartPath.tmp");
        File.WriteAllBytes(chartPath, []);
        var playerFailure = new InvalidOperationException("player start failed");
        var notificationFailure = new InvalidOperationException("notification failed");
        var player = new FakeBmsPlayer { PlayStartException = playerFailure };
        var dialogs = new FakePlaybackDialogService { PlaybackFailureException = notificationFailure };
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { (ChartTestValues.Empty() with { Path = chartPath }) },
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            dialogs,
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            panel.Start().GetAwaiter().GetResult();
            Assert.AreSame(playerFailure, dialogs.LastPlaybackFailure);
            Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
            Assert.IsNull(panel.NowPlayingChart);
            Assert.AreEqual(0, player.CloseProcessCount);
            Assert.AreEqual(
                1,
                player.Commands.Count(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
        }
        finally
        {
            File.Delete(chartPath);
        }
    }

    /// <summary>通知先がthrowする設定で停止commandを実行し、元のplayer停止失敗が通知先へ届くことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_CommandFailureUsesPlaybackNotification()
    {
        var operationFailure = new IOException("player stop failed");
        var notificationFailure = new InvalidOperationException("notification failed");
        var player = new FakeBmsPlayer
        {
            BeforeClose = () => throw operationFailure
        };
        var dialogs = new FakePlaybackDialogService
        {
            PlaybackFailureException = notificationFailure
        };
        PlaybackPanelViewModel panel = CreatePanel(testSettings, player, dialogs);
        Task failureNotification = dialogs.WaitForPlaybackFailureAsync();

        panel.StopCommand.Execute();

        await failureNotification;

        Assert.AreSame(operationFailure, dialogs.LastPlaybackFailure);
    }

    /// <summary>通知先がthrowする設定で非同期の開始処理を失敗させ、元のplayer開始失敗が通知先へ届くことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_ContainsAsynchronousNotificationFailure()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chartPath.tmp");
        File.WriteAllBytes(chartPath, []);
        var playerFailure = new InvalidOperationException("async player start failed");
        var notificationFailure = new InvalidOperationException("async notification failed");
        var completion = new TaskCompletionSource<object>();
        var player = new FakeBmsPlayer { Ready = completion.Task };
        var dialogs = new FakePlaybackDialogService { PlaybackFailureException = notificationFailure };
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { (ChartTestValues.Empty() with { Path = chartPath }) },
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            dialogs,
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            Task start = panel.Start();
            Task failureNotification = dialogs.WaitForPlaybackFailureAsync();
            completion.SetException(playerFailure);

            await start;
            await failureNotification;
            Assert.AreSame(playerFailure, dialogs.LastPlaybackFailure);
        }
        finally
        {
            File.Delete(chartPath);
        }
    }

    /// <summary>一時配置からの開始で非同期失敗と取消を順に起こし、表示を解除してもplayerを閉じず失敗だけ一回通知することを確認します。</summary>
    /// <remarks>一時配置の物理コピー・回収と開始への接続を通すため実ライブラリを接続し、playerの実行は局所probeで制御します。</remarks>
    [TestMethod]
    public async Task PlaybackPanel_TemporaryInstallAsyncStartFailureAndCancellationClearStateWithoutClosingPlayer()
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            bool originalLr2Database = testSettings.OperationModeLR2DB;
            string root = workspace.RootDirectory;
            string sourceDirectory = Path.Combine(root, "Source");
            string installDirectory = Path.Combine(root, "Install");
            string chartPath = Path.Combine(sourceDirectory, "chart.bms");
            string songDbPath = Path.Combine(root, "song.db");
            Directory.CreateDirectory(sourceDirectory);
            Directory.CreateDirectory(installDirectory);
            File.WriteAllText(chartPath, "#TITLE test");
            File.WriteAllBytes(songDbPath, []);
            var firstCompletion = new TaskCompletionSource<object>();
            var secondCompletion = new TaskCompletionSource<object>();
            var player = new FakeBmsPlayer { Ready = firstCompletion.Task };
            var dialogs = new FakePlaybackDialogService();
            try
            {
                testSettings.OperationModeLR2DB = true;
                PlaybackPanelViewModel panel = CreateTemporaryInstallPanel(testSettings,
                    chartPath,
                    installDirectory,
                    songDbPath,
                    player,
                    dialogs, uiScheduler: new TestUiScheduler(() => null));

                Task failedStart = panel.Start();
                Task failureNotification = dialogs.WaitForPlaybackFailureAsync();
                firstCompletion.SetException(new InvalidOperationException("temporary install start failed"));
                await failedStart;
                await failureNotification;

                player.Ready = secondCompletion.Task;
                var stopped = new TaskCompletionSource<object?>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                PropertyChangedEventHandler stoppedHandler = (_, args) =>
                {
                    if (args.PropertyName == nameof(PlaybackPanelViewModel.NowPlayingChart)
                        && panel.NowPlayingChart == null)
                    {
                        stopped.TrySetResult(null);
                    }
                };
                panel.PropertyChanged += stoppedHandler;
                try
                {
                    Task canceledStart = panel.Start();
                    secondCompletion.SetCanceled();
                    await canceledStart;
                    await stopped.Task;
                }
                finally
                {
                    panel.PropertyChanged -= stoppedHandler;
                }
                Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
                Assert.AreEqual(0, player.CloseProcessCount);
            }
            finally
            {
                testSettings.OperationModeLR2DB = originalLr2Database;
                if (Directory.Exists(root))
                {
                    DisposeWorkspace();
                }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>mBMplayのbmson再生設定を行起動と再生ボタンに適用します。任意の外部プレイヤーでは常にbmsonを開けます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExternalPlayback_ExplicitLaunchUsesOnlyRequestedChartAndExpandsArguments(bool mbmplayPlaysBmson)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string executable = workspace.GetPath("external player.exe");
        File.WriteAllBytes(executable, []);
        string[] paths = [.. new[] { "bms", "bme", "bml", "pms", "bmson", "txt", "bms" }
            .Select((extension, index) => workspace.GetPath($"song {index}.{extension}"))];
        foreach (string path in paths) { File.WriteAllBytes(path, []); }
        ChartFile[] charts = [.. paths.Select((path, index) => ChartTestValues.Empty() with
        {
            Kind = index == 4 ? ChartFileKind.Bmson : ChartFileKind.Bms,
            Path = path
        })];
        var list = new MainChartListViewModel { Rows = charts.Cast<object>().ToList() };
        var starter = new RecordingExternalProgramStarter();
        var player = new FakeBmsPlayer();
        var dialogs = new FakePlaybackDialogService();
        PlaybackPanelViewModel panel = CreateExternalPlaybackPanel(player, list, starter, dialogs);
        try
        {
            panel.UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, executable, "{filePath}", mbmplayPlaysBmson));
            for (int index = 0; index < 4; index++)
            {
                await panel.HandleTableRowActivation(index, charts[index]);
            }
            await panel.HandleTableRowActivation(4, charts[4]);
            list.SelectedIndex = 4;
            await panel.HandlePlayButton(null);
            list.SelectedIndex = 5;
            await panel.HandlePlayButton(null);
            string[] expectedMbmplayPaths = mbmplayPlaysBmson ? [.. paths[..4], paths[4], paths[4]] : paths[..4];
            CollectionAssert.AreEqual(expectedMbmplayPaths, starter.Starts.Select(info => info.ArgumentList.Single()).ToArray());

            panel.UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(PlaybackPlayerKind.Custom, executable,
                "--input=\"{filePath}\" \"two words\" \"\""));
            list.SelectedIndex = 4;
            await panel.HandlePlayButton(null);
            await panel.HandlePlayButton(null);
            Assert.AreEqual(expectedMbmplayPaths.Length + 2, starter.Starts.Length);
            foreach (ProcessStartInfo? request in starter.Starts.Skip(expectedMbmplayPaths.Length))
            {
                Assert.AreEqual(executable, request.FileName);
                Assert.AreEqual(workspace.RootDirectory, request.WorkingDirectory);
                Assert.IsFalse(request.UseShellExecute);
                CollectionAssert.AreEqual(new[] { "--input=" + paths[4], "two words", string.Empty }, request.ArgumentList.ToArray());
            }

            Func<Task> accepted = panel.AcceptStartPlayback(forceNewPlay: false);
            list.Rows = charts.Where(chart => chart != charts[4]).Cast<object>().ToList();
            await accepted();
            Assert.AreEqual(expectedMbmplayPaths.Length + 2, starter.Starts.Length);
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsFalse(panel.IsPlaying);
            Assert.AreEqual(TimeSpan.Zero, panel.CurrentlyPlayingDuration);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
            Assert.IsFalse(panel.CanStopPlayback);
            Assert.IsFalse(panel.CanNavigatePlayback);
            Assert.IsFalse(panel.CanControlPlaybackSession);
        }
        finally
        {
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    /// <summary>mBMplayの前後送りは現在選択、フォルダ送り、端のrepeatを使い、明示停止は譜面なしで -t だけを送ります。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExternalPlayback_MbmplayNavigationAndExplicitStopUseSeparateArguments(bool mbmplayPlaysBmson)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string executable = workspace.GetPath("mBMplay.exe");
        File.WriteAllBytes(executable, []);
        string install = workspace.GetPath("install");
        Directory.CreateDirectory(install);
        string[] paths = [.. new[] { "a/first.bms", "b/second.bme", "b/same.pms", "c/pending.bmson", "d/optional.bmson", "e/last.bml" }
            .Select(path => workspace.GetPath(path))];
        foreach (string path in paths)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }
        var list = new MainChartListViewModel
        {
            Rows = paths.Select((path, index) => (object)(ChartTestValues.Empty() with
            {
                Path = path,
                Kind = index is 3 or 4 ? ChartFileKind.Bmson : ChartFileKind.Bms,
                InstallDestination = index == 3 ? install : null
            })).ToList()
        };
        var modes = new InMemoryPlaybackSettingsStore { FolderSkipPlay = true };
        var starter = new RecordingExternalProgramStarter();
        var dialogs = new FakePlaybackDialogService();
        PlaybackPanelViewModel panel = CreateExternalPlaybackPanel(new FakeBmsPlayer(), list, starter, dialogs, modes);
        try
        {
            panel.UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, executable, "--preview {filePath}", mbmplayPlaysBmson));
            list.SelectedIndex = -1;
            await panel.Next();
            await panel.Previous();
            Assert.AreEqual(0, starter.Starts.Length);
            list.SelectedIndex = 1;
            await panel.Next();
            int forwardIndex = mbmplayPlaysBmson ? 4 : 5;
            Assert.AreEqual(forwardIndex, list.SelectedIndex);
            list.SelectedIndex = 5;
            await panel.Previous();
            int backwardIndex = mbmplayPlaysBmson ? 4 : 2;
            Assert.AreEqual(backwardIndex, list.SelectedIndex);
            list.SelectedIndex = 5;
            await panel.Next();
            Assert.AreEqual(2, starter.Starts.Length);
            modes.RepeatPlay = true;
            await panel.Next();
            Assert.AreEqual(0, list.SelectedIndex);
            await panel.Previous();
            Assert.AreEqual(5, list.SelectedIndex);
            list.SelectedIndex = -1;
            await panel.HandleStopButton();
            await panel.StopPlayback();
            CollectionAssert.AreEqual(new[] { "--preview", paths[forwardIndex] }, starter.Starts[0].ArgumentList.ToArray());
            CollectionAssert.AreEqual(new[] { "--preview", paths[backwardIndex] }, starter.Starts[1].ArgumentList.ToArray());
            CollectionAssert.AreEqual(new[] { "--preview", paths[0] }, starter.Starts[2].ArgumentList.ToArray());
            CollectionAssert.AreEqual(new[] { "--preview", paths[5] }, starter.Starts[3].ArgumentList.ToArray());
            CollectionAssert.AreEqual(new[] { "-t" }, starter.Starts[4].ArgumentList.ToArray());
            Assert.IsTrue(starter.Starts.All(request => request.FileName == executable));
            Assert.AreEqual(5, starter.Starts.Length);
            Assert.AreEqual(0, dialogs.TemporaryPlaybackRequiresInternalPlayerCount);
        }
        finally
        {
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
        Assert.AreEqual(5, starter.Starts.Length, "終了処理はmBMplayへ -t を送らない。");
    }

    /// <summary>追加二方式では仮配置必須の行を通知一件で拒否し、別行を開きません。配置先が不在の保留譜面は元パスを開きます。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task ExternalPlayback_ExplicitTemporaryChartRejectsWithoutCopyOrAlternateStart(bool mbmplay, bool playBmson)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string executable = workspace.GetPath("external.exe");
        string path = workspace.GetPath(playBmson ? "pending.bmson" : "pending.bms");
        string nextPath = workspace.GetPath("next.bms");
        string destination = workspace.GetPath("install");
        Directory.CreateDirectory(destination);
        foreach (string file in new[] { executable, path, nextPath }) { File.WriteAllBytes(file, []); }
        ChartFile pending = ChartTestValues.Empty() with { Path = path, Kind = playBmson ? ChartFileKind.Bmson : ChartFileKind.Bms, InstallDestination = destination };
        ChartFile next = ChartTestValues.Empty() with { Path = nextPath };
        var list = new MainChartListViewModel { Rows = new List<object> { pending, next }, SelectedIndex = 0 };
        var starter = new RecordingExternalProgramStarter();
        var dialogs = new FakePlaybackDialogService();
        PlaybackPanelViewModel panel = CreateExternalPlaybackPanel(new FakeBmsPlayer(), list, starter, dialogs);
        try
        {
            panel.UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(
                mbmplay ? PlaybackPlayerKind.Mbmplay : PlaybackPlayerKind.Custom, executable, "{filePath}", playBmson));
            await panel.HandleTableRowActivation(0, pending);
            Assert.AreEqual(1, dialogs.TemporaryPlaybackRequiresInternalPlayerCount);
            await panel.HandlePlayButton(null);
            Assert.AreEqual(2, dialogs.TemporaryPlaybackRequiresInternalPlayerCount);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
            Assert.AreEqual(0, starter.Starts.Length);
            Assert.AreEqual(0, list.SelectedIndex);
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsTrue(File.Exists(path));
            CollectionAssert.AreEqual(Array.Empty<string>(), Directory.GetFileSystemEntries(destination));
            list.Rows = new List<object> { pending with { InstallDestination = workspace.GetPath("missing") }, next };
            list.SelectedIndex = 0;
            await panel.HandlePlayButton(null);
            Assert.AreEqual(path, starter.Starts.Single().ArgumentList.Single());
        }
        finally
        {
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    /// <summary>旧曲の一時停止と再開は旧playerを使い、自然終了で別窓を開きません。別譜面の明示起動は旧曲を先に閉じ、起動に失敗したら一回だけ通知します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ExternalPlayback_SavedSelectionKeepsCurrentPlayerAndDoesNotLaunchOnNaturalExit(bool endsNaturally)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string executable = workspace.GetPath("external.exe");
        string first = workspace.GetPath("first.bms");
        string second = workspace.GetPath("second.bms");
        foreach (string path in new[] { first, second, executable }) { File.WriteAllBytes(path, []); }
        var list = new MainChartListViewModel
        {
            Rows = new List<object> { ChartTestValues.Empty() with { Path = first }, ChartTestValues.Empty() with { Path = second } }
        };
        var starter = new RecordingExternalProgramStarter { Failure = new InvalidOperationException("start failed") };
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Completion = completion.Task };
        var dialogs = new FakePlaybackDialogService();
        PlaybackPanelViewModel panel = CreateExternalPlaybackPanel(player, list, starter, dialogs);
        try
        {
            var receipt = new PlaybackInputReceipt();
            await panel.HandleTableRowActivation(0, list.Rows[0], receipt: receipt);
            PlaybackStartReceipt initial = receipt.Start ?? throw new AssertFailedException("開始の記録がありません。");
            ChartFile active = panel.NowPlayingChart ?? throw new AssertFailedException("現在曲がありません。");
            panel.UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(PlaybackPlayerKind.Custom, executable, "{filePath}"));
            Assert.IsTrue(panel.CanControlPlaybackSession);
            Assert.IsTrue(panel.CanStopPlayback);
            Assert.IsFalse(panel.CanNavigatePlayback);
            Assert.IsFalse(panel.CanConfigureAutomaticPlayback);
            await panel.HandlePlayButton(null);
            Assert.IsTrue(panel.IsPaused);
            await panel.HandlePlayButton(null);
            Assert.IsTrue(panel.IsPlaying);
            Assert.AreEqual(0, starter.Starts.Length);

            if (endsNaturally)
            {
                await panel.AcceptNextPlayback(player, (initial.Generation, player, active))();
                Assert.IsNull(panel.NowPlayingChart);
                Assert.AreEqual(0, starter.Starts.Length);
                await panel.HandlePlayButton(null);
            }
            else
            {
                player.BeforeClose = () => Assert.AreEqual(0, starter.Starts.Length);
                await panel.HandleTableRowActivation(1, list.Rows[1]);
                player.BeforeClose = null;
            }

            Assert.AreEqual(1, player.CloseProcessCount);
            Assert.AreEqual(endsNaturally ? first : second, starter.Starts.Single().ArgumentList.Single());
            Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
            Assert.AreSame(starter.Failure, dialogs.LastPlaybackFailure?.InnerException);
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsFalse(panel.CanStopPlayback);
            Assert.IsFalse(panel.CanControlPlaybackSession);
        }
        finally
        {
            player.BeforeClose = null;
            completion.TrySetResult();
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    /// <summary>停止で現在曲を消した後に別窓起動を受け付けても、操作の排他を取得済みの旧Closeの終端までOSを呼びません。</summary>
    [TestMethod]
    public async Task ExternalPlayback_WaitsForStartedStopBeforeOpeningDifferentChart()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string executable = workspace.GetPath("external.exe");
        string first = workspace.GetPath("first.bms");
        string second = workspace.GetPath("second.bms");
        foreach (string path in new[] { first, second, executable }) { File.WriteAllBytes(path, []); }
        var list = new MainChartListViewModel
        {
            Rows = new List<object> { ChartTestValues.Empty() with { Path = first }, ChartTestValues.Empty() with { Path = second } }
        };
        var enteredClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer();
        var starter = new RecordingExternalProgramStarter();
        var dialogs = new FakePlaybackDialogService();
        PlaybackPanelViewModel panel = CreateExternalPlaybackPanel(player, list, starter, dialogs);
        Task stop = Task.CompletedTask;
        Task start = Task.CompletedTask;
        try
        {
            await panel.StartAtIndex(0);
            Assert.IsTrue(panel.IsPlaying);
            panel.UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, executable, "{filePath}"));
            player.CloseCompletion = () =>
            {
                enteredClose.TrySetResult();
                return releaseClose.Task;
            };

            stop = panel.HandleStopButton();
            await TestUiDispatcherHost.AwaitNotificationAsync(enteredClose.Task, stop, "old playback stop before external launch");
            Assert.IsNull(panel.NowPlayingChart);
            start = panel.ExecuteTableRowActivation(1, list.Rows[1]);
            Assert.IsFalse(start.IsCompleted, "旧Closeの終端まで別窓起動の要求を完了しません。");
            Assert.AreEqual(0, starter.Starts.Length);

            releaseClose.TrySetResult();
            await Task.WhenAll(stop, start);
            Assert.AreEqual(1, player.CloseProcessCount);
            Assert.AreEqual(second, starter.Starts.Single().ArgumentList.Single());
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
        }
        finally
        {
            releaseClose.TrySetResult();
            try { await Task.WhenAll(stop, start); }
            finally
            {
                player.CloseCompletion = null;
                panel.BeginShutdown();
                await panel.CloseForShutdown();
            }
        }
    }

    /// <summary>対応譜面の実ファイルがない明示起動は一件だけ通知します。mBMplayの通常送りは欠落行を通過します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ExternalPlayback_MissingExplicitChartReportsOnceWithoutOpeningAnother(bool mbmplay)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string executable = workspace.GetPath("external.exe");
        string first = workspace.GetPath("first.bms");
        string missing = workspace.GetPath("missing.bms");
        string last = workspace.GetPath("last.bms");
        foreach (string path in new[] { executable, first, last }) { File.WriteAllBytes(path, []); }
        ChartFile unavailable = ChartTestValues.Empty() with { Path = missing };
        var list = new MainChartListViewModel
        {
            Rows = new List<object> { ChartTestValues.Empty() with { Path = first }, unavailable, ChartTestValues.Empty() with { Path = last } },
            SelectedIndex = 1
        };
        var starter = new RecordingExternalProgramStarter();
        var dialogs = new FakePlaybackDialogService();
        PlaybackPanelViewModel panel = CreateExternalPlaybackPanel(new FakeBmsPlayer(), list, starter, dialogs);
        try
        {
            panel.UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(
                mbmplay ? PlaybackPlayerKind.Mbmplay : PlaybackPlayerKind.Custom, executable, "{filePath}"));
            if (mbmplay) { await panel.HandleTableRowActivation(1, unavailable); }
            else { await panel.HandlePlayButton(null); }
            Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
            Assert.IsInstanceOfType<FileNotFoundException>(dialogs.LastPlaybackFailure);
            Assert.AreEqual(missing, ((FileNotFoundException)dialogs.LastPlaybackFailure).FileName);
            Assert.AreEqual(0, starter.Starts.Length);
            Assert.AreEqual(1, list.SelectedIndex);

            if (mbmplay)
            {
                list.SelectedIndex = 0;
                await panel.Next();
                Assert.AreEqual(last, starter.Starts.Single().ArgumentList.Single());
                Assert.AreEqual(2, list.SelectedIndex);
                Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
            }
        }
        finally
        {
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    private static PlaybackPanelViewModel CreateExternalPlaybackPanel(FakeBmsPlayer player, MainChartListViewModel list,
        RecordingExternalProgramStarter starter, FakePlaybackDialogService dialogs, InMemoryPlaybackSettingsStore? settings = null) =>
        new(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(list), settings ?? new(),
            dialogs, _ => Assert.Fail("Unexpected invalid chart."), new ChartFileOperationSynchronizer(), externalProgramLaunchGateway: starter.Gateway);

    private static ExternalPlaybackProgram CreateExternalPlaybackProgram(PlaybackPlayerKind kind, string executablePath, string arguments, bool mbmplayPlaysBmson = false)
    {
        Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse(arguments, out ExternalProgramArgumentTemplate template, out _));
        return new(kind, executablePath, template, mbmplayPlaysBmson);
    }

    /// <summary>行起動からの一時改名が共有禁止handleで失敗すると一回通知し、開始通知なしで停止して元入力と既存宛先を保全することを確認します。</summary>
    /// <remarks>一時配置の物理コピー・回収と開始への接続を通すため実ライブラリを接続し、playerの実行は局所probeで制御します。</remarks>
    [TestMethod]
    public async Task PlaybackPanel_TableRowActivationNotifiesTemporaryInstallMoveFailure()
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            bool originalLr2Database = testSettings.OperationModeLR2DB;
            string root = workspace.RootDirectory;
            string sourceDirectory = Path.Combine(root, "Source");
            string installDirectory = Path.Combine(root, "Install");
            string chartPath = Path.Combine(sourceDirectory, "chart.bms");
            string installedChartPath = Path.Combine(installDirectory, "chart.bms");
            string songDbPath = Path.Combine(root, "song.db");
            Directory.CreateDirectory(sourceDirectory);
            Directory.CreateDirectory(installDirectory);
            File.WriteAllText(chartPath, "#TITLE source");
            File.WriteAllText(installedChartPath, "#TITLE installed");
            File.WriteAllBytes(songDbPath, []);
            var player = new FakeBmsPlayer();
            var dialogs = new FakePlaybackDialogService();
            try
            {
                testSettings.OperationModeLR2DB = true;
                LibraryChartRow activationRow;
                PlaybackPanelViewModel panel = CreateTemporaryInstallPanel(testSettings,
                    chartPath,
                    installDirectory,
                    songDbPath,
                    player,
                    dialogs,
                    out activationRow, uiScheduler: new TestUiScheduler(() => null));
                int startedCount = 0;
                panel.PlaybackStarted += (_, _) => startedCount++;

                using (FileStream sourceHandle = new(
                    chartPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read))
                {
                    Task failureNotification = dialogs.WaitForPlaybackFailureAsync();
                    panel.HandleTableRowActivation(0, activationRow).GetAwaiter().GetResult();
                    await failureNotification;
                }

                Assert.IsNotNull(dialogs.LastPlaybackFailure);
                Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
                Assert.IsNull(panel.NowPlayingChart);
                Assert.AreEqual(0, startedCount);
                Assert.IsFalse(player.Commands.Any(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
                Assert.IsTrue(File.Exists(chartPath));
                Assert.IsTrue(File.Exists(installedChartPath));
            }
            finally
            {
                testSettings.OperationModeLR2DB = originalLr2Database;
                if (Directory.Exists(root))
                {
                    DisposeWorkspace();
                }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>一覧差替え前に取得した譜面snapshotを保持し、差替え中は解放済みproviderへ再アクセスせず新一覧確定後だけ新しい対象を解決することを確認します。</summary>
    [TestMethod]
    public async Task MainChartListPlaybackQueue_ResolvesSnapshotBeforeReplacementWithoutReusingOldProvider()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("path.tmp");
        File.WriteAllBytes(path, []);
        string replacementPath = workspace.GetPath("replacementPath.tmp");
        File.WriteAllBytes(replacementPath, []);
        try
        {
            ChartFile source = ((ChartTestValues.Empty() with { Path = path }));
            var row = LibraryChartRow.FromChartFile(source);
            int providerReads = 0;
            bool disposed = false;
            row.SetChartTransientStateProvider((_, _) =>
            {
                Assert.IsFalse(disposed, "The disposed provider must never be accessed.");
                providerReads++;
                return ChartFileTransientState.Empty;
            });
            var chartList = new MainChartListViewModel { Rows = new List<object> { row } };
            var queue = new MainChartListPlaybackQueue(chartList);
            ChartFile snapshot = queue.GetPlaybackChart(0);
            int readsBeforeReplacement = providerReads;
            Assert.IsTrue(readsBeforeReplacement > 0);
            chartList.RowsReplacing += (_, _) => disposed = true;
            chartList.PrepareRowsReplacement();
            ChartFile duringReplacement = await Task.Run(() => queue.GetPlaybackChart(0));
            Assert.IsNull(duringReplacement);
            Assert.AreEqual(path, snapshot.Path);
            Assert.AreEqual(readsBeforeReplacement, providerReads);
            chartList.Rows = new List<object> { (ChartTestValues.Empty() with { Path = replacementPath }) };
            Assert.AreEqual(replacementPath, queue.GetPlaybackChart(0).Path);
        }
        finally
        {
            File.Delete(path);
            File.Delete(replacementPath);
        }
    }

    /// <summary>同chart別entryの位置検索後に並替わっても、元位置へ移った別entryを現在曲として採用しません。</summary>
    [TestMethod]
    public void MainChartListPlaybackQueue_RejectsAnotherEntryMovedToResolvedPosition()
    {
        ChartFile chart = ChartTestValues.Empty() with { Path = Path.Combine(Path.GetTempPath(), $"PlaybackQueue-{Guid.NewGuid():N}.bms"), Md5 = new string('a', 32) };
        var first = new NavigationPlaylistEntry("A");
        var second = new NavigationPlaylistEntry("B");
        var rows = new ReorderingPlaybackRows(new PlaylistDetailSourceRow(first, chart).CreateViewRow(),
            new PlaylistDetailSourceRow(second, chart).CreateViewRow());
        var queue = new MainChartListPlaybackQueue(new MainChartListViewModel { Rows = rows });
        PlaybackQueueItem current = queue.CapturePlaybackItem(0);
        rows.AfterIdentityLocated = rows.Reverse;

        int index = queue.IndexOfPlaybackItem(current.Locator, current.Chart);

        Assert.AreSame(second, rows.GetSelectionIdentity(0), "位置計算後に同chartの別entryへ並替えています。");
        Assert.IsTrue(index == -1 || ReferenceEquals(first, rows.GetSelectionIdentity(index)), "位置なし又は同じentryだけを返します。");
    }

    /// <summary>行取得と識別取得の間に同chart別entryが並替わっても、返した行の譜面とlocatorを一組として捕捉します。</summary>
    [TestMethod]
    public void MainChartListPlaybackQueue_CapturesChartAndLocatorFromReturnedRowDuringReorder()
    {
        ChartFile chart = ChartTestValues.Empty() with { Path = Path.Combine(Path.GetTempPath(), $"PlaybackQueue-{Guid.NewGuid():N}.bms"), Md5 = new string('a', 32) };
        var first = new NavigationPlaylistEntry("A");
        var second = new NavigationPlaylistEntry("B");
        var rows = new ReorderingPlaybackRows(new PlaylistDetailSourceRow(first, chart).CreateViewRow(),
            new PlaylistDetailSourceRow(second, chart).CreateViewRow());
        var queue = new MainChartListPlaybackQueue(new MainChartListViewModel { Rows = rows });
        rows.AfterRowRead = rows.Reverse;

        PlaybackQueueItem item = queue.CapturePlaybackItem(0);

        Assert.AreSame(second, rows.GetSelectionIdentity(0), "行を返す境界で並替えています。");
        Assert.IsTrue(GridRowResolver.TryGetPlaybackChart(rows.LastReturnedRow, out ChartFile returnedChart));
        Assert.AreSame(returnedChart, item.Chart);
        Assert.AreSame(GridRowResolver.GetPlaylistEntry(rows.LastReturnedRow), item.Locator);
    }

    /// <summary>token・packageのない実subsetでも、同kind別pathの非先頭行を捕捉し既存identity索引で同じ位置へ戻ります。</summary>
    [TestMethod]
    public void MainChartListPlaybackQueue_ResolvesTokenlessSubsetItemAtItsCurrentPosition()
    {
        string root = Path.Combine(Path.GetTempPath(), $"PlaybackQueue-{Guid.NewGuid():N}");
        ChartFile[] charts =
        [
            ChartTestValues.Empty() with { Path = Path.Combine(root, "first.bms"), Title = "A" },
            ChartTestValues.Empty() with { Path = Path.Combine(root, "second.bms"), Title = "B" }
        ];
        var sources = charts.Select(chart => ChartListSourceRow.FromChartFile(chart)).ToList();
        var view = new ChartListVirtualView(sources, ChartListOrder.CreateTitleAscending(sources),
            LibraryChartRow.FromSourceRow, scoreInput: new ChartListScoreInput(null));
        var queue = new MainChartListPlaybackQueue(new MainChartListViewModel { Rows = view });

        PlaybackQueueItem item = queue.CapturePlaybackItem(1);

        Assert.AreEqual(charts[1].Path, item.Chart.Path);
        Assert.AreEqual(1, queue.IndexOfPlaybackItem(item.Locator, item.Chart));
    }

    /// <summary>キューが差替え後の行集合を読み、指定した選択を一覧の通知へ接続することで古い行や選択を保持する誤りを検出します。</summary>
    [TestMethod]
    public void MainChartListPlaybackQueue_ForwardsLiveRowsAndSelection()
    {
        object firstRow = new object();
        object secondRow = new object();
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { firstRow },
            SelectedIndex = -1
        };
        var queue = new MainChartListPlaybackQueue(chartList);
        var changed = new List<string>();
        chartList.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        chartList.Rows = new List<object> { secondRow, firstRow };
        queue.SelectedIndex = 1;

        Assert.AreEqual(2, queue.Count);
        Assert.AreSame(secondRow, queue.GetRow(0));
        Assert.AreEqual(1, chartList.SelectedIndex);
        CollectionAssert.Contains(changed, nameof(MainChartListViewModel.SelectedIndex));
    }

    /// <summary>SingleがONでも明示Next・Previousは現一覧から送り、別行ハイライトや不一致の起動入力で現在曲を変えません。</summary>
    [TestMethod]
    public async Task PlaybackPanel_StartNextAndPreviousFollowLiveQueueSelection()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = workspace.GetPath("firstPath.tmp");
        File.WriteAllBytes(firstPath, []);
        string secondPath = workspace.GetPath("secondPath.tmp");
        File.WriteAllBytes(secondPath, []);
        string thirdPath = workspace.GetPath("thirdPath.tmp");
        File.WriteAllBytes(thirdPath, []);
        bool originalRepeat = testSettings.RepeatPlayMode;
        bool originalFolderSkip = testSettings.FolderSkipPlayMode;
        bool originalSingle = testSettings.SinglePlayMode;
        var player = new FakeBmsPlayer();
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object>
            {
                (ChartTestValues.Empty() with { Path = firstPath }),
                (ChartTestValues.Empty() with { Path = secondPath }),
                (ChartTestValues.Empty() with { Path = thirdPath })
            },
            SelectedIndex = 1
        };
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            new FakePlaybackDialogService(),
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            testSettings.RepeatPlayMode = false;
            testSettings.FolderSkipPlayMode = false;
            testSettings.SinglePlayMode = true;

            panel.HandleTableSelection(chartList.Rows[1]);
            Assert.IsNotNull(panel.DisplayedChart);
            Assert.AreEqual(secondPath, panel.DisplayedChart.Path);
            Task playStartObserved = player.WaitForCommandAsync("PlayStart:" + secondPath);
            panel.HandleTableRowActivation(1, chartList.Rows[1]).GetAwaiter().GetResult();
            await playStartObserved;
            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(secondPath, panel.NowPlayingChart.Path);
            Assert.AreEqual(1, chartList.SelectedIndex);
            panel.HandleTableSelection(chartList.Rows[0]);
            Assert.IsNotNull(panel.DisplayedChart);
            Assert.AreEqual(secondPath, panel.DisplayedChart.Path);
            panel.HandleTableRowActivation(0, new object()).GetAwaiter().GetResult();

            panel.Next().GetAwaiter().GetResult();
            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(thirdPath, panel.NowPlayingChart.Path);
            Assert.AreEqual(2, chartList.SelectedIndex);

            panel.Previous().GetAwaiter().GetResult();
            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(secondPath, panel.NowPlayingChart.Path);
            Assert.AreEqual(1, chartList.SelectedIndex);
            CollectionAssert.AreEqual(
                new[] { "PlayStart:" + secondPath, "PlayStart:" + thirdPath, "PlayStart:" + secondPath },
                player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).ToArray());
        }
        finally
        {
            testSettings.RepeatPlayMode = originalRepeat;
            testSettings.FolderSkipPlayMode = originalFolderSkip;
            testSettings.SinglePlayMode = originalSingle;
            File.Delete(firstPath);
            File.Delete(secondPath);
            File.Delete(thirdPath);
        }
    }

    /// <summary>通常停止後の明示再生は受理し、終了受付を閉じた後は各直接入口・command・旧終了callbackを拒否して終了専用Closeだけ行うことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_ShutdownRejectsPlaybackInputsButOrdinaryStopAllowsRestart()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = workspace.GetPath("firstPath.tmp");
        File.WriteAllBytes(firstPath, []);
        string secondPath = workspace.GetPath("secondPath.tmp");
        File.WriteAllBytes(secondPath, []);
        var player = new FakeBmsPlayer();
        var rows = new MainChartListViewModel
        {
            Rows = new List<object> { (ChartTestValues.Empty() with { Path = firstPath }), (ChartTestValues.Empty() with { Path = secondPath }) },
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(rows), new InMemoryPlaybackSettingsStore(),
            new FakePlaybackDialogService(), _ => { }, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            panel.Start().GetAwaiter().GetResult();
            panel.StopPlayback().GetAwaiter().GetResult();
            panel.Start().GetAwaiter().GetResult();
            Assert.AreEqual(2, player.Commands.Count(command => command == "PlayStart:" + firstPath));
            Action<object, EventArgs> exit = player.ExitHandler!;
            panel.BeginShutdown();
            panel.BeginPlayback((ChartFile)rows.Rows[0]!, 0);
            string[] before = player.Commands.ToArray();

            await Task.Run(() =>
            {
                exit(player, EventArgs.Empty);
                panel.Next().GetAwaiter().GetResult();
                panel.Previous().GetAwaiter().GetResult();
                panel.Start().GetAwaiter().GetResult();
                panel.StartAtIndex(1).GetAwaiter().GetResult();
                panel.ExecuteTableRowActivation(1, rows.Rows[1]).GetAwaiter().GetResult();
                panel.StopPlayback().GetAwaiter().GetResult();
                panel.TogglePause();
                panel.RestartPlayingBmsFile();
                panel.FastForwardStart();
                panel.FastForwardEnd();
                panel.FastBackwardStart();
                panel.FastBackwardEnd();
                panel.PlayerVolume = 37;
            });
            await panel.HandleTableRowActivation(1, rows.Rows[1]);
            await panel.HandlePlayButton();
            await panel.Start();
            Assert.IsFalse(panel.NextCommand.CanExecute);
            Assert.IsFalse(panel.StartCommand.CanExecute);
            CollectionAssert.AreEqual(before, player.Commands.ToArray());
            panel.CloseForShutdown().GetAwaiter().GetResult();
            Assert.AreEqual(2, player.CloseProcessCount);
        }
        finally
        {
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }

    /// <summary>行解決中のNextに終了が重なると解決の実終端を待ってCloseし、受付を再開して別曲を始めないことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_ShutdownDrainsEarlierNavigationWithoutStartingAnotherChart()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = workspace.GetPath("firstPath.tmp");
        File.WriteAllBytes(firstPath, []);
        string secondPath = workspace.GetPath("secondPath.tmp");
        File.WriteAllBytes(secondPath, []);
        using var releaseRow = new ManualResetEventSlim();
        var enteredRow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var terminalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer();
        var rows = new MainChartListViewModel
        {
            Rows = new List<object> { (ChartTestValues.Empty() with { Path = firstPath }), (ChartTestValues.Empty() with { Path = secondPath }) },
            SelectedIndex = 0
        };
        var queue = new GatedPlaybackChartQueue(new MainChartListPlaybackQueue(rows), enteredRow, releaseRow);
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(),
            queue, new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(),
            _ => { }, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        Task? next = null;
        Task? terminal = null;
        try
        {
            // 開始後の先読みも次の行を解決するため、待機はNextの行解決だけに掛けます。
            queue.Armed = false;
            panel.Start().GetAwaiter().GetResult();
            queue.Armed = true;
            next = Task.Run(() => panel.Next());
            await TestUiDispatcherHost.AwaitNotificationAsync(enteredRow.Task, next, "playback.next-row");
            panel.BeginShutdown();
            player.BeforeClose = () => Assert.IsTrue(queue.RowResolved, "曲解決を player close が追い越さない。");
            terminal = Task.Run(() =>
            {
                terminalStarted.SetResult();
                panel.CloseForShutdown().GetAwaiter().GetResult();
            });
            await TestUiDispatcherHost.AwaitNotificationAsync(terminalStarted.Task, terminal, "playback.shutdown-worker");
            releaseRow.Set();
            await Task.WhenAll(next, terminal);
            CollectionAssert.AreEqual(new[] { "PlayStart:" + firstPath, "Close" }, player.Commands.ToArray());
        }
        finally
        {
            releaseRow.Set();
            try
            {
                await Task.WhenAll(next ?? Task.CompletedTask, terminal ?? Task.CompletedTask)
                    ;
            }
            finally
            {
                File.Delete(firstPath);
                File.Delete(secondPath);
            }
        }
    }

    /// <summary>手動Nextの後に並んだ旧自然終了は交換後の曲を送らず、後続の明示Nextだけを受付順に実行することを確認します。</summary>
    [TestMethod]
    public async Task NaturalExit_QueuedBehindManualNextDoesNotAdvanceTheReplacementSong()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int unexpectedNotificationCount = 0;
        string[] paths = [workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp"), workspace.GetPath(Guid.NewGuid().ToString("N") + ".tmp")];
        foreach (string temporaryPath in paths) { File.WriteAllBytes(temporaryPath, []); }
        using var releaseRow = new ManualResetEventSlim();
        var enteredRow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer();
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        var queue = new GatedPlaybackChartQueue(new MainChartListPlaybackQueue(rows), enteredRow, releaseRow);
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), queue,
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount),
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        var start = Task.Run(() => panel.StartAtIndex(0));
        Task? manualNext = null;
        Task? sentinel = null;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(enteredRow.Task, start, "playback.start-row");
            manualNext = panel.Next();
            player.ExitHandler?.Invoke(player, EventArgs.Empty);
            sentinel = panel.Next();
            releaseRow.Set();
            await Task.WhenAll(start, manualNext, sentinel);
            CollectionAssert.AreEqual(paths.Take(3).ToArray(), player.Starts.ToArray());
            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(paths[2], panel.NowPlayingChart.Path);
        }
        finally
        {
            releaseRow.Set();
            await Task.WhenAll(start, manualNext ?? Task.CompletedTask, sentinel ?? Task.CompletedTask);
            await panel.CloseForShutdown();
            foreach (string path in paths) { File.Delete(path); }
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>準備時除外後も要求方向の有効曲だけへ送り、手動送り先がなければ現在曲・再生状態・選択を維持します。</summary>
    [TestMethod]
    [DataRow("Missing", false)]
    [DataRow("Multiple", false)]
    [DataRow("None", false)]
    [DataRow("Unowned", false)]
    [DataRow("Unowned", true)]
    public async Task Navigation_UnavailableCandidatesKeepRequestedDirection(string unavailable, bool forward)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 5);
        ChartFile[] charts = paths.Select(path => ChartTestValues.Empty() with { Path = path }).ToArray();
        charts[1] = charts[1] with { Path = paths[1] + ".missing" };
        if (unavailable == "None") { charts[0] = charts[0] with { Path = paths[0] + ".missing" }; }
        int current = unavailable == "Multiple" ? 3 : 2;
        if (unavailable == "Multiple") { charts[2] = charts[2] with { Path = paths[2] + ".missing" }; }
        var rows = new MainChartListViewModel
        {
            Rows = charts.Select((chart, index) => index == 1 && unavailable == "Unowned"
                ? (object)new PlaylistDetailSourceRow(new NavigationPlaylistEntry("missing"), null).CreateViewRow() : chart).ToList(),
            SelectedIndex = forward ? 0 : current
        };
        var player = new FakeBmsPlayer();
        int notices = 0;
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => notices++, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            await panel.Start();
            ChartFile? original = panel.NowPlayingChart;
            if (forward) { await panel.Next(); } else { await panel.Previous(); }
            int target = forward ? current : 0;
            string[] expectedStarts = unavailable == "None" ? [paths[current]] : [paths[forward ? 0 : current], paths[target]];
            CollectionAssert.AreEqual(expectedStarts,
                player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).Select(command => command[10..]).ToArray());
            Assert.AreEqual(unavailable == "None" ? paths[current] : paths[target], panel.NowPlayingChart?.Path);
            if (unavailable == "None") { Assert.AreSame(original, panel.NowPlayingChart); }
            Assert.IsTrue(panel.IsPlaying);
            Assert.IsFalse(panel.IsPaused);
            Assert.AreEqual(unavailable == "None" ? current : target, rows.SelectedIndex);
            Assert.AreEqual(0, notices);
        }
        finally { await panel.CloseForShutdown(); foreach (string path in paths) { File.Delete(path); } }
    }

    /// <summary>手動送りの初回候補ゼロはfolder設定や不備種別によらず現在曲・PLAY/PAUSE・次回方式を保ち、自然終曲だけは停止します。</summary>
    /// <remarks>同folder正常曲は中央から前後と自然終了を、未所持・別folder欠落・非対応形式は手動を、未所持と欠落の混在は自然終了を確認します。非対応形式の行の次回方式は、bmsonを無効にしたmBMplayです。Readyの入力不良を経た枯渇はPrevious_InvalidReadyWithMissingRemainderStopsが担当します。</remarks>
    [TestMethod]
    [DataRow("SameFolder", "Next", true, false)]
    [DataRow("SameFolder", "Previous", true, false)]
    [DataRow("SameFolder", "Natural", true, false)]
    [DataRow("Unowned", "Next", false, false)]
    [DataRow("Missing", "Previous", true, true)]
    [DataRow("Unsupported", "Next", false, false)]
    [DataRow("Mixed", "Natural", false, false)]
    public async Task Navigation_InitialEmptyKeepsManualPlaybackAndPendingPlayerButNaturalExitStops(
        string unavailable, string operation, bool folderSkip, bool paused)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            string root = workspace.RootDirectory;
            foreach (string folder in new[] { "A", "B" }) { Directory.CreateDirectory(Path.Combine(root, folder)); }
            string currentPath = Path.Combine(root, "A", "current.bms");
            string beforePath = Path.Combine(root, "A", "before.bms");
            string afterPath = Path.Combine(root, "A", "after.bms");
            string missingPath = Path.Combine(root, "B", "missing.bms");
            string unsupportedPath = Path.Combine(root, "B", "unsupported.bmson");
            string healthyPath = Path.Combine(root, "B", "healthy.bms");
            foreach (string path in new[] { currentPath, beforePath, afterPath, unsupportedPath, healthyPath }) { File.WriteAllText(path, ""); }
            ChartFile currentChart = ChartTestValues.Empty() with { Path = currentPath };
            object unowned = new PlaylistDetailSourceRow(new NavigationPlaylistEntry("unowned"), null).CreateViewRow();
            ChartFile missing = ChartTestValues.Empty() with { Path = missingPath };
            ChartFile unsupported = ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = unsupportedPath };
            List<object> candidates = unavailable switch
            {
                "SameFolder" => [ChartTestValues.Empty() with { Path = beforePath }, currentChart, ChartTestValues.Empty() with { Path = afterPath }],
                "Unowned" => [currentChart, unowned],
                "Missing" => [missing, currentChart],
                "Unsupported" => [currentChart, unsupported],
                _ => [currentChart, unowned, missing]
            };
            int currentIndex = unavailable is "SameFolder" or "Missing" ? 1 : 0;
            var rows = new MainChartListViewModel { Rows = candidates, SelectedIndex = currentIndex };
            var player = new FakeBmsPlayer();
            var replacement = new FakeBmsPlayer();
            int factoryCalls = 0;
            bool launchOnly = unavailable == "Unsupported";
            var starter = new RecordingExternalProgramStarter();
            string executable = Path.Combine(root, "mBMplay.exe");
            File.WriteAllBytes(executable, []);
            var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                new InMemoryPlaybackSettingsStore { FolderSkipPlay = folderSkip }, new FakePlaybackDialogService(),
                _ => Assert.Fail("ロード前の候補除外で入力不良を通知しません。"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold,
                externalProgramLaunchGateway: starter.Gateway);
            try
            {
                await panel.StartAtIndex(currentIndex);
                if (paused) { panel.TogglePause(); }
                ChartFile? original = panel.NowPlayingChart;
                int closes = player.CloseProcessCount;
                var runtime = (ISettingsDialogPlaybackRuntimePort)panel;
                if (launchOnly)
                {
                    runtime.UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, executable, "{filePath}", mbmplayPlaysBmson: false));
                }
                else { runtime.UsePlayerForNextPlayback(() => { factoryCalls++; return replacement; }); }

                if (operation == "Previous") { await panel.Previous(); }
                else { await panel.Next(operation == "Natural" ? player : null); }

                CollectionAssert.AreEqual(new[] { "PlayStart:" + currentPath },
                    player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).ToArray());
                Assert.AreEqual(0, factoryCalls);
                Assert.AreEqual(0, starter.Starts.Length);
                if (operation == "Natural")
                {
                    Assert.IsNull(panel.NowPlayingChart);
                    Assert.IsFalse(panel.IsPlaying);
                    Assert.IsFalse(panel.IsPaused);
                    Assert.IsTrue(player.CloseProcessCount > closes);
                }
                else
                {
                    Assert.AreSame(original, panel.NowPlayingChart);
                    Assert.AreEqual(!paused, panel.IsPlaying);
                    Assert.AreEqual(paused, panel.IsPaused);
                    Assert.AreEqual(currentIndex, rows.SelectedIndex);
                    Assert.AreEqual(closes, player.CloseProcessCount);

                    rows.Rows = new List<object> { ChartTestValues.Empty() with { Path = healthyPath } };
                    await panel.StartAtIndex(0);
                    if (launchOnly)
                    {
                        CollectionAssert.AreEqual(new[] { healthyPath }, starter.Starts.Select(info => info.ArgumentList.Single()).ToArray(),
                            "候補ゼロで消費しなかった次回要求を、次の正常な明示Startで採用します。");
                    }
                    else
                    {
                        Assert.AreEqual(1, factoryCalls, "候補ゼロで消費しなかった次回要求を、次の正常な明示Startで採用します。");
                        Assert.AreEqual(healthyPath, panel.NowPlayingChart?.Path);
                        CollectionAssert.AreEqual(new[] { "PlayStart:" + healthyPath },
                            replacement.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).ToArray());
                    }
                }
            }
            finally
            {
                try { await panel.CloseForShutdown(); }
                finally { DisposeWorkspace(); }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>前曲が入力不良で、その先が欠落だけなら一回通知して停止し、選択は最後に試した曲に残します。</summary>
    [TestMethod]
    public async Task Previous_InvalidReadyWithMissingRemainderStops()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 4);
        File.Delete(paths[0]);
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList(), SelectedIndex = 2 };
        var player = new FakeBmsPlayer
        {
            BeginOperation = path =>
            {
                Task ready = path == paths[1] ? Task.FromException(new InvalidDataException("invalid previous input")) : Task.CompletedTask;
                return new PlaybackStartOperation(ready, ready);
            }
        };
        int notices = 0;
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => notices++, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            await panel.Start();
            await panel.Previous();
            CollectionAssert.AreEqual(new[] { paths[2], paths[1] },
                player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).Select(command => command[10..]).ToArray());
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsFalse(panel.IsPlaying);
            Assert.IsFalse(panel.IsPaused);
            Assert.AreEqual(1, rows.SelectedIndex);
            Assert.AreEqual(1, notices);
        }
        finally { await panel.CloseForShutdown(); foreach (string path in paths) { File.Delete(path); } }
    }

    /// <summary>前曲候補のReady入力不良は同期・非同期とも一回通知して後退し、同じ開始中に保存した次回方式は次の明示開始まで保持します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Previous_InvalidReadyContinuesBackwardWithoutRecapturingPlayer(bool asynchronous)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 4);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        File.WriteAllText(paths[2], "#BPM 120\n#RANDOM 2147483647\n");
        BMSFile.InvalidBmsFileException failure = Assert.ThrowsExactly<Ribbit.BMS.BMSFile.InvalidBmsFileException>(() => Ribbit.BMS.PlaybackChart.Load(paths[2]));
        if (!asynchronous) { ready.SetException(failure); }
        var player = new FakeBmsPlayer
        {
            BeginOperation = path =>
            {
                if (path != paths[1]) { return new PlaybackStartOperation(Task.CompletedTask, completion.Task); }
                entered.TrySetResult();
                return new PlaybackStartOperation(ready.Task, ready.Task);
            }
        };
        var replacement = new FakeBmsPlayer { Completion = completion.Task };
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList(), SelectedIndex = 2 };
        int notices = 0;
        int created = 0;
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => notices++, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        Task? previous = null;
        try
        {
            await panel.Start();
            previous = panel.Previous();
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, previous, "previous.invalid-ready");
            if (asynchronous)
            {
                ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(() => { created++; return replacement; });
                ready.SetException(failure);
            }
            await previous;
            CollectionAssert.AreEqual(new[] { paths[2], paths[1], paths[0] }, player.Starts.ToArray());
            Assert.AreEqual(paths[0], panel.NowPlayingChart?.Path);
            Assert.AreEqual(0, rows.SelectedIndex);
            Assert.AreEqual(1, notices);
            Assert.AreEqual(0, created);
            if (asynchronous)
            {
                await panel.StartAtIndex(3);
                Assert.AreEqual(1, created);
                CollectionAssert.AreEqual(new[] { paths[3] }, replacement.Starts.ToArray());
            }
        }
        finally
        {
            ready.TrySetException(failure);
            try { await (previous ?? Task.CompletedTask); }
            finally { completion.TrySetResult(); await panel.CloseForShutdown(); foreach (string path in paths) { File.Delete(path); } }
        }
    }

    /// <summary>同一フォルダを後退中に一覧が5行から3行へ縮小しStopまたは終了が失効させても、元要求と後続要求・終了が終端し、新曲・開始イベント・通知を追加しません。</summary>
    /// <remarks>実queueの行snapshot取得とrowGate解放後に停止します。移動予算超過は旧無限巡回の明示失敗にし、厳密な行取得回数は契約にしません。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Previous_ListShrinkAndInvalidationTerminateNavigation(bool shutdown)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 5);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList(), SelectedIndex = 4 };
        var queue = new PreviousNavigationQueue(new MainChartListPlaybackQueue(rows), entered, release);
        var player = new FakeBmsPlayer();
        int notices = 0;
        int starting = 0;
        int started = 0;
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), queue,
            new InMemoryPlaybackSettingsStore { RepeatPlay = true, FolderSkipPlay = true }, new FakePlaybackDialogService(),
            _ => notices++, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        Task? previous = null;
        Task? terminal = null;
        try
        {
            await panel.Start();
            panel.PlaybackStarting += (_, _) => starting++;
            panel.PlaybackStarted += (_, _) => started++;
            queue.Armed = true;
            previous = Task.Run(() => panel.Previous());
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, previous, "previous.folder-snapshot");
            rows.Rows = rows.Rows.Cast<object>().Take(3).ToList();
            if (shutdown)
            {
                panel.BeginShutdown();
                player.BeforeClose = () => Assert.IsTrue(queue.Released, "終了は行解決の終端を待ちます。");
                terminal = panel.CloseForShutdown();
                Assert.IsFalse(terminal.IsCompleted);
            }
            else { await panel.StopPlayback(); }
            release.Set();
            await previous;
            await (terminal ?? Task.CompletedTask);
            CollectionAssert.AreEqual(new[] { "PlayStart:" + paths[4] },
                player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).ToArray());
            Assert.AreEqual(0, starting);
            Assert.AreEqual(0, started);
            Assert.AreEqual(0, notices);
            if (!shutdown)
            {
                await panel.StartAtIndex(1);
                Assert.AreEqual(paths[1], panel.NowPlayingChart?.Path);
                await panel.CloseForShutdown();
            }
        }
        finally
        {
            release.Set();
            try { await Task.WhenAll(previous ?? Task.CompletedTask, terminal ?? Task.CompletedTask); }
            finally { await panel.CloseForShutdown(); foreach (string path in paths) { File.Delete(path); } }
        }
    }

    /// <summary>FolderSkipは後方最寄りの異folderへ戻り、全行同folderなら前後とも捕捉したRepeatで現在曲を一回開始します。探索中のモード変更は次要求へ適用します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task Previous_FolderTraversalUsesCapturedModes(bool differentFolder, bool forward)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            string root = workspace.RootDirectory;
            Directory.CreateDirectory(Path.Combine(root, "A"));
            Directory.CreateDirectory(Path.Combine(root, "B"));
            string[] paths = Enumerable.Range(0, 5).Select(index => Path.Combine(root, differentFolder && index < 2 ? "A" : "B", index + ".bms")).ToArray();
            foreach (string path in paths) { File.WriteAllText(path, "#TITLE previous\n#BPM 120\n#00111:01\n"); }
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList(), SelectedIndex = 4 };
            var queue = new PreviousNavigationQueue(new MainChartListPlaybackQueue(rows), entered, release);
            var settings = new InMemoryPlaybackSettingsStore { RepeatPlay = true, FolderSkipPlay = true };
            var player = new FakeBmsPlayer();
            var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), queue, settings,
                new FakePlaybackDialogService(), _ => Assert.Fail("有効な候補は通知しません。"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
            Task? previous = null;
            try
            {
                await panel.Start();
                queue.Armed = true;
                previous = Task.Run(() => forward ? panel.Next() : panel.Previous());
                await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, previous, "previous.mode-snapshot");
                if (!differentFolder) { settings.RepeatPlay = false; settings.FolderSkipPlay = false; }
                release.Set();
                await previous;
                int target = differentFolder ? 1 : 4;
                CollectionAssert.AreEqual(new[] { "PlayStart:" + paths[4], "PlayStart:" + paths[target] },
                    player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).ToArray());
                Assert.AreEqual(target, rows.SelectedIndex);
                Assert.AreEqual(paths[target], panel.NowPlayingChart?.Path);
                if (!differentFolder) { await panel.Previous(); Assert.AreEqual(paths[3], panel.NowPlayingChart?.Path); }
            }
            finally
            {
                release.Set();
                try { await (previous ?? Task.CompletedTask); }
                finally { await panel.CloseForShutdown(); DisposeWorkspace(); }
            }
        }
        finally { DisposeWorkspace(); }
    }

    private static string[] CreateNavigationChartFiles(TestWorkspace workspace, int count)
    {
        string[] paths = Enumerable.Range(0, count)
            .Select(_ => Path.Combine(workspace.RootDirectory, "Previous_" + Guid.NewGuid().ToString("N") + ".bms")).ToArray();
        foreach (string path in paths) { File.WriteAllText(path, "#TITLE previous\n#BPM 120\n#00111:01\n"); }
        return paths;
    }

    /// <summary>同hash別pathの通常viewと同chart別entryのplaylist viewで、並替・現在行が残る絞込み後も生存identityの現位置から送ります。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Navigation_CurrentIdentitySurvivesSortAndFilterWithoutMergingDuplicateCharts(bool playlist)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 3);
        ChartFile[] charts = paths.Select((path, index) => ChartTestValues.Empty() with
        {
            Path = path,
            Title = ((char)('A' + index)).ToString(),
            Md5 = new string('a', 32),
            Token = new OwnedChartToken()
        }).ToArray();
        if (playlist) { charts[1] = charts[1] with { Path = paths[0], Token = charts[0].Token }; }
        NavigationPlaylistEntry[] entries = [new("A"), new("B"), new("C")];
        var table = new BMSTable { entries = entries.Cast<BMSTableEntry>().ToList() };
        IList View(bool descending, bool filter)
        {
            int[] indexes = filter ? [2, 1] : descending ? [2, 1, 0] : [0, 1, 2];
            if (playlist)
            {
                PlaylistRequestIdentity identity = PlaylistRequestFactory.CreateIdentity(table, PlaylistDetailSelectionScope.OrdinaryRoot,
                    null, PlaylistDetailFilter.PlaylistFilter, string.Empty, ChartModeFilter.All,
                    new ChartListSortParameters { ColumnsName = "Title", Direction = descending ? ListSortDirection.Descending : ListSortDirection.Ascending },
                    1, 1, 1, 1, true);
                return new PlaylistDetailVirtualView(indexes.Select(index => new PlaylistDetailSourceRow(entries[index], charts[index], entryOrder: index)).ToList(), identity: identity);
            }
            var sources = indexes.Select(index => ChartListSourceRow.FromChartFile(charts[index], ChartListSourceProjectionMode.OwnerBacked)).ToList();
            Assert.IsTrue(ChartListOrder.TryCreate(sources, "Title", descending ? ListSortDirection.Descending : ListSortDirection.Ascending, out ChartListOrder order));
            return new ChartListVirtualView(sources, order, source => LibraryChartRow.FromChartFile(source.Chart), scoreInput: new ChartListScoreInput(null));
        }
        var rows = new MainChartListViewModel { Rows = View(false, false) };
        var player = new FakeBmsPlayer();
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => Assert.Fail("有効なidentityで通知しません。"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            await panel.StartAtIndex(0);
            rows.Rows = View(true, false);
            await panel.Previous();
            Assert.AreEqual(charts[1].Path, panel.NowPlayingChart?.Path);
            Assert.AreEqual(1, rows.SelectedIndex, "同chartの別entryを混同せず直前の生存行へ戻ります。");
            rows.Rows = View(true, true);
            await panel.Previous();
            Assert.AreEqual(paths[2], panel.NowPlayingChart?.Path);
            Assert.AreEqual(0, rows.SelectedIndex);
        }
        finally { await panel.CloseForShutdown(); foreach (string path in paths) { File.Delete(path); } }
    }

    /// <summary>現在行消失後の手動前後送りは現曲を保ち、通常自然終了は停止、SingleRepeatは同曲だけを再開し、その入力不良で別曲へ進みません。</summary>
    [TestMethod]
    [DataRow("Manual")]
    [DataRow("Natural")]
    [DataRow("SingleRepeat")]
    [DataRow("SingleRepeatInvalid")]
    public async Task Navigation_RemovedCurrentRowKeepsManualPlaybackAndSingleRepeatTarget(string scenario)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 2);
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        var player = new FakeBmsPlayer();
        int notices = 0;
        bool single = scenario.StartsWith("Single", StringComparison.Ordinal);
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore { SinglePlay = single, RepeatPlay = single }, new FakePlaybackDialogService(), _ => notices++, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            await panel.StartAtIndex(0);
            ChartFile? current = panel.NowPlayingChart;
            rows.Rows = new List<object> { ChartTestValues.Empty() with { Path = paths[1] } };
            if (scenario == "Manual")
            {
                string[] commands = player.Commands.ToArray();
                await panel.Next();
                await panel.Previous();
                Assert.AreSame(current, panel.NowPlayingChart);
                Assert.IsTrue(panel.IsPlaying);
                CollectionAssert.AreEqual(commands, player.Commands.ToArray());
            }
            else
            {
                if (scenario == "SingleRepeatInvalid") { player.PlayStartException = new InvalidDataException("same chart reload failed"); }
                await panel.Next(player);
                CollectionAssert.AreEqual(single ? new[] { paths[0], paths[0] } : new[] { paths[0] },
                    player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).Select(command => command[10..]).ToArray());
                Assert.AreEqual(scenario == "SingleRepeat" ? paths[0] : null, panel.NowPlayingChart?.Path);
                Assert.AreEqual(scenario == "SingleRepeatInvalid" ? 1 : 0, notices);
            }
        }
        finally { await panel.CloseForShutdown(); foreach (string path in paths) { File.Delete(path); } }
    }

    /// <summary>FolderSkipでは未所持を除外してから元folderと比較し、先読みと実Nextの両方で同folderの後続を飛ばして異folderを選びます。</summary>
    [TestMethod]
    public async Task Navigation_FolderSkipPreloadAndNextIgnoreUnownedRowsBeforeFolderComparison()
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            string root = workspace.RootDirectory;
            Directory.CreateDirectory(Path.Combine(root, "A"));
            Directory.CreateDirectory(Path.Combine(root, "B"));
            string[] paths = [Path.Combine(root, "A", "one.bms"), Path.Combine(root, "A", "two.bms"), Path.Combine(root, "B", "one.bms")];
            foreach (string path in paths) { File.WriteAllText(path, ""); }
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var player = new FakeBmsPlayer { Completion = completion.Task };
            var rows = new MainChartListViewModel
            {
                Rows = new List<object>
            {
                ChartTestValues.Empty() with { Path = paths[0] }, new PlaylistDetailSourceRow(new NavigationPlaylistEntry("unowned"), null).CreateViewRow(),
                ChartTestValues.Empty() with { Path = paths[1] }, ChartTestValues.Empty() with { Path = paths[2] }
            }
            };
            var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                new InMemoryPlaybackSettingsStore { FolderSkipPlay = true }, new FakePlaybackDialogService(), _ => Assert.Fail("有効な候補で通知しません。"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
            try
            {
                await panel.StartAtIndex(0);
                Assert.AreEqual(paths[0], panel.NowPlayingChart?.Path);
                Assert.AreEqual(paths[2], player.Preloads.Single().Path);
                await panel.Next();
                CollectionAssert.AreEqual(new[] { paths[0], paths[2] }, player.Starts.ToArray());
                Assert.AreEqual(3, rows.SelectedIndex);
            }
            finally { completion.TrySetResult(); await panel.CloseForShutdown(); DisposeWorkspace(); }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>ロード不良後も送り元Aを固定し、Aotherは大小文字差も含め除外、別folderのBotherは採用します。同期開始例外と遅延Readyの試行列を同じ基準で確認します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Navigation_FolderSkipKeepsSuccessfulOriginAcrossInputFailures(bool nextInBadFolder, bool delayedReady)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            string root = workspace.RootDirectory;
            foreach (string folder in new[] { "A", "B", "C" }) { Directory.CreateDirectory(Path.Combine(root, folder)); }
            string[] paths = [Path.Combine(root, "A", "current.bms"), Path.Combine(root, "B", "bad.bms"),
                Path.Combine(root, nextInBadFolder ? "B" : "a", "other.bms"), Path.Combine(root, "C", "target.bms")];
            foreach (string path in paths) { File.WriteAllText(path, ""); }
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            File.WriteAllText(paths[1], "#BPM 120\n#RANDOM 2147483647\n");
            BMSFile.InvalidBmsFileException failure = Assert.ThrowsExactly<Ribbit.BMS.BMSFile.InvalidBmsFileException>(() => Ribbit.BMS.PlaybackChart.Load(paths[1]));
            FakeBmsPlayer player;
            if (delayedReady)
            {
                player = new FakeBmsPlayer
                {
                    Completion = completion.Task,
                    BeginOperation = path =>
                {
                    if (path == paths[1]) { entered.TrySetResult(); return new PlaybackStartOperation(ready.Task, completion.Task); }
                    return new PlaybackStartOperation(Task.CompletedTask, completion.Task);
                }
                };
            }
            else
            {
                player = new FakeBmsPlayer();
                player.BeforePlayStart = () => player.PlayStartException = player.Commands.Last() == "PlayStart:" + paths[1] ? failure : null;
            }
            int notices = 0;
            var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
            var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                new InMemoryPlaybackSettingsStore { FolderSkipPlay = true }, new FakePlaybackDialogService(), _ => notices++, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
            Task? navigation = null;
            try
            {
                await panel.StartAtIndex(0);
                navigation = panel.Next();
                if (delayedReady)
                {
                    await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, navigation, "navigation.folder-invalid-ready");
                    ready.TrySetException(failure);
                }
                await navigation;
                int target = nextInBadFolder ? 2 : 3;
                CollectionAssert.AreEqual(new[] { paths[0], paths[1], paths[target] },
                    player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).Select(command => command[10..]).ToArray());
                Assert.AreEqual(paths[target], panel.NowPlayingChart?.Path);
                Assert.AreEqual(1, notices);
            }
            finally
            {
                if (delayedReady) { ready.TrySetException(failure); }
                else { ready.TrySetResult(); }
                completion.TrySetResult();
                try { await (navigation ?? Task.CompletedTask); }
                finally { await panel.CloseForShutdown(); DisposeWorkspace(); }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>Repeatの先頭折返し不良を周回終端と誤認せず、手動・自然終了とも次の正常曲へ進み、全開始不良なら一巡だけで停止します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task Navigation_RepeatWrapContinuesAfterFirstInputFailureAndStopsAfterOneFailedCycle(bool natural, bool allInvalid)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string[] paths = CreateNavigationChartFiles(workspace, 3);
        var player = new FakeBmsPlayer();
        var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
        int notices = 0;
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore { RepeatPlay = true }, new FakePlaybackDialogService(), _ => notices++, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            await panel.StartAtIndex(2);
            player.BeforePlayStart = () => player.PlayStartException = allInvalid || player.Commands.Last() == "PlayStart:" + paths[0]
                ? new InvalidDataException("repeat input failed") : null;
            await panel.Next(natural ? player : null);
            CollectionAssert.AreEqual(allInvalid ? new[] { paths[2], paths[0], paths[1], paths[2] } : new[] { paths[2], paths[0], paths[1] },
                player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).Select(command => command[10..]).ToArray());
            Assert.AreEqual(allInvalid ? null : paths[1], panel.NowPlayingChart?.Path);
            Assert.AreEqual(allInvalid ? 3 : 1, notices);
        }
        finally { await panel.CloseForShutdown(); foreach (string path in paths) { File.Delete(path); } }
    }

    /// <summary>明示Startは同folderの指定曲を優先し、その入力不良後は直前の成功曲ではなく初期対象のfolderを固定して探索します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Navigation_ExplicitStartPrioritizesInitialRowAndKeepsItsFolderAfterFailure(bool invalid)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            string root = workspace.RootDirectory;
            foreach (string folder in new[] { "A", "B" }) { Directory.CreateDirectory(Path.Combine(root, folder)); }
            string[] paths = [Path.Combine(root, "A", "initial.bms"), Path.Combine(root, "A", "same.bms"), Path.Combine(root, "B", "previous.bms")];
            foreach (string path in paths) { File.WriteAllText(path, ""); }
            var player = new FakeBmsPlayer();
            var rows = new MainChartListViewModel { Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList() };
            int notices = 0;
            var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                new InMemoryPlaybackSettingsStore { FolderSkipPlay = true }, new FakePlaybackDialogService(), _ => notices++, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
            try
            {
                int previous = invalid ? 2 : 1;
                await panel.StartAtIndex(previous);
                player.BeforePlayStart = () => player.PlayStartException = invalid && player.Commands.Last() == "PlayStart:" + paths[0]
                    ? new InvalidDataException("initial input failed") : null;
                await panel.StartAtIndex(0);
                CollectionAssert.AreEqual(invalid ? new[] { paths[2], paths[0], paths[2] } : new[] { paths[1], paths[0] },
                    player.Commands.Where(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)).Select(command => command[10..]).ToArray());
                Assert.AreEqual(invalid ? paths[2] : paths[0], panel.NowPlayingChart?.Path);
                Assert.AreEqual(invalid ? 1 : 0, notices);
            }
            finally { await panel.CloseForShutdown(); DisposeWorkspace(); }
        }
        finally { DisposeWorkspace(); }
    }

    private sealed class NavigationPlaylistEntry : BMSTableEntry
    {
        internal NavigationPlaylistEntry(string name) { md5 = new string('a', 32); title = name; }
    }

    /// <summary>実queueへ一覧とidentityだけを提供し、行返却又は位置検索の境界で一度だけ並替えます。</summary>
    private sealed class ReorderingPlaybackRows(params object[] rows) : ArrayList(rows), ICustomTableSelectionIdentitySource
    {
        /// <summary>行を捕捉してから返すまでに、一度だけ実行する更新です。</summary>
        internal Action? AfterRowRead { get; set; }
        /// <summary>位置を計算してから返すまでに、一度だけ実行する更新です。</summary>
        internal Action? AfterIdentityLocated { get; set; }
        /// <summary>queueへ実際に返した行です。並替え後の添字から取り直しません。</summary>
        internal object? LastReturnedRow { get; private set; }

        /// <inheritdoc/>
        public override object? this[int index]
        {
            get
            {
                object? row = base[index];
                LastReturnedRow = row;
                Action? action = AfterRowRead;
                AfterRowRead = null;
                action?.Invoke();
                return row;
            }
            set => base[index] = value;
        }

        /// <inheritdoc/>
        public event EventHandler? SelectionUpdateStarting { add { } remove { } }
        /// <inheritdoc/>
        public event EventHandler? SelectionUpdateCompleted { add { } remove { } }
        /// <inheritdoc/>
        public object? GetSelectionIdentity(int index)
            => index >= 0 && index < Count ? GridRowResolver.GetPlaylistEntry(base[index]) : null;
        /// <inheritdoc/>
        public int IndexOfSelectionIdentity(object identity)
        {
            int index = -1;
            for (int candidate = 0; candidate < Count; candidate++)
            {
                if (ReferenceEquals(identity, GetSelectionIdentity(candidate))) { index = candidate; break; }
            }
            Action? action = AfterIdentityLocated;
            AfterIdentityLocated = null;
            action?.Invoke();
            return index;
        }
        /// <inheritdoc/>
        public bool SharesSelectionIdentityScope(ICustomTableSelectionIdentitySource other) => ReferenceEquals(this, other);
    }

    private sealed class PreviousNavigationQueue(
        IPlaybackChartQueue inner, TaskCompletionSource entered, ManualResetEventSlim release) : IPlaybackChartQueue
    {
        private int claimed;
        private int evaluated;
        internal bool Armed { get; set; }
        internal bool Released { get; private set; }
        public int Count => inner.Count;
        public int SelectedIndex { get => inner.SelectedIndex; set => inner.SelectedIndex = value; }
        public object GetRow(int index) => inner.GetRow(index);
        /// <inheritdoc/>
        public int IndexOfPlaybackItem(object locator, ChartFile chart) => inner.IndexOfPlaybackItem(locator, chart);
        /// <inheritdoc/>
        public PlaybackQueueItem CapturePlaybackItem(int index, object? expectedRow = null)
        {
            PlaybackQueueItem item = inner.CapturePlaybackItem(index, expectedRow);
            if (!Armed) { return item; }
            if (Interlocked.Increment(ref evaluated) > 24) { throw new InvalidOperationException("前曲候補探索が一巡の有限予算を超過しました。"); }
            if (index == 2 && Interlocked.Exchange(ref claimed, 1) == 0)
            {
                entered.TrySetResult();
                release.Wait();
                Released = true;
            }
            return item;
        }
    }

    private sealed class GatedPlaybackChartQueue(
        IPlaybackChartQueue inner, TaskCompletionSource entered, ManualResetEventSlim release, int gatedIndex = 1) : IPlaybackChartQueue
    {
        private int rowResolved;
        private int claimed;
        internal bool RowResolved => Volatile.Read(ref rowResolved) != 0;
        /// <summary>待機を掛ける期間だけを指定します。通常は常に有効です。</summary>
        internal bool Armed { get; set; } = true;
        public int Count => inner.Count;
        /// <summary>空選択の判定と停止受付の順序だけを制御します。通常は指定しません。</summary>
        internal Action? BeforeSelectedIndexRead { get; set; }
        public int SelectedIndex
        {
            get { BeforeSelectedIndexRead?.Invoke(); return inner.SelectedIndex; }
            set => inner.SelectedIndex = value;
        }
        /// <inheritdoc/>
        public int IndexOfPlaybackItem(object locator, ChartFile chart) => inner.IndexOfPlaybackItem(locator, chart);
        /// <inheritdoc/>
        public PlaybackQueueItem CapturePlaybackItem(int index, object? expectedRow = null)
        {
            PlaybackQueueItem item = inner.CapturePlaybackItem(index, expectedRow);
            ObserveResolution(index);
            return item;
        }
        public object GetRow(int index)
        {
            object row = inner.GetRow(index);
            ObserveResolution(index);
            return row;
        }
        private void ObserveResolution(int index)
        {
            if (Armed && index == gatedIndex && Interlocked.Exchange(ref claimed, 1) == 0)
            {
                entered.TrySetResult();
                release.Wait();
                Interlocked.Exchange(ref rowResolved, 1);
            }
        }
    }

    /// <summary>起動時の行と現在slotが違えば開始を捨て、同じslotに対象が戻った場合だけその譜面を再生することを確認します。</summary>
    [TestMethod]
    public void PlaybackPanel_RowActivationDropsRequestWhenQueueSlotChanged()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string expectedPath = workspace.GetPath("expectedPath.tmp");
        File.WriteAllBytes(expectedPath, []);
        string replacementPath = workspace.GetPath("replacementPath.tmp");
        File.WriteAllBytes(replacementPath, []);
        ChartFile expectedRow = (ChartTestValues.Empty() with { Path = expectedPath });
        ChartFile replacementRow = (ChartTestValues.Empty() with { Path = replacementPath });
        var player = new FakeBmsPlayer();
        var chartList = new MainChartListViewModel
        {
            Rows = new List<object> { replacementRow },
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(
            player,
            new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartList),
            new SettingsPlaybackSettingsStore(() => testSettings),
            new FakePlaybackDialogService(),
            _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        try
        {
            panel.ExecuteTableRowActivation(0, expectedRow).GetAwaiter().GetResult();

            Assert.IsFalse(player.Commands.Any(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
            Assert.IsNull(panel.NowPlayingChart);

            chartList.Rows[0] = expectedRow;
            panel.ExecuteTableRowActivation(0, expectedRow).GetAwaiter().GetResult();

            Assert.IsNotNull(panel.NowPlayingChart);
            Assert.AreEqual(expectedPath, panel.NowPlayingChart.Path);
            CollectionAssert.Contains(player.Commands.ToArray(), "PlayStart:" + expectedPath);
        }
        finally
        {
            File.Delete(expectedPath);
            File.Delete(replacementPath);
        }
    }

    /// <summary>利用者が指定したパネルの開閉・リピート・フォルダ送り・単曲モードを設定storeへ書き戻し、bindingと保存値の不一致を検出します。</summary>
    [TestMethod]
    public void PlaybackPanel_OwnsPersistedPanelAndPlaybackModeBindings()
    {
        PlayerPanelState originalPanelState = testSettings.PlayerPanelState;
        bool originalRepeat = testSettings.RepeatPlayMode;
        bool originalFolderSkip = testSettings.FolderSkipPlayMode;
        bool originalSingle = testSettings.SinglePlayMode;
        PlaybackPanelViewModel panel = CreatePanel(testSettings, new FakeBmsPlayer());
        try
        {
            panel.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
            panel.RepeatPlayMode = !originalRepeat;
            panel.FolderSkipPlayMode = !originalFolderSkip;
            panel.SinglePlayMode = !originalSingle;

            Assert.AreEqual(panel.PlayerPanelState, testSettings.PlayerPanelState);
            Assert.AreEqual(panel.RepeatPlayMode, testSettings.RepeatPlayMode);
            Assert.AreEqual(panel.FolderSkipPlayMode, testSettings.FolderSkipPlayMode);
            Assert.AreEqual(panel.SinglePlayMode, testSettings.SinglePlayMode);
        }
        finally
        {
            testSettings.PlayerPanelState = originalPanelState;
            testSettings.RepeatPlayMode = originalRepeat;
            testSettings.FolderSkipPlayMode = originalFolderSkip;
            testSettings.SinglePlayMode = originalSingle;
        }
    }

    /// <summary>実内蔵プレイヤーで曲替えや同じ譜面の再開始を行うと反復候補が消え、旧曲から捕捉した操作が同じアダプターの新曲へ届かないことを確認します。</summary>
    [TestMethod]
    public async Task PlaybackPanel_LoopCandidatesAreClearedOnChartSwitchAndStop()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "first.bms", 120, 4);
        string secondPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "second.bms", 120, 4);
        ChartFile first = ChartTestValues.Empty() with { Path = firstPath };
        ChartFile second = ChartTestValues.Empty() with { Path = secondPath };
        var rows = new MainChartListViewModel { Rows = new List<object> { first } };
        var dispatcher = new QueuedPlaybackUiDispatcher();
        var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true };
        var dialogs = new FakePlaybackDialogService();
        InternalBMSAutoPlayerSoundOnly player = PlaybackPracticeTestSupport.CreatePlayer();
        var panel = new PlaybackPanelViewModel(player, dispatcher,
            new MainChartListPlaybackQueue(rows), settings, dialogs, _ => Assert.Fail("再生失敗"), new ChartFileOperationSynchronizer());
        try
        {
            await panel.ExecuteTableRowActivation(0, first);
            dispatcher.RunAll();
            Assert.IsTrue(panel.CanSetLoopPoint);
            panel.TogglePause();
            Assert.IsTrue(panel.IsPaused);
            panel.RepeatPlayMode = true;
            panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(1);
            Assert.AreEqual(TimeSpan.FromSeconds(1), panel.CurrentlyPlayingTime);
            panel.SetLoopStartCommand.Execute();
            Assert.AreEqual(TimeSpan.FromSeconds(1), panel.LoopStart);
            panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(3);
            panel.SetLoopEndCommand.Execute();
            Assert.AreEqual(TimeSpan.FromSeconds(3), panel.LoopEnd);
            Assert.IsTrue(panel.CanToggleLoop);
            panel.IsPracticeLoopEnabled = true;
            Assert.IsTrue(panel.IsPracticeLoopEnabled);
            Assert.IsTrue(settings.RepeatPlay && settings.SinglePlay, "曲内反復を有効にしても一覧モードを変えません。");

            Action acceptedLoopEndSetting = player.CaptureLoopPointSetting(isStart: false)
                ?? throw new AssertFailedException("現曲の候補設定を捕捉できません。");
            // 次曲の事前準備を使わず、候補の寿命と通常の開始・停止だけを観測します。
            panel.RepeatPlayMode = false;
            rows.Rows = new List<object> { first, second };
            await panel.ExecuteTableRowActivation(1, second);
            acceptedLoopEndSetting();
            Assert.IsNull(player.GetPracticeState().LoopEnd, "旧曲の受付で捕捉した操作は、同じアダプターの新曲を変更しません。");
            dispatcher.RunAll();
            Assert.IsTrue(panel.CanSetLoopPoint);
            Assert.IsNull(panel.LoopStart);
            Assert.IsNull(panel.LoopEnd);
            Assert.IsFalse(panel.IsPracticeLoopEnabled);
            panel.SetLoopEndCommand.Execute();
            Assert.IsNotNull(panel.LoopEnd);

            Func<Task> stop = panel.AcceptStopPlayback();
            Assert.IsNull(panel.LoopEnd, "明示停止の受付で旧演奏の候補表示が消えます。");
            Assert.IsFalse(panel.CanSetLoopPoint);
            await stop();
            await panel.ExecuteTableRowActivation(1, second);
            dispatcher.RunAll();
            Assert.IsTrue(panel.CanSetLoopPoint);
            Assert.IsNull(panel.LoopStart);
            Assert.IsNull(panel.LoopEnd);
            Assert.IsFalse(settings.RepeatPlay);
            Assert.IsTrue(settings.SinglePlay);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
        }
        finally
        {
            await panel.StopPlayback();
            dispatcher.RunAll();
        }
    }

    /// <summary>反復OFFでA・Bを持つ内蔵演奏が単曲再生で自然終了すると、演奏の正常完了に続きパネルの候補表示と操作可否が消えます。</summary>
    [TestMethod]
    public async Task PlaybackPanel_LoopCandidatesAreClearedOnNaturalSinglePlayEnd()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "natural-end.bms", 120, 4);
        ChartFile chart = ChartTestValues.Empty() with { Path = path };
        var rows = new MainChartListViewModel { Rows = new List<object> { chart } };
        var dispatcher = new QueuedPlaybackUiDispatcher();
        var dialogs = new FakePlaybackDialogService();
        var panel = new PlaybackPanelViewModel(PlaybackPracticeTestSupport.CreatePlayer(), dispatcher,
            new MainChartListPlaybackQueue(rows), new InMemoryPlaybackSettingsStore { SinglePlay = true },
            dialogs, _ => Assert.Fail("再生失敗"), new ChartFileOperationSynchronizer());
        var receipt = new PlaybackInputReceipt();
        var removedStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var removedEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PropertyChangedEventHandler displayChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(PlaybackPanelViewModel.LoopStart) && panel.LoopStart == null) { removedStart.TrySetResult(); }
            if (e.PropertyName == nameof(PlaybackPanelViewModel.LoopEnd) && panel.LoopEnd == null) { removedEnd.TrySetResult(); }
            if (e.PropertyName == nameof(PlaybackPanelViewModel.HasNowPlayingChart) && !panel.HasNowPlayingChart) { stopped.TrySetResult(); }
        };
        panel.PropertyChanged += displayChanged;
        try
        {
            await panel.ExecuteTableRowActivation(0, chart, receipt: receipt);
            dispatcher.RunAll();
            Assert.IsNotNull(receipt.Start);
            Assert.IsTrue(panel.CanSetLoopPoint);
            panel.TogglePause();
            panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(1);
            panel.SetLoopStartCommand.Execute();
            panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(3);
            panel.SetLoopEndCommand.Execute();
            panel.CurrentlyPlayingTime = panel.CurrentlyPlayingDuration;
            Assert.AreEqual(TimeSpan.FromSeconds(1), panel.LoopStart);
            Assert.AreEqual(TimeSpan.FromSeconds(3), panel.LoopEnd);
            Assert.IsTrue(panel.CanToggleLoop);
            Assert.IsFalse(panel.IsPracticeLoopEnabled);
            Assert.IsTrue(panel.IsPaused);
            Assert.IsFalse(receipt.Start.Completion.IsCompleted, "曲末への手動シークだけでは、一時停止中の演奏は終わりません。");

            panel.TogglePause();
            await receipt.Start.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAll(removedStart.Task, removedEnd.Task, stopped.Task).WaitAsync(TimeSpan.FromSeconds(5));
            dispatcher.RunAll();
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsNull(panel.LoopStart);
            Assert.IsNull(panel.LoopEnd);
            Assert.IsFalse(panel.CanSetLoopPoint || panel.CanToggleLoop || panel.CanSeekPreviousMeasure || panel.CanSeekNextMeasure);
            Assert.IsFalse(panel.IsPracticeLoopEnabled);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
        }
        finally
        {
            panel.PropertyChanged -= displayChanged;
            await panel.StopPlayback();
            dispatcher.RunAll();
        }
    }

    /// <summary>内蔵再生はReadyで採用した曲の長さを確定します。同じプレイヤーで次曲へ移ると、旧曲長はUI通知の配送前後を問わず失効し、新曲長の表示が可能になっても、時刻指定とドラッグ開始の受付はReadyまで待ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlaybackPanel_AbsoluteSeekUsesOnlyTheIncomingChartDuration(bool queuedOldDuration)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = workspace.GetPath("first.bms");
        string secondPath = workspace.GetPath("second.bms");
        foreach (string path in new[] { firstPath, secondPath })
        {
            File.WriteAllText(path, "#PLAYER 1\n#TITLE seek duration\n#BPM 120\n#00011:00\n");
        }
        ChartFile first = ChartTestValues.Empty() with { Path = firstPath };
        ChartFile second = ChartTestValues.Empty() with { Path = secondPath };
        var rows = new MainChartListViewModel { Rows = new List<object> { first } };
        var firstDuration = TimeSpan.FromSeconds(120);
        var secondDuration = TimeSpan.FromSeconds(73);
        var previousReleaseEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePrevious = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStartEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecondStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult()
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new RecordingPlayerSettingsGateway(), runtime,
            autoPlayerFactory: path => path == firstPath
                ? new SeekDurationBmsAutoPlayer(path, firstDuration, beforeNextRelease: () =>
                {
                    previousReleaseEntered.SetResult();
                    releasePrevious.Task.GetAwaiter().GetResult();
                })
                : new SeekDurationBmsAutoPlayer(path, secondDuration, beforeStart: () =>
                {
                    secondStartEntered.SetResult();
                    releaseSecondStart.Task.GetAwaiter().GetResult();
                }));
        var dispatcher = new QueuedPlaybackUiDispatcher();
        var dialogs = new FakePlaybackDialogService();
        var panel = new PlaybackPanelViewModel(player, dispatcher, new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), dialogs, _ => Assert.Fail("再生失敗"), new ChartFileOperationSynchronizer());
        var firstReceipt = new PlaybackInputReceipt();
        var secondReceipt = new PlaybackInputReceipt();
        Task switching = Task.CompletedTask;
        try
        {
            await panel.ExecuteTableRowActivation(0, first, receipt: firstReceipt);
            Assert.AreEqual(firstDuration, player.Duration);
            if (!queuedOldDuration) { dispatcher.RunAll(); }
            else { Assert.IsTrue(dispatcher.PendingCount > 0, "初曲のUI通知を未配送のまま保持します。"); }
            Assert.AreEqual(firstDuration, panel.CurrentlyPlayingDuration, "Readyで初曲の曲長を確定します。");
            Assert.IsTrue(panel.CanSeekToPosition && panel.ShowSeekBar, "Ready後はUI通知の配送前後を問わずシークを受け付けます。");

            // 次曲を選ぶ前に先読みを開始させず、同じ実プレイヤーで通常の新規開始を行います。
            rows.Rows = new List<object> { first, second };
            panel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(PlaybackPanelViewModel.NowPlayingChart) || !ReferenceEquals(second, panel.NowPlayingChart))
                {
                    return;
                }

                Assert.AreEqual(firstDuration, player.Duration, "プレイヤーが旧曲を外す前に新曲が確定します。");
                Assert.IsFalse(panel.CanSeekToPosition, "新曲確定時に、パネルが旧曲長を使わなくなります。");
                dispatcher.RunAll();
                Assert.IsFalse(panel.CurrentlyPlayingDuration > TimeSpan.Zero, "旧曲長の通知を配送しても、新曲に曲長は入りません。");
                Assert.IsFalse(panel.CanSeekToPosition, "同じプレイヤーから遅れて届いた旧曲長も使いません。");
            };
            switching = panel.ExecuteTableRowActivation(1, second, receipt: secondReceipt);
            await TestUiDispatcherHost.AwaitNotificationAsync(previousReleaseEntered.Task, switching, "previous-release-entered");
            dispatcher.RunAll();
            Assert.IsFalse(panel.CanSeekToPosition);

            releasePrevious.SetResult();
            await TestUiDispatcherHost.AwaitNotificationAsync(secondStartEntered.Task, switching, "next-start-entered");
            dispatcher.RunAll();
            Assert.IsFalse(panel.IsPlaybackReady, "新曲の開始はまだ終わっていません。");
            Assert.AreEqual(secondDuration, panel.CurrentlyPlayingDuration);
            Assert.IsTrue(panel.CanSeekToPosition, "新曲の正の曲長はReady完了前から表示できます。");
            Assert.IsFalse(panel.ShowSeekBar, "曲長がわかっても、Ready前のシーク操作は無効です。");
            var seekTime = TimeSpan.FromSeconds(31);
            panel.CurrentlyPlayingTime = seekTime;
            Assert.AreEqual(TimeSpan.Zero, player.CurrentTime, "Ready前のシーク要求は実プレイヤーへ届きません。");
            panel.BeginSeekDrag();

            releaseSecondStart.SetResult();
            await switching;
            Assert.IsTrue(panel.IsPlaybackReady);
            Assert.AreEqual(secondDuration, panel.CurrentlyPlayingDuration);
            Assert.IsTrue(panel.ShowSeekBar);
            panel.CurrentlyPlayingTime = seekTime;
            Assert.AreEqual(seekTime, player.CurrentTime, "Ready後のシーク要求を実プレイヤーへ反映します。");
            Assert.IsTrue(panel.IsPlaying, "Ready前のドラッグ開始は、Ready後にも一時停止を起こしません。");
            panel.BeginSeekDrag();
            Assert.IsTrue(panel.IsPaused, "Ready後のドラッグ開始は、Ready前の要求に妨げられず一時停止します。");
            panel.EndSeekDrag();
            Assert.IsTrue(panel.IsPlaying, "ドラッグの終了で再開します。");
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
        }
        finally
        {
            releasePrevious.TrySetResult();
            releaseSecondStart.TrySetResult();
            try { await switching; }
            finally
            {
                panel.BeginShutdown();
                await panel.CloseForShutdown();
                await Task.WhenAll(firstReceipt.Start?.Completion ?? Task.CompletedTask,
                    secondReceipt.Start?.Completion ?? Task.CompletedTask);
                dispatcher.RunAll();
            }
        }
    }

    /// <summary>実内蔵プレイヤーの曲長通知を保ったまま、音声出力を使わず曲替えを所定の時点で保留します。</summary>
    private sealed class SeekDurationBmsAutoPlayer(
        string path, TimeSpan duration, Action? beforeStart = null, Action? beforeNextRelease = null, Action? beforePause = null)
        : BMSAutoPlayer(new BMSFile(path))
    {
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal override void LoadResources(Ribbit.BMS.AudioCandidateOrder candidateOrder, System.Threading.CancellationToken cancellationToken = default) => Duration = duration;

        public override Task Start()
        {
            beforeStart?.Invoke();
            return completion.Task;
        }

        public override void Pause()
        {
            beforePause?.Invoke();
            base.Pause();
        }

        internal override void DisposeBeforeNextSong()
        {
            try
            {
                beforeNextRelease?.Invoke();
                base.DisposeBeforeNextSong();
            }
            finally { completion.TrySetResult(); }
        }

        protected override void Dispose(bool disposing)
        {
            try { base.Dispose(disposing); }
            finally
            {
                if (disposing) { completion.TrySetResult(); }
            }
        }
    }

    /// <summary>稼働中の操作欄は現曲の方式に従い、停止後は起動せずに保留方式の項目を通知し、内蔵へ戻すと操作欄も戻ります。</summary>
    [TestMethod]
    public async Task PlaybackPanel_UsesPendingControlsOnlyAfterCurrentChartStops()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("chart.bms");
        File.WriteAllText(path, "#BPM 120");
        ChartFile chart = ChartTestValues.Empty() with { Path = path };
        var rows = new MainChartListViewModel { Rows = new List<object> { chart } };
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new FakeBmsPlayer { Duration = TimeSpan.FromSeconds(20), Completion = completion.Task };
        var starter = new RecordingExternalProgramStarter();
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(), _ => Assert.Fail("再生失敗"),
            new ChartFileOperationSynchronizer(), externalProgramLaunchGateway: starter.Gateway);
        string executable = workspace.GetPath("mBMplay.exe");
        File.WriteAllBytes(executable, []);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        panel.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);
        try
        {
            await panel.StartAtIndex(0);
            Assert.IsTrue(panel.IsPlaybackReady);
            player.Raise(nameof(IBMSPlayer.Duration));
            Assert.IsTrue(panel.CanSeekToPosition);
            var runtime = (ISettingsDialogPlaybackRuntimePort)panel;
            runtime.UseExternalProgramForNextPlayback(CreateExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, executable, "{filePath}"));

            Assert.IsTrue(panel.CanControlPlaybackSession);
            panel.PlaybackSpeed = 0.75d;
            panel.PlaybackPitch = -4;
            Assert.IsTrue(panel.CanSeekToPosition);
            Assert.IsTrue(panel.CanNavigatePlayback);
            Assert.IsFalse(panel.CanConfigureAutomaticPlayback, "別窓起動の保留中は自動の曲送りを設定できません。");
            Assert.AreEqual(0, player.CloseProcessCount);

            changed.Clear();
            await panel.StopPlayback();

            Assert.AreEqual(0, starter.Starts.Length, "停止だけでは保留した外部プログラムを起動しません。");
            Assert.IsFalse(panel.CanSeekToPosition);
            Assert.IsFalse(panel.IsPlaybackReady);
            Assert.IsTrue(panel.CanStopPlayback);
            Assert.IsFalse(panel.CanControlPlaybackSession);
            Assert.IsTrue(panel.CanNavigatePlayback);
            CollectionAssert.IsSubsetOf(new[]
            {
                nameof(PlaybackPanelViewModel.CanControlPlaybackSession), nameof(PlaybackPanelViewModel.CanSeekToPosition),
                nameof(PlaybackPanelViewModel.IsPlaybackReady)
            }, changed.ToArray());

            runtime.UsePlayerForNextPlayback(() => throw new AssertFailedException("設定の確定はファクトリを実行しません。"));
            Assert.IsTrue(panel.CanControlPlaybackSession);
            Assert.AreEqual((0.75d, -4d), (panel.PlaybackSpeed, panel.PlaybackPitch));
            Assert.AreEqual(0, starter.Starts.Length, "保留方式の確定・停止・取消では外部プログラムを起動しません。");
        }
        finally
        {
            completion.TrySetResult();
            panel.BeginShutdown();
            await panel.CloseForShutdown();
        }
    }

    /// <summary>画像設定の通知は画像とパネルの表示状態を更新し、操作可否の通知を混在させません。</summary>
    [TestMethod]
    public async Task PlaybackPanel_RefreshesImageBindingsAfterSettingsChange()
    {
        bool originalExternalPanelImage = testSettings.UseExternalPanelImage;
        string originalStagefilePath = testSettings.StagefilePath;
        PlaybackPanelViewModel panel = CreatePanel(testSettings, new FakeBmsPlayer());
        var changed = new HashSet<string>(StringComparer.Ordinal);
        panel.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);
        try
        {
            testSettings.UseExternalPanelImage = !originalExternalPanelImage;
            testSettings.StagefilePath = "playback-panel-stage.png";
            panel.NotifySettingsChanged();
            Assert.AreEqual(!originalExternalPanelImage, panel.UseExternalPanelImage);
            Assert.AreEqual("playback-panel-stage.png", panel.StagefilePath);
            CollectionAssert.IsSubsetOf(new[] { "PlayerPanelState", "UseExternalPanelImage", "StagefilePath" }, changed.ToArray());
            Assert.IsFalse(changed.Contains(nameof(PlaybackPanelViewModel.CanControlPlaybackSession)), "画像通知に操作可否の通知を混在させません。");
        }
        finally
        {
            panel.BeginShutdown();
            await panel.CloseForShutdown();
            testSettings.UseExternalPanelImage = originalExternalPanelImage;
            testSettings.StagefilePath = originalStagefilePath;
        }
    }

    /// <summary>実在する譜面の一覧を持つパネルを作り、開始と置換を利用者の開始入力から行えるようにします。</summary>
    private (PlaybackPanelViewModel Panel, string[] Paths) CreatePanelWithCharts(TestWorkspace workspace, FakeBmsPlayer player, int count,
        FakePlaybackDialogService? dialogs = null, IPlaybackUiDispatcher? dispatcher = null)
    {
        string[] paths = [.. Enumerable.Range(0, count).Select(index => workspace.GetPath($"panel-{index}.bms"))];
        foreach (string path in paths) { File.WriteAllBytes(path, []); }
        // 曲は同じフォルダに置くため、次曲への送りがフォルダ単位で飛ばされないようにします。
        testSettings.FolderSkipPlayMode = false;
        var rows = new MainChartListViewModel
        {
            Rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList(),
            SelectedIndex = 0
        };
        var panel = new PlaybackPanelViewModel(player, dispatcher ?? new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
            new SettingsPlaybackSettingsStore(() => testSettings), dialogs ?? new FakePlaybackDialogService(), _ => { },
            new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
        return (panel, paths);
    }

    /// <summary>実際の内蔵プレイヤーと音声出力を使わない曲で再生パネルを構成し、曲を通した一時停止の切替を数えます。</summary>
    private sealed class SeekDragScenario : IAsyncDisposable
    {
        private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        private readonly MainChartListViewModel rows;
        private readonly ChartFile[] charts;
        private int pauseToggleCount;

        private SeekDragScenario()
        {
            charts = [.. new[] { "first.bms", "second.bms" }.Select(name =>
            {
                string path = workspace.GetPath(name);
                File.WriteAllText(path, "#PLAYER 1\n#TITLE seek drag\n#BPM 120\n#00011:00\n");
                return ChartTestValues.Empty() with { Path = path };
            })];
            // 次曲の先読みは実音声資源を要するため、開始時の一覧は一曲にします。
            rows = new MainChartListViewModel { Rows = new List<object> { charts[0] } };
            var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
            {
                InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult()
            };
            Player = new InternalBMSAutoPlayerSoundOnly(new RecordingPlayerSettingsGateway(), runtime,
                autoPlayerFactory: path => new SeekDurationBmsAutoPlayer(path, TimeSpan.FromSeconds(120), beforePause: () =>
                {
                    Interlocked.Increment(ref pauseToggleCount);
                    if (PauseToggleException is { } failure) { throw failure; }
                }));
            Panel = new PlaybackPanelViewModel(Player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                new InMemoryPlaybackSettingsStore(), Dialogs, _ => Assert.Fail("想定外の譜面警告です。"), new ChartFileOperationSynchronizer());
        }

        internal PlaybackPanelViewModel Panel { get; }

        internal InternalBMSAutoPlayerSoundOnly Player { get; }

        internal FakePlaybackDialogService Dialogs { get; } = new();

        /// <summary>切替を数えた後に、曲から送出する失敗です。</summary>
        internal Exception? PauseToggleException { get; set; }

        internal int PauseToggleCount => Volatile.Read(ref pauseToggleCount);

        /// <summary>先頭の曲を再生中にし、シークを受け付ける状態で返します。</summary>
        internal static async Task<SeekDragScenario> StartAsync()
        {
            var scenario = new SeekDragScenario();
            try
            {
                await scenario.Panel.StartAtIndex(0);
                scenario.AssertAcceptsSeek();
                return scenario;
            }
            catch
            {
                await scenario.DisposeAsync();
                throw;
            }
        }

        /// <summary>二曲目を一覧へ加え、次の曲へ進みます。</summary>
        internal async Task NextAsync()
        {
            rows.Rows = charts.Cast<object>().ToList();
            await Panel.Next();
            Assert.AreEqual(charts[1].Path, Panel.NowPlayingChart?.Path);
            AssertAcceptsSeek();
        }

        /// <summary>同じ譜面を先頭から開始し直します。</summary>
        internal async Task RestartSameChartAsync()
        {
            await Panel.StartAtIndex(0);
            AssertAcceptsSeek();
        }

        private void AssertAcceptsSeek()
        {
            Assert.IsTrue(Panel.IsPlaying, "準備として曲を再生中にします。");
            Assert.IsTrue(Panel.ShowSeekBar, "シークを受け付ける状態でなければ、切替が起きないことを確認できません。");
        }

        public async ValueTask DisposeAsync()
        {
            PauseToggleException = null;
            try
            {
                Panel.BeginShutdown();
                await Panel.CloseForShutdown();
            }
            finally { workspace.Dispose(); }
        }
    }

    /// <summary>
    /// 再生中のシークのドラッグは最初の移動で一回だけ一時停止し、終了で一回だけ再開します。明示的な一時停止からのドラッグは切り替えません。
    /// </summary>
    /// <remarks>
    /// 移動ごとの切替、終了の重複による再度の切替、次のドラッグで止めない誤り、明示的な一時停止を終了で再開する誤りを検出します。
    /// ドラッグを伴わない終了がplayerを操作しないことも確認します。
    /// </remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SeekDragPausesOnceAndResumesOnceOnlyWhenItStartedWhilePlaying(bool explicitlyPaused)
    {
        await using SeekDragScenario scene = await SeekDragScenario.StartAsync();
        PlaybackPanelViewModel panel = scene.Panel;
        panel.EndSeekDrag();
        Assert.AreEqual(0, scene.PauseToggleCount, "ドラッグを伴わない終了はplayerを操作しません。");
        Assert.IsTrue(panel.IsPlaying);
        if (explicitlyPaused) { panel.TogglePause(); }
        int baseline = scene.PauseToggleCount;
        for (int cycle = 0; cycle < 2; cycle++)
        {
            for (int move = 0; move < 3; move++)
            {
                panel.BeginSeekDrag();
                panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(10 * (move + 1));
                Assert.AreEqual(TimeSpan.FromSeconds(10 * (move + 1)), scene.Player.CurrentTime, "ドラッグ中も位置を反映します。");
                Assert.IsTrue(panel.IsPaused, "ドラッグ中は一時停止です。");
                Assert.AreEqual(baseline + (explicitlyPaused ? 0 : 1), scene.PauseToggleCount, "移動を繰り返しても切替は一回です。");
            }
            for (int end = 0; end < 2; end++)
            {
                panel.EndSeekDrag();
                Assert.AreEqual(explicitlyPaused, panel.IsPaused);
                Assert.AreEqual(!explicitlyPaused, panel.IsPlaying);
                Assert.AreEqual(baseline + (explicitlyPaused ? 0 : 2), scene.PauseToggleCount, "終了が重複しても再開は一回です。");
            }
            baseline = scene.PauseToggleCount;
        }
        Assert.AreEqual(0, scene.Dialogs.PlaybackFailureNotificationCount);
    }

    /// <summary>
    /// シークのドラッグ中に曲の切替・停止・同じ譜面の再開始が起きた場合と、利用者が再生・一時停止を明示的に切り替えた場合は、
    /// 以降の移動とドラッグの終了で再生状態を切り替えません。
    /// </summary>
    /// <remarks>
    /// 「ドラッグで止めた」という記録だけで終了時に切り替える誤り、一時停止中なら再開する誤り、移動のたびに再生中なら止める誤りを検出します。
    /// </remarks>
    [TestMethod]
    [DataRow("Next")]
    [DataRow("NextThenPause")]
    [DataRow("Stop")]
    [DataRow("RestartSameChart")]
    [DataRow("RestartSameChartThenPause")]
    [DataRow("UserResume")]
    [DataRow("UserResumeThenPause")]
    [DataRow("PausedThenUserResume")]
    public async Task SeekDragEndKeepsStateAfterPlaybackTargetOrExplicitToggleChanges(string scenario)
    {
        await using SeekDragScenario scene = await SeekDragScenario.StartAsync();
        PlaybackPanelViewModel panel = scene.Panel;
        if (scenario == "PausedThenUserResume") { panel.TogglePause(); }
        panel.BeginSeekDrag();
        Assert.IsTrue(panel.IsPaused);
        switch (scenario)
        {
            case "Next":
                await scene.NextAsync();
                break;
            case "NextThenPause":
                await scene.NextAsync();
                panel.TogglePause();
                break;
            case "Stop":
                await panel.StopPlayback();
                break;
            case "RestartSameChart":
                await scene.RestartSameChartAsync();
                break;
            case "RestartSameChartThenPause":
                await scene.RestartSameChartAsync();
                panel.TogglePause();
                break;
            case "UserResume":
            case "PausedThenUserResume":
                panel.TogglePause();
                break;
            case "UserResumeThenPause":
                panel.TogglePause();
                panel.TogglePause();
                break;
            default:
                throw new AssertFailedException("未定義の条件です: " + scenario);
        }
        bool expectedPlaying = scenario is "Next" or "RestartSameChart" or "UserResume" or "PausedThenUserResume";
        bool expectedPaused = scenario is "NextThenPause" or "RestartSameChartThenPause" or "UserResumeThenPause";
        Assert.AreEqual(expectedPlaying, panel.IsPlaying, "準備した状態です。");
        Assert.AreEqual(expectedPaused, panel.IsPaused, "準備した状態です。");
        int toggles = scene.PauseToggleCount;

        panel.BeginSeekDrag();
        Assert.AreEqual(toggles, scene.PauseToggleCount, "同じドラッグの以降の移動では切り替えません。");
        for (int end = 0; end < 2; end++)
        {
            panel.EndSeekDrag();
            Assert.AreEqual(toggles, scene.PauseToggleCount, "ドラッグの終了で切り替えません。");
            Assert.AreEqual(expectedPlaying, panel.IsPlaying);
            Assert.AreEqual(expectedPaused, panel.IsPaused);
        }
        Assert.AreEqual(0, scene.Dialogs.PlaybackFailureNotificationCount);
    }

    /// <summary>
    /// 終了受付の後はシークのドラッグからplayerを操作せず、切替の失敗は例外を送出せずに元の例外を再生失敗として一回だけ通知します。
    /// </summary>
    /// <remarks>
    /// 終了受付の判定漏れ、入力イベントの呼出し元への例外の漏れ、別の例外への置換え、重複した終了での再試行を検出します。
    /// 失敗後の表示状態は契約に含めないため確認しません。
    /// </remarks>
    [TestMethod]
    [DataRow("AfterShutdown")]
    [DataRow("ShutdownDuringDrag")]
    [DataRow("BeginFails")]
    [DataRow("EndFails")]
    public async Task SeekDragDoesNotOperateAfterShutdownAndReportsToggleFailureOnce(string scenario)
    {
        await using SeekDragScenario scene = await SeekDragScenario.StartAsync();
        PlaybackPanelViewModel panel = scene.Panel;
        var failure = new InvalidOperationException("pause toggle failed");
        switch (scenario)
        {
            case "AfterShutdown":
                panel.BeginShutdown();
                panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(17);
                Assert.AreEqual(TimeSpan.Zero, scene.Player.CurrentTime, "終了受付の後は位置を変えません。");
                panel.BeginSeekDrag();
                panel.EndSeekDrag();
                Assert.AreEqual(0, scene.PauseToggleCount);
                Assert.AreEqual(0, scene.Dialogs.PlaybackFailureNotificationCount);
                break;
            case "ShutdownDuringDrag":
                panel.BeginSeekDrag();
                Assert.AreEqual(1, scene.PauseToggleCount);
                panel.BeginShutdown();
                panel.EndSeekDrag();
                panel.EndSeekDrag();
                Assert.AreEqual(1, scene.PauseToggleCount, "終了受付の後は再開しません。");
                Assert.AreEqual(0, scene.Dialogs.PlaybackFailureNotificationCount);
                break;
            case "BeginFails":
                scene.PauseToggleException = failure;
                panel.BeginSeekDrag();
                Assert.AreEqual(1, scene.PauseToggleCount);
                Assert.AreEqual(1, scene.Dialogs.PlaybackFailureNotificationCount);
                Assert.AreSame(failure, scene.Dialogs.LastPlaybackFailure);
                panel.BeginSeekDrag();
                panel.EndSeekDrag();
                panel.EndSeekDrag();
                Assert.AreEqual(1, scene.PauseToggleCount, "失敗した切替を、以降の移動と終了で再試行しません。");
                Assert.AreEqual(1, scene.Dialogs.PlaybackFailureNotificationCount);
                break;
            case "EndFails":
                panel.BeginSeekDrag();
                scene.PauseToggleException = failure;
                panel.EndSeekDrag();
                Assert.AreEqual(2, scene.PauseToggleCount);
                Assert.AreEqual(1, scene.Dialogs.PlaybackFailureNotificationCount);
                Assert.AreSame(failure, scene.Dialogs.LastPlaybackFailure);
                panel.EndSeekDrag();
                Assert.AreEqual(2, scene.PauseToggleCount, "失敗した再開を、重複した終了で再試行しません。");
                Assert.AreEqual(1, scene.Dialogs.PlaybackFailureNotificationCount);
                break;
            default:
                throw new AssertFailedException("未定義の条件です: " + scenario);
        }
    }

    private static ChartFile CreatePlaybackTargetChart(ChartFileKind kind, string path)
    {
        return new ChartFile(kind, path, "playback-port-hash", null, "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, null);
    }

    /// <summary>要求が待つUI配送を通知ごとに進め、配送に依存するTaskを先に待たず実終端へ合流します。</summary>
    private static async Task CompleteQueuedPlaybackUiAsync(Task operation, QueuedPlaybackUiDispatcher dispatcher)
    {
        while (!operation.IsCompleted)
        {
            await Task.WhenAny(operation, dispatcher.WaitForPendingActionsAsync(1));
            dispatcher.RunAll();
        }
        dispatcher.RunAll();
        await operation;
    }
}
