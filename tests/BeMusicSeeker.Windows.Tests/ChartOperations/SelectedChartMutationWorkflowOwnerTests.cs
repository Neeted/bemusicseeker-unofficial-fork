using System.IO;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Components.OwnedChartCollectionTestSupport;
using static BeMusicSeeker.TestSupport.Components.SelectedChartMutationWorkflowOwnerTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class SelectedChartMutationWorkflowOwnerTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>実LR2のroot削除と出力内file削除を同時に受理し、実親L/Pの保持から解放後の保留画面通知まで接続します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void DeleteAsync_RootPendingPublicationWaitsForActualLibraryAndPlaylistRelease()
    {
        WithTemporarySongDb(songDbPath => TestUiDispatcherHost.Invoke(() =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string removed = Directory.CreateDirectory(Path.Combine(root, "Removed")).FullName;
            string retained = Directory.CreateDirectory(Path.Combine(root, "Retained")).FullName;
            string managed = Directory.CreateDirectory(Path.Combine(root, "ManagedOutput")).FullName;
            Settings settings = TestSettingsFactory.OpenSettings(Path.Combine(root, "user.config"));
            settings.OperationModeLR2DB = true;
            settings.LR2RootPath = Path.Combine(root, "LR2");
            settings.LR2CustomFolderOutputBaseDir = managed;
            settings.LR2ConfigXmlPath = TestLr2ConfigFactory.CreateLr2Config(settings.LR2RootPath, removed, retained, managed).ConfigFilePath;
            settings.BMSRootPath = removed;
            settings.BMSInstallDir = retained;
            settings.Save();
            ChartFile[] charts = [CreateFile(new string('a', 32), Path.Combine(removed, "chart.bms")),
                CreateFile(new string('b', 32), Path.Combine(managed, "managed.bms"))];
            foreach (ChartFile chart in charts) { File.WriteAllText(chart.Path, "#TITLE Owned\n#BPM 120\n"); }
            var playlist = new ChartFileOperationSynchronizer();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), new FileDbReportRecordingDialogs(),
                new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher), () => BmsLibraryOptionsSnapshot.CreateCurrent(settings),
                playlistOperationAdmission: playlist, settings: settings)
            { BmsCharts = [.. charts], BmsonCharts = [] };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs(charts);
            using var observation = RootPendingPublicationObservation.Seed(library, songDbPath, retained, Path.Combine(root, "Unrelated"), playlist);
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var presentation = new RecordingPresentation { BeforeStop = () => { stopped.TrySetResult(); return releaseStop.Task; } };
            var dialogs = new FakeUiDialogService
            {
                ConfirmationHandler = request => Task.FromResult(UiDialogResult.FromMessageBoxResult(
                    request.Button != MessageBoxButton.YesNoCancel ? MessageBoxResult.OK :
                    request.MessageBoxText.Contains(managed, StringComparison.Ordinal) ? MessageBoxResult.No : MessageBoxResult.Yes))
            };
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                new ChartMutationActivityOwner(), presentation, dialogs, dialogs, new BmsLibrarySelectedChartMutationStore());
            ChartOperationTarget[] targets = charts.Select(chart => new ChartOperationTarget(chart, null,
                ChartOperationSourceScope.Library, true, false, false, ChartOperationCapabilities.RemoveFromLibrary)).ToArray();
            Task<SelectedChartMutationResult>? operation = null;
            try
            {
                operation = owner.DeleteAsync(new SelectedChartDeleteRequest(targets, targets[0], MainViewOperationSection.Library));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(TestUiDispatcherHost.AwaitNotificationAsync(stopped.Task, operation, "root-delete-stop"), "root-delete-stop");
                Assert.IsFalse(operation.IsCompleted);
                Assert.IsTrue(library.OperationAdmission.IsActive);
                Assert.IsTrue(playlist.IsActive);
                Assert.AreEqual(0, observation.Count);
                releaseStop.TrySetResult();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "root-delete-terminal");
                SelectedChartMutationResult result = operation.GetAwaiter().GetResult();
                Assert.AreEqual(2, result.RemovalOutcome.ConfirmedChartCount);
                Assert.IsFalse(result.RemovalOutcome.HasError);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(TestUiDispatcherHost.AwaitNotificationAsync(observation.Received, operation, "root-delete-publication"), "root-delete-publication");
                observation.AssertPublishedAfterParentRelease();
                Assert.IsFalse(Directory.Exists(removed));
                Assert.IsTrue(Directory.Exists(managed));
                Assert.IsFalse(File.Exists(charts[1].Path));
                CollectionAssert.AreEqual(new[] { retained }, new BmsRootRegistrationStore(settings, () => library.FixtureLr2Owner).CaptureUserRoots().ToArray());
                Assert.AreEqual(0, library.BmsCharts.Count);
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.AreEqual(0, db.Table<LR2SongDB.song>().Count());
            }
            finally
            {
                releaseStop.TrySetResult();
                try { if (operation != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "root-delete-cleanup"); } }
                finally { library.RequestStop("root-delete-publication-test"); }
            }
        }));
    }

    /// <summary>通常削除の実prepared入口で登録解除を確認し、Yes/No/保護を実FS・SQLite・設定へ接続します。保護だけなら停止も物理対象も持たず、catalog反映も未実施として報告します。</summary>
    [TestMethod]
    [DataRow("yes")]
    [DataRow("no")]
    [DataRow("protected")]
    public async Task DeleteAsync_RegisteredWholeRootUsesConfirmedScopeAndPersistsAfterSuccess(string decision)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string temporaryRoot = Path.GetDirectoryName(songDbPath)!;
            string source = Directory.CreateDirectory(Path.Combine(temporaryRoot, "Source")).FullName;
            string retained = Directory.CreateDirectory(Path.Combine(temporaryRoot, "Retained")).FullName;
            string chartPath = Path.Combine(source, "chart.bms");
            File.WriteAllText(chartPath, "root chart");
            string resource = Path.Combine(source, "user.wav"); File.WriteAllText(resource, "resource");
            string settingsPath = Path.Combine(temporaryRoot, "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(settingsPath);
            settings.OperationModeLR2DB = false;
            settings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([source, retained]);
            settings.BMSRootPath = source; settings.BMSInstallDir = decision == "protected" ? source : retained; settings.Save();
            ChartFile chart = CreateFile(new string('a', 32), chartPath);
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(), settings: settings)
            { BmsCharts = [chart], BmsonCharts = [] };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs([chart]);
            var dialogs = new FakeUiDialogService
            {
                ConfirmationResults = new Queue<UiDialogResult>([UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK),
                    UiDialogResult.FromMessageBoxResult(decision == "no" ? MessageBoxResult.No : MessageBoxResult.Yes)])
            };
            bool observedWholeConfirmation = false;
            dialogs.ConfirmationObserved = request =>
            {
                if (request.Button != MessageBoxButton.YesNoCancel) { return; }
                observedWholeConfirmation = true;
                StringAssert.Contains(request.MessageBoxText, source);
                Assert.AreEqual(string.Format(Resources.Confirm_DeleteRegisteredBmsRoots, source, source), request.MessageBoxText);
                Assert.IsTrue(File.Exists(chartPath));
                CollectionAssert.AreEqual(new[] { source, retained }, StandaloneBmsRootPathSettings.Deserialize(
                    TestSettingsFactory.OpenSettings(settingsPath).StandaloneBmsRootPaths).ToArray());
                Assert.IsTrue(library.OperationAdmission.IsActive);
            };
            var presentation = new RecordingPresentation();
            var activity = new ChartMutationActivityOwner();
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                activity, presentation, dialogs, dialogs, new BmsLibrarySelectedChartMutationStore());
            var target = new ChartOperationTarget(chart, null, ChartOperationSourceScope.Library, true, false, false,
                ChartOperationCapabilities.RemoveFromLibrary);
            try
            {
                SelectedChartMutationResult result = await owner.DeleteAsync(new SelectedChartDeleteRequest([target], target, MainViewOperationSection.Library));
                Assert.IsTrue(observedWholeConfirmation);
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(activity.IsActive);
                Assert.AreEqual(decision == "protected", File.Exists(chartPath));
                Assert.AreEqual(decision != "yes", Directory.Exists(source));
                Assert.AreEqual(decision != "yes", File.Exists(resource));
                string[] expectedRoots = decision == "yes" ? [retained] : [source, retained];
                CollectionAssert.AreEqual(expectedRoots, StandaloneBmsRootPathSettings.Deserialize(
                    TestSettingsFactory.OpenSettings(settingsPath).StandaloneBmsRootPaths).ToArray());
                using LR2SongDBExtended read = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                Assert.AreEqual(decision == "protected" ? 1 : 0, read.Table<LR2SongDB.song>().Count());
                Assert.AreEqual(decision == "protected" ? 1 : 0, dialogs.Messages.Count);
                if (decision == "protected")
                {
                    Assert.IsTrue(result.RemovalOutcome.HasError);
                    Assert.AreEqual(LibraryChartRemovalState.NotExecuted, result.RemovalOutcome.Targets.Single().State);
                    Assert.IsFalse(result.RemovalOutcome.CatalogApplyAttempted);
                    Assert.IsFalse(result.RemovalOutcome.CatalogDurable);
                    Assert.IsNull(result.RemovalOutcome.CatalogFailure);
                    StringAssert.Contains(dialogs.Messages.Single().MessageBoxText, Resources.LibraryChartRemovalReport_CatalogNotAttempted);
                    Assert.IsFalse(presentation.Events.Contains("playback-stop"));
                }
                else
                {
                    Assert.IsTrue(result.RemovalOutcome.CatalogApplyAttempted);
                    Assert.IsTrue(result.RemovalOutcome.CatalogDurable);
                }
            }
            finally { library.RequestStop("registered-root-delete-entry-test"); }
        });
    }

    /// <summary>二件目のfolder確認を待つ間も取消後も、先行Yesの実削除・DB反映・登録保存を始めません。</summary>
    [TestMethod]
    public async Task DeleteAsync_WholeFolderCancellationPreservesRealFilesDatabaseAndRegistrations()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string[] folders = [Directory.CreateDirectory(Path.Combine(root, "One")).FullName,
                Directory.CreateDirectory(Path.Combine(root, "Two")).FullName];
            string retained = Directory.CreateDirectory(Path.Combine(root, "Retained")).FullName;
            ChartFile[] charts = folders.Select((folder, index) =>
            {
                string path = Path.Combine(folder, "chart.bms");
                File.WriteAllText(path, "chart " + index);
                File.WriteAllText(Path.Combine(folder, "user.wav"), "resource " + index);
                return CreateFile(new string((char)('a' + index), 32), path);
            }).ToArray();
            string settingsPath = Path.Combine(root, "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(settingsPath);
            settings.OperationModeLR2DB = false;
            settings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([.. folders, retained]);
            settings.BMSRootPath = folders[0]; settings.BMSInstallDir = retained; settings.Save();
            byte[] savedSettings = File.ReadAllBytes(settingsPath);
            var filesystem = new TestFileMutationService();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, filesystem, settings: settings)
            { BmsCharts = [.. charts], BmsonCharts = [] };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs(charts);
            var reached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var answer = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            int folderCount = 0;
            var dialogs = new FakeUiDialogService
            {
                ConfirmationHandler = request =>
                {
                    if (request.Button == MessageBoxButton.OKCancel)
                    { return Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)); }
                    if (++folderCount == 1) { return Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Yes)); }
                    reached.TrySetResult(true);
                    return answer.Task;
                }
            };
            var presentation = new RecordingPresentation();
            var activity = new ChartMutationActivityOwner();
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                activity, presentation, dialogs, dialogs, new BmsLibrarySelectedChartMutationStore());
            ChartOperationTarget[] targets = charts.Select(chart => new ChartOperationTarget(chart, null,
                ChartOperationSourceScope.Library, true, false, false, ChartOperationCapabilities.RemoveFromLibrary)).ToArray();
            Task<SelectedChartMutationResult>? operation = null;
            void AssertUnchanged()
            {
                Assert.AreEqual(0, filesystem.FileDeleteCalls);
                Assert.AreEqual(0, filesystem.DirectoryDeleteCalls);
                Assert.AreEqual(0, presentation.Events.Count);
                Assert.IsFalse(activity.IsActive);
                for (int index = 0; index < charts.Length; index++)
                {
                    Assert.AreEqual("chart " + index, File.ReadAllText(charts[index].Path));
                    Assert.AreEqual("resource " + index, File.ReadAllText(Path.Combine(folders[index], "user.wav")));
                    Assert.AreSame(charts[index], library.BmsCharts.Single(chart => chart.Path == charts[index].Path));
                }
                using LR2SongDBExtended read = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                CollectionAssert.AreEquivalent(charts.Select(chart => chart.Path + "|" + chart.Md5).ToArray(),
                    read.Table<LR2SongDB.song>().Select(row => row.path + "|" + row.hash).ToArray());
                CollectionAssert.AreEqual(savedSettings, File.ReadAllBytes(settingsPath));
                CollectionAssert.AreEqual(folders.Append(retained).ToArray(), StandaloneBmsRootPathSettings.Deserialize(
                    TestSettingsFactory.OpenSettings(settingsPath).StandaloneBmsRootPaths).ToArray());
            }
            try
            {
                operation = owner.DeleteAsync(new SelectedChartDeleteRequest(targets, targets[0], MainViewOperationSection.Library));
                Assert.AreSame(reached.Task, await Task.WhenAny(reached.Task, operation));
                await reached.Task;
                Assert.IsTrue(library.OperationAdmission.IsActive);
                AssertUnchanged();
                answer.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
                SelectedChartMutationResult result = await operation;
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                Assert.AreEqual(2, folderCount);
                AssertUnchanged();
                Assert.IsFalse(library.OperationAdmission.IsActive);
            }
            finally
            {
                answer.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
                try { if (operation != null) { await operation; } }
                finally { library.RequestShutdown("whole-folder-cancellation-test"); }
            }
        });
    }

    /// <summary>登録rootのみなら停止せず理由を通知し、子との混在なら停止完了後に子だけを一回反映します。実storeからFS/SQLite・保存登録・preflightまで照合し、root拒否による子の脱落と停止後の再計画を検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MoveAsync_RegisteredRootIsPreservedAndOnlyOrdinaryChildMoves(bool includeChild)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string temporaryRoot = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException("Fixture root is missing.");
            string source = Path.Combine(temporaryRoot, "Registered");
            string child = Path.Combine(source, "Child");
            string destination = Path.Combine(temporaryRoot, "Destination");
            Directory.CreateDirectory(child);
            Directory.CreateDirectory(destination);
            ChartFile rootChart = CreateFile(new string('a', 32), Path.Combine(source, "root.bms"));
            ChartFile childChart = CreateFile(new string('b', 32), Path.Combine(child, "chart.bms"));
            File.WriteAllText(rootChart.Path, "root bytes");
            File.WriteAllText(childChart.Path, "child bytes");
            string settingsPath = Path.Combine(temporaryRoot, "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(settingsPath);
            settings.OperationModeLR2DB = false;
            settings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([source, destination]);
            settings.BMSRootPath = source;
            settings.BMSInstallDir = destination;
            settings.Save();
            byte[] savedSettings = File.ReadAllBytes(settingsPath);
            var modelDialogs = new RegisteredRootMoveDialogs();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, modelDialogs,
                new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher), () => BmsLibraryOptionsSnapshot.CreateCurrent(settings), settings: settings)
            { BmsCharts = [rootChart, childChart], BmsonCharts = [] };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs([rootChart, childChart]);
            InstalledChartLookupIndexSnapshot originalLookup = InvokeCreateInstalledChartLookupSnapshot(library);
            int initialVersion = library.NormalLibraryRefreshNotificationVersion;
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!includeChild) { releaseStop.TrySetResult(); }
            var presentation = new RecordingPresentation { BeforeStop = () => { stopped.TrySetResult(); return releaseStop.Task; } };
            FakeUiDialogService dialogs = AcceptedMessageDialogs();
            var activity = new ChartMutationActivityOwner();
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                activity, presentation, dialogs, dialogs, new BmsLibrarySelectedChartMutationStore());
            owner.WorkflowChanged += presentation.OnWorkflowChanged;
            var selection = new List<ChartOperationTarget> { Target(rootChart) };
            if (includeChild) { selection.Add(Target(childChart)); }
            Task<SelectedChartMutationResult> operation = Task.FromResult(SelectedChartMutationResult.Completed);
            try
            {
                operation = owner.MoveAsync(new SelectedChartMoveRequest(selection, destination));
                if (includeChild)
                {
                    await TestUiDispatcherHost.AwaitNotificationAsync(stopped.Task, operation, "registered-root-move-stop");
                    Assert.IsFalse(operation.IsCompleted);
                    Assert.IsTrue(library.OperationAdmission.IsActive);
                    AssertState(moved: false);
                    selection.Clear();
                    releaseStop.TrySetResult();
                }
                SelectedChartMutationResult result = await operation;
                Assert.IsNotNull(result.MutationReceipt);
                Assert.AreEqual(includeChild ? 1 : 0, result.MutationReceipt.ConfirmedChangeCount);
                Assert.AreEqual(includeChild ? 1 : 0, presentation.PathRefreshCalls);
                Assert.AreEqual(includeChild ? 1 : 0, presentation.Events.Count(item => item == "playback-stop"));
                Assert.AreEqual(includeChild ? 1 : 0, result.MutationReceipt.ApplyCounts.CatalogApplyCount);
                Assert.AreEqual(includeChild ? 1 : 0, result.MutationReceipt.ApplyCounts.RequiredPublicationCount);
                Assert.AreEqual(includeChild ? 1 : 0, library.GetNormalLibraryRefreshNotificationsAfter(initialVersion).CatalogCommits.Count);
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(activity.IsActive);
                Assert.AreEqual(0, modelDialogs.Messages.Count + modelDialogs.Posted.Count, "モデルの窓口へ同期にも投函でも届けない。");
                UiMessageRequest rootNotice = dialogs.Messages.Single(message => message.MessageBoxText.Contains(
                    string.Format(BeMusicSeeker.Properties.Resources.Warn_CannotMoveRegisteredBmsRoot, source), StringComparison.Ordinal));
                Assert.AreEqual(MessageBoxImage.Error, rootNotice.Icon, "拒否は移動の失敗の案内として、所有者の窓口へ一件だけ依頼する。");
                AssertState(moved: includeChild);
                CollectionAssert.AreEqual(savedSettings, File.ReadAllBytes(settingsPath), "登録の保存や暗黙書換えを行いません。");
                Settings saved = TestSettingsFactory.OpenSettings(settingsPath);
                string[] roots = StandaloneBmsRootPathSettings.Deserialize(saved.StandaloneBmsRootPaths, saved.BMSRootPath).ToArray();
                CollectionAssert.AreEqual(new[] { source, destination }, roots);
                CollectionAssert.AreEqual(roots, BmsRootRegistrationStore.CaptureStandaloneRoots(library.FixtureSettings).ToArray());
                var preflight = new LibraryDirectoryPreflightService();
                preflight.EnsureAvailable(preflight.CreateRequest(roots, BmsRootRegistrationStore.CaptureStandaloneRoots(library.FixtureSettings), BmsLibraryOptionsSnapshot.CreateCurrent(saved)));
            }
            finally
            {
                releaseStop.TrySetResult();
                try { await operation; }
                finally
                {
                    owner.WorkflowChanged -= presentation.OnWorkflowChanged;
                    library.RequestShutdown("registered-root-move-workflow-test");
                }
            }

            void AssertState(bool moved)
            {
                string childPath = moved ? Path.Combine(destination, "Child", "chart.bms") : childChart.Path;
                Assert.AreEqual("root bytes", File.ReadAllText(rootChart.Path));
                Assert.AreEqual("child bytes", File.ReadAllText(childPath));
                Assert.IsFalse(Directory.Exists(Path.Combine(destination, "Registered")));
                Assert.AreEqual(!moved, Directory.Exists(child));
                using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                Assert.AreEqual(2, read.Table<LR2SongDB.song>().Count());
                Assert.IsNotNull(read.Find<LR2SongDB.song>(rootChart.Path));
                Assert.IsNotNull(read.Find<LR2SongDB.song>(childPath));
                if (moved) { Assert.IsNull(read.Find<LR2SongDB.song>(childChart.Path)); }
                Assert.AreEqual(rootChart.Path, library.BmsCharts.Single(chart => ReferenceEquals(chart.Token, rootChart.Token)).Path);
                Assert.AreEqual(childPath, library.BmsCharts.Single(chart => ReferenceEquals(chart.Token, childChart.Token)).Path);
                CollectionAssert.AreEqual(new[] { Path.GetDirectoryName(childPath) }, InvokeCreateInstalledChartLookupSnapshot(library).GetDistinctDirectoriesByPrimaryHash(childChart.Md5).ToArray());
                CollectionAssert.AreEqual(new[] { child }, originalLookup.GetDistinctDirectoriesByPrimaryHash(childChart.Md5).ToArray());
            }

            static ChartOperationTarget Target(ChartFile chart) => new(chart, null, ChartOperationSourceScope.Library,
                true, false, false, ChartOperationCapabilities.MoveInLibrary);
        });
    }

    /// <summary>
    /// 操作が集めた案内は、重複を除いて見出しごとに一件で、論理Lの解放後に、UIの文脈の外から、操作のTaskの完了より前に所有者の窓口へ依頼される。
    /// 表示の完了を保留しても操作は完了し、成功でも例外でも依頼する。窓口の失敗（失敗のTask・同期の例外）は操作の結果を変えない。
    /// Lの保持中の同期の表示、UIの文脈での依頼、表示の完了待ち、例外の経路での取りこぼし、表示の失敗の伝播を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("success")]
    [DataRow("store-throws")]
    [DataRow("display-faulted")]
    [DataRow("display-throws")]
    public async Task MoveAsync_CollectedNoticesAreRequestedOnceAfterAdmissionReleaseOffUiBeforeCompletion(string shape)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            var modelDialogs = new FileDbReportRecordingDialogs();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null!, null, null!, modelDialogs);
            var probe = new OperationNoticeRequestProbe(() => TestUiDispatcherHost.Dispatcher.CheckAccess(), () => AdmissionIsFree(library))
            {
                Behavior = shape switch
                {
                    "display-faulted" => _ => Task.FromException<UiDialogResult>(new InvalidOperationException("display failed")),
                    "display-throws" => _ => throw new InvalidOperationException("display failed"),
                    _ => null
                }
            };
            var store = new NoticeInjectingStore { PlanRoot = Path.GetDirectoryName(songDbPath)!, ThrowAfterAdd = shape == "store-throws" };
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                new ChartMutationActivityOwner(), new RecordingPresentation(), probe, AcceptedMessageDialogs(), store);
            Task<SelectedChartMutationResult> operation = owner.MoveAsync(new SelectedChartMoveRequest(
                [CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.MoveInLibrary)], @"D:\Moved"));
            try { await ConcurrencyProbe.AssertCompletesWhileHeldAsync(operation, "selected-move-notice-display-held"); }
            finally { probe.ReleaseAll(); }
            SelectedChartMutationResult result = await operation;

            IReadOnlyList<OperationNoticeRequestProbe.Request> requests = probe.Requests;
            Assert.AreEqual(1, probe.CountContaining(NoticeInjectingStore.NoticeText), "重複は一件へまとめる。");
            Assert.IsTrue(requests.All(request => !request.OnUiContext), "UIの文脈では依頼しない。");
            Assert.IsTrue(requests.All(request => request.AdmissionsWereFree), "依頼の時点で論理Lと対象別Pは解放済み。");
            Assert.AreEqual(0, modelDialogs.ModelMessages, "モデルの窓口へ届けない。");
            Assert.AreEqual(shape != "store-throws", result.Succeeded, "表示の失敗は操作の結果を変えない。");
            Assert.IsFalse(library.OperationAdmission.IsActive);
            library.RequestShutdown("selected-move-notice-test");
        });
    }

    /// <summary>終了の要求の後に集めた案内は、依頼せず診断へ残す。終了中に表示を依頼して、閉じたウィンドウへ待つ誤りを検出する。</summary>
    [TestMethod]
    public async Task MoveAsync_CollectedNoticesAreNotRequestedAfterShutdown()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath, null!, null, null!, new FileDbReportRecordingDialogs());
            var probe = new OperationNoticeRequestProbe(() => TestUiDispatcherHost.Dispatcher.CheckAccess(), () => AdmissionIsFree(library));
            var store = new NoticeInjectingStore { PlanRoot = Path.GetDirectoryName(songDbPath)!, AfterAdd = () => library.RequestShutdown("selected-move-shutdown-test") };
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                new ChartMutationActivityOwner(), new RecordingPresentation(), probe, AcceptedMessageDialogs(), store);

            SelectedChartMutationResult result = await owner.MoveAsync(new SelectedChartMoveRequest(
                [CreateTarget("alpha.bms", ChartOperationSourceScope.Library, false, ChartOperationCapabilities.MoveInLibrary)], @"D:\Moved"));

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(0, probe.CountContaining(NoticeInjectingStore.NoticeText), "終了の要求の後は表示しない。");
        });
    }

    /// <summary>論理Lと対象別P（共有のP受付）が、どちらも取得できるかを返します。取得したら直ちに解放します。</summary>
    private static bool AdmissionIsFree(BMSLibrary library)
    {
        if (!library.OperationAdmission.TryEnter(out IDisposable lease)) { return false; }
        lease.Dispose();
        if (!library.Lr2Synchronization.PlaylistOperationAdmission.TryEnter(out IDisposable playlistLease)) { return false; }
        playlistLease.Dispose();
        return true;
    }

    /// <summary>移動の中で、重複を含む案内を収集先へ加え、必要なら例外で終えるstoreです。</summary>
    private sealed class NoticeInjectingStore : RecordingStore, ISelectedChartMutationStore
    {
        internal const string NoticeText = "collected notice";

        /// <summary>移動計画のパスを置く、テストが所有する一時領域です。実在の環境のフォルダへ触れないようにします。</summary>
        internal string PlanRoot { get; init; } = string.Empty;

        internal bool ThrowAfterAdd { get; init; }

        /// <summary>実の移動計画を一件持たせ、所有者が停止前に対象別Pを取得する経路（<see cref="TryBeginPhysicalMutation"/>）へ進ませます。</summary>
        public ChartLibraryMoveRequest PrepareLibraryMove(BMSLibrary library, ChartLibraryMoveRequest request)
            => request.WithPreparedBatch(new FolderMoveBatch([new FolderAutoRenamePlan { SourceDirectory = Path.Combine(PlanRoot, "PlanSource"), DestinationDirectory = Path.Combine(PlanRoot, "PlanMoved", "PlanSource") }]));

        /// <summary>実のP受付を非待機で取得し、操作の終端まで保持するleaseとして返します。</summary>
        public new bool TryBeginPhysicalMutation(BMSLibrary library, IEnumerable<string> paths, bool recursive, out LibraryFileMutationLease? lease)
        {
            lease = null;
            if (!library.Lr2Synchronization.PlaylistOperationAdmission.TryEnter(out IDisposable accepted)) { return false; }
            lease = (LibraryFileMutationLease)accepted;
            return true;
        }

        internal Action? AfterAdd { get; init; }

        public override LibraryMutationSessionReceipt MoveLibraryChartsWithReceipt(BMSLibrary library, ChartLibraryMoveRequest request, LibraryOperationNotices notices)
        {
            notices.Add(Notice(NoticeText, "caption"));
            notices.Add(Notice(NoticeText, "caption"));
            AfterAdd?.Invoke();
            if (ThrowAfterAdd) { throw new InvalidOperationException("move failed"); }
            return base.MoveLibraryChartsWithReceipt(library, request, notices);
        }

        private static BMSLibrary.OperationDialogMessage Notice(string text, string caption)
            => new(text, caption, UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK);
    }

    /// <summary>本番storeの準備から同じ実対象のP・停止・FS/SQLite/current/事前構築lookup・通知・次要求までを接続します。停止中に空の除外先を消しても対象を復活させません。真の交差Busyと複数対象・失敗は既存上位／下位へ分担し、記録storeの成功順序保証も維持します。</summary>
    [TestMethod]
    public async Task MoveAsync_RealPreparedRootMovePreservesTargetsAndAcceptsFreshRequest()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException("Fixture root is missing.");
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            string blockedDestination = Path.Combine(destination, "Blocked");
            string[] directories = [Path.Combine(source, "A"), Path.Combine(source, "Blocked"), Path.Combine(root, "Background")];
            var charts = new List<ChartFile>();
            for (int index = 0; index < directories.Length; index++)
            {
                Directory.CreateDirectory(directories[index]);
                string path = Path.Combine(directories[index], "chart.bms");
                File.WriteAllText(path, "chart bytes " + index);
                charts.Add(CreateFile(new string((char)('a' + index), 32), path));
            }
            Directory.CreateDirectory(blockedDestination);
            string lr2Root = Path.Combine(root, "LR2");
            LR2Config config = TestLr2ConfigFactory.CreateLr2Config(lr2Root, source);
            var configOwner = new BeMusicSeeker.Models.LR2.Lr2ConfigOwner(config);
            var library = new TestBmsLibrary(databaseScope, songDbPath, configOwner, null, null,
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = true,
                    LR2RootPath = lr2Root,
                    LR2CustomFolderOutputBaseDir = blockedDestination
                })
            { BmsCharts = charts, BmsonCharts = [] };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(charts);
            InstalledChartLookupIndexSnapshot initialLookup = InvokeCreateInstalledChartLookupSnapshot(library);
            foreach (ChartFile chart in charts)
            {
                CollectionAssert.AreEqual(new[] { Path.GetDirectoryName(chart.Path) }, initialLookup.GetDistinctDirectoriesByPrimaryHash(chart.Md5).ToArray());
            }
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var presentation = new RecordingPresentation { BeforeStop = () => { stopped.TrySetResult(); return releaseStop.Task; } };
            var activity = new ChartMutationActivityOwner();
            FakeUiDialogService dialogs = AcceptedMessageDialogs();
            dialogs.ConfirmationResults.Enqueue(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                activity, presentation, dialogs, dialogs, new BmsLibrarySelectedChartMutationStore());
            int appliedNotifications = 0;
            Exception? notificationFailure = null;
            owner.WorkflowChanged += presentation.OnWorkflowChanged;
            owner.WorkflowChanged += ObserveApplied;
            activity.ActivityChanged += presentation.OnActivityChanged;
            Task<SelectedChartMutationResult> first = Task.FromResult(SelectedChartMutationResult.Completed);
            Task<SelectedChartMutationResult> next = Task.FromResult(SelectedChartMutationResult.Completed);
            IDisposable? heldPlaylist = null;
            try
            {
                Assert.IsTrue(library.Lr2Synchronization.PlaylistOperationAdmission.TryEnter(out heldPlaylist));
                first = owner.MoveAsync(new SelectedChartMoveRequest([Target(charts[0]), Target(charts[1])], destination));
                await TestUiDispatcherHost.AwaitNotificationAsync(stopped.Task, first, "root-move-playback-stop");
                Assert.IsFalse(first.IsCompleted);
                Assert.IsTrue(library.OperationAdmission.IsActive);
                Assert.IsTrue(activity.IsActive);
                Assert.IsFalse(library.OperationAdmission.TryEnter(out IDisposable competing));
                competing?.Dispose();
                CollectionAssert.AreEqual(new[] { "activity-start", "playback-stop" }, presentation.Events);
                AssertState(aMoved: false, blockedMoved: false);
                Assert.IsFalse(Directory.Exists(Path.Combine(destination, "A")));
                Assert.IsTrue(Directory.Exists(blockedDestination));
                Assert.AreEqual(0, Directory.GetFileSystemEntries(blockedDestination).Length);
                // 自分の空fixtureだけを消し、準備済み対象と適用時の存在条件を意図的に違わせます。
                Directory.Delete(blockedDestination, recursive: false);
                releaseStop.TrySetResult();
                SelectedChartMutationResult result = await first;
                AssertSuccessfulReceipt(result);
                Assert.IsNull(notificationFailure, notificationFailure?.ToString());
                Assert.AreEqual(1, appliedNotifications);
                Assert.AreEqual(1, presentation.PathRefreshCalls);
                CollectionAssert.AreEqual(new[] { "activity-start", "playback-stop", "library-refresh-start", "path-refresh", "library-refresh-end", "activity-end" }, presentation.Events);
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(activity.IsActive);
                AssertState(aMoved: true, blockedMoved: false);
                Assert.IsFalse(Directory.Exists(blockedDestination));
                heldPlaylist.Dispose();
                heldPlaylist = null;
                AssertState(aMoved: true, blockedMoved: false);
                Assert.IsFalse(Directory.Exists(blockedDestination), "Pの解放だけでは除外した対象を再実行しません。");
                presentation.BeforeStop = null;
                next = owner.MoveAsync(new SelectedChartMoveRequest([Target(charts[1])], destination));
                AssertSuccessfulReceipt(await next);
                Assert.IsNull(notificationFailure, notificationFailure?.ToString());
                Assert.AreEqual(2, appliedNotifications);
                Assert.AreEqual(2, presentation.PathRefreshCalls);
                CollectionAssert.AreEqual(Enumerable.Repeat(new[] { "activity-start", "playback-stop", "library-refresh-start", "path-refresh", "library-refresh-end", "activity-end" }, 2).SelectMany(events => events).ToArray(), presentation.Events);
                AssertState(aMoved: true, blockedMoved: true);
                Assert.IsFalse(library.OperationAdmission.IsActive);
                Assert.IsFalse(activity.IsActive);
                Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable fresh));
                fresh.Dispose();
            }
            finally
            {
                releaseStop.TrySetResult();
                heldPlaylist?.Dispose();
                try { await Task.WhenAll(first, next); }
                finally
                {
                    owner.WorkflowChanged -= presentation.OnWorkflowChanged;
                    owner.WorkflowChanged -= ObserveApplied;
                    activity.ActivityChanged -= presentation.OnActivityChanged;
                    library.RequestShutdown("root-move-entry-test");
                }
            }

            void ObserveApplied(object? sender, SelectedChartMutationWorkflowChangedEventArgs args)
            {
                if (args is not SelectedChartMutationAppliedEventArgs applied) { return; }
                appliedNotifications++;
                try
                {
                    Assert.IsTrue(applied.LibraryPathChanged);
                    Assert.IsTrue(library.OperationAdmission.IsActive, "実保存結果の必須公開までLを保持します。");
                    AssertState(aMoved: true, blockedMoved: appliedNotifications == 2);
                }
                catch (Exception failure) { notificationFailure ??= failure; }
            }

            void AssertState(bool aMoved, bool blockedMoved)
            {
                using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                Assert.AreEqual(3, read.Table<LR2SongDB.song>().Count());
                InstalledChartLookupIndexSnapshot lookup = InvokeCreateInstalledChartLookupSnapshot(library);
                for (int index = 0; index < charts.Count; index++)
                {
                    bool moved = index == 0 ? aMoved : index == 1 && blockedMoved;
                    string expectedDirectory = moved ? Path.Combine(destination, Path.GetFileName(directories[index])) : directories[index];
                    string expectedPath = Path.Combine(expectedDirectory, "chart.bms");
                    CollectionAssert.AreEqual(System.Text.Encoding.UTF8.GetBytes("chart bytes " + index), File.ReadAllBytes(expectedPath));
                    Assert.IsNotNull(read.Find<LR2SongDB.song>(expectedPath));
                    Assert.AreEqual(expectedPath, library.BmsCharts.Single(current => ReferenceEquals(current.Token, charts[index].Token)).Path);
                    CollectionAssert.AreEqual(new[] { expectedDirectory }, lookup.GetDistinctDirectoriesByPrimaryHash(charts[index].Md5).ToArray());
                    CollectionAssert.AreEqual(new[] { directories[index] }, initialLookup.GetDistinctDirectoriesByPrimaryHash(charts[index].Md5).ToArray());
                    if (moved)
                    {
                        Assert.IsFalse(Directory.Exists(directories[index]));
                        Assert.IsFalse(File.Exists(charts[index].Path));
                        Assert.IsNull(read.Find<LR2SongDB.song>(charts[index].Path));
                    }
                }
            }

            static ChartOperationTarget Target(ChartFile chart) => new(chart, null, ChartOperationSourceScope.Library,
                true, false, false, ChartOperationCapabilities.MoveInLibrary);

            static void AssertSuccessfulReceipt(SelectedChartMutationResult result)
            {
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                Assert.IsNull(result.Failure);
                Assert.IsNotNull(result.MutationReceipt);
                Assert.IsTrue(result.MutationReceipt.DurableCommit);
                Assert.AreEqual(1, result.MutationReceipt.ConfirmedChangeCount);
                Assert.AreEqual(1, result.MutationReceipt.CatalogChartPathChangeCount);
            }
        });
    }

    /// <summary>Dispatcherからの文字コード変更は保存中もUIが応答し、保存失敗では公開せず、成功時は通知終端まで競合を拒否して次の明示要求を受け付けます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ApplyEncodingAsync_KeepsDispatcherResponsiveAndAdmissionThroughNotification(bool storeFails)
    {
        var scheduler = new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher);
        var presentation = new RecordingPresentation();
        var store = new HeldEncodingStore();
        var gate = new ChartFileOperationSynchronizer();
        var dialogs = new FakeUiDialogService();
        SelectedChartMutationWorkflowOwner owner = CreateOwner(presentation, dialogs, store, gate);
        ChartOperationTarget target = CreateTarget("encoding.bms", ChartOperationSourceScope.Library, false,
            ChartOperationCapabilities.RunBmsEncodingFix);
        var request = new SelectedChartEncodingRequest([target], "utf-8");
        var failure = new IOException("encoding save failed");
        int notifications = 0;
        owner.WorkflowChanged += (_, change) =>
        {
            if (change is not SelectedChartMutationAppliedEventArgs) { return; }
            Assert.IsTrue(gate.IsActive);
            Assert.IsFalse(gate.TryEnter(out IDisposable competing));
            competing?.Dispose();
            notifications++;
        };
        SelectedChartMutationResult? result = null;
        Task operation = scheduler.InvokeAsync(async () => result = await owner.ApplyEncodingAsync(request));
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(store.Reached.Task, operation, "encoding store entered");
            await scheduler.InvokeAsync(async () =>
            {
                Assert.IsFalse(operation.IsCompleted);
                Assert.IsFalse(store.RanOnDispatcher);
                Assert.AreEqual(0, notifications);
                Assert.AreEqual(0, presentation.EncodingRefreshCalls);
                SelectedChartMutationResult busy = await owner.ApplyEncodingAsync(request);
                Assert.IsFalse(busy.Succeeded);
                Assert.IsTrue(busy.Busy, "自分の実行中の明示要求も受付使用中として拒否します。");
                Assert.IsNull(busy.Failure);
                Assert.AreEqual(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy, dialogs.Messages.Single().MessageBoxText);
                Assert.AreEqual(1, store.Attempts);
            });
            store.Failure = storeFails ? failure : null;
            store.Release.TrySetResult(true);
            await operation;
            Assert.IsNotNull(result);
            Assert.AreEqual(!storeFails, result.Succeeded);
            Assert.AreSame(storeFails ? failure : null, result.Failure);
            Assert.AreEqual(storeFails ? 0 : 1, notifications);
            Assert.IsFalse(gate.IsActive);
            store.Failure = null;
            Assert.IsTrue((await owner.ApplyEncodingAsync(request)).Succeeded);
            Assert.AreEqual(2, store.Attempts);
            Assert.AreEqual(storeFails ? 1 : 2, notifications);
            Assert.IsFalse(gate.IsActive);
        }
        finally
        {
            store.Release.TrySetResult(true);
            await operation;
        }
    }

    /// <summary>実storeと実DBを通し、確認前の固定対象が削除・通常拡張子変更へ届き、成功削除で残った同じ項目の次の明示削除も終端することを確認します。</summary>
    /// <remarks>確認通知と操作が共に完了している場合も実通知への到達を受理し、待機競合の勝者を処理順の証拠にしません。</remarks>
    [TestMethod]
    // 0: 初期hashと現hashが違う削除、2: 確認取消、3: 現path変更後の拡張子修正。
    [DataRow(0)]
    [DataRow(2)]
    [DataRow(3)]
    public async Task PreparedTargets_RealStorePreservesFirstConfirmationBoundary(int scenario)
    {

        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string folder = Path.Combine(Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException(), "Pack");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "chart.bms");
            File.WriteAllText(path, "#PLAYER 1");
            File.WriteAllText(Path.Combine(folder, "keep.wav"), "keep folder");
            var filesystem = new TestFileMutationService();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, filesystem,
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [CreateFile(new string('a', 32), path)], BmsonCharts = [] };
            ChartFile selected = library.BmsCharts.Single();
            ChartFile remaining = CreateFile(new string('c', 32), Path.Combine(folder, "remaining.bms"));
            if (scenario == 0)
            {
                File.WriteAllText(remaining.Path, "remaining chart");
                library.BmsCharts = [selected, remaining];
                remaining = library.BmsCharts.Single(chart => chart.Path == remaining.Path);
            }
            CatalogOwnedCollectionOwner collection = GetOwnedCollectionOwner(library);
            void ChangeCurrent(ChartFile value)
            {
                using (collection.WriteGate.GetWriterGuard())
                {
                    lock (collection.Gate) { ApplyCapturedCurrentValues(collection.Collection, value); }
                }
            }
            if (scenario == 0) { ChangeCurrent(selected with { Md5 = new string('b', 32) }); }
            if (scenario == 3)
            {
                string moved = Path.Combine(folder, "moved.bms");
                File.Move(path, moved);
                ChangeCurrent(selected with { Path = moved });
            }
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(library.BmsCharts);
            ChartFileOperationSynchronizer gate = library.OperationAdmission;
            var activity = new ChartMutationActivityOwner();
            var presentation = new RecordingPresentation();
            var confirmation = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var dialogs = new FakeUiDialogService
            {
                ConfirmationResults = new([UiDialogResult.FromMessageBoxResult(MessageBoxResult.No)]),
                FirstConfirmation = scenario < 3 ? confirmation : null,
                ConfirmationReached = reached
            };
            if (scenario >= 3)
            {
                dialogs.ConfirmationResults = new([UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)]);
                dialogs.OnConfirmation = () =>
                {
                    Assert.IsTrue(gate.IsActive);

                };
            }
            var owner = new SelectedChartMutationWorkflowOwner(() => library, gate, activity,
                presentation, dialogs, dialogs, new BmsLibrarySelectedChartMutationStore());
            owner.WorkflowChanged += presentation.OnWorkflowChanged;
            activity.ActivityChanged += presentation.OnActivityChanged;
            var target = new ChartOperationTarget(selected, null, ChartOperationSourceScope.Library,
                isOwned: true, isPending: false, isPlaylistMissing: false,
                scenario < 3 ? ChartOperationCapabilities.RemoveFromLibrary : ChartOperationCapabilities.RenameInvalidExtension);
            Task<SelectedChartMutationResult>? operation = null;
            try
            {
                if (scenario < 3)
                {
                    operation = owner.DeleteAsync(new SelectedChartDeleteRequest([target], target, MainViewOperationSection.Library));
                    await TestUiDispatcherHost.AwaitNotificationAsync(
                        reached.Task, operation, "prepared-selected-delete-confirmation");
                    Assert.IsTrue(gate.IsActive);
                    Assert.IsFalse(gate.TryEnter(out IDisposable competingLease));
                    competingLease?.Dispose();
                    confirmation.SetResult(UiDialogResult.FromMessageBoxResult(scenario == 2 ? MessageBoxResult.Cancel : MessageBoxResult.OK));
                }
                else
                {
                    operation = owner.RenameInvalidExtensionsAsync(new SelectedInvalidExtensionRenameRequest([target], false));
                    await TestUiDispatcherHost.AwaitNotificationAsync(
                        reached.Task, operation, "prepared-selected-rename-confirmation");
                }
                SelectedChartMutationResult result = await operation;
                Assert.IsFalse(gate.IsActive);
                Assert.IsFalse(activity.IsActive);
                Assert.IsTrue(gate.TryEnter(out IDisposable probe));
                probe.Dispose();
                Assert.AreEqual(new string('a', 32), selected.Md5);
                Assert.AreEqual(path, selected.Path);
                using LR2SongDBExtended readback = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                if (scenario == 0)
                {
                    Assert.IsTrue(result.Succeeded);
                    Assert.AreEqual(1, result.RemovalOutcome.ConfirmedChartCount);
                    Assert.AreEqual(1, filesystem.FileDeleteCalls);
                    Assert.AreEqual(remaining.Path, readback.Table<LR2SongDB.song>().Single().path);
                    Assert.IsFalse(File.Exists(path));
                    Assert.AreEqual("remaining chart", File.ReadAllText(remaining.Path));
                    Assert.AreSame(remaining.Token, library.BmsCharts.Single().Token);
                    // 成功削除で残った同じ項目を次に明示選択し、前の準備や受付が次操作を妨げないことを確認します。
                    var nextTarget = new ChartOperationTarget(remaining, null, ChartOperationSourceScope.Library,
                        true, false, false, ChartOperationCapabilities.RemoveFromLibrary);
                    dialogs.ConfirmationResults = new([UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK),
                        UiDialogResult.FromMessageBoxResult(MessageBoxResult.No)]);
                    operation = owner.DeleteAsync(new SelectedChartDeleteRequest([nextTarget], nextTarget, MainViewOperationSection.Library));
                    SelectedChartMutationResult next = await operation;
                    Assert.IsTrue(next.Succeeded);
                    Assert.AreEqual(1, next.RemovalOutcome.ConfirmedChartCount);
                    Assert.IsFalse(gate.IsActive);
                    Assert.IsFalse(activity.IsActive);
                    Assert.AreEqual(0, library.BmsCharts.Count);
                    Assert.IsFalse(File.Exists(remaining.Path));
                    Assert.AreEqual(0, readback.Table<LR2SongDB.song>().Count());
                }
                else if (scenario == 3)
                {
                    Assert.IsTrue(result.Succeeded);
                    Assert.AreEqual(1, result.MutationReceipt.ConfirmedChangeCount);
                    Assert.AreEqual(1, filesystem.FileMoveCalls);
                    Assert.IsTrue(File.Exists(Path.Combine(folder, "moved.bmx")));
                    Assert.IsFalse(File.Exists(path));
                    Assert.AreEqual(0, readback.Table<LR2SongDB.song>().Count());
                }
                else
                {
                    Assert.AreEqual(0, filesystem.FileMoveCalls);
                    Assert.AreEqual(0, filesystem.FileDeleteCalls);
                    Assert.AreEqual(0, filesystem.DirectoryDeleteCalls);
                    Assert.IsTrue(File.Exists(path));
                    LR2SongDB.song row = readback.Table<LR2SongDB.song>().Single();
                    Assert.AreEqual(path, row.path);
                    Assert.AreEqual(selected.Md5, row.hash);
                    Assert.AreEqual(1, library.BmsCharts.Count);
                    Assert.IsTrue(result.Succeeded);
                    Assert.IsNull(result.RemovalOutcome);
                    Assert.IsNull(result.MutationReceipt);
                    Assert.AreEqual(0, presentation.Events.Count);

                }
            }
            finally
            {
                confirmation.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
                try { if (operation != null) { await operation; } }
                finally
                {
                    owner.WorkflowChanged -= presentation.OnWorkflowChanged;
                    activity.ActivityChanged -= presentation.OnActivityChanged;
                    library.RequestShutdown("prepared-selected-test");
                }
            }
        });
    }

    /// <summary>準備を保持している間もDispatcherは選択変更を処理でき、成功・失敗とも初期対象と受付終端を保つことからUI停止や後の選択混入を検出します。</summary>
    /// <remarks>実Dispatcherから受付し、準備portだけを保持して同じUIキューの応答を観測します。DB保存の接続はRealStoreの代表ケースが担います。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DeleteAsync_PrepareKeepsDispatcherResponsiveAndRetainsCopiedInput(bool prepareFails)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            var scheduler = new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher);
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), scheduler,
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false });
            var presentation = new RecordingPresentation();
            var store = new HeldPrepareStore(presentation.Events);
            var gate = new ChartFileOperationSynchronizer();
            var activity = new ChartMutationActivityOwner();
            FakeUiDialogService dialogs = AcceptedMessageDialogs();
            int confirmationCount = 0;
            dialogs.OnConfirmation = () => confirmationCount++;
            var owner = new SelectedChartMutationWorkflowOwner(() => library, gate, activity,
                presentation, dialogs, dialogs, store);
            owner.WorkflowChanged += presentation.OnWorkflowChanged;
            activity.ActivityChanged += presentation.OnActivityChanged;
            ChartOperationTarget first = CreateTarget("first.bms", ChartOperationSourceScope.Library,
                false, ChartOperationCapabilities.RemoveFromLibrary);
            ChartOperationTarget later = CreateTarget("later.bms", ChartOperationSourceScope.Library,
                false, ChartOperationCapabilities.RemoveFromLibrary);
            var selection = new List<ChartOperationTarget> { first };
            var request = new SelectedChartDeleteRequest(selection, first, MainViewOperationSection.Library);
            var failure = new IOException("prepare failed");
            SelectedChartMutationResult? result = null;
            Task? operation = null;
            try
            {
                // workflow自体を背景へ移さず、実Dispatcherから呼び出します。
                operation = scheduler.InvokeAsync(async () => result = await owner.DeleteAsync(request));
                Task arrived = await Task.WhenAny(store.Reached.Task, operation);
                if (arrived == operation) { await operation; }
                Assert.AreSame(store.Reached.Task, arrived, "準備到達前に操作が終了しました。");
                await store.Reached.Task;
                await scheduler.InvokeAsync(() =>
                {
                    selection.Clear();
                    selection.Add(later);
                    Assert.IsTrue(gate.IsActive);
                    Assert.IsFalse(gate.TryEnter(out IDisposable competing));
                    competing?.Dispose();
                    Assert.AreEqual(0, confirmationCount);
                    Assert.AreEqual(0, store.LibraryDeleteCalls);
                    Assert.IsFalse(activity.IsActive);
                    Assert.AreEqual(0, presentation.Events.Count);
                    Assert.AreEqual(first.Chart.Path, store.PreparedInput.Single().Path);
                });
                if (prepareFails) { store.Release.TrySetException(failure); }
                else { store.Release.TrySetResult(true); }
                await operation;
                Assert.IsNotNull(result);
                Assert.IsFalse(gate.IsActive);
                Assert.IsFalse(activity.IsActive);
                Assert.IsTrue(gate.TryEnter(out IDisposable probe));
                probe.Dispose();
                if (prepareFails)
                {
                    Assert.AreSame(failure, result.Failure);
                    Assert.AreEqual(0, confirmationCount);
                    Assert.AreEqual(0, store.LibraryDeleteCalls);
                    Assert.AreEqual(0, presentation.Events.Count);
                }
                else
                {
                    Assert.IsTrue(result.Succeeded);
                    Assert.AreEqual(1, confirmationCount);
                    Assert.AreEqual(1, store.LibraryDeleteCalls);
                    Assert.AreEqual(first.Chart.Path, store.LibraryCharts.Single().Path);
                }
            }
            finally
            {
                store.Release.TrySetResult(true);
                try { if (operation != null) { await operation; } }
                finally
                {
                    owner.WorkflowChanged -= presentation.OnWorkflowChanged;
                    activity.ActivityChanged -= presentation.OnActivityChanged;
                    library.RequestShutdown("selected-ui-prepare-test");
                }
            }
        });
    }

    /// <summary>最新詳細をhydrateしたDB起動状態から同じ文字コードを明示再指定し、生メタデータとmtimeだけの保存、他のsong全列・背景行の保持を本番owner・store・SQLiteで確認します。</summary>
    [TestMethod]
    public async Task ApplyEncoding_RealStoreAfterDbLoadPreservesUnchangedSongColumns()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            using var fixture = new MaintenanceMetadataSongFixture(databaseScope, songDbPath);
            TestBmsLibrary library = fixture.Library;
            var target = new ChartOperationTarget(fixture.Chart, null, ChartOperationSourceScope.Library,
                true, false, false, ChartOperationCapabilities.RunBmsEncodingFix);
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                new ChartMutationActivityOwner(), new RecordingPresentation(), AcceptedMessageDialogs(),
                AcceptedMessageDialogs(), new BmsLibrarySelectedChartMutationStore());
            SelectedChartMutationResult result = await owner.ApplyEncodingAsync(new SelectedChartEncodingRequest([target], "utf-8"));
            Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
            fixture.AssertSaved();
        });
    }

    /// <summary>実ownerから本番adapter・モデル・DBへ同じLを渡します。資源だけが変わるBig5でも保存・現在値・健康度索引を更新し、余分なsong更新をせず、Busyと公開終端を守ります。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ApplyEncoding_RealStorePersistsEncodingAndFixedMarkUnderSameAdmission(bool resourcesOnly)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string path = Path.Combine(Path.GetDirectoryName(songDbPath)!, "encoding.bms");
            string requestedEncoding = resourcesOnly ? "big5" : "utf-8";
            File.WriteAllText(path, "#TITLE encoding\n" + (resourcesOnly ? "#WAV01 中文.wav\n#00111:01\n" : string.Empty), System.Text.Encoding.GetEncoding(requestedEncoding));
            if (resourcesOnly) { File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(path)!, "中文.ogg"), []); }
            ChartFile parsed = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
            ResourceHealthMaintenanceSnapshot initial = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(parsed) with { Encoding = "shift_jis" };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [ChartFileProjection.WithMaintenance(parsed, initial)], BmsonCharts = [] };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(library.BmsCharts);
            ChartFile chart = library.BmsCharts.Single();
            ResourceHealthIndexSnapshot beforeIndex = library.GetResourceHealthIndexSnapshotForView("encoding-before");
            Assert.AreEqual(resourcesOnly, beforeIndex.GetProjection(chart).HasIssues);
            if (resourcesOnly)
            {
                BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
                {
                    db.Execute("CREATE TRIGGER reject_encoding_only_song_update BEFORE UPDATE ON song BEGIN SELECT RAISE(ABORT, 'unexpected song update'); END;");
                    db.Execute("CREATE TRIGGER reject_encoding_only_song_insert BEFORE INSERT ON song BEGIN SELECT RAISE(ABORT, 'unexpected song insert'); END;");
                });
            }
            var target = new ChartOperationTarget(chart, null, ChartOperationSourceScope.Library,
                true, false, false, ChartOperationCapabilities.RunBmsEncodingFix);
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                new ChartMutationActivityOwner(), new RecordingPresentation(), AcceptedMessageDialogs(),
                AcceptedMessageDialogs(), new BmsLibrarySelectedChartMutationStore());
            int published = 0;
            owner.WorkflowChanged += (_, eventArgs) =>
            {
                if (eventArgs is not SelectedChartMutationAppliedEventArgs) { return; }
                ObservePublication();
            };
            void ObservePublication()
            {
                Assert.IsTrue(library.OperationAdmission.IsActive, "必須公開の実終端までLを保持します。");
                published++;
            }
            try
            {
                Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable busy));
                using (busy)
                {
                    SelectedChartMutationResult rejected = await owner.ApplyEncodingAsync(new SelectedChartEncodingRequest([target], requestedEncoding));
                    Assert.IsFalse(rejected.Succeeded);
                    Assert.IsTrue(rejected.Busy);
                    Assert.IsNull(rejected.Failure, "使用中の拒否を汎用の失敗にしません。");
                    using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                    Assert.IsFalse(read.Table<LR2SongDBExtended.maintenance>().Any(row => row.path == path));
                }
                Assert.IsTrue((await owner.ApplyEncodingAsync(new SelectedChartEncodingRequest([target], requestedEncoding))).Succeeded);
                using (LR2SongDBExtended read = gateway.OpenSongDbReadOnly())
                {
                    LR2SongDBExtended.maintenance row = read.Table<LR2SongDBExtended.maintenance>().Single(row => row.path == path);
                    Assert.AreEqual(requestedEncoding, row.encoding);
                    Assert.AreEqual(resourcesOnly ? 1 : 0, MaintenanceStorageMapping.ToCommon(row).WavFilesExisting);
                    Assert.IsTrue(row.is_encoding_fixed);
                }
                ChartFile current = library.BmsCharts.Single();
                Assert.AreEqual("encoding", current.RawTitle);
                Assert.AreEqual(chart.Md5, current.Md5);
                Assert.AreEqual(chart.Sha256, current.Sha256);
                Assert.AreEqual(resourcesOnly ? 100 : (int?)null, current.WAVHealth);
                Assert.IsNull(current.Resources);
                Assert.IsFalse(library.GetResourceHealthIndexSnapshotForView("encoding-after").GetProjection(current).HasIssues);
                Assert.AreEqual(1, published);
                Assert.IsFalse(library.OperationAdmission.IsActive);
            }
            finally { library.RequestShutdown("encoding-entry-test"); }

        });
    }

    /// <summary>保留だけ・所持混在でBig5の明示再復号と現指定の確定を実ownerからSQLiteまで確認します。保留pathのINSERT/UPDATE拒否で同値を含む無書込みと既存sentinel不変を観測し、現在項目・既存表示行・推定入力・配置・所属を確認します。所持保存失敗では両方の現在値とDBを保持し、成功公開を行いません。</summary>
    [TestMethod]
    [DataRow(true, false, "existing", false)]
    [DataRow(false, false, "absent", false)]
    [DataRow(true, true, "different_hash", false)]
    [DataRow(false, true, "existing", false)]
    [DataRow(true, false, "absent", false)]
    [DataRow(false, false, "different_hash", false)]
    [DataRow(true, true, "existing", true)]
    public async Task ApplyEncoding_RealStoreUpdatesSelectedPendingEntriesWithoutChangingPlacement(bool decode, bool includeOwned, string storedState, bool ownedSaveFails)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Pending");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            const string title = "繁體中文譜面 title";
            const string artist = "作曲者 artist";
            string pendingPath = Path.Combine(source, "pending.bms");
            File.WriteAllText(pendingPath, "#TITLE " + title + "\n#ARTIST " + artist + "\n#WAV01 tone.wav\n#00111:01\n", System.Text.Encoding.GetEncoding("big5"));
            ChartFile parsed = BmsChartFileParser.ApplyEncoding(ChartFileContentReader.ReadSnapshot(pendingPath),
                PackageChartEntry.FromPath(pendingPath).Chart, "big5");
            ResourceHealthMaintenanceSnapshot initial = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(parsed) with
            { Encoding = decode ? "utf-8" : "big5", EncodingFixed = false };
            ChartFile pending = ChartFileProjection.WithMaintenance(parsed, initial);
            if (decode) { pending = pending with { Title = "before", RawTitle = "before" }; }
            var entry = PackageChartEntry.FromChart(pending);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
            ResourceHealthMaintenanceSnapshot original = entry.GetOriginalResourceHealth();
            Assert.AreEqual(0, original.GetWavHealth());
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = pendingPath;
            entry.ApplyCurrentChart(entry.Chart with { InstallDestinationSuggestions = [destination] });
            entry.ApplyInstallDestinationMetadata(destination, "配置先", "配置先作者");
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(destination, ["tone.wav"]);
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], package, cache);
            ResourceHealthMaintenanceSnapshot currentHealth = entry.Chart.ResourceHealthMaintenanceSnapshot with
            { Encoding = decode ? "utf-8" : "big5", EncodingFixed = false };
            entry.ApplyCurrentChart(ChartFileProjection.WithMaintenance(entry.Chart, currentHealth));
            entry.ReplaceResourceHealthProjection(currentHealth, BmsLibraryMaintenanceService.BuildResourceHealthWarnings(currentHealth), entry.ResourcePlacement);
            ChartFile before = entry.Chart;
            Assert.AreEqual(100, before.WAVHealth);
            ChartResourcePlacement placement = entry.ResourcePlacement;
            LibraryChartRow row = new MainChartRowProjectionOwner().CreatePackageRow(null, entry);
            string ownedPath = Path.Combine(root, "owned.bms");
            File.Copy(pendingPath, ownedPath);
            ChartFile owned = ChartFileProjection.WithMaintenance(parsed with { Path = ownedPath }, initial with { Path = ownedPath });
            if (decode) { owned = owned with { Title = "before", RawTitle = "before" }; }
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = includeOwned ? [owned] : [], BmsonCharts = [], ChartPackagesPending = [package] };
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.CreateTable<LR2SongDBExtended.install>();
                db.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
            });
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(library.BmsCharts);
            ResourceHealthMaintenanceSnapshot stored = initial with
            {
                Hash = storedState == "different_hash" ? new string('f', 32) : initial.Hash.ToUpperInvariant(),
                WavFilesDefined = 3,
                WavFilesExisting = 1,
                BgaFilesDefined = 2,
                BgaFilesExisting = 0,
                MovieFilesDefined = 5,
                MovieFilesExisting = 4,
                StagefileDefined = true,
                StagefileExisting = false,
                BannerDefined = true,
                BannerExisting = true,
                BackbmpDefined = false,
                BackbmpExisting = null,
                FilesWarningIgnored = true,
                Lr2WarningFlags = (int)Lr2CompatibilityWarningFlags.ResourcePathTooLong,
                Lr2ResourceMaxRelativeCp932Bytes = 300,
                Lr2ResourceHasParentTraversal = true
            };
            if (storedState != "absent") { gateway.UpsertMaintenanceInfos([stored]); }
            ChartFile? ownedBefore = includeOwned ? library.BmsCharts.Single() : null;
            string pendingSqlPath = pendingPath.Replace("'", "''", StringComparison.Ordinal);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.Execute($"CREATE TRIGGER reject_pending_maintenance_insert BEFORE INSERT ON maintenance WHEN NEW.path = '{pendingSqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending insert'); END;");
                db.Execute($"CREATE TRIGGER reject_pending_maintenance_update BEFORE UPDATE ON maintenance WHEN NEW.path = '{pendingSqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending update'); END;");
                db.Execute($"CREATE TRIGGER reject_pending_song_insert BEFORE INSERT ON song WHEN NEW.path = '{pendingSqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending song insert'); END;");
                db.Execute($"CREATE TRIGGER reject_pending_song_update BEFORE UPDATE ON song WHEN NEW.path = '{pendingSqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending song update'); END;");
                if (ownedSaveFails)
                {
                    db.Execute("CREATE TRIGGER reject_owned_maintenance_insert BEFORE INSERT ON maintenance BEGIN SELECT RAISE(ABORT, 'owned save failed'); END;");
                }
            });
            var targets = new List<ChartOperationTarget>
            {
                new(before, null, ChartOperationSourceScope.PendingPackage, false, true, false,
                    ChartOperationCapabilities.RunBmsEncodingFix, entry)
            };
            if (includeOwned)
            {
                targets.Add(new(library.BmsCharts.Single(), null, ChartOperationSourceScope.Library, true, false, false,
                    ChartOperationCapabilities.RunBmsEncodingFix));
            }
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                new ChartMutationActivityOwner(), new RecordingPresentation(), AcceptedMessageDialogs(),
                AcceptedMessageDialogs(), new BmsLibrarySelectedChartMutationStore());
            int published = 0;
            owner.WorkflowChanged += (_, args) => { if (args is SelectedChartMutationAppliedEventArgs) { published++; } };
            try
            {
                SelectedChartMutationResult result = await owner.ApplyEncodingAsync(new SelectedChartEncodingRequest(targets, decode ? "big5" : string.Empty));
                using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                LR2SongDBExtended.maintenance? saved = read.Table<LR2SongDBExtended.maintenance>().SingleOrDefault(value => value.path == pendingPath);
                Assert.AreEqual(storedState == "absent" ? null : stored, saved == null ? null : MaintenanceStorageMapping.ToCommon(saved),
                    "保留の保存行は新設せず、別内容や同値の既存行も変更しません。");
                if (ownedSaveFails)
                {
                    Assert.IsFalse(result.Succeeded);
                    Assert.AreEqual(before.RawTitle, entry.Chart.RawTitle);
                    Assert.AreEqual(before.RawArtist, entry.Chart.RawArtist);
                    Assert.AreEqual(before.EncodingName, entry.Chart.EncodingName);
                    Assert.IsFalse(entry.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                    Assert.AreEqual(before.RawTitle, row.Chart.RawTitle);
                    Assert.AreSame(original, entry.GetOriginalResourceHealth());
                    Assert.AreSame(placement, entry.ResourcePlacement);
                    Assert.AreSame(ownedBefore, library.BmsCharts.Single());
                    Assert.IsNotNull(ownedBefore);
                    Assert.AreEqual(ownedBefore.RawTitle, read.Table<LR2SongDB.song>().Single().title);
                    Assert.IsFalse(read.Table<LR2SongDBExtended.maintenance>().Any(value => value.path == ownedPath));
                    Assert.AreEqual(0, published);
                    return;
                }
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                Assert.AreEqual(1, published);
                ChartFile current = entry.Chart;
                Assert.AreEqual(title, current.RawTitle);
                Assert.AreEqual("big5", current.EncodingName);
                Assert.AreEqual(artist, current.RawArtist);
                Assert.AreEqual(title, row.Chart.RawTitle);
                Assert.AreEqual(artist, row.Chart.RawArtist);
                Assert.AreEqual("big5", row.Chart.EncodingName);
                Assert.IsTrue(row.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                InstallEstimationMetadataProfile profile = PackageInstallEstimationSnapshotBuilder.BuildTargetMetadataProfile([entry]);
                Assert.AreEqual(title, profile.DominantPairDisplayTitle);
                Assert.AreEqual(artist, profile.DominantPairDisplayArtist);
                Assert.IsTrue(current.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                Assert.AreEqual(0, entry.GetOriginalResourceHealth().GetWavHealth());
                Assert.AreEqual("big5", entry.GetOriginalResourceHealth().Encoding);
                Assert.IsTrue(entry.GetOriginalResourceHealth().EncodingFixed);
                Assert.AreSame(placement, entry.ResourcePlacement);
                Assert.AreEqual(before.WAVHealth, current.WAVHealth);
                CollectionAssert.AreEqual(before.Warnings.ToArray(), current.Warnings.ToArray());
                Assert.AreEqual(before.InstallDestination, current.InstallDestination);
                CollectionAssert.AreEqual(before.InstallDestinationSuggestions.ToArray(), current.InstallDestinationSuggestions.ToArray());
                Assert.AreSame(package, library.ChartPackagesPending.Single());
                Assert.AreSame(entry, package.ChartEntries.Single());
                Assert.IsNull(current.Token);
                Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
                Assert.AreEqual(includeOwned ? 1 : 0, library.BmsCharts.Count);
                Assert.AreEqual(includeOwned ? 1 : 0, read.Table<LR2SongDB.song>().Count());
                Assert.AreEqual(pendingPath, read.Table<LR2SongDBExtended.install>().Single().path);
                if (includeOwned)
                {
                    Assert.AreEqual(title, library.BmsCharts.Single().RawTitle);
                    Assert.IsTrue(library.BmsCharts.Single().ResourceHealthMaintenanceSnapshot.EncodingFixed);
                    LR2SongDBExtended.maintenance ownedSaved = read.Table<LR2SongDBExtended.maintenance>().Single(value => value.path == ownedPath);
                    Assert.AreEqual("big5", ownedSaved.encoding);
                    Assert.IsTrue(ownedSaved.is_encoding_fixed);
                    Assert.AreEqual(title, read.Table<LR2SongDB.song>().Single().title);
                }
            }
            finally { library.RequestShutdown("pending-encoding-test"); }

        });
    }

    /// <summary>実DBファイルを利用不能にした状態でも、保留のBig5指定と続く音源の追加・削除の再調査が成功し、同じ項目と生成済み行の復号値・固定印を保持します。DBファイルを新設しないことを観測して、空の保存要求を失敗にする経路を検出します。</summary>
    [TestMethod]
    public async Task ApplyEncoding_AndPendingResourceRescanKeepBig5WithoutDatabase()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string? root = Path.GetDirectoryName(songDbPath);
            Assert.IsNotNull(root);
            string path = Path.Combine(root, "pending.bms");
            string audioPath = Path.Combine(root, "tone.wav");
            const string title = "繁體中文譜面 title";
            File.WriteAllText(path, "#TITLE " + title + "\n#ARTIST 作曲者 artist\n#WAV01 tone.wav\n#00111:01\n", System.Text.Encoding.GetEncoding("big5"));
            var entry = PackageChartEntry.FromPath(path);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = path;
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [], BmsonCharts = [], ChartPackagesPending = [package] };
            LibraryChartRow row = new MainChartRowProjectionOwner().CreatePackageRow(null, entry);
            ResourceHealthMaintenanceSnapshot original = entry.GetOriginalResourceHealth();
            var owner = new SelectedChartMutationWorkflowOwner(() => library, library.OperationAdmission,
                new ChartMutationActivityOwner(), new RecordingPresentation(), AcceptedMessageDialogs(),
                AcceptedMessageDialogs(), new BmsLibrarySelectedChartMutationStore());
            var resourceOwner = new MaintenanceRescanWorkflowOwner(
                (current, progress, token, capability, readFailures) => current.RescanAllOwnedChartMaintenance(progress, token, capability, readFailures),
                action => Task.Run(action), action => action(), dialogs: AcceptedMessageDialogs());
            resourceOwner.AttachLibrary(library);
            string unavailableDatabase = songDbPath + ".unavailable";
            File.Move(songDbPath, unavailableDatabase);
            try
            {
                var target = new ChartOperationTarget(entry.Chart, null, ChartOperationSourceScope.PendingPackage,
                    false, true, false, ChartOperationCapabilities.RunBmsEncodingFix, entry);
                SelectedChartMutationResult encodingResult = await owner.ApplyEncodingAsync(new SelectedChartEncodingRequest([target], "big5"));
                Assert.IsTrue(encodingResult.Succeeded, encodingResult.Failure?.ToString());
                Assert.AreEqual(title, entry.Chart.RawTitle);
                foreach (bool resourceExists in new[] { true, false })
                {
                    if (resourceExists) { File.WriteAllText(audioPath, "audio"); }
                    else { File.Delete(audioPath); }
                    Assert.IsTrue(ChartResourceHealthRequest.TryCreate([new ChartOperationTarget(entry.Chart, null,
                        ChartOperationSourceScope.PendingPackage, false, true, false,
                        ChartOperationCapabilities.RunResourceHealthCheck, entry)], out ChartResourceHealthRequest request));
                    SelectedChartResourceHealthWorkflowResult result = await resourceOwner.RequestSelectedAsync(request);
                    Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                    Assert.AreEqual(resourceExists ? 100 : 0, entry.Chart.WAVHealth);
                    Assert.AreEqual(resourceExists ? 100 : 0, row.WAVHealth);
                    Assert.AreEqual(title, row.Chart.RawTitle);
                    Assert.AreEqual("big5", row.Chart.EncodingName);
                    Assert.IsTrue(row.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                    Assert.AreEqual(original.GetWavHealth(), entry.GetOriginalResourceHealth().GetWavHealth());
                    Assert.AreEqual("big5", entry.GetOriginalResourceHealth().Encoding);
                    Assert.AreSame(entry, package.ChartEntries.Single());
                    Assert.IsFalse(File.Exists(songDbPath), "保留だけの操作はDBを開いて新設しません。");
                }
            }
            finally
            {
                File.Move(unavailableDatabase, songDbPath, overwrite: true);
                library.RequestShutdown("pending-without-database-test");
            }
        });
    }

    /// <summary>実storeからの移動拒否理由だけを記録し、確認・停止・物理処理は本番経路へ渡します。</summary>
    private sealed class RegisteredRootMoveDialogs : IBmsLibraryDialogService
    {
        internal List<string> Messages { get; } = [];

        public UiDialogDefaultResult Confirm(string messageBoxText, string caption, UiDialogButton button, UiDialogIcon icon,
            UiDialogDefaultResult defaultResult = UiDialogDefaultResult.None)
        {
            Messages.Add(messageBoxText);
            return UiDialogDefaultResult.OK;
        }

        internal List<BMSLibrary.OperationDialogMessage> Posted { get; } = [];

        public void Post(IReadOnlyList<BMSLibrary.OperationDialogMessage> messages, Func<bool> shouldSuppress) => Posted.AddRange(messages);
    }

    /// <summary>不変入力の準備だけを保留し、Dispatcherの応答と実行順序を検査します。</summary>
    private sealed class HeldPrepareStore(List<string> events) : RecordingStore(events)
    {
        internal TaskCompletionSource<bool> Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal IReadOnlyList<LibraryChartRef> PreparedInput { get; private set; } = [];

        public override LibraryChartRemovalPreflight PrepareLibraryChartRemoval(BMSLibrary library, IReadOnlyList<LibraryChartRef> charts)
        {
            PreparedInput = charts.ToArray();
            LibraryChartRemovalPreflight prepared = base.PrepareLibraryChartRemoval(library, PreparedInput);
            Reached.TrySetResult(true);
            // 同期store契約の背景処理だけを止め、試験側から確定または例外を渡します。
            Release.Task.GetAwaiter().GetResult();
            return prepared;
        }
    }

    /// <summary>背景の同期保存だけを保留し、UI応答と受付の実終端を観測します。</summary>
    private sealed class HeldEncodingStore : RecordingStore
    {
        internal TaskCompletionSource<bool> Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool RanOnDispatcher { get; private set; }
        internal int Attempts { get; private set; }

        public override void SetBMSFilesEncoding(BMSLibrary library, IReadOnlyList<ChartFile> bmsFiles,
            string encoding, IReadOnlyList<PackageChartEntry> pendingEntries)
        {
            Attempts++;
            RanOnDispatcher = TestUiDispatcherHost.Dispatcher.CheckAccess();
            Reached.TrySetResult(true);
            Release.Task.GetAwaiter().GetResult();
            base.SetBMSFilesEncoding(library, bmsFiles, encoding, pendingEntries);
        }
    }

}
