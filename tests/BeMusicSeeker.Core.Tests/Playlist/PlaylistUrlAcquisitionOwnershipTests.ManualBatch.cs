using System.Net;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>最後の取得結果を通知してから取得終端までの間も、同じ実行を表示していた行からの取消を受け付けません。</summary>
    [TestMethod]
    public async Task ManualBatch_RejectsSameExecutionCancellationAfterLastResult()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        var dialogs = new RecordingPlaylistUrlDialogService();
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var url = new Uri("https://example.invalid/unavailable.zip");
        gateway.AddResponse(url, () => new AppHttpResponse(url, new HttpResponseMessage(HttpStatusCode.NotFound), Stream.Null));
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, log.Enqueue), dialogService: dialogs);
        long activeId = 0;
        long finishedId = 0;
        int finishedNotifications = 0;
        bool cancelWasOff = false;
        workspace.PlaylistUrlDownloadStatusChanged += (_, snapshot) =>
        {
            if (!snapshot.IsActive) { return; }
            if (snapshot.CanCancel && snapshot.CompletedCount == 0) { activeId = snapshot.ExecutionId; }
            if (snapshot.TotalCount != 1 || snapshot.CompletedCount != 1 || ++finishedNotifications != 1) { return; }
            finishedId = snapshot.ExecutionId;
            cancelWasOff = !snapshot.CanCancel;
            // 最後の結果の公開中に、画面に残っている取消を同じ取得へ届けます。
            workspace.CancelPlaylistUrlDownload(activeId);
        };

        Task run = workspace.RunPlaylistUrlBatchAsync([url], isDiffUrl: false);
        try
        {
            await run.WaitAsync(TestContext.CancellationToken);
            Assert.AreNotEqual(0L, activeId);
            Assert.AreEqual(activeId, finishedId);
            Assert.IsTrue(cancelWasOff);
            Assert.AreEqual(1, finishedNotifications);
            Assert.IsFalse(log.Any(message => message.StartsWith("playlist_url_download cancel_requested", StringComparison.Ordinal)));
            Assert.IsFalse(workspace.IsPlaylistUrlDownloadRunning);
            Assert.AreEqual(ManualSummary(1, 0, failed: 1), dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            if (!run.IsCompleted) { workspace.RequestPlaylistUrlShutdown(); }
            await run;
        }
    }

    /// <summary>セルから明示された候補のホスト名が使えない場合、次のミラーを導入し、候補を使い切った場合だけ元ページを一度開きます。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ManualCell_InvalidIdnHostTriesTheNextMirror(bool withMirror)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri work = new("https://bmssearch.net/bmses/song"), mirror = new("https://mirror.invalid/a.zip");
        const string invalid = "https://example.org／bms/song.zip";
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        string html = BmsSearchRelatedWorkHtml(withMirror ? [("CORE", invalid), ("CORE", mirror.AbsoluteUri)] : [("CORE", invalid)], []);
        gateway.AddResponse(work, () => CollectionTextResponse(work, html, "text/html"));
        gateway.AddResponse(mirror, () => CollectionResponse(mirror, "mirror"));
        var browser = new List<Uri>();
        var installed = new List<string>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new() { AutoInstall = true, ScanBmsFilesOnStartup = true }, new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            installSink: paths => { installed.Add(File.ReadAllText(paths.Single())); return true; }, browserSink: browser.Add);

        await workspace.RunSinglePlaylistUrlAsync(CollectionRow(CollectionMd5s[0], work.AbsoluteUri), isDiffUrl: false)
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(withMirror ? new[] { work, mirror } : [work], gateway.RequestedUris);
        CollectionAssert.AreEqual(withMirror ? new[] { "mirror" } : [], installed);
        CollectionAssert.AreEqual(withMirror ? Array.Empty<Uri>() : [work], browser);
    }

    /// <summary>複数行の取得は送信不能な明示候補を失敗、推測アンカーだけの行を要ブラウザーに数え、正常な行を一回の導入へ渡します。</summary>
    [TestMethod]
    public async Task ManualBatch_InvalidIdnHostPreservesOtherRows()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string invalid = "https://example.org／bms/song.zip";
        Uri author = new("https://author.invalid/works"), mirror = new("https://mirror.invalid/a.zip");
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(author, () => CollectionTextResponse(author, $"""<a href="{invalid}">配布</a>""", "text/html"));
        gateway.AddResponse(mirror, () => CollectionResponse(mirror, "mirror"));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var installed = new List<string>();
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new() { AutoInstall = true, ScanBmsFilesOnStartup = true }, new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            installSink: paths => { installed.Add(File.ReadAllText(paths.Single())); return true; }, browserSink: browser.Add, dialogService: dialogs);

        await workspace.RunPlaylistUrlActionAsync([CollectionRow(CollectionMd5s[1], invalid), CollectionRow(CollectionMd5s[2], author.AbsoluteUri),
            CollectionRow(CollectionMd5s[0], mirror.AbsoluteUri)], isDiffUrl: false).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEquivalent(new[] { author, mirror }, gateway.RequestedUris);
        CollectionAssert.AreEqual(new[] { "mirror" }, installed);
        Assert.IsEmpty(browser);
        Assert.AreEqual(ManualSummary(3, 1, browser: 1, failed: 1), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>本体・差分のどちらも設定2で別実体の受信・検査が重なり、共有待ちは枠を使いません。確定順を逆転させても選択順で重複なく一括で渡します。</summary>
    /// <remarks>受信と検査を段階ごとに保持し、逐次化、設定上限の超過、共有待ちによる枠の占有、別MD5の照合省略、完了順での導入と設定の途中読直しを検出します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ManualBatch_OverlapsDistinctWorkAndHandsOffInSelectionOrder(bool diff)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var firstBody = new StagedBodyStream();
        using var secondBody = new StagedBodyStream();
        TaskCompletionSource firstInspection = NewBatchSignal();
        TaskCompletionSource secondInspection = NewBatchSignal();
        TaskCompletionSource releaseFirstInspection = NewBatchSignal();
        TaskCompletionSource releaseSecondInspection = NewBatchSignal();
        TaskCompletionSource firstCompletion = NewBatchSignal();
        TaskCompletionSource nextFirstInspection = NewBatchSignal();
        TaskCompletionSource releaseNextFirstInspection = NewBatchSignal();
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        var transfer = new PlaylistUrlAcquisitionWorkflow(gateway, _ => { });
        var dialogs = new RecordingPlaylistUrlDialogService();
        Uri first = new("https://example.invalid/first.zip");
        Uri second = new("https://example.invalid/second.zip");
        Uri failure = new("https://example.invalid/unavailable.zip");
        int limit = 2;
        bool exceeded = false;
        gateway.AddResponse(first, () =>
        {
            Volatile.Write(ref limit, 1);
            return new AppHttpResponse(first, firstBody);
        });
        gateway.AddResponse(second, () => new AppHttpResponse(second, secondBody));
        gateway.AddResponse(failure, () =>
        {
            exceeded = !releaseSecondInspection.Task.IsCompleted && !releaseFirstInspection.Task.IsCompleted;
            return new AppHttpResponse(failure, new HttpResponseMessage(HttpStatusCode.NotFound), Stream.Null);
        });
        var installs = new List<(string Name, byte[] Bytes)[]>();
        int inspections = 0;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { ManualImportConcurrency = Volatile.Read(ref limit), CollectionConcurrency = 1 },
            transfer, browserSink: _ => Assert.Fail("一括からブラウザーを開きました。"), dialogService: dialogs,
            ownedInstallSink: request =>
            {
                installs.Add([.. request.Paths.Select(path => (Path.GetFileName(path), File.ReadAllBytes(path)))]);
                return true;
            },
            manualInstall: _ => new GatedManualInspection(transfer, async (fileName, token) =>
            {
                if (fileName == "next-first.zip")
                {
                    nextFirstInspection.TrySetResult();
                    await releaseNextFirstInspection.Task.WaitAsync(token);
                    return;
                }
                Interlocked.Increment(ref inspections);
                bool isFirst = fileName == "first.zip";
                (isFirst ? firstInspection : secondInspection).TrySetResult();
                await (isFirst ? releaseFirstInspection : releaseSecondInspection).Task.WaitAsync(token);
            }));
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) =>
        {
            if (status.IsActive && status.CompletedCount == 1) { firstCompletion.TrySetResult(); }
        };
        PlaylistManualUrlTarget a = PlaylistManualUrlTestSupport.Input(first, diff) with { Md5 = new string('a', 32) };
        PlaylistManualUrlTarget duplicate = a with { Url = new Uri(first, "#same-artifact") };
        PlaylistManualUrlTarget mismatched = a with { Md5 = new string('b', 32) };
        Task run = workspace.RunPlaylistUrlBatchAsync([a, duplicate, PlaylistManualUrlTestSupport.Input(second, diff),
            PlaylistManualUrlTestSupport.Input(failure, diff), mismatched], diff);
        try
        {
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(Task.WhenAll(firstBody.Started[0].Task, secondBody.Started[0].Task), "共有待ち中の別実体の受信", run);
            CollectionAssert.AreEqual(new[] { first, second }, gateway.RequestedUris);
            firstBody.Release[0].SetResult(1);
            firstBody.Release[1].SetResult(0);
            secondBody.Release[0].SetResult(2);
            secondBody.Release[1].SetResult(0);
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(Task.WhenAll(firstInspection.Task, secondInspection.Task), "別実体の検査の同時実行", run);
            Assert.AreEqual(2, gateway.RequestedUris.Count, "受信・検査を合わせて2枠です。");
            releaseSecondInspection.SetResult();
            await TestUiDispatcherHost.AwaitNotificationAsync(firstCompletion.Task, run, "後に選んだ実体の先行確定")
                .WaitAsync(TestContext.CancellationToken);
            Assert.AreEqual(0, installs.Count);
            releaseFirstInspection.SetResult();
            await run.WaitAsync(TestContext.CancellationToken);

            Assert.IsFalse(exceeded);
            Assert.AreEqual(2, gateway.OpenWriteCount);
            Assert.AreEqual(2, inspections, "同じ実体の検査は、MD5が異なる場合も共有します。");
            CollectionAssert.AreEqual(new[] { first, second, failure }, gateway.RequestedUris);
            (string Name, byte[] Bytes)[] adopted = installs.Single();
            CollectionAssert.AreEqual(new[] { "first.zip", "second.zip" }, adopted.Select(input => input.Name).ToArray());
            CollectionAssert.AreEqual(new byte[] { 32 }, adopted[0].Bytes);
            CollectionAssert.AreEqual(new byte[] { 32, 32 }, adopted[1].Bytes);
            Assert.AreEqual(ManualSummary(5, 2, duplicate: 1, failed: 2), dialogs.Messages.Single().MessageBoxText);

            Uri nextFirst = new("https://example.invalid/next-first.zip");
            Uri nextSecond = new("https://example.invalid/next-second.zip");
            using var held = new StagedBodyStream();
            bool nextStartedTooEarly = false;
            gateway.AddResponse(nextFirst, () => new AppHttpResponse(nextFirst, held));
            gateway.AddResponse(nextSecond, () =>
            {
                nextStartedTooEarly = !releaseNextFirstInspection.Task.IsCompleted;
                return new AppHttpResponse(nextSecond, new MemoryStream([1], writable: false));
            });
            run = workspace.RunPlaylistUrlBatchAsync([nextFirst, nextSecond], diff);
            try
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(held.Started[0].Task, run, "次回の最初の受信")
                    .WaitAsync(TestContext.CancellationToken);
                ReleaseBody(held);
                await TestUiDispatcherHost.AwaitNotificationAsync(nextFirstInspection.Task, run, "次回の最初の検査")
                    .WaitAsync(TestContext.CancellationToken);
                Assert.AreEqual(4, gateway.RequestedUris.Count, "設定変更後の新しい操作は検査を含めて1件ずつ処理します。");
            }
            finally
            {
                ReleaseBody(held);
                releaseNextFirstInspection.TrySetResult();
            }
            await run.WaitAsync(TestContext.CancellationToken);
            Assert.IsFalse(nextStartedTooEarly);
        }
        finally
        {
            ReleaseBody(firstBody);
            ReleaseBody(secondBody);
            releaseFirstInspection.TrySetResult();
            releaseSecondInspection.TrySetResult();
            workspace.RequestPlaylistUrlShutdown();
            await run;
            await workspace.WaitForPlaylistUrlIdleAsync();
        }
    }

    /// <summary>並列受信中の取消は両受信に伝わり、その終端を待ってから、確定済みの実体のみを一括で渡します。</summary>
    /// <remarks>採用前の入力の誤引渡し、受信中の回収や引渡し、後続の受信、取消と通常失敗の混同を検出します。</remarks>
    [TestMethod]
    public async Task ManualBatch_CancellationJoinsEveryStartedTransferBeforeHandoff()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var secondBody = new StagedBodyStream();
        using var thirdBody = new StagedBodyStream();
        Uri[] urls = [.. Enumerable.Range(1, 4).Select(index => new Uri($"https://example.invalid/item-{index}.zip"))];
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(urls[0], () => new AppHttpResponse(urls[0], new MemoryStream([1], writable: false)));
        gateway.AddResponse(urls[1], () => new AppHttpResponse(urls[1], secondBody));
        gateway.AddResponse(urls[2], () => new AppHttpResponse(urls[2], thirdBody));
        gateway.AddResponse(urls[3], () => new AppHttpResponse(urls[3], new MemoryStream([4], writable: false)));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var adopted = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource firstCompleted = NewBatchSignal();
        int handoffs = 0;
        bool allTransfersReleasedAtHandoff = false;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { ManualImportConcurrency = 2 },
            new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: dialogs,
            installSink: paths =>
            {
                handoffs++;
                allTransfersReleasedAtHandoff = secondBody.IsDisposed && thirdBody.IsDisposed;
                adopted.TrySetResult([.. paths]);
                return true;
            });
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) =>
        {
            if (status.IsActive && status.CompletedCount == 1) { firstCompleted.TrySetResult(); }
        };
        Task run = workspace.RunPlaylistUrlBatchAsync(urls, isDiffUrl: false);
        try
        {
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(
                Task.WhenAll(firstCompleted.Task, secondBody.Started[0].Task, thirdBody.Started[0].Task),
                "採用済み1件と保留中の2件", run);
            workspace.CancelPlaylistUrlDownload();
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(Task.WhenAll(secondBody.Cancelled.Task, thirdBody.Cancelled.Task),
                "受信中の両要求への取消", run);
            secondBody.Terminal.SetResult();
            Assert.IsFalse(run.IsCompleted, "残りの受信の実終端を待ちます。");
            Assert.IsFalse(adopted.Task.IsCompleted, "全受信が終わるまで導入へ渡しません。");
            thirdBody.Terminal.SetResult();
            await run.WaitAsync(TestContext.CancellationToken);

            Assert.AreEqual(1, handoffs);
            Assert.IsTrue(allTransfersReleasedAtHandoff);
            string path = (await adopted.Task).Single();
            Assert.AreEqual("item-1.zip", Path.GetFileName(path));
            CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(files.RootDirectory));
            CollectionAssert.AreEqual(urls.Take(3).ToArray(), gateway.RequestedUris);
            Assert.AreEqual(ManualSummary(4, 1, canceled: 3), dialogs.Messages.Single().MessageBoxText);
            Assert.IsFalse(workspace.IsPlaylistUrlDownloadRunning);
        }
        finally
        {
            ReleaseBody(secondBody);
            ReleaseBody(thirdBody);
            workspace.RequestPlaylistUrlShutdown();
            await run;
            await workspace.WaitForPlaylistUrlIdleAsync();
        }
    }

    /// <summary>同じ最終応答を指す二つのURLでは、有効な保存名を持つ方だけをサイズ上限に数え、保存できない別名を要ブラウザーに数えます。</summary>
    [TestMethod]
    public async Task ManualBatch_FileSizeLimitAppliesOnlyToTheAliasWithASupportedFileName()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri named = new("https://example.invalid/download.zip");
        Uri unnamed = new("https://example.invalid/download");
        Uri final = new("https://cdn.invalid/object");
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(named, () => CreateDeclaredResponse(named, Mebibyte + 1, [1], "application/octet-stream", final));
        gateway.AddResponse(unnamed, () => CreateDeclaredResponse(unnamed, Mebibyte + 1, [1], "application/octet-stream", final));
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { ManualImportConcurrency = 1, MaxFileSizeBytes = Mebibyte },
            new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            installSink: _ => throw new AssertFailedException("採用できない応答を導入へ渡しました。"),
            browserSink: _ => throw new AssertFailedException("一括取り込みがブラウザーを開きました。"),
            dialogService: dialogs);

        await workspace.RunPlaylistUrlBatchAsync([named, unnamed], isDiffUrl: false);

        CollectionAssert.AreEqual(new[] { named, unnamed }, gateway.RequestedUris);
        Assert.AreEqual(0, gateway.OpenWriteCount);
        Assert.AreEqual(ManualSummary(2, 0, browser: 1, blocked: 1), dialogs.Messages.Single().MessageBoxText);
    }

    private static string ManualSummary(int total, int accepted, int duplicate = 0, int failed = 0, int canceled = 0,
        int browser = 0, int blocked = 0)
        => string.Format(Resources.Msg_SelectedPlaylistUrlDownloadResult, total, accepted, browser, blocked, duplicate, failed, canceled);

    private static TaskCompletionSource NewBatchSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void ReleaseBody(StagedBodyStream body)
    {
        foreach (TaskCompletionSource<int> turn in body.Release) { turn.TrySetResult(0); }
        body.Terminal.TrySetResult();
    }

    private sealed class GatedManualInspection(PlaylistUrlAcquisitionWorkflow transfer, Func<string, CancellationToken, Task> beforeInspection)
        : IPlaylistManualInstallSession
    {
        private readonly ManualUrlInspectionFake inner = new(transfer);

        public async Task<PlaylistCollectionArtifact> InspectAsync(string downloadedFilePath, CancellationToken token)
        {
            await beforeInspection(Path.GetFileName(downloadedFilePath), token);
            return await inner.InspectAsync(downloadedFilePath, token);
        }

        public async Task<PlaylistCollectionArtifact> InspectBorrowedAsync(string physicalPath, string effectiveFileName, CancellationToken token,
            IReadOnlyCollection<PlaylistCollectionArtifact>? previouslyOpenedArchives = null)
        {
            await beforeInspection(effectiveFileName, token);
            return await inner.InspectBorrowedAsync(physicalPath, effectiveFileName, token, previouslyOpenedArchives);
        }

        public DroppedInstallBatchRequest CreateInstallRequest(IReadOnlyList<PlaylistManualDownload> downloads, Action<string, Exception> reportCleanupFailure)
            => inner.CreateInstallRequest(downloads, reportCleanupFailure);

        public void Dispose() => inner.Dispose();
    }
}
