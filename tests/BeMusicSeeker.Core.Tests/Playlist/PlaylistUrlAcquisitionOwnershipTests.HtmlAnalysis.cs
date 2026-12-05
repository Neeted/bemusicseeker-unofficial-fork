using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    private const string GatedPage = "<!doctype html><html lang='en'><head><title>Downloads</title></head><body><main><p>Download details</p></main><footer>Game archive</footer></body></html>";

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
        int htmlElements = 0;
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"),
            htmlParserOptions: new() { OnCreated = (_, _) => Interlocked.Increment(ref htmlElements) });

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], source.AbsoluteUri)])
            .WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(source, gateway.Requests.Single().Uri);
        Assert.AreEqual(1, gateway.Writes);
        Assert.HasCount(1, install.Inspections);
        Assert.AreEqual(0, htmlElements);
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
        const string html = "<!doctype html><html lang='en'><head><title>Table</title><meta name='bmstable' content='header.zip'></head><body></body></html>";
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
        var savedDocuments = new ConcurrentQueue<string>();
        int htmlDocuments = 0;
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
            htmlParserOptions: new()
            {
                OnCreated = (element, _) =>
                {
                    if (element.LocalName == "html") { Interlocked.Increment(ref htmlDocuments); }
                }
            });

        await workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(md5, savedHtml.AbsoluteUri), CollectionRow(md5, header.AbsoluteUri), CollectionRow(md5, author.AbsoluteUri)])
            .WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(2, htmlDocuments);
        CollectionAssert.AreEqual(new[] { savedHtml, header, author, data, chart }, gateway.Requests.Select(item => item.Uri).ToArray());
        CollectionAssert.AreEquivalent(new[] { "saved.zip", "header.zip" }, savedDocuments.ToArray());
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>ヘッダー待ちは解析期限から除き、実DOMが10秒に達して止まった応答だけを記録し、同じ譜面の次の候補を導入します。</summary>
    [TestMethod]
    public async Task CollectionHtmlAnalysisTimeout_ContinuesWithTheNextCandidate()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var source = new Uri("https://source.invalid/page");
        var final = new Uri("https://cdn.invalid/page?key=private");
        var next = new Uri("https://cdn.invalid/next.zip");
        var requestSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new CollectionGateway(files.RootDirectory, async (uri, _) =>
        {
            if (uri != source) { return CollectionResponse(uri, "a"); }
            requestSeen.TrySetResult();
            await response.Task;
            return CreateHttpResponse(uri, Encoding.UTF8.GetBytes(GatedPage), "text/html", responseUri: final);
        });
        var clock = new ManualRequestTimeProvider();
        var gate = new HtmlAnalysisGate();
        var diagnostics = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"),
            log: diagnostics.Enqueue, timeProvider: clock, htmlParserOptions: gate.Options);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(CollectionMd5s[0], source.AbsoluteUri), CollectionRow(CollectionMd5s[0], next.AbsoluteUri)]);
        try
        {
            await AwaitHtmlAnalysisSignalAsync(requestSeen.Task, operation, "応答前の取得要求");
            Assert.AreEqual(0, clock.ActiveTimerCount);
            clock.Advance(TimeSpan.FromSeconds(30));
            response.TrySetResult();
            IDocument document = await AwaitHtmlAnalysisStartAsync(gate, operation);

            clock.Advance(TimeSpan.FromMilliseconds(9999));
            Assert.IsFalse(diagnostics.Any(IsHtmlAnalysisTimeoutLog));
            clock.Advance(TimeSpan.FromMilliseconds(1));

            Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            Assert.IsFalse(workspace.CanStartPlaylistUrlAcquisition);
            Assert.AreEqual(source, gateway.Requests.Single().Uri);
            Assert.IsEmpty(install.Inspections);

            gate.Release();
            await operation.WaitAsync(TestContext.CancellationToken);

            Assert.IsFalse(gate.TailReached);
            Assert.IsNull(document.DocumentElement);
            Assert.AreEqual(0, clock.ActiveTimerCount);
            CollectionAssert.AreEqual(new[] { source, next }, gateway.Requests.Select(item => item.Uri).ToArray());
            Assert.AreEqual("a", install.Inspections.Single());
            Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
            Assert.AreEqual("playlist_collection html_parse_timeout host=cdn.invalid elapsed_ms=10000",
                diagnostics.Single(IsHtmlAnalysisTimeoutLog));
        }
        finally
        {
            response.TrySetResult();
            gate.Release();
            await operation;
        }
    }

    /// <summary>解析の開始と計時を呼出し元から分離し、二つの実DOMを個別に計時します。期限直前は候補を返し、タイマーの配送が遅れても期限到達後の候補は使いません。</summary>
    [TestMethod]
    public async Task HtmlAnalysis_UsesSeparateWorkerDeadlinesAndRejectsLateResultsWithoutTimerDelivery()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var first = new HtmlAnalysisGate();
        var second = new HtmlAnalysisGate("section");
        var clock = new WorkerObservationClock();
        var diagnostics = new ConcurrentQueue<string>();
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("解析が通信を開始しました。"));
        var transfer = new PlaylistUrlAcquisitionWorkflow(gateway, diagnostics.Enqueue, clock, new HtmlParserOptions
        {
            OnCreated = (element, _) =>
            {
                if (ReferenceEquals(element.Owner, first.Started.Task.IsCompletedSuccessfully ? first.Started.Task.Result : null)
                    || element.LocalName == "main")
                {
                    first.Observe(element);
                }
                else
                {
                    second.Observe(element);
                }
            }
        });
        var uri = new Uri("https://author.invalid/page");
        const string page = "<!doctype html><html lang='en'><head><title>Table</title><meta name='bmstable' content='header.json'></head><body><main><p>Chart links</p></main><footer>Archive</footer></body></html>";
        int callerThread = 0;
        Task<Task<PlaylistCollectionPages?>> invocation = ConcurrencyProbe.StartDedicated(() =>
        {
            callerThread = Environment.CurrentManagedThreadId;
            return transfer.ParseCollectionPagesAsync(uri, page, TestContext.CancellationToken);
        });
        Task<PlaylistCollectionPages?> firstParse = invocation.Unwrap();
        Task<PlaylistCollectionPages?>? secondParse = null;
        try
        {
            IDocument firstDocument = await AwaitHtmlAnalysisStartAsync(first, firstParse);
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(invocation, "呼出し元から解析を分離", firstParse);
            Assert.AreNotEqual(callerThread, clock.TimerThreadIds.Single());
            clock.Advance(TimeSpan.FromMilliseconds(9999));

            secondParse = transfer.ParseCollectionPagesAsync(uri, page.Replace("main", "section", StringComparison.Ordinal),
                TestContext.CancellationToken);
            IDocument secondDocument = await AwaitHtmlAnalysisStartAsync(second, secondParse);
            Assert.AreEqual(2, clock.ActiveTimerCount);

            clock.Advance(TimeSpan.FromMilliseconds(1), deliverTimers: false);
            first.Release();
            // 期限切れの解析は、空の配布ページだけを返し、他の用途のページは作りません。
            PlaylistCollectionPages expired = await firstParse.WaitAsync(TestContext.CancellationToken)
                ?? throw new AssertFailedException("期限切れの解析が空の配布ページを返しませんでした。");
            PlaylistCollectionPage expiredDownload = expired.Download ?? throw new AssertFailedException("空の配布ページがありません。");
            Assert.IsEmpty(expiredDownload.GetLinks(null, PlaylistPackageCandidateRole.Body));
            Assert.IsNull(expiredDownload.GeneralDistributionLinks);
            Assert.IsNull(expired.TableHeader);
            Assert.IsNull(expired.TableData);
            Assert.IsNull(expired.VenueManifest);
            Assert.IsTrue(first.TailReached);
            Assert.IsNull(firstDocument.DocumentElement);
            Assert.AreEqual(1, clock.ActiveTimerCount);

            clock.Advance(TimeSpan.FromMilliseconds(9998));
            second.Release();
            PlaylistCollectionPages acceptedPages = await secondParse.WaitAsync(TestContext.CancellationToken)
                ?? throw new AssertFailedException("期限内の解析が配布ページを返しませんでした。");
            PlaylistCollectionPage accepted = acceptedPages.Download ?? throw new AssertFailedException("配布ページがありません。");
            Assert.IsTrue(second.TailReached);
            Assert.IsNull(secondDocument.DocumentElement);
            Assert.AreEqual(0, clock.ActiveTimerCount);
            Assert.AreEqual(new PlaylistCollectionPageLink(new Uri(uri, "header.json"),
                PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.TableHeader),
                accepted.GetLinks(null, PlaylistPackageCandidateRole.Body).Single());
            Assert.AreEqual("playlist_collection html_parse_timeout host=author.invalid elapsed_ms=10000",
                diagnostics.Single(IsHtmlAnalysisTimeoutLog));
        }
        finally
        {
            first.Release();
            second.Release();
            await Task.WhenAll(firstParse, secondParse ?? Task.CompletedTask);
        }
    }

    /// <summary>解析期限切れは単体取得では元URLを開き、一括取得ではブラウザーが必要な件数に数えます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ManualHtmlAnalysisTimeout_UsesTheExistingBrowserOutcome(bool batch)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var source = new Uri("https://source.invalid/page?key=original#download");
        var final = new Uri("https://cdn.invalid/page?key=redirected");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CreateHttpResponse(uri, Encoding.UTF8.GetBytes(GatedPage), "text/html", responseUri: final)));
        var clock = new ManualRequestTimeProvider();
        var gate = new HtmlAnalysisGate();
        var diagnostics = new ConcurrentQueue<string>();
        var browser = new List<Uri>();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateSingleHtmlAnalysisWorkspace(gateway, browser, clock, gate.Options, diagnostics.Enqueue, dialogs);
        Task operation = batch ? workspace.RunPlaylistUrlBatchAsync([source], isDiffUrl: false) : workspace.RunSinglePlaylistUrlAsync(source);
        try
        {
            IDocument document = await AwaitHtmlAnalysisStartAsync(gate, operation);
            clock.Advance(TimeSpan.FromSeconds(10));
            gate.Release();
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.IsFalse(gate.TailReached);
            Assert.IsNull(document.DocumentElement);

            if (batch)
            {
                Assert.IsEmpty(browser);
                Assert.AreEqual(string.Format(Resources.Msg_SelectedPlaylistUrlDownloadResult, 1, 0, 1, 0, 0, 0, 0),
                    dialogs.Messages.Single().MessageBoxText);
            }
            else
            {
                Assert.AreEqual(source.AbsoluteUri, browser.Single().AbsoluteUri);
            }
            Assert.AreEqual(1, diagnostics.Count(IsHtmlAnalysisTimeoutLog));
            Assert.AreEqual(0, clock.ActiveTimerCount);
            Assert.AreEqual(0, gateway.Writes);
            Assert.IsFalse(workspace.IsPlaylistUrlDownloadRunning);
        }
        finally
        {
            gate.Release();
            await operation;
        }
    }

    /// <summary>利用者取消・終了要求は実DOMに届き、期限も成立している場合を含めて操作取消とします。破棄まで受付を保持し、ブラウザー代替へ進みません。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task SingleHtmlAnalysisCancellation_JoinsBeforeEndingWithoutBrowserFallback(bool shutdown, bool deadline)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var source = new Uri("https://files.invalid/page");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionTextResponse(uri, GatedPage, "text/html")));
        var clock = new ManualRequestTimeProvider();
        var gate = new HtmlAnalysisGate();
        var diagnostics = new ConcurrentQueue<string>();
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateSingleHtmlAnalysisWorkspace(gateway, browser, clock, gate.Options, diagnostics.Enqueue);

        Task operation = workspace.RunSinglePlaylistUrlAsync(source);
        try
        {
            IDocument document = await AwaitHtmlAnalysisStartAsync(gate, operation);
            Assert.AreEqual(1, clock.ActiveTimerCount);
            if (deadline) { clock.Advance(TimeSpan.FromSeconds(10)); }
            if (shutdown) { workspace.RequestPlaylistUrlShutdown(); }
            else { workspace.CancelPlaylistUrlDownload(); }

            Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            Assert.IsFalse(workspace.CanStartPlaylistUrlAcquisition);
            Assert.IsNotNull(document.DocumentElement);
            gate.Release();
            await Assert.ThrowsAsync<OperationCanceledException>(() => operation).WaitAsync(TestContext.CancellationToken);
            Assert.IsFalse(gate.TailReached);
            Assert.IsNull(document.DocumentElement);
            Assert.AreEqual(0, clock.ActiveTimerCount);
            Assert.IsEmpty(browser);
            Assert.IsFalse(diagnostics.Any(IsHtmlAnalysisTimeoutLog));
            Assert.AreEqual(!shutdown, workspace.CanStartPlaylistUrlAcquisition);
        }
        finally
        {
            gate.Release();
            try { await operation; }
            catch (OperationCanceledException) when (operation.IsCanceled) { }
        }
    }

    /// <summary>保存済み配布物の解析中の利用者取消はDOM破棄後に完読済み原本を最終受付へ渡します。終了要求は最終受付に進まず、原本を回収します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionSavedHtmlAnalysisCancellation_ObservesFinalAdmissionAndReclaimsFile(bool shutdown)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        var source = new Uri("https://files.invalid/staged.zip");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionTextResponse(uri, GatedPage, "text/plain")));
        var clock = new ManualRequestTimeProvider();
        var gate = new HtmlAnalysisGate();
        var diagnostics = new ConcurrentQueue<string>();
        PlaylistCollectionArtifact artifact = CollectionArtifact("a", installable: true);
        int finalAdmissions = 0;
        var install = new CollectionInstall
        {
            InspectWithToken = (text, token) =>
            {
                Assert.IsFalse(gate.TailReached);
                Assert.IsTrue(gate.Started.Task.IsCompletedSuccessfully);
                Assert.IsNull(gate.Started.Task.Result.DocumentElement);
                Assert.IsFalse(token.IsCancellationRequested);
                Assert.AreEqual(GatedPage, text);
                return Task.FromResult(artifact);
            },
            Apply = (_, _, _) => throw new AssertFailedException("探索取消後に先行適用しました。"),
            ApplyFinal = (_, acquired, token) =>
            {
                Interlocked.Increment(ref finalAdmissions);
                Assert.IsFalse(token.IsCancellationRequested);
                Assert.AreSame(artifact, acquired.Single());
                return Task.FromResult(CollectionInstallResult() with { NewlyOwnedPackageMd5s = new HashSet<string> { md5 } });
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"),
            log: diagnostics.Enqueue, timeProvider: clock, htmlParserOptions: gate.Options);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(md5, source.AbsoluteUri), CollectionRow(md5, "https://files.invalid/next.zip")]);
        try
        {
            IDocument document = await AwaitHtmlAnalysisStartAsync(gate, operation);
            if (shutdown) { workspace.RequestPlaylistUrlShutdown(); }
            else { workspace.CancelPlaylistUrlDownload(); }

            Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            Assert.IsFalse(workspace.CanStartPlaylistUrlAcquisition);
            Assert.IsEmpty(install.Inspections);
            Assert.AreEqual(0, Volatile.Read(ref finalAdmissions));
            Assert.IsFalse(install.Disposed);
            string stagedFile = Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories).Single();
            Assert.AreEqual(GatedPage, File.ReadAllText(stagedFile));

            gate.Release();
            await operation.WaitAsync(TestContext.CancellationToken);

            Assert.AreEqual(source, gateway.Requests.Single().Uri);
            Assert.IsFalse(gate.TailReached);
            Assert.IsNull(document.DocumentElement);
            Assert.AreEqual(0, clock.ActiveTimerCount);
            Assert.IsTrue(install.Disposed);
            Assert.IsFalse(File.Exists(stagedFile));
            Assert.IsFalse(diagnostics.Any(IsHtmlAnalysisTimeoutLog));
            if (shutdown)
            {
                Assert.IsEmpty(install.Inspections);
                Assert.AreEqual(0, finalAdmissions);
                Assert.IsEmpty(dialogs.Messages);
            }
            else
            {
                Assert.AreEqual(GatedPage, install.Inspections.Single());
                Assert.AreEqual(1, finalAdmissions);
                Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
            }
        }
        finally
        {
            gate.Release();
            await operation;
        }
    }

    /// <summary>解析の書式エラーは候補失敗として次候補へ進み、内部故障は操作に返します。期限・操作取消が成立しても実際の故障を隠しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionHtmlAnalysisFailure_PreservesItsClassification(bool operationFailure)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var source = new Uri("https://files.invalid/page");
        var next = new Uri("https://files.invalid/next.zip");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri == source
            ? CollectionTextResponse(uri, GatedPage, "text/html") : CollectionResponse(uri, "a")));
        Exception failure = operationFailure ? new InvalidOperationException("解析内部の故障") : new FormatException("配布本文の不正");
        var clock = new ManualRequestTimeProvider();
        var gate = new HtmlAnalysisGate();
        var diagnostics = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"),
            log: diagnostics.Enqueue, timeProvider: clock, htmlParserOptions: new()
            {
                OnCreated = (element, _) =>
                {
                    gate.Observe(element);
                    if (element.LocalName == "main") { throw failure; }
                }
            });

        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(CollectionMd5s[0], source.AbsoluteUri), CollectionRow(CollectionMd5s[0], next.AbsoluteUri)]);
        try
        {
            IDocument document = await AwaitHtmlAnalysisStartAsync(gate, operation);
            clock.Advance(TimeSpan.FromSeconds(10));
            if (operationFailure) { workspace.CancelPlaylistUrlDownload(); }
            gate.Release();

            if (operationFailure)
            {
                InvalidOperationException observed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => operation)
                    .WaitAsync(TestContext.CancellationToken);
                Assert.AreSame(failure, observed);
                Assert.AreEqual(source, gateway.Requests.Single().Uri);
            }
            else
            {
                await operation.WaitAsync(TestContext.CancellationToken);
                CollectionAssert.AreEqual(new[] { source, next }, gateway.Requests.Select(item => item.Uri).ToArray());
                Assert.AreEqual("a", install.Inspections.Single());
                Assert.IsTrue(diagnostics.Any(line => line.Contains("candidate_failed", StringComparison.Ordinal)
                    && line.EndsWith("exception=FormatException", StringComparison.Ordinal)));
            }
            Assert.IsNull(document.DocumentElement);
            Assert.AreEqual(0, clock.ActiveTimerCount);
            Assert.IsFalse(diagnostics.Any(IsHtmlAnalysisTimeoutLog));
        }
        finally
        {
            gate.Release();
            try { await operation; }
            catch (InvalidOperationException observed) when (ReferenceEquals(failure, observed)) { }
        }
    }

    /// <summary>空白だけの本文とJSON候補は配布ページDOMを構築せず、候補がない単体取得に従います。</summary>
    [TestMethod]
    [DataRow(" ")]
    [DataRow("""{"title":"Download index"}""")]
    [DataRow("""[{"broken":}]""")]
    public async Task EmptyAndJsonResponses_DoNotEnterHtmlAnalysis(string text)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var source = new Uri("https://files.invalid/page");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionTextResponse(uri, text, "text/html")));
        int htmlElements = 0;
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateSingleHtmlAnalysisWorkspace(gateway, browser, new ManualRequestTimeProvider(),
            new() { OnCreated = (_, _) => Interlocked.Increment(ref htmlElements) });

        await workspace.RunSinglePlaylistUrlAsync(source).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(source, browser.Single());
        Assert.AreEqual(0, htmlElements);
    }

    private PlaylistWorkspaceViewModel CreateSingleHtmlAnalysisWorkspace(CollectionGateway gateway, List<Uri> browser,
        TimeProvider clock, HtmlParserOptions parserOptions, Action<string>? log = null, RecordingPlaylistUrlDialogService? dialogs = null)
        => CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = true, ScanBmsFilesOnStartup = true },
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, log ?? (_ => { }), clock, parserOptions),
            installSink: _ => throw new AssertFailedException("候補のないページを導入しました。"),
            browserSink: browser.Add, dialogService: dialogs);

    private async Task<IDocument> AwaitHtmlAnalysisStartAsync(HtmlAnalysisGate gate, Task operation)
    {
        await AwaitHtmlAnalysisSignalAsync(gate.Started.Task, operation, "DOM構築中の要素");
        return await gate.Started.Task;
    }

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

    private sealed class HtmlAnalysisGate(string startTag = "main")
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource<IDocument> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool TailReached { get; private set; }
        internal HtmlParserOptions Options => new() { OnCreated = (element, _) => Observe(element) };

        internal void Observe(IElement element)
        {
            if (element.LocalName == startTag && element.Owner is IDocument document)
            {
                Started.TrySetResult(document);
                release.Task.GetAwaiter().GetResult();
            }
            else if (element.LocalName == "footer") { TailReached = true; }
        }

        internal void Release() => release.TrySetResult();
    }

    private sealed class WorkerObservationClock : TimeProvider
    {
        private readonly ManualRequestTimeProvider clock = new();
        internal ConcurrentQueue<int> TimerThreadIds { get; } = new();
        internal int ActiveTimerCount => clock.ActiveTimerCount;
        public override long TimestampFrequency => clock.TimestampFrequency;
        public override long GetTimestamp() => clock.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            TimerThreadIds.Enqueue(Environment.CurrentManagedThreadId);
            return clock.CreateTimer(callback, state, dueTime, period);
        }

        internal void Advance(TimeSpan amount, bool deliverTimers = true) => clock.Advance(amount, deliverTimers);
    }
}
