using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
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

    private async Task RunGeneralDistributionCaseAsync(PlaylistWorkspaceViewModel workspace, Func<Task> start)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using CancellationTokenRegistration stop = deadline.Token.Register(workspace.RequestPlaylistUrlShutdown);
        await start();
        deadline.Token.ThrowIfCancellationRequested();
    }
}
