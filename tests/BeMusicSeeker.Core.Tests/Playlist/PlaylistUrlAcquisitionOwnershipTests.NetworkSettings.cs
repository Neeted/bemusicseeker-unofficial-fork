using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>配布物とページの受信上限と応答待ちが、操作開始時の設定値で適用されることを確認します。</summary>
public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    private const long Mebibyte = 1024L * 1024L;

    private static PlaylistUrlAcquisitionOptionsSnapshot CreateFileOptions(int limitMiB, int idleSeconds = 30)
        => PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(TestSettingsFactory.CreateIsolatedSettings(values =>
        {
            values.UrlDownloadMaxFileSizeMiB = limitMiB;
            values.UrlDownloadIdleTimeoutSeconds = idleSeconds;
        }));

    /// <summary>宣言長と受信本文を独立に設定し、長さの宣言がない応答も作ります。</summary>
    private static AppHttpResponse CreateDeclaredResponse(Uri uri, long? declaredLength, byte[] body, string? mediaType = null, Uri? final = null)
    {
        var message = new HttpResponseMessage { Content = new StreamContent(new NonSeekableMemoryStream([])) };
        if (declaredLength.HasValue) { message.Content.Headers.ContentLength = declaredLength.Value; }
        if (mediaType != null) { message.Content.Headers.ContentType = new(mediaType); }
        message.RequestMessage = new HttpRequestMessage(HttpMethod.Get, final ?? uri);
        return new AppHttpResponse(uri, message, new NonSeekableMemoryStream(body));
    }

    private sealed class NonSeekableMemoryStream(byte[] content) : MemoryStream(content, writable: false)
    {
        public override bool CanSeek => false;
    }

    /// <summary>1ファイル上限は宣言長と実受信量をそれぞれ独立に、上限ちょうどは受理して+1は拒否し、拒否した場合は保存物を残さず、宣言長での拒否は書込みも始めません。</summary>
    /// <remarks>
    /// 上限は設定の1 MiBと16384 MiB（long の17179869184バイト）で確認します。16384 MiBは巨大な実受信を作れないため宣言長だけを確認します。
    /// 既定の512 MiBへの固定、int計算の桁あふれ、宣言長だけ・実受信量だけの判定を検出します。
    /// </remarks>
    [TestMethod]
    [DataRow(1, 0L, 0L, "Downloaded", true)]
    [DataRow(1, long.MinValue, 0L, "Downloaded", true)]
    [DataRow(1, 1L, long.MinValue, "BlockedBySizeLimit", false)]
    [DataRow(1, long.MinValue, 1L, "BlockedBySizeLimit", true)]
    [DataRow(1, 0L, 1L, "BlockedBySizeLimit", true)]
    [DataRow(16384, 0L, long.MinValue, "Downloaded", true)]
    [DataRow(16384, 1L, long.MinValue, "BlockedBySizeLimit", false)]
    public async Task DownloadCandidate_FileSizeLimitAppliesDeclaredAndActualBytesIndependently(
        int limitMiB, long declaredOffset, long actualOffset, string expectedKind, bool expectWrite)
    {
        PlaylistUrlDownloadResultKind expected = Enum.Parse<PlaylistUrlDownloadResultKind>(expectedKind);
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistUrlAcquisitionOwnershipTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            long limit = limitMiB * Mebibyte;
            Uri uri = new("https://example.invalid/package.zip");
            byte[] body = actualOffset == long.MinValue ? [1, 2, 3] : new byte[limit + actualOffset];
            long? declared = declaredOffset == long.MinValue ? null : limit + declaredOffset;
            var gateway = new RecordingPlaylistUrlDownloadGateway(root);
            gateway.AddResponse(uri, () => CreateDeclaredResponse(uri, declared, body));

            PlaylistUrlDownloadResult result = await new PlaylistUrlAcquisitionWorkflow(gateway, _ => { })
                .DownloadCandidateAsync(uri, options: CreateFileOptions(limitMiB));

            Assert.AreEqual(expected, result.Kind);
            Assert.AreEqual(expectWrite ? 1 : 0, gateway.OpenWriteCount, "宣言長で拒否する場合は書込みを始めません。");
            if (expected == PlaylistUrlDownloadResultKind.Downloaded)
            {
                Assert.AreEqual(body.Length, new FileInfo(result.FilePath).Length);
            }
            else
            {
                Assert.AreEqual(0, Directory.GetFiles(root).Length, "拒否した取得物を残しません。");
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>単体・一括取り込みはページの宣言長と実受信量を独立に判定し、上限ちょうどは配布物を渡します。どちらかが超過すると先頭のリンクも採用しません。</summary>
    /// <remarks>転送後のページが超過した場合、単体は元URLを一度開き、一括はブラウザーを開かず要ブラウザー1件・サイズ上限0件を通知します。</remarks>
    [TestMethod]
    [DataRow(false, 0, 0, true)]
    [DataRow(false, 1, -1, false)]
    [DataRow(false, -1, 1, false)]
    [DataRow(true, null, 0, true)]
    [DataRow(true, null, 1, false)]
    public async Task WorkspaceEntries_PageLimitsRespectDeclaredAndReceivedBytes(bool batch, int? declaredOffset, int bodyOffset, bool accepted)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri request = new("https://redirect.invalid/start?from=test");
        Uri input = new(request, "#original");
        Uri page = new("https://www.mediafire.com/file/test-page/playlist");
        Uri archive = new("https://download.mediafire.com/test-download/package.zip");
        const int limitMiB = 1;
        long limit = limitMiB * Mebibyte;
        byte[] html = CreateSizedMediaFirePage(archive, limit + bodyOffset);
        byte[] payload = [1, 2, 3];
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(request, () => CreateDeclaredResponse(request, limit + declaredOffset, html, "text/html", page));
        gateway.AddResponse(archive, () => CreateHttpResponse(archive, payload, "application/zip"));
        using var settingsFiles = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(settingsFiles.Path);
        settings.AutoInstall = true;
        settings.ScanBmsFilesOnStartup = true;
        settings.UrlDownloadPageLimitMiB = limitMiB;
        settings.UrlDownloadMaxFileSizeMiB = 2;
        settings.ExternalTableHtmlLimitMiB = 2;
        var browsers = new List<Uri>();
        var installed = new List<(string Name, byte[] Content)>();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(settings),
            new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            installSink: paths =>
            {
                installed.AddRange(paths.Select(path => (Path.GetFileName(path), File.ReadAllBytes(path))));
                return true;
            },
            browserSink: browsers.Add, dialogService: dialogs);

        await (batch ? workspace.RunPlaylistUrlBatchAsync([input], isDiffUrl: false) : workspace.RunSinglePlaylistUrlAsync(input));

        string[] expectedRequests = accepted ? [request.AbsoluteUri, archive.AbsoluteUri] : [request.AbsoluteUri];
        CollectionAssert.AreEqual(expectedRequests, gateway.RequestedUris.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(accepted ? 1 : 0, gateway.OpenWriteCount);
        if (accepted)
        {
            (string name, byte[] content) = installed.Single();
            Assert.AreEqual("package.zip", name);
            CollectionAssert.AreEqual(payload, content);
        }
        else
        {
            Assert.IsEmpty(installed);
        }
        string[] expectedBrowsers = !batch && !accepted ? [input.AbsoluteUri] : [];
        CollectionAssert.AreEqual(expectedBrowsers, browsers.Select(uri => uri.AbsoluteUri).ToArray());
        if (batch)
        {
            Assert.AreEqual(ManualSummary(1, accepted ? 1 : 0, browser: accepted ? 0 : 1), dialogs.Messages.Single().MessageBoxText);
        }
    }

    private static byte[] CreateSizedMediaFirePage(Uri archive, long length)
        => Encoding.UTF8.GetBytes(("<a id='downloadButton' href='" + archive.AbsoluteUri + "'>Download</a>").PadRight(checked((int)length)));

    /// <summary>単体・一括の各入口が、操作開始時の1ファイル上限と応答待ちを使い、設定を変えた次の操作は新しい値を使います。</summary>
    /// <remarks>
    /// 宣言長が1 MiB+1の応答を、上限1 MiBの設定では拒否し、2 MiBへ変えた次の操作では取得します。同時に、ヘッダー待ちとして渡した秒数も
    /// 操作の開始時の値であることを確認します。入口ごとに既定値や古い値を使う誤りを検出します。
    /// </remarks>
    [TestMethod]
    [DataRow("single")]
    [DataRow("bulk")]
    public async Task WorkspaceEntries_ApplyOperationStartLimitsAndNextOperationUsesNewValues(string entry)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistUrlAcquisitionOwnershipTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        PlaylistWorkspaceViewModel? workspace = null;
        try
        {
            Uri uri = new("https://example.invalid/package.zip");
            var gateway = new RecordingPlaylistUrlDownloadGateway(root);
            gateway.AddResponse(uri, () => CreateDeclaredResponse(uri, Mebibyte + 1, [1, 2, 3]));
            PlaylistUrlAcquisitionOptionsSnapshot current = CreateFileOptions(limitMiB: 1, idleSeconds: 7);
            int installs = 0, browsers = 0;
            workspace = CreateWorkspace(databaseScope, action => action(),
                () => current,
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
                installSink: paths => { installs += paths.Count; return true; }, browserSink: _ => browsers++,
                dialogService: new RecordingPlaylistUrlDialogService());
            current = new PlaylistUrlAcquisitionOptionsSnapshot
            {
                AutoInstall = true,
                ScanBmsFilesOnStartup = true,
                MaxFileSizeBytes = current.MaxFileSizeBytes,
                IdleTimeout = current.IdleTimeout
            };

            Task Run() => entry switch
            {
                "single" => workspace.RunSinglePlaylistUrlAsync(uri),
                _ => workspace.RunPlaylistUrlBatchAsync([uri], isDiffUrl: false)
            };

            await Run();
            Assert.AreEqual(0, gateway.OpenWriteCount, "上限1 MiBの設定では宣言長1 MiB+1を書込み前に拒否します。");
            Assert.AreEqual(0, installs);
            Assert.AreEqual(0, browsers, "サイズ超過をブラウザー代替へ流しません。");
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(7) }, gateway.HeaderTimeouts);

            current = new PlaylistUrlAcquisitionOptionsSnapshot
            {
                AutoInstall = true,
                ScanBmsFilesOnStartup = true,
                MaxFileSizeBytes = 2 * Mebibyte,
                IdleTimeout = TimeSpan.FromSeconds(9)
            };
            await Run();
            Assert.AreEqual(1, gateway.OpenWriteCount, "設定を変えた次の操作は新しい上限を使います。");
            Assert.AreEqual(1, installs);
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(9) }, gateway.HeaderTimeouts);
        }
        finally
        {
            try
            {
                workspace?.RequestPlaylistUrlShutdown();
                if (workspace != null) { await workspace.WaitForPlaylistUrlIdleAsync(); }
            }
            finally { Directory.Delete(root, recursive: true); }
        }
    }

    /// <summary>一括取得の進行中に設定を変えても、後続の配布物とページはそれぞれ開始時の上限と応答待ちを使い、次の操作から新しい値を使います。</summary>
    /// <remarks>
    /// 最初の応答を保留中に上限を配布物2 MiB・ページ3 MiBへ変えます。次の操作で配布物上限を超えるHTMLを解決し、
    /// 設定の途中読直し、従来のページ上限2 MiBへの固定、外部難度表の設定の誤用を検出します。
    /// </remarks>
    [TestMethod]
    public async Task WorkspaceBatch_PendingFirstItemKeepsStartValuesForSecondItem()
    {
        using var settingsFiles = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(settingsFiles.Path);
        settings.AutoInstall = true;
        settings.ScanBmsFilesOnStartup = true;
        settings.UrlDownloadMaxFileSizeMiB = 1;
        settings.UrlDownloadPageLimitMiB = 1;
        settings.ExternalTableHtmlLimitMiB = 1;
        settings.UrlDownloadIdleTimeoutSeconds = 7;
        settings.PlaylistUrlImportConcurrency = 1;
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistUrlAcquisitionOwnershipTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        PlaylistWorkspaceViewModel? workspace = null;
        Task? operation = null;
        HoldFirstGateway? gateway = null;
        try
        {
            Uri first = new("https://example.invalid/first.zip");
            Uri second = new("https://example.invalid/second.zip");
            Uri page = new("https://www.mediafire.com/file/test-third/playlist");
            Uri third = new("https://download.mediafire.com/test-download/third.zip");
            byte[] html = CreateSizedMediaFirePage(third, 2 * Mebibyte + 1);
            var recording = new RecordingPlaylistUrlDownloadGateway(root);
            recording.AddResponse(first, () => CreateDeclaredResponse(first, 1024, [1, 2, 3]));
            recording.AddResponse(second, () => CreateDeclaredResponse(second, 2 * Mebibyte, [4, 5, 6]));
            recording.AddResponse(page, () => CreateHttpResponse(page, html, "text/html"));
            recording.AddResponse(third, () => CreateHttpResponse(third, [7, 8, 9], "application/zip"));
            gateway = new HoldFirstGateway(recording);
            var installed = new List<string>();
            var dialogs = new RecordingPlaylistUrlDialogService();
            workspace = CreateWorkspace(databaseScope, action => action(),
                () => PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(settings),
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
                installSink: paths => { installed.AddRange(paths.Select(path => Path.GetFileName(path))); return true; },
                browserSink: _ => throw new AssertFailedException("一括取り込みがブラウザーを開きました。"),
                dialogService: dialogs);

            operation = workspace.RunPlaylistUrlBatchAsync([first, second, page], isDiffUrl: false);
            await TestUiDispatcherHost.AwaitNotificationAsync(gateway.FirstStarted.Task, operation, "最初の応答の待機")
                .WaitAsync(TestContext.CancellationToken);
            settings.UrlDownloadMaxFileSizeMiB = 2;
            settings.UrlDownloadPageLimitMiB = 3;
            settings.UrlDownloadIdleTimeoutSeconds = 9;
            gateway.ReleaseFirst.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);

            CollectionAssert.AreEqual(new[] { "first.zip" }, installed);
            CollectionAssert.AreEqual(new[] { first, second, page }, recording.RequestedUris);
            CollectionAssert.AreEqual(Enumerable.Repeat(TimeSpan.FromSeconds(7), 3).ToArray(), recording.HeaderTimeouts);
            Assert.AreEqual(ManualSummary(3, 1, browser: 1, blocked: 1), dialogs.Messages.Single().MessageBoxText);

            installed.Clear();
            operation = workspace.RunPlaylistUrlBatchAsync([second, page], isDiffUrl: false);
            await operation.WaitAsync(TestContext.CancellationToken);
            CollectionAssert.AreEqual(new[] { "second.zip", "third.zip" }, installed);
            CollectionAssert.AreEqual(new[] { second, page, third }, recording.RequestedUris.Skip(3).ToArray());
            CollectionAssert.AreEqual(Enumerable.Repeat(TimeSpan.FromSeconds(9), 3).ToArray(), recording.HeaderTimeouts.Skip(3).ToArray());
            Assert.AreEqual(ManualSummary(2, 2), dialogs.Messages.Last().MessageBoxText);
        }
        finally
        {
            gateway?.ReleaseFirst.TrySetResult();
            try
            {
                workspace?.RequestPlaylistUrlShutdown();
                if (workspace != null) { await workspace.WaitForPlaylistUrlIdleAsync(); }
                if (operation != null) { try { await operation; } catch (OperationCanceledException) { } }
            }
            finally { Directory.Delete(root, recursive: true); }
        }
    }

    /// <summary>最初の要求だけを合図まで保留し、以後は記録用gatewayへ委ねます。</summary>
    private sealed class HoldFirstGateway(RecordingPlaylistUrlDownloadGateway inner) : IPlaylistUrlDownloadGateway
    {
        private int calls;
        internal TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseFirst { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AppHttpResponse> OpenReadAsync(Uri uri, TimeSpan headerTimeout, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                FirstStarted.TrySetResult();
                await ReleaseFirst.Task.WaitAsync(cancellationToken);
            }
            return await inner.OpenReadAsync(uri, headerTimeout, cancellationToken);
        }

        public string GetTemporaryDirectory() => inner.GetTemporaryDirectory();
        public FileStream OpenWrite(string path, FileMode mode, FileAccess access, FileShare share) => inner.OpenWrite(path, mode, access, share);
        public bool FileExists(string path) => inner.FileExists(path);
        public void DeleteFile(string path) => inner.DeleteFile(path);
    }
}
