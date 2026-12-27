using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Components.Lr2SongDbSyncTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed partial class StartupLibraryInitializationWorkflowOwnerTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>読取りの両方を開始し、片側を保持したまま親が戻らないこと、譜面情報の失敗・取消を所属行の失敗で置換しないことを確認します。</summary>
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(true, true, true)]
    public async Task RequiredData_DrainsBothAndPreservesChartFailure(bool chartFailure, bool rowFailure, bool cancel)
    {
        var rows = new TaskCompletionSource<PlaylistEntriesHydrationLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var charts = new TaskCompletionSource<RequiredChartInfoHydrationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new PlaylistEntriesHydrationOwner.StartupRead(7, 0, rows.Task, () => false);
        var rowError = new IOException("rows");
        var chartError = new IOException("charts");
        var prepared = new RequiredChartInfoHydrationResult(true, 3, 1, new(1, 1, "chart_info_hydration", 1));
        bool rowsStarted = false, chartsStarted = false;
        // 譜面側の失敗を同期的に確定させ、親のfinallyが所属行を待たない誤りを継続の実行順によらず検出する。
        if (chartFailure)
        {
            if (cancel) { charts.SetCanceled(); }
            else { charts.SetException(chartError); }
        }
        Task<(RequiredChartInfoHydrationResult ChartInfo, PlaylistEntriesHydrationOwner.StartupRead Entries)> operation = StartupLibraryInitializationWorkflowOwner.PrepareRequiredDataAsync(true,
            () => { rowsStarted = true; return read; }, () => { chartsStarted = true; return charts.Task; });
        try
        {
            Assert.IsTrue(rowsStarted && chartsStarted);
            Assert.IsFalse(operation.IsCompleted);
            if (rowFailure) { rows.SetException(rowError); }
            else { rows.SetResult(new()); }
            if (!chartFailure)
            {
                Assert.IsFalse(operation.IsCompleted);
                charts.SetResult(prepared);
                (RequiredChartInfoHydrationResult ChartInfo, PlaylistEntriesHydrationOwner.StartupRead Entries) result = await operation;
                Assert.AreSame(prepared, result.ChartInfo);
                Assert.AreSame(read, result.Entries);
                if (rowFailure)
                {
                    // 前段の成功を経て、初めて所属行の反映位置で読取り失敗になる。
                    var table = new BMSTable { playlist_id = 1 };
                    table.MarkEntriesNotLoaded();
                    using var scope = TestDatabaseScope.Create();
                    var hydration = new PlaylistEntriesHydrationOwner(new PlaylistPersistenceRepository(scope.DatabaseScope, scope.SongDbPath),
                        () => new(7, [table]), () => false, _ => { });
                    Assert.AreEqual(PlaylistEntriesLoadState.NotLoaded, table.PlaylistEntriesLoadState);
                    Assert.AreSame(rowError, await Assert.ThrowsExactlyAsync<IOException>(
                        () => hydration.HydrateAsync("Initialize", startupRead: result.Entries)));
                    Assert.AreEqual(PlaylistEntriesLoadState.Failed, table.PlaylistEntriesLoadState);
                    Assert.IsFalse(hydration.PlaylistEntriesHydrationRunning);
                    Assert.AreEqual(0, hydration.PlaylistEntriesHydrationCompletedVersion);
                }
            }
            else if (cancel) { await Assert.ThrowsAsync<OperationCanceledException>(() => operation); }
            else { Assert.AreSame(chartError, await Assert.ThrowsExactlyAsync<IOException>(() => operation)); }
        }
        finally
        {
            charts.TrySetResult(prepared);
            rows.TrySetResult(new());
            await ((Task)operation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>通常起動以外は先読みを呼ばず、空・既読込表も準備対象にしません。未読込表の世代交代と終了では旧結果を代入せず進捗を解放します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StartupEntries_RejectsStaleReadAndReleasesProgress(bool shutdown)
    {
        (RequiredChartInfoHydrationResult ChartInfo, PlaylistEntriesHydrationOwner.StartupRead Entries) sequential = await StartupLibraryInitializationWorkflowOwner.PrepareRequiredDataAsync(false,
            () => throw new AssertFailedException("明示開始で先読みしました。"),
            () => Task.FromResult(new RequiredChartInfoHydrationResult(true, 0, 0, new(1, 1, "chart_info_hydration", 1))));
        Assert.IsNull(sequential.Entries);
        using var scope = TestDatabaseScope.Create();
        PlaylistPersistenceRepository.EnsureSchema(scope.DatabaseScope, scope.SongDbPath);
        var repository = new PlaylistPersistenceRepository(scope.DatabaseScope, scope.SongDbPath);
        var table = new BMSTable { playlist_id = 10 };
        long generation = 7;
        bool stopping = false;
        List<BMSTable> tables = [];
        List<bool> progress = [];
        var owner = new PlaylistEntriesHydrationOwner(repository, () => new(generation, tables), () => false, _ => { })
        {
            RequestProgressReporter = (_, running) => progress.Add(running)
        };
        Assert.IsNull(owner.BeginStartupRead(() => stopping));
        tables.Add(table);
        Assert.IsTrue(table.ArePlaylistEntriesLoaded);
        Assert.IsNull(owner.BeginStartupRead(() => stopping));
        table.MarkEntriesNotLoaded();
        PlaylistEntriesHydrationOwner.StartupRead read = owner.BeginStartupRead(() => stopping);
        Assert.IsNotNull(read);
        await read.Rows;
        Assert.IsFalse(table.ArePlaylistEntriesLoaded);
        Assert.AreEqual(0, owner.PlaylistEntriesHydrationRequestedVersion);
        if (shutdown) { stopping = true; }
        else { generation++; }
        Task operation = owner.HydrateAsync("Initialize", startupRead: read);
        if (shutdown) { await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => operation); }
        else { await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => operation); }
        Assert.AreEqual(PlaylistEntriesLoadState.NotLoaded, table.PlaylistEntriesLoadState);
        Assert.IsFalse(owner.PlaylistEntriesHydrationRunning);
        Assert.AreEqual(0, owner.PlaylistEntriesHydrationCompletedVersion);
        CollectionAssert.AreEqual(new[] { true, false }, progress);
        Assert.AreEqual(0, scope.DatabaseScope.ActiveConnectionCount);
    }

    /// <summary>バックアップ・修復・完了案内の独立した通知を全て試み、表示のIO失敗と所有していない取消しを初期化へ再送出しません。</summary>
    /// <remarks>Windowを作らず、実通知管理主体と表示依存だけを用います。失敗位置と例外種類を変えて後続通知の欠落も検査します。</remarks>
    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1, false)]
    [DataRow(0, true)]
    [DataRow(1, true)]
    public async Task CompletionNotifications_FailurePreservesIndependentNotices(int failureIndex, bool unownedCancellation)
    {
        using var gate = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(databaseScope, new BmsDatabaseLoadOptions(true, true, true), gate);
        var messages = new List<string>();
        var dialogs = new StartupCompletionTestFixture.CompletionDialogs
        {
            MessageObservedAsync = request =>
            {
                messages.Add(request.MessageBoxText);
                return messages.Count - 1 == failureIndex
                    ? Task.FromException(unownedCancellation ? new OperationCanceledException("notification cancelled") : new IOException("notification unavailable"))
                    : Task.CompletedTask;
            }
        };
        var repairFailure = new IOException("repair failed");
        var repair = new LeapYearFolderRepairNotification(true, [("failed-folder", repairFailure)]);
        var backup = new UiMessageRequest("backup", "test", UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK);

        await owner.PresentCompletionNotificationsAsync(repair, true, true, dialogs, () => false, () => true, [backup]);

        CollectionAssert.AreEqual(new[]
        {
            "backup",
            string.Format(Resources.Error_FailedToChangeDate, repairFailure.Message) + Environment.NewLine + "failed-folder",
            Resources.Warn_LR2LeapYearBugDetected,
            Resources.Warning_LR2RootPathNotSet,
            Resources.Msg_init_completed
        }, messages);
        Assert.AreEqual(0, dialogs.ConfirmationCount, "事後通知の局所化で事前の承認を代替しません。");
    }

    /// <summary>
    /// 条件：必須出力が止めた表（出力先が重なる二表、未登録の追加基点を使う二表）を、親受付の解放後の完了案内へ渡す。
    /// 期待結果：理由ごとに最大一件、警告（Exclamation・見出し「警告」）で通知する。未登録の追加基点は既存の文言を表ごとに整形して一件へまとめ、出力先が重なる表は導入文と「表名: 出力先」の行の一覧を一件にまとめる。警告はルート未設定の警告の後、LR2の失敗・初回案内の前に出す。止めた表がなければ警告しない。
    /// 検出する誤り：表ごとに通知を重ねる誤り、理由の取り違え、警告の重大度・見出しの誤り、一覧の省略、止めた表がないときの空の通知。
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CompletionNotifications_PresentStoppedOutputsOncePerReason(bool hasStoppedOutputs)
    {
        using var gate = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(databaseScope, new BmsDatabaseLoadOptions(true, true, true), gate);
        var requests = new List<UiMessageRequest>();
        var dialogs = new StartupCompletionTestFixture.CompletionDialogs
        {
            MessageObservedAsync = request => { requests.Add(request); return Task.CompletedTask; }
        };
        IReadOnlyList<PlaylistStoppedOutput> stopped = hasStoppedOutputs
            ?
            [
                new("Table A", @"C:\Out\Shared", PlaylistOutputStopReason.Collision),
                new("Orphan 1", null, PlaylistOutputStopReason.UnregisteredBase, "Missing1"),
                new("Table B", @"C:\Out\Shared\Sub", PlaylistOutputStopReason.Collision),
                new("Orphan 2", null, PlaylistOutputStopReason.UnregisteredBase, "Missing2")
            ]
            : [];

        await owner.PresentCompletionNotificationsAsync(null, true, true, dialogs, () => false, () => true, stoppedOutputs: stopped);

        string[] expectedMessages = hasStoppedOutputs
            ?
            [
                Resources.Warning_LR2RootPathNotSet,
                string.Format(Resources.Warn_UnregisteredCustomFolderOutputBase, "Orphan 1", "Missing1") + Environment.NewLine
                    + string.Format(Resources.Warn_UnregisteredCustomFolderOutputBase, "Orphan 2", "Missing2"),
                Resources.Warn_PlaylistOutputOverlapStopped + Environment.NewLine + Environment.NewLine
                    + @"Table A: C:\Out\Shared" + Environment.NewLine + @"Table B: C:\Out\Shared\Sub",
                Resources.Msg_init_completed
            ]
            : [Resources.Warning_LR2RootPathNotSet, Resources.Msg_init_completed];
        CollectionAssert.AreEqual(expectedMessages, requests.Select(request => request.MessageBoxText).ToArray());
        if (hasStoppedOutputs)
        {
            foreach (UiMessageRequest request in requests.Skip(1).Take(2))
            {
                Assert.AreEqual(Resources.Warning, request.Caption);
                Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, request.Icon);
            }
        }
    }

    /// <summary>通知待機後に終了または新要求が先着した場合は、それ以降の旧要求の案内を開始しません。</summary>
    /// <remarks>表示は実Taskで待ち、終了だけを取消しとして区別します。新要求では旧要求を静穏に終えます。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CompletionNotifications_ShutdownOrStaleRequestStopsSubsequentNotices(bool shutdown)
    {
        using var gate = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(databaseScope, new BmsDatabaseLoadOptions(true, true, true), gate);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        bool stopped = false;
        var dialogs = new StartupCompletionTestFixture.CompletionDialogs
        {
            MessageObservedAsync = _ => { count++; entered.TrySetResult(); return release.Task; }
        };
        Task operation = owner.PresentCompletionNotificationsAsync(null, true, true, dialogs,
            () => stopped && shutdown, () => !stopped || shutdown);
        try
        {
            await Task.WhenAny(entered.Task, operation);
            Assert.IsTrue(entered.Task.IsCompleted);
            Assert.IsFalse(operation.IsCompleted);
            stopped = true;
            release.TrySetResult();
            if (shutdown) { await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => operation); }
            else { await operation; }
            Assert.AreEqual(1, count);
        }
        finally
        {
            release.TrySetResult();
            try { await operation; }
            catch (OperationCanceledException) when (shutdown && stopped) { }
        }
    }

    /// <summary>
    /// 条件：管理一時領域の確定結果がフォールバック、フォールバックなし、確定の保留のいずれかで、完了通知を繰り返し・現行でない要求で呼ぶ。
    /// 期待結果：フォールバックのときだけ、警告（見出し「警告」・Exclamation）の本文に指定フォルダー・実効ルート・原因を含めてプロセスにつき1回だけ表示する。
    /// 現行でない要求では消費せず次の現行の完了で表示し、確定が未完了の間は待ち、フォールバックなしでは表示しない。
    /// 検出する誤り：原因・場所の欠落、繰返しの再表示、現行でない要求での消費、フォールバックなしでの表示、確定結果を待たない表示。
    /// </summary>
    [TestMethod]
    public async Task CompletionNotifications_PresentTemporaryDirectoryFallbackOncePerProcess()
    {
        using var gate = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(databaseScope, new BmsDatabaseLoadOptions(true, true, true), gate);
        var requests = new List<UiMessageRequest>();
        var dialogs = new StartupCompletionTestFixture.CompletionDialogs
        {
            MessageObservedAsync = request => { requests.Add(request); return Task.CompletedTask; }
        };
        var cause = new IOException("cause-" + Guid.NewGuid().ToString("N"));
        var pending = new TaskCompletionSource<BeMusicSeeker.Runtime.TemporaryDirectoryResolution>(TaskCreationOptions.RunContinuationsAsynchronously);
        string Warnings() => string.Join("|", requests.Where(request => request.Caption == Resources.Warning).Select(request => request.MessageBoxText));

        // 確定が未完了の間は、通知は結果を待つ。
        bool current = false;
        Task waiting = owner.PresentCompletionNotificationsAsync(null, false, false, dialogs, () => false, () => current, temporaryDirectoryResolution: pending.Task);
        Assert.IsFalse(waiting.IsCompleted);
        Assert.AreEqual(0, requests.Count);

        // 待っていた要求が確定の完了時点で現行でなければ、表示せず消費もしない。
        pending.SetResult(new BeMusicSeeker.Runtime.TemporaryDirectoryResolution(@"D:\Configured Folder", @"C:\Default Root", cause));
        await waiting;
        await owner.PresentCompletionNotificationsAsync(null, false, false, dialogs, () => false, () => false, temporaryDirectoryResolution: pending.Task);
        Assert.AreEqual(0, requests.Count, "現行でない要求では表示しない。");

        await owner.PresentCompletionNotificationsAsync(null, false, false, dialogs, () => false, () => true, temporaryDirectoryResolution: pending.Task);
        await owner.PresentCompletionNotificationsAsync(null, false, false, dialogs, () => false, () => true, temporaryDirectoryResolution: pending.Task);

        UiMessageRequest warning = requests.Single();
        Assert.AreEqual(Resources.Warning, warning.Caption);
        Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, warning.Icon);
        StringAssert.Contains(warning.MessageBoxText, @"D:\Configured Folder");
        StringAssert.Contains(warning.MessageBoxText, @"C:\Default Root");
        StringAssert.Contains(warning.MessageBoxText, cause.Message);

        // フォールバックなしでは、新しい管理主体でも表示しない。
        var other = new StartupLibraryInitializationWorkflowOwner(databaseScope, new BmsDatabaseLoadOptions(true, true, true), gate);
        requests.Clear();
        await other.PresentCompletionNotificationsAsync(null, false, false, dialogs, () => false, () => true,
            temporaryDirectoryResolution: Task.FromResult(new BeMusicSeeker.Runtime.TemporaryDirectoryResolution(null, @"C:\Default Root", null)));
        Assert.AreEqual(string.Empty, Warnings());
        Assert.AreEqual(0, requests.Count);
    }

    /// <summary>
    /// 保証：初期化gateの権限を重複解放しても一度だけ返却し、待っていた次の初期化へ直ちに引き渡す。
    /// </summary>
    [TestMethod]
    public async Task GateLease_ReleasesExactlyOnceAndAllowsImmediateNextAcquire()
    {
        using var gate = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(databaseScope, new BmsDatabaseLoadOptions(true, true, true), gate);
        StartupLibraryInitializationGateLease first = await owner.AcquireGateAsync();
        Task<StartupLibraryInitializationGateLease> secondAcquire = owner.AcquireGateAsync();

        Assert.AreEqual(0, gate.CurrentCount);
        Assert.IsFalse(secondAcquire.IsCompleted);

        first.Dispose();
        first.Dispose();

        using StartupLibraryInitializationGateLease second =
            await secondAcquire;
        Assert.AreEqual(0, gate.CurrentCount);
        second.Dispose();
        Assert.AreEqual(1, gate.CurrentCount);
    }

    /// <summary>
    /// 保証：必須プレイリストの完了通知で待機を終える一方、独立した導入推定準備完了を先に公開しない。
    /// </summary>
    [TestMethod]
    public async Task StartupReadiness_TracksRequiredCompletionIndependentlyFromInstallEstimation()
    {
        var coordinator = new StartupReadinessCoordinator();
        coordinator.BeginPlaylistInitialization("test");
        Task readiness = coordinator.WaitForRequiredPlaylistReadinessAsync();
        Assert.IsFalse(readiness.IsCompleted);
        coordinator.MarkRequiredPlaylistReady();
        await readiness;
        Assert.IsTrue(coordinator.IsRequiredPlaylistReady);
        Assert.IsFalse(coordinator.IsInstallEstimationReady);
    }

    /// <summary>
    /// 保証：終了取消のcallbackが失敗しても他callbackと必須・導入推定の待機を終端させ、元のcallback失敗を保持する。
    /// </summary>
    [TestMethod]
    public async Task StartupReadiness_ShutdownTerminalizesWaitersDespiteCallbackFailure()
    {
        var coordinator = new StartupReadinessCoordinator();
        coordinator.BeginPlaylistInitialization("test");
        Task capturedRequiredReadiness = coordinator.RequiredPlaylistReadiness;
        Task capturedInstallEstimationReadiness = coordinator.InstallEstimationReadiness;
        Task readinessWaiter = coordinator.WaitForRequiredPlaylistReadinessAsync();
        var cancellationCallbackFailure = new InvalidOperationException("shutdown cancellation callback failed");
        bool callbackAfterFailureRan = false;
        using CancellationTokenRegistration callbackAfterFailure = coordinator.ShutdownToken.Register(() => callbackAfterFailureRan = true);
        using CancellationTokenRegistration failingCallback = coordinator.ShutdownToken.Register(() => throw cancellationCallbackFailure);
        AggregateException shutdownFailure = Assert.ThrowsExactly<AggregateException>(() => coordinator.RequestShutdown("test"));
        Assert.AreSame(cancellationCallbackFailure, shutdownFailure.Flatten().InnerExceptions[0]);
        Assert.IsTrue(callbackAfterFailureRan);
        Assert.IsTrue(capturedRequiredReadiness.IsCanceled);
        Assert.IsTrue(capturedInstallEstimationReadiness.IsCanceled);
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => readinessWaiter);
    }

    /// <summary>
    /// 保証：プレイリスト初期化の失敗は元の例外で待機側へ伝わり、失敗した必須処理を準備完了として公開しない。
    /// </summary>
    [TestMethod]
    public async Task StartupReadiness_FailedInitializationPreservesOriginalFailure()
    {
        var coordinator = new StartupReadinessCoordinator();
        coordinator.BeginPlaylistInitialization("test");
        Task readinessWaiter = coordinator.WaitForRequiredPlaylistReadinessAsync();
        var failure = new InvalidOperationException("playlist initialization failed");
        coordinator.FailRequiredPlaylistReadiness(failure);
        Exception observed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => readinessWaiter);
        Assert.AreSame(failure, observed);
        Assert.IsFalse(coordinator.IsRequiredPlaylistReady);
    }

    /// <summary>
    /// 保証：初期化の継続処理が失敗すると元例外をAggregateExceptionへ保持し、完了待ちだけで成功扱いしない。
    /// </summary>
    [TestMethod]
    public void InitializationService_RunInitialization_PropagatesContinuationFailure()
    {
        var service = new BmsLibraryInitializationService();
        using var semaphore = new SemaphoreSlim(1, 1);
        var failure = new InvalidOperationException("initialization continuation failed");

        AggregateException exception = Assert.ThrowsExactly<AggregateException>(() =>
            service.RunInitialization(
                [
                    () =>
                    {
                        try
                        {
                            throw failure;
                        }
                        finally
                        {
                            semaphore.Release();
                        }
                    }
                ],
                semaphore,
                loadSavedData: null,
                applyFilesAndProjection: null));

        Assert.AreSame(failure, exception.InnerException);
    }
}
