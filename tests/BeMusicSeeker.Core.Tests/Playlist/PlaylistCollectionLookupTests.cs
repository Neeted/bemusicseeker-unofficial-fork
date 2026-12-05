using System.Net;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using Ribbit.Net;

namespace BeMusicSeeker.Tests;

/// <summary>固定HTTP応答を実収集候補の取得入口に渡し、対象・役割・照会範囲を検証します。</summary>
[TestClass]
public sealed class PlaylistCollectionLookupTests
{
    private const string ChartMd5 = "f8dcdfe070630bbb365323c662561a1a";
    private const string OtherMd5 = "1b183408863bfc8df81ae0c64e784c2b";
    private const string PatternUrl = "https://api.bmssearch.net/v1/patterns/" + ChartMd5;
    private const string WorkUrl = "https://api.bmssearch.net/v1/bmses/song";
    private const string DiffUrl = "https://author.example/diff";
    private const string PatternWithDiff = """{"bms":{"id":"song"},"downloads":[{"url":"https://author.example/diff"}]}""";

    /// <summary>段階を制御するHTTP要求の待機に、テスト実行側の取消を伝えます。</summary>
    public required TestContext TestContext { get; set; }

    /// <summary>GingerRushの現行エンドポイントを使い、ファイル名とサイズの型にかかわらず配布URL・役割・正規で一意な同梱MD5を返します。</summary>
    [TestMethod]
    public async Task GingerRush_RequestsPackageAndReadsDistinctIncludedCharts()
    {
        using var http = new FixedHttpHandler(_ => Json($$"""
            {
              "downloadURL":"https://author.example/dl",
              "fileName":["package.7z"],
              "fileSize":{"bytes":15000},
              "banned":0,
              "songs":[{"md5":"{{ChartMd5.ToUpperInvariant()}}"},{"md5":"{{ChartMd5}}"},
                       {"md5":"{{OtherMd5}}"},{"md5":"invalid"},{"md5":12},{"md5":{} },{}]
            }
            """));

        IReadOnlyList<PlaylistExternalPackageLookupResult> candidates = await Service(http).LookupCandidatesAsync(
            "GingerRush", new BMSTableEntry { md5 = ChartMd5.ToUpperInvariant() }.md5, null, null, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "https://gingerrush.com/api/v1/files/package/" + ChartMd5 }, http.Requests);
        // 明細setterが従来受理する末尾LFは固定ホストへの32桁の照会対象に含めない。
        var legacyEntry = new BMSTableEntry { md5 = ChartMd5 + "\n" };
        Assert.IsEmpty(await Service(http).LookupCandidatesAsync("GingerRush", legacyEntry.md5, null, null, CancellationToken.None));
        Assert.HasCount(1, http.Requests);
        Assert.HasCount(1, candidates);
        PlaylistExternalPackageLookupResult package = candidates[0];
        Assert.AreEqual(PlaylistPackageCandidateRole.Package, package.Role);
        Assert.AreEqual("https://author.example/dl", package.DownloadUri.AbsoluteUri);
        CollectionAssert.AreEqual(new[] { ChartMd5, OtherMd5 }, package.IncludedMd5s.ToArray());
    }

    /// <summary>配布停止の明示がある場合は、取得可能なURLが含まれていても返しません。</summary>
    [TestMethod]
    [DataRow("true")]
    [DataRow("1")]
    [DataRow("\"1\"")]
    public async Task GingerRush_IgnoresBannedPackage(string banned)
    {
        using var http = new FixedHttpHandler(_ => Json($$"""{"downloadURL":"https://host.example/package.zip","banned":{{banned}}}"""));

        Assert.IsEmpty(await Service(http).LookupCandidatesAsync("GingerRush", ChartMd5, null, null, CancellationToken.None));
        Assert.HasCount(1, http.Requests);
    }

    /// <summary>Konmai成功応答の共有URLにPackageの役割を付け、行URLと未定義取得元では実照会を増やしません。</summary>
    [TestMethod]
    public async Task KonmaiAndRowUrls_UseTheirOwnFieldsAndRoles()
    {
        using var http = new FixedHttpHandler(_ => Json("""
            {"result":"success","data":{"song_url":"https://www.mediafire.com/file/abc/file"}}
            """));
        PlaylistExternalPackageLookupService service = Service(http);
        var body = new Uri("https://author.example/work");
        var diff = new Uri("https://author.example/pattern");

        AssertCandidates(await service.LookupCandidatesAsync("Konmai", ChartMd5, body, diff, CancellationToken.None),
            (PlaylistPackageCandidateRole.Package, "https://www.mediafire.com/file/abc/file"));
        AssertCandidates(await service.LookupCandidatesAsync("Urls", ChartMd5, body, diff, CancellationToken.None, _ => false),
            (PlaylistPackageCandidateRole.Body, body.AbsoluteUri), (PlaylistPackageCandidateRole.Diff, diff.AbsoluteUri));
        AssertCandidates(await service.LookupCandidatesAsync("Urls", ChartMd5, new Uri("file:///C:/archive.zip"), diff, CancellationToken.None),
            (PlaylistPackageCandidateRole.Diff, diff.AbsoluteUri));
        Assert.IsEmpty(await service.LookupCandidatesAsync("Unspecified", ChartMd5, body, diff, CancellationToken.None));
        CollectionAssert.AreEqual(new[] { "https://bms.alvorna.com/api/hash?md5=" + ChartMd5 }, http.Requests);
    }

    /// <summary>BMS SEARCHで譜面・作品の明示役割と既定を区別し、追加素材とそのミラーの役割を保ちます。IDのエスケープと対象外リンクの排除も確認します。</summary>
    [TestMethod]
    public async Task BmsSearch_CollectsOnlyPatternAndSelectedWorkDownloads()
    {
        using var http = new FixedHttpHandler(uri => uri.AbsoluteUri == PatternUrl
            ? Json($$"""
                {"file":{"hashMd5":"{{ChartMd5.ToUpperInvariant()}}"},"bms":{"id":"a/b space"},
                  "downloads":[{"type":"ADDITIONAL","url":"https://author.example/pattern-bga.zip"},
                              {"name":"ミラー","url":"https://author.example/pattern-bga-mirror.zip"},
                              {"type":"CORE","url":"https://author.example/pattern-body"},
                              {"name":"Mirror","url":"https://author.example/pattern-body-mirror"},
                              {"url":"https://author.example/diff"},{"url":"ftp://author.example/other.zip"}],
                 "relatedLinks":[{"url":"https://author.example/other-pattern.zip"}]}
                """)
            : Json("""
                {"id":"a/b space","downloads":[{"name":"追加BGA","url":"https://author.example/work-bga.zip"},
                                             {"name":"Mirror","url":"https://author.example/work-bga-mirror.zip"},
                                             {"url":"https://author.example/body"},{"url":"https://mirror.example/body"},
                                             {"name":"差分ミラー","url":"https://mirror.example/diff"}],
                 "relatedLinks":[{"url":"https://author.example/unrelated.zip"}],
                 "event":{"downloads":[{"url":"https://author.example/event.zip"}]}}
                """));

        PlaylistExternalPackageLookupService service = Service(http);
        PlaylistBmsSearchPattern pattern = await service.LookupBmsSearchPatternAsync(ChartMd5, null, CancellationToken.None, null, null)
            ?? throw new AssertFailedException("一致した譜面がありません。");
        PlaylistBmsSearchWork work = await service.LookupBmsSearchWorkAsync(pattern.WorkId, null, CancellationToken.None, null)
            ?? throw new AssertFailedException("一致した作品がありません。");
        CollectionAssert.AreEqual(new[]
        {
            (PlaylistPackageCandidateRole.Additional, "https://author.example/work-bga.zip"),
            (PlaylistPackageCandidateRole.Additional, "https://author.example/work-bga-mirror.zip"),
            (PlaylistPackageCandidateRole.Body, "https://author.example/body"),
            (PlaylistPackageCandidateRole.Body, "https://mirror.example/body"),
            (PlaylistPackageCandidateRole.Diff, "https://mirror.example/diff")
        }, work.Distribution.GetLinks(null, PlaylistPackageCandidateRole.Body).Select(link => (link.Role, link.Uri.AbsoluteUri)).ToArray());
        CollectionAssert.AreEqual(new[] { "https://author.example/unrelated.zip" },
            work.Distribution.RelatedLinks.Select(uri => uri.AbsoluteUri).ToArray());
        AssertCandidates(pattern.Candidates,
            (PlaylistPackageCandidateRole.Additional, "https://author.example/pattern-bga.zip"),
            (PlaylistPackageCandidateRole.Additional, "https://author.example/pattern-bga-mirror.zip"),
            (PlaylistPackageCandidateRole.Body, "https://author.example/pattern-body"),
            (PlaylistPackageCandidateRole.Body, "https://author.example/pattern-body-mirror"),
            (PlaylistPackageCandidateRole.Diff, "https://author.example/diff"));
        CollectionAssert.AreEqual(new[] { PatternUrl, "https://api.bmssearch.net/v1/bmses/a%2Fb%20space" }, http.Requests);
    }

    /// <summary>patternにハッシュと差分がない正常応答でも親作品を照会し、明示ID不一致時は別作品を候補から除きます。</summary>
    [TestMethod]
    [DataRow("{\"downloads\":[{\"url\":\"https://example.invalid/body\"}],\"relatedLinks\":[{\"url\":\"https://example.invalid/link\"}]}", 1, 0)]
    [DataRow("{\"id\":73,\"downloads\":[{\"url\":\"https://example.invalid/body\"}],\"relatedLinks\":[{\"url\":\"https://example.invalid/link\"}]}", 1, 1)]
    [DataRow("{\"id\":37,\"downloads\":[{\"url\":\"https://example.invalid/body\"}]}", 0, 0)]
    public async Task BmsSearch_AbsentPatternFieldsAreValidButDifferentWorkIdIsRejected(string work, int expected, int related)
    {
        using var http = new FixedHttpHandler(uri => Json(uri.AbsoluteUri == PatternUrl ? """{"bms":{"id":73}}""" : work));

        PlaylistExternalPackageLookupService service = Service(http);
        PlaylistBmsSearchPattern pattern = await service.LookupBmsSearchPatternAsync(ChartMd5, null, CancellationToken.None, null, null)
            ?? throw new AssertFailedException("MD5省略を受理しませんでした。");
        PlaylistBmsSearchWork? candidate = await service.LookupBmsSearchWorkAsync(pattern.WorkId, null, CancellationToken.None, null);

        CollectionAssert.AreEqual(new[] { PatternUrl, "https://api.bmssearch.net/v1/bmses/73" }, http.Requests);
        Assert.IsNull(pattern.Title);
        Assert.AreEqual(expected, candidate?.Distribution.GetLinks(null, PlaylistPackageCandidateRole.Body).Count ?? 0);
        if (candidate != null)
        {
            Assert.HasCount(related, candidate.Distribution.RelatedLinks);
            Assert.AreEqual("https://example.invalid/body", candidate.Distribution.GetLinks(null, PlaylistPackageCandidateRole.Body).Single().Uri.AbsoluteUri);
        }
    }

    /// <summary>patternの明示ハッシュが対象と異なる場合は作品IDも差分も返しません。</summary>
    [TestMethod]
    public async Task BmsSearch_RejectsDifferentPattern()
    {
        using var http = new FixedHttpHandler(_ => Json($$"""
            {"file":{"hashMd5":"{{OtherMd5}}"},"bms":{"id":"song"},"downloads":[{"url":"https://author.example/diff"}]}
            """));

        Assert.IsNull(await Service(http).LookupBmsSearchPatternAsync(ChartMd5, null, CancellationToken.None, null, null));
        CollectionAssert.AreEqual(new[] { PatternUrl }, http.Requests);
    }

    /// <summary>送信可否は譜面と作品に個別に適用し、作品の送信抑止で取得済み差分を破棄しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BmsSearch_RequestGatePreservesAlreadyReadDiff(bool allowPattern)
    {
        bool allowed = allowPattern;
        using var http = new FixedHttpHandler(_ =>
        {
            allowed = false;
            return Json(PatternWithDiff);
        });
        PlaylistExternalPackageLookupService service = Service(http);

        PlaylistBmsSearchPattern? pattern = await service.LookupBmsSearchPatternAsync(ChartMd5, _ => allowed, CancellationToken.None, null, null);
        if (allowPattern)
        {
            Assert.IsNotNull(pattern);
            Assert.IsNull(await service.LookupBmsSearchWorkAsync(pattern.WorkId, _ => allowed, CancellationToken.None, null));
            CollectionAssert.AreEqual(new[] { PatternUrl }, http.Requests);
            AssertCandidates(pattern.Candidates, (PlaylistPackageCandidateRole.Diff, DiffUrl));
        }
        else
        {
            Assert.IsEmpty(http.Requests);
            Assert.IsNull(pattern);
        }
    }

    /// <summary>メタ応答404は候補なし、429と503は応答コード付き通信失敗として呼出し元へ渡します。</summary>
    [TestMethod]
    [DataRow(HttpStatusCode.NotFound)]
    [DataRow(HttpStatusCode.TooManyRequests)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task Lookup_SeparatesAbsentRecordFromHttpFailure(HttpStatusCode status)
    {
        using var http = new FixedHttpHandler(_ => new HttpResponseMessage(status));
        PlaylistExternalPackageLookupService service = Service(http);

        if (status == HttpStatusCode.NotFound)
        {
            Assert.IsEmpty(await service.LookupCandidatesAsync("Lr2Ir", ChartMd5, null, null, CancellationToken.None));
        }
        else
        {
            HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() =>
                service.LookupCandidatesAsync("Lr2Ir", ChartMd5, null, null, CancellationToken.None));
            Assert.AreEqual(status, error.StatusCode);
        }
        CollectionAssert.AreEqual(new[] { "https://lr2ir.com/api/charts/" + ChartMd5 }, http.Requests);
    }

    /// <summary>作品応答が404なら候補を返さず、既に解析した譜面の差分を保持します。</summary>
    [TestMethod]
    public async Task BmsSearch_MissingWorkPreservesDiff()
    {
        using var http = new FixedHttpHandler(uri => uri.AbsoluteUri == PatternUrl
            ? Json(PatternWithDiff)
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        PlaylistExternalPackageLookupService service = Service(http);

        PlaylistBmsSearchPattern pattern = await service.LookupBmsSearchPatternAsync(ChartMd5, null, CancellationToken.None, null, null)
            ?? throw new AssertFailedException("譜面応答がありません。");
        Assert.IsNull(await service.LookupBmsSearchWorkAsync(pattern.WorkId, null, CancellationToken.None, null));
        AssertCandidates(pattern.Candidates, (PlaylistPackageCandidateRole.Diff, DiffUrl));
        CollectionAssert.AreEqual(new[] { PatternUrl, WorkUrl }, http.Requests);
    }

    /// <summary>作品取得では照会制御に必要な元の通信・読取り・期限・取消・内部故障を呼出し元に渡します。</summary>
    [TestMethod]
    [DataRow("http")]
    [DataRow("read")]
    [DataRow("limit")]
    [DataRow("deadline")]
    [DataRow("cancellation")]
    [DataRow("internal")]
    public async Task BmsSearch_PropagatesWorkFailure(string failureKind)
    {
        using var caller = new CancellationTokenSource();
        Exception workFailure = failureKind switch
        {
            "http" => new AppHttpRequestException(HttpStatusCode.TooManyRequests, new Uri("https://busy.example/work")),
            "read" => new IOException("作品応答の読み取り失敗"),
            "limit" => new InvalidDataException("メタ本文の上限"),
            "deadline" => new TaskCanceledException("作品照会の期限", new TimeoutException()),
            "cancellation" => new OperationCanceledException(caller.Token),
            "internal" => new InvalidOperationException("内部故障"),
            _ => throw new AssertFailedException(failureKind)
        };
        var http = new WorkFailureHttpClient(PatternWithDiff, () =>
        {
            if (failureKind == "cancellation") { caller.Cancel(); }
            return workFailure;
        });

        Exception observed = await Assert.ThrowsAsync<Exception>(() => new PlaylistExternalPackageLookupService(http)
            .LookupBmsSearchWorkAsync("song", null, caller.Token, null));

        Assert.AreSame(workFailure, observed);
        CollectionAssert.AreEqual(new[] { WorkUrl }, http.Requests);
    }

    /// <summary>送信可否の判定自体が失敗したときは、候補なしにするHTTP 404と同じ型でも元の判定例外が伝わります。</summary>
    [TestMethod]
    public async Task BmsSearch_PropagatesGateFailure()
    {
        var boundaryFailure = new HttpRequestException("照会の外側の故障", null, HttpStatusCode.NotFound);
        var http = new WorkFailureHttpClient(PatternWithDiff, () => throw new AssertFailedException("APIへの要求が始まりました。"));

        HttpRequestException observed = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => new PlaylistExternalPackageLookupService(http)
            .LookupBmsSearchWorkAsync("song", _ => throw boundaryFailure, CancellationToken.None, null));

        Assert.AreSame(boundaryFailure, observed);
        Assert.IsEmpty(http.Requests);
    }

    /// <summary>LR2IRでMD5付きとMD5省略の対象応答を扱い、別譜面の本文を排除します。</summary>
    [TestMethod]
    [DataRow(null, true)]
    [DataRow(ChartMd5, true)]
    [DataRow(OtherMd5, false)]
    public async Task Lr2Ir_UsesOnlyExpectedChart(string? returnedMd5, bool match)
    {
        string digest = returnedMd5 == null ? string.Empty : $"\"md5\":\"{returnedMd5}\",";
        using var http = new FixedHttpHandler(_ => Json($$"""
            {"chart":{ {{digest}}"body_url":"https://author.example/body","diff_url":"http://author.example/diff"},
             "body_url":"https://author.example/another"}
            """));

        IReadOnlyList<PlaylistExternalPackageLookupResult> candidates = await Service(http).LookupCandidatesAsync("Lr2Ir", ChartMd5, null, null, CancellationToken.None);

        if (match)
        {
            AssertCandidates(candidates, (PlaylistPackageCandidateRole.Body, "https://author.example/body"),
                (PlaylistPackageCandidateRole.Diff, "http://author.example/diff"));
        }
        else
        {
            Assert.IsEmpty(candidates);
        }
        CollectionAssert.AreEqual(new[] { "https://lr2ir.com/api/charts/" + ChartMd5 }, http.Requests);
    }

    /// <summary>メタ要求の送信から5秒後にヘッダーとJSONの先頭が届いても、8秒の総期限で残りの読取りを取り消します。
    /// 期限直前の利用者取消とは例外で区別し、どちらも実読取りが終わるまで応答を保持して、取得の終端で解放します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MetadataRequest_JoinsBodyReadOnDeadlineOrCallerCancellation(bool cancelByCaller)
    {
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(30));
        using var caller = new CancellationTokenSource();
        using var handler = new StagedResponseHandler();
        var clock = new ManualRequestTimeProvider();
        var client = new AppPlaylistExternalPackageLookupHttpClient(new AppHttpClient(handler, 8000, clock));
        var uri = new Uri(PatternUrl);
        var body = new IncompleteMetadataStream();
        StagedResponse stage = handler.Stage(uri, body, "application/json");
        Task<string> request = client.GetStringAsync(uri, caller.Token);
        Exception? primaryFailure = null;
        try
        {
            await AwaitPhaseAsync(stage.RequestStarted.Task, "メタ要求の送信");
            clock.Advance(TimeSpan.FromSeconds(5));
            stage.ReleaseHeaders.TrySetResult();
            await AwaitPhaseAsync(body.PendingRead.Task, "JSONの続きの読取り");
            CancellationToken readToken = await body.PendingRead.Task;
            clock.Advance(TimeSpan.FromMilliseconds(2999));
            Assert.IsFalse(readToken.IsCancellationRequested);
            Assert.IsFalse(request.IsCompleted);

            if (cancelByCaller) { caller.Cancel(); }
            else { clock.Advance(TimeSpan.FromMilliseconds(1)); }
            Assert.IsTrue(readToken.IsCancellationRequested);
            await AwaitPhaseAsync(body.Cancelled.Task, "読取りの取消");
            Assert.IsFalse(request.IsCompleted);
            Assert.IsTrue(body.CanRead, "読取りの終端まで応答を保持します。");

            body.FinishRead.TrySetResult();
            OperationCanceledException error = await Assert.ThrowsAsync<OperationCanceledException>(() => request).WaitAsync(watchdog.Token);
            if (cancelByCaller)
            {
                Assert.IsNotInstanceOfType<TimeoutException>(error.InnerException);
            }
            else
            {
                Assert.IsInstanceOfType<TaskCanceledException>(error);
                Assert.IsInstanceOfType<TimeoutException>(error.InnerException);
                Assert.IsFalse(caller.IsCancellationRequested);
            }
            Assert.IsFalse(body.CanRead, "取得の終端で応答を解放します。");
        }
        catch (Exception failure) { primaryFailure = failure; throw; }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            caller.Cancel();
            stage.ReleaseAll();
            body.FinishRead.TrySetResult();
            await SingleRequestHttpServer.CompleteCleanupAsync(cleanup.Token, primaryFailure, [request]);
        }

        Task AwaitPhaseAsync(Task signal, string phase)
            => TestUiDispatcherHost.AwaitNotificationAsync(signal, request, phase).WaitAsync(watchdog.Token);
    }

    /// <summary>宣言長が小さくても実本文を2 MiBで制限し、ちょうど上限の応答は解析します。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task Lookup_BoundsActualMetadataBytes(int bytesOverLimit)
    {
        const int limit = 2 * 1024 * 1024;
        const string chart = """{"chart":{"body_url":"https://author.example/download"}}""";
        using var http = new FixedHttpHandler(_ =>
        {
            HttpResponseMessage response = Json(chart.PadRight(limit + bytesOverLimit));
            if (response.Content == null)
            {
                throw new AssertFailedException("固定HTTP応答の本文がありません。");
            }
            response.Content.Headers.ContentLength = chart.Length;
            return response;
        });
        PlaylistExternalPackageLookupService service = Service(http);

        if (bytesOverLimit == 0)
        {
            AssertCandidates(await service.LookupCandidatesAsync("Lr2Ir", ChartMd5, null, null, CancellationToken.None),
                (PlaylistPackageCandidateRole.Body, "https://author.example/download"));
        }
        else
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                service.LookupCandidatesAsync("Lr2Ir", ChartMd5, null, null, CancellationToken.None));
        }
        Assert.HasCount(1, http.Requests);
    }

    /// <summary>各メタ取得先の固定ホストを返し、行URLや未定義の識別子にホストを割り当てません。</summary>
    [TestMethod]
    [DataRow("GingerRush", "gingerrush.com")]
    [DataRow("Konmai", "bms.alvorna.com")]
    [DataRow("BmsSearch", "api.bmssearch.net")]
    [DataRow("Lr2Ir", "lr2ir.com")]
    [DataRow("Urls", null)]
    [DataRow("Unspecified", null)]
    public void LookupHost_ReportsOnlyFixedEndpoints(string providerId, string? host)
    {
        Assert.AreEqual(host, PlaylistExternalPackageLookupService.GetLookupHost(providerId));
    }

    private static PlaylistExternalPackageLookupService Service(FixedHttpHandler handler)
        => new(new AppPlaylistExternalPackageLookupHttpClient(new AppHttpClient(handler, 1000, TimeProvider.System)));

    private static HttpResponseMessage Json(string text)
        => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private static void AssertCandidates(IReadOnlyList<PlaylistExternalPackageLookupResult> candidates,
        params (PlaylistPackageCandidateRole Role, string Uri)[] expected)
    {
        CollectionAssert.AreEqual(expected, candidates.Select(item => (item.Role, item.DownloadUri.AbsoluteUri)).ToArray());
    }

    private sealed class IncompleteMetadataStream() : MemoryStream("{\"chart\":"u8.ToArray())
    {
        internal TaskCompletionSource<CancellationToken> PendingRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource FinishRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length) { return await base.ReadAsync(buffer, cancellationToken); }
            PendingRead.TrySetResult(cancellationToken);
            try { await FinishRead.Task.WaitAsync(cancellationToken); }
            catch (OperationCanceledException)
            {
                Cancelled.TrySetResult();
                await FinishRead.Task;
                throw;
            }
            return 0;
        }
    }

    private sealed class WorkFailureHttpClient(string pattern, Func<Exception> failWork) : IPlaylistExternalPackageLookupHttpClient
    {
        internal List<string> Requests { get; } = [];

        public Task<string?> GetStringAsync(Uri uri, CancellationToken cancellationToken, Func<Uri, bool>? canRequest = null,
            CollectionHttpRequestContext? collectionRequest = null)
        {
            if (canRequest?.Invoke(uri) == false) { return Task.FromResult<string?>(null); }
            Requests.Add(uri.AbsoluteUri);
            if (uri.AbsoluteUri == PatternUrl)
            {
                return Task.FromResult<string?>(pattern);
            }
            Assert.AreEqual(WorkUrl, uri.AbsoluteUri);
            return Task.FromException<string?>(failWork());
        }
    }

    private sealed class FixedHttpHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Uri uri = request.RequestUri ?? throw new AssertFailedException("照会URLが設定されていません。");
            Requests.Add(uri.AbsoluteUri);
            HttpResponseMessage response = respond(uri);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}
