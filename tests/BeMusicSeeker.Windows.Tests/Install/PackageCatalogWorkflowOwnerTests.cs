using System.Collections.ObjectModel;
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
using static BeMusicSeeker.TestSupport.Components.PackageCatalogWorkflowOwnerTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Windows.Library")]
public sealed class PackageCatalogWorkflowOwnerTests
{
    /// <summary>管理入力の単独・選択・全解除は停止の実終端を待ち、同じLで競合要求を受付使用中の警告一回で拒否します（汎用の失敗にしません）。停止失敗・終了取消では入力bytesと主失敗を保ち、次の明示要求だけを受け付けます。</summary>
    /// <remarks>実owner→本番store→実SQLite/FSを動かし、停止portだけを制御します。管理外・導入済み・無関係な管理入力への削除拡大も検出します。</remarks>
    [TestMethod]
    // 同一test processの独立compositionが共通session markerを初期公開するfixture都合で非並列とします。本番の同一Lによる直列化と、下記のL競合判定は維持します。
    [DoNotParallelize]
    [DataRow("package", "success")]
    [DataRow("selection", "success")]
    [DataRow("all", "success")]
    [DataRow("package", "failure")]
    [DataRow("all", "cancel")]
    public async Task PendingRemoval_WaitsForStopAndRetainsInputOnFailure(string route, string outcome)
    {
        var databaseScope = new ApplicationDatabaseScope();
        using var caseWorkspace1 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(caseWorkspace1.RootDirectory, "bms-catalog-removal-" + Guid.NewGuid().ToString("N"));
        string managed = TempDirectoryPublisher.Get("catalog-removal");
        string unrelated = TempDirectoryPublisher.Get("catalog-unrelated");
        Directory.CreateDirectory(root);
        string chartPath = Path.Combine(managed, "chart.bms");
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes("#TITLE pending\n");
        File.WriteAllBytes(chartPath, bytes);
        string borrowed = Path.Combine(root, "borrowed.bms");
        string installed = Path.Combine(root, "installed.bms");
        File.WriteAllBytes(borrowed, bytes);
        File.WriteAllBytes(installed, bytes);
        File.WriteAllBytes(Path.Combine(unrelated, "keep.bms"), bytes);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var playback = new ControlledPlayback(() => { entered.TrySetResult(); return stop.Task; });
        Task<PackageCatalogMutationResult>? removal = null;
        TestBmsLibrary? library = null;
        try
        {
            string db = Path.Combine(root, "song.db");
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), db);
            gateway.EnsureAppOwnedSchema();
            gateway.EnsureLibraryStartupSchema();
            library = new TestBmsLibrary(databaseScope, db, null, null, new ResilientFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => null));
            var pending = ChartPackage.FromChartEntries([PackageChartEntry.FromPath(chartPath)]);
            pending.path = managed;
            var borrowedPackage = new ChartPackage { path = borrowed };
            library.ChartPackagesPending = new ObservableCollection<ChartPackage>([pending, borrowedPackage]);
            library.ChartPackagesInstalled = new ObservableCollection<ChartPackage>([new ChartPackage { path = installed }]);
            gateway.ApplyInstallTableMutation([], [pending, borrowedPackage]);
            var activity = new ChartMutationActivityOwner();
            FakeUiDialogService dialogs = AcceptedDialogs();
            var owner = new PackageCatalogWorkflowOwner(() => library, library.OperationAdmission, activity,
                dialogs, playback, mutation => Task.Run(mutation));
            bool suppressed = false;
            owner.MutationPhasePublished += (_, e) => suppressed = e.Phase == PackageCatalogMutationPhase.RefreshSuppressionStarted;
            var target = new ChartOperationTarget(pending.ChartEntries[0].Chart, null,
                ChartOperationSourceScope.PendingPackage, false, true, false, ChartOperationCapabilities.UpdateInstallDestination,
                packageEntry: pending.ChartEntries[0]);
            removal = route switch
            {
                "package" => owner.RemovePackageAsync(PackageCatalogSection.Pending, pending),
                "selection" => owner.RemoveSelectionAsync(PackageCatalogRemovalRequest.CreatePending([target])),
                _ => owner.ClearAllAsync(PackageCatalogSection.Pending)
            };
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, removal, "catalog-managed-stop");
            Assert.IsFalse(removal.IsCompleted);
            Assert.IsTrue(library.OperationAdmission.IsActive);
            Assert.IsTrue(activity.IsActive);
            Assert.IsTrue(suppressed);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(chartPath));
            PackageCatalogMutationResult competing = await owner.ClearAllAsync(PackageCatalogSection.Pending);
            Assert.IsFalse(competing.Succeeded, "競合要求を予約しません。");
            Assert.IsTrue(competing.Busy, "自分の実行中の明示要求は使用中として拒否します。");
            Assert.IsNull(competing.Failure);
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy, dialogs.Messages.Single().MessageBoxText);
            Exception? expected = outcome switch
            {
                "failure" => new IOException("stop failed"),
                "cancel" => new OperationCanceledException("shutdown"),
                _ => null
            };
            if (expected == null) { stop.SetResult(); }
            else { stop.SetException(expected); }
            PackageCatalogMutationResult result = await removal;
            Assert.AreEqual(expected == null, result.Succeeded);
            Assert.AreSame(expected, result.Failure);
            if (expected != null) { CollectionAssert.AreEqual(bytes, File.ReadAllBytes(chartPath)); }
            else
            {
                Assert.IsFalse(Directory.Exists(managed));
                Assert.AreEqual(route == "all" ? 0 : 1, library.ChartPackagesPending.Count);
                using LR2SongDBExtended verify = gateway.OpenSongDbReadOnly();
                Assert.AreEqual(route == "all" ? 0 : 1, verify.ExecuteScalar<int>("SELECT COUNT(1) FROM install;"));
            }
            Assert.AreEqual(1, library.ChartPackagesInstalled.Count);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(borrowed));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(installed));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(unrelated, "keep.bms")));
            Assert.IsFalse(library.OperationAdmission.IsActive);
            Assert.IsFalse(activity.IsActive);
            Assert.IsFalse(suppressed);
            playback.Stop = () => Task.CompletedTask;
            Assert.IsTrue((await owner.ClearAllAsync(PackageCatalogSection.Pending)).Succeeded);
            Assert.AreEqual(0, library.ChartPackagesPending.Count);
            Assert.IsFalse(Directory.Exists(managed));
        }
        finally
        {
            stop.TrySetResult();
            if (removal != null) { await removal; }
            library?.RequestShutdown("catalog-removal-test");
            TempDirectoryPublisher.TryDeleteManagedPath(managed);
            TempDirectoryPublisher.TryDeleteManagedPath(unrelated);
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>自動整理がOFFなら、単独・選択・全解除は再生を止めずに一覧とDBだけを更新して入力を残し、その後の手動削除だけが、保留と重ならない作業フォルダを消します。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("package")]
    [DataRow("selection")]
    [DataRow("all")]
    public async Task PendingRemoval_AutoCleanDisabledKeepsInputUntilManualCleanup(string route)
    {
        await using TemporaryCleanupFixture fixture = await TemporaryCleanupFixture.CreateAsync();
        ChartPackage removed = fixture.Library.ChartPackagesPending.Single(package => package.path == fixture.Removed);
        var target = new ChartOperationTarget(removed.ChartEntries[0].Chart, null, ChartOperationSourceScope.PendingPackage,
            false, true, false, ChartOperationCapabilities.UpdateInstallDestination, packageEntry: removed.ChartEntries[0]);
        PackageCatalogMutationResult result = await (route switch
        {
            "package" => fixture.Owner.RemovePackageAsync(PackageCatalogSection.Pending, removed),
            "selection" => fixture.Owner.RemoveSelectionAsync(PackageCatalogRemovalRequest.CreatePending([target])),
            _ => fixture.Owner.ClearAllAsync(PackageCatalogSection.Pending)
        });

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(0, fixture.StopCount, "入力を消さないため再生を止めません。");
        Assert.AreEqual(route == "all" ? 0 : 1, fixture.Library.ChartPackagesPending.Count);
        Assert.AreEqual(route == "all" ? 0 : 1, fixture.Gateway.LoadInstallPackages().Count);
        foreach (string folder in new[] { fixture.Removed, fixture.Kept, fixture.Active }) { Assert.IsTrue(File.Exists(Path.Combine(folder, "chart.bms")), folder); }

        await fixture.Owner.CleanUpTemporaryFilesAsync();

        Assert.AreEqual(1, fixture.StopCount);
        Assert.IsFalse(Directory.Exists(fixture.Removed));
        Assert.AreEqual(route != "all", Directory.Exists(fixture.Kept));
        Assert.IsTrue(Directory.Exists(fixture.Active), "保留から外したと記録していない現在のフォルダは処理中かもしれないため残します。");
        Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.TempDirectory_cleanup_done_format, route == "all" ? 2 : 1),
            fixture.Dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>手動削除は確認の前から終端まで受付Lを保持し、解放後に結果を一回だけ案内します。取消と停止失敗では何も消さず、終了要求の後は案内しません。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("success")]
    [DataRow("nothing")]
    [DataRow("cancel")]
    [DataRow("stop-failure")]
    [DataRow("shutdown")]
    public async Task TemporaryFileCleanup_HoldsAdmissionUntilTerminal(string outcome)
    {
        await using TemporaryCleanupFixture fixture = await TemporaryCleanupFixture.CreateAsync();
        if (outcome != "nothing")
        {
            Assert.IsTrue((await fixture.Owner.RemovePackageAsync(PackageCatalogSection.Pending,
                fixture.Library.ChartPackagesPending.Single(package => package.path == fixture.Removed))).Succeeded);
        }
        var confirmation = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Dialogs.PendingConfirmation = confirmation;
        fixture.Playback.Stop = () => { entered.TrySetResult(); return stop.Task; };
        ChartFileOperationSynchronizer admission = fixture.Library.OperationAdmission;
        Task cleanup = fixture.Owner.CleanUpTemporaryFilesAsync();
        try
        {
            Assert.AreEqual(MessageBoxResult.Cancel, fixture.Dialogs.ConfirmationRequest!.DefaultResult);
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.TempDirectory_cleanup_confirm, fixture.Dialogs.ConfirmationRequest.MessageBoxText);
            Assert.IsTrue(admission.IsActive, "確認の間も受付を保持します。");
            confirmation.SetResult(UiDialogResult.FromMessageBoxResult(outcome == "cancel" ? MessageBoxResult.Cancel : MessageBoxResult.OK));
            if (outcome is "success" or "stop-failure" or "shutdown")
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, cleanup, "temporary-cleanup-stop");
                Assert.IsTrue(admission.IsActive);
                Assert.IsTrue(File.Exists(Path.Combine(fixture.Removed, "chart.bms")), "停止の終端前に消しません。");
                if (outcome == "shutdown") { admission.CloseAdmission(); }
                if (outcome == "stop-failure") { stop.SetException(new IOException("stop failed")); }
                else { stop.SetResult(); }
            }
            await cleanup;
        }
        finally { confirmation.TrySetCanceled(); stop.TrySetResult(); }

        Assert.IsFalse(admission.IsActive);
        Assert.AreEqual(outcome is "nothing" or "cancel" or "stop-failure", Directory.Exists(fixture.Removed));
        Assert.IsTrue(Directory.Exists(fixture.Kept));
        string? expected = outcome switch
        {
            "success" => string.Format(BeMusicSeeker.Properties.Resources.TempDirectory_cleanup_done_format, 1),
            "nothing" => BeMusicSeeker.Properties.Resources.TempDirectory_cleanup_none,
            "stop-failure" => string.Format(BeMusicSeeker.Properties.Resources.TempDirectory_cleanup_failed_format, "stop failed"),
            _ => null
        };
        CollectionAssert.AreEqual(expected == null ? Array.Empty<string>() : [expected], fixture.Dialogs.Messages.Select(message => message.MessageBoxText).ToArray());
    }

    /// <summary>受付の使用中、ライブラリの未構成、保留の復元前は、確認を出さずに理由を一回案内し、何も消しません。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("busy")]
    [DataRow("no-library")]
    [DataRow("not-restored")]
    public async Task TemporaryFileCleanup_RejectsBeforeConfirmation(string reason)
    {
        await using TemporaryCleanupFixture fixture = await TemporaryCleanupFixture.CreateAsync(restore: reason != "not-restored", hasLibrary: reason != "no-library");
        TempDirectoryPublisher.ReleaseWorkFolder(fixture.Removed);
        IDisposable? held = null;
        if (reason == "busy") { Assert.IsTrue(fixture.Library.OperationAdmission.TryEnter(out held)); }
        using (held) { await fixture.Owner.CleanUpTemporaryFilesAsync(); }

        Assert.IsNull(fixture.Dialogs.ConfirmationRequest);
        Assert.AreEqual(reason == "busy" ? BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy : BeMusicSeeker.Properties.Resources.TempDirectory_cleanup_not_ready,
            fixture.Dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(File.Exists(Path.Combine(fixture.Removed, "chart.bms")));
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>自動整理をOFFにした実ライブラリと、現在のセッションの三つの作業フォルダ（外す保留・残す保留・処理中）を所有します。</summary>
    private sealed class TemporaryCleanupFixture : IAsyncDisposable
    {
        private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        internal string Removed { get; } = CreateWork("cleanup-removed");
        internal string Kept { get; } = CreateWork("cleanup-kept");
        internal string Active { get; } = CreateWork("cleanup-active");
        internal int StopCount { get; private set; }
        internal ControlledPlayback Playback { get; }
        internal FakeUiDialogService Dialogs { get; } = AcceptedDialogs();
        internal BmsLibraryDbGateway Gateway { get; }
        internal TestBmsLibrary Library { get; }
        internal PackageCatalogWorkflowOwner Owner { get; }

        private TemporaryCleanupFixture(ApplicationDatabaseScope databaseScope, BeMusicSeeker.Properties.Settings settings, bool hasLibrary)
        {
            string database = workspace.GetPath("song.db");
            Gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), database);
            Gateway.EnsureAppOwnedSchema();
            Gateway.EnsureLibraryStartupSchema();
            Gateway.ApplyInstallTableMutation([], [new ChartPackage { path = Removed }, new ChartPackage { path = Kept }]);
            Library = new TestBmsLibrary(databaseScope, database, null, null, new ResilientFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => null), () => BmsLibraryOptionsSnapshot.CreateCurrent(settings), settings: settings);
            Playback = new ControlledPlayback(() => { StopCount++; return Task.CompletedTask; });
            Owner = new PackageCatalogWorkflowOwner(() => hasLibrary ? Library : null, Library.OperationAdmission, new ChartMutationActivityOwner(),
                Dialogs, Playback, mutation => Task.Run(mutation));
        }

        internal static async Task<TemporaryCleanupFixture> CreateAsync(bool restore = true, bool hasLibrary = true)
        {
            var databaseScope = new ApplicationDatabaseScope();
            Settings settings = TestBmsFactory.CreateRootSettings([]);
            settings.AutoCleanTempDirectory = false;
            var fixture = new TemporaryCleanupFixture(databaseScope, settings, hasLibrary);
            if (!restore) { return fixture; }
            try
            {
                using var gate = new SemaphoreSlim(1, 1);
                var startup = new StartupLibraryInitializationWorkflowOwner(databaseScope, new BmsDatabaseLoadOptions(true, true, true), gate);
                using StartupRequiredOperationLease accepted = startup.AcquireRequiredOperation(fixture.Library.OperationAdmission,
                    fixture.Library.Lr2Synchronization.PlaylistOperationAdmission);
                await fixture.Library.RestorePendingPackagesUnderAdmissionAsync(accepted.Capability, BmsLibraryOptionsSnapshot.CreateCurrent(settings));
                Assert.AreEqual(2, fixture.Library.ChartPackagesPending.Count);
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }

        private static string CreateWork(string purpose)
        {
            string folder = TempDirectoryPublisher.Get(purpose);
            File.WriteAllText(Path.Combine(folder, "chart.bms"), PendingRestoreInput.Chart(purpose));
            return folder;
        }

        public ValueTask DisposeAsync()
        {
            Library.RequestShutdown("temporary-cleanup-test");
            foreach (string folder in new[] { Removed, Kept, Active }) { TempDirectoryPublisher.TryDeleteManagedPath(folder); }
            workspace.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
