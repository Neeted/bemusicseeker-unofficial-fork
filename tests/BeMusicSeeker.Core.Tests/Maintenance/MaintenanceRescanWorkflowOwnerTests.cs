using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Components.MaintenanceRescanWorkflowOwnerTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class MaintenanceRescanWorkflowOwnerTests
{
    /// <summary>
    /// 確認のCancelは拒否で終え、再走査executorを始めず、未承認の全件処理を検出する。
    /// </summary>
    [TestMethod]
    public async Task RequestStartAsync_RejectedConfirmationDoesNotSchedule()
    {
        int executionCalls = 0;
        var dialogs = new AcceptedDialogService
        {
            ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel)
        };
        var owner = new MaintenanceRescanWorkflowOwner(
            (current, progress, token, capability, readFailures) =>
            {
                executionCalls++;
                return new MaintenanceWorkflowResult();
            },
            action =>
            {
                action();
                return Task.CompletedTask;
            },
            action => action(),
            dialogs: dialogs);

        MaintenanceRescanStartResult result = await owner.RequestStartAsync();

        Assert.AreEqual(MaintenanceRescanStartStatus.Rejected, result.Status);
        Assert.AreEqual(0, executionCalls);
        await owner.WaitForIdleAsync();
    }

    /// <summary>
    /// 確認画面の例外は開始失敗と原因を返し、画面失敗を拒否や成功へ読み替える誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task RequestStartAsync_DialogFailureIsExplicit()
    {
        var dialogs = new AcceptedDialogService
        {
            ConfirmationResult = UiDialogResult.Failed(new InvalidOperationException("dialog unavailable"))
        };
        var owner = new MaintenanceRescanWorkflowOwner(
            (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
            action =>
            {
                action();
                return Task.CompletedTask;
            },
            action => action(),
            dialogs: dialogs);

        MaintenanceRescanStartResult result = await owner.RequestStartAsync();

        Assert.AreEqual(MaintenanceRescanStartStatus.Failed, result.Status);
        Assert.IsNotNull(result.Failure);
        await owner.WaitForIdleAsync();
    }

    /// <summary>
    /// 再走査の確認要求を一回渡し、未選択閉鎖を拒否として扱って、閉鎖による誤承認を検出する。
    /// </summary>
    [TestMethod]
    public async Task RequestStartAsync_PreservesConfirmationRequestAndTreatsWindowCloseAsRejected()
    {
        var dialogs = new AcceptedDialogService
        {
            ConfirmationResult = UiDialogResult.ClosedByUser(MessageBoxResult.Cancel)
        };
        var owner = new MaintenanceRescanWorkflowOwner(
            (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
            action =>
            {
                action();
                return Task.CompletedTask;
            },
            action => action(),
            dialogs: dialogs);

        MaintenanceRescanStartResult result = await owner.RequestStartAsync();

        Assert.AreEqual(MaintenanceRescanStartStatus.Rejected, result.Status);
        Assert.AreEqual(1, dialogs.ConfirmationCalls);
        Assert.IsNotNull(dialogs.LastConfirmationRequest);
        Assert.AreEqual(BeMusicSeeker.Properties.Resources.Msg_rescan_all_charts_confirm, dialogs.LastConfirmationRequest.MessageBoxText);
        Assert.AreEqual(BeMusicSeeker.Properties.Resources.Confirm, dialogs.LastConfirmationRequest.Caption);
        Assert.AreEqual(MessageBoxButton.OKCancel, dialogs.LastConfirmationRequest.Button);
        Assert.AreEqual(MessageBoxImage.Question, dialogs.LastConfirmationRequest.Icon);
        Assert.AreEqual(MessageBoxResult.Cancel, dialogs.LastConfirmationRequest.DefaultResult);
    }

    /// <summary>
    /// Dispatcher不在で確認できない場合は開始失敗を返し、利用者による拒否と混同する誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task RequestStartAsync_DialogUnavailableIsFailureInsteadOfRejection()
    {
        var dialogs = new AcceptedDialogService
        {
            ConfirmationResult = UiDialogResult.NotShown(UiDialogStatus.DispatcherUnavailable)
        };
        var owner = new MaintenanceRescanWorkflowOwner(
            (current, progress, token, capability, readFailures) => new MaintenanceWorkflowResult(),
            action =>
            {
                action();
                return Task.CompletedTask;
            },
            action => action(),
            dialogs: dialogs);

        MaintenanceRescanStartResult result = await owner.RequestStartAsync();

        Assert.AreEqual(MaintenanceRescanStartStatus.Failed, result.Status);
        Assert.IsNotNull(result.Failure);
        await owner.WaitForIdleAsync();
    }

    /// <summary>
    /// 全体の再走査の読込み失敗は、完了・取消・失敗のいずれでも受付の解放後に一つの通知へまとめて表示し、
    /// 世代の失効と終了の要求では表示しない。表示は終端の報告（完了・失敗の公開）より後で、
    /// 実行の終端（待機の完了）は通知の表示の完了を待たない。集めた失敗を失う誤り（取消・失敗の経路）、
    /// 受付を保持したままの表示、失効・終了後の表示、表示の完了を待つ終端を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("completed", true)]
    [DataRow("canceled", true)]
    [DataRow("failed", true)]
    [DataRow("stale", false)]
    [DataRow("shutdown", false)]
    public async Task RealRescan_ShowsGroupedReadFailuresAfterAdmissionOnlyWhenCurrent(string scenario, bool shown)
    {
        await MaintenanceReadFailureFixture.RunAsync(async fixture =>
        {
            if (scenario == "failed")
            {
                fixture.FailMaintenanceCommit();
            }
            BMSLibrary library = fixture.Library;
            BMSLibrary replacement = UninitializedBmsLibrary.Create();
            var display = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var decided = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
            bool admissionFreeAtDisplay = false;
            var dialogs = new FileDbReportRecordingDialogs { MessageHandler = _ => display.Task };
            dialogs.OnMessage = () =>
            {
                admissionFreeAtDisplay = library.OperationAdmission.TryEnter(out IDisposable? lease);
                lease?.Dispose();
                events.Enqueue("notice");
                requested.TrySetResult(true);
            };
            var owner = new MaintenanceRescanWorkflowOwner(
                (current, progress, token, capability, readFailures) => current.RescanAllOwnedChartMaintenance(progress, token, capability, readFailures),
                action => Task.Run(action),
                action => action(),
                logInfo: message =>
                {
                    if (message.StartsWith("maintenance_rescan read_failure_notice ", StringComparison.Ordinal))
                    {
                        decided.TrySetResult(message);
                    }
                },
                dialogs: dialogs);
            MaintenanceRescanCompletionReceipt? completion = null;
            MaintenanceRescanFailure? failure = null;
            int failureCount = 0;
            owner.CompletionPublished += receipt => { completion = receipt; events.Enqueue("completion"); };
            owner.FailurePublished += published => { failure = published; failureCount++; events.Enqueue("failure"); };
            bool triggered = false;
            owner.ProgressChanged += progress =>
            {
                if (triggered || progress.TotalCount <= 1 || progress.EvaluatedCount != progress.TotalCount)
                {
                    return;
                }
                triggered = true;
                switch (scenario)
                {
                    case "canceled": owner.Cancel(); break;
                    case "stale": owner.AttachLibrary(replacement); break;
                    case "shutdown": owner.RequestShutdown(); break;
                }
            };
            owner.AttachLibrary(library);
            try
            {
                Assert.AreEqual(MaintenanceRescanStartStatus.Started, (await owner.RequestStartAsync()).Status);

                // 表示の要否の決定は、実行の終端（待機の完了）より前に診断へ残る。
                string decision = await decided.Task;
                await owner.WaitForIdleAsync();
                Assert.IsTrue(triggered || scenario is "completed" or "failed");
                if (shown)
                {
                    StringAssert.Contains(decision, "presented");
                    await requested.Task;
                    UiMessageRequest request = dialogs.Messages.Single();
                    Assert.AreEqual(BeMusicSeeker.Properties.Resources.MessageBoxTitle_Error, request.Caption);
                    Assert.AreEqual(MessageBoxImage.Hand, request.Icon);
                    Assert.AreEqual(fixture.ExpectedBody(), request.MessageBoxText);
                    Assert.IsTrue(admissionFreeAtDisplay, "表示の時点で受付が取得できる。");
                    Assert.IsFalse(display.Task.IsCompleted, "実行の終端は通知の表示を待たない。");
                    string terminal = scenario == "failed" ? "failure" : "completion";
                    CollectionAssert.AreEqual(new[] { terminal, "notice" }, events.ToArray(), "通知は終端の報告より後。");
                }
                else
                {
                    StringAssert.Contains(decision, "skipped");
                    Assert.AreEqual(0, dialogs.Messages.Count);
                }
                Assert.AreEqual(0, fixture.LibraryDialogs.ModelMessages);
                Assert.AreEqual(0, fixture.LibraryDialogs.Messages.Count);
                switch (scenario)
                {
                    case "failed":
                        Assert.IsNotNull(failure);
                        Assert.AreEqual(1, failureCount, "失敗は一度だけ公開する。");
                        Assert.IsNull(completion, "失敗では完了を公開しない。");
                        MaintenanceReadFailureFixture.AssertCommitFailure(failure.Exception);
                        break;
                    case "canceled":
                        Assert.IsNotNull(completion);
                        Assert.IsTrue(completion.Canceled);
                        Assert.IsNull(failure);
                        break;
                    case "completed":
                        Assert.IsNotNull(completion);
                        Assert.IsFalse(completion.Canceled);
                        Assert.IsNull(failure);
                        break;
                }
            }
            finally
            {
                display.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
                await owner.WaitForIdleAsync();
            }
        });
    }

    private static MaintenanceRescanWorkflowOwner CreateRealOwner(
        IUiDialogService dialogs,
        Action<string>? logInfo = null,
        SelectedMaintenanceRescanExecutor? executeSelected = null)
        => new(
            (current, progress, token, capability, readFailures) => current.RescanAllOwnedChartMaintenance(progress, token, capability, readFailures),
            action => Task.Run(action),
            action => action(),
            logInfo: logInfo,
            dialogs: dialogs,
            executeSelected: executeSelected);

    /// <summary>
    /// 選択の再スキャンの読込み失敗は、完了・取消・失敗のいずれでも受付の解放後に一つの通知へまとめて表示し、
    /// 世代の失効と終了の要求では表示しない。全譜面と違い、呼出し元へ返す結果は表示の終端まで返らず、
    /// 失敗の報告（呼出し元の失敗の通知）より前に表示を終える。実モデルの呼出しが戻った時点ではLを保持し、
    /// 結果を受け取った時点では解放済みである。処理中の表示、モデルの窓口の取り違え、受付を保持したままの表示、
    /// 表示より先に返る結果、失敗経路での失敗の喪失、失効・終了後の表示を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("completed", 7)]
    [DataRow("completed", 1)]
    [DataRow("canceled", 7)]
    [DataRow("failed", 7)]
    [DataRow("stale", 7)]
    [DataRow("shutdown", 7)]
    public async Task RealSelectedRescan_ShowsGroupedReadFailuresBeforeResultOnlyWhenCurrent(string scenario, int failureCount)
    {
        bool shown = scenario is "completed" or "canceled" or "failed";
        await MaintenanceReadFailureFixture.RunAsync(async fixture =>
        {
            if (scenario == "failed")
            {
                fixture.FailMaintenanceCommit();
            }
            BMSLibrary library = fixture.Library;
            BMSLibrary replacement = UninitializedBmsLibrary.Create();
            var display = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var requested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var decided = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool admissionFreeAtDisplay = false;
            bool admissionHeldAfterModel = false;
            int ownerRequestsDuringRescan = -1;
            int modelRequestsDuringRescan = -1;
            var dialogs = new FileDbReportRecordingDialogs { MessageHandler = _ => display.Task };
            dialogs.OnMessage = () =>
            {
                admissionFreeAtDisplay = library.OperationAdmission.TryEnter(out IDisposable? lease);
                lease?.Dispose();
                requested.TrySetResult(true);
            };
            MaintenanceRescanWorkflowOwner owner = CreateRealOwner(
                dialogs,
                logInfo: message =>
                {
                    if (message.StartsWith("maintenance_rescan read_failure_notice ", StringComparison.Ordinal))
                    {
                        decided.TrySetResult(message);
                    }
                },
                executeSelected: SelectedChartResourceHealthWorkflowOwnerTestSupport.ObservingExecutor(() =>
                {
                    ownerRequestsDuringRescan = dialogs.Messages.Count;
                    modelRequestsDuringRescan = fixture.LibraryDialogs.ModelMessages + fixture.LibraryDialogs.Messages.Count;
                    admissionHeldAfterModel = !library.OperationAdmission.TryEnter(out IDisposable? lease);
                    lease?.Dispose();
                }));
            MaintenanceRescanCompletionReceipt? completion = null;
            MaintenanceRescanFailure? failure = null;
            owner.CompletionPublished += receipt => completion = receipt;
            owner.FailurePublished += published => failure = published;
            bool triggered = false;
            owner.ProgressChanged += progress =>
            {
                if (triggered || progress.TotalCount <= 1 || progress.EvaluatedCount != progress.TotalCount)
                {
                    return;
                }
                triggered = true;
                switch (scenario)
                {
                    case "canceled": owner.Cancel(); break;
                    case "stale": owner.AttachLibrary(replacement); break;
                    case "shutdown": owner.RequestShutdown(); break;
                }
            };
            owner.AttachLibrary(library);
            Task<SelectedChartResourceHealthWorkflowResult> rescan = owner.RequestSelectedAsync(fixture.CreateRequest(failureCount));
            try
            {
                if (shown)
                {
                    Assert.AreSame(requested.Task, await Task.WhenAny(requested.Task, rescan), "通知の要求が先に届く。");
                    StringAssert.Contains(await decided.Task, "presented");
                    Assert.IsTrue(admissionFreeAtDisplay, "表示の時点で受付が取得できる。");
                    Assert.IsFalse(rescan.IsCompleted, "呼出し元の結果は通知の表示の終端まで返らない。");
                    await owner.WaitForIdleAsync();
                    Assert.IsFalse(rescan.IsCompleted, "実行の終端の後でも、結果は表示の終端まで保留する。");
                    if (scenario == "completed")
                    {
                        MaintenanceWorkflowResult other = await Task.Run(() => library.RescanResourceHealthCharts([fixture.Readable]));
                        Assert.IsFalse(other.Canceled, "表示の終了前でも別の実保守が完了できる。");
                    }
                }
                else
                {
                    StringAssert.Contains(await decided.Task, "skipped");
                }
            }
            finally
            {
                display.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
            }

            SelectedChartResourceHealthWorkflowResult result = await rescan;
            await owner.WaitForIdleAsync();

            if (scenario != "failed")
            {
                Assert.IsTrue(admissionHeldAfterModel, "実モデルの呼出しが戻った時点では受付を保持している。");
                Assert.AreEqual(0, ownerRequestsDuringRescan, "処理中の表示は0件。");
                Assert.AreEqual(0, modelRequestsDuringRescan, "モデルの窓口へは表示しない。");
            }
            Assert.AreEqual(0, fixture.LibraryDialogs.ModelMessages);
            Assert.AreEqual(0, fixture.LibraryDialogs.Messages.Count);
            Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable? released), "結果を受け取った時点で受付は解放済み。");
            released.Dispose();
            if (shown)
            {
                UiMessageRequest request = dialogs.Messages.Single();
                Assert.AreEqual(BeMusicSeeker.Properties.Resources.MessageBoxTitle_Error, request.Caption);
                Assert.AreEqual(MessageBoxImage.Hand, request.Icon);
                Assert.AreEqual(fixture.ExpectedBody(failureCount), request.MessageBoxText);
            }
            else
            {
                Assert.AreEqual(0, dialogs.Messages.Count, "終了・差替え後は表示しない。");
            }
            switch (scenario)
            {
                case "completed":
                    Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                    Assert.IsNotNull(completion);
                    Assert.IsNull(failure);
                    break;
                case "canceled":
                    Assert.IsFalse(result.Succeeded);
                    Assert.IsTrue(result.Canceled);
                    Assert.IsNull(result.Failure);
                    Assert.IsTrue(completion?.Canceled);
                    break;
                case "failed":
                    Assert.IsFalse(result.Succeeded);
                    MaintenanceReadFailureFixture.AssertCommitFailure(result.Failure);
                    Assert.IsNotNull(failure);
                    Assert.IsNull(completion, "失敗では完了を公開しない。");
                    break;
                default:
                    Assert.IsFalse(result.Succeeded);
                    Assert.IsNull(result.Failure, "終了・差替えは失敗ではない結果を返す。");
                    Assert.IsNull(completion);
                    Assert.IsNull(failure);
                    break;
            }
        });
    }

    /// <summary>
    /// 選択の再スキャンで通知の表示が失敗しても、結果は完了のままで、表示の試行は一回、受付は解放済み、
    /// 読める譜面の保守行は保存済み。表示の失敗を操作の失敗へ混ぜる誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("result")]
    [DataRow("faulted")]
    [DataRow("throws")]
    public async Task SelectedRescan_WhenNoticeCannotBeShown_KeepsSucceededResult(string shape)
    {
        await MaintenanceReadFailureFixture.RunAsync(async fixture =>
        {
            var failure = new IOException("notice display failure " + shape);
            var ownerDialogs = new FileDbReportRecordingDialogs();
            switch (shape)
            {
                case "result": ownerDialogs.MessageHandler = _ => Task.FromResult(UiDialogResult.Failed(failure)); break;
                case "faulted": ownerDialogs.MessageHandler = _ => Task.FromException<UiDialogResult>(failure); break;
                default: ownerDialogs.MessageFailure = failure; break;
            }
            MaintenanceRescanWorkflowOwner owner = CreateRealOwner(ownerDialogs);
            owner.AttachLibrary(fixture.Library);

            SelectedChartResourceHealthWorkflowResult result = await owner.RequestSelectedAsync(fixture.CreateRequest());
            await owner.WaitForIdleAsync();

            Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
            Assert.AreEqual(1, ownerDialogs.Messages.Count, "表示を一度だけ試みる。");
            Assert.IsTrue(fixture.Library.OperationAdmission.TryEnter(out IDisposable? lease), "受付は解放済み。");
            lease.Dispose();
            using LR2SongDBExtended read = new BmsLibraryDbGateway(
                fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.DatabasePath).OpenSongDbReadOnly();
            Assert.IsNotNull(read.Find<LR2SongDBExtended.maintenance>(fixture.Readable.Path), "読める譜面の保守行は保存済み。");
        });
    }

    /// <summary>
    /// 実ライブラリの選択の再スキャンで、進捗の総数が今回の対象数に一致し、終端の処理済みが対象数になる。
    /// 取消では、(a) 評価済みとして通知された譜面の集合と、DBへ保存された保守行の集合が一致する（評価済みは確定し、
    /// 評価していない譜面は保存しない）、(b) 開始時の初期の進捗で取消すると評価0件・保存0件で結果は取消になる。
    /// 件数そのものは並列度に依存するため固定しない。総数の誤り、取消が届かない、評価済みの結果を捨てる誤り、
    /// 取消後も評価・保存を続ける誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("count")]
    [DataRow("cancelAfterFirstEvaluation")]
    [DataRow("cancelAtStart")]
    public async Task RealSelectedRescan_ReportsTargetCountAndCancelKeepsEvaluatedTargets(string scenario)
    {
        const int Count = 600;
        await MaintenanceReadFailureFixture.RunAsync(async fixture =>
        {
            IReadOnlyList<ChartFile> targets = fixture.ReadableCharts;
            Assert.AreEqual(Count, targets.Count);
            var evaluatedPaths = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
            var totals = new System.Collections.Concurrent.ConcurrentQueue<int>();
            MaintenanceWorkflowProgress? terminal = null;
            int cancelRequests = 0;
            HashSet<string> changedPaths = [];
            MaintenanceRescanWorkflowOwner? owner = null;
            owner = CreateRealOwner(
                new FileDbReportRecordingDialogs(),
                executeSelected: (library, request, progress, token, capability, readFailures) =>
                {
                    MaintenanceWorkflowResult modelResult =
                    library.RescanResourceHealthCharts(
                        request.Charts,
                        reported =>
                        {
                            if (!reported.IsCompleted && reported.EvaluatedCount > 0 && !string.IsNullOrEmpty(reported.CurrentPath))
                            {
                                evaluatedPaths[reported.CurrentPath] = true;
                            }
                            progress(reported);
                            if (scenario == "cancelAfterFirstEvaluation" && !reported.IsCompleted && reported.EvaluatedCount > 0
                                && !string.IsNullOrEmpty(reported.CurrentPath) && Interlocked.Increment(ref cancelRequests) == 1)
                            {
                                owner!.Cancel();
                            }
                        },
                        token, capability, request.PendingEntries, readFailures);
                    changedPaths = [.. modelResult.ChangedCharts.Select(chart => chart.Path!)];
                    return modelResult;
                });
            owner.ProgressChanged += progress =>
            {
                if (scenario == "cancelAtStart" && !progress.IsCompleted && !progress.IsCanceled && progress.ProcessedCount == 0
                    && Interlocked.Increment(ref cancelRequests) == 1)
                {
                    owner!.Cancel();
                }
                if (progress.IsCompleted)
                {
                    terminal = progress;
                }
                else if (!progress.IsCanceled && progress.TotalCount > 1)
                {
                    totals.Enqueue(progress.TotalCount);
                }
            };
            owner.AttachLibrary(fixture.Library);
            HashSet<string> SavedPaths()
            {
                using LR2SongDBExtended read = new BmsLibraryDbGateway(
                    fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.DatabasePath).OpenSongDbReadOnly();
                return [.. targets.Select(chart => chart.Path!).Where(path => read.Find<LR2SongDBExtended.maintenance>(path) != null)];
            }
            Assert.AreEqual(0, SavedPaths().Count, "準備の時点では保守行がない。");

            SelectedChartResourceHealthWorkflowResult result = await owner.RequestSelectedAsync(MaintenanceReadFailureFixture.CreateRequestFor(targets));
            await owner.WaitForIdleAsync();

            HashSet<string> saved = SavedPaths();
            if (scenario == "count")
            {
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                Assert.IsFalse(totals.IsEmpty);
                Assert.IsTrue(totals.All(total => total == Count), "途中の進捗の総数は今回の対象数。");
                Assert.IsNotNull(terminal);
                Assert.AreEqual(Count, terminal.TotalCount);
                Assert.AreEqual(Count, terminal.ProcessedCount, "終端の処理済みは対象数。");
                Assert.AreEqual(Count, saved.Count);
                return;
            }
            Assert.IsTrue(result.Canceled, "取消は結果へ届く。");
            Assert.IsNull(result.Failure);
            if (scenario == "cancelAtStart")
            {
                Assert.AreEqual(0, evaluatedPaths.Count, "開始時の取消では評価しない。");
                Assert.AreEqual(0, saved.Count, "評価していない譜面は保存しない。");
                return;
            }
            // モデルは、取消の記録後に評価した項目の進捗を終端の通知へ集約して個別には通知しないため、
            // 「通知された評価済み」は保存された集合の部分集合として固定し、保存された集合は現在値へ更新された集合と一致させる。
            Assert.IsTrue(evaluatedPaths.Count >= 1);
            CollectionAssert.IsSubsetOf(evaluatedPaths.Keys.ToArray(), saved.ToArray(), "評価済みとして通知された譜面は取消後も確定して保存される。");
            CollectionAssert.AreEquivalent(changedPaths.ToArray(), saved.ToArray(), "保存された保守行と現在値の更新は同じ集合。");
            Assert.IsTrue(saved.Count < Count, "取消後の残りは評価も保存もしない。");
        }, additionalReadableCount: Count - 1);
    }
}
