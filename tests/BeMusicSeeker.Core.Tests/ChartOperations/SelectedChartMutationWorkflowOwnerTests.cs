using System.Collections.ObjectModel;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Components.SelectedChartMutationWorkflowOwnerTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class SelectedChartMutationWorkflowOwnerTests
{
    /// <summary>登録ルートを含むフォルダだけを一括承認の後に個別確認し、通常フォルダと保護フォルダは確認しません。全回答の前はLだけを保持し、
    /// 後続の取消・閉鎖・表示失敗で先行Yesを実行しません。明示Noはそのフォルダの承認だけを外します。</summary>
    [TestMethod]
    [DataRow("no", true)]
    [DataRow("no", false)]
    [DataRow("cancel", true)]
    [DataRow("close", true)]
    [DataRow("failed", true)]
    [DataRow("unavailable", true)]
    [DataRow("null", true)]
    [DataRow("throw", true)]
    public async Task DeleteAsync_ConfirmsOnlyRegisteredRootsAfterBulkApproval(string decision, bool sendToRecycleBin)
    {
        const string first = @"C:\RootOne", second = @"C:\RootTwo", ordinary = @"C:\Songs", protectedFolder = @"C:\Install";
        var events = new List<string>();
        var store = new RecordingStore(events)
        {
            WholeFolderDeletePaths = [first, ordinary, second, protectedFolder],
            RegisteredUserRoots = [first, second],
            InstallDirectory = Path.Combine(protectedFolder, "Destination")
        };
        var presentation = new RecordingPresentation(events);
        var gate = new ChartFileOperationSynchronizer();
        var activity = new ChartMutationActivityOwner();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new IOException("second folder failed");
        var requests = new List<UiConfirmationRequest>();
        var dialogs = new FakeUiDialogService
        {
            DeleteConfirmationResult = AcceptedDeletion(wholeFolders: true),
            ConfirmationHandler = request =>
            {
                Assert.AreEqual(MessageBoxButton.YesNoCancel, request.Button);
                Assert.AreEqual(sendToRecycleBin ? MessageBoxResult.Yes : MessageBoxResult.Cancel, request.DefaultResult);
                requests.Add(request);
                if (requests.Count == 1) { return Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Yes)); }
                reached.TrySetResult();
                return answer.Task;
            }
        };
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, dialogs, store, gate, activity);
        int progressChanges = 0;
        owner.DeletionProgress.ProgressChanged += () => progressChanges++;
        ChartOperationTarget target = LibraryTarget(ChartOperationCapabilities.RemoveFromLibrary);
        Task<SelectedChartMutationResult>? operation = null;
        void AssertNotStarted()
        {
            Assert.AreEqual(0, store.LibraryDeleteCalls);
            Assert.AreEqual(0, store.PhysicalMutationStarts);
            Assert.AreEqual(0, events.Count);
            Assert.AreEqual(0, progressChanges);
            Assert.IsFalse(activity.IsActive);
        }
        try
        {
            operation = owner.DeleteAsync(new SelectedChartDeleteRequest([target], target, MainViewOperationSection.Library, sendToRecycleBin));
            Assert.AreSame(reached.Task, await Task.WhenAny(reached.Task, operation));
            Assert.IsTrue(gate.IsActive);
            AssertNotStarted();
            ChartDeleteConfirmationRequest bulk = dialogs.DeleteConfirmations.Single();
            CollectionAssert.AreEqual(new[] { first, ordinary, second }, bulk.DeletableFolderPaths.ToArray());
            CollectionAssert.AreEqual(new[] { protectedFolder }, bulk.ProtectedFolderPaths.ToArray());
            if (decision == "throw") { answer.SetException(failure); }
            else
            {
                answer.SetResult(decision switch
                {
                    "no" => UiDialogResult.FromMessageBoxResult(MessageBoxResult.No),
                    "close" => UiDialogResult.ClosedByUser(MessageBoxResult.Yes),
                    "failed" => UiDialogResult.Failed(failure),
                    "unavailable" => UiDialogResult.NotShown(UiDialogStatus.OwnerUnavailable),
                    "null" => new object?[] { null }.Cast<UiDialogResult>().Single(),
                    _ => UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel)
                });
            }
            SelectedChartMutationResult result = await operation;
            Assert.AreEqual(2, requests.Count);
            StringAssert.Contains(requests[0].MessageBoxText, first);
            StringAssert.Contains(requests[1].MessageBoxText, second);
            Assert.IsFalse(gate.IsActive);
            if (decision == "no")
            {
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                Assert.AreEqual(1, store.LibraryDeleteCalls);
                Assert.AreEqual(1, store.PhysicalMutationStarts);
                Assert.AreEqual(sendToRecycleBin, store.SentToRecycleBin);
                CollectionAssert.AreEquivalent(new[] { first, ordinary },
                    store.ApprovedWholeFolderDeletePaths.Except([protectedFolder]).ToArray());
                Assert.AreEqual(target.Chart.Path, store.LibraryCharts.Single().Path);
            }
            else
            {
                AssertNotStarted();
                Assert.AreEqual(decision is "cancel" or "close", result.Succeeded);
                if (decision is "cancel" or "close") { Assert.IsNull(result.Failure); }
                if (decision is "failed" or "throw") { Assert.AreSame(failure, result.Failure); }
                if (decision == "unavailable") { StringAssert.Contains(result.Failure.Message, "OwnerUnavailable"); }
                if (decision == "null") { StringAssert.Contains(result.Failure.Message, "returned no result"); }
            }
        }
        finally
        {
            answer.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
            if (operation != null) { await operation; }
        }
    }

    /// <summary>一括確認を取消・閉鎖した場合は失敗なし、表示失敗・表示不能・応答欠落・例外は元原因を持つ失敗として終え、
    /// どの場合も個別確認・停止・対象別受付・削除・進捗へ進まず受付を解放します。</summary>
    [TestMethod]
    [DataRow(false, "cancel")]
    [DataRow(false, "failed")]
    [DataRow(false, "unavailable")]
    [DataRow(false, "throw")]
    [DataRow(true, "close")]
    [DataRow(true, "failed")]
    [DataRow(true, "null")]
    public async Task DeleteAsync_BulkConfirmationTerminalDoesNotMutate(bool pending, string decision)
    {
        var failure = new IOException("bulk confirmation failed");
        var events = new List<string>();
        var store = new RecordingStore(events) { WholeFolderDeletePaths = [@"C:\One"], RegisteredUserRoots = [@"C:\One", @"C:\Two"] };
        var gate = new ChartFileOperationSynchronizer();
        var activity = new ChartMutationActivityOwner();
        int folderPrompts = 0;
        var dialogs = new FakeUiDialogService
        {
            ConfirmationObserved = _ => folderPrompts++,
            DeleteConfirmationHandler = _ => decision == "throw"
                ? Task.FromException<UiInteractionResult<bool>>(failure)
                : Task.FromResult(decision switch
                {
                    "cancel" => new UiInteractionResult<bool>(UiInteractionStatus.CancelledByUser),
                    "close" => new UiInteractionResult<bool>(UiInteractionStatus.ClosedByUser),
                    "failed" => new UiInteractionResult<bool>(UiInteractionStatus.Failed, error: failure),
                    "unavailable" => new UiInteractionResult<bool>(UiInteractionStatus.OwnerUnavailable),
                    _ => null!
                })
        };
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(events), dialogs, store, gate, activity);
        int progressChanges = 0;
        owner.DeletionProgress.ProgressChanged += () => progressChanges++;

        SelectedChartMutationResult result = await owner.DeleteAsync(CreateDeleteRequest(pending, sendToRecycleBin: true));

        bool cancelled = decision is "cancel" or "close";
        Assert.AreEqual(cancelled, result.Succeeded);
        if (cancelled) { Assert.IsNull(result.Failure); }
        else if (decision is "failed" or "throw") { Assert.AreSame(failure, result.Failure); }
        else { Assert.IsInstanceOfType<InvalidOperationException>(result.Failure); }
        Assert.AreEqual(1, dialogs.DeleteConfirmations.Count);
        Assert.AreEqual(0, folderPrompts);
        Assert.AreEqual(0, store.PhysicalMutationStarts);
        Assert.AreEqual(0, store.LibraryDeleteCalls);
        Assert.AreEqual(0, store.PendingDeleteCalls);
        Assert.AreEqual(0, events.Count);
        Assert.AreEqual(0, progressChanges);
        Assert.IsFalse(gate.IsActive);
        Assert.IsFalse(activity.IsActive);
    }

    /// <summary>確定済み削除のcatalog失敗を受付・活動の解放後に一回報告し、報告例外の有無で元原因と結果が失われる誤りを検出します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task DeleteAsync_ReportsCatalogFailureAfterReleaseAndRetainsFacts(bool reportThrows, bool registrationFails)
    {
        var failure = new IOException("catalog deletion failure");
        Exception? registrationFailure = registrationFails ? new IOException("registration deletion failure") : null;
        var sessionReceipt = new LibraryMutationSessionReceipt(
            [new LibraryMutationSessionTarget("deleted.bms", string.Empty)],
            durableCommit: true,
            catalogChartRemovalCount: 1,
            applyFailure: failure);
        var outcome = new LibraryChartRemovalOutcome(
            [new("deleted.bms", LibraryChartRemovalState.Confirmed)],
            sessionReceipt,
            catalogApplyAttempted: true, registrationFailure: registrationFailure);
        var store = new RecordingStore { RemovalOutcome = outcome };
        var gate = new ChartFileOperationSynchronizer();
        var activity = new ChartMutationActivityOwner();
        FakeUiDialogService dialogs = AcceptedMessageDialogs();
        bool releasedAtReport = false;
        dialogs.OnMessage = () =>
        {
            releasedAtReport = gate.TryEnter(out IDisposable lease) && !activity.IsActive;
            lease?.Dispose();
            if (reportThrows)
            {
                throw new IOException("optional report failed");
            }
        };
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), dialogs, store, gate, activity);
        ChartOperationTarget target = CreateTarget("deleted.bms", ChartOperationSourceScope.Library, false,
            ChartOperationCapabilities.RemoveFromLibrary);

        SelectedChartMutationResult result = await owner.DeleteAsync(new SelectedChartDeleteRequest([target], target, MainViewOperationSection.Library, sendToRecycleBin: true));

        Assert.IsTrue(releasedAtReport);
        Assert.IsFalse(result.Succeeded);
        Assert.AreSame(outcome, result.RemovalOutcome);
        Assert.AreSame(sessionReceipt, result.MutationReceipt);
        if (registrationFails)
        {
            ReadOnlyCollection<Exception> causes = ((AggregateException)result.Failure).Flatten().InnerExceptions;
            CollectionAssert.Contains(causes, failure);
            CollectionAssert.Contains(causes, registrationFailure);
            StringAssert.Contains(dialogs.Messages.Single().MessageBoxText, "registration deletion failure");
        }
        else { Assert.AreSame(failure, result.Failure); }
        Assert.AreEqual(1, store.LibraryDeleteCalls);
        Assert.AreEqual(1, dialogs.Messages.Count);
        Assert.AreEqual(System.Windows.MessageBoxImage.Error, dialogs.Messages.Single().Icon);
    }

    /// <summary>削除権限のない選択は何も変更せず終え、保留・所有storeへの誤った転送を検出します。</summary>
    [TestMethod]
    public async Task DeleteAsync_WithoutEligibleTargetsDoesNotShowDialogOrMutate()
    {
        var store = new RecordingStore();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), new FakeUiDialogService(), store);
        ChartOperationTarget target = CreateTarget("library.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.None);

        SelectedChartMutationResult result = await owner.DeleteAsync(
            new SelectedChartDeleteRequest([target], target, MainViewOperationSection.Library, sendToRecycleBin: true));

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(0, store.LibraryDeleteCalls);
        Assert.AreEqual(0, store.PendingDeleteCalls);
    }

    /// <summary>選んだ削除方法とフォルダごとの削除の選択を、所持・保留とも変えずにstoreへ渡し、再生停止の後に一回だけ削除します。
    /// 選択外の区分の譜面は渡さず、オフなら登録ルートを含む候補でも個別確認も承認もしません。</summary>
    [TestMethod]
    [DataRow(false, true)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    public async Task DeleteAsync_PassesMethodAndWholeFolderChoiceAfterStoppingPlayback(bool pending, bool sendToRecycleBin)
    {
        const string registered = @"C:\Registered", ordinary = @"C:\Songs\Folder";
        bool wholeFolders = sendToRecycleBin;
        var events = new List<string>();
        // オンの行は個別確認が要らない候補だけにし、登録ルートの確認は専用のケースが担います。
        var store = new RecordingStore(events)
        {
            WholeFolderDeletePaths = wholeFolders ? [ordinary] : [registered, ordinary],
            RegisteredUserRoots = [registered, @"C:\Other"]
        };
        int folderPrompts = 0;
        var dialogs = new FakeUiDialogService
        {
            ConfirmationObserved = _ => folderPrompts++,
            DeleteConfirmationHandler = _ =>
            {
                Assert.AreEqual(0, events.Count);
                Assert.AreEqual(0, store.PhysicalMutationStarts);
                return Task.FromResult(AcceptedDeletion(wholeFolders));
            }
        };
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(events), dialogs, store);

        SelectedChartMutationResult result = await owner.DeleteAsync(CreateDeleteRequest(pending, sendToRecycleBin));

        Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
        ChartDeleteConfirmationRequest confirmation = dialogs.DeleteConfirmations.Single();
        Assert.AreEqual(pending, confirmation.IsPending);
        Assert.AreEqual(sendToRecycleBin, confirmation.SendToRecycleBin);
        Assert.AreEqual(1, confirmation.ChartCount);
        CollectionAssert.AreEqual(pending ? [] : store.WholeFolderDeletePaths.ToArray(), confirmation.DeletableFolderPaths.ToArray());
        Assert.AreEqual(0, folderPrompts);
        Assert.AreEqual(sendToRecycleBin, store.SentToRecycleBin);
        Assert.AreEqual(pending ? 0 : 1, store.LibraryDeleteCalls);
        Assert.AreEqual(pending ? 1 : 0, store.PendingDeleteCalls);
        string scope = pending ? "pending" : "library";
        CollectionAssert.AreEqual(
            new[] { "activity-start", "playback-stop", scope + "-refresh-start", $"store-{scope}-delete", scope + "-refresh-end", "activity-end" },
            events);
        if (pending)
        {
            Assert.AreEqual(wholeFolders, store.DeleteContainingPackageFoldersWhenNoBms);
            Assert.AreEqual("pending.bms", Path.GetFileName(store.PendingCharts.Single().Path));
        }
        else
        {
            CollectionAssert.AreEqual(wholeFolders ? [ordinary] : Array.Empty<string>(), store.ApprovedWholeFolderDeletePaths.ToArray());
            Assert.AreEqual("library.bms", Path.GetFileName(store.LibraryCharts.Single().Path));
        }
    }

    /// <summary>現在の実行の識別だけで取消を受け付け、受付後は取消できない表示へ変えます。反映の開始後と、終わった実行の識別による取消は何も変えません。</summary>
    [TestMethod]
    public async Task DeleteAsync_CancellationMatchesExecutionAndStopsBeingAcceptedWhenApplying()
    {
        var store = new RecordingStore();
        FakeUiDialogService dialogs = AcceptedMessageDialogs();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), dialogs, store);
        ChartDeletionProgressOwner progress = owner.DeletionProgress;
        long firstExecution = 0;
        store.DeletionBody = control =>
        {
            Assert.IsNull(progress.Progress, "最初の対象を通知するまで行を出しません。");
            control.Report(0, 3, "first");
            firstExecution = progress.Progress!.ExecutionId;
            Assert.AreEqual(new ChartDeletionProgress(ChartDeletionPhase.Deleting, 0, 3, "first", true, firstExecution), progress.Progress);
            progress.Cancel(firstExecution + 1);
            Assert.IsFalse(control.IsCancellationRequested);
            Assert.IsTrue(progress.Progress!.CanCancel);
            progress.Cancel(firstExecution);
            Assert.IsTrue(control.IsCancellationRequested);
            Assert.IsFalse(progress.Progress!.CanCancel);
            control.Report(1, 3, "first");
            Assert.IsFalse(progress.Progress!.CanCancel, "取消を受け付けた後の通知で取消を戻しません。");
            control.EnterApplying();
            Assert.AreEqual(new ChartDeletionProgress(ChartDeletionPhase.Applying, 1, 3, string.Empty, false, firstExecution), progress.Progress);
        };
        Assert.IsTrue((await owner.DeleteAsync(CreateDeleteRequest(pending: false, sendToRecycleBin: false))).Succeeded);
        Assert.IsNull(progress.Progress);

        store.DeletionBody = control =>
        {
            control.Report(0, 2, "second");
            long execution = progress.Progress!.ExecutionId;
            Assert.AreNotEqual(firstExecution, execution);
            progress.Cancel(firstExecution);
            Assert.IsFalse(control.IsCancellationRequested);
            control.Report(2, 2, string.Empty);
            control.EnterApplying();
            progress.Cancel(execution);
            Assert.IsFalse(control.IsCancellationRequested, "反映の開始後は取消を受け付けません。");
            Assert.AreEqual(ChartDeletionPhase.Applying, progress.Progress!.Phase);
        };
        Assert.IsTrue((await owner.DeleteAsync(CreateDeleteRequest(pending: true, sendToRecycleBin: true))).Succeeded);
        Assert.IsNull(progress.Progress);
        Assert.AreEqual(2, dialogs.DeleteConfirmations.Count);
    }

    /// <summary>成功・確定失敗・取消・storeの例外のどれでも、結果の報告より前に進捗を閉じます。進捗の購読者の例外は結果を変えず、取消だけなら報告しません。</summary>
    [TestMethod]
    [DataRow("success")]
    [DataRow("catalog-failure")]
    [DataRow("cancelled")]
    [DataRow("store-throws")]
    public async Task DeleteAsync_ClosesProgressAtEveryTerminalBeforeReporting(string terminal)
    {
        var failure = new IOException("terminal failure");
        var store = new RecordingStore();
        var gate = new ChartFileOperationSynchronizer();
        FakeUiDialogService dialogs = AcceptedMessageDialogs();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), dialogs, store, gate);
        var observed = new List<ChartDeletionProgress?>();
        owner.DeletionProgress.ProgressChanged += () => throw new InvalidOperationException("subscriber failed");
        owner.DeletionProgress.ProgressChanged += () => observed.Add(owner.DeletionProgress.Progress);
        ChartDeletionProgress? progressAtReport = null;
        dialogs.OnMessage = () => progressAtReport = owner.DeletionProgress.Progress;
        LibraryChartRemovalTarget[] confirmed = [new("library.bms", LibraryChartRemovalState.Confirmed)];
        store.RemovalOutcome = terminal == "catalog-failure"
            ? new LibraryChartRemovalOutcome(confirmed, true, false, failure)
            : new LibraryChartRemovalOutcome(confirmed, true, true) { IsCanceled = terminal == "cancelled" };
        store.DeletionBody = control =>
        {
            control.Report(0, 2, "library.bms");
            if (terminal == "cancelled")
            {
                owner.DeletionProgress.Cancel(owner.DeletionProgress.Progress!.ExecutionId);
                Assert.IsTrue(control.IsCancellationRequested);
            }
            if (terminal == "store-throws") { throw failure; }
        };

        SelectedChartMutationResult result = await owner.DeleteAsync(CreateDeleteRequest(pending: false, sendToRecycleBin: true));

        bool failed = terminal is "catalog-failure" or "store-throws";
        Assert.AreEqual(!failed, result.Succeeded, result.Failure?.ToString());
        if (failed) { Assert.AreSame(failure, result.Failure); }
        Assert.IsNotNull(observed[0]);
        Assert.IsNull(observed[^1]);
        Assert.IsNull(owner.DeletionProgress.Progress);
        Assert.IsNull(progressAtReport);
        if (terminal is "success" or "cancelled") { Assert.AreEqual(0, dialogs.Messages.Count); }
        if (terminal == "catalog-failure") { Assert.AreEqual(1, dialogs.Messages.Count); }
        Assert.IsFalse(gate.IsActive);
    }

    /// <summary>BMS・PMSを対応する拡張子へ分けて一回の所有変更へ渡し、種類の取り違えや対象別確定を検出します。</summary>
    [TestMethod]
    public async Task RenameInvalidExtensionsAsync_SplitsBmsAndPmsAndPreservesRouteOrder()
    {
        var store = new RecordingStore();
        var presentation = new RecordingPresentation();
        FakeUiDialogService dialogs = AcceptedMessageDialogs();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, dialogs, store);
        ChartOperationTarget bChart = CreateTarget("alpha.bme", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.RenameInvalidExtension);
        ChartOperationTarget pChart = CreateTarget("beta.pms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.RenameInvalidExtension);

        SelectedChartMutationResult result = await owner.RenameInvalidExtensionsAsync(
            new SelectedInvalidExtensionRenameRequest([bChart, pChart], isPendingSelected: false));

        Assert.IsTrue(result.Succeeded);
        CollectionAssert.AreEqual(new[] { "library:.bmx", "library:.pmx" }, store.RenameOperations);
        Assert.AreEqual(1, store.RenameCallCount);
    }

    /// <summary>保留BMS・PMSは保留の抑制範囲で個別変更し、所有終端storeへの誤転送や活動解放漏れを検出します。</summary>
    [TestMethod]
    public async Task RenameInvalidExtensionsAsync_PendingUsesPendingRouteAndRefreshScope()
    {
        var events = new List<string>();
        var store = new TerminalRecordingStore(LibraryMutationSessionReceipt.Empty, events);
        var presentation = new RecordingPresentation(events);
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, AcceptedMessageDialogs(), store);
        ChartOperationTarget bChart = CreateTarget("pending.bme", ChartOperationSourceScope.PendingPackage, true, ChartOperationCapabilities.RenameInvalidExtension);
        ChartOperationTarget pChart = CreateTarget("pending.pms", ChartOperationSourceScope.PendingPackage, true, ChartOperationCapabilities.RenameInvalidExtension);

        SelectedChartMutationResult result = await owner.RenameInvalidExtensionsAsync(
            new SelectedInvalidExtensionRenameRequest([bChart, pChart], isPendingSelected: true));

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(0, store.RenameTerminalCalls);
        CollectionAssert.AreEqual(new[] { "pending:.bmx", "pending:.pmx" }, store.RenameOperations);
        CollectionAssert.AreEqual(
            new[] { "activity-start", "playback-stop", "pending-refresh-start", "store-pending-rename", "store-pending-rename", "pending-refresh-end", "activity-end" },
            events);
    }

    /// <summary>二種類の拡張子を一セッションへまとめ、catalog失敗を解放後に元receiptとともに報告する接続漏れを検出します。</summary>
    [TestMethod]
    public async Task RenameInvalidExtensionsAsync_TerminalStoreBatchesFamiliesIntoOneSession()
    {
        var failure = new IOException("catalog rename finalization failed");
        var receipt = new LibraryMutationSessionReceipt(
            [
                new LibraryMutationSessionTarget("alpha.bme", "alpha.bmx"),
                new LibraryMutationSessionTarget("beta.pms", "beta.pmx")
            ],
            durableCommit: true,
            catalogChartRemovalCount: 2,
            applyFailure: failure);
        var store = new TerminalRecordingStore(receipt);
        var gate = new ChartFileOperationSynchronizer();
        var activity = new ChartMutationActivityOwner();
        FakeUiDialogService dialogs = AcceptedMessageDialogs();
        bool reportAfterRelease = false;
        dialogs.OnMessage = () =>
        {
            reportAfterRelease = gate.TryEnter(out IDisposable lease) && !activity.IsActive;
            lease?.Dispose();
        };
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), dialogs, store, gate, activity);
        ChartOperationTarget bChart = CreateTarget(
            "alpha.bme",
            ChartOperationSourceScope.Library,
            false,
            ChartOperationCapabilities.RenameInvalidExtension);
        ChartOperationTarget pChart = CreateTarget(
            "beta.pms",
            ChartOperationSourceScope.Library,
            false,
            ChartOperationCapabilities.RenameInvalidExtension);

        SelectedChartMutationResult result = await owner.RenameInvalidExtensionsAsync(
            new SelectedInvalidExtensionRenameRequest([bChart, pChart], isPendingSelected: false));

        Assert.IsFalse(result.Succeeded);
        Assert.AreSame(failure, result.Failure);
        Assert.AreSame(receipt, result.MutationReceipt);
        Assert.AreEqual(1, store.RenameTerminalCalls);
        Assert.AreEqual(2, store.RenameBatches.Count);
        Assert.AreEqual(".bmx", store.RenameBatches[0].NewExtension);
        Assert.AreEqual(".pmx", store.RenameBatches[1].NewExtension);
        Assert.AreEqual(1, store.RenameBatches[0].Targets.Count);
        Assert.AreEqual(1, store.RenameBatches[1].Targets.Count);
        Assert.IsTrue(reportAfterRelease);
        Assert.AreEqual(1, dialogs.Messages.Count);
    }

    /// <summary>一部の物理変更失敗は確定成功を保持して一回報告し、全体失敗への読み替えや対象通知の欠落を検出します。</summary>
    [TestMethod]
    public async Task RenameInvalidExtensionsAsync_ItemFailuresAreAggregatedOnceWithoutChangingSuccessSemantics()
    {
        var receipt = new LibraryMutationSessionReceipt(
            [new LibraryMutationSessionTarget("alpha.bme", "alpha.bmx")],
            durableCommit: true,
            catalogChartRemovalCount: 1,
            itemFailures:
            [
                new LibraryMutationSessionItemFailure(
                    new LibraryMutationSessionTarget("beta.pms", string.Empty),
                    new IOException("filesystem rename failed"))
            ]);
        var store = new TerminalRecordingStore(receipt);
        FakeUiDialogService dialogs = AcceptedMessageDialogs();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), dialogs, store);
        ChartOperationTarget bChart = CreateTarget(
            "alpha.bme",
            ChartOperationSourceScope.Library,
            false,
            ChartOperationCapabilities.RenameInvalidExtension);
        ChartOperationTarget pChart = CreateTarget(
            "beta.pms",
            ChartOperationSourceScope.Library,
            false,
            ChartOperationCapabilities.RenameInvalidExtension);

        SelectedChartMutationResult result = await owner.RenameInvalidExtensionsAsync(
            new SelectedInvalidExtensionRenameRequest([bChart, pChart], isPendingSelected: false));

        Assert.IsTrue(result.Succeeded,
            "A per-item physical failure must not discard confirmed success-only refresh semantics.");
        Assert.IsNull(result.Failure);
        Assert.AreSame(receipt, result.MutationReceipt);
        Assert.AreEqual(1, store.RenameTerminalCalls);
        Assert.AreEqual(1, dialogs.Messages.Count);
        Assert.AreEqual(MessageBoxImage.Error, dialogs.Messages[0].Icon);
        StringAssert.Contains(dialogs.Messages[0].MessageBoxText, "beta.pms");
    }

    /// <summary>拡張子修正権限のない選択は変更を開始せず終え、対象の受付漏れを検出します。</summary>
    [TestMethod]
    public async Task RenameInvalidExtensionsAsync_WithoutEligibleTargetsDoesNotShowDialogOrMutate()
    {
        var store = new RecordingStore();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), new FakeUiDialogService(), store);
        ChartOperationTarget target = CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.None);

        SelectedChartMutationResult result = await owner.RenameInvalidExtensionsAsync(
            new SelectedInvalidExtensionRenameRequest([target], isPendingSelected: false));

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(0, store.RenameCallCount);
    }

    /// <summary>拡張子修正を取消した場合は変更を開始せず正常終端し、承認なしの実行を検出します。</summary>
    [TestMethod]
    public async Task RenameInvalidExtensionsAsync_RejectedConfirmationDoesNotMutate()
    {
        var store = new RecordingStore();
        var dialogs = new FakeUiDialogService
        {
            ConfirmationResults = new Queue<UiDialogResult>([
                UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel)
            ])
        };
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), dialogs, store);
        ChartOperationTarget target = CreateTarget("alpha.bme", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.RenameInvalidExtension);

        SelectedChartMutationResult result = await owner.RenameInvalidExtensionsAsync(
            new SelectedInvalidExtensionRenameRequest([target], isPendingSelected: false));

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(0, store.RenameCallCount);
    }

    /// <summary>拡張子修正の確認失敗は失敗を返し、確認なしで実行する代替を検出します。</summary>
    [TestMethod]
    public async Task RenameInvalidExtensionsAsync_DialogFailureReturnsFailureWithoutMutation()
    {
        var store = new RecordingStore();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), new FakeUiDialogService(), store);
        ChartOperationTarget target = CreateTarget("alpha.bme", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.RenameInvalidExtension);

        SelectedChartMutationResult result = await owner.RenameInvalidExtensionsAsync(
            new SelectedInvalidExtensionRenameRequest([target], isPendingSelected: false));

        Assert.IsFalse(result.Succeeded);
        Assert.IsNotNull(result.Failure);
        Assert.AreEqual(0, store.RenameCallCount);
    }

    /// <summary>所有の操作へ保留対象を渡した場合は失敗として拒否し、別区画の変更を検出します。</summary>
    [TestMethod]
    public async Task RenameInvalidExtensionsAsync_RejectsTargetsFromDifferentOperationSection()
    {
        var store = new RecordingStore();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), new FakeUiDialogService(), store);
        ChartOperationTarget pendingTarget = CreateTarget("pending.bme", ChartOperationSourceScope.PendingPackage, true, ChartOperationCapabilities.RenameInvalidExtension);

        SelectedChartMutationResult result = await owner.RenameInvalidExtensionsAsync(
            new SelectedInvalidExtensionRenameRequest([pendingTarget], isPendingSelected: false));

        Assert.IsFalse(result.Succeeded);
        Assert.IsInstanceOfType<InvalidOperationException>(result.Failure);
        Assert.AreEqual(0, store.RenameCallCount);
    }

    /// <summary>保留flagと所有scopeが矛盾する対象は拒否し、不整合な要求の実行を検出します。</summary>
    [TestMethod]
    public async Task RenameInvalidExtensionsAsync_RejectsTargetWithPendingFlagOnly()
    {
        var store = new RecordingStore();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), new FakeUiDialogService(), store);
        ChartOperationTarget inconsistentTarget = CreateTarget("alpha.bme", ChartOperationSourceScope.Library, true, ChartOperationCapabilities.RenameInvalidExtension);

        SelectedChartMutationResult result = await owner.RenameInvalidExtensionsAsync(
            new SelectedInvalidExtensionRenameRequest([inconsistentTarget], isPendingSelected: true));

        Assert.IsFalse(result.Succeeded);
        Assert.IsInstanceOfType<InvalidOperationException>(result.Failure);
        Assert.AreEqual(0, store.RenameCallCount);
    }

    /// <summary>拡張子修正storeの例外後も抑制と活動を終え、変更失敗時に画面の抑制を残す誤りを検出します。</summary>
    [TestMethod]
    public async Task RenameInvalidExtensionsAsync_MutationFailureReleasesSuppressionAndActivity()
    {
        var store = new RecordingStore { Failure = new IOException("mutation failed") };
        var presentation = new RecordingPresentation();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, AcceptedMessageDialogs(), store);
        ChartOperationTarget target = CreateTarget("alpha.bme", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.RenameInvalidExtension);

        SelectedChartMutationResult result = await owner.RenameInvalidExtensionsAsync(
            new SelectedInvalidExtensionRenameRequest([target], isPendingSelected: false));

        Assert.IsFalse(result.Succeeded);
        CollectionAssert.AreEqual(
            new[] { "activity-start", "playback-stop", "library-refresh-start", "library-refresh-end", "activity-end" },
            presentation.Events);
    }

    /// <summary>記録storeで宛先の受渡し、停止・反映・path refresh・活動と抑制の終端順を維持します。本番準備結果とFS/DBは実store代表試験へ分担します。</summary>
    [TestMethod]
    public async Task MoveAsync_AcceptedUsesSelectedLibraryRefsAndPublishesPathRefresh()
    {
        var events = new List<string>();
        var store = new RecordingStore(events);
        var presentation = new RecordingPresentation(events);
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, AcceptedMessageDialogs(), store);
        ChartOperationTarget target = CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.MoveInLibrary);

        SelectedChartMutationResult result = await owner.MoveAsync(
            new SelectedChartMoveRequest([target], @"D:\Moved"));

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(@"D:\Moved", store.MovedDirectory);
        Assert.AreEqual(1, presentation.PathRefreshCalls);
        CollectionAssert.AreEqual(
            new[] { "activity-start", "playback-stop", "library-refresh-start", "store-move", "path-refresh", "library-refresh-end", "activity-end" },
            events);
    }

    /// <summary>一部移動の物理失敗とdurable成功を保持して解放後に報告し、任意通知先の例外で元receiptを失う誤りを検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MoveAsync_FailedReceiptSurvivesOptionalObserverFailure(bool observerThrows)
    {
        var primary = new IOException("move failed before commit");
        var receipt = new LibraryMutationSessionReceipt(
            [new LibraryMutationSessionTarget(@"C:\Songs\First", @"D:\Moved\First")],
            durableCommit: true,
            catalogChartPathChangeCount: 1,
            folderReferenceMoveCount: 1,
            physicalFailure: primary,
            failedTarget: new LibraryMutationSessionTarget(@"C:\Songs\Second", @"D:\Moved\Second"));
        var store = new TerminalRecordingStore(receipt);
        var presentation = new RecordingPresentation();
        FakeUiDialogService dialogs = AcceptedMessageDialogs();
        var gate = new ChartFileOperationSynchronizer();
        var activity = new ChartMutationActivityOwner();
        bool reportAfterRelease = false;
        dialogs.OnMessage = () =>
        {
            bool gateReleased = gate.TryEnter(out IDisposable lease);
            reportAfterRelease = gateReleased && !activity.IsActive && presentation.Events.Contains("library-refresh-end");
            lease?.Dispose();
        };
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, dialogs, store, gate, activity);
        if (observerThrows)
        {
            owner.WorkflowChanged += (_, change) =>
            {
                if (change is SelectedChartMutationRefreshSuppressionChangedEventArgs { IsSuppressed: false })
                {
                    throw new IOException("optional observer failed");
                }
            };
        }

        SelectedChartMutationResult result = await owner.MoveAsync(new SelectedChartMoveRequest(
            [CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.MoveInLibrary)],
            @"D:\Moved"));

        Assert.AreSame(receipt, result.MutationReceipt, "Terminal facts must survive optional notification failure.");
        Assert.IsFalse(result.Succeeded, "A session with an unexpected physical failure is not all-success.");
        Assert.AreSame(primary, result.Failure);
        Assert.IsTrue(result.HasDurableCommit);
        Assert.AreEqual(1, store.Calls);
        Assert.AreEqual(1, dialogs.Messages.Count);
        Assert.AreEqual(MessageBoxImage.Error, dialogs.Messages[0].Icon);
        Assert.IsTrue(reportAfterRelease);
    }

    /// <summary>cleanupだけの失敗はdurable成功を保って警告し、表示例外の有無で確定結果を失敗へ戻す誤りを検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MoveAsync_CleanupWarningAndReporterFailureKeepDurableSuccess(bool reporterThrows)
    {
        var receipt = new LibraryMutationSessionReceipt(
            [new LibraryMutationSessionTarget(@"C:\Songs\First", @"D:\Moved\First")],
            durableCommit: true,
            catalogChartPathChangeCount: 1,
            folderReferenceMoveCount: 1,
            cleanupFailure: new IOException("cleanup failed"));
        var store = new TerminalRecordingStore(receipt);
        FakeUiDialogService dialogs = AcceptedMessageDialogs();
        if (reporterThrows)
        {
            dialogs.OnMessage = () => throw new IOException("report failed");
        }

        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), dialogs, store);
        SelectedChartMutationResult result = await owner.MoveAsync(new SelectedChartMoveRequest(
            [CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.MoveInLibrary)], @"D:\Moved"));
        Assert.IsTrue(result.Succeeded);
        Assert.IsNull(result.Failure);
        Assert.AreSame(receipt, result.MutationReceipt);
        Assert.AreEqual(1, dialogs.Messages.Count);
        Assert.AreEqual(MessageBoxImage.Warning, dialogs.Messages[0].Icon);
        Assert.AreEqual(1, store.Calls);
    }

    /// <summary>正常なdurable移動は成功して終端ダイアログを増やさず、余分な通知を検出します。</summary>
    [TestMethod]
    public async Task MoveAsync_NormalTerminalReceiptIsSilent()
    {
        FakeUiDialogService dialogs = AcceptedMessageDialogs();
        var store = new TerminalRecordingStore(new LibraryMutationSessionReceipt(
            [new LibraryMutationSessionTarget(@"C:\Songs\First", @"D:\Moved\First")],
            durableCommit: true,
            catalogChartPathChangeCount: 1,
            folderReferenceMoveCount: 1));
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), dialogs, store);
        SelectedChartMutationResult result = await owner.MoveAsync(new SelectedChartMoveRequest(
            [CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.MoveInLibrary)], @"D:\Moved"));
        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(0, dialogs.Messages.Count);
    }

    /// <summary>移動確認の取消はstoreを呼ばず正常終端し、承認なしの移動を検出します。</summary>
    [TestMethod]
    public async Task MoveAsync_RejectedConfirmationDoesNotMutate()
    {
        var store = new RecordingStore();
        var dialogs = new FakeUiDialogService
        {
            ConfirmationResults = new Queue<UiDialogResult>([
                UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel)
            ])
        };
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), dialogs, store);
        ChartOperationTarget target = CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.MoveInLibrary);

        SelectedChartMutationResult result = await owner.MoveAsync(
            new SelectedChartMoveRequest([target], @"D:\Moved"));

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(string.Empty, store.MovedDirectory);
    }

    /// <summary>移動権限不在と宛先空欄は変更なしで終え、不完全な要求をstoreへ渡す誤りを検出します。</summary>
    [TestMethod]
    public async Task MoveAsync_WithoutEligibleTargetsOrDestinationDoesNotShowDialogOrMutate()
    {
        var store = new RecordingStore();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), new FakeUiDialogService(), store);
        ChartOperationTarget target = CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.None);
        ChartOperationTarget eligibleTarget = CreateTarget("beta.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.MoveInLibrary);

        SelectedChartMutationResult noTargetResult = await owner.MoveAsync(
            new SelectedChartMoveRequest([target], @"D:\Moved"));
        Assert.IsTrue(noTargetResult.Succeeded);
        SelectedChartMutationResult noDestinationResult = await owner.MoveAsync(
            new SelectedChartMoveRequest([eligibleTarget], string.Empty));

        Assert.IsTrue(noDestinationResult.Succeeded);
        Assert.AreEqual(string.Empty, store.MovedDirectory);
    }

    /// <summary>移動storeの例外ではpath更新を行わず抑制と活動を終端させ、失敗後の更新や変更境界の終端漏れを検出します。</summary>
    [TestMethod]
    public async Task MutationFailure_ReleasesSuppressionAndActivity()
    {
        var store = new RecordingStore { Failure = new IOException("mutation failed") };
        var presentation = new RecordingPresentation();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, AcceptedMessageDialogs(), store);
        ChartOperationTarget target = CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.MoveInLibrary);

        SelectedChartMutationResult result = await owner.MoveAsync(
            new SelectedChartMoveRequest([target], @"D:\Moved"));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, presentation.PathRefreshCalls);
        CollectionAssert.AreEqual(
            new[] { "activity-start", "playback-stop", "library-refresh-start", "library-refresh-end", "activity-end" },
            presentation.Events);
    }

    /// <summary>移動確認の表示失敗は変更せず失敗を返し、確認の代替で実行する誤りを検出します。</summary>
    [TestMethod]
    public async Task DialogFailure_DoesNotFallbackToMutation()
    {
        var store = new RecordingStore();
        var presentation = new RecordingPresentation();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, new FakeUiDialogService(), store);
        ChartOperationTarget target = CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.MoveInLibrary);

        SelectedChartMutationResult result = await owner.MoveAsync(
            new SelectedChartMoveRequest([target], @"D:\Moved"));

        Assert.IsFalse(result.Succeeded);
        Assert.IsNotNull(result.Failure);
        Assert.AreEqual(string.Empty, store.MovedDirectory);
    }

    /// <summary>
    /// 共通受付Lを外部が保持している間の選択譜面の明示操作（所有・保留削除、拡張子修正、移動）は、確認・準備・変更へ進まず、
    /// 受付使用中の警告を一度だけ表示して、失敗を持たない受付使用中の結果を返します。解放だけでは実行されず、次の明示要求は警告なしで一度実行されます。
    /// 一般の失敗通知への置換、確認の表示、副作用、Lの保持漏れ、解放後の自動再実行を検出します。
    /// </summary>
    [TestMethod]
    [DataRow("delete-library")]
    [DataRow("delete-pending")]
    [DataRow("rename")]
    [DataRow("move")]
    public async Task BusyAdmission_RejectsExplicitMutationWithOneWarningAndRunsNextRequestAfterRelease(string operation)
    {
        var events = new List<string>();
        var store = new RecordingStore(events);
        var presentation = new RecordingPresentation(events);
        var gate = new ChartFileOperationSynchronizer();
        var activity = new ChartMutationActivityOwner();
        int confirmations = 0;
        var dialogs = new FakeUiDialogService
        {
            DeleteConfirmationResult = AcceptedDeletion(wholeFolders: false),
            ConfirmationHandler = _ =>
            {
                confirmations++;
                return Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
            }
        };
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, dialogs, store, gate, activity);
        int progressChanges = 0;
        owner.DeletionProgress.ProgressChanged += () => progressChanges++;
        Assert.IsTrue(gate.TryEnter(out IDisposable held));
        using (held)
        {
            SelectedChartMutationResult rejected = await RunAsync();

            AssertBusyWarning(dialogs, rejected);
            Assert.AreEqual(0, confirmations + dialogs.DeleteConfirmations.Count, "使用中の要求では確認を表示しません。");
            Assert.AreEqual(0, progressChanges, "開始しない削除の進捗を出しません。");
            AssertNoSideEffects();
            Assert.IsFalse(gate.CanEnter, "拒否した要求がテストの保持するLを解放していません。");
        }

        Assert.IsTrue(gate.CanEnter);
        AssertNoSideEffects();
        dialogs.Messages.Clear();
        SelectedChartMutationResult next = await RunAsync();
        Assert.IsTrue(next.Succeeded, next.Failure?.ToString());
        Assert.IsFalse(next.Busy);
        Assert.AreEqual(0, dialogs.Messages.Count, "解放後の明示要求は警告なしで実行します。");
        Assert.AreEqual(1, operation switch
        {
            "delete-library" => store.LibraryDeleteCalls,
            "delete-pending" => store.PendingDeleteCalls,
            "rename" => store.RenameCallCount,
            _ => store.MovedDirectory.Length == 0 ? 0 : 1,
        });
        Assert.IsTrue(gate.CanEnter);

        void AssertNoSideEffects()
        {
            Assert.AreEqual(0, store.LibraryDeleteCalls);
            Assert.AreEqual(0, store.PendingDeleteCalls);
            Assert.AreEqual(0, store.RenameCallCount);
            Assert.AreEqual(string.Empty, store.MovedDirectory);
            Assert.AreEqual(0, store.PhysicalMutationStarts);
            Assert.IsFalse(activity.IsActive);
            CollectionAssert.AreEqual(Array.Empty<string>(), events, "活動・再生停止・更新抑制へ進みません。");
        }

        Task<SelectedChartMutationResult> RunAsync()
        {
            return operation switch
            {
                "delete-library" => owner.DeleteAsync(new SelectedChartDeleteRequest(
                    [LibraryTarget(ChartOperationCapabilities.RemoveFromLibrary)],
                    LibraryTarget(ChartOperationCapabilities.RemoveFromLibrary), MainViewOperationSection.Library, sendToRecycleBin: true)),
                "delete-pending" => owner.DeleteAsync(new SelectedChartDeleteRequest(
                    [PendingTarget()], PendingTarget(), MainViewOperationSection.InstallPending, sendToRecycleBin: true)),
                "rename" => owner.RenameInvalidExtensionsAsync(new SelectedInvalidExtensionRenameRequest(
                    [CreateTarget("alpha.bme", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.RenameInvalidExtension)],
                    isPendingSelected: false)),
                _ => owner.MoveAsync(new SelectedChartMoveRequest(
                    [LibraryTarget(ChartOperationCapabilities.MoveInLibrary)], @"D:\Moved")),
            };
        }
    }

    /// <summary>
    /// 確認後に対象別受付Pを取得できない削除・移動・拡張子修正は、活動・再生停止・変更へ進まず、LとPの解放後に受付使用中の警告を一度だけ表示します。
    /// 結果は失敗を持たない受付使用中で、一般の失敗通知・FS/DB報告への置換と、Lの解放漏れを検出します。
    /// </summary>
    [TestMethod]
    [DataRow("delete-library")]
    [DataRow("delete-pending")]
    [DataRow("rename")]
    [DataRow("move")]
    public async Task PhysicalAdmissionBusyAfterConfirmation_WarnsOnceAfterReleaseWithoutSideEffects(string operation)
    {
        var events = new List<string>();
        // 移動は準備済みの移動計画がある場合だけ対象別Pを取得するため、計画を一件持つstoreで同じ経路へ進めます。
        RecordingStore store = operation == "move"
            ? new PlannedMoveStore(events) { PhysicalMutationAdmitted = false }
            : new RecordingStore(events) { PhysicalMutationAdmitted = false };
        var presentation = new RecordingPresentation(events);
        var gate = new ChartFileOperationSynchronizer();
        var activity = new ChartMutationActivityOwner();
        int confirmations = 0;
        bool warnedAfterRelease = false;
        var dialogs = new FakeUiDialogService
        {
            DeleteConfirmationResult = AcceptedDeletion(wholeFolders: false),
            ConfirmationHandler = _ =>
            {
                confirmations++;
                return Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
            }
        };
        dialogs.OnMessage = () => warnedAfterRelease = gate.CanEnter && !activity.IsActive;
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, dialogs, store, gate, activity);
        int progressChanges = 0;
        owner.DeletionProgress.ProgressChanged += () => progressChanges++;

        SelectedChartMutationResult result = operation switch
        {
            "delete-library" => await owner.DeleteAsync(new SelectedChartDeleteRequest(
                [LibraryTarget(ChartOperationCapabilities.RemoveFromLibrary)],
                LibraryTarget(ChartOperationCapabilities.RemoveFromLibrary), MainViewOperationSection.Library, sendToRecycleBin: true)),
            "delete-pending" => await owner.DeleteAsync(new SelectedChartDeleteRequest(
                [PendingTarget()], PendingTarget(), MainViewOperationSection.InstallPending, sendToRecycleBin: true)),
            "rename" => await owner.RenameInvalidExtensionsAsync(new SelectedInvalidExtensionRenameRequest(
                [CreateTarget("alpha.bme", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.RenameInvalidExtension)],
                isPendingSelected: false)),
            _ => await owner.MoveAsync(new SelectedChartMoveRequest(
                [LibraryTarget(ChartOperationCapabilities.MoveInLibrary)], @"D:\Moved")),
        };

        AssertBusyWarning(dialogs, result);
        Assert.IsTrue(warnedAfterRelease, "警告はLとPの解放後に表示します。");
        Assert.AreEqual(operation.StartsWith("delete", StringComparison.Ordinal) ? 0 : 1, confirmations);
        Assert.AreEqual(1 - confirmations, dialogs.DeleteConfirmations.Count);
        Assert.AreEqual(0, progressChanges, "開始しない削除の進捗を出しません。");
        Assert.AreEqual(1, store.PhysicalMutationStarts);
        Assert.AreEqual(0, store.LibraryDeleteCalls);
        Assert.AreEqual(0, store.PendingDeleteCalls);
        Assert.AreEqual(0, store.RenameCallCount);
        Assert.AreEqual(string.Empty, store.MovedDirectory);
        CollectionAssert.AreEqual(Array.Empty<string>(), events, "活動・再生停止・更新抑制へ進みません。");
        Assert.IsTrue(gate.CanEnter);
    }

    /// <summary>
    /// 同じ所有者の移動が確認待ちでLを保持している間の削除要求も、外部保持と同じく確認なしで警告を一度だけ表示して受付使用中を返します。
    /// 先行の移動は取消されず、そのまま完了します。自分の実行中を黙って無視する誤りや、先行操作を巻き込む誤りを検出します。
    /// </summary>
    [TestMethod]
    public async Task BusyAdmission_HeldBySameOwnerRunRejectsSecondRequestWithOneWarning()
    {
        var events = new List<string>();
        var store = new RecordingStore(events);
        var presentation = new RecordingPresentation(events);
        var gate = new ChartFileOperationSynchronizer();
        var activity = new ChartMutationActivityOwner();
        var firstConfirmation = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new FakeUiDialogService { FirstConfirmation = firstConfirmation, ConfirmationReached = reached };
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, dialogs, store, gate, activity);
        Task<SelectedChartMutationResult> move = owner.MoveAsync(new SelectedChartMoveRequest(
            [LibraryTarget(ChartOperationCapabilities.MoveInLibrary)], @"D:\Moved"));
        try
        {
            Assert.AreSame(reached.Task, await Task.WhenAny(reached.Task, move));

            SelectedChartMutationResult rejected = await owner.DeleteAsync(new SelectedChartDeleteRequest(
                [LibraryTarget(ChartOperationCapabilities.RemoveFromLibrary)],
                LibraryTarget(ChartOperationCapabilities.RemoveFromLibrary), MainViewOperationSection.Library, sendToRecycleBin: true));

            AssertBusyWarning(dialogs, rejected);
            Assert.AreEqual(0, store.LibraryDeleteCalls);
            Assert.IsFalse(move.IsCompleted);
        }
        finally
        {
            firstConfirmation.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
        }

        SelectedChartMutationResult moved = await move;
        Assert.IsTrue(moved.Succeeded, moved.Failure?.ToString());
        Assert.AreEqual(@"D:\Moved", store.MovedDirectory);
        Assert.AreEqual(1, dialogs.Messages.Count, "先行操作の完了で警告を増やしません。");
        Assert.IsTrue(gate.CanEnter);
    }

    /// <summary>
    /// 終了要求で受付が閉じた後の明示操作は、警告も一般の失敗も表示せず、受付使用中とも成功とも区別した未受理を返します。終了中の不要な通知を検出します。
    /// </summary>
    [TestMethod]
    public async Task ClosedAdmission_RejectsWithoutWarningOrFailure()
    {
        var store = new RecordingStore();
        var gate = new ChartFileOperationSynchronizer();
        gate.CloseAdmission();
        FakeUiDialogService dialogs = AcceptedMessageDialogs();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(new RecordingPresentation(), dialogs, store, gate);

        SelectedChartMutationResult result = await owner.MoveAsync(new SelectedChartMoveRequest(
            [LibraryTarget(ChartOperationCapabilities.MoveInLibrary)], @"D:\Moved"));

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(result.Busy);
        Assert.IsNull(result.Failure);
        Assert.AreEqual(0, dialogs.Messages.Count);
        Assert.AreEqual(string.Empty, store.MovedDirectory);
    }

    /// <summary>所持区画では保留の行を、保留区画では所持の行を混ぜ、絞込みも観測できる削除要求を作ります。</summary>
    private static SelectedChartDeleteRequest CreateDeleteRequest(bool pending, bool sendToRecycleBin)
    {
        ChartOperationTarget library = LibraryTarget(ChartOperationCapabilities.RemoveFromLibrary);
        ChartOperationTarget pendingTarget = PendingTarget();
        return new SelectedChartDeleteRequest([library, pendingTarget], pending ? pendingTarget : library,
            pending ? MainViewOperationSection.InstallPending : MainViewOperationSection.Library, sendToRecycleBin);
    }

    /// <summary>移動計画を一件持たせ、所有者が停止前に対象別Pを取得する経路へ進ませる記録storeです。計画のパスは記録だけで実在の場所へ触れません。</summary>
    private sealed class PlannedMoveStore(List<string> events) : RecordingStore(events), ISelectedChartMutationStore
    {
        public ChartLibraryMoveRequest PrepareLibraryMove(BMSLibrary library, ChartLibraryMoveRequest request)
            => request.WithPreparedBatch(new FolderMoveBatch([new FolderAutoRenamePlan
            {
                SourceDirectory = @"C:\planned-move\Source",
                DestinationDirectory = @"D:\Moved\Source"
            }]));
    }

    private static ChartOperationTarget LibraryTarget(ChartOperationCapabilities capabilities) =>
        CreateTarget("library.bms", ChartOperationSourceScope.Library, false, capabilities);

    private static ChartOperationTarget PendingTarget() =>
        CreateTarget("pending.bms", ChartOperationSourceScope.PendingPackage, true, ChartOperationCapabilities.UpdateInstallDestination);

    private static void AssertBusyWarning(FakeUiDialogService dialogs, SelectedChartMutationResult result)
    {
        Assert.IsTrue(result.Busy);
        Assert.IsFalse(result.Succeeded);
        Assert.IsNull(result.Failure, "受付使用中は一般の失敗として通知しません。");
        UiMessageRequest warning = dialogs.Messages.Single();
        Assert.AreEqual(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy, warning.MessageBoxText);
        Assert.AreEqual(BeMusicSeeker.Properties.Resources.Warning, warning.Caption);
        Assert.AreEqual(MessageBoxImage.Exclamation, warning.Icon);
        Assert.AreEqual(MessageBoxButton.OK, warning.Button);
    }

    private sealed class TerminalRecordingStore(
        LibraryMutationSessionReceipt receipt,
        List<string>? events = null)
        : RecordingStore(events)
    {
        internal int Calls { get; private set; }

        internal int RenameTerminalCalls { get; private set; }

        internal IReadOnlyList<LibraryFileExtensionRenameBatch> RenameBatches { get; private set; } = [];

        public override LibraryMutationSessionReceipt RenameLibraryChartsWithReceipt(
            BMSLibrary library,
            IReadOnlyList<LibraryFileExtensionRenameBatch> batches,
            LibraryOperationNotices notices)
        {
            RenameTerminalCalls++;
            RenameBatches = batches;
            return receipt;
        }

        public override LibraryMutationSessionReceipt MoveLibraryChartsWithReceipt(BMSLibrary library, ChartLibraryMoveRequest request, LibraryOperationNotices notices)
        {
            Calls++;
            return receipt;
        }
    }

}
