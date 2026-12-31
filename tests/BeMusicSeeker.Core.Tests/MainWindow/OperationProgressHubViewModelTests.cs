using System.Collections.Concurrent;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Update;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Net;

namespace BeMusicSeeker.Tests;


/// <remarks>Hubの入力通知と行への投影を直接検査します。導入・再走査・フォルダ変更とURL取得のケースだけは実workflowの通知接続と終端を通し、Windowへの表示接続はMainWindowProgressStatusBarWpfTestsが分担します。</remarks>
[TestClass]
public sealed class OperationProgressHubViewModelTests
{
    /// <summary>親の譜面件数と、一つの共有転送・同名別転送・探索の実作業を独立して表示し、段階変更や終端で古い行を残す誤りを検出します。</summary>
    [TestMethod]
    public void PlaylistCollectionRows_ShowOnlyActiveWorkAndKeepTransferUnitsSeparateFromChartCounts()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        const long Mib = 1_048_576;
        List<PlaylistCollectionActivity> activities =
        [
            new("shared", PlaylistCollectionStage.Download, "mirror-a", "song.zip", 3 * Mib, 8 * Mib),
            new("other", PlaylistCollectionStage.Download, "mirror-b", "song.zip", 2 * Mib),
            new("chart", PlaylistCollectionStage.Lookup, "catalog", "chart.bms")
        ];
        var status = new PlaylistUrlDownloadStatusSnapshot(true, 7, 2, "", true, PlaylistUrlAcquisitionKind.ExternalPackageLookup, activities);
        activities.Clear();
        hub.UpdatePlaylistUrlDownloadStatus(status);
        OperationProgressRow parent = hub.Rows.Single();
        Assert.AreEqual(string.Format(Resources.Playlist_external_package_lookup_progress_label_format, 2, 7), parent.Label);
        Assert.AreEqual(2d, parent.Value);
        Assert.AreEqual(7d, parent.Maximum);
        Assert.AreEqual(OperationProgressAction.CancelUrlDownload, parent.Action);

        IReadOnlyList<OperationProgressRow> rows = hub.PlaylistCollectionRows;
        Assert.AreEqual(3, rows.Count);
        Assert.IsTrue(rows.All(row => row.ParentKey == parent.Key && !row.CanCancel));
        OperationProgressRow shared = rows.Single(row => row.Detail.Contains("mirror-a"));
        StringAssert.Contains(shared.Detail, "song.zip");
        Assert.AreEqual(string.Format(Resources.Playlist_collection_download_known, 3, 8), shared.Label);
        Assert.IsFalse(shared.IsIndeterminate);
        Assert.AreEqual((double)(3 * Mib), shared.Value);
        Assert.AreEqual((double)(8 * Mib), shared.Maximum);
        OperationProgressRow unknown = rows.Single(row => row.Detail.Contains("mirror-b"));
        StringAssert.Contains(unknown.Detail, "song.zip");
        Assert.IsTrue(unknown.IsIndeterminate);
        Assert.AreEqual(string.Format(Resources.Playlist_collection_download_unknown, 2), unknown.Label);
        OperationProgressRow lookup = rows.Single(row => row.Detail.Contains("chart.bms"));
        Assert.AreEqual(Resources.Playlist_collection_lookup, lookup.Label);

        hub.UpdatePlaylistUrlDownloadStatus(new(true, 7, 4, "", false, PlaylistUrlAcquisitionKind.ExternalPackageLookup,
            [new("chart", PlaylistCollectionStage.Estimate, "", "chart.bms")]));
        OperationProgressRow estimate = hub.PlaylistCollectionRows.Single();
        Assert.AreEqual(lookup.Key, estimate.Key);
        Assert.AreEqual(Resources.Playlist_collection_estimate, estimate.Label);
        Assert.AreEqual("chart.bms", estimate.Detail);
        Assert.IsTrue(estimate.IsIndeterminate);
        Assert.IsFalse(hub.Rows.Single().CanCancel);
        hub.UpdatePlaylistUrlDownloadStatus(PlaylistUrlDownloadStatusSnapshot.Inactive);
        Assert.IsEmpty(hub.PlaylistCollectionRows);
        Assert.IsFalse(hub.HasRows);
    }

    /// <summary>
    /// 起動時の更新ZIPの取得を、実際の管理主体と実際の接続で一行へ投影する。転送の開始直後（最初の進捗通知の前）から受信0と合計・取消操作を示し、
    /// 受信量は後戻りせず、検証後は古い通知が届いても初期化待ちの行から戻らない。文言は新しい資源と入力値から作った期待値で比べる。
    /// </summary>
    [TestMethod]
    public async Task StartupUpdateProgress_ShowsTransferThenWaitingRowWithoutGoingBackwards()
    {
        const long total = 4096;
        using var rig = new StartupUpdateProgressRig(total);
        try
        {
            Assert.IsTrue(rig.Owner.Start(rig.Initialization.Task));
            await rig.PumpUntilAsync(() => rig.TransferEntered.Task.IsCompleted, rig.TransferEntered.Task);

            OperationProgressRow row = rig.GetRow()!;
            Assert.AreEqual(OperationProgressAction.CancelStartupUpdate, row.Action);
            Assert.AreEqual(0d, row.Value);
            Assert.AreEqual((double)total, row.Maximum);
            Assert.AreEqual(rig.TransferLabel(0, total), row.Label);
            Assert.AreEqual(rig.Asset.FileName, row.Detail);

            rig.Progress!.Report(new UpdateDownloadProgress(50, total));
            rig.Progress.Report(new UpdateDownloadProgress(30, total));
            rig.PumpPending();
            row = rig.GetRow()!;
            Assert.AreEqual(50d, row.Value, "後から届いた小さい受信量で行が戻ってはいけません。");
            Assert.AreEqual(rig.TransferLabel(50, total), row.Label);

            rig.Release();
            await rig.PumpUntilAsync(() => rig.GetRow()?.Label == BeMusicSeeker.Properties.Resources.Statusbar_progress_update_waiting_initialization);
            row = rig.GetRow()!;
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.Statusbar_progress_update_waiting_initialization, row.Label);
            Assert.AreEqual(OperationProgressAction.CancelStartupUpdate, row.Action);

            rig.Progress.Report(new UpdateDownloadProgress(60, total));
            rig.PumpPending();
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.Statusbar_progress_update_waiting_initialization, rig.GetRow()!.Label,
                "検証の後に古い通知が届いても、初期化待ちの行から戻ってはいけません。");
        }
        finally
        {
            await rig.FinishAsync();
        }
    }

    /// <summary>
    /// 取消を受け付けて取得を保持している間は、行を残して取消操作だけを外し、終端の後（取消と失敗のどちらでも）は行がなく、
    /// その後に古い通知が届いても復活しない。取消済みの行へ再び取消を出す誤りと、終端後に行が残る誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("cancelled")]
    [DataRow("failed")]
    public async Task StartupUpdateProgress_KeepsRowWithoutCancelUntilTerminalAndNeverRevives(string terminal)
    {
        const long total = 4096;
        using var rig = new StartupUpdateProgressRig(total);
        try
        {
            Assert.IsTrue(rig.Owner.Start(rig.Initialization.Task));
            await rig.PumpUntilAsync(() => rig.TransferEntered.Task.IsCompleted, rig.TransferEntered.Task);
            Assert.IsNotNull(rig.GetRow());

            if (terminal == "cancelled")
            {
                Assert.IsTrue(rig.Owner.RequestCancel());
                rig.PumpPending();
                OperationProgressRow row = rig.GetRow()!;
                Assert.AreEqual(OperationProgressAction.None, row.Action, "取消を受け付けた後は取消操作を外します。");
                Assert.IsFalse(row.CanCancel);
                Assert.IsNull(rig.Receipt, "取得を保持している間は終端を公開してはいけません。");
                rig.Release();
            }
            else
            {
                rig.Release(new InvalidOperationException("transfer failed"));
            }

            await rig.PumpUntilAsync(() => rig.Receipt != null);

            Assert.AreEqual(
                terminal == "cancelled" ? StartupUpdateWorkflowOutcome.Cancelled : StartupUpdateWorkflowOutcome.Failed,
                rig.Receipt!.Outcome);
            Assert.IsNull(rig.GetRow(), "終端の後に行を残してはいけません。");
            rig.Progress!.Report(new UpdateDownloadProgress(100, total));
            rig.PumpPending();
            Assert.IsNull(rig.GetRow(), "終端の後の古い通知で行が復活してはいけません。");
        }
        finally
        {
            await rig.FinishAsync();
        }
    }

    /// <summary>実際の更新の管理主体と進捗の行を接続し、UIへの配送を手で順に処理するための組立です。</summary>
    private sealed class StartupUpdateProgressRig : IDisposable
    {
        private readonly ConcurrentQueue<Action> queue = new();
        private TaskCompletionSource<bool> arrival = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<Exception?> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task worker = Task.CompletedTask;

        internal StartupUpdateProgressRig(long totalBytes)
        {
            Asset = new UpdateAssetInfo
            {
                FileName = "app.zip",
                Url = "https://example.test/app.zip",
                Sha256 = new string('a', 64),
                SizeBytes = totalBytes,
                IncludesChartInfoMetadata = false
            };
            var result = UpdateCheckResult.Available(
                new Version(2, 0, 0, 0), "1.0.0.0", "2.0.0.0", [Asset], "https://example.test/releases/v2.0.0.0");
            Hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
            Owner = new StartupUpdateWorkflowOwner(
                () => Task.FromResult(result),
                TransferAsync,
                _ => new FakePreparedUpdaterLaunch(),
                () => { },
                _ => { },
                action => worker = ConcurrencyProbe.StartDedicatedAsync(action),
                action =>
                {
                    queue.Enqueue(action);
                    Interlocked.Exchange(ref arrival, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously))
                        .TrySetResult(true);
                });
            Hub.AttachStartupUpdateProgressSource(Owner);
            Owner.PresentationRequested += request => request.Complete(Asset);
            Owner.FailurePresentationRequested += _ => Task.CompletedTask;
            Owner.BindShutdownPreparation(reason => Task.FromResult(new ShutdownPreparationResult(reason, 1L, false, 0)));
            Owner.TerminalPublished += published => Receipt = published;
        }

        internal UpdateAssetInfo Asset { get; }

        internal OperationProgressHubViewModel Hub { get; }

        internal StartupUpdateWorkflowOwner Owner { get; }

        internal TaskCompletionSource<StartupInitializationResult> Initialization { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource<bool> TransferEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal IProgress<UpdateDownloadProgress>? Progress { get; private set; }

        internal StartupUpdateWorkflowCompletionReceipt? Receipt { get; private set; }

        internal void Release(Exception? failure = null) => release.TrySetResult(failure);

        internal OperationProgressRow? GetRow() => Hub.Rows.SingleOrDefault(row => row.Key == "update");

        internal string TransferLabel(long received, long total) => string.Format(
            BeMusicSeeker.Properties.Resources.Statusbar_progress_update_download_format,
            FileSizeHelper.GetReadableFileSize(received),
            FileSizeHelper.GetReadableFileSize(total));

        /// <summary>この時点で配送を待っている処理を、受け付けた順に全て処理します。</summary>
        internal void PumpPending()
        {
            while (queue.TryDequeue(out Action? action))
            {
                action();
            }
        }

        /// <summary>
        /// 配送の依頼を受け付けた順に処理しながら、条件が満たされるのを待ちます。局所的な制限時間は付けません。
        /// 依頼を伴わずに満たされる条件には、起こすための合図を渡します。
        /// </summary>
        internal async Task PumpUntilAsync(Func<bool> condition, Task? wake = null)
        {
            while (true)
            {
                PumpPending();
                if (condition())
                {
                    // 合図より前に依頼されていた配送は、合図の時点で受け付け済みなので、最後に処理し切る。
                    PumpPending();
                    return;
                }
                // 依頼の到着の待ちは、空の確認より先に取得して、確認と待ちの間の到着を取りこぼさない。
                Task arrived = Volatile.Read(ref arrival).Task;
                if (!queue.IsEmpty)
                {
                    continue;
                }
                await Task.WhenAny(arrived, wake ?? arrived, worker);
                if (worker.IsCompleted)
                {
                    await worker;
                    PumpPending();
                    if (!condition())
                    {
                        throw new InvalidOperationException("The update workflow ended before the expected condition.");
                    }
                    return;
                }
            }
        }

        internal async Task FinishAsync()
        {
            Release();
            Owner.NotifyClosing();
            // 終端の受領は、手で処理する配送の中で確定するため、処理しながら作業と終端を待つ。
            await PumpUntilAsync(() => Owner.WaitForIdleAsync().IsCompleted && Owner.WaitForTerminalAsync().IsCompleted);
            await worker;
        }

        public void Dispose() => Hub.Dispose();

        private async Task<string> TransferAsync(UpdateAssetInfo asset, CancellationToken token, IProgress<UpdateDownloadProgress> progress)
        {
            Progress = progress;
            TransferEntered.TrySetResult(true);
            Exception? failure = await release.Task.ConfigureAwait(false);
            if (failure != null)
            {
                throw failure;
            }
            token.ThrowIfCancellationRequested();
            return "package.zip";
        }
    }

    /// <summary>見積中に導入・URL取得を開始すると各進捗と取消先を同時に表示し、URL終端後も稼働中の導入行を維持してそのバッチへの取消を届けます。</summary>
    [TestMethod]
    public void InstallPipelinePresentation_ShowsAcquisitionInstallAndEstimateTogether()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        using var fixture = ProgressWorkflowFixture.Create(hub);

        hub.UpdateInstallEstimationProgress(new InstallEstimationProgressSnapshot
        {
            IsActive = true,
            TotalWorkCount = 8,
            CompletedWorkCount = 3,
            CurrentDisplayName = "pending"
        });
        Assert.IsTrue((GetPipelineRow(hub) != null));
        Assert.AreEqual(3, (GetPipelineRow(hub)?.Value ?? 0d));

        hub.UpdateInstallEstimationProgress(new InstallEstimationProgressSnapshot
        {
            IsActive = true,
            TotalWorkCount = 11,
            CompletedWorkCount = 4,
            CurrentDisplayName = "estimate"
        });
        Assert.AreEqual(4, (GetPipelineRow(hub)?.Value ?? 0d));
        Assert.AreEqual(11, (GetPipelineRow(hub)?.Maximum ?? 1d));

        using var packageValueUpdated = new ManualResetEventSlim(false);
        hub.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(hub.Rows)
                && GetRow(hub, "install") is { Value: 1 } row
                && row.Label.StartsWith(Resources.Install_stage_ArchiveExtractStarted, StringComparison.Ordinal))
            {
                packageValueUpdated.Set();
            }
        };
        fixture.StartPackageProgress();
        packageValueUpdated.Wait();
        Assert.AreEqual(1, (GetPipelineRow(hub)?.Value ?? 0d));
        Assert.IsTrue((GetRow(hub, "install")?.CanCancel == true));
        StringAssert.Contains((GetRow(hub, "install")?.Detail ?? string.Empty), "drop.zip");

        string urlRoot = Path.Combine(
            migrationWorkspace.RootDirectory,
            nameof(OperationProgressHubViewModelTests),
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(urlRoot);
        try
        {
            var urlGateway = new BlockingPlaylistUrlDownloadGateway(urlRoot);
            using PlaylistWorkspaceTestPorts.OwnedPlaylistStore ownedPlaylistStore =
                PlaylistWorkspaceTestPorts.CreateOwnedPlaylistStore(new ApplicationDatabaseScope(), modelUiScheduler: new TestUiScheduler(() => null));
            PlaylistWorkspaceViewModel playlistWorkspace = PlaylistWorkspaceTestPorts.CreateProgressWorkspace(
                action => action(),
                new PlaylistUrlAcquisitionWorkflow(urlGateway, _ => { }),
                new AcceptedDialogService(),
                playlistStoreProvider: () => ownedPlaylistStore.Store);
            hub.AttachPlaylistProgressSources(playlistWorkspace, action => action(), () => false);

            Task urlAcquisition = playlistWorkspace.RunPlaylistUrlBatchAsync(
                [new Uri("https://example.invalid/priority.zip")],
                isDiffUrl: false);
            try
            {
                urlGateway.ReadStarted.Wait();
                OperationProgressRow urlRow = hub.Rows.Single(row => row.Key == "url");
                Assert.AreEqual(1d, urlRow.Maximum);
                Assert.AreEqual(0d, urlRow.Value);
                Assert.AreEqual("https://example.invalid/priority.zip", urlRow.Detail);
                Assert.AreEqual(OperationProgressAction.CancelUrlDownload, urlRow.Action);
                Assert.AreEqual(OperationProgressAction.CancelInstall, hub.Rows.Single(row => row.Key == "install").Action);
                Assert.AreEqual(4d, hub.Rows.Single(row => row.Key == "estimate").Value);
                Assert.AreEqual(3, hub.Rows.Count);
                urlGateway.Response.TrySetResult(new AppHttpResponse(
                    new Uri("https://example.invalid/priority.zip"),
                    new MemoryStream([1, 2, 3], writable: false)));
                urlAcquisition.GetAwaiter().GetResult();

                Assert.IsTrue((GetPipelineRow(hub) != null));
                Assert.AreEqual(1, (GetPipelineRow(hub)?.Value ?? 0d));
                StringAssert.Contains((GetRow(hub, "install")?.Detail ?? string.Empty), "drop.zip");
                OperationProgressRow installRow = hub.Rows.Single(row => row.Key == "install");
                Assert.AreNotEqual(Guid.Empty, installRow.InstallBatchId);
                fixture.Package.CancelDisplayedBatch(Guid.NewGuid());
                Assert.IsTrue(GetRow(hub, "install")?.CanCancel);
                fixture.Package.CancelDisplayedBatch(installRow.InstallBatchId);
                Assert.IsFalse(GetRow(hub, "install")?.CanCancel);
            }
            finally
            {
                if (!urlGateway.Response.Task.IsCompleted)
                {
                    urlGateway.Response.TrySetResult(new AppHttpResponse(
                        new Uri("https://example.invalid/priority.zip"),
                        new MemoryStream([1, 2, 3], writable: false)));
                }
                urlAcquisition.GetAwaiter().GetResult();
            }
        }
        finally
        {
            if (Directory.Exists(urlRoot))
            {
                Directory.Delete(urlRoot, recursive: true);
            }
        }
    }

    /// <summary>同一DnDの発見・推定・配置・再検査で件数単位と対象を交換し、操作経過と取消先を維持します。手動の処理だけ独立行にします。</summary>
    [TestMethod]
    public void InstallStages_UpdateOneRowWithCurrentUnitAndOperationElapsed()
    {
        var clock = new ManualRequestTimeProvider();
        using var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create(), clock);
        var batchId = Guid.NewGuid();
        const string archive = @"C:\incoming\album.zip";
        const string package = @"C:\tmp\unpacked\track\";
        const string destination = @"D:\songs\album\placed\";
        Assert.IsFalse(hub.HasRows);

        OperationProgressRow Show(PackageInstallProgressUpdate stage, int value, int maximum, bool indeterminate)
        {
            hub.UpdateDropInstallStatus(new() { IsActive = true, Stage = stage, CanCancel = true, BatchId = batchId });
            OperationProgressRow row = hub.Rows.Single(candidate => candidate.Key == "install");
            Assert.AreEqual((double)value, row.Value, stage.Kind.ToString());
            Assert.AreEqual((double)maximum, row.Maximum, stage.Kind.ToString());
            Assert.AreEqual(indeterminate, row.IsIndeterminate, stage.Kind.ToString());
            Assert.AreEqual(batchId, row.InstallBatchId);
            Assert.IsTrue(row.CanCancel);
            return row;
        }

        Show(new(PackageInstallProgressKind.SourceProcessed, archive, 0, 12), 0, 12, false);
        OperationProgressRow extracting = Show(PackageInstallProgressUpdate.ArchiveExtractStarted(archive, 1, 3), 0, 3, false);
        Assert.AreEqual("album.zip", extracting.Detail);
        StringAssert.Contains(extracting.FullText, archive);
        OperationProgressRow discovering = Show(new(PackageInstallProgressKind.Discover, "", 17, 0), 0, 1, true);
        StringAssert.Contains(discovering.Label, string.Format(Resources.Install_discovered_format, 17));
        Assert.AreEqual(string.Empty, discovering.Detail);
        Assert.IsFalse(discovering.FullText.Contains(archive, StringComparison.Ordinal));

        clock.Advance(TimeSpan.FromSeconds(2));
        OperationProgressRow estimating = Show(new(PackageInstallProgressKind.Estimate, package, 5, 9), 5, 9, false);
        StringAssert.Contains(estimating.Label, string.Format(Resources.Install_packages_format, 5, 9));
        Assert.AreEqual(" 00:00:02", estimating.ElapsedSuffix);
        hub.UpdateInstallEstimationProgress(new() { IsActive = true, Source = InstallEstimationProgressSource.AutoInstall, TotalWorkCount = 9 });
        Assert.AreEqual(estimating, hub.Rows.Single());

        hub.UpdateInstallEstimationProgress(new()
        {
            IsActive = true,
            Source = InstallEstimationProgressSource.ManualReestimate,
            TotalWorkCount = 4,
            CompletedWorkCount = 1,
            CurrentDisplayName = package
        });
        OperationProgressRow manual = hub.Rows.Single(row => row.Key == "estimate");
        Assert.AreEqual("track", manual.Detail);
        StringAssert.Contains(manual.FullText, package);
        Assert.AreEqual(1d, manual.Value);
        Assert.AreEqual(" 00:00:00", manual.ElapsedSuffix);

        OperationProgressRow placing = Show(new(PackageInstallProgressKind.InstallEstimated, package, 1, 2, destination), 1, 2, false);
        Assert.AreEqual("track → placed", placing.Detail);
        StringAssert.Contains(placing.FullText, package);
        StringAssert.Contains(placing.FullText, destination);
        OperationProgressRow applying = Show(new(PackageInstallProgressKind.Apply, "", 0, 0), 0, 1, true);
        Assert.AreEqual(string.Empty, applying.Detail);
        Assert.AreEqual(string.Empty, applying.ToolTip);
        OperationProgressRow rescanning = Show(new(PackageInstallProgressKind.Rescan, "chart.bms", 4, 23), 4, 23, false);
        StringAssert.Contains(rescanning.Label, string.Format(Resources.Install_charts_format, 4, 23));
        OperationProgressRow analyzing = Show(new(PackageInstallProgressKind.Analyze, "chart.bms", 2, 11), 2, 11, false);
        StringAssert.Contains(analyzing.Label, string.Format(Resources.Install_charts_format, 2, 11));
        OperationProgressRow finalizing = Show(new(PackageInstallProgressKind.FinalizeInstall, "", 0, 0), 0, 1, true);
        clock.Advance(TimeSpan.FromSeconds(1));
        hub.RefreshInstallPresentationTime();
        Assert.AreEqual(finalizing with { ElapsedSuffix = " 00:00:03" }, GetRow(hub, "install"));
        Assert.AreEqual(manual with { ElapsedSuffix = " 00:00:01" }, GetRow(hub, "estimate"));

        hub.UpdateInstallEstimationProgress(new()
        {
            IsActive = true,
            Source = InstallEstimationProgressSource.ManualReestimate,
            Stage = new(PackageInstallProgressKind.Prepare, "", 0, 0)
        });
        OperationProgressRow preparing = hub.Rows.Single(row => row.Key == "install_estimated");
        Assert.IsTrue(preparing.IsIndeterminate);
        Assert.AreEqual(Resources.Install_stage_Prepare, preparing.Label);
        clock.Advance(TimeSpan.FromSeconds(7));
        hub.UpdateInstallEstimationProgress(new()
        {
            IsActive = true,
            Source = InstallEstimationProgressSource.ManualReestimate,
            Stage = new(PackageInstallProgressKind.InstallEstimated, package, 0, 2, destination)
        });
        OperationProgressRow manualPlacement = hub.Rows.Single(row => row.Key == "install_estimated");
        Assert.AreEqual("track → placed", manualPlacement.Detail);
        Assert.AreEqual(" 00:00:07", manualPlacement.ElapsedSuffix);
        Assert.IsNull(GetRow(hub, "estimate"));
        hub.UpdateDropInstallStatus(new());
        Assert.IsNull(GetRow(hub, "install"));
        hub.UpdateInstallEstimationProgress(new());
        Assert.IsFalse(hub.HasRows);
    }

    /// <summary>保留のみ確定した実キューの正常終端をゲージなしで表示し、期限に消去することを確認します。</summary>
    [TestMethod]
    public async Task InstallCompletion_ShowsConfirmedPendingOnlyUntilExpiry()
    {
        var clock = new ManualRequestTimeProvider();
        using var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create(), clock);
        using var fixture = ProgressWorkflowFixture.Create(hub, pendingCount: 4);
        Assert.IsFalse(hub.HasRows);
        fixture.StartPackageProgress();
        Assert.IsTrue(hub.Rows.Single().CanCancel);
        fixture.ReleasePackageProgress();
        await fixture.Package.WaitForIdleAsync();

        OperationProgressRow completed = hub.Rows.Single();
        Assert.AreEqual(string.Format(Resources.Install_completed_format, 0, 4), completed.Label);
        Assert.IsFalse(completed.HasGauge);
        Assert.IsFalse(completed.CanCancel);
        Assert.AreEqual(string.Empty, completed.ElapsedSuffix);
        clock.Advance(TimeSpan.FromSeconds(4));
        hub.RefreshInstallPresentationTime();
        Assert.AreEqual(completed, hub.Rows.Single());
        clock.Advance(TimeSpan.FromSeconds(1));
        hub.RefreshInstallPresentationTime();
        Assert.IsFalse(hub.HasRows);
    }

    /// <summary>同一工程の連続通知を150msの一回の配送にまとめ、最後の件数・対象を保持することを確認します。</summary>
    [TestMethod]
    public async Task InstallProgressBurst_PublishesLatestStageInOneInterval()
    {
        var clock = new ManualRequestTimeProvider();
        using var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create(), clock);
        IPackageInstallProgressWriter? writer = null;
        using var fixture = ProgressWorkflowFixture.Create(hub, progressClock: clock, observeWriter: value => writer = value);
        var latest = new TaskCompletionSource<OperationProgressRow>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new ConcurrentQueue<double>();
        hub.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(hub.Rows) || GetRow(hub, "install") is not { Maximum: 120 } row) { return; }
            delivered.Enqueue(row.Value);
            if (row.Value == 100) { latest.TrySetResult(row); }
        };

        fixture.StartPackageProgress();
        Assert.IsNotNull(writer);
        for (int index = 1; index <= 100; ++index)
        {
            writer.TryWrite(new(PackageInstallProgressKind.Classify, $"candidate-{index}", index, 120));
        }
        CollectionAssert.AreEqual(new[] { 1d }, delivered.ToArray());
        Assert.AreEqual(1, clock.ActiveTimerCount);
        clock.Advance(TimeSpan.FromMilliseconds(149));
        Assert.IsFalse(latest.Task.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await TestUiDispatcherHost.AwaitNotificationAsync(latest.Task, fixture.Package.WaitForIdleAsync(), "drop-install.coalesced-progress");
        Assert.AreEqual("candidate-100", (await latest.Task).Detail);
        CollectionAssert.AreEqual(new[] { 1d, 100d }, delivered.ToArray());

        fixture.ReleasePackageProgress();
        await fixture.Package.WaitForIdleAsync();
        Assert.IsFalse(hub.HasRows);
    }

    /// <summary>総数ゼロの実導入進捗にも非ゼロ分母を与え、導入receipt終端で行を除去して稼働表示を残しません。</summary>
    [TestMethod]
    public async Task InstallPipelinePresentation_NormalizesEmptyMaximumAndInactiveState()
    {

        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());

        using var fixture = ProgressWorkflowFixture.Create(hub, packageTotalCount: 0);
        using var packageActive = new ManualResetEventSlim(false);
        hub.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(hub.Rows))
            {
                if ((GetPipelineRow(hub) != null))
                {
                    packageActive.Set();
                }
            }
        };
        fixture.StartPackageProgress();
        packageActive.Wait();
        Assert.AreEqual(1, (GetPipelineRow(hub)?.Maximum ?? 1d));

        fixture.ReleasePackageProgress();
        await fixture.Package.WaitForIdleAsync();
        Assert.IsFalse((GetPipelineRow(hub) != null));

    }

    /// <summary>接続済みフォルダ変更の確認・改名・反映を段階別の文言とゲージで示し、取消を出さず、実workflowのidleと表示終端通知後にその行を除去します。</summary>
    [TestMethod]
    public void FolderAutoRenamePresentation_NormalizesProgressAndClearsOnCompletion()
    {

        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        using var fixture = ProgressWorkflowFixture.Create(hub);

        fixture.StartFolderRenameProgress();
        fixture.FolderProgressStarted.Wait();

        Assert.IsTrue((GetRow(hub, "rename") != null));
        Assert.AreEqual(1.0, (GetRow(hub, "rename")?.Maximum ?? 1d));
        Assert.AreEqual(1.0, (GetRow(hub, "rename")?.Value ?? 0d));
        StringAssert.Contains((GetRow(hub, "rename")?.Label ?? string.Empty), "1/1");
        Assert.AreEqual("source", (GetRow(hub, "rename")?.Detail ?? string.Empty));

        AssertPhase(FolderAutoRenameProgressUpdate.CheckingWithoutTotal,
            BeMusicSeeker.Properties.Resources.Statusbar_progress_folder_rename_checking, isIndeterminate: true);
        AssertPhase(new FolderAutoRenameProgressUpdate(7, 3, "checked", FolderAutoRenameProgressPhase.Checking),
            string.Format(BeMusicSeeker.Properties.Resources.Statusbar_progress_folder_rename_checking_format, 3, 7), isIndeterminate: false);
        Assert.AreEqual(3.0, GetRow(hub, "rename")?.Value);
        Assert.AreEqual(7.0, GetRow(hub, "rename")?.Maximum);
        Assert.AreEqual("checked", GetRow(hub, "rename")?.Detail);
        AssertPhase(FolderAutoRenameProgressUpdate.Applying,
            BeMusicSeeker.Properties.Resources.Statusbar_progress_folder_rename_applying, isIndeterminate: true);

        using var progressCleared = new ManualResetEventSlim(false);
        hub.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(hub.Rows)
                && !(GetRow(hub, "rename") != null))
            {
                progressCleared.Set();
            }
        };
        fixture.ReleaseFolderRenameProgress();
        fixture.Folder.WaitForIdleAsync().Wait();
        progressCleared.Wait();
        Assert.IsFalse((GetRow(hub, "rename") != null));

        void AssertPhase(FolderAutoRenameProgressUpdate update, string label, bool isIndeterminate)
        {
            fixture.FolderProgressWriter.TryWrite(update);
            OperationProgressRow row = hub.Rows.Single(item => item.Key == "rename");
            Assert.AreEqual(label, row.Label);
            Assert.AreEqual(isIndeterminate, row.IsIndeterminate);
            Assert.AreEqual(OperationProgressAction.None, row.Action);
        }
    }

    /// <summary>接続済み再走査の進捗をHubへ配送し、実workflowのidleと表示終端通知後には進捗行と取消操作を残しません。</summary>
    [TestMethod]
    public void MaintenanceRescanPresentation_UsesAttachedWorkflowProgressAndTerminalReset()
    {

        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        using var fixture = ProgressWorkflowFixture.Create(hub);

        fixture.StartMaintenanceProgress();
        fixture.MaintenanceProgressStarted.Wait();
        Assert.IsTrue((GetRow(hub, "maintenance") != null));
        Assert.AreEqual(1.0, (GetRow(hub, "maintenance")?.Maximum ?? 1d));
        Assert.AreEqual(1.0, (GetRow(hub, "maintenance")?.Value ?? 0d));

        using var progressCleared = new ManualResetEventSlim(false);
        hub.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(hub.Rows)
                && !(GetRow(hub, "maintenance") != null))
            {
                progressCleared.Set();
            }
        };
        fixture.ReleaseMaintenanceProgress();
        fixture.Maintenance.WaitForIdleAsync().Wait();
        progressCleared.Wait();
        Assert.IsFalse((GetRow(hub, "maintenance") != null));
        Assert.IsFalse((GetRow(hub, "maintenance")?.CanCancel == true));
    }

    /// <summary>
    /// 選択の再スキャンは、全譜面と同じ操作の進捗の一行（同じ行名・表示名の書式・件数・最大値）を一つだけ表示し、取消の操作を持つ。
    /// 取消の要求後は取消の操作を外し、終端で行を消す。選択で別の行や文言を出す誤り、取消の操作の欠落・残留、終端後の行の残留を検出する。
    /// </summary>
    [TestMethod]
    public async Task SelectedMaintenanceRescanPresentation_UsesSameRowLabelAndCancelAsAllCharts()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        using var fixture = ProgressWorkflowFixture.Create(hub);

        Task<SelectedChartResourceHealthWorkflowResult> selected = fixture.StartSelectedMaintenanceProgress();
        fixture.MaintenanceProgressStarted.Wait();
        OperationProgressRow row = hub.Rows.Single(candidate => candidate.Key == "maintenance");
        Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Maintenance_rescan_progress_label_format, 1, 1), row.Label);
        Assert.AreEqual(1.0, row.Maximum);
        Assert.AreEqual(1.0, row.Value);
        Assert.AreEqual(OperationProgressAction.CancelMaintenance, row.Action, "取消の操作がある。");
        Assert.IsFalse(selected.IsCompleted, "結果は実行の終端まで返らない。");

        fixture.Maintenance.Cancel();
        Assert.AreEqual(OperationProgressAction.None, GetRow(hub, "maintenance")!.Action, "取消の要求後は取消の操作を外す。");

        using var progressCleared = new ManualResetEventSlim(false);
        hub.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(hub.Rows) && GetRow(hub, "maintenance") == null)
            {
                progressCleared.Set();
            }
        };
        fixture.ReleaseMaintenanceProgress();
        SelectedChartResourceHealthWorkflowResult result = await selected;
        await fixture.Maintenance.WaitForIdleAsync();
        progressCleared.Wait();
        Assert.IsTrue(result.Canceled);
        Assert.IsNull(GetRow(hub, "maintenance"));
    }

    /// <summary>
    /// 文字コード操作は、再スキャンと同じ操作の進捗の一行（同じ行名・件数・最大値・取消の操作）を一つだけ、文字コード操作の表示名の書式（再スキャンの書式と異なる文字列）で表示する。
    /// 取消の要求後は取消の操作を外し、終端で行を消す。続けて選択の再スキャンを開始すると、表示名は再スキャンの書式へ戻り、新しい世代の取消だけを受け付ける。
    /// 再スキャンの表示名の流用、文字コード操作の後に表示名が残る誤り、取消の操作の欠落・残留、終端後の行の残留を検出する。
    /// </summary>
    [TestMethod]
    public async Task EncodingOperationPresentation_UsesEncodingLabelAndCancel()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        using var fixture = ProgressWorkflowFixture.Create(hub);

        Task<SelectedChartResourceHealthWorkflowResult> encoding = fixture.StartEncodingMaintenanceProgress();
        fixture.MaintenanceProgressStarted.Wait();
        OperationProgressRow row = hub.Rows.Single(candidate => candidate.Key == "maintenance");
        Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Maintenance_encoding_progress_label_format, 1, 1), row.Label);
        Assert.AreNotEqual(string.Format(BeMusicSeeker.Properties.Resources.Maintenance_rescan_progress_label_format, 1, 1), row.Label, "再スキャンの表示名と区別できる。");
        Assert.AreEqual(1.0, row.Maximum);
        Assert.AreEqual(1.0, row.Value);
        Assert.AreEqual(OperationProgressAction.CancelMaintenance, row.Action, "取消の操作がある。");

        Assert.AreNotEqual(0L, row.ExecutionId);
        fixture.Maintenance.Cancel(row.ExecutionId);
        Assert.AreEqual(OperationProgressAction.None, GetRow(hub, "maintenance")!.Action, "取消の要求後は取消の操作を外す。");

        using var progressCleared = new ManualResetEventSlim(false);
        hub.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(hub.Rows) && GetRow(hub, "maintenance") == null)
            {
                progressCleared.Set();
            }
        };
        fixture.ReleaseMaintenanceProgress();
        SelectedChartResourceHealthWorkflowResult result = await encoding;
        await fixture.Maintenance.WaitForIdleAsync();
        progressCleared.Wait();
        Assert.IsTrue(result.Canceled);
        Assert.IsNull(GetRow(hub, "maintenance"));

        // 続く選択の再スキャンでは、再スキャンの書式へ戻る。
        fixture.ResetMaintenanceProgressStart();
        Task<SelectedChartResourceHealthWorkflowResult> selected = fixture.StartSelectedMaintenanceProgress();
        fixture.MaintenanceProgressStarted.Wait();
        OperationProgressRow next = hub.Rows.Single(candidate => candidate.Key == "maintenance");
        Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Maintenance_rescan_progress_label_format, 1, 1), next.Label);
        Assert.IsTrue(next.CanCancel);
        Assert.AreNotEqual(row.ExecutionId, next.ExecutionId);
        fixture.Maintenance.Cancel(row.ExecutionId);
        Assert.IsTrue(GetRow(hub, "maintenance")?.CanCancel);
        fixture.Maintenance.Cancel(next.ExecutionId);
        Assert.IsFalse(GetRow(hub, "maintenance")?.CanCancel);
        fixture.ReleaseMaintenanceProgress();
        Assert.IsTrue((await selected).Canceled);
        await fixture.Maintenance.WaitForIdleAsync();
        fixture.Maintenance.Cancel(next.ExecutionId);
        Assert.IsNull(GetRow(hub, "maintenance"));
    }

    /// <summary>同じHubへ導入・再走査・フォルダ変更の通知源を二度接続すると拒否し、重複通知購読を防ぎます。</summary>
    [TestMethod]
    public void WorkflowProgressSources_CannotBeAttachedTwice()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        using var fixture = ProgressWorkflowFixture.Create(hub);

        Assert.ThrowsExactly<InvalidOperationException>(() => hub.AttachWorkflowProgressSources(
            fixture.Package,
            fixture.Maintenance,
            fixture.Folder));
    }

    /// <summary>
    /// 重複保守の実行中は、現在語の行名・対象フォルダ・不定進捗を持ち、行固有操作と親を持たない行を一つだけ表示し、終端で行を消してRowsの変更を通知します。
    /// 件数ゲージや取消の付与、終端後の残留、二重接続による重複購読を検出します。
    /// </summary>
    [TestMethod]
    public void DuplicateMaintenancePresentation_ShowsSingleIndeterminateRowWithTargetUntilEnd()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        int rowsNotifications = 0;
        hub.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(hub.Rows)) { Interlocked.Increment(ref rowsNotifications); } };
        Assert.IsFalse(hub.HasRows);

        using (var merge = DuplicateMaintenanceWorkflowOwnerTestSupport.BlockedDuplicateMergeProgress.Start(hub, @"C:\Songs\Source"))
        {
            Assert.AreEqual(1, Volatile.Read(ref rowsNotifications));
            OperationProgressRow row = hub.Rows.Single();
            Assert.AreEqual("duplicate_maintenance", row.Key);
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.Statusbar_progress_task_duplicate_maintenance, row.Label);
            Assert.AreEqual(merge.SourceDirectory, row.Detail);
            Assert.IsTrue(row.IsIndeterminate);
            Assert.IsTrue(row.HasGauge);
            Assert.AreEqual(OperationProgressAction.None, row.Action);
            Assert.AreEqual(string.Empty, row.ParentKey);
            Assert.IsTrue(hub.HasRows);

            merge.Complete();

            Assert.AreEqual(2, Volatile.Read(ref rowsNotifications));
            Assert.AreEqual(0, hub.Rows.Count);
            Assert.IsFalse(hub.HasRows);
        }

        var second = new DuplicateMaintenanceWorkflowOwner(UninitializedBmsLibrary.Create, new ChartFileOperationSynchronizer(),
            new ChartMutationActivityOwner(), new NoOpChartMutationPlaybackPort(), DuplicateMaintenanceWorkflowOwnerTestSupport.AcceptedDialogs(),
            () => false, _ => true, _ => new BeMusicSeeker.Models.Utils.ExplorerOpenResult(), _ => null);
        Assert.ThrowsExactly<InvalidOperationException>(() => hub.AttachDuplicateMaintenanceProgressSource(second));
    }

    /// <summary>完了件数が総数を超えた同期通知を総数へclampし、現対象表と正規化した件数を通知付きで表示します。</summary>
    [TestMethod]
    public void PlaylistSyncPresentation_UsesNormalizedValuesAndCurrentTableName()
    {

        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        PlaylistWorkspaceViewModel workspace = AttachPlaylistProgressSources(hub);
        var changedProperties = new List<string>();
        hub.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName!);

        workspace.ReportPlaylistSyncProgress(new PlaylistSyncProgressSnapshot
        {
            IsActive = true,
            TotalTableCount = 2,
            CompletedTableCount = 9,
            CurrentTableName = "current table",
            CurrentUri = new System.Uri("https://example.invalid/table"),
            Kind = PlaylistSyncProgressKind.Default
        });

        Assert.IsTrue(hub.Rows.Any(row => row.Key.StartsWith("playlist:")));
        Assert.AreEqual(2.0, (GetRow(hub, "playlist:playlist:0")?.Maximum ?? 0d));
        Assert.AreEqual(2.0, (GetRow(hub, "playlist:playlist:0")?.Value ?? 0d));
        Assert.AreEqual(string.Format(Resources.Playlist_sync_progress_label_format, 2, 2), (GetRow(hub, "playlist:playlist:0")?.Label ?? string.Empty));
        Assert.AreEqual("current table", (GetRow(hub, "playlist:playlist:0")?.Detail ?? string.Empty));
        CollectionAssert.Contains(changedProperties, nameof(hub.Rows));
    }

    /// <summary>表同期のactive行にinactive通知が届くと行を除去し、対象や件数の古い表示を残しません。</summary>
    [TestMethod]
    public void PlaylistSyncPresentation_InactiveSnapshotClearsState()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        PlaylistWorkspaceViewModel workspace = AttachPlaylistProgressSources(hub);
        workspace.ReportPlaylistSyncProgress(new PlaylistSyncProgressSnapshot
        {
            IsActive = true,
            TotalTableCount = 1,
            CompletedTableCount = 1,
            CurrentTableName = "active"
        });

        workspace.ReportPlaylistSyncProgress(new PlaylistSyncProgressSnapshot());

        Assert.IsFalse(hub.Rows.Any(row => row.Key.StartsWith("playlist:")));

    }

    /// <summary>activeとinactiveが順にqueueされたときは旧active callbackを先に実行しても表示を再生せず、最新通知だけを採用します。</summary>
    [TestMethod]
    public void PlaylistSyncPresentation_DropsOlderQueuedSnapshotWhenNewerSnapshotArrives()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        var queued = new List<Action>();
        PlaylistWorkspaceViewModel workspace = AttachPlaylistProgressSources(hub, queued.Add);

        workspace.ReportPlaylistSyncProgress(new PlaylistSyncProgressSnapshot
        {
            IsActive = true,
            TotalTableCount = 2,
            CompletedTableCount = 1,
            CurrentTableName = "active"
        });
        workspace.ReportPlaylistSyncProgress(new PlaylistSyncProgressSnapshot());

        Assert.AreEqual(2, queued.Count);
        queued[0]();
        Assert.IsFalse(hub.Rows.Any(row => row.Key.StartsWith("playlist:")));
        queued[1]();
        Assert.IsFalse(hub.Rows.Any(row => row.Key.StartsWith("playlist:")));
    }

    /// <summary>queue済みactive通知の適用前にshell終了が始まった場合、適用callbackを排出しても新しい同期表示を出しません。</summary>
    [TestMethod]
    public void PlaylistSyncPresentation_SuppressesQueuedSnapshotDuringShellClosing()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        var queued = new List<Action>();
        bool isShellClosing = false;
        PlaylistWorkspaceViewModel workspace = AttachPlaylistProgressSources(
            hub,
            queued.Add,
            () => isShellClosing);

        workspace.ReportPlaylistSyncProgress(new PlaylistSyncProgressSnapshot
        {
            IsActive = true,
            TotalTableCount = 1,
            CompletedTableCount = 1,
            CurrentTableName = "active"
        });
        isShellClosing = true;

        Assert.AreEqual(1, queued.Count);
        queued[0]();
        Assert.IsFalse(hub.Rows.Any(row => row.Key.StartsWith("playlist:")));
    }

    /// <summary>同じHubへplaylist通知源を二度接続すると拒否し、重複購読で進捗を二重配送しません。</summary>
    [TestMethod]
    public void PlaylistProgressSources_CannotBeAttachedTwice()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        PlaylistWorkspaceViewModel workspace = AttachPlaylistProgressSources(hub);

        Assert.ThrowsExactly<InvalidOperationException>(() => hub.AttachPlaylistProgressSources(
            workspace,
            action => action(),
            () => false));
    }

    /// <summary>起動進捗の名称・詳細と段階分子分母を親行の本文へ投影し、実通知でも子行更新を伝えます。</summary>
    [TestMethod]
    public void StartupProgressPresentation_ProjectsParentStageGauge()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        var changedProperties = new List<string>();
        hub.StartupProgress.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName!);

        hub.StartupProgress.ApplyPresentation(true, "running", "phase", 2.0, 5.0);

        Assert.IsTrue(hub.StartupProgress.IsActive);
        Assert.AreEqual("running", hub.StartupProgress.Label);
        Assert.AreEqual("phase", hub.StartupProgress.SubLabel);
        Assert.AreEqual(2.0, hub.StartupProgress.Value);
        Assert.AreEqual(5.0, hub.StartupProgress.Maximum);
        Assert.AreEqual(2d, GetRow(hub, "startup")?.Value);
        Assert.AreEqual(5d, GetRow(hub, "startup")?.Maximum);
        OperationProgressRow parent = hub.Rows.Single(row => row.Key == "startup");
        StringAssert.Contains(parent.FullText, parent.Value + "/" + parent.Maximum);
        StringAssert.Contains(parent.FullText, hub.StartupProgress.SubLabel);
        CollectionAssert.Contains(changedProperties, nameof(StartupProgressWorkflowOwner.DetailRows));
    }

    /// <summary>起動表示をinactiveかつ名称・詳細nullで更新すると空表示と入力された初期分子分母へ戻し、古い進捗を残しません。</summary>
    [TestMethod]
    public void StartupProgressPresentation_InactiveAndNullValuesClearState()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.StartupProgress.ApplyPresentation(true, "running", "phase", 2.0, 5.0);

        hub.StartupProgress.ApplyPresentation(false, null, null, 0.0, 1.0);

        Assert.IsFalse(hub.StartupProgress.IsActive);
        Assert.AreEqual(string.Empty, hub.StartupProgress.Label);
        Assert.AreEqual(string.Empty, hub.StartupProgress.SubLabel);
        Assert.AreEqual(0.0, hub.StartupProgress.Value);
        Assert.AreEqual(1.0, hub.StartupProgress.Maximum);
    }

    /// <summary>起動追加親は0件・一時100%でも登録中は確定ゲージを維持し、旧操作・世代・遅延通知を拒否します。独立処理が残っていても対象起動の終端で親を消します。</summary>
    [TestMethod]
    public void StartupBackgroundInitializationPresentation_KeepsParentAndIndependentWorkVisible()
    {

        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());

        hub.StartupProgress.ApplyPresentation(true, "required", "required phase", 1.0, 2.0);
        hub.BeginBackgroundProgressGeneration(1);
        hub.BeginStartupBackgroundInitializationPresentation(1, 1);
        hub.UpdateAdditionalProgress(new(1, 1, 1, 0, 0, false));
        OperationProgressRow parent = hub.Rows.Single(row => row.Key == "startup_background");
        Assert.IsFalse(parent.IsIndeterminate);
        Assert.AreEqual(0d, parent.Value);
        Assert.AreEqual(1d, parent.Maximum);
        StringAssert.Contains(parent.Label, "[0/0]");
        hub.UpdateAdditionalProgress(new(1, 1, 3, 2, 2, false));
        Assert.IsTrue(hub.IsStartupBackgroundInitializationActive);
        parent = hub.Rows.Single(row => row.Key == "startup_background");
        Assert.AreEqual(2d, parent.Value);
        Assert.AreEqual(2d, parent.Maximum);
        hub.UpdateAdditionalProgress(new(1, 1, 2, 1, 0, true));
        hub.UpdateAdditionalProgress(new(2, 1, 4, 2, 2, true));
        hub.UpdateAdditionalProgress(new(1, 0, 4, 2, 2, true));
        Assert.AreEqual(parent, hub.Rows.Single(row => row.Key == "startup_background"));
        hub.UpdateAdditionalProgress(new(1, 1, 4, 3, 2, false));
        parent = hub.Rows.Single(row => row.Key == "startup_background");
        Assert.AreEqual(3d, parent.Maximum);
        StringAssert.Contains(parent.Label, "[2/3]");

        Assert.IsTrue(hub.IsStartupBackgroundInitializationActive);

        hub.StartupProgress.ApplyPresentation(false, null, null, 0.0, 1.0);
        Assert.IsTrue(hub.IsStartupBackgroundInitializationActive);

        PlaylistWorkspaceViewModel workspace = AttachPlaylistProgressSources(hub);
        workspace.ReportPlaylistSyncProgress(new() { IsActive = true, TotalTableCount = 1 });
        Assert.IsTrue(hub.IsStartupBackgroundInitializationActive);

        workspace.ReportPlaylistSyncProgress(new() { IsActive = false });
        Assert.IsTrue(hub.IsStartupBackgroundInitializationActive);

        hub.UpdateLr2SongDbSyncStatus(Lr2SongDbSyncStatusMapper.Create(
            new Lr2SongDbSyncStatusSnapshot
            {
                Status = Lr2SongDbSyncStatusKind.Running,
                Stage = "song_rows",
                StageProcessedCount = 1,
                StageTotalCount = 2
            },
            DateTime.UtcNow));
        Assert.IsTrue(hub.IsStartupBackgroundInitializationActive);

        hub.UpdateLr2SongDbSyncStatus(null);
        Assert.IsTrue(hub.IsStartupBackgroundInitializationActive);

        foreach (Lr2SongDbSyncStatusKind terminalKind in new[]
        {
            Lr2SongDbSyncStatusKind.Incomplete,
            Lr2SongDbSyncStatusKind.Failed
        })
        {
            hub.UpdateLr2SongDbSyncStatus(Lr2SongDbSyncStatusMapper.Create(
                new Lr2SongDbSyncStatusSnapshot
                {
                    Status = terminalKind,
                    Stage = "folder_rows",
                    LastError = "test failure"
                },
                DateTime.UtcNow));

            Assert.IsTrue((GetRow(hub, "lr2") != null));
            Assert.AreEqual(OperationProgressAction.None, GetRow(hub, "lr2")?.Action);
            Assert.IsTrue(hub.IsStartupBackgroundInitializationActive);

            hub.UpdateLr2SongDbSyncStatus(null);
            Assert.IsFalse((GetRow(hub, "lr2") != null));
            Assert.IsTrue(hub.IsStartupBackgroundInitializationActive);
        }

        hub.UpdateBackgroundTaskProgress(new("ranking_refresh_deferred", 1, 1, false, true, new(1, 0, "ranking_refresh_deferred", 1)));
        hub.UpdateAdditionalProgress(new(1, 1, 5, 3, 3, true));
        Assert.IsFalse(hub.IsStartupBackgroundInitializationActive);
        Assert.IsTrue(hub.Rows.Any(row => row.Key.StartsWith("background:ranking_refresh_deferred") && !row.IsChild));

        hub.ResetStartupBackgroundInitializationPresentation();
        Assert.IsFalse(hub.IsStartupBackgroundInitializationActive);
    }

    /// <summary>任意初期化表示の通知listenerが例外を投げても開始・終端状態を更新し、購読者失敗によって表示状態を固定しません。</summary>
    [TestMethod]
    public void StartupBackgroundInitializationPresentation_IsolatesThrowingSubscriber()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.StartupProgress.ApplyPresentation(false, null, null, 0.0, 1.0);
        hub.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(OperationProgressHubViewModel.IsStartupBackgroundInitializationActive))
            {
                throw new InvalidOperationException("background presentation observer failed");
            }
        };

        hub.BeginStartupBackgroundInitializationPresentation(1, 1);
        Assert.IsTrue(hub.IsStartupBackgroundInitializationActive);

        hub.ResetStartupBackgroundInitializationPresentation();
        Assert.IsFalse(hub.IsStartupBackgroundInitializationActive);
    }

    /// <summary>Rows等の任意表示listenerがthrowしても実導入ownerの処理・終端・次要求を止めないことを確認し、表示故障を操作故障にする誤りを検出します。</summary>
    [TestMethod]
    public async Task ThrowingRowsObserverDoesNotStopAcceptedOwnerOrNextOperation()
    {
        using var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        using var fixture = ProgressWorkflowFixture.Create(hub);
        int observed = 0;
        hub.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(OperationProgressHubViewModel.Rows)
                or nameof(OperationProgressHubViewModel.HasRows)
                or nameof(OperationProgressHubViewModel.IsStartupBackgroundInitializationActive))
            {
                Interlocked.Increment(ref observed);
                throw new IOException("optional progress observer marker");
            }
        };
        fixture.StartPackageProgress();
        fixture.ReleasePackageProgress();
        await fixture.Package.WaitForIdleAsync();
        Assert.IsTrue(observed > 0);
        Assert.AreEqual(1, fixture.PackageExecutionCount);
        Assert.IsFalse(hub.Rows.Any(row => row.Key == "install"));
        fixture.StartPackageProgress();
        await fixture.Package.WaitForIdleAsync();
        Assert.AreEqual(2, fixture.PackageExecutionCount, "次要求を受理して実mutation portも実行します。");
        Assert.IsFalse(hub.Rows.Any(row => row.Key == "install"));
    }

    /// <summary>LR2実行行は起動と完了表示猶予中も独立件数を維持し、検証段階は不定進捗へ切り替えて起動親へ加算せず、LR2終端でだけ消えます。</summary>
    [TestMethod]
    public async Task Lr2SongDbSyncPresentation_RemainsVisibleDuringStartupAndCompletionDelay()
    {

        var delayEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hidden = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        StartupProgressWorkflowOwner owner = TestStartupProgressOwnerFactory.Create(completionHideDelay: () =>
        {
            delayEntered.TrySetResult(true);
            return releaseDelay.Task;
        });
        var hub = new OperationProgressHubViewModel(owner);
        owner.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(owner.IsActive) && !owner.IsActive) { hidden.TrySetResult(true); } };
        Lr2SongDbSyncRuntimeStatus status = Lr2SongDbSyncStatusMapper.Create(new Lr2SongDbSyncStatusSnapshot
        {
            Status = Lr2SongDbSyncStatusKind.Running,
            Stage = "song_rows",
            StageProcessedCount = 4,
            StageTotalCount = 10
        }, DateTime.UtcNow);
        hub.UpdateLr2SongDbSyncStatus(status);
        owner.StartStartupProgressOperation(StartupProgressOperationKind.Startup);
        try
        {
            Assert.IsTrue((GetRow(hub, "lr2") != null));
            CollectionAssert.AreEquivalent(new[] { "startup", "lr2" }, hub.Rows.Select(row => row.Key).ToArray());
            Assert.AreEqual(status.ProgressValue, hub.Rows.Single(row => row.Key == "lr2").Value);
            OperationProgressRow lr2Row = hub.Rows.Single(row => row.Key == "lr2");
            Assert.IsTrue(lr2Row.HasGauge);
            Assert.IsFalse(lr2Row.IsIndeterminate);
            double startupValue = hub.Rows.Single(row => row.Key == "startup").Value;
            double startupMaximum = hub.Rows.Single(row => row.Key == "startup").Maximum;
            hub.UpdateLr2SongDbSyncStatus(Lr2SongDbSyncStatusMapper.Create(new Lr2SongDbSyncStatusSnapshot
            {
                Status = Lr2SongDbSyncStatusKind.Running,
                Stage = "song_rows",
                StageProcessedCount = 8,
                StageTotalCount = 10,
                ProcessedCursor = 12,
                TotalCount = 100
            }, DateTime.UtcNow));
            lr2Row = hub.Rows.Single(row => row.Key == "lr2");
            Assert.IsTrue(lr2Row.HasGauge);
            Assert.IsFalse(lr2Row.IsIndeterminate);
            Assert.AreEqual(8d, lr2Row.Value);
            Assert.AreEqual(10d, lr2Row.Maximum);
            StringAssert.Contains(lr2Row.Detail, Resources.Lr2_song_db_sync_stage_song_rows);
            hub.UpdateLr2SongDbSyncStatus(Lr2SongDbSyncStatusMapper.Create(new Lr2SongDbSyncStatusSnapshot
            {
                Status = Lr2SongDbSyncStatusKind.Running,
                Stage = "final_validation",
                ProcessedCursor = 12,
                TotalCount = 100
            }, DateTime.UtcNow));
            lr2Row = hub.Rows.Single(row => row.Key == "lr2");
            Assert.IsTrue(lr2Row.HasGauge);
            Assert.IsTrue(lr2Row.IsIndeterminate);
            StringAssert.Contains(lr2Row.Detail, Resources.Lr2_song_db_sync_stage_final_validation);
            Assert.AreEqual(startupValue, hub.Rows.Single(row => row.Key == "startup").Value);
            Assert.AreEqual(startupMaximum, hub.Rows.Single(row => row.Key == "startup").Maximum);
            CompleteStartupProgress(owner);
            await delayEntered.Task;
            Assert.IsTrue((GetRow(hub, "lr2") != null));
        }
        finally
        {
            releaseDelay.TrySetResult(true);
        }
        await hidden.Task;
        Assert.AreEqual("lr2", hub.Rows.Single().Key);
        hub.UpdateLr2SongDbSyncStatus(Lr2SongDbSyncStatusMapper.Create(new Lr2SongDbSyncStatusSnapshot
        {
            Status = Lr2SongDbSyncStatusKind.Completed,
            Stage = "completed"
        }, DateTime.UtcNow));
        Assert.IsFalse(hub.Rows.Any(row => row.Key == "lr2"));
    }

    /// <summary>LR2未完了は取消もゲージもない独立警告として残し、状態不在への更新では行を除去します。</summary>
    [TestMethod]
    public void Lr2SongDbSyncPresentation_KeepsIncompleteWarningAndClearsNotNeeded()
    {

        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        Lr2SongDbSyncRuntimeStatus incomplete = Lr2SongDbSyncStatusMapper.Create(
            new Lr2SongDbSyncStatusSnapshot
            {
                Status = Lr2SongDbSyncStatusKind.Incomplete,
                Stage = "folder_rows",
                LastError = "incomplete preparation"
            },
            DateTime.MinValue);

        hub.UpdateLr2SongDbSyncStatus(incomplete);

        Assert.IsTrue((GetRow(hub, "lr2") != null));
        Assert.AreEqual(OperationProgressAction.None, GetRow(hub, "lr2")?.Action);
        Assert.IsFalse(hub.Rows.Single(row => row.Key == "lr2").HasGauge);
        Assert.IsFalse(hub.Rows.Single(row => row.Key == "lr2").IsIndeterminate);

        hub.UpdateLr2SongDbSyncStatus(null);
        Assert.IsFalse(hub.Rows.Any(row => row.Key == "lr2"));

    }

    /// <summary>LR2未完了を起動成功の失敗や進捗増減へ転換せず、起動完了の表示終端後にも独立警告として維持します。</summary>
    [TestMethod]
    public async Task Lr2SongDbSyncIncompleteStatus_RemainsDedicatedWithoutStartupAccounting()
    {

        var delayEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var presentationCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        OperationProgressHubViewModel? hub = null;
        hub = new OperationProgressHubViewModel(
            TestStartupProgressOwnerFactory.Create(
                completionHideDelay: () =>
                {
                    delayEntered.TrySetResult(true);
                    return releaseDelay.Task;
                },
                dispatch: action =>
                {
                    try
                    {
                        action();
                        // 個々の PropertyChanged ではなく、Hub の再計算を含む反映全体を待つ。
                        if (hub != null && !hub.StartupProgress.IsOperationActive && !hub.StartupProgress.IsActive)
                        {
                            presentationCompleted.TrySetResult(true);
                        }
                    }
                    catch (Exception exception)
                    {
                        presentationCompleted.TrySetException(exception);
                        throw;
                    }
                }));
        hub.StartupProgress.StartStartupProgressOperation(StartupProgressOperationKind.Startup);
        double startupValue = hub.StartupProgress.Value;
        double startupMaximum = hub.StartupProgress.Maximum;
        Lr2SongDbSyncRuntimeStatus incomplete = Lr2SongDbSyncStatusMapper.Create(
            new Lr2SongDbSyncStatusSnapshot
            {
                Status = Lr2SongDbSyncStatusKind.Incomplete,
                Stage = "song_rows",
                LastError = "sync failed"
            },
            DateTime.MinValue);

        bool completionScheduled = false;
        try
        {
            hub.UpdateLr2SongDbSyncStatus(incomplete);

            Assert.IsFalse(hub.StartupProgress.IsFailed);
            Assert.AreEqual(startupValue, hub.StartupProgress.Value);
            Assert.AreEqual(startupMaximum, hub.StartupProgress.Maximum);

            Assert.IsTrue((GetRow(hub, "lr2") != null));

            CompleteStartupProgress(hub.StartupProgress);
            completionScheduled = true;
            await delayEntered.Task;
            releaseDelay.TrySetResult(true);
            await presentationCompleted.Task;

            Assert.IsTrue((GetRow(hub, "lr2") != null));
            Assert.AreEqual(OperationProgressAction.None, GetRow(hub, "lr2")?.Action);
        }
        finally
        {
            releaseDelay.TrySetResult(true);
            if (completionScheduled)
            {
                await presentationCompleted.Task;
            }
        }
    }

    /// <summary>起動・全再初期化・差分読込みに対応した実LR2要求だけを必須親へ所属させ、未完了の警告は親終端後も独立行にします。</summary>
    [TestMethod]
    [DataRow(StartupProgressOperationKind.Startup)]
    [DataRow(StartupProgressOperationKind.FullReinitialize)]
    [DataRow(StartupProgressOperationKind.ReloadFileDiff)]
    public void Lr2Rows_AttachOnlyAssociatedRequiredExecutionAndLeaveTerminalWarningIndependent(object operationKindValue)
    {
        var operationKind = (StartupProgressOperationKind)operationKindValue;
        StartupProgressWorkflowOwner owner = TestStartupProgressOwnerFactory.Create();
        long token = owner.StartStartupProgressOperation(operationKind);
        var hub = new OperationProgressHubViewModel(owner);
        hub.BeginBackgroundProgressGeneration(1);
        var request = new OperationProgressRequest(1, token, "lr2_song_db_sync", 3);
        hub.UpdateLr2SongDbSyncStatus(Lr2SongDbSyncStatusMapper.Create(new Lr2SongDbSyncStatusSnapshot
        {
            Status = Lr2SongDbSyncStatusKind.Running,
            Stage = "song_rows",
            StageTotalCount = 5,
            StageProcessedCount = 2
        }, DateTime.UtcNow, request));
        OperationProgressRow dedicated = hub.Rows.Single(row => row.Key == "lr2");
        Assert.AreEqual("startup", dedicated.ParentKey);
        Assert.IsFalse(hub.Rows.Any(row => row.Key.StartsWith("background:")));
        hub.UpdateLr2SongDbSyncStatus(Lr2SongDbSyncStatusMapper.Create(new Lr2SongDbSyncStatusSnapshot
        {
            Status = Lr2SongDbSyncStatusKind.Incomplete
        }, DateTime.UtcNow));
        OperationProgressRow warning = hub.Rows.Single(row => row.Key == "lr2");
        Assert.IsFalse(warning.IsChild);
        Assert.AreEqual(OperationProgressAction.None, warning.Action);
        hub.ResetStartupBackgroundInitializationPresentation();
        Assert.IsTrue(hub.Rows.Any(row => row.Key == "lr2"));
    }

    /// <summary>汎用背景要求と対応する専用件数表示だけを統合し、別要求・別操作の行と専用通知終端後も稼働する汎用処理を維持します。</summary>
    [TestMethod]
    public void PlaylistRows_KeepIndependentRequestsAndMergeOnlyMatchingDedicatedWork()
    {

        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        PlaylistWorkspaceViewModel workspace = AttachPlaylistProgressSources(hub);
        var bmt = new OperationProgressRequest(1, 1, "scheduler:beatoraja_bmt_export_all", 1);
        var repair = new OperationProgressRequest(1, 1, "scheduler:playlist_custom_folder_output_repair", 2);
        OperationProgressRequest other = bmt with { Version = 3 };
        hub.BeginBackgroundProgressGeneration(1);
        hub.BeginStartupBackgroundInitializationPresentation(1, 1);
        hub.UpdateBackgroundTaskProgress(new("beatoraja_bmt_export_all", 1, 1, true, true, bmt));
        hub.UpdateBackgroundTaskProgress(new("playlist_custom_folder_output_repair", 1, 2, true, true, repair));
        workspace.BeginPlaylistSyncProgressOperation();
        workspace.ReportPlaylistSyncProgress(new() { Source = "playlist", IsActive = true, TotalTableCount = 3, CompletedTableCount = 1 });
        workspace.ReportPlaylistSyncProgress(new() { Source = "bmt", OperationId = 7, Request = bmt, Kind = PlaylistSyncProgressKind.BmtOutput, IsActive = true, TotalTableCount = 2, CompletedTableCount = 1 });
        workspace.ReportPlaylistSyncProgress(new() { Source = "bmt", OperationId = 8, Request = other, IsActive = true, TotalTableCount = 4, CompletedTableCount = 2 });
        workspace.ReportPlaylistSyncProgress(new() { Source = "custom_folder_repair", Request = repair, Kind = PlaylistSyncProgressKind.CustomFolderRepair, IsActive = true, TotalTableCount = 5, CompletedTableCount = 1 });
        Assert.AreEqual(5, hub.Rows.Count);
        Assert.IsFalse(hub.Rows.Any(row => row.Key.StartsWith("background:")));
        Assert.IsTrue(hub.Rows.Where(row => row.Key.StartsWith("playlist:bmt:")).All(row => row.ParentKey == "startup_background"));
        Assert.AreEqual(string.Format(Resources.Beatoraja_bmt_export_progress_label_format, 1, 2), hub.Rows.Single(row => row.Key.StartsWith("playlist:bmt:7:")).Label);
        StringAssert.Contains(hub.Rows.Single(row => row.Key.StartsWith("playlist:custom_folder_repair:")).Label, Resources.Statusbar_progress_task_custom_folder_repair);
        workspace.ReportPlaylistSyncProgress(new() { Source = "bmt", OperationId = 7, Request = bmt, IsActive = false });
        Assert.IsFalse(hub.Rows.Any(row => row.Key.StartsWith("playlist:bmt:7:")));
        Assert.IsTrue(hub.Rows.Any(row => row.Key.StartsWith("playlist:bmt:8:")));
        workspace.EndPlaylistSyncProgressOperation();
        workspace.ReportPlaylistSyncProgress(new() { Source = "bmt", OperationId = 8, Request = other, IsActive = false });
        workspace.ReportPlaylistSyncProgress(new() { Source = "custom_folder_repair", Request = repair, IsActive = false });
        Assert.IsFalse(hub.Rows.Any(row => row.Key.StartsWith("playlist:")));
        Assert.AreEqual(3, hub.Rows.Count, "専用件数通知だけの終端では実行中の汎用処理を消さない。");
        hub.UpdateBackgroundTaskProgress(new("beatoraja_bmt_export_all", 1, 1, true, false, bmt));
        hub.UpdateBackgroundTaskProgress(new("playlist_custom_folder_output_repair", 1, 2, true, false, repair));
        hub.ResetStartupBackgroundInitializationPresentation();
        Assert.IsFalse(hub.HasRows);
    }

    /// <summary>外部同期とTable URL取込みを両方の終端順で実行し、同期だけを起動任意親へ所属させて先着終端が他方の件数・対象・親を消しません。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PlaylistRows_SyncAndBeatorajaImportRemainIndependentInEitherCompletionOrder(bool syncCompletesFirst)
    {

        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        var presentation = new ConcurrentQueue<Action>();
        PlaylistWorkspaceViewModel workspace = PlaylistWorkspaceTestPorts.CreateProgressWorkspace(action => action());
        hub.AttachPlaylistProgressSources(workspace, presentation.Enqueue, () => false);
        hub.BeginBackgroundProgressGeneration(1);
        hub.BeginStartupBackgroundInitializationPresentation(1, 1);
        var request = new OperationProgressRequest(1, 1, "external_playlist_sync", 1);
        const string genericKey = "background:external_playlist_sync:1:1:1:external_playlist_sync:1";
        const string syncKey = "playlist:external_playlist_sync:0:1:1:external_playlist_sync:1";
        const string importKey = "playlist:beatoraja_table_url_import:0";
        workspace.BeginPlaylistSyncProgressOperation("external_playlist_sync", request);
        workspace.BeginPlaylistSyncProgressOperation("beatoraja_table_url_import");
        try
        {
            hub.UpdateBackgroundTaskProgress(new("external_playlist_sync", 1, 1, true, true, request));
            workspace.ReportPlaylistSyncProgress(new()
            {
                Source = "beatoraja_table_url_import",
                IsActive = true,
                TotalTableCount = 5,
                CompletedTableCount = 2,
                CurrentTableName = "ImportTarget",
                CurrentUri = new Uri("https://example.test/import.json")
            });
            DrainProgressPresentation(presentation);
            Assert.AreEqual("startup_background", hub.Rows.Single(row => row.Key == genericKey).ParentKey);
            Assert.IsFalse(hub.Rows.Single(row => row.Key == importKey).IsChild);
            Assert.IsFalse(hub.Rows.Any(row => row.Key == syncKey));

            workspace.ReportPlaylistSyncProgress(new()
            {
                Source = "external_playlist_sync",
                Request = request,
                IsActive = true,
                TotalTableCount = 4,
                CompletedTableCount = 1,
                CurrentTableName = "SyncTarget",
                CurrentUri = new Uri("https://example.test/sync.json")
            });
            DrainProgressPresentation(presentation);
            Assert.IsFalse(hub.Rows.Any(row => row.Key == genericKey));
            Assert.AreEqual("startup_background", hub.Rows.Single(row => row.Key == syncKey).ParentKey);
            Assert.IsFalse(hub.Rows.Single(row => row.Key == importKey).IsChild);
            OperationProgressRow surviving = hub.Rows.Single(row => row.Key == (syncCompletesFirst ? importKey : syncKey));
            Assert.AreEqual(syncCompletesFirst ? 2d : 1d, surviving.Value);
            Assert.AreEqual(syncCompletesFirst ? 5d : 4d, surviving.Maximum);
            StringAssert.Contains(surviving.Detail, syncCompletesFirst ? "ImportTarget" : "SyncTarget");

            workspace.EndPlaylistSyncProgressOperation(syncCompletesFirst ? "external_playlist_sync" : "beatoraja_table_url_import", syncCompletesFirst ? request : null);
            if (syncCompletesFirst)
            {
                hub.UpdateBackgroundTaskProgress(new("external_playlist_sync", 1, 1, true, false, request));
            }
            Assert.IsTrue(hub.Rows.Any(row => row.Key == syncKey) && hub.Rows.Any(row => row.Key == importKey),
                "終端の受付は表示callbackの排出を待たない。");
            DrainProgressPresentation(presentation);
            Assert.IsFalse(hub.Rows.Any(row => row.Key == (syncCompletesFirst ? syncKey : importKey)));
            OperationProgressRow remaining = hub.Rows.Single(row => row.Key == surviving.Key);
            Assert.AreEqual(surviving.Value, remaining.Value);
            Assert.AreEqual(surviving.Maximum, remaining.Maximum);
            Assert.AreEqual(surviving.Detail, remaining.Detail);
            Assert.AreEqual(surviving.ParentKey, remaining.ParentKey);
            Assert.IsFalse(hub.Rows.Any(row => row.Key == genericKey));

            workspace.EndPlaylistSyncProgressOperation(syncCompletesFirst ? "beatoraja_table_url_import" : "external_playlist_sync", syncCompletesFirst ? null : request);
            if (!syncCompletesFirst)
            {
                hub.UpdateBackgroundTaskProgress(new("external_playlist_sync", 1, 1, true, false, request));
            }
            Assert.IsTrue(hub.Rows.Any(row => row.Key == surviving.Key));
            DrainProgressPresentation(presentation);
            Assert.IsFalse(hub.Rows.Any(row => row.Key == syncKey || row.Key == importKey || row.Key == genericKey));
        }
        finally
        {
            workspace.EndPlaylistSyncProgressOperation("external_playlist_sync", request);
            workspace.EndPlaylistSyncProgressOperation("beatoraja_table_url_import");
            hub.UpdateBackgroundTaskProgress(new("external_playlist_sync", 1, 1, true, false, request));
            DrainProgressPresentation(presentation);
            hub.ResetStartupBackgroundInitializationPresentation();
        }
    }

    /// <summary>世代切替は既に表示した旧専用行を除き、遅延した旧通知を排出しても現行の専用件数を復活・削除しません。</summary>
    [TestMethod]
    public void PlaylistRows_GenerationChangeRejectsDisplayedAndDelayedOldRequests()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        var pending = new ConcurrentQueue<Action>();
        PlaylistWorkspaceViewModel workspace = PlaylistWorkspaceTestPorts.CreateProgressWorkspace(action => action());
        hub.AttachPlaylistProgressSources(workspace, pending.Enqueue, () => false);
        hub.BeginBackgroundProgressGeneration(1);
        var old = new OperationProgressRequest(1, 11, "external_playlist_sync", 1);
        workspace.ReportPlaylistSyncProgress(new() { Source = "external_playlist_sync", Request = old, IsActive = true, TotalTableCount = 2 });
        DrainProgressPresentation(pending);
        Assert.AreEqual(1, hub.Rows.Count);
        workspace.ReportPlaylistSyncProgress(new() { Source = "external_playlist_sync", Request = old, IsActive = true, TotalTableCount = 3 });
        hub.BeginBackgroundProgressGeneration(2);
        Assert.IsFalse(hub.HasRows);
        DrainProgressPresentation(pending);
        Assert.IsFalse(hub.HasRows);
        var current = new OperationProgressRequest(2, 12, "external_playlist_sync", 2);
        workspace.ReportPlaylistSyncProgress(new() { Source = "external_playlist_sync", Request = current, IsActive = true, TotalTableCount = 4, CompletedTableCount = 1 });
        workspace.ReportPlaylistSyncProgress(new() { Source = "external_playlist_sync", Request = old, IsActive = false });
        DrainProgressPresentation(pending);
        Assert.AreEqual(4d, hub.Rows.Single().Maximum);
        Assert.AreEqual(1d, hub.Rows.Single().Value);
    }

    private static void DrainProgressPresentation(ConcurrentQueue<Action> presentation)
    {
        while (presentation.TryDequeue(out Action? apply))
        {
            apply();
        }
    }

    /// <summary>同時に稼働する初期化子行を親へ所属させ、旧token通知を拒否し、準備件数100%だけでは消さず対応phase完了で除去します。</summary>
    [TestMethod]
    public void InitializationRows_RejectOldTokensKeepConcurrentDetailsAndUsePhaseCompletion()
    {

        StartupProgressWorkflowOwner owner = TestStartupProgressOwnerFactory.Create();
        var hub = new OperationProgressHubViewModel(owner);
        long oldToken = owner.StartStartupProgressOperation(StartupProgressOperationKind.ReloadFileDiff);
        long token = owner.StartStartupProgressOperation(StartupProgressOperationKind.Startup);
        owner.UpdateStartupProgressLibraryInitializationStatuses([
            new(1, BMSLibrary.LibraryInitializationProgressStage.DatabaseLoad, "", 0, 0, "", token),
            new(2, BMSLibrary.LibraryInitializationProgressStage.FileEnumeration, "BMS", 0, 12, "", token),
            new(3, BMSLibrary.LibraryInitializationProgressStage.Lr2FolderFileCheck, "", 8, 8, "folder.lr2", token)]);
        Assert.AreEqual(4, hub.Rows.Count);
        Assert.IsTrue(hub.Rows.Where(row => row.Key != "startup").All(row => row.ParentKey == "startup"));
        Assert.IsTrue(hub.Rows.Single(row => row.Key.Contains("DatabaseLoad")).IsIndeterminate);
        Assert.IsTrue(hub.Rows.Single(row => row.Key.Contains("FileEnumeration")).IsIndeterminate);
        OperationProgressRow lr2 = hub.Rows.Single(row => row.Key.Contains("Lr2FolderFileCheck"));
        Assert.AreEqual(8d, lr2.Maximum);
        Assert.AreEqual(8d, lr2.Value);
        owner.UpdateStartupProgressLibraryInitializationStatuses([
            new(4, BMSLibrary.LibraryInitializationProgressStage.FileDiff, "", 99, 1, "old", oldToken)]);
        Assert.AreEqual(4, hub.Rows.Count);
        owner.MarkStartupProgressPhaseCompleted(StartupProgressPhase.LibraryDatabaseLoadDone, token);
        Assert.IsFalse(hub.Rows.Any(row => row.Key.Contains("DatabaseLoad")));
        Assert.IsTrue(hub.Rows.Any(row => row.Key.Contains("Lr2FolderFileCheck")), "準備数100%を保存成功として消さない。");
        owner.MarkStartupProgressPhaseCompleted(StartupProgressPhase.LibraryFileDiffDone, token);
        Assert.IsFalse(hub.Rows.Any(row => row.Key.Contains("Lr2FolderFileCheck")));
    }

    /// <summary>必須と任意の同時workを別親へ所属させ、旧世代終端は無視して親終端後も個々の実終端または世代更新まで行を維持します。</summary>
    [TestMethod]
    public void BackgroundRows_KeepParallelWorkAndRejectOldGeneration()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.StartupProgress.StartStartupProgressOperation(StartupProgressOperationKind.Startup);
        var score = new OperationProgressRequest(2, 1, "score_hydration_deferred", 2);
        var index = new OperationProgressRequest(2, 1, "scheduler:playlist_library_index_prewarm", 2);
        hub.StartupProgress.TrackStartupProgressScoreHydrationRequested(2, score);
        hub.BeginStartupBackgroundInitializationPresentation(1, 2);
        hub.BeginBackgroundProgressGeneration(2);
        hub.UpdateBackgroundTaskProgress(new("score_hydration_deferred", 2, 2, false, true, score));
        hub.UpdateBackgroundTaskProgress(new("playlist_library_index_prewarm", 2, 2, true, true, index));
        Assert.AreEqual(4, hub.Rows.Count);
        Assert.AreEqual("startup", hub.Rows.Single(row => row.Key.Contains("score_hydration")).ParentKey);
        Assert.AreEqual("startup_background", hub.Rows.Single(row => row.Key.Contains("playlist_library_index")).ParentKey);
        OperationProgressRow current = hub.Rows.Single(row => row.Key.Contains("score_hydration"));
        double parentValue = hub.StartupProgress.Value;
        double parentMaximum = hub.StartupProgress.Maximum;
        hub.UpdateBackgroundTaskProgress(new("score_hydration_deferred", 1, 1, false, false));
        Assert.AreEqual(current, hub.Rows.Single(row => row.Key.Contains("score_hydration")));
        Assert.AreEqual(parentValue, hub.StartupProgress.Value);
        Assert.AreEqual(parentMaximum, hub.StartupProgress.Maximum);
        hub.StartupProgress.ApplyPresentation(false, string.Empty, string.Empty, 0, 1);
        hub.ResetStartupBackgroundInitializationPresentation();
        Assert.IsTrue(hub.Rows.All(row => !row.IsChild));
        hub.UpdateBackgroundTaskProgress(new("score_hydration_deferred", 1, 1, false, false));
        Assert.AreEqual(2, hub.Rows.Count);
        hub.UpdateBackgroundTaskProgress(new("score_hydration_deferred", 2, 2, false, false, score));
        Assert.AreEqual(1, hub.Rows.Count);
        hub.BeginBackgroundProgressGeneration(3);
        Assert.IsFalse(hub.HasRows);
    }

    /// <summary>起動種別・要求source・版が一致した必須スコア実行だけを親へ所属させ、表示用行の所属判定で親進捗を増減させません。</summary>
    [TestMethod]
    [DataRow(false, "score_hydration_deferred", 2, true)] // 起動の必須スコア要求とsource・版が一致します。
    [DataRow(true, "ranking_refresh_deferred", 2, false)] // 全再初期化でも順位は任意workです。
    [DataRow(true, "ranking_refresh_deferred", 1, false)] // 異なる版の順位を必須要求へ混ぜません。
    [DataRow(false, "ranking_refresh_deferred", 2, false)] // 通常起動でもsource不一致の順位は独立します。
    public void ExecutionRows_BelongToParentOnlyForExpectedMatchingRequest(
        bool fullReinitialize, string name, int reportedVersion, bool expectedChild)
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.StartupProgress.StartStartupProgressOperation(fullReinitialize
            ? StartupProgressOperationKind.FullReinitialize : StartupProgressOperationKind.Startup);
        hub.StartupProgress.TrackStartupProgressScoreHydrationRequested(2, new(1, 1, "score_hydration_deferred", 2));
        double parentValue = hub.StartupProgress.Value;
        double parentMaximum = hub.StartupProgress.Maximum;
        hub.BeginBackgroundProgressGeneration(1);
        hub.UpdateBackgroundTaskProgress(new(name, 1, reportedVersion, false, true, new(1, 1, name, reportedVersion)));
        OperationProgressRow execution = hub.Rows.Single(row => row.Key.StartsWith("background:"));
        Assert.AreEqual(expectedChild, execution.IsChild);
        Assert.AreEqual(parentValue, hub.StartupProgress.Value);
        Assert.AreEqual(parentMaximum, hub.StartupProgress.Maximum);
    }

    /// <summary>操作IDの有無にかかわらず同sourceの旧要求終端は新要求の件数・対象を残し、新要求の終端でだけ最後の行を消します。</summary>
    [TestMethod]
    [DataRow(0L)]
    [DataRow(7L)]
    public void PlaylistRows_LateTerminalWithSameSourceAndOperationIdKeepsDifferentAcceptedRequest(long operationId)
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.BeginBackgroundProgressGeneration(1);
        PlaylistWorkspaceViewModel workspace = AttachPlaylistProgressSources(hub);
        var first = new OperationProgressRequest(1, 11, "external_playlist_sync", 1);
        var next = new OperationProgressRequest(1, 12, "external_playlist_sync", 2);
        workspace.ReportPlaylistSyncProgress(new() { Source = "external_playlist_sync", OperationId = operationId, Request = first, IsActive = true, TotalTableCount = 2 });
        workspace.ReportPlaylistSyncProgress(new() { Source = "external_playlist_sync", OperationId = operationId, Request = next, IsActive = true, TotalTableCount = 4, CompletedTableCount = 1, CurrentTableName = "next" });
        Assert.AreEqual(2, hub.Rows.Count);
        workspace.ReportPlaylistSyncProgress(new() { Source = "external_playlist_sync", OperationId = operationId, Request = first, IsActive = false });
        OperationProgressRow remaining = hub.Rows.Single();
        Assert.AreEqual(4d, remaining.Maximum);
        Assert.AreEqual(1d, remaining.Value);
        Assert.AreEqual(string.Format(Resources.Playlist_reload_last_processed_label_format, "next"), remaining.Detail);
        workspace.ReportPlaylistSyncProgress(new() { Source = "external_playlist_sync", OperationId = operationId, Request = next, IsActive = false });
        Assert.IsFalse(hub.HasRows);
    }

    /// <summary>スコア再読込みでは対応するモデル要求の版だけを必須親へ所属させ、任意順位と次版実行を混入させません。</summary>
    [TestMethod]
    [DataRow("score_hydration_deferred")]
    [DataRow("ranking_refresh_deferred")]
    public void ExecutionRows_ScoreOnlyAttachesOnlyMatchingModelRequest(string name)
    {
        StartupProgressWorkflowOwner owner = TestStartupProgressOwnerFactory.Create();
        owner.StartStartupProgressOperation(StartupProgressOperationKind.ScoreOnly);
        var request = new OperationProgressRequest(1, owner.GetActiveStartupProgressOperationToken(), name, 3);
        if (name == "score_hydration_deferred") { owner.TrackStartupProgressScoreHydrationRequested(3, request); }
        var hub = new OperationProgressHubViewModel(owner);
        hub.BeginBackgroundProgressGeneration(1);
        hub.UpdateBackgroundTaskProgress(new(name, 1, 3, false, true, request));
        Assert.AreEqual(name == "score_hydration_deferred", hub.Rows.Single(row => row.Key.StartsWith("background:")).IsChild);
        hub.UpdateBackgroundTaskProgress(new(name, 1, 4, false, true, request with { Version = 4 }));
        Assert.AreEqual(2, hub.Rows.Count(row => row.Key.StartsWith("background:")));
        Assert.IsFalse(hub.Rows.Single(row => row.Key.StartsWith("background:") && row.Key.Contains(":4:")).IsChild);
    }

    /// <summary>自動・手動再取得で逆順の終了通知を即時／予約配送しても件数と終了対象を一体で保ち、同数更新・URI代替と次要求の0件を採用します。対象外の通知は最新値を保ちます。</summary>
    [TestMethod]
    [DataRow("external_playlist_sync", false)]
    [DataRow("external_playlist_sync", true)]
    [DataRow("playlist_manual_reload", false)]
    [DataRow("playlist_manual_reload", true)]
    public void PlaylistReloadPresentation_KeepsProcessedSnapshotAcrossReversedNotifications(string source, bool queued)
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.BeginBackgroundProgressGeneration(1);
        var pending = new Queue<Action>();
        PlaylistWorkspaceViewModel workspace = AttachPlaylistProgressSources(hub,
            action => { if (queued) { pending.Enqueue(action); } else { action(); } });
        OperationProgressRequest? request = source == "external_playlist_sync" ? new(1, 11, source, 1) : null;
        string label = source == "external_playlist_sync"
            ? Resources.Statusbar_progress_task_external_playlist_sync : Resources.Statusbar_progress_task_playlist_manual_reload;
        void Drain() { while (pending.TryDequeue(out Action? action)) { action(); } }
        PlaylistSyncProgressSnapshot Progress(int count, string name, Uri? uri = null) => new()
        {
            Source = source,
            Request = request,
            IsActive = true,
            TotalTableCount = 3,
            CompletedTableCount = count,
            CurrentTableName = name,
            CurrentUri = uri,
            Kind = source == "external_playlist_sync" ? PlaylistSyncProgressKind.ExternalPlaylistSync : PlaylistSyncProgressKind.ManualPlaylistReload
        };

        workspace.ReportPlaylistSyncProgress(Progress(0, string.Empty));
        Drain();
        Assert.AreEqual(string.Empty, hub.Rows.Single().Detail);
        Assert.AreEqual(string.Format(Resources.Playlist_reload_processed_label_format, label, 0, 3), hub.Rows.Single().Label);
        workspace.ReportPlaylistSyncProgress(Progress(2, "B"));
        workspace.ReportPlaylistSyncProgress(Progress(1, "A"));
        Drain();
        OperationProgressRow row = hub.Rows.Single();
        Assert.AreEqual(2d, row.Value);
        Assert.AreEqual(3d, row.Maximum);
        Assert.AreEqual(string.Format(Resources.Playlist_reload_processed_label_format, label, 2, 3), row.Label);
        Assert.AreEqual(string.Format(Resources.Playlist_reload_last_processed_label_format, "B"), row.Detail);

        var uri = new Uri("https://example.invalid/last-completed");
        workspace.ReportPlaylistSyncProgress(Progress(2, string.Empty, uri));
        Drain();
        Assert.AreEqual(string.Format(Resources.Playlist_reload_last_processed_label_format, uri.ToString()), hub.Rows.Single().Detail);
        workspace.ReportPlaylistSyncProgress(new() { Source = source, Request = request, IsActive = false });
        Drain();
        Assert.IsFalse(hub.HasRows);
        request = request is null ? null : request with { Version = 2 };
        workspace.ReportPlaylistSyncProgress(Progress(0, string.Empty));
        Drain();
        Assert.AreEqual(0d, hub.Rows.Single().Value);
        Assert.AreEqual(string.Empty, hub.Rows.Single().Detail);
        workspace.ReportPlaylistSyncProgress(new() { Source = source, Request = request, IsActive = false });
        Drain();

        workspace.ReportPlaylistSyncProgress(new() { IsActive = true, TotalTableCount = 3, CompletedTableCount = 2, CurrentTableName = "B" });
        workspace.ReportPlaylistSyncProgress(new() { IsActive = true, TotalTableCount = 3, CompletedTableCount = 1, CurrentTableName = "A" });
        Drain();
        Assert.AreEqual(1d, hub.Rows.Single().Value);
        Assert.AreEqual("A", hub.Rows.Single().Detail);
    }

    private static OperationProgressRow[] BackfillRows(OperationProgressHubViewModel hub) =>
        [.. hub.Rows.Where(row => row.Key.StartsWith("background:chart_info_backfill:", StringComparison.Ordinal))];

    private static void BackfillExecution(OperationProgressHubViewModel hub, OperationProgressRequest request, bool running) =>
        hub.UpdateBackgroundTaskProgress(new("chart_info_backfill", request.Generation, request.Version, true, running, request));

    private static void BackfillCounts(OperationProgressHubViewModel hub, OperationProgressRequest request, int total, int processed, string path) =>
        hub.UpdateChartInfoBackfillProgress(new((int)request.Version, total, processed, path, request));

    /// <summary>
    /// 条件: 追加親の表示中に起動由来の補完要求の汎用実行通知と専用件数通知を、どちらが先でも届ける。
    /// 期待: 名称行は常に追加親の子の一行で、不定ゲージ、[0/5]、[2/5]と対象、[5/5]の順に同じ行が表示され、終了後は行がない。
    /// 追加親の値・最大値と他の子との相対順は変わらない。
    /// 検出する誤り: 件数行と実行行の二重表示、件数だけで行を作る、親の分母・分子への混入、件数更新による並び替え。
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ChartInfoBackfillRows_StartupOriginMergesExecutionAndCountsIntoOneAdditionalChild(bool executionFirst)
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.BeginBackgroundProgressGeneration(1);
        hub.BeginStartupBackgroundInitializationPresentation(1, 1);
        hub.UpdateAdditionalProgress(new(1, 1, 1, 3, 1, false));
        var catalog = new OperationProgressRequest(1, 1, "scheduler:external_table_catalog", 1);
        var prewarm = new OperationProgressRequest(1, 1, "scheduler:playlist_library_index_prewarm", 2);
        hub.UpdateBackgroundTaskProgress(new("external_table_catalog", 1, 1, true, true, catalog));
        hub.UpdateBackgroundTaskProgress(new("playlist_library_index_prewarm", 1, 2, true, true, prewarm));
        OperationProgressRow parent = hub.Rows.Single(row => row.Key == "startup_background");
        var request = new OperationProgressRequest(1, 1, "chart_info_backfill", 3);

        void AssertShape(string stage, string expectedLabel, string expectedDetail, double value, double maximum, bool indeterminate)
        {
            OperationProgressRow row = BackfillRows(hub).Single();
            Assert.AreEqual(expectedLabel, row.Label, stage);
            Assert.AreEqual(expectedDetail, row.Detail, stage);
            Assert.AreEqual(value, row.Value, stage);
            Assert.AreEqual(maximum, row.Maximum, stage);
            Assert.AreEqual(indeterminate, row.IsIndeterminate, stage);
            Assert.AreEqual("startup_background", row.ParentKey, stage);
            Assert.AreEqual(parent, hub.Rows.Single(item => item.Key == "startup_background"), stage + " 追加親の値・最大値は件数の影響を受けません。");
            string[] children = [.. hub.Rows.Where(item => item.IsChild).Select(item => item.Key)];
            Assert.AreEqual(3, children.Length, stage);
            Assert.IsTrue(children[0].Contains("chart_info_backfill") && children[1].Contains("external_table_catalog")
                && children[2].Contains("playlist_library_index_prewarm"), stage + " 他の子との相対順は変わりません。");
        }

        string phase = Resources.Statusbar_progress_phase_chart_info;
        if (executionFirst)
        {
            BackfillExecution(hub, request, true);
            BackfillCounts(hub, request, 0, 0, string.Empty);
        }
        else
        {
            BackfillCounts(hub, request, 0, 0, string.Empty);
            BackfillCounts(hub, request, 5, 0, string.Empty);
            Assert.AreEqual(0, BackfillRows(hub).Length, "件数通知だけでは行を作りません。");
            BackfillExecution(hub, request, true);
        }

        if (executionFirst)
        {
            AssertShape("unknown total", phase, string.Empty, 0, 1, true);
            BackfillCounts(hub, request, 5, 0, string.Empty);
        }

        AssertShape("0 of 5", "[0/5] " + phase, string.Empty, 0, 5, false);
        BackfillCounts(hub, request, 5, 2, @"C:\bms\B.bms");
        AssertShape("2 of 5", "[2/5] " + phase, @"C:\bms\B.bms", 2, 5, false);
        BackfillCounts(hub, request, 5, 5, @"C:\bms\E.bms");
        AssertShape("5 of 5", "[5/5] " + phase, @"C:\bms\E.bms", 5, 5, false);
        BackfillExecution(hub, request, false);
        Assert.AreEqual(0, BackfillRows(hub).Length);
        BackfillCounts(hub, request, 5, 5, @"C:\bms\late.bms");
        Assert.AreEqual(0, BackfillRows(hub).Length, "終了後に遅れた件数で行は戻りません。");
    }

    /// <summary>
    /// 条件: 追加親が別操作・非表示、または操作トークン0の補完要求に、実行通知と件数通知を届ける。
    /// 期待: 親なしの独立行が一行で、件数と対象パスを表示し、終了で消える。
    /// 検出する誤り: 起動由来でない補完を追加親の子にする、独立行の件数を落とす。
    /// </summary>
    [TestMethod]
    [DataRow(false, 5L)] // 差分再読込みなど、追加親を表示しない操作です。
    [DataRow(false, 0L)] // 操作トークンを持たない要求です。
    [DataRow(true, 5L)] // 追加親は別の操作の起動由来で、トークンが一致しません。
    public void ChartInfoBackfillRows_NonStartupOriginStaysIndependentWithCounts(bool additionalParentVisible, long token)
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.BeginBackgroundProgressGeneration(1);
        if (additionalParentVisible) { hub.BeginStartupBackgroundInitializationPresentation(1, 1); }
        var request = new OperationProgressRequest(1, token, "chart_info_backfill", 2);
        BackfillExecution(hub, request, true);
        BackfillCounts(hub, request, 4, 1, @"C:\bms\diff.bms");
        OperationProgressRow row = BackfillRows(hub).Single();
        Assert.AreEqual(string.Empty, row.ParentKey);
        Assert.AreEqual("[1/4] " + Resources.Statusbar_progress_phase_chart_info, row.Label);
        Assert.AreEqual(@"C:\bms\diff.bms", row.Detail);
        Assert.AreEqual(1d, row.Value);
        Assert.AreEqual(4d, row.Maximum);
        BackfillExecution(hub, request, false);
        Assert.AreEqual(0, BackfillRows(hub).Length);
    }

    /// <summary>
    /// 条件: 要求AとBの件数を交互に送り、Aの終端後にAの遅れた件数を送る。さらに表示世代を進め、版番号がAと同じ別世代の要求Cを流す。
    /// 期待: Bの行はAの件数で変わらずAの終端で消えない。旧世代の件数・終端でCの行は変わらず消えない。
    /// 検出する誤り: 版番号だけの照合、直近の件数の流用、要求Aの終端によるBの削除。
    /// </summary>
    [TestMethod]
    public void ChartInfoBackfillRows_OtherRequestOrGenerationNeverUpdatesCurrentRow()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.BeginBackgroundProgressGeneration(1);
        var a = new OperationProgressRequest(1, 0, "chart_info_backfill", 1);
        var b = new OperationProgressRequest(1, 0, "chart_info_backfill", 2);
        BackfillExecution(hub, a, true);
        BackfillExecution(hub, b, true);
        BackfillCounts(hub, a, 10, 1, "a1");
        BackfillCounts(hub, b, 20, 2, "b1");
        BackfillCounts(hub, a, 10, 3, "a3");
        OperationProgressRow BRow() => BackfillRows(hub).Single(row => row.Key.EndsWith(":" + b.Version, StringComparison.Ordinal));
        Assert.AreEqual("b1", BRow().Detail);
        Assert.AreEqual(2d, BRow().Value);
        BackfillExecution(hub, a, false);
        Assert.AreEqual(1, BackfillRows(hub).Length);
        OperationProgressRow beforeLate = BRow();
        BackfillCounts(hub, a, 10, 9, "a9");
        Assert.AreEqual(beforeLate, BRow());
        Assert.AreEqual(1, BackfillRows(hub).Length, "終端後のAの件数でAの行は戻りません。");
        BackfillExecution(hub, b, false);
        Assert.AreEqual(0, BackfillRows(hub).Length);

        hub.BeginBackgroundProgressGeneration(2);
        var c = new OperationProgressRequest(2, 0, "chart_info_backfill", 1);
        BackfillExecution(hub, c, true);
        BackfillCounts(hub, c, 30, 4, "c4");
        OperationProgressRow current = BackfillRows(hub).Single();
        BackfillCounts(hub, a, 10, 5, "old");
        BackfillExecution(hub, a, true);
        BackfillExecution(hub, a, false);
        Assert.AreEqual(current, BackfillRows(hub).Single(), "旧世代の同じ版の通知は現在の行を変えません。");
        BackfillExecution(hub, c, false);
        Assert.AreEqual(0, BackfillRows(hub).Length);
    }

    /// <summary>
    /// 条件: 起動由来の補完行の表示中に、追加親の消去と表示世代の更新を行う。他の種類の旧世代の実行行も並べる。
    /// 期待: 補完行は件数・対象を保って親なしの独立行として残り、その後の同じ要求の件数が反映され、旧世代の終了通知で消える。他の種類の旧世代行は従来どおり消える。
    /// 検出する誤り: 世代更新で実行中の補完の行を消す、旧世代の終了通知が届かず行が残り続ける、他の種類の世代規則の変更。
    /// </summary>
    [TestMethod]
    public void ChartInfoBackfillRows_GenerationChangeKeepsRunningBackfillAsIndependentRowUntilTerminal()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.BeginBackgroundProgressGeneration(1);
        hub.BeginStartupBackgroundInitializationPresentation(1, 1);
        var request = new OperationProgressRequest(1, 1, "chart_info_backfill", 4);
        var other = new OperationProgressRequest(1, 1, "scheduler:external_table_catalog", 5);
        BackfillExecution(hub, request, true);
        BackfillCounts(hub, request, 8, 3, @"C:\bms\keep.bms");
        hub.UpdateBackgroundTaskProgress(new("external_table_catalog", 1, 5, true, true, other));
        Assert.IsTrue(BackfillRows(hub).Single().IsChild);
        Assert.AreEqual(1, hub.Rows.Count(row => row.Key.Contains("external_table_catalog")));

        hub.ResetStartupBackgroundInitializationPresentation();
        hub.BeginBackgroundProgressGeneration(2);
        OperationProgressRow kept = BackfillRows(hub).Single();
        Assert.AreEqual(string.Empty, kept.ParentKey);
        Assert.AreEqual("[3/8] " + Resources.Statusbar_progress_phase_chart_info, kept.Label);
        Assert.AreEqual(@"C:\bms\keep.bms", kept.Detail);
        Assert.AreEqual(0, hub.Rows.Count(row => row.Key.Contains("external_table_catalog")), "他の種類の旧世代の行は消えます。");

        BackfillCounts(hub, request, 8, 6, @"C:\bms\later.bms");
        kept = BackfillRows(hub).Single();
        Assert.AreEqual("[6/8] " + Resources.Statusbar_progress_phase_chart_info, kept.Label);
        Assert.AreEqual(@"C:\bms\later.bms", kept.Detail);

        BackfillExecution(hub, request, false);
        Assert.IsFalse(hub.HasRows);
    }

    /// <summary>
    /// 条件: 起動由来の補完要求が受理された後、待機中に表示世代が更新され、旧世代のままの要求で開始通知と件数が届く。
    /// 期待: 件数と対象パスを持つ親なしの独立行が一行出て、その要求の終了通知で消える。他の種類の旧世代の開始通知は行を作らない。
    /// 検出する誤り: 旧世代の開始通知の棄却による全件再解析中の行の欠落、旧世代の通知の他の行への適用。
    /// </summary>
    [TestMethod]
    public void ChartInfoBackfillRows_StartAfterGenerationChangeStillShowsIndependentRowUntilTerminal()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.BeginBackgroundProgressGeneration(1);
        hub.BeginStartupBackgroundInitializationPresentation(1, 1);
        var request = new OperationProgressRequest(1, 1, "chart_info_backfill", 4);
        hub.ResetStartupBackgroundInitializationPresentation();
        hub.BeginBackgroundProgressGeneration(2);
        hub.UpdateBackgroundTaskProgress(new("external_table_catalog", 1, 5, true, true, new(1, 1, "scheduler:external_table_catalog", 5)));
        Assert.IsFalse(hub.HasRows, "他の種類の旧世代の開始通知は行を作りません。");
        BackfillCounts(hub, request, 6, 2, @"C:\bms\late.bms");
        BackfillExecution(hub, request, true);
        OperationProgressRow row = BackfillRows(hub).Single();
        Assert.AreEqual(string.Empty, row.ParentKey);
        Assert.AreEqual("[2/6] " + Resources.Statusbar_progress_phase_chart_info, row.Label);
        Assert.AreEqual(@"C:\bms\late.bms", row.Detail);
        BackfillExecution(hub, request, false);
        Assert.IsFalse(hub.HasRows);
    }

    /// <summary>
    /// 条件: UI投入を手動の待ち行列にして、補完の件数を1000件、未反映のまま送る。続けて1件送り、さらに終了通知を適用した後で保留分を反映する。
    /// 期待: 未反映の投入は一件で、反映後は最後の件数と対象になる。反映後の通知は新しく一件投入される。終了後に保留分を反映しても行は戻らない。
    /// 検出する誤り: 通知ごとのUI投入、最新値でない反映、反映後の通知の取りこぼし、終了後の行の復活。
    /// </summary>
    [TestMethod]
    public void ChartInfoBackfillProgress_HighFrequencyCountsKeepOnePendingPostAndShowLatest()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        var pending = new ConcurrentQueue<Action>();
        hub.AttachChartInfoBackfillProgressSource(pending.Enqueue);
        hub.BeginBackgroundProgressGeneration(1);
        var request = new OperationProgressRequest(1, 0, "chart_info_backfill", 1);
        BackfillExecution(hub, request, true);
        for (int index = 1; index <= 1000; index++) { BackfillCounts(hub, request, 1000, index, "p" + index); }
        Assert.IsTrue(pending.Count <= 1, "未反映の投入は一件以下です。");
        Assert.IsTrue(BackfillRows(hub).Single().IsIndeterminate, "反映前は件数を表示しません。");
        DrainProgressPresentation(pending);
        OperationProgressRow row = BackfillRows(hub).Single();
        Assert.AreEqual("[1000/1000] " + Resources.Statusbar_progress_phase_chart_info, row.Label);
        Assert.AreEqual("p1000", row.Detail);

        BackfillCounts(hub, request, 1001, 1001, "next");
        Assert.AreEqual(1, pending.Count, "反映後の通知は新しく一件投入されます。");
        BackfillCounts(hub, request, 1002, 1002, "latest");
        Assert.AreEqual(1, pending.Count);
        BackfillExecution(hub, request, false);
        DrainProgressPresentation(pending);
        Assert.AreEqual(0, BackfillRows(hub).Length, "終了後に保留分を反映しても行は戻りません。");
    }

    /// <summary>
    /// 多数の対象を続けて削除しても、未反映のUI投入を一件に保ち、反映時点の最後の件数と対象を表示します。
    /// 取消の受付後と反映中は取消操作を持たず、終端後は保留した投入を反映しても行が戻りません。
    /// </summary>
    [TestMethod]
    public void ChartDeletionProgress_KeepsOnePendingPostAndFollowsCancellationAndApplying()
    {
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        var pending = new ConcurrentQueue<Action>();
        var deletion = new ChartDeletionProgressOwner();
        hub.AttachChartDeletionProgressSource(deletion, new RegularChartListOwnerTestSupport.ActionQueueUiScheduler(pending.Enqueue));
        ChartDeletionProgressControl control = deletion.Begin();
        for (int index = 0; index <= 1000; index++) { control.Report(index, 2000, "p" + index); }
        Assert.AreEqual(1, pending.Count, "未反映の投入は一件です。");
        DrainProgressPresentation(pending);
        OperationProgressRow row = GetRow(hub, "chart_deletion")!;
        Assert.AreEqual(string.Format(Resources.Statusbar_progress_chart_deletion_format, 1000, 2000), row.Label);
        Assert.AreEqual("p1000", row.Detail);
        Assert.AreEqual(1000d, row.Value);
        Assert.AreEqual(2000d, row.Maximum);
        Assert.AreEqual(OperationProgressAction.CancelChartDeletion, row.Action);
        Assert.IsTrue(row.CanCancel);

        deletion.Cancel(row.ExecutionId);
        DrainProgressPresentation(pending);
        Assert.AreEqual(OperationProgressAction.None, GetRow(hub, "chart_deletion")!.Action);
        Assert.IsTrue(control.IsCancellationRequested);

        control.EnterApplying();
        DrainProgressPresentation(pending);
        row = GetRow(hub, "chart_deletion")!;
        Assert.AreEqual(Resources.Statusbar_progress_chart_deletion_applying, row.Label);
        Assert.IsTrue(row.IsIndeterminate);
        Assert.AreEqual(OperationProgressAction.None, row.Action);

        control.Report(1, 1, "pending at end");
        deletion.End();
        control.Report(1, 1, "after end");
        DrainProgressPresentation(pending);
        Assert.IsNull(GetRow(hub, "chart_deletion"));
    }

    private static OperationProgressRow? GetRow(OperationProgressHubViewModel hub, string key) =>
        hub.Rows.SingleOrDefault(row => row.Key == key);

    private static OperationProgressRow? GetPipelineRow(OperationProgressHubViewModel hub) =>
        GetRow(hub, "install") ?? GetRow(hub, "estimate");

    private static void CompleteStartupProgress(StartupProgressWorkflowOwner owner)
    {
        owner.TryCompleteStartupProgressLibraryDatabaseLoad(1);
        owner.TryCompleteStartupProgressLibraryFileEnumeration(1);
        owner.TryCompleteStartupProgressLibraryFileDiff(1);
        owner.MarkStartupProgressPhaseCompleted(
            StartupProgressPhase.StartupReadyData,
            owner.GetActiveStartupProgressOperationToken());
        owner.MarkStartupProgressPhaseCompleted(
            StartupProgressPhase.StartupReadyUi,
            owner.GetActiveStartupProgressOperationToken());
        owner.MarkStartupProgressPhaseCompleted(
            StartupProgressPhase.StartupReadyOperable,
            owner.GetActiveStartupProgressOperationToken());
        foreach (StartupProgressPhase phase in new[]
        {
            StartupProgressPhase.PlaylistEntriesHydrationDone,
            StartupProgressPhase.ChartInfoHydrationDone,
            StartupProgressPhase.ScoreHydrationDone
        })
        {
            owner.SkipStartupProgressPhaseIfExpected(
                phase,
                "test",
                owner.GetActiveStartupProgressOperationToken());
        }
        owner.CompleteRequiredInitialization(owner.GetActiveStartupProgressOperationToken());
    }

    private static PlaylistWorkspaceViewModel AttachPlaylistProgressSources(
        OperationProgressHubViewModel hub,
        Action<Action>? dispatch = null,
        Func<bool>? shellClosingPredicate = null)
    {
        Action<Action> actualDispatch = dispatch ?? (action => action());
        PlaylistWorkspaceViewModel workspace = PlaylistWorkspaceTestPorts.CreateProgressWorkspace(
            actualDispatch,
            dialogService: new AcceptedDialogService());
        hub.AttachPlaylistProgressSources(
            workspace,
            actualDispatch,
            shellClosingPredicate ?? (() => false));
        return workspace;
    }

    private sealed class ProgressWorkflowFixture : IDisposable
    {
        private readonly TestWorkspace ownedWorkspace;
        private readonly string root;
        private readonly ManualResetEventSlim packageRelease = new(false);
        private readonly ManualResetEventSlim maintenanceRelease = new(false);
        private readonly ManualResetEventSlim folderRelease = new(false);
        private int packageExecutionCount;

        private ProgressWorkflowFixture(
            TestWorkspace ownedWorkspace, string root,
            PackageInstallWorkflowOwner package,
            ChartMaintenanceWorkflowOwner maintenance,
            FolderAutoRenameWorkflowOwner folder,
            ManualResetEventSlim packageProgressStarted,
            ManualResetEventSlim maintenanceProgressStarted,
            ManualResetEventSlim folderProgressStarted)
        {
            this.ownedWorkspace = ownedWorkspace;
            this.root = root;
            Package = package;
            Maintenance = maintenance;
            Folder = folder;
            PackageProgressStarted = packageProgressStarted;
            MaintenanceProgressStarted = maintenanceProgressStarted;
            FolderProgressStarted = folderProgressStarted;
        }

        internal PackageInstallWorkflowOwner Package { get; }

        /// <summary>受理した実導入処理がmutation portへ到達した回数を取得します。</summary>
        internal int PackageExecutionCount => Volatile.Read(ref packageExecutionCount);

        internal ChartMaintenanceWorkflowOwner Maintenance { get; }

        internal FolderAutoRenameWorkflowOwner Folder { get; }

        internal ManualResetEventSlim PackageProgressStarted { get; }

        internal ManualResetEventSlim MaintenanceProgressStarted { get; }

        internal ManualResetEventSlim FolderProgressStarted { get; }

        /// <summary>実行中のフォルダ自動改名へ渡された進捗の書込み先です。<see cref="FolderProgressStarted"/> の後に使えます。</summary>
        internal IFolderAutoRenameProgressWriter FolderProgressWriter { get; private set; } = null!;

        internal static ProgressWorkflowFixture Create(OperationProgressHubViewModel hub, int packageTotalCount = 5,
            int? pendingCount = null, TimeProvider? progressClock = null, Action<IPackageInstallProgressWriter>? observeWriter = null)
        {
            var ownedWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
            try
            {
                var databaseScope = new ApplicationDatabaseScope();
                string root = Path.Combine(ownedWorkspace.RootDirectory, nameof(OperationProgressHubViewModelTests), Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                string databasePath = Path.Combine(root, "song.db");
                File.WriteAllBytes(databasePath, []);
                using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(databasePath))
                {
                }
                Settings headlessLibrarySettings = TestSettingsFactory.CreateIsolatedSettings(values => values.OperationModeLR2DB = false);
                BMSLibrary library = new TestBmsLibrary(databaseScope, databasePath, null, null, string.Empty, () => BmsLibraryOptionsSnapshot.CreateCurrent(headlessLibrarySettings), TestBmsFactory.IsolatedApplicationPaths, uiScheduler: new TestUiScheduler(() => null), settings: headlessLibrarySettings);
                var packageProgressStarted = new ManualResetEventSlim(false);
                var maintenanceProgressStarted = new ManualResetEventSlim(false);
                var folderProgressStarted = new ManualResetEventSlim(false);
                ProgressWorkflowFixture fixture = null!;
                var package = new PackageInstallWorkflowOwner(
                    new FileDbReportRecordingDialogs(),
                    new ChartFileOperationSynchronizer(),
                    new ChartMutationActivityOwner(),
                    new DelegatePackageInstallMutationPort((current, paths, token, progressWriter) =>
                    {
                        Interlocked.Increment(ref fixture.packageExecutionCount);
                        progressWriter.TryWrite(PackageInstallProgressUpdate.SourceProcessed());
                        progressWriter.TryWrite(PackageInstallProgressUpdate.ArchiveExtractStarted(paths.FirstOrDefault() ?? string.Empty, 2, packageTotalCount));
                        observeWriter?.Invoke(progressWriter);
                        packageProgressStarted.Set();
                        fixture.packageRelease.Wait();
                        return new PackageInstallCommandResult([], null, pendingCount: pendingCount);
                    }),
                    new NoOpChartMutationPlaybackPort(),
                    action =>
                    {
                        action();
                        return true;
                    }, progressClock: progressClock);
                var maintenance = new ChartMaintenanceWorkflowOwner(
                    (current, progress, token, capability, readFailures) =>
                    {
                        progress(new MaintenanceWorkflowProgress { TotalCount = 1, ProcessedCount = 1 });
                        maintenanceProgressStarted.Set();
                        fixture.maintenanceRelease.Wait();
                        return new MaintenanceWorkflowResult();
                    },
                    action => Task.Factory.StartNew(
                        action,
                        CancellationToken.None,
                        TaskCreationOptions.LongRunning,
                        TaskScheduler.Default),
                    action => action(),
                    dialogs: new AcceptedDialogService(),
                    executeSelected: (current, request, progress, token, capability, readFailures) =>
                    {
                        progress(new MaintenanceWorkflowProgress { TotalCount = 1, ProcessedCount = 1 });
                        maintenanceProgressStarted.Set();
                        fixture.maintenanceRelease.Wait();
                        return new MaintenanceWorkflowResult { Canceled = token.IsCancellationRequested };
                    },
                    executeEncoding: (current, request, progress, token, capability, readFailures) =>
                    {
                        progress(new MaintenanceWorkflowProgress { TotalCount = 1, ProcessedCount = 1 });
                        maintenanceProgressStarted.Set();
                        fixture.maintenanceRelease.Wait();
                        return new MaintenanceWorkflowResult { Canceled = token.IsCancellationRequested };
                    });
                var folder = new FolderAutoRenameWorkflowOwner(
                    new ChartFileOperationSynchronizer(),
                    new ChartMutationActivityOwner(),
                    new ProgressFolderAutoRenameMutationPort(
                        (current, request, progress) => new FolderAutoRenameExecutionResult(),
                        (current, parentDirectory, progress) =>
                        {
                            progress.TryWrite(new FolderAutoRenameProgressUpdate(1, 1, "source"));
                            fixture.FolderProgressWriter = progress;
                            folderProgressStarted.Set();
                            fixture.folderRelease.Wait();
                            return new AutoRenameBatchResult(false, 0, LibraryMutationSessionReceipt.Empty);
                        },
                        (current, parentDirectory) => true),
                    new NoOpChartMutationPlaybackPort(),
                    action => Task.Factory.StartNew(
                        action,
                        CancellationToken.None,
                        TaskCreationOptions.LongRunning,
                        TaskScheduler.Default).Unwrap(),
                    action => action(),
                    dialogs: new AcceptedDialogService());
                fixture = new ProgressWorkflowFixture(ownedWorkspace,
                    root,
                    package,
                    maintenance,
                    folder,
                    packageProgressStarted,
                    maintenanceProgressStarted,
                    folderProgressStarted);
                hub.AttachWorkflowProgressSources(package, maintenance, folder);
                package.AttachLibrary(library);
                maintenance.AttachLibrary(library);
                folder.AttachLibrary(library);
                return fixture;

            }
            catch (Exception primaryFailure)
            {
                try { ownedWorkspace.Dispose(); }
                catch (Exception cleanupFailure) { throw new AggregateException(primaryFailure, cleanupFailure); }
                throw;
            }
        }

        internal void StartPackageProgress()
        {
            Package.Enqueue([Path.Combine(root, "drop.zip")]);
            PackageProgressStarted.Wait();
        }

        internal void ReleasePackageProgress()
        {
            packageRelease.Set();
        }

        /// <summary>選択の再スキャンの結果を待たずに開始します。結果は実行の終端まで返りません。</summary>
        internal Task<SelectedChartResourceHealthWorkflowResult> StartSelectedMaintenanceProgress()
        {
            var chart = new ChartFile(ChartFileKind.Bms, Path.Combine(root, "selected.bms"), "selected-hash", null, "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, null);
            var target = new ChartOperationTarget(
                chart, null, ChartOperationSourceScope.Library, isOwned: true, isPending: false, isPlaylistMissing: false,
                ChartOperationCapabilities.RunResourceHealthCheck);
            Assert.IsTrue(ChartResourceHealthRequest.TryCreate([target], out ChartResourceHealthRequest? request));
            return Maintenance.RequestSelectedAsync(request!);
        }

        /// <summary>文字コード操作（再判定）の結果を待たずに開始します。結果は実行の終端まで返りません。</summary>
        internal Task<SelectedChartResourceHealthWorkflowResult> StartEncodingMaintenanceProgress()
        {
            var chart = new ChartFile(ChartFileKind.Bms, Path.Combine(root, "encoding.bms"), "encoding-hash", null, "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, null);
            var target = new ChartOperationTarget(
                chart, null, ChartOperationSourceScope.Library, isOwned: true, isPending: false, isPlaylistMissing: false,
                ChartOperationCapabilities.RunBmsEncodingFix);
            return Maintenance.RequestEncodingAsync(new SelectedChartEncodingRequest([target], string.Empty, redetect: true));
        }

        /// <summary>保守の実行の開始の合図と解放を初期化し、続く実行を同じ手順で観測できるようにします。</summary>
        internal void ResetMaintenanceProgressStart()
        {
            MaintenanceProgressStarted.Reset();
            maintenanceRelease.Reset();
        }

        internal void StartMaintenanceProgress()
        {
            Assert.IsTrue(Maintenance.RequestStartAsync().GetAwaiter().GetResult().Started);
        }

        internal void ReleaseMaintenanceProgress()
        {
            maintenanceRelease.Set();
        }

        internal void StartFolderRenameProgress()
        {
            Folder.RequestStartAllAsync(root).GetAwaiter().GetResult();
        }

        internal void ReleaseFolderRenameProgress()
        {
            folderRelease.Set();
        }

        public void Dispose()
        {
            packageRelease.Set();
            maintenanceRelease.Set();
            folderRelease.Set();
            Package.WaitForIdleAsync().Wait();
            Maintenance.WaitForIdleAsync().Wait();
            Folder.WaitForIdleAsync().Wait();
            packageRelease.Dispose();
            maintenanceRelease.Dispose();
            folderRelease.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true); ownedWorkspace.Dispose();
            }
        }
    }

    private sealed class ProgressFolderAutoRenameMutationPort : IFolderAutoRenameMutationPort
    {
        private readonly Func<BMSLibrary, ChartFolderAutoRenameRequest, IFolderAutoRenameProgressWriter, FolderAutoRenameExecutionResult> selected;
        private readonly Func<BMSLibrary, string, IFolderAutoRenameProgressWriter, AutoRenameBatchResult> all;
        private readonly Func<BMSLibrary, string, bool> hasTargets;

        internal ProgressFolderAutoRenameMutationPort(
            Func<BMSLibrary, ChartFolderAutoRenameRequest, IFolderAutoRenameProgressWriter, FolderAutoRenameExecutionResult> selected,
            Func<BMSLibrary, string, IFolderAutoRenameProgressWriter, AutoRenameBatchResult> all,
            Func<BMSLibrary, string, bool> hasTargets)
        {
            this.selected = selected;
            this.all = all;
            this.hasTargets = hasTargets;
        }

        public bool HasTargets(BMSLibrary library, string parentDirectory) => hasTargets(library, parentDirectory);

        public FolderAutoRenameExecutionResult RenameSelectedWithProgress(
            BMSLibrary library,
            ChartFolderAutoRenameRequest request,
            IFolderAutoRenameProgressWriter progressWriter,
            LibraryOperationNotices notices) => selected(library, request, progressWriter);

        public AutoRenameBatchResult RenameAllWithReceiptWithProgress(
            BMSLibrary library,
            string parentDirectory,
            IFolderAutoRenameProgressWriter progressWriter,
            LibraryOperationNotices notices) => all(library, parentDirectory, progressWriter);
    }

    private sealed class AcceptedDialogService : IUiDialogService
    {
        public Task<UiDialogResult> ShowMessageAsync(UiMessageRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));

        public Task<UiDialogResult> ConfirmAsync(UiConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));

        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(
            UiWindowDialogRequest<TWindow, TResult> request,
            CancellationToken cancellationToken = default)
            where TWindow : Window => throw new NotSupportedException();

        public Task<UiFilePickerResult> PickFileAsync(UiFilePickerRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<UiFolderPickerResult> PickFolderAsync(UiFolderPickerRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<UiSaveFilePickerResult> PickSaveFileAsync(UiSaveFilePickerRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<UiProgressResult> RunWithProgressAsync(
            UiProgressRequest request,
            Func<UiProgressContext, Task> operation,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class BlockingPlaylistUrlDownloadGateway : IPlaylistUrlDownloadGateway
    {
        private readonly string temporaryDirectory;

        internal BlockingPlaylistUrlDownloadGateway(string temporaryDirectory)
        {
            this.temporaryDirectory = temporaryDirectory;
        }

        internal ManualResetEventSlim ReadStarted { get; } = new(false);

        internal TaskCompletionSource<AppHttpResponse> Response { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AppHttpResponse> OpenReadAsync(Uri uri, TimeSpan headerTimeout, CancellationToken cancellationToken)
        {
            ReadStarted.Set();
            return Response.Task;
        }

        public string GetTemporaryDirectory() => temporaryDirectory;

        public FileStream OpenWrite(string path, FileMode mode, FileAccess access, FileShare share) =>
            new(path, mode, access, share);

        public bool FileExists(string path) => File.Exists(path);

        public void DeleteFile(string path) => File.Delete(path);
    }

}
