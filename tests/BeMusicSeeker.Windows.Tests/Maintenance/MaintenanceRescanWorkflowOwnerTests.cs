using System.IO;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Components.MaintenanceRescanWorkflowOwnerTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Windows.Library")]
public sealed class MaintenanceRescanWorkflowOwnerTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>
    /// ライブラリ不在の要求は通知せず未開始で返す。自分の実行中の新規要求は確認を出さずに受付使用中の警告を一度だけ表示して受付使用中を返し、
    /// 先行の実行は継続する。対象のないworker起動、重複実行、自分の実行中の黙った拒否を検出する。
    /// </summary>
    [TestMethod]
    public async Task RequestStartAsync_UnavailableIsSilentAndOwnActiveRunWarnsOnce()
    {
        using var release = new ManualResetEventSlim(false);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        var dialogs = new AcceptedDialogService();
        owner = new ChartMaintenanceWorkflowOwner(
            (current, progress, token, capability, readFailures) =>
            {
                started.TrySetResult(true);
                release.Wait();
                return new MaintenanceWorkflowResult();
            },
            action => Task.Factory.StartNew(
                action,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default),
            action => action(),
            dialogs: dialogs);
        try
        {
            MaintenanceRescanStartResult unavailable = await owner.RequestStartAsync();
            Assert.AreEqual(MaintenanceRescanStartStatus.NotStarted, unavailable.Status);
            Assert.AreEqual(0, dialogs.Messages.Count);

            try
            {
                owner.AttachLibrary(CreateLibrary(root, "song.db"));
                MaintenanceRescanStartResult startedResult = await owner.RequestStartAsync();
                Assert.AreEqual(MaintenanceRescanStartStatus.Started, startedResult.Status);
                await TestUiDispatcherHost.AwaitNotificationAsync(started.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.started");
                int confirmationsBeforeActive = dialogs.ConfirmationCalls;
                MaintenanceRescanStartResult active = await owner.RequestStartAsync();
                Assert.AreEqual(MaintenanceRescanStartStatus.RejectedBusy, active.Status);
                Assert.IsNull(active.Failure);
                Assert.AreEqual(confirmationsBeforeActive, dialogs.ConfirmationCalls, "使用中の要求では確認を表示しません。");
                AssertSingleBusyWarning(dialogs);
                Assert.IsTrue(owner.IsActive, "先行の実行を取り消しません。");
                release.Set();
                await owner.WaitForIdleAsync();
            }
            finally
            {
                release.Set();
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                release.Set();
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 初期・途中・終端の進捗を完了receiptより先に公開し、更新結果と件数を保持して、終端進捗の欠落や順序逆転を検出する。
    /// </summary>
    [TestMethod]
    public async Task Start_PublishesTerminalProgressBeforeCompletion()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var events = new List<string>();
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            MaintenanceRescanCompletionReceipt receipt = null!;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) =>
                {
                    progress(new MaintenanceWorkflowProgress
                    {
                        TotalCount = 3,
                        ProcessedCount = 1,
                        EvaluatedCount = 1,
                        CurrentPath = "first.bms"
                    });
                    return new MaintenanceWorkflowResult
                    {
                        HasUpdates = true,
                        CheckedFileCount = 3
                    };
                },
                action =>
                {
                    action();
                    return Task.CompletedTask;
                },
                action => action(),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);
            owner.ProgressChanged += progress =>
            {
                lock (events)
                {
                    events.Add(progress.IsCompleted
                        ? "terminal"
                        : progress.ProcessedCount == 0 ? "initial" : "progress");
                }
            };
            owner.CompletionPublished += publishedReceipt =>
            {
                receipt = publishedReceipt;
                lock (events)
                {
                    events.Add("completion");
                }
                completion.TrySetResult(true);
            };

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(completion.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.completion");
            await owner.WaitForIdleAsync();
            CollectionAssert.AreEqual(
                new[] { "initial", "progress", "terminal", "completion" },
                events.ToArray());
            Assert.IsNotNull(receipt);
            Assert.IsTrue(receipt.Result.HasUpdates);
            Assert.AreEqual(3, receipt.Result.CheckedFileCount);
            Assert.IsFalse(receipt.Canceled);
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 到達済みの再走査を保持中は二件目を拒否し、解放後に完了通知と実終端を回収して、同時実行を検出する。
    /// </summary>
    [TestMethod]
    public async Task Start_RejectsDuplicateWhileTheCurrentRunIsActive()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        using var release = new ManualResetEventSlim(false);
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) =>
                {
                    started.TrySetResult(true);
                    release.Wait();
                    return new MaintenanceWorkflowResult { Canceled = token.IsCancellationRequested };
                },
                action => Task.Factory.StartNew(
                    action,
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default),
                action => action(),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);
            owner.CompletionPublished += _ => completed.TrySetResult(true);

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(started.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.started");
            Assert.IsFalse(await StartConfirmed(owner), "A second request must not overlap the active rescan.");
            release.Set();
            await TestUiDispatcherHost.AwaitNotificationAsync(completed.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.completed");
            await owner.WaitForIdleAsync();
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                release.Set();
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 実行中のCancelで即時に取消表示へ切替え、workerの取消tokenと完了receiptを一致させ、取消後の未取消進捗を検出する。
    /// </summary>
    [TestMethod]
    public async Task Cancel_CancelsLiveRunAndPublishesCanceledCompletion()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        using var release = new ManualResetEventSlim(false);
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool canceledProgressReceived = false;
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool tokenWasCanceled = false;
            bool receiptWasCanceled = false;
            bool uncanceledProgressAfterCancel = false;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) =>
                {
                    started.TrySetResult(true);
                    release.Wait();
                    tokenWasCanceled = token.IsCancellationRequested;
                    progress(new MaintenanceWorkflowProgress
                    {
                        TotalCount = 3,
                        ProcessedCount = 2,
                        CurrentPath = "after-cancel.bms"
                    });
                    return new MaintenanceWorkflowResult { Canceled = token.IsCancellationRequested };
                },
                action => Task.Factory.StartNew(
                    action,
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default),
                action => action(),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);
            owner.ProgressChanged += progress =>
            {
                if (progress.IsCanceled && !progress.IsCompleted)
                {
                    canceledProgressReceived = true;
                }
                if (progress.ProcessedCount == 2 && !progress.IsCanceled)
                {
                    uncanceledProgressAfterCancel = true;
                }
            };
            owner.CompletionPublished += receipt =>
            {
                receiptWasCanceled = receipt.Canceled;
                completed.TrySetResult(true);
            };

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(started.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.started");
            owner.Cancel();
            Assert.IsTrue(canceledProgressReceived, "Cancel must immediately disable the active progress state.");
            release.Set();
            await TestUiDispatcherHost.AwaitNotificationAsync(completed.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.completed");
            Assert.IsTrue(tokenWasCanceled);
            Assert.IsTrue(receiptWasCanceled);
            Assert.IsFalse(uncanceledProgressAfterCancel);
            await owner.WaitForIdleAsync();
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                release.Set();
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>実行関数が完了または取消の進捗を通知してまだ戻らない間、同じ世代の古い取消を拒否し、実行関数の結果を保持します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ScopedCancel_RejectsAfterExecutorPublishesCompletedOrCanceledProgress(bool completed)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var release = new ManualResetEventSlim(false);
        var beforeTerminal = new TaskCompletionSource<MaintenanceWorkflowProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        var receipt = new TaskCompletionSource<MaintenanceRescanCompletionReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        long activeGeneration = 0;
        int cancellationRequests = 0;
        bool tokenWasCanceled = false;
        var owner = new ChartMaintenanceWorkflowOwner(
            (_, progress, token, _, _) =>
            {
                progress(new() { TotalCount = 1, ProcessedCount = 1, IsCompleted = completed, IsCanceled = !completed });
                release.Wait();
                tokenWasCanceled = token.IsCancellationRequested;
                return new MaintenanceWorkflowResult { CheckedFileCount = 1, Canceled = !completed || tokenWasCanceled };
            },
            action => Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default),
            action => action(), dialogs: new AcceptedDialogService());
        owner.AttachLibrary(CreateLibrary(CreateRoot(workspace), "song.db"));
        owner.ProgressChanged += progress =>
        {
            if (!progress.IsCompleted && !progress.IsCanceled) { activeGeneration = progress.ExecutionGeneration; }
            else { beforeTerminal.TrySetResult(progress); }
        };
        owner.CompletionPublished += value => receipt.TrySetResult(value);
        owner.CancellationRequested += () => cancellationRequests++;
        try
        {
            Assert.IsTrue(await StartConfirmed(owner));
            Task idle = owner.WaitForIdleAsync();
            await TestUiDispatcherHost.AwaitNotificationAsync(beforeTerminal.Task, idle, "実行関数の終端前の進捗");
            Assert.AreNotEqual(0L, activeGeneration);
            MaintenanceWorkflowProgress last = await beforeTerminal.Task;
            Assert.AreEqual(activeGeneration, last.ExecutionGeneration);
            Assert.AreEqual(completed, last.IsCompleted);
            Assert.AreEqual(!completed, last.IsCanceled);
            Assert.IsFalse(idle.IsCompleted);
            Assert.IsFalse(receipt.Task.IsCompleted);

            owner.Cancel(activeGeneration);
            Assert.AreEqual(0, cancellationRequests);
            release.Set();
            await TestUiDispatcherHost.AwaitNotificationAsync(receipt.Task, idle, "保守の終端通知");
            await idle;
            Assert.IsFalse(tokenWasCanceled);
            MaintenanceRescanCompletionReceipt outcome = await receipt.Task;
            Assert.AreEqual(!completed, outcome.Canceled);
            Assert.AreEqual(1, outcome.Result.CheckedFileCount);
        }
        finally
        {
            release.Set();
            await owner.WaitForIdleAsync();
        }
    }

    /// <summary>
    /// executorが戻る際のCancelも完了receiptへ残し、完了直前の取消を成功扱いする誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task CancelDuringExecutorReturn_PublishesCanceledReceipt()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool receiptWasCanceled = false;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) =>
                {
                    if (owner is null) { throw new InvalidOperationException("再走査ownerが未構築です。"); }
                    owner.Cancel();
                    return new MaintenanceWorkflowResult();
                },
                action =>
                {
                    action();
                    return Task.CompletedTask;
                },
                action => action(),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);
            owner.CompletionPublished += receipt =>
            {
                receiptWasCanceled = receipt.Canceled;
                completion.TrySetResult(true);
            };

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(completion.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.completion");
            Assert.IsTrue(receiptWasCanceled);
            await owner.WaitForIdleAsync();
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 旧ライブラリのworkerを保持して接続を交換し、旧完了を公開せず、新規要求では現在ライブラリの完了だけを一回公開して世代混線を検出する。
    /// </summary>
    [TestMethod]
    public async Task AttachLibrary_DropsStaleGenerationAndAllowsTheReplacementToRun()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        using var releaseFirst = new ManualResetEventSlim(false);
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            string firstRoot = Path.Combine(root, "first");
            string secondRoot = Path.Combine(root, "second");
            Directory.CreateDirectory(firstRoot);
            Directory.CreateDirectory(secondRoot);
            BMSLibrary first = CreateLibrary(firstRoot, "song.db");
            BMSLibrary second = CreateLibrary(secondRoot, "song.db");
            var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int completionCount = 0;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) =>
                {
                    if (ReferenceEquals(current, first))
                    {
                        firstStarted.TrySetResult(true);
                        releaseFirst.Wait();
                    }
                    else
                    {
                        secondStarted.TrySetResult(true);
                    }
                    return new MaintenanceWorkflowResult();
                },
                action => Task.Factory.StartNew(
                    action,
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default),
                action => action(),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(first);
            owner.CompletionPublished += _ =>
            {
                Interlocked.Increment(ref completionCount);
                completion.TrySetResult(true);
            };

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(firstStarted.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.firstStarted");
            owner.AttachLibrary(second);
            releaseFirst.Set();
            await owner.WaitForIdleAsync();
            Assert.AreEqual(0, completionCount, "A replaced generation must not publish completion.");

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(secondStarted.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.secondStarted");
            await TestUiDispatcherHost.AwaitNotificationAsync(completion.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.completion");
            await owner.WaitForIdleAsync();
            Assert.AreEqual(1, completionCount);
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                releaseFirst.Set();
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 到達済みの再走査へ終了要求を渡し、後続開始を拒否して実終端を回収することで終了後の受付残存を検出する。
    /// </summary>
    [TestMethod]
    public async Task RequestShutdown_CancelsActiveRunAndBlocksLaterStart()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        using var release = new ManualResetEventSlim(false);
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) =>
                {
                    started.TrySetResult(true);
                    release.Wait();
                    return new MaintenanceWorkflowResult { Canceled = token.IsCancellationRequested };
                },
                action => Task.Factory.StartNew(
                    action,
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default),
                action => action(),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(started.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.started");
            owner.RequestShutdown();
            Assert.IsFalse(await StartConfirmed(owner), "Shutdown must prevent a new rescan.");
            release.Set();
            await owner.WaitForIdleAsync();
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                release.Set();
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// worker起動自体が例外を投げたら起動原因を通知してidleへ戻し、開始失敗による受付の残存を検出する。
    /// </summary>
    [TestMethod]
    public async Task SchedulerFailure_PublishesFailureAndLeavesOwnerIdle()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var failure = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Exception observed = null!;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
                action => throw new InvalidOperationException("scheduler failed"),
                action => action(),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);
            owner.FailurePublished += publishedFailure =>
            {
                observed = publishedFailure.Exception;
                failure.TrySetResult(true);
            };

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(failure.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.failure");
            Assert.IsInstanceOfType(observed, typeof(InvalidOperationException));
            await owner.WaitForIdleAsync();
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 起動portが取消済みTaskを返しても失敗を通知してidleへ戻り、実行状態が永久に残る誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task CanceledSchedulerTask_DoesNotLeaveOwnerActive()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var failure = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
                action => Task.FromCanceled(new CancellationToken(true)),
                action => action(),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);
            owner.FailurePublished += _ => failure.TrySetResult(true);

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(failure.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.failure");
            await owner.WaitForIdleAsync();
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 再走査executorの例外を処理失敗として通知してidleへ戻し、失敗の成功化や受付の残存を検出する。
    /// </summary>
    [TestMethod]
    public async Task ExecutorFailure_PublishesFailureAndLeavesOwnerIdle()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var failure = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Exception observed = null!;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => throw new InvalidOperationException("executor failed"),
                action =>
                {
                    action();
                    return Task.CompletedTask;
                },
                action => action(),
                reportWorkflowFailure: exception => observed = exception,
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);
            owner.FailurePublished += _ => failure.TrySetResult(true);

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(failure.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.failure");
            Assert.IsInstanceOfType(observed, typeof(InvalidOperationException));
            await owner.WaitForIdleAsync();
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// executorのnull結果は失敗を通知し正常完了を出さず、不正結果を空の成功へ読み替える誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task NullExecutorResult_PublishesFailureInsteadOfSuccessfulCompletion()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var failure = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => null!,
                action =>
                {
                    action();
                    return Task.CompletedTask;
                },
                action => action(),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);
            owner.FailurePublished += _ => failure.TrySetResult(true);
            owner.CompletionPublished += _ => completion.TrySetResult(true);

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(failure.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.failure");
            Assert.IsFalse(completion.Task.IsCompleted);
            await owner.WaitForIdleAsync();
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 取消要求がないexecutorのOperationCanceledExceptionは失敗を通知し、要求済み取消として隠す誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task UnrequestedOperationCanceledException_PublishesFailure()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var failure = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => throw new OperationCanceledException("unexpected cancellation"),
                action =>
                {
                    action();
                    return Task.CompletedTask;
                },
                action => action(),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);
            owner.FailurePublished += _ => failure.TrySetResult(true);
            owner.CompletionPublished += _ => completion.TrySetResult(true);

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(failure.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.failure");
            Assert.IsFalse(completion.Task.IsCompleted);
            await owner.WaitForIdleAsync();
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 処理とUI投稿がともに失敗しても処理失敗を一回、通知失敗を一回以上報告し、idle待機が終端する。
    /// </summary>
    [TestMethod]
    public async Task ExecutorFailure_IsReportedEvenWhenUiDispatchFails()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            int workflowFailures = 0;
            int notificationFailures = 0;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => throw new InvalidOperationException("executor failed"),
                action =>
                {
                    action();
                    return Task.CompletedTask;
                },
                action => throw new InvalidOperationException("dispatcher failed"),
                reportNotificationFailure: _ => Interlocked.Increment(ref notificationFailures),
                reportWorkflowFailure: _ => Interlocked.Increment(ref workflowFailures),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);

            Assert.IsTrue(await StartConfirmed(owner));
            await owner.WaitForIdleAsync();
            Assert.AreEqual(1, workflowFailures);
            Assert.IsTrue(notificationFailures > 0);
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// UI投稿が失敗しても通知診断を残して実処理のidleへ戻り、表示障害による受付の残存を検出する。
    /// </summary>
    [TestMethod]
    public async Task DispatcherFailure_IsReportedWithoutLeavingOwnerActive()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            int notificationFailures = 0;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
                action =>
                {
                    action();
                    return Task.CompletedTask;
                },
                action => throw new InvalidOperationException("dispatcher failed"),
                reportNotificationFailure: _ => Interlocked.Increment(ref notificationFailures),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);

            Assert.IsTrue(await StartConfirmed(owner));
            await owner.WaitForIdleAsync();
            Assert.IsTrue(notificationFailures > 0);
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 進捗購読者が例外を投げても診断して後続の完了通知を届け、購読者の失敗で終端公開が止まる誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task ObserverFailure_DoesNotSuppressFollowingCompletionNotification()
    {

        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        string root = CreateRoot(caseWorkspace);
        Exception? testFailure = null;
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int notificationFailures = 0;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
                action =>
                {
                    action();
                    return Task.CompletedTask;
                },
                action => action(),
                reportNotificationFailure: _ => Interlocked.Increment(ref notificationFailures),
                dialogs: new AcceptedDialogService());
            owner.AttachLibrary(library);
            owner.ProgressChanged += _ => throw new InvalidOperationException("observer failed");
            owner.CompletionPublished += _ => completion.TrySetResult(true);

            Assert.IsTrue(await StartConfirmed(owner));
            await TestUiDispatcherHost.AwaitNotificationAsync(completion.Task, owner.WaitForIdleAsync(), "MaintenanceRescanWorkflowOwnerTests.completion");
            Assert.IsTrue(notificationFailures > 0);
            await owner.WaitForIdleAsync();
        }
        catch (Exception ex)
        {
            testFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                try { if (owner is not null) { await owner.WaitForIdleAsync(); } }
                finally { DeleteRoot(root); }
            }
            catch (Exception cleanupFailure)
            {
                if (testFailure is null) { throw; }
                System.Diagnostics.Trace.WriteLine("後片付けの二次失敗: " + cleanupFailure);
            }

        }
    }

    /// <summary>
    /// 外部が共通受付Lを保持している間の要求は確認を出さずに警告を一度だけ表示して受付使用中を返し、進捗・実行を始めない。
    /// 確認前の判定は予約せず、確認の表示中に別の処理がLを取得してOKを返した場合も、確認一回・警告一回・実行なしの受付使用中で終える。
    /// 解放だけでは実行せず、次の明示要求は警告なしで一回開始する。黙った拒否、予約、自動再実行、一般失敗への置換を検出する。
    /// </summary>
    [TestMethod]
    public async Task RequestStartAsync_BusyAdmissionWarnsBeforeOrAfterConfirmationThenRunsNextRequest()
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = CreateRoot(caseWorkspace);
        BMSLibrary library = CreateLibrary(root, "song.db");
        int executions = 0;
        int progressEvents = 0;
        var dialogs = new AcceptedDialogService();
        var owner = new ChartMaintenanceWorkflowOwner(
            (current, progress, token, capability, readFailures) =>
            {
                Interlocked.Increment(ref executions);
                return new MaintenanceWorkflowResult();
            },
            action => Task.Run(action),
            action => action(),
            dialogs: dialogs);
        owner.ProgressChanged += _ => progressEvents++;
        owner.AttachLibrary(library);
        progressEvents = 0;
        IDisposable? competitor = null;
        try
        {
            Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable held));
            using (held)
            {
                MaintenanceRescanStartResult rejected = await owner.RequestStartAsync();
                Assert.AreEqual(MaintenanceRescanStartStatus.RejectedBusy, rejected.Status);
                Assert.IsNull(rejected.Failure);
                Assert.AreEqual(0, dialogs.ConfirmationCalls, "使用中の要求では確認を表示しません。");
                AssertSingleBusyWarning(dialogs);
            }
            Assert.AreEqual(0, Volatile.Read(ref executions), "解放だけでは拒否した要求を実行しません。");
            Assert.AreEqual(0, progressEvents);
            Assert.IsFalse(owner.IsActive);

            dialogs.Messages.Clear();
            bool enteredDuringConfirmation = false;
            dialogs.OnConfirmation = () => enteredDuringConfirmation = library.OperationAdmission.TryEnter(out competitor);
            MaintenanceRescanStartResult lost = await owner.RequestStartAsync();
            Assert.IsTrue(enteredDuringConfirmation, "確認前の判定は受付を予約しません。");
            Assert.AreEqual(MaintenanceRescanStartStatus.RejectedBusy, lost.Status);
            Assert.IsNull(lost.Failure);
            Assert.AreEqual(1, dialogs.ConfirmationCalls);
            AssertSingleBusyWarning(dialogs);
            Assert.AreEqual(0, Volatile.Read(ref executions));
            Assert.AreEqual(0, progressEvents);
            competitor?.Dispose();
            competitor = null;
            dialogs.OnConfirmation = null;

            dialogs.Messages.Clear();
            Assert.AreEqual(MaintenanceRescanStartStatus.Started, (await owner.RequestStartAsync()).Status);
            await owner.WaitForIdleAsync();
            Assert.AreEqual(1, Volatile.Read(ref executions));
            Assert.AreEqual(0, dialogs.Messages.Count(message => message.MessageBoxText == BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy),
                "解放後の明示要求では受付使用中を警告しません。");
            Assert.IsTrue(library.OperationAdmission.CanEnter);
        }
        finally
        {
            competitor?.Dispose();
            await owner.WaitForIdleAsync();
            library.RequestShutdown("maintenance-rescan-busy-test");
            DeleteRoot(root);
        }
    }

    private static SelectedChartEncodingRequest CreateEncodingRequest()
    {
        var chart = new ChartFile(ChartFileKind.Bms, @"C:\Songs\selected.bms", "selected-hash", null, "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, null);
        var target = new ChartOperationTarget(
            chart, null, ChartOperationSourceScope.Library, isOwned: true, isPending: false, isPlaylistMissing: false,
            ChartOperationCapabilities.RunBmsEncodingFix);
        var request = new SelectedChartEncodingRequest([target], "utf-8");
        Assert.IsTrue(request.HasTargets);
        return request;
    }

    /// <summary>選択の再スキャン（selected）または文字コード操作（encoding）を、同じ所有者の入口から要求します。</summary>
    private static Task<SelectedChartResourceHealthWorkflowResult> RequestAsync(ChartMaintenanceWorkflowOwner owner, string kind)
        => kind == "encoding"
            ? owner.RequestEncodingAsync(CreateEncodingRequest())
            : owner.RequestSelectedAsync(CreateSelectedRequest());

    private static ChartResourceHealthRequest CreateSelectedRequest()
    {
        var chart = new ChartFile(ChartFileKind.Bms, @"C:\Songs\selected.bms", "selected-hash", null, "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, null);
        var target = new ChartOperationTarget(
            chart, null, ChartOperationSourceScope.Library, isOwned: true, isPending: false, isPlaylistMissing: false,
            ChartOperationCapabilities.RunResourceHealthCheck);
        Assert.IsTrue(ChartResourceHealthRequest.TryCreate([target], out ChartResourceHealthRequest? request));
        return request!;
    }

    private static Task LongRunning(Action action) => Task.Factory.StartNew(
        action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>
    /// 選択の再スキャンは確認を出さずに開始し、進捗を初期・途中・終端の順に公開してから呼出し元へ結果を返す。
    /// 実行関数の実行中は共通受付Lを保持し、結果を受け取った時点では解放済みである。確認の表示、終端より先に返る結果、
    /// 受付の解放漏れ、実行前の解放を検出する。全譜面の確認は別のケースが維持する。
    /// </summary>
    [TestMethod]
    [DataRow("selected")]
    [DataRow("encoding")]
    public async Task SelectedRequest_StartsWithoutConfirmationAndPublishesProgressBeforeTerminal(string kind)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = CreateRoot(caseWorkspace);
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var dialogs = new AcceptedDialogService();
            var events = new List<string>();
            bool heldDuringExecution = false;
            var owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => throw new InvalidOperationException("全譜面の実行は使わない。"),
                action => Task.Run(action),
                action => action(),
                dialogs: dialogs,
                executeSelected: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token),
                executeEncoding: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token));
            MaintenanceWorkflowResult Exec(BMSLibrary current, Action<MaintenanceWorkflowProgress> progress, CancellationToken token)
            {
                heldDuringExecution = !current.OperationAdmission.TryEnter(out IDisposable? lease);
                lease?.Dispose();
                progress(new MaintenanceWorkflowProgress { TotalCount = 3, ProcessedCount = 1, EvaluatedCount = 1, CurrentPath = "first.bms" });
                return new MaintenanceWorkflowResult { CheckedFileCount = 3 };
            }
            owner.AttachLibrary(library);
            owner.ProgressChanged += progress =>
            {
                lock (events)
                {
                    events.Add(progress.IsCompleted ? "terminal" : progress.ProcessedCount == 0 ? "initial" : "progress");
                }
            };
            owner.CompletionPublished += _ => { lock (events) { events.Add("completion"); } };

            SelectedChartResourceHealthWorkflowResult result = await RequestAsync(owner, kind);
            lock (events) { events.Add("result"); }

            Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
            Assert.AreEqual(0, dialogs.ConfirmationCalls, "選択の再スキャンは確認を出さない。");
            Assert.AreEqual(0, dialogs.Messages.Count);
            CollectionAssert.AreEqual(new[] { "initial", "progress", "terminal", "completion", "result" }, events.ToArray());
            Assert.IsTrue(heldDuringExecution, "実行中は共通受付Lを保持している。");
            Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable? released), "結果を受け取った時点でLは解放済み。");
            released.Dispose();
            await owner.WaitForIdleAsync();
        }
        finally { DeleteRoot(root); }
    }

    /// <summary>
    /// 実行中の選択・全譜面の再スキャンと選択譜面の文字コード操作のどれに対しても、選択・全譜面の再スキャンと文字コード操作のどの新しい要求も、副作用（確認・進捗・実行関数の呼出し）の前に拒否し、
    /// 受付使用中の警告を一度だけ表示して使用中の結果を返す。先行の実行は継続し、解放後の次の明示要求は警告なしで開始する。
    /// 選択と全譜面の同時実行、黙った拒否、警告の二重表示、使用中を一般の失敗にする誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("all", "all")]
    [DataRow("all", "selected")]
    [DataRow("all", "encoding")]
    [DataRow("selected", "all")]
    [DataRow("selected", "selected")]
    [DataRow("selected", "encoding")]
    [DataRow("encoding", "all")]
    [DataRow("encoding", "selected")]
    [DataRow("encoding", "encoding")]
    public async Task RunningRescan_RejectsEveryNewRequestAsBusyWithOneWarning(string running, string next)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = CreateRoot(caseWorkspace);
        using var release = new ManualResetEventSlim(false);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var dialogs = new AcceptedDialogService();
            int executions = 0;
            int progressEvents = 0;
            MaintenanceWorkflowResult Run()
            {
                if (Interlocked.Increment(ref executions) == 1)
                {
                    started.TrySetResult(true);
                    release.Wait();
                }
                return new MaintenanceWorkflowResult();
            }
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => Run(),
                LongRunning,
                action => action(),
                dialogs: dialogs,
                executeSelected: (current, request, progress, token, capability, readFailures) => Run(),
                executeEncoding: (current, request, progress, token, capability, readFailures) => Run());
            owner.AttachLibrary(library);
            owner.ProgressChanged += _ => Interlocked.Increment(ref progressEvents);

            Task firstRun = running == "all"
                ? owner.RequestStartAsync()
                : RequestAsync(owner, running);
            await TestUiDispatcherHost.AwaitNotificationAsync(started.Task, owner.WaitForIdleAsync(), "RunningRescan.started");
            Assert.IsTrue(owner.IsActive, "再スキャン・文字コード操作のどちらの実行中も、所有者は実行中と判定する。");
            int confirmations = dialogs.ConfirmationCalls;
            int progressBefore = Volatile.Read(ref progressEvents);
            dialogs.Messages.Clear();

            if (next == "all")
            {
                MaintenanceRescanStartResult rejected = await owner.RequestStartAsync();
                Assert.AreEqual(MaintenanceRescanStartStatus.RejectedBusy, rejected.Status);
                Assert.IsNull(rejected.Failure);
            }
            else
            {
                SelectedChartResourceHealthWorkflowResult rejected = await RequestAsync(owner, next);
                Assert.IsTrue(rejected.Busy);
                Assert.IsNull(rejected.Failure, "使用中を一般の失敗にしない。");
            }

            AssertSingleBusyWarning(dialogs);
            Assert.AreEqual(confirmations, dialogs.ConfirmationCalls, "使用中の要求では確認を表示しない。");
            Assert.AreEqual(1, Volatile.Read(ref executions), "新しい要求の実行関数は呼ばれない。");
            Assert.AreEqual(progressBefore, Volatile.Read(ref progressEvents), "新しい要求の進捗は追加されない。");
            Assert.IsTrue(owner.IsActive, "先行の実行は継続する。");

            release.Set();
            await firstRun;
            await owner.WaitForIdleAsync();
            dialogs.Messages.Clear();
            if (next == "all")
            {
                Assert.AreEqual(MaintenanceRescanStartStatus.Started, (await owner.RequestStartAsync()).Status);
                await owner.WaitForIdleAsync();
            }
            else
            {
                Assert.IsTrue((await RequestAsync(owner, next)).Succeeded);
            }
            Assert.AreEqual(2, Volatile.Read(ref executions), "解放後の次の明示要求は開始する。");
            Assert.AreEqual(0, dialogs.Messages.Count, "解放後の明示要求では警告しない。");
        }
        finally
        {
            release.Set();
            if (owner is not null) { await owner.WaitForIdleAsync(); }
            DeleteRoot(root);
        }
    }

    /// <summary>
    /// 外部が共通受付Lを保持している間の選択の要求は、確認なしで警告を一度だけ表示して使用中を返し、進捗・実行を始めない。
    /// 解放だけでは実行せず、次の選択の要求は警告なしで一回実行する。黙った拒否、予約、自動再実行、一般失敗への置換を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("selected")]
    [DataRow("encoding")]
    public async Task SelectedRequest_WhenAdmissionIsHeldElsewhere_WarnsOnceAndRunsNextRequest(string kind)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = CreateRoot(caseWorkspace);
        BMSLibrary library = CreateLibrary(root, "song.db");
        int executions = 0;
        int progressEvents = 0;
        var dialogs = new AcceptedDialogService();
        var owner = new ChartMaintenanceWorkflowOwner(
            (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
            action => Task.Run(action),
            action => action(),
            dialogs: dialogs,
            executeSelected: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token),
            executeEncoding: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token));
        MaintenanceWorkflowResult Exec(BMSLibrary current, Action<MaintenanceWorkflowProgress> progress, CancellationToken token)
        {
            Interlocked.Increment(ref executions);
            return new MaintenanceWorkflowResult();
        }
        owner.AttachLibrary(library);
        owner.ProgressChanged += _ => progressEvents++;
        try
        {
            Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable held));
            using (held)
            {
                SelectedChartResourceHealthWorkflowResult rejected = await RequestAsync(owner, kind);
                Assert.IsTrue(rejected.Busy);
                Assert.IsNull(rejected.Failure);
                Assert.AreEqual(0, dialogs.ConfirmationCalls);
                AssertSingleBusyWarning(dialogs);
            }
            Assert.AreEqual(0, Volatile.Read(ref executions), "解放だけでは拒否した要求を実行しない。");
            Assert.AreEqual(0, progressEvents);
            Assert.IsFalse(owner.IsActive);

            dialogs.Messages.Clear();
            Assert.IsTrue((await RequestAsync(owner, kind)).Succeeded);
            Assert.AreEqual(1, Volatile.Read(ref executions));
            Assert.AreEqual(0, dialogs.Messages.Count, "解放後の明示要求では警告しない。");
        }
        finally
        {
            await owner.WaitForIdleAsync();
            library.RequestShutdown("selected-busy-test");
            DeleteRoot(root);
        }
    }

    /// <summary>
    /// 実行中の選択の再スキャンへのCancelは、即時に取消の進捗へ切り替え、実行関数の取消tokenへ届き、呼出し元は取消の結果を受け取る。
    /// 取消の後に未取消の進捗を出さず、使用中の警告を含むダイアログを出さない。取消がモデルへ届かない、取消を失敗や使用中として表示する誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("selected")]
    [DataRow("encoding")]
    public async Task SelectedCancel_ReachesExecutorAndReturnsCanceledWithoutDialogs(string kind)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = CreateRoot(caseWorkspace);
        using var release = new ManualResetEventSlim(false);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var dialogs = new AcceptedDialogService();
            bool tokenWasCanceled = false;
            bool canceledProgressReceived = false;
            bool uncanceledProgressAfterCancel = false;
            MaintenanceRescanCompletionReceipt? receipt = null;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
                LongRunning,
                action => action(),
                dialogs: dialogs,
                executeSelected: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token),
                executeEncoding: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token));
            MaintenanceWorkflowResult Exec(BMSLibrary current, Action<MaintenanceWorkflowProgress> progress, CancellationToken token)
            {
                started.TrySetResult(true);
                release.Wait();
                tokenWasCanceled = token.IsCancellationRequested;
                progress(new MaintenanceWorkflowProgress { TotalCount = 3, ProcessedCount = 2, CurrentPath = "after-cancel.bms" });
                return new MaintenanceWorkflowResult { Canceled = token.IsCancellationRequested };
            }
            owner.AttachLibrary(library);
            owner.ProgressChanged += progress =>
            {
                if (progress.IsCanceled && !progress.IsCompleted) { canceledProgressReceived = true; }
                if (progress.ProcessedCount == 2 && !progress.IsCanceled) { uncanceledProgressAfterCancel = true; }
            };
            owner.CompletionPublished += published => receipt = published;

            Task<SelectedChartResourceHealthWorkflowResult> rescan = RequestAsync(owner, kind);
            await TestUiDispatcherHost.AwaitNotificationAsync(started.Task, owner.WaitForIdleAsync(), "SelectedCancel.started");
            owner.Cancel();
            Assert.IsTrue(canceledProgressReceived, "取消の直後に取消の進捗へ切り替える。");
            release.Set();
            SelectedChartResourceHealthWorkflowResult result = await rescan;
            await owner.WaitForIdleAsync();

            Assert.IsTrue(tokenWasCanceled);
            Assert.IsTrue(result.Canceled);
            Assert.IsNull(result.Failure);
            Assert.IsFalse(result.Busy);
            Assert.IsTrue(receipt?.Canceled == true);
            Assert.IsFalse(uncanceledProgressAfterCancel);
            Assert.AreEqual(0, dialogs.Messages.Count, "取消ではダイアログを出さない。");
        }
        finally
        {
            release.Set();
            if (owner is not null) { await owner.WaitForIdleAsync(); }
            DeleteRoot(root);
        }
    }

    /// <summary>
    /// 選択の再スキャンの実行中の終了要求は、取消tokenを立て、完了の公開とダイアログをせず、終端の待機は実行関数の終了と後片付け（Lの解放）の後に完了する。
    /// 終了要求後の新しい選択の要求は案内なしで未開始とし、失敗ではない結果を返す。終了後の公開、受付の残存、終了後の案内を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("selected")]
    [DataRow("encoding")]
    public async Task SelectedShutdown_CancelsActiveRunAndBlocksLaterStartSilently(string kind)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = CreateRoot(caseWorkspace);
        using var release = new ManualResetEventSlim(false);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var dialogs = new AcceptedDialogService();
            int executions = 0;
            int completions = 0;
            bool tokenWasCanceled = false;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
                LongRunning,
                action => action(),
                dialogs: dialogs,
                executeSelected: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token),
                executeEncoding: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token));
            MaintenanceWorkflowResult Exec(BMSLibrary current, Action<MaintenanceWorkflowProgress> progress, CancellationToken token)
            {
                Interlocked.Increment(ref executions);
                started.TrySetResult(true);
                release.Wait();
                tokenWasCanceled = token.IsCancellationRequested;
                return new MaintenanceWorkflowResult { Canceled = token.IsCancellationRequested };
            }
            owner.AttachLibrary(library);
            owner.CompletionPublished += _ => Interlocked.Increment(ref completions);

            Task<SelectedChartResourceHealthWorkflowResult> rescan = RequestAsync(owner, kind);
            await TestUiDispatcherHost.AwaitNotificationAsync(started.Task, owner.WaitForIdleAsync(), "SelectedShutdown.started");
            owner.RequestShutdown();
            Task idle = owner.WaitForIdleAsync();
            Assert.IsFalse(idle.IsCompleted, "終端の待機は実行関数の終了前には完了しない。");
            SelectedChartResourceHealthWorkflowResult later = await RequestAsync(owner, kind);
            Assert.IsFalse(later.Succeeded);
            Assert.IsNull(later.Failure, "終了要求後は失敗ではなく未開始。");
            Assert.IsFalse(later.Busy);

            release.Set();
            SelectedChartResourceHealthWorkflowResult result = await rescan;
            await idle;

            Assert.IsTrue(tokenWasCanceled);
            Assert.IsNull(result.Failure);
            Assert.AreEqual(0, completions, "終了後は完了を公開しない。");
            Assert.AreEqual(0, dialogs.Messages.Count);
            Assert.AreEqual(0, dialogs.ConfirmationCalls);
            Assert.AreEqual(1, Volatile.Read(ref executions), "終了後の要求は実行しない。");
            Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable? released), "Lは解放済み。");
            released.Dispose();
        }
        finally
        {
            release.Set();
            if (owner is not null) { await owner.WaitForIdleAsync(); }
            DeleteRoot(root);
        }
    }

    /// <summary>
    /// 旧ライブラリの選択の実行を保持して接続を交換すると、旧実行の完了を公開せずダイアログも出さず、結果は失敗ではない。
    /// 新しいライブラリへの選択の要求は一回実行して完了を一回だけ公開する。世代の混線を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("selected")]
    [DataRow("encoding")]
    public async Task SelectedAttachLibrary_DropsStaleGenerationAndAllowsTheReplacementToRun(string kind)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = CreateRoot(caseWorkspace);
        using var releaseFirst = new ManualResetEventSlim(false);
        var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ChartMaintenanceWorkflowOwner? owner = null;
        try
        {
            string firstRoot = Path.Combine(root, "first");
            string secondRoot = Path.Combine(root, "second");
            Directory.CreateDirectory(firstRoot);
            Directory.CreateDirectory(secondRoot);
            BMSLibrary first = CreateLibrary(firstRoot, "song.db");
            BMSLibrary second = CreateLibrary(secondRoot, "song.db");
            var dialogs = new AcceptedDialogService();
            int completionCount = 0;
            owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
                LongRunning,
                action => action(),
                dialogs: dialogs,
                executeSelected: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token),
                executeEncoding: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token));
            MaintenanceWorkflowResult Exec(BMSLibrary current, Action<MaintenanceWorkflowProgress> progress, CancellationToken token)
            {
                if (ReferenceEquals(current, first))
                {
                    firstStarted.TrySetResult(true);
                    releaseFirst.Wait();
                }
                return new MaintenanceWorkflowResult();
            }
            owner.AttachLibrary(first);
            owner.CompletionPublished += _ => Interlocked.Increment(ref completionCount);

            Task<SelectedChartResourceHealthWorkflowResult> stale = RequestAsync(owner, kind);
            await TestUiDispatcherHost.AwaitNotificationAsync(firstStarted.Task, owner.WaitForIdleAsync(), "SelectedAttach.firstStarted");
            owner.AttachLibrary(second);
            releaseFirst.Set();
            SelectedChartResourceHealthWorkflowResult staleResult = await stale;
            await owner.WaitForIdleAsync();
            Assert.IsNull(staleResult.Failure, "差し替えられた実行は失敗ではない。");
            Assert.AreEqual(0, completionCount, "旧世代は完了を公開しない。");
            Assert.AreEqual(0, dialogs.Messages.Count);

            SelectedChartResourceHealthWorkflowResult fresh = await RequestAsync(owner, kind);
            await owner.WaitForIdleAsync();
            Assert.IsTrue(fresh.Succeeded, fresh.Failure?.ToString());
            Assert.AreEqual(1, completionCount);
            Assert.AreEqual(0, dialogs.Messages.Count);
        }
        finally
        {
            releaseFirst.Set();
            if (owner is not null) { await owner.WaitForIdleAsync(); }
            DeleteRoot(root);
        }
    }

    /// <summary>
    /// ライブラリ未接続の選択の要求は、案内も実行もなく未開始とし、失敗ではない結果を返す。未接続を汎用の失敗として表示する誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("selected")]
    [DataRow("encoding")]
    public async Task SelectedRequest_WithoutLibraryIsSilentAndNotStarted(string kind)
    {
        int executions = 0;
        var dialogs = new AcceptedDialogService();
        var owner = new ChartMaintenanceWorkflowOwner(
            (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
            action => Task.Run(action),
            action => action(),
            dialogs: dialogs,
            executeSelected: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token),
            executeEncoding: (current, request, progress, token, capability, readFailures) => Exec(current, progress, token));
        MaintenanceWorkflowResult Exec(BMSLibrary current, Action<MaintenanceWorkflowProgress> progress, CancellationToken token)
        {
            Interlocked.Increment(ref executions);
            return new MaintenanceWorkflowResult();
        }

        SelectedChartResourceHealthWorkflowResult result = await RequestAsync(owner, kind);

        Assert.IsFalse(result.Succeeded);
        Assert.IsNull(result.Failure);
        Assert.IsFalse(result.Busy);
        Assert.AreEqual(0, dialogs.Messages.Count);
        Assert.AreEqual(0, executions);
    }

    /// <summary>
    /// 選択の実行関数の失敗は、呼出し元へ同じ例外の失敗として返し、失敗を公開して完了は公開せず、所有者は待機状態へ戻り、Lは解放済みである。
    /// 失敗の握りつぶし、成功への読み替え、受付の残存を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("selected")]
    [DataRow("encoding")]
    public async Task SelectedExecutorFailure_ReturnsFailureAndLeavesOwnerIdle(string kind)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = CreateRoot(caseWorkspace);
        try
        {
            BMSLibrary library = CreateLibrary(root, "song.db");
            var failure = new InvalidOperationException("selected executor failed");
            int failuresPublished = 0;
            int completions = 0;
            var owner = new ChartMaintenanceWorkflowOwner(
                (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
                action => Task.Run(action),
                action => action(),
                dialogs: new AcceptedDialogService(),
                executeSelected: (current, request, progress, token, capability, readFailures) => throw failure,
                executeEncoding: (current, request, progress, token, capability, readFailures) => throw failure);
            owner.AttachLibrary(library);
            owner.FailurePublished += _ => Interlocked.Increment(ref failuresPublished);
            owner.CompletionPublished += _ => Interlocked.Increment(ref completions);

            SelectedChartResourceHealthWorkflowResult result = await RequestAsync(owner, kind);
            await owner.WaitForIdleAsync();

            Assert.IsFalse(result.Succeeded);
            Assert.AreSame(failure, result.Failure);
            Assert.AreEqual(1, failuresPublished);
            Assert.AreEqual(0, completions);
            Assert.IsFalse(owner.IsActive);
            Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable? released), "Lは解放済み。");
            released.Dispose();
        }
        finally { DeleteRoot(root); }
    }

    /// <summary>
    /// Dispatcherからの文字コード操作の要求は、本番と同じくUIスレッドの外で実行関数を動かし、実行関数が止まっている間もDispatcherが他の仕事を処理できる。
    /// 実行中の同じ要求は使用中の警告一回で拒否し、失敗では完了を公開せず、終端後は次の要求を受け付ける。
    /// UIスレッドでの同期的な実行・待機、保持中のDispatcherの停止、使用中の黙った拒否、失敗後の受付の残存を検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EncodingRequest_FromDispatcherKeepsUiResponsiveUntilTerminal(bool executorFails)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = CreateRoot(caseWorkspace);
        var scheduler = new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher);
        var reached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new AcceptedDialogService();
        var failure = new IOException("encoding operation failed");
        bool ranOnDispatcher = true;
        int attempts = 0;
        int completions = 0;
        int failures = 0;
        BMSLibrary library = CreateLibrary(root, "song.db");
        var owner = new ChartMaintenanceWorkflowOwner(
            (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
            action => Task.Run(action),
            action => TestUiDispatcherHost.Dispatcher.BeginInvoke(action),
            dialogs: dialogs,
            executeEncoding: (current, request, progress, token, capability, readFailures) =>
            {
                int attempt = Interlocked.Increment(ref attempts);
                if (attempt == 1)
                {
                    ranOnDispatcher = TestUiDispatcherHost.Dispatcher.CheckAccess();
                    reached.TrySetResult(true);
                    release.Task.GetAwaiter().GetResult();
                    if (executorFails) { throw failure; }
                }
                return new MaintenanceWorkflowResult();
            });
        owner.AttachLibrary(library);
        owner.CompletionPublished += _ => Interlocked.Increment(ref completions);
        owner.FailurePublished += _ => Interlocked.Increment(ref failures);
        SelectedChartEncodingRequest request = CreateEncodingRequest();
        SelectedChartResourceHealthWorkflowResult? result = null;
        Task operation = scheduler.InvokeAsync(async () => result = await owner.RequestEncodingAsync(request));
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(reached.Task, operation, "encoding executor entered");
            await scheduler.InvokeAsync(async () =>
            {
                Assert.IsFalse(operation.IsCompleted);
                Assert.IsFalse(ranOnDispatcher, "実行関数はUIスレッドで動かさない。");
                SelectedChartResourceHealthWorkflowResult busy = await owner.RequestEncodingAsync(request);
                Assert.IsTrue(busy.Busy, "実行中の同じ要求は使用中として拒否する。");
                Assert.IsNull(busy.Failure);
                AssertSingleBusyWarning(dialogs);
                Assert.AreEqual(1, Volatile.Read(ref attempts));
            });
            release.TrySetResult(true);
            await operation;
            await owner.WaitForIdleAsync();
            Assert.IsNotNull(result);
            Assert.AreEqual(!executorFails, result.Succeeded);
            Assert.AreSame(executorFails ? failure : null, result.Failure);
            Assert.AreEqual(executorFails ? 0 : 1, completions);
            Assert.AreEqual(executorFails ? 1 : 0, failures);
            Assert.IsFalse(owner.IsActive);

            dialogs.Messages.Clear();
            Assert.IsTrue((await owner.RequestEncodingAsync(request)).Succeeded);
            await owner.WaitForIdleAsync();
            Assert.AreEqual(2, Volatile.Read(ref attempts));
            Assert.AreEqual(0, dialogs.Messages.Count);
            Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable? released), "Lは解放済み。");
            released.Dispose();
        }
        finally
        {
            release.TrySetResult(true);
            try { await operation; }
            finally
            {
                await owner.WaitForIdleAsync();
                library.RequestShutdown("encoding-dispatcher-test");
                DeleteRoot(root);
            }
        }
    }

    private static void AssertSingleBusyWarning(AcceptedDialogService dialogs)
    {
        UiMessageRequest warning = dialogs.Messages.Single();
        Assert.AreEqual(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy, warning.MessageBoxText);
        Assert.AreEqual(BeMusicSeeker.Properties.Resources.Warning, warning.Caption);
        Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, warning.Icon);
        Assert.AreEqual(System.Windows.MessageBoxButton.OK, warning.Button);
    }

    private static string CreateRoot(TestWorkspace workspace)
    {
        string root = Path.Combine(workspace.RootDirectory, nameof(MaintenanceRescanWorkflowOwnerTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private BMSLibrary CreateLibrary(string root, string fileName)
    {
        string path = Path.Combine(root, fileName);
        File.WriteAllBytes(path, []);
        return new TestBmsLibrary(databaseScope, path, null, null, string.Empty);
    }

    private static void DeleteRoot(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }
        Directory.Delete(root, recursive: true);
    }

    private static async Task<bool> StartConfirmed(ChartMaintenanceWorkflowOwner owner)
    {
        MaintenanceRescanStartResult result = await owner.RequestStartAsync();
        return result.Started;
    }

}
