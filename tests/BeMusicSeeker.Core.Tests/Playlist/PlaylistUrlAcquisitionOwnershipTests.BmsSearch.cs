using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    private const string WorkApi = "https://api.bmssearch.net/v1/bmses/";
    private const string PatternApi = "https://api.bmssearch.net/v1/patterns/";
    private const string WorkPage = "https://bmssearch.net/bmses/";

    /// <summary>MD5索引で判明した作品はAPIを先に使い、一時障害の場合だけ同じ作品のHTMLを一度取得します。別ID・異常本文・混雑からは切り替えません。</summary>
    [TestMethod]
    [DataRow("healthy")]
    [DataRow("500")]
    [DataRow("502")]
    [DataRow("504")]
    [DataRow("connection")]
    [DataRow("404")]
    [DataRow("429")]
    [DataRow("503")]
    [DataRow("other")]
    [DataRow("empty")]
    [DataRow("idless")]
    [DataRow("invalid")]
    [DataRow("oversize")]
    [DataRow("redirect")]
    public async Task BmsSearchWorkApi_FallsBackOnlyOnTemporaryFailure(string response)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string page = WorkPage + "song";
        const string archive = "https://files.invalid/song.zip";
        const string apiArchive = "https://files.invalid/api.zip";
        string md5 = CollectionMd5s[0];
        bool html = response is "500" or "502" or "504" or "connection" or "redirect";
        bool apiMatched = response is "healthy" or "idless";
        bool htmlMatched = html && response != "redirect";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            _ when uri.AbsoluteUri == PatternApi + md5 => BmsSearchJson(new { bms = new { id = "song" } }),
            WorkApi + "song" => response switch
            {
                "healthy" => BmsSearchJson(BmsSearchWork("song", "Song", "Artist", apiArchive)),
                "connection" => throw new HttpRequestException(HttpRequestError.ConnectionError, "接続断"),
                "other" => BmsSearchJson(BmsSearchWork("other", "Song", "Artist", archive)),
                "empty" => BmsSearchJson(BmsSearchWork("song", "Song", "Artist")),
                "idless" => WireResponse("""{"downloads":[{"url":"https://files.invalid/api.zip"}]}""", "application/json"),
                "invalid" => WireResponse("[", "application/json"),
                "oversize" => WireResponse(new string(' ', 2 * 1024 * 1024 + 1), "application/json"),
                "redirect" => new(HttpStatusCode.InternalServerError),
                _ => new((HttpStatusCode)int.Parse(response, System.Globalization.CultureInfo.InvariantCulture))
            },
            page when response == "redirect" => WireRedirect(WorkPage + "other", HttpStatusCode.Found),
            page when html => WireResponse(BmsSearchRelatedWorkHtml([("CORE", archive)], []), "text/html"),
            WorkPage + "other" when response == "redirect" => WireResponse("""<a href="https://files.invalid/song.zip">配布</a>""", "text/html"),
            archive when htmlMatched => WireResponse("a"),
            apiArchive when apiMatched => WireResponse("a"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(1, 2, 0, "BmsSearch"));

        await workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(md5, string.Empty, null)]).WaitAsync(TestContext.CancellationToken);

        string[] expected = apiMatched ? [PatternApi + md5, WorkApi + "song", apiArchive]
            : html ? [PatternApi + md5, WorkApi + "song", page, htmlMatched ? archive : WorkPage + "other"]
            : [PatternApi + md5, WorkApi + "song"];
        CollectionAssert.AreEqual(expected, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(apiMatched || htmlMatched ? 1 : 0, install.Applies.SelectMany(batch => batch.Choices).Count());
    }

    /// <summary>二つの譜面が共有する作品APIが502、切替先のHTMLが404なら、通信失敗の診断は一件で、未取得の両方に通信失敗を表示します。</summary>
    [TestMethod]
    public async Task BmsSearchWorkApi_ReportsTheSharedFailureForEachMissingChartAfterHtml404()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            _ when uri.AbsoluteUri == PatternApi + a || uri.AbsoluteUri == PatternApi + b => BmsSearchJson(new { bms = new { id = "song" } }),
            WorkApi + "song" => new(HttpStatusCode.BadGateway),
            WorkPage + "song" => new(HttpStatusCode.NotFound),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var diagnostics = new ConcurrentQueue<string>();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, new CollectionInstall(), dialogs,
            () => HostOptions(1, 1, 0, "BmsSearch"), diagnostics.Enqueue);

        await workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(a, "", null), BmsSearchRow(b, "", null)]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { PatternApi + a, WorkApi + "song", WorkPage + "song", PatternApi + b },
            handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        string failure = diagnostics.Single(message => message.StartsWith("playlist_collection candidate_failed ", StringComparison.Ordinal));
        StringAssert.Contains(failure, "status=502");
        Assert.AreEqual(CollectionSummary(2, 0, 0, 0, 2, 0, reasons: (0, 0, 2, 0, 0)), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>作品APIの500後に、公開URLの区間を復号したIDが一致する作品だけ明示配布と関連を順に実照合します。</summary>
    [TestMethod]
    [DataRow("a/b space", true)]
    [DataRow("a%2Fb%20space", false)]
    public async Task BmsSearchWorkApi_MatchesTheRawWorkIdOnTheFallbackPage(string embeddedId, bool matches)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string segment = "a%2Fb%20space";
        const string main = "https://files.invalid/main.zip";
        const string related = "https://files.invalid/related.zip";
        var work = new { id = embeddedId, downloads = new[] { new { url = main } }, relatedLinks = new[] { new { url = related } } };
        string pageJson = JsonSerializer.Serialize(new { props = new { bms = work } });
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            _ when uri.AbsoluteUri == PatternApi + md5 => BmsSearchJson(new { bms = new { id = "a/b space" } }),
            WorkApi + segment => new(HttpStatusCode.InternalServerError),
            WorkPage + segment => WireResponse($"<script type='application/json'>{pageJson}</script>", "text/html"),
            main => WireResponse("b"),
            related => WireResponse("a"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(1, 1, 0, "BmsSearch"));

        await workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(md5, string.Empty, null)]).WaitAsync(TestContext.CancellationToken);

        List<string> expected = [PatternApi + md5, WorkApi + segment, WorkPage + segment];
        if (matches) { expected.AddRange([main, related]); }
        CollectionAssert.AreEqual(expected, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        CollectionAssert.AreEqual(matches ? new[] { md5 } : Array.Empty<string>(), install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
    }

    /// <summary>作品APIの30秒期限切れでは同じ作品だけ切り替え、利用者取消ではHTMLへ進みません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BmsSearchWorkApi_DistinguishesTimeoutFromCancellation(bool cancel)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var clock = new HostPacingClock();
        string md5 = CollectionMd5s[0];
        TaskCompletionSource started = NewBatchSignal();
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            if (uri.AbsoluteUri == PatternApi + md5) { return BmsSearchJson(new { bms = new { id = "song" } }); }
            if (uri.AbsoluteUri == WorkApi + "song")
            {
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            if (uri.AbsoluteUri == WorkPage + "song" && !cancel) { return WireResponse("<html></html>", "text/html"); }
            throw new AssertFailedException("想定外の送信 " + uri);
        });
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(1, 1, 0, "BmsSearch"), timeProvider: clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(md5, string.Empty, null)]);
        try
        {
            await AwaitCollectionSignalAsync(started.Task, operation, "作品APIの送信開始");
            if (cancel) { workspace.CancelPlaylistUrlDownload(); }
            else { clock.Advance(TimeSpan.FromSeconds(30)); }
            await operation.WaitAsync(TestContext.CancellationToken);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            await operation;
        }

        string[] expected = cancel ? [PatternApi + md5, WorkApi + "song"] : [PatternApi + md5, WorkApi + "song", WorkPage + "song"];
        CollectionAssert.AreEqual(expected, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
    }

    /// <summary>作品APIが転送されたホストの3回目の一時障害で停止した場合、同じ作品にも後続の作品にも公開ページを使いません。</summary>
    [TestMethod]
    public async Task BmsSearchWorkApi_StopsHtmlSwitchingWhenTheApiHostPauses()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string quota = "https://quota.invalid/";
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            quota + "first.zip" or quota + "second.zip" or quota + "metadata" => new(HttpStatusCode.BadGateway),
            _ when uri.AbsoluteUri == PatternApi + a => BmsSearchJson(new { bms = new { id = "song" } }),
            _ when uri.AbsoluteUri == PatternApi + b => BmsSearchJson(new { bms = new { id = "later" } }),
            WorkApi + "song" or WorkApi + "later" => WireRedirect(quota + "metadata", HttpStatusCode.TemporaryRedirect),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, new CollectionInstall(),
            dialogs, () => HostOptions(1, 1, 0, "Urls", "BmsSearch"));

        await workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(a, "", null, quota + "first.zip"),
            BmsSearchRow(a, "", null, quota + "second.zip"), BmsSearchRow(b, "", null)]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { quota + "first.zip", quota + "second.zip", PatternApi + a, WorkApi + "song",
            quota + "metadata", PatternApi + b, WorkApi + "later" }, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        StringAssert.Contains(dialogs.Messages.Single().MessageBoxText, "quota.invalid");
    }

    /// <summary>二つのMD5の譜面索引から同じ作品が得られれば作品APIは一度です。作品が取れなくても各譜面応答の差分を実照合します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BmsSearchWorkApi_SharesTheWorkBetweenMd5sAndKeepsEachDiff(bool fails)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        const string diff = "https://files.invalid/";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            WorkApi + "song" when fails => new(HttpStatusCode.NotFound),
            WorkApi + "song" => BmsSearchJson(BmsSearchWork("song", "Song", "Artist", diff + "unused.zip")),
            _ when uri.AbsoluteUri == PatternApi + a => BmsSearchJson(new { bms = new { id = "song" }, downloads = new[] { new { url = diff + "a.zip" } } }),
            _ when uri.AbsoluteUri == PatternApi + b => BmsSearchJson(new { bms = new { id = "song" }, downloads = new[] { new { url = diff + "b.zip" } } }),
            diff + "a.zip" => WireResponse("a"),
            diff + "b.zip" => WireResponse("b"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(1, 1, 0, "BmsSearch"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a), CollectionRow(b)]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { PatternApi + a, WorkApi + "song", diff + "a.zip", PatternApi + b, diff + "b.zip" },
            handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        CollectionAssert.AreEqual(new[] { a, b }, install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
    }

    /// <summary>同じ作品のHTMLと作品APIが異なる配布を案内した場合、先の配布が不成立なら後の取得元も評価します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BmsSearchWorkApi_UsesTheLaterSourceAfterAWorkCandidateDoesNotMatch(bool apiFirst)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string prior = "https://files.invalid/html.zip";
        const string matched = "https://files.invalid/api.zip";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            WorkPage + "song" => WireResponse(BmsSearchRelatedWorkHtml([("CORE", prior)], []), "text/html"),
            prior => WireResponse(apiFirst ? "a" : "b"),
            _ when uri.AbsoluteUri == PatternApi + md5 => BmsSearchJson(new { bms = new { id = "song" } }),
            WorkApi + "song" => BmsSearchJson(BmsSearchWork("song", "Song", "Artist", matched)),
            matched => WireResponse(apiFirst ? "b" : "a"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var install = new CollectionInstall();
        string[] sources = apiFirst ? ["BmsSearch", "Urls"] : ["Urls", "BmsSearch"];
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(1, 1, 0, sources));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, WorkPage + "song")]).WaitAsync(TestContext.CancellationToken);

        string[] expected = apiFirst ? [PatternApi + md5, WorkApi + "song", matched, WorkPage + "song", prior]
            : [WorkPage + "song", prior, PatternApi + md5, WorkApi + "song", matched];
        CollectionAssert.AreEqual(expected, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(md5, install.Applies.SelectMany(batch => batch.Choices).Single().Md5);
    }

    /// <summary>MD5索引で得た作品APIの明示配布、関連、追加の順に実MD5を照合し、重複と試聴を要求しません。</summary>
    [TestMethod]
    [DataRow("normal")]
    [DataRow("related")]
    [DataRow("additional")]
    public async Task BmsSearchWorkApi_TriesNormalRelatedAndAdditionalInOrder(string accepted)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string download = "https://files.invalid/";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            _ when uri.AbsoluteUri == PatternApi + md5 => BmsSearchJson(new { bms = new { id = "song" } }),
            WorkApi + "song" => BmsSearchJson(new
            {
                id = "song",
                downloads = new[] { new { type = "ADDITIONAL", url = download + "additional.zip" }, new { type = "CORE", url = download + "normal.zip" } },
                relatedLinks = new[] { new { url = download + "normal.zip#same" }, new { url = "https://u:p@files.invalid/private.zip" },
                    new { url = "https://youtu.be/preview" }, new { url = download + "related.zip" } },
                previews = new[] { new { url = download + "preview.zip" } }
            }),
            download + "normal.zip" or download + "related.zip" or download + "additional.zip"
                => WireResponse(uri.AbsolutePath == $"/{accepted}.zip" ? "a" : "b"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(1, 1, 0, "BmsSearch"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5)]).WaitAsync(TestContext.CancellationToken);

        string[] order = [download + "normal.zip", download + "related.zip", download + "additional.zip"];
        string[] expected = [PatternApi + md5, WorkApi + "song", .. order.TakeWhile(uri => uri != download + accepted + ".zip"), download + accepted + ".zip"];
        CollectionAssert.AreEqual(expected, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(md5, install.Applies.SelectMany(batch => batch.Choices).Single().Md5);
    }

    /// <summary>作品APIの配布URLはそれぞれ深さ0から探索し、深さ4の配布物まで実照合します。</summary>
    [TestMethod]
    public async Task BmsSearchWorkApi_UsesEachPublishedDownloadAsItsOwnStartingPoint()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string root = "https://author.invalid/";
        const string file = root + "body.zip";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            _ when uri.AbsoluteUri == PatternApi + md5 => BmsSearchJson(new { bms = new { id = "song" } }),
            WorkApi + "song" => BmsSearchJson(BmsSearchWork("song", "Song", "Artist", root + "first.zip", root + "first-0.zip")),
            root + "first.zip" => WireResponse("b"),
            root + "first-0.zip" => WireResponse("""<a href="/first-1.zip">Download</a>""", "text/html"),
            root + "first-1.zip" => WireResponse("""<a href="/first-2.zip">Download</a>""", "text/html"),
            root + "first-2.zip" => WireResponse("""<a href="/first-3.zip">Download</a>""", "text/html"),
            root + "first-3.zip" => WireResponse("""<a href="/body.zip">Download</a>""", "text/html"),
            file => WireResponse("a"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(1, 1, 0, "BmsSearch"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5)]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { PatternApi + md5, WorkApi + "song", root + "first.zip", root + "first-0.zip", root + "first-1.zip",
            root + "first-2.zip", root + "first-3.zip", file }, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(md5, install.Applies.SelectMany(batch => batch.Choices).Single().Md5);
    }

    /// <summary>送信待ちの最初の対象が所持済みとなっても、同一作品の索引結果を得た別の譜面への送信を妨げません。</summary>
    [TestMethod]
    public async Task BmsSearchWorkApi_UsesTheRemainingSubscriberWhenOwnershipChanges()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var clock = new HostPacingClock();
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2];
        const string probe = "https://progress.invalid/probe.zip";
        const string archive = "https://files.invalid/matched.zip";
        TaskCompletionSource probeSent = NewBatchSignal();
        TaskCompletionSource releaseA = NewBatchSignal();
        int isOwned = 0;
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            if (uri.AbsoluteUri == PatternApi + a) { await releaseA.Task.WaitAsync(token); }
            if (uri.AbsoluteUri == PatternApi + b) { Volatile.Write(ref isOwned, 1); }
            if (uri.AbsoluteUri == probe) { probeSent.SetResult(); }
            return uri.AbsoluteUri switch
            {
                probe => WireResponse("c"),
                _ when uri.AbsoluteUri == PatternApi + a || uri.AbsoluteUri == PatternApi + b => BmsSearchJson(new { bms = new { id = "song" } }),
                WorkApi + "song" => BmsSearchJson(BmsSearchWork("song", "Song", "Artist", archive)),
                archive => WireResponse("b"),
                _ => throw new AssertFailedException("想定外の送信 " + uri)
            };
        });
        var install = new CollectionInstall { CurrentOwned = md5 => md5 == a && Volatile.Read(ref isOwned) != 0 };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => HostOptions(2, 2, 600, "Urls", "BmsSearch"), timeProvider: clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(a, string.Empty, null), BmsSearchRow(b, string.Empty, null),
            CollectionRow(c, probe)]);
        try
        {
            await AwaitCollectionSignalAsync(probeSent.Task, operation, "索引待ちより後ろにある別ホストへの送信");
            releaseA.SetResult();
            await AdvanceHostPacingAsync(clock, operation);
            await AdvanceHostPacingAsync(clock, operation);
            await operation.WaitAsync(TestContext.CancellationToken);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            releaseA.TrySetResult();
            await operation;
        }

        CollectionAssert.AreEqual(new[] { PatternApi + a, probe, PatternApi + b, WorkApi + "song", archive },
            handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        CollectionAssert.AreEquivalent(new[] { b, c }, install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        Assert.AreEqual(CollectionSummary(3, 1, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>全取得元の後で、照合済みpatternの主題・主名義を送り、先頭5件の正しい作品の実譜面を採用します。曲名だけの場合も作者条件は継続します。</summary>
    [TestMethod]
    public async Task BmsSearchQuery_RelaxesTheQueryOnlyAfterNoUsableMatch()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string wanted = "https://files.invalid/wanted.zip";
        const string skip = "https://files.invalid/skip.zip";
        const string query = WorkApi + "search?title=B.B.K.K.&artist=Musician&limit=5";
        const string relaxed = WorkApi + "search?title=B.B.K.K.&limit=5";
        string lr2 = "https://lr2ir.com/api/charts/" + md5;
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            "https://files.invalid/row.zip" or "https://files.invalid/lr2.zip" => new(HttpStatusCode.NotFound),
            PatternApi + "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" => BmsSearchJson(new { file = new { hashMd5 = md5 }, title = "B.B.K.K. [差分]", artist = "Musician / obj: Chartist" }),
            _ when uri.AbsoluteUri == lr2 => BmsSearchJson(new { chart = new { body_url = "https://files.invalid/lr2.zip" } }),
            query => BmsSearchJson(new[]
            {
                BmsSearchWork("artist-mismatch", "B.B.K.K.", "Other", skip),
                BmsSearchWork("punctuation-mismatch", "B B K K", "Musician", skip),
                BmsSearchWork("empty", "B.B.K.K.", "Musician"),
                BmsSearchWork("", "B.B.K.K.", "Musician", skip),
                BmsSearchWork("remix", "B.B.K.K. [RemiX]", "Musician", skip),
                BmsSearchWork("outside", "B.B.K.K.", "Musician", skip)
            }),
            relaxed => BmsSearchJson(new[] { BmsSearchWork("other", "B.B.K.K.", "Other", skip), BmsSearchWork("song", "B.B.K.K.", "musician", wanted) }),
            wanted => WireResponse("a"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(1, 2, 0, "Urls", "BmsSearch", "Lr2Ir"));

        await workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(md5, "Row Title", "Row Artist", "https://files.invalid/row.zip")])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { "https://files.invalid/row.zip", PatternApi + md5, lr2, "https://files.invalid/lr2.zip", query, relaxed, wanted },
            handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(md5, install.Applies.SelectMany(batch => batch.Choices).Single().Md5);
    }

    /// <summary>曲名を提供した明細からだけ作者を取り、複数MD5が同じ未完了の検索を共有しても、それぞれの実MD5を照合します。</summary>
    [TestMethod]
    public async Task BmsSearchQuery_SharesTheSearchWithoutSharingChartAcceptance()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2];
        const string query = WorkApi + "search?title=Shared&limit=5";
        const string beforePattern = "https://files.invalid/before-pattern.zip";
        const string laterFile = "https://other.invalid/later.zip";
        const string firstFile = "https://files.invalid/one.zip";
        const string secondFile = "https://files.invalid/two.zip";
        string firstIndex = "https://lr2ir.com/api/charts/" + a, secondIndex = "https://lr2ir.com/api/charts/" + b;
        TaskCompletionSource firstIndexStarted = NewBatchSignal(), releaseFirstIndex = NewBatchSignal();
        TaskCompletionSource secondIndexStarted = NewBatchSignal(), releaseSecondIndex = NewBatchSignal();
        TaskCompletionSource searchStarted = NewBatchSignal(), releaseSearch = NewBatchSignal(), laterFileStarted = NewBatchSignal();
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            switch (uri.AbsoluteUri)
            {
                case beforePattern:
                    // 二つの譜面索引を同じホストで待たせず、それぞれの通常候補で二枠を占有します。
                    await firstIndexStarted.Task.WaitAsync(token);
                    return new(HttpStatusCode.NotFound);
                case string address when address == PatternApi + a || address == PatternApi + b:
                    return BmsSearchJson(new { title = "Unverified Pattern", artist = "Unverified Artist" });
                case string address when address == firstIndex:
                    firstIndexStarted.SetResult();
                    await releaseFirstIndex.Task.WaitAsync(token);
                    return new(HttpStatusCode.NotFound);
                case string address when address == secondIndex:
                    secondIndexStarted.SetResult();
                    await releaseSecondIndex.Task.WaitAsync(token);
                    return new(HttpStatusCode.NotFound);
                case query:
                    searchStarted.TrySetResult();
                    await releaseSearch.Task.WaitAsync(token);
                    return BmsSearchJson(new[] { BmsSearchWork("one", "SHARED", "Artist A", firstFile),
                        BmsSearchWork("two", "Shared", "Artist B", secondFile) });
                case laterFile:
                    Assert.IsTrue(searchStarted.Task.IsCompletedSuccessfully);
                    Assert.IsFalse(releaseSearch.Task.IsCompleted);
                    laterFileStarted.SetResult();
                    return WireResponse("c");
                case firstFile:
                    return WireResponse("a");
                case secondFile:
                    return WireResponse("b");
                default:
                    throw new AssertFailedException("想定外の送信 " + uri);
            }
        });
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(2, 2, 0, "Urls", "BmsSearch", "Lr2Ir"));

        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(a, " ", "Do not use"), BmsSearchRow(a, "Shared", null),
            BmsSearchRow(a, "Shared", "Do not use"), BmsSearchRow(b, "Shared", null, body: beforePattern), CollectionRow(c, laterFile)]);
        try
        {
            await AwaitCollectionSignalAsync(secondIndexStarted.Task, operation, "両対象の通常照会が待機");
            releaseFirstIndex.SetResult();
            await AwaitCollectionSignalAsync(searchStarted.Task, operation, "先行対象の作品検索を保留");
            releaseSecondIndex.SetResult();
            // 準備できた二番目の探索が後続対象より先に進みます。後続のGETで、二番目も検索を待っていることを捉えます。
            await AwaitCollectionSignalAsync(laterFileStarted.Task, operation, "検索待機中の別ホストへの送信");
            releaseSearch.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            firstIndexStarted.TrySetResult();
            releaseFirstIndex.TrySetResult();
            releaseSecondIndex.TrySetResult();
            releaseSearch.TrySetResult();
            await operation;
        }

        CollectionAssert.AreEquivalent(new[] { PatternApi + a, PatternApi + b, firstIndex, secondIndex, beforePattern, laterFile, query, firstFile, secondFile },
            handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        PlaylistCollectionInstallChoice[] choices = [.. install.Applies.SelectMany(batch => batch.Choices)];
        CollectionAssert.AreEquivalent(new[] { a, b, c }, choices.Select(choice => choice.Md5).ToArray());
        foreach (PlaylistCollectionInstallChoice choice in choices)
        {
            CollectionAssert.AreEqual(new[] { choice.Md5 }, choice.Chart.Md5s.ToArray());
        }
    }

    /// <summary>検索の配布で実MD5が不一致、照会失敗、曲名なし、設定無効の場合に追加の検索を行わず、未取得理由を水増ししません。</summary>
    [TestMethod]
    [DataRow("mismatch")]
    [DataRow("failure")]
    [DataRow("empty-title")]
    [DataRow("disabled")]
    public async Task BmsSearchQuery_DoesNotTryBroaderRequestsAfterFailure(string condition)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string query = WorkApi + "search?title=Song&artist=Artist&limit=5";
        const string other = "https://files.invalid/other.zip";
        string entry = "https://files.invalid/root.zip";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            _ when uri.AbsoluteUri == entry || uri.AbsoluteUri == PatternApi + md5 => new(HttpStatusCode.NotFound),
            query when condition == "failure" => new(HttpStatusCode.BadGateway),
            query when condition == "mismatch" => BmsSearchJson(new[] { BmsSearchWork("song", "Song", "Artist", other) }),
            other when condition == "mismatch" => WireResponse("b"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        string[] sources = condition == "disabled" ? ["Urls"] : ["Urls", "BmsSearch"];
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => HostOptions(1, 2, 0, sources));

        await workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(md5, condition == "empty-title" ? " " : "Song", "Artist", entry)])
            .WaitAsync(TestContext.CancellationToken);

        string[] expected = condition switch
        {
            "disabled" => [entry],
            "empty-title" => [entry, PatternApi + md5],
            "failure" => [entry, PatternApi + md5, query],
            _ => [entry, PatternApi + md5, query, other]
        };
        CollectionAssert.AreEqual(expected, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.IsEmpty(install.Applies);
        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>本体検索では取得済み差分の曲名・作者を優先し、実際に必要な音源がある通常本体を差分MD5なしで採用します。</summary>
    [TestMethod]
    public async Task BmsSearchQuery_UsesAcquiredDifferenceAndValidatesTheMainPackage()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string difference = "https://files.invalid/difference.zip";
        const string bad = "https://files.invalid/no-sound.zip";
        const string body = "https://files.invalid/body.zip";
        const string query = WorkApi + "search?title=Title&artist=Artist&limit=5";
        ChartPackage diffPackage = CreateCollectionAudioPackage(files.RootDirectory, "diff", md5, hasSound: false, rawArtist: "Artist");
        ChartPackage badPackage = CreateCollectionAudioPackage(files.RootDirectory, "bad", CollectionMd5s[1], hasSound: false);
        ChartPackage bodyPackage = CreateCollectionAudioPackage(files.RootDirectory, "body", CollectionMd5s[2], hasSound: true);
        var chart = new PlaylistCollectionArtifact([diffPackage], new HashSet<ChartPackage>(), 100);
        var wrong = new PlaylistCollectionArtifact([badPackage], new HashSet<ChartPackage> { badPackage }, 100);
        var matched = new PlaylistCollectionArtifact([bodyPackage], new HashSet<ChartPackage> { bodyPackage }, 100);
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            difference => WireResponse("a"),
            _ when uri.AbsoluteUri == PatternApi + md5 => BmsSearchJson(new { file = new { hashMd5 = md5 }, title = "Other Pattern Title", artist = "Other Artist" }),
            query => BmsSearchJson(new[] { BmsSearchWork("song", "Title", "Artist", bad, body) }),
            bad => WireResponse("b"),
            body => WireResponse("c"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var install = new CollectionInstall
        {
            Inspect = content => content == "a" ? chart : content == "b" ? wrong : matched,
            Apply = (choices, _, _) => Task.FromResult(CollectionInstallResult(owned: choices.Where(choice => choice.Body != null)
                .Select(choice => choice.Md5).ToArray()))
        };
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(1, 2, 0, "Urls", "BmsSearch"));

        await workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(md5, "Row Title", "Row Artist", diff: difference)])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { difference, PatternApi + md5, query, bad, body }, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        AssertCollectionBodyChoice(install, md5, chart, matched, requireSelectedMd5: false);
    }

    /// <summary>表全体の収集でもタイトルと同じ明細の作者を捕捉し、先に現れたタイトルなし明細の作者を混ぜません。</summary>
    [TestMethod]
    public async Task BmsSearchQuery_UsesOneMetadataPairFromTheWholeTable()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string query = WorkApi + "search?title=Table%20Song&artist=Table%20Artist&limit=5";
        const string archive = "https://files.invalid/song.zip";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            _ when uri.AbsoluteUri == PatternApi + md5 => new(HttpStatusCode.NotFound),
            query => BmsSearchJson(new[] { BmsSearchWork("song", "Table Song", "Table Artist", archive) }),
            archive => WireResponse("a"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        var client = new AppHttpClient(handler, 30000, TimeProvider.System);
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("収集の取得境界を使っていません。"),
            new AppPlaylistUrlDownloadGateway(client, client));
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            captureStore: value => store = value, libraryProvider: () => library, collectionInstall: _ => install,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: new RecordingPlaylistUrlDialogService(),
            optionsProvider: () => HostOptions(1, 2, 0, "BmsSearch"),
            externalLookupService: new PlaylistExternalPackageLookupService(new AppPlaylistExternalPackageLookupHttpClient(client)));
        library = CreateUnownedAcquisitionLibrary();
        BMSTableEntry titled = BmsSearchEntry(md5, "Table Song", "Table Artist");
        titled.folder = "Second";
        BMSTable table = RegisterUnownedAcquisitionTable(store, 51, "Search Table",
            [BmsSearchEntry(md5, " ", "Wrong"), titled], persistAndUnload: true);

        await workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically: true).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { PatternApi + md5, query, archive }, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(md5, install.Applies.SelectMany(batch => batch.Choices).Single().Md5);
    }

    /// <summary>公式作品を指定したURL1・URL2・手動取込みはURLのクエリを保ってHTMLを直接取得し、指定の役割だけを採用します。</summary>
    [TestMethod]
    [DataRow("url1")]
    [DataRow("url2")]
    [DataRow("manual")]
    public async Task BmsSearchOfficialUrl_UsesHtmlWithoutTheWorkApi(string mode)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string original = WorkPage + "song?source=explicit";
        const string main = "https://files.invalid/main.zip";
        const string diff = "https://files.invalid/diff.zip";
        const string api = "https://files.invalid/api.zip";
        bool wantsDiff = mode == "url2";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            original => WireResponse(BmsSearchRelatedWorkHtml([("CORE", main), ("DIFF", diff)], []), "text/html"),
            WorkApi + "song" => BmsSearchJson(BmsSearchWork("song", "Song", "Artist", api)),
            main => WireResponse("a"),
            diff => WireResponse("a"),
            api => WireResponse("a"),
            _ => throw new AssertFailedException("想定外の送信 " + uri)
        }));
        if (mode == "manual")
        {
            var client = new AppHttpClient(handler, 30000, TimeProvider.System);
            var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("共通の取得境界を使っていません。"),
                new AppPlaylistUrlDownloadGateway(client, client));
            var imported = new List<string>();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = true, ScanBmsFilesOnStartup = true },
                acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
                installSink: paths => { imported.AddRange(paths.Select(File.ReadAllText)); return true; },
                dialogService: new RecordingPlaylistUrlDialogService(),
                externalLookupService: new PlaylistExternalPackageLookupService(new AppPlaylistExternalPackageLookupHttpClient(client)));

            await workspace.RunSinglePlaylistUrlAsync(new PlaylistManualUrlTarget(new Uri(original + "#original"), md5,
                PlaylistPackageCandidateRole.Body, false)).WaitAsync(TestContext.CancellationToken);

            CollectionAssert.AreEqual(new[] { "a" }, imported);
        }
        else
        {
            var install = new CollectionInstall();
            PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
                new RecordingPlaylistUrlDialogService(), () => HostOptions(1, 2, 0, "Urls", "BmsSearch"));

            await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, wantsDiff ? null : original, wantsDiff ? original : null)])
                .WaitAsync(TestContext.CancellationToken);

            Assert.AreEqual(md5, install.Applies.SelectMany(batch => batch.Choices).Single().Md5);
        }

        CollectionAssert.AreEqual(new[] { original, wantsDiff ? diff : main }, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
    }

    private static object BmsSearchRow(string md5, string title, string? artist, string? body = null, string? diff = null)
        => new PlaylistDetailSourceRow(BmsSearchEntry(md5, title, artist, body, diff), resolvedChart: null).CreateViewRow();

    private static BMSTableEntry BmsSearchEntry(string md5, string title, string? artist, string? body = null, string? diff = null)
    {
        BMSTableEntry entry = CreatePlaylistEntry(md5, body, diff);
        entry.title = title;
        entry.artist = artist;
        return entry;
    }

    private static object BmsSearchWork(string id, string title, string artist, params string[] archives)
        => new
        {
            id,
            title,
            artist,
            downloads = archives.Select(url => new { url }),
            previews = new[] { new { url = "https://files.invalid/preview.zip" } }
        };

    private static HttpResponseMessage BmsSearchJson(object data) => WireResponse(JsonSerializer.Serialize(data), "application/json");
}
