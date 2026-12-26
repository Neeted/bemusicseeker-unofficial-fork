using System;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Views.Dialogs;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;

namespace BeMusicSeeker.ViewModels;

internal sealed class MaintenanceRescanCompletionReceipt : EventArgs
{
    internal MaintenanceRescanCompletionReceipt(long generation, bool canceled, MaintenanceWorkflowResult result)
    {
        Generation = generation;
        Canceled = canceled;
        Result = MaintenanceWorkflowResultFacts.From(result);
    }

    internal long Generation { get; }

    internal bool Canceled { get; }

    internal MaintenanceWorkflowResultFacts Result { get; }
}

internal sealed class MaintenanceRescanFailure : EventArgs
{
    internal MaintenanceRescanFailure(long generation, Exception exception)
    {
        Generation = generation;
        Exception = exception ?? throw new ArgumentNullException(nameof(exception));
    }

    internal long Generation { get; }

    internal Exception Exception { get; }
}

internal enum MaintenanceRescanStartStatus
{
    Started,
    Rejected,
    NotStarted,
    Failed,

    /// <summary>共通受付Lの使用中（同じ所有者の実行中を含む）で副作用前に拒否し、受付使用中の警告を一度だけ表示しました。</summary>
    RejectedBusy
}

internal sealed class MaintenanceRescanStartResult
{
    private MaintenanceRescanStartResult(MaintenanceRescanStartStatus status, Exception failure)
    {
        Status = status;
        Failure = failure;
    }

    internal MaintenanceRescanStartStatus Status { get; }

    internal Exception Failure { get; }

    internal bool Started => Status == MaintenanceRescanStartStatus.Started;

    internal static MaintenanceRescanStartResult StartedResult { get; } =
        new(MaintenanceRescanStartStatus.Started, null);

    internal static MaintenanceRescanStartResult Rejected { get; } =
        new(MaintenanceRescanStartStatus.Rejected, null);

    internal static MaintenanceRescanStartResult NotStarted { get; } =
        new(MaintenanceRescanStartStatus.NotStarted, null);

    /// <summary>受付使用中による未受理です。警告は所有者が表示済みで、失敗を持ちません。</summary>
    internal static MaintenanceRescanStartResult RejectedBusy { get; } =
        new(MaintenanceRescanStartStatus.RejectedBusy, null);

    internal static MaintenanceRescanStartResult Failed(Exception failure)
    {
        return new(
            MaintenanceRescanStartStatus.Failed,
            failure ?? throw new ArgumentNullException(nameof(failure)));
    }
}

/// <summary>選択した所持譜面と保留項目を再検査する実行です。受理済みの権限・進捗・取消・読込み失敗の収集先を実モデルへ渡します。</summary>
internal delegate MaintenanceWorkflowResult SelectedMaintenanceRescanExecutor(
    BMSLibrary library,
    ChartResourceHealthRequest request,
    Action<MaintenanceWorkflowProgress> progress,
    CancellationToken cancellationToken,
    LibraryFileMutationCapability capability,
    MaintenanceReadFailureCollector readFailures);

/// <summary>選択した所持譜面と保留項目の文字コードを、指定・マーク・再判定する実行です。受理済みの権限・進捗・取消・読込み失敗の収集先を実モデルへ渡します。</summary>
internal delegate MaintenanceWorkflowResult SelectedChartEncodingExecutor(
    BMSLibrary library,
    SelectedChartEncodingRequest request,
    Action<MaintenanceWorkflowProgress> progress,
    CancellationToken cancellationToken,
    LibraryFileMutationCapability capability,
    MaintenanceReadFailureCollector readFailures);

/// <summary>共有の進捗の行が表示する、保守の操作の種類です。</summary>
internal enum ChartMaintenanceKind
{
    /// <summary>全譜面または選択譜面の再スキャンです。</summary>
    Rescan,

    /// <summary>選択譜面の文字コードの指定・修正済みマーク・再判定です。</summary>
    Encoding
}

/// <summary>
/// 全所持再検査・選択譜面の再検査・選択譜面の文字コード操作のLをworker起動前に受理し、モデル保存と必須通知・取消回収の実終端まで追跡します。
/// 受付・worker起動・進捗・取消・終端通知・読込み失敗の案内は共有し、違いは確認の有無・対象・結果の返し方・進捗の行の表示名だけです。
/// </summary>
internal sealed class ChartMaintenanceWorkflowOwner
{
    private const string AllOwnedScope = "all_owned";

    private const string SelectedScope = "selected";

    private const string EncodingScope = "encoding";

    private readonly object syncRoot = new();

    private readonly Func<BMSLibrary, Action<MaintenanceWorkflowProgress>, CancellationToken, LibraryFileMutationCapability, MaintenanceReadFailureCollector, MaintenanceWorkflowResult> execute;

    private readonly SelectedMaintenanceRescanExecutor executeSelected;

    private readonly SelectedChartEncodingExecutor executeEncoding;

    private readonly Func<Action, Task> schedule;

    private readonly Action<Action> dispatchToUi;

    private readonly Func<Action, Task> dispatchTerminalToUi;

    private readonly Action<string> logInfo;

    private readonly Action<Exception> reportWorkflowFailure;

    private readonly Action<Exception> reportNotificationFailure;

    private readonly IUiDialogService dialogs;

    private BMSLibrary library;

    private long generation;

    private long statusVersion;

    private RunContext activeRun;

    private ChartMaintenanceKind publishedProgressKind;

    private bool shutdownRequested;

    /// <summary>受理済みL権限を実モデルへ渡す実行と、worker・UI通知の終端を接続します。</summary>
    internal ChartMaintenanceWorkflowOwner(
        Func<BMSLibrary, Action<MaintenanceWorkflowProgress>, CancellationToken, LibraryFileMutationCapability, MaintenanceReadFailureCollector, MaintenanceWorkflowResult> execute,
        Func<Action, Task> schedule,
        Action<Action> dispatchToUi,
        Action<string> logInfo = null,
        Action<Exception> reportNotificationFailure = null,
        Action<Exception> reportWorkflowFailure = null,
        IUiDialogService dialogs = null,
        Func<Action, Task> dispatchTerminalToUi = null,
        SelectedMaintenanceRescanExecutor executeSelected = null,
        SelectedChartEncodingExecutor executeEncoding = null)
    {
        this.execute = execute ?? throw new ArgumentNullException(nameof(execute));
        this.executeSelected = executeSelected ?? ExecuteSelectedOnLibrary;
        this.executeEncoding = executeEncoding ?? ExecuteEncodingOnLibrary;
        this.schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
        this.dispatchToUi = dispatchToUi ?? throw new ArgumentNullException(nameof(dispatchToUi));
        this.dispatchTerminalToUi = dispatchTerminalToUi;
        this.logInfo = logInfo;
        this.reportWorkflowFailure = reportWorkflowFailure;
        this.reportNotificationFailure = reportNotificationFailure;
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
    }

    internal event Action<MaintenanceWorkflowProgress> ProgressChanged;

    internal event Action<MaintenanceRescanCompletionReceipt> CompletionPublished;

    internal event Action<MaintenanceRescanFailure> FailurePublished;

    /// <summary>
    /// 所有する再検査へ取消を要求した事実を通知します。
    /// </summary>
    internal event Action CancellationRequested;

    internal bool IsActive
    {
        get
        {
            lock (syncRoot)
            {
                return activeRun != null;
            }
        }
    }

    internal bool IsIdle => !IsActive;

    /// <summary>
    /// 直近に <see cref="ProgressChanged"/> で公開した進捗を生んだ実行の操作の種類です。進捗の行の表示名の選択に使います。
    /// 公開の時点の実行中の種類ではなく進捗の発生元から決めるため、実行の終了後に届く終端の進捗も同じ表示名になります。
    /// </summary>
    internal ChartMaintenanceKind PublishedProgressKind
    {
        get
        {
            lock (syncRoot)
            {
                return publishedProgressKind;
            }
        }
    }

    /// <summary>
    /// 開始済みworkerと必須終端通知、取消回収、L解放の実終端を待ちます。
    /// 独立した途中進捗通知の表示順は完了条件に加えません。
    /// </summary>
    internal Task WaitForIdleAsync()
    {
        lock (syncRoot)
        {
            return activeRun?.IdleCompletion.Task ?? Task.CompletedTask;
        }
    }

    internal void AttachLibrary(BMSLibrary nextLibrary)
    {
        RunContext run;
        lock (syncRoot)
        {
            if (ReferenceEquals(library, nextLibrary))
            {
                return;
            }
            library = nextLibrary;
            generation++;
            statusVersion++;
            run = activeRun;
            if (run != null)
            {
                run.CancelRequested = true;
            }
        }
        CancelRun(run);
        DispatchNotification(() => ProgressChanged?.Invoke(CreateResetProgress()));
    }

    /// <summary>
    /// 確認の前に予約せず受付を判定し、使用中なら確認を出さずに警告を一度だけ表示して <see cref="MaintenanceRescanStartStatus.RejectedBusy"/> を返します。
    /// 確認後に受付を失った場合も同じく警告します。終了要求後・ライブラリ未接続は通知せず <see cref="MaintenanceRescanStartStatus.NotStarted"/> です。
    /// </summary>
    internal async Task<MaintenanceRescanStartResult> RequestStartAsync()
    {
        try
        {
            if (IsBusyForExplicitRequest())
            {
                return await RejectBusyAsync().ConfigureAwait(false);
            }
            UiDialogResult result = await dialogs.ConfirmAsync(new UiConfirmationRequest(
                BeMusicSeeker.Properties.Resources.Msg_rescan_all_charts_confirm,
                BeMusicSeeker.Properties.Resources.Confirm,
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question,
                MessageBoxResult.Cancel));
            if (result == null)
            {
                return MaintenanceRescanStartResult.Failed(
                    new InvalidOperationException("Maintenance rescan confirmation returned no result."));
            }
            if (result.Status is UiDialogStatus.Rejected
                or UiDialogStatus.CancelledByUser
                or UiDialogStatus.ClosedByUser)
            {
                return MaintenanceRescanStartResult.Rejected;
            }
            if (result.Status != UiDialogStatus.Accepted)
            {
                return MaintenanceRescanStartResult.Failed(
                    result.Exception ?? new InvalidOperationException(
                        "Maintenance rescan confirmation could not be displayed (" + result.Status + ")."));
            }
            MaintenanceRescanStartResult started = StartCore(CreateAllOwnedPlan(), out _);
            return started.Status == MaintenanceRescanStartStatus.RejectedBusy
                ? await RejectBusyAsync().ConfigureAwait(false)
                : started;
        }
        catch (Exception exception)
        {
            return MaintenanceRescanStartResult.Failed(exception);
        }
    }

    /// <summary>
    /// 選択した所持譜面と保留項目を、確認なしで全譜面と同じ受付・進捗・取消・終端で再検査し、実行の終端まで待って結果を返します。
    /// 受付の使用中（共通受付Lの他操作・選択/全譜面の実行中）は副作用の前に警告を一度だけ表示して <see cref="SelectedChartResourceHealthWorkflowResult.RejectedBusy"/> を返します。
    /// 取消・終了要求後・ライブラリの差替え・未接続は案内せず、失敗ではない <see cref="SelectedChartResourceHealthWorkflowResult.CanceledByLibrary"/> を返します。
    /// 読込み失敗の案内は受付と権限の解放後に表示を終えてから結果を返し、処理の失敗だけを <see cref="SelectedChartResourceHealthWorkflowResult.Failed"/> にします。
    /// </summary>
    internal Task<SelectedChartResourceHealthWorkflowResult> RequestSelectedAsync(ChartResourceHealthRequest request)
        => request?.HasTargets != true
            ? Task.FromResult(SelectedChartResourceHealthWorkflowResult.Completed)
            : RequestSelectedCoreAsync(() => CreateSelectedPlan(request));

    /// <summary>
    /// 選択した所持譜面と保留項目の文字コードを、確認なしで再スキャンと同じ受付・進捗・取消・終端で指定・マーク・再判定し、実行の終端まで待って結果を返します。
    /// 受付の使用中（共通受付Lの他操作・再スキャン・文字コード操作の実行中）、取消・終了要求後・差替え・未接続、読込み失敗の案内と処理の失敗の扱いは
    /// <see cref="RequestSelectedAsync"/> と同じです。
    /// </summary>
    internal Task<SelectedChartResourceHealthWorkflowResult> RequestEncodingAsync(SelectedChartEncodingRequest request)
        => request?.HasTargets != true
            ? Task.FromResult(SelectedChartResourceHealthWorkflowResult.Completed)
            : RequestSelectedCoreAsync(() => CreateEncodingPlan(request));

    private async Task<SelectedChartResourceHealthWorkflowResult> RequestSelectedCoreAsync(Func<RescanPlan> createPlan)
    {
        try
        {
            if (IsBusyForExplicitRequest())
            {
                await RejectBusyAsync().ConfigureAwait(false);
                return SelectedChartResourceHealthWorkflowResult.RejectedBusy;
            }
            MaintenanceRescanStartResult started = StartCore(createPlan(), out RunContext run);
            switch (started.Status)
            {
                case MaintenanceRescanStartStatus.RejectedBusy:
                    await RejectBusyAsync().ConfigureAwait(false);
                    return SelectedChartResourceHealthWorkflowResult.RejectedBusy;
                case MaintenanceRescanStartStatus.Started:
                    return await run.Outcome.Task.ConfigureAwait(false);
                default:
                    return SelectedChartResourceHealthWorkflowResult.CanceledByLibrary;
            }
        }
        catch (Exception exception)
        {
            return SelectedChartResourceHealthWorkflowResult.Failed(exception);
        }
    }

    private RescanPlan CreateAllOwnedPlan()
        => new(AllOwnedScope, execute, awaitsReadFailureNotice: false, ChartMaintenanceKind.Rescan);

    private RescanPlan CreateSelectedPlan(ChartResourceHealthRequest request)
        => new(
            SelectedScope,
            (library, progress, cancellationToken, capability, readFailures)
                => executeSelected(library, request, progress, cancellationToken, capability, readFailures),
            awaitsReadFailureNotice: true,
            ChartMaintenanceKind.Rescan);

    private RescanPlan CreateEncodingPlan(SelectedChartEncodingRequest request)
        => new(
            EncodingScope,
            (library, progress, cancellationToken, capability, readFailures)
                => executeEncoding(library, request, progress, cancellationToken, capability, readFailures),
            awaitsReadFailureNotice: true,
            ChartMaintenanceKind.Encoding);

    private static MaintenanceWorkflowResult ExecuteEncodingOnLibrary(
        BMSLibrary library,
        SelectedChartEncodingRequest request,
        Action<MaintenanceWorkflowProgress> progress,
        CancellationToken cancellationToken,
        LibraryFileMutationCapability capability,
        MaintenanceReadFailureCollector readFailures)
        => library.ApplyEncodingOperation(
            request.Charts, request.Redetect, request.Encoding, progress, cancellationToken, capability, request.PendingEntries, readFailures);

    private static MaintenanceWorkflowResult ExecuteSelectedOnLibrary(
        BMSLibrary library,
        ChartResourceHealthRequest request,
        Action<MaintenanceWorkflowProgress> progress,
        CancellationToken cancellationToken,
        LibraryFileMutationCapability capability,
        MaintenanceReadFailureCollector readFailures)
        => library.RescanResourceHealthCharts(
            request.Charts, progress, cancellationToken, capability, request.PendingEntries, readFailures);

    /// <summary>終了要求前で接続中のライブラリがあり、自分の実行中または共通受付Lの使用中なら真です。受付は予約しません。</summary>
    private bool IsBusyForExplicitRequest()
    {
        lock (syncRoot)
        {
            return !shutdownRequested
                && library != null
                && (activeRun != null
                    || (!library.OperationAdmission.CanEnter && !library.OperationAdmission.IsAdmissionClosed));
        }
    }

    private async Task<MaintenanceRescanStartResult> RejectBusyAsync()
    {
        UiDialogResult result = await dialogs.ShowMessageAsync(UiMessageRequest.CreateWarning(
            BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy,
            BeMusicSeeker.Properties.Resources.Warning)).ConfigureAwait(false);
        UiDialogRoute.ThrowIfNotShown(result, "Maintenance rescan Busy notification");
        return MaintenanceRescanStartResult.RejectedBusy;
    }

    private MaintenanceRescanStartResult StartCore(RescanPlan plan, out RunContext started)
    {
        started = null;
        RunContext run;
        lock (syncRoot)
        {
            if (shutdownRequested || library == null)
            {
                return MaintenanceRescanStartResult.NotStarted;
            }
            if (activeRun != null) { return MaintenanceRescanStartResult.RejectedBusy; }
            if (!library.OperationAdmission.TryEnter(out IDisposable admission))
            {
                return library.OperationAdmission.IsAdmissionClosed
                    ? MaintenanceRescanStartResult.NotStarted
                    : MaintenanceRescanStartResult.RejectedBusy;
            }
            generation++;
            run = new RunContext(generation, library, new CancellationTokenSource(), admission, plan);
            activeRun = run;
            started = run;
        }

        PublishProgress(run, new MaintenanceWorkflowProgress
        {
            TotalCount = 1,
            ProcessedCount = 0
        });
        try
        {
            Task scheduled = schedule(() => Execute(run));
            if (scheduled == null)
            {
                throw new InvalidOperationException("Maintenance rescan scheduler returned no task.");
            }
            _ = ObserveScheduledAsync(run, scheduled);
            return MaintenanceRescanStartResult.StartedResult;
        }
        catch (Exception exception)
        {
            CompleteFailure(run, exception);
            _ = FinishRunAsync(run);
            return MaintenanceRescanStartResult.StartedResult;
        }
    }

    /// <summary>現在の保守実行に取消を要求します。</summary>
    internal void Cancel() => CancelCore(null);

    /// <summary>表示した世代が実行中で、取消可能な場合に取消を要求します。</summary>
    internal void Cancel(long expectedGeneration) => CancelCore(expectedGeneration);

    private void CancelCore(long? expectedGeneration)
    {
        if (!expectedGeneration.HasValue) { InvokeObserverSafely(() => CancellationRequested?.Invoke()); }
        RunContext run;
        MaintenanceWorkflowProgress progress;
        long progressStatusVersion;
        lock (syncRoot)
        {
            run = activeRun;
            if (run == null || (expectedGeneration.HasValue && (expectedGeneration.Value != run.Generation
                || !IsCurrentGenerationUnsafe(run) || run.TerminalStarted || run.CancelRequested
                || run.LastProgress is { IsCompleted: true } or { IsCanceled: true })))
            {
                return;
            }
            run.CancelRequested = true;
            progress = CloneProgress(run.LastProgress ?? new MaintenanceWorkflowProgress { TotalCount = 1 });
            progress.ExecutionGeneration = run.Generation;
            progress.IsCanceled = true;
            progress.IsCompleted = false;
            statusVersion++;
            progressStatusVersion = statusVersion;
        }
        if (expectedGeneration.HasValue) { InvokeObserverSafely(() => CancellationRequested?.Invoke()); }
        // Cancellation callbacks may synchronously re-enter this owner.  Invoke
        // them outside syncRoot so a library progress callback cannot deadlock
        // the lifecycle lock while the UI requests cancellation.
        CancelRun(run);
        PublishProgressSnapshot(run, progress, progressStatusVersion);
    }

    internal void RequestShutdown()
    {
        RunContext run;
        lock (syncRoot)
        {
            shutdownRequested = true;
            generation++;
            statusVersion++;
            run = activeRun;
            if (run != null)
            {
                run.CancelRequested = true;
            }
        }
        CancelRun(run);
        DispatchNotification(() => ProgressChanged?.Invoke(CreateResetProgress()));
    }

    private void Execute(RunContext run)
    {
        Interlocked.Exchange(ref run.WorkerStarted, 1);
        MaintenanceWorkflowResult result;
        try
        {
            if (!IsCurrentGeneration(run))
            {
                CompleteStale(run);
                return;
            }
            LogInfoSafely("maintenance_rescan start scope=" + run.Plan.Scope);
            result = run.Plan.Execute(
                    run.Library,
                    progress =>
                    {
                        if (progress != null && !progress.IsCompleted)
                        {
                            LogInfoSafely(
                                "maintenance_rescan progress processed="
                                + progress.ProcessedCount
                                + "/"
                                + progress.TotalCount
                                + " path="
                                + (progress.CurrentPath ?? string.Empty));
                        }
                        PublishProgress(run, progress);
                    },
                    run.CancellationTokenSource.Token, run.Capability, run.ReadFailures);
            if (result == null)
            {
                throw new InvalidOperationException("Maintenance rescan executor returned no result.");
            }
            bool canceled = result.Canceled || run.CancellationTokenSource.IsCancellationRequested;
            LogInfoSafely("maintenance_rescan " + (canceled ? "canceled" : "done") + " scope=" + run.Plan.Scope);
            CompleteSuccess(run, result, canceled);
        }
        catch (OperationCanceledException) when (run.CancelRequested || run.CancellationTokenSource.IsCancellationRequested)
        {
            CompleteSuccess(run, new MaintenanceWorkflowResult { Canceled = true }, canceled: true);
        }
        catch (OperationCanceledException exception)
        {
            CompleteFailure(run, exception);
        }
        catch (Exception exception)
        {
            LogInfoSafely("maintenance_rescan failed scope=" + run.Plan.Scope + " message=" + (exception.Message ?? string.Empty).Replace(Environment.NewLine, " "));
            CompleteFailure(run, exception);
        }
    }

    private async Task ObserveScheduledAsync(RunContext run, Task scheduled)
    {
        try { await scheduled.ConfigureAwait(false); }
        catch (Exception failure) { CompleteFailure(run, failure); }
        if (run.WorkerStarted == 0 && run.Failure == null)
        {
            CompleteFailure(run, new InvalidOperationException("Maintenance rescan scheduler completed without executing accepted work."));
        }
        await FinishRunAsync(run).ConfigureAwait(false);
    }

    private void PublishProgress(RunContext run, MaintenanceWorkflowProgress progress)
    {
        if (progress == null)
        {
            return;
        }
        MaintenanceWorkflowProgress snapshot;
        long snapshotStatusVersion;
        lock (syncRoot)
        {
            if (!ReferenceEquals(activeRun, run) || !IsCurrentGenerationUnsafe(run))
            {
                return;
            }
            snapshot = CloneProgress(progress);
            snapshot.ExecutionGeneration = run.Generation;
            if (run.CancelRequested)
            {
                snapshot.IsCanceled = true;
            }
            run.LastProgress = snapshot;
            statusVersion++;
            snapshotStatusVersion = statusVersion;
        }
        PublishProgressSnapshot(run, snapshot, snapshotStatusVersion);
    }

    private void PublishProgressSnapshot(RunContext run, MaintenanceWorkflowProgress snapshot, long expectedStatusVersion)
    {
        DispatchNotification(() =>
        {
            lock (syncRoot)
            {
                if (!IsCurrentGenerationUnsafe(run) || statusVersion != expectedStatusVersion)
                {
                    return;
                }
                publishedProgressKind = run.Plan.Kind;
            }
            ProgressChanged?.Invoke(CloneProgress(snapshot));
        });
    }

    private static void CompleteSuccess(RunContext run, MaintenanceWorkflowResult result, bool canceled)
    {
        run.Result = result;
        run.Canceled = canceled;
    }

    private static void CompleteFailure(RunContext run, Exception exception) => run.Failure = exception;

    private static void CompleteStale(RunContext run) => run.Stale = true;

    private async Task FinishRunAsync(RunContext run)
    {
        bool canceled;
        lock (syncRoot)
        {
            if (run.TerminalStarted) { return; }
            run.TerminalStarted = true;
            canceled = run.Canceled || run.CancelRequested || run.CancellationTokenSource.IsCancellationRequested;
        }
        try
        {
            bool publish;
            long terminalStatusVersion;
            lock (syncRoot)
            {
                publish = !run.Stale && IsCurrentGenerationUnsafe(run);
                statusVersion++;
                terminalStatusVersion = statusVersion;
            }
            if (run.Failure != null && !canceled) { ReportWorkflowFailure(run.Failure); }
            if (!publish) { return; }
            MaintenanceWorkflowProgress terminalProgress = CreateTerminalProgress(run, canceled || run.Failure != null);
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                void PublishTerminal()
                {
                    try
                    {
                        lock (syncRoot)
                        {
                            if (!IsCurrentGenerationUnsafe(run) || statusVersion != terminalStatusVersion) { return; }
                            publishedProgressKind = run.Plan.Kind;
                        }
                        InvokeObserverSafely(() => ProgressChanged?.Invoke(CloneProgress(terminalProgress)));
                        if (run.Failure != null && !canceled)
                        {
                            InvokeObserverSafely(() => FailurePublished?.Invoke(new MaintenanceRescanFailure(run.Generation, run.Failure)));
                        }
                        else
                        {
                            var receipt = new MaintenanceRescanCompletionReceipt(run.Generation, canceled,
                                run.Result ?? new MaintenanceWorkflowResult { Canceled = canceled });
                            InvokeObserverSafely(() => CompletionPublished?.Invoke(receipt));
                        }
                    }
                    catch (Exception failure) { ReportNotificationFailure(failure); }
                    finally { completion.TrySetResult(true); }
                }
                if (dispatchTerminalToUi == null)
                {
                    dispatchToUi(PublishTerminal);
                }
                else
                {
                    await dispatchTerminalToUi(PublishTerminal).ConfigureAwait(false);
                }
            }
            catch (Exception failure)
            {
                ReportNotificationFailure(failure);
                completion.TrySetResult(true);
            }
            await completion.Task.ConfigureAwait(false);
        }
        catch (Exception failure) { ReportNotificationFailure(failure); }
        finally
        {
            try
            {
                run.DisposeCancellationTokenSource();
                run.Capability.Dispose();
                lock (syncRoot)
                {
                    run.Admission.Dispose();
                    if (ReferenceEquals(activeRun, run)) { activeRun = null; }
                }
                // 受付の解放後に表示の要否を決め、実行の終端（待機の完了）を先に確定してから表示を始めます。
                // 実行の終端は、窓口が同期に表示を始める場合も、表示の完了を待ちません。
                // 選択の再検査だけは、呼出し元へ返す結果を表示の完了まで保留します（失敗の報告より前に案内を終えるため）。
                bool present = ShouldPresentReadFailures(run);
                run.IdleCompletion.TrySetResult(true);
                Task noticeShown = Task.CompletedTask;
                if (present)
                {
                    try { noticeShown = PresentReadFailuresAsync(run); }
                    catch (Exception failure) { ReportNotificationFailure(failure); }
                }
                if (run.Plan.AwaitsReadFailureNotice)
                {
                    try { await noticeShown.ConfigureAwait(false); }
                    catch (Exception failure) { ReportNotificationFailure(failure); }
                }
            }
            finally
            {
                // 後片付けの途中で例外が出ても、呼出し元の結果を永久に保留しません。
                if (run.Plan.AwaitsReadFailureNotice)
                {
                    run.Outcome.TrySetResult(CreateSelectedOutcome(run, canceled));
                }
            }
        }
    }

    /// <summary>世代が現在で、ライブラリの終了要求も出ていないときだけ、読込み失敗を表示できます。</summary>
    private bool CanPresentReadFailures(RunContext run)
        => IsCurrentGeneration(run) && !run.Library.IsShutdownRequested;

    /// <summary>
    /// 集めた読込み失敗を表示するかを決めます。終了中と世代の失効では表示せず、決定を診断へ残します。
    /// </summary>
    private bool ShouldPresentReadFailures(RunContext run)
    {
        int count = run.ReadFailures.Count;
        if (count == 0)
        {
            return false;
        }
        bool present = CanPresentReadFailures(run);
        LogInfoSafely("maintenance_rescan read_failure_notice " + (present ? "presented" : "skipped") + " count=" + count);
        return present;
    }

    /// <summary>
    /// 読取りが集めた読込み失敗を、受付と権限を解放した後に一つの通知として表示します。
    /// 完了・取消・失敗のいずれでも捨てず、終了中と世代の失効では表示しません。
    /// 実行の終端と待機は表示の完了を待たず、表示の失敗は診断だけに残します。
    /// 戻るタスクは、表示が終わるか、表示しないと決まった時点で完了し、失敗しません。
    /// </summary>
    private Task PresentReadFailuresAsync(RunContext run)
    {
        return DispatchNotificationAsync(() => CanPresentReadFailures(run)
            ? FileDbMutationReport.ShowMaintenanceReadFailuresAsync(dialogs, run.ReadFailures, reportNotificationFailure)
            : Task.CompletedTask);
    }

    /// <summary>
    /// UIの通知文脈で非同期の通知を始め、その完了で完了するタスクを返します。
    /// 振り分けや通知自体の失敗は診断へ残して完了とし、呼出し元を失敗させません。
    /// </summary>
    private Task DispatchNotificationAsync(Func<Task> notification)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            dispatchToUi(() =>
            {
                Task shown;
                try
                {
                    shown = notification() ?? Task.CompletedTask;
                }
                catch (Exception exception)
                {
                    ReportNotificationFailure(exception);
                    done.TrySetResult(true);
                    return;
                }
                shown.ContinueWith(
                    task =>
                    {
                        if (task.IsFaulted)
                        {
                            task.ObserveFault();
                        }
                        done.TrySetResult(true);
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            });
        }
        catch (Exception exception)
        {
            ReportNotificationFailure(exception);
            done.TrySetResult(true);
        }
        return done.Task;
    }

    /// <summary>
    /// 選択の再検査の呼出し元へ返す結果です。取消・失効（終了要求・ライブラリの差替え）は失敗ではない結果にし、処理の失敗だけを失敗にします。
    /// </summary>
    private static SelectedChartResourceHealthWorkflowResult CreateSelectedOutcome(RunContext run, bool canceled)
    {
        if (run.Failure != null && !canceled)
        {
            return SelectedChartResourceHealthWorkflowResult.Failed(run.Failure);
        }
        return canceled || run.Stale
            ? SelectedChartResourceHealthWorkflowResult.CanceledByLibrary
            : SelectedChartResourceHealthWorkflowResult.Completed;
    }

    private MaintenanceWorkflowProgress CreateTerminalProgress(RunContext run, bool canceled)
    {
        lock (syncRoot)
        {
            MaintenanceWorkflowProgress progress = CloneProgress(run.LastProgress ?? new MaintenanceWorkflowProgress { TotalCount = 1 });
            progress.ExecutionGeneration = run.Generation;
            progress.IsCompleted = true;
            progress.IsCanceled = canceled;
            progress.CurrentPath = string.Empty;
            return progress;
        }
    }

    private bool IsCurrentGeneration(RunContext run)
    {
        lock (syncRoot)
        {
            return IsCurrentGenerationUnsafe(run);
        }
    }

    private bool IsCurrentGenerationUnsafe(RunContext run)
    {
        return !shutdownRequested
            && generation == run.Generation
            && ReferenceEquals(library, run.Library);
    }

    private void DispatchNotification(Action notification)
    {
        try
        {
            dispatchToUi(() =>
            {
                try
                {
                    notification();
                }
                catch (Exception exception)
                {
                    ReportNotificationFailure(exception);
                }
            });
        }
        catch (Exception exception)
        {
            ReportNotificationFailure(exception);
        }
    }

    private void ReportNotificationFailure(Exception exception)
    {
        try
        {
            reportNotificationFailure?.Invoke(exception);
        }
        catch
        {
        }
    }

    private void ReportWorkflowFailure(Exception exception)
    {
        try
        {
            reportWorkflowFailure?.Invoke(exception);
        }
        catch
        {
        }
    }

    private void LogInfoSafely(string message)
    {
        try
        {
            logInfo?.Invoke(message);
        }
        catch
        {
        }
    }

    private static void CancelRun(RunContext run)
    {
        if (run == null)
        {
            return;
        }
        try
        {
            run.CancellationTokenSource.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Completion won the race.  A disposed source is already unable
            // to deliver useful cancellation to the finished execution.
        }
    }

    private void InvokeObserverSafely(Action observer)
    {
        try
        {
            observer?.Invoke();
        }
        catch (Exception exception)
        {
            ReportNotificationFailure(exception);
        }
    }

    private static MaintenanceWorkflowProgress CloneProgress(MaintenanceWorkflowProgress source)
    {
        return new MaintenanceWorkflowProgress
        {
            ExecutionGeneration = source?.ExecutionGeneration ?? 0,
            TotalCount = source?.TotalCount ?? 0,
            ProcessedCount = source?.ProcessedCount ?? 0,
            EvaluatedCount = source?.EvaluatedCount ?? 0,
            CompletedCount = source?.CompletedCount ?? 0,
            CurrentPath = source?.CurrentPath ?? string.Empty,
            IsCompleted = source?.IsCompleted == true,
            IsCanceled = source?.IsCanceled == true
        };
    }

    private static MaintenanceWorkflowProgress CreateResetProgress()
    {
        return new MaintenanceWorkflowProgress
        {
            TotalCount = 1,
            ProcessedCount = 0,
            IsCompleted = true,
            IsCanceled = true
        };
    }

    /// <summary>一回の再検査の対象に固有の部分です。全譜面と選択の違いを、共有の受付・進捗・終端へ要求として渡します。</summary>
    private sealed class RescanPlan
    {
        internal RescanPlan(
            string scope,
            Func<BMSLibrary, Action<MaintenanceWorkflowProgress>, CancellationToken, LibraryFileMutationCapability, MaintenanceReadFailureCollector, MaintenanceWorkflowResult> execute,
            bool awaitsReadFailureNotice,
            ChartMaintenanceKind kind)
        {
            Kind = kind;
            Scope = scope;
            Execute = execute;
            AwaitsReadFailureNotice = awaitsReadFailureNotice;
        }

        /// <summary>診断へ残す対象の区分です。</summary>
        internal string Scope { get; }

        /// <summary>進捗の行の表示名を決める操作の種類です。</summary>
        internal ChartMaintenanceKind Kind { get; }

        internal Func<BMSLibrary, Action<MaintenanceWorkflowProgress>, CancellationToken, LibraryFileMutationCapability, MaintenanceReadFailureCollector, MaintenanceWorkflowResult> Execute { get; }

        /// <summary>呼出し元の結果を、読込み失敗の案内の表示が終わるまで保留するかです。</summary>
        internal bool AwaitsReadFailureNotice { get; }
    }

    private sealed class RunContext
    {
        internal RunContext(long generation, BMSLibrary library, CancellationTokenSource cancellationTokenSource, IDisposable admission, RescanPlan plan)
        {
            Generation = generation;
            Library = library;
            CancellationTokenSource = cancellationTokenSource;
            Admission = admission;
            Plan = plan;
            Capability = library.OperationAdmission.CreateMutationCapability(admission);
        }

        internal IDisposable Admission { get; }

        internal RescanPlan Plan { get; }

        /// <summary>選択の再検査の呼出し元へ返す結果です。表示の完了を含む実行の終端で一度だけ確定します。</summary>
        internal TaskCompletionSource<SelectedChartResourceHealthWorkflowResult> Outcome { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal LibraryFileMutationCapability Capability { get; }
        internal MaintenanceWorkflowResult Result { get; set; }

        /// <summary>保守の読取りが集めた読込み失敗です。保守が例外で終わっても回収できるよう、実行へ明示で渡します。</summary>
        internal MaintenanceReadFailureCollector ReadFailures { get; } = new();
        internal Exception Failure { get; set; }
        internal bool Canceled { get; set; }
        internal bool Stale { get; set; }
        internal bool TerminalStarted;
        internal int WorkerStarted;

        internal long Generation { get; }

        internal BMSLibrary Library { get; }

        internal CancellationTokenSource CancellationTokenSource { get; }

        internal MaintenanceWorkflowProgress LastProgress { get; set; }

        internal bool CancelRequested { get; set; }

        internal TaskCompletionSource<bool> IdleCompletion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int cancellationTokenSourceDisposed;

        internal void DisposeCancellationTokenSource()
        {
            if (Interlocked.Exchange(ref cancellationTokenSourceDisposed, 1) == 0)
            {
                CancellationTokenSource.Dispose();
            }
        }
    }
}
