using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;


public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>URLの未受理cleanupが失敗しても、独立した実再走査の終端前にClose・撤去へ進まず、元要求の故障と終了診断を保持します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public async Task WindowClose_UrlCleanupFailureStillJoinsIndependentWorker(bool uninstall)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        MainWindowViewModel viewModel = MainWindowViewModelTestFactory.Create();
        ApplicationDatabaseScope databaseScope = MainWindowViewModelTestFactory.GetComposition(viewModel).DatabaseScope;
        string root = Path.Combine(migrationWorkspace.RootDirectory, "PlaylistFailedShutdownJoin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string songPath = Path.Combine(root, "song.db");
        using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(songPath)) { }
        var cleanupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWorker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var diagnostic = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupFailure = new IOException("shutdown-cleanup-failure-marker");
        var events = new ConcurrentQueue<string>();
        var library = new TestBmsLibrary(databaseScope, songPath);
        var maintenance = new ChartMaintenanceWorkflowOwner(
            (_, _, _, _, _) =>
            {
                workerEntered.TrySetResult();
                releaseWorker.Task.GetAwaiter().GetResult();
                events.Enqueue("worker-terminal");
                return new MaintenanceWorkflowResult();
            },
            action => Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default),
            action => action(), dialogs: new RecordingPlaylistUrlDialogService());
        maintenance.AttachLibrary(library);
        Uri uri = new("https://example.invalid/rejected.bms");
        var gateway = new RecordingPlaylistUrlDownloadGateway(root)
        {
            BeforeDelete = () => { cleanupEntered.TrySetResult(); releaseCleanup.Task.GetAwaiter().GetResult(); },
            DeleteFailure = cleanupFailure
        };
        gateway.AddResponse(uri, () => new AppHttpResponse(uri, new MemoryStream([1, 2, 3], writable: false)));
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = true, ScanBmsFilesOnStartup = true },
            new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), ownedInstallSink: _ => false, dialogService: dialogs);
        ShellShutdownWorkflowOwner owner = ShellShutdownTestSupport.CreateDirectOwner(viewModel,
            playlistWorkspace: workspace, maintenanceRescanWorkflow: maintenance, restartFailureDialogs: dialogs,
            requestApplicationShutdown: () => events.Enqueue("exit"),
            logShutdownWarning: message => { if (message.Contains("playlist_url_shutdown_failed", StringComparison.Ordinal)) { diagnostic.TrySetResult(message); } });
        owner.AttachLibrary(library);
        Task request = workspace.RunSinglePlaylistUrlAsync(uri);
        Task? terminal = null;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(cleanupEntered.Task, request, "failed URL cleanup entered");
            Assert.IsTrue((await maintenance.RequestStartAsync()).Started);
            await workerEntered.Task;
            if (uninstall)
            {
                Assert.IsTrue(await owner.RequestApplicationDataUninstallAsync(new ApplicationDataUninstallWorkflowOwner(dialogs,
                    new OrderedShutdownUninstallStore(databaseScope, events)), songPath));
            }
            Task<ShellShutdownWorkflowCompletionReceipt> close = owner.RequestWindowCloseAsync();
            terminal = CompleteCloseAsync(close);
            Assert.IsFalse(close.IsCompleted);
            releaseCleanup.TrySetResult();
            AggregateException failure = await Assert.ThrowsExactlyAsync<AggregateException>(() => request);
            CollectionAssert.Contains(failure.Flatten().InnerExceptions, cleanupFailure);
            await TestUiDispatcherHost.AwaitNotificationAsync(diagnostic.Task, terminal, "URL shutdown failure diagnostic");
            StringAssert.Contains(await diagnostic.Task, cleanupFailure.Message);
            Assert.IsFalse(close.IsCompleted, "URL故障後も独立workerを待ち続けます。");
            Assert.IsFalse(terminal.IsCompleted);
            CollectionAssert.AreEqual(Array.Empty<string>(), events.ToArray());
            releaseWorker.TrySetResult();
            await terminal;
            CollectionAssert.AreEqual(uninstall ? new[] { "worker-terminal", "drop", "exit" } : new[] { "worker-terminal", "exit" }, events.ToArray());
        }
        finally
        {
            releaseCleanup.TrySetResult(); releaseWorker.TrySetResult();
            try { await request; } catch (AggregateException failure) when (failure.Flatten().InnerExceptions.Contains(cleanupFailure)) { }
            await maintenance.WaitForIdleAsync();
            if (terminal != null) { await terminal; }
            viewModel.SettingDialog.Dispose();
            Directory.Delete(root, true);
        }

        async Task CompleteCloseAsync(Task<ShellShutdownWorkflowCompletionReceipt> close)
        {
            await close;
            await owner.CompleteTerminalShutdownAsync();
            owner.RequestTerminalApplicationShutdown();
        }
    }

    private sealed class OrderedShutdownUninstallStore(ApplicationDatabaseScope databaseScope, ConcurrentQueue<string> events) : IApplicationDataUninstallStore
    {
        public void Uninstall(string songDbPath)
        {
            events.Enqueue("drop");
            new Lr2ApplicationDataUninstallStore(databaseScope).Uninstall(songDbPath);
        }
    }

    /// <summary>未受理入力の回収中は後着セルの実取得を拒否して一回警告します。Closeは受付を閉じて新しい案内を抑止し、先行の実回収まで待ちます。</summary>
    [TestMethod]
    public async Task WindowClose_JoinsEarlierCleanupAndDisallowsLaterAcquisition()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        MainWindowViewModel viewModel = MainWindowViewModelTestFactory.Create();
        ApplicationDatabaseScope databaseScope = MainWindowViewModelTestFactory.GetComposition(viewModel).DatabaseScope;
        string root = Path.Combine(migrationWorkspace.RootDirectory, "PlaylistCleanupJoin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var cleanupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Uri firstUri = new("https://example.invalid/first.bms");
        Uri secondUri = new("https://example.invalid/second.bms");
        var gateway = new RecordingPlaylistUrlDownloadGateway(root);
        gateway.BeforeDelete = () =>
        {
            cleanupEntered.TrySetResult();
            releaseCleanup.Task.GetAwaiter().GetResult();
        };
        gateway.AddResponse(firstUri, () => new AppHttpResponse(firstUri, new MemoryStream([1, 2, 3], writable: false)));
        var browser = new List<Uri>();
        bool autoInstall = true;
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = autoInstall, ScanBmsFilesOnStartup = true },
            new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), ownedInstallSink: _ => false,
            browserSink: browser.Add, dialogService: dialogs);
        PlaylistDetailRow row = new PlaylistDetailSourceRow(CreatePlaylistEntry(new string('a', 32), secondUri.AbsoluteUri),
            resolvedChart: null).CreateViewRow();
        ShellShutdownWorkflowOwner owner = ShellShutdownTestSupport.CreateDirectOwner(viewModel, playlistWorkspace: workspace);
        Task first = workspace.RunSinglePlaylistUrlAsync(firstUri);
        var operations = new List<Task> { first };
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(cleanupEntered.Task, first, "URL cleanup");
            Assert.IsFalse(workspace.IsPlaylistUrlDownloadRunning);
            Assert.IsFalse(workspace.CanStartPlaylistUrlAcquisition);
            Task second = workspace.RunSinglePlaylistUrlAsync(row, isDiffUrl: false);
            operations.Add(second);
            await second.WaitAsync(TestContext.CancellationToken);
            Assert.HasCount(2, dialogs.Messages);
            Assert.AreEqual(Resources.Warn_PackageInstallUnavailable, dialogs.Messages[0].MessageBoxText);
            UiMessageRequest warning = dialogs.Messages[1];
            Assert.AreEqual(Resources.Warn_LibraryOperationBusy, warning.MessageBoxText);
            Assert.AreEqual(MessageBoxImage.Exclamation, warning.Icon);
            Assert.AreEqual(Resources.Warning, warning.Caption);
            Assert.IsEmpty(browser);

            PlaylistUrlContextMenuAvailability availability = workspace.CapturePlaylistUrlContextMenuAvailability(row, [row]);
            Assert.IsTrue(availability.CanOpenUrl);
            Assert.IsFalse(availability.CanFindExternalPackage);
            autoInstall = false;
            Task rightClick = workspace.RunPlaylistUrlActionAsync([row], isDiffUrl: false);
            Task cell = workspace.RunSinglePlaylistUrlAsync(row, isDiffUrl: false);
            operations.Add(rightClick);
            operations.Add(cell);
            await Task.WhenAll(rightClick, cell).WaitAsync(TestContext.CancellationToken);
            CollectionAssert.AreEqual(new[] { secondUri, secondUri }, browser);
            CollectionAssert.AreEqual(new[] { firstUri }, gateway.RequestedUris);
            Assert.HasCount(2, dialogs.Messages);

            Task close = owner.RequestWindowCloseAsync();
            operations.Add(close);
            Assert.IsFalse(first.IsCompleted);
            Assert.IsFalse(close.IsCompleted);
            autoInstall = true;
            Task closingAcquisition = workspace.RunSinglePlaylistUrlAsync(row, isDiffUrl: false);
            autoInstall = false;
            Task closingBrowser = workspace.RunSinglePlaylistUrlAsync(row, isDiffUrl: false);
            operations.Add(closingAcquisition);
            operations.Add(closingBrowser);
            await Task.WhenAll(closingAcquisition, closingBrowser).WaitAsync(TestContext.CancellationToken);
            Assert.HasCount(2, dialogs.Messages);
            CollectionAssert.AreEqual(new[] { firstUri }, gateway.RequestedUris);
            CollectionAssert.AreEqual(new[] { secondUri, secondUri }, browser);

            releaseCleanup.TrySetResult();
            await first.WaitAsync(TestContext.CancellationToken);
            await close.WaitAsync(TestContext.CancellationToken);
            Assert.IsEmpty(Directory.EnumerateFiles(root).ToArray());
        }
        finally
        {
            releaseCleanup.TrySetResult();
            try
            {
                await Task.WhenAll(operations);
            }
            finally
            {
                viewModel.SettingDialog.Dispose();
                Directory.Delete(root, true);
            }
        }

    }

}
