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

    /// <summary>GingerRushの現行エンドポイントを使い、配布URLと正規・一意な同梱MD5だけを返します。</summary>
    [TestMethod]
    public async Task GingerRush_RequestsPackageAndReadsDistinctIncludedCharts()
    {
        using var http = new FixedHttpHandler(_ => Json($$"""
            {
              "downloadURL":"https://author.example/dl",
              "fileName":"package.7z",
              "fileSize":15000,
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
        Assert.AreEqual("GingerRush", package.ProviderId);
        Assert.AreEqual(ChartMd5, package.ChartMd5);
        Assert.AreEqual(PlaylistPackageCandidateRole.Package, package.Role);
        Assert.AreEqual("https://author.example/dl", package.DownloadUri.AbsoluteUri);
        Assert.AreEqual("package.7z", package.FileName);
        Assert.AreEqual(15000L, package.FileSize);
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

        AssertCandidates(await Service(http).LookupCandidatesAsync("BmsSearch", ChartMd5, null, null, CancellationToken.None),
            (PlaylistPackageCandidateRole.Additional, "https://author.example/work-bga.zip"),
            (PlaylistPackageCandidateRole.Additional, "https://author.example/work-bga-mirror.zip"),
            (PlaylistPackageCandidateRole.Body, "https://author.example/body"),
            (PlaylistPackageCandidateRole.Body, "https://mirror.example/body"),
            (PlaylistPackageCandidateRole.Diff, "https://mirror.example/diff"),
            (PlaylistPackageCandidateRole.Additional, "https://author.example/pattern-bga.zip"),
            (PlaylistPackageCandidateRole.Additional, "https://author.example/pattern-bga-mirror.zip"),
            (PlaylistPackageCandidateRole.Body, "https://author.example/pattern-body"),
            (PlaylistPackageCandidateRole.Body, "https://author.example/pattern-body-mirror"),
            (PlaylistPackageCandidateRole.Diff, "https://author.example/diff"));
        CollectionAssert.AreEqual(new[] { PatternUrl, "https://api.bmssearch.net/v1/bmses/a%2Fb%20space" }, http.Requests);
    }

    /// <summary>patternにハッシュと差分がない正常応答でも親作品を照会し、明示ID不一致時は別作品を候補から除きます。</summary>
    [TestMethod]
    [DataRow("{\"downloads\":[{\"url\":\"https://example.invalid/body\"}]}", 1)]
    [DataRow("{\"id\":73,\"downloads\":[{\"url\":\"https://example.invalid/body\"}]}", 1)]
    [DataRow("{\"id\":37,\"downloads\":[{\"url\":\"https://example.invalid/body\"}]}", 0)]
    public async Task BmsSearch_AbsentPatternFieldsAreValidButDifferentWorkIdIsRejected(string work, int expected)
    {
        using var http = new FixedHttpHandler(uri => Json(uri.AbsoluteUri == PatternUrl ? """{"bms":{"id":73}}""" : work));

        IReadOnlyList<PlaylistExternalPackageLookupResult> candidates = await Service(http)
            .LookupCandidatesAsync("BmsSearch", ChartMd5, null, null, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { PatternUrl, "https://api.bmssearch.net/v1/bmses/73" }, http.Requests);
        if (expected == 0)
        {
            Assert.IsEmpty(candidates);
        }
        else
        {
            AssertCandidates(candidates, (PlaylistPackageCandidateRole.Body, "https://example.invalid/body"));
        }
    }

    /// <summary>patternの明示ハッシュが対象と異なる場合は作品を追加照会せず差分も返しません。</summary>
    [TestMethod]
    public async Task BmsSearch_RejectsDifferentPattern()
    {
        using var http = new FixedHttpHandler(_ => Json($$"""
            {"file":{"hashMd5":"{{OtherMd5}}"},"bms":{"id":"song"},"downloads":[{"url":"https://author.example/diff"}]}
            """));

        Assert.IsEmpty(await Service(http).LookupCandidatesAsync("BmsSearch", ChartMd5, null, null, CancellationToken.None));
        CollectionAssert.AreEqual(new[] { PatternUrl }, http.Requests);
    }

    /// <summary>各明示要求の送信抑止では失敗通知がなく、patternの取得を済ませた場合は差分だけ返します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BmsSearch_RequestGatePreservesAlreadyReadDiff(bool allowPattern)
    {
        bool allowed = allowPattern;
        int reports = 0;
        using var http = new FixedHttpHandler(_ =>
        {
            allowed = false;
            return Json(PatternWithDiff);
        });

        IReadOnlyList<PlaylistExternalPackageLookupResult> candidates = await Service(http)
            .LookupCandidatesAsync("BmsSearch", ChartMd5, null, null, CancellationToken.None, _ => allowed, (_, _) => reports++);

        Assert.AreEqual(0, reports);
        if (allowPattern)
        {
            CollectionAssert.AreEqual(new[] { PatternUrl }, http.Requests);
            AssertCandidates(candidates, (PlaylistPackageCandidateRole.Diff, "https://author.example/diff"));
        }
        else
        {
            Assert.IsEmpty(http.Requests);
            Assert.IsEmpty(candidates);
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

    /// <summary>BMS SEARCHの作品応答が404の場合は失敗通知せず、pattern応答の差分を保持します。</summary>
    [TestMethod]
    public async Task BmsSearch_MissingWorkPreservesDiff()
    {
        using var http = new FixedHttpHandler(uri => uri.AbsoluteUri == PatternUrl
            ? Json(PatternWithDiff)
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        int reports = 0;

        AssertCandidates(await Service(http).LookupCandidatesAsync("BmsSearch", ChartMd5, null, null, CancellationToken.None,
            reportLookupFailure: (_, _) => reports++), (PlaylistPackageCandidateRole.Diff, DiffUrl));
        Assert.AreEqual(0, reports);
        CollectionAssert.AreEqual(new[] { PatternUrl, WorkUrl }, http.Requests);
    }

    /// <summary>有効な差分の取得後に作品照会が通常失敗した場合、元の例外と要求先を一回通知し、差分だけを返します。</summary>
    [TestMethod]
    [DataRow("http")]
    [DataRow("read")]
    [DataRow("limit")]
    [DataRow("deadline")]
    public async Task BmsSearch_ReportsWorkFailureAndKeepsDiff(string failureKind)
    {
        Exception workFailure = failureKind switch
        {
            "http" => new AppHttpRequestException(HttpStatusCode.TooManyRequests, new Uri("https://busy.example/work")),
            "read" => new IOException("作品応答の読み取り失敗"),
            "limit" => new InvalidDataException("メタ本文の上限"),
            "deadline" => new TaskCanceledException("作品照会の期限", new TimeoutException()),
            _ => throw new AssertFailedException(failureKind)
        };
        var http = new WorkFailureHttpClient(PatternWithDiff, () => workFailure);
        var reports = new List<(Uri Uri, Exception Error)>();

        IReadOnlyList<PlaylistExternalPackageLookupResult> candidates = await new PlaylistExternalPackageLookupService(http)
            .LookupCandidatesAsync("BmsSearch", ChartMd5, null, null, CancellationToken.None,
                reportLookupFailure: (uri, error) => reports.Add((uri, error)));

        CollectionAssert.AreEqual(new[] { PatternUrl, WorkUrl }, http.Requests);
        Assert.HasCount(1, reports);
        Assert.AreEqual(WorkUrl, reports[0].Uri.AbsoluteUri);
        Assert.AreSame(workFailure, reports[0].Error);
        AssertCandidates(candidates, (PlaylistPackageCandidateRole.Diff, DiffUrl));
    }

    /// <summary>通知先省略、有効な差分なし、利用者取消、内部故障では作品照会の元の例外を伝え、部分失敗を通知しません。</summary>
    [TestMethod]
    [DataRow("no-callback")]
    [DataRow("invalid-diff")]
    [DataRow("caller-cancellation")]
    [DataRow("internal")]
    public async Task BmsSearch_PropagatesWorkFailureWithoutPartialResult(string scenario)
    {
        using var caller = new CancellationTokenSource();
        Exception workFailure = scenario switch
        {
            "caller-cancellation" => new OperationCanceledException("利用者取消", caller.Token),
            "internal" => new InvalidOperationException("内部故障"),
            _ => new HttpRequestException("作品照会の混雑", null, HttpStatusCode.TooManyRequests)
        };
        string pattern = scenario == "invalid-diff"
            ? """{"bms":{"id":"song"},"downloads":[{"url":"ftp://author.example/diff"}]}"""
            : PatternWithDiff;
        var http = new WorkFailureHttpClient(pattern, () =>
        {
            if (scenario == "caller-cancellation")
            {
                caller.Cancel();
            }
            return workFailure;
        });
        int reports = 0;
        Action<Uri, Exception>? reportFailure = scenario == "no-callback" ? null : (_, _) => reports++;

        Exception observed = await Assert.ThrowsAsync<Exception>(() => new PlaylistExternalPackageLookupService(http)
            .LookupCandidatesAsync("BmsSearch", ChartMd5, null, null, caller.Token, reportLookupFailure: reportFailure));

        Assert.AreSame(workFailure, observed);
        Assert.AreEqual(0, reports);
        CollectionAssert.AreEqual(new[] { PatternUrl, WorkUrl }, http.Requests);
    }

    /// <summary>送信可否の判定や部分失敗の通知自体が失敗したときは、その例外を通信失敗に置き換えず伝えます。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BmsSearch_PropagatesGateAndReportFailures(bool failRequestGate)
    {
        var boundaryFailure = new IOException("照会の外側の故障");
        var workFailure = new HttpRequestException("作品照会の混雑", null, HttpStatusCode.TooManyRequests);
        var http = new WorkFailureHttpClient(PatternWithDiff, () => workFailure);
        int gateCalls = 0;
        int reports = 0;

        IOException observed = await Assert.ThrowsExactlyAsync<IOException>(() => new PlaylistExternalPackageLookupService(http)
            .LookupCandidatesAsync("BmsSearch", ChartMd5, null, null, CancellationToken.None,
                _ =>
                {
                    gateCalls++;
                    if (failRequestGate && gateCalls == 2)
                    {
                        throw boundaryFailure;
                    }
                    return true;
                },
                (_, error) =>
                {
                    reports++;
                    Assert.AreSame(workFailure, error);
                    throw boundaryFailure;
                }));

        Assert.AreSame(boundaryFailure, observed);
        Assert.AreEqual(2, gateCalls);
        Assert.AreEqual(failRequestGate ? 0 : 1, reports);
        CollectionAssert.AreEqual(failRequestGate ? new[] { PatternUrl } : new[] { PatternUrl, WorkUrl }, http.Requests);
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

        public Task<string?> GetStringAsync(Uri uri, CancellationToken cancellationToken, Func<Uri, bool>? canRequest = null)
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
