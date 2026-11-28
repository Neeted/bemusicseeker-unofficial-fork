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
        var owner = new ChartMaintenanceWorkflowOwner(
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
        var owner = new ChartMaintenanceWorkflowOwner(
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
        var owner = new ChartMaintenanceWorkflowOwner(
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
        var owner = new ChartMaintenanceWorkflowOwner(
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
            var owner = new ChartMaintenanceWorkflowOwner(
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

    private static ChartMaintenanceWorkflowOwner CreateRealOwner(
        IUiDialogService dialogs,
        Action<string>? logInfo = null,
        SelectedMaintenanceRescanExecutor? executeSelected = null,
        SelectedChartEncodingExecutor? executeEncoding = null)
        => new(
            (current, progress, token, capability, readFailures) => current.RescanAllOwnedChartMaintenance(progress, token, capability, readFailures),
            action => Task.Run(action),
            action => action(),
            logInfo: logInfo,
            dialogs: dialogs,
            executeSelected: executeSelected,
            executeEncoding: executeEncoding);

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
            ChartMaintenanceWorkflowOwner owner = CreateRealOwner(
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

    private static ChartOperationTarget LibraryEncodingTarget(ChartFile chart) => new(
        chart, null, ChartOperationSourceScope.Library, isOwned: true, isPending: false, isPlaylistMissing: false,
        ChartOperationCapabilities.RunBmsEncodingFix);

    /// <summary>実ファイルの読取りから、読込み失敗の通知の本文の期待値を組み立てます。一件は個別の本文、複数件は件数の行と標本（要求の順の先頭5件、超過は「- ...」）です。</summary>
    private static string ExpectedReadFailureBody(IReadOnlyList<ChartFile> failing)
    {
        string Describe(ChartFile chart)
        {
            Exception? failure = null;
            try { ChartFileContentReader.ReadBuffer(chart.Path); }
            catch (Exception exception) { failure = exception; }
            Assert.IsNotNull(failure, "読めない譜面の読取りは失敗する: " + chart.Path);
            return failure.Message;
        }
        if (failing.Count == 1)
        {
            return string.Format(BeMusicSeeker.Properties.Resources.Error_BmsLoadFailedSkip, failing[0].Path, Describe(failing[0]));
        }
        List<string> lines = [string.Format(BeMusicSeeker.Properties.Resources.Notice_GroupedCount, failing.Count)];
        lines.AddRange(failing.Take(MaintenanceReadFailureCollector.MaximumSampleCount)
            .Select(chart => "- " + chart.Path + " (" + OperationNoticeGrouping.ToSampleLine(Describe(chart)) + ")"));
        if (failing.Count > MaintenanceReadFailureCollector.MaximumSampleCount) { lines.Add("- ..."); }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>同じ譜面ファイルを新規解析（導入・走査と同じ区分）で評価した保守値を返します。再判定の期待値の基準で、再判定の結果から作りません。</summary>
    private static ResourceHealthMaintenanceSnapshot NewAnalysisMaintenance(string path)
        => new BmsLibraryMaintenanceService().UpdateMaintenanceInfo(
            [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path))], MaintenanceEvaluationKind.NewAnalysis,
            _ => new CatalogMaintenanceWriteReceipt(true, 0, 0, 0, 0)).ChangedCharts.Single().ResourceHealthMaintenanceSnapshot;

    /// <summary>
    /// 文字コード操作（指定・マーク・再判定）の読込み失敗は、存在しないファイル（指定・マークでは読込み失敗にせず名前と修正済みだけを変える）と区別し、
    /// 存在するが読めない対象と、再判定で存在しなくなった対象を、受付と権限の解放後に一つの案内へまとめて表示し、他の対象の処理は続けて保存する。
    /// 結果は表示の終端まで返らず、読めない対象は変更しない。終了要求・ライブラリの差替えでは表示せず、完了も公開しない。
    /// 一件の失敗で操作全体を失敗にする誤り、読めない対象の保存、存在しない対象の読込み失敗扱い、受付の保持中・失効後の表示を検出する。
    /// E1: 指定（ロック7件・存在しない2件・読める1件）、E2: マーク、E3: 再判定（削除7件）、E4: 再判定（ロック1件）、E5: 終了要求、E6: 差替え。
    /// </summary>
    [TestMethod]
    [DataRow("E1")]
    [DataRow("E2")]
    [DataRow("E3")]
    [DataRow("E4")]
    [DataRow("E5")]
    [DataRow("E6")]
    public async Task RealEncodingOperation_GroupsReadFailuresAfterReleaseAndContinuesOtherTargets(string row)
    {
        (string Operation, int Locked, int MissingTargets, string Scenario) spec = row switch
        {
            "E1" => ("assign", 7, 2, "completed"),
            "E2" => ("mark", 7, 0, "completed"),
            "E3" => ("redetect", 0, 0, "completed"),
            "E4" => ("redetect", 1, 0, "completed"),
            "E5" => ("assign", 7, 0, "shutdown"),
            "E6" => ("redetect", 0, 0, "stale"),
            _ => throw new ArgumentOutOfRangeException(nameof(row))
        };
        bool shown = spec.Scenario == "completed";
        await MaintenanceReadFailureFixture.RunAsync(async fixture =>
        {
            BMSLibrary library = fixture.Library;
            BMSLibrary replacement = UninitializedBmsLibrary.Create();
            ChartFile[] failing = [.. (spec.Locked > 0 ? fixture.Locked : fixture.Missing)];
            ChartFile[] requested = [.. failing, .. fixture.Missing.Take(spec.MissingTargets), fixture.Readable];
            string expectedBody = ExpectedReadFailureBody(failing);
            var request = new SelectedChartEncodingRequest(requested.Select(LibraryEncodingTarget),
                spec.Operation == "assign" ? "big5" : string.Empty, redetect: spec.Operation == "redetect");
            Assert.AreEqual(requested.Length, request.Charts.Count);
            var display = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var requestedNotice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool admissionFreeAtDisplay = false;
            var dialogs = new FileDbReportRecordingDialogs { MessageHandler = _ => display.Task };
            dialogs.OnMessage = () =>
            {
                admissionFreeAtDisplay = library.OperationAdmission.TryEnter(out IDisposable? lease);
                lease?.Dispose();
                requestedNotice.TrySetResult(true);
            };
            ChartMaintenanceWorkflowOwner owner = CreateRealOwner(dialogs);
            MaintenanceRescanCompletionReceipt? completion = null;
            owner.CompletionPublished += receipt => completion = receipt;
            bool triggered = false;
            owner.ProgressChanged += progress =>
            {
                if (triggered || progress.TotalCount <= 1 || progress.EvaluatedCount != progress.TotalCount) { return; }
                triggered = true;
                if (spec.Scenario == "stale") { owner.AttachLibrary(replacement); }
                if (spec.Scenario == "shutdown") { owner.RequestShutdown(); }
            };
            owner.AttachLibrary(library);
            Task<SelectedChartResourceHealthWorkflowResult> operation = owner.RequestEncodingAsync(request);
            try
            {
                if (shown)
                {
                    Assert.AreSame(requestedNotice.Task, await Task.WhenAny(requestedNotice.Task, operation), "通知の要求が結果より先に届く。");
                    Assert.IsTrue(admissionFreeAtDisplay, "表示の時点で受付が取得できる。");
                    Assert.IsFalse(operation.IsCompleted, "呼出し元の結果は通知の表示の終端まで返らない。");
                }
            }
            finally
            {
                display.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
            }
            SelectedChartResourceHealthWorkflowResult result = await operation;
            await owner.WaitForIdleAsync();

            Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable? released), "結果を受け取った時点で受付は解放済み。");
            released.Dispose();
            Assert.AreEqual(0, fixture.LibraryDialogs.ModelMessages + fixture.LibraryDialogs.Messages.Count, "モデルの窓口へは表示しない。");
            if (!shown)
            {
                Assert.AreEqual(0, dialogs.Messages.Count, "終了・差替え後は表示しない。");
                Assert.IsNull(completion, "完了を公開しない。");
                Assert.IsNull(result.Failure, "終了・差替えは失敗ではない結果を返す。");
                return;
            }
            using LR2SongDBExtended read = new BmsLibraryDbGateway(
                fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.DatabasePath).OpenSongDbReadOnly();
            UiMessageRequest message = dialogs.Messages.Single();
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.MessageBoxTitle_Error, message.Caption);
            Assert.AreEqual(MessageBoxImage.Hand, message.Icon);
            Assert.AreEqual(expectedBody, message.MessageBoxText);
            Assert.IsTrue(result.Succeeded, "一件の失敗で操作全体を失敗にしない: " + result.Failure);
            Assert.IsNotNull(completion);
            foreach (ChartFile chart in failing)
            {
                Assert.IsNull(read.Find<LR2SongDBExtended.maintenance>(chart.Path), "読めない対象の保守行は保存しない: " + chart.Path);
                Assert.AreEqual(chart.EncodingName, library.BmsCharts.Single(owned => owned.Path == chart.Path).EncodingName, "読めない対象の現在値は変えない。");
            }
            LR2SongDBExtended.maintenance? readableRow = read.Find<LR2SongDBExtended.maintenance>(fixture.Readable.Path);
            Assert.IsNotNull(readableRow, "読める対象は保存される。");
            switch (spec.Operation)
            {
                case "assign":
                    Assert.AreEqual("big5", readableRow.encoding);
                    Assert.IsTrue(readableRow.is_encoding_fixed);
                    foreach (ChartFile chart in fixture.Missing.Take(spec.MissingTargets))
                    {
                        LR2SongDBExtended.maintenance? saved = read.Find<LR2SongDBExtended.maintenance>(chart.Path);
                        Assert.IsNotNull(saved, "存在しない対象は名前と修正済みだけを変えて保存し、読込み失敗に含めない。");
                        Assert.AreEqual("big5", saved.encoding);
                        Assert.IsTrue(saved.is_encoding_fixed);
                    }
                    break;
                case "mark":
                    Assert.AreEqual("shift_jis", readableRow.encoding);
                    Assert.IsTrue(readableRow.is_encoding_fixed);
                    break;
                default:
                    ResourceHealthMaintenanceSnapshot baseline = NewAnalysisMaintenance(fixture.Readable.Path);
                    Assert.AreEqual(baseline.Encoding, readableRow.encoding);
                    Assert.AreEqual(baseline.EncodingFixed, readableRow.is_encoding_fixed);
                    break;
            }
        }, lockedCount: spec.Locked, savedEncoding: spec.Operation == "mark" ? "unknown" : null);
    }

    /// <summary>
    /// 実ライブラリの文字コード操作（指定 utf-8 と再判定）で、進捗の総数が所持と保留を合わせた対象数に一致し、終端の処理済みが対象数になり、
    /// 所持と保留をすべて確定する。取消では、評価済みとして通知された所持譜面が保存され、保存された集合は現在値を更新した集合と一致し、保存は対象数より少なく、
    /// 保留項目は全部新しいか全部元のままのどちらかで、新しい項目の集合がモデルの評価済みの保留と一致する。開始時の取消では何も変えない。
    /// 件数そのものは並列度に依存するため固定しない。総数の誤り、取消が届かない、評価済みの結果を捨てる、取消後も評価・保存を続ける、保留の部分的な反映を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("assign", "count")]
    [DataRow("assign", "cancelAfterFirstEvaluation")]
    [DataRow("assign", "cancelAtStart")]
    [DataRow("redetect", "count")]
    [DataRow("redetect", "cancelAfterFirstEvaluation")]
    [DataRow("redetect", "cancelAtStart")]
    public async Task RealEncodingOperation_ReportsTargetCountAndCancelKeepsProcessedTargets(string operation, string scenario)
    {
        const int Count = 600;
        const int PendingCount = 3;
        bool redetect = operation == "redetect";
        await MaintenanceReadFailureFixture.RunAsync(async fixture =>
        {
            IReadOnlyList<ChartFile> targets = fixture.ReadableCharts;
            Assert.AreEqual(Count, targets.Count);
            string root = Path.GetDirectoryName(fixture.DatabasePath)!;
            const string OriginalTitle = "日本語の題名 title";
            // 保留項目は、以前Big5を確定指定した状態（新規解析・utf-8の指定と異なる復号値）にする。
            PackageChartEntry[] pending = [.. Enumerable.Range(0, PendingCount).Select(index =>
            {
                string pendingPath = Path.Combine(root, "pending-" + index + ".bms");
                File.WriteAllText(pendingPath, "#TITLE " + OriginalTitle + " " + index + "\n#ARTIST 作曲者\n#WAV01 tone.wav\n#00111:01\n", new System.Text.UTF8Encoding(false));
                ChartFile viaBig5 = BmsChartFileParser.ApplyEncoding(ChartFileContentReader.ReadSnapshot(pendingPath), PackageChartEntry.FromPath(pendingPath).Chart, "big5");
                return PackageChartEntry.FromChart(ChartFileProjection.WithMaintenance(viaBig5,
                    BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(viaBig5) with { Encoding = "big5", EncodingFixed = true }));
            })];
            bool IsNew(PackageChartEntry entry) => entry.Chart.RawTitle.StartsWith(OriginalTitle, StringComparison.Ordinal) && entry.Chart.EncodingName != "big5";
            bool IsOld(PackageChartEntry entry) => entry.Chart.EncodingName == "big5" && !entry.Chart.RawTitle.StartsWith(OriginalTitle, StringComparison.Ordinal);
            Assert.IsTrue(pending.All(IsOld), "準備の時点では保留項目はすべて元の状態。");
            string expectedName = redetect ? NewAnalysisMaintenance(fixture.Readable.Path).Encoding! : "utf-8";
            var evaluatedPaths = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
            var totals = new System.Collections.Concurrent.ConcurrentQueue<int>();
            MaintenanceWorkflowProgress? terminal = null;
            int cancelRequests = 0;
            HashSet<string> changedPaths = [];
            HashSet<string> evaluatedPendingPaths = [];
            ChartMaintenanceWorkflowOwner? owner = null;
            owner = CreateRealOwner(
                new FileDbReportRecordingDialogs(),
                executeEncoding: (library, request, progress, token, capability, readFailures) =>
                {
                    MaintenanceWorkflowResult modelResult = library.ApplyEncodingOperation(
                        request.Charts,
                        request.Redetect,
                        request.Encoding,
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
                    evaluatedPendingPaths = [.. modelResult.EvaluatedPendingCharts.Select(chart => chart.Path!)];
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
                return [.. targets.Select(chart => chart.Path!).Where(path => read.Find<LR2SongDBExtended.maintenance>(path)?.encoding == expectedName)];
            }
            Assert.AreEqual(0, SavedPaths().Count, "準備の時点では該当する保守行がない。");

            var request = new SelectedChartEncodingRequest(
                [.. targets.Select(LibraryEncodingTarget),
                 .. pending.Select(entry => new ChartOperationTarget(entry.Chart, null, ChartOperationSourceScope.PendingPackage, false, true, false,
                     ChartOperationCapabilities.RunBmsEncodingFix, entry))],
                redetect ? string.Empty : "utf-8", redetect);
            Assert.AreEqual(PendingCount, request.PendingEntries.Count);
            SelectedChartResourceHealthWorkflowResult result = await owner.RequestEncodingAsync(request);
            await owner.WaitForIdleAsync();

            HashSet<string> saved = SavedPaths();
            PackageChartEntry[] updated = [.. pending.Where(IsNew)];
            Assert.AreEqual(PendingCount, updated.Length + pending.Count(IsOld), "保留の各項目は全部新しいか全部元のままのどちらか。");
            CollectionAssert.AreEquivalent(evaluatedPendingPaths.ToArray(), updated.Select(entry => entry.Chart.Path!).ToArray(),
                "新しい保留項目の集合はモデルの評価済みの保留と一致する。");
            if (scenario == "count")
            {
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                Assert.IsFalse(totals.IsEmpty);
                Assert.IsTrue(totals.All(total => total == Count + PendingCount), "途中の進捗の総数は所持と保留を合わせた対象数。");
                Assert.IsNotNull(terminal);
                Assert.AreEqual(Count + PendingCount, terminal.TotalCount);
                Assert.AreEqual(Count + PendingCount, terminal.ProcessedCount, "終端の処理済みは対象数。");
                Assert.AreEqual(Count, saved.Count, "所持はすべて保存される。");
                Assert.AreEqual(PendingCount, updated.Length, "保留はすべて反映される。");
                return;
            }
            Assert.IsTrue(result.Canceled, "取消は結果へ届く。");
            Assert.IsNull(result.Failure);
            if (scenario == "cancelAtStart")
            {
                Assert.AreEqual(0, evaluatedPaths.Count, "開始時の取消では評価しない。");
                Assert.AreEqual(0, saved.Count, "評価していない譜面は保存しない。");
                Assert.AreEqual(0, updated.Length, "保留の項目も変えない。");
                return;
            }
            Assert.IsTrue(evaluatedPaths.Count >= 1);
            CollectionAssert.IsSubsetOf(evaluatedPaths.Keys.Where(path => !path.Contains("pending-", StringComparison.Ordinal)).ToArray(), saved.ToArray(),
                "評価済みとして通知された所持譜面は取消後も確定して保存される。");
            CollectionAssert.AreEquivalent(changedPaths.Where(path => !path.Contains("pending-", StringComparison.Ordinal)).ToArray(), saved.ToArray(),
                "保存された保守行と現在値の更新は同じ集合。");
            Assert.IsTrue(saved.Count < Count, "取消後の残りは評価も保存もしない。");
        }, additionalReadableCount: Count - 1);
    }

    /// <summary>
    /// 文字コード操作の要求は、文字コード修正の権限がある所持BMSと保留BMS（項目参照は重複なし）だけを対象にし、BMSON（権限を付けても）と権限のない行を除き、
    /// 指定する名前・マーク（空）・再判定の別を保つ。BMSONの再判定・指定、保留の項目参照の重複、権限のない行の混入、操作の種類の取り違えを検出する。
    /// </summary>
    [TestMethod]
    public void SelectedChartEncodingRequest_FiltersTargetsAndPreservesOperationKind()
    {
        ChartFile Chart(ChartFileKind kind, string path) => new(kind, path, "hash-" + Path.GetFileName(path), null, "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, null);
        ChartOperationTarget Library(ChartFileKind kind, string path, ChartOperationCapabilities capabilities) => new(
            Chart(kind, path), null, ChartOperationSourceScope.Library, true, false, false, capabilities);
        ChartOperationTarget eligible = Library(ChartFileKind.Bms, @"C:\Songs\alpha.bms", ChartOperationCapabilities.RunBmsEncodingFix);
        ChartOperationTarget ineligible = Library(ChartFileKind.Bms, @"C:\Songs\beta.bms", ChartOperationCapabilities.None);
        ChartOperationTarget bmson = Library(ChartFileKind.Bmson, @"C:\Songs\gamma.bmson", ChartOperationCapabilities.RunBmsEncodingFix);
        var entry = PackageChartEntry.FromChart(Chart(ChartFileKind.Bms, @"C:\Pending\delta.bms"));
        ChartOperationTarget Pending() => new(entry.Chart, null, ChartOperationSourceScope.PendingPackage, false, true, false,
            ChartOperationCapabilities.RunBmsEncodingFix, entry);

        var assign = new SelectedChartEncodingRequest([eligible, ineligible, bmson, Pending(), Pending()], "utf-8");
        Assert.IsTrue(assign.HasTargets);
        Assert.AreEqual(3, assign.Charts.Count, "権限のあるBMSだけ（所持1件と保留の2行）。");
        Assert.AreSame(eligible.Chart, assign.Charts[0]);
        Assert.AreEqual(1, assign.PendingEntries.Count, "保留の項目参照は重複しない。");
        Assert.AreSame(entry, assign.PendingEntries[0]);
        Assert.AreEqual("utf-8", assign.Encoding);
        Assert.IsFalse(assign.Redetect);

        var mark = new SelectedChartEncodingRequest([eligible], string.Empty);
        Assert.AreEqual(string.Empty, mark.Encoding, "空はマークを表す。");
        Assert.IsFalse(mark.Redetect);

        var redetect = new SelectedChartEncodingRequest([eligible, bmson], string.Empty, redetect: true);
        Assert.IsTrue(redetect.Redetect);
        Assert.AreEqual(1, redetect.Charts.Count, "BMSONは再判定の対象にしない。");

        Assert.IsFalse(new SelectedChartEncodingRequest([ineligible, bmson], "utf-8").HasTargets);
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
            ChartMaintenanceWorkflowOwner owner = CreateRealOwner(ownerDialogs);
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
            ChartMaintenanceWorkflowOwner? owner = null;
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
