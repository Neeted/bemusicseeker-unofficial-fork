using System.IO;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Components.DuplicateMaintenanceWorkflowOwnerTestSupport;
using static BeMusicSeeker.TestSupport.Components.OwnedChartCollectionTestSupport;
using Lists = BeMusicSeeker.TestSupport.Components.DuplicateMergeCandidateListTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Windows.Library")]
public sealed class DuplicateMaintenanceWorkflowOwnerTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>実在親folderのHash整理で登録子rootだけを削除し、cleanup中の親L保持と解放後の実保留通知を確認します。Pは取得しません。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void RunHashCleanupAsync_RootPendingPublicationWaitsForActualLibraryRelease()
    {
        WithTemporarySongDb(songDbPath => TestUiDispatcherHost.Invoke(() =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string parent = Directory.CreateDirectory(Path.Combine(root, "Parent")).FullName;
            string child = Directory.CreateDirectory(Path.Combine(parent, "Child")).FullName;
            Settings settings = TestBmsFactory.CreateRootSettings([parent, child]);
            settings.BMSInstallDir = parent;
            ChartFile keeper = CreateFile(new string('a', 32), Path.Combine(parent, "a.bms"));
            ChartFile duplicate = CreateFile(new string('a', 32), Path.Combine(child, "long-duplicate.bms"));
            foreach (ChartFile chart in new[] { keeper, duplicate }) { File.WriteAllText(chart.Path, "#TITLE Duplicate\n#BPM 120\n"); }
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new FileDbReportRecordingDialogs(),
                new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher), () => BmsLibraryOptionsSnapshot.CreateCurrent(settings), settings: settings)
            { BmsCharts = [keeper, duplicate], BmsonCharts = [] };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs([keeper, duplicate]);
            using var observation = RootPendingPublicationObservation.Seed(library, songDbPath, parent, Path.Combine(root, "Unrelated"));
            var dialogs = new FakeUiDialogService
            {
                ConfirmationHandler = request => Task.FromResult(UiDialogResult.FromMessageBoxResult(
                    request.Button == MessageBoxButton.YesNoCancel ? MessageBoxResult.Yes : MessageBoxResult.OK))
            };
            var activity = new ChartMutationActivityOwner();
            var owner = new DuplicateMaintenanceWorkflowOwner(() => library, library.OperationAdmission, activity,
                new RecordingPresentation([]), dialogs, () => true, Directory.Exists, _ => new ExplorerOpenResult(),
                _ => null, new BmsLibraryDuplicateMaintenanceStore());
            var cleanupReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var releaseCleanup = new ManualResetEventSlim();
            void HoldActualCleanup(object? sender, EventArgs args)
            {
                if (!activity.IsActive) { cleanupReached.TrySetResult(); releaseCleanup.Wait(); }
            }
            activity.ActivityChanged += HoldActualCleanup;
            Task<DuplicateMaintenanceMutationResult>? operation = null;
            try
            {
                operation = owner.RunHashCleanupAsync(new DuplicateGroup([keeper, duplicate], [parent, child]), parent);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(TestUiDispatcherHost.AwaitNotificationAsync(cleanupReached.Task, operation, "root-hash-cleanup"), "root-hash-cleanup");
                Assert.IsFalse(operation.IsCompleted);
                Assert.IsTrue(library.OperationAdmission.IsActive);
                Assert.AreEqual(0, observation.Count);
                releaseCleanup.Set();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "root-hash-terminal");
                DuplicateMaintenanceMutationResult result = operation.GetAwaiter().GetResult();
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                Assert.AreEqual(1, result.RemovedChartCount);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(TestUiDispatcherHost.AwaitNotificationAsync(observation.Received, operation, "root-hash-publication"), "root-hash-publication");
                observation.AssertPublishedAfterParentRelease();
                Assert.IsFalse(Directory.Exists(child));
                Assert.IsTrue(File.Exists(keeper.Path));
                CollectionAssert.AreEqual(new[] { parent }, new BmsRootRegistrationStore(settings, () => null).CaptureUserRoots().ToArray());
                Assert.AreEqual(keeper.Path, library.BmsCharts.Single().Path);
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.AreEqual(keeper.Path, db.Table<LR2SongDB.song>().Single().path);
            }
            finally
            {
                releaseCleanup.Set();
                try { if (operation != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "root-hash-recovery"); } }
                finally
                {
                    activity.ActivityChanged -= HoldActualCleanup;
                    library.RequestStop("root-hash-publication-test");
                }
            }
        }));
    }

    /// <summary>空の登録子を含む統合元の拒否を本番storeへ通し、停止後も実体とDBを保ち、終端後の通常統合を新規に受け付けます。</summary>
    /// <remarks>判断・物理処理・SQLiteは実装を使い、再生・確認・表示だけを既存portで記録します。</remarks>
    [TestMethod]
    public async Task RunFolderMergeAsync_RegisteredScopeRefusalReleasesAdmissionForNextMerge()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string source = Path.Combine(root, "Source");
            string empty = Path.Combine(source, "EmptyRegistered");
            string destination = Path.Combine(root, "Destination");
            string normal = Path.Combine(root, "Normal");
            ChartFile[] charts = [LibraryResourceIndexTestSupport.CreateChart(source, "same.bms"), LibraryResourceIndexTestSupport.CreateChart(destination, "same.bms"), LibraryResourceIndexTestSupport.CreateChart(normal, "same.bms"), LibraryResourceIndexTestSupport.CreateChart(normal, "unique.bms")];
            Directory.CreateDirectory(empty);
            File.WriteAllText(Path.Combine(source, "kept.wav"), "protected audio");
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new FileDbReportRecordingDialogs(),
                settings: TestBmsFactory.CreateRootSettings([root, empty]))
            { BmsCharts = charts };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(charts);
            var events = new List<string>();
            var presentation = new RecordingPresentation(events);
            var activity = new ChartMutationActivityOwner();
            var owner = new DuplicateMaintenanceWorkflowOwner(() => library, library.OperationAdmission, activity, presentation,
                AcceptedDialogs(), () => true, Directory.Exists, _ => new ExplorerOpenResult(), _ => DuplicateViewContext.ForGroup(@"C:\Songs\next"), new BmsLibraryDuplicateMaintenanceStore());
            owner.WorkflowChanged += presentation.OnWorkflowChanged;
            activity.ActivityChanged += presentation.OnActivityChanged;
            try
            {
                DuplicateMaintenanceMutationResult refused = await owner.RunFolderMergeAsync(source, destination, new DuplicateGroup(charts.ToList(), [source, destination]));
                Assert.IsFalse(refused.Succeeded);
                Assert.IsNotNull(refused.MutationReceipt);
                Assert.IsFalse(refused.MutationReceipt.MergeApplied);
                Assert.IsTrue(events.Contains("playback-stop"));
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(activity.IsActive);
                Assert.IsTrue(Directory.Exists(empty));
                Assert.AreEqual("protected audio", File.ReadAllText(Path.Combine(source, "kept.wav")));
                foreach (ChartFile chart in charts) { Assert.IsTrue(File.Exists(chart.Path)); }
                using (LR2SongDBExtended db = gateway.OpenSongDbReadOnly()) { Assert.AreEqual(charts.Length, db.Table<LR2SongDB.song>().Count()); }
                DuplicateMaintenanceMutationResult accepted = await owner.RunFolderMergeAsync(normal, destination, new DuplicateGroup(charts.ToList(), [normal, destination]));
                Assert.IsTrue(accepted.Succeeded, accepted.Failure?.ToString());
                Assert.IsFalse(Directory.Exists(normal));
                Assert.IsTrue(File.Exists(Path.Combine(destination, "unique.bms")));
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(activity.IsActive);
            }
            finally
            {
                owner.WorkflowChanged -= presentation.OnWorkflowChanged;
                activity.ActivityChanged -= presentation.OnActivityChanged;
                library.RequestShutdown("registered-merge-workflow");
            }
        });
    }

    /// <summary>
    /// 統合元の配下の列挙が実OSの失敗（共有違反・削除保留によるアクセス拒否）になるとき、リンクの有無を確認できないとして物理変更の前に拒否し、
    /// 案内を一件だけ受付の解放後に依頼する。ファイル・DB・所持・登録は変わらず、汎用の統合失敗の案内と変更セッションの報告は出ない。
    /// 失敗の列挙を成功へ読み替えて統合へ進む誤り、アクセス拒否だけを飛ばす誤り、拒否後に受付や活動を解放しない誤り、
    /// 拒否と汎用の失敗の案内を重ねる誤りを検出する。ロック解放後は同じ統合が成功する。
    /// </summary>
    /// <remarks>判断・物理処理・SQLiteは実装を使い、列挙の失敗はOSのハンドルで再現する。再現できなければ補助がケースを失敗にする。</remarks>
    [TestMethod]
    [DataRow("sharing-violation")]
    [DataRow("delete-pending")]
    public async Task RunFolderMergeAsync_UncheckableFolderIsRefusedWithOneNoticeAndNextMergeSucceeds(string shape)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            string blocked = Path.Combine(source, "Blocked");
            ChartFile[] charts = [LibraryResourceIndexTestSupport.CreateChart(source, "same.bms"), LibraryResourceIndexTestSupport.CreateChart(source, "unique.bms"), LibraryResourceIndexTestSupport.CreateChart(destination, "same.bms")];
            Directory.CreateDirectory(blocked);
            File.WriteAllText(Path.Combine(source, "kept.wav"), "source audio");
            File.WriteAllText(Path.Combine(destination, "existing.wav"), "destination audio");
            string[] files = [.. charts.Select(chart => chart.Path), Path.Combine(source, "kept.wav"), Path.Combine(destination, "existing.wav")];
            Dictionary<string, byte[]> originalBytes = files.ToDictionary(path => path, path => File.ReadAllBytes(path));
            var modelDialogs = new FileDbReportRecordingDialogs();
            Settings settings = TestBmsFactory.CreateRootSettings([root]);
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), modelDialogs, settings: settings)
            { BmsCharts = charts };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(charts);
            string[] registrations = [.. new BmsRootRegistrationStore(settings, () => library.FixtureLr2Owner).CaptureUserRoots()];
            string[] chartPaths = [.. charts.Select(chart => chart.Path)];
            ChartFileOperationSynchronizer gate = library.OperationAdmission;
            var probe = new OperationNoticeRequestProbe(() => false, () =>
            {
                if (!gate.TryEnter(out IDisposable lease)) { return false; }
                lease.Dispose();
                return true;
            })
            { HoldDisplay = false };
            var activity = new ChartMutationActivityOwner();
            var owner = new DuplicateMaintenanceWorkflowOwner(() => library, gate, activity, new RecordingPresentation([]), probe,
                () => false, Directory.Exists, _ => new ExplorerOpenResult(), _ => DuplicateViewContext.ForGroup(@"C:\Songs\next"), new BmsLibraryDuplicateMaintenanceStore());
            try
            {
                using (shape == "sharing-violation" ? DirectoryEnumerationBlocker.HoldSharingViolation(blocked) : DirectoryEnumerationBlocker.HoldDeletePending(blocked))
                {
                    DuplicateMaintenanceMutationResult refused = await owner.RunFolderMergeAsync(source, destination, new DuplicateGroup(charts.ToList(), [source, destination]));

                    Assert.IsFalse(refused.Succeeded);
                    Assert.IsNull(refused.Failure);
                    Assert.IsNotNull(refused.MutationReceipt);
                    Assert.IsFalse(refused.MutationReceipt.MergeApplied);
                    Assert.IsNull(refused.MutationReceipt.SessionReceipt.PrimaryFailure);
                    Assert.AreEqual(0, refused.MutationReceipt.SessionReceipt.ConfirmedChangeCount);
                    Assert.AreEqual(0, refused.MutationReceipt.SessionReceipt.ApplyCounts.CatalogApplyCount);
                    foreach (KeyValuePair<string, byte[]> item in originalBytes) { CollectionAssert.AreEqual(item.Value, File.ReadAllBytes(item.Key)); }
                    Assert.IsTrue(Directory.Exists(blocked));
                    CollectionAssert.AreEquivalent(chartPaths, library.BmsCharts.Select(chart => chart.Path).ToArray());
                    using (LR2SongDBExtended db = gateway.OpenSongDbReadOnly()) { CollectionAssert.AreEquivalent(chartPaths, db.Table<LR2SongDB.song>().Select(row => row.path).ToArray()); }
                    CollectionAssert.AreEqual(registrations, new BmsRootRegistrationStore(settings, () => library.FixtureLr2Owner).CaptureUserRoots().ToArray());
                    OperationNoticeRequestProbe.Request notice = probe.Requests.Single();
                    Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Warn_BmsFolderMergeLinkCheckFailed, blocked), notice.Message.MessageBoxText);
                    Assert.AreEqual(BeMusicSeeker.Properties.Resources.MessageBoxTitle_Warning, notice.Message.Caption);
                    Assert.IsTrue(notice.AdmissionsWereFree, "案内は受付の解放後に依頼する。");
                    Assert.AreEqual(0, modelDialogs.ModelMessages);
                    Assert.IsFalse(gate.IsActive);
                    Assert.IsFalse(activity.IsActive);
                }

                DuplicateMaintenanceMutationResult accepted = await owner.RunFolderMergeAsync(source, destination, new DuplicateGroup(charts.ToList(), [source, destination]));
                Assert.IsTrue(accepted.Succeeded, accepted.Failure?.ToString());
                Assert.IsTrue(accepted.MutationReceipt.MergeApplied);
                Assert.IsTrue(File.Exists(Path.Combine(destination, "unique.bms")));
                Assert.AreEqual("source audio", File.ReadAllText(Path.Combine(destination, "kept.wav")));
                Assert.AreEqual("destination audio", File.ReadAllText(Path.Combine(destination, "existing.wav")));
                Assert.AreEqual(1, probe.Requests.Count, "成功した統合は拒否の案内を重ねない。");
                Assert.IsFalse(gate.IsActive);
                Assert.IsFalse(activity.IsActive);
            }
            finally { library.RequestShutdown("uncheckable-merge-workflow"); }
        });
    }

    /// <summary>明示保守の必要な準備が失敗しても、統合とHash削除それぞれの先行確定・元失敗を結果へ残します。実ライブラリの接続で同じ存続権限と必要指定を確認し、準備終端まで親Lを保持して最後に回収します。</summary>
    [TestMethod]
    [DataRow("merge")]
    [DataRow("hash")]
    [DataRow("batch")]
    public async Task ExplicitMaintenance_RequiredPreparationFailurePreservesFactsAndReleasesAdmission(string operationKind)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            if (operationKind == "batch")
            {
                await AssertBatchOrganizeRequiredPreparationFailureAsync(songDbPath);
                return;
            }
            string root = Path.GetDirectoryName(songDbPath) ?? throw new AssertFailedException();
            ChartFile keeper = CreateChart(Path.Combine(root, "a.bms"), "same-hash");
            ChartFile duplicate = CreateChart(Path.Combine(root, "duplicate.bms"), "same-hash");
            File.WriteAllText(keeper.Path, "same content");
            File.WriteAllText(duplicate.Path, "same content");
            FakeUiDialogService dialogs = AcceptedDialogs();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new FileDbReportRecordingDialogs(),
                settings: TestBmsFactory.CreateRootSettings([root]))
            { BmsCharts = [keeper, duplicate] };
            var originalFailure = new IOException("required original finalization failure");
            var preparationFailure = new IOException("required duplicate preparation failure");
            var session = new LibraryMutationSessionReceipt([new LibraryMutationSessionTarget(duplicate.Path, keeper.Path)],
                durableCommit: true, finalizationFailure: originalFailure);
            var mergeReceipt = new DuplicateMergeMaintenanceReceipt(true, ResourceHealthIndexUpdateMode.DeferOnUpdates,
                MaintenanceWorkflowResultFacts.From(null), false, false, false, false, false, session);
            var removal = new LibraryChartRemovalOutcome([new(duplicate.Path, LibraryChartRemovalState.Confirmed)], true, true, originalFailure);
            var events = new List<string>();
            var store = new TerminalRecordingStore(events, mergeReceipt) { RemovalOutcome = removal };
            var activity = new ChartMutationActivityOwner();
            var presentation = new RecordingPresentation(events);
            var selection = DuplicateViewContext.ForGroup(Path.Combine(root, "next"));
            var owner = new DuplicateMaintenanceWorkflowOwner(() => library, library.OperationAdmission, activity, presentation,
                dialogs, () => false, _ => true, _ => new ExplorerOpenResult(), _ => selection, store);
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<BMSLibrary, LibraryFileMutationCapability, bool, Task> prepare = (source, capability, requireGroups) =>
            {
                Assert.AreSame(library, source);
                Assert.IsTrue(requireGroups, "明示保守は現在画面によらず成功後選択の準備を指定します。");
                using (source.OperationAdmission.Borrow(capability)) { }
                Assert.IsTrue(source.OperationAdmission.IsActive);
                reached.TrySetResult();
                return CompletePreparationAsync();
            };
            async Task CompletePreparationAsync()
            {
                await release.Task;
                throw preparationFailure;
            }
            library.ConnectDuplicateDataPreparation(prepare);
            Task<DuplicateMaintenanceMutationResult>? operation = null;
            try
            {
                var group = new DuplicateGroup([keeper, duplicate], [root, Path.Combine(root, "destination")]);
                operation = operationKind == "merge"
                    ? owner.RunFolderMergeAsync(root, Path.Combine(root, "destination"), group)
                    : owner.RunHashCleanupAsync(group, root);
                Assert.AreSame(reached.Task, await Task.WhenAny(reached.Task, operation));
                await reached.Task;
                Assert.IsFalse(operation.IsCompleted);
                Assert.IsTrue(library.OperationAdmission.IsActive);
                Assert.IsFalse(library.OperationAdmission.TryEnter(out IDisposable rejected));
                Assert.IsNull(rejected);
                release.TrySetResult();
                DuplicateMaintenanceMutationResult result = await operation;
                Assert.IsFalse(result.Succeeded);
                Assert.IsTrue(result.HasDurableCommit);
                Assert.IsTrue(result.HasDurableFinalizationFailure);
                Assert.AreSame(selection, result.SelectionContext);
                Assert.IsInstanceOfType(result.Failure, typeof(AggregateException));
                CollectionAssert.AreEquivalent(new Exception[] { originalFailure, preparationFailure },
                    ((AggregateException)result.Failure).Flatten().InnerExceptions.ToArray());
                if (operationKind == "merge")
                {
                    Assert.AreSame(mergeReceipt, result.MutationReceipt);
                    Assert.AreEqual(1, store.MergeWithReceiptCallCount);
                }
                else
                {
                    Assert.AreSame(removal, result.RemovalOutcome);
                    Assert.AreEqual(1, result.RemovedChartCount);
                    CollectionAssert.AreEqual(new[] { duplicate.Path }, store.Charts.Select(chart => chart.Path).ToArray());
                }
                Assert.IsFalse(activity.IsActive);
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable next));
                next.Dispose();
            }
            finally
            {
                release.TrySetResult();
                try { if (operation != null) { await operation; } }
                finally
                {
                    library.DisconnectDuplicateDataPreparation(prepare);
                    library.RequestShutdown("explicit-maintenance-required-preparation");
                }
            }
        });
    }

    /// <summary>
    /// 実モデルで確認前に固定した重複対象を使い、確認中のBusy拒否から実削除・片付け終端まで共通権限を保持して対象再計算や早期解放を検出する。
    /// </summary>
    /// <remarks>合成した祖先groupのprepared応答プロトコルを実store・小SQLiteへ接続する。通常UIのwhole-folder到達は保証せず、実解析のkeeper保持は別代表が担当する。</remarks>
    [TestMethod]
    public async Task RunHashCleanupAsync_RealPreparedTargetsKeepGateAndModelAdmission()
    {

        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string folder = Path.Combine(Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException(), "Pack");
            Directory.CreateDirectory(folder);
            string keeperPath = Path.Combine(folder, "a.bms");
            string duplicatePath = Path.Combine(folder, "long-name.bms");
            File.WriteAllText(keeperPath, "#PLAYER 1");
            File.WriteAllText(duplicatePath, "#PLAYER 1");
            string configPath = Path.Combine(Path.GetDirectoryName(songDbPath)!, "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(configPath);
            settings.OperationModeLR2DB = false; settings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([folder]);
            settings.BMSRootPath = folder; settings.BMSInstallDir = folder; settings.Save();
            byte[] registeredConfig = File.ReadAllBytes(configPath);
            string resource = Path.Combine(folder, "user.wav"); File.WriteAllText(resource, "keep resource");
            var filesystem = new TestFileMutationService();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, filesystem,
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => BmsLibraryOptionsSnapshot.CreateCurrent(settings), settings: settings)
            { BmsCharts = [CreateFile(new string('a', 32), keeperPath), CreateFile(new string('a', 32), duplicatePath)], BmsonCharts = [] };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs(library.BmsCharts);
            ChartFile[] selected = library.BmsCharts.ToArray();
            var group = new DuplicateGroup([.. selected], [folder]);
            var confirmation = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int confirmationCount = 0;
            var dialogs = new FakeUiDialogService
            {
                ConfirmationHandler = _ =>
                {
                    confirmationCount++;
                    reached.TrySetResult(true);
                    return confirmation.Task;
                }
            };
            ChartFileOperationSynchronizer gate = library.OperationAdmission;
            var activity = new ChartMutationActivityOwner();
            var events = new List<string>();
            var presentation = new RecordingPresentation(events);
            var owner = new DuplicateMaintenanceWorkflowOwner(() => library, gate, activity, presentation, dialogs,
                () => true, Directory.Exists, _ => new ExplorerOpenResult(), _ => DuplicateViewContext.ForGroup(@"C:\Songs\next"), new BmsLibraryDuplicateMaintenanceStore());
            owner.WorkflowChanged += presentation.OnWorkflowChanged;
            activity.ActivityChanged += presentation.OnActivityChanged;
            var cleanupReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var releaseCleanup = new ManualResetEventSlim();
            activity.ActivityChanged += HoldActualCleanup;
            void HoldActualCleanup(object? sender, EventArgs args)
            {
                if (!activity.IsActive)
                {
                    cleanupReached.TrySetResult();
                    releaseCleanup.Wait();
                }
            }
            Task<DuplicateMaintenanceMutationResult>? operation = null;
            try
            {
                operation = owner.RunHashCleanupAsync(group, folder);
                Task arrived = await Task.WhenAny(reached.Task, operation);
                Assert.AreSame(reached.Task, arrived, "確認到達前にTaskが終端しました。");
                await reached.Task;
                Assert.IsTrue(gate.IsActive);
                Assert.IsFalse(gate.TryEnter(out IDisposable concurrent));
                concurrent?.Dispose();
                DuplicateMaintenanceMutationResult rejected = await owner.RunHashCleanupAsync(group, folder);
                Assert.IsFalse(rejected.Succeeded);
                Assert.AreEqual(0, rejected.RemovedChartCount);
                Assert.AreEqual(0, filesystem.FileDeleteCalls);
                using (LibraryFileMutationLease rejectedModel = library.Lr2Synchronization.TryBeginMutation("prepared_cleanup_model_guard"))
                { Assert.IsNull(rejectedModel, "確認中の別モデル変更も副作用前Busyです。"); }
                Assert.AreEqual(1, confirmationCount);
                Assert.AreEqual(0, events.Count, "拒否要求は追加確認や再生停止を始めません。");
                confirmation.SetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
                await Task.WhenAny(cleanupReached.Task, operation);
                if (!cleanupReached.Task.IsCompleted) { await operation; Assert.Fail("実削除後のcleanupへ到達しませんでした。"); }
                Assert.IsFalse(operation.IsCompleted);
                Assert.IsTrue(gate.IsActive, "実store返却後もscope回収の終端まで受付を保持します。");
                Assert.IsFalse(gate.TryEnter(out IDisposable duringCleanup));
                duringCleanup?.Dispose();
                using (LibraryFileMutationLease cleanupProbe = library.Lr2Synchronization.TryBeginMutation("prepared_cleanup_terminal_guard"))
                { Assert.IsNull(cleanupProbe); }
                Assert.AreEqual(1, filesystem.FileDeleteCalls);
                Assert.IsTrue(Directory.Exists(folder));
                Assert.AreEqual("keep resource", File.ReadAllText(resource));
                CollectionAssert.AreEqual(registeredConfig, File.ReadAllBytes(configPath));
                CollectionAssert.AreEqual(new[] { folder }, new BmsRootRegistrationStore(settings, () => null).CaptureUserRoots().ToArray());
                Assert.AreEqual(0, filesystem.DirectoryDeleteCalls);
                Assert.AreEqual(0, filesystem.FileMoveCalls);
                Assert.IsTrue(File.Exists(keeperPath));
                Assert.IsFalse(File.Exists(duplicatePath));
                Assert.AreEqual(keeperPath, library.BmsCharts.Single().Path);
                using (LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                { Assert.AreEqual(keeperPath, readback.Table<LR2SongDB.song>().Single().path); }
                releaseCleanup.Set();
                DuplicateMaintenanceMutationResult result = await operation;
                Assert.IsTrue(result.Succeeded);
                Assert.IsNull(result.Failure);
                Assert.AreEqual(1, result.RemovedChartCount);
                Assert.IsNotNull(result.RemovalOutcome);
                Assert.AreEqual(1, result.RemovalOutcome.ConfirmedChartCount);
                Assert.IsFalse(gate.IsActive);
                Assert.IsFalse(activity.IsActive);
                Assert.AreEqual(1, confirmationCount, "拒否した要求は終端後にも再実行しません。");
                Assert.AreEqual(1, filesystem.FileDeleteCalls);
                Assert.IsTrue(Directory.Exists(folder));
                Assert.AreEqual("keep resource", File.ReadAllText(resource));
                CollectionAssert.AreEqual(registeredConfig, File.ReadAllBytes(configPath));
                CollectionAssert.AreEqual(new[] { folder }, new BmsRootRegistrationStore(settings, () => null).CaptureUserRoots().ToArray());
                Assert.IsTrue(gate.TryEnter(out IDisposable probe));
                probe.Dispose();
                using LibraryFileMutationLease next = library.Lr2Synchronization.TryBeginMutation("prepared_cleanup_released");
                Assert.IsNotNull(next);
            }
            finally
            {
                releaseCleanup.Set();
                confirmation.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
                try { if (operation != null) { await operation; } }
                finally
                {
                    owner.WorkflowChanged -= presentation.OnWorkflowChanged;
                    activity.ActivityChanged -= presentation.OnActivityChanged;
                    activity.ActivityChanged -= HoldActualCleanup;
                    library.RequestShutdown("prepared-duplicate-test");
                }
            }
        });
    }

    /// <summary>
    /// 固定した全フォルダ候補のYes・No・未選択閉鎖を変更前に判断し、承認範囲だけ実削除して所持行を保存し、判断中の受付解放や未承認資源の削除を検出する。
    /// </summary>
    /// <remarks>合成した祖先groupのprepared応答プロトコルを実store・小SQLiteへ接続する。通常UIのwhole-folder到達は保証せず、実解析のkeeper保持は別代表が担当する。</remarks>
    // 0は件数確認なし・フォルダYes、1は件数確認あり・フォルダNo、2は件数確認あり・未選択閉鎖。
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task RunHashCleanupAsync_WholeFolderDecisionUsesPreparedRealStore(int decision)
    {

        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string keeperFolder = Path.Combine(root, "Keep");
            string deletionFolder = Path.Combine(root, "Delete");
            Directory.CreateDirectory(keeperFolder);
            Directory.CreateDirectory(deletionFolder);
            string keeperPath = Path.Combine(keeperFolder, "a.bms");
            string deletionPath = Path.Combine(deletionFolder, "long-name.bms");
            string resourcePath = Path.Combine(deletionFolder, "user.wav");
            File.WriteAllText(keeperPath, "#PLAYER 1");
            File.WriteAllText(deletionPath, "#PLAYER 1");
            File.WriteAllText(resourcePath, "user resource");
            DateTime fixedDate = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(keeperPath, fixedDate);
            File.SetLastWriteTimeUtc(deletionPath, fixedDate);
            var filesystem = new TestFileMutationService();
            var modelDialogs = new FileDbReportRecordingDialogs();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, filesystem, modelDialogs,
                new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [CreateFile(new string('a', 32), keeperPath), CreateFile(new string('a', 32), deletionPath)], BmsonCharts = [] };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs(library.BmsCharts);
            var group = new DuplicateGroup([.. library.BmsCharts], [root]);
            var store = new DelegatingPreparedStore();
            ChartFileOperationSynchronizer gate = library.OperationAdmission;
            var activity = new ChartMutationActivityOwner();
            var events = new List<string>();
            var presentation = new RecordingPresentation(events);
            var reached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var confirmation = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            int countPrompts = 0;
            int folderPrompts = 0;
            var dialogs = new FakeUiDialogService
            {
                ConfirmationHandler = request =>
                {
                    if (request.Button == MessageBoxButton.OKCancel)
                    {
                        countPrompts++;
                        return Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
                    }
                    folderPrompts++;
                    Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Confirm_DeleteFolderWithNoBms, deletionFolder), request.MessageBoxText);
                    Assert.AreEqual(BeMusicSeeker.Properties.Resources.MessageBoxTitle_Confirm, request.Caption);
                    Assert.AreEqual(MessageBoxButton.YesNoCancel, request.Button);
                    Assert.AreEqual(MessageBoxImage.Question, request.Icon);
                    Assert.AreEqual(MessageBoxResult.Yes, request.DefaultResult);
                    Assert.IsFalse(gate.TryEnter(out IDisposable concurrent));
                    concurrent?.Dispose();
                    Assert.IsFalse(activity.IsActive);
                    Assert.AreEqual(0, events.Count);
                    Assert.AreEqual(0, store.ExecuteCount);
                    using LibraryFileMutationLease modelProbe = library.Lr2Synchronization.TryBeginMutation("folder_confirmation_probe");
                    Assert.IsNull(modelProbe, "フォルダ確認中も未受理のモデル変更はBusyです。");
                    reached.TrySetResult(true);
                    return confirmation.Task;
                }
            };
            var owner = new DuplicateMaintenanceWorkflowOwner(() => library, gate, activity, presentation, dialogs,
                () => decision != 0, Directory.Exists, _ => new ExplorerOpenResult(), _ => DuplicateViewContext.ForGroup(@"C:\Songs\next"), store);
            owner.WorkflowChanged += presentation.OnWorkflowChanged;
            activity.ActivityChanged += presentation.OnActivityChanged;
            Task<DuplicateMaintenanceMutationResult>? operation = null;
            try
            {
                operation = owner.RunHashCleanupAsync(group, root);
                Task arrived = await Task.WhenAny(reached.Task, operation);
                Assert.AreSame(reached.Task, arrived, "フォルダ確認前にTaskが終端しました。");
                await reached.Task;
                Assert.IsNotNull(store.Prepared);
                CollectionAssert.AreEqual(new[] { deletionFolder }, store.Prepared.WholeFolderCandidatePaths.ToArray());
                UiDialogResult answer = decision switch
                {
                    1 => UiDialogResult.FromMessageBoxResult(MessageBoxResult.No),
                    2 => UiDialogResult.ClosedByUser(MessageBoxResult.Yes),
                    _ => UiDialogResult.FromMessageBoxResult(MessageBoxResult.Yes)
                };
                confirmation.SetResult(answer);
                DuplicateMaintenanceMutationResult result = await operation;
                Assert.AreEqual(decision == 0 ? 0 : 1, countPrompts);
                Assert.AreEqual(1, folderPrompts);
                Assert.AreEqual(1, store.PrepareCount);
                Assert.AreEqual(decision == 2 ? 0 : 1, store.ExecuteCount);
                if (decision != 2)
                {
                    Assert.IsNotNull(store.ApprovedPaths);
                    CollectionAssert.AreEqual(decision == 0 ? new[] { deletionFolder } : [], store.ApprovedPaths.ToArray());
                }
                Assert.AreEqual(0, modelDialogs.ModelMessages);
                Assert.IsFalse(gate.IsActive);
                Assert.IsFalse(activity.IsActive);
                Assert.IsTrue(File.Exists(keeperPath));
                Assert.IsTrue(Directory.Exists(keeperFolder));
                using LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.AreEqual(decision != 2, result.Succeeded);
                Assert.IsNull(result.Failure);
                Assert.AreEqual(decision == 2 ? 0 : 1, result.RemovedChartCount);
                Assert.AreEqual(decision == 2, File.Exists(deletionPath));
                Assert.AreEqual(decision != 0, File.Exists(resourcePath));
                Assert.AreEqual(decision != 0, Directory.Exists(deletionFolder));
                CollectionAssert.AreEquivalent(decision == 2 ? new[] { keeperPath, deletionPath } : [keeperPath],
                    readback.Table<LR2SongDB.song>().Select(row => row.path).ToArray());
                if (decision == 2) { Assert.AreEqual(0, events.Count); }
            }
            finally
            {
                confirmation.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.No));
                try { if (operation != null) { await operation; } }
                finally
                {
                    owner.WorkflowChanged -= presentation.OnWorkflowChanged;
                    activity.ActivityChanged -= presentation.OnActivityChanged;
                    library.RequestShutdown("duplicate-folder-confirmation-test");
                }
            }
        });
    }

    /// <summary>
    /// Hash整理が未収束で拒否されたとき、拒否の理由の案内は論理Lの解放後に、UIの文脈の外から、操作のTaskの完了より前に所有者の窓口へ一件だけ依頼される。
    /// 表示の完了を保留しても操作は完了し、窓口の失敗（失敗のTask・同期の例外）は操作の結果を変えず、モデルの窓口へは届かない。
    /// 解放後の同期の表示、UIの文脈での依頼、表示の完了待ち、表示の失敗の伝播を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("requested")]
    [DataRow("display-faulted")]
    [DataRow("display-throws")]
    [DataRow("shutdown")]
    public async Task RunHashCleanupAsync_ConvergenceWarningIsRequestedOnceAfterAdmissionReleaseOffUi(string shape)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string keeperFolder = Path.Combine(root, "Keep");
            string deletionFolder = Path.Combine(root, "Delete");
            Directory.CreateDirectory(keeperFolder);
            Directory.CreateDirectory(deletionFolder);
            string keeperPath = Path.Combine(keeperFolder, "a.bms");
            string deletionPath = Path.Combine(deletionFolder, "long-name.bms");
            File.WriteAllText(keeperPath, "#PLAYER 1");
            File.WriteAllText(deletionPath, "#PLAYER 1");
            DateTime fixedDate = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(keeperPath, fixedDate);
            File.SetLastWriteTimeUtc(deletionPath, fixedDate);
            var modelDialogs = new FileDbReportRecordingDialogs();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), modelDialogs,
                new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [CreateFile(new string('a', 32), keeperPath), CreateFile(new string('a', 32), deletionPath)], BmsonCharts = [] };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs(library.BmsCharts);
            library.ResetCatalogPathConvergence(CatalogPathConvergenceBlockReason.StartupFileScanDisabled);
            var group = new DuplicateGroup([.. library.BmsCharts], [root]);
            ChartFileOperationSynchronizer gate = library.OperationAdmission;
            var probe = new OperationNoticeRequestProbe(() => TestUiDispatcherHost.Dispatcher.CheckAccess(), () =>
            {
                if (!gate.TryEnter(out IDisposable lease)) { return false; }
                lease.Dispose();
                return true;
            })
            {
                Behavior = shape switch
                {
                    "display-faulted" => _ => Task.FromException<UiDialogResult>(new InvalidOperationException("display failed")),
                    "display-throws" => _ => throw new InvalidOperationException("display failed"),
                    _ => null
                }
            };
            var activity = new ChartMutationActivityOwner();
            var presentation = new RecordingPresentation([]);
            // shutdown: 操作の中で案内を加えた後に終了を要求する（実モデルに決定的な差し込み点がないため、storeの偽物で再現する）。
            IDuplicateMaintenanceStore store = shape == "shutdown"
                ? new ShutdownAfterNoticeStore(new BmsLibraryDuplicateMaintenanceStore(), library)
                : new BmsLibraryDuplicateMaintenanceStore();
            var owner = new DuplicateMaintenanceWorkflowOwner(() => library, gate, activity, presentation, probe,
                () => false, Directory.Exists, _ => new ExplorerOpenResult(), _ => DuplicateViewContext.ForGroup(@"C:\Songs\next"), store);
            owner.WorkflowChanged += presentation.OnWorkflowChanged;
            activity.ActivityChanged += presentation.OnActivityChanged;
            Task<DuplicateMaintenanceMutationResult>? operation = null;
            try
            {
                operation = owner.RunHashCleanupAsync(group, root);
                try { await ConcurrencyProbe.AssertCompletesWhileHeldAsync(operation, "duplicate-cleanup-notice-display-held"); }
                finally { probe.ReleaseAll(); }
                await operation;
                if (shape == "shutdown")
                {
                    Assert.AreEqual(0, probe.Requests.Count, "終了の要求の後は表示を依頼しない。");
                    return;
                }

                string warning = BeMusicSeeker.Properties.Resources.Warn_CatalogFileMutationRequiresStartupScan;
                Assert.AreEqual(1, probe.CountContaining(warning), "未収束の警告を一件だけ依頼する。");
                OperationNoticeRequestProbe.Request notice = probe.Requests.Single(request => request.Message.MessageBoxText.Contains(warning, StringComparison.Ordinal));
                Assert.IsFalse(notice.OnUiContext, "UIの文脈では依頼しない。");
                Assert.IsTrue(notice.AdmissionsWereFree, "依頼の時点で論理Lは解放済み。");
                Assert.AreEqual(0, modelDialogs.ModelMessages, "モデルの窓口へ届けない。");
                Assert.IsTrue(File.Exists(deletionPath), "拒否した整理は物理変更を行わない。");
                Assert.IsFalse(gate.IsActive);
            }
            finally
            {
                probe.ReleaseAll();
                try { if (operation != null) { await operation; } }
                finally
                {
                    owner.WorkflowChanged -= presentation.OnWorkflowChanged;
                    activity.ActivityChanged -= presentation.OnActivityChanged;
                    library.RequestShutdown("duplicate-cleanup-notice-test");
                }
            }
        });
    }

    /// <summary>削除の実行で案内を収集先へ加えた後に終了を要求し、確定事実は返さない（拒否と同じ形の）storeです。他の操作は内側のstoreへ委譲します。</summary>
    private sealed class ShutdownAfterNoticeStore(IDuplicateMaintenanceStore inner, BMSLibrary library) : IDuplicateMaintenanceStore
    {
        public IDuplicateMaintenanceStore ForAcceptedOperation(LibraryFileMutationCapability capability)
            => new ShutdownAfterNoticeStore(inner.ForAcceptedOperation(capability), library);

        public bool TryBeginPhysicalMutation(BMSLibrary target, IEnumerable<string> paths, bool recursive, out LibraryFileMutationLease? lease)
            => inner.TryBeginPhysicalMutation(target, paths, recursive, out lease);

        public DuplicateMergeMaintenanceReceipt MergeFolderWithReceipt(BMSLibrary target, string sourceDirectory, string destinationDirectory, long operationId, LibraryOperationNotices notices)
            => inner.MergeFolderWithReceipt(target, sourceDirectory, destinationDirectory, operationId, notices);

        public DuplicateBatchOrganizeResult OrganizeDuplicateGroups(BMSLibrary target, DuplicateBatchOrganizeRequest request, long operationId, LibraryOperationNotices notices, Action<DuplicateBatchOrganizeProgress>? progress, CancellationToken cancellationToken)
            => inner.OrganizeDuplicateGroups(target, request, operationId, notices, progress, cancellationToken);

        public LibraryChartRemovalPreflight PrepareChartRemoval(BMSLibrary target, IReadOnlyList<ChartFile> charts)
            => inner.PrepareChartRemoval(target, charts);

        public LibraryChartRemovalOutcome RemoveCharts(BMSLibrary target, LibraryChartRemovalPreflight prepared, IReadOnlyList<string> approvedWholeFolderPaths, LibraryOperationNotices notices, out Action? publication)
        {
            publication = null;
            notices.Add(new BMSLibrary.OperationDialogMessage("shutdown notice", "caption", UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK));
            library.RequestShutdown("duplicate-cleanup-shutdown-test");
            return null!;
        }
    }

    /// <summary>preparedと承認列を観測しつつ、処理結果は本番storeへ委譲します。</summary>
    private sealed class DelegatingPreparedStore : IDuplicateMaintenanceStore
    {
        private readonly IDuplicateMaintenanceStore inner;
        private readonly DelegatingPreparedStore observations;

        internal DelegatingPreparedStore()
        { inner = new BmsLibraryDuplicateMaintenanceStore(); observations = this; }

        private DelegatingPreparedStore(DelegatingPreparedStore observations, IDuplicateMaintenanceStore inner)
        { this.observations = observations; this.inner = inner; }

        internal LibraryChartRemovalPreflight? Prepared { get; private set; }
        internal IReadOnlyList<string>? ApprovedPaths { get; private set; }
        internal int PrepareCount { get; private set; }
        internal int ExecuteCount { get; private set; }

        /// <summary>生存権限を内側の実storeへ転送し、観測だけを元wrapperへ集約します。</summary>
        public IDuplicateMaintenanceStore ForAcceptedOperation(LibraryFileMutationCapability capability)
            => new DelegatingPreparedStore(observations, inner.ForAcceptedOperation(capability));

        public DuplicateBatchOrganizeResult OrganizeDuplicateGroups(BMSLibrary library, DuplicateBatchOrganizeRequest request, long operationId, LibraryOperationNotices notices, Action<DuplicateBatchOrganizeProgress>? progress, CancellationToken cancellationToken)
            => inner.OrganizeDuplicateGroups(library, request, operationId, notices, progress, cancellationToken);

        public LibraryChartRemovalPreflight PrepareChartRemoval(BMSLibrary library, IReadOnlyList<ChartFile> charts)
        {
            observations.PrepareCount++;
            return observations.Prepared = inner.PrepareChartRemoval(library, charts);
        }
        public LibraryChartRemovalOutcome RemoveCharts(BMSLibrary library, LibraryChartRemovalPreflight prepared, IReadOnlyList<string> approvedWholeFolderPaths, LibraryOperationNotices notices, out Action? publication)
        {
            publication = null;
            observations.ExecuteCount++;
            Assert.AreSame(observations.Prepared, prepared);
            observations.ApprovedPaths = approvedWholeFolderPaths;
            return inner.RemoveCharts(library, prepared, approvedWholeFolderPaths, notices, out publication);
        }
        public DuplicateMergeMaintenanceReceipt MergeFolderWithReceipt(BMSLibrary library, string sourceDirectory, string destinationDirectory, long operationId, LibraryOperationNotices notices)
            => inner.MergeFolderWithReceipt(library, sourceDirectory, destinationDirectory, operationId, notices);
    }

    /// <summary>
    /// 一括整理でも、必要な準備が失敗したときに、モデルが先に確定した受取りの失敗と準備の失敗を一つの失敗へ合成し、準備の終端まで受付を保持して最後に解放する。
    /// 失敗は報告を一回、その後に結果を一回出す。合成した失敗は結果へ残す。
    /// </summary>
    private async Task AssertBatchOrganizeRequiredPreparationFailureAsync(string songDbPath)
    {
        var originalFailure = new IOException("required original finalization failure");
        var preparationFailure = new IOException("required duplicate preparation failure");
        var session = new LibraryMutationSessionReceipt([new LibraryMutationSessionTarget(@"C:\S\source", @"C:\S\keep")],
            durableCommit: true, finalizationFailure: originalFailure);
        using var rig = new BatchRig(databaseScope, songDbPath, new CompletingBatchStore([]) { Session = session });
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<BMSLibrary, LibraryFileMutationCapability, bool, Task> prepare = (source, capability, requireGroups) =>
        {
            Assert.AreSame(rig.Library, source);
            Assert.IsTrue(requireGroups, "明示保守は現在画面によらず成功後選択の準備を指定します。");
            using (source.OperationAdmission.Borrow(capability)) { }
            reached.TrySetResult();
            return CompletePreparationAsync();
        };
        async Task CompletePreparationAsync()
        {
            await release.Task;
            throw preparationFailure;
        }
        rig.Library.ConnectDuplicateDataPreparation(prepare);
        Task<DuplicateBatchOrganizeRunResult>? operation = null;
        try
        {
            operation = rig.Owner.OrganizeSelectedGroupsAsync();
            Assert.AreSame(reached.Task, await Task.WhenAny(reached.Task, operation).WaitAsync(BatchDeadline));
            Assert.IsFalse(operation.IsCompleted);
            Assert.IsTrue(rig.Library.OperationAdmission.IsActive);
            Assert.IsFalse(rig.Library.OperationAdmission.TryEnter(out IDisposable? rejected));
            Assert.IsNull(rejected);
            Assert.AreEqual(0, rig.Dialogs.Messages.Count, "準備の完了前は、報告も結果も出しません。");
            release.TrySetResult();

            DuplicateBatchOrganizeRunResult run = await operation.WaitAsync(BatchDeadline);

            Assert.AreEqual(DuplicateBatchOrganizeRunStatus.Completed, run.Status);
            Assert.IsInstanceOfType(run.Failure, typeof(AggregateException));
            CollectionAssert.AreEquivalent(new Exception[] { originalFailure, preparationFailure },
                ((AggregateException)run.Failure!).Flatten().InnerExceptions.ToArray());
            UiMessageRequest[] messages = [.. rig.Dialogs.Messages];
            Assert.AreEqual(2, messages.Length, "報告を一回、その後に結果を一回出します。");
            Assert.AreEqual(Resources.FileDbMutationReport_Title, messages[0].Caption);
            Assert.AreEqual(Resources.Duplicate_batch_organize_title, messages[1].Caption);
            Assert.IsFalse(rig.Activity.IsActive);
            Assert.IsFalse(rig.Library.OperationAdmission.IsActive);
            Assert.IsTrue(rig.Library.OperationAdmission.TryEnter(out IDisposable? next));
            next.Dispose();
        }
        finally
        {
            release.TrySetResult();
            try { if (operation != null) { await operation; } }
            finally { rig.Library.DisconnectDuplicateDataPreparation(prepare); }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // 統合候補一覧からの一括整理（OrganizeSelectedGroupsAsync）の、実際の受付・SQLiteを使う保証。
    // 判断の分岐は Core の同名クラスが担い、ここでは、実受付の保持と解放の順序、書込みロック、UIの文脈との関係だけを確かめる。
    // ---------------------------------------------------------------------------------------------------------------

    private static readonly TimeSpan BatchDeadline = TimeSpan.FromSeconds(30);

    /// <summary>全グループを完了として返す保存窓口の代替です。受取りを差し替えられます。</summary>
    private sealed class CompletingBatchStore(List<string> events) : RecordingStore(events)
    {
        internal LibraryMutationSessionReceipt Session { get; init; } = new([new LibraryMutationSessionTarget(@"C:\S\source", @"C:\S\keep")], durableCommit: true);

        internal int Calls;

        internal List<int> ThreadIds { get; } = [];

        internal Action<Action<DuplicateBatchOrganizeProgress>?>? DuringModel { get; set; }

        public override DuplicateBatchOrganizeResult OrganizeDuplicateGroups(
            BMSLibrary library, DuplicateBatchOrganizeRequest request, long operationId,
            LibraryOperationNotices notices, Action<DuplicateBatchOrganizeProgress>? progress, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            lock (ThreadIds) { ThreadIds.Add(Environment.CurrentManagedThreadId); }
            AddEvent("store-organize");
            DuringModel?.Invoke(progress);
            return new DuplicateBatchOrganizeResult(
                new DuplicateMergeMaintenanceReceipt(true, ResourceHealthIndexUpdateMode.DeferOnUpdates, MaintenanceWorkflowResultFacts.From(null),
                    false, false, false, false, false, Session),
                request.Groups.Select(group => new DuplicateBatchOrganizeGroupResult(
                    group.KeepDirectory, group.IsSingleFolder, DuplicateBatchOrganizeGroupStatus.Completed,
                    DuplicateBatchOrganizeSkipReason.None, null, group.SourceDirectories, [], 0, 0)),
                canceled: false, admitted: true);
        }
    }

    /// <summary>実ライブラリ（受付・SQLite）と、選択済みの一グループを持つ一覧の管理主体から、一括整理の入口を組んだ検証用の一式です。</summary>
    private sealed class BatchRig : IDisposable
    {
        private readonly SingleThreadSynchronizationContext ui = new();

        internal BatchRig(ApplicationDatabaseScope databaseScope, string songDbPath, CompletingBatchStore? store = null)
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string keep = Path.Combine(root, "keep"), source = Path.Combine(root, "source");
            ChartFile first = CreateChart(Path.Combine(keep, "a.bms"), "same-hash");
            ChartFile second = CreateChart(Path.Combine(source, "b.bms"), "same-hash");
            Library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new FileDbReportRecordingDialogs(),
                settings: TestBmsFactory.CreateRootSettings([root]))
            { BmsCharts = [first, second] };
            Store = store ?? new CompletingBatchStore(Events);
            Dialogs = new FakeUiDialogService { ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK), Events = Events };
            Dialogs.Progress.ReceiverContext = ui;
            Presentation = new RecordingPresentation(Events);
            List = new DuplicateMergeCandidateListOwner(_ => false, _ => { }, () => default);
            Group = new DuplicateGroup([first, second], [keep, source]);
            Lists.Adopt(List, Library, [Group]);
            List.SelectVisible();
            Owner = new DuplicateMaintenanceWorkflowOwner(() => Library, Library.OperationAdmission, Activity, Presentation, Dialogs, () => false,
                _ => true, _ => new ExplorerOpenResult(), _ => null, Store, candidateList: List);
            Owner.WorkflowChanged += Presentation.OnWorkflowChanged;
            Activity.ActivityChanged += Presentation.OnActivityChanged;
        }

        internal TestBmsLibrary Library { get; }

        internal List<string> Events { get; } = [];

        internal CompletingBatchStore Store { get; }

        internal FakeUiDialogService Dialogs { get; }

        internal RecordingPresentation Presentation { get; }

        internal DuplicateMergeCandidateListOwner List { get; }

        internal DuplicateGroup Group { get; }

        internal ChartMutationActivityOwner Activity { get; } = new();

        internal DuplicateMaintenanceWorkflowOwner Owner { get; }

        internal SingleThreadSynchronizationContext Ui => ui;

        public void Dispose()
        {
            ui.Dispose();
            Library.RequestShutdown("batch-organize-workflow-rig");
        }
    }

    /// <summary>別のスレッドから、モデルの短期ロック（譜面・保留・初期化）の排他取得が待たずにできることで、呼出元スレッドが保持していないことを確かめます。</summary>
    private static bool AreModelWriteLocksFree(BMSLibrary library)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        ReaderWriterLockSlimWrapper[] locks =
        [
            (ReaderWriterLockSlimWrapper)typeof(BMSLibrary).GetProperty("rwlockBMSFiles", flags)!.GetValue(library)!,
            (ReaderWriterLockSlimWrapper)typeof(BMSLibrary).GetField("rwlockPendingInstallCharts", flags)!.GetValue(library)!,
            (ReaderWriterLockSlimWrapper)typeof(BMSLibrary).GetField("rwlockBMSFilesInitializedMin", flags)!.GetValue(library)!
        ];
        return Task.Run(() =>
        {
            foreach (ReaderWriterLockSlimWrapper gate in locks)
            {
                using (gate.GetWriterGuard()) { }
            }
        }).Wait(TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// 一括整理は、受付を、モデルの終端・重複結果の準備（必須の内部継続）・画面更新の抑制の解除まで保持し、結果の案内より前に解放する。
    /// 準備の完了前は結果を出さず、結果は解放後（受付も活動も解放済み）に一回だけ出す。準備は現在画面によらず、明示した保守として要求する（requireGroups）。
    /// 検出する誤り：準備の完了前の受付の解放（別の変更の割込み）、準備の完了前の結果の案内、解放前の結果の案内、結果の重複、準備の要求の指定漏れ。
    /// </summary>
    [TestMethod]
    public async Task OrganizeSelectedGroups_HoldsAdmissionUntilRequiredPreparationEndsAndShowsTheResultOnceAfterRelease()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            using var rig = new BatchRig(databaseScope, songDbPath);
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool? requireGroups = null;
            Func<BMSLibrary, LibraryFileMutationCapability, bool, Task> prepare = (source, capability, required) =>
            {
                requireGroups = required;
                using (source.OperationAdmission.Borrow(capability)) { }
                reached.TrySetResult();
                return release.Task;
            };
            rig.Library.ConnectDuplicateDataPreparation(prepare);
            bool? releasedAtResult = null;
            rig.Dialogs.OnMessage = () => releasedAtResult ??= !rig.Library.OperationAdmission.IsActive && !rig.Activity.IsActive;
            Task<DuplicateBatchOrganizeRunResult>? operation = null;
            try
            {
                operation = rig.Owner.OrganizeSelectedGroupsAsync();
                Assert.AreSame(reached.Task, await Task.WhenAny(reached.Task, operation).WaitAsync(BatchDeadline), "準備に到達する前に操作が終わりました。");
                Assert.IsFalse(operation.IsCompleted);
                Assert.IsTrue(rig.Library.OperationAdmission.IsActive, "準備の完了前は受付を保持します。");
                Assert.IsFalse(rig.Library.OperationAdmission.TryEnter(out IDisposable? rejected));
                rejected?.Dispose();
                Assert.AreEqual(0, rig.Dialogs.Messages.Count, "準備の完了前に結果を出してはいけません。");
                Assert.AreEqual(true, requireGroups, "明示した保守として、現在画面によらず準備を要求します。");

                release.TrySetResult();
                DuplicateBatchOrganizeRunResult run = await operation.WaitAsync(BatchDeadline);

                Assert.AreEqual(DuplicateBatchOrganizeRunStatus.Completed, run.Status, run.Failure?.ToString());
                Assert.AreEqual(true, releasedAtResult, "結果の案内の時点では、受付も活動も解放済みです。");
                Assert.AreEqual(1, rig.Dialogs.Messages.Count, "結果は解放後に一回だけです。");
                Assert.AreEqual(1, rig.Store.Calls);
                Assert.IsTrue(rig.Library.OperationAdmission.TryEnter(out IDisposable? next));
                next.Dispose();
            }
            finally
            {
                release.TrySetResult();
                try { if (operation != null) { await operation; } }
                finally { rig.Library.DisconnectDuplicateDataPreparation(prepare); }
            }
        });
    }

    /// <summary>
    /// 確認の表示中は、受付を保持したまま、モデルを呼ばず、ライブラリの書込みロックも保持しない。取消後は受付を解放し、物理変更へ進まない。
    /// 検出する誤り：確認中のモデル呼出し、確認中の書込みロックの保持（他の読込みの長期ブロック）、確認中の受付の解放、取消後の受付の解放漏れ。
    /// </summary>
    [TestMethod]
    public async Task OrganizeSelectedGroups_WhileConfirmationIsShown_HoldsAdmissionWithoutWriteLocksOrModelCall()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            using var rig = new BatchRig(databaseScope, songDbPath);
            var pending = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Dialogs.PendingConfirmation = pending;
            rig.Dialogs.ConfirmationReached = reached;
            Task<DuplicateBatchOrganizeRunResult> operation = rig.Owner.OrganizeSelectedGroupsAsync();
            try
            {
                await reached.Task.WaitAsync(BatchDeadline);
                Assert.IsTrue(rig.Library.OperationAdmission.IsActive, "確認中は受付を保持します。");
                Assert.IsTrue(AreModelWriteLocksFree(rig.Library), "確認中は、ライブラリの書込みロックを保持してはいけません。");
                Assert.AreEqual(0, rig.Store.Calls, "確認中にモデルを呼んではいけません。");
                Assert.AreEqual(0, rig.Dialogs.Progress.Runs);
            }
            finally
            {
                pending.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
            }

            DuplicateBatchOrganizeRunResult run = await operation.WaitAsync(BatchDeadline);

            Assert.AreEqual(DuplicateBatchOrganizeRunStatus.Declined, run.Status);
            Assert.AreEqual(0, rig.Store.Calls);
            Assert.IsFalse(rig.Library.OperationAdmission.IsActive, "取消後は受付を解放します。");
            Assert.AreEqual(0, rig.Dialogs.Messages.Count);
        });
    }

    /// <summary>
    /// モデルの保存窓口はUIの文脈の外で呼ぶ。進捗の受け手は、UIの文脈を塞がれていても待たずに戻り（グループの開始と反映段階への移行の三回）、
    /// 塞ぎを解いた後の表示は、最後の値（ライブラリへ反映中）で終わる。UIの完了を同期的に待つと、塞がれた間は戻れずにこのケースが期限で失敗する。
    /// 検出する誤り：UIの文脈でのモデル呼出し、進捗の受け手がUIの完了を待つ（受付を保持したままのUIの待機）、最後の値の取りこぼしや順序の逆転。
    /// </summary>
    [TestMethod]
    public async Task OrganizeSelectedGroups_ModelRunsOffTheUiContextAndProgressReceiversDoNotWaitForABlockedUi()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            using var rig = new BatchRig(databaseScope, songDbPath);
            int uiThreadId = await rig.Ui.RunAsync(() => Task.FromResult(Environment.CurrentManagedThreadId));
            using var unblockUi = new ManualResetEventSlim();
            var uiBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var receiversReturned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Store.DuringModel = progress =>
            {
                // UIの文脈が塞がっている間に、受け手を三回呼ぶ。待たずに戻れなければ、ここで止まる。
                uiBlocked.Task.Wait(BatchDeadline);
                progress?.Invoke(new DuplicateBatchOrganizeProgress(1, 2, Path.Combine("K", "first")));
                progress?.Invoke(new DuplicateBatchOrganizeProgress(2, 2, Path.Combine("K", "second")));
                progress?.Invoke(new DuplicateBatchOrganizeProgress(2, 2, null!, DuplicateBatchOrganizeProgressKind.Applying));
                receiversReturned.TrySetResult();
            };
            Task blockUi = rig.Ui.RunAsync(() => { uiBlocked.TrySetResult(); unblockUi.Wait(BatchDeadline); });
            Task<DuplicateBatchOrganizeRunResult>? operation = null;
            try
            {
                await uiBlocked.Task.WaitAsync(BatchDeadline);
                operation = rig.Owner.OrganizeSelectedGroupsAsync();
                await receiversReturned.Task.WaitAsync(BatchDeadline);
                Assert.AreEqual(0, rig.Dialogs.Progress.Reports.Count, "UIの文脈が塞がっている間は、表示は更新されません。");
                Assert.IsFalse(operation.IsCompleted, "画面の完了（UIの文脈）は塞がれたままです。");
            }
            finally
            {
                unblockUi.Set();
            }

            DuplicateBatchOrganizeRunResult run = await operation.WaitAsync(BatchDeadline);
            await blockUi;

            Assert.AreEqual(DuplicateBatchOrganizeRunStatus.Completed, run.Status, run.Failure?.ToString());
            Assert.AreEqual(1, rig.Store.ThreadIds.Count);
            Assert.AreNotEqual(uiThreadId, rig.Store.ThreadIds[0], "モデルはUIの文脈の外で呼びます。");
            (int Percent, string Message)[] reports = [.. rig.Dialogs.Progress.Reports];
            // 画面へは最新の値だけを渡すため、途中のグループ開始の値は欠けてよい。反映中の合図は、遅れた値に上書きされず最後に一回だけ表示される。
            Assert.AreEqual((100, Resources.Duplicate_batch_organize_progress_applying), reports[^1], "塞ぎを解いた後の表示は、最後の値（反映中）で終わります。");
            Assert.AreEqual(1, reports.Count(report => report.Message == Resources.Duplicate_batch_organize_progress_applying));
            string[] groupMessages =
            [
                string.Format(Resources.Duplicate_batch_organize_progress_group_format, 1, 2, "first"),
                string.Format(Resources.Duplicate_batch_organize_progress_group_format, 2, 2, "second")
            ];
            int[] indexes = [.. reports[..^1].Select(report => Array.IndexOf(groupMessages, report.Message))];
            Assert.IsTrue(indexes.All(index => index >= 0) && indexes.Zip(indexes.Skip(1), (a, b) => a < b).All(ok => ok), "グループ開始の値は、番号が後退しない順です。");
        });
    }

}
