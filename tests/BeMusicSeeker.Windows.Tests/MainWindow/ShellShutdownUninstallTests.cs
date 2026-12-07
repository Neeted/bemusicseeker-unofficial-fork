using System.IO;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Wpf.ShellShutdownTestSupport;

namespace BeMusicSeeker.Tests;


public sealed partial class ShellShutdownWorkflowOwnerTests
{
    /// <summary>撤去の終了準備は実順位workerと共有受付の各終端を待ち、一回だけschemaを落とします。</summary>
    /// <remarks>Shellと同じ実スケジューラーで順位を起動します。LR2・未知schemaの保全はDBの撤去試験に分担します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Uninstall_WaitsForActualRankingWorkerAndAdmissionBeforeDroppingSchema(bool waitingForAdmission)
    {
        MainWindowViewModel viewModel = MainWindowViewModelTestFactory.Create();
        using SettingsDialogViewModel settings = viewModel.SettingDialog;
        ApplicationComposition composition = MainWindowViewModelTestFactory.GetComposition(viewModel);
        ApplicationDatabaseScope databaseScope = composition.DatabaseScope;
        await using var fixture = new IrStartupTestSupport.StartupFixture(databaseScope, composition.OperationAdmission);
        StartupBackgroundTaskSchedulerOwner scheduler = GetPrivateField<StartupBackgroundTaskSchedulerOwner>(
            viewModel, "startupBackgroundTaskScheduler");
        scheduler.Reset(false);
        fixture.Library.StartupBackgroundTaskScheduler = (name, reason, dependency, work) =>
            name == IrStartupTestSupport.StartupFixture.RankingTaskName && scheduler.Queue(name, reason, dependency, work);
        scheduler.MarkRequiredInitializationSchedulingComplete();
        scheduler.MarkPostInitializationSchedulingComplete();
        scheduler.Start();

        var dialogs = new FileDbReportRecordingDialogs();
        var store = new ActualUninstallStore(databaseScope);
        var uninstall = new ApplicationDataUninstallWorkflowOwner(dialogs, store);
        var waitForScheduler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waitForDatabase = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ShellShutdownWorkflowOwner owner = CreateDirectOwner(viewModel, restartFailureDialogs: dialogs, logShutdown: message =>
        {
            if (message == "wait_start target=startupBackgroundTasks") { waitForScheduler.TrySetResult(); }
            if (message == "wait_start target=lr2DbProcessLocks") { waitForDatabase.TrySetResult(); }
        });
        owner.AttachLibrary(fixture.Library);

        IDisposable? admission = null;
        Task<ShellShutdownWorkflowCompletionReceipt>? preparation = null;
        var releaseDatabase = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task databaseGate = Task.CompletedTask;
        try
        {
            await fixture.InitializeAsync();
            Task workerTerminal = scheduler.WaitForFullyIdleAsync();
            await TestUiDispatcherHost.AwaitNotificationAsync(fixture.FirstRankingStarted, workerTerminal, "撤去対象の実順位worker開始");
            Assert.AreEqual(2, CountOwnedTables());

            if (waitingForAdmission)
            {
                Assert.IsTrue(fixture.Library.OperationAdmission.TryEnter(out admission));
            }
            Assert.IsTrue(await owner.RequestApplicationDataUninstallAsync(uninstall, fixture.SongDbPath));
            Assert.IsFalse(await owner.RequestApplicationDataUninstallAsync(uninstall, fixture.SongDbPath));

            if (waitingForAdmission)
            {
                fixture.ReleaseRanking();
                await workerTerminal;
                Assert.IsFalse(fixture.Library.RankingRefreshRunning);
                Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
                Assert.AreEqual(2, CountOwnedTables());

                // 共有受付の次に進むDB待機を確実に観測できるよう、実DBのgateを短時間保持します。
                var databaseHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                databaseGate = ConcurrencyProbe.StartDedicated(() =>
                {
                    using IDisposable lease = databaseScope.EnterSong();
                    databaseHeld.TrySetResult();
                    releaseDatabase.Task.GetAwaiter().GetResult();
                });
                await TestUiDispatcherHost.AwaitNotificationAsync(databaseHeld.Task, databaseGate, "撤去前のDB gate保持");
                preparation = owner.RequestWindowCloseAsync();
                Assert.IsFalse(waitForDatabase.Task.IsCompleted, "共有受付を解放するまで次のDB待機に進みません。");
                Assert.IsFalse(preparation.IsCompleted);
                Assert.AreEqual(0, store.CallCount);

                admission?.Dispose();
                await TestUiDispatcherHost.AwaitNotificationAsync(waitForDatabase.Task, preparation, "共有受付解放後のDB待機");
                releaseDatabase.TrySetResult();
            }
            else
            {
                preparation = owner.RequestWindowCloseAsync();
                await TestUiDispatcherHost.AwaitNotificationAsync(waitForScheduler.Task, preparation, "実順位workerの終了待機");
                Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
                Assert.IsFalse(workerTerminal.IsCompleted);
                Assert.IsFalse(preparation.IsCompleted);
                Assert.AreEqual(0, store.CallCount);
                Assert.AreEqual(2, CountOwnedTables());
                fixture.ReleaseRanking();
                await workerTerminal;
            }

            Assert.IsTrue((await preparation).PreparationSucceeded);
            await owner.CompleteTerminalShutdownAsync();
            await owner.CompleteTerminalShutdownAsync();
            Assert.IsTrue(scheduler.IsFullyIdle);
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            Assert.AreEqual(1, store.CallCount);
            Assert.AreEqual(0, CountOwnedTables(), "実workerの終端後に撤去した順位schemaが再作成されません。");
        }
        finally
        {
            admission?.Dispose();
            fixture.ReleaseRanking();
            releaseDatabase.TrySetResult();
            await Task.WhenAll(preparation ?? Task.CompletedTask, databaseGate, scheduler.WaitForFullyIdleAsync());
        }

        int CountOwnedTables()
        {
            using LR2SongDBExtended read = databaseScope.OpenSongReadOnly(fixture.SongDbPath);
            return read.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('ir_data', 'install');");
        }
    }

    /// <summary>撤去失敗の通知が完了するまで終了せず、表示不能・通知例外でも停止済みownerを再開せず一回だけ終了します。</summary>
    [TestMethod]
    [DataRow("shown")]
    [DataRow("unshown")]
    [DataRow("throw")]
    public async Task Uninstall_FailureNotificationCompletesBeforeExitEvenWhenUnavailable(string notification)
    {
        MainWindowViewModel viewModel = MainWindowViewModelTestFactory.Create();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new FileDbReportRecordingDialogs { MessageHandler = _ => { entered.TrySetResult(); return release.Task; } };
        int exits = 0;
        var uninstall = new ApplicationDataUninstallWorkflowOwner(dialogs, new FailingUninstallStore());
        ShellShutdownWorkflowOwner owner = CreateDirectOwner(viewModel, restartFailureDialogs: dialogs, requestApplicationShutdown: () => exits++);
        Task? terminal = null;
        try
        {
            Assert.IsTrue(await owner.RequestApplicationDataUninstallAsync(uninstall, "captured.db"));
            await owner.RequestWindowCloseAsync();
            terminal = FinishAsync();
            await entered.Task;
            Assert.IsFalse(terminal.IsCompleted);
            Assert.AreEqual(0, exits);
            if (notification == "throw") { release.TrySetException(new InvalidOperationException("notification failed")); }
            else { release.TrySetResult(notification == "unshown" ? UiDialogResult.Failed(new InvalidOperationException("unshown")) : UiDialogResult.FromMessageBoxResult(System.Windows.MessageBoxResult.OK)); }
            await terminal;
            owner.RequestTerminalApplicationShutdown();
            Assert.AreEqual(1, exits);
            Assert.IsTrue(owner.IsShutdownRequested);
        }
        finally { release.TrySetResult(UiDialogResult.FromMessageBoxResult(System.Windows.MessageBoxResult.OK)); if (terminal != null) { await terminal; } viewModel.SettingDialog.Dispose(); }

        async Task FinishAsync() { await owner.CompleteTerminalShutdownAsync(); owner.RequestTerminalApplicationShutdown(); }
    }

    private sealed class ActualUninstallStore(ApplicationDatabaseScope databaseScope) : IApplicationDataUninstallStore
    {
        internal int CallCount { get; private set; }
        public void Uninstall(string songDbPath) { CallCount++; new Lr2ApplicationDataUninstallStore(databaseScope).Uninstall(songDbPath); }
    }
    private sealed class FailingUninstallStore : IApplicationDataUninstallStore
    {
        public void Uninstall(string songDbPath) => throw new IOException("store failed");
    }

}
