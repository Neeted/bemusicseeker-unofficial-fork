using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>初期URLまたは転送先のホスト名を送信に使えなくても、同じ譜面のミラーと別譜面を取得し、候補を使い切った譜面だけを取得失敗に数えます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionHttp_InvalidIdnHostLeavesOtherCandidatesAvailable(bool redirect)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string invalid = "https://example.org／bms/song.zip";
        const string entry = "https://entry.invalid/start";
        const string mirror = "https://配布.example/a.zip";
        const string other = "https://other.invalid/c.zip";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            entry => WireRedirect(invalid, HttpStatusCode.Found),
            mirror => WireResponse("a"),
            other => WireResponse("c"),
            _ => throw new AssertFailedException("想定外の送信先 " + uri)
        }));
        var diagnostics = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(1, "Urls"), diagnostics.Enqueue);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2];
        string candidate = redirect ? entry : invalid;

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, candidate), CollectionRow(a, mirror),
            CollectionRow(b, candidate), CollectionRow(c, other)]).WaitAsync(TestContext.CancellationToken);

        string[] sent = redirect ? [entry, mirror, other] : [mirror, other];
        CollectionAssert.AreEquivalent(sent, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        string failure = diagnostics.Single(message => message.StartsWith("playlist_collection candidate_failed ", StringComparison.Ordinal));
        string host = redirect ? " host=entry.invalid" : string.Empty;
        Assert.AreEqual($"playlist_collection candidate_failed source=Urls{host} md5={a} exception=UriFormatException", failure);
        CollectionAssert.AreEquivalent(new[] { a, c }, install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        Assert.AreEqual(CollectionSummary(3, 0, 2, 0, 1, 0, reasons: (0, 0, 1, 0, 0)), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>メタ側で判明した429の実ホストは、後続の配布物転送先でも送信を遮断します。開始済みの同ホスト通信と部分候補による導入を保ちます。</summary>
    [TestMethod]
    public async Task CollectionHttp_MetadataOverloadStopsFileRedirectButLeavesEarlierRequestRunning()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2];
        var startedA = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishedC = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource stopped = NewBatchSignal();
        var clock = new HostPacingClock();
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            switch (uri.AbsoluteUri)
            {
                case "https://quota.invalid/started.zip":
                    startedA.TrySetResult(token);
                    await releaseA.Task.WaitAsync(token);
                    return WireResponse("a");
                case "https://api.bmssearch.net/v1/patterns/" + "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb":
                    await startedA.Task.WaitAsync(token);
                    return WireResponse("{\"bms\":{\"id\":\"work\"},\"downloads\":[{\"url\":\"https://diff.invalid/b.zip\"}]}", "application/json");
                case "https://api.bmssearch.net/v1/bmses/work":
                    return WireRedirect("https://quota.invalid/meta", HttpStatusCode.TemporaryRedirect);
                case "https://quota.invalid/meta":
                    return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                case "https://diff.invalid/b.zip":
                    return WireResponse("b");
                case "https://mirror.invalid/redirect.zip":
                    await stopped.Task.WaitAsync(token);
                    return WireRedirect("https://quota.invalid/blocked.zip", HttpStatusCode.Found);
                case "https://other.invalid/c.zip":
                    finishedC.TrySetResult();
                    return WireResponse("c");
                default:
                    throw new AssertFailedException("送信すべきでない通信が開始されました " + uri);
            }
        });
        var diagnostics = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(3, "Urls", "BmsSearch"), message =>
            {
                diagnostics.Enqueue(message);
                if (message == "playlist_collection paused_host host=quota.invalid") { stopped.TrySetResult(); }
            }, clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, "https://quota.invalid/started.zip"),
            CollectionRow(b), CollectionRow(c, "https://mirror.invalid/redirect.zip"), CollectionRow(c, "https://other.invalid/c.zip")]);
        try
        {
            await AwaitCollectionSignalAsync(startedA.Task, operation, "collection.http-first-quota");
            await AdvanceHostPacingAsync(clock, operation);
            await AwaitCollectionSignalAsync(finishedC.Task, operation, "collection.http-later-other-host");
            Assert.IsFalse((await startedA.Task).IsCancellationRequested);
            Assert.IsFalse(operation.IsCompleted);
            releaseA.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            releaseA.TrySetResult();
            await operation;
        }

        CollectionAssert.AreEqual(new[] { "/started.zip", "/meta" }, handler.Requests.Where(uri => uri.Host == "quota.invalid")
            .Select(uri => uri.AbsolutePath).ToArray());
        Assert.IsTrue(handler.Requests.Any(uri => uri.Host == "mirror.invalid"));
        Assert.IsTrue(diagnostics.Any(message => message.Contains("paused_host host=quota.invalid", StringComparison.Ordinal)));
        CollectionAssert.AreEquivalent(new[] { a, b, c }, install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        Assert.AreEqual(CollectionSummary(3, 0, 3, 0, 0, 0, stoppedHost: "quota.invalid"), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>配布物の転送先の503は失敗した取得の対象・取得元・実ホスト・状態をクエリなしで1行に記録します。同じホストへのメタ転送を抑止して後続取得元を利用します。</summary>
    [TestMethod]
    public async Task CollectionHttp_FileOverloadAlsoStopsMetadataRedirect()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        const string failureUrl = "https://quota.invalid/failure.zip?ticket=download-secret";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            "https://entry.invalid/a.zip" => WireRedirect(failureUrl, HttpStatusCode.Found),
            failureUrl => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "https://other.invalid/a.zip" => WireResponse("a"),
            "https://api.bmssearch.net/v1/patterns/bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
                => WireRedirect("https://quota.invalid/blocked-meta", HttpStatusCode.MovedPermanently),
            "https://lr2ir.com/api/charts/bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
                => WireResponse("{\"chart\":{\"body_url\":\"https://other.invalid/b.zip\"}}", "application/json"),
            "https://other.invalid/b.zip" => WireResponse("b"),
            _ => throw new AssertFailedException("送信すべきでない通信が開始されました " + uri)
        }));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        var diagnostics = new ConcurrentQueue<string>();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(1, "Urls", "BmsSearch", "Lr2Ir"), diagnostics.Enqueue);

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, "https://entry.invalid/a.zip"),
            CollectionRow(a, "https://other.invalid/a.zip"), CollectionRow(b)]).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual("/failure.zip", handler.Requests.Single(uri => uri.Host == "quota.invalid").AbsolutePath);
        Assert.IsTrue(handler.Requests.Any(uri => uri.Host == "api.bmssearch.net"));
        Assert.IsTrue(handler.Requests.Any(uri => uri.Host == "lr2ir.com"));
        Assert.AreEqual("playlist_collection candidate_failed source=Urls host=quota.invalid md5=" + a + " status=503",
            diagnostics.Single(message => message.StartsWith("playlist_collection candidate_failed", StringComparison.Ordinal)));
        Assert.IsTrue(diagnostics.Contains("playlist_collection paused_host host=quota.invalid"));
        CollectionAssert.AreEqual(new[] { a, b }, install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0, stoppedHost: "quota.invalid"), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>候補取得の名前解決・接続拒否・TLS・本文I/Oを既存の要求識別と安全な列挙値で区別します。
    /// URLと例外本文を記録せず、失敗候補の後に配布物を採用します。</summary>
    [TestMethod]
    public async Task CollectionHttp_LogsTransportErrorCodesAndTriesTheNextCandidate()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        Uri[] candidates =
        [
            new("https://dns.invalid/private/dns.zip?ticket=dns-secret"),
            new("https://connect.invalid/private/connect.zip?ticket=connect-secret"),
            new("https://tls.invalid/private/tls.zip?ticket=tls-secret"),
            new("https://body.invalid/private/body.zip?ticket=body-secret"),
            new("https://mirror.invalid/song.zip"),
        ];
        HttpResponseMessage BodyWithInterruptedRead()
        {
            var stream = new CollectionHttpBodyWithSecondRead(_ => Task.FromException(new IOException("body message secret",
                new IOException("inner body message secret", new SocketException((int)SocketError.ConnectionReset)))));
            var content = new StreamContent(stream);
            content.Headers.ContentType = new("application/zip");
            content.Headers.ContentLength = 2;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        using var handler = new CollectionHttpHandler((uri, _) => uri.IdnHost switch
        {
            "dns.invalid" => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.NameResolutionError,
                "dns message secret", new SocketException((int)SocketError.HostNotFound))),
            "connect.invalid" => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ConnectionError,
                "connect message secret", new SocketException((int)SocketError.ConnectionRefused))),
            "tls.invalid" => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.SecureConnectionError,
                "tls message secret", new IOException("inner TLS message secret"))),
            "body.invalid" => Task.FromResult(BodyWithInterruptedRead()),
            "mirror.invalid" => Task.FromResult(WireResponse("a")),
            _ => throw new AssertFailedException("送信すべきでない通信が開始されました " + uri)
        });
        var diagnostics = new ConcurrentQueue<string>();
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(1, "Urls"), diagnostics.Enqueue);

        await workspace.RunPlaylistExternalPackageLookupAsync(candidates.Select(uri => CollectionRow(md5, uri.AbsoluteUri)).ToArray())
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(candidates, handler.Requests.ToArray());
        const string prefix = "playlist_collection candidate_failed source=Urls host=";
        CollectionAssert.AreEqual(new[]
        {
            prefix + "dns.invalid md5=" + md5 + " exception=HttpRequestException http_error=NameResolutionError socket_error=HostNotFound",
            prefix + "connect.invalid md5=" + md5 + " exception=HttpRequestException http_error=ConnectionError socket_error=ConnectionRefused",
            prefix + "tls.invalid md5=" + md5 + " exception=HttpRequestException http_error=SecureConnectionError",
            prefix + "body.invalid md5=" + md5 + " exception=CollectionContentReadException socket_error=ConnectionReset",
        }, diagnostics.Where(message => message.StartsWith("playlist_collection candidate_failed", StringComparison.Ordinal)).ToArray());
        Assert.AreEqual(md5, install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>認める転送コードは相対Locationを実応答URIに対して解決し、同じ判定を各GETへ渡します。</summary>
    [TestMethod]
    [DataRow(300)]
    [DataRow(301)]
    [DataRow(302)]
    [DataRow(303)]
    [DataRow(307)]
    [DataRow(308)]
    public async Task CollectionHttp_FollowsTheSupportedRedirectsAndReportsTheFinalUri(int status)
    {
        Uri original = new("https://mirror.invalid/dir/start");
        Uri final = new("https://mirror.invalid/archive/Z.zip?Key=Value");
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri == original
            ? WireRedirect("../archive/Z.zip?Key=Value", (HttpStatusCode)status)
            : WireResponse("file")));
        var admitted = new List<Uri>();
        var client = new AppHttpClient(handler, 1000, TimeProvider.System);

        using AppHttpResponse response = await client.OpenCollectionReadAsync(original, TimeSpan.FromSeconds(2),
            uri => { admitted.Add(uri); return true; }, TestContext.CancellationToken);

        Assert.IsNotNull(response);
        Assert.AreEqual(original, response.RequestUri);
        Assert.AreEqual(final, response.ResponseUri);
        CollectionAssert.AreEqual(new[] { original, final }, handler.Requests.ToArray());
        CollectionAssert.AreEqual(new[] { original, final }, admitted);
    }

    /// <summary>転送先の非成功応答を解放し、値を解析できない場合も Retry-After の有無を例外に保存します。</summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow("invalid date")]
    public async Task CollectionHttp_FailurePreservesRetryAfterPresenceFromTheFinalResponse(string? retryAfter)
    {
        Uri original = new("https://mirror.invalid/start");
        Uri final = new("https://mirror.invalid/archive.zip");
        bool disposed = false;
        using var handler = new CollectionHttpHandler((uri, _) =>
        {
            if (uri == original) { return Task.FromResult(WireRedirect("/archive.zip", HttpStatusCode.Found)); }

            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new DisposalObservedContent(() => disposed = true),
            };
            if (retryAfter != null)
            {
                Assert.IsTrue(response.Headers.TryAddWithoutValidation("Retry-After", retryAfter));
            }
            return Task.FromResult(response);
        });
        var client = new AppHttpClient(handler, 1000, TimeProvider.System);

        AppHttpRequestException failure = await Assert.ThrowsExactlyAsync<AppHttpRequestException>(
            () => client.OpenCollectionReadAsync(original, TimeSpan.FromSeconds(2), _ => true, TestContext.CancellationToken));

        Assert.AreEqual(HttpStatusCode.TooManyRequests, failure.StatusCode);
        Assert.AreEqual(final, failure.ResponseUri);
        Assert.AreEqual(retryAfter != null, failure.HasRetryAfter);
        Assert.IsTrue(disposed);
        CollectionAssert.AreEqual(new[] { original, final }, handler.Requests.ToArray());
    }

    /// <summary>HTTPSから非HTTPSへの降格、非HTTP(S)、および転送回数を超えた先へ送信しません。</summary>
    [TestMethod]
    [DataRow("http://other.invalid/lower", 1)]
    [DataRow("ftp://other.invalid/unavailable", 1)]
    [DataRow("/next", 51)]
    public async Task CollectionHttp_RejectsUnsafeOrExcessiveRedirects(string location, int expectedRequests)
    {
        using var handler = new CollectionHttpHandler((_, _) => Task.FromResult(WireRedirect(location, HttpStatusCode.Found)));
        var client = new AppHttpClient(handler, 1000, TimeProvider.System);
        Task<AppHttpResponse> request = client.OpenCollectionReadAsync(new Uri("https://source.invalid/start"),
            TimeSpan.FromSeconds(2), _ => true, TestContext.CancellationToken);
        if (location.StartsWith("ftp:", StringComparison.Ordinal))
        {
            await Assert.ThrowsExactlyAsync<UnsupportedCollectionRedirectException>(() => request);
        }
        else
        {
            using AppHttpResponse response = await request;
            Assert.IsNull(response);
        }
        Assert.AreEqual(expectedRequests, handler.Requests.Count);
        Assert.IsTrue(handler.Requests.All(uri => uri.Host == "source.invalid"));
    }

    /// <summary>非HTTP(S)への転送を送信せず、索引の応答なら照会失敗、配布候補なら未対応方式と表示します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionHttp_UnsupportedRedirectDistinguishesIndexAndDistribution(bool index)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        Uri original = new(index ? "https://gingerrush.com/api/v1/files/package/" + md5 : "https://files.invalid/work.zip");
        using var handler = new CollectionHttpHandler((uri, _) =>
        {
            Assert.AreEqual(original, uri);
            return Task.FromResult(WireRedirect("ftp://other.invalid/work.zip", HttpStatusCode.Found));
        });
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(1, index ? "GingerRush" : "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, index ? null : original.AbsoluteUri)])
            .WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(original, handler.Requests.Single());
        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0, reasons: index ? (0, 0, 1, 0, 0) : (0, 0, 0, 0, 1)),
            dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(install.Disposed);
    }

    /// <summary>別譜面の配布候補と明示文書が一つの転送拒否を共有しても、先着用途にかかわらず理由を用途ごとに判定します。</summary>
    [TestMethod]
    [DataRow("header", true)]
    [DataRow("header", false)]
    [DataRow("data", true)]
    [DataRow("data", false)]
    [DataRow("manifest", true)]
    [DataRow("manifest", false)]
    public async Task CollectionHttp_SharedUnsupportedRedirectDistinguishesEachDocumentFromDistribution(string kind, bool documentFirst)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool manifest = kind == "manifest";
        Uri page = new(manifest ? "https://venue.bmssearch.net/entry/17" : "https://pages.invalid/author");
        Uri shared = new(manifest ? "https://venue.bmssearch.net/entry/17/manifest" : "https://pages.invalid/shared");
        Uri header = new("https://pages.invalid/header");
        Uri wrong = new("https://files.invalid/wrong.zip");
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri switch
        {
            _ when uri == shared => WireRedirect("ftp://other.invalid/work.zip", HttpStatusCode.Found),
            _ when uri == header => WireResponse("""{"data_url":"/shared"}""", "application/json"),
            _ when uri == wrong => WireResponse("f"),
            _ when uri == page && manifest => WireResponse(
                """<a href="bndlr://manifest/bms?url=https%3A%2F%2Fvenue.bmssearch.net%2Fentry%2F17%2Fmanifest">manifest</a>""", "text/html"),
            _ when uri == page => WireResponse(kind == "header" ? """<meta name="bmstable" content="/shared">"""
                : """<meta name="bmstable" content="/header">""", "text/html"),
            _ => throw new AssertFailedException("許可されていない転送先 " + uri)
        }));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(1, "Urls"));
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        object documentRow = CollectionRow(a, page.AbsoluteUri), wrongRow = CollectionRow(a, wrong.AbsoluteUri);
        object downloadRow = CollectionRow(b, shared.AbsoluteUri);

        await workspace.RunPlaylistExternalPackageLookupAsync(documentFirst ? [documentRow, wrongRow, downloadRow] : [downloadRow, documentRow, wrongRow])
            .WaitAsync(TestContext.CancellationToken);

        Uri[] documentRequests = kind == "data" ? [page, header] : [page];
        Uri[] expected = documentFirst ? [.. documentRequests, shared, wrong] : [shared, .. documentRequests, wrong];
        CollectionAssert.AreEqual(expected, handler.Requests.ToArray());
        // 文書側の内容不一致を加えて、二つの理由が単に入れ替わった場合も検出します。
        Assert.AreEqual(CollectionSummary(2, 0, 0, 0, 2, 0, reasons: (0, 0, 1, 0, 1)), dialogs.Messages.Single().MessageBoxText);
        Assert.AreEqual("f", install.Inspections.Single());
        Assert.IsTrue(install.Disposed);
        Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
    }

    /// <summary>ヘッダー期限を転送の途中で更新せず、利用者取消と区別して開始済み送信の終端まで待ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionHttp_KeepsOneHeaderDeadlineAcrossHopsAndJoinsCancellation(bool byCaller)
    {
        var clock = new ManualRequestTimeProvider();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTerminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool redirectedResponseDisposed = false;
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            if (uri.AbsolutePath == "/first")
            {
                first.TrySetResult();
                await releaseFirst.Task.WaitAsync(token);
                HttpResponseMessage redirect = WireRedirect("/second", HttpStatusCode.Found);
                redirect.Content = new DisposalObservedContent(() => redirectedResponseDisposed = true);
                return redirect;
            }
            second.TrySetResult(token);
            try { await secondTerminal.Task.WaitAsync(token); }
            catch (OperationCanceledException)
            {
                secondCancelled.TrySetResult();
                await secondTerminal.Task;
                throw;
            }
            return WireResponse("unused");
        });
        var client = new AppHttpClient(handler, 8000, clock);
        Task<AppHttpResponse> operation = client.OpenCollectionReadAsync(new Uri("https://source.invalid/first"),
            TimeSpan.FromSeconds(8), _ => true, cancel.Token);
        Exception? originalFailure = null;
        try
        {
            await AwaitCollectionSignalAsync(first.Task, operation, "collection.redirect-first");
            clock.Advance(TimeSpan.FromSeconds(7));
            releaseFirst.TrySetResult();
            await AwaitCollectionSignalAsync(second.Task, operation, "collection.redirect-second");
            Assert.IsTrue(redirectedResponseDisposed);
            clock.Advance(TimeSpan.FromMilliseconds(999));
            Assert.IsFalse((await second.Task).IsCancellationRequested);
            if (byCaller) { cancel.Cancel(); }
            else { clock.Advance(TimeSpan.FromMilliseconds(1)); }
            await AwaitCollectionSignalAsync(secondCancelled.Task, operation, "collection.redirect-cancelled");
            Assert.IsFalse(operation.IsCompleted);
            secondTerminal.TrySetResult();

            OperationCanceledException failure = await Assert.ThrowsAsync<OperationCanceledException>(() => operation)
                .WaitAsync(TestContext.CancellationToken);
            Assert.AreEqual(!byCaller, failure.InnerException is TimeoutException);
        }
        catch (Exception failure) { originalFailure = failure; throw; }
        finally
        {
            cancel.Cancel();
            releaseFirst.TrySetResult();
            secondTerminal.TrySetResult();
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await SingleRequestHttpServer.CompleteCleanupAsync(cleanup.Token, originalFailure, [operation]);
        }
    }

    /// <summary>HTTPの連結tokenで取消されたヘッダー・本文・取得元照会が通信I/Oの原因を伴っても、保存済み配布物の最終受付へ進みます。応答解放の故障は取消と重なっても返します。</summary>
    [TestMethod]
    [DataRow("headers")]
    [DataRow("body")]
    [DataRow("lookup")]
    [DataRow("dispose")]
    public async Task CollectionHttp_CanceledTransportUsesTheSavedArchiveUnlessResponseCleanupFails(string stage)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chart = CollectionMd5s[0], extra = CollectionMd5s[1];
        var transportStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTransport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IOException? releaseFailure = stage == "dispose" ? new IOException("応答解放の故障") : null;

        async Task WaitForCanceledTransportAsync(CancellationToken token)
        {
            transportStarted.TrySetResult();
            try { await releaseTransport.Task.WaitAsync(token); }
            catch (OperationCanceledException)
            {
                throw new TaskCanceledException("HTTPの受信が取り消されました。",
                    new IOException("通信の読取りが取り消されました。", new SocketException((int)SocketError.OperationAborted)), token);
            }
        }

        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            if (uri.AbsolutePath == "/saved.zip") { return WireResponse("ab"); }
            bool lookup = stage == "lookup";
            Assert.AreEqual(lookup ? "/v1/patterns/" + chart : "/late.zip", uri.AbsolutePath);
            if (stage == "headers")
            {
                await WaitForCanceledTransportAsync(token);
                return WireResponse("不使用");
            }

            var content = new StreamContent(new CollectionHttpBodyWithSecondRead(WaitForCanceledTransportAsync, releaseFailure));
            content.Headers.ContentType = new(lookup ? "application/json" : "application/zip");
            content.Headers.ContentLength = 2;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        int finalCalls = 0;
        var install = new CollectionInstall
        {
            Inspect = bytes => CollectionArtifact(bytes, installable: false),
            Apply = (_, _, _) => Task.FromResult(CollectionInstallResult()),
            ApplyFinal = (choices, acquired, _) =>
            {
                finalCalls++;
                Assert.AreEqual(chart, choices.Single().Md5);
                CollectionAssert.AreEquivalent(new[] { chart, extra }, acquired.Single().Md5s.ToArray());
                return Task.FromResult(CollectionInstallResult(pending: [chart]) with { NewlyOwnedPackageMd5s = new HashSet<string> { extra } });
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => stage == "lookup" ? CollectionOptions(1, "Urls", "BmsSearch") : CollectionOptions(1, "Urls"));

        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(chart, stage == "lookup" ? null : "https://files.invalid/late.zip", "https://files.invalid/saved.zip")]);
        try
        {
            await AwaitCollectionSignalAsync(transportStarted.Task, operation, "collection.http-cancel-stage");
            CollectionAssert.AreEqual(new[] { "ab" }, install.Inspections.ToArray());
            workspace.CancelPlaylistUrlDownload();
            if (releaseFailure == null)
            {
                await operation.WaitAsync(TestContext.CancellationToken);
                Assert.AreEqual(1, finalCalls);
                Assert.AreEqual(CollectionSummary(1, 0, 0, 1, 0, 0, extraInstalled: 1), dialogs.Messages.Single().MessageBoxText);
            }
            else
            {
                AggregateException failure = await Assert.ThrowsExactlyAsync<AggregateException>(() => operation)
                    .WaitAsync(TestContext.CancellationToken);
                Assert.IsTrue(failure.Flatten().InnerExceptions.Contains(releaseFailure));
                Assert.AreEqual(0, finalCalls);
            }
            Assert.IsTrue(install.Disposed);
            Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            releaseTransport.TrySetResult();
            try { await operation; }
            catch (AggregateException failure) when (releaseFailure != null && failure.Flatten().InnerExceptions.Contains(releaseFailure)) { }
        }
    }

    // HttpClientが取消された読取りをI/O原因付きで完了させる境界を再現します。
    private sealed class CollectionHttpBodyWithSecondRead(Func<CancellationToken, Task> read, IOException? cleanupFailure = null)
        : MemoryStream(new byte[] { (byte)'a' }, writable: false)
    {
        private bool started;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!started)
            {
                started = true;
                cancellationToken.ThrowIfCancellationRequested();
                buffer.Span[0] = (byte)'a';
                return 1;
            }
            await read(cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            bool first = disposing && CanRead;
            base.Dispose(disposing);
            if (first && cleanupFailure != null) { throw cleanupFailure; }
        }
    }

    /// <summary>譜面・作品の照会中に同梱差分を取得した場合、未所持なら開始済みの照会を使って本体を採用し、所持確定後は後続要求を送りません。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CollectionHttp_CompanionUsesPendingBmsSearchLookupForItsMissingBody(bool waitForWork, bool ownsCompanion)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        const string first = "https://files.invalid/first.zip";
        const string body = "https://files.invalid/body.zip";
        const string work = WorkApi + "work";
        string pattern = PatternApi + b;
        TaskCompletionSource lookupStarted = NewBatchSignal(), initialApply = NewBatchSignal(), releaseLookup = NewBatchSignal();
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            switch (uri.AbsoluteUri)
            {
                case first:
                    await lookupStarted.Task.WaitAsync(token);
                    return WireResponse("ab");
                case string address when address == pattern:
                    if (!waitForWork) { await HoldLookupAsync(token); }
                    return WireResponse("{\"bms\":{\"id\":\"work\"}}", "application/json");
                case work:
                    if (waitForWork) { await HoldLookupAsync(token); }
                    return WireResponse("{\"downloads\":[{\"url\":\"https://files.invalid/body.zip\"}]}", "application/json");
                case body:
                    return WireResponse("b");
                default:
                    throw new AssertFailedException("不要な照会 " + uri);
            }
        });
        var install = new CollectionInstall
        {
            CurrentOwned = md5 => ownsCompanion && md5 == b && initialApply.Task.IsCompleted,
            Inspect = bytes => CollectionArtifact(bytes, installable: bytes == "b"),
            Apply = (choices, keep, _) =>
            {
                if (!keep)
                {
                    CollectionAssert.AreEqual(new[] { a, b }, choices.Select(choice => choice.Md5).ToArray());
                    initialApply.TrySetResult();
                    return Task.FromResult(CollectionInstallResult(owned: ownsCompanion ? [a, b] : [a]));
                }
                PlaylistCollectionInstallChoice choice = choices.Single();
                Assert.AreEqual(b, choice.Md5);
                Assert.IsNotNull(choice.Body);
                CollectionAssert.AreEqual(new[] { b }, choice.Body.Md5s.ToArray());
                return Task.FromResult(CollectionInstallResult(owned: [b]));
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => HostOptions(2, 2, 0, "Urls", "BmsSearch"));
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, null, first), CollectionRow(b)]);
        try
        {
            await AwaitCollectionSignalAsync(initialApply.Task, operation, "BMS SEARCH照会待ち中に同梱差分を受付");
            releaseLookup.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            lookupStarted.TrySetResult();
            releaseLookup.TrySetResult();
            await operation;
        }

        string[] expected = !ownsCompanion ? [first, pattern, work, body] : waitForWork ? [first, pattern, work] : [first, pattern];
        CollectionAssert.AreEqual(expected, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);

        async Task HoldLookupAsync(CancellationToken token)
        {
            lookupStarted.SetResult();
            await releaseLookup.Task.WaitAsync(token);
        }
    }

    /// <summary>2xxの相対Locationを保存名に使い、名前を示す先への追加送信を省きます。</summary>
    [TestMethod]
    public async Task CollectionHttp_UsesRelativeLocationFromTheFinalSuccessfulResponse()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri original = new("https://source.invalid/start"), final = new("https://files.invalid/download");
        using var handler = new CollectionHttpHandler((uri, _) =>
        {
            if (uri == original) { return Task.FromResult(WireRedirect(final.AbsoluteUri, HttpStatusCode.Found)); }
            Assert.AreEqual(final, uri);
            HttpResponseMessage response = WireResponse("a");
            response.Headers.Location = new Uri("/files/song.zip", UriKind.Relative);
            return Task.FromResult(response);
        });
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(1, "Urls"));
        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], original.AbsoluteUri)])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { original, final }, handler.Requests.ToArray());
        Assert.AreEqual("a", install.Inspections.Single());
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>本番の収集接続は圧縮された宣言長・符号化を保持します。最初の本文が届く前にヘッダーを返し、初回読取りで正しく伸張します。</summary>
    [TestMethod]
    [TestCategory("Http")]
    [DataRow("gzip")]
    [DataRow("zlib")]
    [DataRow("raw")]
    public async Task CollectionHttp_RealCompressedResponsePreservesHeadersAndDefersReading(string format)
    {
        string coding = format == "gzip" ? "gzip" : "deflate";
        byte[] plain = Encoding.UTF8.GetBytes(new string('a', 1000));
        byte[] wire = CompressCollectionBody(plain, format);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        operation.CancelAfter(TimeSpan.FromSeconds(30));
        var requests = new List<Task>();
        var server = new SingleRequestHttpServer(operation.Token, wire, holdBody: true, holdBodyPrefix: true,
            additionalResponseHeaders: $"Content-Encoding: {coding}\r\n");
        Exception? primaryFailure = null;
        try
        {
            async Task ReadAsync()
            {
                using AppHttpResponse response = await AppHttpClient.SharedCollection.OpenCollectionReadAsync(server.Address,
                    TimeSpan.FromSeconds(10), _ => true, operation.Token);
                Assert.AreEqual(wire.Length, response.ContentLength);
                Assert.AreEqual(coding, response.ContentHeaders.ContentEncoding.Single());
                Assert.IsNull(response.BodyLength);
                server.ReleaseBodyPrefix.TrySetResult();
                server.ReleaseBody.TrySetResult();
                using var output = new MemoryStream();
                await response.ResponseStream.CopyToAsync(output, operation.Token);
                CollectionAssert.AreEqual(plain, output.ToArray());
            }
            await SingleRequestHttpServer.AwaitOperationAsync(ReadAsync(), requests, operation.Token);
        }
        catch (Exception failure) { primaryFailure = failure; throw; }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            operation.Cancel();
            await SingleRequestHttpServer.CompleteCleanupAsync(cleanup.Token, primaryFailure, requests, server);
        }
    }

    /// <summary>収集ではHTML・難度表ヘッダー・表データ・作品マニフェストに同じ文書上限を適用し、超過時には先頭の候補を追わず次の候補を導入します。</summary>
    /// <remarks>HTMLはgzipの実受信量、JSONは宣言長なし・短い宣言長・超過宣言長も通し、文書種別や転送形式による上限の漏れを検出します。</remarks>
    [TestMethod]
    [DataRow("/table.html", 0, null, true)]
    [DataRow("/table.html", 1, null, false)]
    [DataRow("/header.json", 0, 0, true)]
    [DataRow("/header.json", 1, null, false)]
    [DataRow("/data.json", 0, null, true)]
    [DataRow("/data.json", 1, -1, false)]
    [DataRow("/entry/17/manifest", 0, -1, true)]
    [DataRow("/entry/17/manifest", 0, 1, false)]
    public async Task CollectionPageLimits_UseTheSameBoundForAllDocuments(string limitedPath, int bodyOffset, int? declaredOffset, bool accepted)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var settingsFiles = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(settingsFiles.Path);
        settings.UrlDownloadPageLimitMiB = 1;
        settings.UrlDownloadMaxFileSizeMiB = 2;
        settings.ExternalTableHtmlLimitMiB = 2;
        settings.ExternalTableJsonLimitMiB = 2;
        settings.BmsCollectionConcurrency = 1;
        settings.BmsCollectionSources = "Urls";

        const int limit = (int)Mebibyte;
        const string preferred = "https://files.invalid/preferred.zip";
        const string fallback = "https://files.invalid/fallback.zip";
        const string manifestPath = "/entry/17/manifest";
        bool isManifest = limitedPath == manifestPath;
        string entry = isManifest ? "https://venue.bmssearch.net/entry/17" : "https://table.invalid/table.html";
        string md5 = CollectionMd5s[0];
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/table.html" => DocumentResponse(uri, "<meta name='bmstable' content='header.json'>", "text/html"),
            "/header.json" => DocumentResponse(uri, """{"data_url":"data.json"}""", "application/json"),
            "/data.json" => DocumentResponse(uri, $$"""[{"md5":"{{md5}}","url":"{{preferred}}"}]""", "application/json"),
            "/entry/17" => WireResponse(
                "<a href='bndlr://manifest/bms?url=https%3A%2F%2Fvenue.bmssearch.net%2Fentry%2F17%2Fmanifest'>manifest</a>", "text/html"),
            manifestPath => DocumentResponse(uri, $$"""{"version":1,"resources":[{"type":"core","url":"{{preferred}}"}]}""", "application/json"),
            "/preferred.zip" => WireResponse("a"),
            "/fallback.zip" => WireResponse("A"),
            _ => throw new AssertFailedException("想定外の取得先です " + uri)
        }));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(settings));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, entry), CollectionRow(md5, fallback)]);

        string[] documentPaths = isManifest ? ["/entry/17", manifestPath] : ["/table.html", "/header.json", "/data.json"];
        int documentCount = accepted ? documentPaths.Length : Array.IndexOf(documentPaths, limitedPath) + 1;
        string[] expectedRequests = [.. documentPaths.Take(documentCount), accepted ? "/preferred.zip" : "/fallback.zip"];
        CollectionAssert.AreEqual(expectedRequests, handler.Requests.Select(uri => uri.AbsolutePath).ToArray());
        Assert.AreEqual(accepted ? "a" : "A", install.Inspections.Single());
        Assert.AreEqual(md5, install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(install.Disposed);

        HttpResponseMessage DocumentResponse(Uri uri, string document, string mediaType)
        {
            if (uri.AbsolutePath != limitedPath) { return WireResponse(document, mediaType); }
            byte[] plain = Encoding.UTF8.GetBytes(document.PadRight(limit + bodyOffset));
            HttpContent content;
            if (mediaType == "text/html")
            {
                content = new ByteArrayContent(CompressCollectionBody(plain, "gzip"));
                content.Headers.ContentEncoding.Add("gzip");
            }
            else
            {
                content = new StreamContent(new NonSeekableMemoryStream(plain));
                content.Headers.ContentLength = limit + declaredOffset;
            }
            content.Headers.ContentType = new(mediaType);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }

    /// <summary>圧縮宣言長と伸張後の実長は各々上限ちょうどまで許可し、どちらの超過でも適用しません。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CollectionHttp_CompressedFileLimitsUseBothWireAndDecodedBytes(bool largerWire, bool exceeds)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string plain = new('a', largerWire ? 1 : 256);
        byte[] wire = CompressCollectionBody(Encoding.UTF8.GetBytes(plain), "gzip");
        Assert.AreEqual(largerWire, wire.Length > plain.Length);
        long limit = Math.Max(wire.Length, plain.Length) - (exceeds ? 1 : 0);
        using var handler = new CollectionHttpHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(wire) };
            response.Content.Headers.ContentEncoding.Add("gzip");
            return Task.FromResult(response);
        });
        var install = new CollectionInstall { Inspect = text => { Assert.AreEqual(plain, text); return CollectionArtifact("a", true); } };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => new PlaylistUrlAcquisitionOptionsSnapshot { CollectionConcurrency = 1, MaxFileSizeBytes = limit, EnabledCollectionSources = ["Urls"] });
        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], "https://files.invalid/song.zip")])
            .WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(exceeds ? 0 : 1, install.Inspections.Count);
        Assert.AreEqual(CollectionSummary(1, 0, exceeds ? 0 : 1, 0, exceeds ? 1 : 0, 0, reasons: (0, 1, 0, 0, 0)), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>同一最終URIでも、元の圧縮長または符号化だけが違う別応答の実譜面を両方評価します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionHttp_CompressedAliasesDistinguishWireLengthAndCoding(bool differentCoding)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        byte[] first = CompressCollectionBody("a"u8.ToArray(), "gzip");
        byte[] second = CompressCollectionBody("b"u8.ToArray(), differentCoding ? "zlib" : "gzip");
        // 末尾のパディングで元の宣言長だけを変えるか、符号化以外のメタを同じにします。
        Array.Resize(ref second, differentCoding ? first.Length : first.Length + 1);
        int finals = 0;
        const string final = "https://files.invalid/archive.zip";
        using var handler = new CollectionHttpHandler((uri, _) =>
        {
            if (uri.AbsoluteUri != final) { return Task.FromResult(WireRedirect(final, HttpStatusCode.Found)); }
            bool isFirst = ++finals == 1;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(isFirst ? first : second) };
            response.Content.Headers.ContentEncoding.Add(isFirst || !differentCoding ? "gzip" : "deflate");
            return Task.FromResult(response);
        }, request => CollectionAssert.AreEquivalent(new[] { "gzip", "deflate" },
            request.Headers.AcceptEncoding.Select(value => value.Value).ToArray()));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], "https://source.invalid/one"),
            CollectionRow(CollectionMd5s[1], "https://source.invalid/two")]).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(2, finals);
        CollectionAssert.AreEqual(new[] { "a", "b" }, install.Inspections.ToArray());
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    private static byte[] CompressCollectionBody(byte[] plain, string format)
    {
        using var output = new MemoryStream();
        using (Stream encoder = format switch
        {
            "gzip" => new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true),
            "zlib" => new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true),
            "raw" => new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        })
        {
            encoder.Write(plain);
        }
        return output.ToArray();
    }

    private PlaylistWorkspaceViewModel CreateCollectionHttpWorkspace(string root, CollectionHttpHandler handler, CollectionInstall install,
        RecordingPlaylistUrlDialogService dialogs, Func<PlaylistUrlAcquisitionOptionsSnapshot> options, Action<string>? log = null,
        TimeProvider? timeProvider = null)
    {
        var client = new AppHttpClient(handler, 30000, timeProvider ?? TimeProvider.System);
        var prodGateway = new AppPlaylistUrlDownloadGateway(AppHttpClient.Shared, client);
        var gateway = new CollectionGateway(root, (_, _) => throw new AssertFailedException("手動URL取得へ委譲されました。"), prodGateway);
        return CreateCollectionWorkspace(gateway, install, dialogs, options, new AppPlaylistExternalPackageLookupHttpClient(client), log, timeProvider);
    }

    private static HttpResponseMessage WireResponse(string body, string mediaType = "application/zip")
        => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    private static HttpResponseMessage WireRedirect(string location, HttpStatusCode status)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    private sealed class CollectionHttpHandler(Func<Uri, CancellationToken, Task<HttpResponseMessage>> send, Action<HttpRequestMessage>? observe = null) : HttpMessageHandler
    {
        internal ConcurrentQueue<Uri> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new AssertFailedException("URIのない要求です。");
            Requests.Enqueue(uri);
            observe?.Invoke(request);
            HttpResponseMessage response = await send(uri, cancellationToken);
            response.RequestMessage = request;
            return response;
        }
    }

    private sealed class DisposalObservedContent(Action disposed) : ByteArrayContent([])
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing) { disposed(); }
            base.Dispose(disposing);
        }
    }
}
