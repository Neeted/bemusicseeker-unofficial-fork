using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>text/plain の譜面と書庫は、元の名前とバイトを検査に渡します。媒体型を根拠に HTML 解析を始める誤りを検出します。</summary>
    [TestMethod]
    [DataRow("chart.bms")]
    [DataRow("package.zip")]
    public async Task CollectionSavedPlainTextPackage_DoesNotEnterHtmlAnalysis(string fileName)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        byte[] chart = "#PLAYER 1\n#TITLE Test chart\n#BPM 120\n#00111:01\n"u8.ToArray();
        byte[] body = fileName == "chart.bms" ? chart : ZipHtmlAnalysisChart(chart);
        var source = new Uri("https://files.invalid/" + fileName);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CreateHttpResponse(uri, body, "text/plain")));
        var install = new CollectionInstall
        {
            ObserveInput = (path, name) =>
            {
                Assert.AreEqual(fileName, name);
                CollectionAssert.AreEqual(body, File.ReadAllBytes(path));
            },
            Inspect = _ => CollectionArtifact("a", installable: true)
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"),
            htmlAnalysisFactory: () => new ControlledHtmlAnalysis((_, _, _) =>
                throw new AssertFailedException("保存した配布物の HTML 解析を開始しました。")));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], source.AbsoluteUri)])
            .WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(source, gateway.Requests.Single().Uri);
        Assert.AreEqual(1, gateway.Writes);
        Assert.HasCount(1, install.Inspections);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>text/plain で保存した HTML と難度表ヘッダーは BOM と空白の後から文書として扱い、後から参照されたヘッダーは取得済みの内容で解決します。</summary>
    [TestMethod]
    public async Task CollectionSavedPlainTextDocuments_ReadHtmlAndReuseTableHeader()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        var savedHtml = new Uri("https://files.invalid/saved.zip");
        var header = new Uri("https://files.invalid/header.zip");
        var author = new Uri("https://files.invalid/author");
        var data = new Uri("https://files.invalid/data.json");
        var chart = new Uri("https://files.invalid/chart.bms");
        const string html = "<meta name='bmstable' content='header.zip'>";
        const string headerJson = """{"data_url":"data.json"}""";
        byte[] savedHtmlBytes = Encoding.UTF8.GetBytes("\uFEFF \r\n\t" + html);
        byte[] headerBytes = Encoding.UTF8.GetBytes("\uFEFF \r\n\t" + headerJson);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/saved.zip" => CreateHttpResponse(uri, savedHtmlBytes, "text/plain"),
            "/header.zip" => CreateHttpResponse(uri, headerBytes, "text/plain"),
            "/author" => CollectionTextResponse(uri, html, "text/html"),
            "/data.json" => CollectionTextResponse(uri, $$"""[{"md5":"{{md5}}","url":"chart.bms"}]""", "application/json"),
            "/chart.bms" => CollectionResponse(uri, "a"),
            _ => throw new AssertFailedException("予期しない配布先 " + uri)
        }));
        var htmlInputs = new ConcurrentQueue<(Uri Uri, string Text)>();
        var savedDocuments = new ConcurrentQueue<string>();
        await using var parser = new InProcessPlaylistHtmlAnalysisSession();
        var install = new CollectionInstall
        {
            ObserveInput = (path, name) =>
            {
                byte[]? expected = name switch
                {
                    "saved.zip" => savedHtmlBytes,
                    "header.zip" => headerBytes,
                    _ => null
                };
                if (expected == null) { return; }
                CollectionAssert.AreEqual(expected, File.ReadAllBytes(path));
                savedDocuments.Enqueue(name);
            },
            Inspect = content => CollectionArtifact(content == "a" ? "a" : "", installable: true)
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"),
            htmlAnalysisFactory: () => new ControlledHtmlAnalysis((uri, text, token) =>
            {
                htmlInputs.Enqueue((uri, text.TrimStart()));
                return parser.ParseAsync(uri, text, token);
            }));

        await workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(md5, savedHtml.AbsoluteUri), CollectionRow(md5, header.AbsoluteUri), CollectionRow(md5, author.AbsoluteUri)])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { (savedHtml, html), (author, html) }, htmlInputs.ToArray());
        CollectionAssert.AreEqual(new[] { savedHtml, header, author, data, chart }, gateway.Requests.Select(item => item.Uri).ToArray());
        CollectionAssert.AreEquivalent(new[] { "saved.zip", "header.zip" }, savedDocuments.ToArray());
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>HTML 解析の期限を過ぎた候補の応答ホストと経過時間を一回記録し、同じ譜面の次候補を取得して導入します。</summary>
    [TestMethod]
    public async Task CollectionHtmlAnalysisTimeout_ContinuesWithTheNextCandidate()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var source = new Uri("https://source.invalid/page");
        var final = new Uri("https://cdn.invalid/page?key=private");
        var next = new Uri("https://cdn.invalid/next.zip");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri == source
            ? CreateHttpResponse(uri, "<p>配布ページ</p>"u8.ToArray(), "text/html", responseUri: final)
            : CollectionResponse(uri, "a")));
        var diagnostics = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"),
            log: diagnostics.Enqueue, htmlAnalysisFactory: () => new ControlledHtmlAnalysis((uri, _, _) =>
            {
                Assert.AreEqual(final, uri);
                return Task.FromResult(new PlaylistHtmlAnalysisResult(null, TimeSpan.FromSeconds(10)));
            }));

        await workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(CollectionMd5s[0], source.AbsoluteUri), CollectionRow(CollectionMd5s[0], next.AbsoluteUri)])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { source, next }, gateway.Requests.Select(item => item.Uri).ToArray());
        Assert.AreEqual("a", install.Inspections.Single());
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        Assert.AreEqual("playlist_collection html_parse_timeout host=cdn.invalid elapsed_ms=10000",
            diagnostics.Single(IsHtmlAnalysisTimeoutLog));
    }

    /// <summary>単体取得の HTML 解析期限切れは、転送前の元 URL を既存のブラウザー代替に渡します。</summary>
    [TestMethod]
    public async Task SingleHtmlAnalysisTimeout_OpensTheOriginalUrl()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var source = new Uri("https://source.invalid/page?key=original#download");
        var final = new Uri("https://cdn.invalid/page?key=redirected");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CreateHttpResponse(uri, "<p>配布ページ</p>"u8.ToArray(), "text/html", responseUri: final)));
        var diagnostics = new ConcurrentQueue<string>();
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateSingleHtmlAnalysisWorkspace(gateway, browser,
            () => new ControlledHtmlAnalysis((_, _, _) =>
                Task.FromResult(new PlaylistHtmlAnalysisResult(null, TimeSpan.FromSeconds(10)))), diagnostics.Enqueue);

        await workspace.RunSinglePlaylistUrlAsync(source).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(source.AbsoluteUri, browser.Single().AbsoluteUri);
        Assert.AreEqual(1, diagnostics.Count(IsHtmlAnalysisTimeoutLog));
        Assert.AreEqual(0, gateway.Writes);
        Assert.IsFalse(workspace.IsPlaylistUrlDownloadRunning);
    }

    /// <summary>利用者取消・終了要求を進行中の解析へ伝え、実終端まで受付を保持します。時間超過を記録せず、ブラウザー代替も行いません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SingleHtmlAnalysisCancellation_JoinsBeforeEndingWithoutBrowserFallback(bool shutdown)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var source = new Uri("https://files.invalid/page");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionTextResponse(uri, "<p>配布ページ</p>", "text/html")));
        var analysis = new GatedHtmlAnalysis();
        var diagnostics = new ConcurrentQueue<string>();
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateSingleHtmlAnalysisWorkspace(gateway, browser, () => analysis, diagnostics.Enqueue);

        Task operation = workspace.RunSinglePlaylistUrlAsync(source);
        try
        {
            await AwaitHtmlAnalysisSignalAsync(analysis.Started.Task, operation, "playlist.html-analysis.started");
            if (shutdown) { workspace.RequestPlaylistUrlShutdown(); }
            else { workspace.CancelPlaylistUrlDownload(); }
            await AwaitHtmlAnalysisSignalAsync(analysis.Canceled.Task, operation, "playlist.html-analysis.canceled");

            Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            Assert.IsFalse(workspace.CanStartPlaylistUrlAcquisition);
            Assert.IsFalse(analysis.Disposed);

            analysis.Release.TrySetResult();
            await Assert.ThrowsAsync<OperationCanceledException>(() => operation).WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(analysis.Disposed);
            Assert.IsEmpty(browser);
            Assert.IsFalse(diagnostics.Any(IsHtmlAnalysisTimeoutLog));
            Assert.AreEqual(!shutdown, workspace.CanStartPlaylistUrlAcquisition);
        }
        finally
        {
            analysis.Release.TrySetResult();
            try { await operation; }
            catch (OperationCanceledException) when (operation.IsCanceled) { }
        }
    }

    /// <summary>保存済みの配布物を HTML として解析中に利用者が取り消すと、解析の実終端後に完読した原本を最終受付へ一回だけ渡し、原本を回収します。</summary>
    [TestMethod]
    public async Task CollectionSavedHtmlAnalysisCancellation_PreservesTheReceivedFileForFinalAdmission()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        var source = new Uri("https://files.invalid/staged.zip");
        const string body = "<p>配布物の内容</p>";
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionTextResponse(uri, body, "text/plain")));
        var analysis = new GatedHtmlAnalysis();
        var diagnostics = new ConcurrentQueue<string>();
        PlaylistCollectionArtifact artifact = CollectionArtifact("a", installable: true);
        int finalAdmissions = 0;
        var install = new CollectionInstall
        {
            InspectWithToken = (text, token) =>
            {
                Assert.IsTrue(analysis.Finished.Task.IsCompletedSuccessfully);
                Assert.IsFalse(token.IsCancellationRequested);
                Assert.AreEqual(body, text);
                return Task.FromResult(artifact);
            },
            Apply = (_, _, _) => throw new AssertFailedException("探索取消後に先行適用しました。"),
            ApplyFinal = (_, acquired, token) =>
            {
                finalAdmissions++;
                Assert.IsFalse(token.IsCancellationRequested);
                Assert.AreSame(artifact, acquired.Single());
                return Task.FromResult(CollectionInstallResult() with { NewlyOwnedPackageMd5s = new HashSet<string> { md5 } });
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"),
            log: diagnostics.Enqueue, htmlAnalysisFactory: () => analysis);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(md5, source.AbsoluteUri), CollectionRow(md5, "https://files.invalid/next.zip")]);
        try
        {
            await AwaitHtmlAnalysisSignalAsync(analysis.Started.Task, operation, "playlist.saved-html-analysis.started");
            workspace.CancelPlaylistUrlDownload();
            await AwaitHtmlAnalysisSignalAsync(analysis.Canceled.Task, operation, "playlist.saved-html-analysis.canceled");

            Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            Assert.IsEmpty(install.Inspections);
            Assert.AreEqual(0, Volatile.Read(ref finalAdmissions));
            string stagedFile = Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories).Single();
            Assert.AreEqual(body, File.ReadAllText(stagedFile));

            analysis.Release.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);

            Assert.AreEqual(source, gateway.Requests.Single().Uri);
            Assert.AreEqual(body, install.Inspections.Single());
            Assert.AreEqual(1, finalAdmissions);
            Assert.IsTrue(analysis.Disposed);
            Assert.IsTrue(install.Disposed);
            Assert.IsFalse(File.Exists(stagedFile));
            Assert.IsFalse(diagnostics.Any(IsHtmlAnalysisTimeoutLog));
            Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            analysis.Release.TrySetResult();
            await operation;
        }
    }

    /// <summary>HTML 解析の起動・通信の内部故障を取得操作の失敗として返し、解析期限切れやブラウザー代替へ置き換えません。</summary>
    [TestMethod]
    public async Task SingleHtmlAnalysisFailure_FailsTheAcquisition()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionTextResponse(uri, "<p>配布ページ</p>", "text/html")));
        var failure = new PlaylistHtmlAnalysisException("HTML 解析プロセスとの通信に失敗しました。", new IOException("切断"));
        var diagnostics = new ConcurrentQueue<string>();
        var browser = new List<Uri>();
        var analysis = new ControlledHtmlAnalysis((_, _, _) => Task.FromException<PlaylistHtmlAnalysisResult>(failure));
        PlaylistWorkspaceViewModel workspace = CreateSingleHtmlAnalysisWorkspace(gateway, browser, () => analysis, diagnostics.Enqueue);

        PlaylistHtmlAnalysisException observed = await Assert.ThrowsExactlyAsync<PlaylistHtmlAnalysisException>(
            () => workspace.RunSinglePlaylistUrlAsync(new Uri("https://files.invalid/page"))).WaitAsync(TestContext.CancellationToken);

        Assert.AreSame(failure, observed);
        Assert.IsTrue(analysis.Disposed);
        Assert.IsFalse(workspace.IsPlaylistUrlDownloadRunning);
        Assert.IsEmpty(browser);
        Assert.IsFalse(diagnostics.Any(IsHtmlAnalysisTimeoutLog));
    }

    private PlaylistWorkspaceViewModel CreateSingleHtmlAnalysisWorkspace(CollectionGateway gateway, List<Uri> browser,
        Func<IPlaylistHtmlAnalysisSession> htmlAnalysisFactory, Action<string>? log = null)
        => CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = true, ScanBmsFilesOnStartup = true },
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, log ?? (_ => { })),
            installSink: _ => throw new AssertFailedException("候補のないページを導入しました。"),
            browserSink: browser.Add, htmlAnalysisFactory: htmlAnalysisFactory);

    private async Task AwaitHtmlAnalysisSignalAsync(Task signal, Task operation, string description)
        => await TestUiDispatcherHost.AwaitNotificationAsync(signal, operation, description).WaitAsync(TestContext.CancellationToken);

    private static bool IsHtmlAnalysisTimeoutLog(string line)
        => line.StartsWith("playlist_collection html_parse_timeout ", StringComparison.Ordinal);

    private static byte[] ZipHtmlAnalysisChart(byte[] chart)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream entry = zip.CreateEntry("chart.bms").Open();
            entry.Write(chart);
        }
        return output.ToArray();
    }

    private sealed class ControlledHtmlAnalysis(Func<Uri, string, CancellationToken, Task<PlaylistHtmlAnalysisResult>> parse)
        : IPlaylistHtmlAnalysisSession
    {
        internal bool Disposed { get; private set; }

        /// <summary>テストが指定した解析結果または故障を返します。</summary>
        public Task<PlaylistHtmlAnalysisResult> ParseAsync(Uri uri, string text, CancellationToken token) => parse(uri, text, token);

        /// <summary>操作によるセッションの解放を記録します。</summary>
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class GatedHtmlAnalysis : IPlaylistHtmlAnalysisSession
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Disposed { get; private set; }

        /// <summary>取消の伝達と解析の実終端を個別に観測できるよう、解析を待合せで止めます。</summary>
        public async Task<PlaylistHtmlAnalysisResult> ParseAsync(Uri uri, string text, CancellationToken token)
        {
            try
            {
                using CancellationTokenRegistration registration = token.Register(() => Canceled.TrySetResult());
                Started.TrySetResult();
                await Release.Task;
                token.ThrowIfCancellationRequested();
                return new PlaylistHtmlAnalysisResult(PlaylistUrlAcquisitionWorkflow.ParseDownloadHtmlPage(uri, text), TimeSpan.Zero);
            }
            finally { Finished.TrySetResult(); }
        }

        /// <summary>操作によるセッションの解放を記録します。</summary>
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
