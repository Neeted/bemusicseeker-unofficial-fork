using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Runtime;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Logging;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// 導入結果と非同期の進捗通知を一つの操作として受け渡します。
/// </summary>
internal interface IPackageInstallMutationPort
{
    /// <summary>受理済み操作の共通権限を、本番の内部取り込みと必須継続へ渡します。</summary>
    Task<PackageInstallCommandResult> InstallUnderAdmissionAsync(BMSLibrary library, IEnumerable<string> paths, CancellationToken token,
        IPackageInstallProgressWriter progress, LibraryOperationNotices notices, LibraryFileMutationCapability capability, IReadOnlySet<string> fullySelectedDirectories = null)
        => InstallWithProgressAsync(library, paths, token, progress, notices, fullySelectedDirectories);

    /// <summary>必要な物理scopeを確定してから停止し、交差Pを入力cleanupの終端まで外側へ引き渡します。</summary>
    async Task<PackageInstallCommandResult> InstallUnderAdmissionAsync(BMSLibrary library, IEnumerable<string> paths,
        CancellationToken token, IPackageInstallProgressWriter progress, LibraryOperationNotices notices, LibraryFileMutationCapability capability,
        Func<Task> beforePhysicalMutation, Action<LibraryFileMutationLease> retainPlaylistLease, IReadOnlySet<string> fullySelectedDirectories = null)
    {
        await beforePhysicalMutation().ConfigureAwait(false);
        return await InstallUnderAdmissionAsync(library, paths, token, progress, notices, capability, fullySelectedDirectories).ConfigureAwait(false);
    }

    /// <summary>取り込みの確定後も同じ受理操作の直接推定を待ち、実失敗と確定事実を返します。</summary>
    Task<PackageInstallCommandResult> InstallWithProgressAsync(
        BMSLibrary library,
        IEnumerable<string> installPaths,
        CancellationToken token,
        IPackageInstallProgressWriter progressWriter, LibraryOperationNotices notices, IReadOnlySet<string> fullySelectedDirectories = null);
}

internal sealed class BmsLibraryPackageInstallMutationPort : IPackageInstallMutationPort
{
    /// <summary>共通権限を借用し、取り込み・必須LR2反映・推定の実終端を返します。</summary>
    public Task<PackageInstallCommandResult> InstallUnderAdmissionAsync(BMSLibrary library, IEnumerable<string> paths, CancellationToken token,
        IPackageInstallProgressWriter progress, LibraryOperationNotices notices, LibraryFileMutationCapability capability, IReadOnlySet<string> fullySelectedDirectories = null)
        => library.InstallChartPackagesAutoWithProgressAsync(paths, token, progress, notices, reportAtTerminal: true, capability: capability, fullySelectedDirectories: fullySelectedDirectories);

    /// <summary>候補準備後に必要なPを取得し、物理停止と実導入・推定を同じL内で待ちます。P寿命は外側の入力回収まで保持します。</summary>
    public Task<PackageInstallCommandResult> InstallUnderAdmissionAsync(BMSLibrary library, IEnumerable<string> paths,
        CancellationToken token, IPackageInstallProgressWriter progress, LibraryOperationNotices notices, LibraryFileMutationCapability capability,
        Func<Task> beforePhysicalMutation, Action<LibraryFileMutationLease> retainPlaylistLease, IReadOnlySet<string> fullySelectedDirectories = null)
        => library.InstallChartPackagesAutoWithProgressAsync(paths, token, progress, notices, reportAtTerminal: true,
            capability: capability, beforePhysicalMutation: beforePhysicalMutation, retainPlaylistLease: retainPlaylistLease, fullySelectedDirectories: fullySelectedDirectories);

    /// <summary>本モデルの取り込みと直接推定を、一つの終端Taskとして実行します。</summary>
    public Task<PackageInstallCommandResult> InstallWithProgressAsync(
        BMSLibrary library,
        IEnumerable<string> installPaths,
        CancellationToken token,
        IPackageInstallProgressWriter progressWriter, LibraryOperationNotices notices, IReadOnlySet<string> fullySelectedDirectories = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        return library.InstallChartPackagesAutoWithProgressAsync(
            installPaths,
            token,
            progressWriter, notices, reportAtTerminal: true, fullySelectedDirectories: fullySelectedDirectories);
    }
}

internal sealed class PackageInstallCompletionReceipt : EventArgs
{
    /// <summary>実結果とライブラリ世代・受付要求IDを保持し、入力所有者の可変状態を公開しません。</summary>
    internal PackageInstallCompletionReceipt(
        long generation,
        IEnumerable<ChartPackage> packages,
        PackageInstallCommandResult commandResult = null,
        Guid batchId = default)
    {
        BatchId = batchId;
        Generation = generation;
        Packages = [.. (packages ?? []).Where(package => package != null)];
        CommandResult = commandResult;
        SessionReceipt = commandResult?.SessionReceipt;
    }

    /// <summary>初段・後段とセッション外の終端事実を保持します。</summary>
    internal PackageInstallCommandResult CommandResult { get; }

    internal long Generation { get; }

    /// <summary>実受付要求から引き継ぐ相関IDです。ライブラリ世代と要求の同一性を分けます。</summary>
    internal Guid BatchId { get; }

    internal IReadOnlyList<ChartPackage> Packages { get; }

    /// <summary>package install command が返した canonical operation-scoped terminal facts。</summary>
    internal LibraryMutationSessionReceipt SessionReceipt { get; }

    /// <summary>パッケージ変更前に見つかった immutable な宛先型衝突を取得します。</summary>
    internal IReadOnlyList<FileDbMutationDestinationTypeConflict> DestinationTypeConflicts =>
        CommandResult?.DestinationTypeConflicts ?? [];

    internal bool HasDurableCommit => CommandResult?.HasDurableCommit == true;

    internal bool ManualRecoveryRequired => CommandResult?.ManualRecoveryRequired == true;

    /// <summary>Gets whether package finalization failed after durable state.</summary>
    internal bool HasDurableFinalizationFailure => CommandResult?.HasDurableFinalizationFailure == true;

    internal bool CompletedWithCleanupFailure => CommandResult?.CompletedWithCleanupFailure == true;

    internal IReadOnlyList<string> RecoveryPaths => CommandResult?.RecoveryPaths ?? [];
}

internal sealed class PackageInstallFailure : EventArgs
{
    /// <summary>外側の回収が失敗しても、同じ要求の確定事実と元例外を保持します。</summary>
    internal PackageInstallFailure(long generation, IEnumerable<string> paths, Exception exception,
        PackageInstallCommandResult commandResult = null, Guid batchId = default)
    {
        BatchId = batchId;
        Generation = generation;
        Paths = [.. (paths ?? []).Where(path => !string.IsNullOrWhiteSpace(path))];
        Exception = exception ?? throw new ArgumentNullException(nameof(exception));
        CommandResult = commandResult;
    }

    internal long Generation { get; }

    internal IReadOnlyList<string> Paths { get; }

    internal Exception Exception { get; }

    /// <summary>故障した実受付要求の相関IDです。可変な入力所有者は公開しません。</summary>
    internal Guid BatchId { get; }

    /// <summary>Gets mutation facts produced before the lifecycle failure.</summary>
    internal PackageInstallCommandResult CommandResult { get; }
}

/// <summary>実batchの終端事実です。保留のみの正常結果も、利用者向け完了通知を増やさず伝えます。</summary>
/// <param name="BatchId">実受付要求の相関IDです。</param>
/// <param name="Generation">要求を処理したライブラリ世代です。</param>
/// <param name="CommandResult">実処理が返した確定事実です。未実行・取消・結果生成前の例外ではnullです。</param>
/// <param name="Failure">入力回収を含む実workflowの故障です。</param>
internal sealed record PackageInstallBatchTerminal(Guid BatchId, long Generation, PackageInstallCommandResult CommandResult, Exception Failure);

/// <summary>
/// パッケージ導入の全入口を所有し、一要求の受付、ライブラリ世代、
/// 入力確保・回収と実処理の終端、完了・失敗通知の順序を管理します。
/// </summary>
internal sealed partial class PackageInstallWorkflowOwner
{
    private readonly object syncRoot = new();

    private readonly IUiDialogService dialogs;

    private readonly ChartFileOperationSynchronizer chartFileOperations;

    private readonly ChartMutationActivityOwner chartMutationActivity;

    private readonly IPackageInstallMutationPort mutationPort;

    private readonly IChartMutationPlaybackPort playback;

    private readonly DroppedInstallIngressMaterializer droppedInstallIngressMaterializer;

    private readonly Func<Action, bool> tryDispatchToUi;

    private readonly Action<Exception> reportNotificationFailure;

    private readonly List<QueueProcessorContext> queueProcessors = [];

    private BMSLibrary library;

    private long generation;

    private int shutdownState;

    private readonly object statusPublicationGate = new();

    private ActiveStatusPublication activeStatusPublication;

    private long latestStatusSequenceGeneration = long.MinValue;

    private long latestStatusSequence;

    /// <summary>共通の変更受付、再生停止、UI通知を接続し、各バッチの停止待ちから導入・queue終端までを所有します。</summary>
    internal PackageInstallWorkflowOwner(
        IUiDialogService dialogs,
        ChartFileOperationSynchronizer chartFileOperations,
        ChartMutationActivityOwner chartMutationActivity,
        IPackageInstallMutationPort mutationPort,
        IChartMutationPlaybackPort playback,
        Func<Action, bool> tryDispatchToUi,
        Action<Exception> reportNotificationFailure = null,
        DroppedInstallIngressMaterializer droppedInstallIngressMaterializer = null)
    {
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        this.chartFileOperations = chartFileOperations ?? throw new ArgumentNullException(nameof(chartFileOperations));
        this.chartMutationActivity = chartMutationActivity ?? throw new ArgumentNullException(nameof(chartMutationActivity));
        this.mutationPort = mutationPort ?? throw new ArgumentNullException(nameof(mutationPort));
        this.playback = playback ?? throw new ArgumentNullException(nameof(playback));
        this.tryDispatchToUi = tryDispatchToUi ?? throw new ArgumentNullException(nameof(tryDispatchToUi));
        this.reportNotificationFailure = reportNotificationFailure;
        this.droppedInstallIngressMaterializer = droppedInstallIngressMaterializer
            ?? CreateProductionDroppedInstallIngressMaterializer();
        lock (syncRoot)
        {
            queueProcessors.Add(CreateQueueProcessorUnsafe(0, null));
        }
    }

    internal event Action<DropInstallQueueStatusSnapshot> StatusChanged;

    internal event Action<PackageInstallCompletionReceipt> CompletionPublished;

    internal event Action<PackageInstallFailure> FailurePublished;

    /// <summary>利用者向け通知の有無と別に、実処理と入力回収後の同一batch結果を読取り専用で通知します。</summary>
    internal event Action<PackageInstallBatchTerminal> BatchTerminated;

    /// <summary>実受付済み入力を、同期的な終端も発生し得るqueue公開より先に通知します。</summary>
    internal event Action<ScenarioInstallStarted> BatchStarted;

    /// <summary>
    /// Reports that the package-install owner received a cancellation request.
    /// </summary>
    internal event Action CancelAllRequested;

    internal bool IsActive
    {
        get
        {
            lock (syncRoot)
            {
                PruneIdleRetiredQueuesUnsafe();
                if (queueProcessors.Count == 0)
                {
                    return false;
                }
                QueueProcessorContext current = queueProcessors[queueProcessors.Count - 1];
                return current.OperationLease != null || !current.Processor.IsIdle;
            }
        }
    }

    internal bool IsIdle
    {
        get
        {
            lock (syncRoot)
            {
                PruneIdleRetiredQueuesUnsafe();
                return queueProcessors.All(queue => queue.OperationLease == null && queue.Processor.IsIdle);
            }
        }
    }

    /// <summary>
    /// Captures all current and retired queue lifecycles and completes when that snapshot is idle.
    /// </summary>
    internal Task WaitForIdleAsync()
    {
        Task[] idleTasks;
        lock (syncRoot)
        {
            idleTasks = [.. queueProcessors.Select(queue => queue.InputAcquisitionCompletion == null
                ? queue.Processor.WaitForIdleAsync()
                : WaitForAcquisitionAndIdleAsync(queue.InputAcquisitionCompletion.Task, queue.Processor))];
            PruneIdleRetiredQueuesUnsafe();
        }

        return idleTasks.Length switch
        {
            0 => Task.CompletedTask,
            1 => idleTasks[0],
            _ => Task.WhenAll(idleTasks)
        };
    }

    /// <summary>受理済み入力の確保・回収と、その後に開始する導入処理の実終端を待ちます。</summary>
    private static async Task WaitForAcquisitionAndIdleAsync(Task acquisition, DropInstallQueueProcessor processor)
    {
        await acquisition.ConfigureAwait(false);
        await processor.WaitForIdleAsync().ConfigureAwait(false);
    }

    internal void AttachLibrary(BMSLibrary nextLibrary)
    {
        QueueProcessorContext previousQueue;
        lock (syncRoot)
        {
            PruneIdleRetiredQueuesUnsafe();
            if (ReferenceEquals(library, nextLibrary))
            {
                return;
            }
            library = nextLibrary;
            Interlocked.Increment(ref generation);
            previousQueue = queueProcessors[queueProcessors.Count - 1];
            previousQueue.AcceptingAdmissions = false;
            queueProcessors.Add(CreateQueueProcessorUnsafe(generation, nextLibrary));
        }
        previousQueue.Processor.CancelAll();
        DispatchNotification(() => StatusChanged?.Invoke(new DropInstallQueueStatusSnapshot()));
    }

    internal void DetachLibrary()
    {
        AttachLibrary(null);
    }

    /// <summary>入力を導入 queue へ渡し、Busy・受付停止を含む未受理を呼出元へ返します。</summary>
    internal bool Enqueue(IEnumerable<string> paths)
    {
        string[] pathSnapshot = [.. (paths ?? []).Where(path => !string.IsNullOrWhiteSpace(path))];
        return pathSnapshot.Length > 0
            && TryEnqueue(new DroppedInstallBatchRequest(pathSnapshot));
    }

    /// <summary>
    /// 共通の変更受付を取得できた要求だけを受理します。
    /// 実行中の追加要求は予約せず、未引渡しの所有入力を回収します。
    /// </summary>
    internal bool TryEnqueue(DroppedInstallBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        DroppedInstallIngressAcquisitionResult result = AcquireAndTryEnqueue(
            () => DroppedInstallIngressAcquisitionResult.Success(request));
        if (!result.Succeeded)
        {
            request.TryAbandonUnconsumedSources();
            return false;
        }
        return true;
    }

    /// <summary>単一パスの導入要求が受理されたかを返します。</summary>
    internal bool EnqueueSingle(string path)
    {
        return Enqueue(string.IsNullOrWhiteSpace(path) ? [] : [path]);
    }

    /// <summary>
    /// 副作用前に共通受付で可否を決め、受理した短命なFileDrop入力を同期的に確保します。
    /// 確保失敗では元の失敗分類・例外を返し、確保・回収の終端まで保持した受付を解放します。
    /// </summary>
    internal DroppedInstallIngressAcquisitionResult AcquireAndTryEnqueueDroppedPaths(
        IEnumerable<string> paths)
    {
        return AcquireAndTryEnqueue(() => droppedInstallIngressMaterializer.Acquire(paths));
    }

    /// <summary>入力確保から引渡しまで共通受付を保持し、世代切替時も未引渡し入力の回収を追跡します。</summary>
    private DroppedInstallIngressAcquisitionResult AcquireAndTryEnqueue(
        Func<DroppedInstallIngressAcquisitionResult> acquire, BMSLibrary expectedLibrary = null, Action<Task> captureTerminal = null)
    {
        QueueProcessorContext queue = null;
        DropInstallQueueProcessor.EnqueueTransition transition = null;
        DroppedInstallIngressAcquisitionResult acquisition = null;
        TaskCompletionSource<bool> acquisitionCompletion = null;
        lock (syncRoot)
        {
            QueueProcessorContext candidate = queueProcessors[queueProcessors.Count - 1];
            if (Volatile.Read(ref shutdownState) == 0
                && candidate.AcceptingAdmissions
                && candidate.Library != null
                && (expectedLibrary == null || ReferenceEquals(expectedLibrary, candidate.Library))
                && candidate.OperationLease == null
                && chartFileOperations.TryEnter(out IDisposable operationLease))
            {
                queue = candidate;
                queue.OperationLease = operationLease;
                acquisitionCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                queue.InputAcquisitionCompletion = acquisitionCompletion;
            }
        }
        if (queue != null)
        {
            try
            {
                acquisition = acquire();
                if (!acquisition.Succeeded)
                {
                    return acquisition;
                }
                lock (syncRoot)
                {
                    if (Volatile.Read(ref shutdownState) == 0 && queue.AcceptingAdmissions)
                    {
                        transition = queue.Processor.TryEnqueueCore(acquisition.Request);
                        if (transition.Accepted) { captureTerminal?.Invoke(queue.Processor.WaitForIdleAsync()); }
                    }
                }
            }
            finally
            {
                try
                {
                    if (transition?.Accepted != true)
                    {
                        acquisition?.Request?.TryAbandonUnconsumedSources();
                    }
                }
                finally
                {
                    lock (syncRoot)
                    {
                        queue.InputAcquisitionCompletion = null;
                        if (transition?.Accepted != true)
                        {
                            queue.OperationLease.Dispose();
                            queue.OperationLease = null;
                        }
                        // 継続は非同期で実行する。待機側が未完了の確保Taskを見失わないよう、記録解放と完了を一体で公開する。
                        acquisitionCompletion.TrySetResult(true);
                    }
                }
            }
            if (transition?.Accepted == true)
            {
                if (BatchStarted != null)
                {
                    var started = new ScenarioInstallStarted(acquisition.Request.BatchId, [.. acquisition.Request.OriginalPaths]);
                    foreach (Action<ScenarioInstallStarted> observer in BatchStarted.GetInvocationList())
                    {
                        try { observer(started); }
                        catch (Exception failure) { Task.FromException(failure).ObserveFault("installBatchObserver"); }
                    }
                }
                queue.Processor.PublishEnqueueTransition(transition);
                return acquisition;
            }
        }
        return DroppedInstallIngressAcquisitionResult.Failure(
            DroppedInstallIngressFailureKind.QueueRejected,
            new InvalidOperationException("The package install workflow is busy or not accepting requests."));
    }

    internal void CancelAll()
    {
        NotifyCancelAllRequested();
        QueueProcessorContext queue;
        lock (syncRoot)
        {
            queue = queueProcessors[queueProcessors.Count - 1];
        }
        queue.Processor.CancelAll();
    }

    private void NotifyCancelAllRequested()
    {
        try
        {
            CancelAllRequested?.Invoke();
        }
        catch (Exception exception)
        {
            ReportNotificationFailure(exception);
        }
    }

    internal void RequestShutdown()
    {
        QueueProcessorContext[] queues;
        lock (syncRoot)
        {
            Volatile.Write(ref shutdownState, 1);
            Interlocked.Increment(ref generation);
            queues = [.. queueProcessors];
            foreach (QueueProcessorContext queue in queues)
            {
                queue.AcceptingAdmissions = false;
            }
        }
        foreach (QueueProcessorContext queue in queues)
        {
            queue.Processor.CancelAll();
        }
    }

    private QueueProcessorContext CreateQueueProcessorUnsafe(long processorGeneration, BMSLibrary processorLibrary)
    {
        var context = new QueueProcessorContext(processorGeneration, processorLibrary);
        context.Processor = new DropInstallQueueProcessor(
            (request, token) =>
            {
                context.ActiveBatch = request;
                return ProcessBatchAsync(context, request, token);
            },
            snapshot => PublishQueueStatus(context, snapshot),
            exception => PublishBatchFailure(context, exception));
        return context;
    }

    private async Task ProcessBatchAsync(QueueProcessorContext context, DroppedInstallBatchRequest request, CancellationToken token)
    {
        BMSLibrary currentLibrary;
        long currentGeneration;
        lock (syncRoot)
        {
            currentLibrary = context.Library;
            currentGeneration = context.Generation;
        }
        if (currentLibrary == null)
        {
            throw new InvalidOperationException("Package install requested before a library was attached.");
        }
        if (token.IsCancellationRequested || !IsCurrentGeneration(currentGeneration, currentLibrary))
        {
            return;
        }

        CancellationToken queueToken = token;
        using CancellationTokenSource linkedCancellation = request.Collection == null ? null
            : CancellationTokenSource.CreateLinkedTokenSource(token, request.Collection.Token);
        token = linkedCancellation?.Token ?? token;
        var progressWriter = new PackageInstallProgressWriter(this, context);
        PackageInstallCommandResult commandResult;
        Exception terminalFailure;
        try
        {
            (commandResult, terminalFailure) = await ExecuteInstallBatchAsync(context, currentGeneration, currentLibrary, request,
                token, progressWriter, context.OperationLease, lease => context.PlaylistLease = lease).ConfigureAwait(false);
            if (request.Collection != null)
            {
                if (!queueToken.IsCancellationRequested && IsCurrentGeneration(currentGeneration, currentLibrary)
                    && IsOnlyCollectionCancellation(request.Collection, token, commandResult, terminalFailure))
                {
                    request.Collection.CancelledBeforeExecutionByCaller = commandResult == null;
                    terminalFailure = null;
                    // 収集元の取消で残った未処理分は警告にせず、確定した実receiptと公開済みパッケージを通知へ引き継ぐ。
                    if (commandResult != null)
                    {
                        commandResult = new PackageInstallCommandResult(commandResult.RegisteredPackages, commandResult.SessionReceipt,
                            estimatedInstallReceipt: commandResult.EstimatedInstallReceipt, collectionPendingReceipt: commandResult.CollectionPendingReceipt);
                    }
                }
                request.Collection.CommandResult = commandResult;
                request.Collection.Failure = terminalFailure;
                request.Collection.TerminalState = currentLibrary.ReadCollectionInstallState(request.Collection, atExecutionTerminal: commandResult != null);
            }
        }
        catch (Exception failure)
        {
            if (request.Collection != null) { request.Collection.Failure = failure; }
            throw;
        }
        // 既存通知の空集合判定と、実処理が結果を生成したかの観測を分けます。
        PackageInstallCommandResult actualResult = commandResult;
        commandResult ??= new PackageInstallCommandResult([], null);
        IReadOnlyList<ChartPackage> packages = commandResult.RegisteredPackages;
        if (!IsCurrentGeneration(currentGeneration, currentLibrary))
        {
            return;
        }
        if (terminalFailure != null)
        {
            var failure = new PackageInstallFailure(currentGeneration, request.OriginalPaths,
                terminalFailure, commandResult, request.BatchId);
            QueueTerminalNotification(context, () =>
            {
                if (IsCurrentGeneration(currentGeneration, currentLibrary))
                {
                    FailurePublished?.Invoke(failure);
                }
            }, terminalFailure);
            QueueBatchTerminal(context, request.BatchId, actualResult, terminalFailure);
            return;
        }
        if (packages.Count == 0
            && !commandResult.HasRequiredFailure
            && commandResult.DestinationTypeConflicts.Count == 0
            && !commandResult.CompletedWithCleanupFailure
            && commandResult.UnprocessedPackages.Count == 0)
        {
            QueueBatchTerminal(context, request.BatchId, actualResult, null);
            return;
        }
        var receipt = new PackageInstallCompletionReceipt(currentGeneration, packages, commandResult, request.BatchId);
        QueueTerminalNotification(context, () =>
        {
            if (IsCurrentGeneration(currentGeneration, currentLibrary))
            {
                CompletionPublished?.Invoke(receipt);
            }
        });
        QueueBatchTerminal(context, request.BatchId, actualResult, null);
    }

    private void QueueBatchTerminal(QueueProcessorContext context, Guid batchId, PackageInstallCommandResult result, Exception failure)
    {
        // 事前購読がない通常経路には空のDispatcher通知を増やしません。
        if (BatchTerminated is null) { return; }
        var terminal = new PackageInstallBatchTerminal(batchId, context.Generation, result, failure);
        // 既存通知とは別に配送し、observer故障を業務結果や利用者通知へ混ぜません。
        // queueが入力を回収して受付を解放するまで、外部observerを呼びません。
        QueueTerminalNotification(context, () =>
        {
            if (IsCurrentGeneration(context.Generation, context.Library)) { BatchTerminated?.Invoke(terminal); }
        });
    }

    /// <summary>実取り込みと回収を同じ受付内で待ち、確定前の失敗でも準備診断を保持します。任意の結果案内は受付解放後の既存終端通知へ渡します。</summary>
    private async Task<(PackageInstallCommandResult Result, Exception Failure)> ExecuteInstallBatchAsync(
        QueueProcessorContext context,
        long expectedGeneration,
        BMSLibrary library,
        DroppedInstallBatchRequest request,
        CancellationToken token,
        IPackageInstallProgressWriter progressWriter, IDisposable operationLease, Action<LibraryFileMutationLease> retainPlaylistLease)
    {
        using LibraryFileMutationCapability capability = chartFileOperations.CreateMutationCapability(operationLease);
        Exception terminalFailure = null;
        string[] normalizedInstallPaths = [.. (request?.Paths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))];
        if (normalizedInstallPaths.Length == 0 || token.IsCancellationRequested)
        {
            return (null, null);
        }

        // 一つの導入の案内を、段階・スレッドによらず一つへ集めます。モデルの操作が戻った後（成功・例外・取消のいずれでも）に取得し、受付の解放後に表示します。
        var notices = new LibraryOperationNotices();
        IDisposable activityLease = null;
        bool mutationAllowed = true;
        var failures = new List<ExceptionDispatchInfo>();
        PackageInstallCommandResult commandResult = null;
        try
        {
            // queue が受理から drain 終端まで共通受付を所有する。batch ごとに再取得しない。
            activityLease = chartMutationActivity.Enter();
            if (token.IsCancellationRequested
                || !IsCurrentGeneration(expectedGeneration, library))
            {
                mutationAllowed = false;
            }
            else
            {
                if (!request.TransferSourceOwnershipToInstaller())
                {
                    mutationAllowed = false;
                }
                else
                {
                    Task<PackageInstallCommandResult> installation = request.Collection == null
                        ? mutationPort.InstallUnderAdmissionAsync(library, normalizedInstallPaths, token, progressWriter, notices, capability,
                            playback.StopPlaybackForMutationAsync, retainPlaylistLease, request.FullySelectedDirectories)
                        : library.InstallChartPackagesAutoWithProgressAsync(normalizedInstallPaths, token, progressWriter, notices,
                            reportAtTerminal: true, capability: capability, beforePhysicalMutation: playback.StopPlaybackForMutationAsync,
                            retainPlaylistLease: retainPlaylistLease, collection: request.Collection);
                    commandResult = await installation.ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Package install mutation returned no result.");
                    failures.AddRange(commandResult.WorkflowFailures.Concat(commandResult.InputCleanupFailures.Select(failure => failure.Failure))
                        .Distinct().Select(ExceptionDispatchInfo.Capture));
                    if (commandResult.EstimationFailure != null)
                    {
                        failures.Add(ExceptionDispatchInfo.Capture(commandResult.EstimationFailure));
                    }
                }
            }
        }
        catch (Exception exception)
        {
            failures.Add(ExceptionDispatchInfo.Capture(exception));
        }
        finally
        {
            if (progressWriter is PackageInstallProgressWriter packageProgressWriter)
            {
                packageProgressWriter.Seal();
            }
            if (activityLease != null)
            {
                CaptureCleanupFailure(activityLease.Dispose, failures);
            }
            IReadOnlyList<BMSLibrary.OperationDialogMessage> messages = notices.Snapshot();
            if (messages.Count > 0)
            {
                // OK-only の情報通知で worker を止めない。確認が必要な入力は mutation 前に解決済み。
                QueueTerminalNotification(context, () =>
                {
                    if (IsCurrentGeneration(expectedGeneration, library))
                    {
                        FileDbMutationReport.ShowOperationMessagesAsync(
                            dialogs, messages, reportNotificationFailure).ObserveFault();
                    }
                    else
                    {
                        // 終了の要求とライブラリの差替えの後は表示せず、表示しなかったことだけを診断へ残します。
                        NLogWrapper.FileLogger?.Warn("package_install_notice_skipped reason=shutdown_or_stale_generation count=" + messages.Count);
                    }
                }, noticeCount: messages.Count);
            }
        }

        try { await library.CompleteAcceptedDuplicateDataAsync(capability).ConfigureAwait(false); }
        catch (Exception failure) { failures.Add(ExceptionDispatchInfo.Capture(failure)); }

        if (failures.Count > 0 && (commandResult != null || request.Collection != null))
        {
            terminalFailure = failures.Count == 1 ? failures[0].SourceException
                : new AggregateException(failures.Select(failure => failure.SourceException));
            return (commandResult, terminalFailure);
        }
        switch (failures.Count)
        {
            case 0:
                return (mutationAllowed
                    ? commandResult
                    : null, null);
            case 1:
                failures[0].Throw();
                break;
            default:
                throw new AggregateException(failures.Select(failure => failure.SourceException));
        }
        return (null, null);
    }

    private static void CaptureCleanupFailure(Action cleanup, List<ExceptionDispatchInfo> failures)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception)
        {
            failures.Add(ExceptionDispatchInfo.Capture(exception));
        }
    }

    private void PublishQueueStatus(QueueProcessorContext context, DropInstallQueueStatusSnapshot snapshot)
    {
        DropInstallQueueStatusSnapshot copy = snapshot ?? new DropInstallQueueStatusSnapshot();
        (Action Notification, Exception Failure, int NoticeCount)[] terminalNotifications = [];
        if (!copy.IsActive)
        {
            lock (syncRoot)
            {
                // 表示の generation 判定より先に drain 済み lease を解放する。
                // 遅い inactive 通知の間に追加された batch の lease は解放しない。
                if (context.Processor.IsIdle)
                {
                    context.PlaylistLease?.Dispose();
                    context.PlaylistLease = null;
                    context.OperationLease?.Dispose();
                    context.OperationLease = null;
                    terminalNotifications = [.. context.TerminalNotifications];
                    context.TerminalNotifications.Clear();
                }
            }
        }
        // 後続 batch と source cleanup が受付を所有する間は terminal を呼ばない。
        // 受付解放と切り離した通知を lock 外で発行し、subscriber の再入も許可する。
        foreach ((Action notification, Exception failure, int noticeCount) in terminalNotifications)
        {
            if (IsCurrentGeneration(context.Generation, context.Library))
            {
                DispatchNotification(notification, failure);
            }
            else
            {
                // 世代が古い終端は配送しないので、その終端が運ぶ集めた案内も表示しません。案内を運ぶ終端だけ、捨てた件数を診断へ残します。
                if (noticeCount > 0)
                {
                    NLogWrapper.FileLogger?.Warn("package_install_notice_skipped reason=stale_generation_terminal_dropped count=" + noticeCount);
                }
                if (failure != null)
                {
                    ReportNotificationFailure(failure);
                }
            }
        }
        if (!IsCurrentGeneration(context.Generation, null, allowNullLibrary: true))
        {
            return;
        }
        bool schedule;
        ActiveStatusPublication publication = null;
        lock (statusPublicationGate)
        {
            if (latestStatusSequenceGeneration != context.Generation)
            {
                latestStatusSequenceGeneration = context.Generation;
                latestStatusSequence = 0L;
            }
            if (copy.Sequence <= latestStatusSequence)
            {
                return;
            }
            latestStatusSequence = copy.Sequence;

            if (!copy.IsActive)
            {
                if (activeStatusPublication != null
                    && activeStatusPublication.Generation == context.Generation)
                {
                    activeStatusPublication.TerminalQueued = true;
                }
                schedule = false;
            }
            else
            {
                publication = activeStatusPublication;
                if (publication == null
                    || publication.Generation != context.Generation
                    || publication.TerminalQueued)
                {
                    if (publication != null)
                    {
                        publication.Superseded = true;
                    }
                    publication = new ActiveStatusPublication(context.Generation, copy);
                    activeStatusPublication = publication;
                    schedule = true;
                }
                else
                {
                    publication.Snapshot = copy;
                    schedule = false;
                }
            }
        }
        if (!copy.IsActive)
        {
            DispatchNotification(() =>
            {
                if (IsCurrentGeneration(context.Generation, null, allowNullLibrary: true))
                {
                    StatusChanged?.Invoke(copy);
                }
            });
            return;
        }
        if (!schedule)
        {
            return;
        }
        if (!DispatchNotification(() => DrainActiveQueueStatus(publication)))
        {
            lock (statusPublicationGate)
            {
                if (ReferenceEquals(activeStatusPublication, publication))
                {
                    activeStatusPublication = null;
                }
            }
        }
    }

    private void DrainActiveQueueStatus(ActiveStatusPublication publication)
    {
        DropInstallQueueStatusSnapshot snapshot;
        lock (statusPublicationGate)
        {
            if (publication.Superseded)
            {
                return;
            }
            snapshot = publication.Snapshot;
            if (ReferenceEquals(activeStatusPublication, publication))
            {
                activeStatusPublication = null;
            }
        }
        if (snapshot != null
            && IsCurrentGeneration(publication.Generation, null, allowNullLibrary: true))
        {
            StatusChanged?.Invoke(snapshot);
        }
    }

    private sealed class ActiveStatusPublication
    {
        internal ActiveStatusPublication(
            long generation,
            DropInstallQueueStatusSnapshot snapshot)
        {
            Generation = generation;
            Snapshot = snapshot;
        }

        internal long Generation { get; }

        internal DropInstallQueueStatusSnapshot Snapshot { get; set; }

        internal bool TerminalQueued { get; set; }

        internal bool Superseded { get; set; }
    }

    /// <summary>
    /// Converts immutable package progress facts into queue-owned status
    /// updates. The writer is sealed before terminal cleanup so a late source
    /// callback cannot update a later batch.
    /// </summary>
    private sealed class PackageInstallProgressWriter : IPackageInstallProgressWriter
    {
        private readonly PackageInstallWorkflowOwner owner;

        private readonly QueueProcessorContext context;

        private int completedPathCount;

        private int sealedState;

        internal PackageInstallProgressWriter(
            PackageInstallWorkflowOwner owner,
            QueueProcessorContext context)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
            this.context = context ?? throw new ArgumentNullException(nameof(context));
        }

        public void TryWrite(PackageInstallProgressUpdate update)
        {
            if (Volatile.Read(ref sealedState) != 0)
            {
                return;
            }

            try
            {
                switch (update.Kind)
                {
                    case PackageInstallProgressKind.SourceProcessed:
                        int processed = Interlocked.Increment(ref completedPathCount);
                        context.Processor.ReportActiveBatchProgress(processed);
                        break;
                    case PackageInstallProgressKind.ArchiveExtractStarted:
                        context.Processor.ReportActiveBatchCurrentWork(
                            update.Index,
                            update.Total,
                            GetInstallPathDisplayName(update.Path));
                        break;
                }
            }
            catch (Exception exception)
            {
                owner.ReportNotificationFailure(exception);
            }
        }

        internal void Seal()
        {
            Interlocked.Exchange(ref sealedState, 1);
        }
    }

    private void PublishBatchFailure(QueueProcessorContext context, Exception exception)
    {
        if (exception == null)
        {
            return;
        }
        if (context.Library == null)
        {
            ReportNotificationFailure(exception);
            return;
        }
        if (!IsCurrentGeneration(context.Generation, context.Library))
        {
            ReportNotificationFailure(exception);
            return;
        }
        var failure = new PackageInstallFailure(context.Generation, context.ActiveBatch?.OriginalPaths, exception,
            batchId: context.ActiveBatch?.BatchId ?? Guid.Empty);
        QueueTerminalNotification(context, () =>
        {
            if (IsCurrentGeneration(context.Generation, context.Library))
            {
                FailurePublished?.Invoke(failure);
            }
            else
            {
                ReportNotificationFailure(exception);
            }
        }, exception);
        QueueBatchTerminal(context, failure.BatchId, null, exception);
    }

    private void QueueTerminalNotification(
        QueueProcessorContext context,
        Action notification,
        Exception failure = null,
        int noticeCount = 0)
    {
        lock (syncRoot)
        {
            context.TerminalNotifications.Add((notification, failure, noticeCount));
        }
    }

    private bool DispatchNotification(Action notification, Exception dispatchFailure = null)
    {
        if (notification == null)
        {
            return false;
        }
        try
        {
            bool dispatched = tryDispatchToUi(() =>
            {
                try
                {
                    notification();
                }
                catch (Exception exception)
                {
                    ReportNotificationFailure(dispatchFailure ?? exception);
                    if (dispatchFailure != null && !ReferenceEquals(dispatchFailure, exception))
                    {
                        ReportNotificationFailure(exception);
                    }
                }
            });
            if (!dispatched)
            {
                ReportNotificationFailure(dispatchFailure
                    ?? new InvalidOperationException("The UI dispatcher is shutting down."));
            }
            return dispatched;
        }
        catch (Exception exception)
        {
            ReportNotificationFailure(dispatchFailure ?? exception);
            if (dispatchFailure != null && !ReferenceEquals(dispatchFailure, exception))
            {
                ReportNotificationFailure(exception);
            }
            return false;
        }
    }

    private void ReportNotificationFailure(Exception exception)
    {
        if (exception == null || reportNotificationFailure == null)
        {
            return;
        }
        try
        {
            reportNotificationFailure(exception);
        }
        catch
        {
            // A reporting boundary must not corrupt the queue lifecycle.
        }
    }

    private bool IsCurrentGeneration(long expectedGeneration, BMSLibrary expectedLibrary, bool allowNullLibrary = false)
    {
        return Volatile.Read(ref shutdownState) == 0
            && Interlocked.Read(ref generation) == expectedGeneration
            && (allowNullLibrary || ReferenceEquals(library, expectedLibrary));
    }

    private void PruneIdleRetiredQueuesUnsafe()
    {
        for (int index = queueProcessors.Count - 2; index >= 0; index--)
        {
            if (queueProcessors[index].InputAcquisitionCompletion == null
                && queueProcessors[index].Processor.IsIdleReceiptCompleted)
            {
                queueProcessors.RemoveAt(index);
            }
        }
    }

    private sealed class QueueProcessorContext(long generation, BMSLibrary library)
    {
        internal long Generation { get; } = generation;

        internal BMSLibrary Library { get; } = library;

        internal DropInstallQueueProcessor Processor { get; set; }

        internal DroppedInstallBatchRequest ActiveBatch { get; set; }

        /// <summary>最初の受理から worker・未引渡し source cleanup の終端まで所有する共通受付。</summary>
        internal IDisposable OperationLease { get; set; }

        /// <summary>物理scopeの確定後に追加取得したP。全workerと受理入力cleanupの実終端で解放します。</summary>
        internal LibraryFileMutationLease PlaylistLease { get; set; }

        /// <summary>短命な入力確保をロック外で実行し、終了・世代切替時にも回収終端まで追跡します。</summary>
        internal TaskCompletionSource<bool> InputAcquisitionCompletion { get; set; }

        /// <summary>受理済み batch の結果を、共通受付の解放後に一度だけ発行するため保持します。</summary>
        internal List<(Action Notification, Exception Failure, int NoticeCount)> TerminalNotifications { get; } = [];

        /// <summary>
        /// Gets or sets whether the owner may linearize a new admission against this generation.
        /// </summary>
        internal bool AcceptingAdmissions { get; set; } = true;

    }

    private static string GetInstallPathDisplayName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        string trimmed = path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        string fileName = System.IO.Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(fileName) ? path : fileName;
    }

    private static DroppedInstallIngressMaterializer CreateProductionDroppedInstallIngressMaterializer()
    {
        return new DroppedInstallIngressMaterializer(
            Path.GetTempPath(),
            TempDirectoryPublisher.IsManagedPath,
            () => TempDirectoryPublisher.Get("drop-ingress"),
            root => TempDirectoryPublisher.TryDeleteManagedPath(
                root,
                info => NLogWrapper.FileLogger?.Info(info + " reason=drop_ingress_abandoned"),
                (path, exception) => NLogWrapper.FileLogger?.Warn(
                    exception,
                    "temp_cleanup_failed reason=drop_ingress_abandoned path=" + path)),
            (path, exception) => NLogWrapper.FileLogger?.Warn(
                exception,
                "temp_cleanup_failed reason=drop_ingress_abandoned path=" + path));
    }
}
