using System.Net;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>一般ページの送信不能なホスト名を持つアンカーだけを除外し、正常な配布物と候補なしの譜面を区別します。</summary>
    [TestMethod]
    public async Task CollectionGeneralHtml_InvalidIdnHostKeepsOtherAnchors()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string page = "https://author.invalid/works";
        const string empty = "https://author.invalid/other";
        const string file = "https://mirror.invalid/a.zip";
        const string badAnchor = """<p><a href="https://example.org／bms/song.zip">配布</a></p>""";
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            page => CollectionTextResponse(uri, badAnchor + $"""<p><a href="{file}">配布</a></p>""", "text/html"),
            empty => CollectionTextResponse(uri, badAnchor, "text/html"),
            file => CollectionResponse(uri, "a"),
            _ => throw new AssertFailedException("想定外の送信先 " + uri)
        }));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        string a = CollectionMd5s[0], b = CollectionMd5s[1];

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, page), CollectionRow(b, empty)])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEquivalent(new[] { page, file, empty }, gateway.Requests.Select(request => request.Uri.AbsoluteUri).ToArray());
        Assert.AreEqual(a, install.Applies.SelectMany(batch => batch.Choices).Single().Md5);
        Assert.AreEqual(CollectionSummary(2, 0, 1, 0, 1, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>選択行をまとめた生タイトルで圏外の配布物を別々に選び、同じHTML本文とGETを共有します。</summary>
    [TestMethod]
    public async Task CollectionGeneralHtml_RanksOneSharedResponseForEachSelectedChart()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string author = "https://author.invalid/index";
        string first = CollectionMd5s[0], second = CollectionMd5s[1];
        string ordinary = string.Concat(Enumerable.Range(1, 8).Select(index => $"""<p><a href="/ordinary-{index}.zip">Download</a></p>"""));
        string html = ordinary + """
            <p><a href="/first.zip">First Work</a></p>
            <p>Second Work <a href="/second.zip">file</a></p>
            """;
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/index" => CollectionTextResponse(uri, html, "text/html"),
            "/first.zip" => CollectionResponse(uri, "a"),
            "/second.zip" => CollectionResponse(uri, "b"),
            _ => throw new AssertFailedException("対象の曲名で圏外の配布を選べませんでした " + uri)
        }));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(2, "Urls"));

        await RunGeneralDistributionCaseAsync(workspace, () => workspace.RunPlaylistExternalPackageLookupAsync(
        [
            Row(first, author, " "),
            Row(first.ToUpperInvariant(), null, "First Work [Another]"),
            Row(first, null, "Later Title"),
            Row(second, author + "#same", "Second Work")
        ]));

        CollectionAssert.AreEquivalent(new[] { "/index", "/first.zip", "/second.zip" },
            gateway.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        CollectionAssert.AreEquivalent(new[] { first, second },
            install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(install.Disposed);

        static PlaylistDetailRow Row(string md5, string? url, string title)
        {
            BMSTableEntry entry = CreatePlaylistEntry(md5, url);
            entry.title = title;
            return new PlaylistDetailSourceRow(entry, null).CreateViewRow();
        }
    }

    /// <summary>作者ページの入口と転送先に試聴を表す語があっても明示表を優先し、実照合が不成立だった場合だけ一般アンカーへ進みます。不一致の取得物も追加受付に渡します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionGeneralHtml_UsesAnchorsOnlyAfterTheExplicitTableIsExhausted(bool tableMatches)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string origin = "https://author.invalid";
        string selectedMd5 = CollectionMd5s[0], otherMd5 = CollectionMd5s[1];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/preview" => CollectionResponse(uri, new MemoryStream(
                """<meta name="bmstable" content="/header.json"><meta name="bmstable" content="/unused.json"><p><a href="/guessed.zip">配布</a></p>"""u8.ToArray()),
                new Uri(uri, "/works?type=preview"), mediaType: "text/html"),
            "/header.json" => CollectionTextResponse(uri, """{"data_url":"/data.json"}""", "application/json"),
            "/data.json" => CollectionTextResponse(uri, $$"""[{"md5":"{{selectedMd5}}","url":"/explicit.zip"}]""", "application/json"),
            "/explicit.zip" => CollectionResponse(uri, tableMatches ? "a" : "b"),
            "/guessed.zip" when !tableMatches => CollectionResponse(uri, "a"),
            _ => throw new AssertFailedException("不要な探索 " + uri)
        }));
        var install = new CollectionInstall
        {
            ApplyAcquired = artifacts =>
            {
                CollectionAssert.AreEquivalent(tableMatches ? new[] { selectedMd5 } : new[] { otherMd5, selectedMd5 },
                    artifacts.SelectMany(artifact => artifact.Md5s).ToArray());
                return CollectionInstallResult();
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await RunGeneralDistributionCaseAsync(workspace, () =>
            workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(selectedMd5, origin + "/preview")]));

        string[] expected = ["/preview", "/header.json", "/data.json", "/explicit.zip"];
        if (!tableMatches) { expected = [.. expected, "/guessed.zip"]; }
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.AreEqual(selectedMd5, install.Applies.SelectMany(batch => batch.Choices).Single().Md5);
        Assert.IsTrue(install.Disposed);
    }

    /// <summary>配布元の既知の認証ホストへの転送と、既知共有サービスが返した別ホストのエラー画面から一般アンカーを取得しません。</summary>
    [TestMethod]
    [DataRow("https://author.invalid/start", "https://accounts.google.com/signin")]
    [DataRow("https://www.dropbox.com/scl/fi/key/work.zip", "https://error.invalid/status")]
    public async Task CollectionGeneralHtml_StopsAtKnownServiceErrors(string start, string final)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(CollectionResponse(uri,
            new MemoryStream("""<a href="https://author.invalid/fake.zip">Download</a>"""u8.ToArray()), new Uri(final), mediaType: "text/html")));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await RunGeneralDistributionCaseAsync(workspace, () =>
            workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], start)]));

        Assert.AreEqual(new Uri(start).AbsolutePath, gateway.Requests.Single().Uri.AbsolutePath);
        Assert.IsEmpty(install.Applies.SelectMany(batch => batch.Choices).ToArray());
        Assert.IsTrue(install.Disposed);
    }

    /// <summary>一般アンカーをたどる途中で開始ページの転送先に戻らず、深さ4のページの子を要求せずに同じ深さの配布物を採用します。</summary>
    [TestMethod]
    public async Task CollectionGeneralHtml_SharesTheDepthLimitAndRedirectCycleWithPageTraversal()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string start = "https://author.invalid/start";
        string selectedMd5 = CollectionMd5s[0];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/start" => CollectionResponse(uri, new MemoryStream("""<a href="/one">Download</a>"""u8.ToArray()),
                new Uri(uri, "/landing"), mediaType: "text/html"),
            "/one" => CollectionTextResponse(uri, """<a href="/landing">Download</a><a href="/two">Download</a>""", "text/html"),
            "/two" => CollectionTextResponse(uri, """<a href="/three">Download</a>""", "text/html"),
            "/three" => CollectionTextResponse(uri, """<a href="/limit.zip">Download</a><a href="/selected.zip">Download</a>""", "text/html"),
            "/limit.zip" => CollectionTextResponse(uri, """<a href="/beyond.zip">Download</a>""", "text/html"),
            "/selected.zip" => CollectionResponse(uri, "a"),
            _ => throw new AssertFailedException("循環または深さ上限外の要求 " + uri)
        }));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await RunGeneralDistributionCaseAsync(workspace, () =>
            workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(selectedMd5, start)]));

        CollectionAssert.AreEqual(new[] { "/start", "/one", "/two", "/three", "/limit.zip", "/selected.zip" },
            gateway.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.AreEqual(selectedMd5, install.Applies.SelectMany(batch => batch.Choices).Single().Md5);
        Assert.IsTrue(install.Disposed);
    }

    /// <summary>共有サービス経由の差分ページを本体用に再利用しても、エラー画面の一般リンクへ要求しません。同じ応答を作者ページから直接取得済みなら本体を採用します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionGeneralHtml_RetainsTheSourceWhenReusingARedirectedDifferencePage(bool directRequest)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string shared = "https://www.dropbox.com/scl/fi/key/work";
        const string chartUri = "https://files.invalid/chart.zip";
        var author = new Uri("https://author.invalid/works");
        string md5 = CollectionMd5s[0];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/scl/fi/key/work" or "/works" => CreateHttpResponse(uri, """<p><a href="/body.zip">本体</a></p>"""u8.ToArray(), "text/html", responseUri: author),
            "/chart.zip" or "/body.zip" => CollectionResponse(uri, uri.AbsolutePath),
            _ => throw new AssertFailedException("不要な要求 " + uri)
        }));
        (CollectionInstall install, PlaylistCollectionArtifact chart, PlaylistCollectionArtifact body) = CreateCollectionBodySearchInstall("/body.zip");
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        var rows = new List<object> { CollectionRow(md5, diff: shared) };
        if (directRequest) { rows.Add(CollectionRow(md5, diff: author.AbsoluteUri)); }
        rows.Add(CollectionRow(md5, author.AbsoluteUri, chartUri));

        await RunGeneralDistributionCaseAsync(workspace, () => workspace.RunPlaylistExternalPackageLookupAsync(rows));

        string[] expected = directRequest ? ["/scl/fi/key/work", "/works", "/chart.zip", "/body.zip"] : ["/scl/fi/key/work", "/chart.zip"];
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        AssertCollectionBodyChoice(install, md5, chart, directRequest ? body : null);
    }

    /// <summary>同じ本体表記と音源でも、作者ページをパッケージ経由で読む場合は対象MD5を含む作品を要求し、明示本体から読む場合は差分の音源を補えれば採用します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionGeneralHtml_InheritsThePackageMd5RequirementForBodyLinks(bool explicitBody)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string origin = "https://author.invalid";
        string md5 = CollectionMd5s[0];
        ChartPackage diffPackage = CreateCollectionAudioPackage(files.RootDirectory, "diff", md5, hasSound: false);
        ChartPackage soundPackage = CreateCollectionAudioPackage(files.RootDirectory, "sound", CollectionMd5s[1], hasSound: true);
        var chart = new PlaylistCollectionArtifact([diffPackage], new HashSet<ChartPackage>(), 100);
        var body = new PlaylistCollectionArtifact([soundPackage], new HashSet<ChartPackage> { soundPackage }, 100);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/index" => CollectionTextResponse(uri, """<a href="/author">Download</a>""", "text/html"),
            "/author" => CollectionTextResponse(uri, """<a href="/body.zip">本体</a>""", "text/html"),
            "/chart.zip" or "/body.zip" => CollectionResponse(uri, uri.AbsolutePath),
            _ => throw new AssertFailedException("不要な要求 " + uri)
        }));
        var install = new CollectionInstall
        {
            Inspect = bytes => bytes == "/chart.zip" ? chart : body,
            Apply = (choices, _, _) => Task.FromResult(CollectionInstallResult(owned: choices.Where(choice => choice.Body != null).Select(choice => choice.Md5).ToArray()))
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await RunGeneralDistributionCaseAsync(workspace, () => workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(md5, origin + (explicitBody ? "/author" : "/index"), origin + "/chart.zip")]));

        string[] expected = explicitBody ? ["/chart.zip", "/author", "/body.zip"] : ["/chart.zip", "/index", "/author", "/body.zip"];
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        AssertCollectionBodyChoice(install, md5, chart, explicitBody ? body : null);
    }

    /// <summary>MD5を指定した手動取込みで、推測したアンカーの取得・検査の失敗は失敗・サイズ上限・未対応方式に数えず、一括では要ブラウザー、単体では元URLを一度開きます。</summary>
    /// <remarks>推測したリンクへ実際に要求が出ていることを要求の順で確認します。明示の候補と同じ分類へ数える誤りを検出します。</remarks>
    [TestMethod]
    [DataRow("not-found", true)]
    [DataRow("server-error", true)]
    [DataRow("body-failure", true)]
    [DataRow("non-http", true)]
    [DataRow("declared-size", true)]
    [DataRow("unreadable", true)]
    [DataRow("server-error", false)]
    [DataRow("declared-size", false)]
    [DataRow("non-http", false)]
    [DataRow("unreadable", false)]
    public async Task ManualGeneralHtml_GuessedLinkFailuresOnlyFallBackToBrowser(string failure, bool bulk)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri author = new("https://author.invalid/works");
        Uri guess = new("https://files.invalid/guess.zip");
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(author, () => CollectionTextResponse(author, $"""<p><a href="{guess}">Download</a></p>""", "text/html"));
        gateway.AddResponse(guess, () => GuessedFailureResponse(failure, guess));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateGuessedManualWorkspace(gateway, dialogs, browser, unreadable: failure == "unreadable");
        var input = new PlaylistManualUrlTarget(author, CollectionMd5s[1], PlaylistPackageCandidateRole.Body, false);

        await (bulk ? workspace.RunPlaylistUrlBatchAsync([input], isDiffUrl: false) : workspace.RunSinglePlaylistUrlAsync(input))
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { author, guess }, gateway.RequestedUris);
        if (bulk) { Assert.AreEqual(ManualSummary(1, 0, browser: 1), dialogs.Messages.Single().MessageBoxText); }
        CollectionAssert.AreEqual(bulk ? Array.Empty<string>() : [author.AbsoluteUri], browser.Select(uri => uri.AbsoluteUri).ToArray());
    }

    /// <summary>推測したリンクから専用ページをたどり、その配布ファイルが503でも、一括では要ブラウザーに数えます。</summary>
    [TestMethod]
    public async Task ManualGeneralHtml_GuessedDedicatedPageFailureIsBrowserFallback()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri author = new("https://author.invalid/works");
        Uri work = new("https://bmssearch.net/bmses/song");
        Uri file = new("https://files.invalid/work.zip");
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(author, () => CollectionTextResponse(author, $"""<p><a href="{work}">Download</a></p>""", "text/html"));
        gateway.AddResponse(work, () => CollectionTextResponse(work, BmsSearchRelatedWorkHtml([("CORE", file.AbsoluteUri)], []), "text/html"));
        gateway.AddResponse(file, () => new AppHttpResponse(file, new HttpResponseMessage(HttpStatusCode.ServiceUnavailable), Stream.Null));
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateGuessedManualWorkspace(gateway, dialogs, []);

        await workspace.RunPlaylistUrlBatchAsync([new PlaylistManualUrlTarget(author, CollectionMd5s[1], PlaylistPackageCandidateRole.Body, false)],
            isDiffUrl: false).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { author, work, file }, gateway.RequestedUris);
        Assert.AreEqual(ManualSummary(1, 0, browser: 1), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>作者ページの`meta bmstable`の表の行(明示)が500なら、同じ対象で推測したリンクがサイズ上限を超えても、失敗1件でありサイズ上限に数えません。</summary>
    [TestMethod]
    public async Task ManualGeneralHtml_ExplicitFailureDecidesOverAGuessedSizeLimit()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[1];
        Uri author = new("https://author.invalid/works");
        Uri header = new("https://author.invalid/header.json");
        Uri data = new("https://author.invalid/data.json");
        Uri explicitFile = new("https://files.invalid/explicit.zip");
        Uri guess = new("https://files.invalid/guess.zip");
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(author, () => CollectionTextResponse(author,
            $"""<meta name="bmstable" content="/header.json"><p><a href="{guess}">Download</a></p>""", "text/html"));
        gateway.AddResponse(header, () => CollectionTextResponse(header, """{"data_url":"/data.json"}""", "application/json"));
        gateway.AddResponse(data, () => CollectionTextResponse(data, $$"""[{"md5":"{{md5}}","url":"{{explicitFile}}"}]""", "application/json"));
        gateway.AddResponse(explicitFile, () => new AppHttpResponse(explicitFile, new HttpResponseMessage(HttpStatusCode.InternalServerError), Stream.Null));
        gateway.AddResponse(guess, () => GuessedFailureResponse("declared-size", guess));
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateGuessedManualWorkspace(gateway, dialogs, []);

        await workspace.RunPlaylistUrlBatchAsync([new PlaylistManualUrlTarget(author, md5, PlaylistPackageCandidateRole.Body, false)],
            isDiffUrl: false).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { author, header, data, explicitFile, guess }, gateway.RequestedUris);
        Assert.AreEqual(ManualSummary(1, 0, failed: 1), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>自動収集で、推測したリンクだけが失敗する対象は、未取得理由に数えず「候補なし」のままです。</summary>
    [TestMethod]
    [DataRow("server-error")]
    [DataRow("declared-size")]
    [DataRow("unreadable")]
    [DataRow("non-http")]
    [DataRow("unsupported-page")]
    public async Task CollectionGeneralHtml_GuessedLinkFailuresLeaveNoCandidate(string failure)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri author = new("https://author.invalid/works");
        Uri guess = failure == "unsupported-page" ? new("https://bmssearch.net/bmses/song") : new("https://files.invalid/guess.zip");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri == author
            ? CollectionTextResponse(uri, $"""<p><a href="{guess}">Download</a></p>""", "text/html")
            : failure == "unsupported-page"
                ? CollectionTextResponse(uri, BmsSearchRelatedWorkHtml([("CORE", "ftp://files.invalid/work.zip")], []), "text/html")
                : GuessedFailureResponse(failure, uri)));
        var install = new CollectionInstall { Inspect = _ => new PlaylistCollectionArtifact([], new HashSet<ChartPackage>(), 100) };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await RunGeneralDistributionCaseAsync(workspace, () =>
            workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], author.AbsoluteUri)]));

        CollectionAssert.AreEqual(new[] { author, guess }, gateway.Requests.Select(request => request.Uri).ToArray());
        Assert.IsEmpty(install.Applies);
        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>明示の表の行が内容不一致なら、推測したリンクがサイズ上限を超えても理由は内容不一致です。</summary>
    [TestMethod]
    public async Task CollectionGeneralHtml_ExplicitContentMismatchDecidesOverAGuessedSizeLimit()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/works" => CollectionTextResponse(uri, """<meta name="bmstable" content="/header.json"><p><a href="/guess.zip">Download</a></p>""", "text/html"),
            "/header.json" => CollectionTextResponse(uri, """{"data_url":"/data.json"}""", "application/json"),
            "/data.json" => CollectionTextResponse(uri, $$"""[{"md5":"{{md5}}","url":"/explicit.zip"}]""", "application/json"),
            "/explicit.zip" => CollectionResponse(uri, "b"),
            "/guess.zip" => GuessedFailureResponse("declared-size", uri),
            _ => throw new AssertFailedException("不要な探索 " + uri)
        }));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await RunGeneralDistributionCaseAsync(workspace, () =>
            workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, "https://author.invalid/works")]));

        CollectionAssert.AreEqual(new[] { "/works", "/header.json", "/data.json", "/explicit.zip", "/guess.zip" },
            gateway.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0, reasons: (0, 0, 0, 1, 0)), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>同じURLが対象Xでは行の明示URL、対象Yでは推測したリンクで500を返すとき、要求は一回のまま、Xは通信失敗、Yは候補なしに数えます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionGeneralHtml_JudgesASharedUrlByEachTargetsOrigin(bool guessedFirst)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri author = new("https://author.invalid/works");
        Uri shared = new("https://files.invalid/shared.zip");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri == author
            ? CollectionTextResponse(uri, $"""<p><a href="{shared}">Download</a></p>""", "text/html")
            : GuessedFailureResponse("server-error", uri)));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        object explicitRow = CollectionRow(CollectionMd5s[0], shared.AbsoluteUri);
        object guessedRow = CollectionRow(CollectionMd5s[1], author.AbsoluteUri);

        await RunGeneralDistributionCaseAsync(workspace, () =>
            workspace.RunPlaylistExternalPackageLookupAsync(guessedFirst ? [guessedRow, explicitRow] : [explicitRow, guessedRow]));

        CollectionAssert.AreEqual(guessedFirst ? new[] { author, shared } : [shared, author], gateway.Requests.Select(request => request.Uri).Take(2).ToArray());
        Assert.AreEqual(2, gateway.Requests.Count, "同じURLへの要求は一回です。");
        Assert.AreEqual(CollectionSummary(2, 0, 0, 0, 2, 0, reasons: (1, 0, 1, 0, 0)), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>推測したリンクのホストが429で停止しても、その対象は候補なしです。後続の別対象の明示URLは送信せず、通信失敗に数えます。</summary>
    [TestMethod]
    public async Task CollectionGeneralHtml_GuessedOverloadStopsTheHostWithoutCountingTheGuessedTarget()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var handler = new CollectionHttpHandler((uri, _) => (uri.IdnHost, uri.AbsolutePath) switch
        {
            ("author.invalid", "/works") => Task.FromResult(WireResponse("""<p><a href="https://rate.invalid/guess.zip">Download</a></p>""", "text/html")),
            ("rate.invalid", "/guess.zip") => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)),
            _ => throw new AssertFailedException("送信すべきでない通信が開始されました " + uri)
        });
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(1, "Urls"));

        await RunGeneralDistributionCaseAsync(workspace, () => workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(CollectionMd5s[0], "https://author.invalid/works"), CollectionRow(CollectionMd5s[1], "https://rate.invalid/explicit.zip")]));

        CollectionAssert.AreEqual(new[] { "https://author.invalid/works", "https://rate.invalid/guess.zip" },
            handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(CollectionSummary(2, 0, 0, 0, 2, 0, reasons: (1, 0, 1, 0, 0), stoppedHost: "rate.invalid"),
            dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>明示の候補から得た差分に本体が必要なとき、推測したリンクだけの本体が500または本体の不一致でも、理由は候補なしです。</summary>
    [TestMethod]
    [DataRow("server-error")]
    [DataRow("mismatch")]
    public async Task CollectionGeneralHtml_GuessedBodyFailureLeavesNoCandidate(string failure)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        PlaylistCollectionArtifact chart = CollectionArtifact("a", installable: false);
        PlaylistCollectionArtifact wrong = CollectionArtifact("b", installable: true);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/chart.zip" => CollectionResponse(uri, "/chart.zip"),
            "/works" => CollectionTextResponse(uri, """<p><a href="/body.zip">本体</a></p>""", "text/html"),
            "/body.zip" => failure == "server-error" ? GuessedFailureResponse("server-error", uri) : CollectionResponse(uri, "/body.zip"),
            _ => throw new AssertFailedException("不要な探索 " + uri)
        }));
        var install = new CollectionInstall
        {
            Inspect = content => content == "/chart.zip" ? chart : wrong,
            Apply = (choices, _, _) => Task.FromResult(CollectionInstallResult(owned: choices.Where(choice => choice.Body != null).Select(choice => choice.Md5).ToArray()))
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await RunGeneralDistributionCaseAsync(workspace, () => workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(md5, "https://author.invalid/works", "https://author.invalid/chart.zip")]));

        CollectionAssert.AreEqual(new[] { "/chart.zip", "/works", "/body.zip" }, gateway.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0), dialogs.Messages.Single().MessageBoxText);
    }

    private PlaylistWorkspaceViewModel CreateGuessedManualWorkspace(RecordingPlaylistUrlDownloadGateway gateway,
        RecordingPlaylistUrlDialogService dialogs, List<Uri> browser, bool unreadable = false)
    {
        Func<BMSLibrary, IPlaylistManualInstallSession>? manualInstall = unreadable ? _ => new UnreadableManualInspection() : null;
        return CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = true, ScanBmsFilesOnStartup = true, ManualImportConcurrency = 1, MaxFileSizeBytes = 4096 },
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), browserSink: browser.Add, dialogService: dialogs,
            installSink: _ => throw new AssertFailedException("推測したリンクの失敗が導入へ渡りました。"), manualInstall: manualInstall);
    }

    /// <summary>失敗の種類ごとに、推測したリンクが返す応答を作ります。</summary>
    private static AppHttpResponse GuessedFailureResponse(string failure, Uri uri) => failure switch
    {
        "not-found" => new AppHttpResponse(uri, new HttpResponseMessage(HttpStatusCode.NotFound), Stream.Null),
        "forbidden" => new AppHttpResponse(uri, new HttpResponseMessage(HttpStatusCode.Forbidden), Stream.Null),
        "server-error" => new AppHttpResponse(uri, new HttpResponseMessage(HttpStatusCode.InternalServerError), Stream.Null),
        "body-failure" => CollectionResponse(uri, new ReadFailureStream(), uri, mediaType: "application/zip"),
        "non-http" => CreateHttpResponse(uri, [1], "application/zip", responseUri: new Uri("ftp://files.invalid/guess.zip")),
        "declared-size" => CreateDeclaredResponse(uri, 5000, [1], "application/zip"),
        "unreadable" => CreateHttpResponse(uri, [1], "application/zip"),
        _ => throw new AssertFailedException("未知の失敗 " + failure)
    };

    /// <summary>ヘッダーの後の本文の受信が失敗する応答の本文です。</summary>
    private sealed class ReadFailureStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("本文の受信失敗");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("本文の受信失敗");
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw new IOException("本文の受信失敗");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>書庫として読めず、譜面を含まない検査結果を返す手動取込みの検査です。</summary>
    private sealed class UnreadableManualInspection : IPlaylistManualInstallSession
    {
        public Task<PlaylistCollectionArtifact> InspectAsync(string downloadedFilePath, CancellationToken token)
            => Task.FromResult(new PlaylistCollectionArtifact([], new HashSet<ChartPackage>(), 100));

        public Task<PlaylistCollectionArtifact> InspectBorrowedAsync(string physicalPath, string effectiveFileName, CancellationToken token,
            IReadOnlyCollection<PlaylistCollectionArtifact>? previouslyOpenedArchives = null)
            => InspectAsync(physicalPath, token);

        public DroppedInstallBatchRequest CreateInstallRequest(IReadOnlyList<PlaylistManualDownload> downloads, Action<string, Exception> reportCleanupFailure)
            => throw new AssertFailedException("読めない書庫を導入へ渡しました。");

        public void Dispose() { }
    }

    private async Task RunGeneralDistributionCaseAsync(PlaylistWorkspaceViewModel workspace, Func<Task> start)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using CancellationTokenRegistration stop = deadline.Token.Register(workspace.RequestPlaylistUrlShutdown);
        await start();
        deadline.Token.ThrowIfCancellationRequested();
    }
}
