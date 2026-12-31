using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using Ribbit.Logging;

namespace BeMusicSeeker.ViewModels;

/// <summary>一つの受理済み導入要求を処理し、停止待ちを含むTaskと入力回収の終端まで所有します。</summary>
internal sealed class DropInstallQueueProcessor(Func<DroppedInstallBatchRequest, CancellationToken, Task> processBatch, Action<DropInstallQueueStatusSnapshot> statusChanged, Action<Exception> batchFailed = null)
{
    private readonly object syncRoot = new();

    private DroppedInstallBatchRequest pendingBatch;

    private readonly Func<DroppedInstallBatchRequest, CancellationToken, Task> processBatch = processBatch ?? throw new ArgumentNullException(nameof(processBatch));

    private readonly Action<DropInstallQueueStatusSnapshot> statusChanged = statusChanged ?? throw new ArgumentNullException(nameof(statusChanged));

    private readonly Action<Exception> batchFailed = batchFailed;

    private TaskCompletionSource<bool> idleCompletion = CreateCompletedCompletion();

    private bool workerRunning;

    private bool cancelRequested;

    private bool backgroundCleanupInProgress;

    private DroppedInstallBatchRequest activeBatch;

    private CancellationTokenSource activeCancellationTokenSource;

    private int activeCompletedPathCount;

    private PackageInstallProgressUpdate? activeStage;

    private (int Installed, int Pending)? activeCompletion;

    private long statusSequence;

    public bool IsIdle
    {
        get
        {
            lock (syncRoot)
            {
                return !workerRunning
                    && !cancelRequested
                    && !backgroundCleanupInProgress
                    && activeBatch == null
                    && pendingBatch == null;
            }
        }
    }

    /// <summary>
    /// Returns a task that completes after the current queue lifecycle has published its terminal
    /// inactive status and finished any detached cancellation cleanup.
    /// </summary>
    internal Task WaitForIdleAsync()
    {
        lock (syncRoot)
        {
            return idleCompletion.Task.IsCompleted
                ? Task.CompletedTask
                : idleCompletion.Task;
        }
    }

    /// <summary>
    /// Gets whether the current lifecycle has published its terminal status and completed its
    /// idle receipt.
    /// </summary>
    internal bool IsIdleReceiptCompleted
    {
        get
        {
            lock (syncRoot)
            {
                return idleCompletion.Task.IsCompleted;
            }
        }
    }

    /// <summary>
    /// 取得済みの一要求を受理し、実行中の追加要求は予約せず拒否します。
    /// </summary>
    /// <returns><see langword="true"/> only when the request remains accepted by the queue.</returns>
    internal bool TryEnqueue(DroppedInstallBatchRequest request)
    {
        EnqueueTransition transition = TryEnqueueCore(request);
        PublishEnqueueTransition(transition);
        return transition.Accepted;
    }

    /// <summary>
    /// Linearizes queue insertion without invoking callbacks or starting worker tasks.
    /// </summary>
    /// <remarks>
    /// The owner may call this while holding its generation lock because this method performs only
    /// queue-state mutation and status snapshot creation while holding the processor lock.
    /// </remarks>
    internal EnqueueTransition TryEnqueueCore(DroppedInstallBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PathCount == 0)
        {
            return EnqueueTransition.Rejected;
        }

        lock (syncRoot)
        {
            if (!IsIdleUnsafe())
            {
                return EnqueueTransition.Rejected;
            }

            idleCompletion = CreatePendingCompletion();
            pendingBatch = request;
            bool startWorker = !workerRunning;
            if (startWorker)
            {
                workerRunning = true;
            }
            return EnqueueTransition.Accept(
                CaptureStatusSnapshotUnsafe(),
                startWorker);
        }
    }

    /// <summary>
    /// Publishes the callback and worker-start portion of an accepted enqueue outside all owner and queue locks.
    /// </summary>
    internal void PublishEnqueueTransition(EnqueueTransition transition)
    {
        ArgumentNullException.ThrowIfNull(transition);
        if (!transition.Accepted)
        {
            return;
        }

        try
        {
            statusChanged(transition.StatusSnapshot);
        }
        finally
        {
            if (transition.StartWorker)
            {
                StartWorker();
            }
        }
    }

    public void CancelAll() => ReserveCancellation()?.Invoke();

    /// <summary>一括取消を確定し、ロック解放後に取消・通知・回収を行う処理を返します。</summary>
    /// <param name="displayedBatchId">照合する表示上のバッチです。既存の一括取消では指定しません。</param>
    /// <returns>受理した取消を配送する処理。受理しなかったときは null。</returns>
    internal Action ReserveCancellation(Guid? displayedBatchId = null)
    {
        DroppedInstallBatchRequest[] abandonedBatches;
        CancellationTokenSource cancellationTokenSource;
        DropInstallQueueStatusSnapshot snapshot;
        lock (syncRoot)
        {
            if (cancelRequested
                || (displayedBatchId.HasValue && (activeBatch ?? pendingBatch)?.BatchId != displayedBatchId)
                || (activeBatch == null
                    && pendingBatch == null
                    && !workerRunning))
            {
                return null;
            }

            cancelRequested = true;
            snapshot = CaptureStatusSnapshotUnsafe();
            abandonedBatches = pendingBatch == null ? [] : [pendingBatch];
            pendingBatch = null;
            backgroundCleanupInProgress = abandonedBatches.Length > 0;
            cancellationTokenSource = activeCancellationTokenSource;
            activeBatch?.TryReserveAbandonmentBeforeInstallerHandoff();
        }

        return CompleteCancellation;

        void CompleteCancellation()
        {
            TryCancel(cancellationTokenSource);
            try
            {
                if (snapshot.IsActive)
                {
                    statusChanged(snapshot);
                }
            }
            finally
            {
                if (abandonedBatches.Length > 0)
                {
                    StartBackgroundCleanup(abandonedBatches);
                }
            }
        }
    }

    /// <summary>報告したバッチが現在も実行中の場合に、一工程の表示値をまとめて更新します。</summary>
    internal void ReportActiveBatchProgress(Guid batchId, PackageInstallProgressUpdate update)
    {
        DropInstallQueueStatusSnapshot snapshot;
        lock (syncRoot)
        {
            if (activeBatch?.BatchId != batchId || cancelRequested)
            {
                return;
            }
            if (update.Kind == PackageInstallProgressKind.SourceProcessed)
            {
                // 旧形式の完了通知には総数がないため、バッチが所有する入力数を使います。
                int total = update.Total > 0 ? update.Total : activeBatch.PathCount;
                int completed = update.Total > 0 ? update.Index : activeCompletedPathCount + 1;
                activeCompletedPathCount = Math.Clamp(completed, 0, total);
                update = update with { Index = activeCompletedPathCount, Total = total };
            }
            activeStage = update with { Path = activeBatch.GetProgressPath(update.Path) };
            snapshot = CaptureStatusSnapshotUnsafe();
        }
        statusChanged(snapshot);
    }

    /// <summary>現在のバッチの確定件数を終端配送まで保持します。</summary>
    internal void ReportActiveBatchCompletion(Guid batchId, int installed, int pending)
    {
        lock (syncRoot)
        {
            if (activeBatch?.BatchId == batchId && !cancelRequested)
            {
                activeCompletion = (installed, pending);
            }
        }
    }

    private void StartWorker()
    {
        Task.Run(ProcessLoopAsync).ObserveFault("DropInstallQueueProcessor");
    }

    private async Task ProcessLoopAsync()
    {
        while (true)
        {
            DroppedInstallBatchRequest batch;
            CancellationTokenSource cancellationTokenSource;
            DropInstallQueueStatusSnapshot snapshot;
            TaskCompletionSource<bool> terminalCompletion;
            bool shouldExit;
            lock (syncRoot)
            {
                if (cancelRequested || pendingBatch == null)
                {
                    workerRunning = false;
                    activeBatch = null;
                    activeCompletedPathCount = 0;
                    activeStage = null;
                    activeCompletion = null;
                    activeCancellationTokenSource?.Dispose();
                    activeCancellationTokenSource = null;
                    snapshot = cancelRequested
                        ? TryCompleteCancellationUnsafe()
                        : CaptureStatusSnapshotUnsafe();
                    terminalCompletion = snapshot == null ? null : idleCompletion;
                    batch = null;
                    cancellationTokenSource = null;
                    shouldExit = true;
                }
                else
                {
                    batch = pendingBatch;
                    pendingBatch = null;
                    activeBatch = batch;
                    activeCompletedPathCount = 0;
                    activeStage = null;
                    activeCompletion = null;
                    activeCancellationTokenSource?.Dispose();
                    activeCancellationTokenSource = new CancellationTokenSource();
                    cancellationTokenSource = activeCancellationTokenSource;
                    snapshot = CaptureStatusSnapshotUnsafe();
                    terminalCompletion = null;
                    shouldExit = false;
                }
            }

            if (snapshot != null)
            {
                PublishStatus(snapshot, terminalCompletion);
            }
            if (shouldExit)
            {
                return;
            }

            try
            {
                try
                {
                    await processBatch(batch, cancellationTokenSource.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception exception)
                {
                    ReportBatchFailure(exception);
                }
            }
            finally
            {
                batch.TryAbandonUnconsumedSources();
                lock (syncRoot)
                {
                    activeBatch = null;
                    activeCompletedPathCount = 0;
                    activeStage = null;
                    activeCancellationTokenSource?.Dispose();
                    activeCancellationTokenSource = null;
                    shouldExit = cancelRequested || pendingBatch == null;
                    if (shouldExit)
                    {
                        workerRunning = false;
                        snapshot = cancelRequested
                            ? TryCompleteCancellationUnsafe()
                            : CaptureStatusSnapshotUnsafe(activeCompletion);
                        terminalCompletion = snapshot == null ? null : idleCompletion;
                    }
                    else
                    {
                        snapshot = CaptureStatusSnapshotUnsafe();
                        terminalCompletion = null;
                    }
                    activeCompletion = null;
                }

                if (snapshot != null)
                {
                    PublishStatus(snapshot, terminalCompletion);
                }
            }
            if (shouldExit)
            {
                return;
            }
        }
    }

    private void StartBackgroundCleanup(DroppedInstallBatchRequest[] abandonedBatches)
    {
        Task.Factory.StartNew(
            () => CompleteBackgroundCleanup(abandonedBatches),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).ObserveFault("DropInstallQueueCleanup");
    }

    private void CompleteBackgroundCleanup(DroppedInstallBatchRequest[] abandonedBatches)
    {
        try
        {
            AbandonRequests(abandonedBatches);
        }
        finally
        {
            DropInstallQueueStatusSnapshot terminalSnapshot;
            TaskCompletionSource<bool> terminalCompletion;
            lock (syncRoot)
            {
                backgroundCleanupInProgress = false;
                terminalSnapshot = TryCompleteCancellationUnsafe();
                terminalCompletion = terminalSnapshot == null ? null : idleCompletion;
            }
            if (terminalSnapshot != null)
            {
                PublishStatus(terminalSnapshot, terminalCompletion);
            }
        }
    }

    private void PublishStatus(
        DropInstallQueueStatusSnapshot snapshot,
        TaskCompletionSource<bool> terminalCompletion)
    {
        if (terminalCompletion == null)
        {
            statusChanged(snapshot);
            return;
        }

        try
        {
            statusChanged(snapshot);
        }
        finally
        {
            terminalCompletion.TrySetResult(true);
        }
    }

    private DropInstallQueueStatusSnapshot TryCompleteCancellationUnsafe()
    {
        if (!cancelRequested
            || workerRunning
            || activeBatch != null
            || pendingBatch != null
            || backgroundCleanupInProgress)
        {
            return null;
        }

        cancelRequested = false;
        return CaptureStatusSnapshotUnsafe();
    }

    private DropInstallQueueStatusSnapshot CaptureStatusSnapshotUnsafe((int Installed, int Pending)? completion = null)
    {
        DroppedInstallBatchRequest displayedBatch = activeBatch ?? pendingBatch;
        return new DropInstallQueueStatusSnapshot
        {
            Sequence = ++statusSequence,
            BatchId = displayedBatch?.BatchId ?? Guid.Empty,
            IsActive = displayedBatch != null,
            CanCancel = displayedBatch != null && !cancelRequested,
            IsCancellationRequested = cancelRequested,
            CompletedPathCount = (activeBatch != null) ? activeCompletedPathCount : 0,
            // 直下全項目を選択した入力は後で親にまとまるため、受付時の件数を取込み総数に使いません。
            Stage = activeStage ?? (displayedBatch != null
                ? new PackageInstallProgressUpdate(PackageInstallProgressKind.Prepare,
                    displayedBatch.OriginalPaths.Length > 0 ? displayedBatch.OriginalPaths[0] : displayedBatch.Paths[0],
                    0, 0)
                : null),
            Completion = completion
        };
    }

    private bool IsIdleUnsafe()
    {
        return !workerRunning
            && !cancelRequested
            && !backgroundCleanupInProgress
            && activeBatch == null
            && pendingBatch == null;
    }

    private static TaskCompletionSource<bool> CreatePendingCompletion()
    {
        return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static TaskCompletionSource<bool> CreateCompletedCompletion()
    {
        TaskCompletionSource<bool> completion = CreatePendingCompletion();
        completion.SetResult(true);
        return completion;
    }

    private static void AbandonRequests(IEnumerable<DroppedInstallBatchRequest> requests)
    {
        foreach (DroppedInstallBatchRequest request in requests ?? [])
        {
            request?.TryAbandonUnconsumedSources();
        }
    }

    private static void TryCancel(CancellationTokenSource cancellationTokenSource)
    {
        try
        {
            cancellationTokenSource?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The worker may complete between the lock snapshot and cancellation.
        }
    }

    private void ReportBatchFailure(Exception batchException)
    {
        try
        {
            batchFailed?.Invoke(batchException);
        }
        catch (Exception notificationException)
        {
            try
            {
                NLogWrapper.FileLogger?.Warn(
                    notificationException,
                    "drop_install_failure_notification_failed");
            }
            catch
            {
                // A diagnostic boundary must not strand the FIFO worker or its owned sources.
            }
        }
    }

    /// <summary>
    /// Carries a callback-free queue insertion result across the owner lock boundary.
    /// </summary>
    internal sealed class EnqueueTransition
    {
        private EnqueueTransition(
            bool accepted,
            DropInstallQueueStatusSnapshot statusSnapshot,
            bool startWorker)
        {
            Accepted = accepted;
            StatusSnapshot = statusSnapshot;
            StartWorker = startWorker;
        }

        /// <summary>
        /// Gets whether physical queue insertion succeeded.
        /// </summary>
        internal bool Accepted { get; }

        /// <summary>
        /// Gets the status captured at the insertion linearization point.
        /// </summary>
        internal DropInstallQueueStatusSnapshot StatusSnapshot { get; }

        /// <summary>
        /// Gets whether publishing this transition must start the serial worker.
        /// </summary>
        internal bool StartWorker { get; }

        /// <summary>
        /// Gets a transition that leaves request ownership with the caller.
        /// </summary>
        internal static EnqueueTransition Rejected { get; } = new(false, null, false);

        /// <summary>
        /// Creates a transition for a request physically inserted into the queue.
        /// </summary>
        internal static EnqueueTransition Accept(
            DropInstallQueueStatusSnapshot statusSnapshot,
            bool startWorker)
        {
            return new EnqueueTransition(
                accepted: true,
                statusSnapshot ?? throw new ArgumentNullException(nameof(statusSnapshot)),
                startWorker);
        }
    }
}
